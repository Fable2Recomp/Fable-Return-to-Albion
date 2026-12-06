namespace Refii.Tests.Titles;

using System.Collections.Generic;
using System.Linq;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Titles.Fable3;

/// <summary>
/// Fable 3's box art and its fit: which art each kind of box asks for, and where its pieces, text and
/// prompts stand in a seat. Pure arithmetic; no Godot object is built.
/// </summary>
[TestSuite]
public class Fable3BoxFrameTests
{
	private const string Art = "art/gui_memmount/hudassests/version4/";

	/// <summary>A question wears querybox.bgf's one size whatever its text; a message the smallest messageboxmulti size that holds it.</summary>
	[TestCase]
	public void EachKindAsksForItsOwnDocumentsSize()
	{
		AssertThat(Fable3BoxFrame.SizeFor(Fable3BoxFrame.Kind.Question, 40f).Document).IsEqual("querybox");
		AssertThat(Fable3BoxFrame.SizeFor(Fable3BoxFrame.Kind.Question, 900f).Group).IsEqual("MessageBoxes.Small1");
		AssertThat(Fable3BoxFrame.SizeFor(Fable3BoxFrame.Kind.Message, 100f).Group).IsEqual("paper.Small1");
		AssertThat(Fable3BoxFrame.SizeFor(Fable3BoxFrame.Kind.Message, 200f).Group).IsEqual("paper.Medium1");
		AssertThat(Fable3BoxFrame.SizeFor(Fable3BoxFrame.Kind.Message, 300f).Group).IsEqual("paper.Large1");
		AssertThat(Fable3BoxFrame.SizeFor(Fable3BoxFrame.Kind.Message, 2000f).Group).IsEqual("paper.Large1");
		AssertThat(Fable3BoxFrame.SizeFor(Fable3BoxFrame.Kind.Message, 100f).Document).IsEqual("messageboxmulti");
	}

	/// <summary>
	/// The pieces the documents' `.fac` records name: each size's band, glow and sheen, its lines, their
	/// shadows and gradients; the small size's lines are the newer long lines. Every one is a bank path.
	/// </summary>
	[TestCase]
	public void EachSizeAsksForTheArtItsDocumentNames()
	{
		string[] query = Fable3BoxFrame.ArtOf(Fable3BoxFrame.Query).ToArray();
		AssertThat(query).Contains(
			Art + "middleelements/options/blackbox3.tex", Art + "middleelements/options/blackbox3_glow.tex",
			Art + "middleelements/options/blackbox3_highlight.tex", Art + "newtextureupdates/new_long_topline_line.tex",
			Art + "newtextureupdates/new_long_bottomline_line.tex", Art + "middleelements/options/bottomline2_gradient.tex");
		AssertThat(query.Length).IsEqual(8);
		AssertThat(Fable3BoxFrame.ArtOf(Fable3BoxFrame.MessageMedium).ToArray()).Contains(
			Art + "middleelements/options/blackbox2.tex", Art + "middleelements/options/topline_line.tex",
			Art + "middleelements/options/bottomline_line.tex", Art + "middleelements/options/topline_gradient.tex");
		AssertThat(Fable3BoxFrame.ArtOf(Fable3BoxFrame.MessageLarge).ToArray()).Contains(
			Art + "middleelements/options/blackbox.tex", Art + "middleelements/options/bottomline_gradient.tex");
		foreach (Fable3BoxFrame.Size size in Fable3BoxFrame.MessageSizes.Append(Fable3BoxFrame.Query))
		{
			foreach (Fable3BoxFrame.Piece piece in size.Pieces)
			{
				AssertThat(piece.Art.StartsWith(Art, System.StringComparison.Ordinal) && piece.Art.EndsWith(".tex", System.StringComparison.Ordinal)).IsTrue();
			}

			// Back to front: the band first, a line last.
			AssertThat(size.Pieces[0].Anchor).IsEqual(Fable3BoxFrame.Anchor.Band);
			AssertThat(size.Pieces[^1].Art.Contains("line_line", System.StringComparison.Ordinal)).IsTrue();
		}

		AssertThat(Fable3BoxFrame.Query.Span).IsEqualApprox(157f, 0.01f);
		AssertThat(Fable3BoxFrame.MessageMedium.Span).IsEqualApprox(237f, 0.01f);
		AssertThat(Fable3BoxFrame.MessageLarge.Span).IsEqualApprox(395f, 0.01f);
	}

	/// <summary>A short text keeps the authored band; a longer one grows it, its lines moving with its edges and its band stretching.</summary>
	[TestCase]
	public void TheBandGrowsWithItsTextAndTheLinesFollowItsEdges()
	{
		Fable3BoxFrame.Fit small = Fable3BoxFrame.FitFor(Fable3BoxFrame.Kind.Question, 40f, 0f, 1, 25f, 1280f, 720f);
		AssertThat(small.Span).IsEqualApprox(157f, 0.01f);
		AssertThat(small.TextScale).IsEqual(1f);

		Fable3BoxFrame.Fit tall = Fable3BoxFrame.FitFor(Fable3BoxFrame.Kind.Question, 200f, 0f, 1, 25f, 1280f, 720f);
		AssertThat(tall.Span).IsEqualApprox(200f + (2f * Fable3BoxFrame.TextPad), 0.01f);
		List<Fable3BoxFrame.Placed> placed = Fable3BoxFrame.Place(tall);
		Fable3BoxFrame.Placed top = placed.Single(p => p.Art.EndsWith("new_long_topline_line.tex", System.StringComparison.Ordinal));
		Fable3BoxFrame.Placed bottom = placed.Single(p => p.Art.EndsWith("new_long_bottomline_line.tex", System.StringComparison.Ordinal));
		Fable3BoxFrame.Placed band = placed.First(p => p.Art.EndsWith("blackbox3.tex", System.StringComparison.Ordinal));
		AssertThat(top.Y).IsEqualApprox(tall.Span * 0.5f, 0.01f);
		AssertThat(bottom.Y).IsEqualApprox(-tall.Span * 0.5f, 0.01f);
		AssertThat(top.Height).IsEqualApprox(32f, 0.01f);
		AssertThat(band.Height).IsEqualApprox(256f * tall.Span / 157f, 0.01f);
		AssertThat(band.Width).IsEqualApprox(1024f, 0.01f);
	}

	/// <summary>
	/// The box keeps inside the screen at 16:9, 21:9 and 4:3 and in a side-by-side half: never wider
	/// than the seat less its margins, the text column and prompt slots inside the box.
	/// </summary>
	[TestCase]
	public void TheBoxStaysInsideEverySeat()
	{
		foreach (float seatWidth in new[] { 1280f, 1680f, 960f, 640f, 480f })
		{
			Fable3BoxFrame.Fit fit = Fable3BoxFrame.FitFor(Fable3BoxFrame.Kind.Message, 60f, 22f, 2, 25f, seatWidth, 720f);
			AssertThat(fit.Width <= System.Math.Min(1024f, seatWidth - (2f * Fable3BoxFrame.Margin)) + 0.01f).IsTrue();
			AssertThat(fit.Column <= fit.Width - (2f * Fable3BoxFrame.Inset) + 0.01f).IsTrue();
			AssertThat(fit.SlotX <= (fit.Width * 0.5f) - Fable3BoxFrame.Inset + 0.01f).IsTrue();
			foreach (Fable3BoxFrame.Placed piece in Fable3BoxFrame.Place(fit))
			{
				AssertThat(System.Math.Abs(piece.X) + (piece.Width * 0.5f) <= (fit.Width * 0.5f) + 0.01f).IsTrue();
			}
		}

		AssertThat(Fable3BoxFrame.FitFor(Fable3BoxFrame.Kind.Message, 60f, 0f, 1, 25f, 1680f, 720f).Width).IsEqual(1024f);
		AssertThat(Fable3BoxFrame.FitFor(Fable3BoxFrame.Kind.Message, 60f, 0f, 1, 25f, 1280f, 720f).Column).IsEqualApprox(0.545f * 1280f, 0.01f);
	}

	/// <summary>
	/// The text column and the prompts' orbs narrow with the art (run2 `a11_43_box.jpg`: at 4:3 the art was drawn
	/// 912/1024 of its size and the column was not, so the body ran past both ends and A's orb sat on the border).
	/// At 16:9 and wider they are the authored 0.545 × 1280 and ±320.
	/// </summary>
	[TestCase]
	public void TheColumnAndTheOrbsNarrowWithTheArt()
	{
		foreach (float seatWidth in new[] { 1280f, 1680f, 2370f })
		{
			(float width, float column, float slot) = Fable3BoxFrame.Across(seatWidth);
			AssertThat(width).IsEqual(Fable3BoxFrame.AuthoredWidth);
			AssertThat(column).IsEqualApprox(Fable3BoxFrame.Column, 0.01f);
			AssertThat(slot).IsEqualApprox(Fable3BoxFrame.SlotX, 0.01f);
		}

		// 1400x1050: the seat is 960 units wide, the box 912.
		(float narrow, float narrowColumn, float narrowSlot) = Fable3BoxFrame.Across(960f);
		AssertThat(narrow).IsEqualApprox(912f, 0.01f);
		AssertThat(narrowColumn / narrow).IsEqualApprox(Fable3BoxFrame.Column / Fable3BoxFrame.AuthoredWidth, 0.0001f);
		AssertThat(narrowSlot / narrow).IsEqualApprox(Fable3BoxFrame.SlotX / Fable3BoxFrame.AuthoredWidth, 0.0001f);
		AssertThat(narrowColumn < 0.7f * narrow).IsTrue();

		Fable3BoxFrame.Fit fit = Fable3BoxFrame.FitFor(Fable3BoxFrame.Kind.Question, 40f, 0f, 1, 25f, 960f, 720f);
		AssertThat(fit.Column).IsEqualApprox(narrowColumn, 0.01f);
		AssertThat(fit.SlotX).IsEqualApprox(narrowSlot, 0.01f);
	}

	/// <summary>A text the tallest band the seat holds cannot hold is drawn smaller, down to the floor, and the band, title and prompts stay in the seat.</summary>
	[TestCase]
	public void AnOverlongTextIsDrawnSmallerInsideTheSeat()
	{
		const float seatHeight = 480f;
		const float title = 22f;
		Fable3BoxFrame.Fit fit = Fable3BoxFrame.FitFor(Fable3BoxFrame.Kind.Message, 600f, title, 1, 25f, 1280f, seatHeight);
		float above = Fable3BoxFrame.TitleRise + title;
		AssertThat((fit.Span * 0.5f) + above <= (seatHeight * 0.5f) - Fable3BoxFrame.Margin + 0.01f).IsTrue();
		AssertThat(fit.TextScale < 1f).IsTrue();
		AssertThat(fit.TextScale >= Fable3BoxFrame.MinTextScale).IsTrue();
		AssertThat(fit.Size).IsEqual(Fable3BoxFrame.MessageLarge);
	}

	/// <summary>querybox's buttons: A left and B right on the first row, X under A, Y on B's place; an unused first row closes up.</summary>
	[TestCase]
	public void PromptsStandWhereTheDocumentsStandTheirButtons()
	{
		string[] question = { "A", "B", "X" };
		AssertThat(Fable3BoxFrame.Slot("A", question)).IsEqual((false, 0));
		AssertThat(Fable3BoxFrame.Slot("B", question)).IsEqual((true, 0));
		AssertThat(Fable3BoxFrame.Slot("X", question)).IsEqual((false, 1));
		AssertThat(Fable3BoxFrame.Rows(question)).IsEqual(2);

		string[] card = { "A", "Y" };
		AssertThat(Fable3BoxFrame.Slot("Y", card)).IsEqual((true, 0));
		AssertThat(Fable3BoxFrame.Rows(card)).IsEqual(1);
		AssertThat(Fable3BoxFrame.Slot("Y", new[] { "A", "B", "Y" })).IsEqual((true, 1));

		AssertThat(Fable3BoxFrame.Slot("X", new[] { "X" })).IsEqual((false, 0));
		AssertThat(Fable3BoxFrame.Rows(new[] { "B" })).IsEqual(1);
		AssertThat(Fable3BoxFrame.Rows(System.Array.Empty<string>())).IsEqual(0);
	}

	/// <summary>
	/// The small size's top gradient is the bottom one's texture turned half a revolution (rotation.z 3.14 in
	/// querybox.bgf, messageboxmulti.bgf and options.bgf's QueryBox), so its glow meets the top line; no other
	/// piece is turned, and the turn reaches the placed piece.
	/// </summary>
	[TestCase]
	public void TheTopGradientIsTurnedOntoTheTopLine()
	{
		foreach (Fable3BoxFrame.Size size in new[] { Fable3BoxFrame.Query, Fable3BoxFrame.MessageSmall })
		{
			Fable3BoxFrame.Piece[] turned = size.Pieces.Where(piece => piece.Turned).ToArray();
			AssertThat(turned.Length).IsEqual(1);
			AssertThat(turned[0].Anchor).IsEqual(Fable3BoxFrame.Anchor.Top);
			AssertThat(turned[0].Art).IsEqual(Art + "middleelements/options/bottomline2_gradient.tex");
			AssertThat(turned[0].Y).IsEqualApprox(131f, 0.01f);
			Fable3BoxFrame.Placed placed = Fable3BoxFrame.Place(Fable3BoxFrame.FitFor(Fable3BoxFrame.Kind.Question, 40f, 0f, 1, 25f, 1280f, 720f))
				.Single(piece => piece.Turned);
			AssertThat(placed.Y).IsEqualApprox((157f * 0.5f) + (131f - 82f), 0.01f);
		}

		AssertThat(Fable3BoxFrame.MessageMedium.Pieces.Any(piece => piece.Turned)).IsFalse();
		AssertThat(Fable3BoxFrame.MessageLarge.Pieces.Any(piece => piece.Turned)).IsFalse();
	}

	/// <summary>A whole window and a side-by-side half draw at the window's scale; a stacked half no smaller than three quarters of it.</summary>
	[TestCase]
	public void ASeatedBoxKeepsItsTextLegible()
	{
		AssertThat(Fable3BoxFrame.SeatScale(1080f, 1080f)).IsEqualApprox(1.5f, 0.0001f);
		AssertThat(Fable3BoxFrame.SeatScale(540f, 1080f)).IsEqualApprox(1.125f, 0.0001f);
		AssertThat(Fable3BoxFrame.SeatScale(1440f, 1440f)).IsEqualApprox(2f, 0.0001f);
	}
}
