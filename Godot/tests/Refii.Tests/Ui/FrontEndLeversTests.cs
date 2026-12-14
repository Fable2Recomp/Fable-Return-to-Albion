namespace Refii.Tests.Ui;

using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Titles.Fable2;

/// <summary>
/// The front end's levers in the form the pump parses (`TitleStart:&lt;pad&gt;`, `FrontEndRow:&lt;row&gt;`,
/// `FrontEndToTitle`, `FrontEndWarningAnswer:&lt;id&gt;:&lt;code&gt;`).
/// </summary>
[TestSuite]
public class FrontEndLeversTests
{
	[TestCase]
	public void TheLeversCarryThePad()
	{
		AssertThat(Fable2FrontEndLevers.TitleStart(0)).IsEqual("TitleStart:0");
		AssertThat(Fable2FrontEndLevers.TitleStart(3)).IsEqual("TitleStart:3");
		AssertThat(Fable2FrontEndLevers.ToTitle).IsEqual("FrontEndToTitle");
		AssertThat(Fable2FrontEndLevers.WarningAnswer(4, 38)).IsEqual("FrontEndWarningAnswer:4:38");
		AssertThat(Fable2FrontEndLevers.Row("New Game")).IsEqual("FrontEndRow:New Game");
		AssertThat(Fable2FrontEndLevers.Row("Language:3")).IsEqual("FrontEndRow:Language:3");
	}

	[TestCase]
	public void TheCardPostsTheNewGameLeverForEachHero()
	{
		AssertThat(Fable2FrontEndLevers.NewGame(girl: false)).IsEqual("NewGame:boy");
		AssertThat(Fable2FrontEndLevers.NewGame(girl: true)).IsEqual("NewGame:girl");
		AssertThat(Engine_FrontEndCardChoice.BoyAction).IsEqual("NewGame:boy");
		AssertThat(Engine_FrontEndCardChoice.GirlAction).IsEqual("NewGame:girl");
	}

	[TestCase]
	public void AStartupLogoKeepsAFromTheTitle()
	{
		AssertThat(Fable2FrontEndLevers.TitleTakesA(guestMovieOpen: true, attractPlaying: false)).IsFalse();
	}

	[TestCase]
	public void TheTitleTakesAWithNoMovieAndInItsAttract()
	{
		AssertThat(Fable2FrontEndLevers.TitleTakesA(guestMovieOpen: false, attractPlaying: false)).IsTrue();
		AssertThat(Fable2FrontEndLevers.TitleTakesA(guestMovieOpen: true, attractPlaying: true)).IsTrue();
	}
}
