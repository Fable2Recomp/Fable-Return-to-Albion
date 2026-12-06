using System;
using GdUnit4;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// Stage P5.0 conformance tests verifying Modern-mode guest CPU suppression across shared C++
/// runtime (`stated_world.cpp`, `audio_state.cpp`), single-lock static-world walk gating,
/// Bink software decode skip (`rex_ExpandBink`), and Disc + TU hook registration parity.
/// </summary>
[TestSuite]
public sealed class P5ModernGuestSuppressionTests
{
    [TestCase]
    public void SharedStatedWorldAndAudioState_SuppressDuplicateModernBookkeeping()
    {
        string statedWorld = RepoSourceHelper.ReadRepoFile("src/runtime/src/core/stated_world.cpp");
        AssertThat(statedWorld.Contains("refii_bridge_is_classic_renderer() == 0", StringComparison.Ordinal)).IsTrue();
        AssertThat(statedWorld.Contains("refii_bridge_fx_ev_scale", StringComparison.Ordinal)).IsTrue();

        string audioState = RepoSourceHelper.ReadRepoFile("src/runtime/src/core/audio_state.cpp");
        AssertThat(audioState.Contains("refii_bridge_voice_capture_needed", StringComparison.Ordinal)).IsTrue();

        string xaudio = RepoSourceHelper.ReadRepoFile("Fable2/src/vfs/src/hooks/xaudio_voices.cpp");
        AssertThat(xaudio.Contains("refii_bridge_voice_capture_needed() == 0", StringComparison.Ordinal)).IsTrue();
    }

    [TestCase]
    public void EntityWalkHeaders_UsePublishGuestStepAndPrecheck()
    {
        string f2Walk = RepoSourceHelper.ReadRepoFile("Fable2/src/vfs/include/core/fable2_entity_walk.h");
        string f3Walk = RepoSourceHelper.ReadRepoFile("Fable3/src/vfs/include/core/fable3_entity_walk.h");
        AssertThat(f2Walk.Contains("PublishGuestStep(", StringComparison.Ordinal)).IsTrue();
        AssertThat(f3Walk.Contains("PublishGuestStep(", StringComparison.Ordinal)).IsTrue();
    }

    [TestCase]
    public void Fable2AndFable3ModernSuppressionAndBinkHooks_RegisteredAcrossAllFourTomls()
    {
        string f2Disc = RepoSourceHelper.ReadRepoFile("Fable2/versions/Fable2/refii_config.toml");
        string f2Tu1 = RepoSourceHelper.ReadRepoFile("Fable2/versions/Fable2TU1/refii_config.toml");
        string f3Disc = RepoSourceHelper.ReadRepoFile("Fable3/versions/Fable3/refiii_config.toml");
        string f3Tu3 = RepoSourceHelper.ReadRepoFile("Fable3/versions/Fable3TU3/refiii_config.toml");

        foreach (string f2Hook in new[]
        {
            "rex_lhClothSim_FrameDispatch",
            "rex_lhSkinning_BuildGpuPalette",
            "rex_lhSkeleton_FoldAndPublishPose",
            "rex_TtPhysics_Update",
            "rex_ExpandBink",
        })
        {
            AssertThat(f2Disc.Contains(f2Hook, StringComparison.Ordinal))
                .OverrideFailureMessage($"F2 Disc missing {f2Hook}").IsTrue();
            AssertThat(f2Tu1.Contains(f2Hook, StringComparison.Ordinal))
                .OverrideFailureMessage($"F2 TU1 missing {f2Hook}").IsTrue();
        }

        foreach (string f3Hook in new[]
        {
            "rex_DrawScene",
            "rex_Scene_UpdateTag34Fades",
            "rex_Scene_CollectLightsAndVis",
            "rex_Scene_PrepareWorldPasses",
            "rex_lhClothSim_FrameDispatch",
            "rex_lhSkeleton_PublishPose",
            "rex_ParticleEmitter_WriteStream",
            "rex_ParticleEmitter_Submit",
            "rex_ExpandBink",
        })
        {
            AssertThat(f3Disc.Contains(f3Hook, StringComparison.Ordinal))
                .OverrideFailureMessage($"F3 Disc missing {f3Hook}").IsTrue();
            AssertThat(f3Tu3.Contains(f3Hook, StringComparison.Ordinal))
                .OverrideFailureMessage($"F3 TU3 missing {f3Hook}").IsTrue();
        }

        string f2Hooks = RepoSourceHelper.ReadRepoFile("Fable2/src/vfs/src/hooks/anim_cloth_hooks.cpp");
        AssertThat(f2Hooks.Contains("ShouldFoldPoseInModern", StringComparison.Ordinal)).IsTrue();
        AssertThat(f2Hooks.Contains("REX_EXTERN(rex_TtPhysics_Update)", StringComparison.Ordinal)).IsTrue();

        string f3Hooks = RepoSourceHelper.ReadRepoFile("Fable3/src/hooks/src/anim_cloth_hooks.cpp");
        string sharedCloth = RepoSourceHelper.ReadRepoFile("src/payload/src/core/cloth_hooks.cpp");
        AssertThat(f3Hooks.Contains("ShouldPublishPoseInModern", StringComparison.Ordinal)).IsTrue();
        AssertThat(sharedCloth.Contains("REX_EXTERN(rex_lhClothSim_FrameDispatch)", StringComparison.Ordinal)).IsTrue();

        string f3WorldHooks = RepoSourceHelper.ReadRepoFile("Fable3/src/hooks/src/world_hooks.cpp");
        AssertThat(f3WorldHooks.Contains("REX_EXTERN(rex_DrawScene)", StringComparison.Ordinal)).IsTrue();
    }
}
