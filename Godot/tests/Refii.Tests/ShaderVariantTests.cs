using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using GdUnit4;
using Refii.Models;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>The mobile lite shader set: its policy, and that every build matches the shader it stands for.</summary>
[TestSuite]
public sealed class ShaderVariantTests
{
    private static string FileText(string resPath, [CallerFilePath] string source = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(
            Path.GetDirectoryName(source)!, "../..", resPath["res://".Length..]))).Replace("\r\n", "\n");

    /// <summary>A shader's text: the file, or a lite build made from its full shader's file.</summary>
    private static string Source(string resPath) => Engine_ShaderVariant.IsBuild(resPath)
        ? Engine_ShaderVariant.Compose(FileText(Engine_ShaderVariant.FullPathOf(resPath)), resPath)
        : FileText(resPath);

    private static string Line(string code, string prefix) =>
        code.Split('\n').FirstOrDefault(l => l.StartsWith(prefix, StringComparison.Ordinal)) ?? string.Empty;

    /// <summary>Only the lite spellings select a lite mode; everything else is the full set.</summary>
    [TestCase]
    public void ParsesTheKey()
    {
        AssertThat(Engine_ShaderVariant.Parse("lite")).IsEqual(Engine_ShaderVariant.Mode.Lite);
        AssertThat(Engine_ShaderVariant.Parse("\"LITE_FLAT\"")).IsEqual(Engine_ShaderVariant.Mode.LiteFlat);
        AssertThat(Engine_ShaderVariant.Parse("ultra_low")).IsEqual(Engine_ShaderVariant.Mode.UltraLow);
        AssertThat(Engine_ShaderVariant.Parse("ULTRALOW")).IsEqual(Engine_ShaderVariant.Mode.UltraLow);
        AssertThat(Engine_ShaderVariant.Parse("full")).IsEqual(Engine_ShaderVariant.Mode.Full);
        AssertThat(Engine_ShaderVariant.Parse("fast")).IsEqual(Engine_ShaderVariant.Mode.Full);
    }

    [TestCase]
    public void ExtraDefinesKeepOnlyNames()
    {
        AssertThat(Engine_ShaderVariant.ParseDefines("\"FABLE_LITE_NO_SPEC, FABLE_X2,FABLE_LITE_NO_SPEC\""))
            .ContainsExactly("FABLE_LITE_NO_SPEC", "FABLE_X2");
        AssertThat(Engine_ShaderVariant.ParseDefines("lower, X Y, #define A, 9A")).IsEmpty();
        AssertThat(Engine_ShaderVariant.ParseDefines("")).IsEmpty();
    }

    [TestCase]
    public void ExtraDefinesSkipNamesTheBuildAlreadyDefines()
    {
        const string code = "shader_type spatial;\n#define FABLE_LITE_NO_SPEC\n#include \"res://body.gdshaderinc\"\n";
        string composed = Engine_ShaderVariant.WithExtraDefines(code, new[] { "FABLE_LITE_NO_SPEC", "FABLE_LITE_NO_SPEC_X" });
        AssertThat(composed.Split("#define FABLE_LITE_NO_SPEC\n").Length - 1).IsEqual(1);
        AssertThat(composed).Contains("#define FABLE_LITE_NO_SPEC_X\n#include");
    }

    /// <summary>Lite/UltraLow are accepted on any platform when the effects they drop are off, and
    /// refused wherever dynamic weather or cloud shadows would make dropped code visible.</summary>
    [TestCase]
    public void RefusesWhereTheDroppedCodeShows()
    {
        foreach (var mode in new[] { Engine_ShaderVariant.Mode.Lite, Engine_ShaderVariant.Mode.LiteFlat, Engine_ShaderVariant.Mode.UltraLow })
        {
            AssertThat(Engine_ShaderVariant.Decide(mode, false, false, out string why)).IsEqual(mode);
            AssertThat(why).IsEmpty();
            AssertThat(Engine_ShaderVariant.Decide(mode, true, false, out _)).IsEqual(Engine_ShaderVariant.Mode.Full);
            AssertThat(Engine_ShaderVariant.Decide(mode, false, true, out _)).IsEqual(Engine_ShaderVariant.Mode.Full);
        }
    }

    [TestCase]
    public void UltraLowTerrainLeverDefaults()
    {
        var empty = new System.Collections.Generic.Dictionary<string, string>();
        var defaults = Engine_ShaderSpecialisation.ReadTerrainLevers(empty);
        AssertThat(defaults.MaxLayers).IsEqual(0);
        AssertThat(defaults.MinWeight).IsEqual(0.0);
        AssertThat(defaults.CliffSharpness).IsEqual(0.0);
        AssertThat(defaults.Trilinear).IsFalse();
        AssertThat(defaults.VertexFog).IsFalse();

        var ultra = Engine_ShaderSpecialisation.ReadTerrainLevers(empty, ultraLow: true);
        AssertThat(ultra.BitLoop).IsTrue();
        AssertThat(ultra.MaxLayers).IsEqual(2);
        AssertThat(ultra.MinWeight).IsGreater(0.0);
        AssertThat(ultra.CliffSharpness).IsGreater(0.0);
        AssertThat(ultra.Trilinear).IsTrue();
        AssertThat(ultra.VertexFog).IsTrue();
    }

    /// <summary>A render mode is fixed per file: each lite build must state its source's exactly,
    /// and compile the body that source includes.</summary>
    [TestCase]
    public void EveryBuildMatchesItsSource()
    {
        int checkedCount = 0;
        foreach (string lite in Engine_ShaderVariant.AllVariantPaths)
        {
            string full = Engine_ShaderVariant.FullPathOf(lite);
            AssertThat(full).IsNotEqual(lite);
            string liteCode = Source(lite);
            string fullCode = Source(full);
            AssertThat(Line(liteCode, "render_mode")).IsEqual(Line(fullCode, "render_mode"));
            AssertThat(Line(liteCode, "#include")).IsEqual(Line(fullCode, "#include"));
            foreach (string define in new[] { "#define FABLE_SOLID", "#define FABLE_TRANSLUCENT", "#define FABLE_TREE_WIND", "#define FABLE_WIND" })
            {
                AssertThat(liteCode.Contains(define, StringComparison.Ordinal)).IsEqual(fullCode.Contains(define, StringComparison.Ordinal));
            }

            AssertThat(liteCode.Contains("#define FABLE_LITE", StringComparison.Ordinal) ||
                liteCode.Contains("#define FABLE_TERRAIN_PAGE", StringComparison.Ordinal)).IsTrue();

            // The bake drop belongs to the modern set alone: under the fable model it is the light.
            AssertThat(liteCode.Contains("#define FABLE_LITE_MODERN", StringComparison.Ordinal))
                .IsEqual(lite.Contains("/lite/modern/", StringComparison.Ordinal));
            checkedCount++;
        }

        AssertThat(checkedCount).IsEqual(36);
    }
}
