namespace Refii.Tests.Launcher;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GdUnit4;
using Refii.AndroidRuntime;
using Refii.Launcher.Core;
using static GdUnit4.Assertions;

/// <summary>
/// Unified 5-tier <see cref="GraphicsPresets"/> verification parameterized across both
/// <see cref="SettingMetadata.DesktopForwardPlus"/> and <see cref="SettingMetadata.MobilePhone"/>:
/// apply/round-trip, Custom transitions, lossless-key exclusion, Look/upscaling independence,
/// first-install defaults, and Phase 1-2 preset/lever persistence regressions.
/// </summary>
[TestSuite]
public sealed class GraphicsPresetTests
{
    private static string DefaultOf(string key) => RuntimeCVarSet.DefaultOf(key);

    [AfterTest]
    public void RestorePlatform() => SettingMetadata.CapabilitiesOverride = null;

    [TestCase]
    public void AllFivePresetsApplyAndRoundTripAcrossBothProfiles()
    {
        foreach (SettingCapabilities profile in new[] { SettingMetadata.DesktopForwardPlus, SettingMetadata.MobilePhone })
        {
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string preset in GraphicsPresets.Order)
            {
                AssertThat(GraphicsPresets.Apply(preset, values, profile)).IsTrue();
                AssertThat(GraphicsPresets.Current(values, profile)).IsEqual(preset);
                AssertThat(values[GraphicsPresets.Key]).IsEqual(preset);
                AssertThat(values[GraphicsPresets.RevisionKey]).IsEqual(GraphicsPresets.Revision.ToString());
            }
        }
    }

    [TestCase]
    public void OnlyUltraOnTouchWarnsBeforeApplying()
    {
        SettingMetadata.CapabilitiesOverride = SettingMetadata.MobilePhone;
        AssertThat(GraphicsPresets.PickWarning(GraphicsPresets.UltraLow)).IsNull();
        AssertThat(GraphicsPresets.PickWarning(GraphicsPresets.Low)).IsNull();
        AssertThat(GraphicsPresets.PickWarning(GraphicsPresets.Balanced)).IsNull();
        AssertThat(GraphicsPresets.PickWarning(GraphicsPresets.High)).IsNull();
        AssertThat(GraphicsPresets.PickWarning(GraphicsPresets.Ultra)).IsNotNull();

        SettingMetadata.CapabilitiesOverride = SettingMetadata.DesktopForwardPlus;
        AssertThat(GraphicsPresets.PickWarning(GraphicsPresets.Ultra)).IsNull();
    }

    [TestCase]
    public void FiveTiersExistInOrderWithDistinctSummaries()
    {
        AssertThat(GraphicsPresets.Order).ContainsExactly(
            GraphicsPresets.UltraLow,
            GraphicsPresets.Low,
            GraphicsPresets.Balanced,
            GraphicsPresets.High,
            GraphicsPresets.Ultra);

        foreach (SettingCapabilities profile in new[] { SettingMetadata.DesktopForwardPlus, SettingMetadata.MobilePhone })
        {
            var summaries = GraphicsPresets.Order
                .Select(p => GraphicsPresets.Summary(p, profile))
                .ToList();
            AssertThat(summaries.Distinct().Count()).IsEqual(5);
        }

        AssertThat(GraphicsPresets.Label(GraphicsPresets.UltraLow)).IsEqual("Ultra Low");
        AssertThat(GraphicsPresets.Label(GraphicsPresets.Balanced)).IsEqual("Balanced");
        AssertThat(GraphicsPresets.Label(GraphicsPresets.Custom)).IsEqual("Custom");
    }

    [TestCase]
    public void ModifyingMemberTransitionsToCustomAndNonMemberPreservesPreset()
    {
        foreach (SettingCapabilities profile in new[] { SettingMetadata.MobilePhone, SettingMetadata.DesktopForwardPlus })
        {
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            AssertThat(GraphicsPresets.Apply(GraphicsPresets.High, values, profile)).IsTrue();
            AssertThat(GraphicsPresets.Current(values, profile)).IsEqual(GraphicsPresets.High);

            values["corpse_lifetime_seconds"] = "999";
            AssertThat(GraphicsPresets.Current(values, profile)).IsEqual(GraphicsPresets.Custom);

            values = new Dictionary<string, string>(StringComparer.Ordinal);
            GraphicsPresets.Apply(GraphicsPresets.Balanced, values, profile);
            values["bloom_scale"] = "0.25";
            AssertThat(GraphicsPresets.Current(values, profile)).IsEqual(GraphicsPresets.Balanced);
        }
    }

    [TestCase]
    public void ModelModifyingSdfgiAndRestoringReturnsBalancedOnDesktop()
    {
        SettingMetadata.CapabilitiesOverride = SettingMetadata.DesktopForwardPlus;
        var model = new RuntimeSettingsModel();
        AssertThat(model.ApplyGraphicsPreset(GraphicsPresets.Balanced)).IsTrue();
        AssertThat(model.CurrentGraphicsPreset()).IsEqual(GraphicsPresets.Balanced);
        AssertThat(model.CurrentLightingPreset()).IsEqual("balanced");

        model.Values["sdfgi_enabled"] = "true";
        AssertThat(model.RefreshGraphicsPreset("sdfgi_enabled")).IsTrue();
        AssertThat(model.CurrentGraphicsPreset()).IsEqual(GraphicsPresets.Custom);

        model.Values["sdfgi_enabled"] = "false";
        AssertThat(model.RefreshGraphicsPreset("sdfgi_enabled")).IsTrue();
        AssertThat(model.CurrentGraphicsPreset()).IsEqual(GraphicsPresets.Balanced);
    }

    [TestCase]
    public void ApplyingPresetsPreservesLookAndTextureUpscalingChoice()
    {
        SettingMetadata.CapabilitiesOverride = SettingMetadata.DesktopForwardPlus;
        var model = new RuntimeSettingsModel();
        model.Values["lighting_model"] = "modern";
        model.Values["modern_tone_curve"] = "all";
        model.Values["texture_upscaling_enabled"] = "false";
        model.Values["hdr_output"] = "true";
        model.Values["bloom_scale"] = "0.5";

        foreach (string preset in GraphicsPresets.Order)
        {
            model.ApplyGraphicsPreset(preset);
            AssertThat(model.CurrentLook()).IsEqual("modern_filmic");
            AssertThat(model.Values["texture_upscaling_enabled"]).IsEqual("false");
            AssertThat(model.Values["hdr_output"]).IsEqual("true");
            AssertThat(model.Values["bloom_scale"]).IsEqual("0.5");
        }
    }

    [TestCase]
    public void NumbersMatchByValueAndUnknownOrCustomWriteNothing()
    {
        var values = new Dictionary<string, string>(
            GraphicsPresets.Values(GraphicsPresets.Balanced, SettingMetadata.MobilePhone)!,
            StringComparer.Ordinal)
        {
            ["foliage_density"] = "0.7500",
            ["placed_light_shadows"] = "\"0\"",
        };
        AssertThat(GraphicsPresets.Current(values, SettingMetadata.MobilePhone)).IsEqual(GraphicsPresets.Balanced);

        var untouched = new Dictionary<string, string>(StringComparer.Ordinal) { ["render_scale_percent"] = "55" };
        AssertThat(GraphicsPresets.Writes(GraphicsPresets.Custom, untouched)).IsNull();
        AssertThat(GraphicsPresets.Writes("nope", untouched)).IsNull();
        AssertThat(GraphicsPresets.Apply(GraphicsPresets.Custom, untouched)).IsFalse();
        AssertThat(GraphicsPresets.Apply("nope", untouched)).IsFalse();
        AssertThat(untouched["render_scale_percent"]).IsEqual("55");
    }

    [TestCase]
    public void AllMembersExistInCVarSetAndContainNoLosslessKeysAcrossBothProfiles()
    {
        string[] losslessKeys =
        {
            "lite_bake_variants", "lite_material_folds", "lite_vegetation_folds",
            "lite_terrain_single_fetch", "lite_skip_black_lights", "lite_fold_fable_model",
            "lite_fog_trims", "lite_fable_ambient_off", "android_opaque_front_to_back",
            "android_sun_shadow_skip_beyond_fade", "android_sun_shadow_skip_facing_away",
            "android_lamp_skip_out_of_range", "android_displacement_in_view",
            "android_displacement_rect", "mesh_auto_lod_far",
            "stable_light_counts", "canvas_lean", "sky_radiance_lean",
            "android_pipeline_warmup", "android_guest_prime_core", "android_dotnet_gc",
            "android_loh_compaction", "anim_collapse_constant_tracks", "fx_prefetch_prepare",
            "android_render_thread",
            "entity_still_reconcile_scale", "fx_no_depth_reads",
            "tree_billboard_turn_degrees", "tree_far_reach",
        };

        foreach (SettingCapabilities profile in new[] { SettingMetadata.DesktopForwardPlus, SettingMetadata.MobilePhone })
        {
            IReadOnlyCollection<string> members = GraphicsPresets.MembersFor(profile);
            foreach (string key in members)
            {
                RuntimeCVarDefinition? def = RuntimeCVarSet.All.FirstOrDefault(d => d.Name == key);
                AssertThat(def).OverrideFailureMessage($"Missing CVar '{key}'").IsNotNull();
                AssertThat(def!.IsSupportedBy(profile))
                    .OverrideFailureMessage($"Preset member '{key}' unsupported on {profile}").IsTrue();
                AssertThat(SettingMetadata.Label(def!)).OverrideFailureMessage($"{key} has no UI label").IsNotNull();
                AssertThat(losslessKeys.Contains(key))
                    .OverrideFailureMessage($"Lossless key '{key}' leaked into preset members for {profile}").IsFalse();
            }

            foreach (string key in losslessKeys)
            {
                AssertThat(members.Contains(key)).OverrideFailureMessage($"{profile} still contains lossless key {key}").IsFalse();
            }

            AssertThat(members.Contains(Refii.Core.Engine_MemoryTier.LowRamModeKey)).IsFalse();
            AssertThat(members.Contains(Refii.Core.Engine_MemoryTier.LegacyLowRamModeKey)).IsFalse();
        }
    }

    [TestCase]
    public void FirstInstallDefaultUsesBalancedAndAdoptDefaultsAreIdempotent()
    {
        AssertThat(GraphicsPresets.DefaultPreset).IsEqual(GraphicsPresets.Balanced);

        string dir = Path.Combine(Refii.Tests.TestTemp.Root, "refii-preset-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string desktopPath = Path.Combine(dir, "desktop_refii.toml");
            SettingMetadata.CapabilitiesOverride = SettingMetadata.DesktopForwardPlus;
            AssertThat(RuntimeConfig.EnsureDefaults(desktopPath, out string error)).IsTrue();
            AssertThat(error).IsEmpty();

            SortedDictionary<string, string> read = RuntimeConfig.ReadValues(desktopPath);
            AssertThat(read[GraphicsPresets.Key]).IsEqual(GraphicsPresets.Balanced);
            AssertThat(GraphicsPresets.Current(read, SettingMetadata.DesktopForwardPlus)).IsEqual(GraphicsPresets.Balanced);
            AssertThat(read["render_scaler"]).IsEqual("bilinear");
            AssertThat(read["fsr_quality"]).IsEqual("custom");
            AssertThat(read["sdfgi_enabled"]).IsEqual("false");
            AssertThat(read["placed_shadow_limit"]).IsEqual("2");
            AssertThat(read["water_quality"]).IsEqual("balanced");
            AssertThat(read["fur_quality"]).IsEqual("balanced");
            AssertThat(read[Refii.Lighting.Engine_LeanModern.Key]).IsEqual("false");
            AssertThat(read.ContainsKey("omni_shadow_mode")).IsFalse();
            AssertThat(read.ContainsKey(GraphicsPresets.LegacyDesktopKey)).IsFalse();

            // Re-running EnsureDefaults after toggling volumetric_fog / placed_light_shadows_world must remain idempotent.
            read["volumetric_fog"] = "false";
            read["placed_light_shadows_world"] = "true";
            AssertThat(RuntimeConfig.WriteValues(desktopPath, read, out _)).IsTrue();
            AssertThat(RuntimeConfig.EnsureDefaults(desktopPath, out _)).IsTrue();
            SortedDictionary<string, string> afterDesktop = RuntimeConfig.ReadValues(desktopPath);
            AssertThat(afterDesktop["volumetric_fog"]).IsEqual("false");
            AssertThat(afterDesktop["placed_light_shadows_world"]).IsEqual("true");

            // On Mobile, legacy existing config without volumetric_fog must not adopt Forward+ volumetric_fog = true.
            string mobilePath = Path.Combine(dir, "mobile_refii.toml");
            SettingMetadata.CapabilitiesOverride = SettingMetadata.MobilePhone;
            File.WriteAllText(mobilePath, "render_scale_percent = \"50\"\ninterior_fog_scale = \"0.2\"\n");
            AssertThat(RuntimeConfig.EnsureDefaults(mobilePath, out _)).IsTrue();
            SortedDictionary<string, string> mobileRead = RuntimeConfig.ReadValues(mobilePath);
            AssertThat(mobileRead.ContainsKey("volumetric_fog")).IsFalse();
            AssertThat(mobileRead["placed_light_shadows_world"]).IsEqual("false");
            // Running a second time does not overwrite or add volumetric_fog.
            AssertThat(RuntimeConfig.EnsureDefaults(mobilePath, out _)).IsTrue();
            SortedDictionary<string, string> mobileAgain = RuntimeConfig.ReadValues(mobilePath);
            AssertThat(mobileAgain.ContainsKey("volumetric_fog")).IsFalse();
            AssertThat(mobileAgain["placed_light_shadows_world"]).IsEqual("false");
        }
        finally
        {
            SettingMetadata.CapabilitiesOverride = null;
            Directory.Delete(dir, true);
        }
    }

    [TestCase]
    public void UltraLowLeanSettingsAndTerrainLeversSurviveWriteValuesRoundTrip()
    {
        SettingMetadata.CapabilitiesOverride = SettingMetadata.DesktopForwardPlus;
        AssertThat(DefaultOf(Refii.Lighting.Engine_LeanModern.Key)).IsEqual("false");

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        AssertThat(GraphicsPresets.Apply(GraphicsPresets.UltraLow, values, SettingMetadata.DesktopForwardPlus)).IsTrue();
        AssertThat(values[Refii.Lighting.Engine_LeanModern.Key]).IsEqual("true");
        AssertThat(values["lite_fog"]).IsEqual("table");
        AssertThat(values[Refii.Models.Engine_ShaderSpecialisation.TerrainMaxLayersKey]).IsEqual("2");
        AssertThat(values[Refii.Models.Engine_ShaderSpecialisation.TerrainMinWeightKey]).IsEqual("0.12");
        AssertThat(values[Refii.Models.Engine_ShaderSpecialisation.TerrainCliffSharpnessKey]).IsEqual("0.25");
        AssertThat(values[Refii.Models.Engine_ShaderSpecialisation.TerrainTrilinearKey]).IsEqual("true");
        AssertThat(values[Refii.Models.Engine_ShaderSpecialisation.TerrainVertexFogKey]).IsEqual("true");

        string path = Path.Combine(Refii.Tests.TestTemp.Root, "refii-ultralow-" + Guid.NewGuid().ToString("N") + ".toml");
        try
        {
            AssertThat(RuntimeConfig.WriteValues(path, values, out _)).IsTrue();
            SortedDictionary<string, string> read = RuntimeConfig.ReadValues(path);
            AssertThat(GraphicsPresets.Current(read, SettingMetadata.DesktopForwardPlus)).IsEqual(GraphicsPresets.UltraLow);
            AssertThat(read[Refii.Models.Engine_ShaderSpecialisation.TerrainMaxLayersKey]).IsEqual("2");
            AssertThat(read[Refii.Models.Engine_ShaderSpecialisation.TerrainMinWeightKey]).IsEqual("0.12");
            AssertThat(read[Refii.Models.Engine_ShaderSpecialisation.TerrainCliffSharpnessKey]).IsEqual("0.25");
            AssertThat(read[Refii.Models.Engine_ShaderSpecialisation.TerrainTrilinearKey]).IsEqual("true");
            AssertThat(read[Refii.Models.Engine_ShaderSpecialisation.TerrainVertexFogKey]).IsEqual("true");
            AssertThat(read[Refii.Lighting.Engine_LeanModern.Key]).IsEqual("true");
        }
        finally
        {
            SettingMetadata.CapabilitiesOverride = null;
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [TestCase]
    public void MobileFiveTierProgressionAndFirstPresetSelection()
    {
        var ultraLow = GraphicsPresets.Values(GraphicsPresets.UltraLow, SettingMetadata.MobilePhone)!;
        var low = GraphicsPresets.Values(GraphicsPresets.Low, SettingMetadata.MobilePhone)!;
        var balanced = GraphicsPresets.Values(GraphicsPresets.Balanced, SettingMetadata.MobilePhone)!;
        var high = GraphicsPresets.Values(GraphicsPresets.High, SettingMetadata.MobilePhone)!;
        var ultra = GraphicsPresets.Values(GraphicsPresets.Ultra, SettingMetadata.MobilePhone)!;

        AssertThat(ultraLow["render_scale_percent"]).IsEqual("40");
        AssertThat(low["render_scale_percent"]).IsEqual("45");
        AssertThat(balanced["render_scale_percent"]).IsEqual("50");
        AssertThat(high["render_scale_percent"]).IsEqual("67");
        AssertThat(ultra["render_scale_percent"]).IsEqual("85");

        AssertThat(ultraLow["shader_variant"]).IsEqual("ultra_low");
        AssertThat(low["shader_variant"]).IsEqual("lite");
        AssertThat(balanced["shader_variant"]).IsEqual("lite");
        AssertThat(high["shader_variant"]).IsEqual("lite");
        AssertThat(ultra["shader_variant"]).IsEqual("full");

        AssertThat(high["sun_shadows"]).IsEqual("false");
        AssertThat(ultra["sun_shadows"]).IsEqual("true");
        AssertThat(ultraLow["fur_quality"]).IsEqual("low");
        AssertThat(low["fur_quality"]).IsEqual("low");
        AssertThat(balanced["fur_quality"]).IsEqual("low");
        AssertThat(high["fur_quality"]).IsEqual("balanced");
        AssertThat(ultra["fur_quality"]).IsEqual("high");

        AssertThat(ultraLow["glass_quality"]).IsEqual("low");
        AssertThat(low["glass_quality"]).IsEqual("low");
        AssertThat(balanced["glass_quality"]).IsEqual("low");
        AssertThat(high["glass_quality"]).IsEqual("balanced");
        AssertThat(ultra["glass_quality"]).IsEqual("high");

        var fwdUltraLow = GraphicsPresets.Values(GraphicsPresets.UltraLow, SettingMetadata.DesktopForwardPlus)!;
        var fwdLow = GraphicsPresets.Values(GraphicsPresets.Low, SettingMetadata.DesktopForwardPlus)!;
        var fwdBalanced = GraphicsPresets.Values(GraphicsPresets.Balanced, SettingMetadata.DesktopForwardPlus)!;
        var fwdHigh = GraphicsPresets.Values(GraphicsPresets.High, SettingMetadata.DesktopForwardPlus)!;
        var fwdUltra = GraphicsPresets.Values(GraphicsPresets.Ultra, SettingMetadata.DesktopForwardPlus)!;
        AssertThat(fwdUltraLow["fur_quality"]).IsEqual("low");
        AssertThat(fwdLow["fur_quality"]).IsEqual("low");
        AssertThat(fwdBalanced["fur_quality"]).IsEqual("balanced");
        AssertThat(fwdHigh["fur_quality"]).IsEqual("high");
        AssertThat(fwdUltra["fur_quality"]).IsEqual("ultra");

        AssertThat(fwdUltraLow["glass_quality"]).IsEqual("low");
        AssertThat(fwdLow["glass_quality"]).IsEqual("low");
        AssertThat(fwdBalanced["glass_quality"]).IsEqual("balanced");
        AssertThat(fwdHigh["glass_quality"]).IsEqual("high");
        AssertThat(fwdUltra["glass_quality"]).IsEqual("ultra");

        AssertThat(AndroidPhoneLauncher.FirstPreset("Adreno (TM) 640").Preset).IsEqual(GraphicsPresets.UltraLow);
        AssertThat(AndroidPhoneLauncher.FirstPreset("Adreno (TM) 640").Cap).IsEqual(GraphicsPresets.TouchFrameCap);
        AssertThat(AndroidPhoneLauncher.FirstPreset("Adreno (TM) 740").Preset).IsEqual(GraphicsPresets.Balanced);

        var fresh = new Dictionary<string, string>(StringComparer.Ordinal);
        AssertThat(AndroidPhoneLauncher.ApplyPresetOnce(fresh, "Adreno (TM) 740")).IsTrue();
        AssertThat(fresh["max_fps"]).IsEqual(GraphicsPresets.TouchFrameCap);
        AssertThat(fresh["placed_light_shadows_world"]).IsEqual("false");
    }

    [TestCase]
    public void UnifiedPresetCVarIsOfferedOnBothProfilesWhileLegacyKeysStayAbsent()
    {
        RuntimeCVarDefinition presetDef = RuntimeCVarSet.All.First(d => d.Name == GraphicsPresets.Key);
        RuntimeCVarDefinition revDef = RuntimeCVarSet.All.First(d => d.Name == GraphicsPresets.RevisionKey);

        foreach (SettingCapabilities profile in new[] { SettingMetadata.DesktopForwardPlus, SettingMetadata.MobilePhone })
        {
            SettingMetadata.CapabilitiesOverride = profile;
            AssertThat(RuntimeConfig.ShouldShowCVar(presetDef)).IsTrue();
            AssertThat(RuntimeConfig.ShouldWriteCVar(presetDef)).IsTrue();
            AssertThat(RuntimeConfig.ShouldShowCVar(revDef)).IsFalse();
            AssertThat(RuntimeConfig.ShouldWriteCVar(revDef)).IsTrue();
        }

        AssertThat(RuntimeCVarSet.All.Any(d => d.Name == GraphicsPresets.LegacyDesktopKey)).IsFalse();
    }
}
