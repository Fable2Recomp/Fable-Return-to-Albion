namespace Refii.Tests.Ui;

using System;
using System.Collections.Generic;
using GdUnit4;
using Godot;
using Refii.Ui;
using static GdUnit4.Assertions;

/// <summary>
/// The off-screen partner badge stands clear of the HUD (Engine_HudMarkerClear, our split layout's rule; the
/// guest's clamp `sub_82824BD0` reads no other element). Fixtures are the int24 survey's shots of B34
/// (int7/shots/b34_badge_*.jpg, 1100 px wide, 16:9): the badge circle's centre and each piece's drawn rectangle in
/// shot pixels, carried to 21:9 and 4:3 by each piece's anchor (its half's corner or edge, or the window's centre
/// line for the shared top box and map) at the HUD's seat units. The shots are a 2560x1440 window shown at 1100 px
/// (int7 STATE.md, B34): a half's layout depends on its pixels (Engine_HudLayout.SeatExtent, A14), so a shot pixel is
/// read on that window's seat frame, scaled. Player two's half side by side is the mirrored
/// one (its HUD on the right); player one's half (the '2' badge) is its mirror. Pure: no Godot object is built.
/// </summary>
[TestSuite]
public class PartnerBadgeClearTests
{
	/// <summary>The window the survey's shots were taken in, and the shots' scale: 1100 px across.</summary>
	private static readonly Vector2 Capture = new(2560f, 1440f);

	private const float ShotScale = 1100f / 2560f;

	/// <summary>16:9, 21:9 and 4:3.</summary>
	private static readonly Vector2[] Windows = { new(1920f, 1080f), new(3440f, 1440f), new(1024f, 768f) };

	/// <summary>The badge's drawn box about its point, seat units (the circle stands 27.6 units above it).</summary>
	private static readonly Rect2 Box = new(-13f, 8f, 26f, 34f);

	private const float Lift = 27.6f;

	/// <summary>A HUD piece as shot: its seat (PlayerTwo, or Whole for a once-per-window piece), its anchor (-1 left /
	/// bottom, 0 centre, +1 right / top) and its rectangle in shot pixels.</summary>
	private readonly record struct Piece(string Name, Engine_UiSeats.Seat Seat, int AX, int AY, Rect2 Rect);

	/// <summary>A badge as shot in player two's half: its circle's centre (shot pixels), the anchor its free
	/// coordinates are measured from, and which coordinates the guest pinned to that edge.</summary>
	private readonly record struct Badge(string Name, Vector2 Circle, int AX, int AY, bool PinX, bool PinY);

	private static Rect2 R(float x0, float y0, float x1, float y1) => new(x0, y0, x1 - x0, y1 - y0);

	// SIDE BY SIDE (b34_badge_sbs_far_2.jpg, _start.jpg, _far_4.jpg; player two's half x 550..1100).
	private static readonly Piece HintBox = new("hint box", Engine_UiSeats.Seat.Whole, 0, 1, R(218f, 27f, 878f, 58f));
	private static readonly Piece Map = new("shared map", Engine_UiSeats.Seat.Whole, 0, -1, R(490f, 488f, 610f, 610f));
	private static readonly Piece Readout = new("readout", Engine_UiSeats.Seat.PlayerTwo, 1, 1, R(965f, 67f, 1088f, 123f));
	private static readonly Piece ReadoutHigh = new("readout, no box", Engine_UiSeats.Seat.PlayerTwo, 1, 1, R(945f, 25f, 1088f, 72f));
	private static readonly Piece Dpad = new("d-pad", Engine_UiSeats.Seat.PlayerTwo, 1, -1, R(991f, 493f, 1060f, 557f));
	private static readonly Piece Hotbar = new("hotbar", Engine_UiSeats.Seat.PlayerTwo, 0, -1, R(696f, 568f, 971f, 606f));

	// STACKED (b34_badge_stk_far_0.jpg, _3.jpg, _4.jpg; player two's half y 309..619, its HUD on the left too).
	private static readonly Piece ReadoutStacked = new("readout", Engine_UiSeats.Seat.PlayerTwo, -1, 1, R(8f, 355f, 97f, 405f));
	private static readonly Piece DpadStacked = new("d-pad", Engine_UiSeats.Seat.PlayerTwo, -1, -1, R(30f, 520f, 86f, 572f));
	private static readonly Piece HotbarStacked = new("hotbar", Engine_UiSeats.Seat.PlayerTwo, 0, -1, R(452f, 585f, 650f, 611f));
	private static readonly Piece MapStacked = new("map", Engine_UiSeats.Seat.PlayerTwo, 1, 1, R(1000f, 325f, 1075f, 397f));
	private static readonly Piece TopBoxStacked = new("objective box", Engine_UiSeats.Seat.Whole, 0, 1, R(465f, 25f, 635f, 80f));

	private static readonly Piece[] SideBySide = { HintBox, Map, Readout, Dpad, Hotbar };
	private static readonly Piece[] Stacked = { ReadoutStacked, DpadStacked, HotbarStacked, MapStacked, TopBoxStacked };

	[TestCase]
	public void TheFixturesSitWhereTheShotsHaveThem()
	{
		// Player two's half side by side: the point is held to x 629..1028, y 64..582 of the shot.
		Run(false, () =>
		{
			Engine_UiSeats.Frame frame = ShotFrame(Engine_UiSeats.Seat.PlayerTwo);
			Rect2 bounds = BoundsOf(frame, Capture);
			Vector2 low = WindowPixel(frame, bounds.Position) * ShotScale;
			Vector2 high = WindowPixel(frame, bounds.End) * ShotScale;
			AssertThat(low.X).IsEqualApprox(629f, 2f);
			AssertThat(high.X).IsEqualApprox(1028f, 2f);
			AssertThat(high.Y).IsEqualApprox(64f, 2f);
			AssertThat(low.Y).IsEqualApprox(582f, 2f);
			// The circle stands 16 shot pixels above its point.
			AssertThat(Lift / frame.UnitsPerPixel * ShotScale).IsEqualApprox(16f, 0.5f);
		});

		// Stacked: left 58, bottom 591, the circle 12 pixels up.
		Run(true, () =>
		{
			Engine_UiSeats.Frame frame = ShotFrame(Engine_UiSeats.Seat.PlayerTwo);
			Rect2 bounds = BoundsOf(frame, Capture);
			AssertThat(WindowPixel(frame, bounds.Position).X * ShotScale).IsEqualApprox(58f, 2f);
			AssertThat(WindowPixel(frame, bounds.Position).Y * ShotScale).IsEqualApprox(591f, 2f);
			AssertThat(Lift / frame.UnitsPerPixel * ShotScale).IsEqualApprox(12f, 0.5f);
		});
	}

	[TestCase]
	public void EveryOverlappingSideBySideCaseComesOutClear()
	{
		foreach (bool mirror in new[] { false, true })
		{
			foreach (Vector2 window in Windows)
			{
				// sbs_far_2: the top-left corner on the hint line: down the left edge, below the box.
				Expect(false, window, mirror, new Badge("sbs_far_2", new(629f, 48f), -1, 1, true, true), SideBySide,
					(pinned, at) =>
					{
						AssertThat(at.X).IsEqualApprox(pinned.X, 0.01f);
						AssertThat(at.Y).IsLess(pinned.Y);
					});

				// sbs_far_4: the bottom-right corner under the d-pad: left along the bottom (no hotbar beside it)...
				Expect(false, window, mirror, new Badge("sbs_far_4", new(1027f, 566f), 1, -1, true, true),
					new[] { HintBox, Map, Readout, Dpad },
					(pinned, at) =>
					{
						AssertThat(at.Y).IsEqualApprox(pinned.Y, 0.01f);
						AssertThat(mirror ? at.X - pinned.X : pinned.X - at.X).IsGreater(0f);
					});

				// ...and up off the bottom when the hotbar closes that way.
				Expect(false, window, mirror, new Badge("sbs_far_4 + hotbar", new(1027f, 566f), 1, -1, true, true), SideBySide,
					(pinned, at) => AssertThat(at.Y).IsGreater(pinned.Y));
			}
		}
	}

	[TestCase]
	public void EveryOverlappingStackedCaseComesOutClear()
	{
		foreach (Engine_UiSeats.Seat seat in new[] { Engine_UiSeats.Seat.PlayerTwo, Engine_UiSeats.Seat.PlayerOne })
		{
			foreach (Vector2 window in Windows)
			{
				// stk_far_3: the left edge on the mana bar: down the left edge.
				Expect(true, window, false, new Badge("stk_far_3", new(58f, 382f), -1, 1, true, false), Stacked,
					(pinned, at) =>
					{
						AssertThat(at.X).IsEqualApprox(pinned.X, 0.01f);
						AssertThat(at.Y).IsLess(pinned.Y);
					}, seat);

				// stk_far_4: the bottom-left corner under the d-pad: right along the bottom.
				Expect(true, window, false, new Badge("stk_far_4", new(58f, 579f), -1, -1, true, true), Stacked,
					(pinned, at) =>
					{
						AssertThat(at.Y).IsEqualApprox(pinned.Y, 0.01f);
						AssertThat(at.X).IsGreater(pinned.X);
					}, seat);
			}
		}
	}

	[TestCase]
	public void ClearCasesStandWhereTheGuestPutThem()
	{
		foreach (Vector2 window in Windows)
		{
			foreach (bool mirror in new[] { false, true })
			{
				// The start shot: below-left of the readout, which stands high with no top box.
				Unchanged(false, window, mirror, new Badge("start", new(977f, 110f), 1, 1, false, false),
					new[] { Map, ReadoutHigh, Dpad, Hotbar });
				Unchanged(false, window, mirror, new Badge("sbs_far_1", new(627f, 275f), -1, 1, true, false), SideBySide);
				Unchanged(false, window, mirror, new Badge("sbs_far_3", new(1026f, 48f), 1, 1, true, true), SideBySide);
				// Hybrid splits: beside the shared map's rim, and mid picture on the right edge. The rim case is
				// clear as shot (16:9, player two's corner) only: a narrower half holds its margin in fewer window
				// pixels (4:3), and player one's bottom-right corner is not the shot's mirror (the guest's right margin
				// is 9% against the left's 10%), so there the box reaches the rim and moves off it.
				var hybrid = new Badge("hybrid_far_0", new(628f, 565f), -1, -1, true, true);
				if (!mirror && window == Windows[0])
				{
					Unchanged(false, window, false, hybrid, SideBySide);
				}
				else
				{
					UnchangedOrClear(window, mirror, hybrid, SideBySide);
				}

				Unchanged(false, window, mirror, new Badge("hybrid_far_1", new(1027f, 206f), 1, 1, true, false), SideBySide);
			}

			foreach (Engine_UiSeats.Seat seat in new[] { Engine_UiSeats.Seat.PlayerTwo, Engine_UiSeats.Seat.PlayerOne })
			{
				Unchanged(true, window, false, new Badge("stk_far_0", new(184f, 579f), -1, -1, false, true), Stacked, seat);
				Unchanged(true, window, false, new Badge("stk_far_5", new(176f, 579f), -1, -1, false, true), Stacked, seat);
			}
		}
	}

	[TestCase]
	public void TheSamePictureGivesTheSamePlaceFrameAfterFrame()
	{
		var badges = new[]
		{
			(false, new Badge("sbs_far_2", new(629f, 48f), -1, 1, true, true), SideBySide),
			(false, new Badge("sbs_far_4", new(1027f, 566f), 1, -1, true, true), SideBySide),
			(true, new Badge("stk_far_3", new(58f, 382f), -1, 1, true, false), Stacked),
			(true, new Badge("stk_far_4", new(58f, 579f), -1, -1, true, true), Stacked),
		};

		foreach ((bool stacked, Badge badge, Piece[] pieces) in badges)
		{
			foreach (Vector2 window in Windows)
			{
				Run(stacked, () =>
				{
					(Vector2 pinned, Rect2 bounds, List<Rect2> seatPieces, Engine_UiSeats.Frame frame) =
						Setup(window, false, badge, pieces, Engine_UiSeats.Seat.PlayerTwo);
					var clear = new Engine_HudMarkerClear();
					Vector2 first = clear.Place(pinned, bounds, Box, seatPieces, 10.0, frame);
					for (int i = 1; i <= 30; i++)
					{
						Vector2 next = clear.Place(pinned, bounds, Box, seatPieces, 10.0 + (i / 60.0), frame);
						AssertThat(next.X).IsEqual(first.X);
						AssertThat(next.Y).IsEqual(first.Y);
					}
				});
			}
		}
	}

	[TestCase]
	public void ANudgeInsideTheHysteresisDoesNotFlipSides()
	{
		var bounds = new Rect2(-300f, -200f, 600f, 400f);
		var pinned = new Vector2(-300f, 0f);
		var frame = new Engine_UiSeats.Frame(Engine_UiSeats.Seat.PlayerTwo, new Vector2(640f, 720f), Vector2.Zero, Vector2.Zero, 1f);

		// A piece across the left edge at the point: up is nearer (32 against 82).
		var clear = new Engine_HudMarkerClear();
		Vector2 at = clear.Place(pinned, bounds, Box, new[] { Across(0f) }, 1.0, frame);
		AssertThat(at.Y).IsGreater(pinned.Y);
		int up = clear.Key;

		// The piece rises by 30: up now costs 62, down 52 — within half a badge of the best, so up stays.
		at = clear.Place(pinned, bounds, Box, new[] { Across(30f) }, 1.0 + (1.0 / 60.0), frame);
		AssertThat(clear.Key).IsEqual(up);
		AssertThat(at.Y).IsGreater(pinned.Y);

		// A fresh placement of that picture takes the cheaper side: the kept one is hysteresis, not a tie.
		AssertThat(new Engine_HudMarkerClear().Place(pinned, bounds, Box, new[] { Across(30f) }, 1.0, frame).Y).IsLess(pinned.Y);

		// By 50 (82 against 32) it goes down.
		at = clear.Place(pinned, bounds, Box, new[] { Across(50f) }, 1.0 + (2.0 / 60.0), frame);
		AssertThat(clear.Key).IsNotEqual(up);
		AssertThat(at.Y).IsLess(pinned.Y);

		static Rect2 Across(float rise) => new(-320f, -30f + rise, 60f, 60f);
	}

	[TestCase]
	public void ABadgeGlidesAsideWhenAPieceAppears()
	{
		foreach (Vector2 window in Windows)
		{
			Run(true, () =>
			{
				Badge badge = new("stk_far_4", new(58f, 579f), -1, -1, true, true);
				(Vector2 pinned, Rect2 bounds, List<Rect2> pieces, Engine_UiSeats.Frame frame) =
					Setup(window, false, badge, Stacked, Engine_UiSeats.Seat.PlayerTwo);
				Vector2 target = Engine_HudMarkerClear.Clear(pinned, bounds, Box, pieces, Engine_HudMarkerClear.Gap, 0).Point;
				AssertThat(target.X).IsGreater(pinned.X);

				var clear = new Engine_HudMarkerClear();
				// Nothing drawn yet: the stated point.
				Vector2 at = clear.Place(pinned, bounds, Box, Array.Empty<Rect2>(), 5.0, frame);
				AssertThat(at.X).IsEqual(pinned.X);

				// The d-pad fades in: the first frame lies between the two places.
				double now = 5.0 + (1.0 / 60.0);
				at = clear.Place(pinned, bounds, Box, pieces, now, frame);
				AssertThat(at.X).IsGreater(pinned.X);
				AssertThat(at.X).IsLess(target.X);
				AssertThat(at.Y).IsEqualApprox(pinned.Y, 0.01f);

				// Each frame closer, there by half a second.
				float last = at.X;
				for (int i = 2; i <= 30; i++)
				{
					at = clear.Place(pinned, bounds, Box, pieces, 5.0 + (i / 60.0), frame);
					AssertThat(at.X).IsGreaterEqual(last);
					last = at.X;
				}

				AssertThat(at.X).IsEqualApprox(target.X, 0.5f);

				// Unseen for longer than a moment, it starts at its chosen place.
				clear.Forget();
				AssertThat(clear.Place(pinned, bounds, Box, pieces, 9.0, frame).X).IsEqual(target.X);
			});
		}
	}

	[TestCase]
	public void TheWholeWindowIsUnchangedUnlessABadgeIsOnAPiece()
	{
		foreach (Vector2 window in Windows)
		{
			Engine_UiSeats.Frame frame = Engine_UiSeats.Of(window, Engine_UiSeats.Seat.Whole);
			Rect2 bounds = BoundsOf(frame, window);
			// The shared screen's own pieces: readout top-left, d-pad bottom-left, map top-right, top box.
			var pieces = new List<Rect2>();
			foreach (Rect2 px in new[]
				{
					Corner(window, 0.01f, 0.08f, 0.15f, 0.2f), Corner(window, 0.03f, 0.78f, 0.1f, 0.92f),
					Corner(window, 0.9f, 0.03f, 0.98f, 0.17f), Corner(window, 0.35f, 0.03f, 0.65f, 0.12f),
				})
			{
				pieces.Add(Engine_HudMarkerClear.SeatRect(px, frame)!.Value);
			}

			foreach (Vector2 guest in new[]
				{
					new Vector2(1e5f, 0f), new Vector2(-1e5f, 0f), new Vector2(0f, -1e5f), new Vector2(1e5f, -1e5f),
					new Vector2(30f, 40f), new Vector2(-1e5f, 1e5f), new Vector2(1e5f, 1e5f),
				})
			{
				Vector2 pinned = Engine_HudMarkerBounds.Clamp(guest, frame.Extent, frame.Extent);
				bool on = Engine_HudMarkerClear.Overlaps(pinned, Box.Grow(Engine_HudMarkerClear.Gap), pieces);
				Vector2 at = new Engine_HudMarkerClear().Place(pinned, bounds, Box, pieces, 1.0, frame);
				Vector2 alone = new Engine_HudMarkerClear().Place(pinned, bounds, Box, Array.Empty<Rect2>(), 1.0, frame);
				AssertThat(alone.X).IsEqual(pinned.X);
				AssertThat(alone.Y).IsEqual(pinned.Y);
				if (!on)
				{
					AssertThat(at.X).IsEqual(pinned.X);
					AssertThat(at.Y).IsEqual(pinned.Y);
				}
				else
				{
					AssertClear(at, bounds, pieces, $"whole {window} {guest}");
				}
			}
		}

		static Rect2 Corner(Vector2 window, float x0, float y0, float x1, float y1) =>
			new(window.X * x0, window.Y * y0, window.X * (x1 - x0), window.Y * (y1 - y0));
	}

	[TestCase]
	public void APieceIsReadOnTheBadgesSeatOnly()
	{
		Run(false, () =>
		{
			var window = new Vector2(1920f, 1080f);
			Engine_UiSeats.Frame two = Engine_UiSeats.Of(window, Engine_UiSeats.Seat.PlayerTwo);
			// Player one's d-pad, in player one's half: not on player two's seat.
			AssertThat(Engine_HudMarkerClear.SeatRect(new Rect2(60f, 860f, 120f, 120f), two).HasValue).IsFalse();
			// A backdrop over most of the half: not a piece.
			AssertThat(Engine_HudMarkerClear.SeatRect(new Rect2(960f, 0f, 960f, 600f), two).HasValue).IsFalse();
			// Player two's d-pad: its seat canvas rectangle, +Y up.
			var dpad = new Rect2(1730f, 860f, 120f, 110f);
			Rect2? seat = Engine_HudMarkerClear.SeatRect(dpad, two);
			AssertThat(seat.HasValue).IsTrue();
			Vector2 topLeft = two.FromPixel(dpad.Position - two.Origin);
			Vector2 bottomRight = two.FromPixel(dpad.End - two.Origin);
			AssertThat(seat!.Value.Position.X).IsEqualApprox(topLeft.X, 0.001f);
			AssertThat(seat.Value.Position.Y).IsEqualApprox(bottomRight.Y, 0.001f);
			AssertThat(seat.Value.End.X).IsEqualApprox(bottomRight.X, 0.001f);
			AssertThat(seat.Value.End.Y).IsEqualApprox(topLeft.Y, 0.001f);
			// The once-per-window top box crossing the seam is read on both halves.
			Engine_UiSeats.Frame one = Engine_UiSeats.Of(window, Engine_UiSeats.Seat.PlayerOne);
			var box = new Rect2(380f, 50f, 1160f, 60f);
			AssertThat(Engine_HudMarkerClear.SeatRect(box, one).HasValue).IsTrue();
			AssertThat(Engine_HudMarkerClear.SeatRect(box, two).HasValue).IsTrue();
		});
	}

	// ---- helpers ----------------------------------------------------------------------------------------------

	private static void Run(bool stacked, Action body)
	{
		Refii.Core.Engine_Views.SetStacked(stacked);
		try
		{
			body();
		}
		finally
		{
			Refii.Core.Engine_Views.SetStacked(false);
		}
	}

	private static void Expect(bool stacked, Vector2 window, bool mirror, Badge badge, Piece[] pieces,
		Action<Vector2, Vector2> where, Engine_UiSeats.Seat seat = Engine_UiSeats.Seat.PlayerTwo)
	{
		Run(stacked, () =>
		{
			(Vector2 pinned, Rect2 bounds, List<Rect2> seatPieces, Engine_UiSeats.Frame frame) =
				Setup(window, mirror, badge, pieces, mirror ? Engine_UiSeats.Seat.PlayerOne : seat);
			string what = $"{badge.Name} {window} {(stacked ? "stacked" : "side by side")} {(mirror ? "mirrored" : seat)}";
			// The guest's point is on a piece (the survey's defect)...
			AssertThat(Engine_HudMarkerClear.Overlaps(pinned, Box.Grow(Engine_HudMarkerClear.Gap), seatPieces))
				.OverrideFailureMessage($"{what}: the stated point should be on a piece").IsTrue();
			// ...and comes out clear, inside the bounds, along its edge by at most half its run.
			Vector2 at = new Engine_HudMarkerClear().Place(pinned, bounds, Box, seatPieces, 1.0, frame);
			AssertClear(at, bounds, seatPieces, what);
			AssertThat(Mathf.Abs(at.X - pinned.X)).IsLessEqual((bounds.Size.X * 0.5f) + 0.01f);
			AssertThat(Mathf.Abs(at.Y - pinned.Y)).IsLessEqual((bounds.Size.Y * 0.5f) + 0.01f);
			where(pinned, at);
		});
	}

	private static void Unchanged(bool stacked, Vector2 window, bool mirror, Badge badge, Piece[] pieces,
		Engine_UiSeats.Seat seat = Engine_UiSeats.Seat.PlayerTwo)
	{
		Run(stacked, () =>
		{
			(Vector2 pinned, Rect2 bounds, List<Rect2> seatPieces, Engine_UiSeats.Frame frame) =
				Setup(window, mirror, badge, pieces, mirror ? Engine_UiSeats.Seat.PlayerOne : seat);
			string what = $"{badge.Name} {window} {(stacked ? "stacked" : "side by side")} {(mirror ? "mirrored" : seat)}";
			AssertThat(Engine_HudMarkerClear.Overlaps(pinned, Box.Grow(Engine_HudMarkerClear.Gap), seatPieces))
				.OverrideFailureMessage($"{what}: the stated point should be clear").IsFalse();
			Vector2 at = new Engine_HudMarkerClear().Place(pinned, bounds, Box, seatPieces, 1.0, frame);
			AssertThat(at.X).OverrideFailureMessage(what).IsEqual(pinned.X);
			AssertThat(at.Y).OverrideFailureMessage(what).IsEqual(pinned.Y);
		});
	}

	private static void UnchangedOrClear(Vector2 window, bool mirror, Badge badge, Piece[] pieces)
	{
		Run(false, () =>
		{
			(Vector2 pinned, Rect2 bounds, List<Rect2> seatPieces, Engine_UiSeats.Frame frame) =
				Setup(window, mirror, badge, pieces, mirror ? Engine_UiSeats.Seat.PlayerOne : Engine_UiSeats.Seat.PlayerTwo);
			string what = $"{badge.Name} {window} side by side{(mirror ? " mirrored" : "")}";
			Vector2 at = new Engine_HudMarkerClear().Place(pinned, bounds, Box, seatPieces, 1.0, frame);
			if (Engine_HudMarkerClear.Overlaps(pinned, Box.Grow(Engine_HudMarkerClear.Gap), seatPieces))
			{
				AssertClear(at, bounds, seatPieces, what);
			}
			else
			{
				AssertThat(at.X).OverrideFailureMessage(what).IsEqual(pinned.X);
				AssertThat(at.Y).OverrideFailureMessage(what).IsEqual(pinned.Y);
			}
		});
	}

	private static void AssertClear(Vector2 at, Rect2 bounds, IReadOnlyList<Rect2> pieces, string what)
	{
		AssertThat(Engine_HudMarkerClear.Overlaps(at, Box.Grow(Engine_HudMarkerClear.Gap - 0.01f), pieces))
			.OverrideFailureMessage($"{what}: placed at {at} on a piece").IsFalse();
		AssertThat(at.X).IsBetween(bounds.Position.X - 0.01f, bounds.End.X + 0.01f);
		AssertThat(at.Y).IsBetween(bounds.Position.Y - 0.01f, bounds.End.Y + 0.01f);
	}

	/// <summary>
	/// The case on <paramref name="window"/>: the badge's pinned point and bounds on <paramref name="seat"/>'s
	/// canvas, and the pieces as the occupancy states them (window pixels) carried onto that seat.
	/// </summary>
	private static (Vector2 Pinned, Rect2 Bounds, List<Rect2> Pieces, Engine_UiSeats.Frame Frame) Setup(
		Vector2 window, bool mirror, Badge badge, Piece[] pieces, Engine_UiSeats.Seat seat)
	{
		Engine_UiSeats.Frame frame = Engine_UiSeats.Of(window, seat);
		Engine_UiSeats.Frame shot = ShotFrame(Engine_UiSeats.Seat.PlayerTwo);
		int ax = mirror ? -badge.AX : badge.AX;
		Vector2 at = Carry(shot, frame, ShotCanvas(shot, badge.Circle) - new Vector2(0f, Lift), badge.AX, badge.AY, mirror);
		var guest = new Vector2(badge.PinX ? ax * 1e5f : at.X, badge.PinY ? badge.AY * 1e5f : at.Y);
		Vector2 screen = Engine_HudLayout.CanvasExtent(window);
		Vector2 pinned = Engine_HudMarkerBounds.Clamp(guest, frame.Extent, screen);
		Rect2 bounds = Engine_HudMarkerBounds.Of(frame.Extent, screen);

		var seatPieces = new List<Rect2>();
		foreach (Piece piece in pieces)
		{
			if (Engine_HudMarkerClear.SeatRect(WindowRect(piece, window, seat, mirror), frame) is { } rect)
			{
				seatPieces.Add(rect);
			}
		}

		return (pinned, bounds, seatPieces, frame);
	}

	private static Rect2 BoundsOf(Engine_UiSeats.Frame frame, Vector2 window) =>
		Engine_HudMarkerBounds.Of(frame.Extent, Engine_HudLayout.CanvasExtent(window));

	/// <summary>A piece shot at 16:9 where it stands on <paramref name="window"/>, in window pixels: its offset from its
	/// anchor kept in its seat's units, on <paramref name="seat"/>'s half (or the whole window), mirrored if asked.</summary>
	private static Rect2 WindowRect(Piece piece, Vector2 window, Engine_UiSeats.Seat seat, bool mirror)
	{
		Engine_UiSeats.Frame shot = ShotFrame(piece.Seat);
		Engine_UiSeats.Frame to = Engine_UiSeats.Of(window, piece.Seat == Engine_UiSeats.Seat.Whole ? piece.Seat : seat);
		Vector2 a = WindowPixel(to, Carry(shot, to, ShotCanvas(shot, piece.Rect.Position), piece.AX, piece.AY, mirror));
		Vector2 b = WindowPixel(to, Carry(shot, to, ShotCanvas(shot, piece.Rect.End), piece.AX, piece.AY, mirror));
		return new Rect2(new Vector2(Mathf.Min(a.X, b.X), Mathf.Min(a.Y, b.Y)), (a - b).Abs());
	}

	/// <summary>A seat canvas point at 16:9 carried to another frame by its anchor (mirrored across X if asked).</summary>
	private static Vector2 Carry(Engine_UiSeats.Frame from, Engine_UiSeats.Frame to, Vector2 canvas, int ax, int ay, bool mirror)
	{
		Vector2 offset = canvas - Anchor(from.Extent, ax, ay);
		return mirror
			? Anchor(to.Extent, -ax, ay) + new Vector2(-offset.X, offset.Y)
			: Anchor(to.Extent, ax, ay) + offset;
	}

	private static Vector2 Anchor(Vector2 extent, int ax, int ay) => new(ax * extent.X * 0.5f, ay * extent.Y * 0.5f);

	/// <summary>A seat's frame in the window the shots were taken in.</summary>
	private static Engine_UiSeats.Frame ShotFrame(Engine_UiSeats.Seat seat) => Engine_UiSeats.Of(Capture, seat);

	/// <summary>A shot pixel on a seat's canvas (<paramref name="frame"/> a <see cref="ShotFrame"/>).</summary>
	private static Vector2 ShotCanvas(Engine_UiSeats.Frame frame, Vector2 shotPixel) => SeatCanvas(frame, shotPixel / ShotScale);

	/// <summary>A window pixel on a seat's canvas.</summary>
	private static Vector2 SeatCanvas(Engine_UiSeats.Frame frame, Vector2 pixel) => frame.FromPixel(pixel - frame.Origin);

	/// <summary>A seat canvas point in window pixels.</summary>
	private static Vector2 WindowPixel(Engine_UiSeats.Frame frame, Vector2 canvas) =>
		frame.Origin + new Vector2(
			(canvas.X / frame.UnitsPerPixel) + (frame.Window.X * 0.5f),
			(frame.Window.Y * 0.5f) - (canvas.Y / frame.UnitsPerPixel));
}
