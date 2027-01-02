namespace Refii.Tests;

using System;
using System.Linq;
using System.Collections.Generic;
using GdUnit4;
using static GdUnit4.Assertions;
using Godot;
using Refii.Core;

[TestSuite]
public class EngineTickTimelineTests
{
    [TestCase]
    public void TestResetAndAdvanceWithoutObserveDoesNotThrow()
    {
        var timeline = new Engine_TickTimeline(stillWhenUnchanged: true);
        var initialTransform = new Transform3D(Basis.Identity, new Vector3(10f, 20f, 30f));
        float initialFov = 45f;

        timeline.Reset(100.0, initialTransform, initialFov);
        AssertThat(timeline.Empty).IsFalse();
        AssertThat(timeline.Newest.Origin).IsEqual(new Vector3(10f, 20f, 30f));
        AssertThat(timeline.DrawnScalar).IsEqual(45f);

        // Advance must not throw ArgumentException: Argument is not normalized. (Parameter 'axis')
        Transform3D drawn1 = timeline.Advance(1_000_000UL, 100.0);
        AssertThat(drawn1.Origin).IsEqual(new Vector3(10f, 20f, 30f));

        Transform3D drawn2 = timeline.Advance(1_016_666UL, 100.25);
        AssertThat(drawn2.Origin).IsEqual(new Vector3(10f, 20f, 30f));
        AssertThat(timeline.DrawnScalar).IsEqual(45f);
    }

    [TestCase]
    public void TestObserveZeroDeltaRotationDoesNotThrow()
    {
        var timeline = new Engine_TickTimeline(stillWhenUnchanged: true);
        var initialTransform = Transform3D.Identity;

        timeline.Reset(10.0, initialTransform);

        // Observing identity / unchanged transform
        timeline.Observe(11.0, initialTransform);

        // Advancing over time should produce valid transform without throwing
        for (int i = 0; i < 5; i++)
        {
            ulong usec = (ulong)(10_000_000 + (i * 16_666));
            Transform3D drawn = timeline.Advance(usec, 11.0 + (i * 0.1));
            AssertThat(drawn.Origin.IsZeroApprox()).IsTrue();
            AssertThat(drawn.Basis.GetRotationQuaternion().IsEqualApprox(Quaternion.Identity)).IsTrue();
        }
    }

    [TestCase]
    public void TestTinyRotationAndUnnormalizedAxesDoNotThrow()
    {
        var timeline = new Engine_TickTimeline(stillWhenUnchanged: true);
        timeline.Reset(0.0, Transform3D.Identity);

        // Extremely small rotation that could result in near-zero angle or axis precision issues
        var tinyRotation = new Transform3D(new Basis(Vector3.Up, 1e-5f), new Vector3(1f, 0f, 0f));
        timeline.Observe(1.0, tinyRotation);

        ulong startUsec = 5_000_000UL;
        for (int i = 1; i <= 10; i++)
        {
            ulong nowUsec = startUsec + (ulong)(i * 16_666);
            double drawTick = 1.0 + (i * 0.05);

            Transform3D drawn = timeline.Advance(nowUsec, drawTick);
            AssertThat(float.IsNaN(drawn.Origin.X)).IsFalse();
            AssertThat(float.IsNaN(drawn.Basis.X.X)).IsFalse();
        }
    }

    [TestCase]
    public void TestStandardMovementAndRotationAdvance()
    {
        var timeline = new Engine_TickTimeline(stillWhenUnchanged: true);
        timeline.Reset(0.0, Transform3D.Identity);

        // Move 2 meters and rotate 90 degrees around Y axis
        var targetBasis = new Basis(Vector3.Up, Mathf.Pi * 0.5f);
        var targetTransform = new Transform3D(targetBasis, new Vector3(2f, 0f, 0f));

        timeline.Observe(1.0, targetTransform);

        ulong startUsec = 10_000_000UL;
        Transform3D lastDrawn = timeline.Advance(startUsec, 0.0);

        for (int i = 1; i <= 30; i++)
        {
            ulong nowUsec = startUsec + (ulong)(i * 16_666);
            double drawTick = i * (1.0 / 30.0);

            Transform3D drawn = timeline.Advance(nowUsec, drawTick);
            AssertThat(float.IsNaN(drawn.Origin.X)).IsFalse();
            lastDrawn = drawn;
        }

        // After advancing to drawTick ~ 1.0, origin should move towards 2.0
        AssertThat(lastDrawn.Origin.X).IsGreater(0.5f);
    }

    [TestCase]
    public void TestMultiTickCivilianMovementDoesNotStallBetweenStrides()
    {
        var timeline = new Engine_TickTimeline(stillWhenUnchanged: true);
        timeline.Reset(10.0, Transform3D.Identity);

        // Civilian NPC updates every 3 game ticks (5 Hz): tick 10 -> tick 13 -> tick 16
        timeline.Observe(13.0, new Transform3D(Basis.Identity, new Vector3(0.6f, 0f, 0f)));

        ulong usec = 1_000_000UL;
        // Advance across the 3-tick interval while wall clock moves within the active window.
        Transform3D mid1 = timeline.Advance(usec + 33_333UL, 12.5);
        Transform3D mid2 = timeline.Advance(usec + 66_666UL, 13.5);
        Transform3D mid3 = timeline.Advance(usec + 100_000UL, 14.4);

        AssertThat(timeline.Settled).IsFalse();
        AssertThat(mid2.Origin.X).IsGreater(mid1.Origin.X);
        AssertThat(mid3.Origin.X).IsGreater(mid2.Origin.X);
    }

    [TestCase]
    public void TestOverdueRotationAndPositionSettlesToNewest()
    {
        var timeline = new Engine_TickTimeline(stillWhenUnchanged: true);
        timeline.Reset(10.0, Transform3D.Identity);

        var rotatedTarget = new Transform3D(new Basis(Vector3.Up, 0.45f), new Vector3(0.4f, 0f, -0.2f));
        timeline.Observe(11.0, rotatedTarget);

        ulong usec = 1_000_000UL;
        // Advance past the overdue threshold (drawTick > 11.0 + 1.0 + Lead) without further Observe calls.
        for (int i = 1; i <= 120 && !timeline.Settled; i++)
        {
            usec += 16_666UL;
            double drawTick = 11.0 + (i * 0.25);
            timeline.Advance(usec, drawTick);
        }

        AssertThat(timeline.Settled).IsTrue();
        AssertThat(timeline.Newest.Origin.IsEqualApprox(new Vector3(0.4f, 0f, -0.2f))).IsTrue();
    }

    [TestCase]
    public void TestClearResetsStateAndSameTickUnchangedObserveEarlyOuts()
    {
        var timeline = new Engine_TickTimeline(stillWhenUnchanged: true);
        var x0 = new Transform3D(Basis.Identity, new Vector3(1f, 2f, 3f));
        var x1 = new Transform3D(new Basis(Vector3.Up, 0.25f), new Vector3(2f, 2f, 3f));

        timeline.Reset(10.0, x0, 50f);
        timeline.Advance(1_000_000UL, 10.0);
        timeline.Observe(11.0, x1, 50f);
        Transform3D midFirst = timeline.Advance(1_016_666UL, 10.25);

        // Identical (tick, sample, scalar) repeat must be ignored without throwing off interpolation.
        timeline.Observe(11.0, x1, 50f);
        Transform3D midSecond = timeline.Advance(1_016_666UL, 10.25);
        AssertThat(midSecond.Origin.IsEqualApprox(midFirst.Origin)).IsTrue();

        timeline.Clear();
        var fresh = new Transform3D(Basis.Identity, new Vector3(-4f, 1f, 9f));
        timeline.Observe(25.0, fresh, 75f);
        AssertThat(timeline.Settled).IsTrue();
        AssertThat(timeline.Newest.Origin.IsEqualApprox(fresh.Origin)).IsTrue();
        AssertThat(timeline.NewestScalar).IsEqual(75f);
    }

    [TestCase]
    public void TestUnattachedFxTimelineDoesNotExtrapolateBeyondTargetWhileCharacterLeadPersists()
    {
        // Sparse FX timelines (stillWhenUnchanged: false) clamp <= Newest so unattached trails never overshoot and snap back.
        var fxTimeline = new Engine_TickTimeline(stillWhenUnchanged: false);
        fxTimeline.Reset(10.0, new Transform3D(Basis.Identity, new Vector3(0f, 0f, 0f)));
        fxTimeline.Advance(1_000_000UL, 10.0);
        fxTimeline.Observe(11.0, new Transform3D(Basis.Identity, new Vector3(1.0f, 0f, 0f)));
        fxTimeline.Advance(1_066_666UL, 11.0);
        fxTimeline.Observe(12.0, new Transform3D(Basis.Identity, new Vector3(2.0f, 0f, 0f)));
        fxTimeline.Advance(1_133_333UL, 12.0);
        Transform3D fxDrawn = fxTimeline.Advance(1_300_000UL, 13.4);
        AssertThat(fxDrawn.Origin.X).IsBetween(0.5f, 2.0001f);

        // Moving entity timelines (stillWhenUnchanged: true) glide smoothly past their newest arrival during short gaps.
        var entityTimeline = new Engine_TickTimeline(stillWhenUnchanged: true);
        entityTimeline.Reset(10.0, new Transform3D(Basis.Identity, new Vector3(0f, 0f, 0f)));
        entityTimeline.Advance(1_000_000UL, 10.0);
        entityTimeline.Observe(11.0, new Transform3D(Basis.Identity, new Vector3(1.0f, 0f, 0f)));
        entityTimeline.Advance(1_066_666UL, 11.0);
        entityTimeline.Observe(12.0, new Transform3D(Basis.Identity, new Vector3(2.0f, 0f, 0f)));
        Transform3D entityAt12 = entityTimeline.Advance(1_133_333UL, 12.0);
        Transform3D entityCoast = entityTimeline.Advance(1_233_333UL, 13.4);
        AssertThat(entityCoast.Origin.X).IsGreater(entityAt12.Origin.X);
    }

    [TestCase]
    public void ATickLockedBodyThatStoppedDoesNotReplayItsLastStep()
    {
        Transform3D end = new Transform3D(Basis.Identity, new Vector3(1f, 0f, 0f));
        Engine_TickTimeline timeline = new Engine_TickTimeline();
        timeline.Reset(100.0, Transform3D.Identity);
        timeline.Observe(101.0, end);

        float furthest = timeline.AdvanceTickLocked(100.9).Origin.X;

        for (int tick = 102; tick <= 105; ++tick)
        {
            timeline.Observe(tick, end);

            foreach (double phase in new[] { 0.0, 0.25, 0.5, 0.75 })
            {
                float drawn = timeline.AdvanceTickLocked(tick - 1.0 + phase).Origin.X;
                AssertThat(drawn).IsGreaterEqual(furthest);
                furthest = drawn;
            }
        }

        AssertThat(furthest).IsEqualApprox(1f, 1e-4f);
    }

    [TestCase(0.0)]
    [TestCase(0.25)]
    [TestCase(0.6)]
    public void ACutsceneThatTakesOverAMovingBodyDoesNotPullItBack(double takeover)
    {
        const double ticksPerFrame = 0.25;
        const double usecPerTick = 1_000_000.0 / 15.0;
        Engine_TickTimeline timeline = new Engine_TickTimeline();
        timeline.Reset(0.0, Transform3D.Identity);
        double drawTick = -1.0;
        float furthest = 0f;

        for (int tick = 1; tick <= 20; ++tick)
        {
            timeline.Observe(tick, new Transform3D(Basis.Identity, new Vector3(tick * 0.25f, 0f, 0f)));

            for (int frame = 0; frame < 4; ++frame)
            {
                double at = tick + (frame * ticksPerFrame);
                drawTick = at - 2.0 + takeover;
                furthest = timeline.Advance((ulong)(1_000_000.0 + (at * usecPerTick)), drawTick).Origin.X;
            }
        }

        timeline.Observe(21.0, new Transform3D(Basis.Identity, new Vector3(6f, 0f, 0f)));

        while (21.0 > drawTick)
        {
            drawTick += ticksPerFrame;
            float drawn = timeline.AdvanceTickLocked(drawTick).Origin.X;
            AssertThat(drawn).IsGreaterEqual(furthest);
            furthest = drawn;
        }

        AssertThat(furthest).IsEqualApprox(6f, 1e-4f);
    }

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    public void ABodyThatStopsIsNotDrawnPastItsStop(int frameOffset)
    {
        const int framesPerTick = 4;
        const int stopTick = 20;
        const float metresPerTick = 0.33f;
        const double usecPerFrame = 1_000_000.0 / 60.0;
        Engine_TickTimeline timeline = new Engine_TickTimeline();
        timeline.Reset(0.0, Transform3D.Identity);
        float stop = stopTick * metresPerTick;
        float furthest = 0f;

        for (int frame = 1; frame <= 40 * framesPerTick; ++frame)
        {
            int tick = (frame + frameOffset) / framesPerTick;
            float stated = Math.Min(tick, stopTick) * metresPerTick;
            timeline.Observe(tick, new Transform3D(Basis.Identity, new Vector3(stated, 0f, 0f)));
            float drawn = timeline.Advance((ulong)(1_000_000.0 + (frame * usecPerFrame))).Origin.X;
            AssertThat(drawn).IsLess(stop + 1e-3f);
            AssertThat(drawn).IsGreater(furthest - 1e-3f);
            furthest = Math.Max(furthest, drawn);
        }

        AssertThat(timeline.Settled).IsTrue();
        AssertThat(furthest).IsEqualApprox(stop, 1e-3f);
    }

    private static float FurthestPastTheStop(Vector3[] lastSteps, int frameOffset)
    {
        const int framesPerTick = 4;
        const int walkTicks = 20;
        const double usecPerFrame = 1_000_000.0 / 60.0;
        Vector3 walk = new Vector3(0.33f, 0f, 0f);
        List<Vector3> stated = Enumerable.Range(0, walkTicks + 1).Select(tick => walk * tick).ToList();

        foreach (Vector3 step in lastSteps)
        {
            stated.Add(stated[^1] + step);
        }

        Engine_TickTimeline timeline = new Engine_TickTimeline();
        timeline.Reset(0.0, Transform3D.Identity);
        float furthest = 0f;

        for (int frame = 1; frame <= (stated.Count + 20) * framesPerTick; ++frame)
        {
            int tick = (frame + frameOffset) / framesPerTick;
            timeline.Observe(tick, new Transform3D(Basis.Identity, stated[Math.Min(tick, stated.Count - 1)]));
            furthest = Math.Max(furthest, timeline.Advance((ulong)(1_000_000.0 + (frame * usecPerFrame))).Origin.X);
        }

        AssertThat(timeline.Settled).IsTrue();
        return furthest - stated.Max(at => at.X);
    }

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    public void AStoppedBodyThatSettlesByAHairIsNotDrawnPastItsStop(int frameOffset)
    {
        Vector3[] settling = [new Vector3(0f, -0.0005f, 0.0004f)];
        AssertThat(FurthestPastTheStop(settling, frameOffset)).IsLess(0.005f);
    }

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    public void ABodyThatSlowsDownAndDriftsAsideIsNotCarriedOnByItsOldSpeed(int frameOffset)
    {
        Vector3[] slowing =
        [
            new Vector3(0.11f, 0f, 0.02f),
            new Vector3(0.03f, 0f, 0.04f),
            new Vector3(0.01f, 0f, 0.02f),
            new Vector3(0.002f, 0f, 0.005f),
        ];
        AssertThat(FurthestPastTheStop(slowing, frameOffset)).IsLess(0.03f);
    }
}
