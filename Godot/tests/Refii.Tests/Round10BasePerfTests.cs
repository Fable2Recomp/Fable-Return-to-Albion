namespace Refii.Tests;

using System;
using System.Runtime.InteropServices;
using GdUnit4;
using Godot;
using Refii.Core;
using Refii.Fx;
using Refii.Game;
using Refii.Host;
using Refii.Level;
using Refii.Lighting;
using Refii.Textures;
using Refii.Titles.Fable2;
using Refii.Ui;
using static GdUnit4.Assertions;

[TestSuite]
public class Round10BasePerfTests
{
	[TestCase]
	public void IndirectFoliage_PackBatchPushConstants_WritesStd430Layout()
	{
		Span<byte> buf = stackalloc byte[16];
		Engine_GpuIndirectFoliage.PackBatchPushConstants(
			mode: 2u,
			instanceCount: 1234u,
			surfaceCount: 3u,
			maxDist: 75.5f,
			buf);

		AssertThat(MemoryMarshal.Read<uint>(buf[..4])).IsEqual(2u);
		AssertThat(MemoryMarshal.Read<uint>(buf.Slice(4, 4))).IsEqual(1234u);
		AssertThat(MemoryMarshal.Read<uint>(buf.Slice(8, 4))).IsEqual(3u);
		AssertThat(MemoryMarshal.Read<float>(buf.Slice(12, 4))).IsEqual(75.5f);
	}

	[TestCase]
	public void FxDepthCapture_ComputeHalfResTargetSize_HalvesAndClamps()
	{
		AssertThat(Engine_FxDepthCaptureEffect.ComputeHalfResTargetSize(new Vector2I(1920, 1080)))
			.IsEqual(new Vector2I(960, 540));
		AssertThat(Engine_FxDepthCaptureEffect.ComputeHalfResTargetSize(new Vector2I(1921, 1081)))
			.IsEqual(new Vector2I(961, 541));
		AssertThat(Engine_FxDepthCaptureEffect.ComputeHalfResTargetSize(new Vector2I(1, 0)))
			.IsEqual(new Vector2I(1, 1));
	}

	[TestCase]
	public void UiParticles_ShouldRenderGlintFrame_ThrottlesIdleAt30HzAndWakesOnBurst()
	{
		float accum = 0f;
		// Two 60Hz ticks (~16.6ms): first tick skips (16.6ms < 33.3ms), second renders (~33.3ms).
		bool first = Engine_UiParticles.ShouldRenderGlintFrame(
			hasBursts: false, freshSpawnOrBurst: false, delta: 0.0167f, ref accum, out float dt1);
		AssertThat(first).IsFalse();
		AssertThat(dt1).IsEqual(0f);

		bool second = Engine_UiParticles.ShouldRenderGlintFrame(
			hasBursts: false, freshSpawnOrBurst: false, delta: 0.0167f, ref accum, out float dt2);
		AssertThat(second).IsTrue();
		AssertThat(dt2).IsGreater(0.03f);

		// A fresh spawn/burst wakes immediately and drains accumulated dt.
		accum = 0.01f;
		bool wake = Engine_UiParticles.ShouldRenderGlintFrame(
			hasBursts: false, freshSpawnOrBurst: true, delta: 0.0167f, ref accum, out float dtWake);
		AssertThat(wake).IsTrue();
		AssertThat(MathF.Abs(dtWake - 0.0267f)).IsLess(1e-5f);
		AssertThat(accum).IsEqual(0f);
	}

	[TestCase]
	public void UiViewportController_EmptyInGameDemandDisablesHiddenHudAndPreservesOverlays()
	{
		// Normal hidden HUD in-game: no HUD element, no marks, no pause/modal => EmptyInGame (Disabled).
		AssertThat(Engine_UiViewportController.ResolveDemand(
			concealedOrCovered: false,
			inGame: true,
			frontEndActive: false,
			anyOverlayOrMenuVisible: false,
			hasBareHudVisible: false,
			hasWorldMarks: false,
			hasModPieces: false)).IsEqual(UiViewportDemand.EmptyInGame);

		// Visible mark keeps bare HUD path active (DirtyTracked).
		AssertThat(Engine_UiViewportController.ResolveDemand(
			false, true, false, false, false, hasWorldMarks: true, false)).IsEqual(UiViewportDemand.DirtyTracked);

		// Any active overlay or mod piece stays Continuous.
		AssertThat(Engine_UiViewportController.ResolveDemand(
			false, true, false, anyOverlayOrMenuVisible: true, false, false, false)).IsEqual(UiViewportDemand.Continuous);
		AssertThat(Engine_UiViewportController.ResolveDemand(
			false, true, false, false, true, false, hasModPieces: true)).IsEqual(UiViewportDemand.Continuous);
	}

	[TestCase]
	public void FxDisplacement_ResolveWakeState_EliminatesTrailingLingerFrame()
	{
		ulong lastActive = 10;
		ulong lastStatic = 10;

		// No new frame notification => stays inactive without a 1-frame linger.
		bool idle = Engine_FxDisplacement.ResolveWakeState(
			enabled: true, activeFrame: 10, staticFrame: 10,
			ref lastActive, ref lastStatic, out bool stated, out bool staticOnly);
		AssertThat(idle).IsFalse();
		AssertThat(stated).IsFalse();
		AssertThat(staticOnly).IsFalse();

		// Static-only notification wakes cleanly and advances lastStatic once.
		bool wakeStatic = Engine_FxDisplacement.ResolveWakeState(
			enabled: true, activeFrame: 10, staticFrame: 11,
			ref lastActive, ref lastStatic, out stated, out staticOnly);
		AssertThat(wakeStatic).IsTrue();
		AssertThat(stated).IsFalse();
		AssertThat(staticOnly).IsTrue();
		AssertThat(lastStatic).IsEqual(11ul);

		// Immediate next frame with no new notifications goes straight back to sleep.
		bool nextIdle = Engine_FxDisplacement.ResolveWakeState(
			enabled: true, activeFrame: 10, staticFrame: 11,
			ref lastActive, ref lastStatic, out _, out _);
		AssertThat(nextIdle).IsFalse();
	}

	[TestCase]
	public void VisibilityOracle_ShouldBumpReadbackContentGeneration_BumpsOnlyOnDelta()
	{
		AssertThat(Engine_VisibilityOracle.ShouldBumpReadbackContentGeneration(false, false, false, false)).IsFalse();
		AssertThat(Engine_VisibilityOracle.ShouldBumpReadbackContentGeneration(true, false, false, false)).IsTrue();
		AssertThat(Engine_VisibilityOracle.ShouldBumpReadbackContentGeneration(false, true, false, false)).IsTrue();
		AssertThat(Engine_VisibilityOracle.ShouldBumpReadbackContentGeneration(false, false, true, false)).IsTrue();
		AssertThat(Engine_VisibilityOracle.ShouldBumpReadbackContentGeneration(false, false, false, true)).IsTrue();
	}

	[TestCase]
	public void StaticHiZCuller_HasMeaningfulLightTravelChange_AppliesIndoorsAndDeadband()
	{
		var sunA = new Vector3(0f, -1f, 0f);
		float tinyRad = 0.1f * MathF.PI / 180f;
		var sunTiny = new Vector3(MathF.Sin(tinyRad), -MathF.Cos(tinyRad), 0f);
		float bigRad = 1.0f * MathF.PI / 180f;
		var sunBig = new Vector3(MathF.Sin(bigRad), -MathF.Cos(bigRad), 0f);

		// Indoors/night skips shadow light-travel churn even for large deltas.
		AssertThat(Engine_StaticHiZCuller.HasMeaningfulLightTravelChange(false, sunBig, sunA)).IsFalse();
		// Outdoors < 0.25 deg stays within deadband.
		AssertThat(Engine_StaticHiZCuller.HasMeaningfulLightTravelChange(true, sunTiny, sunA)).IsFalse();
		// Outdoors > 0.25 deg wakes static shadow pass.
		AssertThat(Engine_StaticHiZCuller.HasMeaningfulLightTravelChange(true, sunBig, sunA)).IsTrue();
	}

	[TestCase]
	public void LightShadowBudget_ShouldFastSkipSettledFixture_SkipsOnlySettledDarkCulled()
	{
		AssertThat(Engine_LightShadowBudget.ShouldFastSkipSettledFixture(
			bakedVisible: false, dynamicTarget: 0f, dynamicProgress: 0f,
			shown: false, casting: false, lastBakedEnergy: 0f)).IsTrue();

		AssertThat(Engine_LightShadowBudget.ShouldFastSkipSettledFixture(
			bakedVisible: true, dynamicTarget: 0f, dynamicProgress: 0f,
			shown: false, casting: false, lastBakedEnergy: 0f)).IsFalse();

		AssertThat(Engine_LightShadowBudget.ShouldFastSkipSettledFixture(
			bakedVisible: false, dynamicTarget: 1f, dynamicProgress: 0.2f,
			shown: false, casting: false, lastBakedEnergy: 0f)).IsFalse();

		AssertThat(Engine_LightShadowBudget.ShouldFastSkipSettledFixture(
			bakedVisible: false, dynamicTarget: 0f, dynamicProgress: 0f,
			shown: false, casting: false, lastBakedEnergy: 0.5f)).IsFalse();
	}

	[TestCase]
	public void TextureUpload_IsBarrierMatured_EnforcesFramesAndRenderBarrierEpoch()
	{
		// Before frame hold expires.
		AssertThat(Engine_TextureUpload.IsBarrierMatured(10, 9, false, 1, 1)).IsFalse();
		// Single-threaded: matures immediately once hold expires.
		AssertThat(Engine_TextureUpload.IsBarrierMatured(10, 10, false, 5, 0)).IsTrue();
		// Separate render thread: still blocked while ackEpoch < submitEpoch.
		AssertThat(Engine_TextureUpload.IsBarrierMatured(10, 20, true, 5, 4)).IsFalse();
		// Separate render thread: matures once ackEpoch >= submitEpoch.
		AssertThat(Engine_TextureUpload.IsBarrierMatured(10, 20, true, 5, 5)).IsTrue();
	}

	[TestCase]
	public void GameEntities_ShouldFastSkipSettledNodelessRecord_GatesStaticDeferredAndNothingToDraw()
	{
		// StaticDeferred with unchanged gen -> skip.
		AssertThat(GameEntities.ShouldFastSkipSettledNodelessRecord(
			rowChangedThisWalk: false,
			dirtyMask: HostBridge.AppearanceDirtyMask.None,
			isPrincipal: false,
			hasNode: false,
			hasAnimator: false,
			hasDisarticulated: false,
			hasPendingCrumble: false,
			hasCorpse: false,
			deferredStaticHiddenGen: 4,
			currentStaticHiddenGen: 4,
			nothingToDraw: false,
			modelHash: 123u,
			dueForNothingToDrawReconcile: false,
			titleRestatesEntities: false)).IsTrue();

		// Global static-hidden generation changed -> wake so entity can realize.
		AssertThat(GameEntities.ShouldFastSkipSettledNodelessRecord(
			rowChangedThisWalk: false,
			dirtyMask: HostBridge.AppearanceDirtyMask.None,
			isPrincipal: false,
			hasNode: false,
			hasAnimator: false,
			hasDisarticulated: false,
			hasPendingCrumble: false,
			hasCorpse: false,
			deferredStaticHiddenGen: 4,
			currentStaticHiddenGen: 5,
			nothingToDraw: false,
			modelHash: 123u,
			dueForNothingToDrawReconcile: false,
			titleRestatesEntities: false)).IsFalse();

		// NothingToDraw without a model and without due reconcile skips, whereas non-zero modelHash stays live.
		AssertThat(GameEntities.ShouldFastSkipSettledNodelessRecord(
			rowChangedThisWalk: false,
			dirtyMask: HostBridge.AppearanceDirtyMask.None,
			isPrincipal: false,
			hasNode: false,
			hasAnimator: false,
			hasDisarticulated: false,
			hasPendingCrumble: false,
			hasCorpse: false,
			deferredStaticHiddenGen: 0,
			currentStaticHiddenGen: 5,
			nothingToDraw: true,
			modelHash: 0u,
			dueForNothingToDrawReconcile: false,
			titleRestatesEntities: false)).IsTrue();

		AssertThat(GameEntities.ShouldFastSkipSettledNodelessRecord(
			rowChangedThisWalk: false,
			dirtyMask: HostBridge.AppearanceDirtyMask.None,
			isPrincipal: false,
			hasNode: false,
			hasAnimator: false,
			hasDisarticulated: false,
			hasPendingCrumble: false,
			hasCorpse: false,
			deferredStaticHiddenGen: 0,
			currentStaticHiddenGen: 5,
			nothingToDraw: true,
			modelHash: 123u,
			dueForNothingToDrawReconcile: false,
			titleRestatesEntities: false)).IsFalse();
	}

	[TestCase]
	public void GameEntities_ShouldPollRigPropAnimState_BacksOffDormantAndWakesOnDelta()
	{
		int countdown = 0;
		// Streak < 3 always polls.
		AssertThat(GameEntities.ShouldPollRigPropAnimState(
			isCharacterRig: false, emptyLeafStreak: 2, guestStateChanged: false,
			wakeRefresh: false, needsBatchRefresh: false, ref countdown)).IsTrue();

		// Streak >= 3 sets cadence countdown (15 -> countdown becomes 14) and skips the next 14 calls.
		AssertThat(GameEntities.ShouldPollRigPropAnimState(
			false, emptyLeafStreak: 3, false, false, false, ref countdown)).IsTrue();
		AssertThat(countdown).IsEqual(14);
		AssertThat(GameEntities.ShouldPollRigPropAnimState(
			false, emptyLeafStreak: 3, false, false, false, ref countdown)).IsFalse();
		AssertThat(countdown).IsEqual(13);

		// Entity state change wakes immediately and resets countdown to 0.
		AssertThat(GameEntities.ShouldPollRigPropAnimState(
			false, emptyLeafStreak: 5, guestStateChanged: true, false, false, ref countdown)).IsTrue();
		AssertThat(countdown).IsEqual(0);
	}

	[TestCase]
	public void FxSystem_AsyncMissCacheAndTextureReadyGeneration_InvalidateOnNotify()
	{
		long g0 = Engine_FxSystem.TextureReadyGeneration;
		AssertThat(Engine_FxSystem.IsPendingAsyncMissCached(g0, g0)).IsTrue();

		Engine_FxSystem.NotifyTextureReady();
		long g1 = Engine_FxSystem.TextureReadyGeneration;
		AssertThat(g1).IsGreater(g0);
		AssertThat(Engine_FxSystem.IsPendingAsyncMissCached(g0, g1)).IsFalse();
		AssertThat(Engine_FxSystem.IsPendingAsyncMissCached(g1, g1)).IsTrue();
	}

	[TestCase]
	public void GameDevTabSettings_ShouldFlushDebouncedWrite_RespectsTimerThreshold()
	{
		AssertThat(GameDevTabSettings.DebounceDelaySeconds).IsEqual(0.15);
		AssertThat(GameDevTabSettings.ShouldFlushDebouncedWrite(0.15)).IsFalse();
		AssertThat(GameDevTabSettings.ShouldFlushDebouncedWrite(0.001)).IsFalse();
		AssertThat(GameDevTabSettings.ShouldFlushDebouncedWrite(0.0)).IsTrue();
		AssertThat(GameDevTabSettings.ShouldFlushDebouncedWrite(-0.02)).IsTrue();
	}
}
