using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using GdUnit4;
using Godot;
using Refii.Models;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// Pure-managed unit tests for <see cref="Engine_FurQuality"/>, <see cref="Engine_ModernFurTexture"/>,
/// and DXIL/HDR invariants on <c>fur_shell.gdshader</c> / <c>fur_shell.gdshaderinc</c>.
/// </summary>
[TestSuite]
public sealed class FurQualityAndModernShaderTests
{
	private static string FindGodotRoot()
	{
		string? dir = AppContext.BaseDirectory;
		while (!string.IsNullOrEmpty(dir))
		{
			if (Directory.Exists(Path.Combine(dir, "src", "Engine", "material")))
			{
				return dir;
			}

			string candidate = Path.Combine(dir, "Godot");
			if (Directory.Exists(Path.Combine(candidate, "src", "Engine", "material")))
			{
				return candidate;
			}

			dir = Path.GetDirectoryName(dir);
		}

		throw new DirectoryNotFoundException("Could not locate Godot/src/Engine/material from test base directory.");
	}

	private static string StripShaderComments(string source)
	{
		string withoutBlock = Regex.Replace(source, @"/\*[\s\S]*?\*/", string.Empty);
		return Regex.Replace(withoutBlock, @"//.*", string.Empty);
	}

	[TestCase]
	public void FurQuality_ParsesAndResolvesFallbacksCorrectly()
	{
		AssertThat(Engine_FurQuality.Parse(null)).IsEqual(FurQualityTier.Balanced);
		AssertThat(Engine_FurQuality.Parse("")).IsEqual(FurQualityTier.Balanced);
		AssertThat(Engine_FurQuality.Parse("low")).IsEqual(FurQualityTier.Low);
		AssertThat(Engine_FurQuality.Parse("0")).IsEqual(FurQualityTier.Low);
		AssertThat(Engine_FurQuality.Parse("medium")).IsEqual(FurQualityTier.Balanced);
		AssertThat(Engine_FurQuality.Parse("balanced")).IsEqual(FurQualityTier.Balanced);
		AssertThat(Engine_FurQuality.Parse("HIGH")).IsEqual(FurQualityTier.High);
		AssertThat(Engine_FurQuality.Parse("ultra")).IsEqual(FurQualityTier.Ultra);
		AssertThat(Engine_FurQuality.Parse("3")).IsEqual(FurQualityTier.Ultra);
		AssertThat(Engine_FurQuality.Parse("bogus", FurQualityTier.High)).IsEqual(FurQualityTier.High);

		AssertThat(Engine_FurQuality.ToConfigString(FurQualityTier.Low)).IsEqual("low");
		AssertThat(Engine_FurQuality.ToConfigString(FurQualityTier.Balanced)).IsEqual("balanced");
		AssertThat(Engine_FurQuality.ToConfigString(FurQualityTier.High)).IsEqual("high");
		AssertThat(Engine_FurQuality.ToConfigString(FurQualityTier.Ultra)).IsEqual("ultra");

		AssertThat(Engine_FurQuality.ResolveFromValues(null, isMobileRenderer: false)).IsEqual(FurQualityTier.Balanced);
		AssertThat(Engine_FurQuality.ResolveFromValues(null, isMobileRenderer: true)).IsEqual(FurQualityTier.Low);
		AssertThat(Engine_FurQuality.ResolveFromValues(
			new Dictionary<string, string> { [Engine_FurQuality.CVarName] = "ultra" },
			isMobileRenderer: true)).IsEqual(FurQualityTier.Ultra);
	}

	[TestCase]
	public void FurQuality_ShellCountsScaleMonotonicallyAndThinAtDistance()
	{
		const float authoredLen = 0.025f;
		const float halfTan = 0.57735f; // ~60 deg FOV

		int lowMid = Engine_FurQuality.ShellCountFor(FurQualityTier.Low, authoredLen, 2.0f, halfTan);
		int balMid = Engine_FurQuality.ShellCountFor(FurQualityTier.Balanced, authoredLen, 2.0f, halfTan);
		int highMid = Engine_FurQuality.ShellCountFor(FurQualityTier.High, authoredLen, 2.0f, halfTan);
		int ultraMid = Engine_FurQuality.ShellCountFor(FurQualityTier.Ultra, authoredLen, 2.0f, halfTan);

		AssertThat(lowMid).IsLessEqual(balMid);
		AssertThat(balMid).IsLessEqual(highMid);
		AssertThat(highMid).IsLessEqual(ultraMid);

		int ultraClose = Engine_FurQuality.ShellCountFor(FurQualityTier.Ultra, authoredLen, 1.0f, halfTan);
		AssertThat(ultraClose).IsGreaterEqual(24);
		AssertThat(ultraClose).IsLessEqual(Engine_FurQuality.MaxUltraShells);

		// Distant creatures (> 25 m) thin cleanly below the old 16-shell minimum.
		int balFar = Engine_FurQuality.ShellCountFor(FurQualityTier.Balanced, authoredLen, 30.0f, halfTan);
		AssertThat(balFar).IsLess(10);
		AssertThat(balFar).IsGreaterEqual(4);

		// Coat reach uses 1.35x stylized plushness and stays strictly bounded even at 100 m (zero 4x marshmallow bloat).
		float nearReach = Engine_FurQuality.ComputeCoatReach(authoredLen, 1.0f);
		float farReach = Engine_FurQuality.ComputeCoatReach(authoredLen, 100.0f);
		AssertThat(nearReach).IsGreaterEqual(authoredLen * Engine_FurQuality.PlushScale);
		AssertThat(farReach).IsLess(authoredLen * Engine_FurQuality.PlushScale * 1.10f);
	}

	[TestCase]
	public void FurQuality_StepInertiaClampsAndResetsOnTeleports()
	{
		Vector3 vel = Vector3.Zero;
		Vector3 offset = Vector3.Zero;
		const float reach = 0.035f;

		Vector3 disp = Engine_FurQuality.StepInertia(
			new Vector3(0f, 0f, 0f),
			new Vector3(0.08f, 0f, 0f),
			0.016f,
			reach,
			ref vel,
			ref offset);

		// Moving +X lags fur tips toward -X, tightly bounded to coat reach.
		AssertThat(disp.X).IsLess(0f);
		AssertThat(disp.Length()).IsLessEqual(MathF.Min(reach * 0.65f, 0.045f) + 1e-5f);

		// Teleport (> 3 m in one frame) zeroes spring cleanly.
		Vector3 afterTeleport = Engine_FurQuality.StepInertia(
			new Vector3(0f, 0f, 0f),
			new Vector3(12f, 0f, 0f),
			0.016f,
			reach,
			ref vel,
			ref offset);
		AssertThat(afterTeleport).IsEqual(Vector3.Zero);
		AssertThat(vel).IsEqual(Vector3.Zero);
		AssertThat(offset).IsEqual(Vector3.Zero);
	}

	[TestCase]
	public void ModernFurTexture_HasSeamlessPyramidUndercoatFloorAndPreservedMipCoverage()
	{
		byte[][] mips = Engine_ModernFurTexture.GenerateMipPyramid(Engine_ModernFurTexture.BaseSize);
		AssertThat(mips.Length).IsEqual(9); // 256, 128, 64, 32, 16, 8, 4, 2, 1

		int expectedDim = Engine_ModernFurTexture.BaseSize;
		for (int level = 0; level < mips.Length; level++)
		{
			AssertThat(mips[level].Length).IsEqual(expectedDim * expectedDim * 4);
			expectedDim >>= 1;
		}

		byte[] level0 = mips[0];
		byte minR = 255;
		byte maxR = 0;
		for (int i = 0; i < level0.Length; i += 4)
		{
			byte r = level0[i];
			if (r < minR) minR = r;
			if (r > maxR) maxR = r;
		}

		// Undercoat bed >= UndercoatFloorByte prevents shiny base-mesh skin bleed-through on shell 1.
		AssertThat((int)minR).IsGreaterEqual((int)Engine_ModernFurTexture.UndercoatFloorByte);
		AssertThat((int)maxR).IsGreaterEqual(220);

		// Custom coverage-preserving mip 4 (16x16) preserves guard-hair tip peaks (> 0.72 * 255 = 183) rather than collapsing to 0.5.
		byte[] mip4 = mips[4];
		byte mip4MaxR = 0;
		for (int i = 0; i < mip4.Length; i += 4)
		{
			if (mip4[i] > mip4MaxR) mip4MaxR = mip4[i];
		}
		AssertThat((int)mip4MaxR).IsGreaterEqual(183);
	}

	[TestCase]
	public void ModernFurShader_EnforcesDxilAndUnboundedHdrInvariants()
	{
		string matDir = Path.Combine(FindGodotRoot(), "src", "Engine", "material");
		string shellRaw = File.ReadAllText(Path.Combine(matDir, "fur_shell.gdshader"));
		string incRaw = File.ReadAllText(Path.Combine(matDir, "fur_shell.gdshaderinc"));
		string incClean = StripShaderComments(incRaw);

		// Must NOT carry the old camera-locked silver-violet plastic specular constants or far-fill ballooning.
		AssertThat(incClean.Contains("FUR_PRIMARY", StringComparison.Ordinal)).IsFalse();
		AssertThat(incClean.Contains("FUR_SECONDARY", StringComparison.Ordinal)).IsFalse();
		AssertThat(incClean.Contains("v_fill", StringComparison.Ordinal)).IsFalse();

		// Must declare new groom/quality uniforms and slot-aligned instance uniforms.
		AssertThat(incClean.Contains("uniform sampler2D fur_coat_tex : hint_default_white", StringComparison.Ordinal)).IsTrue();
		AssertThat(incClean.Contains("uniform int fur_quality_tier", StringComparison.Ordinal)).IsTrue();
		AssertThat(incClean.Contains("uniform float fur_falloff", StringComparison.Ordinal)).IsTrue();
		AssertThat(incClean.Contains("instance uniform vec4 entity_tint = vec4(1.0);", StringComparison.Ordinal)).IsTrue();
		AssertThat(incClean.Contains("instance uniform vec3 fur_displacement : instance_index(10)", StringComparison.Ordinal)).IsTrue();

		int tintIdx = incClean.IndexOf("instance uniform vec4 entity_tint", StringComparison.Ordinal);
		int shellsIdx = incClean.IndexOf("instance uniform float fur_shells", StringComparison.Ordinal);
		AssertThat(tintIdx).IsGreater(-1);
		AssertThat(shellsIdx).IsGreater(tintIdx);

		// Derivatives must precede any `if (` inside fragment(), zero implicit `texture(` calls, zero `return` in light().
		int fragStart = incClean.IndexOf("void fragment()", StringComparison.Ordinal);
		int lightStart = incClean.IndexOf("void light()", StringComparison.Ordinal);
		AssertThat(fragStart).IsGreater(-1);
		AssertThat(lightStart).IsGreater(fragStart);

		string fragBody = incClean[fragStart..lightStart];
		string lightBody = incClean[lightStart..];
		int firstIf = fragBody.IndexOf("if (", StringComparison.Ordinal);
		AssertThat(firstIf).IsGreater(-1);
		AssertThat(fragBody.IndexOf("dFdx(", StringComparison.Ordinal)).IsLess(firstIf);
		AssertThat(fragBody.IndexOf("dFdy(", StringComparison.Ordinal)).IsLess(firstIf);
		AssertThat(Regex.IsMatch(fragBody, @"\btexture\s*\(")).IsFalse();
		AssertThat(Regex.IsMatch(lightBody, @"\breturn\b")).IsFalse();

		// Signed reach extrusion + smooth continuous emergence (zero clamped max(reach, 0.0) or binary active flag).
		AssertThat(incClean.Contains("VERTEX + reach * NORMAL", StringComparison.Ordinal)).IsTrue();
		AssertThat(incClean.Contains("max(reach, 0.0)", StringComparison.Ordinal)).IsFalse();
		AssertThat(incClean.Contains("v_fur_geom.w > 0.5", StringComparison.Ordinal)).IsFalse();
		AssertThat(incClean.Contains("emerge_feather", StringComparison.Ordinal)).IsTrue();
		AssertThat(incClean.Contains("occ_strength", StringComparison.Ordinal)).IsTrue();

		// Unbounded scene-referred HDR output (zero saturate / [0, 1] upper clamping on albedo/emission/lighting).
		AssertThat(incClean.Contains("ALBEDO = max(albedo, vec3(0.0));", StringComparison.Ordinal)).IsTrue();
		AssertThat(incClean.Contains("EMISSION = max(", StringComparison.Ordinal)).IsTrue();
		AssertThat(Regex.IsMatch(lightBody, @"clamp\s*\(\s*(DIFFUSE_LIGHT|SPECULAR_LIGHT|colour)")).IsFalse();
		AssertThat(shellRaw.Contains("Marschner", StringComparison.Ordinal)).IsTrue();
	}

	[TestCase]
	public void ModernFurSynthesizer_MatchesDlcDogBreedsSelectsBodySurfaceAndGuardsBareBones()
	{
		AssertThat(Engine_ModernFurSynthesizer.TryMatchProfile(
			new[] { "Art/Creatures/Pet/dotXSI/DLC_Husky_Dog/DLC_Husky_Dog.mdl", "Art/Creatures/Pet/dotXSI/Dog_collar_base/Dog_collar_base.mdl" },
			out DogBreedFurProfile husky,
			out int huskyPart)).IsTrue();
		AssertThat(husky.Key).IsEqual("husky");
		AssertThat(huskyPart).IsEqual(0);

		AssertThat(Engine_ModernFurSynthesizer.TryMatchProfile(
			new[] { "Art/Creatures/Pet/dotXSI/DLC_BloodHound/DLC_BloodHound.mdl" },
			out DogBreedFurProfile bloodhound,
			out int bhPart)).IsTrue();
		AssertThat(bloodhound.Key).IsEqual("bloodhound");
		AssertThat(bhPart).IsEqual(0);

		AssertThat(Engine_ModernFurSynthesizer.TryMatchProfile(
			new[] { "Art/Creatures/Pet/dotXSI/DLC_Dalmation/DLC_Dalmation.mdl" },
			out DogBreedFurProfile dalmatian,
			out int dalPart)).IsTrue();
		AssertThat(dalmatian.Key).IsEqual("dalmatian");
		AssertThat(dalPart).IsEqual(0);

		AssertThat(husky.Length).IsEqual(0.017f);
		AssertThat(husky.Length).IsLess(0.020f);
		AssertThat(husky.Length).IsGreater(bloodhound.Length);
		AssertThat(bloodhound.Length).IsGreaterEqual(dalmatian.Length);

		// Collars, potions, and NeutralDog (which already has authored FurMeta) must not match the DLC synthesizer.
		AssertThat(Engine_ModernFurSynthesizer.TryMatchProfile(
			new[] { "Art/Creatures/Pet/dotXSI/Dog_collar_base/Dog_collar_base.mdl" }, out _, out _)).IsFalse();
		AssertThat(Engine_ModernFurSynthesizer.TryMatchProfile(
			new[] { "Art/Inventory/DLC2/Inventory/dotXSI/OB_PotionBottle_Husky/OB_PotionBottle_Husky.mdl" }, out _, out _)).IsFalse();
		AssertThat(Engine_ModernFurSynthesizer.TryMatchProfile(
			new[] { "Art/Creatures/Pet/dotXSI/NeutralDog/NeutralDog.mdl" }, out _, out _)).IsFalse();

		// Surface selection skips eyes, empty Scene_Material mouth interior, and collar parts.
		int huskyBody = Engine_ModernFurSynthesizer.SelectCoatSurface(
			surfaceCount: 3,
			partIndices: new[] { 0, 0, 1 },
			matchedPartIndex: 0,
			vertexCounts: new[] { 218, 4393, 950 },
			skinnedFlags: new[] { true, true, true },
			surfaceNames: new[] { "eye12", "Material15", "collar_mat" },
			hasDiffuseFlags: new[] { true, true, true });
		AssertThat(huskyBody).IsEqual(1);

		int bhBody = Engine_ModernFurSynthesizer.SelectCoatSurface(
			surfaceCount: 4,
			partIndices: new[] { 0, 0, 0, 1 },
			matchedPartIndex: 0,
			vertexCounts: new[] { 459, 3413, 219, 800 },
			skinnedFlags: new[] { true, true, true, true },
			surfaceNames: new[] { "Scene_Material", "bloodhound2", "eye9", "Collar_Bloodhound_Base" },
			hasDiffuseFlags: new[] { false, true, true, true });
		AssertThat(bhBody).IsEqual(1);

		// Bare zones stay strictly zeroed/capped while plush torso/neck/tail ruff bones stay full.
		AssertThat(Engine_ModernFurSynthesizer.EvaluateFallbackBoneShare("Shadow_F_tongue_m1", in husky)).IsEqual(0f);
		AssertThat(Engine_ModernFurSynthesizer.EvaluateFallbackBoneShare("Shadow_L_F_eyelid_topBone", in husky)).IsEqual(0f);
		AssertThat(Engine_ModernFurSynthesizer.EvaluateFallbackBoneShare("Shadow_L_FrontTipBone", in husky)).IsEqual(0f);
		AssertThat(Engine_ModernFurSynthesizer.EvaluateFallbackBoneShare("Shadow_L_Fpaw_innerBone", in husky)).IsEqual(0f);
		AssertThat(Engine_ModernFurSynthesizer.EvaluateFallbackBoneShare("Shadow_F_nose", in husky)).IsLessEqual(0.02f);
		AssertThat(Engine_ModernFurSynthesizer.EvaluateFallbackBoneShare("Shadow_L_earBone2", in bloodhound)).IsLessEqual(bloodhound.EarCap);
		AssertThat(Engine_ModernFurSynthesizer.EvaluateFallbackBoneShare("Shadow_Chest", in husky)).IsGreaterEqual(0.70f);
		AssertThat(Engine_ModernFurSynthesizer.EvaluateFallbackBoneShare("Shadow_Neck", in dalmatian)).IsGreaterEqual(0.70f);
		AssertThat(Engine_ModernFurSynthesizer.EvaluateFallbackBoneShare("Shadow_tailBone1", in husky)).IsGreaterEqual(0.70f);

		AssertThat(Engine_ModernFurSynthesizer.ApplyBoneGuardsAndProfile(0.95f, "Shadow_F_tongue_m1", in husky)).IsEqual(0f);
		AssertThat(Engine_ModernFurSynthesizer.ApplyBoneGuardsAndProfile(0.95f, "Shadow_R_F_pupil", in husky)).IsEqual(0f);
		AssertThat(Engine_ModernFurSynthesizer.ApplyBoneGuardsAndProfile(0.95f, "Shadow_F_nose", in husky)).IsLessEqual(0.02f);
		AssertThat(Engine_ModernFurSynthesizer.ApplyBoneGuardsAndProfile(0.95f, "Shadow_L_earBone2", in bloodhound)).IsLessEqual(bloodhound.EarCap);
	}
}
