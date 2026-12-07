namespace Refii.Tests.Titles;

using GdUnit4;
using Godot;
using static GdUnit4.Assertions;
using Refii.Titles.Fable3;
using Refii.Ui;

/// <summary>
/// Whose half and whose glyphs a couch player's own Fable 3 surface takes: the interaction mode in its
/// owner's half (Fable3InteractionOwner), a host surface player two's pad alone drives in player two's
/// glyphs, and a box's owner as `@Box.Queued` states it (Fable3ActingPlayer).
/// </summary>
[TestSuite]
public class Fable3CouchOwnerTests
{
	[TestCase]
	public void TheInteractionModeStandsInItsOwnersHalfWhileSplit()
	{
		AssertThat(Fable3InteractionOwner.SeatOf(2, split: true)).IsEqual(Engine_UiSeats.Seat.PlayerTwo);
		AssertThat(Fable3InteractionOwner.SeatOf(1, split: true)).IsEqual(Engine_UiSeats.Seat.PlayerOne);
		// A hero that is no player's, or nothing stated yet: the whole screen's.
		AssertThat(Fable3InteractionOwner.SeatOf(0, split: true)).IsEqual(Engine_UiSeats.Seat.Whole);
		// One screen: the whole window whoever owns it.
		AssertThat(Fable3InteractionOwner.SeatOf(2, split: false)).IsEqual(Engine_UiSeats.Seat.Whole);
		AssertThat(Fable3InteractionOwner.SeatOf(1, split: false)).IsEqual(Engine_UiSeats.Seat.Whole);
	}

	[TestCase]
	public void TheInteractionListIsItsModesOwnersOrTheSanctuarysPlayers()
	{
		AssertThat(Fable3InteractionList.OwnerOf(sanctuaryList: false, sanctuaryPlayer: 1, modeOwner: 2)).IsEqual(2);
		AssertThat(Fable3InteractionList.OwnerOf(sanctuaryList: true, sanctuaryPlayer: 2, modeOwner: 1)).IsEqual(2);
		AssertThat(Fable3InteractionList.OwnerOf(sanctuaryList: true, sanctuaryPlayer: 1, modeOwner: 2)).IsEqual(1);
	}

	[TestCase]
	public void ASeatedListKeepsItsSixteenByNineDistanceFromTheLeftEdge()
	{
		// The 360 arrangement stands its tab 189 units from the left edge of a 1280-wide (16:9) canvas.
		float fromLeft = Fable3InteractionList.TabX + (Engine_HudLayout.DesignWidth * 0.5f);
		foreach (Vector2 half in new[] { new Vector2(1280f, 1440f), new Vector2(2560f, 720f), new Vector2(960f, 1080f) })
		{
			Vector2 extent = Engine_HudLayout.CanvasExtent(half);
			float seated = Fable3InteractionList.TabX + Fable3InteractionList.SeatShift(extent.X);
			AssertThat(Mathf.Abs(seated + (extent.X * 0.5f) - fromLeft)).IsLess(0.001f);
		}

		// A 16:9 seat is the arrangement as authored.
		AssertThat(Mathf.Abs(Fable3InteractionList.SeatShift(Engine_HudLayout.DesignWidth))).IsLess(0.001f);
	}

	[TestCase]
	public void ASurfacePlayerTwosPadAloneDrivesTakesPlayerTwosGlyphs()
	{
		AssertThat(Fable3ActingPlayer.GlyphsOfPads(new[] { Fable3ActingPlayer.PadOfTwo })).IsEqual(2);
		AssertThat(Fable3ActingPlayer.GlyphsOfPads(new[] { 0 })).IsEqual(1);
		// Either pad (a card either local player answers): the shared set.
		AssertThat(Fable3ActingPlayer.GlyphsOfPads(new[] { 0, Fable3ActingPlayer.PadOfTwo })).IsEqual(1);
		AssertThat(Fable3ActingPlayer.GlyphsOfPads(System.Array.Empty<int>())).IsEqual(1);
		// A pad no local player holds is no player two.
		AssertThat(Fable3ActingPlayer.GlyphsOfPads(new[] { 3 })).IsEqual(1);
	}

	[TestCase]
	public void AnOwnedScreenTakesItsOwnersGlyphs()
	{
		var stats = new Fable3ScreenState { Owner = 2 };
		AssertThat(Fable3ActingPlayer.OnlyTaker(p => Fable3BoxAnswers.TakesPlayer(Fable3ScreenModel.Stats, stats, p))).IsEqual(2);
		var mine = new Fable3ScreenState { Owner = 1 };
		AssertThat(Fable3ActingPlayer.OnlyTaker(p => Fable3BoxAnswers.TakesPlayer(Fable3ScreenModel.Quests, mine, p))).IsEqual(1);
		// Before the owner is stated: player one's.
		AssertThat(Fable3ActingPlayer.OnlyTaker(p => Fable3BoxAnswers.TakesPlayer(Fable3ScreenModel.Stats, new Fable3ScreenState(), p))).IsEqual(1);
		// Hero status takes either player's press: the shared set.
		AssertThat(Fable3ActingPlayer.OnlyTaker(p => Fable3BoxAnswers.TakesPlayer(Fable3ScreenModel.HeroStatus, stats, p))).IsEqual(1);
	}

	[TestCase]
	public void ABoxsOwnerIsWhereItsPushStatesIt()
	{
		// message: queue, box, kind, name, text, download, actionTag, owner.
		AssertThat(Fable3ActingPlayer.BoxOwnerArgument("message")).IsEqual(7);
		// adjuster: queue, box, kind, name, text, min, max, increment, value, owner.
		AssertThat(Fable3ActingPlayer.BoxOwnerArgument("adjuster")).IsEqual(9);
		AssertThat(Fable3ActingPlayer.BoxOwnerArgument("question")).IsEqual(-1);
		AssertThat(Fable3ActingPlayer.BoxOwnerArgument("card")).IsEqual(-1);
	}

	[TestCase]
	public void AnyPlayersBoxIsNoOnesAndAPlayersIsTheirs()
	{
		AssertThat(Fable3ActingPlayer.OfBoxOwner(-1)).IsEqual(0);
		AssertThat(Fable3ActingPlayer.OfBoxOwner(0)).IsEqual(0);
		AssertThat(Fable3ActingPlayer.OfBoxOwner(1)).IsEqual(1);
		AssertThat(Fable3ActingPlayer.OfBoxOwner(2)).IsEqual(2);
		AssertThat(Fable3ActingPlayer.OfBoxOwner(3)).IsEqual(0);
	}
}
