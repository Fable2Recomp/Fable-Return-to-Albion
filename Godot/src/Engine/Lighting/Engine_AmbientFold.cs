using System;
using System.Collections.Generic;
using Godot;
using Refii.Core;

namespace Refii.Lighting;

/// <summary>
/// <c>lite_fable_ambient_off</c>: under the Fable lighting model (Fable 2), compiles Fable-model
/// lite surface shaders with <c>ambient_light_disabled</c> so Godot skips its unused ambient loop.
/// </summary>
public static class Engine_FableAmbientOff
{
    public const string Key = "lite_fable_ambient_off";

    public static bool Wanted(IReadOnlyDictionary<string, string> values) => Engine_RefiiConfig.Bool(values, Key, true);

    public static bool ChosenFor(bool enabledOrLite, bool wanted, bool modernModel, bool fable2) =>
        enabledOrLite && wanted && !modernModel && fable2;

    public static bool Applies(bool on, bool modernModel, bool modernBuild) => on && !modernModel && !modernBuild;

    public static string Compose(string code, bool on, bool modernModel, bool modernBuild) =>
        Applies(on, modernModel, modernBuild)
            ? Refii.Models.Engine_ShaderSpecialisation.WithRenderMode(code, Engine_ModernAmbientFold.RenderModeWord)
            : code;

    public static bool AddsAmbient(Godot.Environment.AmbientSource source, Color colour, float energy, Color background) =>
        source switch
        {
            Godot.Environment.AmbientSource.Disabled => false,
            Godot.Environment.AmbientSource.Bg => background.R > 0f || background.G > 0f || background.B > 0f,
            Godot.Environment.AmbientSource.Sky => energy > 0f,
            _ => energy > 0f && (colour.R > 0f || colour.G > 0f || colour.B > 0f),
        };

    private static bool _warned;

    public static void Watch(Godot.Environment environment)
    {
        if (_warned || !On || !AddsAmbient(environment.AmbientLightSource, environment.AmbientLightColor,
                environment.AmbientLightEnergy, environment.BackgroundColor))
        {
            return;
        }

        _warned = true;
        GD.Print($"[shader] {Key}: the level's environment adds ambient ({environment.AmbientLightSource}, "
            + $"energy {environment.AmbientLightEnergy:0.###}); lite surfaces draw without it here");
    }

    private static readonly Lazy<bool> Chosen = new(() =>
    {
        if (Engine_AppRoot.IsTestHost)
        {
            return false;
        }

        try
        {
            return ChosenFor(Refii.Models.Engine_ShaderVariant.Lite, Wanted(Engine_RefiiConfig.Read(out _)),
                Engine_LightingFrame.ModernModel, Engine_Title.Active == Engine_Title.Fable2);
        }
        catch (Exception)
        {
            return false;
        }
    }, System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);

    public static bool On => Chosen.Value;
}

/// <summary>
/// <c>android_modern_ambient_fold</c>: under the Modern lighting model, compiles
/// <c>ambient_light_disabled</c> into modern lite surface builds and folds Godot's ambient term in
/// the fragment body via <c>fable_godot_ambient</c>.
/// </summary>
public static class Engine_ModernAmbientFold
{
    public const string Key = "android_modern_ambient_fold";
    public const string Define = "FABLE_LITE_AMBIENT_FOLD";
    public const string RenderModeWord = "ambient_light_disabled";
    public const string GlobalName = "fable_godot_ambient";

    private static StringName? _global;

    public static bool Wanted(IReadOnlyDictionary<string, string> values) => Engine_RefiiConfig.Bool(values, Key, false);

    private static readonly Lazy<bool> Chosen = new(() =>
    {
        if (Engine_AppRoot.IsTestHost || !Refii.Models.Engine_ShaderVariant.Lite)
        {
            return false;
        }

        try
        {
            return Wanted(Engine_RefiiConfig.Read(out _));
        }
        catch (Exception)
        {
            return false;
        }
    }, System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);

    public static bool On => Chosen.Value;

    public static Vector3 Ambient(Godot.Environment.AmbientSource source, Color colour, float energy)
    {
        if (source != Godot.Environment.AmbientSource.Color)
        {
            return Vector3.Zero;
        }

        Color linear = colour.SrgbToLinear();
        return new Vector3(linear.R * energy, linear.G * energy, linear.B * energy);
    }

    public static void Publish(Godot.Environment environment)
    {
        if (!On && !Refii.Models.Engine_FlatLeaves.On && !Refii.Models.Engine_FlatCutouts.On &&
            !Refii.Models.Engine_FlatCutouts.SwayingOn)
        {
            return;
        }

        RenderingServer.GlobalShaderParameterSet(_global ??= GlobalName,
            Ambient(environment.AmbientLightSource, environment.AmbientLightColor, environment.AmbientLightEnergy));
    }
}
