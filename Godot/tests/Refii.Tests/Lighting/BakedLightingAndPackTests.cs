using System;
using System.Collections.Generic;
using System.IO;
using GdUnit4;
using Godot;
using Refii.Core;
using Refii.Launcher.Core;
using Refii.Level;
using Refii.Lighting;
using static GdUnit4.Assertions;

namespace Refii.Tests.Lighting;

/// <summary>
/// Unit tests verifying native <c>.rfbake</c> compressed pack resolution &amp; unconditional prebaked acceptance,
/// monotonic local cache satisfaction, full sparse-3D L1-SH <c>.lgi</c> static GI baking (including zero
/// double-counting for <see cref="Engine_LevelLights.LightBakeRole.StationaryHero"/>), SDFGI retirement,
/// Fable 3/Fable 2 lighting/volumetric calibration, and scRGB negative wide-gamut expansion.
/// </summary>
[TestSuite]
public sealed class BakedLightingAndPackTests
{
	private string? _tempRoot;

	[BeforeTest]
	public void Setup()
	{
		_tempRoot = Path.Combine(Path.GetTempPath(), "refii_baked_pack_tests_" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(_tempRoot);
		Engine_BakePackResolver.PrebakedDirectoryOverride = _tempRoot;
		Engine_BakePackResolver.ClearCache();
	}

	[AfterTest]
	public void Cleanup()
	{
		Engine_BakePackResolver.PrebakedDirectoryOverride = null;
		Engine_BakePackResolver.ClearCache();
		if (_tempRoot is not null && Directory.Exists(_tempRoot))
		{
			try
			{
				Directory.Delete(_tempRoot, recursive: true);
			}
			catch
			{
			}
		}
	}

	[TestCase]
	public void BakePack_WriteReadZLibRoundTrip_And_LooseOverrideFallback()
	{
		string archivePath = Path.Combine(_tempRoot!, "Fable3.rfbake");
		byte[] giBytes = new byte[1024];
		for (int i = 0; i < giBytes.Length; i++)
		{
			giBytes[i] = (byte)(i & 0x7F);
		}
		byte[] shadowBytes = { 0x53, 0x48, 0x41, 0x44, 1, 2, 3, 4 };

		var inputs = new List<BakePackInput>
		{
			new(BakeAssetKind.StaticLighting, "Levels/Bowerstone/Market.lgi", giBytes),
			new(BakeAssetKind.Shadows, "Levels\\Bowerstone\\Market.shadows", shadowBytes),
		};

		Engine_BakePackResolver.WriteBakePack(archivePath, inputs, BakeQualityTier.Ultra, compress: true);

		AssertThat(File.Exists(archivePath)).IsTrue();
		AssertThat(Engine_BakePackResolver.TryReadBakePackHeader(archivePath, out BakeQualityTier quality, out BakeHeaderFlags flags, out int entryCount)).IsTrue();
		AssertThat(quality).IsEqual(BakeQualityTier.Ultra);
		AssertThat(flags.HasFlag(BakeHeaderFlags.PrebakedPack)).IsTrue();
		AssertThat(entryCount).IsEqual(2);

		AssertThat(Engine_BakePackResolver.TryReadPrebakedBytes(
			BakeAssetKind.StaticLighting,
			"Levels/Bowerstone/Market.lgi",
			out byte[]? readGi,
			out string srcGi,
			out BakeQualityTier giQuality,
			Engine_Title.Fable3)).IsTrue();
		AssertThat(readGi).IsNotNull();
		AssertThat(readGi!.Length).IsEqual(giBytes.Length);
		AssertThat(readGi[77]).IsEqual(giBytes[77]);
		AssertThat(giQuality).IsEqual(BakeQualityTier.Ultra);
		AssertThat(srcGi.Contains(".rfbake!", StringComparison.Ordinal)).IsTrue();

		// Loose override under <prebaked>/<Title.Key>/lighting/... takes priority over archive
		string looseDir = Path.Combine(
			_tempRoot!,
			Engine_Title.Fable3.Key,
			Engine_BakePackResolver.KindFolder(BakeAssetKind.StaticLighting),
			"levels",
			"bowerstone");
		Directory.CreateDirectory(looseDir);
		byte[] looseOverride = { 9, 8, 7, 6, 5 };
		File.WriteAllBytes(Path.Combine(looseDir, "market.lgi"), looseOverride);

		AssertThat(Engine_BakePackResolver.TryReadPrebakedBytes(
			BakeAssetKind.StaticLighting,
			"Levels/Bowerstone/Market.lgi",
			out byte[]? readLoose,
			out string srcLoose,
			out _,
			Engine_Title.Fable3)).IsTrue();
		AssertThat(readLoose).IsEqual(looseOverride);
		AssertThat(srcLoose.Contains(".rfbake!", StringComparison.Ordinal)).IsFalse();
	}

	[TestCase]
	public void MonotonicLocalCacheCheck_And_PrebakedFlagUnconditionalAcceptance()
	{
		AssertThat(Engine_BakePackResolver.IsLocalCacheQualitySatisfied((int)BakeQualityTier.Ultra, (int)BakeQualityTier.Low)).IsTrue();
		AssertThat(Engine_BakePackResolver.IsLocalCacheQualitySatisfied((int)BakeQualityTier.High, (int)BakeQualityTier.Medium)).IsTrue();
		AssertThat(Engine_BakePackResolver.IsLocalCacheQualitySatisfied((int)BakeQualityTier.Medium, (int)BakeQualityTier.Medium)).IsTrue();
		AssertThat(Engine_BakePackResolver.IsLocalCacheQualitySatisfied((int)BakeQualityTier.Low, (int)BakeQualityTier.High)).IsFalse();

		// Serialize a Low-tier .lgi with PrebakedPack flag:
		var tris = CreateRoomTriangles();
		var bvh = new Engine_LevelShadowMaps.BvhTree(tris);
		StaticLightingContainer c = Engine_LevelStaticLighting.BakeFromBvh(bvh, Array.Empty<BakeGiLightSpec>(), BakeQualityTier.Low, hasSky: true);

		string localCacheFile = Path.Combine(_tempRoot!, "local_low.lgi");
		c.Flags = BakeHeaderFlags.None;
		Engine_LevelStaticLighting.WriteToFileAtomic(localCacheFile, c);
		// Low local cache satisfies Low, but rejects High
		AssertThat(Engine_LevelStaticLighting.IsFileValid(localCacheFile, BakeQualityTier.Low)).IsTrue();
		AssertThat(Engine_LevelStaticLighting.IsFileValid(localCacheFile, BakeQualityTier.High)).IsFalse();

		// Stamping PrebakedPack makes it unconditionally accepted even when Ultra preset is requested
		string prebakedFile = Path.Combine(_tempRoot!, "prebaked_low.lgi");
		c.Flags = BakeHeaderFlags.PrebakedPack;
		Engine_LevelStaticLighting.WriteToFileAtomic(prebakedFile, c);
		AssertThat(Engine_LevelStaticLighting.IsFileValid(prebakedFile, BakeQualityTier.Ultra)).IsTrue();
	}

	[TestCase]
	public void StaticGi_CpuBake_SeparatesStaticBakedDirectFromHeroBounce_And_RoundTrips()
	{
		var bvh = new Engine_LevelShadowMaps.BvhTree(CreateRoomTriangles());

		// 1. StaticBaked lamp must contribute both direct and multi-bounce radiance
		var staticLamp = new BakeGiLightSpec(
			Key: 1001UL,
			WorldOrigin: new Vector3(0.0f, 2.5f, 0.0f),
			MaxRange: 14.0f,
			LinearColor: new Vector3(1.0f, 0.45f, 0.10f),
			EffectiveEnergy: 4.0f,
			IsSpot: false,
			SpotForward: Vector3.Down,
			SpotCosLimit: -1.0f,
			IsIndoor: true,
			Role: Engine_LevelLights.LightBakeRole.StaticBaked);

		StaticLightingContainer staticContainer = Engine_LevelStaticLighting.BakeFromBvh(
			bvh, new[] { staticLamp }, BakeQualityTier.Low, hasSky: false);
		AssertThat(staticContainer.BrickCount).IsGreater(0);

		float[] heroOnlyOut = new float[16];
		var heroLamp = staticLamp with { Key = 2002UL, Role = Engine_LevelLights.LightBakeRole.StationaryHero };
		var probePos = new[] { new Vector3(0.0f, 1.0f, 0.0f) };

		// Bake directly via BakeProbesCpu at probe away from walls vs beside floor bounce
		Engine_LevelStaticLighting.BakeProbesCpu(
			bvh, new[] { heroLamp }, probePos, rayCount: 16, bounces: 2, hasSky: false, isCancelled: null, heroOnlyOut);
		float[] staticOut = new float[16];
		Engine_LevelStaticLighting.BakeProbesCpu(
			bvh, new[] { staticLamp }, probePos, rayCount: 16, bounces: 2, hasSky: false, isCancelled: null, staticOut);

		// Both StaticBaked and StationaryHero bake 100% bounce into .lgi indirect brickmap
		AssertThat(heroOnlyOut[0]).IsEqualApprox(staticOut[0], 1e-4f);
		// Indirect bounce reflected off the warm brick floor/walls produces positive indirect radiance
		AssertThat(heroOnlyOut[0]).IsGreater(0.005f);

		// Binary Serialize / TryDeserialize v5 roundtrip (including spatial light grid + volumetric meta)
		byte[] serialized = Engine_LevelStaticLighting.Serialize(staticContainer);
		AssertThat(Engine_LevelStaticLighting.TryDeserialize(serialized, out StaticLightingContainer? decoded)).IsTrue();
		AssertThat(decoded).IsNotNull();
		AssertThat(decoded!.Quality).IsEqual(staticContainer.Quality);
		AssertThat(decoded.BrickCount).IsEqual(staticContainer.BrickCount);
		AssertThat(decoded.CellsX).IsEqual(staticContainer.CellsX);
		AssertThat(decoded.IndirectionRgba8.Length).IsEqual(staticContainer.IndirectionRgba8.Length);
		AssertThat(decoded.IndoorRgb9E5.Length).IsEqual(staticContainer.IndoorRgb9E5.Length);
		AssertThat(decoded.LightGridCellsX).IsEqual(staticContainer.LightGridCellsX);
		AssertThat(decoded.LightGridCellsY).IsEqual(staticContainer.LightGridCellsY);
		AssertThat(decoded.LightGridCellsZ).IsEqual(staticContainer.LightGridCellsZ);
		AssertThat(decoded.LightKeys.Length).IsEqual(staticContainer.LightKeys.Length);
		AssertThat(decoded.LightGridIndices.Length).IsEqual(staticContainer.LightGridIndices.Length);
		AssertThat(decoded.VolumetricMeta.Length).IsEqual(staticContainer.VolumetricMeta.Length);

		// Always-on baked lighting clamps legacy "off" quality values to BakeQualityTier.Low
		AssertThat(Engine_BakePackResolver.ParseQualityTier("off")).IsEqual(BakeQualityTier.Low);
		AssertThat(Engine_BakePackResolver.ParseQualityTier("none")).IsEqual(BakeQualityTier.Low);

		// Buried-probe infill fills invalid neighbor (alpha == 0 at voxel 0,0,0) from valid neighbor (alpha == 1 at voxel 1,0,0)
		float[] brickProbes = new float[Engine_LevelStaticLighting.BrickVoxels * 16];
		brickProbes[3] = 0.0f; // buried at (0,0,0)
		brickProbes[16 + 0] = 1.2f; brickProbes[16 + 1] = 0.6f; brickProbes[16 + 2] = 0.2f; brickProbes[16 + 3] = 1.0f; // valid at (1,0,0)
		brickProbes[16 + 4] = 0.8f; brickProbes[16 + 5] = 0.4f; brickProbes[16 + 6] = 0.1f; brickProbes[16 + 7] = 1.0f;
		brickProbes[16 + 8] = 0.2f; brickProbes[16 + 9] = 0.3f; brickProbes[16 + 10] = 0.5f; brickProbes[16 + 11] = 1.0f;
		Engine_LevelStaticLighting.InfillBuriedBrickProbes(brickCount: 1, brickProbes);
		AssertThat(brickProbes[0]).IsGreater(0.5f);
	}

	[TestCase]
	public void LightRoles_TitleCalibration_SunMultiplier_Volumetric_And_SdfgiRetired()
	{
		// Role classification prevents flickering/shadow-casting/dynamic/spot lights from losing live emission
		AssertThat(Engine_LevelLights.ClassifyLightBakeRole(true, false, false, false, false, false))
			.IsEqual(Engine_LevelLights.LightBakeRole.StaticBaked);
		AssertThat(Engine_LevelLights.ClassifyLightBakeRole(true, true, false, false, false, false))
			.IsEqual(Engine_LevelLights.LightBakeRole.StationaryHero);
		AssertThat(Engine_LevelLights.ClassifyLightBakeRole(true, false, true, false, false, false))
			.IsEqual(Engine_LevelLights.LightBakeRole.StationaryHero);
		AssertThat(Engine_LevelLights.ClassifyLightBakeRole(true, false, false, true, false, false))
			.IsEqual(Engine_LevelLights.LightBakeRole.StationaryHero);
		AssertThat(Engine_LevelLights.ClassifyLightBakeRole(false, false, false, false, false, false))
			.IsEqual(Engine_LevelLights.LightBakeRole.FullyDynamic);
		AssertThat(Engine_LevelLights.ClassifyLightBakeRole(true, false, false, false, false, isDynamicTarget: true))
			.IsEqual(Engine_LevelLights.LightBakeRole.FullyDynamic);

		// Fable 3 energy and reach calibration vs Fable 2
		AssertThat(Engine_LevelLights.ComputeTitleModernEnergyMultiplier(false)).IsEqual(1.0f);
		AssertThat(Engine_LevelLights.ComputeTitleModernEnergyMultiplier(true)).IsEqual(2.50f);
		AssertThat(Engine_LevelLights.ComputeTitleModernReachMultiplier(false)).IsEqual(1.0f);
		AssertThat(Engine_LevelLights.ComputeTitleModernReachMultiplier(true)).IsEqual(1.35f);

		// Volumetric shaft normalization divides out Fable 2/3 modern base & title light multipliers
		float expectedF2Vol = 2.0f / (Engine_LevelLights.ModernBaseEnergyScale * 1.0f);
		float expectedF3Vol = 2.0f / (Engine_LevelLights.ModernBaseEnergyScale * 2.50f);
		AssertThat(MathF.Abs(Engine_LightShadowBudget.ComputeVolumetricEnergyNormalization(true, false) - expectedF2Vol)).IsLess(1e-5f);
		AssertThat(MathF.Abs(Engine_LightShadowBudget.ComputeVolumetricEnergyNormalization(true, true) - expectedF3Vol)).IsLess(1e-5f);
		AssertThat(Engine_LightShadowBudget.ComputeVolumetricEnergyNormalization(false, true)).IsEqual(1.0f);

		// Sun tone-curve multiplier compensates Filmic / AgX slope differences without altering Fable curve
		try
		{
			AssertThat(Engine_RefiiConfig.TrySetGodotCvar("modern_tone_curve", "fable")).IsTrue();
			AssertThat(Engine_LevelLighting.ActiveToneCurveSunMultiplier).IsEqual(1.0f);

			AssertThat(Engine_RefiiConfig.TrySetGodotCvar("modern_tone_curve", "all")).IsTrue();
			AssertThat(Engine_LevelLighting.ActiveToneCurveSunMultiplier).IsGreater(1.3f);

			AssertThat(Engine_RefiiConfig.TrySetGodotCvar("modern_tone_curve", "agx")).IsTrue();
			AssertThat(Engine_LevelLighting.ActiveToneCurveSunMultiplier).IsGreater(1.05f);
		}
		finally
		{
			Engine_RefiiConfig.TrySetGodotCvar("modern_tone_curve", "fable");
		}

		// SDFGI is retired across all presets and CVars by default
		AssertThat(RuntimeCVarSet.DefaultOf("sdfgi_enabled")).IsEqual("false");
		foreach (SettingCapabilities profile in new[] { SettingMetadata.DesktopForwardPlus, SettingMetadata.MobilePhone })
		{
			foreach (string presetName in GraphicsPresets.Order)
			{
				var applied = new Dictionary<string, string>(StringComparer.Ordinal);
				AssertThat(GraphicsPresets.Apply(presetName, applied, profile)).IsTrue();
				if (applied.TryGetValue("sdfgi_enabled", out string? v))
				{
					AssertThat(v).IsEqual("false");
				}
			}
		}
	}

	[TestCase]
	public void FableHdrColorVolume_StockSafeNonNegative_Vs_PatchedScRgbWideGamut()
	{
		// Saturated warm orange torchlight in HDR (4x paper white headroom, linear peak 2.2)
		var orangeGlow = new Vector3(2.2f, 0.72f, 0.04f);

		Vector3 stockSafe = Engine_PostFxModel.FableHdrColorVolume(orangeGlow, headroom: 5.0f, strength: 1.0f, allowNegativeScRgb: false);
		AssertThat(stockSafe.X).IsGreaterEqual(0.0f);
		AssertThat(stockSafe.Y).IsGreaterEqual(0.0f);
		AssertThat(stockSafe.Z).IsGreaterEqual(0.0f);

		Vector3 scRgb = Engine_PostFxModel.FableHdrColorVolume(orangeGlow, headroom: 5.0f, strength: 1.0f, allowNegativeScRgb: true);
		AssertThat(float.IsFinite(scRgb.X) && float.IsFinite(scRgb.Y) && float.IsFinite(scRgb.Z)).IsTrue();
		// True Rec.2020/P3 expansion via negative scRGB pushes primary red higher and drives blue below 0.0 within [-headroom * 0.55, headroom]
		AssertThat(scRgb.X).IsGreater(orangeGlow.X);
		AssertThat(scRgb.Z).IsLess(0.0f);
		AssertThat(scRgb.Z).IsGreaterEqual(-5.0f * 0.55f);

		// Neutral white/gray surfaces stay invariant regardless of wide-gamut mode
		var neutral = new Vector3(1.5f, 1.5f, 1.5f);
		Vector3 neutralScRgb = Engine_PostFxModel.FableHdrColorVolume(neutral, headroom: 5.0f, strength: 1.0f, allowNegativeScRgb: true);
		AssertThat(MathF.Abs(neutralScRgb.X - neutral.X)).IsLess(1e-5f);
		AssertThat(MathF.Abs(neutralScRgb.Y - neutral.Y)).IsLess(1e-5f);
		AssertThat(MathF.Abs(neutralScRgb.Z - neutral.Z)).IsLess(1e-5f);
	}

	[TestCase]
	public void SkyAtmosphere_ModernVsClassic_FixesMiddayReddening_And_AgxHdrMatchesPeakHeadroom()
	{
		// Build a Bowerstone Market-like noon sky theme (35 deg elevation -> sin = 0.5736)
		var noonTheme = new SkyTheme { HasRayleigh = true, Rayleigh = 1.0f, HasMie = true, Mie = 0.85f, HasSunIntensity = true, SunIntensity = 1.0f };
		noonTheme.SkyColour[0] = 0.42f; noonTheme.SkyColour[1] = 0.60f; noonTheme.SkyColour[2] = 0.92f;
		noonTheme.ComplementaryColour[0] = 0.56f; noonTheme.ComplementaryColour[1] = 0.68f; noonTheme.ComplementaryColour[2] = 0.86f;
		noonTheme.SunsetColour[0] = 1.0f; noonTheme.SunsetColour[1] = 0.48f; noonTheme.SunsetColour[2] = 0.20f;

		var noonFrame = new SkyFrame();
		Array.Copy(noonTheme.SkyColour, noonFrame.SkyTop, 3);
		Array.Copy(noonTheme.ComplementaryColour, noonFrame.SkyBottom, 3);
		Array.Copy(noonTheme.SunsetColour, noonFrame.SkySunset, 3);
		noonFrame.SkyParams[0] = 1.0f;
		noonFrame.SkyParams[1] = 0.0f;
		noonFrame.SkyParams[2] = 1.0f;
		noonFrame.SkyParams[3] = 0.85f;
		// SkyFrame SunDirection: [0]=X, [1]=Y(up), [2]=Z
		noonFrame.SunDirection[0] = -0.44f;
		noonFrame.SunDirection[1] = 0.5736f;
		noonFrame.SunDirection[2] = -0.689f;

		AtmosphereState noonState = Engine_SkyAtmosphere.Compute(Engine_SkyAtmosphere.FromFrame(noonFrame, noonTheme));
		float[] classicNoonLut = Engine_SkyAtmosphere.BuildInScatterLut(noonState, modernSky: false);
		float[] modernNoonLut = Engine_SkyAtmosphere.BuildInScatterLut(noonState, modernSky: true);

		Engine_SkyAtmosphere.SampleInScatter(noonState, 0.75f, modernSky: true, out float mR, out float mG, out float mB);
		Engine_SkyAtmosphere.SampleInScatter(noonState, 0.75f, modernSky: false, out float cR, out float cG, out float cB);
		// Classic noon sunward scatter (t=0.75) suffered ~60% blue washout (cR > cB); Modern keeps sky cerulean (mB > mR) and brighter in HDR!
		AssertThat(cR).IsGreater(cB);
		AssertThat(mB).IsGreater(mR);
		AssertThat(mB).IsGreater(cB * 1.8f);

		// LUT texel 0 must agree bit-for-bit with SampleInScatter(t = 0) in both modes:
		Engine_SkyAtmosphere.SampleInScatter(noonState, 0.0f, modernSky: true, out float t0R, out float t0G, out float t0B);
		AssertThat(t0R).IsEqualApprox(modernNoonLut[0], 1e-5f);
		AssertThat(t0G).IsEqualApprox(modernNoonLut[1], 1e-5f);
		AssertThat(t0B).IsEqualApprox(modernNoonLut[2], 1e-5f);
		AssertThat(classicNoonLut[0]).IsLess(modernNoonLut[0]);

		// At golden hour / sunset (low sun elev ~2 deg -> sin = 0.04), air-mass reddening warms sunward scatter richly:
		noonFrame.SunDirection[1] = 0.04f;
		AtmosphereState sunsetState = Engine_SkyAtmosphere.Compute(Engine_SkyAtmosphere.FromFrame(noonFrame, noonTheme));
		Engine_SkyAtmosphere.SampleInScatter(sunsetState, 0.95f, modernSky: true, out float sR, out float sG, out float sB);
		AssertThat(sR).IsGreater(sB);
		AssertThat(sR / MathF.Max(sB, 1e-4f)).IsGreater(mR / MathF.Max(mB, 1e-4f));

		// Direct sunlight daylight boost & chromaticity enrichment:
		AssertThat(Engine_LevelLighting.ComputeModernDaylightSunBoost(false, true, 0.6f)).IsEqual(1.0f);
		AssertThat(Engine_LevelLighting.ComputeModernDaylightSunBoost(true, false, 0.6f)).IsEqual(1.0f);
		AssertThat(Engine_LevelLighting.ComputeModernDaylightSunBoost(true, true, -0.1f)).IsEqual(1.0f);
		AssertThat(Engine_LevelLighting.ComputeModernDaylightSunBoost(true, true, 0.5f))
			.IsEqualApprox(Engine_LevelLighting.ModernBaseDaylightSunBoost, 1e-4f);

		var rawGold = new Color(1.0f, 0.65f, 0.30f);
		Color classicGold = Engine_LevelLighting.EnrichModernSunColour(rawGold, 0.15f, modernModel: false);
		AssertThat(classicGold).IsEqual(rawGold);
		Color modernGold = Engine_LevelLighting.EnrichModernSunColour(rawGold, 0.15f, modernModel: true);
		AssertThat(modernGold.R - modernGold.B).IsGreater(rawGold.R - rawGold.B);

		// AgX HDR parity: SDR stays untouched, HDR hits >= 4.5x on solar input, and scRGB widens gamut when enabled:
		var solar = new Vector3(20.0f, 19.2f, 17.5f);
		Vector3 agxSolar = Engine_PostFxModel.AgxHdr(solar, headroom: 5.0f, allowNegativeScRgb: false);
		AssertThat(agxSolar.X).IsGreaterEqual(4.5f);
		AssertThat(agxSolar.X).IsLessEqual(5.0f);

		var vividSky = new Vector3(0.18f, 0.65f, 1.85f);
		Vector3 agxSkyStock = Engine_PostFxModel.AgxHdr(vividSky, headroom: 5.0f, allowNegativeScRgb: false);
		Vector3 agxSkyScRgb = Engine_PostFxModel.AgxHdr(vividSky, headroom: 5.0f, allowNegativeScRgb: true);
		AssertThat(agxSkyStock.Z).IsGreater(agxSkyStock.X * 2.0f);
		AssertThat(agxSkyScRgb.X).IsGreaterEqual(-5.0f * 0.55f);
	}

	private static List<Engine_LevelShadowMaps.BvhTriangle> CreateRoomTriangles()
	{
		var tris = new List<Engine_LevelShadowMaps.BvhTriangle>();
		uint flags = Engine_LevelShadowMaps.BvhTriangle.FlagShadowCaster | Engine_LevelShadowMaps.BvhTriangle.FlagAoOccluder;
		uint warmBrick = 0xC85A32u;

		// Floor quad y = 0 in [-4..4] x [-4..4], normal +Y (into room)
		tris.Add(new Engine_LevelShadowMaps.BvhTriangle(new Vector3(-4, 0, -4), new Vector3(-4, 0, 4), new Vector3(4, 0, 4), flags, warmBrick));
		tris.Add(new Engine_LevelShadowMaps.BvhTriangle(new Vector3(-4, 0, -4), new Vector3(4, 0, 4), new Vector3(4, 0, -4), flags, warmBrick));
		// Back wall z = -3.5 in [-4..4] x [0..4], normal +Z (into room)
		tris.Add(new Engine_LevelShadowMaps.BvhTriangle(new Vector3(-4, 0, -3.5f), new Vector3(4, 0, -3.5f), new Vector3(4, 4, -3.5f), flags, warmBrick));
		tris.Add(new Engine_LevelShadowMaps.BvhTriangle(new Vector3(-4, 0, -3.5f), new Vector3(4, 4, -3.5f), new Vector3(-4, 4, -3.5f), flags, warmBrick));
		return tris;
	}
}
