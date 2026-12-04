using System;
using System.Collections.Generic;
using GdUnit4;
using Godot;
using Refii.Entities;
using Refii.Level;
using Refii.Lighting;
using static GdUnit4.Assertions;

namespace Refii.Tests.Level;

[TestSuite]
public class OcclusionBatchingAndBoundsTests
{
    [TestCase]
    public void BuildingOccluderSaveEligibility_AllowsAlwaysOnArchitectureAndRejectsMutableProps()
    {
        var alwaysOn = new HashSet<uint> { 0x1001u, 0x1002u };

        // AlwaysOn static architecture passes
        AssertThat(Engine_LevelProps.IsImmutableStaticOccluderCandidate(
            "data/art/architecture/bowerstone/townhouse_01.mdl", 0x1001u, alwaysOn)).IsTrue();
        // Outdoor word does not false-trigger "door" token filter
        AssertThat(Engine_LevelProps.IsImmutableStaticOccluderCandidate(
            "data/art/architecture/outdoor_wall_02.mdl", 0x1002u, alwaysOn)).IsTrue();
        // Engine unrecorded geometry (recordHash == 0) passes unless mutable token
        AssertThat(Engine_LevelProps.IsImmutableStaticOccluderCandidate(
            "data/art/architecture/castle_wall.mdl", 0u, alwaysOn)).IsTrue();

        // Non-AlwaysOn record (quest/toggleable layer) excluded from immutable occluders
        AssertThat(Engine_LevelProps.IsImmutableStaticOccluderCandidate(
            "data/art/architecture/bowerstone/townhouse_01.mdl", 0x9999u, alwaysOn)).IsFalse();

        // Mutable doors, gates, breakables, crates excluded even if AlwaysOn
        AssertThat(Engine_LevelProps.IsImmutableStaticOccluderCandidate(
            "data/art/props/city_door_01.mdl", 0x1001u, alwaysOn)).IsFalse();
        AssertThat(Engine_LevelProps.IsImmutableStaticOccluderCandidate(
            "data/art/props/iron_gate_02.mdl", 0x1001u, alwaysOn)).IsFalse();
        AssertThat(Engine_LevelProps.IsImmutableStaticOccluderCandidate(
            "data/art/props/breakable_fence.mdl", 0x1001u, alwaysOn)).IsFalse();
        AssertThat(Engine_LevelProps.IsImmutableStaticOccluderCandidate(
            "data/art/props/wooden_crate.mdl", 0x1001u, alwaysOn)).IsFalse();
    }

    [TestCase]
    public void FilterOccluderPlacements_ExtractsOnlyEligibleSubsetForMixedBatches()
    {
        Transform3D[] placements =
        {
            new(Basis.Identity, new Vector3(0, 0, 0)),
            new(Basis.Identity, new Vector3(10, 0, 0)),
            new(Basis.Identity, new Vector3(20, 0, 0)),
        };

        IReadOnlyList<Transform3D>? mixed = Engine_PropStreamer.FilterOccluderPlacements(
            placements, uniformEligible: null, perInstanceMask: new byte[] { 1, 0, 1 }, hasRecordsMeta: true);
        AssertThat(mixed).IsNotNull();
        AssertThat(mixed!.Count).IsEqual(2);
        AssertThat(mixed[0].Origin).IsEqual(new Vector3(0, 0, 0));
        AssertThat(mixed[1].Origin).IsEqual(new Vector3(20, 0, 0));

        IReadOnlyList<Transform3D>? unflaggedWithRecords = Engine_PropStreamer.FilterOccluderPlacements(
            placements, uniformEligible: null, perInstanceMask: null, hasRecordsMeta: true);
        AssertThat(unflaggedWithRecords!.Count).IsEqual(0);
    }

    [TestCase]
    public void WindBoundsMargin_NeverInflatesByModelReach64Metres()
    {
        var union = new Aabb(new Vector3(10f, 0f, 10f), new Vector3(4f, 2f, 4f));
        Aabb rigid = Engine_PropStreamer.ComputeTightBatchBounds(union, swaysInWind: false);
        Aabb swaying = Engine_PropStreamer.ComputeTightBatchBounds(union, swaysInWind: true);

        AssertThat(rigid.Size.X).IsEqual(4f + Engine_PropStreamer.RigidBoundsPadMetres * 2f);
        AssertThat(swaying.Size.X).IsEqual(4f + Engine_PropStreamer.WindSwayBoundsPadMetres * 2f);
        AssertThat(swaying.Size.X).IsLess(Engine_LevelProps.ModelReach);
    }

    [TestCase]
    public void P4A_RetiredEntityBatches_NeverCreatesSplitBatches()
    {
        AssertThat(Engine_StaticWorldRegistry.ShouldRetireEntityBatches).IsTrue();
        (bool enabled, _, int minInstances) = Engine_EntityPropLevers.Batching(
            Engine_EntityPropLevers.Auto, leanModern: false, cellMetres: 16f,
            occlusionEnabled: true, forwardPlus: true, retiredByP4A: true);
        AssertThat(enabled).IsFalse();
        AssertThat(minInstances).IsEqual(1);
    }

    [TestCase]
    public void ShadowProxyNativeRange_CombinesTieredReachAndDisablesWhenZero()
    {
        (float end, float margin) = Engine_ShadowReach.ComputeNativeShadowRange(
            drawRangeEnd: 80f,
            itemLongestAxis: 1.0f,
            batchSpread: 5f,
            reachScale: 1.0f);
        AssertThat(end).IsGreater(0f);
        AssertThat(end).IsLessEqual(80f);
        AssertThat(margin).IsGreater(0f);

        (float clampedEnd, _) = Engine_ShadowReach.ComputeNativeShadowRange(
            drawRangeEnd: 15f,
            itemLongestAxis: 20.0f,
            batchSpread: 2f,
            reachScale: 1.0f);
        AssertThat(clampedEnd).IsEqual(15f);

        (float disabledEnd, float disabledMargin) = Engine_ShadowReach.ComputeNativeShadowRange(
            drawRangeEnd: 0f,
            itemLongestAxis: 2.0f,
            batchSpread: 2f,
            reachScale: 0f);
        AssertThat(disabledEnd).IsEqual(0f);
        AssertThat(disabledMargin).IsEqual(0f);
    }

    [TestCase]
    public void MergedOccluderChunkBuilder_Splits64mChunksIsolatesLayersAndFlipsMirroredWinding()
    {
        var builder = new Engine_BuildingOccluders.StaticOccluderChunkBuilder(64f);
        Vector3[] triVerts =
        {
            new(0f, 0f, 0f),
            new(1f, 0f, 0f),
            new(0f, 1f, 0f),
        };
        int[] triIndices = { 0, 1, 2 };

        // Chunk (0, 0) static unflipped
        builder.AddTriangles(triVerts, triIndices, new Transform3D(Basis.Identity, new Vector3(10f, 0f, 10f)), layerHash: 0u);
        // Same chunk (0, 0) static mirrored negative-determinant transform -> flips indices (0, 2, 1)
        Basis mirroredBasis = Basis.Identity.Scaled(new Vector3(-1f, 1f, 1f));
        builder.AddTriangles(triVerts, triIndices, new Transform3D(mirroredBasis, new Vector3(12f, 0f, 12f)), layerHash: 0u);
        // Distant chunk (1, 0) static
        builder.AddTriangles(triVerts, triIndices, new Transform3D(Basis.Identity, new Vector3(70f, 0f, 10f)), layerHash: 0u);
        // Same spatial location (0, 0) but isolated toggleable layerHash != 0
        builder.AddTriangles(triVerts, triIndices, new Transform3D(Basis.Identity, new Vector3(10f, 0f, 10f)), layerHash: 0xABCD1234u);

        List<Engine_BuildingOccluders.MergedChunkData> chunks = builder.BuildDirtyChunks();
        AssertThat(chunks.Count).IsEqual(3);

        var staticOrigin = chunks.Find(c => c.Key == new Engine_BuildingOccluders.OccluderChunkKey(0, 0, 0u));
        AssertThat(staticOrigin.Triangles.Length).IsEqual(6);
        // First triangle unflipped: (0, 1, 2); second triangle flipped: (3, 5, 4)
        AssertThat(staticOrigin.Triangles[0]).IsEqual(0);
        AssertThat(staticOrigin.Triangles[1]).IsEqual(1);
        AssertThat(staticOrigin.Triangles[2]).IsEqual(2);
        AssertThat(staticOrigin.Triangles[3]).IsEqual(3);
        AssertThat(staticOrigin.Triangles[4]).IsEqual(5);
        AssertThat(staticOrigin.Triangles[5]).IsEqual(4);
    }

    [TestCase]
    public void PropBatchTierPolicy_RespectsHeroUnbatchingAndBatchesRepeatedProps()
    {
        // Hero buildings remain individual on Forward+ when under unbatched cap (256)
        AssertThat(Engine_LevelProps.ResolveBatchingPolicy(
            "data/art/architecture/bowerstone/tavern_exterior.mdl",
            isFoliage: false, isTree: false, cellInstanceCount: 8,
            forwardPlus: true, occlusionEnabled: true, unbatchedCountSoFar: 0))
            .IsEqual(Engine_LevelProps.PropBatchDecision.Individual);

        // Beyond 256 hero unbatch cap on Forward+, repeated architecture batches cleanly
        AssertThat(Engine_LevelProps.ResolveBatchingPolicy(
            "data/art/architecture/bowerstone/tavern_exterior.mdl",
            isFoliage: false, isTree: false, cellInstanceCount: 4,
            forwardPlus: true, occlusionEnabled: true, unbatchedCountSoFar: Engine_LevelProps.ForwardMaxUnbatchedProps))
            .IsEqual(Engine_LevelProps.PropBatchDecision.SpatialMultiMesh);

        // Repeated rigid props (2+ copies) keep batching into MultiMeshes + merged PropShadow twins
        AssertThat(Engine_LevelProps.ResolveBatchingPolicy(
            "data/art/props/market_barrel.mdl",
            isFoliage: false, isTree: false, cellInstanceCount: 2,
            forwardPlus: true, occlusionEnabled: true, unbatchedCountSoFar: 10))
            .IsEqual(Engine_LevelProps.PropBatchDecision.SpatialMultiMesh);

        // Singleton props stay Individual
        AssertThat(Engine_LevelProps.ResolveBatchingPolicy(
            "data/art/props/market_barrel.mdl",
            isFoliage: false, isTree: false, cellInstanceCount: 1,
            forwardPlus: true, occlusionEnabled: true, unbatchedCountSoFar: 10))
            .IsEqual(Engine_LevelProps.PropBatchDecision.Individual);

        // Mobile batches >= 2 copies
        AssertThat(Engine_LevelProps.ResolveBatchingPolicy(
            "data/art/props/market_barrel.mdl",
            isFoliage: false, isTree: false, cellInstanceCount: 2,
            forwardPlus: false, occlusionEnabled: true, unbatchedCountSoFar: 0))
            .IsEqual(Engine_LevelProps.PropBatchDecision.SpatialMultiMesh);
    }

    [TestCase]
    public void MergedOccluderWorldBounds_FlipsRegionMirroredXAndCapsRegionTriangles()
    {
        var localChunk = new Aabb(new Vector3(130f, 38f, 280f), new Vector3(16f, 12f, 20f));
        var regionRootXform = new Transform3D(Basis.Identity.Scaled(new Vector3(-1f, 1f, 1f)), Vector3.Zero);

        Aabb worldBounds = Engine_BuildingOccluders.TransformBoundsToWorld(localChunk, regionRootXform);
        // Local [+130..+146] mirrors to World [-146..-130] matching camera GlobalPosition X = -135!
        AssertThat(worldBounds.Position.X).IsEqual(-146f);
        AssertThat(worldBounds.End.X).IsEqual(-130f);
        AssertThat(Engine_BuildingOccluders.MaxRegionOccluderTriangles).IsEqual(80_000L);
        AssertThat(Engine_BuildingOccluders.MaxArchitectureOccluderTriangles).IsEqual(64_000L);
        AssertThat(Engine_BuildingOccluders.MaxTerrainOccluderTriangles).IsEqual(16_000L);
        AssertThat(Engine_BuildingOccluders.MaxSurfaceOccluderTriangles).IsEqual(180);
    }

    [TestCase]
    public void IndirectFoliage_DetachAllResetsActiveCountsSafely()
    {
        Engine_GpuIndirectFoliage.DetachAllOnMainThread();
        AssertThat(Engine_GpuIndirectFoliage.ActiveBatchCount).IsEqual(0);
        AssertThat(Engine_GpuIndirectFoliage.TotalIndirectInstances).IsEqual(0L);
    }

    [TestCase]
    public void StaticWorldRegistry_TracksOwnershipAndP4aEntityBatchRetirement()
    {
        Engine_StaticWorldRegistry.Mode = Engine_StaticWorldRegistry.RegionOwnershipMode.HostVfsOwned;
        Engine_StaticWorldRegistry.Clear();
        Engine_StaticWorldRegistry.RegionOwnershipMode originalMode = Engine_StaticWorldRegistry.Mode;
        Engine_StaticWorldRegistry.Mode = Engine_StaticWorldRegistry.RegionOwnershipMode.GuestLegacy;
        try
        {
            Engine_StaticWorldRegistry.BeginRegion("bowerstone_market");
            AssertThat(Engine_StaticWorldRegistry.ShouldRetireEntityBatches).IsFalse();

            Engine_StaticWorldRegistry.RegisterStaticSingle(0xCAFE0001u, node: null, 0x11u);
            AssertThat(Engine_StaticWorldRegistry.IsOwnedByStaticWorld(0xCAFE0001u)).IsTrue();

            AssertThat(Engine_StaticWorldRegistry.NotifyDeadEntityAdded(0xCAFE0001u)).IsTrue();
            AssertThat(Engine_StaticWorldRegistry.NotifyEntityBecameDynamic(0xCAFE0001u)).IsTrue();
            // Once dynamic, VFS no longer claims static ownership
            AssertThat(Engine_StaticWorldRegistry.IsOwnedByStaticWorld(0xCAFE0001u)).IsFalse();

            Engine_StaticWorldRegistry.Mode = Engine_StaticWorldRegistry.RegionOwnershipMode.HostVfsOwned;
            AssertThat(Engine_StaticWorldRegistry.ShouldRetireEntityBatches).IsTrue();
            (bool enabled, _, _) = Engine_EntityPropLevers.Batching(
                Engine_EntityPropLevers.Auto, leanModern: false, cellMetres: 16f,
                occlusionEnabled: true, forwardPlus: true, retiredByP4A: Engine_StaticWorldRegistry.ShouldRetireEntityBatches);
            AssertThat(enabled).IsFalse();
        }
        finally
        {
            Engine_StaticWorldRegistry.Mode = originalMode;
            Engine_StaticWorldRegistry.Clear();
        }
    }

    [TestCase]
    public void IndirectFoliageEligibility_RequiresForwardPlusNonShadowedFoliageAndThreshold()
    {
        AssertThat(Engine_GpuIndirectFoliage.IsCandidateEligible(
            forwardPlus: true, isFoliage: true, castsShadow: false, instanceCount: 64)).IsTrue();

        // Below 64 threshold -> static MultiMesh
        AssertThat(Engine_GpuIndirectFoliage.IsCandidateEligible(
            forwardPlus: true, isFoliage: true, castsShadow: false, instanceCount: 63)).IsFalse();

        // Shadow casters -> excluded (preserve shadow pass compatibility)
        AssertThat(Engine_GpuIndirectFoliage.IsCandidateEligible(
            forwardPlus: true, isFoliage: true, castsShadow: true, instanceCount: 256)).IsFalse();

        // Non-foliage -> excluded
        AssertThat(Engine_GpuIndirectFoliage.IsCandidateEligible(
            forwardPlus: true, isFoliage: false, castsShadow: false, instanceCount: 256)).IsFalse();

        // Mobile -> excluded by default
        AssertThat(Engine_GpuIndirectFoliage.IsCandidateEligible(
            forwardPlus: false, isFoliage: true, castsShadow: false, instanceCount: 256)).IsFalse();

        // In pure-managed test host without RD runtime, IsEligible fails closed cleanly
        AssertThat(Engine_GpuIndirectFoliage.IsEligible(
            forwardPlus: true, isFoliage: true, castsShadow: false, instanceCount: 128)).IsFalse();
    }
}
