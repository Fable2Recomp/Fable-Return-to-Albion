namespace Refii.Tests.Launcher;

using System;
using System.Collections.Generic;
using System.Linq;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.AndroidRuntime;
using Refii.Launcher.Core;

[TestSuite]
public sealed class GraphicsPresetTests
{
    [BeforeTest]
    public void StandInForAPhone() => SettingMetadata.CapabilitiesOverride = SettingMetadata.MobilePhone;

    [AfterTest]
    public void BackToThisPlatform() => SettingMetadata.CapabilitiesOverride = null;

    [TestCase]
    public void TestOnlyUltraOnTouchWarnsBeforeApplying()
    {
        AssertThat(GraphicsPresets.PickWarning(GraphicsPresets.UltraLow)).IsNull();
        AssertThat(GraphicsPresets.PickWarning(GraphicsPresets.Low)).IsNull();
        AssertThat(GraphicsPresets.PickWarning(GraphicsPresets.Balanced)).IsNull();
        AssertThat(GraphicsPresets.PickWarning(GraphicsPresets.High)).IsNull();
        AssertThat(GraphicsPresets.PickWarning(GraphicsPresets.Ultra)).IsNotNull();

        SettingMetadata.CapabilitiesOverride = SettingMetadata.DesktopForwardPlus;
        AssertThat(GraphicsPresets.PickWarning(GraphicsPresets.Ultra)).IsNull();
    }

    [TestCase]
    public void TestFiveTiersExistInOrderWithDistinctSummaries()
    {
        AssertThat(GraphicsPresets.Order).ContainsExactly(
            GraphicsPresets.UltraLow,
            GraphicsPresets.Low,
            GraphicsPresets.Balanced,
            GraphicsPresets.High,
            GraphicsPresets.Ultra);

        var mobileSummaries = GraphicsPresets.Order
            .Select(p => GraphicsPresets.Summary(p, SettingMetadata.MobilePhone))
            .ToList();
        var forwardSummaries = GraphicsPresets.Order
            .Select(p => GraphicsPresets.Summary(p, SettingMetadata.DesktopForwardPlus))
            .ToList();

        AssertThat(mobileSummaries.Distinct().Count()).IsEqual(5);
        AssertThat(forwardSummaries.Distinct().Count()).IsEqual(5);
        AssertThat(GraphicsPresets.Label(GraphicsPresets.UltraLow)).IsEqual("Ultra Low");
        AssertThat(GraphicsPresets.Label(GraphicsPresets.Balanced)).IsEqual("Balanced");
        AssertThat(GraphicsPresets.Label(GraphicsPresets.Custom)).IsEqual("Custom");
    }

    [TestCase]
    public void TestBalancedPresetWritesItsValuesAndReadsBack()
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        AssertThat(GraphicsPresets.Apply(GraphicsPresets.Balanced, values)).IsTrue();
        AssertThat(values[GraphicsPresets.Key]).IsEqual(GraphicsPresets.Balanced);
        AssertThat(values[GraphicsPresets.RevisionKey]).IsEqual(GraphicsPresets.Revision.ToString());
        foreach ((string key, string value) in GraphicsPresets.Values(GraphicsPresets.Balanced)!)
        {
            AssertThat(values[key]).OverrideFailureMessage(key).IsEqual(value);
        }

        AssertThat(GraphicsPresets.Current(values)).IsEqual(GraphicsPresets.Balanced);
    }

    [TestCase]
    public void TestChangingAPresetSettingReadsAsCustom()
    {
        foreach (SettingCapabilities profile in new[] { SettingMetadata.MobilePhone, SettingMetadata.DesktopForwardPlus })
        {
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            AssertThat(GraphicsPresets.Apply(GraphicsPresets.High, values, profile)).IsTrue();
            AssertThat(GraphicsPresets.Current(values, profile)).IsEqual(GraphicsPresets.High);

            values["corpse_lifetime_seconds"] = "999";
            AssertThat(GraphicsPresets.Current(values, profile)).IsEqual(GraphicsPresets.Custom);

            // Setting an unrelated CVar outside preset Members keeps the named preset.
            values = new Dictionary<string, string>(StringComparer.Ordinal);
            GraphicsPresets.Apply(GraphicsPresets.Balanced, values, profile);
            values["bloom_scale"] = "0.25";
            AssertThat(GraphicsPresets.Current(values, profile)).IsEqual(GraphicsPresets.Balanced);
        }
    }

    [TestCase]
    public void TestNumbersMatchByValue()
    {
        var values = new Dictionary<string, string>(
            GraphicsPresets.Values(GraphicsPresets.Balanced, SettingMetadata.MobilePhone)!,
            StringComparer.Ordinal)
        {
            ["foliage_density"] = "0.7500",
            ["placed_light_shadows"] = "\"0\"",
        };
        AssertThat(GraphicsPresets.Current(values, SettingMetadata.MobilePhone)).IsEqual(GraphicsPresets.Balanced);
    }

    [TestCase]
    public void TestCustomAndUnknownNamesChangeNothing()
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal) { ["render_scale_percent"] = "55" };
        AssertThat(GraphicsPresets.Writes(GraphicsPresets.Custom, values)).IsNull();
        AssertThat(GraphicsPresets.Writes("nope", values)).IsNull();
        AssertThat(GraphicsPresets.Apply(GraphicsPresets.Custom, values)).IsFalse();
        AssertThat(GraphicsPresets.Apply("nope", values)).IsFalse();
        AssertThat(values["render_scale_percent"]).IsEqual("55");
    }

    [TestCase]
    public void TestLosslessOptimizationsDefaultOnAndAreOmittedFromPresets()
    {
        string[] losslessKeys =
        {
            "lite_bake_variants",
            "lite_material_folds",
            "lite_vegetation_folds",
            "lite_terrain_single_fetch",
            "lite_fold_fable_model",
            "lite_fog_trims",
            "lite_fable_ambient_off",
            "android_pipeline_warmup",
            "mesh_auto_lod_far",
            "anim_collapse_constant_tracks",
            "sky_radiance_lean",
            "fx_prefetch_prepare",
            "android_displacement_rect",
            "stable_light_counts",
            "android_opaque_front_to_back",
            "android_sun_shadow_skip_beyond_fade",
            "android_sun_shadow_skip_facing_away",
            "android_lamp_skip_out_of_range",
            "android_render_thread",
            "android_guest_prime_core",
            "android_loh_compaction",
        };

        foreach (SettingCapabilities profile in new[] { SettingMetadata.MobilePhone, SettingMetadata.DesktopForwardPlus })
        {
            IReadOnlyCollection<string> members = GraphicsPresets.MembersFor(profile);
            foreach (string key in losslessKeys)
            {
                AssertThat(members.Contains(key)).OverrideFailureMessage($"{profile} still contains lossless key {key}").IsFalse();
                AssertThat(RuntimeCVarSet.All.First(d => d.Name == key).DefaultValue)
                    .OverrideFailureMessage($"Lossless default mismatch for {key}")
                    .IsEqual("true");
            }

            AssertThat(members.Contains("occlusion_culling")).IsFalse();
            AssertThat(RuntimeCVarSet.All.First(d => d.Name == "occlusion_culling").DefaultValue).IsEqual("auto");
        }
    }

    [TestCase]
    public void TestTheLowMemoryTierIsInNoPresetAndResetsFromLegacyRevBelow21()
    {
        foreach (SettingCapabilities profile in new[] { SettingMetadata.MobilePhone, SettingMetadata.DesktopForwardPlus })
        {
            AssertThat(GraphicsPresets.MembersFor(profile).Contains(Refii.Core.Engine_MemoryTier.LegacyLowRamModeKey)).IsFalse();
        }

        // Legacy android_low / android_low_lean stored before revision 21 reset low RAM tier back to auto.
        foreach (string legacyLow in new[] { "android_low", "android_low_lean" })
        {
            var phone = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [GraphicsPresets.Key] = legacyLow,
                [GraphicsPresets.RevisionKey] = "19",
                [Refii.Core.Engine_MemoryTier.LegacyLowRamModeKey] = "on",
            };
            AssertThat(GraphicsPresets.Upgrade(phone)).IsTrue();
            AssertThat(phone[GraphicsPresets.Key]).IsEqual(GraphicsPresets.UltraLow);
            AssertThat(phone[GraphicsPresets.RevisionKey]).IsEqual(GraphicsPresets.Revision.ToString());
            AssertThat(phone[Refii.Core.Engine_MemoryTier.LegacyLowRamModeKey]).IsEqual("auto");
        }

        // Non-UltraLow presets and revision >= 21 keep explicit low RAM mode untouched.
        var balancedRev19 = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [GraphicsPresets.Key] = "android",
            [GraphicsPresets.RevisionKey] = "19",
            [Refii.Core.Engine_MemoryTier.LegacyLowRamModeKey] = "on",
        };
        AssertThat(GraphicsPresets.Upgrade(balancedRev19)).IsTrue();
        AssertThat(balancedRev19[GraphicsPresets.Key]).IsEqual(GraphicsPresets.Balanced);
        AssertThat(balancedRev19[Refii.Core.Engine_MemoryTier.LegacyLowRamModeKey]).IsEqual("on");

        var rev21Ultra = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [GraphicsPresets.Key] = GraphicsPresets.UltraLow,
            [GraphicsPresets.RevisionKey] = "21",
            [Refii.Core.Engine_MemoryTier.LegacyLowRamModeKey] = "on",
        };
        AssertThat(GraphicsPresets.Upgrade(rev21Ultra)).IsTrue();
        AssertThat(rev21Ultra[Refii.Core.Engine_MemoryTier.LegacyLowRamModeKey]).IsEqual("on");
    }

    [TestCase]
    public void TestTheFirstPresetAppliesOnceAndSelectsByGpuAndRam()
    {
        AssertThat(AndroidPhoneLauncher.FirstPreset("Adreno (TM) 640").Preset).IsEqual(GraphicsPresets.UltraLow);
        AssertThat(AndroidPhoneLauncher.FirstPreset("Adreno (TM) 640").Cap).IsEqual(GraphicsPresets.AndroidFrameCap);
        AssertThat(AndroidPhoneLauncher.FirstPreset("Adreno (TM) 650").Preset).IsEqual(GraphicsPresets.UltraLow);
        AssertThat(AndroidPhoneLauncher.FirstPreset("Adreno (TM) 740").Preset).IsEqual(GraphicsPresets.Balanced);
        AssertThat(AndroidPhoneLauncher.FirstPreset("Mali-G78").Preset).IsEqual(GraphicsPresets.Balanced);
        AssertThat(AndroidPhoneLauncher.FirstPreset("Apple GPU").Preset).IsEqual(GraphicsPresets.Balanced);

        var fresh = new Dictionary<string, string>(StringComparer.Ordinal);
        AssertThat(AndroidPhoneLauncher.ApplyPresetOnce(fresh, "Adreno (TM) 740")).IsTrue();
        AssertThat(fresh[GraphicsPresets.Key]).IsEqual(GraphicsPresets.Balanced);
        AssertThat(fresh["max_fps"]).IsEqual(GraphicsPresets.AndroidFrameCap);
        AssertThat(fresh["placed_light_shadows_world"]).IsEqual("false");

        fresh[GraphicsPresets.Key] = GraphicsPresets.High;
        AssertThat(AndroidPhoneLauncher.ApplyPresetOnce(fresh, "Adreno (TM) 640")).IsFalse();
        AssertThat(fresh[GraphicsPresets.Key]).IsEqual(GraphicsPresets.High);
    }

    [TestCase]
    public void TestLegacyAndroidAndDesktopPresetsMigrateToUnifiedRevision22()
    {
        var cases = new (string LegacyName, string ExpectedCanonical)[]
        {
            ("android_low", GraphicsPresets.UltraLow),
            ("android_low_lean", GraphicsPresets.UltraLow),
            ("android_mid", GraphicsPresets.Low),
            ("android", GraphicsPresets.Balanced),
            ("android_high", GraphicsPresets.High),
            ("ultra", GraphicsPresets.Ultra),
        };

        foreach ((string legacy, string expected) in cases)
        {
            var phone = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [GraphicsPresets.Key] = legacy,
                [GraphicsPresets.RevisionKey] = "19",
                ["render_scale_percent"] = "33",
            };
            AssertThat(GraphicsPresets.Upgrade(phone)).OverrideFailureMessage(legacy).IsTrue();
            AssertThat(phone[GraphicsPresets.Key]).IsEqual(expected);
            AssertThat(phone[GraphicsPresets.RevisionKey]).IsEqual(GraphicsPresets.Revision.ToString());
            AssertThat(phone["render_scale_percent"]).IsEqual(GraphicsPresets.Values(expected, SettingMetadata.MobilePhone)!["render_scale_percent"]);
            AssertThat(GraphicsPresets.Current(phone)).IsEqual(expected);
            AssertThat(GraphicsPresets.Upgrade(phone)).IsFalse();
        }

        // Legacy desktop performance_preset migrates cleanly to unified graphics_preset.
        var desktop = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [GraphicsPresets.LegacyDesktopKey] = "high",
            [GraphicsPresets.LegacyDesktopRevisionKey] = "6",
            ["omni_shadow_mode"] = "off",
        };
        AssertThat(GraphicsPresets.Upgrade(desktop, SettingMetadata.DesktopForwardPlus)).IsTrue();
        AssertThat(desktop.ContainsKey(GraphicsPresets.LegacyDesktopKey)).IsFalse();
        AssertThat(desktop.ContainsKey(GraphicsPresets.LegacyDesktopRevisionKey)).IsFalse();
        AssertThat(desktop.ContainsKey("omni_shadow_mode")).IsFalse();
        AssertThat(desktop[GraphicsPresets.Key]).IsEqual(GraphicsPresets.High);
        AssertThat(desktop[GraphicsPresets.RevisionKey]).IsEqual(GraphicsPresets.Revision.ToString());
        AssertThat(GraphicsPresets.Current(desktop, SettingMetadata.DesktopForwardPlus)).IsEqual(GraphicsPresets.High);
        AssertThat(GraphicsPresets.Upgrade(desktop, SettingMetadata.DesktopForwardPlus)).IsFalse();

        // Custom desktop stays Custom and preserves hand values.
        var desktopCustom = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [GraphicsPresets.LegacyDesktopKey] = GraphicsPresets.Custom,
            ["render_scale_percent"] = "77",
        };
        AssertThat(GraphicsPresets.Upgrade(desktopCustom, SettingMetadata.DesktopForwardPlus)).IsTrue();
        AssertThat(desktopCustom[GraphicsPresets.Key]).IsEqual(GraphicsPresets.Custom);
        AssertThat(desktopCustom["render_scale_percent"]).IsEqual("77");
    }

    [TestCase]
    public void TestMobileFiveTierProgressionAndExclusiveKeys()
    {
        var ultraLow = GraphicsPresets.Values(GraphicsPresets.UltraLow, SettingMetadata.MobilePhone)!;
        var low = GraphicsPresets.Values(GraphicsPresets.Low, SettingMetadata.MobilePhone)!;
        var balanced = GraphicsPresets.Values(GraphicsPresets.Balanced, SettingMetadata.MobilePhone)!;
        var high = GraphicsPresets.Values(GraphicsPresets.High, SettingMetadata.MobilePhone)!;
        var ultra = GraphicsPresets.Values(GraphicsPresets.Ultra, SettingMetadata.MobilePhone)!;

        // Render scale & light limit step monotonically up.
        AssertThat(ultraLow["render_scale_percent"]).IsEqual("40");
        AssertThat(low["render_scale_percent"]).IsEqual("45");
        AssertThat(balanced["render_scale_percent"]).IsEqual("50");
        AssertThat(high["render_scale_percent"]).IsEqual("67");
        AssertThat(ultra["render_scale_percent"]).IsEqual("85");

        AssertThat(ultraLow["placed_light_limit"]).IsEqual("4");
        AssertThat(low["placed_light_limit"]).IsEqual("8");
        AssertThat(balanced["placed_light_limit"]).IsEqual("16");
        AssertThat(high["placed_light_limit"]).IsEqual("32");
        AssertThat(ultra["placed_light_limit"]).IsEqual("32");

        // Shader tiers & UltraLow-exclusive compromises.
        AssertThat(ultraLow["shader_variant"]).IsEqual("ultra_low");
        AssertThat(low["shader_variant"]).IsEqual("lite");
        AssertThat(balanced["shader_variant"]).IsEqual("lite");
        AssertThat(high["shader_variant"]).IsEqual("lite");
        AssertThat(ultra["shader_variant"]).IsEqual("full");

        AssertThat(ultraLow[Refii.Models.Engine_ShaderSpecialisation.ShadowlessKey]).IsEqual("true");
        AssertThat(ultraLow[Refii.Models.Engine_FlatLeaves.Key]).IsEqual("true");
        AssertThat(ultraLow[Refii.Models.Engine_VertexLitProps.Key]).IsEqual("true");
        AssertThat(ultraLow[Refii.Models.Engine_VertexLitProps.NoSpecularKey]).IsEqual("true");
        AssertThat(ultraLow[Refii.Models.Engine_GroundShading.Key]).IsEqual(Refii.Models.Engine_GroundShading.Off);
        AssertThat(ultraLow[Refii.Level.Engine_AtmosphereExtinctionLut.FogKey]).IsEqual("table");
        AssertThat(ultraLow[Refii.Game.GameCanvasResolution.Key]).IsEqual("true");
        AssertThat(low[Refii.Game.GameCanvasResolution.Key]).IsEqual("false");

        // HDR 2D & sun shadows full-tree reach only in Ultra on Mobile.
        AssertThat(high["hdr_2d"]).IsEqual("false");
        AssertThat(ultra["hdr_2d"]).IsEqual("true");
        AssertThat(high["sun_shadows"]).IsEqual("false");
        AssertThat(ultra["sun_shadows"]).IsEqual("true");

        // Non-touch Mobile profile omits canvas_lean (touch-only) while retaining all Mobile renderer settings.
        var mobileNoTouch = SettingMetadata.MobilePhone & ~SettingCapabilities.Touch;
        AssertThat(GraphicsPresets.MembersFor(mobileNoTouch).Contains(Refii.Game.GameCanvasResolution.Key)).IsFalse();
        AssertThat(GraphicsPresets.MembersFor(SettingMetadata.MobilePhone).Contains(Refii.Game.GameCanvasResolution.Key)).IsTrue();
    }

    [TestCase]
    public void TestEveryPresetSettingExistsAcrossBothProfiles()
    {
        var registered = RuntimeCVarSet.All.ToDictionary(d => d.Name, StringComparer.Ordinal);
        foreach (SettingCapabilities profile in new[] { SettingMetadata.MobilePhone, SettingMetadata.DesktopForwardPlus })
        {
            foreach (string preset in GraphicsPresets.Order)
            {
                IReadOnlyDictionary<string, string> values = GraphicsPresets.Values(preset, profile)!;
                foreach ((string key, string value) in values)
                {
                    AssertThat(registered.ContainsKey(key)).OverrideFailureMessage($"{profile} {preset}: missing CVar '{key}'").IsTrue();
                    RuntimeCVarDefinition def = registered[key];
                    AssertThat(value.Length).OverrideFailureMessage($"{profile} {preset}: empty value for '{key}'").IsGreater(0);
                    AssertThat(def.Name).IsEqual(key);
                }
            }
        }
    }
}
