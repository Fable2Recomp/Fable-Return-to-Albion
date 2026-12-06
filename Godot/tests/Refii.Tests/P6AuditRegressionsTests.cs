using System;
using System.IO;
using GdUnit4;
using Refii.Core;
using Refii.Game;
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

    [TestCase]
    public void PlayerRegistrationAndAudioClockGatingTests()
    {
        AssertThat(GameWindow.ShouldRequestPlayerRegistration(
            worldGate: true, isInGame: true, hasLoadingScreen: false, blocksLevelLoad: false,
            registeredPlayers: 0, guiUpdateEnabled: 1)).IsTrue();
        AssertThat(GameWindow.ShouldRequestPlayerRegistration(
            worldGate: true, isInGame: true, hasLoadingScreen: true, blocksLevelLoad: false,
            registeredPlayers: 0, guiUpdateEnabled: 1)).IsFalse();
        AssertThat(GameWindow.ShouldRequestPlayerRegistration(
            worldGate: true, isInGame: true, hasLoadingScreen: false, blocksLevelLoad: true,
            registeredPlayers: 0, guiUpdateEnabled: 1)).IsFalse();
        AssertThat(GameWindow.ShouldRequestPlayerRegistration(
            worldGate: false, isInGame: true, hasLoadingScreen: false, blocksLevelLoad: false,
            registeredPlayers: 0, guiUpdateEnabled: 1)).IsFalse();
        AssertThat(GameWindow.ShouldRequestPlayerRegistration(
            worldGate: true, isInGame: false, hasLoadingScreen: false, blocksLevelLoad: false,
            registeredPlayers: 0, guiUpdateEnabled: 1)).IsFalse();
        AssertThat(GameWindow.ShouldRequestPlayerRegistration(
            worldGate: true, isInGame: true, hasLoadingScreen: false, blocksLevelLoad: false,
            registeredPlayers: 1, guiUpdateEnabled: 1)).IsFalse();
        AssertThat(GameWindow.ShouldRequestPlayerRegistration(
            worldGate: true, isInGame: true, hasLoadingScreen: false, blocksLevelLoad: false,
            registeredPlayers: 0, guiUpdateEnabled: 0)).IsFalse();

        string windowSrc = RepoSourceHelper.ReadGodotFile("src/game/GameWindow.cs");
        AssertThat(windowSrc.Contains("ShouldRequestPlayerRegistration(", StringComparison.Ordinal)).IsTrue();
        AssertThat(windowSrc.Contains("loading is not null, fence.BlocksLevelLoad", StringComparison.Ordinal)).IsTrue();

        AssertThat(GameAudio.ShouldAdvanceHealthClock(isGuestUp: false)).IsFalse();
        AssertThat(GameAudio.ShouldAdvanceHealthClock(isGuestUp: true)).IsTrue();

        string audioSrc = RepoSourceHelper.ReadGodotFile("src/game/GameAudio.cs");
        AssertThat(audioSrc.Contains("ShouldAdvanceHealthClock(HostBridge.IsGuestUp)", StringComparison.Ordinal)).IsTrue();
    }

    [TestCase]
    public void TransientImageRetirementRegressionTests()
    {
        Refii.Textures.Engine_TextureUpload.RetireTransientImage(null);

        string[] uploadFiles =
        {
            "src/Engine/tex/Engine_TextureUpload.cs",
            "src/Engine/tex/Engine_BnkTextureLoader.cs",
            "src/Engine/tex/Engine_CompositeCache.cs",
            "src/Engine/ui/Engine_BitmapFontTexture.cs",
            "src/Engine/ui/Engine_HudWorldSprites.cs",
            "src/Engine/fx/FableFx.cs",
            "src/Engine/level/environment/Engine_AtmosphereExtinctionLut.cs",
            "src/Engine/level/terrain/Engine_EhfPages.cs",
            "src/Engine/level/terrain/Engine_TerrainSplatMaterial.cs",
            "src/Titles/Fable2/game/GameUiHudOverrides.cs",
            "src/Titles/Fable2/pubgames/swf/Engine_SwfAssets.cs",
        };
        foreach (string file in uploadFiles)
        {
            string src = RepoSourceHelper.ReadGodotFile(file);
            AssertThat(src.Contains("RetireTransientImage(", StringComparison.Ordinal)).IsTrue();
        }
    }

    [TestCase]
    public void NativeRebuildPartsAndFrontEndVtableRegressionTests()
    {
        string f2Morph = RepoSourceHelper.ReadRepoFile("Fable2/src/vfs/src/hooks/texture_layers.cpp");
        int f2Fn = f2Morph.IndexOf("REX_EXTERN(rex_lhGraphicAppearanceMorph_RebuildParts)", StringComparison.Ordinal);
        int f2Save = f2Morph.IndexOf("const uint32_t morph_arg = ctx.r3.u32;", f2Fn, StringComparison.Ordinal);
        int f2Call = f2Morph.IndexOf("__imp__rex_lhGraphicAppearanceMorph_RebuildParts(ctx, base);", f2Fn, StringComparison.Ordinal);
        AssertThat(f2Fn).IsGreaterEqual(0);
        AssertThat(f2Save).IsGreater(f2Fn);
        AssertThat(f2Call).IsGreater(f2Save);
        AssertThat(f2Morph.IndexOf("(morph_arg & 3u) == 0u", f2Call, StringComparison.Ordinal)).IsGreater(f2Call);

        string f3Morph = RepoSourceHelper.ReadRepoFile("Fable3/src/hooks/src/appearance_hooks.cpp");
        int f3Fn = f3Morph.IndexOf("REX_EXTERN(rex_GraphicAppearanceMorph_RebuildParts)", StringComparison.Ordinal);
        int f3Save = f3Morph.IndexOf("const uint32_t morph_arg = ctx.r3.u32;", f3Fn, StringComparison.Ordinal);
        int f3Call = f3Morph.IndexOf("__imp__rex_GraphicAppearanceMorph_RebuildParts(ctx, base);", f3Fn, StringComparison.Ordinal);
        AssertThat(f3Fn).IsGreaterEqual(0);
        AssertThat(f3Save).IsGreater(f3Fn);
        AssertThat(f3Call).IsGreater(f3Save);
        AssertThat(f3Morph.IndexOf("(morph_arg & 3u) == 0u", f3Call, StringComparison.Ordinal)).IsGreater(f3Call);

        string snapshotSrc = RepoSourceHelper.ReadRepoFile("src/runtime/include/core/appearance_snapshot.h");
        AssertThat(snapshotSrc.Contains("PlausibleAppearancePtr", StringComparison.Ordinal)).IsTrue();
        AssertThat(snapshotSrc.Contains("(address & 3u) == 0u", StringComparison.Ordinal)).IsTrue();

        string feSrc = RepoSourceHelper.ReadRepoFile("Fable2/src/hostbridge/src/frontend_feed.cpp");
        int presFn = feSrc.IndexOf("RefiiHostFrontEndPresentation(void)", StringComparison.Ordinal);
        int getFn = feSrc.IndexOf("RefiiHostGetFrontEnd(uint32_t* out)", StringComparison.Ordinal);
        AssertThat(presFn).IsGreaterEqual(0);
        AssertThat(getFn).IsGreater(presFn);
        AssertThat(feSrc.IndexOf("0x820A924Cu", presFn, StringComparison.Ordinal)).IsLess(feSrc.IndexOf("gui + 188u", presFn, StringComparison.Ordinal));
        AssertThat(feSrc.IndexOf("0x820A924Cu", getFn, StringComparison.Ordinal)).IsLess(feSrc.IndexOf("gui + 180u", getFn, StringComparison.Ordinal));
    }

    [TestCase]
    public void PoseDeltasBatchLockAndPhysicsPlacementRegressionTests()
    {
        string animFeedSrc = RepoSourceHelper.ReadRepoFile("Fable2/src/hostbridge/src/anim_feed.cpp");
        int poseDeltasFn = animFeedSrc.IndexOf("RefiiHostGetPoseDeltas(", StringComparison.Ordinal);
        AssertThat(poseDeltasFn).IsGreater(0);
        int poseDeltasEnd = animFeedSrc.IndexOf("Fable2SkeletonKey(", poseDeltasFn, StringComparison.Ordinal);
        string poseDeltasBody = poseDeltasEnd > poseDeltasFn ? animFeedSrc[poseDeltasFn..poseDeltasEnd] : animFeedSrc[poseDeltasFn..];
        AssertThat(poseDeltasBody.Contains("cache.GetFacialBonesUnlocked(", StringComparison.Ordinal)).IsTrue();
        AssertThat(poseDeltasBody.Contains("cache.GetFacialBones(", StringComparison.Ordinal)).IsFalse();

        int physFn = animFeedSrc.IndexOf("EntityPhysicsOwnsPose(", StringComparison.Ordinal);
        AssertThat(physFn).IsGreater(0);
        int physEnd = animFeedSrc.IndexOf("EntityLinkedAnimLeaf(", physFn, StringComparison.Ordinal);
        string physBody = physEnd > physFn ? animFeedSrc[physFn..physEnd] : animFeedSrc[physFn..];
        AssertThat(physBody.Contains("0x80630020u", StringComparison.Ordinal)).IsTrue();
        AssertThat(physBody.Contains("0x4E800020u", StringComparison.Ordinal)).IsTrue();

        Refii.Textures.Engine_TextureUpload.PinUploadedImage(null);
        string uploadSrc = RepoSourceHelper.ReadGodotFile("src/Engine/tex/Engine_TextureUpload.cs");
        AssertThat(uploadSrc.Contains("PinUploadedImage(", StringComparison.Ordinal)).IsTrue();

        foreach (string file in new[]
        {
            "src/Engine/level/environment/Engine_Clouds.cs",
            "src/Engine/Lighting/Engine_LevelShadowMaps.cs",
            "src/Engine/level/terrain/Engine_TerrainSplatMaterial.cs",
            "src/Engine/tex/Engine_TexImage.cs",
            "src/Engine/ui/Engine_UiKeyGlyphs.cs",
        })
        {
            string src = RepoSourceHelper.ReadGodotFile(file);
            AssertThat(src.Contains("RetireTransientImage(", StringComparison.Ordinal)).IsTrue();
        }
    }
}
