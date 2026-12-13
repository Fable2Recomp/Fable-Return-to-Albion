using System;
using System.Collections.Generic;
using GdUnit4;
using Godot;
using Refii.Core;
using Refii.Entities;
using Refii.Game;
using Refii.Gdb;
using Refii.Level;
using Refii.Lighting;
using Refii.Textures;
using static GdUnit4.Assertions;

namespace Refii.Tests;

[TestSuite]
public sealed class Fable3LevelsSanctuaryPerfTests
{
    private const uint PosHash = 0x11110001u;

    [TestCase]
    public void WorldBounds_AcceptFable3ElevationsAndExtents_WhileRejectingRotations()
    {
        // Brightwall Village high Z elevation (Z = 340m)
        AssertThat(Engine_LevelProps.HasWorldishPosition(new GdbPlacement { X = 120f, Y = 80f, Z = 340f })).IsTrue();
        AssertThat(Engine_GdbPlacements.PlausiblePosition(120f, 80f, 340f)).IsTrue();

        // Mistpeak Renegade Camp negative X (X = -230m)
        AssertThat(Engine_LevelProps.HasWorldishPosition(new GdbPlacement { X = -230f, Y = 50f, Z = 10f })).IsTrue();
        AssertThat(Engine_GdbPlacements.PlausiblePosition(-230f, 50f, 10f)).IsTrue();

        // Shifting Sands & Tabletop extremes (X = -1155, Y = 1195 / Y = -775)
        AssertThat(Engine_LevelProps.HasWorldishPosition(new GdbPlacement { X = -1155f, Y = 1195f, Z = -50f })).IsTrue();
        AssertThat(Engine_GdbPlacements.PlausiblePosition(-1155f, 1195f, -50f)).IsTrue();
        AssertThat(Engine_LevelProps.HasWorldishPosition(new GdbPlacement { X = 100f, Y = -775f, Z = 20f })).IsTrue();
        AssertThat(Engine_GdbPlacements.PlausiblePosition(100f, -775f, 20f)).IsTrue();

        // Non-finite and absurd bounds rejected
        AssertThat(Engine_LevelProps.HasWorldishPosition(new GdbPlacement { X = float.NaN, Y = 0f, Z = 0f })).IsFalse();
        AssertThat(Engine_LevelProps.HasWorldishPosition(new GdbPlacement { X = 3000f, Y = 0f, Z = 0f })).IsFalse();
        AssertThat(Engine_GdbPlacements.PlausiblePosition(3000f, 0f, 0f)).IsFalse();

        // Rotation triplets still rejected by HasWorldishPosition
        AssertThat(Engine_LevelProps.HasWorldishPosition(new GdbPlacement { X = 1.57f, Y = 0f, Z = 0f })).IsFalse();
    }

    [TestCase]
    public void CrossGdbMultiHopInheritance_ResolvesAndHonorsStripsAndExplicitNull()
    {
        const uint vaseHash = 0x8553C7DDu;
        const uint levelTemplateHash = 0xCE8E5A25u;
        const uint globalsGrandparentHash = 0x78CBDDF5u;
        const uint globalsCompHash = 0xA0001001u;
        const uint vaseModelHash = 0xBEEF0001u;

        // Level GDB holds placement -> intermediate level template (3-hop chain into globals GDB)
        var levelDb = new GdbPatchDatabase();
        var vase = new GdbPatchEntry(vaseHash, 1);
        vase.Properties.Add(new(GdbView.HashParent, GdbFieldType.Reference, levelTemplateHash));
        vase.Properties.Add(new(GdbHash.Position, GdbFieldType.Reference, PosHash));
        levelDb.Entries.Add(vase);

        var levelMid = new GdbPatchEntry(levelTemplateHash, 1);
        levelMid.Properties.Add(new(GdbView.HashParent, GdbFieldType.Reference, globalsGrandparentHash));
        levelDb.Entries.Add(levelMid);

        var pos = new GdbPatchEntry(PosHash, 1);
        pos.Properties.Add(new(GdbView.HashVecX, GdbFieldType.Float, BitConverter.SingleToUInt32Bits(10f)));
        pos.Properties.Add(new(GdbView.HashVecY, GdbFieldType.Float, BitConverter.SingleToUInt32Bits(20f)));
        pos.Properties.Add(new(GdbView.HashVecZ, GdbFieldType.Float, BitConverter.SingleToUInt32Bits(30f)));
        levelDb.Entries.Add(pos);

        // Stripped generated layer entity (RemoveComponent on child must stop ancestor component + StatesAppearanceComponent)
        const uint genEntityHash = 0x90001001u;
        var gen = new GdbPatchEntry(genEntityHash, 1);
        gen.Properties.Add(new(GdbView.HashParent, GdbFieldType.Reference, globalsGrandparentHash));
        gen.Properties.Add(new(0x9B41D00Au, GdbFieldType.Reference, GdbHash.StaticMeshComponent));
        levelDb.Entries.Add(gen);

        // DEBUG_InvisibleWall_10: intermediate component explicitly sets ModelFile = Null, blocking ancestor model
        const uint invWallHash = 0x02A63E13u;
        const uint invWallParentHash = 0x05FCF099u;
        const uint invWallCompHash = 0x05FCF0AAu;
        var invWall = new GdbPatchEntry(invWallHash, 1);
        invWall.Properties.Add(new(GdbView.HashParent, GdbFieldType.Reference, invWallParentHash));
        levelDb.Entries.Add(invWall);

        var invWallParent = new GdbPatchEntry(invWallParentHash, 1);
        invWallParent.Properties.Add(new(GdbView.HashParent, GdbFieldType.Reference, globalsGrandparentHash));
        invWallParent.Properties.Add(new(GdbHash.StaticMeshComponent, GdbFieldType.Reference, invWallCompHash));
        levelDb.Entries.Add(invWallParent);

        var invWallComp = new GdbPatchEntry(invWallCompHash, 1);
        invWallComp.Properties.Add(new(GdbHash.ModelFile, GdbFieldType.String, GdbHash.Null));
        levelDb.Entries.Add(invWallComp);

        // Globals GDB holds grandparent with StaticMeshComponent -> component record with ModelFile
        var globalsDb = new GdbPatchDatabase();
        var gp = new GdbPatchEntry(globalsGrandparentHash, 1);
        gp.Properties.Add(new(GdbHash.StaticMeshComponent, GdbFieldType.Reference, globalsCompHash));
        globalsDb.Entries.Add(gp);

        var gpComp = new GdbPatchEntry(globalsCompHash, 1);
        gpComp.Properties.Add(new(GdbHash.ModelFile, GdbFieldType.String, vaseModelHash));
        globalsDb.Entries.Add(gpComp);

        AssertThat(GdbView.TryParse(GdbWriter.Serialize(levelDb), out GdbView levelView, out _)).IsTrue();
        AssertThat(GdbView.TryParse(GdbWriter.Serialize(globalsDb), out GdbView globalsView, out _)).IsTrue();

        var views = new List<GdbView> { levelView, globalsView };

        // 1. 2-hop cross-GDB inheritance resolves Vase_2 -> vaseModelHash
        AssertThat(Engine_GdbPlacements.TryLookupModelPathHashes(views, vaseHash, out List<uint> vaseModels, out _)).IsTrue();
        AssertThat(vaseModels.Count).IsEqual(1);
        AssertThat(vaseModels[0]).IsEqual(vaseModelHash);

        // Also via AugmentPlacementModelHashes with [levelView, globalsView]
        var placements = Engine_GdbPlacements.Parse(levelView, new List<KeyValuePair<uint, string>> { new(vaseHash, "Vase_2") });
        AssertThat(placements.Count).IsEqual(1);
        AssertThat(placements[0].ModelPathHash).IsEqual(0u);
        Engine_LevelProps.AugmentPlacementModelHashes(placements, views, new PropBuildStats());
        AssertThat(placements[0].ModelPathHash).IsEqual(vaseModelHash);

        // 2. DEBUG_InvisibleWall explicit ModelFile=Null stops fallback to globals grandparent model
        AssertThat(Engine_GdbPlacements.TryLookupModelPathHashes(views, invWallHash, out List<uint> invModels, out _)).IsFalse();
        AssertThat(invModels.Count).IsEqual(0);

        // 3. RemoveComponent on child suppresses ancestor StaticMeshComponent across views and makes StatesAppearanceComponent honest
        AssertThat(Engine_GdbPlacements.TryLookupModelPathHashes(views, genEntityHash, out List<uint> genModels, out _)).IsFalse();
        AssertThat(genModels.Count).IsEqual(0);
        AssertThat(levelView.TryLookup(genEntityHash, out int genRecInLevel)).IsTrue();
        // Put GP inside a single combined DB to test StatesAppearanceComponent walking single view with RemoveComponent
        var combinedDb = new GdbPatchDatabase();
        combinedDb.Entries.Add(gen);
        combinedDb.Entries.Add(gp);
        combinedDb.Entries.Add(gpComp);
        AssertThat(GdbView.TryParse(GdbWriter.Serialize(combinedDb), out GdbView combinedView, out _)).IsTrue();
        AssertThat(combinedView.TryLookup(genEntityHash, out int combinedGenRec)).IsTrue();
        AssertThat(Engine_GdbPlacements.StatesAppearanceComponent(combinedView, combinedGenRec)).IsFalse();
    }

    [TestCase]
    public void StaticWorldRegistry_DuplicateNullNodeHandleEmitsGuestPosition()
    {
        Engine_StaticWorldRegistry.BeginRegion("dup_test");
        try
        {
            const uint recDup = 0xEE0227DAu;
            var guestStanding = new Transform3D(Basis.Identity, new Vector3(123.5f, -45.25f, 18.75f));
            Engine_StaticWorldRegistry.RegisterStaticSingle(
                recDup,
                node: null,
                layerHash: 0u,
                standing: guestStanding,
                hasGuestPositionOverride: true);

            AssertThat(Engine_StaticWorldRegistry.IsOwnedByStaticWorld(recDup)).IsTrue();
            Engine_StaticWorldRegistry.PackOwnedRecordsAndPositions(out uint[] keys, out float[] xyz);
            AssertThat(keys.Length).IsEqual(1);
            AssertThat(keys[0]).IsEqual(recDup);
            AssertThat(xyz[0]).IsEqualApprox(123.5f, 1e-4f);
            AssertThat(xyz[1]).IsEqualApprox(-45.25f, 1e-4f);
            AssertThat(xyz[2]).IsEqualApprox(18.75f, 1e-4f);
        }
        finally
        {
            Engine_StaticWorldRegistry.Clear();
        }
    }

    [TestCase]
    public void PackRgb9E5_PreservesHdrDynamicRangeAndClampsZero()
    {
        AssertThat(Engine_LevelBakedLighting.PackRgb9E5(0f, 0f, 0f)).IsEqual(0u);
        AssertThat(Engine_LevelBakedLighting.PackRgb9E5(-1f, -2f, 0f)).IsEqual(0u);

        static (float R, float G, float B) DecodeRgb9E5(uint word)
        {
            int rm = (int)(word & 0x1FFu);
            int gm = (int)((word >> 9) & 0x1FFu);
            int bm = (int)((word >> 18) & 0x1FFu);
            int exp = (int)((word >> 27) & 0x1Fu);
            float scale = MathF.ScaleB(1f, exp - 15 - 9);
            return (rm * scale, gm * scale, bm * scale);
        }

        // Standard SDR & HDR linear light values
        uint sdr = Engine_LevelBakedLighting.PackRgb9E5(0.25f, 0.5f, 1.0f);
        (float sr, float sg, float sb) = DecodeRgb9E5(sdr);
        AssertThat(sr).IsEqualApprox(0.25f, 1e-3f);
        AssertThat(sg).IsEqualApprox(0.5f, 1e-3f);
        AssertThat(sb).IsEqualApprox(1.0f, 1e-3f);

        // HDR values matching Fable 3 scale = 64 raised to 1/1.3 (~24.5)
        uint hdr = Engine_LevelBakedLighting.PackRgb9E5(24.5f, 12.25f, 3.5f);
        (float hr, float hg, float hb) = DecodeRgb9E5(hdr);
        AssertThat(hr).IsEqualApprox(24.5f, 0.1f);
        AssertThat(hg).IsEqualApprox(12.25f, 0.1f);
        AssertThat(hb).IsEqualApprox(3.5f, 0.1f);
    }

    [TestCase]
    public void BvhTree_ParallelIndexPartitionBuildPreservesRayHitsAndPropBounds()
    {
        // Build >40,000 triangles across a grid so parallel SplitAtMid (>32768) exercises multiple parallel tasks.
        const int count = 40000;
        var tris = new Engine_LevelShadowMaps.BvhTriangle[count];
        for (int i = 0; i < count; i++)
        {
            float x = (i % 200) * 1.0f;
            float z = (i / 200) * 1.0f;
            tris[i] = new Engine_LevelShadowMaps.BvhTriangle(
                new Vector3(x, 0f, z),
                new Vector3(x + 0.5f, 0f, z),
                new Vector3(x, 0f, z + 0.5f),
                Engine_LevelShadowMaps.BvhTriangle.DefaultFlags);
        }

        // Add one elevated blocker triangle at (50, 5, 50)
        tris[count - 1] = new Engine_LevelShadowMaps.BvhTriangle(
            new Vector3(49f, 5f, 49f),
            new Vector3(52f, 5f, 49f),
            new Vector3(49f, 5f, 52f),
            Engine_LevelShadowMaps.BvhTriangle.DefaultFlags);

        var bvh = new Engine_LevelShadowMaps.BvhTree(tris);
        AssertThat(bvh.TriangleCount).IsEqual(count);
        AssertThat(bvh.HasPropBounds).IsTrue();
        AssertThat(bvh.PropMax.Y).IsEqualApprox(5f, 1e-4f);

        // Ray straight down through (49.5, 10, 49.5) must hit y=5 triangle (t = 5.0)
        bool hit = bvh.TraceClosestHit(new Vector3(49.5f, 10f, 49.5f), Vector3.Down, 0.01f, 20f, out float hitDist, out _);
        AssertThat(hit).IsTrue();
        AssertThat(hitDist).IsEqualApprox(5.0f, 1e-3f);

        // Ray missing geometry above y=10 must not hit
        bool miss = bvh.TraceClosestHit(new Vector3(49.5f, 10f, 49.5f), Vector3.Up, 0.01f, 20f, out _, out _);
        AssertThat(miss).IsFalse();
    }

    [TestCase]
    public void TexLibrary_TrimToBudgetRetainsBoundedComposedOrms()
    {
        Engine_TexLibrary.Clear();
        try
        {
            for (int i = 0; i < 40; i++)
            {
                Engine_TexLibrary.SeedComposedOrmForTest($"orm_key_{i}", null, hasHeight: false);
            }
            AssertThat(Engine_TexLibrary.ComposedOrmStrongCountForTest).IsEqual(40);

            Engine_TexLibrary.TrimToBudget(256L * 1024L * 1024L);
            AssertThat(Engine_TexLibrary.ComposedOrmStrongCountForTest).IsEqual(32);

            Engine_TexLibrary.Clear();
            AssertThat(Engine_TexLibrary.ComposedOrmStrongCountForTest).IsEqual(0);
        }
        finally
        {
            Engine_TexLibrary.Clear();
        }
    }

    [TestCase]
    public void GameRegionPark_ClassifiesSanctuarySwapsAndManagesTwoSlotsCleanly()
    {
        // Transition policy matrix
        AssertThat(GameRegionPark.IsSanctuaryLevel("fable3/pvp_gui\\gui")).IsTrue();
        AssertThat(GameRegionPark.IsSanctuaryLevel("pvp_gui/gui")).IsTrue();
        AssertThat(GameRegionPark.IsSanctuaryLevel("Albion/BrightwallVillage")).IsFalse();

        AssertThat(GameRegionPark.ShouldParkForSanctuarySwap(
            isFable3: true, MemoryTier.High, unloaded: false, holdingForProps: false,
            "Albion/NewMillFields", "pvp_gui\\gui")).IsTrue();
        AssertThat(GameRegionPark.ShouldParkForSanctuarySwap(
            isFable3: true, MemoryTier.Medium, unloaded: false, holdingForProps: false,
            "pvp_gui\\gui", "Albion/NewMillFields")).IsTrue();

        // Disallowed cases: Fable 2, Low tier, unloaded (full load), still streaming, world->world
        AssertThat(GameRegionPark.ShouldParkForSanctuarySwap(
            isFable3: false, MemoryTier.High, unloaded: false, holdingForProps: false,
            "Albion/NewMillFields", "pvp_gui\\gui")).IsFalse();
        AssertThat(GameRegionPark.ShouldParkForSanctuarySwap(
            isFable3: true, MemoryTier.Low, unloaded: false, holdingForProps: false,
            "Albion/NewMillFields", "pvp_gui\\gui")).IsFalse();
        AssertThat(GameRegionPark.ShouldParkForSanctuarySwap(
            isFable3: true, MemoryTier.High, unloaded: true, holdingForProps: false,
            "Albion/NewMillFields", "pvp_gui\\gui")).IsFalse();
        AssertThat(GameRegionPark.ShouldParkForSanctuarySwap(
            isFable3: true, MemoryTier.High, unloaded: false, holdingForProps: true,
            "Albion/NewMillFields", "pvp_gui\\gui")).IsFalse();
        AssertThat(GameRegionPark.ShouldParkForSanctuarySwap(
            isFable3: true, MemoryTier.High, unloaded: false, holdingForProps: false,
            "Albion/NewMillFields", "Albion/BrightwallVillage")).IsFalse();

        // Two-slot park store / take / eviction / discard
        var park = new GameRegionPark();
        var gameplay1 = new GameRegionPark.GameParkedRegion
        {
            Key = 0x1111u,
            Scenario = "defaultscenario",
            Standing = "Albion/NewMillFields",
            LevelName = "NewMillFields",
            Region = null,
            MeshCopiesForgotten = true,
            SawNotReadyWhileLoaded = false,
        };
        var sanctuary = new GameRegionPark.GameParkedRegion
        {
            Key = 0x2222u,
            Scenario = "defaultscenario",
            Standing = "fable3/pvp_gui\\gui",
            LevelName = "gui",
            Region = null,
            MeshCopiesForgotten = false,
            SawNotReadyWhileLoaded = false,
        };
        var gameplay2 = new GameRegionPark.GameParkedRegion
        {
            Key = 0x3333u,
            Scenario = "defaultscenario",
            Standing = "Albion/BrightwallVillage",
            LevelName = "BrightwallVillage",
            Region = null,
            MeshCopiesForgotten = true,
            SawNotReadyWhileLoaded = false,
        };

        park.Store(gameplay1, out var evicted1);
        AssertThat(evicted1).IsNull();
        park.Store(sanctuary, out var evicted2);
        AssertThat(evicted2).IsNull();
        AssertThat(park.ParkedCount).IsEqual(2);

        // Wrong scenario misses
        AssertThat(park.TryTake(0x1111u, "otherscenario", out _)).IsFalse();

        // Exact match hits and vacates its slot
        AssertThat(park.TryTake(0x1111u, "defaultscenario", out var taken)).IsTrue();
        AssertThat(taken).IsSame(gameplay1);
        AssertThat(park.ParkedCount).IsEqual(1);

        // Storing two gameplay regions evicts the prior gameplay region cleanly while leaving Sanctuary intact
        park.Store(gameplay1, out _);
        park.Store(gameplay2, out var evictedGameplay);
        AssertThat(evictedGameplay).IsSame(gameplay1);
        AssertThat(park.ParkedCount).IsEqual(2);

        int disposed = 0;
        park.DiscardAll(_ => disposed++);
        AssertThat(disposed).IsEqual(2);
        AssertThat(park.ParkedCount).IsEqual(0);
    }

    [TestCase]
    public void GameRegionPark_FastTravelFromSanctuaryDiscardsStaleGameplayWithoutEvictingSanctuary()
    {
        var park = new GameRegionPark();
        var levelA = new GameRegionPark.GameParkedRegion
        {
            Key = 0x1111u,
            Scenario = "defaultscenario",
            Standing = "Fable3/Albion\\BrightwallVillage",
            LevelName = "BrightwallVillage",
            Region = null,
            MeshCopiesForgotten = true,
            SawNotReadyWhileLoaded = false,
        };
        var sanctuary = new GameRegionPark.GameParkedRegion
        {
            Key = 0x2222u,
            Scenario = "defaultscenario",
            Standing = "Fable3/pvp_gui\\gui",
            LevelName = "gui",
            Region = null,
            MeshCopiesForgotten = false,
            SawNotReadyWhileLoaded = false,
        };

        park.Store(levelA, out _);
        park.Store(sanctuary, out _);
        AssertThat(park.ParkedCount).IsEqual(2);

        // Fast-travel out of Sanctuary to Level B (different gameplay key):
        // TryTake misses, then discarding only the destination's slot frees Level A while Sanctuary stays parked.
        const uint levelBKey = 0x3333u;
        const string levelBDest = "Fable3/Albion\\BWSMarket";
        AssertThat(park.TryTake(levelBKey, "defaultscenario", out _)).IsFalse();

        var disposed = new System.Collections.Generic.List<GameRegionPark.GameParkedRegion>();
        park.DiscardSlot(GameRegionPark.SlotFor(levelBDest), disposed.Add);

        AssertThat(disposed.Count).IsEqual(1);
        AssertThat(disposed[0]).IsSame(levelA);
        AssertThat(park.ParkedCount).IsEqual(1);

        AssertThat(park.TryTake(sanctuary.Key, "defaultscenario", out var takenSanctuary)).IsTrue();
        AssertThat(takenSanctuary).IsSame(sanctuary);
        AssertThat(park.ParkedCount).IsEqual(0);
    }
}
