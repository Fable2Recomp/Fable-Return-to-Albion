namespace Refii.Tests;

using System;
using GdUnit4;
using static GdUnit4.Assertions;
using Godot;
using Refii.Animations;
using Refii.Host;

[TestSuite]
public class EngineClipAnimatorTests
{
    [TestCase]
    public void TestOverlayFadeTransitions()
    {
        // Persistent overlay (matches both top and runner) should maintain full weight (1.0)
        float topShare = 0.3f;
        bool matchesTop = true;
        bool matchesRunner = true;
        float overlayFade = matchesTop && matchesRunner ? 1f : (matchesTop ? topShare : 1f - topShare);
        AssertThat(overlayFade).IsEqual(1f);

        // Incoming overlay (matches top only) should fade in linearly with topShare
        matchesTop = true;
        matchesRunner = false;
        overlayFade = matchesTop && matchesRunner ? 1f : (matchesTop ? topShare : 1f - topShare);
        AssertThat(overlayFade).IsEqual(0.3f);

        // Outgoing overlay (matches runner only) should fade out linearly with (1 - topShare)
        matchesTop = false;
        matchesRunner = true;
        overlayFade = matchesTop && matchesRunner ? 1f : (matchesTop ? topShare : 1f - topShare);
        AssertThat(overlayFade).IsEqual(0.7f);
    }

    [TestCase]
    public void TestSameClipSyncStaticGuard()
    {
        // Long cyclical animation (e.g. 2.8s SitHoldBeerLoop) must NOT be considered static
        float animatedClipLength = 2.8f;
        bool isStatic = false;
        bool shouldSyncTime = isStatic || animatedClipLength <= 0.05f;
        AssertThat(shouldSyncTime).IsFalse();

        // 1-frame static pose (e.g. dog idle Pose, <= 0.05s) should qualify for sync
        float staticClipLength = 0.033f;
        shouldSyncTime = isStatic || staticClipLength <= 0.05f;
        AssertThat(shouldSyncTime).IsTrue();
    }

    [TestCase]
    public void TestPriorityMaskBitfieldEvaluation()
    {
        // Fable 2 priorities are powers of two: 1, 2, 4, 8, 16, 32, 64, 128.
        // Masks are bitfields: 0x03 (prio 1 & 2), 0x1F (prio 1, 2, 4, 8, 16), 0x80 (prio 128).
        uint maskAmbientMug = 0x03; // matches priorities 1 and 2
        uint maskBroadOverlay = 0x1F;

        // Priority 8 (SitHoldBeerLoop primary) must NOT match mask 3
        uint winnerPrioritySit = 8;
        bool matchesSit = (maskAmbientMug & winnerPrioritySit) != 0;
        AssertThat(matchesSit).IsFalse();

        // Priority 1 (IdleHoldBeerLoop standing primary) MUST match mask 3 and mask 0x1F
        uint winnerPriorityStand = 1;
        AssertThat((maskAmbientMug & winnerPriorityStand) != 0).IsTrue();
        AssertThat((maskBroadOverlay & winnerPriorityStand) != 0).IsTrue();

        // Priority 128 (CombatPoseGoofy reaction) must NOT match mask 3, but matches 0x80
        uint winnerPriorityReaction = 128;
        AssertThat((maskAmbientMug & winnerPriorityReaction) != 0).IsFalse();
        AssertThat((0x80u & winnerPriorityReaction) != 0).IsTrue();
    }

    [TestCase]
    public void TestContinuousCrossfadeMonotonicity()
    {
        const float topAlone = 0.98333335f;
        const float partnerAlone = 0.016666668f;

        // Simulate continuous ramp crossfade: top ramps 0 -> 1, runner stays active until top retires it
        float lastShare = -1f;
        for (int step = 0; step <= 20; ++step)
        {
            float t = step / 20f;
            float topWeight = Mathf.Clamp(t * 1.1f, 0f, 1f);
            float runnerWeight = Mathf.Clamp((1f - t) * 1.1f, 0f, 1f);

            float topShare = Engine_ClipAnimator.ComputePrimaryTopShare(
                topWeight, runnerWeight, topAlone, partnerAlone);

            if (lastShare >= 0f)
            {
                // Must be strictly monotonic non-decreasing (no backwards jumps)
                AssertThat(topShare >= lastShare).IsTrue();
            }
            lastShare = topShare;
        }
        AssertThat(lastShare).IsEqual(1f);
    }

    [TestCase]
    public void TestFastBlendInOverSlowRunnerReachesFullWeight()
    {
        const float topAlone = 0.98333335f;
        const float partnerAlone = 0.016666668f;

        // BlacksmithOutOfSuccess blends to 1.0 in ~0.36s while BlacksmithLoop still has runnerWeight = 0.85.
        // Fable 2 sub_82211660 uses raw topWeight and short-circuits >= 0.98333335 to 1.0.
        AssertThat(Engine_ClipAnimator.ComputePrimaryTopShare(0.99f, 0.85f, topAlone, partnerAlone))
            .IsEqual(1f);

        // Mid-blend uses raw topWeight (0.70), NOT normalized topWeight / (topWeight + runnerWeight) = 0.4375.
        AssertThat(Engine_ClipAnimator.ComputePrimaryTopShare(0.70f, 0.90f, topAlone, partnerAlone))
            .IsEqualApprox(0.70f, 0.0001f);
    }

    [TestCase]
    public void TestRetiringHighPriorityTopOverIdleRunnerFadesSmoothly()
    {
        const float topAlone = 0.98333335f;
        const float partnerAlone = 0.016666668f;

        float prev = 2f;
        for (int step = 0; step <= 20; ++step)
        {
            float topWeight = 1f - (step / 20f);
            float share = Engine_ClipAnimator.ComputePrimaryTopShare(
                topWeight, 1.0f, topAlone, partnerAlone);
            AssertThat(share <= prev).IsTrue();
            prev = share;
        }
        AssertThat(prev).IsEqual(0f);
        AssertThat(Engine_ClipAnimator.ComputePrimaryTopShare(0.01f, 1.0f, topAlone, partnerAlone))
            .IsEqual(0f);
    }

    [TestCase]
    public void TestIntraRecordFootstepNewLeafShareStartsAtZero()
    {
        // When a new footstep leaf (e.g. WalkFootstepMirror with share 0.1517) appears inside an
        // already-active primary locomotion record (uid=870, recordCurrent=1.0), its SharePrevious
        // must start at 0f so the sum of shares at pairAt=0 is 1.0 (outgoing) + 0.0 (incoming) = 1.0
        // rather than jumping to 1.1517 at tick start.
        var (recPrev, sharePrev) = Engine_ClipAnimator.InitialChannelPair(
            recordAlreadyActive: true,
            leafRecordPrevious: 0.8667f,
            leafRecordCurrent: 1.0f,
            leafShare: 0.1517f);
        AssertThat(recPrev).IsEqual(1.0f);
        AssertThat(sharePrev).IsEqual(0.0f);

        // When a brand-new record Uid appears (recordAlreadyActive = false), it preserves the
        // leaf's stated RecordPrevious and starts at leafShare.
        var (newRecPrev, newSharePrev) = Engine_ClipAnimator.InitialChannelPair(
            recordAlreadyActive: false,
            leafRecordPrevious: 0.0f,
            leafRecordCurrent: 0.2f,
            leafShare: 1.0f);
        AssertThat(newRecPrev).IsEqual(0.0f);
        AssertThat(newSharePrev).IsEqual(1.0f);
    }

    [TestCase]
    public void TestUnseenChannelInActiveRecordDropsWithoutGhosting()
    {
        // When a footstep leaf finishes its Type-1 lerp inside a persistent locomotion Uid that is
        // still seen in the snapshot and its Host-smoothed share has reached 0, it must be dropped
        // immediately rather than ramping out as a 3rd ghost footstep channel.
        AssertThat(Engine_ClipAnimator.ShouldDropUnseenChannelInActiveRecord(
            recordStillSeen: true, hadPendingClip: false)).IsTrue();

        // While the unseen sibling channel still has non-zero smoothed share complementing the
        // incoming sibling, it must NOT be dropped yet or the surviving sibling would snap to 1.0.
        AssertThat(Engine_ClipAnimator.ShouldDropUnseenChannelInActiveRecord(
            recordStillSeen: true,
            hadPendingClip: false,
            interpolatedWeight: 0.65f,
            smoothedShare: 0.65f)).IsFalse();

        // Once smoothedShare and interpolatedWeight reach 0, it drops cleanly.
        AssertThat(Engine_ClipAnimator.ShouldDropUnseenChannelInActiveRecord(
            recordStillSeen: true,
            hadPendingClip: false,
            interpolatedWeight: 0f,
            smoothedShare: 0f)).IsTrue();

        // If a leaf in the snapshot was skipped due to async background decoding, keep existing
        // channels of that Uid alive until the decode completes.
        AssertThat(Engine_ClipAnimator.ShouldDropUnseenChannelInActiveRecord(
            recordStillSeen: true, hadPendingClip: true)).IsFalse();

        // When an entire record Uid disappears from the snapshot (record-to-record handoff),
        // allow its channels to ramp out normally over BlendOut.
        AssertThat(Engine_ClipAnimator.ShouldDropUnseenChannelInActiveRecord(
            recordStillSeen: false, hadPendingClip: false)).IsFalse();
    }

    [TestCase]
    public void TestSmoothPostOpTargetInterpolatesOnHostClock()
    {
        // Upper-body lookRec updates at 15 Hz; between ticks, SmoothPostOpTarget must smoothly
        // Slerp toward the new target with hemisphere alignment rather than snapping or flipping.
        Quaternion prevTarget = Quaternion.FromEuler(new Vector3(0f, 0f, Mathf.DegToRad(-20.0f)));
        Quaternion nextTarget = -Quaternion.FromEuler(new Vector3(0f, 0f, Mathf.DegToRad(-32.0f))); // opposite hemisphere

        Quaternion mid = Engine_ClipAnimator.SmoothPostOpTarget(prevTarget, nextTarget, blend: 0.25f);
        float zDeg = Mathf.RadToDeg(mid.GetEuler().Z);
        AssertThat(zDeg < -21.0f && zDeg > -25.0f).IsTrue();
    }

    [TestCase]
    public void TestPostOpMode2AppliedBeforeOverlayDoesNotAmplifyOverlayArmBend()
    {
        // Reproduce live villager 0x4293B7B0 (WalkFootstepTurn45RMirror + MoodPoseScared1Loop):
        // Primary walk forearm Z-bend ~ -20.7 deg, lookRec target Z-bend ~ -20.7 deg,
        // lookRec mode = 2: t + w * (q - t) with w = 2.229, MoodPoseScared1Loop Z-bend ~ -49.1 deg at w_ov = 0.50.
        Quaternion qWalk = Quaternion.FromEuler(new Vector3(0f, 0f, Mathf.DegToRad(-20.7f)));
        Quaternion qTarget = Quaternion.FromEuler(new Vector3(0f, 0f, Mathf.DegToRad(-20.7f)));
        Quaternion qOverlay = Quaternion.FromEuler(new Vector3(0f, 0f, Mathf.DegToRad(-49.1f)));
        float lookWeight = 2.229f;
        float overlayWeight = 0.50f;

        // Correct Guest order (0x82229960 / 0x822DC980): apply lookRec to primary walk pose first,
        // then Slerp upper-body overlay on top.
        Quaternion postPrimary = Engine_ClipAnimator.EvaluatePostOpBone(qWalk, qTarget, mode: 2, weight: lookWeight);
        Quaternion guestOrderPose = postPrimary.Slerp(qOverlay, overlayWeight);
        float guestOrderZDeg = Mathf.RadToDeg(guestOrderPose.GetEuler().Z);

        // Old broken Host order: Slerp overlay first, then apply mode=2 lookRec (which amplified
        // the overlay's arm raise by 2.229x to ~ -64 deg).
        Quaternion overlayFirst = qWalk.Slerp(qOverlay, overlayWeight);
        Quaternion brokenOrderPose = Engine_ClipAnimator.EvaluatePostOpBone(overlayFirst, qTarget, mode: 2, weight: lookWeight);
        float brokenOrderZDeg = Mathf.RadToDeg(brokenOrderPose.GetEuler().Z);

        // Guest order stays near -34.9 deg (halfway between -20.7 and -49.1), whereas broken order
        // over-bends past -52 deg.
        AssertThat(Mathf.Abs(guestOrderZDeg - (-34.9f)) < 1.0f).IsTrue();
        AssertThat(brokenOrderZDeg < -50.0f).IsTrue();
    }

    [TestCase]
    public void TestMidStrideFootstepPlayheadSpawnStartsInPhaseLockstep()
    {
        // Live trace of 0x4289F630: WalkFootstep enters mid-stride at current=0.207 while
        // constructor-initialized previous=0.0, with drawTick lagging tick by 1.0 (alpha = 0).
        var playhead = new Engine_ClipPlayhead();
        playhead.Observe(
            previous: 0.0,
            current: 0.207,
            tick: 100u,
            length: 0.733,
            loop: false,
            cut: false,
            drawTick: 99.0);

        AssertThat(Math.Abs(playhead.Rate - 1.0) < 1e-4).IsTrue();
        double expectedStart = 0.207 - (1.0 / 15.0);
        AssertThat(Math.Abs(playhead.Time - expectedStart) < 1e-4).IsTrue();

        // At the midway render frame (alpha = 0.5, drawTick = 99.5), Reference(99.5) is 0.207 - 0.5/15.
        var midPlayhead = new Engine_ClipPlayhead();
        midPlayhead.Observe(0.0, 0.207, 100u, 0.733, false, false, 99.5);
        AssertThat(Math.Abs(midPlayhead.Time - (0.207 - (0.5 / 15.0))) < 1e-4).IsTrue();

        // Next guest tick (101) shifts 0.207 into previous and steps current to 0.27367:
        // Reference(100.0) is now 0.207, matching a 1x playhead that advanced by 1 tick with zero jump.
        playhead.Observe(
            previous: 0.207,
            current: 0.207 + (1.0 / 15.0),
            tick: 101u,
            length: 0.733,
            loop: false,
            cut: false,
            drawTick: 100.0);
        AssertThat(Math.Abs(playhead.Rate - 1.0) < 1e-4).IsTrue();
    }

    [TestCase]
    public void TestPairTheGuestStoppedStatingHoldsInsteadOfSnappingBack()
    {
        const double frameSeconds = 1.0 / 60.0;
        const double framesPerTick = 4.0;
        const int frames = 240;
        var playhead = new Engine_ClipPlayhead();
        double largestBackstep = 0.0;
        double settledLow = double.MaxValue;
        double settledHigh = double.MinValue;

        for (int frame = 0; frame < frames; ++frame)
        {
            double drawTick = 18.0 + (frame / framesPerTick);
            playhead.Observe(previous: 0.4, current: 0.4 + (1.0 / 15.0), tick: 18u, length: 1.333,
                loop: true, cut: false, drawTick: drawTick);
            double before = playhead.Time;
            double after = playhead.Advance(frameSeconds, drawTick);
            largestBackstep = Math.Max(largestBackstep, before - after);

            if (frame >= frames / 2)
            {
                settledLow = Math.Min(settledLow, after);
                settledHigh = Math.Max(settledHigh, after);
            }
        }

        AssertThat(largestBackstep < 0.01)
            .OverrideFailureMessage($"snapped back {largestBackstep:0.000}s on a pair that never changed").IsTrue();
        AssertThat(settledHigh - settledLow < 0.01)
            .OverrideFailureMessage($"still moving {settledHigh - settledLow:0.000}s on a pair that never changed").IsTrue();
    }

    [TestCase(false)]
    [TestCase(true)]
    public void TestTurnTheGuestEndsEarlyIsSpreadOverItsTickInsteadOfOneFrame(bool fadesOut)
    {
        // The hero's TurnLeft180 as the guest states it when he reaches his facing early: the pair
        // runs 0.187 -> 0.524 in one tick, then holds on 0.524. The idle pose takes over on that same
        // tick, so the turn is a fading runner-up from there on and freewheels.
        const double frameSeconds = 1.0 / 60.0;
        const int framesPerTick = 4;
        const double turnEnd = 0.524;
        double[] stated = { 0.116, 0.142, 0.187, turnEnd, turnEnd, turnEnd };
        var playhead = new Engine_ClipPlayhead();
        double largestStep = 0.0;

        for (int frame = 0; frame < (stated.Length - 1) * framesPerTick; ++frame)
        {
            int index = 1 + (frame / framesPerTick);
            double drawTick = 99.0 + ((frame + 1) / (double)framesPerTick);
            double before = playhead.Time;
            playhead.Observe(stated[index - 1], stated[index], tick: 99u + (uint)index, length: 0.567,
                loop: false, cut: stated[index - 1] == stated[index], drawTick: drawTick);
            bool freewheels = fadesOut && stated[index] == turnEnd;
            double after = freewheels
                ? playhead.Freewheel(frameSeconds, drawTick)
                : playhead.Advance(frameSeconds, drawTick);

            if (frame > 0)
            {
                largestStep = Math.Max(largestStep, after - before);
            }
        }

        AssertThat(largestStep < 0.15)
            .OverrideFailureMessage($"took {largestStep:0.000}s of the clip in one frame").IsTrue();
        AssertThat(Math.Abs(playhead.Time - turnEnd) < 0.005)
            .OverrideFailureMessage($"ended on {playhead.Time:0.000}s instead of {turnEnd:0.000}s").IsTrue();
    }

    [TestCase]
    public void TestStaticVisemeCutsDoNotInferNonZeroPlaybackRate()
    {
        // Phonemes (trk=7) sets discrete 1/30s static viseme frames with previous == current (cut = true).
        var playhead = new Engine_ClipPlayhead();
        playhead.Observe(0.0667, 0.0667, 50u, 0.3667, false, cut: true, drawTick: 49.2);
        AssertThat(playhead.Rate).IsEqual(0.0);
        AssertThat(Math.Abs(playhead.Time - 0.0667) < 1e-5).IsTrue();

        // Switching to the next discrete viseme at tick 51 must snap to 0.1000 with Rate == 0.0
        // rather than inferring Rate = 0.5 and scrubbing across unrelated mouth shapes.
        playhead.Observe(0.1000, 0.1000, 51u, 0.3667, false, cut: true, drawTick: 50.2);
        AssertThat(playhead.Rate).IsEqual(0.0);
        AssertThat(Math.Abs(playhead.Time - 0.1000) < 1e-5).IsTrue();
    }

    [TestCase]
    public void TestSkinScaleNeverSquaresTheMorphRecord()
    {
        // Live hero (2026-11-02): guest bone 12's pose lane and its morph record entry are the
        // same bits, because `sub_822BF9B8` writes `s *= sc` into the lane. The skin binds sc once.
        var sc = new Vector3(1.493f, 1.448f, 1.202f);
        Vector3 bound = Engine_ClipAnimator.SkinScale(guestLane: sc, recordAtCapture: sc, recordNow: sc);
        AssertThat(bound.IsEqualApprox(sc)).IsTrue();
        AssertThat(bound.IsEqualApprox(sc * sc)).IsFalse();

        // A record re-read after the lane was taken replaces the one folded into it.
        var fatter = new Vector3(1.6f, 1.5f, 1.3f);
        AssertThat(Engine_ClipAnimator.SkinScale(sc, sc, fatter).IsEqualApprox(fatter)).IsTrue();

        // An unmorphed bone binds the guest's own lane (Fable 3 4.5x bone; One on Fable 2).
        var big = new Vector3(4.5f, 4.5f, 4.5f);
        AssertThat(Engine_ClipAnimator.SkinScale(big, Vector3.One, Vector3.One).IsEqualApprox(big)).IsTrue();
        AssertThat(Engine_ClipAnimator.SkinScale(Vector3.One, Vector3.One, Vector3.One).IsEqualApprox(Vector3.One)).IsTrue();

        // Fable 3: a collapsed helper the strong/tall record also scales (hat, ponytail chains)
        // stays collapsed — the lane is 3e-5 x 1.2 and the record 1.2, never back to 1.2.
        var tall = new Vector3(1.2f, 1.2f, 1.2f);
        var collapsed = new Vector3(3e-5f, 3e-5f, 3e-5f) * tall;
        Vector3 helper = Engine_ClipAnimator.SkinScale(collapsed, tall, tall);
        AssertThat(helper.IsEqualApprox(collapsed)).IsTrue();
        AssertThat(helper.X < 1e-3f).IsTrue();

        // A record that never reached the lane (zero) leaves the lane as stated.
        AssertThat(Engine_ClipAnimator.SkinScale(sc, Vector3.Zero, fatter).IsEqualApprox(sc)).IsTrue();

        // A save load: the pose taken before the guest's first update of the body is unfolded (One)
        // while the strength record is already set. It binds the record, never One (the lanky hero).
        AssertThat(Engine_ClipAnimator.SkinScale(Vector3.One, sc, sc).IsEqualApprox(sc)).IsTrue();
        AssertThat(Engine_ClipAnimator.SkinScale(new Vector3(1f, sc.Y, 1f), new Vector3(1f, sc.Y, 1f), fatter)
            .IsEqualApprox(fatter)).IsTrue();
    }

    [TestCase]
    public void TestCanReuseUnseenChannelRejectsDyingFootstepFromPreviousStride()
    {
        // Outgoing WalkFootstep channel at 0.522s must NOT be reused when a brand-new WalkFootstep
        // leaf spawns mid-stride at PreviousTime=0.0s, Time=0.207s.
        AssertThat(Engine_ClipAnimator.CanReuseUnseenChannel(
            statedTime: 0.522f,
            leafPreviousTime: 0.0f,
            leafTime: 0.207f,
            clipLength: 0.733f,
            loop: false,
            isStatic: false)).IsFalse();

        // Continuing WalkFootstep channel where PreviousTime matches StatedTime MUST be reused.
        AssertThat(Engine_ClipAnimator.CanReuseUnseenChannel(
            statedTime: 0.207f,
            leafPreviousTime: 0.207f,
            leafTime: 0.278f,
            clipLength: 0.733f,
            loop: false,
            isStatic: false)).IsTrue();
    }

    [TestCase]
    public void TestHipCompensationIsOffWithoutTheSpineControl()
    {
        // F2 sub_8229CD30 0x8229CDBC / F3 sub_82272918 0x822729A4: hip or spine control missing
        // (-1 from the name lookup) clears the ready flag; the overlay then compensates nothing.
        //            0 root, 1 hip, 2 spine control, 3 L thigh, 4 R thigh
        int[] parents = { -1, 0, 1, 1, 1 };
        int[] identity = { 0, 1, 2, 3, 4 };
        AssertThat(Engine_ClipAnimator.HipCompensation(1, -1, parents, identity, out int[] none)).IsFalse();
        AssertThat(none.Length).IsEqual(0);
        AssertThat(Engine_ClipAnimator.HipCompensation(-1, 2, parents, identity, out none)).IsFalse();
        AssertThat(none.Length).IsEqual(0);

        // A bone the guest's skeleton lacks is missing to the guest.
        int[] spineUnmapped = { 0, 1, -1, 2, 3 };
        AssertThat(Engine_ClipAnimator.HipCompensation(1, 2, parents, spineUnmapped, out none)).IsFalse();

        // Both present: every hip child but the spine control.
        AssertThat(Engine_ClipAnimator.HipCompensation(1, 2, parents, identity, out int[] children)).IsTrue();
        AssertThat(children).IsEqual(new[] { 3, 4 });

        // Present with no other child: ready, nothing to rewrite (the hip keeps its old translation).
        AssertThat(Engine_ClipAnimator.HipCompensation(1, 2, new[] { -1, 0, 1 }, new[] { 0, 1, 2 }, out children)).IsTrue();
        AssertThat(children.Length).IsEqual(0);
    }

    [TestCase]
    public void TestHipCompensationKeepsTheFirstSixInTheGuestsBoneOrder()
    {
        // The slots fill walking the guest's parent table in bone order and stop at the sixth
        // (`cmpwi r7, 6; beq` F2 0x8229CE3C, F3 0x82272A24).
        // Model bones: 0 root, 1 hip, 2 spine control, 3..10 eight hip children.
        int[] parents = { -1, 0, 1, 1, 1, 1, 1, 1, 1, 1, 1 };
        int[] identity = { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 };
        AssertThat(Engine_ClipAnimator.HipCompensation(1, 2, parents, identity, out int[] children)).IsTrue();
        AssertThat(Engine_ClipAnimator.HipChildSlots).IsEqual(6);
        AssertThat(children).IsEqual(new[] { 3, 4, 5, 6, 7, 8 });

        // The guest's order, not the model's: reversed guest indices keep the model's LAST six.
        int[] reversed = { 0, 1, 2, 10, 9, 8, 7, 6, 5, 4, 3 };
        AssertThat(Engine_ClipAnimator.HipCompensation(1, 2, parents, reversed, out children)).IsTrue();
        AssertThat(children).IsEqual(new[] { 10, 9, 8, 7, 6, 5 });

        // A child the guest's skeleton lacks takes no slot.
        int[] holes = { 0, 1, 2, -1, 3, -1, 4, 5, 6, 7, 8 };
        AssertThat(Engine_ClipAnimator.HipCompensation(1, 2, parents, holes, out children)).IsTrue();
        AssertThat(children).IsEqual(new[] { 4, 6, 7, 8, 9, 10 });
    }

    [TestCase]
    public void TestCharacterRigShapeIsAFaceOrTwentyBones()
    {
        AssertThat(Engine_ClipAnimator.IsCharacterRigShape(false, 4)).IsFalse();
        AssertThat(Engine_ClipAnimator.IsCharacterRigShape(false, 19)).IsFalse();
        AssertThat(Engine_ClipAnimator.IsCharacterRigShape(false, 20)).IsTrue();
        AssertThat(Engine_ClipAnimator.IsCharacterRigShape(true, 4)).IsTrue();
    }

    [TestCase]
    public void TestSameRawPoseSkipsOnlyWhatIsEqualApproxWouldSkip()
    {
        var q = new Quaternion(new Vector3(0.3f, 0.8f, -0.2f).Normalized(), 1.1f);
        var p = new Vector3(0.12f, -1.5f, 3.25f);
        AssertThat(Engine_ClipAnimator.SameRawPose(q, p, q, p)).IsTrue();
        var written = new Transform3D(new Basis(q), p);
        AssertThat(new Transform3D(new Basis(q), p).IsEqualApprox(written)).IsTrue();

        // Any component moved is not the same raw pose: the full comparison decides.
        AssertThat(Engine_ClipAnimator.SameRawPose(new Quaternion(q.X, q.Y, q.Z, q.W + 1e-7f), p, q, p)).IsFalse();
        AssertThat(Engine_ClipAnimator.SameRawPose(q, p + new Vector3(0f, 0f, 1e-6f), q, p)).IsFalse();

        // NaN never matches, as IsEqualApprox never matches it.
        var nan = new Quaternion(float.NaN, 0f, 0f, 1f);
        AssertThat(Engine_ClipAnimator.SameRawPose(nan, p, nan, p)).IsFalse();
        AssertThat(new Transform3D(new Basis(nan), p).IsEqualApprox(new Transform3D(new Basis(nan), p))).IsFalse();

        // Signed zeros compare equal, and the poses they build are equal too.
        var plus = new Quaternion(0f, 0f, 0f, 1f);
        var minus = new Quaternion(-0f, 0f, -0f, 1f);
        AssertThat(Engine_ClipAnimator.SameRawPose(minus, Vector3.Zero, plus, new Vector3(-0f, 0f, 0f))).IsTrue();
        AssertThat(new Transform3D(new Basis(minus), Vector3.Zero)
            .IsEqualApprox(new Transform3D(new Basis(plus), new Vector3(-0f, 0f, 0f)))).IsTrue();
    }

    [TestCase]
    public void TestHeldPostOpsIsACopyOfTheRead()
    {
        var held = new Engine_ClipAnimator.HeldPostOps();
        held.Take(null);
        AssertThat(held.Value is null).IsTrue();

        int[] aim = { 1, 2, 3, 4, 5 };
        int[] look = { 6, 7, 8, 9, 10, 11 };
        var targets = new Quaternion[6];
        for (int b = 0; b < targets.Length; b++)
        {
            targets[b] = new Quaternion(0.1f * b, 0.2f, 0.3f, 0.9f);
        }

        var ops = new System.Collections.Generic.List<HostBridge.GuestPostOp>
        {
            new(77u, 1, 2, 0.5f, 0.75f, targets),
        };
        held.Take(new HostBridge.GuestPostOps(true, false, aim, look, ops));

        // The bridge refills its buffers for the next entity: the held copy must not move.
        aim[0] = -1;
        look[5] = -1;
        targets[3] = Quaternion.Identity;
        ops.Clear();

        HostBridge.GuestPostOps copy = held.Value!.Value;
        AssertThat(copy.AimOn).IsTrue();
        AssertThat(copy.LookOn).IsFalse();
        AssertThat(copy.AimBones).IsEqual(new[] { 1, 2, 3, 4, 5 });
        AssertThat(copy.LookBones).IsEqual(new[] { 6, 7, 8, 9, 10, 11 });
        AssertThat(copy.Ops.Count).IsEqual(1);
        HostBridge.GuestPostOp op = copy.Ops[0];
        AssertThat(op.RecordUid).IsEqual(77u);
        AssertThat(op.Kind).IsEqual(1);
        AssertThat(op.Mode).IsEqual(2);
        AssertThat(op.Weight).IsEqual(0.5f);
        AssertThat(op.RecordWeight).IsEqual(0.75f);
        AssertThat(op.Targets.Length).IsEqual(6);
        AssertThat(op.Targets[3] == new Quaternion(0.3f, 0.2f, 0.3f, 0.9f)).IsTrue();

        // An empty read stays an empty read, not a null one.
        held.Take(new HostBridge.GuestPostOps(false, false, aim, look, new System.Collections.Generic.List<HostBridge.GuestPostOp>()));
        AssertThat(held.Value is { Ops.Count: 0 }).IsTrue();
    }

    [TestCase]
    public void TestProcessFrameLatchHoldsTheOuterValue()
    {
        AssertThat(Refii.Core.Engine_ProcessFrame.Latched).IsFalse();
        using (Refii.Core.Engine_ProcessFrame.Begin(42UL))
        {
            AssertThat(Refii.Core.Engine_ProcessFrame.Current).IsEqual(42UL);
            using (Refii.Core.Engine_ProcessFrame.Begin(43UL))
            {
                AssertThat(Refii.Core.Engine_ProcessFrame.Current).IsEqual(42UL);
            }

            AssertThat(Refii.Core.Engine_ProcessFrame.Latched).IsTrue();
            AssertThat(Refii.Core.Engine_ProcessFrame.Current).IsEqual(42UL);
        }

        AssertThat(Refii.Core.Engine_ProcessFrame.Latched).IsFalse();
    }

    [TestCase]
    public void TestPrimaryCrossfadeBlendsMissingBoneSmoothlyAgainstRest()
    {
        Quaternion restRot = Quaternion.FromEuler(new Vector3(-1.3f, 0f, 0f)).Normalized();
        Quaternion walkRot = Quaternion.FromEuler(new Vector3(-1.2f, 0.35f, -0.1f)).Normalized();
        var restPos = new Vector3(-0.06f, 0.16f, 0.27f);
        var walkPos = new Vector3(-0.03f, 0.15f, 0.22f);

        // Walk -> Idle: partner keys the sheath bone, top omits it (evaluates to rest).
        // Must interpolate continuously from walk to rest and land at rest at topShare = 1.
        Quaternion walkToIdleStart = Engine_ClipAnimator.CrossfadePrimaryRotation(
            hasTop: false, Quaternion.Identity, hasPartner: true, walkRot, restRot, 0f);
        Quaternion walkToIdleMid = Engine_ClipAnimator.CrossfadePrimaryRotation(
            hasTop: false, Quaternion.Identity, hasPartner: true, walkRot, restRot, 0.5f);
        Quaternion walkToIdleEnd = Engine_ClipAnimator.CrossfadePrimaryRotation(
            hasTop: false, Quaternion.Identity, hasPartner: true, walkRot, restRot, 1f);
        AssertThat(walkToIdleStart.IsEqualApprox(walkRot)).IsTrue();
        AssertThat(walkToIdleMid.IsEqualApprox(walkRot.Slerp(restRot, 0.5f))).IsTrue();
        AssertThat(walkToIdleEnd.IsEqualApprox(restRot)).IsTrue();

        Vector3 posStart = Engine_ClipAnimator.CrossfadePrimaryPosition(
            0f, Vector3.Zero, 1f, walkPos, restPos, 0f);
        Vector3 posMid = Engine_ClipAnimator.CrossfadePrimaryPosition(
            0f, Vector3.Zero, 1f, walkPos, restPos, 0.5f);
        Vector3 posEnd = Engine_ClipAnimator.CrossfadePrimaryPosition(
            0f, Vector3.Zero, 1f, walkPos, restPos, 1f);
        AssertThat(posStart.IsEqualApprox(walkPos)).IsTrue();
        AssertThat(posMid.IsEqualApprox(walkPos.Lerp(restPos, 0.5f))).IsTrue();
        AssertThat(posEnd.IsEqualApprox(restPos)).IsTrue();

        // Idle -> Walk: partner omits the sheath bone (evaluates to rest), top keys it.
        // Must start at rest at topShare = 0 instead of snapping to walkRot on frame 1.
        Quaternion idleToWalkStart = Engine_ClipAnimator.CrossfadePrimaryRotation(
            hasTop: true, walkRot, hasPartner: false, Quaternion.Identity, restRot, 0f);
        Quaternion idleToWalkMid = Engine_ClipAnimator.CrossfadePrimaryRotation(
            hasTop: true, walkRot, hasPartner: false, Quaternion.Identity, restRot, 0.5f);
        Quaternion idleToWalkEnd = Engine_ClipAnimator.CrossfadePrimaryRotation(
            hasTop: true, walkRot, hasPartner: false, Quaternion.Identity, restRot, 1f);
        AssertThat(idleToWalkStart.IsEqualApprox(restRot)).IsTrue();
        AssertThat(idleToWalkMid.IsEqualApprox(restRot.Slerp(walkRot, 0.5f))).IsTrue();
        AssertThat(idleToWalkEnd.IsEqualApprox(walkRot)).IsTrue();
    }

    [TestCase]
    public void TestClipsThatOmitABoneCountAsRestWithinOneRecord()
    {
        // The hero's idle is a tree of poses. Bone 0 is keyed by one leaf of weight 0.15 (a sheath
        // dummy), bone 1 by every leaf, bone 2 by none.
        Quaternion restRot = Quaternion.FromEuler(new Vector3(0.2f, 0f, 0f)).Normalized();
        Quaternion keyedRot = (restRot * new Quaternion(Vector3.Up, Mathf.DegToRad(16f))).Normalized();
        var restPos = new Vector3(0f, 0.1f, 0f);
        var keyedPos = new Vector3(0f, 0.1f, 0.2f);
        Quaternion[] rotation = { keyedRot, keyedRot, Quaternion.Identity };
        float[] rotationWeight = { 0.15f, 1f, 0f };
        Vector3[] position = { keyedPos * 0.15f, keyedPos, Vector3.Zero };
        float[] positionWeight = { 0.15f, 1f, 0f };
        Vector3[] scale = { new Vector3(3f, 3f, 3f) * 0.15f, new Vector3(3f, 3f, 3f), Vector3.Zero };
        float[] scaleWeight = { 0.15f, 1f, 0f };

        Engine_ClipAnimator.AccumulateOmittedAsRest(
            1f, 3, rotation, rotationWeight, new[] { restRot, restRot, restRot },
            position, positionWeight, new[] { restPos, restPos, restPos }, scale, scaleWeight);

        AssertThat(Mathf.RadToDeg(restRot.AngleTo(rotation[0]))).IsEqualApprox(2.4f, 0.05f);
        AssertThat((position[0] / positionWeight[0]).IsEqualApprox(restPos.Lerp(keyedPos, 0.15f))).IsTrue();
        AssertThat((scale[0] / scaleWeight[0]).IsEqualApprox(new Vector3(1.3f, 1.3f, 1.3f))).IsTrue();
        AssertThat(rotation[1].IsEqualApprox(keyedRot)).IsTrue();
        AssertThat((position[1] / positionWeight[1]).IsEqualApprox(keyedPos)).IsTrue();
        AssertThat(rotationWeight[2]).IsEqual(0f);
        AssertThat(positionWeight[2]).IsEqual(0f);
    }

    [TestCase]
    public void TestNextEmptySkipFramesNeverBlindsCharacterRigs()
    {
        // Character rigs keep polling GetEntityAnimState on every guest tick regardless of empty streak.
        AssertThat(Engine_ClipAnimator.NextEmptySkipFrames(isCharacterRig: true, emptyStreak: 0)).IsEqual(0);
        AssertThat(Engine_ClipAnimator.NextEmptySkipFrames(isCharacterRig: true, emptyStreak: 1)).IsEqual(0);
        AssertThat(Engine_ClipAnimator.NextEmptySkipFrames(isCharacterRig: true, emptyStreak: 3)).IsEqual(0);
        AssertThat(Engine_ClipAnimator.NextEmptySkipFrames(isCharacterRig: true, emptyStreak: 10)).IsEqual(0);

        // Non-character static props retain the 15-frame cooldown once 3 consecutive reads are empty.
        AssertThat(Engine_ClipAnimator.NextEmptySkipFrames(isCharacterRig: false, emptyStreak: 2)).IsEqual(0);
        AssertThat(Engine_ClipAnimator.NextEmptySkipFrames(isCharacterRig: false, emptyStreak: 3)).IsEqual(15);
        AssertThat(Engine_ClipAnimator.NextEmptySkipFrames(isCharacterRig: false, emptyStreak: 6)).IsEqual(15);
    }

    [TestCase]
    public void TestShouldHoldCharacterOnTransientEmptyWithinGraceWindow()
    {
        int maxGrace = Engine_ClipAnimator.CharacterEmptyGraceTicks;

        // Within grace window for an active, written character rig with no procedural/ragdoll override.
        AssertBool(Engine_ClipAnimator.ShouldHoldCharacterOnTransientEmpty(
            isCharacterRig: true, hasWritten: true, activeChannels: 1, flags: 0u, emptyTicks: 1)).IsTrue();
        AssertBool(Engine_ClipAnimator.ShouldHoldCharacterOnTransientEmpty(
            isCharacterRig: true, hasWritten: true, activeChannels: 2, flags: 4u, emptyTicks: maxGrace)).IsTrue();

        // Ragdoll (8), procedural IK (2), or both (10) yield immediately with zero delay.
        AssertBool(Engine_ClipAnimator.ShouldHoldCharacterOnTransientEmpty(
            isCharacterRig: true, hasWritten: true, activeChannels: 1, flags: 8u, emptyTicks: 1)).IsFalse();
        AssertBool(Engine_ClipAnimator.ShouldHoldCharacterOnTransientEmpty(
            isCharacterRig: true, hasWritten: true, activeChannels: 1, flags: 2u, emptyTicks: 1)).IsFalse();
        AssertBool(Engine_ClipAnimator.ShouldHoldCharacterOnTransientEmpty(
            isCharacterRig: true, hasWritten: true, activeChannels: 1, flags: 10u, emptyTicks: 1)).IsFalse();

        // Grace expired, non-character rig, never written, or zero active channels must not hold.
        AssertBool(Engine_ClipAnimator.ShouldHoldCharacterOnTransientEmpty(
            isCharacterRig: true, hasWritten: true, activeChannels: 1, flags: 0u, emptyTicks: maxGrace + 1)).IsFalse();
        AssertBool(Engine_ClipAnimator.ShouldHoldCharacterOnTransientEmpty(
            isCharacterRig: false, hasWritten: true, activeChannels: 1, flags: 0u, emptyTicks: 1)).IsFalse();
        AssertBool(Engine_ClipAnimator.ShouldHoldCharacterOnTransientEmpty(
            isCharacterRig: true, hasWritten: false, activeChannels: 1, flags: 0u, emptyTicks: 1)).IsFalse();
        AssertBool(Engine_ClipAnimator.ShouldHoldCharacterOnTransientEmpty(
            isCharacterRig: true, hasWritten: true, activeChannels: 0, flags: 0u, emptyTicks: 1)).IsFalse();
    }

    [TestCase]
    public void TestCutTickPreservesPlaybackRateWhenStampLeadsTick()
    {
        // Advance through continuous 15 Hz guest steps so _stamp clamps ahead to tick + 1 (101.0 on tick 100).
        var playhead = new Engine_ClipPlayhead();
        playhead.Observe(0.000000, 0.066667, 100u, 1.0, false, cut: false, drawTick: 99.5);
        playhead.Observe(0.066667, 0.133333, 100u, 1.0, false, cut: false, drawTick: 100.0);
        AssertThat(playhead.Stamp).IsEqual(101.0);
        AssertThat(playhead.Rate > 0.9).IsTrue();

        // Next guest tick (101) emits a prev == cur cut (Balverine SlowDown / AttackPounce / JumpUp).
        // Even though _stamp already equals tick (101), current advanced past _current while Rate was non-zero.
        playhead.Observe(0.200000, 0.200000, 101u, 1.0, false, cut: true, drawTick: 100.5);
        AssertThat(playhead.Rate > 0.9).IsTrue();
    }

    [TestCase]
    public void TestShouldFreewheelChannelDetectsFadingRunnerUp()
    {
        // Fading runner-up primary has its guest time pair frozen while RecordCurrent decreases.
        AssertBool(Engine_ClipAnimator.ShouldFreewheelChannel(
            seen: true, isPropRig: false, isRunner: true, isWinner: false,
            recordPrevious: 0.8f, recordCurrent: 0.6f)).IsTrue();

        // Active winner or non-decreasing runner-up stays steered by the guest.
        AssertBool(Engine_ClipAnimator.ShouldFreewheelChannel(
            seen: true, isPropRig: false, isRunner: false, isWinner: true,
            recordPrevious: 0.8f, recordCurrent: 0.6f)).IsFalse();
        AssertBool(Engine_ClipAnimator.ShouldFreewheelChannel(
            seen: true, isPropRig: false, isRunner: true, isWinner: false,
            recordPrevious: 0.5f, recordCurrent: 0.5f)).IsFalse();

        // Unseen channels and prop rigs freewheel.
        AssertBool(Engine_ClipAnimator.ShouldFreewheelChannel(
            seen: false, isPropRig: false, isRunner: false, isWinner: false,
            recordPrevious: 1.0f, recordCurrent: 1.0f)).IsTrue();
        AssertBool(Engine_ClipAnimator.ShouldFreewheelChannel(
            seen: true, isPropRig: true, isRunner: false, isWinner: true,
            recordPrevious: 1.0f, recordCurrent: 1.0f)).IsTrue();
    }

    [TestCase]
    public void TestGameEntitiesShouldPoseInViewAndVisibleExtentCadence()
    {
        AssertBool(Refii.Game.GameEntities.ShouldPoseInView(
            principal: false, highlighted: true, viewVisible: false)).IsTrue();
        AssertBool(Refii.Game.GameEntities.ShouldPoseInView(
            principal: true, highlighted: false, viewVisible: false)).IsTrue();
        AssertBool(Refii.Game.GameEntities.ShouldPoseInView(
            principal: false, highlighted: false, viewVisible: true)).IsTrue();
        AssertBool(Refii.Game.GameEntities.ShouldPoseInView(
            principal: false, highlighted: false, viewVisible: false)).IsFalse();

        AssertThat(Refii.Game.GameEntities.VisibleExtentCadence(heldStreak: 10, highlighted: true))
            .IsEqual(Refii.Game.GameEntities.ExtentHighlightedRestateTicks);
        AssertThat(Refii.Game.GameEntities.VisibleExtentCadence(heldStreak: 2, highlighted: false)).IsEqual(300);
        AssertThat(Refii.Game.GameEntities.VisibleExtentCadence(heldStreak: 1, highlighted: false)).IsEqual(30);
    }

    [TestCase]
    public void TestShadowDirtyBitsetCapacityAndMultiWordAccess()
    {
        ulong[] bits = System.Array.Empty<ulong>();
        Engine_ClipAnimator.EnsureBitCapacity(ref bits, 0);
        AssertThat(bits.Length).IsEqual(0);
        AssertBool(Engine_ClipAnimator.HasBit(bits, 0)).IsFalse();

        Engine_ClipAnimator.EnsureBitCapacity(ref bits, 65);
        AssertThat(bits.Length).IsEqual(2);
        Engine_ClipAnimator.SetBit(bits, 0);
        Engine_ClipAnimator.SetBit(bits, 63);
        Engine_ClipAnimator.SetBit(bits, 64);

        AssertBool(Engine_ClipAnimator.HasBit(bits, 0)).IsTrue();
        AssertBool(Engine_ClipAnimator.HasBit(bits, 63)).IsTrue();
        AssertBool(Engine_ClipAnimator.HasBit(bits, 64)).IsTrue();
        AssertBool(Engine_ClipAnimator.HasBit(bits, 62)).IsFalse();

        // Growing capacity preserves earlier dirty bits.
        Engine_ClipAnimator.EnsureBitCapacity(ref bits, 130);
        AssertThat(bits.Length).IsEqual(3);
        Engine_ClipAnimator.SetBit(bits, 127);
        AssertBool(Engine_ClipAnimator.HasBit(bits, 0)).IsTrue();
        AssertBool(Engine_ClipAnimator.HasBit(bits, 64)).IsTrue();
        AssertBool(Engine_ClipAnimator.HasBit(bits, 127)).IsTrue();
    }

    [TestCase]
    public void TestResolveSkinScaleNeverSquaresClipScaleAndPreservesProceduralHelpers()
    {
        // Bug 1: once a clip has scaled a bone (e.g. Demon Door Pose 0.1 or Spawn overshoot 1.305),
        // the host owns its scale directly instead of compounding with FoldedLane.
        var asleep = new Vector3(1f, 1f, 0.1f);
        AssertThat(Engine_ClipAnimator.ResolveSkinScale(
            boneEverClipScaled: true,
            laneCapturesSeen: 5,
            guestLane: asleep,
            recordAtCapture: Vector3.One,
            finalScale: asleep).IsEqualApprox(asleep)).IsTrue();

        var overshoot = new Vector3(1f, 1f, 1.305f);
        AssertThat(Engine_ClipAnimator.ResolveSkinScale(
            boneEverClipScaled: true,
            laneCapturesSeen: 5,
            guestLane: overshoot,
            recordAtCapture: Vector3.One,
            finalScale: overshoot).IsEqualApprox(overshoot)).IsTrue();

        // Hard-cut from Pose (0.1) to unscaled SpeechIdleLower (1.0): ignores stale 0.1 lane.
        AssertThat(Engine_ClipAnimator.ResolveSkinScale(
            boneEverClipScaled: true,
            laneCapturesSeen: 5,
            guestLane: asleep,
            recordAtCapture: Vector3.One,
            finalScale: Vector3.One).IsEqualApprox(Vector3.One)).IsTrue();

        // Non-clip-scaled Fable 3 collapsed helper stays collapsed via SkinScale.
        var tall = new Vector3(1.2f, 1.2f, 1.2f);
        var collapsed = new Vector3(3e-5f, 3e-5f, 3e-5f) * tall;
        Vector3 resolvedHelper = Engine_ClipAnimator.ResolveSkinScale(
            boneEverClipScaled: false,
            laneCapturesSeen: 5,
            guestLane: collapsed,
            recordAtCapture: tall,
            finalScale: tall);
        AssertThat(resolvedHelper.IsEqualApprox(collapsed)).IsTrue();
        AssertThat(resolvedHelper.X < 1e-3f).IsTrue();

        // Non-clip-scaled Fable 2 exact-zero collapsed bone stays zero.
        AssertThat(Engine_ClipAnimator.ResolveSkinScale(
            boneEverClipScaled: false,
            laneCapturesSeen: 5,
            guestLane: Vector3.Zero,
            recordAtCapture: Vector3.One,
            finalScale: Vector3.One).IsEqualApprox(Vector3.Zero)).IsTrue();

        // Before any lane capture, finalScale is bound directly.
        AssertThat(Engine_ClipAnimator.ResolveSkinScale(
            boneEverClipScaled: false,
            laneCapturesSeen: 0,
            guestLane: asleep,
            recordAtCapture: Vector3.One,
            finalScale: overshoot).IsEqualApprox(overshoot)).IsTrue();
    }

    [TestCase]
    public void TestApplyParentScaleToPositionsMatchesGuestSub821E5AC0()
    {
        // Bug 2: Shadow_Head (scale 1, 1, 0.1) scales child Shadow_nose / Shadow_jaw translations;
        // root (parent -1) remains unchanged.
        int[] parents = [-1, 0, 1];
        Vector3[] parentScales =
        [
            new(1f, 1f, 0.1f),
            new(1f, 1f, 0.1f),
            Vector3.One,
        ];
        Vector3[] positions =
        [
            new(0f, 2.0f, 3.0f),
            new(0f, -0.05f, -1.71f),
            new(0f, -0.04f, -1.30f),
        ];

        Engine_ClipAnimator.ApplyParentScaleToPositions(parents, parentScales, positions);

        AssertThat(positions[0].IsEqualApprox(new Vector3(0f, 2.0f, 3.0f))).IsTrue();
        AssertThat(positions[1].IsEqualApprox(new Vector3(0f, -0.05f, -0.171f))).IsTrue();
        AssertThat(positions[2].IsEqualApprox(new Vector3(0f, -0.04f, -0.130f))).IsTrue();
    }

    [TestCase]
    public void TestBlendOverlayScalePreservesPrimaryScaleWhenOverlayUnscaled()
    {
        // Bug 3: unscaled partial-body overlays (Phonemes) have overlayScaleWeight == 0 and must
        // leave primary bone scale untouched instead of resetting masked bones to Vector3.One.
        var primaryAccum = new Vector3(1f, 1f, 0.285f);
        float primaryWeight = 1.0f;
        Engine_ClipAnimator.BlendOverlayScale(
            ref primaryAccum,
            ref primaryWeight,
            overlayScaleAccum: Vector3.Zero,
            overlayScaleWeight: 0f,
            boneBlendWeight: 1.0f);
        AssertThat(primaryAccum.IsEqualApprox(new Vector3(1f, 1f, 0.285f))).IsTrue();
        AssertThat(primaryWeight).IsEqual(1.0f);

        // An overlay that genuinely authors scale tracks still blends cleanly.
        Engine_ClipAnimator.BlendOverlayScale(
            ref primaryAccum,
            ref primaryWeight,
            overlayScaleAccum: new Vector3(1f, 1f, 0.8f) * 0.5f,
            overlayScaleWeight: 0.5f,
            boneBlendWeight: 0.5f);
        AssertThat(primaryAccum.IsEqualApprox(new Vector3(1f, 1f, 0.5425f))).IsTrue();
        AssertThat(primaryWeight).IsEqual(1.0f);
    }

    [TestCase]
    public void TestAllSparseScalesOwnedByClipSkipsRedundantGuestLanes()
    {
        int[] guestToModel = [0, 1, -1, 2];
        bool[] boneEverClipScaled = [true, true, false];

        // Empty sparse scales must not skip (so TakeSparseStatedLanes can clear active lanes).
        AssertBool(Engine_ClipAnimator.AllSparseScalesOwnedByClip(
            ReadOnlySpan<HostBridge.SparseScale>.Empty,
            guestToModel,
            boneEverClipScaled,
            anyBoneEverClipScaled: true)).IsFalse();

        HostBridge.SparseScale[] clipAndUnmapped =
        [
            new() { GuestBone = 0, Sx = 1f, Sy = 0.2f, Sz = 1f },
            new() { GuestBone = 1, Sx = 1f, Sy = 0.2f, Sz = 1f },
            new() { GuestBone = 2, Sx = 1f, Sy = 0.2f, Sz = 1f }, // unmapped
        ];

        // Not skipped before any bone on the entity has clip scale ownership.
        AssertBool(Engine_ClipAnimator.AllSparseScalesOwnedByClip(
            clipAndUnmapped,
            guestToModel,
            boneEverClipScaled,
            anyBoneEverClipScaled: false)).IsFalse();

        // Skipped once every mapped sparse bone is clip-owned (unmapped guest bone 2 ignored).
        AssertBool(Engine_ClipAnimator.AllSparseScalesOwnedByClip(
            clipAndUnmapped,
            guestToModel,
            boneEverClipScaled,
            anyBoneEverClipScaled: true)).IsTrue();

        // Adding guest bone 3 (mapped to model bone 2, which is not clip-owned) must NOT skip.
        HostBridge.SparseScale[] mixedWithProcedural =
        [
            new() { GuestBone = 0, Sx = 1f, Sy = 0.2f, Sz = 1f },
            new() { GuestBone = 3, Sx = 3e-5f, Sy = 3e-5f, Sz = 3e-5f },
        ];
        AssertBool(Engine_ClipAnimator.AllSparseScalesOwnedByClip(
            mixedWithProcedural,
            guestToModel,
            boneEverClipScaled,
            anyBoneEverClipScaled: true)).IsFalse();
    }
}
