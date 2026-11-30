using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using GdUnit4;
using Refii.AndroidRuntime;
using Refii.Launcher.Core;
using Refii.Level;
using Refii.Lighting;
using Refii.Models;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// The same-picture pixel and pass trims (2026-11-16): `lite_fog_trims`, `lite_fable_ambient_off`,
/// `android_water_zenith_once`, `sky_dome_globals` and `foliage_own_cells`, and the picture-changing
/// `lite_flat_swaying_plants`, each off by default and in no preset, but `lite_fog_trims`, which every preset
/// takes since revision 22, and `lite_fable_ambient_off`, since 24.
/// </summary>
[TestSuite]
public sealed class AndroidFogWaterSkyTests
{
    private const string PropLite = "res://src/Engine/material/lite/standard_material_lite.gdshader";
    private const string PropModern = "res://src/Engine/material/lite/modern/standard_material_lite.gdshader";
    private const string WaterPath = "res://src/Engine/level/water/water.gdshader";

    private static readonly string[] Keys =
    {
        Engine_FogTrims.Key, Engine_FableAmbientOff.Key, Engine_WaterZenith.Key, Engine_SkyGlobals.Key,
        Engine_LevelProps.FoliageOwnCellsKey, Engine_FlatCutouts.SwayingKey,
    };

    private static string File(string resPath, [CallerFilePath] string source = "") =>
        System.IO.File.ReadAllText(Path.GetFullPath(Path.Combine(
            Path.GetDirectoryName(source)!, "../..", resPath["res://".Length..]))).Replace("\r\n", "\n");

    private static string? Include(string resPath)
    {
        try
        {
            return File(resPath);
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static string Pre(string code, string path) => Engine_ShaderCeilingSource.Preprocess(code, path, Include);

    /// <summary>A lite prop build with the given extra defines, preprocessed.</summary>
    private static string Lite(string litePath, params string[] extra) =>
        Pre(Engine_ShaderVariant.WithExtraDefines(
            Engine_ShaderVariant.Compose(File(Engine_ShaderVariant.FullPathOf(litePath)), litePath, true, true, true),
            extra), litePath);

    [TestCase]
    public void EachKeyIsOffWithAPlayersNameAndInNoPreset()
    {
        foreach (string key in Keys)
        {
            RuntimeCVarDefinition? row = RuntimeCVarsGodot.Definitions.SingleOrDefault(d => d.Name == key);
            AssertThat(row).OverrideFailureMessage(key + " not registered").IsNotNull();
            AssertThat(row!.DefaultValue).IsEqual("false");
            AssertThat(AndroidSettingNames.Keys.Contains(key)).OverrideFailureMessage(key + " has no name").IsTrue();
            foreach (string preset in new[] { GraphicsPresets.Low, GraphicsPresets.Medium, GraphicsPresets.High, GraphicsPresets.Ultra })
            {
                // The fog trims are in every preset (revision 22), the fable model's ambient left out too (24); the
                // rest in none yet.
                if (key == Engine_FogTrims.Key || key == Engine_FableAmbientOff.Key)
                {
                    AssertThat(GraphicsPresets.Values(preset)![key]).OverrideFailureMessage(key + " in " + preset).IsEqual("true");
                }
                else
                {
                    AssertThat(GraphicsPresets.Values(preset)!.ContainsKey(key)).OverrideFailureMessage(key + " in " + preset).IsFalse();
                }
            }
        }

        // The start-only ones say so in the agreed words; the undergrowth one applies at a loading screen.
        bool offered = GraphicsPresets.Offered;
        try
        {
            GraphicsPresets.Offered = true;
            foreach (string key in Keys.Where(k => k != Engine_LevelProps.FoliageOwnCellsKey))
            {
                AssertThat(AndroidSettingNames.About(key)).EndsWith("Applies the next time you start the game.");
            }

            AssertThat(AndroidSettingNames.About(Engine_LevelProps.FoliageOwnCellsKey)).EndsWith("Applies at the next loading screen.");
        }
        finally
        {
            GraphicsPresets.Offered = offered;
        }
    }

    [TestCase]
    public void FogTrimDefinesFollowWhatIsFixed()
    {
        AssertThat(Engine_FogTrims.DefinesFor(false, false, true, false, 1f)).IsEmpty();
        // Fable model, outdoor scale 1: all three.
        AssertThat(Engine_FogTrims.DefinesFor(true, false, true, false, 1f)).IsEqual(new[]
            { Engine_FogTrims.SunViewDefine, Engine_FogTrims.NoVolumetricCancelDefine, Engine_FogTrims.UnitScaleDefine });
        // Another scale keeps the scale read.
        AssertThat(Engine_FogTrims.DefinesFor(true, false, true, false, 0.5f)).IsEqual(new[]
            { Engine_FogTrims.SunViewDefine, Engine_FogTrims.NoVolumetricCancelDefine });
        // Modern model: never the scale (interiors scale their fog); the cancel only while near fog is kept on Mobile.
        AssertThat(Engine_FogTrims.DefinesFor(true, true, true, false, 1f)).IsEqual(new[]
            { Engine_FogTrims.SunViewDefine, Engine_FogTrims.NoVolumetricCancelDefine });
        AssertThat(Engine_FogTrims.DefinesFor(true, true, false, false, 1f)).IsEqual(new[] { Engine_FogTrims.SunViewDefine });
        AssertThat(Engine_FogTrims.DefinesFor(true, true, true, true, 1f)).IsEqual(new[] { Engine_FogTrims.SunViewDefine });
    }

    [TestCase]
    public void FogTrimsRemoveTheirTermsAndNothingElse()
    {
        string plain = Lite(PropLite);
        AssertThat(plain).Contains("* mat3(inv_view);");
        AssertThat(plain).NotContains("world_ray");
        AssertThat(plain).Contains("fable_volumetric_fog_end * vol_dist");
        AssertThat(plain).Contains("float fog_scale = fable_interior_fog;");

        string trimmed = Lite(PropLite, Engine_FogTrims.SunViewDefine, Engine_FogTrims.NoVolumetricCancelDefine, Engine_FogTrims.UnitScaleDefine);
        AssertThat(trimmed).NotContains("world_ray");
        AssertThat(trimmed).Contains("* mat3(inv_view);");
        AssertThat(trimmed).NotContains("fable_volumetric_fog_end * vol_dist");
        AssertThat(trimmed).NotContains("float fog_scale = fable_interior_fog;");
        AssertThat(trimmed).Contains("const float fog_scale = 1.0;");

        // Full builds ignore FABLE_LITE_FOG_* trims cleanly.
        string fullPath = Engine_ShaderVariant.FullPathOf(PropLite);
        string full = File(fullPath);
        static string Code(string text) => string.Join('\n', text.Split('\n').Where(l => !l.TrimStart().StartsWith("#define FABLE_LITE_FOG_", StringComparison.Ordinal)));
        AssertThat(Code(Pre(Engine_ShaderVariant.WithExtraDefines(full, new[] { Engine_FogTrims.SunViewDefine, Engine_FogTrims.UnitScaleDefine }), fullPath)))
            .IsEqual(Code(Pre(full, fullPath)));
    }

    [TestCase]
    public void AmbientWordOnlyOnFableBuildsUnderTheFableModel()
    {
        AssertThat(Engine_FableAmbientOff.Applies(true, false, false)).IsTrue();
        AssertThat(Engine_FableAmbientOff.Applies(false, false, false)).IsFalse();
        AssertThat(Engine_FableAmbientOff.Applies(true, true, false)).IsFalse();
        AssertThat(Engine_FableAmbientOff.Applies(true, false, true)).IsFalse();

        string fable = Engine_ShaderVariant.Compose(File(Engine_ShaderVariant.FullPathOf(PropLite)), PropLite, true, true, true);
        string worded = Engine_FableAmbientOff.Compose(fable, true, false, Engine_ShaderVariant.FoldsAmbient(PropLite));
        AssertThat(worded.Replace(", ambient_light_disabled;", ";", StringComparison.Ordinal)).IsEqual(fable);
        AssertThat(worded).Contains(", ambient_light_disabled;");

        string modern = Engine_ShaderVariant.Compose(File(Engine_ShaderVariant.FullPathOf(PropModern)), PropModern, true, true, true);
        AssertThat(Engine_FableAmbientOff.Compose(modern, true, false, Engine_ShaderVariant.FoldsAmbient(PropModern))).IsEqual(modern);
    }

    [TestCase]
    public void AmbientWordOnlyOnAPhoneUnderTheFableModelInFable2()
    {
        AssertThat(Engine_FableAmbientOff.ChosenFor(true, true, false, true)).IsTrue();
        AssertThat(Engine_FableAmbientOff.ChosenFor(false, true, false, true)).IsFalse();
        AssertThat(Engine_FableAmbientOff.ChosenFor(true, false, false, true)).IsFalse();
        AssertThat(Engine_FableAmbientOff.ChosenFor(true, true, true, true)).IsFalse();
        AssertThat(Engine_FableAmbientOff.ChosenFor(true, true, false, false)).IsFalse();
    }

    [TestCase]
    public void AmbientWatchKnowsWhichEnvironmentsAddAmbient()
    {
        var grey = new Godot.Color(0.3f, 0.3f, 0.3f);
        var black = new Godot.Color(0f, 0f, 0f, 0f);
        AssertThat(Engine_FableAmbientOff.AddsAmbient(Godot.Environment.AmbientSource.Disabled, grey, 1f, grey)).IsFalse();
        AssertThat(Engine_FableAmbientOff.AddsAmbient(Godot.Environment.AmbientSource.Color, grey, 1f, black)).IsTrue();
        AssertThat(Engine_FableAmbientOff.AddsAmbient(Godot.Environment.AmbientSource.Color, grey, 0f, black)).IsFalse();
        AssertThat(Engine_FableAmbientOff.AddsAmbient(Godot.Environment.AmbientSource.Color, black, 1f, black)).IsFalse();
        AssertThat(Engine_FableAmbientOff.AddsAmbient(Godot.Environment.AmbientSource.Sky, black, 1f, black)).IsTrue();
        AssertThat(Engine_FableAmbientOff.AddsAmbient(Godot.Environment.AmbientSource.Bg, grey, 1f, black)).IsFalse();
        AssertThat(Engine_FableAmbientOff.AddsAmbient(Godot.Environment.AmbientSource.Bg, black, 1f, grey)).IsTrue();
    }

    [TestCase]
    public void FigureStageDrawsNoLiteBuild()
    {
        // The stage's 0.3 grey ambient reaches only its own StandardMaterial3D overrides, set on every surface.
        string stage = File("res://src/Engine/ui/Engine_UiStageMaterial.cs");
        AssertThat(stage).Contains("var material = new StandardMaterial3D");
        AssertThat(stage).Contains("target.SetSurfaceOverrideMaterial(surface, material);");
        AssertThat(stage).Contains("for (int surface = 0; surface < mesh.GetSurfaceCount(); ++surface)");
    }

    [TestCase]
    public void WaterZenithMovesToTheVertexOnlyWithTheDefine()
    {
        string file = File(WaterPath);
        string plain = Pre(file, WaterPath);
        AssertThat(plain).Contains("dome_reflect(vec3(0.0, 1.0, 0.0))");
        AssertThat(plain).NotContains("v_zenith");

        string composed = Engine_WaterZenith.Compose(file);
        AssertThat(composed.Replace("#define " + Engine_WaterZenith.Define + "\n", string.Empty, StringComparison.Ordinal)).IsEqual(file);
        string lean = Pre(composed, WaterPath);
        AssertThat(lean).NotContains("dome_reflect(vec3(0.0, 1.0, 0.0))");
        AssertThat(lean).Contains("varying flat vec3 v_zenith;");
        AssertThat(lean).Contains("vec3 zen = v_zenith;");
    }

    [TestCase]
    public void SkyReadsGlobalsOnlyWithTheDefine()
    {
        string file = File(Engine_SkyEnvironment.ShaderPath);
        string plain = Pre(file, Engine_SkyEnvironment.ShaderPath);
        AssertThat(plain).Contains("uniform vec3 sun_engine");
        AssertThat(plain).NotContains(Engine_SkyGlobals.BetaRayleighGlobal);

        string globals = Pre(Engine_SkyGlobals.Compose(file), Engine_SkyEnvironment.ShaderPath);
        AssertThat(globals).NotContains("uniform vec3 sun_engine");
        AssertThat(globals).NotContains("uniform vec3 beta_rayleigh");
        AssertThat(globals).Contains("global uniform vec3 " + Engine_SkyGlobals.BetaRayleighGlobal + ";");
        AssertThat(globals).Contains("global uniform vec3 " + Engine_SkyGlobals.BetaMieGlobal + ";");
        AssertThat(globals).Contains("global uniform vec3 atmos_sun;");
        AssertThat(globals).Contains("uniform float horizon_distance");

        AssertThat(Engine_SkyGlobals.KeepsRefreshing(radianceKnownUnread: true)).IsFalse();
        AssertThat(Engine_SkyGlobals.KeepsRefreshing(radianceKnownUnread: false)).IsTrue();
    }

    [TestCase]
    public void UndergrowthKeepsItsCellsOnlyWhenAsked()
    {
        AssertThat(Engine_LevelProps.KeepsOwnCells(on: true, foliage: true)).IsTrue();
        AssertThat(Engine_LevelProps.KeepsOwnCells(on: false, foliage: true)).IsFalse();
        AssertThat(Engine_LevelProps.KeepsOwnCells(on: true, foliage: false)).IsFalse();
    }

    [TestCase]
    public void SwayingPlantsGoFlatOnlyOnTheWindBuilds()
    {
        const string wind = "res://src/Engine/material/lite/standard_material_wind_lite.gdshader";
        const string windModern = "res://src/Engine/material/lite/modern/standard_material_wind_lite_nospec.gdshader";
        AssertThat(Engine_FlatCutouts.IsWindBuild(wind)).IsTrue();
        AssertThat(Engine_FlatCutouts.IsWindBuild(windModern)).IsTrue();
        AssertThat(Engine_FlatCutouts.IsWindBuild(PropLite)).IsFalse();
        AssertThat(Engine_FlatCutouts.MarksSwaying(windModern, cutout: true, blended: false, grass: false, character: false, on: true)).IsTrue();
        AssertThat(Engine_FlatCutouts.MarksSwaying(windModern, cutout: false, blended: false, grass: true, character: false, on: true)).IsTrue();
        AssertThat(Engine_FlatCutouts.MarksSwaying(windModern, cutout: true, blended: false, grass: false, character: false, on: false)).IsFalse();
        AssertThat(Engine_FlatCutouts.MarksSwaying(windModern, cutout: true, blended: true, grass: false, character: false, on: true)).IsFalse();
        AssertThat(Engine_FlatCutouts.MarksSwaying(windModern, cutout: true, blended: false, grass: false, character: true, on: true)).IsFalse();
        AssertThat(Engine_FlatCutouts.MarksSwaying(windModern, cutout: false, blended: false, grass: false, character: false, on: true)).IsFalse();
        AssertThat(Engine_FlatCutouts.MarksSwaying(PropLite, cutout: true, blended: false, grass: false, character: false, on: true)).IsFalse();
        // lite_flat_cutouts alone still leaves the wind builds per pixel.
        AssertThat(Engine_FlatCutouts.Marks(windModern, cutout: true, blended: false, grass: false, character: false, on: true)).IsFalse();
    }
}
