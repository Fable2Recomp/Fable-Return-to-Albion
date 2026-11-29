using System;
using Godot;
using GdUnit4;
using Refii.Core;
using Refii.Entities;
using Refii.Fx;
using static GdUnit4.Assertions;

namespace Refii.Tests.Core;

[TestSuite]
public sealed class Round3PerfAndSettlingTests
{
    [TestCase]
    public void ConfigStatThrottleWindowAndInvalidation()
    {
        AssertThat(Engine_RefiiConfig.IsStatThrottled(1_200, 1_000, hasCache: true, samePath: true)).IsTrue();
        AssertThat(Engine_RefiiConfig.IsStatThrottled(1_499, 1_000, hasCache: true, samePath: true)).IsTrue();
        AssertThat(Engine_RefiiConfig.IsStatThrottled(1_500, 1_000, hasCache: true, samePath: true)).IsFalse();
        AssertThat(Engine_RefiiConfig.IsStatThrottled(1_200, long.MinValue, hasCache: true, samePath: true)).IsFalse();
        AssertThat(Engine_RefiiConfig.IsStatThrottled(1_200, 1_000, hasCache: false, samePath: true)).IsFalse();
        AssertThat(Engine_RefiiConfig.IsStatThrottled(1_200, 1_000, hasCache: true, samePath: false)).IsFalse();

        _ = Engine_RefiiConfig.Read(out _);
        Engine_RefiiConfig.InvalidateStatThrottleForTest();
        _ = Engine_RefiiConfig.Read(out _);
    }

    [TestCase]
    public void ShadowSyncedAfterWriteSettlesShadowlessProps()
    {
        AssertThat(Engine_EntitySkeleton.ResolveShadowSyncedAfterWrite(wroteShadowNow: false, hasShadowProxy: false)).IsTrue();
        AssertThat(Engine_EntitySkeleton.ResolveShadowSyncedAfterWrite(wroteShadowNow: false, hasShadowProxy: true)).IsFalse();
        AssertThat(Engine_EntitySkeleton.ResolveShadowSyncedAfterWrite(wroteShadowNow: true, hasShadowProxy: true)).IsTrue();
        AssertThat(Engine_EntitySkeleton.ResolveShadowSyncedAfterWrite(wroteShadowNow: true, hasShadowProxy: false)).IsTrue();
    }

    [TestCase]
    public void AttachmentGripRetryCapStopsAfterMaxAttempts()
    {
        for (int attempt = 0; attempt < Engine_EntityAttachments.MaxGripAttempts; attempt++)
        {
            AssertThat(Engine_EntityAttachments.ShouldQueryGrip(haveGrip: false, attempt)).IsTrue();
        }

        AssertThat(Engine_EntityAttachments.ShouldQueryGrip(haveGrip: false, Engine_EntityAttachments.MaxGripAttempts)).IsFalse();
        AssertThat(Engine_EntityAttachments.ShouldQueryGrip(haveGrip: false, Engine_EntityAttachments.MaxGripAttempts + 5)).IsFalse();
        AssertThat(Engine_EntityAttachments.ShouldQueryGrip(haveGrip: true, gripAttempts: 0)).IsFalse();
    }

    [TestCase]
    public void FxPrepareInPlaceScratchZerosTailOnShrinkAndFirstUpload()
    {
        const int capacity = 6;
        const int stride = 48;
        byte[]? vScratch = new byte[4096];
        byte[]? aScratch = new byte[4096];
        Array.Fill(vScratch, (byte)0xAB);
        Array.Fill(aScratch, (byte)0xAB);

        var batch3 = new (Vector3 Pos, Vector2 Uv, Color Col, Vector2 Off, Vector4 Motion)[]
        {
            (new Vector3(1f, 2f, 3f), new Vector2(0.1f, 0.2f), Colors.White, Vector2.Zero, Vector4.Zero),
            (new Vector3(4f, 5f, 6f), new Vector2(0.3f, 0.4f), Colors.Red, Vector2.One, Vector4.One),
            (new Vector3(7f, 8f, 9f), new Vector2(0.5f, 0.6f), Colors.Blue, Vector2.Zero, Vector4.Zero),
        };

        int sentFirst = Engine_FxSystem.PrepareInPlaceScratch(
            batch3,
            capacity,
            prevWritten: 0,
            uploaded: false,
            stride,
            uvAt: 0,
            uv2At: 8,
            motionAt: 16,
            colourAt: 32,
            ref vScratch,
            ref aScratch);

        AssertThat(sentFirst).IsEqual(capacity);
        AssertThat(BitConverter.ToSingle(vScratch!, 0)).IsEqual(1f);
        AssertThat(BitConverter.ToSingle(vScratch!, 24)).IsEqual(7f);
        for (int i = 3 * 12; i < capacity * 12; i++)
        {
            AssertThat(vScratch![i]).IsEqual((byte)0);
        }
        for (int i = 3 * stride; i < capacity * stride; i++)
        {
            AssertThat(aScratch![i]).IsEqual((byte)0);
        }

        // Re-dirty beyond 2 vertices and test shrinking write (5 -> 2) with uploaded: true.
        Array.Fill(vScratch!, (byte)0xCD, 2 * 12, (capacity - 2) * 12);
        Array.Fill(aScratch!, (byte)0xCD, 2 * stride, (capacity - 2) * stride);

        var batch2 = batch3.AsSpan(0, 2);
        int sentShrink = Engine_FxSystem.PrepareInPlaceScratch(
            batch2,
            capacity,
            prevWritten: 5,
            uploaded: true,
            stride,
            uvAt: 0,
            uv2At: 8,
            motionAt: 16,
            colourAt: 32,
            ref vScratch,
            ref aScratch);

        AssertThat(sentShrink).IsEqual(5);
        AssertThat(BitConverter.ToSingle(vScratch!, 0)).IsEqual(1f);
        AssertThat(BitConverter.ToSingle(vScratch!, 12)).IsEqual(4f);
        for (int i = 2 * 12; i < 5 * 12; i++)
        {
            AssertThat(vScratch![i]).IsEqual((byte)0);
        }
        for (int i = 2 * stride; i < 5 * stride; i++)
        {
            AssertThat(aScratch![i]).IsEqual((byte)0);
        }

        // Growing write (prevWritten: 2 -> 4) uploads exactly 4 vertices.
        var batch4 = new (Vector3 Pos, Vector2 Uv, Color Col, Vector2 Off, Vector4 Motion)[4];
        batch3.CopyTo(batch4, 0);
        batch4[3] = (new Vector3(10f, 11f, 12f), Vector2.Zero, Colors.Green, Vector2.Zero, Vector4.Zero);

        int sentGrow = Engine_FxSystem.PrepareInPlaceScratch(
            batch4,
            capacity,
            prevWritten: 2,
            uploaded: true,
            stride,
            uvAt: 0,
            uv2At: 8,
            motionAt: 16,
            colourAt: 32,
            ref vScratch,
            ref aScratch);

        AssertThat(sentGrow).IsEqual(4);
        AssertThat(BitConverter.ToSingle(vScratch!, 3 * 12)).IsEqual(10f);
    }
}
