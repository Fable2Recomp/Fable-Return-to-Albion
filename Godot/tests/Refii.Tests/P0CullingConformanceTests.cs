using System;
using System.IO;
using GdUnit4;
using Refii.Physics;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// Headless conformance tests verifying Stage P0 changes follow <c>refii-culling</c>:
/// no custom frustum cullers in GameEntities, single ApplyNonSkeletonOracleVisibility pass,
/// primary camera routing for spatial/oracle queries, Freeze View FX guard, and cloth cutoff scaling.
/// </summary>
[TestSuite]
public sealed class P0CullingConformanceTests
{
    private static int CountOccurrences(string source, string needle)
    {
        int count = 0;
        int at = 0;
        while ((at = source.IndexOf(needle, at, StringComparison.Ordinal)) >= 0)
        {
            count++;
            at += needle.Length;
        }
        return count;
    }

    [TestCase]
    public void GameEntities_RetiresLegacyFrustumAndFixesO2LoopAndPrimaryCamera()
    {
        string source = RepoSourceHelper.ReadGodotPartials("src/game", "GameEntities");

        AssertThat(source.Contains("Engine_ViewSphere.InsideAll", StringComparison.Ordinal)).IsFalse();
        AssertThat(source.Contains("RigInView(", StringComparison.Ordinal)).IsFalse();
        AssertThat(source.Contains("SphereInViews(", StringComparison.Ordinal)).IsFalse();
        AssertThat(source.Contains("ViewSphereOf(", StringComparison.Ordinal)).IsFalse();
        AssertThat(source.Contains("_rigSeenMs", StringComparison.Ordinal)).IsFalse();

        // ApplyNonSkeletonOracleVisibility must appear only once as a call (after the loop) + once as declaration.
        AssertThat(CountOccurrences(source, "ApplyNonSkeletonOracleVisibility();")).IsEqual(1);

        // ReadPoseViews must use Engine_Views.Primary rather than raw viewport camera.
        int idx = source.IndexOf("private int ReadPoseViews()", StringComparison.Ordinal);
        AssertThat(idx).IsGreaterEqual(0);
        string readPoseViews = source.Substring(idx, Math.Min(400, source.Length - idx));
        AssertThat(readPoseViews.Contains("Engine_Views.Primary(", StringComparison.Ordinal)).IsTrue();

        // Awaiting-rig promotion must release the prior Prop oracle slot and refresh cloth skeleton.
        AssertThat(source.Contains("ReleaseNonSkeletonVisibilitySlot(", StringComparison.Ordinal)).IsTrue();
        AssertThat(source.Contains("Engine_ClothBody.Of(node)?.RefreshSkeleton(node);", StringComparison.Ordinal)).IsTrue();
    }

    [TestCase]
    public void GameFx_GuardsNodeVisibleAgainstFreezeViewFrozenHidden()
    {
        string source = RepoSourceHelper.ReadGodotFile("src/game/GameFx.cs");

        AssertThat(source.Contains("DrawnOwners", StringComparison.Ordinal)).IsFalse();
        AssertThat(source.Contains("FreezeFreeCamActive", StringComparison.Ordinal)).IsTrue();
        AssertThat(source.Contains("IsNodeFrozenHidden(node.GetInstanceId())", StringComparison.Ordinal)).IsTrue();
    }

    [TestCase]
    public void SkyEnvironmentNode_SplitsPrimaryCameraForSpatialAndActiveForPostFx()
    {
        string source = RepoSourceHelper.ReadGodotPartials("src/Engine/level/environment", "Engine_SkyEnvironmentNode");

        AssertThat(source.Contains("Camera3D? primaryCamera = Refii.Core.Engine_Views.Primary(activeCamera);", StringComparison.Ordinal)).IsTrue();
        AssertThat(source.Contains("Engine_GiRefresh.Tick(Environment, primaryCamera, delta);", StringComparison.Ordinal)).IsTrue();
        AssertThat(source.Contains("Engine_DynamicCloudShadows.Sync(this, ref _dynamicCloudShadowCaster,", StringComparison.Ordinal)).IsTrue();
        AssertThat(source.Contains("Engine_PostFxParams.Publish(WithGuestThemes(live ?? _toneMapTheme, live is not null), Theme, _frame, ResolveCamera());", StringComparison.Ordinal)).IsTrue();
    }

    [TestCase]
    public void GameWorld_DisablesStaticEntitiesAtRuntimeWhileLevelViewerKeepsThem()
    {
        string gameWorld = RepoSourceHelper.ReadGodotPartials("src/game", "GameWorld");
        string levelScene = RepoSourceHelper.ReadGodotPartials("src/Engine/level/scene", "Engine_LevelScene");
        string levelViewer = RepoSourceHelper.ReadGodotFile("src/tools/LevelViewer.cs");

        AssertThat(gameWorld.Contains("includeStaticEntities: false", StringComparison.Ordinal)).IsTrue();
        AssertThat(levelScene.Contains("bool includeStaticEntities = true", StringComparison.Ordinal)).IsTrue();
        AssertThat(levelViewer.Contains("BuildLevelNode(string.Empty, LevelName, out string error)", StringComparison.Ordinal)).IsTrue();
    }

    [TestCase]
    public void ClothEffectiveMaxDistance_ScalesDirectlyWithCvarScale()
    {
        AssertThat(Engine_ClothBody.EffectiveMaxDistance(20.0f, 1.0f)).IsEqual(20.0f);
        AssertThat(Engine_ClothBody.EffectiveMaxDistance(20.0f, 0.5f)).IsEqual(10.0f);
        AssertThat(Engine_ClothBody.EffectiveMaxDistance(20.0f, 2.5f)).IsEqual(50.0f);
        AssertThat(Engine_ClothBody.EffectiveMaxDistance(20.0f, 0.0f)).IsEqual(0.0f);
    }
}
