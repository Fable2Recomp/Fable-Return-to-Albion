using System;
using System.IO;
using GdUnit4;
using Refii.Core;
using Refii.Host;
using Refii.Lighting;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// Stage P6 regressions covering batch post-ops frame stamping, Modern pose-gate bypass,
/// sun override texture application, Freeze View / View 1 split-screen guards, Classic region
/// cache release, and externalized BVH embedded compute shaders.
/// </summary>
[TestSuite]
public sealed class P6AuditRegressionsTests
{
    [TestCase]
    public void BatchPostOpsStampTests()
    {
        string batchSrc = RepoSourceHelper.ReadGodotFile("src/Engine/animation/Engine_ClipAnimator.Batch.cs");
        string postOpsSrc = RepoSourceHelper.ReadGodotFile("src/Engine/animation/Engine_ClipAnimator.PostOps.cs");

        int unchangedIdx = batchSrc.IndexOf("StatusPostOpsUnchanged", StringComparison.Ordinal);
        int stampIdx = batchSrc.IndexOf("_postOpsFrame = guestFrame;", StringComparison.Ordinal);
        AssertThat(unchangedIdx).IsGreater(0);
        AssertThat(stampIdx).IsGreater(unchangedIdx);
        AssertThat(postOpsSrc.Contains("guestFrame != _postOpsFrame", StringComparison.Ordinal)).IsTrue();
    }

    [TestCase]
    public void ModernPoseGateVisibilityTests()
    {
        string entitiesSrc = RepoSourceHelper.ReadGodotPartials("src/game", "GameEntities");
        AssertThat(entitiesSrc.Contains("rec.CachedPoseGate = 2;", StringComparison.Ordinal)).IsTrue();
        AssertThat(entitiesSrc.Contains("if (rec.CachedPoseGate == 0) return false;", StringComparison.Ordinal)).IsTrue();
        AssertThat(entitiesSrc.Contains("!Refii.Core.Engine_RendererMode.ClassicActive && (inView || principal)", StringComparison.Ordinal)).IsTrue();
    }

    [TestCase]
    public void SunOverrideTextureTests()
    {
        string envSrc = RepoSourceHelper.ReadGodotPartials("src/Engine/level/environment", "Engine_EnvironmentTheme");
        int applyIdx = envSrc.IndexOf("private bool ApplySunRecord(", StringComparison.Ordinal);
        AssertThat(applyIdx).IsGreater(0);

        int nextMethod = envSrc.IndexOf("private bool Apply", applyIdx + 30, StringComparison.Ordinal);
        string body = nextMethod > applyIdx ? envSrc[applyIdx..nextMethod] : envSrc[applyIdx..];
        AssertThat(body.Contains("EnvHash.DiscTexture", StringComparison.Ordinal)).IsTrue();
        AssertThat(body.Contains("EnvHash.SunBeamsTexture", StringComparison.Ordinal)).IsTrue();
        AssertThat(body.Contains("EnvHash.GlareTexture", StringComparison.Ordinal)).IsTrue();
        AssertThat(body.Contains("!overridesOnly", StringComparison.Ordinal)).IsFalse();
    }

    [TestCase]
    public void FreezeViewAndSplitScreenTests()
    {
        string skySrc = RepoSourceHelper.ReadGodotPartials("src/Engine/level/environment", "Engine_SkyEnvironmentNode");
        AssertThat(skySrc.Contains("Camera3D? primaryCamera = Refii.Core.Engine_Views.Primary(activeCamera);", StringComparison.Ordinal)).IsTrue();

        string appearanceSrc = RepoSourceHelper.ReadGodotFile("src/Engine/entities/Engine_EntityAppearance.cs");
        AssertThat(appearanceSrc.Contains("IsNodeFrozenHidden(node.GetInstanceId())", StringComparison.Ordinal)).IsTrue();

        string placedLightsSrc = RepoSourceHelper.ReadGodotFile("src/Engine/material/Engine_ClassicPlacedLights.cs");
        AssertThat(placedLightsSrc.Contains("Engine_VisibilityOracle.GetViewPlanes(0)", StringComparison.Ordinal)).IsTrue();
        AssertThat(placedLightsSrc.Contains("Engine_VisibilityOracle.GetViewPlanes(1)", StringComparison.Ordinal)).IsTrue();
        AssertThat(placedLightsSrc.Contains("!inView0 && !inView1", StringComparison.Ordinal)).IsTrue();
    }

    [TestCase]
    public void ClassicCacheReleaseTests()
    {
        string cachesSrc = RepoSourceHelper.ReadGodotFile("src/Engine/core/Engine_LevelCaches.cs");
        AssertThat(cachesSrc.Contains("Engine_ClassicMaterial.ClearRegionCaches();", StringComparison.Ordinal)).IsTrue();
        AssertThat(cachesSrc.Contains("Engine_ClassicDisplacement.ClearRegionCaches();", StringComparison.Ordinal)).IsTrue();
        AssertThat(cachesSrc.Contains("Engine_ClassicTransfer.ClearRegionCaches();", StringComparison.Ordinal)).IsTrue();
        AssertThat(cachesSrc.Contains("Engine_ClassicLitInstances.ClearRegionCaches();", StringComparison.Ordinal)).IsTrue();
        AssertThat(cachesSrc.Contains("Engine_ClassicRoofs.ClearRegionCaches();", StringComparison.Ordinal)).IsTrue();
        AssertThat(cachesSrc.Contains("Engine_ClassicWater.ClearRegionCaches();", StringComparison.Ordinal)).IsTrue();

        // Embedded .glsl BVH shaders load cleanly at runtime.
        string[] sources =
        {
            Engine_GpuBvhBaker.ShadowAtlasShaderSource,
            Engine_GpuBvhBaker.GroundAoShaderSource,
            Engine_GpuBvhBaker.GroundAoFilterShaderSource,
        };
        foreach (string src in sources)
        {
            AssertThat(src.StartsWith("#version 450", StringComparison.Ordinal)).IsTrue();
            AssertThat(src.Contains("void main()", StringComparison.Ordinal)).IsTrue();
        }
    }

    [TestCase]
    public void TitleLegacyBridgeStartupWiringTests()
    {
        Engine_Title previous = Engine_Title.Active;
        try
        {
            HostBridge.LegacyBridge = null;
            Engine_Title.Active = Engine_Title.Fable2;
            AssertThat(HostBridge.LegacyBridge).IsNotNull();

            Engine_Title.Active = Engine_Title.Fable3;
            AssertThat(HostBridge.LegacyBridge).IsNull();

            Engine_Title.Active = Engine_Title.Fable2;
            AssertThat(HostBridge.LegacyBridge).IsNotNull();
        }
        finally
        {
            HostBridge.LegacyBridge = null;
            Engine_Title.Active = previous;
            Engine_TitleGame.EnsureInstalled();
        }

        string windowSrc = RepoSourceHelper.ReadGodotFile("src/game/GameWindow.cs");
        string sessionSrc = RepoSourceHelper.ReadGodotFile("src/game/GameSession.cs");
        string metricsSrc = RepoSourceHelper.ReadGodotFile("src/game/GameDebugServer.Metrics.cs");

        AssertThat(windowSrc.Contains("Engine_TitleGame.EnsureInstalled();", StringComparison.Ordinal)).IsTrue();
        AssertThat(sessionSrc.Contains("EnsureInstalled();", StringComparison.Ordinal)).IsTrue();
        AssertThat(metricsSrc.Contains("!string.IsNullOrEmpty(region.Name)", StringComparison.Ordinal)).IsTrue();
    }
}
