namespace Refii.Tests.Ui;

using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Titles.Fable2;
using Press = Refii.Titles.Fable2.Engine_CoopSavePicker.Press;

/// <summary>
/// Player two's co-op save picker (<see cref="Engine_CoopSavePicker"/>): the guest's cursor takes every listed
/// save (gui_screen_stub_coop.cpp), so Godot adds only the fan's page turns, which land on a page's first or
/// last save and step over the save player one plays, as the guest's own left / right do.
/// </summary>
[TestSuite]
public class CoopSavePickerTests
{
	[TestCase]
	public void PageTurnsLandOnThePagesFirstOrLastSave()
	{
		// Five to a page: from save 2, next lands on save 5; back from save 7 on save 4; none past the last.
		AssertThat(Engine_CoopSavePicker.Turn(2, 1, 8, -1)).IsEqual(5);
		AssertThat(Engine_CoopSavePicker.Turn(7, -1, 8, -1)).IsEqual(4);
		AssertThat(Engine_CoopSavePicker.Turn(7, 1, 8, -1)).IsEqual(-1);

		// A turn landing on player one's save moves on past it.
		AssertThat(Engine_CoopSavePicker.Turn(1, 1, 10, 5)).IsEqual(6);
	}

	[TestCase]
	public void StepsLoopPastPlayerOnesSave()
	{
		AssertThat(Engine_CoopSavePicker.Step(6, 1, 9, 7)).IsEqual(8);
		AssertThat(Engine_CoopSavePicker.Step(8, -1, 9, 7)).IsEqual(6);
		AssertThat(Engine_CoopSavePicker.Step(8, 1, 9, -1)).IsEqual(-1);
		AssertThat(Engine_CoopSavePicker.Step(0, -1, 9, -1)).IsEqual(-1);
	}

	[TestCase]
	public void PageButtonsFireOncePerPress()
	{
		var edges = new Engine_CoopSavePicker.PadEdges();
		AssertThat(edges.Feed(false, true, 0, 0)).IsEqual(Press.PageNext);
		AssertThat(edges.Feed(false, true, 0, 0)).IsEqual(Press.None);

		// RB and RT are one page button: RT while RB is held is no new press.
		AssertThat(edges.Feed(false, true, 0, 200)).IsEqual(Press.None);
		AssertThat(edges.Feed(false, false, 0, 0)).IsEqual(Press.None);
		AssertThat(edges.Feed(false, false, 0, 200)).IsEqual(Press.PageNext);
		AssertThat(edges.Feed(false, false, 0, 0)).IsEqual(Press.None);
		AssertThat(edges.Feed(true, false, 0, 0)).IsEqual(Press.PagePrevious);
	}
}
