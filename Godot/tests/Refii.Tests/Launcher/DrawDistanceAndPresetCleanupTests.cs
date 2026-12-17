namespace Refii.Tests.Launcher;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using GdUnit4;
using Refii.AndroidRuntime;
using Refii.Core;
using Refii.Entities;
using Refii.Fx;
using Refii.Game;
using Refii.Launcher.Core;
using Refii.Level;
using Refii.Models;
using static GdUnit4.Assertions;

/// <summary>
/// Regression tests for 5-tier distance/LOD scaling, Balanced tree cards, PC capability gating of
/// mobile/Android CVars, Rev 34 legacy key migration, and >1.0x live draw-distance / handover math.
/// </summary>
[TestSuite]
public sealed class DrawDistanceAndPresetCleanupTests
{
    private static double ParseNum(IReadOnlyDictionary<string, string> dict, string key) =>
        double.Parse(dict[key], CultureInfo.InvariantCulture);

    /// <summary>Desktop PC Forward+ must never surface any android_* CVar in settings UI.</summary>
    [TestCase]
    public void DesktopForwardPlusExposesZeroAndroidPrefixedCVars()
    {
        List<string> leaked = RuntimeCVarSet.All
            .Where(def => def.IsSupportedBy(SettingMetadata.DesktopForwardPlus))
            .Where(def => def.Name.StartsWith("android_", StringComparison.OrdinalIgnoreCase))
            .Select(def => def.Name)
            .ToList();

        AssertThat(leaked).OverrideFailureMessage("Leaked android_* CVars on Desktop Forward+: " + string.Join(", ", leaked)).IsEmpty();
        AssertThat(RuntimeCVarSet.TryGet(GameSession.RealClockKey, out RuntimeCVarDefinition? realClock)).IsTrue();
        AssertThat(realClock!.Capabilities).IsEqual(SettingCapabilities.AndroidOs);
    }

    /// <summary>Forward+ Balanced uses tree cards at 1.5x; High/Ultra keep full 3D trees.</summary>
    [TestCase]
    public void ForwardBalancedUsesTreeCardsWhileHighAndUltraKeepFull3D()
    {
        IReadOnlyDictionary<string, string> balanced = GraphicsPresets.Values(GraphicsPresets.Balanced, SettingMetadata.DesktopForwardPlus)!;
        IReadOnlyDictionary<string, string> high = GraphicsPresets.Values(GraphicsPresets.High, SettingMetadata.DesktopForwardPlus)!;
        IReadOnlyDictionary<string, string> ultra = GraphicsPresets.Values(GraphicsPresets.Ultra, SettingMetadata.DesktopForwardPlus)!;

        AssertThat(balanced[Engine_TreeCards.Key]).IsEqual("true");
        AssertThat(balanced[Engine_TreeCards.StartKey]).IsEqual("1.5");
        AssertThat(high[Engine_TreeCards.Key]).IsEqual("false");
        AssertThat(ultra[Engine_TreeCards.Key]).IsEqual("false");
    }

    /// <summary>Distance, LOD, FX, decal, facial, and shadow reach scale monotonically across all 5 tiers.</summary>
    [TestCase]
    public void AllPresetProfilesScaleDistancesAndLodsMonotonically()
    {
        SettingCapabilities[] profiles =
        {
            SettingMetadata.DesktopForwardPlus,
            SettingCapabilities.DesktopWindow | SettingCapabilities.MobileRenderer,
            SettingCapabilities.Touch | SettingCapabilities.MobileRenderer,
            SettingMetadata.MobilePhone,
        };

        string[] increasingKeys =
        {
            "prop_draw_distance_scale",
            "prop_cull_distance_scale",
            "tree_lod_bias",
            "terrain_lod_bias",
            Engine_TreeReach.TreeHandoverKey,
            Engine_CharacterLevers.LodBiasKey,
            Engine_EntityPropLevers.LodBiasKey,
            Engine_EntityPropLevers.DistanceKey,
            "entity_draw_distance_scale",
            "fx_freeze_distance",
            "decal_fade_distance",
            "anim_facial_distance",
            "sun_shadow_reach_scale",
        };

        string[] decreasingKeys =
        {
            "prop_cull_min_pixels",
            "mesh_lod_pixels",
        };

        foreach (SettingCapabilities profile in profiles)
        {
            var tiers = GraphicsPresets.Order
                .Select(p => GraphicsPresets.Values(p, profile)!)
                .ToList();

            foreach (string key in increasingKeys)
            {
                for (int i = 1; i < tiers.Count; i++)
                {
                    double prev = ParseNum(tiers[i - 1], key);
                    double next = ParseNum(tiers[i], key);
                    AssertThat(next >= prev)
                        .OverrideFailureMessage($"Profile={profile} key={key} tier[{i - 1}]={prev} -> tier[{i}]={next}")
                        .IsTrue();
                }

                // Ultra must strictly exceed UltraLow across every distance/LOD dial.
                double first = ParseNum(tiers[0], key);
                double last = ParseNum(tiers[^1], key);
                AssertThat(last > first)
                    .OverrideFailureMessage($"Profile={profile} key={key} flat across UltraLow..Ultra ({first} == {last})")
                    .IsTrue();
            }

            foreach (string key in decreasingKeys)
            {
                for (int i = 1; i < tiers.Count; i++)
                {
                    double prev = ParseNum(tiers[i - 1], key);
                    double next = ParseNum(tiers[i], key);
                    AssertThat(next <= prev)
                        .OverrideFailureMessage($"Profile={profile} key={key} tier[{i - 1}]={prev} -> tier[{i}]={next}")
                        .IsTrue();
                }

                double first = ParseNum(tiers[0], key);
                double last = ParseNum(tiers[^1], key);
                AssertThat(last < first)
                    .OverrideFailureMessage($"Profile={profile} key={key} did not tighten ({first} -> {last})")
                    .IsTrue();
            }
        }
    }

    /// <summary>Rev 34 migrates all legacy renamed keys without overwriting newer values, and strips dead keys.</summary>
    [TestCase]
    public void LegacyMigrationPreservesCustomValuesAndStripsDeadKeys()
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [GraphicsPresets.Key] = GraphicsPresets.Custom,
            [GraphicsPresets.RevisionKey] = "33",
            ["android_skip_launcher"] = "true",
            ["android_character_lod_bias"] = "1.75",
            // Existing canonical key must NOT be clobbered by legacy alias.
            ["android_fx_light_limit"] = "4",
            [Engine_FxLightLimit.Key] = "24",
            // Dead keys
            ["camera_invert_y"] = "true",
            ["lighting_preset"] = "quality",
            ["entity_still_reconcile_scale"] = "4",
            ["android_entity_batches"] = "cells",
            ["android_entity_batch_cell_metres"] = "16",
            ["android_guest_completion_ms"] = "2",
            ["android_particles_vertex_lit"] = "true",
        };

        AssertThat(GraphicsPresets.Upgrade(values, SettingMetadata.DesktopForwardPlus)).IsTrue();
        AssertThat(values[GraphicsPresets.RevisionKey]).IsEqual(GraphicsPresets.Revision.ToString(CultureInfo.InvariantCulture));
        AssertThat(values["skip_launcher"]).IsEqual("true");
        AssertThat(values[Engine_CharacterLevers.LodBiasKey]).IsEqual("1.75");
        AssertThat(values[Engine_FxLightLimit.Key]).IsEqual("24");
        AssertThat(values.ContainsKey("android_skip_launcher")).IsFalse();
        AssertThat(values.ContainsKey("camera_invert_y")).IsFalse();
        AssertThat(values.ContainsKey("lighting_preset")).IsFalse();
        AssertThat(values.ContainsKey("android_entity_batches")).IsFalse();
        AssertThat(values.ContainsKey("android_guest_completion_ms")).IsFalse();
        AssertThat(values.ContainsKey("android_particles_vertex_lit")).IsFalse();
    }

    /// <summary>ReloadFromPaths upgrades both refii.toml and refiii.toml when both exist on disk.</summary>
    [TestCase]
    public void ReloadFromPathsUpgradesBothFable2AndFable3WhenPresent()
    {
        string dir = Path.Combine(Path.GetTempPath(), "refii_preset_sync_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string f2Path = Path.Combine(dir, "refii.toml");
            string f3Path = Path.Combine(dir, "refiii.toml");
            File.WriteAllText(f2Path, "graphics_preset = \"balanced\"\ngraphics_preset_revision = 33\nandroid_skip_launcher = true\n");
            File.WriteAllText(f3Path, "graphics_preset = \"high\"\ngraphics_preset_revision = 33\nlighting_preset = \"balanced\"\n");

            var model = new RuntimeSettingsModel();
            model.ReloadFromPaths(f2Path, f3Path, ensureDefaults: true);

            IReadOnlyDictionary<string, string> f2 = RuntimeConfig.ReadValues(f2Path);
            IReadOnlyDictionary<string, string> f3 = RuntimeConfig.ReadValues(f3Path);
            AssertThat(f2[GraphicsPresets.RevisionKey]).IsEqual(GraphicsPresets.Revision.ToString(CultureInfo.InvariantCulture));
            AssertThat(f3[GraphicsPresets.RevisionKey]).IsEqual(GraphicsPresets.Revision.ToString(CultureInfo.InvariantCulture));
            AssertThat(f2["skip_launcher"]).IsEqual("true");
            AssertThat(f2.ContainsKey("android_skip_launcher")).IsFalse();
            AssertThat(f3.ContainsKey("lighting_preset")).IsFalse();
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    /// <summary>Live prop_draw_distance_scale and tree_handover_scale extend cleanly past 1.0x.</summary>
    [TestCase]
    public void LiveDrawDistanceAndTreeHandoverExtendPastOneX()
    {
        Engine_PropDrawRange.SetScalesForTesting(1.75f, 0.1f, 2.5f);
        try
        {
            AssertThat(Engine_PropDrawRange.DistanceScale).IsEqualApprox(1.75f, 1e-4f);
            AssertThat(Engine_PropDrawRange.EntityDistanceScale).IsEqualApprox(2.5f, 1e-4f);

            float tierBase = Engine_PropStreamer.CalculateTieredCullDistance(1.0f, 1.0f);
            float tierScaled = Engine_PropStreamer.CalculateTieredCullDistance(1.0f, 1.75f);
            AssertThat(tierScaled).IsEqualApprox(tierBase * 1.75f, 1e-3f);

            float foliageScaled = Engine_PropStreamer.ComputeIndirectFoliageMaxDrawDist(4.0f, 1.75f, 1.0f, 60f * 1.75f);
            AssertThat(foliageScaled).IsEqualApprox(105f, 1e-3f);

            float smallFoliageBase = Engine_PropStreamer.ComputeIndirectFoliageMaxDrawDist(1.0f, 1.0f, 1.0f, 0f);
            float smallFoliageScaled = Engine_PropStreamer.ComputeIndirectFoliageMaxDrawDist(1.0f, 1.75f, 1.0f, 0f);
            AssertThat(smallFoliageScaled).IsEqualApprox(smallFoliageBase * 1.75f, 1e-3f);

            var lod1Band = new[] { 70f, 10f, 0f, 180f, 20f, 1f };
            var lod1Stated = new[] { 65f, 10f, 180f };
            (float[] scaledLod1Band, _) = Engine_TreeReach.ScaleHandover(lod1Band, lod1Stated, 2.0f);
            AssertThat(scaledLod1Band[0]).IsGreater(70f);
            AssertThat(scaledLod1Band[0]).IsLess(180f);

            var mainBand = new[] { 0f, 0f, 0f, 80f, 10f, 2f };
            var mainStated = new[] { 0f, 0f, 85f };
            (float[] scaledMainBand, _) = Engine_TreeReach.ScaleHandover(mainBand, mainStated, 2.0f);
            AssertThat(scaledMainBand[3]).IsEqualApprox(160f, 1e-3f);
        }
        finally
        {
            Engine_PropDrawRange.SetScalesForTesting(1.0f, 0.1f, 1.0f);
        }
    }
}
