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
    public void LegacyEmbreeOccluders_RetiredInFavorOfStaticHiZCuller()
    {
        AssertThat(typeof(Engine_LevelProps).GetMethod("IsImmutableStaticOccluderCandidate")).IsNull();
        AssertThat(typeof(Engine_PropStreamer).GetMethod("FilterOccluderPlacements")).IsNull();

        AssertThat(Engine_StaticHiZCuller.ShouldExemptFromStaticHiZ(
            "data/art/architecture/bowerstone/townhouse_01.mdl", new Vector3(10f, 8f, 10f), false, false)).IsFalse();
        AssertThat(Engine_StaticHiZCuller.ShouldExemptFromStaticHiZ(
            "data/art/props/city_door_01.mdl", new Vector3(1.5f, 2.5f, 0.2f), false, false)).IsFalse();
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

        // Translucent rigid props unbatch up to 32 copies/cell so Forward+ sorts each bottle/window cleanly
        AssertThat(Engine_LevelProps.ResolveBatchingPolicy(
            "data/art/props/esa_labequip_funnelbottle.mdl",
            isFoliage: false, isTree: false, cellInstanceCount: 4,
            forwardPlus: true, occlusionEnabled: true, unbatchedCountSoFar: Engine_LevelProps.ForwardMaxUnbatchedProps,
            indirectFoliageEligible: false, hasTranslucent: true))
            .IsEqual(Engine_LevelProps.PropBatchDecision.Individual);

        // Above the 32-instance cap or on foliage/trees, translucent falls back to batching
        AssertThat(Engine_LevelProps.ResolveBatchingPolicy(
            "data/art/props/esa_labequip_funnelbottle.mdl",
            isFoliage: false, isTree: false, cellInstanceCount: Engine_LevelProps.MaxUnbatchedTranslucentCellInstances + 1,
            forwardPlus: true, occlusionEnabled: true, unbatchedCountSoFar: 0,
            indirectFoliageEligible: false, hasTranslucent: true))
            .IsEqual(Engine_LevelProps.PropBatchDecision.SpatialMultiMesh);

        AssertThat(Engine_LevelProps.ResolveBatchingPolicy(
            "data/art/foliage/fern.mdl",
            isFoliage: true, isTree: false, cellInstanceCount: 4,
            forwardPlus: true, occlusionEnabled: true, unbatchedCountSoFar: 0,
            indirectFoliageEligible: false, hasTranslucent: true))
            .IsEqual(Engine_LevelProps.PropBatchDecision.SpatialMultiMesh);
    }

    [TestCase]
    public void TranslucentSurfaceSplit_ClustersNearbyPanesAndSplitsDistantShopWindows()
    {
        // Two left window panes (0.4 m apart) + two right window panes (8.0 m away, 0.3 m apart)
        Aabb[] paneBoxes =
        {
            new Aabb(new Vector3(-4.2f, 1.0f, -10.0f), new Vector3(0.5f, 1.5f, 0.1f)),
            new Aabb(new Vector3(-3.8f, 1.0f, -10.0f), new Vector3(0.5f, 1.5f, 0.1f)),
            new Aabb(new Vector3(3.4f, 1.0f, -10.0f), new Vector3(0.5f, 1.5f, 0.1f)),
            new Aabb(new Vector3(3.8f, 1.0f, -10.0f), new Vector3(0.5f, 1.5f, 0.1f)),
        };

        var clusters = Engine_TranslucentSurfaceSplit.ClusterSpatialBoxes(paneBoxes, 1.5f);
        AssertThat(clusters.Count).IsEqual(2);
        AssertThat(clusters[0]).IsEqual(new System.Collections.Generic.List<int> { 0, 1 });
        AssertThat(clusters[1]).IsEqual(new System.Collections.Generic.List<int> { 2, 3 });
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
        Engine_StaticWorldRegistry.Clear();
        try
        {
            Engine_StaticWorldRegistry.BeginRegion("bowerstone_market");
            Engine_StaticWorldRegistry.RegisterStaticSingle(0xCAFE0001u, node: null, 0x11u);
            AssertThat(Engine_StaticWorldRegistry.IsOwnedByStaticWorld(0xCAFE0001u)).IsTrue();

            AssertThat(Engine_StaticWorldRegistry.NotifyDeadEntityAdded(0xCAFE0001u)).IsTrue();
            AssertThat(Engine_StaticWorldRegistry.NotifyEntityBecameDynamic(0xCAFE0001u)).IsTrue();
            // Once dynamic, VFS no longer claims static ownership
            AssertThat(Engine_StaticWorldRegistry.IsOwnedByStaticWorld(0xCAFE0001u)).IsFalse();

            (bool enabled, _, _) = Engine_EntityPropLevers.Batching(
                Engine_EntityPropLevers.Auto, leanModern: false, cellMetres: 16f,
                occlusionEnabled: true, forwardPlus: true, retiredByP4A: true);
            AssertThat(enabled).IsFalse();
        }
        finally
        {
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
