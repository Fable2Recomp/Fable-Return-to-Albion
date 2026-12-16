namespace Refii.Tests.Level;

using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using GdUnit4;
using Godot;
using static GdUnit4.Assertions;
using Refii.Entities;

[TestSuite]
public class EntityHighlightTests
{
    [TestCase]
    public void TestClampCutoutThresholdTranslucentClampsToHalf()
    {
        // Translucent materials (OpaquePassAlpha = 254.5f / 255.0f ≈ 0.998f) must be clamped
        // to 0.5f so hair and fur card strands are not completely omitted from the highlight.
        AssertThat(Engine_EntityHighlight.ClampCutoutThreshold(254.5f / 255.0f)).IsEqual(0.5f);
        AssertThat(Engine_EntityHighlight.ClampCutoutThreshold(1.0f)).IsEqual(0.5f);
        AssertThat(Engine_EntityHighlight.ClampCutoutThreshold(0.95f)).IsEqual(0.5f);
    }

    [TestCase]
    public void TestClampCutoutThresholdCutoutPreserved()
    {
        // Standard cutout materials below 0.9f retain their authored threshold.
        AssertThat(Engine_EntityHighlight.ClampCutoutThreshold(0.5f)).IsEqual(0.5f);
        AssertThat(Engine_EntityHighlight.ClampCutoutThreshold(0.35f)).IsEqual(0.35f);
        AssertThat(Engine_EntityHighlight.ClampCutoutThreshold(0.1f)).IsEqual(0.1f);
    }

    [TestCase]
    public void TestTryGetAlphaCutoutWithNullMaterialReturnsFalse()
    {
        AssertBool(Engine_EntityHighlight.TryGetAlphaCutout(null, out _, out _)).IsFalse();
    }

    [TestCase]
    public void TestForgetClearsHighlightCachesWithoutError()
    {
        Engine_EntityHighlight.Forget();
        AssertThat(Engine_EntityHighlight.HighlightedThisFrame).IsEqual(0);
    }

    [TestCase]
    public void TestNeedsProxyResyncDetectsSlotLateRigReRigAndMeshSwap()
    {
        // Unchanged steady state requires no resync.
        AssertBool(Engine_EntityHighlight.NeedsProxyResync(
            currentSlot: 1, targetSlot: 1,
            proxyMeshId: 10ul, bodyMeshId: 10ul,
            proxySkeletonId: 20ul, bodySkeletonId: 20ul,
            proxySkinId: 30ul, bodySkinId: 30ul)).IsFalse();

        // Slot transitions require resync.
        AssertBool(Engine_EntityHighlight.NeedsProxyResync(
            currentSlot: 0, targetSlot: 1,
            proxyMeshId: 10ul, bodyMeshId: 10ul,
            proxySkeletonId: 20ul, bodySkeletonId: 20ul,
            proxySkinId: 30ul, bodySkinId: 30ul)).IsTrue();
        AssertBool(Engine_EntityHighlight.NeedsProxyResync(
            currentSlot: 1, targetSlot: 0,
            proxyMeshId: 10ul, bodyMeshId: 10ul,
            proxySkeletonId: 20ul, bodySkeletonId: 20ul,
            proxySkinId: 30ul, bodySkinId: 30ul)).IsTrue();
        AssertBool(Engine_EntityHighlight.NeedsProxyResync(
            currentSlot: 1, targetSlot: 2,
            proxyMeshId: 10ul, bodyMeshId: 10ul,
            proxySkeletonId: 20ul, bodySkeletonId: 20ul,
            proxySkinId: 30ul, bodySkinId: 30ul)).IsTrue();

        // Late-rigging while already highlighted (0 -> rigged skeleton/skin IDs) must resync.
        AssertBool(Engine_EntityHighlight.NeedsProxyResync(
            currentSlot: 1, targetSlot: 1,
            proxyMeshId: 10ul, bodyMeshId: 10ul,
            proxySkeletonId: 0ul, bodySkeletonId: 200ul,
            proxySkinId: 0ul, bodySkinId: 0ul)).IsTrue();
        AssertBool(Engine_EntityHighlight.NeedsProxyResync(
            currentSlot: 1, targetSlot: 1,
            proxyMeshId: 10ul, bodyMeshId: 10ul,
            proxySkeletonId: 200ul, bodySkeletonId: 200ul,
            proxySkinId: 0ul, bodySkinId: 300ul)).IsTrue();

        // Re-rigging replacing skeleton or skin instances must resync.
        AssertBool(Engine_EntityHighlight.NeedsProxyResync(
            currentSlot: 1, targetSlot: 1,
            proxyMeshId: 10ul, bodyMeshId: 10ul,
            proxySkeletonId: 20ul, bodySkeletonId: 21ul,
            proxySkinId: 30ul, bodySkinId: 30ul)).IsTrue();
        AssertBool(Engine_EntityHighlight.NeedsProxyResync(
            currentSlot: 1, targetSlot: 1,
            proxyMeshId: 10ul, bodyMeshId: 10ul,
            proxySkeletonId: 20ul, bodySkeletonId: 20ul,
            proxySkinId: 30ul, bodySkinId: 31ul)).IsTrue();

        // BodyVariant / mesh swap while highlighted must resync.
        AssertBool(Engine_EntityHighlight.NeedsProxyResync(
            currentSlot: 1, targetSlot: 1,
            proxyMeshId: 10ul, bodyMeshId: 11ul,
            proxySkeletonId: 20ul, bodySkeletonId: 20ul,
            proxySkinId: 30ul, bodySkinId: 30ul)).IsTrue();
    }

    private static string RepoFileText(string repoPath, [CallerFilePath] string source = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "../../../..", repoPath))).Replace("\r\n", "\n");

    [TestCase]
    public void TestSelectCompositeDepthUsesNearestCorner()
    {
        AssertThat(Engine_EntityHighlight.SelectCompositeDepth(nearestCornerDepth: 2.25f, centreDepth: 4.5f)).IsEqual(2.25f);
        AssertThat(Engine_EntityHighlight.SelectCompositeDepth(nearestCornerDepth: 8.0f, centreDepth: 3.0f)).IsEqual(8.0f);
    }

    [TestCase]
    public void TestGrowHighlightBoundsAndPadTexels()
    {
        var box = new Aabb(new Vector3(1f, 2f, 3f), new Vector3(2f, 4f, 2f));
        Aabb grown = Engine_EntityHighlight.GrowHighlightBounds(box);
        float margin = Engine_EntityHighlight.HighlightBoundsMargin;

        AssertThat(margin).IsEqual(0.35f);
        AssertThat(grown.Position.IsEqualApprox(box.Position - new Vector3(margin, margin, margin))).IsTrue();
        AssertThat(grown.End.IsEqualApprox(box.End + new Vector3(margin, margin, margin))).IsTrue();
        AssertThat(Engine_EntityHighlight.HighlightPadTexels >= 24f).IsTrue();
    }

    [TestCase]
    public void TestHighlightShaderCurrentFrameOcclusionInvariants()
    {
        string silhouette = RepoFileText("Godot/src/Engine/entities/entity_highlight_silhouette.gdshader");
        AssertThat(silhouette).Contains("-VERTEX.z / 256.0");
        AssertThat(silhouette).Contains("abs(view.w) > 1e-6");

        string prep = RepoFileText("Godot/src/Engine/Lighting/fable_postfx_highlightprep.glsl");
        AssertThat(prep).Contains("binding = 3) uniform sampler2D depth_tex");
        AssertThat(prep).Contains("abs(view_w) > 1e-6");
        AssertThat(prep).Contains("sil_depth <= scene + OcclusionTolerance");

        string composite = RepoFileText("Godot/src/Engine/Lighting/fable_postfx_highlightcomposite.glsl");
        AssertThat(composite).Contains("float test = depths.x;");
        AssertThat(composite).Contains("uint remaining = hit_mask;");
        AssertThat(composite.Contains("uint active")).IsFalse();
        AssertThat(composite.Contains("depths.z > 0.5 ? depths.y : depths.x")).IsFalse();
    }

    [TestCase]
    public void TestAllGlslComputeShadersAvoidReservedKeywords()
    {
        string repoRoot = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(CurrentFilePath())!, "../../.."));
        string srcRoot = Path.Combine(repoRoot, "src");
        string[] reserved =
        {
            "active", "common", "partition", "resource", "fixed", "external",
            "interface", "class", "union", "enum", "typedef", "template", "using", "namespace",
        };
        var declPattern = new Regex(
            @"\b(?:uint|int|float|double|bool|vec[234]|ivec[234]|uvec[234]|mat[234]|mat[234]x[234])\s+("
            + string.Join("|", reserved)
            + @")\b",
            RegexOptions.CultureInvariant);

        foreach (string path in Directory.EnumerateFiles(srcRoot, "*.glsl", SearchOption.AllDirectories))
        {
            string stripped = Regex.Replace(System.IO.File.ReadAllText(path), @"//[^\n]*", string.Empty);
            Match m = declPattern.Match(stripped);
            AssertThat(m.Success)
                .OverrideFailureMessage($"GLSL reserved keyword '{m.Groups[1].Value}' used as identifier in {path}")
                .IsFalse();
        }
    }

    private static string CurrentFilePath([CallerFilePath] string source = "") => source;
}
