using System;
using System.Collections.Generic;
using Godot;
using Refii.Core;

namespace Refii.Level;

/// <summary>
/// `android_water_zenith_once`: the water's foam takes the zenith sky (dome_reflect straight up)
/// from its vertices through a flat varying instead of working it out on every foam pixel
/// (water.gdshader, FABLE_WATER_ZENITH_VERTEX). Off by default; read once per process.
/// </summary>
/// <remarks>
/// THE SAME PICTURE: the zenith's colour depends only on uniforms, so it is one value for the whole
/// frame; the vertex runs the same expression (the in-scatter table has no mips, so its fetch is
/// level 0 in either stage). Saves the dome's table fetch, exp2/log2, atan, asin and two overlay
/// fetches on each foam-band pixel; costs them once per water vertex and three flat varying
/// components on every water pixel. Whether that pays depends on the foam's screen share.
/// </remarks>
public static class Engine_WaterZenith
{
    /// <summary>The refii.toml setting.</summary>
    public const string Key = "android_water_zenith_once";

    /// <summary>The water shader's zenith vertex define.</summary>
    public const string Define = "FABLE_WATER_ZENITH_VERTEX";

    /// <summary>The water shader's low-quality define compiling out full-screen depth and screen copies.</summary>
    public const string LowQualityDefine = "FABLE_WATER_LOW";

    /// <summary>Whether the values ask for it; on when unset. Pure.</summary>
    public static bool Wanted(IReadOnlyDictionary<string, string> values) => Engine_RefiiConfig.Bool(values, Key, true);

    /// <summary>The water shader's text with the zenith vertex define. Pure.</summary>
    public static string Compose(string code) => Compose(code, zenithOnce: true, lowQuality: false);

    /// <summary>Composes the water shader text with optional zenith-vertex and low-quality defines. Pure.</summary>
    public static string Compose(string code, bool zenithOnce, bool lowQuality)
    {
        string result = code;
        if (zenithOnce)
        {
            result = Refii.Fx.Engine_FxDepthReads.Compose(result, Define);
        }

        if (lowQuality)
        {
            result = Refii.Fx.Engine_FxDepthReads.Compose(result, LowQualityDefine);
        }

        return result;
    }

    private static readonly Lazy<bool> Chosen = new(() =>
    {
        if (Engine_AppRoot.IsTestHost)
        {
            return false;
        }

        try
        {
            return Wanted(Engine_RefiiConfig.Read(out _));
        }
        catch (Exception)
        {
            return true;
        }
    }, System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly object Gate = new();
    private static Shader? _builtStandard;
    private static Shader? _builtLow;

    /// <summary>
    /// The water shader at <paramref name="path"/>, selecting the cached standard or
    /// <see cref="LowQualityDefine"/> build while honouring <see cref="Key"/>. Null when the file
    /// does not load.
    /// </summary>
    public static Shader? Load(string path, bool lowQuality = false)
    {
        Shader? file = GD.Load<Shader>(path);
        bool zenithOnce = Chosen.Value;
        if (file is null || (!zenithOnce && !lowQuality))
        {
            return file;
        }

        lock (Gate)
        {
            ref Shader? slot = ref (lowQuality ? ref _builtLow : ref _builtStandard);
            return slot ??= new Shader { Code = Compose(file.Code, zenithOnce, lowQuality) };
        }
    }
}
