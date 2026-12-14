namespace Refii.Tests.Ui;

using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Core;
using Refii.Entities;
using Refii.Host;
using Refii.Titles.Fable2;
using Refii.Ui;

[TestSuite]
public class HudExpressionMeterSmoothingTests
{
	private sealed class MockExpressionHud : IEvaluatedExpressionHud
	{
		public Engine_HudValues Values { get; } = new();
		public int ExpressionBand { get; set; } = -1;
		public (string Binding, float Degrees)? ExpressionPip { get; set; }
		public Engine_TimingMeterClock PipClock { get; } = new();
	}

	private static void ResetClockState()
	{
		Engine_StatedPause.HostHold = false;
		Engine_StatedPause.BeginFrame(false);
		Engine_DrawnFrame.ResetForTests();
	}

	[TestCase]
	public void PipExtrapolatesSmoothlyAtDisplayRefresh()
	{
		try
		{
			ResetClockState();
			var hud = new MockExpressionHud();

			// Guest uses a millisecond clock: 0.100 %/ms = 100 %/sec (= 130 deg/sec).
			var meter = new HostBridge.ExpressionMeter(
				Known: true, On: true, Mode: 1, ArmedA: true, ArmedB: false, Latched: true,
				Position: 40f, Speed: 0.100f, HitA: false, HitB: false, Live: true, Band: 0);

			ulong nowUsec = 1_000_000UL;
			Engine_DrawnFrame.BeginFrame(nowUsec);
			Engine_UiHudExpressionMeter.Publish(meter, hud);
			AssertThat(hud.ExpressionPip).IsNotNull();
			float deg0 = hud.ExpressionPip!.Value.Degrees;

			// (40 * 1.3) - 65 = -13 degrees
			AssertThat(deg0).IsEqualApprox(-13f, 0.05f);

			// Advance three 8 ms (125 Hz) frames with the exact same unchanged guest snapshot.
			// Each frame should advance by 0.8% = +1.04 degrees without waiting for the 15 Hz guest tick.
			float prev = deg0;
			for (int frame = 1; frame <= 3; ++frame)
			{
				nowUsec += 8_000UL;
				Engine_DrawnFrame.BeginFrame(nowUsec);
				Engine_UiHudExpressionMeter.Publish(meter, hud);
				AssertThat(hud.ExpressionPip).IsNotNull();
				float deg = hud.ExpressionPip!.Value.Degrees;
				AssertThat(deg - prev).IsEqualApprox(1.04f, 0.02f);
				prev = deg;
			}
		}
		finally
		{
			ResetClockState();
		}
	}

	[TestCase]
	public void PipHasZeroBackwardsSnapsAcrossGuestTicks()
	{
		try
		{
			ResetClockState();
			var hud = new MockExpressionHud();

			var initial = new HostBridge.ExpressionMeter(
				Known: true, On: true, Mode: 1, ArmedA: true, ArmedB: false, Latched: true,
				Position: 20f, Speed: 0.100f, HitA: false, HitB: false, Live: true, Band: 0);

			ulong nowUsec = 2_000_000UL;
			Engine_DrawnFrame.BeginFrame(nowUsec);
			Engine_UiHudExpressionMeter.Publish(initial, hud);
			float prevDeg = hud.ExpressionPip!.Value.Degrees;

			// 64 ms at 125 Hz -> pip reaches ~26.4% (+8.32 degrees).
			for (int i = 0; i < 8; ++i)
			{
				nowUsec += 8_000UL;
				Engine_DrawnFrame.BeginFrame(nowUsec);
				Engine_UiHudExpressionMeter.Publish(initial, hud);
				float deg = hud.ExpressionPip!.Value.Degrees;
				AssertThat(deg >= prevDeg).IsTrue();
				prevDeg = deg;
			}

			// Delayed 15 Hz guest heartbeat arrives slightly behind host (e.g. 25.0%) —
			// host clock must NOT snap backwards against travel direction.
			nowUsec += 8_000UL;
			Engine_DrawnFrame.BeginFrame(nowUsec);
			var behindTick = initial with { Position = 25.0f };
			Engine_UiHudExpressionMeter.Publish(behindTick, hud);
			float afterBehind = hud.ExpressionPip!.Value.Degrees;
			AssertThat(afterBehind >= prevDeg).IsTrue();
			prevDeg = afterBehind;

			// Next heartbeat slightly ahead of host (28.5%) blends smoothly forward without overshoot.
			nowUsec += 8_000UL;
			Engine_DrawnFrame.BeginFrame(nowUsec);
			var aheadTick = initial with { Position = 28.5f };
			Engine_UiHudExpressionMeter.Publish(aheadTick, hud);
			float afterAhead = hud.ExpressionPip!.Value.Degrees;
			AssertThat(afterAhead >= prevDeg).IsTrue();
		}
		finally
		{
			ResetClockState();
		}
	}

	[TestCase]
	public void PipReflectsAtBarBoundariesWithoutOvershoot()
	{
		var clock = new Engine_TimingMeterClock();
		ulong t0 = 1_000_000UL;
		clock.SyncFromGuest(true, 99f, 0.100f, t0);

		// +30 ms at 100 %/sec: hits 100% after 10 ms, reflects 20 ms back to 98%.
		float reflectedHigh = clock.EvaluateAt(t0 + 30_000UL);
		AssertThat(reflectedHigh).IsEqualApprox(98f, 0.05f);
		AssertThat(clock.SpeedPerSec).IsLess(0f);

		// Reflect off 0 boundary as well.
		var lowClock = new Engine_TimingMeterClock();
		lowClock.SyncFromGuest(true, 1f, -0.100f, t0);
		float reflectedLow = lowClock.EvaluateAt(t0 + 30_000UL);
		AssertThat(reflectedLow).IsEqualApprox(2f, 0.05f);
		AssertThat(lowClock.SpeedPerSec).IsGreater(0f);
	}

	[TestCase]
	public void PipFreezesDuringPause()
	{
		try
		{
			ResetClockState();
			var hud = new MockExpressionHud();
			var meter = new HostBridge.ExpressionMeter(
				Known: true, On: true, Mode: 1, ArmedA: true, ArmedB: false, Latched: true,
				Position: 30f, Speed: 0.100f, HitA: false, HitB: false, Live: true, Band: 0);

			ulong nowUsec = 3_000_000UL;
			Engine_DrawnFrame.BeginFrame(nowUsec);
			Engine_UiHudExpressionMeter.Publish(meter, hud);
			float pausedDeg = hud.ExpressionPip!.Value.Degrees;

			// Enter guest pause and advance real wall time by 100 ms.
			Engine_StatedPause.BeginFrame(true);
			nowUsec += 100_000UL;
			Engine_DrawnFrame.BeginFrame(nowUsec);
			Engine_UiHudExpressionMeter.Publish(meter, hud);
			AssertThat(hud.ExpressionPip!.Value.Degrees).IsEqualApprox(pausedDeg, 0.001f);

			// Unpause and advance 20 ms -> resumes smoothly (+2% = +2.6 deg).
			Engine_StatedPause.BeginFrame(false);
			nowUsec += 20_000UL;
			Engine_DrawnFrame.BeginFrame(nowUsec);
			Engine_UiHudExpressionMeter.Publish(meter, hud);
			AssertThat(hud.ExpressionPip!.Value.Degrees - pausedDeg).IsEqualApprox(2.6f, 0.05f);
		}
		finally
		{
			ResetClockState();
		}
	}

	[TestCase]
	public void TryLatchJobPressFreezesAtExactPressTimestampAndClearsOnStop()
	{
		try
		{
			ResetClockState();
			var hud = new MockExpressionHud();
			var meter = new HostBridge.ExpressionMeter(
				Known: true, On: true, Mode: 1, ArmedA: true, ArmedB: false, Latched: true,
				Position: 50f, Speed: 0.100f, HitA: false, HitB: false, Live: true, Band: 0);

			ulong t0 = 4_000_000UL;
			Engine_DrawnFrame.BeginFrame(t0);
			Engine_UiHudExpressionMeter.Publish(meter, hud);

			// Advance 20 ms to frame time (pos = 52%), but press happened 5 ms earlier (pos = 51.5%).
			ulong frameUsec = t0 + 20_000UL;
			ulong pressUsec = t0 + 15_000UL;
			Engine_DrawnFrame.BeginFrame(frameUsec);
			Engine_UiHudExpressionMeter.Publish(meter, hud);

			bool latched = Engine_UiHudExpressionMeter.TryLatchJobPress(
				hud, meter, pressUsec, frameUsec, out float latchedPos);
			AssertThat(latched).IsTrue();
			AssertThat(latchedPos).IsEqualApprox(51.5f, 0.05f);
			AssertThat(hud.PipClock.IsPressFrozen).IsTrue();
			AssertThat(hud.ExpressionPip!.Value.Degrees).IsEqualApprox((51.5f * 1.3f) - 65f, 0.05f);

			// Subsequent display frame 16 ms later before guest finishes judging: visual pip stays frozen.
			ulong afterUsec = frameUsec + 16_000UL;
			Engine_DrawnFrame.BeginFrame(afterUsec);
			Engine_UiHudExpressionMeter.Publish(meter, hud);
			AssertThat(hud.PipClock.EvaluateAt(afterUsec)).IsEqualApprox(51.5f, 0.05f);
			AssertThat(hud.ExpressionPip!.Value.Degrees).IsEqualApprox((51.5f * 1.3f) - 65f, 0.05f);

			// Guest re-arms far away (e.g. jump > 25%) -> unfreezes and tracks new position.
			var rearmed = meter with { Position = 10f };
			afterUsec += 10_000UL;
			Engine_DrawnFrame.BeginFrame(afterUsec);
			Engine_UiHudExpressionMeter.Publish(rearmed, hud);
			AssertThat(hud.PipClock.IsPressFrozen).IsFalse();
			AssertThat(hud.PipClock.Position).IsEqualApprox(10f, 0.05f);

			// Re-freeze and verify TurnOff clears completely.
			AssertThat(Engine_UiHudExpressionMeter.TryLatchJobPress(
				hud, rearmed, afterUsec, afterUsec, out _)).IsTrue();
			AssertThat(hud.PipClock.IsPressFrozen).IsTrue();

			var stopped = new HostBridge.ExpressionMeter(
				Known: false, On: false, Mode: 0, ArmedA: false, ArmedB: false, Latched: false,
				Position: 0f, Speed: 0f, HitA: false, HitB: false, Live: false, Band: -1);
			Engine_UiHudExpressionMeter.Publish(stopped, hud);
			AssertThat(hud.ExpressionPip).IsNull();
			AssertThat(hud.PipClock.Active).IsFalse();
			AssertThat(hud.PipClock.IsPressFrozen).IsFalse();
		}
		finally
		{
			ResetClockState();
		}
	}

	[TestCase]
	public void HudValuesStateMeterAndRunMirrorImmediatelyAndBumpStatedVersion()
	{
		var values = new Engine_HudValues();
		uint fillPosHash = Engine_GameHash.Fnv1("ExpressionFillPos");
		var fillPosHandle = Engine_HudValues.Handle.For("ExpressionFillPos");
		ulong v0 = values.StatedVersion;

		values.StateMeter(fillPosHash, 42.5f, 0f);
		AssertThat(values.StatedVersion).IsGreater(v0);
		AssertThat(values.Meter(fillPosHandle) ?? float.NaN).IsEqualApprox(42.5f, 0.001f);

		ulong v1 = values.StatedVersion;
		values.StateMeterRun(fillPosHash, 55f, 80f, 10f);
		AssertThat(values.StatedVersion).IsGreater(v1);
		AssertThat(values.Meter(fillPosHandle) ?? float.NaN).IsEqualApprox(55f, 0.001f);
	}
}
