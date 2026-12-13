using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GdUnit4;
using Refii.Core;
using Refii.Equipment;
using Refii.Game;
using Refii.Gdb;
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
		AssertThat(f2.Spawns.Count).IsEqual(0);
		AssertThat(f2.BuildSpawnChunk).IsNotNull();
		AssertThat(f2.ClearSpawnsChunk).IsNotNull();
		string f2Spawn = f2.BuildSpawnChunk!("CreatureBalverine");
		AssertThat(f2Spawn.Contains("Debug.CreateEntityAtPosition", StringComparison.Ordinal)).IsTrue();
		string f2HexSpawn = f2.BuildSpawnChunk!("0x20711439");
		AssertThat(f2HexSpawn.Contains("Refii.spawn", StringComparison.Ordinal)).IsTrue();
		AssertThat(f2HexSpawn.Contains("0x20711439", StringComparison.Ordinal)).IsTrue();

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
		AssertThat(f2.Items!.Count).IsEqual(0);
		AssertThat(f2.BuildGiveItemChunk).IsNotNull();
		string itemChunk = f2.BuildGiveItemChunk!("ObjectInventoryPotionHealth_5", 3);
		AssertThat(itemChunk.Contains("GDB.GetRecord", StringComparison.Ordinal)).IsTrue();
		AssertThat(itemChunk.Contains("Inventory.AddItemOfType", StringComparison.Ordinal)).IsTrue();
		AssertThat(itemChunk.Contains("ObjectInventoryPotionHealth_5", StringComparison.Ordinal)).IsTrue();
		string f2HexItem = f2.BuildGiveItemChunk!("0x12345678", 150);
		AssertThat(f2HexItem.Contains("Refii.add_item", StringComparison.Ordinal)).IsTrue();
		AssertThat(f2HexItem.Contains("0x12345678", StringComparison.Ordinal)).IsTrue();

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
		AssertThat(f3.DefaultWorld).IsEqual("Fable3");
		AssertThat(f3.Presets.Count).IsGreaterEqual(15);
		AssertThat(f3.Presets.Any(p => p.Id == "god_mode" && p.OffLuaChunk != null)).IsTrue();
		AssertThat(f3.Presets.Any(p => p.Id == "free_cam" && p.Category == "Camera & Time" && p.Tab == "World" && p.OffLuaChunk != null)).IsTrue();
		AssertThat(f3.Presets.Any(p => p.Id == "speed_pause" && p.Category == "Camera & Time" && p.Tab == "World")).IsTrue();
		AssertThat(f3.Presets.Any(p => p.Id == "quest_scripts" && p.Category == "Camera & Time" && p.OffLuaChunk != null)).IsTrue();
		AssertThat(f3.Presets.Any(p => p.Id == "unlock_free_roam" && p.LuaChunk.Contains("QC010_Opening", StringComparison.Ordinal))).IsTrue();
		AssertThat(f3.Spawns.Count).IsEqual(0);
		AssertThat(f3.BuildSpawnChunk).IsNotNull();
		AssertThat(f3.ClearSpawnsChunk).IsNotNull();
		string f3Spawn = f3.BuildSpawnChunk!("CreatureBalverine");
		AssertThat(f3Spawn.Contains("Debug.CreateEntityAtPosition", StringComparison.Ordinal)).IsTrue();
		string f3HexSpawn = f3.BuildSpawnChunk!("0x1108036A");
		AssertThat(f3HexSpawn.Contains("Refii._record_id", StringComparison.Ordinal)).IsTrue();
		AssertThat(f3HexSpawn.Contains("CreateEntityFromIDAtPosition", StringComparison.Ordinal)).IsTrue();
		AssertThat(f3HexSpawn.Contains("0x1108036A", StringComparison.Ordinal)).IsTrue();
		AssertThat(f3.Items).IsNotNull();
		AssertThat(f3.Items!.Count).IsEqual(0);
		AssertThat(f3.BuildGiveItemChunk).IsNotNull();
		string f3Item = f3.BuildGiveItemChunk!("ObjectInventoryPotionHealth_5", 2);
		AssertThat(f3Item.Contains("Inventory.AddItemOfType", StringComparison.Ordinal)).IsTrue();
		string f3HexItem = f3.BuildGiveItemChunk!("0xDEADBEEF", 2);
		AssertThat(f3HexItem.Contains("Refii._record_id", StringComparison.Ordinal)).IsTrue();
		AssertThat(f3HexItem.Contains("Inventory.AddItemOfType", StringComparison.Ordinal)).IsTrue();
		AssertThat(f3.Levels).IsNotNull();
		AssertThat(f3.Levels!.Count).IsGreaterEqual(5);
		AssertThat(f3.BuildTeleportLevelChunk).IsNotNull();
		string f3Tp = f3.BuildTeleportLevelChunk!("Fable3", "Albion\\BrightwallVillage", "DefaultScenario");
		AssertThat(f3Tp.Contains("Layers.ActivateScenario", StringComparison.Ordinal)).IsTrue();
		AssertThat(f3Tp.Contains("Debug.LoadLevel", StringComparison.Ordinal)).IsTrue();
		AssertThat(f3Tp.Contains("QC010_Opening", StringComparison.Ordinal)).IsTrue();
		AssertThat(f3.ReloadLevelChunk).IsNotNull();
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

		IReadOnlyList<(string Group, List<GameDevLuaLevelOption> Levels)> f3Catalog =
			GameDevTabLua.BuildLevelCatalog(
				new List<LevelEntry>
				{
					new() { World = "fable3", LevelPath = "Albion/BrightwallVillage", Group = "albion", Name = "BrightwallVillage", Scenarios = new[] { "DefaultScenario" } },
					new() { World = "fable3", LevelPath = "Aurora/TheDesert", Group = "aurora", Name = "TheDesert", Scenarios = new[] { "DefaultScenario", "SettlementScenario" } },
					new() { World = "fable3", LevelPath = "CavesAndTombs/FamilyCrypt", Group = "cavesandtombs", Name = "FamilyCrypt" },
					new() { World = "fable3", LevelPath = "DemonDoors/RoadToRule", Group = "demondoors", Name = "RoadToRule" },
					new() { World = "fable3", LevelPath = "PvP_GUI/Gui", Group = "pvp_gui", Name = "Gui" },
				},
				Array.Empty<GameDevLuaLevelOption>());
		AssertThat(f3Catalog.Select(g => g.Group)).ContainsExactly("Albion", "Aurora", "Caves & Tombs", "Demon Doors", "Sanctuary / GUI");
		AssertThat(f3Catalog[0].Levels[0].World).IsEqual("Fable3");
		AssertThat(f3Catalog[1].Levels[0].Scenarios!).ContainsExactly("DefaultScenario", "SettlementScenario");

		AssertThat(GameDevLuaShared.IsHexRecordId("0x20711439")).IsTrue();
		AssertThat(GameDevLuaShared.IsHexRecordId("0Xabcdef01")).IsTrue();
		AssertThat(GameDevLuaShared.IsHexRecordId("CreatureBalverine")).IsFalse();
		AssertThat(GameDevLuaShared.IsHexRecordId("0xZZZZ")).IsFalse();

		AssertThat(Engine_FreeCamera.DevController.RequireRightMouseButton).IsFalse();

		string locWithPos = GamePerfOverlay.FormatLocationLine(
			"Bowerstone Market", "Albion", "BWSMarket", "QC090_Garth", new Godot.Vector3(12.34f, -5.5f, 99.12f));
		AssertThat(locWithPos).IsEqual("loc  Bowerstone Market (Albion/BWSMarket)  [QC090_Garth]  pos=(12.34, -5.50, 99.12)");

		string locNoPos = GamePerfOverlay.FormatLocationLine(
			"BWSMarket", "Albion", "BWSMarket", null, null);
		AssertThat(locNoPos).IsEqual("loc  Albion/BWSMarket  [DefaultScenario]");
	}

	[TestCase]
	public void SpawnerCatalog_ClassifiesFable2AndFable3ItemsWithShiftedCategoriesAndWeaponTypes()
	{
		var patch = new GdbPatchDatabase();
		uint propInvComp = Engine_ItemDetails.InventoryItemComponent;
		uint propWeaponComp = Engine_ItemDetails.WeaponComponent;
		uint propMoneyComp = Engine_ItemDetails.MoneyComponent;
		uint propCategory = Engine_ItemDetails.Category;
		uint propNameTag = Engine_ItemDetails.NameTag;
		uint propWeaponType = Engine_ItemDetails.WeaponType;
		uint propRating = Engine_GameHash.Fnv1("Rating");

		var textBank = new Dictionary<uint, string>();

		void AddItem(
			uint defId,
			string? authoredName,
			uint invCompId,
			int category,
			string nameTag,
			string? localizedLabel,
			int rating = 0,
			uint weaponCompId = 0,
			int weaponType = 0,
			bool isMoney = false)
		{
			uint tagHash = Engine_GameHash.Fnv1(nameTag);
			patch.FileName(tagHash, nameTag);
			if (localizedLabel is not null)
			{
				textBank[tagHash] = localizedLabel;
			}

			var comp = new GdbPatchEntry(invCompId);
			comp.Properties.Add(new GdbPatchProperty(propCategory, GdbFieldType.Int, unchecked((uint)category)));
			comp.Properties.Add(new GdbPatchProperty(propNameTag, GdbFieldType.String, tagHash));
			if (rating > 0)
			{
				comp.Properties.Add(new GdbPatchProperty(propRating, GdbFieldType.Int, unchecked((uint)rating)));
			}
			patch.Entries.Add(comp);

			var def = new GdbPatchEntry(defId);
			def.Properties.Add(new GdbPatchProperty(propInvComp, GdbFieldType.Reference, invCompId));
			if (weaponCompId != 0)
			{
				var wcomp = new GdbPatchEntry(weaponCompId);
				wcomp.Properties.Add(new GdbPatchProperty(propWeaponType, GdbFieldType.Enum, unchecked((uint)weaponType)));
				patch.Entries.Add(wcomp);
				def.Properties.Add(new GdbPatchProperty(propWeaponComp, GdbFieldType.Reference, weaponCompId));
			}
			if (isMoney)
			{
				uint mcompId = defId + 0x1000u;
				patch.Entries.Add(new GdbPatchEntry(mcompId));
				def.Properties.Add(new GdbPatchProperty(propMoneyComp, GdbFieldType.Reference, mcompId));
			}
			patch.Entries.Add(def);

			if (!string.IsNullOrEmpty(authoredName))
			{
				patch.FileName(defId, authoredName);
			}
		}

		// Named sword, unnamed legendary sword (WeaponType=2 fallback), unnamed pistol (WeaponType=7)
		AddItem(0x10000010u, "ObjectInventoryWeaponSwordBasic", 0x20000010u, 1, "INV_ITEM_WEAPON_SWORD_BASIC_NAME", "Hero Sword", rating: 3, weaponCompId: 0x30000010u, weaponType: 2);
		AddItem(0x10000020u, null, 0x20000020u, 1, "INV_ITEM_LEGEND_BARONSLAYER_NAME", "The Swinging Sword", rating: 5, weaponCompId: 0x30000020u, weaponType: 2);
		AddItem(0x10000030u, null, 0x20000030u, 1, "INV_ITEM_PISTOL_DRAGONSTOMPER_NAME", "Dragonstomper .48", rating: 5, weaponCompId: 0x30000030u, weaponType: 7);

		// Shifted category items: Cat 7 (F2 Augment vs F3 Morph Potion), Cat 8/9 Dye, Cat 19/22
		AddItem(0x10000040u, null, 0x20000040u, 7, "INV_ITEM_CAT7_TEST_NAME", "Mystic Category 7");
		AddItem(0x10000050u, null, 0x20000050u, 9, "INV_ITEM_DYE_BLUE_NAME", "Royal Blue Dye");
		AddItem(0x10000060u, null, 0x20000060u, 19, "INV_ITEM_CROWN_HAT_NAME", "Royal Crown");
		AddItem(0x10000070u, null, 0x20000070u, 22, "INV_ITEM_SPELL_GAUNTLET_FIREBALL_NAME", "Fireball Gauntlet", weaponCompId: 0x30000070u, weaponType: 0);

		// Excluded money + abstract placeholder GUI_NEEDS_TEXT
		AddItem(0x10000080u, null, 0x20000080u, 0, "INV_ITEM_MONEY_BAG", "Gold", isMoney: true);
		AddItem(0x10000090u, null, 0x20000090u, 1, "GUI_NEEDS_TEXT", null, weaponCompId: 0x30000090u, weaponType: 2);

		// Duplicate name disambiguation inside same (Category, Subcategory)
		AddItem(0x100000A0u, null, 0x200000A0u, 6, "INV_ITEM_POTION_HEALTH_NAME", "Health Potion", rating: 1);
		AddItem(0x100000B0u, null, 0x200000B0u, 6, "INV_ITEM_POTION_HEALTH_DUP_NAME", "Health Potion", rating: 5);

		byte[] bytes = GdbWriter.Serialize(patch);
		GdbMulti multi = GdbMulti.Build(new[] { bytes });
		Func<uint, string?> loc = tag => textBank.TryGetValue(tag, out string? v) ? v : null;

		List<SpawnerCatalogEntry> f3 = GameDevSpawnerCatalog.BuildItemCatalog(multi, isFable3: true, loc);
		// Money skipped, abstract GUI_NEEDS_TEXT still present in raw list flagged IsAbstractOrPlaceholder=true
		AssertThat(f3.Any(e => e.RecordHash == 0x10000080u)).IsFalse();
		SpawnerCatalogEntry abstractSword = f3.First(e => e.RecordHash == 0x10000090u);
		AssertThat(abstractSword.IsAbstractOrPlaceholder).IsTrue();

		SpawnerCatalogEntry namedSword = f3.First(e => e.RecordHash == 0x10000010u);
		AssertThat(namedSword.SpawnKey).IsEqual("ObjectInventoryWeaponSwordBasic");
		AssertThat(namedSword.Category).IsEqual("Weapons");
		AssertThat(namedSword.Subcategory).IsEqual("Swords");

		SpawnerCatalogEntry swinging = f3.First(e => e.RecordHash == 0x10000020u);
		AssertThat(swinging.SpawnKey).IsEqual("0x10000020");
		AssertThat(swinging.Label).IsEqual("The Swinging Sword");
		AssertThat(swinging.Category).IsEqual("Weapons");
		AssertThat(swinging.Subcategory).IsEqual("Swords");

		SpawnerCatalogEntry pistol = f3.First(e => e.RecordHash == 0x10000030u);
		AssertThat(pistol.Subcategory).IsEqual("Pistols");

		SpawnerCatalogEntry f3Cat7 = f3.First(e => e.RecordHash == 0x10000040u);
		AssertThat(f3Cat7.Category).IsEqual("Potions & Consumables");
		AssertThat(f3Cat7.Subcategory).IsEqual("Morph & Stat Potions");

		SpawnerCatalogEntry f3Dye = f3.First(e => e.RecordHash == 0x10000050u);
		AssertThat(f3Dye.Category).IsEqual("Dyes");

		SpawnerCatalogEntry f3Hat = f3.First(e => e.RecordHash == 0x10000060u);
		AssertThat(f3Hat.Category).IsEqual("Clothing & Appearance");
		AssertThat(f3Hat.Subcategory).IsEqual("Hats");

		SpawnerCatalogEntry f3Gauntlet = f3.First(e => e.RecordHash == 0x10000070u);
		AssertThat(f3Gauntlet.Category).IsEqual("Weapons");
		AssertThat(f3Gauntlet.Subcategory).IsEqual("Spell Gauntlets");

		// Duplicate Health Potions disambiguated by hex ID
		SpawnerCatalogEntry pot1 = f3.First(e => e.RecordHash == 0x100000A0u);
		SpawnerCatalogEntry pot2 = f3.First(e => e.RecordHash == 0x100000B0u);
		AssertThat(pot1.Label).IsNotEqual(pot2.Label);
		AssertThat(pot1.Label.Contains("0x100000A0", StringComparison.OrdinalIgnoreCase)).IsTrue();

		// Compare Fable 2 category interpretation on the exact same GDB categories
		List<SpawnerCatalogEntry> f2 = GameDevSpawnerCatalog.BuildItemCatalog(multi, isFable3: false, loc);
		AssertThat(f2.First(e => e.RecordHash == 0x10000040u).Category).IsEqual("Augments");
		AssertThat(f2.First(e => e.RecordHash == 0x10000050u).Category).IsEqual("Clothing & Appearance");
		AssertThat(f2.First(e => e.RecordHash == 0x10000050u).Subcategory).IsEqual("Hair");
		AssertThat(f2.First(e => e.RecordHash == 0x10000060u).Subcategory).IsEqual("Shirts");

		SpawnerFilterResult filtered = GameDevSpawnerCatalog.FilterAndGroup(
			f3, "All", "All", "swinging sword", includeAbstract: false);
		AssertThat(filtered.TotalMatches).IsEqual(1);
		AssertThat(filtered.Groups[0].Entries[0].RecordHash).IsEqual(0x10000020u);
	}

	[TestCase]
	public void SpawnerCatalog_ClassifiesCreaturesByBaseTypeAndStripsCarryAliases()
	{
		uint propCreatureComp = Engine_GameHash.Fnv1("CreatureComponent");
		uint propBaseType = Engine_GameHash.Fnv1("CreatureBaseType");
		uint propSoundPrefix = Engine_GameHash.Fnv1("SoundEventPrefix");
		uint propIsElite = Engine_GameHash.Fnv1("IsElite");
		uint propAnimComp = Engine_GameHash.Fnv1("GraphicAppearanceAnimatedMeshComponent");
		uint propModelFile = Engine_ItemDetails.ModelFile;

		var patch = new GdbPatchDatabase();

		void AddCreature(
			uint id,
			string? authoredName,
			int baseType,
			string? soundPrefix = null,
			bool isElite = false,
			bool hasAppearance = true,
			uint parentId = 0)
		{
			uint compId = id + 0x1000u;
			var cc = new GdbPatchEntry(compId);
			if (baseType >= 0)
			{
				cc.Properties.Add(new GdbPatchProperty(propBaseType, GdbFieldType.Enum, unchecked((uint)baseType)));
			}
			if (!string.IsNullOrEmpty(soundPrefix))
			{
				uint sHash = Engine_GameHash.Fnv1(soundPrefix);
				patch.FileName(sHash, soundPrefix);
				cc.Properties.Add(new GdbPatchProperty(propSoundPrefix, GdbFieldType.String, sHash));
			}
			if (isElite)
			{
				cc.Properties.Add(new GdbPatchProperty(propIsElite, GdbFieldType.Bool, 1u));
			}
			patch.Entries.Add(cc);

			var rec = new GdbPatchEntry(id);
			if (parentId != 0)
			{
				rec.Properties.Add(new GdbPatchProperty(GdbView.HashParent, GdbFieldType.Reference, parentId));
			}
			rec.Properties.Add(new GdbPatchProperty(propCreatureComp, GdbFieldType.Reference, compId));

			if (hasAppearance)
			{
				uint animId = id + 0x2000u;
				var anim = new GdbPatchEntry(animId);
				anim.Properties.Add(new GdbPatchProperty(propModelFile, GdbFieldType.ResourceReference, 0xCAFEBABEu));
				patch.Entries.Add(anim);
				rec.Properties.Add(new GdbPatchProperty(propAnimComp, GdbFieldType.Reference, animId));
			}

			patch.Entries.Add(rec);
			if (!string.IsNullOrEmpty(authoredName))
			{
				patch.FileName(id, authoredName);
			}
		}

		AddCreature(0x40000010u, "CreatureBalverine", 10, "SO_BALVERINE");
		// Competing RefiiCarry_* alias must never shadow authored name
		uint carryAliasHash = Engine_GameHash.Fnv1("RefiiCarry_40000010");
		patch.Aliases.Add((carryAliasHash, 0x40000010u));
		patch.Names[carryAliasHash] = "RefiiCarry_40000010";

		AddCreature(0x40000020u, null, 13, "SO_BANSHEE_QUEEN");
		AddCreature(0x40000030u, null, 20, "SO_SENTINEL", isElite: true);
		AddCreature(0x40000040u, "CreatureWolf", 24, "SO_WOLF");
		AddCreature(0x40000050u, "CreatureVillagerBlacksmith", 3, "SO_VILLAGER");
		AddCreature(0x40000060u, "CreatureDogHero", 8, "SO_DOG");
		// Abstract base container without visual appearance
		AddCreature(0x40000070u, "CreatureMonstersBase", 2, hasAppearance: false);

		byte[] bytes = GdbWriter.Serialize(patch);
		GdbMulti multi = GdbMulti.Build(new[] { bytes });

		List<SpawnerCatalogEntry> entries = GameDevSpawnerCatalog.BuildCreatureCatalog(multi);

		SpawnerCatalogEntry balv = entries.First(e => e.RecordHash == 0x40000010u);
		AssertThat(balv.AuthoredName).IsEqual("CreatureBalverine");
		AssertThat(balv.SpawnKey).IsEqual("CreatureBalverine");
		AssertThat(balv.Category).IsEqual("Enemies");
		AssertThat(balv.Subcategory).IsEqual("Balverines");

		SpawnerCatalogEntry banshee = entries.First(e => e.RecordHash == 0x40000020u);
		AssertThat(banshee.SpawnKey).IsEqual("0x40000020");
		AssertThat(banshee.Label).IsEqual("Banshee Queen");
		AssertThat(banshee.Category).IsEqual("Enemies");
		AssertThat(banshee.Subcategory).IsEqual("Banshees");

		SpawnerCatalogEntry sentinel = entries.First(e => e.RecordHash == 0x40000030u);
		AssertThat(sentinel.Category).IsEqual("Enemies");
		AssertThat(sentinel.Subcategory).IsEqual("Sentinels");
		AssertThat(sentinel.MetaBadge).IsEqual("Elite");

		SpawnerCatalogEntry wolf = entries.First(e => e.RecordHash == 0x40000040u);
		AssertThat(wolf.Category).IsEqual("Enemies");
		AssertThat(wolf.Subcategory).IsEqual("Wolves");

		SpawnerCatalogEntry smith = entries.First(e => e.RecordHash == 0x40000050u);
		AssertThat(smith.Category).IsEqual("Villagers & NPCs");
		AssertThat(smith.Subcategory).IsEqual("Shopkeepers & Vendors");

		SpawnerCatalogEntry dog = entries.First(e => e.RecordHash == 0x40000060u);
		AssertThat(dog.Category).IsEqual("Dogs & Animals");
		AssertThat(dog.Subcategory).IsEqual("Dogs");

		AssertThat(entries.First(e => e.RecordHash == 0x40000070u).IsAbstractOrPlaceholder).IsTrue();

		SpawnerFilterResult enemiesOnly = GameDevSpawnerCatalog.FilterAndGroup(
			entries, "Enemies", "All", "", includeAbstract: false);
		AssertThat(enemiesOnly.TotalMatches).IsEqual(4);

		SpawnerFilterResult searchBanshee = GameDevSpawnerCatalog.FilterAndGroup(
			entries, "All", "All", "banshee queen", includeAbstract: false);
		AssertThat(searchBanshee.TotalMatches).IsEqual(1);
		AssertThat(searchBanshee.Groups[0].Entries[0].RecordHash).IsEqual(0x40000020u);
	}
}
