using System;
using System.Threading;
using Refii.Core;

namespace Refii.Lighting;

/// <summary>
/// `android_lean_modern` (default on under the Mobile renderer or `ultra_low`): under the modern lighting
/// model, keeps the classic model's particle reach (simulation frozen past 50 m, not 200 m), its distance
/// fade (the FX system's and the game-fed groups' and trails'), its particle light cutoff and no default
/// halo per particle light, and draws entities without batches.
/// </summary>
public static class Engine_LeanModern
{
    public const string Key = "android_lean_modern";

    /// <summary>refii.toml's lamp reach under lean modern, a multiple of the shipped reach.</summary>
    public const string LampReachKey = "android_lean_modern_lamp_reach";

    /// <summary>refii.toml's share of a lamp's fade distance it fades over under lean modern; 0 is the modern model's.</summary>
    public const string LampFadeKey = "android_lean_modern_lamp_fade";

    /// <summary>The shipped reach: 1.5 x 0.667.</summary>
    public const float DefaultLampReach = 1.0f;

    public const float MinLampReach = 0.5f;

    /// <summary>The modern model's own reach.</summary>
    public const float MaxLampReach = 1.5f;

    private static readonly Lazy<bool> _fx = new(Read, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>Whether particles keep the classic reach and fade under modern lighting; read once.</summary>
    public static bool Fx => _fx.Value;

    /// <summary>
    /// Whether game-fed particle groups and trails drop the GPU distance fade (Engine_ClassicParticles):
    /// the modern model's own shaders only, and not under <see cref="Fx"/>, which keeps fable's fade.
    /// </summary>
    public static bool ParticleFadeOff(bool classicActive, bool modernModel) => ParticleFadeOff(classicActive, modernModel, Fx);

    /// <summary><see cref="ParticleFadeOff(bool, bool)"/> with the setting given. Pure.</summary>
    public static bool ParticleFadeOff(bool classicActive, bool modernModel, bool leanFx) => !classicActive && modernModel && !leanFx;

    // ---- The lamps -------------------------------------------------------------------------

    /// <summary>Whether this process's lamps take the lean reach and fade: the modern model with lean modern active.</summary>
    public static bool LampsLean => Fx && Engine_LightingFrame.ModernModel;

    /// <summary>
    /// The modern model's reach multiplier for placed lamps and effect lights: <paramref name="modernReach"/>
    /// (Engine_LevelLights.ModernBaseReachScale) when off, the setting under lean modern.
    /// </summary>
    public static float LampReach(float modernReach) =>
        LampsLean ? LampReach(true, LampReachSetting, modernReach) : modernReach;

    /// <summary><see cref="LampReach(float)"/> with the state given. Pure.</summary>
    public static float LampReach(bool lean, float setting, float modernReach) => lean ? setting : modernReach;

    /// <summary>
    /// What a lamp's shadow bake range is lifted by so a bake covers the modern model's own reach
    /// whatever the setting (Engine_LevelLights.ComputeMaxBakeRange): a bake made at a short reach would
    /// otherwise darken a lamp past it once the reach is raised.
    /// </summary>
    public static float BakeReachLift(bool modernModel, float modernReach) =>
        Fx && modernModel ? BakeReachLift(true, LampReachSetting, modernReach) : 1f;

    /// <summary><see cref="BakeReachLift(bool, float)"/> with the state given. Pure.</summary>
    public static float BakeReachLift(bool lean, float setting, float modernReach) =>
        lean && setting > 0f ? MathF.Max(1f, modernReach / setting) : 1f;

    /// <summary>
    /// A modern lamp's fade cutoff (Engine_LevelLights.ApplyDistanceFade): one it states is shortened by
    /// the reach's share of the modern reach (its x2 is there for the same reason as the reach's x1.5);
    /// the view distance a lamp with none fades at is left.
    /// </summary>
    public static float LampFadeCutoff(float cutoff, bool authored) =>
        LampsLean
            ? LampFadeCutoff(true, LampReachSetting, Engine_LevelLights.ModernBaseReachScale, cutoff, authored)
            : cutoff;

    /// <summary><see cref="LampFadeCutoff(float, bool)"/> with the state given. Pure.</summary>
    public static float LampFadeCutoff(bool lean, float setting, float modernReach, float cutoff, bool authored) =>
        lean && authored && modernReach > 0f ? cutoff * (setting / modernReach) : cutoff;

    /// <summary>A modern lamp's fade length: <see cref="LampFadeKey"/>'s share of the cutoff when set, else as given.</summary>
    public static float LampFadeRamp(float cutoff, float ramp) =>
        LampsLean ? LampFadeRamp(true, LampFadeSetting, cutoff, ramp) : ramp;

    /// <summary><see cref="LampFadeRamp(float, float)"/> with the state given. Pure.</summary>
    public static float LampFadeRamp(bool lean, float share, float cutoff, float ramp) =>
        lean && share > 0f ? MathF.Max(cutoff * share, 0.01f) : ramp;

    /// <summary>The reach setting, clamped to <see cref="MinLampReach"/>..<see cref="MaxLampReach"/>. Pure.</summary>
    public static float ClampReach(float value) =>
        float.IsFinite(value) ? Math.Clamp(value, MinLampReach, MaxLampReach) : DefaultLampReach;

    /// <summary>The fade share setting: 0 (the modern model's), or 0.05..1. Pure.</summary>
    public static float ClampFade(float value) =>
        !float.IsFinite(value) || value <= 0f ? 0f : Math.Clamp(value, 0.05f, 1f);

    private sealed record LampSettings(int Generation, float Reach, float Fade);

    private static volatile LampSettings? _lampSettings;

    private static float LampReachSetting => GetSettings().Reach;

    private static float LampFadeSetting => GetSettings().Fade;

    /// <summary>Re-reads both lamp settings atomically when the config generation changes.</summary>
    private static LampSettings GetSettings()
    {
        int generation = Engine_Switches.Generation;
        if (_lampSettings is { } cached && cached.Generation == generation)
        {
            return cached;
        }

        float reach = DefaultLampReach;
        float fade = 0f;
        try
        {
            var values = Engine_RefiiConfig.Read(out _);
            reach = ClampReach(Engine_RefiiConfig.Float(values, LampReachKey, DefaultLampReach));
            fade = ClampFade(Engine_RefiiConfig.Float(values, LampFadeKey, 0f));
        }
        catch (Exception)
        {
            reach = DefaultLampReach;
            fade = 0f;
        }

        // Read can bump the generation itself when it re-parses the file: stamp after it.
        var fresh = new LampSettings(Engine_Switches.Generation, reach, fade);
        _lampSettings = fresh;
        return fresh;
    }

    private static bool Read()
    {
        if (Engine_AppRoot.IsTestHost)
        {
            return false;
        }

        bool defaultOn = Engine_Platform.IsMobileRenderer || Refii.Models.Engine_ShaderVariant.UltraLow;
        try
        {
            return Engine_RefiiConfig.Bool(Engine_RefiiConfig.Read(out _), Key, defaultOn);
        }
        catch (Exception)
        {
            return defaultOn;
        }
    }
}
