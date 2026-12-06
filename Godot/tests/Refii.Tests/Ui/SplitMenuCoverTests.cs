namespace Refii.Tests.Ui;

using GdUnit4;
using Refii.Ui;
using static GdUnit4.Assertions;

/// <summary>
/// A MENU OR BOX ON SPLIT SCREEN: one player's page or box fills the window over both halves and covers them
/// behind it; a box seated in one player's half covers nothing; solo nothing is added. The seat rule it reads
/// (<see cref="Engine_UiSeats.For"/>) answers as it always has. Pure logic: no view, no node.
/// </summary>
[TestSuite]
public class SplitMenuCoverTests
{
	[TestCase]
	public void WholeWindowCoversBothHalvesOnlyWhileSplit()
	{
		AssertThat(Engine_UiSeats.CoversBothHalves(Engine_UiSeats.Seat.Whole, true)).IsTrue();
		AssertThat(Engine_UiSeats.CoversBothHalves(Engine_UiSeats.Seat.Whole, false)).IsFalse();
	}

	[TestCase]
	public void SeatedHalfCoversNothing()
	{
		foreach (bool split in new[] { true, false })
		{
			AssertThat(Engine_UiSeats.CoversBothHalves(Engine_UiSeats.Seat.PlayerOne, split)).IsFalse();
			AssertThat(Engine_UiSeats.CoversBothHalves(Engine_UiSeats.Seat.PlayerTwo, split)).IsFalse();
		}
	}

	[TestCase]
	public void PlayersSeatUnchanged()
	{
		AssertThat(Engine_UiSeats.For(1, false)).IsEqual(Engine_UiSeats.Seat.Whole);
		AssertThat(Engine_UiSeats.For(2, false)).IsEqual(Engine_UiSeats.Seat.Whole);
		AssertThat(Engine_UiSeats.For(0, false)).IsEqual(Engine_UiSeats.Seat.Whole);
		AssertThat(Engine_UiSeats.For(1, true)).IsEqual(Engine_UiSeats.Seat.PlayerOne);
		AssertThat(Engine_UiSeats.For(2, true)).IsEqual(Engine_UiSeats.Seat.PlayerTwo);
		AssertThat(Engine_UiSeats.For(0, true)).IsEqual(Engine_UiSeats.Seat.PlayerOne);
	}

	[TestCase]
	public void BoxOfOnePlayerInTheirHalfCoversNothingWholeWindowBoxCovers()
	{
		// Fable3Boxes.SeatOf: an owned box (1 or 2) takes For(owner, split); an unowned one (0) the whole window.
		AssertThat(Engine_UiSeats.CoversBothHalves(Engine_UiSeats.For(2, true), true)).IsFalse();
		AssertThat(Engine_UiSeats.CoversBothHalves(Engine_UiSeats.For(1, true), true)).IsFalse();
		AssertThat(Engine_UiSeats.CoversBothHalves(Engine_UiSeats.Seat.Whole, true)).IsTrue();
	}
}
