namespace Refii.Tests.Ui;

using System.Collections.Generic;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Titles.Fable2;
using Mode = Refii.Titles.Fable2.Engine_FrontEndTitleFlow.Mode;

/// <summary>
/// THE TITLE'S MODES, GODOT'S OWN (Engine_FrontEndTitleFlow): the levers it pulls at the points the
/// guest's handlers acted, and what it does on the levers' stated outcomes.
/// </summary>
[TestSuite]
public class FrontEndTitleFlowTests
{
	private static Engine_FrontEndTitleFlow ReadyTitle()
	{
		var flow = new Engine_FrontEndTitleFlow();
		flow.Activated();
		flow.Behaviour("END_LEGAL");
		flow.Behaviour("CAN_PRESS_A");
		return flow;
	}

	[TestCase]
	public void TheLegalSequenceThenTheReadyPointLoadsTheAudio()
	{
		var flow = new Engine_FrontEndTitleFlow();
		flow.Activated();
		AssertThat(flow.Current).IsEqual(Mode.Legal);
		AssertThat(flow.Ready).IsFalse();
		flow.Behaviour("END_LEGAL");
		AssertThat(flow.Current).IsEqual(Mode.Idle);
		flow.Behaviour("CAN_PRESS_A");
		AssertThat(flow.Ready).IsTrue();
		AssertThat(flow.TakeLevers()).ContainsExactly(new List<string> { "TitleReady" });
	}

	[TestCase]
	public void ANotReadyTitleTakesNoStart()
	{
		var flow = new Engine_FrontEndTitleFlow();
		flow.Activated();
		flow.Press(0, 36);
		AssertThat(flow.TakeLevers()).IsEmpty();
	}

	[TestCase]
	public void ATakenStartPlaysTheStartThenHandsOver()
	{
		Engine_FrontEndTitleFlow flow = ReadyTitle();
		flow.TakeLevers();
		flow.Press(2, 36);
		flow.Press(1, 36);
		AssertThat(flow.TakeLevers()).ContainsExactly(new List<string> { "TitleStart:2" });
		flow.StartAnswered(taken: true);
		AssertThat(flow.Current).IsEqual(Mode.Started);
		AssertThat(flow.Ready).IsFalse();
		AssertThat(flow.TakeSlide()).IsEqual(Engine_FrontEndTitleFlow.StartSlide);
		AssertThat(flow.TakeCue()).IsTrue();
		AssertThat(flow.TakeCue()).IsFalse();
		flow.Behaviour("END_STARTED");
		AssertThat(flow.Current).IsEqual(Mode.Handover);
		AssertThat(flow.TakeLevers()).ContainsExactly(new List<string> { "TitleHandover" });
	}

	[TestCase]
	public void ARefusedStartStaysReady()
	{
		Engine_FrontEndTitleFlow flow = ReadyTitle();
		flow.TakeLevers();
		flow.Press(3, 36);
		flow.TakeLevers();
		flow.StartAnswered(taken: false);
		AssertThat(flow.Current).IsEqual(Mode.Idle);
		AssertThat(flow.Ready).IsTrue();
		AssertThat(flow.TakeSlide()).IsNull();
		flow.Press(0, 36);
		AssertThat(flow.TakeLevers()).ContainsExactly(new List<string> { "TitleStart:0" });
	}

	[TestCase]
	public void ThirtySecondsIdleAsksForTheAttractAndAPressSkipsIt()
	{
		Engine_FrontEndTitleFlow flow = ReadyTitle();
		flow.TakeLevers();
		flow.Tick(29.0);
		AssertThat(flow.TakeLevers()).IsEmpty();
		flow.Tick(1.5);
		AssertThat(flow.TakeLevers()).ContainsExactly(new List<string> { "TitleAttract" });
		flow.Tick(60.0);
		AssertThat(flow.TakeLevers()).IsEmpty();
		flow.AttractStated(playing: true);
		AssertThat(flow.Current).IsEqual(Mode.Attract);
		flow.Press(0, 7);
		AssertThat(flow.TakeLevers()).ContainsExactly(new List<string> { "TitleAttractSkip" });
		flow.AttractStated(playing: false);
		AssertThat(flow.Current).IsEqual(Mode.Idle);
		AssertThat(flow.Ready).IsTrue();
	}

	[TestCase]
	public void APressRestartsTheIdleClock()
	{
		Engine_FrontEndTitleFlow flow = ReadyTitle();
		flow.TakeLevers();
		flow.Tick(25.0);
		flow.Press(0, 38);
		flow.Tick(25.0);
		AssertThat(flow.TakeLevers()).IsEmpty();
	}

	[TestCase]
	public void AWarningInTheLegalSequenceEndsIt()
	{
		var flow = new Engine_FrontEndTitleFlow();
		flow.Activated();
		flow.WarningRaised();
		AssertThat(flow.Current).IsEqual(Mode.Idle);
		AssertThat(flow.TakeSlide()).IsEqual(Engine_FrontEndTitleFlow.IdleSlide);
		AssertThat(flow.TakeLevers()).ContainsExactly(new List<string> { "TitleReady" });
	}

	[TestCase]
	public void AWarningDuringTheAttractSkipsItAndWaits()
	{
		Engine_FrontEndTitleFlow flow = ReadyTitle();
		flow.TakeLevers();
		flow.AttractStated(playing: true);
		flow.WarningRaised();
		AssertThat(flow.HoldsWarnings).IsTrue();
		AssertThat(flow.TakeLevers()).ContainsExactly(new List<string> { "TitleAttractSkip" });
		flow.AttractStated(playing: false);
		AssertThat(flow.HoldsWarnings).IsFalse();
	}

	[TestCase]
	public void AWarningTakesTheTitlesAAndXAndHoldsTheIdleClock()
	{
		Engine_FrontEndTitleFlow flow = ReadyTitle();
		flow.TakeLevers();
		flow.WarningUp = true;
		flow.Press(1, 36);
		AssertThat(flow.TakeLevers()).IsEmpty();
		AssertThat(flow.TakeWarningPress()).IsEqual(36);
		flow.Press(1, 38);
		AssertThat(flow.TakeWarningPress()).IsEqual(38);
		AssertThat(flow.TakeWarningPress()).IsEqual(0);
		flow.Tick(100.0);
		AssertThat(flow.TakeLevers()).IsEmpty();
	}
}
