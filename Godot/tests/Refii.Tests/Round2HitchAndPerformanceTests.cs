using System;
using System.Collections.Generic;
using GdUnit4;
using Refii.Entities;
using Refii.Game;
using Refii.Launcher.Core;
using Refii.Level;
using Refii.Lighting;
using Refii.Models;
using Refii.Ui;
using static GdUnit4.Assertions;

namespace Refii.Tests;

[TestSuite]
public sealed class Round2HitchAndPerformanceTests
{
    [TestCase]
    public void GpuIndirectFoliage_ShouldDispatchBatch_SkipsUnresolvedAndDetached()
    {
        AssertThat(Engine_GpuIndirectFoliage.ShouldDispatchBatch(
            detached: false, buffersResolved: false, multiMeshRidValid: true)).IsFalse();
        AssertThat(Engine_GpuIndirectFoliage.ShouldDispatchBatch(
            detached: true, buffersResolved: true, multiMeshRidValid: true)).IsFalse();
        AssertThat(Engine_GpuIndirectFoliage.ShouldDispatchBatch(
            detached: false, buffersResolved: true, multiMeshRidValid: false)).IsFalse();
        AssertThat(Engine_GpuIndirectFoliage.ShouldDispatchBatch(
            detached: false, buffersResolved: true, multiMeshRidValid: true)).IsTrue();
    }

    [TestCase]
    public void IdlePower_ShouldCapIdleMenu_NeverCapsUnderLoadCoverAndClearsImmediately()
    {
        AssertThat(GameIdlePower.ShouldCapIdleMenu(
            idleSeconds: GameIdlePower.MenuIdleSeconds + 60.0,
            menuUp: true,
            panelUp: false,
            coop: false,
            loadCoverHeld: true)).IsFalse();

        AssertThat(GameIdlePower.ShouldCapIdleMenu(
            idleSeconds: GameIdlePower.MenuIdleSeconds,
            menuUp: true,
            panelUp: false,
            coop: false,
            loadCoverHeld: false)).IsTrue();

        AssertThat(GameIdlePower.ShouldCapIdleMenu(
            idleSeconds: GameIdlePower.MenuIdleSeconds + 10.0,
            menuUp: false,
            panelUp: false,
            coop: false,
            loadCoverHeld: false)).IsFalse();

        GameIdlePower.NotifyActivity();
        AssertThat(GameIdlePower.MenuCapped).IsFalse();
    }

    [TestCase]
    public void GameWorld_ShouldCompactBeforeLoadCoverRelease_RespectsThresholds()
    {
        const long mb = 1024L * 1024L;
        AssertThat(GameWorld.ShouldCompactBeforeLoadCoverRelease(
            lohFragmentedBytes: 192L * mb,
            lohLiveBytes: 80L * mb,
            baselineLohBytes: 60L * mb)).IsTrue();

        AssertThat(GameWorld.ShouldCompactBeforeLoadCoverRelease(
            lohFragmentedBytes: 8L * mb,
            lohLiveBytes: 320L * mb,
            baselineLohBytes: 64L * mb)).IsTrue();

        AssertThat(GameWorld.ShouldCompactBeforeLoadCoverRelease(
            lohFragmentedBytes: 0L,
            lohLiveBytes: 128L * mb,
            baselineLohBytes: -1L)).IsTrue();

        AssertThat(GameWorld.ShouldCompactBeforeLoadCoverRelease(
            lohFragmentedBytes: 8L * mb,
            lohLiveBytes: 80L * mb,
            baselineLohBytes: 48L * mb)).IsFalse();
    }

    [TestCase]
    public void GraphicsPresets_Revision31Upgrade_MigratesBalancedTreeLodsAndPreservesCustom()
    {
        SettingMetadata.CapabilitiesOverride = SettingMetadata.DesktopForwardPlus;
        try
        {
            var balanced = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [GraphicsPresets.Key] = GraphicsPresets.Balanced,
                [GraphicsPresets.RevisionKey] = "30",
                [Engine_TreeCardLods.ClusterKey] = "false",
                [Engine_TreeCardLods.TrunkKey] = "false",
            };
            AssertThat(GraphicsPresets.Upgrade(balanced, SettingMetadata.DesktopForwardPlus)).IsTrue();
            AssertThat(balanced[GraphicsPresets.RevisionKey]).IsEqual(GraphicsPresets.Revision.ToString());
            AssertThat(balanced[Engine_TreeCardLods.ClusterKey]).IsEqual("true");
            AssertThat(balanced[Engine_TreeCardLods.TrunkKey]).IsEqual("true");

            var custom = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [GraphicsPresets.Key] = GraphicsPresets.Custom,
                [GraphicsPresets.RevisionKey] = "30",
                [Engine_TreeCardLods.ClusterKey] = "false",
                [Engine_TreeCardLods.TrunkKey] = "false",
            };
            AssertThat(GraphicsPresets.Upgrade(custom, SettingMetadata.DesktopForwardPlus)).IsTrue();
            AssertThat(custom[GraphicsPresets.Key]).IsEqual(GraphicsPresets.Custom);
            AssertThat(custom[GraphicsPresets.RevisionKey]).IsEqual(GraphicsPresets.Revision.ToString());
            AssertThat(custom[Engine_TreeCardLods.ClusterKey]).IsEqual("false");
            AssertThat(custom[Engine_TreeCardLods.TrunkKey]).IsEqual("false");
        }
        finally
        {
            SettingMetadata.CapabilitiesOverride = null;
        }
    }

    [TestCase]
    public void PlanarReflections_PreservesFullRangeWhileExcludingTinyPropsAndSwayingFoliage()
    {
        WaterMirrorSpec balanced = Engine_WaterQuality.MirrorFor(WaterQualityTier.Balanced);
        AssertThat(balanced.FarPlane).IsEqual(140f);
        AssertThat(balanced.LodPixels).IsEqual(6f);

        AssertThat(Engine_PropStreamer.ShouldExcludeFromPlanarReflection(extent: 1.5f, swaysInWind: false, isBuilding: false)).IsTrue();
        AssertThat(Engine_PropStreamer.ShouldExcludeFromPlanarReflection(extent: 3.1f, swaysInWind: false, isBuilding: false)).IsTrue();
        AssertThat(Engine_PropStreamer.ShouldExcludeFromPlanarReflection(extent: 3.3f, swaysInWind: false, isBuilding: false)).IsFalse();
        AssertThat(Engine_PropStreamer.ShouldExcludeFromPlanarReflection(extent: 6.0f, swaysInWind: true, isBuilding: false)).IsTrue();
        AssertThat(Engine_PropStreamer.ShouldExcludeFromPlanarReflection(extent: 6.0f, swaysInWind: false, isBuilding: false)).IsFalse();
        AssertThat(Engine_PropStreamer.ShouldExcludeFromPlanarReflection(extent: 1.5f, swaysInWind: true, isBuilding: true)).IsFalse();
    }

    [TestCase]
    public void LevelShadowPrebuild_ShouldHoldLoadCoverForBake_ReleasesWhenValidFallbackLoaded()
    {
        AssertThat(Engine_LevelShadowPrebuild.ShouldHoldLoadCoverForBake(
            loadCoverActive: true,
            shadowValid: false,
            hasFallbackShadow: false,
            bakeAo: true,
            aoValid: true,
            hasFallbackAo: true)).IsTrue();

        AssertThat(Engine_LevelShadowPrebuild.ShouldHoldLoadCoverForBake(
            loadCoverActive: true,
            shadowValid: true,
            hasFallbackShadow: true,
            bakeAo: true,
            aoValid: false,
            hasFallbackAo: false)).IsTrue();

        AssertThat(Engine_LevelShadowPrebuild.ShouldHoldLoadCoverForBake(
            loadCoverActive: true,
            shadowValid: true,
            hasFallbackShadow: true,
            bakeAo: true,
            aoValid: false,
            hasFallbackAo: true)).IsFalse();

        AssertThat(Engine_LevelShadowPrebuild.ShouldHoldLoadCoverForBake(
            loadCoverActive: false,
            shadowValid: false,
            hasFallbackShadow: false,
            bakeAo: true,
            aoValid: false,
            hasFallbackAo: false)).IsFalse();
    }

    [TestCase]
    public void HudWorldSprites_AndEntityMeshExit_Policies()
    {
        AssertThat(Engine_HudWorldSprites.MaxPooledMarkers).IsEqual(24);
        AssertThat(Engine_HudWorldSprites.ShouldDeferUnpooledBuild(unpooledBuiltThisFrame: 0, loadCoverHeld: false)).IsFalse();
        AssertThat(Engine_HudWorldSprites.ShouldDeferUnpooledBuild(unpooledBuiltThisFrame: 1, loadCoverHeld: false)).IsFalse();
        AssertThat(Engine_HudWorldSprites.ShouldDeferUnpooledBuild(unpooledBuiltThisFrame: 2, loadCoverHeld: false)).IsTrue();
        AssertThat(Engine_HudWorldSprites.ShouldDeferUnpooledBuild(unpooledBuiltThisFrame: 10, loadCoverHeld: true)).IsFalse();

        AssertThat(GameEntities.DefaultEntityCreateBudgetMs).IsEqual(2.5f);
        AssertThat(GameEntities.ShouldForgetEntityMeshOnExit("bnk://ok_hollowman_helmet.mdl", resourceLoaderCached: true)).IsFalse();
        AssertThat(GameEntities.ShouldForgetEntityMeshOnExit("bnk://ok_hollowman_helmet.mdl", resourceLoaderCached: false)).IsTrue();
        AssertThat(GameEntities.ShouldForgetEntityMeshOnExit(null, resourceLoaderCached: true)).IsTrue();

        AssertThat(Engine_ShadowProxy.CanReuseCachedCasterForAlways(always: true, hasNonNullSharedCaster: true)).IsTrue();
        AssertThat(Engine_ShadowProxy.CanReuseCachedCasterForAlways(always: true, hasNonNullSharedCaster: false)).IsFalse();
        AssertThat(Engine_ShadowProxy.CanReuseCachedCasterForAlways(always: false, hasNonNullSharedCaster: true)).IsFalse();
    }
}
