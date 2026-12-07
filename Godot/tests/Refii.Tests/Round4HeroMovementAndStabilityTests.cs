using System;
using System.Collections.Generic;
using System.Linq;
using GdUnit4;
using Godot;
using Refii.Core;
using Refii.Entities;
using Refii.Game;
using Refii.Launcher.Core;
using Refii.Level;
using Refii.Titles.Fable2;
using static GdUnit4.Assertions;

namespace Refii.Tests;

[TestSuite]
public sealed class Round4HeroMovementAndStabilityTests
{
	private static void ResetClockSingletons()
	{
		Engine_DrawnFrame.ResetForTests();
		Engine_DrawAdvance.ResetForTests();
		Engine_TickClock.ResetForTests();
		Engine_TickTimeline.ArrivalFit = false;
		Engine_StatedPause.HostHold = false;
		Engine_StatedPause.BeginFrame(false);
		Engine_ServerSyncs.LoadCoverActive = false;
		Engine_PropShadow.Forget();
	}

	private static double StdDev(IReadOnlyList<double> values)
	{
		if (values.Count < 2)
		{
			return 0.0;
		}

		double mean = 0.0;
		for (int i = 0; i < values.Count; i++)
		{
			mean += values[i];
		}
		mean /= values.Count;
		if (mean <= 1e-6)
		{
			return 0.0;
		}

		double sumSq = 0.0;
		for (int i = 0; i < values.Count; i++)
		{
			double d = values[i] - mean;
			sumSq += d * d;
		}

		return Math.Sqrt(sumSq / values.Count) / mean;
	}

	[TestCase]
	public void CameraAndHero_30HzAnd15HzParity_EliminatesVelocityHalvingAndPhaseJitter()
	{
		try
		{
			foreach (double fps in new[] { 48.0, 78.0 })
			{
				ResetClockSingletons();
				var hero = new Engine_TickTimeline();
				var cam = new Engine_TickTimeline();
				double dt = 1.0 / fps;
				double nowSec = 10.0;
				double nextHfSec = nowSec + (1.0 / 30.0);
				uint hfFrame = 200u;
				uint gameTick = 100u;
				double heroX = 0.0;
				double camX = -4.0;
				bool seeded = false;

				var heroSpeeds = new List<double>();
				var camSpeeds = new List<double>();
				double prevDrawnHero = 0.0;
				double prevDrawnCam = -4.0;
				ulong prevUsec = 0UL;
				double maxOffsetDrift = 0.0;
				double maxTickLeadDelta = 0.0;

				// Run 5 seconds of alternating 30 Hz camera (0.12 m/HF) + 15 Hz hero (0.24 m on ODD HF).
				int frames = (int)(fps * 5.0);
				for (int f = 0; f < frames; f++)
				{
					nowSec += dt;
					ulong nowUsec = (ulong)Math.Round(nowSec * 1_000_000.0);
					// Inject mild 8ms alternating arrival jitter to exercise MarginTicks > 0 as well.
					double jitterSec = (hfFrame & 1u) == 0u ? 0.008 : 0.0;
					while (nowSec >= nextHfSec + jitterSec)
					{
						++hfFrame;
						if ((hfFrame & 1u) == 1u)
						{
							// Step A (EVEN-like parity -> tick increments, FrameStamp = T - 0.5): camera moves, hero stays put.
							++gameTick;
							camX += 0.12;
						}
						else
						{
							// Step B (completing parity -> FrameStamp = T): camera moves + hero moves full tick.
							camX += 0.12;
							heroX += 0.24;
						}

						nextHfSec += 1.0 / 30.0;
					}

					Engine_TickClock.PublishGuestFrame(hfFrame, gameTick);
					Engine_TickClock.PublishGuestGameTick(gameTick);
					Engine_StatedPause.BeginFrame(false);
					Engine_DrawnFrame.BeginFrame(nowUsec);
					Engine_DrawnFrame.NoteRestated();
					Engine_TickClock.BeginFrame(nowUsec);

					double drawTick = Engine_DrawnFrame.DrawTick;
					uint completed = Engine_TickClock.CompletedGameTick;
					double camStamp = double.IsNaN(Engine_TickClock.FrameStamp) ? gameTick : Engine_TickClock.FrameStamp;

					var statedHero = new Transform3D(Basis.Identity, new Vector3((float)heroX, 0f, 0f));
					var statedCam = new Transform3D(Basis.Identity, new Vector3((float)camX, 2f, 0f));
					if (hero.Empty)
					{
						hero.Reset(completed, statedHero);
						cam.Reset(camStamp, statedCam);
					}
					else
					{
						bool moved = !statedHero.Origin.IsEqualApprox(hero.Newest.Origin);
						if (moved)
						{
							double heroStamp = GameEntities.ResolvePlacementStamp(completed, hero.NewestTick, hero.Empty, moved);
							hero.Observe(heroStamp, statedHero);
							Engine_DrawnFrame.NoteRestated();
						}

						cam.Observe(camStamp, statedCam);
					}

					Transform3D drawnHero = hero.Advance(nowUsec, drawTick);
					Transform3D drawnCam = cam.Advance(nowUsec, drawTick);

					if (nowSec >= 12.0 && prevUsec > 0UL)
					{
						double frameDt = (nowUsec - prevUsec) * 1e-6;
						if (!seeded)
						{
							seeded = true;
						}
						else if (frameDt > 1e-4)
						{
							heroSpeeds.Add((drawnHero.Origin.X - prevDrawnHero) / frameDt);
							camSpeeds.Add((drawnCam.Origin.X - prevDrawnCam) / frameDt);
							maxOffsetDrift = Math.Max(maxOffsetDrift, Math.Abs((drawnHero.Origin.X - drawnCam.Origin.X) - 4.0));
							maxTickLeadDelta = Math.Max(maxTickLeadDelta, Math.Abs(hero.NewestTick - Engine_TickClock.CompletedGameTick));
						}
					}

					prevDrawnHero = drawnHero.Origin.X;
					prevDrawnCam = drawnCam.Origin.X;
					prevUsec = nowUsec;
				}

				AssertThat(StdDev(heroSpeeds)).IsLess(0.08);
				AssertThat(StdDev(camSpeeds)).IsLess(0.08);
				AssertThat(maxOffsetDrift).IsLess(0.03);
				AssertThat(maxTickLeadDelta).IsLessEqual(1.0);
				AssertThat(Engine_DrawnFrame.FrozenDrawTicks).IsEqual(0L);
			}
		}
		finally
		{
			ResetClockSingletons();
		}
	}

	[TestCase]
	public void Playhead_SlowGuestAndLateRecovery_ZeroDrawTickFreezeAndStrictlyMonotonicHero()
	{
		try
		{
			ResetClockSingletons();
			var hero = new Engine_TickTimeline();
			double dt = 1.0 / 60.0;
			double nowSec = 10.0;
			// 22 HF steps/sec = 11 game ticks/sec (~90.9 ms/game-tick -> PeriodRatio ~ 1.36x)
			double slowTickPeriod = 1.0 / 11.0;
			double nextTickSec = nowSec + slowTickPeriod;
			uint tick = 100u;
			double heroX = 0.0;
			double prevDrawnX = -1.0;
			bool havePrev = false;
			double peakSlowPeriodRatio = 1.0;

			for (int f = 0; f < 480; f++)
			{
				nowSec += dt;
				ulong nowUsec = (ulong)Math.Round(nowSec * 1_000_000.0);

				// Periodic 180 ms guest stall at f == 200 to force drift > 2 * period recovery.
				if (f == 200)
				{
					nextTickSec += 0.180;
				}

				if (nowSec >= nextTickSec)
				{
					++tick;
					heroX += 0.30;
					// After f == 260 recover to 15 Hz so MarginTicks drains cleanly.
					nextTickSec += f >= 260 ? (1.0 / 15.0) : slowTickPeriod;
				}

				Engine_TickClock.PublishGuestGameTick(tick);
				Engine_StatedPause.BeginFrame(false);
				Engine_DrawnFrame.BeginFrame(nowUsec);
				Engine_DrawnFrame.NoteRestated();
				Engine_TickClock.BeginFrame(nowUsec);

				double drawTick = Engine_DrawnFrame.DrawTick;
				var statedHero = new Transform3D(Basis.Identity, new Vector3((float)heroX, 0f, 0f));
				if (hero.Empty)
				{
					hero.Reset(tick, statedHero);
				}
				else if (!statedHero.Origin.IsEqualApprox(hero.Newest.Origin))
				{
					hero.Observe(tick, statedHero);
					Engine_DrawnFrame.NoteRestated();
				}

				Transform3D drawnHero = hero.Advance(nowUsec, drawTick);
				if (f < 260)
				{
					peakSlowPeriodRatio = Math.Max(peakSlowPeriodRatio, Engine_DrawnFrame.Playhead.PeriodRatio);
				}
				if (havePrev)
				{
					AssertThat((double)drawnHero.Origin.X).IsGreaterEqual(prevDrawnX - 1e-5);
				}
				prevDrawnX = drawnHero.Origin.X;
				havePrev = true;
			}

			AssertThat(peakSlowPeriodRatio).IsGreater(1.15);
			AssertThat(peakSlowPeriodRatio).IsLessEqual(1.50);
			AssertThat(Engine_DrawnFrame.Playhead.PeriodRatio).IsLess(1.10);
			AssertThat(Engine_DrawnFrame.Playhead.MarginTicks).IsLessEqual(Engine_PairPlayhead.MaxMarginTicks + 1e-6);
			AssertThat(Engine_DrawnFrame.FrozenDrawTicks).IsEqual(0L);
		}
		finally
		{
			ResetClockSingletons();
		}
	}

	[TestCase]
	public void TickTimeline_StandstillToMoveAndPostIdleBatchedStep_NoStallAndNoOvershoot()
	{
		try
		{
			ResetClockSingletons();
			var body = new Engine_TickTimeline();
			ulong nowUsec = 1_000_000UL;
			var origin = new Transform3D(Basis.Identity, Vector3.Zero);
			body.Reset(10.0, origin);

			// Simulate sitting idle for > gapLimit (10 -> 20), then first move arrives while drawTick lags by 0.25 ticks.
			body.Observe(20.0, new Transform3D(Basis.Identity, new Vector3(0.40f, 0f, 0f)));
			Transform3D firstMoveFrame = body.Advance(nowUsec + 16_667UL, 18.75);
			Transform3D secondMoveFrame = body.Advance(nowUsec + 33_334UL, 19.00);
			AssertThat(secondMoveFrame.Origin.X).IsGreater(firstMoveFrame.Origin.X);

			// Batched post-idle jump (1.2 m in 1 observed tick): DrawTick past Newest (+0.45 ticks) must NOT overshoot!
			var batched = new Engine_TickTimeline();
			batched.Reset(10.0, new Transform3D(Basis.Identity, Vector3.Zero));
			batched.Observe(25.0, new Transform3D(Basis.Identity, new Vector3(1.20f, 0f, 0f)));
			for (int i = 1; i <= 12; i++)
			{
				double dtick = 24.5 + (i * 0.12);
				Transform3D drawn = batched.Advance(nowUsec + ((ulong)i * 16_667UL), dtick);
				AssertThat(drawn.Origin.X).IsLessEqual(1.2001f);
			}
		}
		finally
		{
			ResetClockSingletons();
		}
	}

	[TestCase]
	public void BookPrebuildGate_PropShadowIdCache_AndRemovedEntityBudgetCvar()
	{
		try
		{
			ResetClockSingletons();

			// 1. ui.book.prebuild runs ONLY when LoadCoverActive is true (never during post-release fade-out).
			AssertThat(GameUi.ShouldRunLoadingBookPrebuild(inGame: true, loadingShowing: true, loadCoverActive: true)).IsTrue();
			AssertThat(GameUi.ShouldRunLoadingBookPrebuild(inGame: true, loadingShowing: true, loadCoverActive: false)).IsFalse();
			AssertThat(GameUi.ShouldRunLoadingBookPrebuild(inGame: false, loadingShowing: true, loadCoverActive: true)).IsFalse();

			// 2. Engine_PropShadow ID-keyed transform cache survives GC sweeps until Forget().
			var transforms = new[] { new Transform3D(Basis.Identity, new Vector3(1f, 2f, 3f)) };
			const ulong fakeMeshId = 987_654_321UL;
			Engine_PropShadow.RecordBuiltById(fakeMeshId, transforms);
			GC.Collect();
			GC.WaitForPendingFinalizers();
			AssertThat(Engine_PropShadow.TryGetStatedTransformsById(fakeMeshId, 1, out Transform3D[]? found)).IsTrue();
			AssertThat(found![0].Origin).IsEqual(new Vector3(1f, 2f, 3f));

			Engine_PropShadow.Forget();
			AssertThat(Engine_PropShadow.TryGetStatedTransformsById(fakeMeshId, 1, out _)).IsFalse();

			// 3. entity_create_budget_ms CVar is removed and 2.5 ms fixed default remains.
			AssertThat(RuntimeCVarSet.All.Any(d => d.Name == "entity_create_budget_ms")).IsFalse();
			AssertThat(GameEntities.DefaultEntityCreateBudgetMs).IsEqual(2.5f);
		}
		finally
		{
			ResetClockSingletons();
		}
	}

	[TestCase]
	public void PostLoadDiscontinuity_SeedsDrawTickOnFirstLiveFrame()
	{
		try
		{
			ResetClockSingletons();
			Engine_TickClock.PublishGuestFrame(100u, 50u);
			Engine_TickClock.PublishGuestGameTick(50u);
			Engine_ServerSyncs.LoadCoverActive = true;
			Engine_DrawnFrame.ResetForDiscontinuity();
			AssertThat(double.IsNaN(Engine_DrawnFrame.DrawTick)).IsTrue();

			// First live frame after load cover clears (even before Engine_GuestFrame.Changed flips):
			Engine_ServerSyncs.LoadCoverActive = false;
			Engine_DrawnFrame.BeginFrame(2_000_000UL);
			if (Engine_DrawnFrame.StatedTick == 0u &&
				Engine_TickClock.CompletedGameTick != 0u &&
				!Engine_StatedPause.Latched &&
				!Engine_ServerSyncs.LoadCoverActive)
			{
				Engine_DrawnFrame.NoteRestated();
			}

			AssertThat(double.IsNaN(Engine_DrawnFrame.DrawTick)).IsFalse();
			AssertThat(Engine_DrawnFrame.StatedTick).IsEqual(50u);
		}
		finally
		{
			ResetClockSingletons();
		}
	}
}
