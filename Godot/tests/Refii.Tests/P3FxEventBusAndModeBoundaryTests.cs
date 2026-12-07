namespace Refii.Tests;

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using GdUnit4;
using Godot;
using Refii.Core;
using Refii.Host;
using static GdUnit4.Assertions;

/// <summary>
/// Headless P3.0 &amp; P3.2 unit and architectural boundary tests:
/// <c>ABI 253</c> + 96-byte <see cref="HostBridge.FxEvent"/> layout, pure <see cref="Refii.Game.GameFx"/>
/// helper invariants, push-only FX bus adoption across both Fable 2 and Fable 3,
/// and strict Modern-vs-Classic decoupling.
/// </summary>
[TestSuite]
public sealed class P3FxEventBusAndModeBoundaryTests
{
    [TestCase]
    public void HostBridgeAbiAndFxEventLayout_MatchP3Spec()
    {
        AssertThat(HostBridge.ExpectedAbiVersion).IsGreaterEqual(253);
        AssertThat(Marshal.SizeOf<HostBridge.FxEvent>()).IsEqual(96);
    }

    [TestCase]
    public void GameFxPureHelpers_AttachTargetAndWeaponSplineLogicHold()
    {
        var attachedByKey = new Dictionary<uint, uint>();
        Refii.Game.GameFx.TrackAttachedTarget(attachedByKey, 100u, owner: 0x10u, attached: 0x20u);
        AssertThat(attachedByKey[100u]).IsEqual(0x20u);

        // Owner present with zero attached detaches; zero owner preserves existing target.
        Refii.Game.GameFx.TrackAttachedTarget(attachedByKey, 100u, owner: 0u, attached: 0u);
        AssertThat(attachedByKey[100u]).IsEqual(0x20u);
        Refii.Game.GameFx.TrackAttachedTarget(attachedByKey, 100u, owner: 0x10u, attached: 0u);
        AssertThat(attachedByKey.ContainsKey(100u)).IsFalse();

        AssertThat(Refii.Game.GameFx.ShouldClearWeaponSpline(0u, 0x20u)).IsTrue();
        AssertThat(Refii.Game.GameFx.ShouldClearWeaponSpline(0x20u, 0x20u)).IsFalse();
        AssertThat(Refii.Game.GameFx.ShouldDrainOnRetire(false, false, 3)).IsTrue();
        AssertThat(Refii.Game.GameFx.ShouldDrainOnRetire(true, false, 3)).IsFalse();
        AssertThat(Refii.Game.GameFx.ShouldDrainOnRetire(true, true, 3)).IsTrue();

        var target = new Transform3D(Basis.Identity, new Vector3(5f, 1f, -2f));
        bool ok = Refii.Game.GameFx.TryLatchLocalSpline(
            target,
            [new Vector3(6f, 2f, -2f), new Vector3(7f, 3f, -2f)],
            out Vector3[] localPts);
        AssertThat(ok).IsTrue();
        AssertThat(localPts.Length).IsEqual(2);
        AssertThat(localPts[0]).IsEqual(new Vector3(1f, 1f, 0f));

        AssertThat(Refii.Game.GameFx.ComputeDoubleTrailTipAlpha(9.0, 9.0, 10.0)).IsEqual(0.0f);
        AssertThat(Refii.Game.GameFx.ComputeDoubleTrailTipAlpha(10.0, 9.0, 10.0)).IsEqual(1.0f);
    }

    [TestCase]
    public void GameFxAndClassicBoundaries_HaveZeroPollLegacyAndZeroCrossModeLeaks()
    {
        string gameFxSrc = RepoSourceHelper.ReadGodotFile("src/game/GameFx.cs");
        AssertThat(gameFxSrc.Contains("HostBridge.DrainFxEvents", StringComparison.Ordinal)).IsTrue();
        AssertThat(gameFxSrc.Contains("Engine_RendererMode.ClassicActive", StringComparison.Ordinal)).IsTrue();

        foreach (string forbidden in new[]
        {
            "GetActiveFx",
            "GetFxSpline",
            "GetFxDoubleTrailRing",
            "ShouldRecycleTracked",
            "AbsentWalksBeforeRetire",
            "ActiveFxSaturated",
            "tornShrink",
            "Engine_Title.Fable2",
            "Engine_Title.Fable3",
            "Engine_ClassicPath",
            "Engine_ClassicFxBoneRoots",
            "Engine_ClassicDecals",
            "Engine_ClassicDisplacement",
        })
        {
            AssertThat(gameFxSrc.Contains(forbidden, StringComparison.Ordinal))
                .OverrideFailureMessage($"GameFx.cs must not reference {forbidden}").IsFalse();
        }

        string classicParticlesSrc = RepoSourceHelper.ReadGodotFile("src/Engine/material/Engine_ClassicParticles.cs");
        AssertThat(classicParticlesSrc.Contains("ComposeModern", StringComparison.Ordinal)).IsFalse();
        AssertThat(classicParticlesSrc.Contains("Engine_RendererMode.ClassicActive", StringComparison.Ordinal)).IsTrue();

        string boneRootsSrc = RepoSourceHelper.ReadGodotFile("src/Engine/material/Engine_ClassicFxBoneRoots.cs");
        AssertThat(boneRootsSrc.Contains("Engine_RendererMode.ClassicActive", StringComparison.Ordinal)).IsTrue();

        string hostExportsSrc = RepoSourceHelper.ReadRepoFile("src/hostcore/src/host_exports.cpp");
        foreach (string exportSym in new[]
        {
            "RefiiHostDrainFxEvents",
            "RefiiHostSetHostOwnedFxRecords",
            "RefiiHostGetDecalStateMeta",
            "RefiiHostGetDecals",
            "RefiiHostGetDrunkState",
        })
        {
            AssertThat(hostExportsSrc.Contains(exportSym, StringComparison.Ordinal))
                .OverrideFailureMessage($"host_exports.cpp missing unified export {exportSym}").IsTrue();
        }
    }

    [TestCase]
    public void HostOwnedAttachedFx_LatchedLocalOffsetTracksMovingTargetWithFrozenGuestPos()
    {
        var initialTargetStated = new Transform3D(Basis.Identity, new Vector3(10f, 1f, 20f));
        var initialEffectStated = new Transform3D(Basis.Identity, new Vector3(10f, 3.25f, 20f));
        AssertThat(Refii.Game.GameFx.TryLatchAttachedLocalOffset(
            in initialTargetStated, in initialEffectStated, out Transform3D localOffset)).IsTrue();
        AssertThat(localOffset.Origin).IsEqual(new Vector3(0f, 2.25f, 0f));

        // Simulate target moving across the world while guest per-tick FX transforms stay suppressed/frozen.
        var movedTargetDrawn = new Transform3D(Basis.Identity, new Vector3(52f, 4f, -15f));
        Transform3D placed = Refii.Game.GameFx.ComputeLatchedAttachedTransform(in movedTargetDrawn, in localOffset);
        AssertThat(placed.Origin).IsEqual(new Vector3(52f, 6.25f, -15f));
    }

    [TestCase]
    public void GameFxMergeEventTransform_PreservesPositionAndRotationAcrossSplitEvents()
    {
        var s0 = new Refii.Game.GameFx.EventTransformState(
            HasRoot: false,
            HasPendingOrient: false,
            StatedGuestPos: Vector3.Zero,
            LastRootTransform: Transform3D.Identity,
            LastRootIdentity: true);

        // Position-only event sets origin and marks HasRoot.
        bool ok1 = Refii.Game.GameFx.MergeEventTransform(
            in s0,
            hasPos: true,
            guestPos: new Vector3(10f, 20f, 30f),
            hasOrient: false,
            orientX: 0f, orientY: 0f, orientZ: 0f, orientW: 1f,
            identityRotFlag: false,
            out Refii.Game.GameFx.EventTransformState s1,
            out bool nonFinite1,
            out bool outOfReach1);
        AssertThat(ok1).IsTrue();
        AssertThat(nonFinite1 || outOfReach1).IsFalse();
        AssertThat(s1.HasRoot).IsTrue();
        AssertThat(s1.StatedGuestPos).IsEqual(new Vector3(10f, 20f, 30f));

        // Subsequent orient-only event (guest zero pos payload) must keep StatedGuestPos and Origin intact!
        bool ok2 = Refii.Game.GameFx.MergeEventTransform(
            in s1,
            hasPos: false,
            guestPos: Vector3.Zero,
            hasOrient: true,
            orientX: 0f, orientY: 0f, orientZ: 0.70710677f, orientW: 0.70710677f,
            identityRotFlag: false,
            out Refii.Game.GameFx.EventTransformState s2,
            out bool nonFinite2,
            out bool outOfReach2);
        AssertThat(ok2).IsTrue();
        AssertThat(nonFinite2 || outOfReach2).IsFalse();
        AssertThat(s2.HasRoot).IsTrue();
        AssertThat(s2.StatedGuestPos).IsEqual(new Vector3(10f, 20f, 30f));
        AssertThat(s2.LastRootTransform.Origin).IsEqual(s1.LastRootTransform.Origin);
        AssertThat(s2.LastRootIdentity).IsFalse();

        // Subsequent pos-only event must preserve the rotated Basis from s2.
        bool ok3 = Refii.Game.GameFx.MergeEventTransform(
            in s2,
            hasPos: true,
            guestPos: new Vector3(11f, 20f, 30f),
            hasOrient: false,
            orientX: 0f, orientY: 0f, orientZ: 0f, orientW: 1f,
            identityRotFlag: false,
            out Refii.Game.GameFx.EventTransformState s3,
            out _,
            out _);
        AssertThat(ok3).IsTrue();
        AssertThat(s3.LastRootIdentity).IsFalse();
        AssertThat(s3.LastRootTransform.Basis.IsEqualApprox(s2.LastRootTransform.Basis)).IsTrue();
    }

    [TestCase]
    public void EntityAttachments_ReResolvesDummyWhenPartsChangeOrRigArrivesLate()
    {
        var initialParts = new[] { "hero_base.mdl" };
        var swappedParts = new[] { "hero_halo_outfit.mdl" };

        AssertThat(Refii.Entities.Engine_EntityAttachments.ShouldResolveDummy(
            dummyResolved: false, resolvedRig: null, resolvedParts: null, currentRig: null, currentParts: initialParts)).IsTrue();
        AssertThat(Refii.Entities.Engine_EntityAttachments.ShouldResolveDummy(
            dummyResolved: true, resolvedRig: null, resolvedParts: initialParts, currentRig: null, currentParts: initialParts)).IsFalse();
        AssertThat(Refii.Entities.Engine_EntityAttachments.ShouldResolveDummy(
            dummyResolved: true, resolvedRig: null, resolvedParts: initialParts, currentRig: null, currentParts: swappedParts)).IsTrue();
        AssertThat(Refii.Entities.Engine_EntityAttachments.EnableSettledAttachmentPoll).IsFalse();
    }
}
