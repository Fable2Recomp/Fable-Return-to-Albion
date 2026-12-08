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
/// Legacy desktop (<c>performance_preset</c>) and mobile (<c>android_low</c>/<c>android_low_lean</c>)
/// preset upgrades to unified <see cref="GraphicsPresets.Revision"/> and canonical names.
/// </summary>
[TestSuite]
public sealed class GraphicsPresetMigrationTests
{
    private const string RetiredLowLean = "android_low_lean";

    private static readonly Dictionary<string, string> FromLowLean = new(StringComparer.Ordinal)
    {
        ["lite_fog"] = "table",
        ["lite_fold_modern_model"] = "true",
        ["lite_prop_fragment_world"] = "true",
        ["lite_pack_lightmap_uv"] = "true",
        ["lite_ground_ao"] = "off",
    };

    private static readonly string[] LeanOnly =
    {
        "lite_fog", "lite_fold_modern_model",
        "lite_prop_fragment_world", "lite_pack_lightmap_uv", "lite_ground_ao",
    };

    [BeforeTest]
    public void StandInForAPhone() => SettingMetadata.CapabilitiesOverride = SettingMetadata.MobilePhone;

    [AfterTest]
    public void RestorePlatform() => SettingMetadata.CapabilitiesOverride = null;

    [TestCase]
    public void LegacyDesktopAndAndroidPresetsMigrateToUnifiedRevision()
    {
        var mobileCases = new (string LegacyName, string ExpectedCanonical)[]
        {
            ("android_low", GraphicsPresets.UltraLow),
            ("android_low_lean", GraphicsPresets.UltraLow),
            ("android_mid", GraphicsPresets.Low),
            ("android", GraphicsPresets.Balanced),
            ("android_high", GraphicsPresets.High),
            ("ultra", GraphicsPresets.Ultra),
        };

        foreach ((string legacy, string expected) in mobileCases)
        {
            var phone = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [GraphicsPresets.Key] = legacy,
                [GraphicsPresets.RevisionKey] = "19",
                ["render_scale_percent"] = "33",
            };
            AssertThat(GraphicsPresets.Upgrade(phone, SettingMetadata.MobilePhone)).OverrideFailureMessage(legacy).IsTrue();
            AssertThat(phone[GraphicsPresets.Key]).IsEqual(expected);
            AssertThat(phone[GraphicsPresets.RevisionKey]).IsEqual(GraphicsPresets.Revision.ToString());
            AssertThat(phone["render_scale_percent"]).IsEqual(GraphicsPresets.Values(expected, SettingMetadata.MobilePhone)!["render_scale_percent"]);
            AssertThat(GraphicsPresets.Current(phone, SettingMetadata.MobilePhone)).IsEqual(expected);
            AssertThat(GraphicsPresets.Upgrade(phone, SettingMetadata.MobilePhone)).IsFalse();
        }

        // Legacy desktop Balanced rev-1 migrates cleanly.
        var rev1Balanced = new Dictionary<string, string>(GraphicsPresets.Values(GraphicsPresets.Balanced, SettingMetadata.DesktopForwardPlus)!, StringComparer.Ordinal)
        {
            [GraphicsPresets.LegacyDesktopKey] = "balanced",
            [GraphicsPresets.LegacyDesktopRevisionKey] = "1",
            ["omni_shadow_mode"] = "dual_paraboloid",
        };
        rev1Balanced.Remove("placed_shadow_limit");
        rev1Balanced.Remove("water_quality");
        rev1Balanced.Remove("corpse_lifetime_seconds");

        AssertThat(GraphicsPresets.Upgrade(rev1Balanced, SettingMetadata.DesktopForwardPlus)).IsTrue();
        AssertThat(rev1Balanced[GraphicsPresets.Key]).IsEqual(GraphicsPresets.Balanced);
        AssertThat(rev1Balanced[GraphicsPresets.RevisionKey]).IsEqual(GraphicsPresets.Revision.ToString());
        AssertThat(rev1Balanced["placed_shadow_limit"]).IsEqual("2");
        AssertThat(rev1Balanced["water_quality"]).IsEqual("balanced");
        AssertThat(rev1Balanced["fur_quality"]).IsEqual("balanced");
        AssertThat(rev1Balanced["corpse_lifetime_seconds"]).IsEqual("45");
        AssertThat(rev1Balanced["sun_shadow_splits"]).IsEqual("4");
        AssertThat(rev1Balanced["sun_shadow_filter"]).IsEqual("2");
        AssertThat(rev1Balanced[Refii.Physics.Engine_ClothBody.DistanceScaleKey]).IsEqual("1.25");
        AssertThat(rev1Balanced.ContainsKey("omni_shadow_mode")).IsFalse();
        AssertThat(rev1Balanced.ContainsKey(GraphicsPresets.LegacyDesktopKey)).IsFalse();

        // Legacy desktop Custom preserves overrides.
        var custom = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [GraphicsPresets.LegacyDesktopKey] = GraphicsPresets.Custom,
            [GraphicsPresets.LegacyDesktopRevisionKey] = "6",
            ["omni_shadow_mode"] = "dual_paraboloid",
            ["placed_shadow_limit"] = "6",
            ["water_quality"] = "ultra",
        };
        AssertThat(GraphicsPresets.Upgrade(custom, SettingMetadata.DesktopForwardPlus)).IsTrue();
        AssertThat(custom[GraphicsPresets.Key]).IsEqual(GraphicsPresets.Custom);
        AssertThat(custom["placed_shadow_limit"]).IsEqual("6");
        AssertThat(custom["water_quality"]).IsEqual("ultra");
        AssertThat(custom.ContainsKey("omni_shadow_mode")).IsFalse();
    }

    [TestCase]
    public void LowMemoryTierKeyResetsFromLegacyRevisionBelow21AndMigratesName()
    {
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
            AssertThat(phone[Refii.Core.Engine_MemoryTier.LowRamModeKey]).IsEqual("auto");
            AssertThat(phone.ContainsKey(Refii.Core.Engine_MemoryTier.LegacyLowRamModeKey)).IsFalse();
        }

        var balancedRev19 = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [GraphicsPresets.Key] = "android",
            [GraphicsPresets.RevisionKey] = "19",
            [Refii.Core.Engine_MemoryTier.LegacyLowRamModeKey] = "on",
        };
        AssertThat(GraphicsPresets.Upgrade(balancedRev19)).IsTrue();
        AssertThat(balancedRev19[GraphicsPresets.Key]).IsEqual(GraphicsPresets.Balanced);
        AssertThat(balancedRev19[Refii.Core.Engine_MemoryTier.LowRamModeKey]).IsEqual("on");
        AssertThat(balancedRev19.ContainsKey(Refii.Core.Engine_MemoryTier.LegacyLowRamModeKey)).IsFalse();
    }

    [TestCase]
    public void RetiredLowLeanMigratesToUltraLowOnUpgradeAndCanonicalizes()
    {
        AssertThat(GraphicsPresets.Canonical(RetiredLowLean)).IsEqual(GraphicsPresets.UltraLow);
        AssertThat(GraphicsPresets.Canonical("\"Android_Low_Lean\"")).IsEqual(GraphicsPresets.UltraLow);
        AssertThat(GraphicsPresets.Label(RetiredLowLean)).IsEqual("Ultra Low");
        AssertThat(AndroidQuickSettings.Presets.Contains(RetiredLowLean)).IsFalse();

        var ultraLowValues = GraphicsPresets.Values(GraphicsPresets.UltraLow)!;
        var phone = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string key, string value) in ultraLowValues.Where(pair => !LeanOnly.Contains(pair.Key)))
        {
            phone[key] = value;
        }
        foreach ((string key, string value) in FromLowLean)
        {
            phone[key] = value;
        }
        phone[Refii.Models.Engine_ShaderVariant.NormalMapsKey] = "fast";
        phone[GraphicsPresets.Key] = RetiredLowLean;
        phone[GraphicsPresets.RevisionKey] = "18";

        AssertThat(GraphicsPresets.Upgrade(phone)).IsTrue();
        AssertThat(phone[GraphicsPresets.Key]).IsEqual(GraphicsPresets.UltraLow);
        AssertThat(phone[Refii.Models.Engine_ShaderVariant.NormalMapsKey]).IsEqual("off");
        AssertThat(GraphicsPresets.Current(phone)).IsEqual(GraphicsPresets.UltraLow);

        // Non-UltraLow presets reset lean-only overrides on upgrade from revision 18.
        var balanced18 = new Dictionary<string, string>();
        GraphicsPresets.Apply(GraphicsPresets.Balanced, balanced18);
        balanced18["lite_fog"] = "table";
        balanced18[GraphicsPresets.RevisionKey] = "18";
        AssertThat(GraphicsPresets.Upgrade(balanced18)).IsTrue();
        AssertThat(balanced18["lite_fog"]).IsEqual(RuntimeCVarSet.DefaultOf("lite_fog"));
    }
}
