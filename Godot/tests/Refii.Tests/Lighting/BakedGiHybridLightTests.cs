using System;
using System.Collections.Generic;
using GdUnit4;
using Godot;
using Refii.Lighting;
using static GdUnit4.Assertions;

namespace Refii.Tests.Lighting;

/// <summary>
/// Pure headless tests for Workstream A &amp; B lighting optimizations: prominent-flicker gating,
/// baked-GI direct share / dynamic hero scaling for <see cref="Engine_LevelLights.LightBakeRole.StationaryHero"/>,
/// volumetric fog froxel grid resolution, SSAO quality tier mapping, and volumetric shaft limits.
/// </summary>
[TestSuite]
public sealed class BakedGiHybridLightTests
{
	[TestCase]
	public void IsProminentFlicker_FiltersSubtleAmbientFlickers()
	{
		// Subtle ambient flicker (no shadow/spot) folds 100% into StaticBaked
		AssertThat(Engine_LevelLights.IsProminentFlicker(brightnessRange: 0.04f, radiusRange: 0.05f, rate: 2.0f)).IsFalse();
		// Zero flicker rate never qualifies even with larger range values
		AssertThat(Engine_LevelLights.IsProminentFlicker(brightnessRange: 0.50f, radiusRange: 1.0f, rate: 0.0f)).IsFalse();
		// Prominent torch/fire flickers keep StationaryHero
		AssertThat(Engine_LevelLights.IsProminentFlicker(brightnessRange: 0.12f, radiusRange: 0.0f, rate: 4.0f)).IsTrue();
		AssertThat(Engine_LevelLights.IsProminentFlicker(brightnessRange: 0.02f, radiusRange: 0.25f, rate: 3.0f)).IsTrue();
	}

	[TestCase]
	public void ComputeBakedGiDynamicEnergyScale_ScalesOnlyHeroLightsWhenActive()
	{
		AssertThat(Engine_LevelLights.ComputeBakedGiDynamicEnergyScale(isStationaryHero: true, bakedGiActive: true))
			.IsEqual(Engine_LevelLights.StationaryDynamicHeroScale);
		AssertThat(Engine_LevelLights.ComputeBakedGiDynamicEnergyScale(isStationaryHero: true, bakedGiActive: false))
			.IsEqual(1.0f);
		AssertThat(Engine_LevelLights.ComputeBakedGiDynamicEnergyScale(isStationaryHero: false, bakedGiActive: true))
			.IsEqual(1.0f);
		AssertThat(Engine_LevelLights.ComputeBakedGiDynamicEnergyScale(isStationaryHero: false, bakedGiActive: false))
			.IsEqual(1.0f);
	}

	[TestCase]
	public void ResolveVolumetricFogGrid_MapsEachQualityTier()
	{
		AssertThat(Engine_LevelLighting.ResolveVolumetricFogGrid("low")).IsEqual((48, 48));
		AssertThat(Engine_LevelLighting.ResolveVolumetricFogGrid("balanced")).IsEqual((48, 48));
		AssertThat(Engine_LevelLighting.ResolveVolumetricFogGrid("high")).IsEqual((64, 48));
		AssertThat(Engine_LevelLighting.ResolveVolumetricFogGrid("ultra")).IsEqual((64, 64));
		AssertThat(Engine_LevelLighting.ResolveVolumetricFogGrid(null)).IsEqual((48, 48));
	}

	[TestCase]
	public void ResolveSsaoQualityTier_MapsStringTiersWithoutRegressingIntOverload()
	{
		var size1080 = new Vector2I(1920, 1080);
		var half1080 = new Vector2I(960, 540);

		AssertThat(Engine_ScreenSpaceAoEffect.ResolveQualityTier(size1080, "low")).IsEqual((half1080, size1080, 2, 3));
		AssertThat(Engine_ScreenSpaceAoEffect.ResolveQualityTier(size1080, "balanced")).IsEqual((half1080, size1080, 2, 3));
		AssertThat(Engine_ScreenSpaceAoEffect.ResolveQualityTier(size1080, "high")).IsEqual((half1080, size1080, 3, 3));
		AssertThat(Engine_ScreenSpaceAoEffect.ResolveQualityTier(size1080, "ultra")).IsEqual((size1080, size1080, 3, 4));
	}

	[TestCase]
	public void EffectiveMaxActiveShaftLights_HonorsConfiguredLimitAndFallback()
	{
		AssertThat(Engine_VolumetricLightShafts.EffectiveMaxActiveShaftLights(2048, configuredLimit: 0)).IsEqual(0);
		AssertThat(Engine_VolumetricLightShafts.EffectiveMaxActiveShaftLights(2048, configuredLimit: 4)).IsEqual(4);
		AssertThat(Engine_VolumetricLightShafts.EffectiveMaxActiveShaftLights(4096, configuredLimit: 6)).IsEqual(6);
		AssertThat(Engine_VolumetricLightShafts.EffectiveMaxActiveShaftLights(8192, configuredLimit: 8)).IsEqual(8);
		AssertThat(Engine_VolumetricLightShafts.EffectiveMaxActiveShaftLights(8192, configuredLimit: 999))
			.IsEqual(Engine_VolumetricLightShafts.MaxShaftLights);
		AssertThat(Engine_VolumetricLightShafts.EffectiveMaxActiveShaftLights(2048)).IsEqual(8);
	}

	[TestCase]
	public void StationaryHeroBakeDirectShare_RetainsApprox65PercentDirectInCpuBake()
	{
		uint flags = Engine_LevelShadowMaps.BvhTriangle.FlagShadowCaster | Engine_LevelShadowMaps.BvhTriangle.FlagAoOccluder;
		var floor = new List<Engine_LevelShadowMaps.BvhTriangle>
		{
			new(new Vector3(-4, 0, -4), new Vector3(-4, 0, 4), new Vector3(4, 0, 4), flags, 0x808080u),
			new(new Vector3(-4, 0, -4), new Vector3(4, 0, 4), new Vector3(4, 0, -4), flags, 0x808080u),
		};
		var bvh = new Engine_LevelShadowMaps.BvhTree(floor);
		var probe = new[] { new Vector3(0.0f, 1.0f, 0.0f) };

		var staticLight = new BakeGiLightSpec(
			Key: 11UL, WorldOrigin: new Vector3(0.0f, 3.0f, 0.0f), MaxRange: 14.0f,
			LinearColor: new Vector3(1.0f, 1.0f, 1.0f), EffectiveEnergy: 4.0f,
			IsSpot: false, SpotForward: Vector3.Down, SpotCosLimit: -1.0f, IsIndoor: true,
			Role: Engine_LevelLights.LightBakeRole.StaticBaked);
		var heroLight = staticLight with { Role = Engine_LevelLights.LightBakeRole.StationaryHero };

		float[] staticOut = new float[16];
		float[] heroOut = new float[16];
		Engine_LevelStaticLighting.BakeProbesCpu(bvh, new[] { staticLight }, probe, 8, 1, hasSky: false, null, staticOut);
		Engine_LevelStaticLighting.BakeProbesCpu(bvh, new[] { heroLight }, probe, 8, 1, hasSky: false, null, heroOut);

		AssertThat(heroOut[0]).IsGreater(staticOut[0] * 0.60f);
		AssertThat(heroOut[0]).IsLess(staticOut[0] * 0.90f);
	}
}
