namespace Refii.Tests.Launcher;

using System.Collections.Generic;
using System.Linq;
using GdUnit4;
using Refii.AndroidRuntime;
using Refii.Launcher.Core;
using static GdUnit4.Assertions;

/// <summary>Android's five choices share the launcher and renderer with desktop.</summary>
[TestSuite]
public sealed class AndroidGraphicsPresetTests
{
    private const SettingCapabilities Phone = SettingMetadata.MobilePhone;
    private const SettingCapabilities OtherTouch = Phone & ~SettingCapabilities.AndroidOs;
    private const SettingCapabilities MobileDesktop = SettingCapabilities.DesktopWindow | SettingCapabilities.MobileRenderer;

    /// <summary>Mobile renderer selection alone must not opt a desktop into phone defaults.</summary>
    [TestCase]
    public void AndroidHasItsOwnQualityBudget()
    {
        var desktop = GraphicsPresets.Values(GraphicsPresets.High, MobileDesktop)!;
        var touch = GraphicsPresets.Values(GraphicsPresets.High, OtherTouch)!;
        var phone = GraphicsPresets.Values(GraphicsPresets.High, Phone)!;
        AssertThat(desktop["sun_shadow_distance"]).IsEqual("120");
        AssertThat(touch["tree_billboard_start_scale"]).IsEqual("3");
        AssertThat(phone["sun_shadow_distance"]).IsEqual("100");
        AssertThat(phone["tree_cluster_lod"]).IsEqual("true");
        AssertThat(phone["tree_trunk_lod"]).IsEqual("true");
        AssertThat(phone["tree_billboard_start_scale"]).IsEqual("1.5");
        AssertThat(GraphicsPresets.Summary(GraphicsPresets.High, Phone)).Contains("100 m");
    }

    /// <summary>Every tier owns the same settings, including the ones Ultra Low simplifies.</summary>
    [TestCase]
    public void SwitchingTiersRestoresDetailWithoutChangingIndependentSettings()
    {
        var values = new Dictionary<string, string>
        {
            ["max_fps"] = "60",
            ["lighting_model"] = "modern",
            ["texture_upscaling_enabled"] = "false",
        };
        var keys = GraphicsPresets.MembersFor(Phone).ToHashSet();
        foreach (string tier in GraphicsPresets.Order)
        {
            AssertThat(keys.SetEquals(GraphicsPresets.Values(tier, Phone)!.Keys)).IsTrue();
            GraphicsPresets.Apply(tier, values, Phone);
            AssertThat(values["max_fps"]).IsEqual("60");
            AssertThat(values["lighting_model"]).IsEqual("modern");
            AssertThat(values["texture_upscaling_enabled"]).IsEqual("false");
            AssertThat(GraphicsPresets.Current(values, Phone)).IsEqual(tier);
            AssertThat(values["foliage_density"] is "0.75" or "1").IsTrue();
        }

        AssertThat(values[Refii.Entities.Engine_CharacterLevers.FarSinglePassKey]).IsEqual("0");
        AssertThat(values["tree_billboards"]).IsEqual("true");
        AssertThat(values["tree_billboard_start_scale"]).IsEqual("1.5");
        AssertThat(values["placed_light_shadows"]).IsEqual("false");
        AssertThat(values["placed_shadow_limit"]).IsEqual("2");
        AssertThat(values["water_quality"]).IsEqual("high");
        AssertThat(values["mesh_lod_pixels"]).IsEqual("0.75");
        AssertThat(values["prop_cull_distance_scale"]).IsEqual("1.15");
        AssertThat(values["tree_shadow_reach"]).IsEqual("stated");
        AssertThat(values["sun_shadow_map"]).IsEqual("2048");
        AssertThat(values["hdr_2d"]).IsEqual("false");
        AssertThat(values["placed_light_limit"]).IsEqual("32");
        AssertThat(values["sun_shadow_distance"]).IsEqual("100");
        AssertThat(values["sun_shadow_reach_scale"]).IsEqual("0.75");
        AssertThat(values["tree_trunk_lod"]).IsEqual("true");
        AssertThat(values["tree_cluster_lod"]).IsEqual("true");
        AssertThat(values[Refii.Lighting.Engine_LeanModern.Key]).IsEqual("true");
        AssertThat(values["entity_draw_distance_scale"]).IsEqual("1.5");
        AssertThat(GraphicsPresets.Summary(GraphicsPresets.Ultra, Phone)).Contains("100 m");
        GraphicsPresets.Apply(GraphicsPresets.UltraLow, values, Phone);
        AssertThat(values[Refii.Entities.Engine_CharacterLevers.FarSinglePassKey]).IsEqual("15");
        AssertThat(values["placed_light_shadows"]).IsEqual("false");
        AssertThat(values["tree_billboards"]).IsEqual("true");
        AssertThat(values["corpse_lifetime_seconds"]).IsEqual("10");
        values[Refii.Entities.Engine_CharacterLevers.FarSinglePassKey] = "0";
        AssertThat(GraphicsPresets.Current(values, Phone)).IsEqual(GraphicsPresets.Custom);
    }

    /// <summary>Profiles saved by the shared mobile table migrate once without resetting personal choices.</summary>
    [TestCase]
    public void OnlyAnUnmodifiedFormerPhonePresetIsUpgraded()
    {
        foreach (string tier in GraphicsPresets.Order)
        {
            var values = new Dictionary<string, string> { ["max_fps"] = "40", ["texture_upscaling_enabled"] = "false" };
            GraphicsPresets.Apply(tier, values, OtherTouch);
            var custom = new Dictionary<string, string>(values) { ["render_scale_percent"] = "55" };
            var edited = new Dictionary<string, string>(values) { [Refii.Entities.Engine_CharacterLevers.LodBiasKey] = "1.8" };
            AssertThat(GraphicsPresets.Upgrade(custom, Phone)).IsFalse();
            AssertThat(GraphicsPresets.Upgrade(edited, Phone)).IsFalse();
            AssertThat(GraphicsPresets.Upgrade(values, MobileDesktop)).IsFalse();
            AssertThat(GraphicsPresets.Upgrade(values, Phone)).IsTrue();
            AssertThat(GraphicsPresets.Current(values, Phone)).IsEqual(tier);
            AssertThat(values["max_fps"]).IsEqual("40");
            AssertThat(values["texture_upscaling_enabled"]).IsEqual("false");
            AssertThat(GraphicsPresets.Upgrade(values, Phone)).IsFalse();
        }
    }

    /// <summary>First run selects an appropriate phone tier and never opts into Ultra.</summary>
    [TestCase]
    public void PhoneRecommendationsKeepTheThirtyFpsCap()
    {
        AssertThat(AndroidPhoneLauncher.FirstPreset("Adreno (TM) 640").Preset).IsEqual(GraphicsPresets.UltraLow);
        AssertThat(AndroidPhoneLauncher.FirstPreset("Adreno (TM) 650").Preset).IsEqual(GraphicsPresets.Low);
        AssertThat(AndroidPhoneLauncher.FirstPreset("Adreno (TM) 740").Preset).IsEqual(GraphicsPresets.Balanced);
        AssertThat(AndroidPhoneLauncher.FirstPreset("Adreno (TM) 830").Preset).IsEqual(GraphicsPresets.High);
        AssertThat(AndroidPhoneLauncher.FirstPreset("Adreno (TM) 830").Cap).IsEqual("30");
        AssertThat(AndroidPhoneLauncher.FirstPreset("unknown").Preset).IsEqual(GraphicsPresets.Balanced);

        long aynThorBytes = 7363580L * 1024L;
        AssertThat(AndroidPhoneLauncher.RecommendedPresetFor("Adreno (TM) 740", 6L << 30, isAndroid: true))
            .IsEqual(GraphicsPresets.UltraLow);
        AssertThat(AndroidPhoneLauncher.RecommendedPresetFor("Adreno (TM) 740", aynThorBytes, isAndroid: true))
            .IsEqual(GraphicsPresets.Low);
        AssertThat(AndroidPhoneLauncher.RecommendedPresetFor("Adreno (TM) 640", aynThorBytes, isAndroid: true))
            .IsEqual(GraphicsPresets.UltraLow);
        AssertThat(AndroidPhoneLauncher.RecommendedPresetFor("Adreno (TM) 740", 11L << 30, isAndroid: true))
            .IsEqual(GraphicsPresets.Balanced);
        AssertThat(AndroidPhoneLauncher.RecommendedPresetFor("Adreno (TM) 740", aynThorBytes, isAndroid: false))
            .IsEqual(GraphicsPresets.Balanced);
    }

    /// <summary>Use the phone screen as the High and Ultra reference without affecting desktop windows.</summary>
    [TestCase]
    public void ResolutionUsesTheConfiguredReferenceHeight()
    {
        var previous = SettingMetadata.CapabilitiesOverride;
        try
        {
            var values = new Dictionary<string, string> { ["display_resolution"] = "1920x900" };
            SettingMetadata.CapabilitiesOverride = Phone;
            foreach ((string name, int expected) in new[] { ("ultra_low", 288), ("low", 324), ("balanced", 360), ("high", 724), ("ultra", 810) })
            {
                GraphicsPresets.Apply(name, values, Phone);
                AssertThat(values[Refii.Game.GameCanvasResolution.Key]).IsEqual("false");
                var settings = Refii.Game.GameWindowSettings.FromValues(values, "refii.toml");
                var quality = settings.ResolveRoot3DQuality(new Godot.Vector2I(2340, 1080), true, true);
                AssertThat(Godot.Mathf.RoundToInt(1080 * quality.ScalingScale)).IsEqual(expected);
            }

            SettingMetadata.CapabilitiesOverride = MobileDesktop;
            AssertThat(Refii.Game.GameWindowSettings.FromValues(values, "refii.toml").Size.Y).IsEqual(900);
            AssertThat(Refii.Game.GameWindowSettings.FromValues(values, "refii.toml").MatchWindowResolution).IsFalse();
        }
        finally
        {
            SettingMetadata.CapabilitiesOverride = previous;
        }
    }

    /// <summary>Reset must keep the same memory and lighting defaults as first installation.</summary>
    [TestCase]
    public void ResetUsesThePhoneInstallationDefaults()
    {
        var original = SettingMetadata.CapabilitiesOverride;
        string directory = System.IO.Path.Combine(Refii.Tests.TestTemp.Root, System.Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(directory);
        try
        {
            SettingMetadata.CapabilitiesOverride = Phone;
            string file = System.IO.Path.Combine(directory, "refii.toml");
            AndroidPhoneLauncher.EnsureConfigSeeded(file);
            var initial = RuntimeConfig.ReadValues(file);
            var model = new RuntimeSettingsModel();
            model.ReloadFromPaths(file, System.IO.Path.Combine(directory, "refiii.toml"));
            model.ApplyGraphicsPreset(GraphicsPresets.Ultra);
            model.ResetAllToDefaults();
            AssertThat(model.CurrentGraphicsPreset()).IsEqual(GraphicsPresets.InitialPreset);
            AssertThat(model.Values["max_fps"]).IsEqual("30");
            AssertThat(model.Values["terrain_ao_resolution"]).IsEqual("2048");
            AssertThat(model.Values["region_cache_budget_mb"]).IsEqual("0");
            foreach (string key in new[] { "sun_shadow_splits", "shader_warmup_enabled", "texture_orm_enabled", "terrain_ao_resolution", "baked_ao_enabled" })
            {
                AssertThat(model.Values[key]).IsEqual(initial[key]);
                AssertThat(SettingMetadata.TabDefaults(GraphicsPresets.Custom)![key]).IsEqual(initial[key]);
                AssertThat(SettingMetadata.Baseline(key)).IsEqual(initial[key]);
            }
        }
        finally
        {
            SettingMetadata.CapabilitiesOverride = original;
            System.IO.Directory.Delete(directory, true);
        }
    }

    /// <summary>Use mobile ground lighting and avoid carrying enhanced textures across fast travel.</summary>
    [TestCase]
    public void AndroidMemoryDefaultsStayOutsideTheQualityTiers()
    {
        var budget = AndroidGraphicsPresets.Settings(true).Single(d => d.Name == "region_cache_budget_mb");
        AssertThat(AndroidGraphicsPresets.Settings(false).Any(d => d.Name == budget.Name)).IsFalse();
        var original = SettingMetadata.CapabilitiesOverride;
        try
        {
            SettingMetadata.CapabilitiesOverride = Phone;
            AssertThat(SettingMetadata.Classify(budget).Range!.Value.Min).IsEqual(0.0);
        }
        finally
        {
            SettingMetadata.CapabilitiesOverride = original;
        }
        AssertThat(budget.IsSupportedBy(Phone)).IsTrue();
        AssertThat(budget.IsSupportedBy(MobileDesktop)).IsFalse();
        AssertThat(budget.IsSupportedBy(SettingMetadata.DesktopForwardPlus)).IsFalse();
        AssertThat(budget.DefaultValue).IsEqual("0");
        var values = new Dictionary<string, string> { ["region_cache_budget_mb"] = "96", ["terrain_ao_resolution"] = "4096" };
        foreach (string preset in GraphicsPresets.Order)
        {
            GraphicsPresets.Apply(preset, values, Phone);
            AssertThat(values["region_cache_budget_mb"]).IsEqual("96");
            AssertThat(values["terrain_ao_resolution"]).IsEqual("4096");
        }
    }

    /// <summary>Full desktop rewrites must preserve an explicit engine cache budget without adding one.</summary>
    [TestCase]
    public void DesktopCacheBudgetIsStillOptional()
    {
        var previous = SettingMetadata.CapabilitiesOverride;
        string path = System.IO.Path.Combine(Refii.Tests.TestTemp.Root, System.Guid.NewGuid().ToString("N") + ".toml");
        try
        {
            SettingMetadata.CapabilitiesOverride = MobileDesktop;
            var values = new Dictionary<string, string>();
            AssertThat(RuntimeConfig.WriteValues(path, values, out _)).IsTrue();
            AssertThat(RuntimeConfig.ReadValues(path).ContainsKey("region_cache_budget_mb")).IsFalse();
            values["region_cache_budget_mb"] = "128";
            AssertThat(RuntimeConfig.WriteValues(path, values, out _)).IsTrue();
            AssertThat(RuntimeConfig.ReadValues(path)["region_cache_budget_mb"]).IsEqual("128");
        }
        finally
        {
            SettingMetadata.CapabilitiesOverride = previous;
            System.IO.File.Delete(path);
        }
    }

    /// <summary>Only devices above the tested 12 GiB class opt into ground AO baking on installation.</summary>
    [TestCase]
    public void GroundBakeKeepsHeadroomForEnhancedTextures()
    {
        AssertThat(AndroidPhoneLauncher.BakedAoForMemory(0)).IsEqual("false");
        AssertThat(AndroidPhoneLauncher.BakedAoForMemory(8L << 30)).IsEqual("false");
        AssertThat(AndroidPhoneLauncher.BakedAoForMemory(12L << 30)).IsEqual("false");
        AssertThat(AndroidPhoneLauncher.BakedAoForMemory(16L << 30)).IsEqual("true");
        var values = new Dictionary<string, string> { ["baked_ao_enabled"] = "true", ["texture_upscaling_enabled"] = "true" };
        foreach (string preset in GraphicsPresets.Order)
        {
            GraphicsPresets.Apply(preset, values, Phone);
            AssertThat(values["baked_ao_enabled"]).IsEqual("true");
            AssertThat(values["texture_upscaling_enabled"]).IsEqual("true");
        }
    }

    /// <summary>Upgrade the original pair of lighting defaults only on an unedited Android preset.</summary>
    [TestCase]
    public void PreviousStockLightingUpgradesOnce()
    {
        var original = SettingMetadata.CapabilitiesOverride;
        try
        {
            SettingMetadata.CapabilitiesOverride = Phone;
            var values = new Dictionary<string, string>
            {
                ["baked_ao_enabled"] = "true", ["terrain_ao_resolution"] = "4096",
                ["max_fps"] = "40", ["texture_upscaling_enabled"] = "true",
            };
            GraphicsPresets.Apply(GraphicsPresets.High, values, OtherTouch);
            var earlier = new Dictionary<string, string>(values) { [GraphicsPresets.RevisionKey] = "32" };
            var custom = new Dictionary<string, string>(earlier) { [GraphicsPresets.Key] = GraphicsPresets.Custom };
            var desktop = new Dictionary<string, string>(earlier);
            AssertThat(GraphicsPresets.Upgrade(earlier, Phone)).IsTrue();
            AssertThat(earlier["baked_ao_enabled"]).IsEqual("false");
            AssertThat(earlier["terrain_ao_resolution"]).IsEqual("2048");
            AssertThat(GraphicsPresets.Upgrade(custom, Phone)).IsTrue();
            AssertThat(custom["baked_ao_enabled"]).IsEqual("true");
            AssertThat(custom["terrain_ao_resolution"]).IsEqual("4096");
            AssertThat(GraphicsPresets.Upgrade(desktop, MobileDesktop)).IsTrue();
            AssertThat(desktop["baked_ao_enabled"]).IsEqual("true");
            AssertThat(desktop["terrain_ao_resolution"]).IsEqual("4096");
            var edited = new Dictionary<string, string>(values) { ["terrain_ao_resolution"] = "1024" };
            AssertThat(GraphicsPresets.Upgrade(values, Phone)).IsTrue();
            AssertThat(values["baked_ao_enabled"]).IsEqual("false");
            AssertThat(values["terrain_ao_resolution"]).IsEqual("2048");
            AssertThat(values["max_fps"]).IsEqual("40");
            AssertThat(values["texture_upscaling_enabled"]).IsEqual("true");
            values["baked_ao_enabled"] = "true";
            AssertThat(GraphicsPresets.Upgrade(values, Phone)).IsFalse();
            AssertThat(values["baked_ao_enabled"]).IsEqual("true");
            AssertThat(GraphicsPresets.Upgrade(edited, Phone)).IsTrue();
            AssertThat(edited["terrain_ao_resolution"]).IsEqual("1024");
            AssertThat(edited["baked_ao_enabled"]).IsEqual("true");
        }
        finally
        {
            SettingMetadata.CapabilitiesOverride = original;
        }
    }

    /// <summary>Opening a game must not copy its automatic changes over a different title's custom values.</summary>
    [TestCase]
    public void PhoneUpgradeLeavesTheOtherGamesCustomSettingsAlone()
    {
        var original = SettingMetadata.CapabilitiesOverride;
        string directory = System.IO.Path.Combine(Refii.Tests.TestTemp.Root, System.Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(directory);
        try
        {
            SettingMetadata.CapabilitiesOverride = Phone;
            var active = Refii.Core.Engine_Title.Active;
            var sibling = active == Refii.Core.Engine_Title.Fable2 ? Refii.Core.Engine_Title.Fable3 : Refii.Core.Engine_Title.Fable2;
            string path = System.IO.Path.Combine(directory, active.ConfigFileName);
            string other = System.IO.Path.Combine(directory, sibling.ConfigFileName);
            var values = new Dictionary<string, string>();
            GraphicsPresets.Apply(GraphicsPresets.High, values, OtherTouch);
            AssertThat(RuntimeConfig.WriteValuesForTitle(active, path, values, out _)).IsTrue();
            values[GraphicsPresets.Key] = GraphicsPresets.Custom;
            values["sun_shadow_distance"] = "60";
            AssertThat(RuntimeConfig.WriteValuesForTitle(sibling, other, values, out _)).IsTrue();
            AndroidPhoneLauncher.Prepare(directory, null);
            AssertThat(RuntimeConfig.ReadValues(path)["sun_shadow_distance"]).IsEqual("100");
            AssertThat(RuntimeConfig.ReadValues(other)["sun_shadow_distance"]).IsEqual("60");
        }
        finally
        {
            SettingMetadata.CapabilitiesOverride = original;
            System.IO.Directory.Delete(directory, true);
        }
    }
}
