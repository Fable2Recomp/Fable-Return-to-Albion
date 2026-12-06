namespace Refii.Tests.Ui;

using System;
using System.Collections.Generic;
using GdUnit4;
using Godot;
using Refii.Titles.Fable2;
using Refii.Titles.Fable3;
using Refii.Ui;
using static GdUnit4.Assertions;

/// <summary>
/// THE SPLIT HUD'S SEAT RULE, for both titles, both split modes, 16:9 and ultrawide. Fable 3: every widget is the
/// window's (drawn once), each player's (in its owner's half, by the outer edge side by side and the left stacked),
/// both halves', or player one's half's; each seated widget stands inside its half and clear of the others.
/// Fable 2: the shared rules answer exactly as they did before Fable 3 took them (pinned places and truth tables).
/// Pure layout arithmetic: no view, no node.
/// </summary>
[TestSuite]
public class SplitHudSeatRuleTests
{
	private static readonly Vector2[] Windows = { new(1920f, 1080f), new(2560f, 1440f), new(3440f, 1440f) };

	/// <summary>A half's size in window pixels: side by side half the width, stacked half the height (Engine_UiSeats.Of).</summary>
	private static Vector2 Half(Vector2 window, bool stacked) =>
		stacked ? new Vector2(window.X, window.Y * 0.5f) : new Vector2(window.X * 0.5f, window.Y);

	private static readonly Vector2 Wide = Engine_HudLayout.CanvasExtent(new Vector2(16f, 9f));

	/// <summary>
	/// Fable 3's seated widgets as the cut places them (run1 `[hud-view] groups:` anchors and offsets, 2026-12-06) with
	/// the art each draws around its origin, in canvas units (+X right, +Y up), measured from the same run's rects and
	/// shots: the d-pad 9..265 in from the left edge and 1..257 above the bottom one; the seal counter 67..147 from
	/// the left and 117..209 below the top; the counters' line 151..283 right of the centre of a 16:9 screen and
	/// 114..134 above the bottom.
	/// </summary>
	private static readonly (Engine_HudLayout.Piece Piece, Rect2 Art)[] Seated =
	{
		(new("group.Dpad.dpad", "dpad", new Engine_HudLayout.Anchor(0f, 1f), new Vector2(505f, -386f)), new Rect2(-496f, -385f, 256f, 256f)),
		(new(Fable3HudLayout.SealsOne, "FollowerCollection", new Engine_HudLayout.Anchor(0f, 0.5f), new Vector2(105f, -208f)), new Rect2(-38f, -60f, 80f, 92f)),
		(new(Fable3HudLayout.Counters, "CornerBox", new Engine_HudLayout.Anchor(0.5f, 0.5f), new Vector2(17f, 0f)), new Rect2(134f, -243f, 132f, 20f)),
	};

	/// <summary>Where a seated widget's art stands on its half's canvas (centre origin, +Y up); mirrored as the view mirrors.</summary>
	private static Rect2 ArtIn(Engine_HudLayout.Piece piece, Rect2 art, Vector2 extent, bool mirrored)
	{
		Fable3HudLayout rules = Fable3HudLayout.Instance;
		Vector2 at = Engine_HudLayout.Place(rules.SeatedPiece(piece), extent);
		float left = at.X + art.Position.X;
		if (Engine_HudLayout.MirrorsPiece(mirrored, piece, rules.StandsAsAuthored(piece)))
		{
			// Never turned over (KeepsReadingOrder): moved as a block, its span reflected across the half's centre.
			AssertThat(Engine_HudLayout.Turns(piece.Id, rules.KeepsReadingOrder(piece), false)).IsFalse();
			left = Engine_HudLayout.Reflect(left, art.Size.X);
		}

		return new Rect2(left, at.Y + art.Position.Y, art.Size);
	}

	[TestCase]
	public void EveryFableThreeWidgetHasOneSeat()
	{
		Fable3HudLayout rules = Fable3HudLayout.Instance;
		var expected = new Dictionary<string, string>(StringComparer.Ordinal)
		{
			["group.QuestBox.TopBox"] = "window",
			["group.Subtitles.Subtitles"] = "window",
			["group.Counters.CornerBox"] = "both",
			["group.ObjectiveList.ObjectiveList"] = "both",
			["group.TargetNames.TargetNames"] = "both",
			["group.Dpad.dpad"] = "one",
			["group.Dpad2.dpad2"] = "two",
			["group.MoneyAlert.MoneyAlert"] = "one",
			["group.MoneyAlertSecondPlayer.MoneyAlertSecondPlayer"] = "two",
			["group.FollowerCollection.FollowerCollection"] = "one",
			["group.FollowerCollection2.FollowerCollection2"] = "two",
			["group.ReceivedItems.ReceivedItems"] = "first",
			["group.RelationshipBar.RelationshipBar"] = "first",
			["group.JudgementConsequences.JudgementConsequences"] = "first",
			["group.CrimeTimer.CrimeTimer"] = "first",
			["group.JobMultiplier.JobMultiplier"] = "first",
			["group.CrucibleMeter.CrucibleMeter"] = "first",
			["group.ShardHealth.ShardHealth"] = "first",
			["group.LookAt.LookAt"] = "first",
			["group.DamageTaken.DamageTaken"] = "first",
			["group.AbilitiesBox.AbilitiesBox"] = "first",
		};

		int cut = 0;
		foreach (Engine_HudLayout.GroupSubtree group in Fable3Hud.Groups)
		{
			string id = "group." + group.Label + "." + group.Name;
			var piece = new Engine_HudLayout.Piece(id, group.Name, new Engine_HudLayout.Anchor(0.5f, 0.5f), Vector2.Zero);
			Engine_UiSeats.Seat owner = rules.OwnerOf(piece);
			string seat = rules.OnceForTheWindow(piece) ? "window"
				: owner == Engine_UiSeats.Seat.PlayerOne ? "one"
				: owner == Engine_UiSeats.Seat.PlayerTwo ? "two"
				: rules.SharedOnSplit(piece) ? "both"
				: "first";
			AssertThat(expected.TryGetValue(id, out string? want)).OverrideFailureMessage(id + " is not classified").IsTrue();
			AssertThat(seat).OverrideFailureMessage(id).IsEqual(want ?? string.Empty);
			++cut;

			// What each view then draws: the window's once, by player one's view; a player's in their own half only.
			bool one = seat == "window" ? Engine_HudLayout.AdmitsOnce(Engine_UiSeats.Seat.PlayerOne, 0)
				: seat == "both" || Engine_HudLayout.AdmitsOwned(Engine_UiSeats.Seat.PlayerOne, owner, rules.StandsAsAuthored(piece));
			bool two = seat == "window" ? Engine_HudLayout.AdmitsOnce(Engine_UiSeats.Seat.PlayerTwo, 0)
				: seat == "both" ||
				  (Engine_HudLayout.AdmitsOwned(Engine_UiSeats.Seat.PlayerTwo, owner, rules.StandsAsAuthored(piece)) &&
				   Engine_HudLayout.BuildsOwned(owner, rules.PlayerTwoSourceId(id) is not null, rules.StandsAsAuthored(piece)));
			AssertThat(one).OverrideFailureMessage(id + " in player one's half").IsEqual(seat is "window" or "both" or "one" or "first");
			AssertThat(two).OverrideFailureMessage(id + " in player two's half").IsEqual(
				seat == "both" || id is "group.Dpad.dpad" or Fable3HudLayout.SealsOne or Fable3HudLayout.MoneyTwo);
		}

		AssertThat(cut).IsEqual(expected.Count);
	}

	[TestCase]
	public void TheWindowsPiecesArePlacedOnTheWindowAndLeftOutOfTheSeatClip()
	{
		AssertThat(Engine_HudLayout.PlacedOnWindow(wholeWindow: false, onceForTheWindow: true, onceSeat: 0)).IsTrue();
		AssertThat(Engine_HudLayout.PlacedOnWindow(wholeWindow: true, onceForTheWindow: true, onceSeat: 0)).IsFalse();
		AssertThat(Engine_HudLayout.PlacedOnWindow(wholeWindow: false, onceForTheWindow: false, onceSeat: 0)).IsFalse();
		AssertThat(Engine_HudLayout.PlacedOnWindow(wholeWindow: false, onceForTheWindow: true, onceSeat: 2)).IsFalse();

		// A whole window draws them where it always has: the seated place is asked of a half only, and is the cut's.
		foreach (string id in new[] { Fable3HudLayout.TopBox, Fable3HudLayout.Subtitles })
		{
			var piece = new Engine_HudLayout.Piece(id, id, new Engine_HudLayout.Anchor(0.5f, 0.5f), new Vector2(0f, -10f));
			AssertThat(Fable3HudLayout.Instance.SeatedPiece(piece)).IsEqual(piece);
		}

		string? at = AppContext.BaseDirectory;
		for (int i = 0; i < 12 && at != null && !System.IO.File.Exists(System.IO.Path.Combine(at, "Godot", "src", "Engine", "ui", "Engine_HudView.cs")); i++)
		{
			at = System.IO.Path.GetDirectoryName(at);
		}

		if (at is null)
		{
			return;
		}

		string view = System.IO.File.ReadAllText(System.IO.Path.Combine(at, "Godot", "src", "Engine", "ui", "Engine_HudView.cs"));
		AssertThat(view.Contains("Vector4 wantOnceRect = onWindow ? Unbounded : seatRect;", StringComparison.Ordinal)).IsTrue();
		AssertThat(view.Contains("PaintSeatRect(built.Node, wantOnceRect);", StringComparison.Ordinal)).IsTrue();
		AssertThat(view.Contains("if (once && _seatRect is { } seatRect)", StringComparison.Ordinal)).IsTrue();
	}

	[TestCase]
	public void EverySeatedWidgetStandsInsideItsHalfClearOfTheOthersOnItsOwnSide()
	{
		foreach (Vector2 window in Windows)
		{
			foreach (bool stacked in new[] { false, true })
			{
				Vector2 extent = Engine_HudLayout.CanvasExtent(Half(window, stacked));
				var bounds = new Rect2(-extent * 0.5f, extent);
				foreach (int player in new[] { 1, 2 })
				{
					Engine_UiSeats.Seat seat = player == 2 ? Engine_UiSeats.Seat.PlayerTwo : Engine_UiSeats.Seat.PlayerOne;
					bool mirrored = Engine_HudLayout.MirrorsSeat(seat, stacked, Fable3HudLayout.Instance.MirrorsSideBySide);
					AssertThat(mirrored).IsEqual(player == 2 && !stacked);
					string where = $"{window.X}x{window.Y} {(stacked ? "stacked" : "side by side")} player {player}";
					var placed = new List<(string Id, Rect2 Rect)>();
					foreach ((Engine_HudLayout.Piece piece, Rect2 art) in Seated)
					{
						Rect2 rect = ArtIn(piece, art, extent, mirrored);
						AssertThat(bounds.Encloses(rect)).OverrideFailureMessage($"{piece.Id} {rect} outside {bounds} ({where})").IsTrue();
						foreach ((string other, Rect2 taken) in placed)
						{
							AssertThat(rect.Intersects(taken)).OverrideFailureMessage($"{piece.Id} meets {other} ({where})").IsFalse();
						}

						placed.Add((piece.Id, rect));
					}

					// THE SIDES: a player's own widgets by the right edge only in player two's side-by-side half.
					foreach ((string id, Rect2 rect) in placed)
					{
						if (id == Fable3HudLayout.Counters)
						{
							continue;
						}

						AssertThat(rect.GetCenter().X > 0f).OverrideFailureMessage($"{id} ({where})").IsEqual(mirrored);
						float fromEdge = mirrored ? bounds.End.X - rect.End.X : rect.Position.X - bounds.Position.X;
						float onWide = Engine_HudLayout.Place(Seated[id == "group.Dpad.dpad" ? 0 : 1].Piece, Wide).X +
							Seated[id == "group.Dpad.dpad" ? 0 : 1].Art.Position.X + (Wide.X * 0.5f);
						AssertThat(Mathf.Abs(fromEdge - onWide) < 0.01f).OverrideFailureMessage($"{id} {fromEdge} from its edge, {onWide} on 16:9 ({where})").IsTrue();
					}
				}
			}
		}
	}

	[TestCase]
	public void AHalfKeepsEachWidgetByTheEdgeItStandsByOnASixteenByNineScreen()
	{
		Fable3HudLayout rules = Fable3HudLayout.Instance;
		foreach (Vector2 window in Windows)
		{
			foreach (bool stacked in new[] { false, true })
			{
				Vector2 extent = Engine_HudLayout.CanvasExtent(Half(window, stacked));

				// The seal counter: as far below the top edge as on a 16:9 window (centre-anchored it would hang lower in
				// a half that is taller).
				Engine_HudLayout.Piece seals = Seated[1].Piece;
				float top = (extent.Y * 0.5f) - Engine_HudLayout.Place(rules.SeatedPiece(seals), extent).Y;
				AssertThat(Mathf.Abs(top - ((Wide.Y * 0.5f) - Engine_HudLayout.Place(seals, Wide).Y)) < 0.01f).IsTrue();

				// The counters: as far above the bottom edge and in from the right one; never mirrored (cut on the centre).
				Engine_HudLayout.Piece counters = Seated[2].Piece;
				Vector2 seated = Engine_HudLayout.Place(rules.SeatedPiece(counters), extent);
				AssertThat(Mathf.Abs((seated.Y + (extent.Y * 0.5f)) - (Engine_HudLayout.Place(counters, Wide).Y + (Wide.Y * 0.5f))) < 0.01f).IsTrue();
				AssertThat(Mathf.Abs(((extent.X * 0.5f) - seated.X) - ((Wide.X * 0.5f) - Engine_HudLayout.Place(counters, Wide).X)) < 0.01f).IsTrue();
				AssertThat(Engine_HudLayout.MirrorsPiece(true, counters, rules.StandsAsAuthored(counters))).IsFalse();

				// The money alerts: player one's off the left edge, player two's off the right, each as on 16:9.
				var one = new Engine_HudLayout.Piece(Fable3HudLayout.MoneyOne, "MoneyAlert", new Engine_HudLayout.Anchor(0.5f, 0.5f), new Vector2(125f, 1f));
				var two = new Engine_HudLayout.Piece(Fable3HudLayout.MoneyTwo, "MoneyAlertSecondPlayer", new Engine_HudLayout.Anchor(0.5f, 0.5f), new Vector2(-210f, 1f));
				float left = Engine_HudLayout.Place(rules.SeatedPiece(one), extent).X + (extent.X * 0.5f);
				float right = (extent.X * 0.5f) - Engine_HudLayout.Place(rules.SeatedPiece(two), extent).X;
				AssertThat(Mathf.Abs(left - (Engine_HudLayout.Place(one, Wide).X + (Wide.X * 0.5f))) < 0.01f).IsTrue();
				AssertThat(Mathf.Abs(right - ((Wide.X * 0.5f) - Engine_HudLayout.Place(two, Wide).X)) < 0.01f).IsTrue();

				// Player two's own alert is never mirrored, whatever its anchor.
				AssertThat(Engine_HudLayout.MirrorsPiece(true, rules.SeatedPiece(two), rules.StandsAsAuthored(two))).IsFalse();
			}
		}

		// On a 16:9 window the seated place IS the cut's: the rule moves nothing there.
		foreach ((Engine_HudLayout.Piece piece, Rect2 _) in Seated)
		{
			Vector2 cut = Engine_HudLayout.Place(piece, Wide);
			Vector2 hung = Engine_HudLayout.Place(rules.SeatedPiece(piece), Wide);
			AssertThat(cut.DistanceTo(hung) < 0.01f).OverrideFailureMessage(piece.Id).IsTrue();
		}
	}

	// ---- Fable 2: pinned. The shared rules answer as they did before this change. ----

	private static readonly string[] FableTwoIds =
	{
		"group.PlayerHealth.PlayerHealth", "group.CoopHealth.CoopHealth", "group.SpellCharging.SpellCharging",
		"group.SpellCharging2.SpellCharging2", "group.QuestBox.TopBox", "group.TargetedQuery.TargetedQuery",
		"group.ExpressionWheel.wheelmenu", "group.ExpressionMeter.ExpressionMeter", "group.JobMultiplier.JobMultiplier",
		"group.LookAt.LookAt", "slidetoggle.DPadLeft.left", "meter.SubtitlesY.dpad", "slidefader2.Subtitles.Subtitles",
		"text.Subtitles.Text", "text.Counter1.Text", "slidefader2.ExpAmounts.ExperienceAmounts",
	};

	[TestCase]
	public void FableTwoSeatsEveryPieceAsBefore()
	{
		Fable2HudLayout rules = Fable2HudLayout.Instance;
		foreach (string id in FableTwoIds)
		{
			foreach (Engine_HudLayout.Anchor anchor in new[] { Engine_HudLayout.Anchor.TopLeft, Engine_HudLayout.Anchor.Centre, Engine_HudLayout.Anchor.BottomRight })
			{
				var piece = new Engine_HudLayout.Piece(id, id, anchor, new Vector2(69f, 65f));

				// No Fable 2 piece is re-seated or drawn as authored: the two hooks Fable 3 answers are the base's.
				AssertThat(rules.SeatedPiece(piece)).OverrideFailureMessage(id).IsEqual(piece);
				AssertThat(rules.StandsAsAuthored(piece)).OverrideFailureMessage(id).IsFalse();
				Engine_UiSeats.Seat owner = rules.OwnerOf(piece);
				bool source = rules.PlayerTwoSourceId(id) is not null;

				// The view's three decisions, against the expressions they replaced.
				foreach (Engine_UiSeats.Seat seat in new[] { Engine_UiSeats.Seat.PlayerOne, Engine_UiSeats.Seat.PlayerTwo })
				{
					bool before = seat == Engine_UiSeats.Seat.PlayerTwo ? owner == Engine_UiSeats.Seat.PlayerOne : owner != Engine_UiSeats.Seat.PlayerTwo;
					AssertThat(Engine_HudLayout.AdmitsOwned(seat, owner, rules.StandsAsAuthored(piece))).OverrideFailureMessage(id).IsEqual(before);
				}

				if (owner != Engine_UiSeats.Seat.Whole)
				{
					AssertThat(Engine_HudLayout.BuildsOwned(owner, source, rules.StandsAsAuthored(piece)))
						.OverrideFailureMessage(id).IsEqual(owner == Engine_UiSeats.Seat.PlayerOne && source);
				}

				foreach (bool mirrored in new[] { false, true })
				{
					AssertThat(Engine_HudLayout.MirrorsPiece(mirrored, piece, rules.StandsAsAuthored(piece)))
						.OverrideFailureMessage(id).IsEqual(mirrored && Engine_HudLayout.SideAnchored(piece));
				}

				bool once = rules.OnceForTheWindow(piece);
				foreach (bool whole in new[] { false, true })
				{
					foreach (int notice in new[] { 0, 1, 2 })
					{
						AssertThat(Engine_HudLayout.PlacedOnWindow(whole, once, notice)).IsEqual(!whole && once && notice == 0);
					}
				}
			}
		}

		// Fable 2's views are never clipped to a seat, so the window's pieces are never repainted there.
		AssertThat(rules.KeepsToSeat).IsFalse();
	}

	[TestCase]
	public void FableTwosSeatPlacesArePinned()
	{
		// Fable 2's two placed readouts (Fable2HudLayout.Arrangement) in each half, canvas units, centre origin, +Y up:
		// Place(piece, CanvasExtent(half)) with the half's own extent, as the view asks it.
		var health = new Engine_HudLayout.Piece("group.PlayerHealth.PlayerHealth", "PlayerHealth", Engine_HudLayout.Anchor.TopLeft, new Vector2(69f, 65f));
		var coop = new Engine_HudLayout.Piece("group.CoopHealth.CoopHealth", "CoopHealth", Engine_HudLayout.Anchor.TopRight, new Vector2(-29f, 77f));
		(Vector2 Window, bool Stacked, Vector2 Health, Vector2 Coop)[] pins =
		{
			(new(1920f, 1080f), false, new(-405.7500f, 469.0938f), new(445.7500f, 457.0938f)),
			(new(1920f, 1080f), true, new(-1197.0000f, 291.0625f), new(1237.0000f, 279.0625f)),
			(new(3440f, 1440f), false, new(-405.7500f, 332.4651f), new(445.7500f, 320.4651f)),
			(new(3440f, 1440f), true, new(-1632.1875f, 291.0625f), new(1672.1875f, 279.0625f)),
		};
		foreach ((Vector2 window, bool stacked, Vector2 wantHealth, Vector2 wantCoop) in pins)
		{
			Vector2 extent = Engine_HudLayout.CanvasExtent(Half(window, stacked));
			Vector2 one = Engine_HudLayout.Place(Fable2HudLayout.Instance.SeatedPiece(health), extent);
			Vector2 two = Engine_HudLayout.Place(Fable2HudLayout.Instance.SeatedPiece(coop), extent);
			AssertThat(one.DistanceTo(wantHealth) < 0.01f).OverrideFailureMessage($"{window} {stacked}: health {one}").IsTrue();
			AssertThat(two.DistanceTo(wantCoop) < 0.01f).OverrideFailureMessage($"{window} {stacked}: coop {two}").IsTrue();
		}

		// A mirrored half reflects player one's readout as it did: 27 in from the left ends 27 in from the right.
		AssertThat(Engine_HudLayout.Reflect(-475f + 27f, 198f)).IsEqualApprox(250f, 0.001f);
		AssertThat(Fable2HudLayout.Instance.MirrorsSideBySide).IsTrue();
		AssertThat(Fable2HudLayout.Instance.OnceForTheWindow(health)).IsFalse();
		AssertThat(Fable2HudLayout.Instance.OnceForTheWindow(new Engine_HudLayout.Piece("group.QuestBox.TopBox", "TopBox", Engine_HudLayout.Anchor.TopCentre, Vector2.Zero))).IsTrue();
	}
}
