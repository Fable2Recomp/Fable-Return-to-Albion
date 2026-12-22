using System;
using System.Linq;
using System.IO;
using System.Runtime.InteropServices;
using GdUnit4;
using Refii.Host;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// Stage P5.2 &amp; P5.3 native DRY, ABI surface, completion-thread retirement, modular split,
/// lock-free seqlock, and zero-alloc runtime conformance tests.
/// </summary>
[TestSuite]
public sealed class P5NativeDryAndAbiSurfaceTests
{
    [TestCase]
    public void Abi255HeaderSizes_AndDeletedDuplicateCppFiles_AreEnforced()
    {
        AssertThat(HostBridge.ExpectedAbiVersion).IsGreaterEqual(287);
        AssertThat(Marshal.SizeOf<HostBridge.EntityFrameHeader>()).IsEqual(40);

        string root = RepoSourceHelper.RepoRoot;
        foreach (string deletedRel in new[]
        {
            "Fable2/src/vfs/src/core/bink_frame_state.cpp",
            "Fable2/src/vfs/src/core/stated_fx_state.cpp",
            "Fable3/src/hostbridge/src/cloth_feed.cpp",
            "Fable3/src/hostbridge/src/headless_feed.cpp",
        })
        {
            AssertThat(File.Exists(Path.Combine(root, deletedRel)))
                .OverrideFailureMessage($"Expected deleted duplicate file: {deletedRel}").IsFalse();
        }
    }

    [TestCase]
    public void HoistedExports_ModularSplits_AndTitleBridges_ExistCleanly()
    {
        string hostcoreDir = Path.Combine(RepoSourceHelper.RepoRoot, "src", "hostcore", "src");
        string exportsSrc = string.Join("\n",
            Directory.EnumerateFiles(hostcoreDir, "*.cpp").Select(File.ReadAllText));
        foreach (string hoisted in new[]
        {
            "RefiiHostTakeToldStatements",
            "RefiiHostTakeToldTexts",
            "RefiiHostToldHeadlessFile",
            "RefiiHostToldHeadlessElement",
            "RefiiHostGetDrunkState",
            "RefiiHostSetWorldBuildPending",
            "RefiiHostNoteWorldLook",
            "RefiiHostGetWorldSprites",
            "RefiiHostGetHudPulsers",
            "RefiiHostGetCollectedKeys",
            "RefiiHostGetDebugCallResult",
            "RefiiHostGetStatedFx",
            "RefiiHostGetStatedFxCount",
        })
        {
            AssertThat(exportsSrc.Contains(hoisted, StringComparison.Ordinal))
                .OverrideFailureMessage($"host_exports.cpp missing hoisted export {hoisted}").IsTrue();
        }

        string root = RepoSourceHelper.RepoRoot;
        foreach (string f2Feed in new[]
        {
            "host_bridge.cpp", "entity_feed.cpp", "anim_feed.cpp", "classic_feed.cpp",
            "world_feed.cpp", "lighting_feed.cpp", "level_feed.cpp", "hud_feed.cpp",
            "menu_ui_feed.cpp", "coop_feed.cpp", "fable2_bridge_internal.h",
        })
        {
            AssertThat(File.Exists(Path.Combine(root, "Fable2", "src", "hostbridge", "src", f2Feed)))
                .OverrideFailureMessage($"Missing split F2 file {f2Feed}").IsTrue();
        }

        foreach (string csSplit in new[]
        {
            "HostBridge.cs", "HostBridge.Entities.cs", "HostBridge.Anim.cs", "HostBridge.World.cs",
            "HostBridge.LightingAndFx.cs", "HostBridge.AudioAndInput.cs", "HostBridge.UiAndHud.cs", "HostBridge.ModsAndNet.cs",
        })
        {
            AssertThat(File.Exists(Path.Combine(root, "Godot", "src", "host", csSplit)))
                .OverrideFailureMessage($"Missing split C# file {csSplit}").IsTrue();
        }

        AssertThat(File.Exists(Path.Combine(root, "Godot", "src", "Titles", "Fable2", "host", "Fable2Bridge.Ui.cs"))).IsTrue();
        AssertThat(File.Exists(Path.Combine(root, "Godot", "src", "Titles", "Fable3", "host", "Fable3Bridge.cs"))).IsTrue();
    }

    [TestCase]
    public void F2CompletionThreadRetired_X86GuardedCopyAndSeqlockedReadersPresent()
    {
        string f2Boot = string.Concat(
            RepoSourceHelper.ReadRepoFile("Fable2/src/vfs/src/hooks/boot_lifecycle.cpp"),
            "\n",
            RepoSourceHelper.ReadRepoFile("Fable2/src/vfs/src/hooks/present_pacing.cpp"),
            "\n",
            RepoSourceHelper.ReadRepoFile("Fable2/src/vfs/src/hooks/render_suppression_hooks.cpp"));
        string sharedNoGpu = RepoSourceHelper.ReadRepoFile("src/payload/src/core/d3d_no_gpu.cpp");
        AssertThat(sharedNoGpu.Contains("REX_EXTERN(rex_D3DDevice_InsertCallback)", StringComparison.Ordinal)).IsTrue();
        AssertThat(f2Boot.Contains("g_completion_thread", StringComparison.Ordinal)).IsFalse();
        AssertThat(f2Boot.Contains("g_arm_watcher", StringComparison.Ordinal)).IsFalse();

        string guestAccess = RepoSourceHelper.ReadRepoFile("src/hostcore/src/guest_access.cpp");
        string crashHandlers = RepoSourceHelper.ReadRepoFile("src/hostcore/src/crash_handlers.cpp");
        AssertThat(guestAccess.Contains("refii_guarded_copy", StringComparison.Ordinal)).IsTrue();
        AssertThat(guestAccess.Contains("refii_guarded_copy_fault", StringComparison.Ordinal)).IsTrue();
        AssertThat(crashHandlers.Contains("FixupGuardedCopy", StringComparison.Ordinal)).IsTrue();

        string statedView = RepoSourceHelper.ReadRepoFile("src/runtime/src/core/stated_view.cpp");
        string mouseLook = RepoSourceHelper.ReadRepoFile("src/runtime/src/core/mouse_look_state.cpp");
        string modValues = RepoSourceHelper.ReadRepoFile("src/runtime/src/core/mod_values.cpp");
        string playerState = RepoSourceHelper.ReadRepoFile("src/runtime/src/core/player_state.cpp");
        string modBus = RepoSourceHelper.ReadRepoFile("src/payload/src/core/mod_bus.cpp");
        AssertThat(statedView.Contains("std::atomic<uint32_t>", StringComparison.Ordinal)).IsTrue();
        AssertThat(mouseLook.Contains("PublishSnapshotLocked", StringComparison.Ordinal)).IsTrue();
        AssertThat(modValues.Contains("std::equal_to<>", StringComparison.Ordinal)).IsTrue();
        AssertThat(playerState.Contains("std::from_chars", StringComparison.Ordinal)).IsTrue();
        AssertThat(modBus.Contains("g_subscribed_kinds", StringComparison.Ordinal)).IsTrue();
    }
}
