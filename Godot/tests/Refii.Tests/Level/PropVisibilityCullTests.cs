namespace Refii.Tests.Level;

using System;
using System.Linq;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Launcher.Core;
using Refii.Level;

[TestSuite]
public class PropVisibilityCullTests
{
    [TestCase]
    public void TestPropCullDistanceScaleCVarIsRegistered()
    {
        var def = RuntimeCVarsGodot.Definitions.FirstOrDefault(d => d.Name == "prop_cull_distance_scale");
        AssertThat(def).IsNotNull();
        AssertThat(def!.Category).IsEqual(RuntimeCVarsGodot.DisplayCategory);
        AssertThat(def.DefaultValue).IsEqual("1");
    }

    [TestCase]
    public void TestFoliageDensityIsHeldBetweenAQuarterAndAll()
    {
        AssertThat(Engine_LevelProps.ClampFoliageDensity(0.5f)).IsEqual(0.5f);
        AssertThat(Engine_LevelProps.ClampFoliageDensity(0.1f)).IsEqual(0.25f);
        AssertThat(Engine_LevelProps.ClampFoliageDensity(3f)).IsEqual(1f);
        AssertThat(Engine_LevelProps.ClampFoliageDensity(0f)).IsEqual(1f);
        AssertThat(Engine_LevelProps.ClampFoliageDensity(float.NaN)).IsEqual(1f);
        var def = RuntimeCVarSet.All.FirstOrDefault(d => d.Name == Engine_LevelProps.FoliageDensityKey);
        AssertThat(def).IsNotNull();
        AssertThat(def!.DefaultValue).IsEqual("1");
    }

    [TestCase]
    public void TestBuildingPathDetectionExemptsArchitecturalModels()
    {
        // Real building shells and major structures
        AssertThat(Engine_PropStreamer.IsBuildingPath("art/environment/regions/bowerstone/buildings/dotxsi/bs_market_tavern/exterior.mdl", 12f)).IsTrue();
        AssertThat(Engine_PropStreamer.IsBuildingPath("art/environment/regions/bowerstone/structures/dotxsi/bs_market_clocktower/clocktower.mdl", 25f)).IsTrue();
        AssertThat(Engine_PropStreamer.IsBuildingPath("art/architecture/bridges/stone_bridge.mdl", 15f)).IsTrue();
        AssertThat(Engine_PropStreamer.IsBuildingPath("art/environment/regions/bowerstone/buildings/dotxsi/bs_market_tavern/interior.mdl", 10f)).IsTrue();
        AssertThat(Engine_PropStreamer.IsBuildingPath("art/environment/regions/bowerstone/buildings/gatehouse.mdl", 14f)).IsTrue();

        // Dressing models under 2.5m must NEVER be exempt, even if located under Buildings/ or Structures/ in the art tree
        AssertThat(Engine_PropStreamer.IsBuildingPath("art/environment/regions/bowerstone/buildings/dotxsi/bs_market_generalshop_canopy_front/bs_market_generalshop_canopy_front.mdl", 1.8f)).IsFalse();
        AssertThat(Engine_PropStreamer.IsBuildingPath("art/environment/regions/bowerstone/buildings/dotxsi/bs_market_generalshop_counter/bs_market_generalshop_counter.mdl", 1.2f)).IsFalse();
        AssertThat(Engine_PropStreamer.IsBuildingPath("art/environment/dressing/props/wooden_barrel.mdl", 0.8f)).IsFalse();
        AssertThat(Engine_PropStreamer.IsBuildingPath("art/environment/dressing/props/market_crate.mdl", 1.0f)).IsFalse();
        AssertThat(Engine_PropStreamer.IsBuildingPath("art/environment/dressing/props/tankard.mdl", 0.2f)).IsFalse();
        AssertThat(Engine_PropStreamer.IsBuildingPath("", 1.0f)).IsFalse();
    }

    [TestCase]
    public void TestSmallPropTieredDistanceCullingCalculation()
    {
        // Default scale = 1.0
        // Extent < 0.5m -> 45m
        AssertThat(Engine_PropStreamer.CalculateTieredCullDistance(0.2f, 1.0f)).IsEqual(45.0f);
        AssertThat(Engine_PropStreamer.CalculateTieredCullDistance(0.49f, 1.0f)).IsEqual(45.0f);

        // Extent < 1.0m -> 60m
        AssertThat(Engine_PropStreamer.CalculateTieredCullDistance(0.5f, 1.0f)).IsEqual(60.0f);
        AssertThat(Engine_PropStreamer.CalculateTieredCullDistance(0.8f, 1.0f)).IsEqual(60.0f);

        // Extent < 1.5m -> 90m
        AssertThat(Engine_PropStreamer.CalculateTieredCullDistance(1.0f, 1.0f)).IsEqual(90.0f);
        AssertThat(Engine_PropStreamer.CalculateTieredCullDistance(1.2f, 1.0f)).IsEqual(90.0f);

        // Extent < 2.5m -> 120m
        AssertThat(Engine_PropStreamer.CalculateTieredCullDistance(1.5f, 1.0f)).IsEqual(120.0f);
        AssertThat(Engine_PropStreamer.CalculateTieredCullDistance(2.0f, 1.0f)).IsEqual(120.0f);

        // Extent >= 2.5m (market stalls, large wagons) -> 0 (no size clamp)
        AssertThat(Engine_PropStreamer.CalculateTieredCullDistance(2.5f, 1.0f)).IsEqual(0.0f);
        AssertThat(Engine_PropStreamer.CalculateTieredCullDistance(3.5f, 1.0f)).IsEqual(0.0f);
    }

    [TestCase]
    public void TestSmallPropTieredDistanceCullingScalesDynamically()
    {
        // Scale = 1.5
        AssertThat(Engine_PropStreamer.CalculateTieredCullDistance(0.3f, 1.5f)).IsEqual(67.5f);
        AssertThat(Engine_PropStreamer.CalculateTieredCullDistance(0.8f, 1.5f)).IsEqual(90.0f);
        AssertThat(Engine_PropStreamer.CalculateTieredCullDistance(1.2f, 1.5f)).IsEqual(135.0f);
        AssertThat(Engine_PropStreamer.CalculateTieredCullDistance(2.0f, 1.5f)).IsEqual(180.0f);

        // Scale = 2.0
        AssertThat(Engine_PropStreamer.CalculateTieredCullDistance(0.3f, 2.0f)).IsEqual(90.0f);
        AssertThat(Engine_PropStreamer.CalculateTieredCullDistance(0.8f, 2.0f)).IsEqual(120.0f);
        AssertThat(Engine_PropStreamer.CalculateTieredCullDistance(1.2f, 2.0f)).IsEqual(180.0f);
        AssertThat(Engine_PropStreamer.CalculateTieredCullDistance(2.0f, 2.0f)).IsEqual(240.0f);

        // Scale <= 0 disables size culling
        AssertThat(Engine_PropStreamer.CalculateTieredCullDistance(0.3f, 0.0f)).IsEqual(0.0f);
        AssertThat(Engine_PropStreamer.CalculateTieredCullDistance(0.8f, -1.0f)).IsEqual(0.0f);
    }

    [TestCase]
    public void TestBakeDrainTakesTheHeldBudgetAndKeepsItsOwnInPlay()
    {
        AssertThat(Engine_PropStreamer.DrainMilliseconds(100.0)).IsEqual(100.0);
        AssertThat(Engine_PropStreamer.DrainMilliseconds(Engine_PropStreamer.DefaultMsPerFrame)).IsEqual(2.0);
    }

    [TestCase]
    public void TestSpatialLocalityBatchLimitIsSetToOne()
    {
        AssertThat(Engine_LevelProps.SelectableInstanceLimit).IsEqual(1);
    }

    [TestCase]
    public void TestStaticHiZPreservesReflectionLayerOnlyForExteriorReflectedStaticEntries()
    {
        uint reflected = Engine_ReflectionLayer.ReflectedLayers;
        uint unreflected = 1u;

        // Exterior reflected FullyCulled and proxied ShadowOnly stay on Layer 16 for planar water mirrors.
        AssertThat(Engine_StaticHiZCuller.ShouldPreserveReflectionLayer(
            isInterior: false, reflected, followGuestContract: true, hasShadowProxy: false, Engine_StaticHiZCuller.StaticCullMode.FullyCulled)).IsTrue();
        AssertThat(Engine_StaticHiZCuller.ShouldPreserveReflectionLayer(
            isInterior: false, reflected, followGuestContract: true, hasShadowProxy: true, Engine_StaticHiZCuller.StaticCullMode.ShadowOnly)).IsTrue();

        // Unproxied ShadowOnly, interiors, non-reflected props, visible modes, or disabled guest contract must not preserve.
        AssertThat(Engine_StaticHiZCuller.ShouldPreserveReflectionLayer(
            isInterior: false, reflected, followGuestContract: true, hasShadowProxy: false, Engine_StaticHiZCuller.StaticCullMode.ShadowOnly)).IsFalse();
        AssertThat(Engine_StaticHiZCuller.ShouldPreserveReflectionLayer(
            isInterior: true, reflected, followGuestContract: true, hasShadowProxy: true, Engine_StaticHiZCuller.StaticCullMode.FullyCulled)).IsFalse();
        AssertThat(Engine_StaticHiZCuller.ShouldPreserveReflectionLayer(
            isInterior: false, unreflected, followGuestContract: true, hasShadowProxy: true, Engine_StaticHiZCuller.StaticCullMode.FullyCulled)).IsFalse();
        AssertThat(Engine_StaticHiZCuller.ShouldPreserveReflectionLayer(
            isInterior: false, reflected, followGuestContract: false, hasShadowProxy: true, Engine_StaticHiZCuller.StaticCullMode.FullyCulled)).IsFalse();
        AssertThat(Engine_StaticHiZCuller.ShouldPreserveReflectionLayer(
            isInterior: false, reflected, followGuestContract: true, hasShadowProxy: true, Engine_StaticHiZCuller.StaticCullMode.VisibleWithShadow)).IsFalse();
    }

    [TestCase]
    public void TestReflectionLayerResolveMainCameraCullMaskStripsWhenFollowingGuest()
    {
        bool previous = Engine_ReflectionLayer.FollowGuest;
        try
        {
            uint baseMask = 0xFFFFFu;
            Engine_ReflectionLayer.FollowGuest = true;
            uint stripped = Engine_ReflectionLayer.ResolveMainCameraCullMask(baseMask);
            AssertThat((stripped & Engine_ReflectionLayer.Mask) == 0u).IsTrue();
            AssertThat((stripped & 1u) != 0u).IsTrue();

            Engine_ReflectionLayer.FollowGuest = false;
            uint restored = Engine_ReflectionLayer.ResolveMainCameraCullMask(stripped);
            AssertThat((restored & Engine_ReflectionLayer.Mask) == Engine_ReflectionLayer.Mask).IsTrue();
        }
        finally
        {
            Engine_ReflectionLayer.FollowGuest = previous;
        }
    }

    [TestCase]
    public void TestStaticHiZShouldReapplyCullModeWhenLayerChangesOnSameCullMode()
    {
        // Re-zoning a preserveReflection FullyCulled entry to indoor sets wantLayerMask = false
        // while mode stays FullyCulled and LayerMaskedForReflection may already be cleared by NotifyLayersChanged.
        AssertThat(Engine_StaticHiZCuller.ShouldReapplyCullMode(
            Engine_StaticHiZCuller.StaticCullMode.FullyCulled,
            Engine_StaticHiZCuller.StaticCullMode.FullyCulled,
            wantLayerMask: false,
            layerMaskedForReflection: false,
            needsReapply: true,
            forceReapplyAll: false)).IsTrue();

        AssertThat(Engine_StaticHiZCuller.ShouldReapplyCullMode(
            Engine_StaticHiZCuller.StaticCullMode.FullyCulled,
            Engine_StaticHiZCuller.StaticCullMode.FullyCulled,
            wantLayerMask: false,
            layerMaskedForReflection: false,
            needsReapply: false,
            forceReapplyAll: true)).IsTrue();

        AssertThat(Engine_StaticHiZCuller.ShouldReapplyCullMode(
            Engine_StaticHiZCuller.StaticCullMode.FullyCulled,
            Engine_StaticHiZCuller.StaticCullMode.FullyCulled,
            wantLayerMask: false,
            layerMaskedForReflection: false,
            needsReapply: false,
            forceReapplyAll: false)).IsFalse();
    }
}
