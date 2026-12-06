namespace Refii.Tests.Ui;

using System;
using System.IO;
using GdUnit4;
using Godot;
using Refii.Titles.Fable2;
using Refii.Titles.Fable3;
using Refii.Ui;
using static GdUnit4.Assertions;

/// <summary>
/// THE SHARED COUCH SCREEN IS NOT TOUCHED BY THE SPLIT RULES, for both titles. On the whole window (solo, the shared
/// couch screen, hybrid while together) nothing is mirrored, no seated element is hidden or moved, and the view admits
/// and places every piece as cut — so player two's widgets (Fable 3's `dpad2`, its `CouchBox2` name) stand where the
/// file authors them, at the right, and Fable 2's whole-window HUD is as it was. Pure, plus the view's source lines
/// that make the whole window its own branch.
/// </summary>
[TestSuite]
public class SharedScreenSeatTests
{
	private static readonly Engine_HudTitleLayout[] Titles = { Fable2HudLayout.Instance, Fable3HudLayout.Instance };

	private static readonly Engine_UiSeats.Seat[] Owners =
		{ Engine_UiSeats.Seat.Whole, Engine_UiSeats.Seat.PlayerOne, Engine_UiSeats.Seat.PlayerTwo };

	[TestCase]
	public void TheWholeWindowIsNeverMirroredAndHidesNoElement()
	{
		foreach (Engine_HudTitleLayout title in Titles)
		{
			foreach (bool stacked in new[] { false, true })
			{
				AssertThat(Engine_HudLayout.MirrorsSeat(Engine_UiSeats.Seat.Whole, stacked, title.MirrorsSideBySide))
					.OverrideFailureMessage(title.GetType().Name).IsFalse();
			}

			AssertThat(title.MirrorsSideBySide).OverrideFailureMessage(title.GetType().Name).IsTrue();
		}

		foreach (Engine_UiSeats.Seat owner in Owners)
		{
			AssertThat(Engine_HudLayout.HidesInSeat(Engine_UiSeats.Seat.Whole, owner)).IsFalse();
		}

		foreach (float cut in new[] { -143f, 0f, 184f })
		{
			AssertThat(Engine_HudLayout.SeatedElementX(cut, -203f, false)).IsEqual(cut);
			AssertThat(Engine_HudLayout.SeatedElementX(cut, 204f, false)).IsEqual(cut);
		}
	}

	[TestCase]
	public void FableThreesPlayerTwoWidgetsStandAtTheRightAsAuthored()
	{
		Fable3HudLayout rules = Fable3HudLayout.Instance;
		var dpad = new Engine_HudLayout.Piece("group.Dpad.dpad", "dpad", new Engine_HudLayout.Anchor(0f, 1f), new Vector2(505f, -386f));
		var dpad2 = new Engine_HudLayout.Piece("group.Dpad2.dpad2", "dpad2", new Engine_HudLayout.Anchor(1f, 1f), new Vector2(205f, -375f));
		AssertThat(rules.OwnerOf(dpad)).IsEqual(Engine_UiSeats.Seat.PlayerOne);
		AssertThat(rules.OwnerOf(dpad2)).IsEqual(Engine_UiSeats.Seat.PlayerTwo);
		AssertThat(rules.StandsAsAuthored(dpad2)).IsFalse();
		AssertThat(rules.OnceForTheWindow(dpad2)).IsFalse();

		// The whole window places the cut piece (run2 log: `group.Dpad2.dpad2 @(205,-375) anchor(1.0,1.0) rect 355,-356`):
		// right of the centre, player one's left of it.
		Vector2 window = Engine_HudLayout.CanvasExtent(new Vector2(16f, 9f));
		AssertThat(Engine_HudLayout.Place(dpad2, window).X > 0f).IsTrue();
		AssertThat(Engine_HudLayout.Place(dpad, window).X < 0f).IsTrue();
	}

	[TestCase]
	public void TheViewPlacesAndAdmitsTheWholeWindowAsCut()
	{
		if (Refii.Tests.Modding.GodotModScripts.RepoRoot() is not { } root)
		{
			return;
		}

		string view = File.ReadAllText(Path.Combine(root, "Godot", "src", "Engine", "ui", "Engine_HudView.cs"));
		int admits = view.IndexOf("private bool Admits(Engine_HudLayout.Piece piece)", StringComparison.Ordinal);
		int whole = view.IndexOf("if (Seat == Engine_UiSeats.Seat.Whole)", admits, StringComparison.Ordinal);
		int owned = view.IndexOf("if (SeatOwnsAll)", whole, StringComparison.Ordinal);
		AssertThat(admits > 0 && whole > admits && owned > whole).IsTrue();
		AssertThat(view[whole..owned]).Contains("return !HidesPartner || whose != Engine_UiSeats.Seat.PlayerTwo;");
		AssertThat(view).Contains("Seat == Engine_UiSeats.Seat.Whole ? built.Piece : Engine_HudLayout.SeatedPiece(built.Piece), extent);");
		AssertThat(view).Contains("bool mirrored = Engine_HudLayout.MirrorsSeat(Seat) && !frame.IsWhole;");
	}
}
