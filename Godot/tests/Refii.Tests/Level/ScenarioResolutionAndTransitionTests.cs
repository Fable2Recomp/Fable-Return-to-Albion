namespace Refii.Tests.Level;

using System;
using System.Collections.Generic;
using System.Text;
using GdUnit4;
using Refii.Assets;
using Refii.Game;
using Refii.Level;
using static GdUnit4.Assertions;

/// <summary>
/// Pure-managed tests verifying scenario transition detection, immutable scenario resolution
/// across multi- and single-GHF levels, and CPU pruning of ice-sheet / terrain-covered water.
/// </summary>
[TestSuite]
public sealed class ScenarioResolutionAndTransitionTests
{
	[TestCase]
	public void ResolveEffectiveScenario_PreventsCrossLevelLeaksAndRespectsBootFallback()
	{
		AssertThat(GameWorld.ResolveEffectiveScenario("  Winter ", "defaultscenario", allowStartFallback: false))
			.IsEqual("winter");
		AssertThat(GameWorld.ResolveEffectiveScenario("Summer", "winter", allowStartFallback: true))
			.IsEqual("summer");

		// Initial boot may fall back to StartScenario if active scenario map isn't populated yet.
		AssertThat(GameWorld.ResolveEffectiveScenario(null, "Winter", allowStartFallback: true))
			.IsEqual("winter");

		// Subsequent levels with null GetActiveScenario() must reset to defaultscenario, not leak a stale start scenario.
		AssertThat(GameWorld.ResolveEffectiveScenario(null, "winter", allowStartFallback: false))
			.IsEqual(Engine_GameAssets.DefaultScenario);
		AssertThat(GameWorld.ResolveEffectiveScenario("   ", "summer", allowStartFallback: false))
			.IsEqual(Engine_GameAssets.DefaultScenario);
	}

	[TestCase]
	public void SameLevelScenarioSwitch_TriggersTeardownAndBypassesSameKeyGuard()
	{
		AssertThat(GameWorld.ShouldTearDownStandingRegion(
			"Albion/mysteryisland", "defaultscenario",
			"Albion/mysteryisland", "winter")).IsTrue();
		AssertThat(GameWorld.ShouldTearDownStandingRegion(
			"Albion/mysteryisland", "winter",
			"ALBION/MysteryIsland", "WINTER")).IsFalse();
		AssertThat(GameWorld.ShouldTearDownStandingRegion(
			"Albion/mysteryisland", "winter",
			"Albion/bowerlake", "winter")).IsTrue();

		const uint miKey = 0x8B66A9C2u;
		AssertThat(GameWorld.IsSameRegionIdentity(miKey, "winter", miKey, "defaultscenario")).IsFalse();
		AssertThat(GameWorld.IsSameRegionIdentity(miKey, "Winter", miKey, "winter")).IsTrue();
		AssertThat(GameWorld.IsSameRegionIdentity(0x12345678u, "winter", miKey, "winter")).IsFalse();
	}

	[TestCase]
	public void ResolveLevelCandidate_NeverMutatesCachedEntriesAndHandlesSingleAndNestedLevels()
	{
		var cached = new List<LevelEntry>
		{
			new()
			{
				World = "albion",
				LevelPath = "mysteryisland",
				Name = "mysteryisland",
				Variant = "storm",
				HeightfieldPath = "worlds/albion/mysteryisland/heightfields/storm/mainheightfield_id_18d83b32.ghf",
				Scenarios = new[] { "DefaultScenario", "Winter", "Summer" },
			},
			new()
			{
				World = "albion",
				LevelPath = "mysteryisland",
				Name = "mysteryisland",
				Variant = "summer",
				HeightfieldPath = "worlds/albion/mysteryisland/heightfields/summer/new_heightfield_id_77013338.ghf",
				Scenarios = new[] { "DefaultScenario", "Winter", "Summer" },
			},
			new()
			{
				World = "albion",
				LevelPath = "mysteryisland",
				Name = "mysteryisland",
				Variant = "winter",
				HeightfieldPath = "worlds/albion/mysteryisland/heightfields/winter/new_heightfield_1_id_c68c253d.ghf",
				Scenarios = new[] { "DefaultScenario", "Winter", "Summer" },
			},
			new()
			{
				World = "albion",
				LevelPath = "sharedoneghf",
				Name = "sharedoneghf",
				HeightfieldPath = "worlds/albion/sharedoneghf/heightfield/sole.ghf",
				Scenarios = new[] { "DefaultScenario", "Chapter2", "Chapter3" },
			},
			new()
			{
				World = "albion",
				LevelPath = "caves/deep/mycave",
				Name = "mycave",
				Variant = "base",
				HeightfieldPath = "worlds/albion/caves/deep/mycave/base/cave_base.ghf",
			},
			new()
			{
				World = "albion",
				LevelPath = "caves/deep/mycave",
				Name = "mycave",
				Variant = "flooded",
				HeightfieldPath = "worlds/albion/caves/deep/mycave/flooded/cave_flooded.ghf",
			},
		};

		var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
		{
			["worlds/albion/mysteryisland/defaultscenario/defaultscenario.list"] = Encoding.ASCII.GetBytes("mainheightfield_id_18d83b32.ghf\n"),
			["worlds/albion/mysteryisland/summer/summer.list"] = Encoding.ASCII.GetBytes("new_heightfield_id_77013338.ghf\n"),
			["worlds/albion/mysteryisland/winter/winter.list"] = Encoding.ASCII.GetBytes("new_heightfield_1_id_c68c253d.ghf\n"),
			["worlds/albion/sharedoneghf/chapter3/chapter3.list"] = Encoding.ASCII.GetBytes("sole.ghf\n"),
			["worlds/albion/sharedoneghf/defaultscenario/defaultscenario.list"] = Encoding.ASCII.GetBytes("sole.ghf\n"),
			["worlds/albion/caves/deep/mycave/winter/winter.list"] = Encoding.ASCII.GetBytes("cave_flooded.ghf\n"),
		};

		byte[]? Read(string p) => files.TryGetValue(p, out byte[]? b) ? b : null;

		AssertThat(Engine_GameAssets.ResolveLevelCandidate(
			cached, "Albion", "mysteryisland", "winter", Read, null, out LevelEntry winterPick, out _)).IsTrue();
		AssertThat(winterPick.Variant).IsEqual("winter");
		AssertThat(winterPick.Scenario).IsEqual("winter");

		AssertThat(Engine_GameAssets.ResolveLevelCandidate(
			cached, "Albion", "mysteryisland", "summer", Read, null, out LevelEntry summerPick, out _)).IsTrue();
		AssertThat(summerPick.Variant).IsEqual("summer");
		AssertThat(summerPick.Scenario).IsEqual("summer");

		AssertThat(Engine_GameAssets.ResolveLevelCandidate(
			cached, "Albion", "mysteryisland", null, Read, null, out LevelEntry defaultPick, out _)).IsTrue();
		AssertThat(defaultPick.Variant).IsEqual("storm");
		AssertThat(defaultPick.Scenario).IsEqual("defaultscenario");

		// Single-GHF multi-scenario level still gets its scenario stamped accurately, and falls back cleanly when absent.
		AssertThat(Engine_GameAssets.ResolveLevelCandidate(
			cached, "Albion", "sharedoneghf", "Chapter3", Read, null, out LevelEntry singleCh3, out _)).IsTrue();
		AssertThat(singleCh3.Scenario).IsEqual("chapter3");

		AssertThat(Engine_GameAssets.ResolveLevelCandidate(
			cached, "Albion", "sharedoneghf", "missingscenario", Read, null, out LevelEntry singleFallback, out _)).IsTrue();
		AssertThat(singleFallback.Scenario).IsEqual("defaultscenario");

		// Nested LevelPath resolves scenario list at `worlds/albion/caves/deep/mycave/...` even when queried by backslash or leaf name.
		AssertThat(Engine_GameAssets.ResolveLevelCandidate(
			cached, "Albion", @"caves\deep\mycave", "winter", Read, null, out LevelEntry nestedPick, out _)).IsTrue();
		AssertThat(nestedPick.Variant).IsEqual("flooded");
		AssertThat(nestedPick.Scenario).IsEqual("winter");

		// Cached entries must never be mutated.
		foreach (LevelEntry entry in cached)
		{
			AssertThat(entry.Scenario).IsEqual(string.Empty);
		}
	}

	[TestCase]
	public void PruneTerrainCoveredWater_DropsFrozenSheetsAndPreservesRealOpenPools()
	{
		static GhfHeights MakeGrid(int w, int h, float defaultHeight)
		{
			var values = new float[w * h];
			Array.Fill(values, defaultHeight);
			return new GhfHeights
			{
				Width = w,
				Height = h,
				OriginX = 0.5f,
				OriginZ = 0.5f,
				Spacing = 1.0f,
				Values = values,
			};
		}

		// 1. Normal lake (< 50% flush cells) is returned untouched (same reference).
		var normalGrid = MakeGrid(32, 32, 10.0f);
		for (int z = 0; z < 2; z++)
		{
			for (int x = 0; x < 2; x++)
			{
				normalGrid.Values[(z * 32) + x] = 12.767f;
			}
		}
		var normalGround = new Engine_LandscapeGround();
		normalGround.Add(normalGrid);
		var normalMask = new byte[10 * 10];
		Array.Fill(normalMask, (byte)1);
		var normalBody = new WaterBody { BaseHeight = 12.782f };
		normalBody.Tiles.Add(new WaterTile
		{
			CentreX = 5f,
			CentreZ = 5f,
			ExtentX = 10f,
			ExtentZ = 10f,
			CellsX = 10,
			CellsZ = 10,
			Mask = normalMask,
		});
		WaterBody? normalOut = normalGround.PruneTerrainCoveredWater(normalBody, out int remNormal, out int keptNormal);
		AssertThat(object.ReferenceEquals(normalOut, normalBody)).IsTrue();
		AssertThat(remNormal).IsEqual(0);
		AssertThat(keptNormal).IsEqual(100);

		// 2. Completely frozen pond (100 cells at +1.84 cm above ice, plus 2 tiny >25 cm spots < MinOpenPoolCells) -> null.
		var frozenGrid = MakeGrid(32, 32, 37.7416f);
		frozenGrid.Values[(2 * 32) + 2] = 37.50f;
		frozenGrid.Values[(2 * 32) + 3] = 37.50f;
		var frozenGround = new Engine_LandscapeGround();
		frozenGround.Add(frozenGrid);
		var frozenMask = new byte[10 * 10];
		Array.Fill(frozenMask, (byte)1);
		var frozenBody = new WaterBody { BaseHeight = 37.7600f };
		frozenBody.Tiles.Add(new WaterTile
		{
			CentreX = 5f,
			CentreZ = 5f,
			ExtentX = 10f,
			ExtentZ = 10f,
			CellsX = 10,
			CellsZ = 10,
			Mask = frozenMask,
		});
		AssertThat(frozenGround.PruneTerrainCoveredWater(frozenBody, out int remFrozen, out int keptFrozen)).IsNull();
		AssertThat(remFrozen).IsEqual(100);
		AssertThat(keptFrozen).IsEqual(0);

		// 3. Frozen lake (+1.56 cm ice sheet across 16x16 tile) with a 4x4 (16-cell) deep open stream pool
		//    and isolated shallow dimples (+10 cm) on the ice -> prunes all ice & isolated dimples, keeps only the 16 pool cells.
		var mixedGrid = MakeGrid(32, 32, 12.7664f);
		for (int z = 2; z < 6; z++)
		{
			for (int x = 2; x < 6; x++)
			{
				mixedGrid.Values[(z * 32) + x] = 10.0f; // 2.78 m deep connected open pool
			}
		}
		mixedGrid.Values[(12 * 32) + 12] = 12.68f; // isolated 10 cm dimple
		mixedGrid.Values[(12 * 32) + 13] = 12.68f;
		var mixedGround = new Engine_LandscapeGround();
		mixedGround.Add(mixedGrid);
		var mixedMask = new byte[16 * 16];
		Array.Fill(mixedMask, (byte)1);
		var mixedBody = new WaterBody { BaseHeight = 12.7822f };
		mixedBody.Tiles.Add(new WaterTile
		{
			CentreX = 8f,
			CentreZ = 8f,
			ExtentX = 16f,
			ExtentZ = 16f,
			CellsX = 16,
			CellsZ = 16,
			Mask = mixedMask,
		});

		WaterBody? pruned = mixedGround.PruneTerrainCoveredWater(mixedBody, out int remMixed, out int keptMixed);
		AssertThat(pruned).IsNotNull();
		AssertThat(object.ReferenceEquals(pruned, mixedBody)).IsFalse();
		AssertThat(keptMixed).IsEqual(16);
		AssertThat(remMixed).IsEqual(256 - 16);
		AssertThat(pruned!.Tiles.Count).IsEqual(1);
		byte[] outMask = pruned.Tiles[0].Mask;
		for (int z = 0; z < 16; z++)
		{
			for (int x = 0; x < 16; x++)
			{
				bool expectOpen = x >= 2 && x < 6 && z >= 2 && z < 6;
				AssertThat(outMask[(z * 16) + x]).IsEqual(expectOpen ? (byte)1 : (byte)0);
				AssertThat(mixedMask[(z * 16) + x]).IsEqual((byte)1); // Original mask untouched
			}
		}

		// 4. Completely underground body -> null.
		var buriedGrid = MakeGrid(32, 32, 50.0f);
		var buriedGround = new Engine_LandscapeGround();
		buriedGround.Add(buriedGrid);
		AssertThat(buriedGround.PruneTerrainCoveredWater(frozenBody, out int remBuried, out int keptBuried)).IsNull();
		AssertThat(remBuried).IsEqual(100);
		AssertThat(keptBuried).IsEqual(0);
	}
}
