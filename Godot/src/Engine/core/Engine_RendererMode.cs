using System;
using System.Collections.Generic;
using Godot;

namespace Refii.Core;

/// <summary>
/// Single launch-locked authority for Modern vs. Classic renderer selection.
///
/// Once a game session or LevelViewer latches the renderer mode after game data paths are resolved,
/// both <see cref="ModernModel"/> and <see cref="ClassicActive"/> remain immutable for the lifetime
/// of that process/session so Modern mode can permanently suppress Classic guest/host work without
/// mid-session cross-pipeline bugs. Non-game hosts (LauncherApp, Godot Editor, and test hosts)
/// remain unlatched unless explicitly latched in tests.
/// </summary>
public static class Engine_RendererMode
{
    private static readonly object Gate = new();

    private static bool _latched;
    private static bool _testForcedLatch;
    private static bool _latchedModernModel = true;
    private static bool _latchedClassicActive;
    private static bool _latchedClassicFallbackToModernFable;

    private static int _switchesGen = -1;
    private static bool _cachedModernModel = true;
    private static bool _cachedClassicActive;
    private static bool _cachedClassicFallbackToModernFable;

    /// <summary>True once <see cref="Latch"/> (or <see cref="ForceLatchForTest"/>) has locked the pipeline.</summary>
    public static bool IsLatched
    {
        get
        {
            if (Engine_AppRoot.IsTestHost)
            {
                return _testForcedLatch;
            }
            return _latched;
        }
    }

    /// <summary>
    /// True when the Modern lighting/material pipeline is active; false when "classic" / "fable"
    /// was requested (including when compiled classic shaders are missing).
    /// </summary>
    public static bool ModernModel
    {
        get
        {
            if (Engine_AppRoot.IsTestHost)
            {
                if (_testForcedLatch)
                {
                    return _latchedModernModel;
                }
                Compute(out bool modern, out _);
                return modern;
            }
            if (_latched)
            {
                return _latchedModernModel;
            }
            RefreshUnlatched();
            return _cachedModernModel;
        }
    }

    /// <summary>
    /// True only when "classic" / "fable" lighting was requested AND the title's translated classic
    /// shaders are available. Note the three-state case: requesting "classic" without compiled
    /// shaders leaves both <see cref="ModernModel"/> and <see cref="ClassicActive"/> false.
    /// </summary>
    public static bool ClassicActive
    {
        get
        {
            if (Engine_AppRoot.IsTestHost)
            {
                if (_testForcedLatch)
                {
                    return _latchedClassicActive;
                }
                Compute(out _, out bool classic);
                return classic;
            }
            if (_latched)
            {
                return _latchedClassicActive;
            }
            RefreshUnlatched();
            return _cachedClassicActive;
        }
    }

    /// <summary>
    /// True when the user requested Classic lighting on a title that does not support Classic shaders
    /// (such as Fable 3), causing the session to fall back to Modern (Fable).
    /// </summary>
    public static bool ClassicFallbackToModernFable
    {
        get
        {
            if (Engine_AppRoot.IsTestHost)
            {
                if (_testForcedLatch)
                {
                    return _latchedClassicFallbackToModernFable;
                }
                Compute(out _, out _, out bool fallback);
                return fallback;
            }
            if (_latched)
            {
                return _latchedClassicFallbackToModernFable;
            }
            RefreshUnlatched();
            return _cachedClassicFallbackToModernFable;
        }
    }

    /// <summary>
    /// Latches both <see cref="ModernModel"/> and <see cref="ClassicActive"/> once after
    /// <c>REFII_GAME_DATA</c> has been resolved. Safe to call repeatedly; only the first call latches.
    /// Skipped automatically in Launcher, Godot Editor, and headless test hosts.
    /// </summary>
    public static void Latch()
    {
        if (Engine_AppRoot.IsTestHost || Engine.IsEditorHint())
        {
            return;
        }

        lock (Gate)
        {
            if (_latched)
            {
                return;
            }

            Compute(out bool modern, out bool classic, out bool fallback);
            _latchedModernModel = modern;
            _latchedClassicActive = classic;
            _latchedClassicFallbackToModernFable = fallback;
            _cachedModernModel = modern;
            _cachedClassicActive = classic;
            _cachedClassicFallbackToModernFable = fallback;
            _latched = true;
            if (fallback)
            {
                GD.Print($"[renderer-mode] classic shaders are not supported for {Engine_Title.Active.Name}; using Modern (Fable) instead");
            }
            GD.Print($"[renderer-mode] latched at launch: modern={modern} classic={classic}");
        }
    }

    private static void RefreshUnlatched()
    {
        Engine_RefiiConfig.PollReload();
        int gen = Engine_Switches.Generation;
        if (gen != _switchesGen)
        {
            lock (Gate)
            {
                if (_latched)
                {
                    return;
                }
                gen = Engine_Switches.Generation;
                if (gen != _switchesGen)
                {
                    Compute(out bool modern, out bool classic, out bool fallback);
                    _cachedModernModel = modern;
                    _cachedClassicActive = classic;
                    _cachedClassicFallbackToModernFable = fallback;
                    _switchesGen = gen;
                }
            }
        }
    }

    /// <summary>
    /// Pure helper evaluating renderer mode for <paramref name="title"/> given a classic request and
    /// translated classic shader availability.
    /// </summary>
    public static void ComputeFor(
        Engine_Title title,
        bool requestedClassic,
        bool classicShadersAvailable,
        out bool modernModel,
        out bool classicActive,
        out bool classicFallbackToModernFable)
    {
        if (requestedClassic && !title.SupportsClassicShaders)
        {
            modernModel = true;
            classicActive = false;
            classicFallbackToModernFable = true;
            return;
        }

        modernModel = !requestedClassic;
        classicActive = requestedClassic && classicShadersAvailable;
        classicFallbackToModernFable = false;
    }

    /// <summary>
    /// Evaluates the requested renderer pipeline from <c>REFII_LIGHTING_MODEL</c> / config and
    /// compiled classic shader availability.
    /// </summary>
    public static void Compute(out bool modernModel, out bool classicActive) =>
        Compute(out modernModel, out classicActive, out _);

    private static void Compute(out bool modernModel, out bool classicActive, out bool classicFallbackToModernFable)
    {
        bool requestedClassic = false;
        try
        {
            string forced = System.Environment.GetEnvironmentVariable("REFII_LIGHTING_MODEL") ?? string.Empty;
            if (forced.Length != 0)
            {
                requestedClassic = Refii.Lighting.Engine_LightingFrame.IsClassic(forced);
            }
            else
            {
                IReadOnlyDictionary<string, string> values = Engine_RefiiConfig.Read(out _);
                if (values.TryGetValue("lighting_model", out string? model) && model is not null)
                {
                    requestedClassic = Refii.Lighting.Engine_LightingFrame.IsClassic(model);
                }
            }
        }
        catch (Exception)
        {
            requestedClassic = false;
        }

        ComputeFor(
            Engine_Title.Active,
            requestedClassic,
            Refii.Models.Engine_ClassicShaders.Available,
            out modernModel,
            out classicActive,
            out classicFallbackToModernFable);
    }

    internal static void ForceLatchForTest(
        bool modernModel,
        bool classicActive,
        bool classicFallbackToModernFable = false)
    {
        lock (Gate)
        {
            _latchedModernModel = modernModel;
            _latchedClassicActive = classicActive;
            _latchedClassicFallbackToModernFable = classicFallbackToModernFable;
            _testForcedLatch = true;
        }
    }

    internal static void ResetForTest()
    {
        lock (Gate)
        {
            _latched = false;
            _testForcedLatch = false;
            _latchedModernModel = true;
            _latchedClassicActive = false;
            _latchedClassicFallbackToModernFable = false;
            _switchesGen = -1;
            _cachedModernModel = true;
            _cachedClassicActive = false;
            _cachedClassicFallbackToModernFable = false;
        }
    }
}
