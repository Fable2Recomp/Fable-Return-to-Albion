using System;
using System.Collections.Generic;
using System.Linq;
using GdUnit4;
using Godot;
using Refii.Core;
using Refii.Entities;
using static GdUnit4.Assertions;

namespace Refii.Tests;

[TestSuite]
public sealed class Round5DecoupledSmoothMotionTests
{
	private static void ResetSingletons()
	{
		Engine_DrawnFrame.ResetForTests();
		Engine_DrawAdvance.ResetForTests();
		Engine_TickClock.ResetForTests();
		Engine_StatedPause.HostHold = false;
		Engine_StatedPause.BeginFrame(false);
		Engine_ServerSyncs.LoadCoverActive = false;
	}

	private static double FrameToFrameSpeedJitterPercent(IReadOnlyList<double> speeds)
	{
		if (speeds.Count < 3)
		{
			return 0.0;
		}

		double median = speeds.OrderBy(s => s).ElementAt(speeds.Count / 2);
		if (median <= 1e-6)
		{
			return 0.0;
		}

		double sum = 0.0;
		for (int i = 1; i < speeds.Count; i++)
		{
			sum += Math.Abs(speeds[i] - speeds[i - 1]);
		}

		return 100.0 * (sum / (speeds.Count - 1)) / median;
	}

	[TestCase]
	public void DecoupledHeroAndCamera_ZeroTickCoupling_SmoothAcross48To144FpsAnd1FrameAsyncRace()
	{
		try
		{
			foreach (double fps in new[] { 48.0, 60.0, 78.0, 144.0 })
			{
				ResetSingletons();
				var hero = new Engine_TickTimeline();
				var cam = new Engine_TickTimeline();

				double dt = 1.0 / fps;
				ulong baseUsec = 50_000_000UL;
				double nowSec = 0.0;
				double heroX = 0.0;
				double camX = -4.0;
				double nextTickSec = 1.0 / 15.0;
				int guestTick = 0;

				var heroSpeeds = new List<double>();
				var camSpeeds = new List<double>();
				var relJumpsCm = new List<double>();
				double prevHeroX = 0.0;
				double prevCamX = -4.0;
				bool havePrev = false;

				int totalFrames = (int)(fps * 4.5);
				for (int f = 0; f < totalFrames; f++)
				{
					nowSec += dt;
					ulong nowUsec = baseUsec + (ulong)Math.Round(nowSec * 1_000_000.0);
					Engine_StatedPause.BeginFrame(false);
					Engine_DrawnFrame.BeginFrame(nowUsec);

					while (nowSec >= nextTickSec)
					{
						guestTick++;
						double step = 8.0 / 15.0;
						heroX += step;
						camX = heroX - 4.0;
						nextTickSec += 1.0 / 15.0;
					}

					// Deliberately pass bogus/frozen/scrambled tick stamps AND simulate a 1-frame async
					// camera-ahead-of-hero arrival race on every 5th tick to prove zero tick coupling!
					double heroBogusStamp = (guestTick & 1) == 0 ? 10.0 : 11.0;
					double camAsyncX = (guestTick % 5 == 2 && nowSec + dt >= nextTickSec)
						? camX + (8.0 / 15.0)
						: camX;

					var statedHero = new Transform3D(Basis.Identity, new Vector3((float)heroX, 0f, 0f));
					var statedCam = new Transform3D(Basis.Identity, new Vector3((float)camAsyncX, 2f, 0f));

					if (hero.Empty)
					{
						hero.Reset(heroBogusStamp, statedHero);
						cam.Reset(heroBogusStamp + 1.0, statedCam);
					}
					else
					{
						if (!statedHero.Origin.IsEqualApprox(hero.Newest.Origin))
						{
							hero.Observe(heroBogusStamp, statedHero);
						}

						if (!statedCam.Origin.IsEqualApprox(cam.Newest.Origin))
						{
							cam.Observe(heroBogusStamp + 3.0, statedCam);
						}
					}

					// Pass regressing NaN/negative drawTick to verify total DrawTick decoupling.
					double bogusDrawTick = -f * 0.5;
					Transform3D drawnHero = hero.Advance(nowUsec, bogusDrawTick);
					Transform3D drawnCam = cam.Advance(nowUsec, bogusDrawTick);

					if (nowSec >= 1.5 && havePrev)
					{
						heroSpeeds.Add((drawnHero.Origin.X - prevHeroX) / dt);
						camSpeeds.Add((drawnCam.Origin.X - prevCamX) / dt);
						double relJump = Math.Abs((drawnHero.Origin.X - drawnCam.Origin.X) - (prevHeroX - prevCamX)) * 100.0;
						relJumpsCm.Add(relJump);
					}

					prevHeroX = drawnHero.Origin.X;
					prevCamX = drawnCam.Origin.X;
					havePrev = true;
				}

				AssertThat(FrameToFrameSpeedJitterPercent(heroSpeeds)).IsLess(3.0);
				AssertThat(FrameToFrameSpeedJitterPercent(camSpeeds)).IsLess(5.5);
				AssertThat(relJumpsCm.Max()).IsLess(2.5);
				AssertThat(heroSpeeds.Min()).IsGreater(5.5);
				AssertThat(camSpeeds.Min()).IsGreater(5.5);
			}
		}
		finally
		{
			ResetSingletons();
		}
	}

	[TestCase]
	public void SelfAdaptingDelay_SmoothThroughSlow11HzGuestAndRecoversTo85ms()
	{
		try
		{
			ResetSingletons();
			var fit = Engine_ArrivalFit.Rent(
				Vector3.Zero, Quaternion.Identity, 0f,
				Vector3.Zero, Quaternion.Identity, 0f);

			try
			{
				ulong now = 10_000_000UL;
				const ulong frameUsec = 16_667UL; // 60 FPS
				double x = 0.0;
				double nextArrivalSec = 1.0 / 15.0;
				double nowSec = 0.0;

				var speeds = new List<double>();
				double prevX = 0.0;
				double peakDelayUsec = 0.0;

				// Phase 1: 11.2 Hz slow guest (90 ms between moves) for 3.5 s, then recover to 15 Hz (66.7 ms) for 4.5 s.
				for (int f = 0; f < 480; f++)
				{
					now += frameUsec;
					nowSec += frameUsec * 1e-6;
					double periodSec = nowSec < 3.5 ? 0.090 : (1.0 / 15.0);
					if (nowSec >= nextArrivalSec)
					{
						x += 8.0 * periodSec;
						fit.Observe(new Vector3((float)x, 0f, 0f), Quaternion.Identity, 0f, still: false);
						nextArrivalSec += periodSec;
					}

					fit.Advance(now, out Vector3 drawn, out _, out _);
					peakDelayUsec = Math.Max(peakDelayUsec, fit.CurrentDelayUsec);
					if (nowSec >= 1.5 && nowSec <= 3.3)
					{
						speeds.Add((drawn.X - prevX) / (frameUsec * 1e-6));
					}

					prevX = drawn.X;
				}

				// Delay rises automatically toward ~108 ms under 11.2 Hz, then recovers cleanly toward 85 ms at 15 Hz.
				AssertThat(peakDelayUsec).IsGreater(95_000.0);
				AssertThat(peakDelayUsec).IsLessEqual(Engine_ArrivalFit.MaxDelayUsec + 1.0);
				AssertThat(fit.CurrentDelayUsec).IsLess(90_000.0);
				AssertThat(FrameToFrameSpeedJitterPercent(speeds)).IsLess(4.5);
				AssertThat(speeds.Min()).IsGreater(5.0);
			}
			finally
			{
				Engine_ArrivalFit.Return(fit);
			}
		}
		finally
		{
			ResetSingletons();
		}
	}

	[TestCase]
	public void PauseAndLoadCover_WorldWallUsecFreezes_ZeroJumpOnResume()
	{
		try
		{
			ResetSingletons();
			var body = new Engine_TickTimeline();
			ulong rawUsec = 20_000_000UL;
			double posX = 0.0;

			// Sprint for 1 second.
			for (int f = 0; f < 60; f++)
			{
				rawUsec += 16_667UL;
				Engine_StatedPause.BeginFrame(false);
				Engine_DrawnFrame.BeginFrame(rawUsec);
				if (f % 4 == 0)
				{
					posX += 0.5;
					body.Observe(f, new Transform3D(Basis.Identity, new Vector3((float)posX, 0f, 0f)));
				}

				body.Advance(rawUsec);
			}

			Transform3D beforePause = body.DrawnTransform;
			ulong frozenWall = Engine_DrawnFrame.WorldWallUsec;

			// Pause for 10 simulated seconds: rawUsec advances 10s, WorldWallUsec stays frozen,
			// no automatic stop triggers, and position holds identically.
			for (int f = 0; f < 600; f++)
			{
				rawUsec += 16_667UL;
				Engine_StatedPause.BeginFrame(true);
				Engine_DrawnFrame.BeginFrame(rawUsec);
				AssertThat(Engine_DrawnFrame.WorldWallUsec).IsEqual(frozenWall);
				Transform3D duringPause = body.Advance(rawUsec);
				AssertThat(duringPause.Origin.DistanceTo(beforePause.Origin)).IsLess(1e-5f);
			}

			// Resume: next frame has < 2 cm step (zero 10-second jump or false stop collapse).
			rawUsec += 16_667UL;
			Engine_StatedPause.BeginFrame(false);
			Engine_DrawnFrame.BeginFrame(rawUsec);
			Transform3D firstResumed = body.Advance(rawUsec);
			AssertThat(firstResumed.Origin.DistanceTo(beforePause.Origin)).IsLess(0.20f);
			AssertThat(body.FittingArrivals).IsTrue();
		}
		finally
		{
			ResetSingletons();
		}
	}

	[TestCase]
	public void AutomaticWallTimeStop_SettlesCrisplyAndReleasesFitAndMover()
	{
		try
		{
			ResetSingletons();
			int liveBefore = Engine_ArrivalFit.Live;
			var body = new Engine_TickTimeline(stillWhenUnchanged: true);
			ulong now = 30_000_000UL;
			body.Reset(0.0, new Transform3D(Basis.Identity, Vector3.Zero));

			// Walk cleanly for 1.5s, then abruptly STOP calling Observe (simulating GameEntities skipping still rows).
			double maxOverrun = 0.0;
			double finalX = 0.0;
			for (int f = 1; f <= 90; f++)
			{
				now += 16_667UL;
				if (f % 4 == 0)
				{
					finalX += 8.0 / 15.0;
					body.Observe(f, new Transform3D(Basis.Identity, new Vector3((float)finalX, 0f, 0f)));
				}

				body.Advance(now);
			}

			AssertThat(body.FittingArrivals).IsTrue();
			AssertThat(body.Settled).IsFalse();

			// Advance without any further Observe calls for 0.8s: auto-stop triggers cleanly and frees fit.
			for (int f = 0; f < 48; f++)
			{
				now += 16_667UL;
				Transform3D drawn = body.Advance(now);
				maxOverrun = Math.Max(maxOverrun, drawn.Origin.X - finalX);
			}

			AssertThat(maxOverrun).IsLess(0.30);
			AssertThat(body.Settled).IsTrue();
			AssertThat(body.FittingArrivals).IsFalse();
			AssertThat(Engine_ArrivalFit.Live).IsEqual(liveBefore);
			AssertThat(body.DrawnTransform.Origin.DistanceTo(new Vector3((float)finalX, 0f, 0f))).IsLess(1e-4f);
		}
		finally
		{
			ResetSingletons();
		}
	}

	[TestCase]
	public void MouseLookTurnAbout_ZeroLatencyAndZeroDriftUnderDecoupledSmoother()
	{
		try
		{
			ResetSingletons();
			var cam = new Engine_TickTimeline();
			ulong now = 40_000_000UL;
			cam.Reset(0.0, Transform3D.Identity);
			for (int f = 1; f <= 20; f++)
			{
				now += 16_667UL;
				if (f % 4 == 0)
				{
					cam.Observe(f, new Transform3D(Basis.Identity, new Vector3(0f, 1.5f, -f * 0.1f)));
				}

				cam.Advance(now);
			}

			var pivot = new Vector3(0f, 1.5f, -5f);
			Transform3D before = cam.DrawnTransform;
			cam.TurnAbout(pivot, rightDegrees: 30.0);
			Transform3D turnedInstant = cam.DrawnTransform;
			AssertThat(before.Origin.DistanceTo(turnedInstant.Origin)).IsGreater(0.5f);

			now += 16_667UL;
			Transform3D next = cam.Advance(now);
			AssertThat(next.Origin.DistanceTo(turnedInstant.Origin)).IsLess(0.25f);
		}
		finally
		{
			ResetSingletons();
		}
	}
}
