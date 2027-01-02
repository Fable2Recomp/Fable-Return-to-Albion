using System;
using System.IO;
using System.Linq;
using GdUnit4;
using Refii.Launcher.Core;
using Refii.Level;
using Refii.Lighting;
using Refii.Models;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// Same-picture pixel and pass trims (<c>lite_fog_trims</c>, <c>lite_fable_ambient_off</c>,
/// <c>android_water_zenith_once</c>, <c>sky_dome_globals</c>, and <c>foliage_own_cells</c>) and
/// <c>lite_flat_swaying_plants</c>, checking their defaults, naming, preset omissions, and shader defines.
/// </summary>
[TestSuite]
public sealed class FogWaterSkyTests
{
    private const string PropLite = "res://src/Engine/material/lite/standard_material_lite.gdshader";
    private const string PropModern = "res://src/Engine/material/lite/modern/standard_material_lite.gdshader";
    private const string WaterPath = "res://src/Engine/level/water/water.gdshader";

    private static readonly string[] Keys =
    {
        Engine_FogTrims.Key, Engine_FableAmbientOff.Key, Engine_WaterZenith.Key, Engine_SkyGlobals.Key,
        Engine_LevelProps.FoliageOwnCellsKey, Engine_FlatCutouts.SwayingKey,
    };

    private static string File(string resPath) => RepoSourceHelper.ReadGodotFile(resPath);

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
    public void EachKeyHasExpectedDefaultAPlayersNameAndLosslessOnesAreOmittedFromPresets()
    {
        foreach (string key in Keys)
        {
            RuntimeCVarDefinition? row = RuntimeCVarsGodot.Definitions.SingleOrDefault(d => d.Name == key);
            AssertThat(row).OverrideFailureMessage(key + " not registered").IsNotNull();
            bool expectedDefaultOn = key == Engine_FogTrims.Key || key == Engine_FableAmbientOff.Key ||
                key == Engine_WaterZenith.Key || key == Engine_SkyGlobals.Key;
            AssertThat(row!.DefaultValue).IsEqual(expectedDefaultOn ? "true" : "false");
            AssertThat(SettingMetadata.HasExplicit(key)).OverrideFailureMessage(key + " has no name").IsTrue();
            if (key == Engine_FlatCutouts.SwayingKey)
            {
                // Lossy shading shortcut: intentionally enabled only on ForwardUltraLow.
                continue;
            }
            foreach (string preset in GraphicsPresets.Order)
            {
                AssertThat(GraphicsPresets.Values(preset, SettingMetadata.MobilePhone)!.ContainsKey(key)).OverrideFailureMessage(key + " in " + preset).IsFalse();
                AssertThat(GraphicsPresets.Values(preset, SettingMetadata.DesktopForwardPlus)!.ContainsKey(key)).OverrideFailureMessage(key + " in " + preset).IsFalse();
            }
        }

        // The start-only ones say so in the agreed words; the undergrowth one applies at a loading screen.
        SettingMetadata.CapabilitiesOverride = SettingMetadata.MobilePhone;
        try
        {
            foreach (string key in Keys.Where(k => k != Engine_LevelProps.FoliageOwnCellsKey))
            {
                AssertThat(SettingMetadata.About(key)).EndsWith("Applies the next time you start the game.");
            }

            AssertThat(SettingMetadata.About(Engine_LevelProps.FoliageOwnCellsKey)).EndsWith("Applies at the next loading screen.");
        }
        finally
        {
            SettingMetadata.CapabilitiesOverride = null;
        }
    }

    [TestCase]
    public void FogTrimDefinesFollowWhatIsFixed()
    {
        AssertThat(Engine_FogTrims.DefinesFor(false, false, true, false, 1f)).IsEmpty();
        // Fable model, outdoor scale 1: both remaining trims.
        AssertThat(Engine_FogTrims.DefinesFor(true, false, true, false, 1f)).IsEqual(new[]
            { Engine_FogTrims.NoVolumetricCancelDefine, Engine_FogTrims.UnitScaleDefine });
        // Another scale keeps the scale read.
        AssertThat(Engine_FogTrims.DefinesFor(true, false, true, false, 0.5f)).IsEqual(new[]
            { Engine_FogTrims.NoVolumetricCancelDefine });
        // Modern model: never the scale (interiors scale their fog); the cancel only while near fog is kept on Mobile.
        AssertThat(Engine_FogTrims.DefinesFor(true, true, true, false, 1f)).IsEqual(new[]
            { Engine_FogTrims.NoVolumetricCancelDefine });
        AssertThat(Engine_FogTrims.DefinesFor(true, true, false, false, 1f)).IsEmpty();
        AssertThat(Engine_FogTrims.DefinesFor(true, true, true, true, 1f)).IsEmpty();
    }

    [TestCase]
    public void FogTrimsRemoveTheirTermsAndNothingElse()
    {
        string plain = Lite(PropLite);
        AssertThat(plain).Contains("* mat3(inv_view);");
        AssertThat(plain).NotContains("world_ray");
        AssertThat(plain).Contains("fable_volumetric_fog_end * vol_dist");
        AssertThat(plain).Contains("float fog_scale = fable_interior_fog;");

        string trimmed = Lite(PropLite, Engine_FogTrims.NoVolumetricCancelDefine, Engine_FogTrims.UnitScaleDefine);
        AssertThat(trimmed).NotContains("world_ray");
        AssertThat(trimmed).Contains("* mat3(inv_view);");
        AssertThat(trimmed).NotContains("fable_volumetric_fog_end * vol_dist");
        AssertThat(trimmed).NotContains("float fog_scale = fable_interior_fog;");
        AssertThat(trimmed).Contains("const float fog_scale = 1.0;");

        // Full builds ignore FABLE_LITE_FOG_* trims cleanly.
        string fullPath = Engine_ShaderVariant.FullPathOf(PropLite);
        string full = File(fullPath);
        static string Code(string text) => string.Join('\n', text.Split('\n').Where(l => !l.TrimStart().StartsWith("#define FABLE_LITE_FOG_", StringComparison.Ordinal)));
        AssertThat(Code(Pre(Engine_ShaderVariant.WithExtraDefines(full, new[] { Engine_FogTrims.UnitScaleDefine }), fullPath)))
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
        AssertThat(stage).Contains("private static StandardMaterial3D Plain() => new()");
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

    [TestCase]
    public void AtmosphereMatchesSkySunAxisAndAerialPerspective()
    {
        const string atmosPath = "res://src/Engine/level/environment/fable_atmosphere.gdshaderinc";
        string atmos = File(atmosPath);
        AssertThat(atmos).NotContains("vec3(-atmos_sun.x");
        AssertThat(atmos).Contains("vec3(atmos_sun.x, atmos_sun.z, atmos_sun.y)");
        AssertThat(atmos).Contains("global uniform vec3 fable_sky_beta_rayleigh;");
        AssertThat(atmos).Contains("global uniform vec3 fable_sky_beta_mie;");

        var clearMarket = new SkyTheme
        {
            HasNearFog = true,
            HasFarFog = true,
            HasNearDistance = true, NearDistance = 26f,
            HasNearDensity = true, NearDensity = 0.13f,
            HasFarDistance = true, FarDistance = 2000f,
            HasFarDensity = true, FarDensity = 0.28f,
            HasFoggingStart = true, FoggingStart = 18.8f,
            HasCloseFogMaxDistance = true, CloseFogMaxDistance = 1f,
        };
        AtmosphereState clearState = Engine_SkyAtmosphere.Compute(
            Engine_SkyAtmosphere.FromFrame(Engine_SkyFrame.Evaluate(clearMarket, 0.5f), clearMarket));
        AssertThat(Engine_SkyEnvironment.ComputeAerialPerspectiveStrength(clearState, modernModel: false, hasSky: true))
            .IsEqualApprox(0f, 1e-5f);
        AssertThat(Engine_SkyEnvironment.ComputeAerialPerspectiveStrength(clearState, modernModel: true, hasSky: false))
            .IsEqualApprox(0f, 1e-5f);
        AssertThat(Engine_SkyEnvironment.ComputeAerialPerspectiveStrength(clearState, modernModel: true, hasSky: true))
            .IsEqualApprox(1.0f, 1e-5f);

        var heavySwamp = new SkyTheme
        {
            HasNearFog = true,
            HasFarFog = true,
            HasNearDistance = true, NearDistance = 15f,
            HasNearDensity = true, NearDensity = 1.6f,
            HasFarDistance = true, FarDistance = 85f,
            HasFarDensity = true, FarDensity = 3.5f,
            HasFoggingStart = true, FoggingStart = 0f,
            HasCloseFogMaxDistance = true, CloseFogMaxDistance = 40f,
            Rayleigh = 1.2f,
            Mie = 2.0f,
        };
        AtmosphereState swampState = Engine_SkyAtmosphere.Compute(
            Engine_SkyAtmosphere.FromFrame(Engine_SkyFrame.Evaluate(heavySwamp, 0.5f), heavySwamp));
        float swampStrength = Engine_SkyEnvironment.ComputeAerialPerspectiveStrength(
            swampState, modernModel: true, hasSky: true);
        AssertThat(swampStrength).IsGreaterEqual(0.249f);
        AssertThat(swampStrength).IsLessEqual(0.30f);
    }

    [TestCase]
    public void PostFxAndCelestialPipelineInvariants()
    {
        string atmos = File("res://src/Engine/level/environment/fable_atmosphere.gdshaderinc");
        AssertThat(atmos).Contains("if (atmos_range.w > 0.0)");
        AssertThat(atmos).Contains("smoothstep(0.32, 0.78, atm_depth)");

        string overlay = File("res://src/Engine/level/environment/celestial/celestial_overlay.gdshader");
        AssertThat(overlay).Contains("global uniform float fable_emission_boost = 1.0;");
        AssertThat(overlay).Contains("mix(1.0, max(fable_emission_boost, 1.0), 0.45)");

        string celestialCs = File("res://src/Engine/level/environment/celestial/Engine_CelestialElements.cs");
        AssertThat(celestialCs).Contains("isClassic ? 1.0f : 4.5f");
        AssertThat(celestialCs).Contains("isClassic ? 1.0f : 2.2f");

        string layers = File("res://src/Engine/Lighting/Engine_PostFxEffect.Layers.cs");
        AssertThat(layers).Contains("_ = TryBuild(HighlightCompositeShaderPath");
        AssertThat(layers).Contains("float haloBoost = 1.0f;");
    }
}
