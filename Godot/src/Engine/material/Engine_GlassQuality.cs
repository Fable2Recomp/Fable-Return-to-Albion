using System;
using System.Collections.Generic;
using System.Threading;
using Godot;
using Refii.Core;

namespace Refii.Models;

/// <summary>Modern glass and translucent window rendering tiers controlled by <c>glass_quality</c>.</summary>
public enum GlassQualityTier
{
    Low = 0,
    Balanced = 1,
    High = 2,
    Ultra = 3,
}

/// <summary>
/// Live controller, surface classifier, and <c>fable_glass_quality</c> global shader parameter sync
/// for Modern remastered glass/window materials. Pure-managed helpers are safe under unit tests.
/// </summary>
public static class Engine_GlassQuality
{
    /// <summary>The <c>refii.toml</c> configuration key controlling glass fidelity.</summary>
    public const string CVarName = "glass_quality";

    /// <summary>The Godot project global shader uniform pushed live when <c>glass_quality</c> changes.</summary>
    public const string GlobalShaderParam = "fable_glass_quality";

    private static readonly string[] ExcludedDiffuseTokens =
    [
        "hair",
        "eyelash",
        "beard",
        "tache",
        "cobweb",
        "plant",
        "bracken",
        "fern",
        "leaf",
        "banner",
        "clutter",
        "cloth",
        "hat",
        "torso",
        "legs",
        "head",
        "skirt",
        "dress",
        "wing",
        "gun",
        "sword",
        "weapon",
        "armour",
        "armor",
    ];

    private static readonly string[] GlassTokens =
    [
        "glass",
        "win",
        "bottle",
        "flask",
        "potion",
        "vial",
        "tube",
        "lantern",
        "lamp",
        "crystal",
        "lens",
        "prism",
        "mirror",
        "eyecase",
        "microscope",
        "ice",
    ];

    private static readonly object StateGate = new();
    private static bool _initialized;
    private static int _checkedGeneration = int.MinValue;
    private static GlassQualityTier _current = GlassQualityTier.Balanced;

    /// <summary>Active Modern glass quality tier resolved from <c>glass_quality</c>.</summary>
    public static GlassQualityTier Current
    {
        get
        {
            EnsureSynced();
            return _current;
        }
    }

    /// <summary>Parses a <c>glass_quality</c> value, returning <paramref name="fallback"/> on unknown tokens.</summary>
    public static GlassQualityTier Parse(string? raw, GlassQualityTier fallback = GlassQualityTier.Balanced)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return fallback;
        }

        return raw.Trim().Trim('"').ToLowerInvariant() switch
        {
            "low" or "0" => GlassQualityTier.Low,
            "balanced" or "medium" or "1" => GlassQualityTier.Balanced,
            "high" or "2" => GlassQualityTier.High,
            "ultra" or "3" => GlassQualityTier.Ultra,
            _ => fallback,
        };
    }

    /// <summary>Formats a <see cref="GlassQualityTier"/> into its canonical <c>refii.toml</c> token.</summary>
    public static string ToToken(GlassQualityTier tier) => tier switch
    {
        GlassQualityTier.Low => "low",
        GlassQualityTier.Balanced => "balanced",
        GlassQualityTier.High => "high",
        GlassQualityTier.Ultra => "ultra",
        _ => "balanced",
    };

    /// <summary>Resolves the effective glass quality tier from parsed config values and renderer capability.</summary>
    public static GlassQualityTier ResolveFromValues(
        IReadOnlyDictionary<string, string>? values,
        bool isMobileRenderer = false)
    {
        GlassQualityTier fallback = isMobileRenderer ? GlassQualityTier.Low : GlassQualityTier.Balanced;
        return values is not null && values.TryGetValue(CVarName, out string? raw) && raw.Length != 0
            ? Parse(raw, fallback)
            : fallback;
    }

    /// <summary>
    /// Ensures <see cref="GlobalShaderParam"/> matches the active <c>glass_quality</c> setting
    /// and hooks live <see cref="Engine_RefiiConfig.OnConfigChanged"/> updates once.
    /// </summary>
    public static void EnsureSynced()
    {
        if (Engine_AppRoot.IsTestHost)
        {
            return;
        }

        lock (StateGate)
        {
            if (!_initialized)
            {
                _initialized = true;
                Engine_RefiiConfig.OnConfigChanged += static (name, _) =>
                {
                    if (string.Equals(name, CVarName, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(name, Refii.Launcher.Core.GraphicsPresets.Key, StringComparison.OrdinalIgnoreCase))
                    {
                        Volatile.Write(ref _checkedGeneration, int.MinValue);
                        SyncNow();
                    }
                };
            }
        }

        SyncNow();
    }

    private static void SyncNow()
    {
        int gen = Engine_Switches.Generation;
        if (gen == Volatile.Read(ref _checkedGeneration))
        {
            return;
        }

        GlassQualityTier next;
        try
        {
            next = ResolveFromValues(Engine_RefiiConfig.Read(out _), Engine_Platform.IsMobileRenderer);
        }
        catch (Exception)
        {
            next = Engine_Platform.IsMobileRenderer ? GlassQualityTier.Low : GlassQualityTier.Balanced;
        }

        bool push;
        lock (StateGate)
        {
            bool firstPush = _checkedGeneration == int.MinValue;
            _checkedGeneration = gen;
            push = firstPush || next != _current;
            _current = next;
        }

        if (!push || Engine_RdHealth.IsDeviceLost)
        {
            return;
        }

        try
        {
            RenderingServer.GlobalShaderParameterSet(GlobalShaderParam, (int)next);
        }
        catch
        {
            // Ignore during early shutdown or headless host states without an active render server.
        }
    }

    /// <summary>
    /// Classifies whether a translucent (<c>0x80</c>) material represents architectural windows,
    /// laboratory glassware, potions, lamps, lenses, or ice rather than hair, clothing, plants,
    /// cobwebs, or fabric banners.
    /// </summary>
    public static bool IsGlassSurface(MdlMaterial? material, string? surfaceName, MdlInfo? info)
    {
        if (material is null || string.IsNullOrEmpty(material.Diffuse))
        {
            return false;
        }

        if (info is not null && (info.MeshKind is 1 or 4 || info.MovementMode != 0))
        {
            return false;
        }

        string diffuseLower = material.Diffuse.ToLowerInvariant();
        for (int i = 0; i < ExcludedDiffuseTokens.Length; i++)
        {
            if (diffuseLower.Contains(ExcludedDiffuseTokens[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        if (!string.IsNullOrEmpty(material.EnvironmentMap))
        {
            return true;
        }

        string surfaceLower = string.IsNullOrEmpty(surfaceName)
            ? string.Empty
            : surfaceName.ToLowerInvariant();
        for (int i = 0; i < GlassTokens.Length; i++)
        {
            string token = GlassTokens[i];
            if (diffuseLower.Contains(token, StringComparison.Ordinal) ||
                surfaceLower.Contains(token, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
