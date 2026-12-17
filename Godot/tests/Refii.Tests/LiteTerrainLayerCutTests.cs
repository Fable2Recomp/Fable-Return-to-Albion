using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using GdUnit4;
using Refii.Models;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// Terrain levers in the lite splat (<c>terrain_splat_body.gdshaderinc</c> and <c>terrain_splat_lite_layers.gdshaderinc</c>,
/// composed by <c>Engine_ShaderSpecialisation.TerrainLeverDefines</c>): the bit loop, the layer cap and the weight floor
/// replace the body's lite loop with one that reads each weight once and samples through one <c>sample_layer</c>;
/// cliff sharpening, trilinear filter and vertex fog change only their own lines. Full and plain lite builds compile as before.
/// </summary>
[TestSuite]
public sealed class LiteTerrainLayerCutTests
{
    private const string BitLoop = "FABLE_LITE_TERRAIN_BIT_LOOP";
    private const string MinWeight = "FABLE_LITE_TERRAIN_MIN_WEIGHT";
    private const string MaxLayers = "FABLE_LITE_TERRAIN_MAX_LAYERS";
    private const string OneSample = "FABLE_SPEC_TERRAIN_ONE_SAMPLE";
    private const string TerrainBody = "res://src/Engine/level/terrain/terrain_splat_body.gdshaderinc";

    private static string File(string resPath, [CallerFilePath] string source = "") =>
        System.IO.File.ReadAllText(Path.GetFullPath(Path.Combine(
            Path.GetDirectoryName(source)!, "../..", resPath["res://".Length..]))).Replace("\r\n", "\n");

    private static string? ReadInclude(string resPath)
    {
        try
        {
            return File(resPath);
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static string LiteAt(string path, params string[] extra) =>
        Engine_ShaderCeilingSource.Preprocess(
            Engine_ShaderVariant.WithExtraDefines(
                Engine_ShaderVariant.Compose(File(Engine_ShaderVariant.FullPathOf(path)), path, false, false, false), extra),
            path,
            ReadInclude);

    private static string Lite(params string[] extra) => LiteAt(Engine_ShaderVariant.TerrainLitePath, extra);

    /// <summary>The text of the stage function starting at <paramref name="signature"/>, braces included.</summary>
    private static string Stage(string code, string signature)
    {
        int start = code.IndexOf(signature, StringComparison.Ordinal);
        AssertThat(start).IsGreater(-1);
        int depth = 0;
        for (int i = code.IndexOf('{', start); i < code.Length; i++)
        {
            depth += code[i] == '{' ? 1 : code[i] == '}' ? -1 : 0;
            if (depth == 0)
            {
                return code[start..(i + 1)];
            }
        }

        throw new FormatException("unbalanced " + signature);
    }

    private static int Count(string text, string what) => text.Split(what).Length - 1;

    private static string Fragment(string code) => Stage(code, "void fragment()");

    /// <summary>Full and plain lite share the unified findLSB single-sample_layer loop with zero top-K cuts.</summary>
    [TestCase]
    public void UnifiedFindLsbLoopIsSharedAcrossTiers()
    {
        foreach (string code in new[]
        {
            Lite(),
            Lite(OneSample),
            Engine_ShaderCeilingSource.Preprocess(
                File(Engine_ShaderVariant.TerrainFullPath), Engine_ShaderVariant.TerrainFullPath, ReadInclude),
        })
        {
            string fragment = Fragment(code);
            AssertThat(fragment.Contains("int mat = int(findLSB(tl_bits));", StringComparison.Ordinal)).IsTrue();
            AssertThat(fragment.Contains("if (w <= 0.001)", StringComparison.Ordinal)).IsTrue();
            AssertThat(Count(fragment, "sample_layer(")).IsEqual(1);
            AssertThat(Count(fragment, "textureLod(material_weight")).IsEqual(1);
            AssertThat(code.Contains("filter_linear_mipmap_anisotropic", StringComparison.Ordinal)).IsTrue();
            AssertThat(code.Contains("v_fog_t", StringComparison.Ordinal)).IsFalse();
        }
    }

    /// <summary>
    /// The bit loop: one pass per set bit of the folded mask, then the fallback pass, through one
    /// `sample_layer` and one weight fetch, with or without the single-fetch build.
    /// </summary>
    [TestCase]
    public void TheBitLoopVisitsTheSetBitsOnly()
    {
        foreach (string code in new[] { Lite(BitLoop), Lite(OneSample, BitLoop) })
        {
            string fragment = Fragment(code);
            AssertThat(fragment.Contains("int mat = int(findLSB(tl_bits));", StringComparison.Ordinal)).IsTrue();
            AssertThat(fragment.Contains("tl_bits &= tl_bits - 1u;", StringComparison.Ordinal)).IsTrue();
            AssertThat(fragment.Contains("uint(terrain_active_material_mask)", StringComparison.Ordinal)).IsTrue();
            AssertThat(Count(fragment, "sample_layer(")).IsEqual(1);
            AssertThat(Count(fragment, "textureLod(material_weight")).IsEqual(1);
            // No local arrays, no legacy per-index loops.
            AssertThat(fragment.Contains("mat <= 32; mat++", StringComparison.Ordinal)).IsFalse();
            AssertThat(fragment.Contains("mat < 32; mat++", StringComparison.Ordinal)).IsFalse();
            AssertThat(fragment.Contains("tl_w[", StringComparison.Ordinal)).IsFalse();
            AssertThat(fragment.Contains("tl_low_w", StringComparison.Ordinal)).IsFalse();
        }
    }

    /// <summary>The floor alone: the bit loop with the skip, the strongest light layer kept for the fallback pass, the rescale.</summary>
    [TestCase]
    public void MinWeightSkipsTheLightLayersAndRescales()
    {
        string fragment = Fragment(Lite(OneSample, MinWeight));
        AssertThat(fragment.Contains("if (w < FABLE_LITE_TERRAIN_MIN_WEIGHT_VALUE)", StringComparison.Ordinal)).IsTrue();
        AssertThat(fragment.Contains("slice = tl_low_i;", StringComparison.Ordinal)).IsTrue();
        AssertThat(fragment.Contains("float restore = tl_total / weight_sum;", StringComparison.Ordinal)).IsTrue();
        AssertThat(Count(fragment, "sample_layer(")).IsEqual(1);
        AssertThat(Count(fragment, "textureLod(material_weight")).IsEqual(1);
        AssertThat(fragment.Contains("tl_w[", StringComparison.Ordinal)).IsFalse();
    }

    /// <summary>The cap: scalar top-K insertion registers (no local arrays / OpVectorExtractDynamic) then a single sample_layer.</summary>
    [TestCase]
    public void MaxLayersKeepsTheStrongest()
    {
        string fragment = Fragment(Lite(OneSample, MaxLayers));
        AssertThat(fragment.Contains("tl_w[", StringComparison.Ordinal)).IsFalse();
        AssertThat(fragment.Contains("tl_g[", StringComparison.Ordinal)).IsFalse();
        AssertThat(fragment.Contains("tl_i[", StringComparison.Ordinal)).IsFalse();
        AssertThat(fragment.Contains("float w0 = 0.0, g0 = 0.0; int i0 = -1;", StringComparison.Ordinal)).IsTrue();
        AssertThat(fragment.Contains("if (cw > w0)", StringComparison.Ordinal)).IsTrue();
        AssertThat(fragment.Contains("sample_layer(si,", StringComparison.Ordinal)).IsTrue();
        AssertThat(Count(fragment, "sample_layer(")).IsEqual(1);
        AssertThat(Count(fragment, "textureLod(material_weight")).IsEqual(1);
        AssertThat(fragment.Contains("tl_dropped = tl_sampled < tl_weighed;", StringComparison.Ordinal)).IsTrue();
        AssertThat(fragment.Contains("< FABLE_LITE_TERRAIN_MIN_WEIGHT_VALUE", StringComparison.Ordinal)).IsFalse();

        string both = Fragment(Lite(OneSample, MaxLayers, MinWeight));
        AssertThat(both.Contains("if (k > 0 && sw < FABLE_LITE_TERRAIN_MIN_WEIGHT_VALUE)", StringComparison.Ordinal)).IsTrue();
        AssertThat(Count(both, "sample_layer(")).IsEqual(1);
    }

    /// <summary>Every build that loops (lite, no-cliff, flat, flat no-cliff, both models) takes the levers; the page has no loop.</summary>
    [TestCase]
    public void EveryLoopingBuildTakesTheLevers()
    {
        foreach (string path in Engine_ShaderVariant.AllVariantPaths.Where(Engine_ShaderVariant.IsTerrainSplat))
        {
            string code = LiteAt(path, OneSample, BitLoop, MaxLayers, MinWeight);
            bool page = path.EndsWith("_page.gdshader", StringComparison.Ordinal);
            AssertThat(code.Contains("tl_bits", StringComparison.Ordinal)).IsEqual(!page);
        }
    }

    /// <summary>The value macros' defaults live inline inside terrain_splat_body.gdshaderinc.</summary>
    [TestCase]
    public void TheDefaultsLiveInTerrainBody()
    {
        string body = File(TerrainBody);
        AssertThat(body.Contains("#define FABLE_LITE_TERRAIN_MAX_LAYERS_VALUE 3", StringComparison.Ordinal)).IsTrue();
        AssertThat(body.Contains("#define FABLE_LITE_TERRAIN_MIN_WEIGHT_VALUE 0.08", StringComparison.Ordinal)).IsTrue();
        AssertThat(body.Contains("src/android/", StringComparison.Ordinal)).IsFalse();

        // A full build honours MAX_LAYERS / MIN_WEIGHT cuts when explicitly specialised, and leaves them out when undefined (Ultra).
        string fullPruned = Engine_ShaderCeilingSource.Preprocess(
            "#define " + MaxLayers + "\n#define " + MinWeight + "\n" + File(Engine_ShaderVariant.TerrainFullPath),
            Engine_ShaderVariant.TerrainFullPath, ReadInclude);
        AssertThat(fullPruned.Contains("float w0 = 0.0", StringComparison.Ordinal)).IsTrue();
        string fullUnpruned = Engine_ShaderCeilingSource.Preprocess(
            File(Engine_ShaderVariant.TerrainFullPath),
            Engine_ShaderVariant.TerrainFullPath, ReadInclude);
        AssertThat(fullUnpruned.Contains("float w0 = 0.0", StringComparison.Ordinal)).IsFalse();
        AssertThat(fullUnpruned.Contains("tl_low_w", StringComparison.Ordinal)).IsFalse();
    }

    /// <summary>The cliff sharpening: the band narrowed and each plane fetched only where it weighs anything.</summary>
    [TestCase]
    public void CliffSharpeningFetchesALivePlaneOnly()
    {
        string plain = Lite(OneSample);
        string sharp = Lite(OneSample, "FABLE_LITE_TERRAIN_CLIFF_SHARP");
        string body = File(TerrainBody);
        AssertThat(body.Contains("#ifdef FABLE_LITE_TERRAIN_CLIFF_SHARP", StringComparison.Ordinal)).IsTrue();
        AssertThat(body.Contains("#define FABLE_LITE_TERRAIN_CLIFF_SHARP_VALUE 0.35", StringComparison.Ordinal)).IsTrue();
        AssertThat(sharp.Contains("pw = clamp((pw - FABLE_LITE_TERRAIN_CLIFF_SHARP_VALUE)", StringComparison.Ordinal)).IsTrue();
        AssertThat(sharp.Contains("if (pw.x > 0.0) {", StringComparison.Ordinal)).IsTrue();
        AssertThat(sharp.Contains("if (pw.y > 0.0) {", StringComparison.Ordinal)).IsTrue();
        AssertThat(plain.Contains("if (pw.x > 0.0) {", StringComparison.Ordinal)).IsFalse();
        // Two cliff colour fetches either way; the no-cliff build has none to sharpen.
        AssertThat(Count(sharp, "textureGrad(lod_detail_array")).IsEqual(Count(plain, "textureGrad(lod_detail_array"));
        string noCliff = LiteAt(Engine_ShaderVariant.TerrainLiteNoCliffPath, OneSample, "FABLE_LITE_TERRAIN_CLIFF_SHARP");
        AssertThat(noCliff.Contains("if (pw.x > 0.0) {", StringComparison.Ordinal)).IsFalse();
    }

    /// <summary>The trilinear filter changes the two colour arrays' sampler hints and nothing else.</summary>
    [TestCase]
    public void TrilinearChangesOnlyTheColourSamplers()
    {
        string plain = Lite(OneSample);
        string tri = Lite(OneSample, "FABLE_LITE_TERRAIN_TRILINEAR");
        // The two colour arrays take their filter from FABLE_TERRAIN_LOD_FILTER (terrain_splat_lite_switches in a lite
        // build, upstream's anisotropic otherwise), and the define changes only that macro's value.
        foreach (string code in new[] { plain, tri })
        {
            AssertThat(code.Contains("uniform sampler2DArray lod_array : FABLE_TERRAIN_LOD_FILTER, repeat_enable, hint_default_white;", StringComparison.Ordinal)).IsTrue();
            AssertThat(code.Contains("uniform sampler2DArray lod_detail_array : FABLE_TERRAIN_LOD_FILTER, repeat_enable, hint_default_white;", StringComparison.Ordinal)).IsTrue();
            AssertThat(System.Text.RegularExpressions.Regex.Matches(code, @"\bFABLE_TERRAIN_LOD_FILTER\b").Count).IsEqual(3);
        }

        AssertThat(tri.Split('\n').Contains("#define FABLE_TERRAIN_LOD_FILTER filter_linear_mipmap")).IsTrue();
        AssertThat(plain.Split('\n').Contains("#define FABLE_TERRAIN_LOD_FILTER filter_linear_mipmap_anisotropic")).IsTrue();
        static string Rest(string code) => string.Join('\n', code.Split('\n')
            .Where(l => l.Trim().Length > 0 && !l.StartsWith("#define FABLE_TERRAIN_LOD_FILTER ", StringComparison.Ordinal) &&
                !l.Contains("FABLE_LITE_TERRAIN_TRILINEAR", StringComparison.Ordinal)));
        AssertThat(Rest(tri)).IsEqual(Rest(plain));
    }

    /// <summary>The ground's vertex fog: the terms in vertex(), only the apply in fragment(); the props' define leaves the ground alone.</summary>
    [TestCase]
    public void VertexFogMovesTheTermsToTheVertexStage()
    {
        string code = Lite(OneSample, "FABLE_LITE_TERRAIN_VERTEX_FOG");
        string vertex = Stage(code, "void vertex()");
        string fragment = Fragment(code);
        AssertThat(vertex.Contains("fable_atmosphere_terms(", StringComparison.Ordinal)).IsTrue();
        AssertThat(fragment.Contains("fable_atmosphere_terms(", StringComparison.Ordinal)).IsFalse();
        AssertThat(fragment.Contains("fable_atmosphere_apply(v_fog_t, v_fog_c, 1.0, ALBEDO, EMISSION);", StringComparison.Ordinal)).IsTrue();

        string plain = Lite(OneSample);
        AssertThat(Fragment(plain).Contains("fable_atmosphere_terms(", StringComparison.Ordinal)).IsTrue();
        AssertThat(Stage(plain, "void vertex()").Contains("fable_atmosphere_terms(", StringComparison.Ordinal)).IsFalse();
    }
}
