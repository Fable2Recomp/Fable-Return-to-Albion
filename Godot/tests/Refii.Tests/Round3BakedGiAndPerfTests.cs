using System.Collections.Generic;
using GdUnit4;
using Refii.Launcher.Core;
using Refii.Lighting;
using Refii.Models;
using static GdUnit4.Assertions;

namespace Refii.Tests;

[TestSuite]
public sealed class Round3BakedGiAndPerfTests
{
    [TestCase]
    public void LightZones_ResolveLightCullMask_SeparatesDynamicOnlyFromFullWorldMasks()
    {
        uint outdoorDynamic = Engine_LightZones.ResolveLightCullMask(
            ignoreZoning: false, zone: Engine_ClassicZones.Outdoors, currentInterior: false, dynamicEntitiesOnly: true);
        AssertThat(outdoorDynamic).IsEqual(Engine_LightZones.OutdoorDynamicEntitiesCullMask);
        AssertThat((outdoorDynamic & 1u) == 0u).IsTrue();
        AssertThat((outdoorDynamic & Engine_LevelLights.EntityCasterLayerMask) != 0u).IsTrue();
        AssertThat((outdoorDynamic & Engine_LevelLights.IndoorEntityCasterMask) == 0u).IsTrue();

        uint indoorDynamic = Engine_LightZones.ResolveLightCullMask(
            ignoreZoning: false, zone: 2u, currentInterior: false, dynamicEntitiesOnly: true);
        AssertThat(indoorDynamic).IsEqual(Engine_LightZones.IndoorDynamicEntitiesCullMask);
        AssertThat((indoorDynamic & 1u) == 0u).IsTrue();
        AssertThat((indoorDynamic & Engine_LevelLights.IndoorEntityCasterMask) != 0u).IsTrue();
        AssertThat((indoorDynamic & Engine_LevelLights.EntityCasterLayerMask) == 0u).IsTrue();

        uint unzonedDynamic = Engine_LightZones.ResolveLightCullMask(
            ignoreZoning: false, zone: 0u, currentInterior: false, dynamicEntitiesOnly: true);
        AssertThat(unzonedDynamic).IsEqual(Engine_LightZones.AllDynamicEntitiesCullMask);

        uint allDynamic = Engine_LightZones.ResolveLightCullMask(
            ignoreZoning: true, zone: Engine_ClassicZones.Outdoors, currentInterior: false, dynamicEntitiesOnly: true);
        AssertThat(allDynamic).IsEqual(Engine_LightZones.AllDynamicEntitiesCullMask);
        AssertThat((allDynamic & 1u) == 0u).IsTrue();
        AssertThat((allDynamic & Engine_LevelLights.EntityCasterLayerMask) != 0u).IsTrue();
        AssertThat((allDynamic & Engine_LevelLights.IndoorEntityCasterMask) != 0u).IsTrue();

        uint fullOutdoor = Engine_LightZones.ResolveLightCullMask(
            ignoreZoning: false, zone: Engine_ClassicZones.Outdoors, currentInterior: false, dynamicEntitiesOnly: false);
        AssertThat(fullOutdoor).IsEqual(Engine_LightZones.OutdoorCullMask);
    }

    [TestCase]
    public void BakedGi_ConstantsAndAlwaysOnChannel_MatchV5CoupledPerLightSpec()
    {
        AssertThat(Engine_LevelStaticLighting.Version).IsEqual(5u);
        AssertThat(Engine_LevelLights.StationaryBakedDirectShare).IsEqual(1.0f);

        AssertThat(Engine_LevelLights.ComputeBakedGiDynamicEnergyScale(isStationaryHero: true, bakedGiActive: true))
            .IsEqual(1.0f);
        AssertThat(Engine_LevelLights.ComputeBakedGiDynamicEnergyScale(isStationaryHero: true, bakedGiActive: false))
            .IsEqual(1.0f);
        AssertThat(Engine_LevelLights.ComputeBakedGiDynamicEnergyScale(isStationaryHero: false, bakedGiActive: true))
            .IsEqual(1.0f);

        // Indoors, synthetic flames, and active outdoor flame fixtures bake into Always-On; outdoor streetlamps route to Night.
        AssertThat(Engine_LevelLights.IsBakedAlwaysOnChannel(
            isIndoorLight: true, isSyntheticFlame: false, isFlameFixture: false, initialActive: false)).IsTrue();
        AssertThat(Engine_LevelLights.IsBakedAlwaysOnChannel(
            isIndoorLight: false, isSyntheticFlame: true, isFlameFixture: false, initialActive: false)).IsTrue();
        AssertThat(Engine_LevelLights.IsBakedAlwaysOnChannel(
            isIndoorLight: false, isSyntheticFlame: false, isFlameFixture: true, initialActive: true)).IsTrue();
        AssertThat(Engine_LevelLights.IsBakedAlwaysOnChannel(
            isIndoorLight: false, isSyntheticFlame: false, isFlameFixture: false, initialActive: true)).IsFalse();
        AssertThat(Engine_LevelLights.IsBakedAlwaysOnChannel(
            isIndoorLight: false, isSyntheticFlame: false, isFlameFixture: true, initialActive: false)).IsFalse();
    }

    [TestCase]
    public void VolumetricShafts_AndShadowLimit_RemainDecoupledFromHeroLightScaling()
    {
        // Ultra Low allows 0 dynamic placed shadow maps.
        AssertThat(Engine_LightShadowBudget.ParseShadowLimit(new Dictionary<string, string> { ["placed_shadow_limit"] = "-5" })).IsEqual(0);
        AssertThat(Engine_LightShadowBudget.ParseShadowLimit(new Dictionary<string, string> { ["placed_shadow_limit"] = "0" })).IsEqual(0);
        AssertThat(Engine_LightShadowBudget.ParseShadowLimit(new Dictionary<string, string> { ["placed_shadow_limit"] = "1" })).IsEqual(1);
        AssertThat(Engine_LightShadowBudget.ParseShadowLimit(new Dictionary<string, string> { ["placed_shadow_limit"] = "99" })).IsEqual(16);

        // StaticBaked hidden light (nodeShown = false, nodeLiveEnergy = 0) still emits a 1.0x unscaled volumetric shaft.
        float bakedHiddenShaft = Engine_LightShadowBudget.ComputeShaftLiveEnergy(
            unscaledBaseEnergy: 8.0f,
            scaledBaseEnergy: 8.0f,
            nodeLiveEnergy: 0.0f,
            nodeShown: false,
            distFade: 1.0f,
            volNorm: 0.5f);
        AssertThat(bakedHiddenShaft).IsEqualApprox(4.0f, 1e-4f);

        // StationaryHero dynamic light scaled to 0.65x (scaledBaseEnergy = 5.2, live flicker = 2.6) unscales to 1.0x (4.0 * 0.5 = 2.0).
        float heroDynamicShaft = Engine_LightShadowBudget.ComputeShaftLiveEnergy(
            unscaledBaseEnergy: 8.0f,
            scaledBaseEnergy: 5.2f,
            nodeLiveEnergy: 2.6f,
            nodeShown: true,
            distFade: 1.0f,
            volNorm: 0.5f);
        AssertThat(heroDynamicShaft).IsEqualApprox(2.0f, 1e-4f);
    }

    [TestCase]
    public void GpuBvhBaker_LiveGiBatching_StartsGentleAndAdaptsToTargetBudget()
    {
        AssertThat(Engine_GpuBvhBaker.ComputeInitialGiBatchProbes(10000, paceLive: true)).IsEqual(128);
        AssertThat(Engine_GpuBvhBaker.ComputeInitialGiBatchProbes(10000, paceLive: false)).IsEqual(4096);
        AssertThat(Engine_GpuBvhBaker.ComputeInitialGiBatchProbes(64, paceLive: true)).IsEqual(64);

        int shrunk = Engine_GpuBvhBaker.ComputeNextGiBatchSize(
            currentBatch: 2048, sliceMs: 12.0, targetMs: 3.5, hardCapBatch: 1024);
        AssertThat(shrunk).IsLess(1024);
        AssertThat(shrunk).IsGreaterEqual(128);

        int grown = Engine_GpuBvhBaker.ComputeNextGiBatchSize(
            currentBatch: 128, sliceMs: 1.0, targetMs: 3.5, hardCapBatch: 1024);
        AssertThat(grown).IsGreater(128);
        AssertThat(grown).IsLessEqual(1024);
    }

    [TestCase]
    public void GraphicsPresets_Rev38_DesktopTiersReflectCoupledLightingAndPresets()
    {
        AssertThat(GraphicsPresets.Revision).IsEqual(40);

        IReadOnlyDictionary<string, string> low = GraphicsPresets.Values(GraphicsPresets.Low, SettingMetadata.DesktopForwardPlus)!;
        AssertThat(low[Engine_ShaderSpecialisation.TerrainMaxLayersKey]).IsEqual("2");
        AssertThat(low[Engine_ShaderSpecialisation.TerrainMinWeightKey]).IsEqual("0.06");
        AssertThat(low["placed_light_limit"]).IsEqual("1");
        AssertThat(low["placed_shadow_limit"]).IsEqual("1");
        AssertThat(low[Engine_MdlAutoLod.SkinnedKey]).IsEqual("true");

        IReadOnlyDictionary<string, string> balanced = GraphicsPresets.Values(GraphicsPresets.Balanced, SettingMetadata.DesktopForwardPlus)!;
        AssertThat(balanced[Engine_ShaderSpecialisation.TerrainMaxLayersKey]).IsEqual("3");
        AssertThat(balanced[Engine_ShaderSpecialisation.TerrainMinWeightKey]).IsEqual("0.04");
        AssertThat(balanced["placed_light_limit"]).IsEqual("2");
        AssertThat(balanced["placed_shadow_limit"]).IsEqual("2");
        AssertThat(balanced[Engine_MdlAutoLod.SkinnedKey]).IsEqual("true");

        IReadOnlyDictionary<string, string> high = GraphicsPresets.Values(GraphicsPresets.High, SettingMetadata.DesktopForwardPlus)!;
        AssertThat(high[Engine_ShaderSpecialisation.TerrainMaxLayersKey]).IsEqual("4");
        AssertThat(high[Engine_ShaderSpecialisation.TerrainMinWeightKey]).IsEqual("0.02");
        AssertThat(high["placed_light_limit"]).IsEqual("3");
        AssertThat(high["placed_shadow_limit"]).IsEqual("3");
        AssertThat(high[Engine_MdlAutoLod.SkinnedKey]).IsEqual("false");

        IReadOnlyDictionary<string, string> ultra = GraphicsPresets.Values(GraphicsPresets.Ultra, SettingMetadata.DesktopForwardPlus)!;
        AssertThat(ultra["sun_shadow_map"]).IsEqual("8192");
        AssertThat(ultra["placed_light_limit"]).IsEqual("4");
        AssertThat(ultra["placed_shadow_limit"]).IsEqual("4");
    }
}
