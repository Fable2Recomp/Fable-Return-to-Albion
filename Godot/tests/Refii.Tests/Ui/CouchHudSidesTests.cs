namespace Refii.Tests.Ui;

using GdUnit4;
using Godot;
using Refii.Titles.Fable2;
using Refii.Titles.Fable3;
using Refii.Ui;
using static GdUnit4.Assertions;

/// <summary>
/// The couch split looks like the shared screen cut down the middle (Engine_HudLayout): player two's half of a
/// SIDE-BY-SIDE split mirrors player one's, a stacked split and every whole window do not; the one top-centre
/// notification is drawn once for the window unless a notice is addressed to one player. Pure.
/// </summary>
[TestSuite]
public class CouchHudSidesTests
{
	private static Engine_HudLayout.Piece Piece(string id, float anchorX = 0f) =>
		new(id, id, new Engine_HudLayout.Anchor(anchorX, 0f), Vector2.Zero);

	[TestCase]
	public void OnlyPlayerTwosSideBySideHalfMirrors()
	{
		AssertThat(Engine_HudLayout.MirrorsSeat(Engine_UiSeats.Seat.PlayerTwo, false, true)).IsTrue();
		AssertThat(Engine_HudLayout.MirrorsSeat(Engine_UiSeats.Seat.PlayerTwo, true, true)).IsFalse();
		AssertThat(Engine_HudLayout.MirrorsSeat(Engine_UiSeats.Seat.PlayerOne, false, true)).IsFalse();
		AssertThat(Engine_HudLayout.MirrorsSeat(Engine_UiSeats.Seat.Whole, false, true)).IsFalse();
		AssertThat(Engine_HudLayout.MirrorsSeat(Engine_UiSeats.Seat.PlayerTwo, false, false)).IsFalse();
	}

	[TestCase]
	public void AReflectedSpanEndsAsFarFromTheRightEdgeAsItStartedFromTheLeft()
	{
		// A half 950 wide, centre-origin: a readout 198 wide starting 27 in from the left edge.
		float left = -475f + 27f;
		float mirrored = Engine_HudLayout.Reflect(left, 198f);
		AssertThat(475f - (mirrored + 198f)).IsEqualApprox(27f, 0.001f);
		AssertThat(Engine_HudLayout.Reflect(Engine_HudLayout.Reflect(left, 198f), 198f)).IsEqualApprox(left, 0.001f);
	}

	[TestCase]
	public void OnlySideAnchoredPiecesMove()
	{
		AssertThat(Engine_HudLayout.SideAnchored(Piece("group.PlayerHealth.PlayerHealth", 0f))).IsTrue();
		AssertThat(Engine_HudLayout.SideAnchored(Piece("group.SpellCharging2.SpellCharging2", 1f))).IsTrue();
		AssertThat(Engine_HudLayout.SideAnchored(Piece("group.QuestBox.TopBox", 0.5f))).IsFalse();
	}

	[TestCase]
	public void FableTwoMirrorsAndKeepsTheDpadsOrder()
	{
		AssertThat(Fable2HudLayout.Instance.MirrorsSideBySide).IsTrue();
		AssertThat(Fable2HudLayout.Instance.KeepsReadingOrder(Piece("slidetoggle.DPadLeft.left"))).IsTrue();
		AssertThat(Fable2HudLayout.Instance.KeepsReadingOrder(Piece("group.PlayerHealth.PlayerHealth"))).IsFalse();
		AssertThat(Fable2HudLayout.Instance.OnceForTheWindow(Piece("group.QuestBox.TopBox", 0.5f))).IsTrue();
		AssertThat(Fable2HudLayout.Instance.OnceForTheWindow(Piece("text.Subtitles.Text", 0.5f))).IsFalse();
	}

	[TestCase]
	public void FableThreeMirrorsMovesEveryWidgetWholeAndDrawsItsMessageOnce()
	{
		AssertThat(Fable3HudLayout.Instance.MirrorsSideBySide).IsTrue();
		AssertThat(Fable3HudLayout.Instance.KeepsReadingOrder(Piece("group.Dpad.dpad"))).IsTrue();
		AssertThat(Fable3HudLayout.Instance.KeepsReadingOrder(Piece(Fable3HudLayout.SealsOne))).IsTrue();
		AssertThat(Engine_HudLayout.Turns("group.Dpad.dpad", Fable3HudLayout.Instance.KeepsReadingOrder(Piece("group.Dpad.dpad")), false)).IsFalse();
		AssertThat(Fable3HudLayout.Instance.OnceForTheWindow(Piece(Fable3HudLayout.TopBox, 0.5f))).IsTrue();
		AssertThat(Fable3HudLayout.Instance.OnceForTheWindow(Piece(Fable3HudLayout.Subtitles, 0.5f))).IsTrue();
		AssertThat(Fable3HudLayout.Instance.OnceForTheWindow(Piece(Fable3HudLayout.Counters, 0.5f))).IsFalse();
	}

	[TestCase]
	public void TheNotificationIsTheWindowsUnlessARefiiNoticeIsAddressed()
	{
		AssertThat(Engine_HudLayout.NoticeSeat(true, true, 2)).IsEqual(0);   // the guest's box stands
		AssertThat(Engine_HudLayout.NoticeSeat(false, true, 0)).IsEqual(0);  // a co-op notice for everyone
		AssertThat(Engine_HudLayout.NoticeSeat(false, true, 2)).IsEqual(2);  // "You cannot go to your partner"
		AssertThat(Engine_HudLayout.NoticeSeat(false, false, 1)).IsEqual(0);
	}

	[TestCase]
	public void AnAddressedNoticeStandsOverABoxThatAsksNothing()
	{
		AssertThat(Engine_HudLayout.NoticeOverBox(true, 1, false, false)).IsTrue();   // a job's instructions
		AssertThat(Engine_HudLayout.NoticeOverBox(true, 2, false, false)).IsTrue();
		AssertThat(Engine_HudLayout.NoticeOverBox(true, 2, true, false)).IsFalse();   // "Take job": it must be answered
		AssertThat(Engine_HudLayout.NoticeOverBox(true, 1, false, true)).IsFalse();
		AssertThat(Engine_HudLayout.NoticeOverBox(true, 0, false, false)).IsFalse();  // a notice for everyone waits
		AssertThat(Engine_HudLayout.NoticeOverBox(false, 2, false, false)).IsFalse();
	}

	[TestCase]
	public void TheWindowsNotificationIsDrawnOnceAndAnAddressedOneInItsHalf()
	{
		AssertThat(Engine_HudLayout.AdmitsOnce(Engine_UiSeats.Seat.PlayerOne, 0)).IsTrue();
		AssertThat(Engine_HudLayout.AdmitsOnce(Engine_UiSeats.Seat.PlayerTwo, 0)).IsFalse();
		AssertThat(Engine_HudLayout.AdmitsOnce(Engine_UiSeats.Seat.PlayerTwo, 2)).IsTrue();
		AssertThat(Engine_HudLayout.AdmitsOnce(Engine_UiSeats.Seat.PlayerOne, 2)).IsFalse();
		AssertThat(Engine_HudLayout.AdmitsOnce(Engine_UiSeats.Seat.PlayerOne, 1)).IsTrue();
		AssertThat(Engine_HudLayout.AdmitsOnce(Engine_UiSeats.Seat.PlayerTwo, 1)).IsFalse();
		AssertThat(Engine_HudLayout.AdmitsOnce(Engine_UiSeats.Seat.Whole, 2)).IsTrue();
	}
}
