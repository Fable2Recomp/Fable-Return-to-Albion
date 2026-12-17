using System;
using System.Linq;
using GdUnit4;
using Godot;
using Refii.Core;
using Refii.Entities;
using Refii.Game;
using Refii.Launcher.Core;
using Refii.Level;
using Refii.Titles.Fable2;
using Refii.Ui;
using static GdUnit4.Assertions;

namespace Refii.Tests;

[TestSuite]
public sealed class Round3RubberbandingAndStabilityTests
{
	private static void ResetClockSingletons()
	{
		Engine_DrawnFrame.ResetForTests();
		Engine_DrawAdvance.ResetForTests();
		Engine_TickClock.ResetForTests();
		Engine_StatedPause.HostHold = false;
		Engine_StatedPause.BeginFrame(false);
		Engine_ServerSyncs.LoadCoverActive = false;
	}

	[TestCase]
	public void Playhead_FreezeOnPauseAndLoadCover_PreventsExtrapolationAndResumesWithoutJump()
	{
		try
		{
			ResetClockSingletons();
			var playhead = new Engine_PairPlayhead(66_666.667, carry: true, periodOwner: true);
			double t = 1_000_000.0;
			double dt = 1_000_000.0 / 60.0;

			// Prime steady 15 Hz guest swapping sampled at 60 Hz so period and phase are settled.
			for (int i = 0; i < 16; i++)
			{
				playhead.BeginFrame(t, paused: false);
				if (i % 4 == 0)
				{
					playhead.Swap(t);
				}

				_ = playhead.DrawAlpha(t);
				t += dt;
			}

			double alphaAtPauseStart = 0.0;
			double marginBeforePause = playhead.MarginTicks;
			long heldBeforePause = playhead.Held;
			long extrapBeforePause = playhead.Extrapolated;

			// Pause for 1.5 seconds of wall time; alpha, margin, and counters must freeze at pause start.
			for (int i = 0; i < 90; i++)
			{
				playhead.BeginFrame(t, paused: true);
				double pausedAlpha = playhead.DrawAlpha(t);
				if (i == 0)
				{
					alphaAtPauseStart = pausedAlpha;
				}
				else
				{
					AssertThat(pausedAlpha).IsEqualApprox(alphaAtPauseStart, 0.0001);
				}

				t += dt;
			}

			AssertThat(playhead.MarginTicks).IsEqualApprox(marginBeforePause, 0.0001);
			AssertThat(playhead.Held).IsEqual(heldBeforePause);
			AssertThat(playhead.Extrapolated).IsEqual(extrapBeforePause);

			// Unpause: anchor shifted by pause duration so alpha resumes cleanly near pre-pause phase.
			playhead.BeginFrame(t, paused: false);
			double alphaOnUnpause = playhead.DrawAlpha(t);
			AssertThat(alphaOnUnpause).IsLess(alphaAtPauseStart + 0.35);

			// LoadCoverActive freezes Engine_DrawnFrame swaps and holds DrawTick across subsequent frames.
			ResetClockSingletons();
			Engine_TickClock.PublishGuestGameTick(100u);
			Engine_DrawnFrame.BeginFrame(1_000_000UL);
			Engine_DrawnFrame.NoteRestated();
			uint statedBeforeHold = Engine_DrawnFrame.StatedTick;

			Engine_ServerSyncs.LoadCoverActive = true;
			Engine_TickClock.PublishGuestGameTick(101u);
			Engine_DrawnFrame.BeginFrame(1_066_667UL);
			Engine_DrawnFrame.NoteRestated();
			double drawTickAtHoldStart = Engine_DrawnFrame.DrawTick;
			AssertThat(Engine_DrawnFrame.StatedTick).IsEqual(statedBeforeHold);

			Engine_TickClock.PublishGuestGameTick(102u);
			Engine_DrawnFrame.BeginFrame(2_000_000UL);
			Engine_DrawnFrame.NoteRestated();
			AssertThat(Engine_DrawnFrame.StatedTick).IsEqual(statedBeforeHold);
			AssertThat(Engine_DrawnFrame.DrawTick).IsEqualApprox(drawTickAtHoldStart, 0.0001);
		}
		finally
		{
			ResetClockSingletons();
		}
	}

	[TestCase]
	public void Playhead_MonotonicInterpolation_FiltersOutliersAndSubtractedMarginDoesNotRewind()
	{
		try
		{
			ResetClockSingletons();
			double period = 1_000_000.0 / 30.0; // 30 Hz stated swap
			var playhead = new Engine_PairPlayhead(period, carry: true, periodOwner: true);
			double t = 2_000_000.0;
			double frameDt = 1_000_000.0 / 60.0;

			playhead.BeginFrame(t);
			playhead.Swap(t);
			for (int i = 1; i <= 20; i++)
			{
				t += period;
				playhead.BeginFrame(t - frameDt);
				_ = playhead.DrawAlpha(t - frameDt);
				playhead.BeginFrame(t);
				playhead.Swap(t);
				double alphaAfterSwap = playhead.DrawAlpha(t);
				AssertThat(alphaAfterSwap).IsGreaterEqual(-1e-9);
				AssertThat(alphaAfterSwap).IsLessEqual(1.0);
			}

			// Feed extreme short and long hitch intervals; PeriodRatio stays clamped in [0.85, 1.50] and ignores the 3.6x outlier.
			double beforeOutlier = playhead.PeriodRatio;
			t += 5_000.0; // 0.15x of 33.3ms (outlier < 0.5x)
			playhead.BeginFrame(t);
			playhead.Swap(t);
			AssertThat(playhead.PeriodRatio).IsEqualApprox(beforeOutlier, 0.001);

			t += 120_000.0; // 3.6x of 33.3ms (outlier > 1.8x)
			playhead.BeginFrame(t);
			playhead.Swap(t);
			AssertThat(playhead.PeriodRatio).IsEqualApprox(beforeOutlier, 0.001);
			AssertThat(playhead.PeriodRatio).IsGreaterEqual(0.85);
			AssertThat(playhead.PeriodRatio).IsLessEqual(1.50);

			// Continuous DrawnFrame monotonic DrawTick across steady ticks.
			ResetClockSingletons();
			double lastDraw = -1.0;
			ulong clockUs = 5_000_000UL;
			uint guestTick = 1u;
			for (int i = 0; i < 40; i++)
			{
				clockUs += 16_667UL;
				Engine_DrawnFrame.BeginFrame(clockUs);
				if (i % 4 == 0)
				{
					Engine_TickClock.PublishGuestGameTick(guestTick++);
					Engine_DrawnFrame.NoteRestated();
				}

				double drawTick = Engine_DrawnFrame.DrawTick;
				AssertThat(drawTick).IsGreaterEqual(lastDraw);
				lastDraw = drawTick;
			}
		}
		finally
		{
			ResetClockSingletons();
		}
	}

	[TestCase]
	public void ClockAndDrawnFrame_ResetCleanlyOnDiscontinuityAndCounterJump()
	{
		try
		{
			ResetClockSingletons();

			Engine_TickClock.PublishGuestGameTick(100u);
			Engine_DrawnFrame.BeginFrame(1_000_000UL);
			Engine_DrawnFrame.NoteRestated();
			AssertThat(Engine_DrawnFrame.StatedTick).IsEqual(100u);

			Engine_TickClock.PublishGuestGameTick(101u);
			Engine_DrawnFrame.BeginFrame(1_066_667UL);
			Engine_DrawnFrame.NoteRestated();
			AssertThat(Engine_DrawnFrame.StatedTick).IsEqual(101u);

			// Forward tick jump > 8 triggers discontinuity reset cleanly.
			Engine_TickClock.PublishGuestGameTick(130u);
			AssertThat(Engine_TickClock.GuestGameTick).IsEqual(130u);
			AssertThat(Engine_DrawnFrame.StatedTick).IsEqual(0u);
			AssertThat(Engine_DrawnFrame.Playhead.Ready).IsFalse();

			Engine_DrawnFrame.BeginFrame(1_500_000UL);
			Engine_DrawnFrame.NoteRestated();
			AssertThat(Engine_DrawnFrame.StatedTick).IsEqual(130u);

			// Backwards guest tick jump also triggers discontinuity reset without hanging.
			Engine_TickClock.PublishGuestGameTick(10u);
			AssertThat(Engine_TickClock.GuestGameTick).IsEqual(10u);
			AssertThat(Engine_DrawnFrame.StatedTick).IsEqual(0u);

			Engine_DrawnFrame.BeginFrame(2_000_000UL);
			Engine_DrawnFrame.NoteRestated();
			AssertThat(Engine_DrawnFrame.StatedTick).IsEqual(10u);
			AssertThat(double.IsNaN(Engine_DrawnFrame.DrawTick)).IsFalse();
		}
		finally
		{
			ResetClockSingletons();
		}
	}

	[TestCase]
	public void DrawAdvance_RejectsNegativeDeltasAndAppliesHalfTickFloorOnlyWhenHostClockLive()
	{
		try
		{
			ResetClockSingletons();

			// Seed normal pace ~1.0 at 15 ticks/sec.
			_ = Engine_DrawAdvance.Ticks(0.066667, 1_000_000UL, 10.0);
			_ = Engine_DrawAdvance.Ticks(0.066667, 1_066_667UL, 11.0);
			double paceBefore = Engine_DrawAdvance.Pace;
			AssertThat(paceBefore).IsGreaterEqual(0.9);

			// Slight backwards tick (-0.1) is skipped rather than dragging Pace negative.
			double aTinyBack = Engine_DrawAdvance.Ticks(0.016667, 1_083_333UL, 10.9);
			AssertThat(aTinyBack).IsGreaterEqual(0.0);
			AssertThat(Engine_DrawAdvance.Pace).IsGreaterEqual(0.9);

			// Large backwards jump (< -0.25) clears window safely without collapsing Pace.
			double aLargeBack = Engine_DrawAdvance.Ticks(0.016667, 1_100_000UL, 5.0);
			AssertThat(aLargeBack).IsGreaterEqual(0.0);
			AssertThat(Engine_DrawAdvance.Pace).IsGreaterEqual(0.9);

			// When HostClockLive is false, minInstant is 0.0 so sustained slow ticks pull Pace < 0.5.
			ResetClockSingletons();
			AssertThat(Engine_TickClock.HostClockLive).IsFalse();
			ulong ts = 2_000_000UL;
			double draw = 1.0;
			for (int i = 0; i < 30; i++)
			{
				_ = Engine_DrawAdvance.Ticks(0.066667, ts, draw);
				ts += 66_667UL;
				draw += 0.1; // ~0.1x real time speed
			}

			AssertThat(Engine_DrawAdvance.Pace).IsLess(0.5);
		}
		finally
		{
			ResetClockSingletons();
		}
	}

	[TestCase]
	public void MemoryHygiene_ForgetsUnriggedClothPartEvenWhenLowMemoryNotWanted()
	{
		AssertThat(Engine_MemoryHygiene.ShouldForgetClothPart(
			lowMemoryWanted: true,
			effectiveTier: MemoryTier.Low,
			isStaticUnrigged: true)).IsTrue();

		AssertThat(Engine_MemoryHygiene.ShouldForgetClothPart(
			lowMemoryWanted: true,
			effectiveTier: MemoryTier.Medium,
			isStaticUnrigged: true)).IsTrue();

		AssertThat(Engine_MemoryHygiene.ShouldForgetClothPart(
			lowMemoryWanted: true,
			effectiveTier: MemoryTier.High,
			isStaticUnrigged: true)).IsFalse();

		AssertThat(Engine_MemoryHygiene.ShouldForgetClothPart(
			lowMemoryWanted: true,
			effectiveTier: MemoryTier.Low,
			isStaticUnrigged: false)).IsFalse();

		AssertThat(Engine_MemoryHygiene.ShouldForgetClothPart(
			lowMemoryWanted: false,
			effectiveTier: MemoryTier.Low,
			isStaticUnrigged: true)).IsFalse();
	}

	[TestCase]
	public void RetirementAndBudgets_PreventDuplicateMeshCopyWalkAndDefaultEntityBudgetTo2Point5Ms()
	{
		AssertThat(GameWorld.ShouldForgetRegionMeshCopies(alreadyForgotten: false, timedOutHold: false)).IsTrue();
		AssertThat(GameWorld.ShouldForgetRegionMeshCopies(alreadyForgotten: true, timedOutHold: false)).IsFalse();
		AssertThat(GameWorld.ShouldForgetRegionMeshCopies(alreadyForgotten: false, timedOutHold: true)).IsFalse();
		AssertThat(GameWorld.ShouldForgetRegionMeshCopies(alreadyForgotten: true, timedOutHold: true)).IsFalse();

		var cvar = RuntimeCVarSet.All.FirstOrDefault(d => d.Name == "entity_create_budget_ms");
		AssertThat(cvar).IsNull();
		AssertThat(GameEntities.DefaultEntityCreateBudgetMs).IsEqual(2.5f);
	}

	[TestCase]
	public void UiDeferredBudgets_RespectColdLimitsAndLazyDevMenuTabs()
	{
		AssertThat(Engine_HudWorldSprites.ShouldDeferColdTextureLoad(0, loadCoverHeld: false)).IsFalse();
		AssertThat(Engine_HudWorldSprites.ShouldDeferColdTextureLoad(1, loadCoverHeld: false)).IsFalse();
		AssertThat(Engine_HudWorldSprites.ShouldDeferColdTextureLoad(2, loadCoverHeld: false)).IsTrue();
		AssertThat(Engine_HudWorldSprites.ShouldDeferColdTextureLoad(8, loadCoverHeld: true)).IsFalse();

		AssertThat(Engine_HudWorldIcons.ShouldDeferColdSlotBuild(0, loadCoverHeld: false)).IsFalse();
		AssertThat(Engine_HudWorldIcons.ShouldDeferColdSlotBuild(1, loadCoverHeld: false)).IsFalse();
		AssertThat(Engine_HudWorldIcons.ShouldDeferColdSlotBuild(2, loadCoverHeld: false)).IsTrue();
		AssertThat(Engine_HudWorldIcons.ShouldDeferColdSlotBuild(8, loadCoverHeld: true)).IsFalse();

		AssertThat(Engine_UiKeyGlyphs.ShouldDeferSecondaryGlyphRedraw(1.2)).IsFalse();
		AssertThat(Engine_UiKeyGlyphs.ShouldDeferSecondaryGlyphRedraw(2.5)).IsTrue();
		AssertThat(Engine_UiKeyGlyphs.ShouldDeferSecondaryGlyphRedraw(5.0)).IsTrue();

		AssertThat(GameDevMenu.ShouldEagerlyBuildTab(0)).IsTrue();
		AssertThat(GameDevMenu.ShouldEagerlyBuildTab(1)).IsFalse();
		AssertThat(GameDevMenu.ShouldEagerlyBuildTab(7)).IsFalse();
	}

	[TestCase]
	public void IndirectFoliage_MaxDrawDistUsesUnspreadStatedAndTieredRange()
	{
		float distDefault = Engine_PropStreamer.ComputeIndirectFoliageMaxDrawDist(
			extent: 0.8f,
			cullScale: 1.0f,
			reachScale: 1.0f,
			statedPerInstanceEnd: 60f);
		AssertThat(distDefault).IsGreater(0f);
		AssertThat(distDefault).IsLessEqual(60f);

		float distReduced = Engine_PropStreamer.ComputeIndirectFoliageMaxDrawDist(
			extent: 0.8f,
			cullScale: 0.6f,
			reachScale: 1.0f,
			statedPerInstanceEnd: 100f);
		AssertThat(distReduced).IsGreater(0f);
		AssertThat(distReduced).IsLess(distDefault + 10f);

		AssertThat(Engine_PropStreamer.ComputeIndirectFoliageMaxDrawDist(0f, 1f, 1f, 50f)).IsEqual(0f);
		AssertThat(Engine_PropStreamer.ComputeIndirectFoliageMaxDrawDist(1f, 1f, 0f, 50f)).IsEqual(0f);
	}

	[TestCase]
	public void UiParticles_ResolveGlintViewportSizeUsesQuarterResolutionWithFloor()
	{
		AssertThat(Engine_UiParticles.ResolveGlintViewportSize(new Vector2I(1920, 1080)))
			.IsEqual(new Vector2I(480, 270));
		AssertThat(Engine_UiParticles.ResolveGlintViewportSize(new Vector2I(2560, 1440)))
			.IsEqual(new Vector2I(640, 360));
		AssertThat(Engine_UiParticles.ResolveGlintViewportSize(new Vector2I(1, 0)))
			.IsEqual(new Vector2I(2, 2));
	}
}
