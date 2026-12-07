using System;
using System.Collections.Generic;
using GdUnit4;
using Godot;
using Refii.Core;
using Refii.Entities;
using Refii.Models;
using Refii.Textures;
using static GdUnit4.Assertions;

namespace Refii.Tests;

[TestSuite]
public sealed class HitchAndStabilityFixesTests
{
    private static Plane[] MakeUnitBoxFrustum() =>
        new[]
        {
            new Plane(new Vector3(0f, 0f, 1f), 1f),
            new Plane(new Vector3(0f, 0f, -1f), 100f),
            new Plane(new Vector3(-1f, 0f, 0f), 20f),
            new Plane(new Vector3(1f, 0f, 0f), 20f),
            new Plane(new Vector3(0f, -1f, 0f), 20f),
            new Plane(new Vector3(0f, 1f, 0f), 20f),
        };

    [TestCase]
    public void PairPlayhead_DrawAlphaClampedAndDedupsCounterReadsWithinFrame()
    {
        var nonCarry = new Engine_PairPlayhead(50_000.0, carry: false);
        nonCarry.Swap(100_000.0);
        nonCarry.Swap(120_000.0);

        double drawAlpha = nonCarry.DrawAlpha(120_000.0);
        AssertThat(drawAlpha).IsGreaterEqual(0.0);
        AssertThat(nonCarry.Floored).IsEqual(1L);

        // Repeated DrawAlpha / Alpha reads on the same frame and anchor must not inflate Floored.
        _ = nonCarry.DrawAlpha(120_000.0);
        _ = nonCarry.Alpha(120_000.0);
        AssertThat(nonCarry.Floored).IsEqual(1L);

        var carry = new Engine_PairPlayhead(50_000.0, carry: true);
        carry.Swap(100_000.0);
        carry.Swap(150_000.0);

        double heldAlpha = carry.DrawAlpha(300_000.0);
        AssertThat(heldAlpha).IsEqualApprox(Engine_PairPlayhead.Ceiling, 1e-6);
        AssertThat(carry.Extrapolated).IsEqual(1L);
        AssertThat(carry.Held).IsEqual(1L);

        _ = carry.DrawAlpha(300_000.0);
        _ = carry.Alpha(300_000.0);
        AssertThat(carry.Extrapolated).IsEqual(1L);
        AssertThat(carry.Held).IsEqual(1L);
    }

    [TestCase]
    public void TickTimeline_ThreeSampleRingInterpolatesOlderOnNegativeAlphaAndTwoSampleClamps()
    {
        // Two-sample timeline: negative drawTick delta before _previousStamp must clamp at _previous,
        // never extrapolate backward below previous position.
        var twoSample = new Engine_TickTimeline();
        twoSample.Reset(11.0, new Transform3D(Basis.Identity, new Vector3(10f, 0f, 0f)));
        twoSample.Observe(12.0, new Transform3D(Basis.Identity, new Vector3(20f, 0f, 0f)));
        Transform3D clamped = twoSample.Advance(1_000_000UL, 10.5);
        AssertThat(clamped.Origin.X).IsEqualApprox(10f, 1e-4f);

        // Three-sample timeline: settle near _previous (10), then observe Newest (20) so _older=0, _prev=10,
        // and advance at drawTick=10.5 -> pulls toward _older->_previous midpoint (5) rather than negative or stuck.
        var threeSample = new Engine_TickTimeline();
        threeSample.Reset(10.0, new Transform3D(Basis.Identity, new Vector3(0f, 0f, 0f)));
        threeSample.Observe(11.0, new Transform3D(Basis.Identity, new Vector3(10f, 0f, 0f)));
        ulong clock = 1_000_000UL;
        for (int i = 0; i < 40; i++)
        {
            clock += 16_667UL;
            threeSample.Advance(clock, 11.0);
        }

        threeSample.Observe(12.0, new Transform3D(Basis.Identity, new Vector3(20f, 0f, 0f)));
        Transform3D beforeObs = threeSample.Advance(clock + 16_667UL, 11.0);
        Transform3D interpOlder = threeSample.Advance(clock + 33_334UL, 10.5);
        AssertThat(interpOlder.Origin.X).IsLess(beforeObs.Origin.X);
        AssertThat(interpOlder.Origin.X).IsGreaterEqual(0f);
    }

    [TestCase]
    public void DrawnFrame_BlendClampsTwoSampleNegativeAlphaAndUsesOlderWhenAvailable()
    {
        var older = new Transform3D(Basis.Identity, new Vector3(0f, 0f, 0f));
        var previous = new Transform3D(Basis.Identity, new Vector3(10f, 0f, 0f));
        var stated = new Transform3D(Basis.Identity, new Vector3(20f, 0f, 0f));

        AssertThat(Engine_DrawnFrame.Blend(previous, stated, -0.5f).Origin.X).IsEqualApprox(10f, 1e-4f);
        AssertThat(Engine_DrawnFrame.Blend(older, previous, stated, hasOlder: false, -0.5f).Origin.X).IsEqualApprox(10f, 1e-4f);
        AssertThat(Engine_DrawnFrame.Blend(older, previous, stated, hasOlder: true, -0.5f).Origin.X).IsEqualApprox(5f, 1e-4f);
    }

    [TestCase]
    public void MdlLodCensus_IsSkinnedMeshRequiresSkinOrValidSkeletonNode()
    {
        AssertThat(Engine_MdlLodCensus.IsSkinnedMesh(false, false)).IsFalse();
        AssertThat(Engine_MdlLodCensus.IsSkinnedMesh(true, false)).IsTrue();
        AssertThat(Engine_MdlLodCensus.IsSkinnedMesh(false, true)).IsTrue();
    }

    [TestCase]
    public void FramePhases_IsIntentionalCapFrameFiltersBackgroundAndCappedFrames()
    {
        AssertThat(Engine_FramePhases.IsIntentionalCapFrame(33.4, maxFps: 30, unfocused: false)).IsTrue();
        AssertThat(Engine_FramePhases.IsIntentionalCapFrame(200.0, maxFps: 30, unfocused: true)).IsTrue();
        AssertThat(Engine_FramePhases.IsIntentionalCapFrame(40.0, maxFps: 0, unfocused: false)).IsFalse();
        AssertThat(Engine_FramePhases.IsIntentionalCapFrame(120.0, maxFps: 30, unfocused: false)).IsFalse();
    }

    [TestCase]
    public void VisibilityOracle_DistanceCulledVsVisibleFarByCategory()
    {
        Engine_VisibilityOracle.Clear();
        try
        {
            Plane[] planes = MakeUnitBoxFrustum();
            Engine_VisibilityOracle.SetTestView(0, true, Vector3.Zero, Vector3.Forward, planes);

            var farPos = new Vector3(0f, 0f, -60f);
            var half = new Vector3(0.5f, 0.5f, 0.5f);

            int slotCloth = Engine_VisibilityOracle.Register(Engine_VisibilityOracle.VisibilityCategory.Cloth, farPos, half, 2f, 40f);
            int slotFx = Engine_VisibilityOracle.Register(Engine_VisibilityOracle.VisibilityCategory.Fx, farPos, half, 2f, 40f);
            int slotVol = Engine_VisibilityOracle.Register(Engine_VisibilityOracle.VisibilityCategory.Volumetric, farPos, half, 2f, 40f);
            int slotLight = Engine_VisibilityOracle.Register(Engine_VisibilityOracle.VisibilityCategory.Light, farPos, half, 2f, 40f);
            int slotChar = Engine_VisibilityOracle.Register(Engine_VisibilityOracle.VisibilityCategory.Character, farPos, half, 2f, 40f);

            _ = Engine_VisibilityOracle.Query(slotCloth);
            _ = Engine_VisibilityOracle.Query(slotFx);
            _ = Engine_VisibilityOracle.Query(slotVol);
            _ = Engine_VisibilityOracle.Query(slotLight);
            _ = Engine_VisibilityOracle.Query(slotChar);

            Engine_VisibilityOracle.CategoryBreakdown[] rows = Engine_VisibilityOracle.GetCategoryBreakdowns();

            AssertThat(rows[(int)Engine_VisibilityOracle.VisibilityCategory.Cloth].DistanceCulled).IsEqual(1);
            AssertThat(rows[(int)Engine_VisibilityOracle.VisibilityCategory.Cloth].VisibleFar).IsEqual(0);
            AssertThat(rows[(int)Engine_VisibilityOracle.VisibilityCategory.Fx].DistanceCulled).IsEqual(1);
            AssertThat(rows[(int)Engine_VisibilityOracle.VisibilityCategory.Fx].VisibleFar).IsEqual(0);
            AssertThat(rows[(int)Engine_VisibilityOracle.VisibilityCategory.Volumetric].DistanceCulled).IsEqual(1);
            AssertThat(rows[(int)Engine_VisibilityOracle.VisibilityCategory.Volumetric].VisibleFar).IsEqual(0);

            AssertThat(rows[(int)Engine_VisibilityOracle.VisibilityCategory.Light].VisibleFar).IsEqual(1);
            AssertThat(rows[(int)Engine_VisibilityOracle.VisibilityCategory.Light].DistanceCulled).IsEqual(0);
            AssertThat(rows[(int)Engine_VisibilityOracle.VisibilityCategory.Character].VisibleFar).IsEqual(1);
            AssertThat(rows[(int)Engine_VisibilityOracle.VisibilityCategory.Character].DistanceCulled).IsEqual(0);
        }
        finally
        {
            Engine_VisibilityOracle.Clear();
        }
    }

    [TestCase]
    public void TexLibrary_SelectLruKeysToEvictEvictsOldestFirstUntilWithinBudget()
    {
        var items = new List<(string Key, long Bytes, long LastAccess)>
        {
            ("newest", 300L, 30L),
            ("oldest", 500L, 10L),
            ("mid", 400L, 20L),
        };

        List<string> evictOne = Engine_TexLibrary.SelectLruKeysToEvict(items, budgetBytes: 700L);
        AssertThat(evictOne.Count).IsEqual(1);
        AssertThat(evictOne[0]).IsEqual("oldest");

        List<string> evictTwo = Engine_TexLibrary.SelectLruKeysToEvict(items, budgetBytes: 350L);
        AssertThat(evictTwo.Count).IsEqual(2);
        AssertThat(evictTwo[0]).IsEqual("oldest");
        AssertThat(evictTwo[1]).IsEqual("mid");
    }
}
