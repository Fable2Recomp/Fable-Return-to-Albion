using System;
using System.Collections.Generic;
using GdUnit4;
using Godot;
using Refii.Game;
using Refii.Launcher.Core;
using Refii.Lighting;
using Refii.Models;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// Regression tests for Round 7 performance, hitching, and Dev-Menu freeze fixes:
/// GameWindow change-mask decoupling, Desktop debug-view uniformity, terrain dry FABLE_NO_SPEC_PATH,
/// Baked GI zero-divide brick packing, packed Engine_BakedLightTable rows &amp; inv_size atlas globals,
/// custom VolumetricShafts mist LUT / Hi-Z far depth / rational upsample, restored Balanced rev 39,
/// and Desktop Full shader warmup variants.
/// </summary>
[TestSuite]
public sealed class Round7PerfAndFreezeFixTests
{
    [TestCase]
    public void GameWindow_ComputeViewportChangeMask_IsolatesHdrToggleFromShadowAndFilter()
    {
        var initial = new GameWindow.AppliedViewportState(
            SunShadowMap: 2048,
            SunShadowFilter: 2,
            Anisotropic: 8,
            Debanding: true,
            FsrSharpness: 0.2f,
            Hdr: false,
            HdrReferenceNits: 203.0f,
            HdrPeakNits: 1000.0f,
            VsyncMode: DisplayServer.VSyncMode.Enabled);

        GameWindow.ViewportQualityChangeMask first = GameWindow.ComputeViewportChangeMask(null, in initial);
        AssertThat(first.SunShadowAtlasChanged).IsTrue();
        AssertThat(first.SunShadowFilterChanged).IsTrue();
        AssertThat(first.HdrChanged).IsTrue();

        var hdrToggled = initial with { Hdr = true };
        GameWindow.ViewportQualityChangeMask hdrMask = GameWindow.ComputeViewportChangeMask(initial, in hdrToggled);
        AssertThat(hdrMask.HdrChanged).IsTrue();
        AssertThat(hdrMask.SunShadowAtlasChanged).IsFalse();
        AssertThat(hdrMask.SunShadowFilterChanged).IsFalse();
        AssertThat(hdrMask.AnisotropicChanged).IsFalse();
        AssertThat(hdrMask.DebandingChanged).IsFalse();
        AssertThat(hdrMask.FsrSharpnessChanged).IsFalse();
        AssertThat(hdrMask.VsyncChanged).IsFalse();

        var shadowFilterChanged = initial with { SunShadowFilter = 3 };
        GameWindow.ViewportQualityChangeMask filterMask = GameWindow.ComputeViewportChangeMask(initial, in shadowFilterChanged);
        AssertThat(filterMask.SunShadowFilterChanged).IsTrue();
        AssertThat(filterMask.SunShadowAtlasChanged).IsFalse();
        AssertThat(filterMask.HdrChanged).IsFalse();
    }

    [TestCase]
    public void ShaderSpecialisation_TerrainFullDefines_EmitsNoSpecOnlyWhenDry_AndDebugViewsStayUniformOnDesktop()
    {
        string[] dryDefines = Engine_ShaderSpecialisation.TerrainFullDefines(
            surfaceWeather: false, cloudShadows: false, noCliff: true, modernOnly: true);
        AssertThat(dryDefines).Contains("FABLE_SPEC_NO_WEATHER");

        string[] wetDefines = Engine_ShaderSpecialisation.TerrainFullDefines(
            surfaceWeather: true, cloudShadows: true, noCliff: false, modernOnly: true);
        AssertThat(wetDefines).NotContains("FABLE_SPEC_NO_WEATHER");

        string specSource = RepoSourceHelper.ReadGodotFile("src/Engine/material/Engine_ShaderSpecialisation.cs");
        AssertThat(specSource).Contains("!Refii.Core.Engine_Platform.IsMobileRenderer");

        string stdBody = RepoSourceHelper.ReadGodotFile("src/Engine/material/standard_material_body.gdshaderinc");
        string terrainBody = RepoSourceHelper.ReadGodotFile("src/Engine/level/terrain/terrain_splat_body.gdshaderinc");
        AssertThat(stdBody).Contains("if (fable_light_debug != 0)");
        AssertThat(terrainBody).Contains("if (fable_light_debug != 0)");
        int noSpecIdx = terrainBody.IndexOf("#define FABLE_NO_SPEC_PATH", StringComparison.Ordinal);
        int includeIdx = terrainBody.IndexOf("#include \"res://src/Engine/material/fable_lighting.gdshaderinc\"", StringComparison.Ordinal);
        AssertThat(noSpecIdx).IsGreaterEqual(0);
        AssertThat(includeIdx).IsGreater(noSpecIdx);
    }

    [TestCase]
    public void BakedGi_PackIndirectionBrickCoords_Unpacks3DBrickCoordsExactlyAndPreservesEmptyCells()
    {
        const int poolSide = 12;
        byte[] linear = new byte[4 * 4];

        // Cell 0: empty (a = 0) even with non-zero RGB
        linear[0] = 5;
        linear[1] = 0;
        linear[2] = 0;
        linear[3] = 0;

        // Cell 1: brick_idx = 0 -> (0, 0, 0, 255)
        linear[7] = 255;

        // Cell 2: brick_idx = 1 + 2*12 + 3*144 = 457 -> (1, 2, 3, 255)
        uint b2 = 1u + (2u * poolSide) + (3u * poolSide * poolSide);
        linear[8] = (byte)(b2 & 0xFF);
        linear[9] = (byte)((b2 >> 8) & 0xFF);
        linear[10] = (byte)((b2 >> 16) & 0xFF);
        linear[11] = 255;

        // Cell 3: brick_idx = 11 + 10*12 + 9*144 = 1427 -> (11, 10, 9, 128)
        uint b3 = 11u + (10u * poolSide) + (9u * poolSide * poolSide);
        linear[12] = (byte)(b3 & 0xFF);
        linear[13] = (byte)((b3 >> 8) & 0xFF);
        linear[14] = (byte)((b3 >> 16) & 0xFF);
        linear[15] = 128;

        byte[] packed = Engine_LevelStaticLighting.PackIndirectionBrickCoords(linear, poolSide);

        AssertThat(packed[0]).IsEqual((byte)0);
        AssertThat(packed[3]).IsEqual((byte)0);

        AssertThat(packed[4]).IsEqual((byte)0);
        AssertThat(packed[5]).IsEqual((byte)0);
        AssertThat(packed[6]).IsEqual((byte)0);
        AssertThat(packed[7]).IsEqual((byte)255);

        AssertThat(packed[8]).IsEqual((byte)1);
        AssertThat(packed[9]).IsEqual((byte)2);
        AssertThat(packed[10]).IsEqual((byte)3);
        AssertThat(packed[11]).IsEqual((byte)255);

        AssertThat(packed[12]).IsEqual((byte)11);
        AssertThat(packed[13]).IsEqual((byte)10);
        AssertThat(packed[14]).IsEqual((byte)9);
        AssertThat(packed[15]).IsEqual((byte)128);
    }

    [TestCase]
    public void VolumetricShafts_BuildMistNoiseLut256_IsSeamlessAndNonConstant()
    {
        byte[] lut = Engine_VolumetricLightShafts.BuildMistNoiseLut256();
        AssertThat(lut.Length).IsEqual(256 * 256);

        byte min = 255;
        byte max = 0;
        for (int i = 0; i < lut.Length; i++)
        {
            if (lut[i] < min) min = lut[i];
            if (lut[i] > max) max = lut[i];
        }
        AssertThat(max - min).IsGreater(64);
    }

    [TestCase]
    public void BakedLightTable_RepackedRows_EncodeActiveStatedFlagsAndLayerFade_AndZeroSlotClears()
    {
        float[] data = new float[Engine_BakedLightTable.Capacity * Engine_BakedLightTable.Rows * 4];
        bool wrote = Engine_BakedLightTable.WriteSlotData(
            data,
            slot: 11,
            worldPosition: new Vector3(1f, 2f, 3f),
            nodeRange: 20.0f,
            linearColor: new Vector3(2.0f, 1.0f, 0.5f),
            bakedEnergy: 2.0f,
            statedRange: 16.0f,
            atlasRect: new Vector4(0.125f, 0.25f, 0.25f, 3.0f),
            isSpot: true,
            spotForward: new Vector3(0f, -1f, 0f),
            spotCosLimit: 0.7f,
            softCoreRadius: 1.5f,
            zoneMaskFloat: 2.0f,
            shadowFade: 0.8f);
        AssertThat(wrote).IsTrue();

        int rowStride = Engine_BakedLightTable.Capacity * 4;
        int col = 11 * 4;
        // Row 0.w holds active stated range; Row 1.w holds flags (zone 2 | spot 4 | soft 8 | shadow 16 | diffRange 32 = 62)
        AssertThat(data[0 * rowStride + col + 3]).IsEqualApprox(16.0f, 1e-4f);
        AssertThat((int)MathF.Round(data[1 * rowStride + col + 3])).IsEqual(2 | 4 | 8 | 16 | 32);
        // Row 2.w holds floor(3) + 0.8 * 0.995
        AssertThat(data[2 * rowStride + col + 3]).IsEqualApprox(3.0f + (0.8f * 0.995f), 1e-4f);

        AssertThat(Engine_BakedLightTable.ZeroSlotData(data, 11)).IsTrue();
        AssertThat(data[0 * rowStride + col + 3]).IsEqual(0.0f);
        for (int c = 0; c < 4; c++)
        {
            AssertThat(data[1 * rowStride + col + c]).IsEqual(0.0f);
        }
        // Idempotent second zero returns false
        AssertThat(Engine_BakedLightTable.ZeroSlotData(data, 11)).IsFalse();
    }

    [TestCase]
    public void GraphicsPresets_Rev39_RestoresBalancedPerformanceDialsCleanly()
    {
        AssertThat(GraphicsPresets.Revision).IsEqual(41);

        IReadOnlyDictionary<string, string> balanced =
            GraphicsPresets.Values(GraphicsPresets.Balanced, SettingMetadata.DesktopForwardPlus)!;
        AssertThat(balanced["screen_space_aa"]).IsEqual("fxaa");
        AssertThat(balanced["anisotropic_filtering"]).IsEqual("8");
        AssertThat(balanced["ssao_quality"]).IsEqual("balanced");
        AssertThat(balanced["glass_quality"]).IsEqual("balanced");
        AssertThat(balanced["volumetric_far_shaft_limit"]).IsEqual("48");
    }

    [TestCase]
    public void ShaderWarmup_BuildDesktopFullVariantEntries_CoversStandardCutoutAndTerrain_AndIsolatesHeavy()
    {
        IReadOnlyList<string> entries = Engine_ShaderWarmup.BuildDesktopFullVariantEntries(
            surfaceWeather: false,
            cloudShadows: false,
            modernOnly: true);
        AssertThat(entries.Count).IsEqual(17);

        bool hasStd = false;
        bool hasCutout = false;
        bool hasTerrain = false;
        foreach (string entry in entries)
        {
            AssertThat(Engine_ShaderWarmup.IsHeavyShader(entry)).IsTrue();
            if (entry.StartsWith("res://src/Engine/material/standard_material.gdshader|", StringComparison.Ordinal))
            {
                hasStd = true;
            }
            if (entry.StartsWith("res://src/Engine/material/standard_material_cutout_culled.gdshader|", StringComparison.Ordinal))
            {
                hasCutout = true;
            }
            if (entry.StartsWith("res://src/Engine/level/terrain/terrain_splat.gdshader|", StringComparison.Ordinal))
            {
                hasTerrain = true;
            }
        }
        AssertThat(hasStd).IsTrue();
        AssertThat(hasCutout).IsTrue();
        AssertThat(hasTerrain).IsTrue();
    }

    [TestCase]
    public void Shaders_EliminatePerPixelAtlasTextureSizeAndKeepDxilSafePatterns()
    {
        string lighting = RepoSourceHelper.ReadGodotFile("src/Engine/material/fable_lighting.gdshaderinc");
        string water = RepoSourceHelper.ReadGodotFile("src/Engine/level/water/water.gdshader");
        string shafts = RepoSourceHelper.ReadGodotFile("src/Engine/Lighting/fable_postfx_volumetric_shafts.glsl");
        string farShafts = RepoSourceHelper.ReadGodotFile("src/Engine/Lighting/fable_postfx_volumetric_far.glsl");
        string upsample = RepoSourceHelper.ReadGodotFile("src/Engine/Lighting/fable_postfx_volumetric_upsample.glsl");

        AssertThat(lighting.Contains("textureSize(fable_static_shadow_atlas", StringComparison.Ordinal)).IsFalse();
        AssertThat(water.Contains("textureSize(fable_static_shadow_atlas", StringComparison.Ordinal)).IsFalse();
        AssertThat(lighting).Contains("fable_static_shadow_atlas_inv_size");
        AssertThat(water).Contains("fable_static_shadow_atlas_inv_size");

        AssertThat(shafts).Contains("mist_noise_tex");
        AssertThat(shafts.Contains("march_mist_volumes", StringComparison.Ordinal)).IsFalse();
        AssertThat(farShafts).Contains("hiz_tex");
        AssertThat(farShafts).Contains("mist_noise_tex");
        AssertThat(farShafts).Contains("march_mist_volumes");
        AssertThat(upsample.Contains("exp(", StringComparison.Ordinal)).IsFalse();
    }
}
