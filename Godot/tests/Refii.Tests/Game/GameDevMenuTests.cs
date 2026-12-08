using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GdUnit4;
using Refii.Core;
using Refii.Game;
using Refii.Launcher.Core;
using Refii.Level;
using static GdUnit4.Assertions;

namespace Refii.Tests.Game;

[TestSuite]
public sealed class GameDevMenuTests
{
	[AfterTest]
	public void RestorePlatform() => SettingMetadata.CapabilitiesOverride = null;

	private static List<GodotCvarSnapshot> BuildGodotSnapshots(
		params (string Name, string Value)[] overrides)
	{
		var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		foreach ((string name, string value) in overrides)
		{
			map[name] = value;
		}

		var list = new List<GodotCvarSnapshot>();
		foreach (RuntimeCVarDefinition def in RuntimeCVarsGodot.Definitions)
		{
			string val = map.TryGetValue(def.Name, out string? v) ? v : def.DefaultValue;
			bool modified = !string.Equals(val, def.DefaultValue, StringComparison.OrdinalIgnoreCase);
			list.Add(new GodotCvarSnapshot(def, val, modified));
		}

		return list;
	}

	[TestCase]
	public void LightingDebugView_ResolvesFriendlyLabelAndAllTwelveDropdownOptions()
	{
		SettingMetadata.CapabilitiesOverride = SettingMetadata.DesktopForwardPlus;

		List<DevSettingEntry> entries = GameDevSettingsModel.BuildEntries(
			Array.Empty<NativeCvarSnapshot>(),
			BuildGodotSnapshots(("lighting_debug_view", "3")),
			showAllRaw: false);

		DevSettingEntry? entry = entries.FirstOrDefault(e => e.Key == "lighting_debug_view");
		AssertThat(entry).IsNotNull();
		AssertThat(entry!.Label).IsEqual("Lighting Term Debug View");
		AssertThat(entry.Category).IsEqual(DevSettingsCategory.Debug);
		AssertThat(entry.ControlKind).IsEqual(DevSettingControlKind.Dropdown);
		AssertThat(entry.Value).IsEqual("3");
		AssertThat(entry.Modified).IsTrue();
		AssertThat(entry.Options.Count).IsEqual(12);
		AssertThat(entry.Options[0].Value).IsEqual("0");
		AssertThat(entry.Options[0].Label).IsEqual("Off");
		AssertThat(entry.Options[1].Label).IsEqual("Bake and ambient only");
		AssertThat(entry.Options[11].Value).IsEqual("11");
		AssertThat(entry.Options[11].Label).IsEqual("Ambient occlusion");
		AssertThat(GameDevSettingsModel.FormatOptionPreview(entry, "3")).IsEqual("Raw albedo (3)");
	}

	[TestCase]
	public void LightingAndDistanceSettings_ResolveSliderSpinAndDropdownControls()
	{
		SettingMetadata.CapabilitiesOverride = SettingMetadata.DesktopForwardPlus;

		List<DevSettingEntry> entries = GameDevSettingsModel.BuildEntries(
			Array.Empty<NativeCvarSnapshot>(),
			BuildGodotSnapshots(),
			showAllRaw: false);

		foreach (string sliderKey in new[]
		{
			"placed_light_range",
			"placed_shadow_range",
			"sun_shadow_distance",
			"entity_draw_distance_scale",
			"prop_draw_distance_scale",
			"bloom_scale",
			"outdoor_fog_scale",
		})
		{
			DevSettingEntry? e = entries.FirstOrDefault(x => x.Key == sliderKey);
			AssertThat(e).OverrideFailureMessage($"Missing '{sliderKey}'").IsNotNull();
			AssertThat(e!.ControlKind).OverrideFailureMessage($"Expected SliderSpin for '{sliderKey}'").IsEqual(DevSettingControlKind.SliderSpin);
			AssertThat(e.Range).IsNotNull();
			AssertThat(e.Range!.Value.Max > e.Range.Value.Min).IsTrue();
		}

		foreach (string dropdownKey in new[]
		{
			"sun_shadow_splits",
			"sun_shadow_map",
			"tree_shadow_reach",
			"modern_tone_curve",
			"sun_shadow_filter",
		})
		{
			DevSettingEntry? e = entries.FirstOrDefault(x => x.Key == dropdownKey);
			AssertThat(e).OverrideFailureMessage($"Missing '{dropdownKey}'").IsNotNull();
			AssertThat(e!.ControlKind).OverrideFailureMessage($"Expected Dropdown for '{dropdownKey}'").IsEqual(DevSettingControlKind.Dropdown);
			AssertThat(e.Options.Count).IsGreaterEqual(2);
		}
	}

	[TestCase]
	public void BoolSettings_ResolveToggleControl()
	{
		SettingMetadata.CapabilitiesOverride = SettingMetadata.DesktopForwardPlus;

		List<DevSettingEntry> entries = GameDevSettingsModel.BuildEntries(
			Array.Empty<NativeCvarSnapshot>(),
			BuildGodotSnapshots(("volumetric_fog", "false")),
			showAllRaw: false);

		DevSettingEntry? fog = entries.FirstOrDefault(e => e.Key == "volumetric_fog");
		AssertThat(fog).IsNotNull();
		AssertThat(fog!.ControlKind).IsEqual(DevSettingControlKind.Toggle);
		AssertThat(fog.Value).IsEqual("false");
		AssertThat(fog.Modified).IsTrue();
	}

	[TestCase]
	public void CategoryAssignment_AndCrossCategorySearch_MatchLabelsKeysAndOptions()
	{
		SettingMetadata.CapabilitiesOverride = SettingMetadata.DesktopForwardPlus;

		var native = new[]
		{
			new NativeCvarSnapshot("log_level", "info", "info", "Log", 6, 1, false),
			new NativeCvarSnapshot("custom_native_probe", "42", "0", "Experimental", 1, 1, true),
		};

		List<DevSettingEntry> all = GameDevSettingsModel.BuildEntries(
			native,
			BuildGodotSnapshots(("sun_shadow_distance", "300")),
			showAllRaw: false);

		// Search matches across all categories even when filtered to Display
		List<DevSettingEntry> byOption = GameDevSettingsModel.FilterEntries(
			all, DevSettingsCategory.Display, "ambient occlusion", modifiedOnly: false);
		AssertThat(byOption.Any(e => e.Key == "lighting_debug_view")).IsTrue();

		List<DevSettingEntry> byFriendly = GameDevSettingsModel.FilterEntries(
			all, DevSettingsCategory.Controls, "Shadow Distance", modifiedOnly: false);
		AssertThat(byFriendly.Any(e => e.Key == "sun_shadow_distance")).IsTrue();

		List<DevSettingEntry> modified = GameDevSettingsModel.FilterEntries(
			all, DevSettingsCategory.All, string.Empty, modifiedOnly: true);
		AssertThat(modified.Any(e => e.Key == "sun_shadow_distance")).IsTrue();
		AssertThat(modified.Any(e => e.Key == "custom_native_probe")).IsTrue();

		DevSettingEntry? nativeEntry = all.FirstOrDefault(e => e.Key == "custom_native_probe");
		AssertThat(nativeEntry).IsNotNull();
		AssertThat(nativeEntry!.Category).IsEqual(DevSettingsCategory.Native);
	}

	[TestCase]
	public void RetiredNativeCvars_HiddenByDefault_AndShownWhenRawEnabled()
	{
		SettingMetadata.CapabilitiesOverride = SettingMetadata.DesktopForwardPlus;

		var native = new[]
		{
			new NativeCvarSnapshot("dxbc_switch", "true", "true", "GPU/Shader", 0, 0, false),
			new NativeCvarSnapshot("audio_maxqframes", "64", "64", "Audio", 1, 0, false),
			new NativeCvarSnapshot("log_level", "info", "info", "Log", 6, 1, false),
		};

		List<DevSettingEntry> standard = GameDevSettingsModel.BuildEntries(
			native, Array.Empty<GodotCvarSnapshot>(), showAllRaw: false);
		AssertThat(standard.Any(e => e.Key == "dxbc_switch")).IsFalse();
		AssertThat(standard.Any(e => e.Key == "audio_maxqframes")).IsFalse();
		AssertThat(standard.Any(e => e.Key == "log_level")).IsTrue();

		List<DevSettingEntry> raw = GameDevSettingsModel.BuildEntries(
			native, Array.Empty<GodotCvarSnapshot>(), showAllRaw: true);
		AssertThat(raw.Any(e => e.Key == "dxbc_switch")).IsTrue();
		AssertThat(raw.Any(e => e.Key == "audio_maxqframes")).IsTrue();
		DevSettingEntry dxbc = raw.First(e => e.Key == "dxbc_switch");
		AssertThat(dxbc.IsRetired).IsTrue();
		AssertThat(dxbc.ReadOnly).IsTrue();
		AssertThat(dxbc.TimingLabel).IsEqual("Init-only");
	}

	[TestCase]
	public void SaveToDisk_PersistsModifiedValuesToTempToml()
	{
		SettingMetadata.CapabilitiesOverride = SettingMetadata.DesktopForwardPlus;
		string tempDir = Path.Combine(Path.GetTempPath(), "refii_devsettings_" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(tempDir);
		string tomlPath = Path.Combine(tempDir, Engine_Title.Active.ConfigFileName);

		try
		{
			RuntimeConfig.WriteValues(tomlPath, new Dictionary<string, string>
			{
				["lighting_debug_view"] = "0",
				["placed_light_range"] = "65.0",
			}, out _);

			List<DevSettingEntry> entries = GameDevSettingsModel.BuildEntries(
				Array.Empty<NativeCvarSnapshot>(),
				BuildGodotSnapshots(("lighting_debug_view", "2"), ("placed_light_range", "95")),
				showAllRaw: false);

			bool saved = GameDevSettingsModel.TrySaveToDisk(tomlPath, entries, out string error);
			AssertThat(error).IsEmpty();
			AssertThat(saved).IsTrue();

			SortedDictionary<string, string> readBack = RuntimeConfig.ReadValues(tomlPath);
			AssertThat(readBack["lighting_debug_view"]).IsEqual("2");
			AssertThat(readBack["placed_light_range"]).IsEqual("95");
		}
		finally
		{
			if (Directory.Exists(tempDir))
			{
				Directory.Delete(tempDir, true);
			}
		}
	}

	[TestCase]
	public void InputBlockingLogic_MatchesPinnedAndFocusRules()
	{
		AssertThat(GameDevMenu.ShouldBlockGameInput(windowOpen: false, pinned: false, windowHasFocus: false)).IsFalse();
		AssertThat(GameDevMenu.ShouldBlockGameInput(windowOpen: false, pinned: true, windowHasFocus: true)).IsFalse();
		AssertThat(GameDevMenu.ShouldBlockGameInput(windowOpen: true, pinned: false, windowHasFocus: true)).IsTrue();
		AssertThat(GameDevMenu.ShouldBlockGameInput(windowOpen: true, pinned: false, windowHasFocus: false)).IsTrue();
		AssertThat(GameDevMenu.ShouldBlockGameInput(windowOpen: true, pinned: true, windowHasFocus: true)).IsTrue();
		AssertThat(GameDevMenu.ShouldBlockGameInput(windowOpen: true, pinned: true, windowHasFocus: false)).IsFalse();

		// Open child popups (e.g. Settings/Lua OptionButton dropdowns) keep input blocked even when pinned & _window loses focus.
		AssertThat(GameDevMenu.ShouldBlockGameInput(windowOpen: true, pinned: true, windowHasFocus: false, popupOpen: true)).IsTrue();
		AssertThat(GameDevMenu.ShouldBlockGameInput(windowOpen: true, pinned: false, windowHasFocus: false, popupOpen: true)).IsTrue();
		AssertThat(GameDevMenu.ShouldBlockGameInput(windowOpen: false, pinned: true, windowHasFocus: false, popupOpen: true)).IsFalse();
	}

	[TestCase]
	public void PlayButtonsReleaseAll_SuppressesHeldClickAfterMenuClose()
	{
		var buttons = new Engine_PlayButtons(8);
		// Press started while captured -> held for play
		buttons.Update(1, down: true, captured: true);
		AssertThat(buttons.Held(1)).IsTrue();

		// ReleaseAll ends hold and keeps button marked down until physically released
		buttons.ReleaseAll();
		AssertThat(buttons.Held(1)).IsFalse();

		// Next frame while still held down even if captured: must stay unheld
		buttons.Update(1, down: true, captured: true);
		AssertThat(buttons.Held(1)).IsFalse();

		// Physical release then fresh captured press -> held again
		buttons.Update(1, down: false, captured: true);
		buttons.Update(1, down: true, captured: true);
		AssertThat(buttons.Held(1)).IsTrue();
	}

	[TestCase]
	public void LuaRunner_BuildsValidLua51Chunk_EscapingQuotesAndNewlines()
	{
		string userCode = "print(\"hello\\world\")\nreturn 1 + 2";
		string chunk = GameDevLuaRunner.BuildEvalChunk(42, userCode);

		AssertThat(chunk.Contains("local __id = 42", StringComparison.Ordinal)).IsTrue();
		AssertThat(chunk.Contains("loadstring or load", StringComparison.Ordinal)).IsTrue();
		AssertThat(chunk.Contains("_G.print = __old_print", StringComparison.Ordinal)).IsTrue();
		AssertThat(chunk.Contains("for k, val in pairs(v) do", StringComparison.Ordinal)).IsTrue();
		AssertThat(chunk.Contains("\\\"hello\\\\world\\\")\\nreturn 1 + 2", StringComparison.Ordinal)).IsTrue();
		AssertThat(chunk.Contains("table.pack", StringComparison.Ordinal)).IsFalse();
	}

	[TestCase]
	public void LuaRunner_ReassemblesChunkedConsolePayloads()
	{
		var assembler = new GameDevLuaRunner.ConsoleAssembler();

		AssertThat(assembler.Push("7|out|1|2|hello | ")).IsNull();
		DevLuaConsoleMessage? msg = assembler.Push("7|out|2|2|world\nline2");
		AssertThat(msg.HasValue).IsTrue();
		AssertThat(msg!.Value.EvalId).IsEqual(7L);
		AssertThat(msg.Value.Kind).IsEqual(DevLuaOutputKind.Stdout);
		AssertThat(msg.Value.Text).IsEqual("hello | world\nline2");

		DevLuaConsoleMessage? ret = assembler.Push("7|ret|1|1|CVector3(1.000, 2.000, 3.000)");
		AssertThat(ret.HasValue).IsTrue();
		AssertThat(ret!.Value.Kind).IsEqual(DevLuaOutputKind.Return);
		AssertThat(ret.Value.Text).IsEqual("CVector3(1.000, 2.000, 3.000)");

		AssertThat(assembler.Push("bad_payload")).IsNull();
	}

	[TestCase]
	public void LuaCommandHistory_NavigatesAndPreservesDraft()
	{
		var history = new GameDevLuaRunner.LuaCommandHistory(capacity: 3);
		AssertThat(history.Previous("draft")).IsNull();

		history.Add("first");
		history.Add("first"); // duplicate skipped
		history.Add("second");
		AssertThat(history.Count).IsEqual(2);

		AssertThat(history.Previous("in_progress")).IsEqual("second");
		AssertThat(history.Previous("second")).IsEqual("first");
		AssertThat(history.Previous("first")).IsEqual("first");
		AssertThat(history.Next()).IsEqual("second");
		AssertThat(history.Next()).IsEqual("in_progress");
		AssertThat(history.Next()).IsNull();
	}

	[TestCase]
	public void TitleLuaKits_ProvidePresetsForFable2AndFable3()
	{
		GameDevLuaTitleKit f2 = Engine_TitleGame.For(Engine_Title.Fable2).DevLuaKit();
		AssertThat(f2.Presets.Count).IsGreaterEqual(5);
		AssertThat(f2.Presets.Any(p => p.Id == "god_mode" && p.OffLuaChunk != null)).IsTrue();
		AssertThat(f2.Spawns.Count).IsGreaterEqual(4);
		AssertThat(f2.BuildSpawnChunk).IsNotNull();
		AssertThat(f2.ClearSpawnsChunk).IsNotNull();
		string f2Spawn = f2.BuildSpawnChunk!("CreatureBalverine");
		AssertThat(f2Spawn.Contains("Debug.CreateEntityAtPosition", StringComparison.Ordinal)).IsTrue();

		foreach ((string id, string recordName) in new[]
		{
			("dog_breed_default", "CreatureDogHero"),
			("dog_breed_husky", "CreatureDogHeroHusky"),
			("dog_breed_bloodhound", "CreatureDogHeroBloodhound"),
			("dog_breed_dalmatian", "CreatureDogHeroDalmation"),
		})
		{
			GameDevLuaPreset? breed = f2.Presets.FirstOrDefault(p => p.Id == id);
			AssertThat(breed).OverrideFailureMessage($"Missing Fable 2 preset '{id}'").IsNotNull();
			AssertThat(breed!.Category).IsEqual("Dog");
			AssertThat(breed.Tab).IsEqual("Hero");
			AssertThat(breed.LuaChunk.Contains("OnCarriedActionUseBase:ApplyDogChange", StringComparison.Ordinal)).IsTrue();
			AssertThat(breed.LuaChunk.Contains(recordName, StringComparison.Ordinal)).IsTrue();
		}

		AssertThat(f2.Items).IsNotNull();
		AssertThat(f2.Items!.Count).IsGreaterEqual(5);
		AssertThat(f2.BuildGiveItemChunk).IsNotNull();
		string itemChunk = f2.BuildGiveItemChunk!("ObjectInventoryPotionHealth_5", 3);
		AssertThat(itemChunk.Contains("GDB.GetRecord", StringComparison.Ordinal)).IsTrue();
		AssertThat(itemChunk.Contains("Inventory.AddItemOfType", StringComparison.Ordinal)).IsTrue();
		AssertThat(itemChunk.Contains("ObjectInventoryPotionHealth_5", StringComparison.Ordinal)).IsTrue();

		GameDevLuaPreset? heroPos = f2.Presets.FirstOrDefault(p => p.Id == "hero_pos");
		AssertThat(heroPos).IsNotNull();
		AssertThat(heroPos!.LuaChunk.Contains("GetGameflowLevelName", StringComparison.Ordinal)).IsTrue();
		AssertThat(heroPos.LuaChunk.Contains("GetActiveScenarioForLevel", StringComparison.Ordinal)).IsTrue();

		AssertThat(f2.Levels).IsNotNull();
		AssertThat(f2.Levels!.Count).IsGreaterEqual(5);
		AssertThat(f2.BuildTeleportLevelChunk).IsNotNull();
		string tpChunk = f2.BuildTeleportLevelChunk!("Albion", "BWSMarket", "DefaultScenario");
		AssertThat(tpChunk.Contains("Layers.ActivateScenario", StringComparison.Ordinal)).IsTrue();
		AssertThat(tpChunk.Contains("Debug.LoadLevel", StringComparison.Ordinal)).IsTrue();
		AssertThat(tpChunk.Contains("BWSMarket", StringComparison.Ordinal)).IsTrue();
		AssertThat(tpChunk.Contains("DefaultScenario", StringComparison.Ordinal)).IsTrue();
		AssertThat(f2.ReloadLevelChunk).IsNotNull();

		GameDevLuaTitleKit f3 = Engine_TitleGame.For(Engine_Title.Fable3).DevLuaKit();
		AssertThat(f3.Presets.Count).IsGreaterEqual(5);
		AssertThat(f3.Presets.Any(p => p.Id == "god_mode" && p.OffLuaChunk != null)).IsTrue();
		AssertThat(f3.Spawns.Count).IsGreaterEqual(2);
		AssertThat(f3.BuildSpawnChunk).IsNotNull();
		AssertThat(f3.ClearSpawnsChunk).IsNotNull();
	}

	[TestCase]
	public void DevLuaCatalogAndSpawners_GroupLevelsAndClassifyGdbRecords()
	{
		var discovered = new List<LevelEntry>
		{
			new()
			{
				World = "albion",
				LevelPath = "Caves/GargoylesCave",
				Group = "Caves",
				Name = "GargoylesCave",
				Scenarios = new[] { "DefaultScenario", "QC090_Garth" },
			},
			new()
			{
				World = "albion",
				LevelPath = "Caves/GargoylesCave",
				Group = "Caves",
				Name = "GargoylesCave",
				Scenarios = new[] { "QC090_Garth", "EndGame" },
			},
			new()
			{
				World = "albion",
				LevelPath = "BWSMarket",
				Group = "albion",
				Name = "BWSMarket",
				Scenarios = Array.Empty<string>(),
			},
		};

		IReadOnlyList<(string Group, List<GameDevLuaLevelOption> Levels)> catalog =
			GameDevTabLua.BuildLevelCatalog(discovered, Array.Empty<GameDevLuaLevelOption>());

		AssertThat(catalog.Count).IsEqual(2);
		AssertThat(catalog[0].Group).IsEqual("Albion");
		AssertThat(catalog[0].Levels.Count).IsEqual(1);
		AssertThat(catalog[0].Levels[0].LevelKey).IsEqual("BWSMarket");
		AssertThat(catalog[0].Levels[0].Scenarios!).ContainsExactly("DefaultScenario");

		AssertThat(catalog[1].Group).IsEqual("Caves");
		AssertThat(catalog[1].Levels.Count).IsEqual(1);
		AssertThat(catalog[1].Levels[0].LevelKey).IsEqual("Caves\\GargoylesCave");
		AssertThat(catalog[1].Levels[0].Scenarios!).ContainsExactly("DefaultScenario", "QC090_Garth", "EndGame");

		AssertThat(GameDevTabLua.ClassifyCreature("CreatureBalverine")).IsEqual("Enemies / Monsters");
		AssertThat(GameDevTabLua.ClassifyCreature("CreatureVillagerBowerstone")).IsEqual("Villagers / NPCs");
		AssertThat(GameDevTabLua.ClassifyCreature("CreatureDogHeroHusky")).IsEqual("Dogs / Animals");

		AssertThat(GameDevTabLua.ClassifyItem("ObjectInventoryPotionHealth_5")).IsEqual("Potions");
		AssertThat(GameDevTabLua.ClassifyItem("ObjectInventory_L_Longsword_Spartan")).IsEqual("Weapons");
		AssertThat(GameDevTabLua.ClassifyItem("ObjectInventoryDyeRed")).IsEqual("Dyes");

		var curated = new GameDevLuaSpawnOption[] { new("CreatureBalverine", "Balverine") };
		List<GameDevTabLua.SpawnerRecordEntry> creatures = GameDevTabLua.CollectGdbRecords(
			new[] { "CreatureBalverine", "CreatureTroll", "ObjectInventoryPotionHealth_5" },
			"Creature",
			curated,
			GameDevTabLua.ClassifyCreature);
		AssertThat(creatures.Count).IsEqual(2);
		AssertThat(creatures[0].IsCurated).IsTrue();
		AssertThat(creatures[0].Label).IsEqual("Balverine");
		AssertThat(creatures[1].IsCurated).IsFalse();
		AssertThat(creatures[1].RecordName).IsEqual("CreatureTroll");

		AssertThat(Engine_FreeCamera.DevController.RequireRightMouseButton).IsFalse();

		string locWithPos = GamePerfOverlay.FormatLocationLine(
			"Bowerstone Market", "Albion", "BWSMarket", "QC090_Garth", new Godot.Vector3(12.34f, -5.5f, 99.12f));
		AssertThat(locWithPos).IsEqual("loc  Bowerstone Market (Albion/BWSMarket)  [QC090_Garth]  pos=(12.34, -5.50, 99.12)");

		string locNoPos = GamePerfOverlay.FormatLocationLine(
			"BWSMarket", "Albion", "BWSMarket", null, null);
		AssertThat(locNoPos).IsEqual("loc  Albion/BWSMarket  [DefaultScenario]");
	}
}
