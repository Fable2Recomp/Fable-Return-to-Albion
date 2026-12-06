using System;
using System.Collections.Generic;
using System.Text;
using GdUnit4;
using Refii.Core;
using Refii.Entities;
using Refii.Host;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// Headless unit tests for Stage P0 HostBridge zero-alloc/caching helpers, ABI version bump,
/// title gates, and settled attachment polling cadence.
/// </summary>
[TestSuite]
public sealed class P0HostBridgeHygieneTests
{
    [TestCase]
    public void ExpectedAbiVersion_IsBumpedTo250()
    {
        AssertThat(HostBridge.ExpectedAbiVersion).IsGreaterEqual(250);
    }

    [TestCase]
    public void TitleGatedNoOpCalls_ShortCircuitBeforeNativeProbe()
    {
        Engine_Title previous = Engine_Title.Active;
        try
        {
            Engine_Title.Active = Engine_Title.Fable2;
            AssertThat(HostBridge.GetEntityPoseGate(0x84001234u)).IsNull();

            Engine_Title.Active = Engine_Title.Fable3;
            AssertThat(HostBridge.GetAnimPostOps(0x84001234u)).IsNull();
        }
        finally
        {
            Engine_Title.Active = previous;
        }
    }

    [TestCase]
    public void ReadModErrorLines_SplitsNonEmptyLinesIntoReusedList()
    {
        var lines = new List<string> { "stale_entry" };
        lines.Clear();
        HostBridge.ReadModErrorLines("first error\n\nsecond error\n".AsSpan(), lines);

        AssertThat(lines.Count).IsEqual(2);
        AssertThat(lines[0]).IsEqual("first error");
        AssertThat(lines[1]).IsEqual("second error");
    }

    [TestCase]
    public void InternUtf8_ReturnsReferenceEqualStringForRepeatedBytes()
    {
        byte[] a = Encoding.UTF8.GetBytes("bowerstone/market");
        byte[] b = Encoding.UTF8.GetBytes("bowerstone/market");

        string s1 = HostBridge.InternUtf8(a, 0, a.Length);
        string s2 = HostBridge.InternUtf8(b, 0, b.Length);

        AssertThat(s1).IsEqual("bowerstone/market");
        AssertThat(object.ReferenceEquals(s1, s2)).IsTrue();
        AssertThat(HostBridge.InternUtf8(a, 0, 0)).IsEqual(string.Empty);
    }

    [TestCase]
    public void AppearanceAndPlayerStoreHelpers_AreSafeWithoutNativeBridge()
    {
        HostBridge.SetRendererMode(classic: false);
        HostBridge.ForgetEntityTextureLayers(0x84001234u);
        HostBridge.ClearEntityTextureLayers();
        AssertThat(HostBridge.GetPlayerStoreGeneration()).IsEqual(0u);
        AssertThat(HostBridge.GetActiveLayers().Length).IsEqual(0);
    }

    [TestCase]
    public void SettledAttachmentReCheck_ThrottlesToFirst4ThenEvery30GuestFrames()
    {
        uint lastFrame = 0u;
        int solvedFrames = 0;

        // Display frame with unchanged guest frame never re-reads the guest bone pose.
        AssertThat(Engine_EntityAttachments.ShouldReCheckSettledBone(
            10u, guestFrameChanged: false, disagreements: 0, ref lastFrame, ref solvedFrames)).IsFalse();
        AssertThat(solvedFrames).IsEqual(0);

        // First 4 guest frames check unconditionally.
        for (uint f = 10u; f <= 13u; f++)
        {
            AssertThat(Engine_EntityAttachments.ShouldReCheckSettledBone(
                f, guestFrameChanged: true, disagreements: 0, ref lastFrame, ref solvedFrames)).IsTrue();
        }
        // Duplicate check within same guest frame is skipped.
        AssertThat(Engine_EntityAttachments.ShouldReCheckSettledBone(
            13u, guestFrameChanged: true, disagreements: 0, ref lastFrame, ref solvedFrames)).IsFalse();

        // Guest frame 4 checks (count == 4 -> (4 - 4) % 30 == 0), then skips until count == 34.
        AssertThat(Engine_EntityAttachments.ShouldReCheckSettledBone(
            14u, guestFrameChanged: true, disagreements: 0, ref lastFrame, ref solvedFrames)).IsTrue();
        AssertThat(Engine_EntityAttachments.ShouldReCheckSettledBone(
            15u, guestFrameChanged: true, disagreements: 0, ref lastFrame, ref solvedFrames)).IsFalse();

        // Active disagreement bypasses the 30-frame throttle so 3-frame confirmation works promptly.
        AssertThat(Engine_EntityAttachments.ShouldReCheckSettledBone(
            16u, guestFrameChanged: true, disagreements: 1, ref lastFrame, ref solvedFrames)).IsTrue();
    }
}
