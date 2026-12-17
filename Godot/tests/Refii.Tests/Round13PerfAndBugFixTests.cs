using System;
using System.Collections.Generic;
using System.Linq;
using GdUnit4;
using Godot;
using Refii.Core;
using Refii.Launcher.Core;
using Refii.Level;
using Refii.Lighting;
using Refii.Models;
using Refii.Physics;
using static GdUnit4.Assertions;

namespace Refii.Tests;

[TestSuite]
public sealed class Round13PerfAndBugFixTests
{
	private static void AddQuad(
		List<Engine_LevelShadowMaps.BvhTriangle> tris,
		Vector3 p0,
		Vector3 p1,
		Vector3 p2,
		Vector3 p3,
		uint flags)
	{
		tris.Add(new Engine_LevelShadowMaps.BvhTriangle(p0, p1, p2, flags));
		tris.Add(new Engine_LevelShadowMaps.BvhTriangle(p0, p2, p3, flags));
	}

	[TestCase]
	public void VolumetricToggle_ConfigKeysReloadLightingAndRefreshFogState()
	{
		AssertThat(Engine_LevelLights.ShouldReloadConfig("volumetric_fog", out bool reloadBakes)).IsTrue();
		AssertThat(reloadBakes).IsFalse();
		AssertThat(Engine_LevelLights.ShouldReloadConfig("outdoor_volumetric_shaft_scale", out _)).IsTrue();
		AssertThat(Engine_LevelLights.ShouldReloadConfig("interior_volumetric_shaft_scale", out _)).IsTrue();
		AssertThat(Engine_LevelLights.ShouldReloadConfig("outdoor_fog_scale", out _)).IsTrue();
		AssertThat(Engine_LevelLights.ShouldReloadConfig("interior_fog_scale", out _)).IsTrue();

		AssertThat(Engine_SkyEnvironmentNode.IsFogConfigKey("volumetric_fog")).IsTrue();
		AssertThat(Engine_SkyEnvironmentNode.IsFogConfigKey("outdoor_fog_scale")).IsTrue();
		AssertThat(Engine_SkyEnvironmentNode.IsFogConfigKey("interior_fog_scale")).IsTrue();
		AssertThat(Engine_SkyEnvironmentNode.IsFogConfigKey("volumetric_fog_quality")).IsTrue();
		AssertThat(Engine_SkyEnvironmentNode.IsFogConfigKey("sun_shadow_map")).IsFalse();
	}

	[TestCase]
	public void VolumetricPresets_CloseIsHalfResCrispAndBalancedUses0_15_30_AndAf4()
	{
		AssertThat(GraphicsPresets.Revision).IsEqual(42);

		foreach (string quality in new[] { "low", "balanced", "high", "ultra" })
		{
			Engine_PostFxEffect.VolumetricShaftQuality q =
				Engine_PostFxEffect.ResolveShaftQuality(new Vector2I(1920, 1080), quality);
			AssertThat(q.CloseDiv).IsEqual(2);
			AssertThat(q.MidDiv).IsEqual(2);
			AssertThat(q.CloseRaySteps).IsGreater(q.MidRaySteps);
		}

		Engine_PostFxEffect.VolumetricShaftQuality highQ =
			Engine_PostFxEffect.ResolveShaftQuality(new Vector2I(1920, 1080), "high");
		Engine_PostFxEffect.VolumetricShaftQuality balQ =
			Engine_PostFxEffect.ResolveShaftQuality(new Vector2I(1920, 1080), "balanced");
		AssertThat(highQ.ShadowSoftness).IsLess(balQ.ShadowSoftness);

		IReadOnlyDictionary<string, string> balanced =
			GraphicsPresets.Values(GraphicsPresets.Balanced, SettingMetadata.DesktopForwardPlus)!;
		AssertThat(balanced["volumetric_close_range"]).IsEqual("0");
		AssertThat(balanced["volumetric_mid_range"]).IsEqual("15");
		AssertThat(balanced["volumetric_far_range"]).IsEqual("30");
		AssertThat(balanced["anisotropic_filtering"]).IsEqual("4");
		AssertThat(balanced["sun_shadow_splits"]).IsEqual("4");
	}

	[TestCase]
	public void SpatialLightGrid_AcceptsStreetlampHittingTerrainInsideGroundCell_WhileRejectingWallOcclusion()
	{
		AssertThat(Engine_LevelStaticLighting.IsHitInsideCell(
			new Vector3(0.5f, 46.6f, 0.5f),
			new Vector3(0f, 42.0f, 0f),
			new Vector3(5.5f, 47.5f, 5.5f))).IsTrue();
		AssertThat(Engine_LevelStaticLighting.IsHitInsideCell(
			new Vector3(-3.0f, 49.0f, 0.5f),
			new Vector3(0f, 42.0f, 0f),
			new Vector3(5.5f, 47.5f, 5.5f))).IsFalse();

		// Streetlamp at (0, 49.9, 0) illuminating a cobblestone road at y = 46.6 (top of ground cell),
		// plus a solid wall blocking a cell past x = 8.
		var tris = new List<Engine_LevelShadowMaps.BvhTriangle>();
		uint roadFlags = Engine_LevelShadowMaps.BvhTriangle.DefaultFlags |
			Engine_LevelShadowMaps.BvhTriangle.FlagShadowCaster |
			Engine_LevelShadowMaps.BvhTriangle.FlagTerrain;
		AddQuad(
			tris,
			new Vector3(-20f, 46.6f, -20f),
			new Vector3(-20f, 46.6f, 20f),
			new Vector3(20f, 46.6f, 20f),
			new Vector3(20f, 46.6f, -20f),
			roadFlags);
		AddQuad(
			tris,
			new Vector3(7f, 44f, -15f),
			new Vector3(7f, 44f, 15f),
			new Vector3(7f, 56f, 15f),
			new Vector3(7f, 56f, -15f),
			Engine_LevelShadowMaps.BvhTriangle.DefaultFlags | Engine_LevelShadowMaps.BvhTriangle.FlagShadowCaster);

		var bvh = new Engine_LevelShadowMaps.BvhTree(tris);
		var lights = new[]
		{
			new BakeGiLightSpec(
				Key: 101ul,
				WorldOrigin: new Vector3(0f, 49.9f, 0f),
				MaxRange: 14f,
				LinearColor: new Vector3(1.0f, 0.7f, 0.4f),
				EffectiveEnergy: 6f,
				IsSpot: false,
				SpotForward: Vector3.Forward,
				SpotCosLimit: -1f,
				IsIndoor: false,
				Role: Engine_LevelLights.LightBakeRole.StaticBaked),
		};

		SpatialLightGrid grid = Engine_LevelStaticLighting.BuildSpatialLightGrid(bvh, lights, BakeQualityTier.Medium);
		float cellSize = grid.GridSize.X / grid.CellsX;

		int cxRoad = Math.Clamp((int)MathF.Floor((0f - grid.GridMin.X) / cellSize), 0, grid.CellsX - 1);
		int cyRoad = Math.Clamp((int)MathF.Floor((46.5f - grid.GridMin.Y) / cellSize), 0, grid.CellsY - 1);
		int czRoad = Math.Clamp((int)MathF.Floor((0f - grid.GridMin.Z) / cellSize), 0, grid.CellsZ - 1);
		int roadCellBase = ((czRoad * grid.CellsY + cyRoad) * grid.CellsX + cxRoad) * Engine_LevelStaticLighting.MaxBakedLightsPerCell;
		AssertThat(grid.CellLightIndices[roadCellBase]).IsEqual((ushort)1);

		// Cell completely behind x = 7 wall must stay unlit.
		int cxBehind = Math.Clamp((int)MathF.Floor((11.5f - grid.GridMin.X) / cellSize), 0, grid.CellsX - 1);
		int behindCellBase = ((czRoad * grid.CellsY + cyRoad) * grid.CellsX + cxBehind) * Engine_LevelStaticLighting.MaxBakedLightsPerCell;
		AssertThat(grid.CellLightIndices[behindCellBase]).IsEqual((ushort)0);
	}

	[TestCase]
	public void ArrivalFit_SlewsSharedDelayTransitionsSmoothly_WithoutOneFrameJump()
	{
		Engine_ArrivalFit fit = Engine_ArrivalFit.Rent(
			Vector3.Zero, Quaternion.Identity, 0f,
			Vector3.Zero, Quaternion.Identity, 0f,
			stillWhenUnchanged: true, lastUsec: 1_000_000UL);
		try
		{
			fit.Observe(new Vector3(0.5f, 0f, 0f), Quaternion.Identity, 0f, still: false);
			fit.Advance(1_016_667UL, out _, out _, out _, sharedDelayUsec: 85_000.0);
			double delayBeforeSwitch = fit.CurrentDelayUsec;

			// Suddenly introduce a +30 ms camera delay target on a single 16.67 ms frame: must slew, not jump.
			fit.Advance(1_033_334UL, out _, out _, out _, sharedDelayUsec: 115_000.0);
			double deltaOneFrame = Math.Abs(fit.CurrentDelayUsec - delayBeforeSwitch);
			AssertThat(deltaOneFrame).IsLess(5_000.0);
			AssertThat(deltaOneFrame).IsGreater(500.0);
		}
		finally
		{
			Engine_ArrivalFit.Return(fit);
		}
	}

	[TestCase]
	public void ClothSolver_SanitizeAndCheckRunaway_ResetsNonFiniteAndStretchedVerticesToSkinned()
	{
		var asset = new ClothAsset
		{
			BindPos =
			[
				new PhysVec4(0f, 0f, 0f, 1f),
				new PhysVec4(0f, -0.5f, 0f, 1f),
			],
		};
		ClothInstance inst = ClothInstance.Create();
		inst.Bind(asset);

		// Moderate cloth motion stays untouched.
		inst.PosCur[1] = new PhysVec4(0.3f, -0.45f, 0.2f, 1f);
		AssertThat(Engine_ClothSolver.SanitizeAndCheckRunaway(inst)).IsFalse();
		AssertThat(inst.PosCur[1].X).IsEqualApprox(0.3f, 1e-5f);

		// Extreme stretch (e.g. torn bone matrix) triggers reset back to skinned pose.
		inst.PosCur[1] = new PhysVec4(15f, -0.5f, 12f, 1f);
		AssertThat(Engine_ClothSolver.SanitizeAndCheckRunaway(inst)).IsTrue();
		AssertThat(inst.PosCur[1].X).IsEqualApprox(0f, 1e-5f);
		AssertThat(inst.PosCur[1].Y).IsEqualApprox(-0.5f, 1e-5f);

		// Non-finite vertex triggers reset back to skinned pose.
		inst.PosCur[1] = new PhysVec4(float.NaN, -0.5f, 0f, 1f);
		AssertThat(Engine_ClothSolver.SanitizeAndCheckRunaway(inst)).IsTrue();
		AssertThat(float.IsFinite(inst.PosCur[1].X)).IsTrue();
	}

	[TestCase]
	public void ShaderSpecialisation_ModernFullDefinesEmitVertexTerrainAoAnalyticNormalsAndNearGroundAo()
	{
		string[] terrainModern = Engine_ShaderSpecialisation.TerrainFullDefines(
			surfaceWeather: false,
			cloudShadows: false,
			noCliff: false,
			modernOnly: true);
		AssertThat(terrainModern.Contains("FABLE_SPEC_VERTEX_TERRAIN_AO")).IsTrue();
		AssertThat(terrainModern.Contains("FABLE_LITE_TERRAIN_NM_ANALYTIC")).IsTrue();

		var stdFacts = new Engine_ShaderSpecialisation.FullMaterialFacts(
			Pbr: false,
			Orm: true,
			Emission: false,
			Premultiplied: false,
			NormalMap: true,
			GrassBend: false,
			Specular: true,
			Envmap: false,
			Glass: false,
			Foliage: false,
			Grass: false,
			FoliageNormals: false,
			Tree: false);
		string[] stdModern = Engine_ShaderSpecialisation.FullDefines(
			stdFacts, surfaceWeather: false, cloudShadows: false, modernOnly: true);
		AssertThat(stdModern.Contains("FABLE_SPEC_NEAR_GROUND_AO")).IsTrue();
		AssertThat(stdModern.Contains("FABLE_LITE_GROUND_AO_GATHER")).IsTrue();

		string[] treeModern = Engine_ShaderSpecialisation.FullDefines(
			stdFacts with { Foliage = true, Tree = true }, surfaceWeather: false, cloudShadows: false, modernOnly: true);
		AssertThat(treeModern.Contains("FABLE_SPEC_NEAR_GROUND_AO")).IsFalse();
	}
}
