namespace Refii.Tests;

using GdUnit4;
using Godot;
using Refii.Core;
using Refii.Game;
using Refii.Titles.Fable2;
using Refii.Ui;
using static GdUnit4.Assertions;

[TestSuite]
public class Round11DecouplingTests
{
	[TestCase]
	public void UiViewportController_ResolveDemand_NeverDisablesFrontEndMainMenu()
	{
		// Regression lock: Front-End (inGame == false) MUST resolve to Continuous even when
		// no bare HUD, world marks, or in-game overlays exist.
		AssertThat(Engine_UiViewportController.ResolveDemand(
			concealedOrCovered: false,
			inGame: false,
			frontEndActive: false,
			anyOverlayOrMenuVisible: false,
			hasBareHudVisible: false,
			hasWorldMarks: false,
			hasModPieces: false)).IsEqual(UiViewportDemand.Continuous);

		AssertThat(Engine_UiViewportController.ResolveDemand(
			concealedOrCovered: false,
			inGame: true,
			frontEndActive: true,
			anyOverlayOrMenuVisible: false,
			hasBareHudVisible: false,
			hasWorldMarks: false,
			hasModPieces: false)).IsEqual(UiViewportDemand.Continuous);

		// Concealed (video covering or load cover held) always disables immediately.
		AssertThat(Engine_UiViewportController.ResolveDemand(
			concealedOrCovered: true,
			inGame: false,
			frontEndActive: true,
			anyOverlayOrMenuVisible: true,
			hasBareHudVisible: true,
			hasWorldMarks: true,
			hasModPieces: true)).IsEqual(UiViewportDemand.Concealed);

		// In-game bare HUD (with no overlays) uses DirtyTracked.
		AssertThat(Engine_UiViewportController.ResolveDemand(
			concealedOrCovered: false,
			inGame: true,
			frontEndActive: false,
			anyOverlayOrMenuVisible: false,
			hasBareHudVisible: true,
			hasWorldMarks: false,
			hasModPieces: false)).IsEqual(UiViewportDemand.DirtyTracked);
	}

	[TestCase]
	public void UiViewportController_EvaluateDirtyTracked_HandlesWarmFramesDeltaAndResize()
	{
		var controller = new Engine_UiViewportController();
		var sizeA = new Vector2I(1920, 1080);
		var sizeB = new Vector2I(2560, 1440);

		// First two warm frames are dirty even with static visualGen.
		AssertThat(controller.EvaluateDirtyTracked(sizeA, visualGen: 10ul, extraDirty: false)).IsTrue();
		AssertThat(controller.EvaluateDirtyTracked(sizeA, visualGen: 10ul, extraDirty: false)).IsTrue();

		// Third frame with unchanged state is clean.
		AssertThat(controller.EvaluateDirtyTracked(sizeA, visualGen: 10ul, extraDirty: false)).IsFalse();

		// Visual generation change or extraDirty triggers a single redraw.
		AssertThat(controller.EvaluateDirtyTracked(sizeA, visualGen: 11ul, extraDirty: false)).IsTrue();
		AssertThat(controller.EvaluateDirtyTracked(sizeA, visualGen: 11ul, extraDirty: false)).IsFalse();
		AssertThat(controller.EvaluateDirtyTracked(sizeA, visualGen: 11ul, extraDirty: true)).IsTrue();
		AssertThat(controller.EvaluateDirtyTracked(sizeA, visualGen: 11ul, extraDirty: false)).IsFalse();

		// Resize re-arms 2 warm frames.
		AssertThat(controller.EvaluateDirtyTracked(sizeB, visualGen: 11ul, extraDirty: false)).IsTrue();
		AssertThat(controller.EvaluateDirtyTracked(sizeB, visualGen: 11ul, extraDirty: false)).IsTrue();
		AssertThat(controller.EvaluateDirtyTracked(sizeB, visualGen: 11ul, extraDirty: false)).IsFalse();
	}

	[TestCase]
	public void UiViewportController_ShouldAssignOnceMode_ReassertsOnceAndClearsDisabledOnce()
	{
		AssertThat(Engine_UiViewportController.ShouldAssignOnceMode(
			SubViewport.UpdateMode.Disabled, dirty: true, out SubViewport.UpdateMode next1)).IsTrue();
		AssertThat(next1).IsEqual(SubViewport.UpdateMode.Once);

		AssertThat(Engine_UiViewportController.ShouldAssignOnceMode(
			SubViewport.UpdateMode.Once, dirty: true, out SubViewport.UpdateMode next2)).IsTrue();
		AssertThat(next2).IsEqual(SubViewport.UpdateMode.Once);

		AssertThat(Engine_UiViewportController.ShouldAssignOnceMode(
			SubViewport.UpdateMode.Once, dirty: false, out SubViewport.UpdateMode next3)).IsTrue();
		AssertThat(next3).IsEqual(SubViewport.UpdateMode.Disabled);

		AssertThat(Engine_UiViewportController.ShouldAssignOnceMode(
			SubViewport.UpdateMode.Disabled, dirty: false, out SubViewport.UpdateMode next4)).IsFalse();
		AssertThat(next4).IsEqual(SubViewport.UpdateMode.Disabled);
	}

	[TestCase]
	public void GameUi_ResolveUiLifecyclePhase_PartitionsFrontEndFromInGame()
	{
		AssertThat(GameUi.ResolveUiLifecyclePhase(inGame: false, frontEndUp: true))
			.IsEqual(GameUi.UiLifecyclePhase.FrontEnd);
		AssertThat(GameUi.ResolveUiLifecyclePhase(inGame: false, frontEndUp: false))
			.IsEqual(GameUi.UiLifecyclePhase.FrontEnd);
		AssertThat(GameUi.ResolveUiLifecyclePhase(inGame: true, frontEndUp: true))
			.IsEqual(GameUi.UiLifecyclePhase.FrontEnd);
		AssertThat(GameUi.ResolveUiLifecyclePhase(inGame: true, frontEndUp: false))
			.IsEqual(GameUi.UiLifecyclePhase.InGame);
	}

	[TestCase]
	public void UiParticles_ShouldRenderGlintIntoParentViewport_RequiresVisibleAndEnabledParent()
	{
		AssertThat(Engine_UiParticles.ShouldRenderGlintIntoParentViewport(visibleInTree: false, parentViewportDisabled: false)).IsFalse();
		AssertThat(Engine_UiParticles.ShouldRenderGlintIntoParentViewport(visibleInTree: true, parentViewportDisabled: true)).IsFalse();
		AssertThat(Engine_UiParticles.ShouldRenderGlintIntoParentViewport(visibleInTree: false, parentViewportDisabled: true)).IsFalse();
		AssertThat(Engine_UiParticles.ShouldRenderGlintIntoParentViewport(visibleInTree: true, parentViewportDisabled: false)).IsTrue();
	}

	[TestCase]
	public void SessionLifecycle_ShouldNodeProcessForLifecycle_RespectsScope()
	{
		AssertThat(Engine_SessionLifecycle.ShouldNodeProcessForLifecycle(false, false, SessionNodeScope.InGameOnly)).IsFalse();
		AssertThat(Engine_SessionLifecycle.ShouldNodeProcessForLifecycle(true, false, SessionNodeScope.InGameOnly)).IsTrue();
		AssertThat(Engine_SessionLifecycle.ShouldNodeProcessForLifecycle(true, false, SessionNodeScope.ActiveWorldOnly)).IsFalse();
		AssertThat(Engine_SessionLifecycle.ShouldNodeProcessForLifecycle(true, true, SessionNodeScope.ActiveWorldOnly)).IsTrue();
	}

	[TestCase]
	public void GameWindow_ShouldRunWorldTicks_RequiresActiveWorld()
	{
		AssertThat(GameWindow.ShouldRunWorldTicks(false)).IsFalse();
		AssertThat(GameWindow.ShouldRunWorldTicks(true)).IsTrue();
	}
}
