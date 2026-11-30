using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using GdUnit4;
using Refii.Models;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// Always-on exact lighting and frame-sign optimisations merged from `lite_lean_light_ao` and
/// `lite_lean_frame_sign` into `fable_lighting.gdshaderinc` and `standard_material_body.gdshaderinc`.
/// </summary>
[TestSuite]
public sealed class AndroidLeanTermsTests
{
    private const string PropFable = "res://src/Engine/material/lite/standard_material_culled_lite.gdshader";
    private const string PropModern = "res://src/Engine/material/lite/modern/standard_material_culled_lite.gdshader";
    private static readonly string TerrainModern = Engine_ShaderVariant.TerrainFlatPath.Replace("/lite/", "/lite/modern/", StringComparison.Ordinal);
    private const string Deriv = "FABLE_LITE_NM_DERIV";
    private const string UpstreamClamp = "max(0.0, min(1.0, combined_ao))";
    private const string LeanSpecular = "spec_occ = min(1.0, combined_ao * combined_ao + 0.15 * combined_ao)";

    private static string File(string resPath, [CallerFilePath] string source = "") =>
        System.IO.File.ReadAllText(Path.GetFullPath(Path.Combine(
            Path.GetDirectoryName(source)!, "../..", resPath["res://".Length..]))).Replace("\r\n", "\n");

    private static string? Include(string resPath)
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

    private static string Lite(string litePath, bool noBakedAo, params string[] extra) =>
        Engine_ShaderCeilingSource.Preprocess(
            Engine_ShaderVariant.WithExtraDefines(
                Engine_ShaderVariant.Compose(File(Engine_ShaderVariant.FullPathOf(litePath)), litePath, noBakedAo, true, true), extra),
            litePath,
            Include);

    /// <summary>The code lines (comments aside) that contain <paramref name="text"/>.</summary>
    private static string[] Lines(string code, string text) => code.Split('\n')
        .Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal))
        .Where(l => l.Contains(text, StringComparison.Ordinal))
        .ToArray();

    /// <summary>Both full and modern lite builds share the single clamp-free AO helpers.</summary>
    [TestCase]
    public void TheLeanLightAoReplacesUpstreamsTwo()
    {
        foreach (string path in new[] { PropModern, TerrainModern })
        {
            string plain = Lite(path, false);
            AssertThat(Lines(plain, UpstreamClamp)).OverrideFailureMessage(path).IsEmpty();
            AssertThat(Lines(plain, LeanSpecular).Length).OverrideFailureMessage(path).IsEqual(1);
            AssertThat(Lines(plain, "float fable_direct_ao_for_light(").Length).OverrideFailureMessage(path).IsEqual(1);
            AssertThat(Lines(plain, "float fable_specular_ao(").Length).OverrideFailureMessage(path).IsEqual(1);
            AssertThat(Lines(plain, "fable_direct_ao_for_light(v_combined_ao, LIGHT_IS_DIRECTIONAL)")).OverrideFailureMessage(path).IsNotEmpty();
        }
    }

    /// <summary>Where baked AO is compiled out the helpers return 1; full shaders also use the unified clamp-free helpers.</summary>
    [TestCase]
    public void WithoutBakedAoOrTheDefineUpstreamsStay()
    {
        foreach (string path in new[] { PropFable, PropModern })
        {
            string noAo = Lite(path, true);
            AssertThat(Lines(noAo, LeanSpecular)).OverrideFailureMessage(path).IsEmpty();
            AssertThat(Lines(noAo, "float fable_specular_ao(").Length).OverrideFailureMessage(path).IsEqual(1);
        }

        foreach (string full in new[] { Engine_ShaderFamily.StandardCulledPath, Engine_ShaderVariant.TerrainFullPath })
        {
            string code = Engine_ShaderCeilingSource.Preprocess(File(full), full, Include);
            AssertThat(code.Contains(LeanSpecular, StringComparison.Ordinal)).OverrideFailureMessage(full).IsTrue();
            AssertThat(Lines(code, UpstreamClamp)).OverrideFailureMessage(full).IsEmpty();
        }
    }

    /// <summary>The fast normal maps' frame sign uses the algebraic cross product dot(dp1perp, dp2) by default.</summary>
    [TestCase]
    public void TheFrameSignTakesTheFramesCrossProduct()
    {
        const string upstream = "dot(NORMAL, cross(dp1, dp2))";
        const string lean = "dot(dp1perp, dp2)";
        string plain = Lite(PropModern, false, Deriv);
        AssertThat(Lines(plain, upstream)).IsEmpty();
        AssertThat(Lines(plain, lean).Length).IsEqual(1);
    }
}
