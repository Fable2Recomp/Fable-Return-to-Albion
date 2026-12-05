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
}
