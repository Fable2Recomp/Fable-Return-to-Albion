namespace Refii.Tests;

using System;
using System.Collections.Generic;
using GdUnit4;
using Godot;
using Refii.Animations;
using Refii.Camera;
using Refii.Core;
using Refii.Entities;
using Refii.Host;
using static GdUnit4.Assertions;

/// <summary>
/// Headless tests covering cutscene lip-sync priority unpacking (ABI 288+),
/// camera-cut double-SetTime playhead continuity, tick-locked cutscene placement,
/// and cutscene camera-cut tick tracking.
/// </summary>
[TestSuite]
public sealed class CutsceneLipsyncAndSyncTests
{
    private static uint Bits(float v) => unchecked((uint)BitConverter.SingleToInt32Bits(v));

    [BeforeTest]
    public void ResetBefore() => ResetState();

    [AfterTest]
    public void ResetAfter() => ResetState();

    private static void ResetState()
    {
        Engine_CutsceneShot.Forget();
        Engine_DrawnFrame.ResetForTests();
    }

    [TestCase]
    public void DecodeAnimLeaves_Preserves16BitPriorityAnd8BitTrack_ForCutsceneLipsync()
    {
        // Primary cutscene leaf (priority = 0x100 = 256, track = 0) and
        // Phonemes overlay leaf (priority = 0x100 = 256, track = 8, priorityMask = 0x3FF),
        // plus high-mask (0x11B) and non-cutscene (0x1B) overlays and max 16-bit priority (0xFFFF).
        uint[] words =
        [
            0x5D83C515u, Bits(1.0f), Bits(0.9333f), Bits(1.0f),
            16u | (0x100u << 8) | (0u << 24), 101u, Bits(0.1f), Bits(0.1f),
            0u, 0u, Bits(1.0f), Bits(1.0f),

            0x11223344u, Bits(0.5f), Bits(0.4333f), Bits(1.0f),
            4u | (0x100u << 8) | (8u << 24), 102u, Bits(0.05f), Bits(0.05f),
            0x82001000u, 0x3FFu, Bits(1.0f), Bits(1.0f),

            0x22334455u, Bits(0.5f), Bits(0.4333f), Bits(1.0f),
            4u | (0xFFFFu << 8) | (10u << 24), 103u, Bits(0.05f), Bits(0.05f),
            0u, 0x11Bu, Bits(1.0f), Bits(1.0f),

            0x33445566u, Bits(0.5f), Bits(0.4333f), Bits(1.0f),
            4u | (1u << 8) | (2u << 24), 104u, Bits(0.05f), Bits(0.05f),
            0u, 0x1Bu, Bits(1.0f), Bits(1.0f),
        ];

        var leaves = new List<HostBridge.GuestAnimLeaf>();
        int decoded = HostBridge.DecodeAnimLeaves(words, 4, leaves);
        AssertThat(decoded).IsEqual(4);
        AssertThat(leaves[0].Priority).IsEqual(0x100);
        AssertThat(leaves[0].Track).IsEqual(0);
        AssertThat(leaves[1].Overlay).IsTrue();
        AssertThat(leaves[1].Priority).IsEqual(0x100);
        AssertThat(leaves[1].Track).IsEqual(8);
        AssertThat(leaves[1].PriorityMask).IsEqual(0x3FFu);
        AssertThat(leaves[2].Priority).IsEqual(0xFFFF);
        AssertThat(leaves[2].Track).IsEqual(10);

        uint topPriority = (uint)leaves[0].Priority;
        AssertThat((leaves[1].PriorityMask & topPriority) != 0u).IsTrue();
        AssertThat((leaves[2].PriorityMask & topPriority) != 0u).IsTrue();
        AssertThat((leaves[3].PriorityMask & topPriority) != 0u).IsFalse();
    }

    [TestCase]
    public void ClipPlayhead_ConsecutiveTickDoubleSetTimeCut_SnapsWithoutHalfSpeedDip()
    {
        const double dtTick = 1.0 / Refii.Core.Engine_TickClock.GameTicksPerSecond;
        var playhead = new Engine_ClipPlayhead();

        playhead.Observe(0.0, dtTick, 10u, 15.0, loop: false, cut: false, drawTick: 10.0, network: false);
        playhead.Observe(dtTick, 2.0 * dtTick, 11u, 15.0, loop: false, cut: false, drawTick: 11.0, network: false);
        AssertThat(playhead.Rate).IsEqualApprox(1.0, 1e-4);

        // Consecutive tick 12 reproduces Refii_ActionAnim_UpdateClipTimeWithCuts (`0x82235A68`):
        // SetTime(5.0 - 1/30) followed by SetTime(5.0), so previous = 5.0 - 1/30, current = 5.0.
        playhead.Observe(5.0 - (1.0 / 30.0), 5.0, 12u, 15.0, loop: false, cut: false, drawTick: 12.0, network: false);
        AssertThat(playhead.Time).IsEqualApprox(5.0, 1e-4);
        AssertThat(playhead.Error).IsEqualApprox(0.0, 1e-6);
        AssertThat(playhead.Rate).IsEqualApprox(1.0, 1e-4);

        // Normal missed tick (tick 14 >= _stamp + 2) continues smoothly at 1.0x.
        playhead.Observe(5.0 + dtTick, 5.0 + (2.0 * dtTick), 14u, 15.0, loop: false, cut: false, drawTick: 14.0, network: false);
        AssertThat(playhead.Rate).IsEqualApprox(1.0, 1e-4);

        // Network-replicated clips must not trigger local SetTime cut detection on jittered ticks.
        var netPlayhead = new Engine_ClipPlayhead();
        netPlayhead.Observe(0.0, dtTick, 10u, 15.0, loop: false, cut: false, drawTick: 10.0, network: true);
        netPlayhead.Observe(5.0 - (1.0 / 30.0), 5.0, 11u, 15.0, loop: false, cut: false, drawTick: 11.0, network: true);
        AssertThat(netPlayhead.Rate).IsEqualApprox(0.5, 1e-4);
    }

    [TestCase]
    public void TickTimeline_AdvanceTickLocked_MatchesPlayheadPhaseAndHandsOffCleanly()
    {
        var timeline = new Engine_TickTimeline();
        Transform3D pose100 = new(Basis.Identity, new Vector3(0f, 0f, 0f));
        Transform3D pose101 = new(Basis.Identity, new Vector3(1f, 0f, 0f));
        Transform3D pose102 = new(Basis.Identity, new Vector3(2f, 0f, 0f));

        timeline.Reset(100u, pose100);
        timeline.Observe(101u, pose101);
        timeline.Observe(102u, pose102);

        // For drawTick < _stamp - 1 (100.7 -> alpha = -0.3), blends _older (pose100) -> _previous (pose101) at 0.7.
        Transform3D tNeg = timeline.AdvanceTickLocked(100.7);
        AssertThat(tNeg.Origin.X).IsEqualApprox(0.7f, 1e-4f);
        AssertThat(timeline.FittingArrivals).IsFalse();
        AssertThat(timeline.Settled).IsFalse();

        Transform3D tMid = timeline.AdvanceTickLocked(101.5);
        AssertThat(tMid.Origin.X).IsEqualApprox(1.5f, 1e-4f);
        AssertThat(timeline.Settled).IsFalse();

        Transform3D tEnd = timeline.AdvanceTickLocked(102.0);
        AssertThat(tEnd.Origin.X).IsEqualApprox(2.0f, 1e-4f);
        AssertThat(timeline.Settled).IsTrue();

        // Handoff back to ArrivalFit continues cleanly from pose102 without throwing or popping.
        timeline.Observe(103u, new Transform3D(Basis.Identity, new Vector3(3f, 0f, 0f)));
        Transform3D postCutscene = timeline.Advance(1_000_000UL);
        AssertThat(postCutscene.Origin.IsFinite()).IsTrue();
        AssertThat(timeline.FittingArrivals).IsTrue();
    }

    [TestCase]
    public void CutsceneShot_NoteCameraCut_TracksTickAndClearsOnForget()
    {
        AssertThat(Engine_CutsceneShot.CutsceneCameraCutTick).IsEqual(0u);
        Engine_CutsceneShot.NoteCameraCut(42u);
        AssertThat(Engine_CutsceneShot.CutsceneCameraCutTick).IsEqual(42u);
        Engine_CutsceneShot.Forget();
        AssertThat(Engine_CutsceneShot.CutsceneCameraCutTick).IsEqual(0u);
    }
}
