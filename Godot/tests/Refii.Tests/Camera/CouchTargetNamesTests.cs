namespace Refii.Tests.Camera;

using GdUnit4;
using Godot;
using Refii.Titles.Fable2;
using Refii.Titles.Fable3;
using Refii.Ui;
using static GdUnit4.Assertions;

/// <summary>
/// Fable 3's looked-at names on a split couch screen: the one `TargetNames` widget is drawn in both halves, and each
/// half keeps only its own player's box (player one's `SingleBox` / `CouchBox1`, player two's `CouchBox2`), as the
/// guest writes them (Fable3HudLayout.SeatedElements). A whole window draws every box. Fable 2 states no such
/// element. Pure.
/// </summary>
[TestSuite]
public class CouchTargetNamesTests
{
	private static Engine_HudLayout.Piece Piece(string id) =>
		new(id, id, new Engine_HudLayout.Anchor(0.5f, 0f), Vector2.Zero);

	[TestCase]
	public void TheNamesWidgetIsDrawnInBothHalvesAndIsACutGroup()
	{
		Fable3HudLayout rules = Fable3HudLayout.Instance;
		AssertThat(rules.SharedOnSplit(Piece(Fable3HudLayout.TargetNames))).IsTrue();
		AssertThat(rules.OwnerOf(Piece(Fable3HudLayout.TargetNames))).IsEqual(Engine_UiSeats.Seat.Whole);

		bool cut = false;
		foreach (Engine_HudLayout.GroupSubtree group in Fable3Hud.Groups)
		{
			cut |= Fable3HudLayout.TargetNames == "group." + group.Label + "." + group.Name;
		}

		AssertThat(cut).IsTrue();
	}

	[TestCase]
	public void EachHalfKeepsItsOwnPlayersBox()
	{
		var boxes = Fable3HudLayout.Instance.SeatedElements(Piece(Fable3HudLayout.TargetNames));
		AssertThat(boxes.Count).IsEqual(3);

		foreach ((string element, Engine_UiSeats.Seat owner) in boxes)
		{
			bool playerTwos = element == "CouchBox2";
			AssertThat(owner).OverrideFailureMessage(element)
				.IsEqual(playerTwos ? Engine_UiSeats.Seat.PlayerTwo : Engine_UiSeats.Seat.PlayerOne);
			AssertThat(Engine_HudLayout.HidesInSeat(Engine_UiSeats.Seat.PlayerOne, owner)).IsEqual(playerTwos);
			AssertThat(Engine_HudLayout.HidesInSeat(Engine_UiSeats.Seat.PlayerTwo, owner)).IsEqual(!playerTwos);
			AssertThat(Engine_HudLayout.HidesInSeat(Engine_UiSeats.Seat.Whole, owner)).IsFalse();
		}
	}

	/// <summary>
	/// `hud.bgf`: each box component's place across the widget and its `Group`'s inside it (the name and its band stand on
	/// the group's origin): SingleBox 0 + 0, CouchBox1 -143 - 60, CouchBox2 +184 + 20.
	/// </summary>
	private static readonly (string Box, float Component, float Group)[] Cut =
	{
		("SingleBox", 0f, 0f),
		("CouchBox1", -143f, -60f),
		("CouchBox2", 184f, 20f),
	};

	[TestCase]
	public void TheBoxAHalfKeepsStandsOnItsCentreLineAndTheWholeWindowKeepsTheCut()
	{
		Engine_HudLayout.Piece names = Piece(Fable3HudLayout.TargetNames);
		foreach ((string box, float component, float group) in Cut)
		{
			float centre = Fable3HudLayout.Instance.SeatedElementCentre(names, box);
			AssertThat(centre).OverrideFailureMessage(box).IsEqual(component + group);
			AssertThat(Engine_HudLayout.SeatedElementX(component, centre, true) + group).OverrideFailureMessage(box).IsEqual(0f);
			AssertThat(Engine_HudLayout.SeatedElementX(component, centre, false)).OverrideFailureMessage(box).IsEqual(component);
		}

		AssertThat(Fable3HudLayout.Instance.SeatedElementCentre(Piece("group.QuestBox.TopBox"), "CouchBox2")).IsEqual(0f);
		foreach ((string box, _, _) in Cut)
		{
			AssertThat(Fable2HudLayout.Instance.SeatedElementCentre(names, box)).IsEqual(0f);
		}
	}

	/// <summary>
	/// Player two's box, centred in a side-by-side half, keeps clear of player two's d-pad at the half's right edge
	/// (run2 S6: on the cut's place, +204, it met it). The band is about 260 half units wide (run2 shot
	/// `sbs/02_target_lock_full`: 195 of 1440 pixels at 2/3 scale); the d-pad's art stands 9..265 in from the edge
	/// (SplitHudSeatRuleTests' measure).
	/// </summary>
	[TestCase]
	public void PlayerTwosCentredBoxClearsTheirDpadSideBySide()
	{
		foreach (Vector2 window in new[] { new Vector2(1920f, 1080f), new Vector2(2560f, 1440f), new Vector2(3440f, 1440f) })
		{
			float halfWidth = Engine_UiSeats.Of(window, Engine_UiSeats.Seat.PlayerTwo).Extent.X;
			float dpadLeft = (halfWidth * 0.5f) - 265f;
			float centre = Fable3HudLayout.Instance.SeatedElementCentre(Piece(Fable3HudLayout.TargetNames), "CouchBox2");
			float boxRight = Engine_HudLayout.SeatedElementX(184f, centre, true) + 20f + 130f;
			AssertThat(boxRight < dpadLeft).OverrideFailureMessage($"{window}: {boxRight} vs {dpadLeft}").IsTrue();
			AssertThat(184f + 20f + 130f < dpadLeft).OverrideFailureMessage($"{window}: the cut place clears it too").IsFalse();
		}
	}

	[TestCase]
	public void AnElementNoPlayerOwnsAndOtherPiecesAreLeftAlone()
	{
		AssertThat(Engine_HudLayout.HidesInSeat(Engine_UiSeats.Seat.PlayerOne, Engine_UiSeats.Seat.Whole)).IsFalse();
		AssertThat(Engine_HudLayout.HidesInSeat(Engine_UiSeats.Seat.PlayerTwo, Engine_UiSeats.Seat.Whole)).IsFalse();
		AssertThat(Fable3HudLayout.Instance.SeatedElements(Piece("group.QuestBox.TopBox")).Count).IsEqual(0);
		AssertThat(Fable2HudLayout.Instance.SeatedElements(Piece(Fable3HudLayout.TargetNames)).Count).IsEqual(0);
	}

	/// <summary>
	/// The relationship bars: one widget, a bar per couch player (`RelationshipBar1` player one's, `RelationshipBar2`
	/// player two's, as the names widget's player flag picks `RelBar1` / `RelBar2`). Both halves draw the widget, each
	/// keeps its own player's bar, and on the `Couch` slide (3, the couch session's) the bar the half keeps stands on the
	/// half's centre line, where `Normal` (2, the one-player screen's) has it. The whole window keeps the cut.
	/// </summary>
	[TestCase]
	public void EachHalfKeepsItsOwnPlayersRelationshipBarWhereOnePlayerHasIt()
	{
		Fable3HudLayout rules = Fable3HudLayout.Instance;
		Engine_HudLayout.Piece bars = Piece(Fable3HudLayout.RelationshipBar);
		AssertThat(rules.SharedOnSplit(bars)).IsTrue();
		AssertThat(rules.OwnerOf(bars)).IsEqual(Engine_UiSeats.Seat.Whole);
		bool cut = false;
		foreach (Engine_HudLayout.GroupSubtree group in Fable3Hud.Groups)
		{
			cut |= Fable3HudLayout.RelationshipBar == "group." + group.Label + "." + group.Name;
		}

		AssertThat(cut).IsTrue();
		var owned = rules.SeatedElements(bars);
		AssertThat(owned.Count).IsEqual(2);
		AssertThat(owned[0]).IsEqual(("RelationshipBar1", Engine_UiSeats.Seat.PlayerOne));
		AssertThat(owned[1]).IsEqual(("RelationshipBar2", Engine_UiSeats.Seat.PlayerTwo));
		AssertThat(Engine_HudLayout.HidesInSeat(Engine_UiSeats.Seat.PlayerOne, owned[1].Owner)).IsTrue();
		AssertThat(Engine_HudLayout.HidesInSeat(Engine_UiSeats.Seat.PlayerTwo, owned[0].Owner)).IsTrue();

		Fable3HudRegistry.Clear();
		try
		{
			// Nothing stated, and `Normal`: the bar already stands on the centre.
			AssertThat(rules.SeatedElementCentre(bars, "RelationshipBar1")).IsEqual(0f);
			Fable3HudRegistry.Slide("SlideSetName", Refii.Core.Engine_GameHash.Fnv1("RelBar1"), 2);
			AssertThat(rules.SeatedElementCentre(bars, "RelationshipBar1")).IsEqual(0f);

			// `Couch`: the slide puts the inner node at -200 / +200; the half moves the component back by as much.
			Fable3HudRegistry.Slide("SlideSetName", Refii.Core.Engine_GameHash.Fnv1("RelBar1"), Fable3HudLayout.RelationshipBarCouchSlide);
			Fable3HudRegistry.Slide("SlideSetName", Refii.Core.Engine_GameHash.Fnv1("RelBar2"), Fable3HudLayout.RelationshipBarCouchSlide);
			foreach ((string bar, float couchX) in new[] { ("RelationshipBar1", -200f), ("RelationshipBar2", 200f) })
			{
				float centre = rules.SeatedElementCentre(bars, bar);
				AssertThat(centre).OverrideFailureMessage(bar).IsEqual(couchX);
				AssertThat(Engine_HudLayout.SeatedElementX(0f, centre, true) + couchX).OverrideFailureMessage(bar).IsEqual(0f);
				AssertThat(Engine_HudLayout.SeatedElementX(0f, centre, false)).OverrideFailureMessage(bar).IsEqual(0f);
			}

			AssertThat(Fable2HudLayout.Instance.SeatedElements(bars).Count).IsEqual(0);
		}
		finally
		{
			Fable3HudRegistry.Clear();
		}
	}
}
