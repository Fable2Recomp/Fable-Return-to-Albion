namespace Refii.Tests.Camera;

using GdUnit4;
using Refii.Camera;
using static GdUnit4.Assertions;

/// <summary>
/// A scripted shot on player one's camera holds the couch screen as one view (Engine_CutsceneShot): which
/// stated Player.SetOverrideCameraMode calls start and end it, and which keep the split. Pure.
/// </summary>
[TestSuite]
public class CutsceneShotTests
{
	[TestCase]
	public void TheScriptedShotsAreSimpleCutsceneAndNoUpdate()
	{
		AssertThat(Engine_CutsceneShot.IsShot(Engine_CutsceneShot.ModeSimple)).IsTrue();
		AssertThat(Engine_CutsceneShot.IsShot(Engine_CutsceneShot.ModeCutscene)).IsTrue();
		AssertThat(Engine_CutsceneShot.IsShot(Engine_CutsceneShot.ModeNoUpdate)).IsTrue();
		// DEFAULT, GAME (a conversation's look-at, a mod's hold), the aims, ICS, FIRST_PERSON (a mod's hold), the
		// canned actions and the debug cameras keep the split.
		foreach (int mode in new[] { 0, 2, 3, 4, 5, 6, 7, 8, 9, 10, 12, 13, 14, 16 })
		{
			AssertThat(Engine_CutsceneShot.IsShot(mode)).OverrideFailureMessage($"mode {mode}").IsFalse();
		}
	}

	[TestCase]
	public void AShotOnPlayerOnesCameraHoldsUntilItIsGivenBack()
	{
		Engine_CutsceneShot.Forget();
		AssertThat(Engine_CutsceneShot.Holds(inGame: true)).IsFalse();

		AssertThat(Engine_CutsceneShot.Stated(1, Engine_CutsceneShot.ModeNoUpdate, Engine_CutsceneShot.ScopeAlways)).IsTrue();
		AssertThat(Engine_CutsceneShot.Holds(inGame: true)).IsTrue();

		// The cinematic's next shot changes nothing.
		AssertThat(Engine_CutsceneShot.Stated(1, Engine_CutsceneShot.ModeSimple, Engine_CutsceneShot.ScopeNormal)).IsFalse();
		AssertThat(Engine_CutsceneShot.Holds(inGame: true)).IsTrue();

		AssertThat(Engine_CutsceneShot.Stated(1, 0, Engine_CutsceneShot.ScopeAlways)).IsTrue();
		AssertThat(Engine_CutsceneShot.Holds(inGame: true)).IsFalse();
	}

	[TestCase]
	public void ALookAtShotKeepsTheSplit()
	{
		Engine_CutsceneShot.Forget();
		AssertThat(Engine_CutsceneShot.Stated(1, Engine_CutsceneShot.ModeSimple, Engine_CutsceneShot.ScopeLookAt)).IsFalse();
		AssertThat(Engine_CutsceneShot.Holds(inGame: true)).IsFalse();

		// A look-at scope does not give back a held normal shot either.
		Engine_CutsceneShot.Stated(1, Engine_CutsceneShot.ModeSimple, Engine_CutsceneShot.ScopeAlways);
		AssertThat(Engine_CutsceneShot.Stated(1, 0, Engine_CutsceneShot.ScopeLookAt)).IsFalse();
		AssertThat(Engine_CutsceneShot.Holds(inGame: true)).IsTrue();
	}

	[TestCase]
	public void AConversationsCameraKeepsTheSplit()
	{
		Engine_CutsceneShot.Forget();
		// SetTalkingLookAtCamera: GAME in the look-at scope; a quest's GAME camera on an interesting object.
		Engine_CutsceneShot.Stated(1, 2, Engine_CutsceneShot.ScopeLookAt);
		Engine_CutsceneShot.Stated(1, 2, Engine_CutsceneShot.ScopeAlways);
		AssertThat(Engine_CutsceneShot.Holds(inGame: true)).IsFalse();
	}

	[TestCase]
	public void OnlyPlayerOnesCameraDecides()
	{
		Engine_CutsceneShot.Forget();
		AssertThat(Engine_CutsceneShot.Stated(2, Engine_CutsceneShot.ModeNoUpdate, Engine_CutsceneShot.ScopeAlways)).IsFalse();
		AssertThat(Engine_CutsceneShot.NormalMode(2)).IsEqual(Engine_CutsceneShot.ModeNoUpdate);
		AssertThat(Engine_CutsceneShot.Holds(inGame: true)).IsFalse();
	}

	[TestCase]
	public void AScopeTheSetterIgnoresAndAnUnknownPlayerChangeNothing()
	{
		Engine_CutsceneShot.Forget();
		AssertThat(Engine_CutsceneShot.Stated(1, Engine_CutsceneShot.ModeSimple, 3)).IsFalse();
		AssertThat(Engine_CutsceneShot.Stated(0, Engine_CutsceneShot.ModeSimple, Engine_CutsceneShot.ScopeAlways)).IsFalse();
		AssertThat(Engine_CutsceneShot.Stated(3, Engine_CutsceneShot.ModeSimple, Engine_CutsceneShot.ScopeAlways)).IsFalse();
		AssertThat(Engine_CutsceneShot.Holds(inGame: true)).IsFalse();
	}

	[TestCase]
	public void LeavingTheGameForgetsTheShot()
	{
		Engine_CutsceneShot.Forget();
		Engine_CutsceneShot.Stated(1, Engine_CutsceneShot.ModeSimple, Engine_CutsceneShot.ScopeAlways);
		AssertThat(Engine_CutsceneShot.Holds(inGame: false)).IsFalse();
		AssertThat(Engine_CutsceneShot.Holds(inGame: true)).IsFalse();
		AssertThat(Engine_CutsceneShot.NormalMode(1)).IsEqual(0);
	}
}
