namespace Refii.Tests;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using GdUnit4;
using Godot;
using Refii.Animations;
using Refii.Host;
using Refii.Launcher.Core;
using static GdUnit4.Assertions;

/// <summary>
/// Headless P2A tests for ABI 252 batched animation & pose-delta structs, leaf/post-op decoders,
/// F2 facial distance cutoff against primary camera eye, and Performance CVars.
/// </summary>
[TestSuite]
public sealed class P2BatchedAnimStateAndMorphTests
{
    private static uint Bits(float v) => unchecked((uint)BitConverter.SingleToInt32Bits(v));

    [AfterTest]
    public void Cleanup()
    {
        Engine_ClipAnimator.FacialDistanceOverride = null;
    }

    [TestCase]
    public void HostBridgeAbiAndP2AStructSizes_MatchNativeHeader()
    {
        AssertThat(HostBridge.ExpectedAbiVersion).IsGreaterEqual(252);
        AssertThat(Marshal.SizeOf<HostBridge.AnimBatchHeader>()).IsEqual(24);
        AssertThat(Marshal.SizeOf<HostBridge.PoseDeltaRequest>()).IsEqual(8);
        AssertThat(Marshal.SizeOf<HostBridge.PoseDeltaHeader>()).IsEqual(20);
        AssertThat(Marshal.SizeOf<HostBridge.SparseScale>()).IsEqual(16);
        AssertThat(Marshal.SizeOf<HostBridge.FacialQuat>()).IsEqual(20);
        AssertThat(Marshal.SizeOf<HostBridge.FacialBonePair>()).IsEqual(4);
    }

    [TestCase]
    public void DecodeAnimLeavesAndPostOps_RoundTripPackedBuffers()
    {
        uint[] leafWords =
        [
            0xABCD1234u, Bits(1.25f), Bits(1.0f), Bits(0.75f),
            1u | 16u | (5u << 8) | (2u << 16), 99u, Bits(0.2f), Bits(0.3f),
            0x85001100u, 0xFFu, Bits(0.5f), Bits(0.8f),
        ];
        var leaves = new List<HostBridge.GuestAnimLeaf>();
        int decoded = HostBridge.DecodeAnimLeaves(leafWords, 1, leaves);
        AssertThat(decoded).IsEqual(1);
        AssertThat(leaves.Count).IsEqual(1);
        AssertThat(leaves[0].Key).IsEqual(0xABCD1234u);
        AssertThat(leaves[0].Loop).IsTrue();
        AssertThat(leaves[0].IsWinner).IsTrue();
        AssertThat(leaves[0].Priority).IsEqual(5);
        AssertThat(leaves[0].Track).IsEqual(2);
        AssertThat(leaves[0].Mask).IsEqual(0x85001100u);

        // Header (13 words: aim_on=1, look_on=0, aim bones[5], look bones[6]) + 1 aim op (5 + 4*5 = 25 words)
        var postWords = new uint[13 + 25];
        postWords[0] = 1u;
        postWords[1] = 0u;
        postWords[2] = 10u;
        postWords[6] = 14u;
        postWords[13 + 0] = 77u;  // record uid
        postWords[13 + 1] = 0u;   // kind 0 (aim, 5 bones)
        postWords[13 + 2] = 1u;   // mode
        postWords[13 + 3] = Bits(0.6f);
        postWords[13 + 4] = Bits(1.0f);
        postWords[13 + 5] = Bits(0f);
        postWords[13 + 6] = Bits(0f);
        postWords[13 + 7] = Bits(0f);
        postWords[13 + 8] = Bits(1f);

        HostBridge.GuestPostOps? post = HostBridge.DecodePostOps(postWords, 1);
        AssertThat(post).IsNotNull();
        AssertThat(post!.Value.AimOn).IsTrue();
        AssertThat(post.Value.LookOn).IsFalse();
        AssertThat(post.Value.AimBones[0]).IsEqual(10);
        AssertThat(post.Value.Ops.Count).IsEqual(1);
        AssertThat(post.Value.Ops[0].RecordUid).IsEqual(77u);
        AssertThat(post.Value.Ops[0].Targets[0]).IsEqual(new Quaternion(0f, 0f, 0f, 1f));
    }

    [TestCase]
    public void FacialDistanceCutoff_GatesCorrectly_AndCVarsAreRegistered()
    {
        AssertThat(Engine_ClipAnimator.DefaultFacialDistance).IsEqual(15.0f);
        AssertThat(Engine_ClipAnimator.ShouldStreamFacialQuats(true, 14.9f * 14.9f, 15.0f)).IsTrue();
        AssertThat(Engine_ClipAnimator.ShouldStreamFacialQuats(true, 15.0f * 15.0f, 15.0f)).IsTrue();
        AssertThat(Engine_ClipAnimator.ShouldStreamFacialQuats(true, 15.1f * 15.1f, 15.0f)).IsFalse();
        AssertThat(Engine_ClipAnimator.ShouldStreamFacialQuats(false, 1.0f, 15.0f)).IsFalse();
        AssertThat(Engine_ClipAnimator.ShouldStreamFacialQuats(true, 1.0f, 0.0f)).IsFalse();
        AssertThat(Engine_ClipAnimator.ShouldStreamFacialQuats(true, float.NaN, 15.0f)).IsFalse();

        Engine_ClipAnimator.FacialDistanceOverride = 22.5f;
        AssertThat(Engine_ClipAnimator.ReadFacialDistance()).IsEqual(22.5f);
        Engine_ClipAnimator.FacialDistanceOverride = 999f;
        AssertThat(Engine_ClipAnimator.ReadFacialDistance()).IsEqual(60.0f);

        RuntimeCVarDefinition? faceCvar = RuntimeCVarsGodot.Definitions.FirstOrDefault(
            d => d.Name == "anim_facial_distance");
        AssertThat(faceCvar).IsNotNull();
        AssertThat(faceCvar!.DefaultValue).IsEqual("15");
        AssertThat(faceCvar.ApplyTiming).IsEqual(SettingApplyTiming.Live);

        RuntimeCVarDefinition? keepInViewCvar = RuntimeCVarsGodot.Definitions.FirstOrDefault(
            d => d.Name == "f2_keep_animated_in_view");
        AssertThat(keepInViewCvar).IsNotNull();
        AssertThat(keepInViewCvar!.DefaultValue).IsEqual("false");
        AssertThat(keepInViewCvar.OwnerTitle).IsEqual("Fable2");
        AssertThat(keepInViewCvar.ApplyTiming).IsEqual(SettingApplyTiming.Live);
    }

    [TestCase]
    public void AnimBatch_PoseDeltaAnimatorsStayIndexAlignedWithRequestsAcrossPropsAndCharacters()
    {
        string animBatchSrc = RepoSourceHelper.ReadGodotFile("src/game/GameEntities.AnimBatch.cs");
        int ifBlockStart = animBatchSrc.IndexOf("if (wantSparseScales || withinFacialDist)", StringComparison.Ordinal);
        AssertThat(ifBlockStart).IsGreaterEqual(0);
        int reqAdd = animBatchSrc.IndexOf("_poseDeltaRequests.Add(", ifBlockStart, StringComparison.Ordinal);
        int animAdd = animBatchSrc.IndexOf("_poseDeltaAnimators.Add(", ifBlockStart, StringComparison.Ordinal);
        int faceAdd = animBatchSrc.IndexOf("_poseDeltaWithinFaceDist.Add(", ifBlockStart, StringComparison.Ordinal);
        int loopClose = animBatchSrc.IndexOf("if (anyLeavesTrunc)", ifBlockStart, StringComparison.Ordinal);

        AssertThat(reqAdd).IsGreater(ifBlockStart);
        AssertThat(animAdd).IsGreater(reqAdd);
        AssertThat(faceAdd).IsGreater(animAdd);
        AssertThat(faceAdd).IsLess(loopClose);

        // Verify the enclosing `}` of `if (wantSparseScales || withinFacialDist)` comes AFTER both
        // _poseDeltaAnimators.Add and _poseDeltaWithinFaceDist.Add (skipping the object initializer `{ ... }`).
        int reqStmtEnd = animBatchSrc.IndexOf(");", reqAdd, StringComparison.Ordinal);
        AssertThat(reqStmtEnd).IsGreater(reqAdd);
        int closeBetweenReqAndAnim = animBatchSrc.IndexOf('}', reqStmtEnd, animAdd - reqStmtEnd);
        AssertThat(closeBetweenReqAndAnim).IsEqual(-1);
    }
}
