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

    private static int _switchesGen = -1;
    private static bool _cachedModernModel = true;
    private static bool _cachedClassicActive;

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

            Compute(out bool modern, out bool classic);
            _latchedModernModel = modern;
            _latchedClassicActive = classic;
            _cachedModernModel = modern;
            _cachedClassicActive = classic;
            _latched = true;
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
                    Compute(out bool modern, out bool classic);
                    _cachedModernModel = modern;
                    _cachedClassicActive = classic;
                    _switchesGen = gen;
                }
            }
        }
    }

    /// <summary>
    /// Evaluates the requested renderer pipeline from <c>REFII_LIGHTING_MODEL</c> / config and
    /// compiled classic shader availability.
    /// </summary>
    public static void Compute(out bool modernModel, out bool classicActive)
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

        modernModel = !requestedClassic;
        classicActive = requestedClassic && Refii.Models.Engine_ClassicShaders.Available;
    }

    internal static void ForceLatchForTest(bool modernModel, bool classicActive)
    {
        lock (Gate)
        {
            _latchedModernModel = modernModel;
            _latchedClassicActive = classicActive;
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
            _switchesGen = -1;
            _cachedModernModel = true;
            _cachedClassicActive = false;
        }
    }
}
