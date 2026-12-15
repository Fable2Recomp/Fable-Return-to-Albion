using System;
using System.Collections.Generic;
using System.Linq;
using GdUnit4;
using Refii.AndroidRuntime;
using Refii.Launcher.Core;
using static GdUnit4.Assertions;

namespace Refii.Tests.Launcher;

/// <summary>
/// Verifies desktop vs. mobile platform filtering, 5-tab + Developer tab organization, progressive
/// disclosure, contextual visibility, window-mode composition, cross-tab search, and keybinding slot editing.
/// </summary>
[TestSuite]
public sealed class SettingsPanelTabsAndPlatformFilterTests
{
	[AfterTest]
	public void RestorePlatform() => SettingMetadata.CapabilitiesOverride = null;

	[TestCase]
	public void EveryExplicitPresentationNamesADefinedSetting()
	{
		// A presentation is looked up by the cvar's own name, so a key that names no cvar never
		// applies and the setting falls to the default classification (coop_split_orientation).
		var defined = RuntimeCVarSet.All.Select(d => d.Name).ToHashSet(StringComparer.Ordinal);
		var unmatched = SettingMetadata.ExplicitNames.Where(name => !defined.Contains(name)).ToList();
		AssertThat(unmatched.Count)
			.OverrideFailureMessage("presentations naming no setting: " + string.Join(", ", unmatched))
			.IsEqual(0);
	}

	[TestCase]
	public void DesktopHidesEveryMobileAndTouchOnlyCVarAndExposesMatchWindowResolution()
	{
		SettingMetadata.CapabilitiesOverride = SettingMetadata.DesktopForwardPlus;

		var mobileRestricted = RuntimeCVarSet.All
			.Where(d => (d.Capabilities & (SettingCapabilities.MobileRenderer | SettingCapabilities.Touch | SettingCapabilities.AndroidOs)) != 0)
			.ToList();
		AssertThat(mobileRestricted.Count).IsGreaterEqual(25);
		foreach (RuntimeCVarDefinition def in mobileRestricted)
		{
			AssertThat(RuntimeConfig.ShouldShowCVar(def))
				.OverrideFailureMessage($"Restricted key '{def.Name}' ({def.Capabilities}) leaked onto desktop")
				.IsFalse();
		}

		// Promoted cross-platform CVars are visible on Desktop
		foreach (string promoted in new[]
		{
			"fps_counter", Refii.Game.GameStartup.SkipVideosKey, "vibration_strength", "shader_variant",
			"tree_billboards", Refii.Textures.Engine_CompositeCache.ConfigKey,
		})
		{
			RuntimeCVarDefinition def = RuntimeCVarSet.All.First(d => d.Name == promoted);
			AssertThat(RuntimeConfig.ShouldShowCVar(def))
				.OverrideFailureMessage($"Promoted cross-platform key '{promoted}' should be shown on desktop")
				.IsTrue();
		}

		// Fixed metadata bugs: coop_split_screen_orientation & padmap_/padmap2_
		RuntimeCVarDefinition splitOrient = RuntimeCVarSet.All.First(d => d.Name == "coop_split_screen_orientation");
		SettingPresentation splitMeta = SettingMetadata.Classify(splitOrient);
		AssertThat(splitMeta.Tab).IsEqual(SettingsTab.Gameplay);
		AssertThat(splitMeta.Tier).IsEqual(SettingTier.Essential);
		AssertThat(splitMeta.Section).IsEqual("Co-op & Online Multiplayer");

		RuntimeCVarDefinition p1 = RuntimeCVarSet.All.First(d => d.Name == Refii.Core.Engine_PadRemap.SettingKey(1, Refii.Core.PadInput.A));
		RuntimeCVarDefinition p2 = RuntimeCVarSet.All.First(d => d.Name == Refii.Core.Engine_PadRemap.SettingKey(2, Refii.Core.PadInput.A));
		AssertThat(SettingMetadata.Classify(p1).Section).IsEqual("Player 1 Controller Remap");
		AssertThat(SettingMetadata.Classify(p2).Section).IsEqual("Player 2 Controller Remap");

		// Newly registered CVars + Ultra Low shader option
		foreach (string newlyRegistered in new[]
		{
			Refii.Textures.Engine_CompositeCache.ConfigKey, "touch_opacity", "hide_touch_controls", Refii.Launcher.LauncherApp.SkipLauncherKey, "lite_extra_defines",
		})
		{
			AssertThat(RuntimeCVarSet.All.Any(d => d.Name == newlyRegistered))
				.OverrideFailureMessage($"Newly registered key '{newlyRegistered}' missing")
				.IsTrue();
		}

		RuntimeCVarDefinition shaderVariant = RuntimeCVarSet.All.First(d => d.Name == "shader_variant");
		AssertThat(RuntimeSettingsModel.OptionsFor(shaderVariant, new Dictionary<string, string>()).Any(o => o.Value == "ultra_low")).IsTrue();

		RuntimeCVarDefinition resDef = RuntimeCVarSet.All.First(d => d.Name == "display_resolution");
		List<RuntimeCVarOption> options = RuntimeSettingsModel.OptionsFor(resDef, new Dictionary<string, string>());
		AssertThat(options.Count).IsGreater(1);
		AssertThat(options[0].Value).IsEqual("native");
		AssertThat(options[0].Label).IsEqual("Match Window");
	}

	[TestCase]
	public void EveryDesktopVisibleCVar_MapsCleanlyIntoTabsWithProgressiveDisclosure()
	{
		SettingMetadata.CapabilitiesOverride = SettingMetadata.DesktopForwardPlus;
		var model = new RuntimeSettingsModel();
		model.ApplyGraphicsPreset(GraphicsPresets.Balanced);

		// Display tab shows Window/Monitor, Frame Rate, Upscaling & AA; FSR is opt-in (hidden on default bilinear)
		(var displayEssential, var displayAdvanced) = model.BuildTabSections(SettingsTab.Display);
		var displayEssentialNames = displayEssential.SelectMany(s => s.Rows).Select(d => d.Name).ToHashSet();
		AssertThat(displayEssentialNames).Contains("display_aspect");
		AssertThat(displayEssentialNames).Contains("display_resolution");
		AssertThat(displayEssentialNames).Contains("vsync_mode");
		AssertThat(displayEssentialNames).Contains("max_fps");
		AssertThat(displayEssentialNames).Contains("render_scaler");
		AssertThat(displayEssentialNames).NotContains("fsr_quality");
		AssertThat(displayEssentialNames).NotContains("fsr_sharpness");
		AssertThat(displayEssentialNames).NotContains("key_move_forward");

		// Opting into FSR reveals contextual FSR sub-rows
		model.Values["render_scaler"] = "fsr";
		var fsrDisplayNames = model.BuildTabSections(SettingsTab.Display).Essential
			.SelectMany(s => s.Rows).Select(d => d.Name).ToHashSet();
		AssertThat(fsrDisplayNames).Contains("fsr_quality");
		AssertThat(fsrDisplayNames).Contains("fsr_sharpness");

		// Display Advanced holds low-frequency technical switches
		var displayAdvNames = displayAdvanced.SelectMany(s => s.Rows).Select(d => d.Name).ToHashSet();
		AssertThat(displayAdvNames).Contains("rendering_driver");
		AssertThat(displayAdvNames).Contains("debanding");

		// Keybindings live exclusively in Keybindings tab, not Controls tab
		var controlsNames = model.BuildTabSections(SettingsTab.Controls).Essential
			.SelectMany(s => s.Rows).Select(d => d.Name).ToHashSet();
		AssertThat(controlsNames).Contains("mouse_sensitivity");
		AssertThat(controlsNames).NotContains("key_move_forward");

		var keybindNames = model.BuildTabSections(SettingsTab.Keybindings).Essential
			.SelectMany(s => s.Rows).Select(d => d.Name).ToHashSet();
		AssertThat(keybindNames).Contains("key_move_forward");
		AssertThat(keybindNames).Contains("key_attack");

		// Debug & Profiling tab exposes profiling/logging CVars immediately and tucks internals into Advanced
		AssertThat(SettingMetadata.TabTitle(SettingsTab.Developer)).IsEqual("Debug");
		AssertThat(SettingMetadata.TabFullName(SettingsTab.Developer)).IsEqual("Debug & Profiling");

		(var devEssential, var devAdvanced) = model.BuildTabSections(SettingsTab.Developer);
		var devNames = devEssential.SelectMany(s => s.Rows).Select(d => d.Name).ToHashSet();
		AssertThat(devNames).Contains("tracy");
		AssertThat(devNames).Contains("tracy_advanced");
		AssertThat(devNames).Contains("renderdoc");
		AssertThat(devNames).Contains("gpu_profile");
		AssertThat(devNames).Contains("log_level");
		AssertThat(displayEssentialNames).NotContains("tracy");

		var devAdvNames = devAdvanced.SelectMany(s => s.Rows).Select(d => d.Name).ToHashSet();
		AssertThat(devAdvNames).Contains("gc_heaps");
		AssertThat(devAdvNames).Contains("game_data_root");
	}

	[TestCase]
	public void WindowModeComposite_AndCrossTabSearch_AndKeybindingSlotHelper_WorkEndToEnd()
	{
		SettingMetadata.CapabilitiesOverride = SettingMetadata.DesktopForwardPlus;
		var model = new RuntimeSettingsModel();

		model.ApplyWindowMode("borderless");
		AssertThat(model.GetWindowMode()).IsEqual("borderless");
		AssertThat(model.Values["fullscreen"]).IsEqual("false");
		AssertThat(model.Values["borderless"]).IsEqual("true");

		model.ApplyWindowMode("fullscreen");
		AssertThat(model.GetWindowMode()).IsEqual("fullscreen");
		AssertThat(model.Values["fullscreen"]).IsEqual("true");
		AssertThat(model.Values["borderless"]).IsEqual("false");

		model.ApplyWindowMode("windowed");
		AssertThat(model.GetWindowMode()).IsEqual("windowed");

		// Search finds essential, advanced, lighting-modal, and keybinding entries across tabs
		var shadowHits = model.SearchAll("shadowing", includeDeveloper: false)
			.SelectMany(g => g.Rows).Select(d => d.Name).ToHashSet();
		AssertThat(shadowHits).Contains("placed_shadow_limit");
		AssertThat(shadowHits).NotContains("omni_shadow_mode");

		// placed_shadow_limit is contextually hidden in the Graphics tab when placed_light_shadows is off
		model.Values["placed_light_shadows"] = "true";
		var withShadowsNames = model.BuildTabSections(SettingsTab.Graphics).Essential
			.SelectMany(s => s.Rows).Select(d => d.Name).ToHashSet();
		AssertThat(withShadowsNames).Contains("placed_shadow_limit");

		model.Values["placed_light_shadows"] = "false";
		var withoutShadowsNames = model.BuildTabSections(SettingsTab.Graphics).Essential
			.SelectMany(s => s.Rows).Select(d => d.Name).ToHashSet();
		AssertThat(withoutShadowsNames).NotContains("placed_shadow_limit");

		var sprintHits = model.SearchAll("sprint", includeDeveloper: false)
			.SelectMany(g => g.Rows).Select(d => d.Name).ToHashSet();
		AssertThat(sprintHits).Contains("key_sprint");

		// KeybindingSlotHelper updates, deduplicates, clears, and formats tokens cleanly
		AssertThat(KeybindingSlotHelper.FormatToken("MouseLeft")).IsEqual("Left Click");
		AssertThat(KeybindingSlotHelper.FormatToken("MouseRight")).IsEqual("Right Click");

		string reboundPrimary = KeybindingSlotHelper.UpdateSlot("MouseRight,T", "MouseRight,T", isModBinding: false, slotIndex: 0, "Mouse4");
		AssertThat(reboundPrimary).IsEqual("Mouse4,T");

		string clearedPrimary = KeybindingSlotHelper.UpdateSlot(reboundPrimary, "MouseRight,T", isModBinding: false, slotIndex: 0, null);
		AssertThat(clearedPrimary).IsEqual("T");

		string clearedAll = KeybindingSlotHelper.UpdateSlot(clearedPrimary, "MouseRight,T", isModBinding: false, slotIndex: 0, null);
		AssertThat(clearedAll).IsEqual("none");
	}

	[TestCase]
	public void ClassicLookIsMarkedExperimental()
	{
		AssertThat(Refii.Launcher.SettingsPanel.IsExperimentalLook("classic")).IsTrue();
		AssertThat(Refii.Launcher.SettingsPanel.IsExperimentalLook("modern_fable")).IsFalse();
		AssertThat(Refii.Launcher.SettingsPanel.IsExperimentalLook("modern_filmic")).IsFalse();
		AssertThat(Refii.Launcher.SettingsPanel.IsExperimentalLook("custom")).IsFalse();
		AssertThat(Refii.Launcher.SettingsPanel.IsExperimentalLook(null)).IsFalse();

		AssertThat(Refii.Launcher.SettingsPanel.ClassicLookOptionText).Contains("Experimental");
		AssertThat(Refii.Launcher.SettingsPanel.ClassicLookExperimentalTooltip).Contains("broken");
	}
}
