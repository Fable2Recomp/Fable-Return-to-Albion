namespace Refii.Tests.Ui;

using System.Collections.Generic;
using GdUnit4;
using Godot;
using Refii.Launcher.Core;
using Refii.Titles.Fable2;
using Refii.Ui;
using static GdUnit4.Assertions;

[TestSuite]
public class UiAspectLockTests
{
	[TestCase]
	public void ParseAspectResolvesSupportedLocks()
	{
		AssertThat(Engine_UiAspectLock.ParseAspect("16:9")).IsEqualApprox(16f / 9f, 0.001f);
		AssertThat(Engine_UiAspectLock.ParseAspect("21:9")).IsEqualApprox(21f / 9f, 0.001f);
		AssertThat(Engine_UiAspectLock.ParseAspect("32:9")).IsEqualApprox(32f / 9f, 0.001f);
		AssertThat(float.IsInfinity(Engine_UiAspectLock.ParseAspect("unknown"))).IsTrue();
	}

	[TestCase]
	public void MenuPillarboxFractionMatchesUltrawideLocks()
	{
		var w32x9 = new Vector2(5120f, 1440f);
		var w21x9 = new Vector2(3440f, 1440f);
		var w16x9 = new Vector2(1920f, 1080f);
		var w4x3 = new Vector2(1280f, 960f);

		// 32:9 locked to 16:9 -> 25% bar on each side, 50% menu in middle.
		AssertThat(Engine_UiAspectLock.MenuPillarboxFraction(w32x9, 16f / 9f)).IsEqualApprox(0.25f, 0.001f);
		// 32:9 locked to 21:9 -> (1 - 21/32) * 0.5 = 11/64 ≈ 0.171875.
		AssertThat(Engine_UiAspectLock.MenuPillarboxFraction(w32x9, 21f / 9f)).IsEqualApprox(11f / 64f, 0.001f);
		// 32:9 locked to 32:9 -> no bars.
		AssertThat(Engine_UiAspectLock.MenuPillarboxFraction(w32x9, 32f / 9f)).IsEqualApprox(0f, 0.001f);
		// 21:9 locked to 16:9 -> (1 - (16/9)/(3440/1440)) * 0.5 ≈ 0.1279.
		float expected21 = (1f - ((16f / 9f) / (3440f / 1440f))) * 0.5f;
		AssertThat(Engine_UiAspectLock.MenuPillarboxFraction(w21x9, 16f / 9f)).IsEqualApprox(expected21, 0.001f);
		// Standard 16:9 and 4:3 -> never any bars.
		AssertThat(Engine_UiAspectLock.MenuPillarboxFraction(w16x9, 16f / 9f)).IsEqualApprox(0f, 0.001f);
		AssertThat(Engine_UiAspectLock.MenuPillarboxFraction(w4x3, 16f / 9f)).IsEqualApprox(0f, 0.001f);
	}

	[TestCase]
	public void HudExtentClampsUltrawideWithoutDistortingStandardAspects()
	{
		var w32x9 = new Vector2(5120f, 1440f);
		var w16x9 = new Vector2(1920f, 1080f);
		var w4x3 = new Vector2(1280f, 960f);

		Vector2 expected16x9 = Engine_HudLayout.CanvasExtent(w16x9);
		Vector2 clamped16x9 = Engine_HudLayout.HudExtent(w32x9, 16f / 9f);
		AssertThat(clamped16x9.X).IsEqualApprox(expected16x9.X, 0.01f);
		AssertThat(clamped16x9.Y).IsEqualApprox(expected16x9.Y, 0.01f);

		// 32:9 unlocked stays full width.
		Vector2 full32x9 = Engine_HudLayout.CanvasExtent(w32x9);
		AssertThat(Engine_HudLayout.HudExtent(w32x9, 32f / 9f).X).IsEqualApprox(full32x9.X, 0.01f);

		// 4:3 keeps its exact extent under 16:9 lock.
		Vector2 expected4x3 = Engine_HudLayout.CanvasExtent(w4x3);
		AssertThat(Engine_HudLayout.HudExtent(w4x3, 16f / 9f)).IsEqual(expected4x3);
	}

	[TestCase]
	public void LoadingCoverForMenuAspectPreventsUltrawideZoomCrop()
	{
		var w32x9 = new Vector2(5120f, 1440f);
		(float scaleLocked, Vector2 offsetLocked) = Engine_UiLoadingArt.CoverForMenuAspect(w32x9, 16f / 9f);
		// At 1440px tall with 16:9 lock, scale must be 1440 / 720 = 2.0 (uncropped), centered horizontally.
		AssertThat(scaleLocked).IsEqualApprox(2.0f, 0.001f);
		AssertThat(offsetLocked.X).IsEqualApprox((5120f - 2560f) * 0.5f, 0.1f);
		AssertThat(offsetLocked.Y).IsEqualApprox(0f, 0.001f);

		// Unlocked 32:9 behaves identically to Cover().
		(float scaleFull, Vector2 offsetFull) = Engine_UiLoadingArt.Cover(w32x9);
		(float scale32, Vector2 offset32) = Engine_UiLoadingArt.CoverForMenuAspect(w32x9, 32f / 9f);
		AssertThat(scale32).IsEqualApprox(scaleFull, 0.001f);
		AssertThat(offset32).IsEqual(offsetFull);
	}

	[TestCase]
	public void ContextualAspectLocksAppearAndFilterForUltrawideOnly()
	{
		RuntimeCVarDefinition? hudDef = null;
		RuntimeCVarDefinition? menuDef = null;
		foreach (RuntimeCVarDefinition def in RuntimeCVarsGodot.Definitions)
		{
			if (def.Name == Engine_UiAspectLock.HudKey) hudDef = def;
			if (def.Name == Engine_UiAspectLock.MenuKey) menuDef = def;
		}

		AssertThat(hudDef).IsNotNull();
		AssertThat(menuDef).IsNotNull();

		var standard = new Dictionary<string, string> { ["display_aspect"] = "16:9" };
		var ultra21 = new Dictionary<string, string> { ["display_aspect"] = "21:9" };
		var ultra32 = new Dictionary<string, string> { ["display_aspect"] = "32:9" };

		AssertThat(SettingMetadata.IsContextuallyVisible(hudDef!, standard)).IsFalse();
		AssertThat(SettingMetadata.IsContextuallyVisible(menuDef!, standard)).IsFalse();

		AssertThat(SettingMetadata.IsContextuallyVisible(hudDef!, ultra21)).IsTrue();
		AssertThat(SettingMetadata.IsContextuallyVisible(menuDef!, ultra21)).IsTrue();

		AssertThat(SettingMetadata.IsContextuallyVisible(hudDef!, ultra32)).IsTrue();
		AssertThat(SettingMetadata.IsContextuallyVisible(menuDef!, ultra32)).IsTrue();

		List<RuntimeCVarOption> options21 = RuntimeSettingsModel.OptionsFor(hudDef!, ultra21);
		AssertThat(options21.Count).IsEqual(2);
		AssertThat(options21[0].Value).IsEqual("16:9");
		AssertThat(options21[1].Value).IsEqual("21:9");

		List<RuntimeCVarOption> options32 = RuntimeSettingsModel.OptionsFor(hudDef!, ultra32);
		AssertThat(options32.Count).IsEqual(3);
		AssertThat(options32[2].Value).IsEqual("32:9");
	}

	[TestCase]
	public void MenuPillarboxVisibilityGateStaysOffDuringGameplayAndOnForMenus()
	{
		// Normal gameplay -> OFF (even if a stale frontEndUp flag were somehow true while inGame).
		AssertThat(GameUi.ShouldShowMenuPillarbox(
			revealed: true, videoPlaying: false, takingStill: false, loadingShowing: false,
			inGame: true, frontEndUp: false, pauseVisible: false, fullScreenBookVisible: false, hostBookOpen: false)).IsFalse();
		AssertThat(GameUi.ShouldShowMenuPillarbox(
			revealed: true, videoPlaying: false, takingStill: false, loadingShowing: false,
			inGame: true, frontEndUp: true, pauseVisible: false, fullScreenBookVisible: false, hostBookOpen: false)).IsFalse();

		// Front-end (title / main menu) -> ON.
		AssertThat(GameUi.ShouldShowMenuPillarbox(
			revealed: true, videoPlaying: false, takingStill: false, loadingShowing: false,
			inGame: false, frontEndUp: true, pauseVisible: false, fullScreenBookVisible: false, hostBookOpen: false)).IsTrue();

		// Pause root -> ON.
		AssertThat(GameUi.ShouldShowMenuPillarbox(
			revealed: true, videoPlaying: false, takingStill: false, loadingShowing: false,
			inGame: true, frontEndUp: false, pauseVisible: true, fullScreenBookVisible: false, hostBookOpen: false)).IsTrue();

		// In-game full-screen menu/book (Equipment, Options, World Map, Shop, etc.) -> ON.
		AssertThat(GameUi.ShouldShowMenuPillarbox(
			revealed: true, videoPlaying: false, takingStill: false, loadingShowing: false,
			inGame: true, frontEndUp: false, pauseVisible: false, fullScreenBookVisible: true, hostBookOpen: false)).IsTrue();

		// Host list/page book (Multiplayer, Mods, HostBox) -> ON.
		AssertThat(GameUi.ShouldShowMenuPillarbox(
			revealed: true, videoPlaying: false, takingStill: false, loadingShowing: false,
			inGame: true, frontEndUp: false, pauseVisible: false, fullScreenBookVisible: false, hostBookOpen: true)).IsTrue();

		// Video, loading screen, screenshot still, or unrevealed -> OFF even when a menu is open.
		AssertThat(GameUi.ShouldShowMenuPillarbox(
			revealed: true, videoPlaying: true, takingStill: false, loadingShowing: false,
			inGame: false, frontEndUp: true, pauseVisible: false, fullScreenBookVisible: false, hostBookOpen: false)).IsFalse();
		AssertThat(GameUi.ShouldShowMenuPillarbox(
			revealed: true, videoPlaying: false, takingStill: true, loadingShowing: false,
			inGame: true, frontEndUp: false, pauseVisible: true, fullScreenBookVisible: false, hostBookOpen: false)).IsFalse();
		AssertThat(GameUi.ShouldShowMenuPillarbox(
			revealed: true, videoPlaying: false, takingStill: false, loadingShowing: true,
			inGame: true, frontEndUp: false, pauseVisible: true, fullScreenBookVisible: false, hostBookOpen: false)).IsFalse();
		AssertThat(GameUi.ShouldShowMenuPillarbox(
			revealed: false, videoPlaying: false, takingStill: false, loadingShowing: false,
			inGame: false, frontEndUp: true, pauseVisible: false, fullScreenBookVisible: false, hostBookOpen: false)).IsFalse();
	}
}
