using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GdUnit4;
using Godot;
using Refii.Core;
using Refii.Fx;
using Refii.Launcher.Core;
using Refii.Lighting;
using Refii.Models;
using static GdUnit4.Assertions;

namespace Refii.Tests.Lighting;

/// <summary>
/// Regression tests for Round 8 optimizations and hitch elimination:
/// 3-tier range-based volumetric light shafts &amp; energy conservation,
/// Ultra native CloseDiv=1 + Half-Res Mid + Quarter-Res Far/Mist resolution scaling,
/// inflated flicker-free volumetric Hi-Z probe, angular-velocity/snap rapid-turn Hi-Z bypass,
/// 4-archetype Desktop Full shader collapse &amp; real on-disk warmup entries,
/// DXIL-safe 35–45m terrain normal/AO distance fade, FableFx early pendingAsync guard,
/// and UI particle idle stage pre-creation.
/// </summary>
[TestSuite]
public sealed class Round8VolumetricAndPerfTests
{
	[TestCase]
	public void VolumetricThreeTierWeights_ConserveEnergyAndHandlePresetRanges()
	{
		float[] sampleDistances = [0f, 5f, 9f, 11f, 12f, 20f, 38f, 42f, 45f, 65f, 89f, 95f, 120f];
		foreach (float d in sampleDistances)
		{
			Engine_VolumetricLightShafts.ComputeThreeTierWeights(
				d,
				lightRange: 10f,
				closeRange: 12f,
				midRange: 45f,
				farRange: 90f,
				out float wClose,
				out float wMid,
				out float wFar);

			AssertThat(wClose).IsGreaterEqual(0f);
			AssertThat(wMid).IsGreaterEqual(0f);
			AssertThat(wFar).IsGreaterEqual(0f);

			float sum = wClose + wMid + wFar;
			if (d <= 88f)
			{
				AssertThat(MathF.Abs(sum - 1.0f)).IsLess(1e-4f);
			}
			else if (d >= 100f)
			{
				AssertThat(sum).IsEqual(0f);
			}
			else
			{
				AssertThat(sum).IsGreater(0f);
				AssertThat(sum).IsLessEqual(1.0001f);
			}
		}

		// Close dominates inside 8m, Mid dominates at 25m, Far dominates at 65m.
		Engine_VolumetricLightShafts.ComputeThreeTierWeights(4f, 10f, 12f, 45f, 90f, out float cNear, out float mNear, out float fNear);
		AssertThat(cNear).IsEqual(1f);
		AssertThat(mNear).IsEqual(0f);
		AssertThat(fNear).IsEqual(0f);

		Engine_VolumetricLightShafts.ComputeThreeTierWeights(25f, 10f, 12f, 45f, 90f, out float cMid, out float mMid, out float fMid);
		AssertThat(cMid).IsEqual(0f);
		AssertThat(mMid).IsEqual(1f);
		AssertThat(fMid).IsEqual(0f);

		Engine_VolumetricLightShafts.ComputeThreeTierWeights(65f, 10f, 12f, 45f, 90f, out float cFar, out float mFar, out float fFar);
		AssertThat(cFar).IsEqual(0f);
		AssertThat(mFar).IsEqual(0f);
		AssertThat(fFar).IsEqual(1f);

		// Low preset (close=0, mid=0, far=25) routes straight to Far.
		Engine_VolumetricLightShafts.ComputeThreeTierWeights(10f, 8f, 0f, 0f, 25f, out float lc, out float lm, out float lf);
		AssertThat(lc).IsEqual(0f);
		AssertThat(lm).IsEqual(0f);
		AssertThat(lf).IsEqual(1f);

		// Ultra-Low (0/0/0) outputs zero across all tiers.
		Engine_VolumetricLightShafts.ComputeThreeTierWeights(5f, 10f, 0f, 0f, 0f, out float uc, out float um, out float uf);
		AssertThat(uc + um + uf).IsEqual(0f);
	}

	[TestCase]
	public void VolumetricPresetResolutionAndRanges_CloseFullMidHalfFarQuarterOnAllPresets()
	{
		Vector2I[] resolutions =
		[
			new(1280, 720),
			new(1920, 1080),
			new(2560, 1440),
			new(3840, 2160),
			new(5120, 2880),
		];

		foreach (Vector2I res in resolutions)
		{
			foreach (string tier in new[] { "low", "balanced", "high", "ultra" })
			{
				var q = Engine_PostFxEffect.ResolveShaftQuality(res, tier);
				AssertThat(q.CloseDiv).IsEqual(1);
				AssertThat(q.MidDiv).IsEqual(2);
				AssertThat(q.UseHalfResMid).IsTrue();
			}
		}

		// Preset ranges must strictly match Round 9 3-tier defaults without DualParaboloid regressions.
		var ulow = GraphicsPresets.Values(GraphicsPresets.UltraLow, SettingMetadata.DesktopForwardPlus)!;
		var low = GraphicsPresets.Values(GraphicsPresets.Low, SettingMetadata.DesktopForwardPlus)!;
		var bal = GraphicsPresets.Values(GraphicsPresets.Balanced, SettingMetadata.DesktopForwardPlus)!;
		var high = GraphicsPresets.Values(GraphicsPresets.High, SettingMetadata.DesktopForwardPlus)!;
		var ultra = GraphicsPresets.Values(GraphicsPresets.Ultra, SettingMetadata.DesktopForwardPlus)!;

		AssertThat($"{ulow["volumetric_close_range"]}/{ulow["volumetric_mid_range"]}/{ulow["volumetric_far_range"]}").IsEqual("0/0/0");
		AssertThat($"{low["volumetric_close_range"]}/{low["volumetric_mid_range"]}/{low["volumetric_far_range"]}").IsEqual("0/0/25");
		AssertThat($"{bal["volumetric_close_range"]}/{bal["volumetric_mid_range"]}/{bal["volumetric_far_range"]}").IsEqual("0/20/40");
		AssertThat($"{high["volumetric_close_range"]}/{high["volumetric_mid_range"]}/{high["volumetric_far_range"]}").IsEqual("5/30/60");
		AssertThat($"{ultra["volumetric_close_range"]}/{ultra["volumetric_mid_range"]}/{ultra["volumetric_far_range"]}").IsEqual("10/60/150");

		string budgetSrc = RepoSourceHelper.ReadGodotPartials("src/Engine/Lighting", "Engine_LightShadowBudget");
		AssertThat(budgetSrc.Contains("DualParaboloid", StringComparison.Ordinal)).IsFalse();
	}

	[TestCase]
	public void VolumetricHiZProbe_InflatedProbeAndGenerousNearGuardPreventDoorframeFlicker()
	{
		(float smallHalf, float smallGuard) = Engine_LightShadowBudget.ComputeVolumetricHiZProbe(1.0f);
		(float midHalf, float midGuard) = Engine_LightShadowBudget.ComputeVolumetricHiZProbe(8.0f);
		(float largeHalf, float largeGuard) = Engine_LightShadowBudget.ComputeVolumetricHiZProbe(20.0f);

		AssertThat(smallHalf).IsBetween(2.0f, 7.0f);
		AssertThat(smallGuard).IsBetween(2.5f, 6.0f);
		AssertThat(midHalf).IsEqual(5.6f);
		AssertThat(midGuard).IsEqual(3.2f);
		AssertThat(largeHalf).IsEqual(7.0f);
		AssertThat(largeGuard).IsEqual(6.0f);
	}

	[TestCase]
	public void VisibilityOracle_RapidTurnBypass_IgnoresNormalTurningAndCatchesSnapsAndFastSpins()
	{
		// Normal 30 FPS running/turning (15 deg/frame = 450 deg/s, <35 deg snap, <720 deg/s spin, <40 deg lag)
		// must NOT disarm GPU Hi-Z sleeping every frame.
		AssertThat(Engine_VisibilityOracle.ShouldTriggerRapidTurnBypass(
			distSq: 0.25f,
			turnDeg: 15.0f,
			angularSpeedDegPerSec: 450.0f,
			readbackLagDeg: 14.0f)).IsFalse();

		// True camera cut/snap (> 35 deg), teleport (> 3 m), fast spin (>= 720 deg/s), or extreme lag (>= 40 deg) triggers bypass.
		AssertThat(Engine_VisibilityOracle.ShouldTriggerRapidTurnBypass(10.0f, 0f, 0f, 0f)).IsTrue();
		AssertThat(Engine_VisibilityOracle.ShouldTriggerRapidTurnBypass(0.1f, 36.0f, 360f, 10f)).IsTrue();
		AssertThat(Engine_VisibilityOracle.ShouldTriggerRapidTurnBypass(0.1f, 12.0f, 720f, 12f)).IsTrue();
		AssertThat(Engine_VisibilityOracle.ShouldTriggerRapidTurnBypass(0.1f, 5.0f, 200f, 40f)).IsTrue();
	}

	[TestCase]
	public void FullShaderSpecialisation_CollapsesTo4ArchetypesAndWarmupEntriesExistOnDisk()
	{
		var matte = new Engine_ShaderSpecialisation.FullMaterialFacts(
			Pbr: false, Orm: false, Emission: false, Premultiplied: false,
			NormalMap: false, GrassBend: false, Specular: false, Envmap: false,
			Glass: false, Foliage: false, Grass: false, FoliageNormals: false, Tree: false);
		var ornatePbr = new Engine_ShaderSpecialisation.FullMaterialFacts(
			Pbr: true, Orm: true, Emission: true, Premultiplied: true,
			NormalMap: true, GrassBend: false, Specular: true, Envmap: true,
			Glass: false, Foliage: false, Grass: false, FoliageNormals: false, Tree: false);
		var glass = matte with { Glass = true, Envmap = true, Specular = true };
		var tree = matte with { Foliage = true, FoliageNormals = true, Tree = true };
		var grass = matte with { Foliage = true, Grass = true, GrassBend = true };

		// Standard materials split cleanly into 4 structural archetypes (NormalMap vs NoNormal x Specular vs Matte).
		var matteWithSpec = matte with { Specular = true, Envmap = true, Emission = true, Orm = true };
		string[] stdNoNormMatte = Engine_ShaderSpecialisation.FullDefines(matte, false, false, true);
		string[] stdNoNormSpec = Engine_ShaderSpecialisation.FullDefines(matteWithSpec, false, false, true);
		string[] stdNormSpec = Engine_ShaderSpecialisation.FullDefines(ornatePbr, false, false, true);
		string[] stdNormMatte = Engine_ShaderSpecialisation.FullDefines(matte with { NormalMap = true }, false, false, true);
		AssertThat(stdNoNormMatte.Contains("FABLE_SPEC_NO_NORMAL_MAP")).IsTrue();
		AssertThat(stdNoNormMatte.Contains("FABLE_SPEC_NO_SPECULAR")).IsTrue();
		AssertThat(stdNoNormSpec.Contains("FABLE_SPEC_NO_NORMAL_MAP")).IsTrue();
		AssertThat(stdNoNormSpec.Contains("FABLE_SPEC_NO_SPECULAR")).IsFalse();
		AssertThat(stdNormSpec.Contains("FABLE_SPEC_NO_NORMAL_MAP")).IsFalse();

		// Exactly 7 structural archetypes exist across surface materials.
		var distinctArchetypes = new HashSet<string>
		{
			string.Join(',', stdNoNormMatte),
			string.Join(',', stdNoNormSpec),
			string.Join(',', stdNormMatte),
			string.Join(',', stdNormSpec),
			string.Join(',', Engine_ShaderSpecialisation.FullDefines(glass, false, false, true)),
			string.Join(',', Engine_ShaderSpecialisation.FullDefines(tree, false, false, true)),
			string.Join(',', Engine_ShaderSpecialisation.FullDefines(grass, false, false, true)),
		};
		AssertThat(distinctArchetypes.Count).IsEqual(7);

		// Every Desktop Full warmup shader entry resolves to a real on-disk .gdshader file.
		IReadOnlyList<string> entries = Engine_ShaderWarmup.BuildDesktopFullVariantEntries(
			surfaceWeather: false, cloudShadows: false, modernOnly: true);
		AssertThat(entries.Count).IsGreaterEqual(4);
		foreach (string entry in entries)
		{
			string resPath = entry.Split('|')[0];
			AssertThat(resPath.Contains("standard_material_cutout.gdshader", StringComparison.Ordinal)).IsFalse();
			string relative = resPath["res://".Length..].Replace('/', Path.DirectorySeparatorChar);
			string fullPath = Path.Combine(RepoSourceHelper.RepoRoot, "Godot", relative);
			AssertThat(File.Exists(fullPath)).IsTrue();
		}
	}

	[TestCase]
	public void ShadersAndTerrain_EnforceDecoupledMistEarlyOutAndTerrainDistanceFade()
	{
		string shafts = RepoSourceHelper.ReadGodotFile("src/Engine/Lighting/fable_postfx_volumetric_shafts.glsl");
		string farShafts = RepoSourceHelper.ReadGodotFile("src/Engine/Lighting/fable_postfx_volumetric_far.glsl");
		string upsample = RepoSourceHelper.ReadGodotFile("src/Engine/Lighting/fable_postfx_volumetric_upsample.glsl");
		string terrain = RepoSourceHelper.ReadGodotFile("src/Engine/level/terrain/terrain_splat_body.gdshaderinc");

		AssertThat(shafts.Contains("march_mist_volumes", StringComparison.Ordinal)).IsFalse();
		int earlyOutIdx = shafts.IndexOf("<= 2e-4", StringComparison.Ordinal);
		int shadowCallIdx = shafts.IndexOf("stat_vis = sample_static_shadow(", StringComparison.Ordinal);
		AssertThat(earlyOutIdx).IsGreater(0);
		AssertThat(shadowCallIdx).IsGreater(earlyOutIdx);

		AssertThat(farShafts).Contains("march_mist_volumes");
		AssertThat(farShafts).Contains("mid_light_count");
		AssertThat(farShafts).Contains("mist_noise_tex");

		AssertThat(upsample).Contains("shaft_mid_tex");
		AssertThat(upsample).Contains("mist_trans");

		// Terrain detail normal & AO fade out between 35m and 45m (view_dist_sq < 2025.0) using DXIL-safe textureGrad.
		AssertThat(terrain).Contains("view_dist_sq < 2025.0");
		AssertThat(terrain).Contains("bool sample_detail");
		AssertThat(terrain.Contains("lod_normal_array", StringComparison.Ordinal)).IsTrue();
		int sampleLayerStart = terrain.IndexOf("void sample_layer(", StringComparison.Ordinal);
		int sampleLayerEnd = terrain.IndexOf("void fragment()", sampleLayerStart, StringComparison.Ordinal);
		string sampleLayerBody = terrain[sampleLayerStart..sampleLayerEnd];
		string sampleLayerCode = string.Join('\n',
			sampleLayerBody.Split('\n').Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)));
		AssertThat(System.Text.RegularExpressions.Regex.IsMatch(sampleLayerCode, @"(?<![A-Za-z0-9_])texture\s*\(")).IsFalse();

		// Both sample_layer call sites in terrain_splat_body.gdshaderinc (MAX_LAYERS + fallback) must pass sample_detail.
		int callCount = System.Text.RegularExpressions.Regex.Matches(terrain, @"sample_layer\(").Count;
		int detailArgCount = System.Text.RegularExpressions.Regex.Matches(terrain, @"sample_detail,\s*detail_fade").Count;
		AssertThat(callCount).IsEqual(3); // 1 declaration + 2 calls
		AssertThat(detailArgCount).IsEqual(2);

		string lighting = RepoSourceHelper.ReadGodotFile("src/Engine/material/fable_lighting.gdshaderinc");
		AssertThat(lighting).Contains("fable_baked_light_grid_dims.w <= 0.5");
	}

	[TestCase]
	public void RuntimeHitchFixes_FableFxChecksPendingAsyncFirstAndUiParticlesPreWarmsStage()
	{
		AssertThat(FableFxKeyUtility.ExtractTextureFromMaterialKey("tx_flame_01|add|soft0.5")).IsEqual("tx_flame_01");
		AssertThat(FableFxKeyUtility.ExtractTextureFromMaterialKey("tx_plain")).IsEqual("tx_plain");

		string fableFxSrc = RepoSourceHelper.ReadGodotFile("src/Engine/fx/FableFx.cs");
		int lookupIdx = fableFxSrc.IndexOf("LookupMaterial(string key)", StringComparison.Ordinal);
		string lookupBody = fableFxSrc[lookupIdx..fableFxSrc.IndexOf("PendingAsyncTextures", lookupIdx, StringComparison.Ordinal)];
		int pendingIdx = lookupBody.IndexOf("LoadTexture(FableFxKeyUtility.ExtractTextureFromMaterialKey(key), out bool pendingAsync)", StringComparison.Ordinal);
		int allocIdx = lookupBody.IndexOf("new ShaderMaterial", StringComparison.Ordinal);
		AssertThat(pendingIdx).IsGreater(0);
		AssertThat(allocIdx).IsGreater(pendingIdx);

		string uiParticlesSrc = RepoSourceHelper.ReadGodotFile("src/Engine/ui/Engine_UiParticles.cs");
		AssertThat(uiParticlesSrc).Contains("Size = new Vector2I(2, 2)");
		int trackIdx = uiParticlesSrc.IndexOf("public void Track(", StringComparison.Ordinal);
		int collectIdx = uiParticlesSrc.IndexOf("private void Collect(", trackIdx, StringComparison.Ordinal);
		AssertThat(uiParticlesSrc[trackIdx..collectIdx]).Contains("EnsureStage()");
	}
}
