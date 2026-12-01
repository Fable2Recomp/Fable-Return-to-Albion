using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GdUnit4;
using Refii.Launcher.Core;
using static GdUnit4.Assertions;

namespace Refii.Tests.Launcher;

/// <summary>
/// Verifies unified 5-tier <see cref="GraphicsPresets"/> round-tripping on desktop Forward+,
/// <c>custom</c> transition, Look &amp; texture upscaling independence, first-install <c>Balanced</c>
/// default, lossless-key exclusion, capability filtering, and legacy <c>performance_preset</c> migration.
/// </summary>
[TestSuite]
public sealed class DesktopGraphicsPresetsTests
{
	[BeforeTest]
	public void UseDesktopForwardPlus() => SettingMetadata.CapabilitiesOverride = SettingMetadata.DesktopForwardPlus;

	[AfterTest]
	public void RestorePlatform() => SettingMetadata.CapabilitiesOverride = null;

	[TestCase]
	public void AllFiveNamedPresets_ApplyAndRoundTripCleanly()
	{
		var values = new Dictionary<string, string>(StringComparer.Ordinal);

		foreach (string preset in GraphicsPresets.Order)
		{
			AssertThat(GraphicsPresets.Apply(preset, values)).IsTrue();
			AssertThat(GraphicsPresets.Current(values)).IsEqual(preset);
			AssertThat(values[GraphicsPresets.Key]).IsEqual(preset);
		}
	}

	[TestCase]
	public void AllForwardAndMobileMembersExistInCVarSetAndContainNoLosslessKeys()
	{
		string[] forbidden =
		{
			"lite_bake_variants", "lite_material_folds", "lite_terrain_single_fetch",
			"lite_skip_black_lights", "lite_fold_fable_model", "lite_vegetation_folds",
			"lite_fog_trims", "lite_fable_ambient_off", "android_opaque_front_to_back",
			"android_sun_shadow_skip_beyond_fade", "android_sun_shadow_skip_facing_away",
			"android_lamp_skip_out_of_range", "android_displacement_in_view",
			"android_displacement_rect", "mesh_auto_lod_far", "occlusion_culling",
			"stable_light_counts", "canvas_lean", "sky_radiance_lean",
			"android_pipeline_warmup", "android_guest_prime_core", "android_dotnet_gc",
			"android_loh_compaction", "anim_collapse_constant_tracks", "fx_prefetch_prepare",
			"android_render_thread", "entity_create_budget_ms", "far_rig_pose_hz",
			"entity_still_reconcile_scale", "fx_no_depth_reads",
			"tree_billboard_turn_degrees", "tree_far_reach",
		};

		foreach (SettingCapabilities caps in new[] { SettingMetadata.DesktopForwardPlus, SettingMetadata.MobilePhone })
		{
			foreach (string key in GraphicsPresets.MembersFor(caps))
			{
				RuntimeCVarDefinition? def = RuntimeCVarSet.All.FirstOrDefault(d => d.Name == key);
				AssertThat(def).OverrideFailureMessage($"Missing CVar '{key}'").IsNotNull();
				AssertThat(def!.IsSupportedBy(caps))
					.OverrideFailureMessage($"Preset member '{key}' unsupported on {caps}").IsTrue();
				AssertThat(forbidden.Contains(key))
					.OverrideFailureMessage($"Lossless/no-op key '{key}' leaked into preset members for {caps}").IsFalse();
			}
		}
	}

	[TestCase]
	public void ModifyingAnyMemberSetting_TransitionsToCustomAndRestoringReturnsPreset()
	{
		var model = new RuntimeSettingsModel();
		AssertThat(model.ApplyGraphicsPreset(GraphicsPresets.Balanced)).IsTrue();
		AssertThat(model.CurrentGraphicsPreset()).IsEqual(GraphicsPresets.Balanced);
		AssertThat(model.CurrentLightingPreset()).IsEqual("balanced");

		// Flip SDFGI on -> switches to Custom
		model.Values["sdfgi_enabled"] = "true";
		AssertThat(model.RefreshGraphicsPreset("sdfgi_enabled")).IsTrue();
		AssertThat(model.CurrentGraphicsPreset()).IsEqual(GraphicsPresets.Custom);
		AssertThat(model.Values[GraphicsPresets.Key]).IsEqual(GraphicsPresets.Custom);

		// Restore SDFGI off -> returns to Balanced
		model.Values["sdfgi_enabled"] = "false";
		AssertThat(model.RefreshGraphicsPreset("sdfgi_enabled")).IsTrue();
		AssertThat(model.CurrentGraphicsPreset()).IsEqual(GraphicsPresets.Balanced);
	}

	[TestCase]
	public void ApplyingPresets_PreservesLookAndTextureUpscalingChoice()
	{
		var model = new RuntimeSettingsModel();
		model.Values["lighting_model"] = "modern";
		model.Values["materials_modernized"] = "true";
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
	public void FirstInstallDefault_UsesBalancedOnDesktopSystems()
	{
		AssertThat(GraphicsPresets.DefaultPreset).IsEqual(GraphicsPresets.Balanced);
		AssertThat(GraphicsPresets.SelectInitialDesktopPreset("Intel(R) Arc(TM) 140V GPU", isIntegratedGpu: true))
			.IsEqual(GraphicsPresets.Balanced);
		AssertThat(GraphicsPresets.SelectInitialDesktopPreset("NVIDIA GeForce RTX 4080", isIntegratedGpu: false))
			.IsEqual(GraphicsPresets.Balanced);

		string dir = Path.Combine(TestTemp.Root, "refii-desktop-preset-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(dir);
		try
		{
			string configPath = Path.Combine(dir, "refii.toml");
			bool ok = RuntimeConfig.EnsureDefaults(configPath, out string error);
			AssertThat(error).IsEmpty();
			AssertThat(ok).IsTrue();

			SortedDictionary<string, string> read = RuntimeConfig.ReadValues(configPath);
			AssertThat(read[GraphicsPresets.Key]).IsEqual(GraphicsPresets.Balanced);
			AssertThat(GraphicsPresets.Current(read)).IsEqual(GraphicsPresets.Balanced);
			AssertThat(read["render_scaler"]).IsEqual("fsr");
			AssertThat(read["fsr_quality"]).IsEqual("ultra_quality");
			AssertThat(read["sdfgi_enabled"]).IsEqual("false");
			AssertThat(read["placed_shadow_limit"]).IsEqual("2");
			AssertThat(read["water_quality"]).IsEqual("balanced");
			AssertThat(read["occlusion_culling"]).IsEqual("auto");
			AssertThat(read.ContainsKey("omni_shadow_mode")).IsFalse();
			AssertThat(read.ContainsKey(GraphicsPresets.LegacyDesktopKey)).IsFalse();
		}
		finally
		{
			Directory.Delete(dir, true);
		}
	}

	[TestCase]
	public void PresetsScaleCubeShadowLimits_AndMigrateLegacyDesktopConfigsCleanly()
	{
		AssertThat(GraphicsPresets.Revision).IsEqual(22);
		AssertThat(GraphicsPresets.Values(GraphicsPresets.UltraLow)!["shader_variant"]).IsEqual("ultra_low");
		AssertThat(GraphicsPresets.Values(GraphicsPresets.UltraLow)!["placed_light_shadows"]).IsEqual("false");
		AssertThat(GraphicsPresets.Values(GraphicsPresets.Low)!["shader_variant"]).IsEqual("lite");
		AssertThat(GraphicsPresets.Values(GraphicsPresets.Low)!["placed_light_shadows"]).IsEqual("true");
		AssertThat(GraphicsPresets.Values(GraphicsPresets.Low)!["placed_shadow_limit"]).IsEqual("1");
		AssertThat(GraphicsPresets.Values(GraphicsPresets.Balanced)!["placed_shadow_limit"]).IsEqual("2");
		AssertThat(GraphicsPresets.Values(GraphicsPresets.High)!["placed_shadow_limit"]).IsEqual("4");
		AssertThat(GraphicsPresets.Values(GraphicsPresets.Ultra)!["placed_shadow_limit"]).IsEqual("8");
		AssertThat(GraphicsPresets.Values(GraphicsPresets.UltraLow)!["water_quality"]).IsEqual("low");
		AssertThat(GraphicsPresets.Values(GraphicsPresets.Low)!["water_quality"]).IsEqual("low");
		AssertThat(GraphicsPresets.Values(GraphicsPresets.Balanced)!["water_quality"]).IsEqual("balanced");
		AssertThat(GraphicsPresets.Values(GraphicsPresets.High)!["water_quality"]).IsEqual("high");
		AssertThat(GraphicsPresets.Values(GraphicsPresets.Ultra)!["water_quality"]).IsEqual("ultra");
		AssertThat(GraphicsPresets.Values(GraphicsPresets.UltraLow)!["corpse_lifetime_seconds"]).IsEqual("0");
		AssertThat(GraphicsPresets.Values(GraphicsPresets.Low)!["corpse_lifetime_seconds"]).IsEqual("10");
		AssertThat(GraphicsPresets.Values(GraphicsPresets.Balanced)!["corpse_lifetime_seconds"]).IsEqual("45");
		AssertThat(GraphicsPresets.Values(GraphicsPresets.High)!["corpse_lifetime_seconds"]).IsEqual("120");
		AssertThat(GraphicsPresets.Values(GraphicsPresets.Ultra)!["corpse_lifetime_seconds"]).IsEqual("300");

		foreach (string preset in GraphicsPresets.Order)
		{
			AssertThat(GraphicsPresets.Values(preset)!.ContainsKey("omni_shadow_mode")).IsFalse();
		}

		// Legacy desktop Revision-1 Balanced install (performance_preset + omni_shadow_mode) migrates cleanly to unified Revision 22 Balanced.
		var rev1Balanced = new Dictionary<string, string>(GraphicsPresets.Values(GraphicsPresets.Balanced)!, StringComparer.Ordinal)
		{
			[GraphicsPresets.LegacyDesktopKey] = "balanced",
			[GraphicsPresets.LegacyDesktopRevisionKey] = "1",
			["omni_shadow_mode"] = "dual_paraboloid",
		};
		rev1Balanced.Remove("placed_shadow_limit");
		rev1Balanced.Remove("water_quality");
		rev1Balanced.Remove("corpse_lifetime_seconds");

		AssertThat(GraphicsPresets.Upgrade(rev1Balanced)).IsTrue();
		AssertThat(rev1Balanced[GraphicsPresets.Key]).IsEqual(GraphicsPresets.Balanced);
		AssertThat(rev1Balanced[GraphicsPresets.RevisionKey]).IsEqual("22");
		AssertThat(rev1Balanced["placed_shadow_limit"]).IsEqual("2");
		AssertThat(rev1Balanced["water_quality"]).IsEqual("balanced");
		AssertThat(rev1Balanced["corpse_lifetime_seconds"]).IsEqual("45");
		AssertThat(rev1Balanced["sun_shadow_splits"]).IsEqual("4");
		AssertThat(rev1Balanced["sun_shadow_filter"]).IsEqual("3");
		AssertThat(rev1Balanced[Refii.Physics.Engine_ClothBody.DistanceScaleKey]).IsEqual("1.25");
		AssertThat(rev1Balanced.ContainsKey("omni_shadow_mode")).IsFalse();
		AssertThat(rev1Balanced.ContainsKey(GraphicsPresets.LegacyDesktopKey)).IsFalse();
		AssertThat(rev1Balanced.ContainsKey(GraphicsPresets.LegacyDesktopRevisionKey)).IsFalse();

		// Legacy desktop Custom config preserves custom overrides across migration to graphics_preset = custom.
		var rev1Custom = new Dictionary<string, string>(StringComparer.Ordinal)
		{
			[GraphicsPresets.LegacyDesktopKey] = "custom",
			[GraphicsPresets.LegacyDesktopRevisionKey] = "6",
			["omni_shadow_mode"] = "dual_paraboloid",
			["placed_shadow_limit"] = "6",
			["water_quality"] = "ultra",
		};
		AssertThat(GraphicsPresets.Upgrade(rev1Custom)).IsTrue();
		AssertThat(rev1Custom[GraphicsPresets.Key]).IsEqual(GraphicsPresets.Custom);
		AssertThat(rev1Custom[GraphicsPresets.RevisionKey]).IsEqual("22");
		AssertThat(rev1Custom["placed_shadow_limit"]).IsEqual("6");
		AssertThat(rev1Custom["water_quality"]).IsEqual("ultra");
		AssertThat(rev1Custom.ContainsKey("omni_shadow_mode")).IsFalse();
		AssertThat(rev1Custom.ContainsKey(GraphicsPresets.LegacyDesktopKey)).IsFalse();

		// PickWarning is touch-only (null on desktop Ultra).
		AssertThat(GraphicsPresets.PickWarning(GraphicsPresets.Ultra)).IsNull();
	}

	[TestCase]
	public void UnifiedPresetCVarIsOfferedOnBothDesktopAndMobile_WhileLegacyKeysRemainAbsent()
	{
		RuntimeCVarDefinition presetDef = RuntimeCVarSet.All.First(d => d.Name == GraphicsPresets.Key);
		RuntimeCVarDefinition revDef = RuntimeCVarSet.All.First(d => d.Name == GraphicsPresets.RevisionKey);

		SettingMetadata.CapabilitiesOverride = SettingMetadata.DesktopForwardPlus;
		AssertThat(RuntimeConfig.ShouldShowCVar(presetDef)).IsTrue();
		AssertThat(RuntimeConfig.ShouldWriteCVar(presetDef)).IsTrue();
		AssertThat(RuntimeConfig.ShouldShowCVar(revDef)).IsFalse();
		AssertThat(RuntimeConfig.ShouldWriteCVar(revDef)).IsTrue();

		SettingMetadata.CapabilitiesOverride = SettingMetadata.MobilePhone;
		AssertThat(RuntimeConfig.ShouldShowCVar(presetDef)).IsTrue();
		AssertThat(RuntimeConfig.ShouldWriteCVar(presetDef)).IsTrue();
		AssertThat(RuntimeConfig.ShouldShowCVar(revDef)).IsFalse();
		AssertThat(RuntimeConfig.ShouldWriteCVar(revDef)).IsTrue();

		AssertThat(RuntimeCVarSet.All.Any(d => d.Name == GraphicsPresets.LegacyDesktopKey)).IsFalse();
	}
}
