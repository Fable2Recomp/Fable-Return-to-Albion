namespace Refii.Tests.Lighting;

using System;
using System.IO;
using System.Text;
using GdUnit4;
using Refii.Core;
using Refii.Lighting;
using static GdUnit4.Assertions;

/// <summary>
/// Unit tests for <see cref="Engine_PostFxParams.ProbeBinaryForScRgbWcgPatch"/> and
/// <c>hdr_wcg_scrgb</c> mode resolution (<c>auto</c>, <c>true</c>, <c>false</c>).
/// </summary>
[TestSuite]
public sealed class PostFxParamsScRgbTests
{
    private const string PatchedMarker =
        "float _rf=data.output_max_value;color.rgb=clamp(color.rgb,-_rf,_rf); ";

    private const string SourcePatchedMarker =
        "color.rgb = clamp(color.rgb, vec3(-data.output_max_value), vec3(data.output_max_value));";

    private const string StockClampMarker =
        "color.rgb = clamp(color.rgb, vec3(0.0), vec3(data.output_max_value));";

    [TestCase]
    public void ProbeBinaryForScRgbWcgPatch_ClassifiesPatchedAndStockBinariesAccurately()
    {
        AssertThat(Engine_PostFxParams.ProbeBinaryForScRgbWcgPatch(null)).IsFalse();
        AssertThat(Engine_PostFxParams.ProbeBinaryForScRgbWcgPatch(string.Empty)).IsFalse();
        AssertThat(Engine_PostFxParams.ProbeBinaryForScRgbWcgPatch(Path.Combine(TestTemp.Root, "does-not-exist.exe"))).IsFalse();

        string tempRoot = Path.Combine(TestTemp.Root, $"scrgb-probe-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            string patchedBin = Path.Combine(tempRoot, "game-patched.exe");
            File.WriteAllBytes(patchedBin, Encoding.ASCII.GetBytes("HEADER\n" + PatchedMarker + "\nTAIL"));
            AssertThat(Engine_PostFxParams.ProbeBinaryForScRgbWcgPatch(patchedBin)).IsTrue();

            string sourceBin = Path.Combine(tempRoot, "game-0018.so");
            File.WriteAllBytes(sourceBin, Encoding.ASCII.GetBytes("HEADER\n" + SourcePatchedMarker + "\nTAIL"));
            AssertThat(Engine_PostFxParams.ProbeBinaryForScRgbWcgPatch(sourceBin)).IsTrue();

            string stockBin = Path.Combine(tempRoot, "game-stock.exe");
            File.WriteAllBytes(stockBin, Encoding.ASCII.GetBytes("HEADER\n" + StockClampMarker + "\nTAIL"));
            AssertThat(Engine_PostFxParams.ProbeBinaryForScRgbWcgPatch(stockBin)).IsFalse();

            // Mixed binary (one slice still stock) must return false so we never clamp one channel asymmetrically.
            string mixedBin = Path.Combine(tempRoot, "game-mixed.bin");
            File.WriteAllBytes(mixedBin, Encoding.ASCII.GetBytes(PatchedMarker + "\n" + StockClampMarker));
            AssertThat(Engine_PostFxParams.ProbeBinaryForScRgbWcgPatch(mixedBin)).IsFalse();

            // Chunk-boundary straddling patched marker (> 1 MB).
            string straddleBin = Path.Combine(tempRoot, "game-straddle.bin");
            byte[] marker = Encoding.ASCII.GetBytes(PatchedMarker);
            int offset = (1024 * 1024) - 16;
            byte[] data = new byte[offset + marker.Length + 64];
            Buffer.BlockCopy(marker, 0, data, offset, marker.Length);
            File.WriteAllBytes(straddleBin, data);
            AssertThat(Engine_PostFxParams.ProbeBinaryForScRgbWcgPatch(straddleBin)).IsTrue();
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [TestCase]
    public void HdrWcgScRgb_ResolvesAutoTrueAndFalseModesCleanly()
    {
        try
        {
            AssertThat(Engine_RefiiConfig.TrySetGodotCvar("hdr_wcg_scrgb", "true")).IsTrue();
            AssertThat(Engine_PostFxParams.HdrWcgScRgbMode).IsEqual("true");
            AssertThat(Engine_PostFxParams.HdrWcgScRgb).IsTrue();

            AssertThat(Engine_RefiiConfig.TrySetGodotCvar("hdr_wcg_scrgb", "false")).IsTrue();
            AssertThat(Engine_PostFxParams.HdrWcgScRgbMode).IsEqual("false");
            AssertThat(Engine_PostFxParams.HdrWcgScRgb).IsFalse();

            AssertThat(Engine_RefiiConfig.TrySetGodotCvar("hdr_wcg_scrgb", "auto")).IsTrue();
            AssertThat(Engine_PostFxParams.HdrWcgScRgbMode).IsEqual("auto");
            AssertThat(Engine_PostFxParams.HdrWcgScRgb).IsEqual(Engine_PostFxParams.IsBinaryPatchedForScRgbWcg);

            // Explicit test setter override still works.
            Engine_PostFxParams.HdrWcgScRgb = true;
            AssertThat(Engine_PostFxParams.HdrWcgScRgb).IsTrue();
        }
        finally
        {
            Engine_RefiiConfig.TrySetGodotCvar("hdr_wcg_scrgb", "auto");
        }
    }
}
