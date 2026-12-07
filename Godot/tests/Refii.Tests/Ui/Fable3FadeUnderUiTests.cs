namespace Refii.Tests.Ui;

using GdUnit4;
using Refii.Titles.Fable3;
using Refii.Ui;
using static GdUnit4.Assertions;

/// <summary>
/// The screen fade stands under the UI while a box the guest drew after its fade, or a console surface, is up
/// (Engine_UiScreenFade.StandsUnderUi, both titles): the guest submits its fade before its GUI, so its own box
/// (Fable 3's pause message in an in-game cutscene) and a splash raised under a held fade are read over the
/// black. Fable 3's surfaces fold into the console term (Fable3Hud.FadeUnderUi). Pure.
/// </summary>
[TestSuite]
public class Fable3FadeUnderUiTests
{
	/// <summary>Fable 2's GameUi passes (GuestMessageBox != 0, Engine_UiDisplayBoxes.Open.Count != 0): the OR it always was.</summary>
	[TestCase]
	public void TheSharedRuleIsFableTwosOr()
	{
		AssertThat(Engine_UiScreenFade.StandsUnderUi(false, false)).IsFalse();
		AssertThat(Engine_UiScreenFade.StandsUnderUi(true, false)).IsTrue();
		AssertThat(Engine_UiScreenFade.StandsUnderUi(false, true)).IsTrue();
		AssertThat(Engine_UiScreenFade.StandsUnderUi(true, true)).IsTrue();
	}

	[TestCase]
	public void TheGuestsOwnBoxIsDrawnOverTheFade()
	{
		AssertThat(Fable3Hud.FadeUnderUi(true, false, false, false, false)).IsTrue();
	}

	[TestCase]
	public void TheSplashIsDrawnOverTheFade()
	{
		AssertThat(Fable3Hud.FadeUnderUi(false, false, false, false, true)).IsTrue();
	}

	[TestCase]
	public void OurConsoleSurfacesStillStandOverTheFade()
	{
		AssertThat(Fable3Hud.FadeUnderUi(false, true, false, false, false)).IsTrue();
		AssertThat(Fable3Hud.FadeUnderUi(false, false, true, false, false)).IsTrue();
		AssertThat(Fable3Hud.FadeUnderUi(false, false, false, true, false)).IsTrue();
	}

	[TestCase]
	public void WithNoneOfThemTheFadeCoversTheUi()
	{
		AssertThat(Fable3Hud.FadeUnderUi(false, false, false, false, false)).IsFalse();
	}
}
