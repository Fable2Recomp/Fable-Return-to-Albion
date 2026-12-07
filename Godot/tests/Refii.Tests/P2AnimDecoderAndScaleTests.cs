namespace Refii.Tests;

using System;
using GdUnit4;
using Godot;
using Refii.Entities;
using Refii.Host;
using static GdUnit4.Assertions;

/// <summary>
/// Headless P2A tests covering zero-alloc Mode-3 bitmask decoding in <see cref="Refii.Animations.Engine_AnimDecoder"/>
/// and sparse scale-lane updates in <see cref="Engine_EntitySkeleton.ApplySparseScaleDeltas"/>.
/// </summary>
[TestSuite]
public sealed class P2AnimDecoderAndScaleTests
{
    [TestCase]
    public void DecodeMode3_UsesBitmaskWithoutPerChannelHeapArray()
    {
        string src = RepoSourceHelper.ReadGodotFile("src/Engine/animation/Engine_AnimDecoder.cs");
        AssertThat(src.Contains("frameWrittenMask", StringComparison.Ordinal)).IsTrue();
        AssertThat(src.Contains("new bool[SamplesPerBlock]", StringComparison.Ordinal)).IsFalse();
    }

    [TestCase]
    public void ApplySparseScaleDeltas_FastPathsUnit_PreservesDemonDoorAndHelperScales_AndResetsCleanly()
    {
        int[] modelToGuest = [0, 1, 2, 3];
        var guestScratch = new Vector3[4];
        var newestScale = new Vector3[4];
        Array.Fill(newestScale, Vector3.One);
        bool hasNonUnit = false;

        // Fast path: empty sparse list while already unit performs no update and returns false.
        bool changedEmpty = Engine_EntitySkeleton.ApplySparseScaleDeltas(
            ReadOnlySpan<HostBridge.SparseScale>.Empty,
            modelToGuest,
            guestBoneCount: 4,
            guestScratch,
            newestScale,
            ref hasNonUnit);
        AssertThat(changedEmpty).IsFalse();
        AssertThat(hasNonUnit).IsFalse();

        // Sparse non-unit lanes: Demon Door 0.1 and F3 3e-5 helper (permuted X/Z/Y) + non-finite fallback.
        HostBridge.SparseScale[] sparse =
        [
            new() { GuestBone = 1, Sx = 0.1f, Sy = 0.2f, Sz = 0.3f },
            new() { GuestBone = 2, Sx = 3e-5f, Sy = 3e-5f, Sz = 3e-5f },
            new() { GuestBone = 3, Sx = float.NaN, Sy = 1f, Sz = 1f },
        ];
        bool changedSparse = Engine_EntitySkeleton.ApplySparseScaleDeltas(
            sparse,
            modelToGuest,
            guestBoneCount: 4,
            guestScratch,
            newestScale,
            ref hasNonUnit);

        AssertThat(changedSparse).IsTrue();
        AssertThat(hasNonUnit).IsTrue();
        AssertThat(newestScale[0]).IsEqual(Vector3.One);
        AssertThat(newestScale[1]).IsEqual(new Vector3(0.1f, 0.3f, 0.2f));
        AssertThat(newestScale[2]).IsEqual(new Vector3(3e-5f, 3e-5f, 3e-5f));
        AssertThat(newestScale[3]).IsEqual(Vector3.One);

        // Returning to all-unit resets newestScale cleanly once, then re-arms fast path.
        bool changedReset = Engine_EntitySkeleton.ApplySparseScaleDeltas(
            ReadOnlySpan<HostBridge.SparseScale>.Empty,
            modelToGuest,
            guestBoneCount: 4,
            guestScratch,
            newestScale,
            ref hasNonUnit);
        AssertThat(changedReset).IsTrue();
        AssertThat(hasNonUnit).IsFalse();
        AssertThat(newestScale[1]).IsEqual(Vector3.One);
        AssertThat(newestScale[2]).IsEqual(Vector3.One);

        bool changedIdleAgain = Engine_EntitySkeleton.ApplySparseScaleDeltas(
            ReadOnlySpan<HostBridge.SparseScale>.Empty,
            modelToGuest,
            guestBoneCount: 4,
            guestScratch,
            newestScale,
            ref hasNonUnit);
        AssertThat(changedIdleAgain).IsFalse();
    }

    [TestCase]
    public void SanitizeBoneScale_PreservesZeroAndCollapsedScales_FallsBackOnlyOnNonFinite()
    {
        AssertThat(Engine_EntitySkeleton.SanitizeBoneScale(Vector3.Zero)).IsEqual(Vector3.Zero);
        AssertThat(Engine_EntitySkeleton.SanitizeBoneScale(new Vector3(0f, 1f, 1f))).IsEqual(new Vector3(0f, 1f, 1f));
        AssertThat(Engine_EntitySkeleton.SanitizeBoneScale(new Vector3(3e-5f, 3e-5f, 3e-5f)))
            .IsEqual(new Vector3(3e-5f, 3e-5f, 3e-5f));
        AssertThat(Engine_EntitySkeleton.SanitizeBoneScale(new Vector3(-1f, 2f, 0.5f)))
            .IsEqual(new Vector3(-1f, 2f, 0.5f));
        AssertThat(Engine_EntitySkeleton.SanitizeBoneScale(new Vector3(float.NaN, 1f, 1f))).IsEqual(Vector3.One);
        AssertThat(Engine_EntitySkeleton.SanitizeBoneScale(new Vector3(1f, float.PositiveInfinity, 1f)))
            .IsEqual(Vector3.One);
        AssertThat(Engine_EntitySkeleton.SanitizeBoneScale(new Vector3(1f, 1f, float.NegativeInfinity)))
            .IsEqual(Vector3.One);
    }

    [TestCase]
    public void ApplySparseScaleDeltas_PreservesFable2ExactZeroCollapsedBoneScale()
    {
        int[] modelToGuest = [0, 1, 2];
        var guestScratch = new Vector3[3];
        var newestScale = new Vector3[3];
        Array.Fill(newestScale, Vector3.One);
        bool hasNonUnit = false;

        HostBridge.SparseScale[] sparse =
        [
            new() { GuestBone = 2, Sx = 0f, Sy = 0f, Sz = 0f },
        ];
        bool changed = Engine_EntitySkeleton.ApplySparseScaleDeltas(
            sparse,
            modelToGuest,
            guestBoneCount: 3,
            guestScratch,
            newestScale,
            ref hasNonUnit);

        AssertThat(changed).IsTrue();
        AssertThat(hasNonUnit).IsTrue();
        AssertThat(newestScale[0]).IsEqual(Vector3.One);
        AssertThat(newestScale[1]).IsEqual(Vector3.One);
        AssertThat(newestScale[2]).IsEqual(Vector3.Zero);

        bool reset = Engine_EntitySkeleton.ApplySparseScaleDeltas(
            ReadOnlySpan<HostBridge.SparseScale>.Empty,
            modelToGuest,
            guestBoneCount: 3,
            guestScratch,
            newestScale,
            ref hasNonUnit);
        AssertThat(reset).IsTrue();
        AssertThat(hasNonUnit).IsFalse();
        AssertThat(newestScale[2]).IsEqual(Vector3.One);
    }
}
