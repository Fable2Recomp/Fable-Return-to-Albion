namespace Refii.Titles.Fable3;

using System.Collections.Generic;
using Refii.Ui;

/// <summary>
/// FABLE 3'S BOX ART, as its own queued boxes wear it: the black band between two gold lines of
/// `querybox.bgf` and `messageboxmulti.bgf`, every piece read in place from the player's banks by the
/// path the documents' `.fac` records name (<see cref="Fable3Art"/>). Pure arithmetic in canvas units
/// (720 high, y up, about the band's centre); <see cref="Fable3Boxes"/> draws what it places.
/// </summary>
/// <remarks>
/// <para>WHAT THE DOCUMENTS AUTHOR. Both draw a box as one group of quads, all 1024 wide on the
/// screen's centre line: `BlackBox` (the band, its glow and a highlight sheen), `TopLine` and
/// `BottomLine` (each a gold line, its shadow and a gradient glow). `querybox.bgf` holds one size,
/// `MessageBoxes.Small1`; `messageboxmulti.bgf` holds three under `paper` — `Small1` (lines at +82 /
/// −75, the band 256 tall), `Medium1` (+115 / −122, 512) and `Large1` (+205 / −190, 1024). The
/// question's text (`QueryBox.Title`, fertigo 18, 239/202/111, halign 1) stands 8 above the top line;
/// its body (`.Text`, 16, white, halign 1, box 0.545 of 1280) on the band's middle; the prompts
/// (`Buttons` at y −81, labels −2) 8 under the bottom line, A's orb at x −320 with its label to the
/// right, B's at +320 with its label to the left, X under A, Y on B's place (querybox.bgf / .fac).</para>
/// <para>THE LAYOUT IS OURS. The documents' sizes are fixed; a box's text is not. One rule fits every
/// box, the shared host box rule (<see cref="Engine_UiHostBoxLayout.For"/>): the band between the
/// lines grows with its text from the authored size up to what the seat holds with its margins; the
/// lines and their glows move with the band's edges, the band's own quads stretch with it, and every
/// piece narrows with a seat narrower than the authored 1024 — the text column and the prompts' orbs with
/// it, so they keep their authored place inside the art (<see cref="Across"/>). A text the tallest band cannot hold is
/// drawn smaller, never under <see cref="MinTextScale"/>. A question takes querybox's one size; every
/// other box takes the smallest of messageboxmulti's three that holds its text.</para>
/// <para>DRAWN BACK TO FRONT as the documents' depths stack them (`Small1` of both: `BlackBox3` z 1, its
/// glow 0.5, the sheen 0, the bottom gradient 0, its shadow −1, its line −2, the top line group at −2
/// over its gradient −1, shadow −1.5, line −2; `Medium1` / `Large1`: band 0.25, glow 0.2, sheen and
/// bottom gradient 0, shadow −1, line −2, the top group at −2 over gradient 0, shadow −1, line −2):
/// band, glow, sheen, gradients, shadows, lines.</para>
/// </remarks>
public static class Fable3BoxFrame
{
	/// <summary>Which art a box asks for: querybox's question, or messageboxmulti's message.</summary>
	public enum Kind
	{
		Message,
		Question,
	}

	/// <summary>What a piece moves with: the band (stretched with it), its top line, or its bottom line.</summary>
	public enum Anchor
	{
		Band,
		Top,
		Bottom,
	}

	/// <summary>
	/// One quad as authored: its texture, anchor, centre (canvas, y up) and size, its opacity, and whether
	/// it is turned half a revolution about its centre (`rotation.z` 3.14).
	/// </summary>
	public readonly record struct Piece(string Art, Anchor Anchor, float X, float Y, float Width, float Height, float Opacity,
		bool Turned = false);

	/// <summary>One authored size: its document and group, its lines' y, and its pieces back to front.</summary>
	public sealed record Size(string Document, string Group, float TopLine, float BottomLine, Piece[] Pieces)
	{
		/// <summary>The band's height between its lines, as authored.</summary>
		public float Span => TopLine - BottomLine;

		/// <summary>The band's middle, as authored.</summary>
		public float Middle => (TopLine + BottomLine) * 0.5f;
	}

	/// <summary>A piece where it is drawn: centre (canvas, y up, about the band's middle), size, opacity and half turn.</summary>
	public readonly record struct Placed(string Art, float X, float Y, float Width, float Height, float Opacity, bool Turned);

	/// <summary>A box's fit: its size, width, band height, text column, text scale and prompt slot.</summary>
	public readonly record struct Fit(Size Size, float Width, float Span, float Column, float TextScale, float SlotX);

	public const float AuthoredWidth = 1024f;

	/// <summary>`QueryBox.Text` / `paper.MessageText1` box width: 0.545 of the 1280 canvas.</summary>
	public const float Column = 0.545f * 1280f;

	/// <summary>The title's middle above the top line (`QueryBox.Title` y 90, the line at 82).</summary>
	public const float TitleRise = 8f;

	/// <summary>The first prompt row's middle under the bottom line (`Buttons` −81 + label −2, the line at −75).</summary>
	public const float PromptDrop = 8f;

	/// <summary>A second prompt row's distance under the first (`X_Button` y −25).</summary>
	public const float PromptPitch = 25f;

	/// <summary>The prompts' orbs off the centre line (`A_Button` −390 / `B_Button` +250 under `Buttons` +70).</summary>
	public const float SlotX = 320f;

	/// <summary>The space kept between the band's lines and its text.</summary>
	public const float TextPad = 24f;

	/// <summary>The space kept between a box and its seat's edges.</summary>
	public const float Margin = 24f;

	/// <summary>The space kept between the text column or a prompt and the box's ends.</summary>
	public const float Inset = 48f;

	/// <summary>The smallest a text that overflows the tallest band is drawn, against its authored size.</summary>
	public const float MinTextScale = 0.7f;

	/// <summary>The title's point size over the body's (fertigo 18 over 16).</summary>
	public const float TitleScale = 18f / 16f;

	/// <summary>`QueryBox.Title`'s colour, 239/202/111.</summary>
	public static readonly (float R, float G, float B) TitleColour = (239f / 255f, 202f / 255f, 111f / 255f);

	private const string Options = "art/gui_memmount/hudassests/version4/middleelements/options/";
	private const string Updates = "art/gui_memmount/hudassests/version4/newtextureupdates/";

	/// <summary>
	/// The menu rows' cursor, as every box document authors its `Selection` (<see cref="Fable3ListCursor"/>):
	/// `SelectionBar_Background` at 50 and `SelectionBar_Lines`, 1024 × 64 on the row's line for 16-point rows.
	/// </summary>
	public static readonly Piece[] Cursor =
	{
		new(Options + "selectionbar_background.tex", Anchor.Band, 0f, 0f, 1024f, 64f, 0.5f),
		new(Options + "selectionbar_lines.tex", Anchor.Band, 0f, 0f, 1024f, 64f, 1f),
	};

	/// <summary>querybox.bgf `MessageBoxes.Small1`, the question's one size.</summary>
	public static readonly Size Query = new("querybox", "MessageBoxes.Small1", 82f, -75f, SmallPieces(0.6f));

	/// <summary>messageboxmulti.bgf `paper.Small1`.</summary>
	public static readonly Size MessageSmall = new("messageboxmulti", "paper.Small1", 82f, -75f, SmallPieces(0.4f));

	/// <summary>messageboxmulti.bgf `paper.Medium1`.</summary>
	public static readonly Size MessageMedium = new("messageboxmulti", "paper.Medium1", 115f, -122f, new Piece[]
	{
		new(Options + "blackbox2.tex", Anchor.Band, 0f, 0f, 1024f, 512f, 0.6f),
		new(Options + "blackbox2_glow.tex", Anchor.Band, 0f, 0f, 1024f, 512f, 0.4f),
		new(Options + "blackbox2_highlight.tex", Anchor.Top, -95f, 112f, 512f, 256f, 1f),
		new(Options + "bottomline2_gradient.tex", Anchor.Bottom, 0f, -185f, 1024f, 128f, 0.4f),
		new(Options + "topline_gradient.tex", Anchor.Top, 0f, 177f, 1024f, 128f, 0.5f),
		new(Options + "bottomline_shadow.tex", Anchor.Bottom, 0f, -122f, 1024f, 32f, 1f),
		new(Options + "topline_shadow.tex", Anchor.Top, 0f, 115f, 1024f, 32f, 1f),
		new(Options + "bottomline_line.tex", Anchor.Bottom, 0f, -122f, 1024f, 32f, 1f),
		new(Options + "topline_line.tex", Anchor.Top, 0f, 115f, 1024f, 32f, 1f),
	});

	/// <summary>messageboxmulti.bgf `paper.Large1`.</summary>
	public static readonly Size MessageLarge = new("messageboxmulti", "paper.Large1", 205f, -190f, new Piece[]
	{
		new(Options + "blackbox.tex", Anchor.Band, 0f, 0f, 1024f, 1024f, 0.6f),
		new(Options + "blackbox_glow.tex", Anchor.Band, 0f, 0f, 1024f, 1024f, 0.4f),
		new(Options + "blackbox_highlight.tex", Anchor.Top, -94f, 200f, 512f, 256f, 1f),
		new(Options + "bottomline_gradient.tex", Anchor.Bottom, 0f, -253f, 1024f, 128f, 0.5f),
		new(Options + "topline_gradient.tex", Anchor.Top, 0f, 267f, 1024f, 128f, 0.4f),
		new(Options + "bottomline_shadow.tex", Anchor.Bottom, 0f, -190f, 1024f, 32f, 1f),
		new(Options + "topline_shadow.tex", Anchor.Top, 0f, 205f, 1024f, 32f, 1f),
		new(Options + "bottomline_line.tex", Anchor.Bottom, 0f, -190f, 1024f, 32f, 1f),
		new(Options + "topline_line.tex", Anchor.Top, 0f, 205f, 1024f, 32f, 1f),
	});

	/// <summary>messageboxmulti's sizes, smallest first.</summary>
	public static readonly Size[] MessageSizes = { MessageSmall, MessageMedium, MessageLarge };

	/// <summary>
	/// `Small1` of either document: the two differ only in their gradients' opacity (querybox 60,
	/// messageboxmulti 40). The top line's gradient is the bottom line's texture turned half a revolution
	/// (`TopLine.BottomLine2_Gradient` rotation.z 3.14 in querybox.bgf, messageboxmulti.bgf and
	/// options.bgf's `QueryBox`), so its glow stands on the top line and fades upward.
	/// </summary>
	private static Piece[] SmallPieces(float gradient) => new Piece[]
	{
		new(Options + "blackbox3.tex", Anchor.Band, 0f, 0f, 1024f, 256f, 0.6f),
		new(Options + "blackbox3_glow.tex", Anchor.Band, 0f, 0f, 1024f, 256f, 0.6f),
		new(Options + "blackbox3_highlight.tex", Anchor.Top, -97f, 51f, 512f, 256f, 1f),
		new(Options + "bottomline2_gradient.tex", Anchor.Bottom, 0f, -125f, 1024f, 128f, gradient),
		new(Options + "bottomline2_gradient.tex", Anchor.Top, 0f, 131f, 1024f, 128f, gradient, Turned: true),
		new(Options + "bottomline_shadow.tex", Anchor.Bottom, 0f, -62f, 1024f, 32f, 1f),
		new(Options + "topline_shadow.tex", Anchor.Top, 0f, 69f, 1024f, 32f, 1f),
		new(Updates + "new_long_bottomline_line.tex", Anchor.Bottom, 0f, -75f, 1024f, 32f, 1f),
		new(Updates + "new_long_topline_line.tex", Anchor.Top, 0f, 82f, 1024f, 32f, 1f),
	};

	/// <summary>The size a <paramref name="kind"/> box takes for a band <paramref name="span"/> tall: the question's one, else the smallest message size that holds it (the largest past them all).</summary>
	public static Size SizeFor(Kind kind, float span)
	{
		if (kind == Kind.Question)
		{
			return Query;
		}

		foreach (Size size in MessageSizes)
		{
			if (size.Span >= span)
			{
				return size;
			}
		}

		return MessageLarge;
	}

	/// <summary>
	/// A box's width, its text column and its prompts' orbs off the centre line, in a seat <paramref name="seatWidth"/>
	/// canvas units wide. The art is drawn <c>width / 1024</c> of its authored size, so the column and the orbs are
	/// too: the column stays inside the band's visible art (`BlackBox3` shows about 0.7 of its 1024) at any aspect.
	/// </summary>
	public static (float Width, float Column, float SlotX) Across(float seatWidth)
	{
		float width = System.Math.Max(System.Math.Min(AuthoredWidth, seatWidth - (2f * Margin)), 2f * Inset);
		float across = width / AuthoredWidth;
		return (width, System.Math.Min(Column * across, width - (2f * Inset)), System.Math.Min(SlotX * across, (width * 0.5f) - Inset));
	}

	/// <summary>
	/// The fit of a <paramref name="kind"/> box whose band holds <paramref name="textHeight"/> units of
	/// text, with a title <paramref name="titleHeight"/> tall above it and <paramref name="promptRows"/>
	/// rows of prompts <paramref name="rowPitch"/> apart under it, in a seat <paramref name="seatWidth"/> ×
	/// <paramref name="seatHeight"/> canvas units, the band centred in the seat.
	/// </summary>
	public static Fit FitFor(Kind kind, float textHeight, float titleHeight, int promptRows, float rowPitch, float seatWidth,
		float seatHeight)
	{
		(float width, float column, float slot) = Across(seatWidth);
		float above = titleHeight > 0f ? TitleRise + titleHeight : 0f;
		float below = promptRows > 0 ? PromptDrop + (promptRows * System.Math.Max(rowPitch, PromptPitch)) : 0f;
		float maxSpan = seatHeight - (2f * Margin) - (2f * System.Math.Max(above, below));
		Size size = SizeFor(kind, textHeight + (2f * TextPad));
		Engine_UiHostBoxLayout.Fit fit = Engine_UiHostBoxLayout.For(textHeight, size.Span, maxSpan, TextPad, TextPad);
		float textScale = fit.Scrolls && textHeight > 0f ? System.Math.Max(MinTextScale, fit.TextWindow / textHeight) : 1f;
		return new Fit(size, width, fit.PaperHeight, column, textScale, slot);
	}

	/// <summary>
	/// Window pixels per canvas unit for a box in a seat <paramref name="seatHeight"/> pixels tall of a
	/// window <paramref name="windowHeight"/> tall: the seat's own 720-unit canvas, never under
	/// <see cref="SeatTextFloor"/> of the whole window's, so a stacked half keeps its text legible.
	/// </summary>
	public static float SeatScale(float seatHeight, float windowHeight) =>
		System.Math.Max(seatHeight, windowHeight * SeatTextFloor) / ReferenceHeight;

	/// <summary>The canvas's height in units.</summary>
	public const float ReferenceHeight = 720f;

	/// <summary>The least of the whole window's scale a seated box is drawn at.</summary>
	public const float SeatTextFloor = 0.75f;

	/// <summary>Every piece of <paramref name="fit"/>'s size where it is drawn, back to front.</summary>
	public static List<Placed> Place(Fit fit)
	{
		Size size = fit.Size;
		float across = fit.Width / AuthoredWidth;
		float stretch = size.Span > 0f ? fit.Span / size.Span : 1f;
		float half = fit.Span * 0.5f;
		var placed = new List<Placed>(size.Pieces.Length);
		foreach (Piece piece in size.Pieces)
		{
			(float y, float height) = piece.Anchor switch
			{
				Anchor.Top => (half + (piece.Y - size.TopLine), piece.Height),
				Anchor.Bottom => (-half + (piece.Y - size.BottomLine), piece.Height),
				_ => ((piece.Y - size.Middle) * stretch, piece.Height * stretch),
			};
			placed.Add(new Placed(piece.Art, piece.X * across, y, piece.Width * across, height, piece.Opacity, piece.Turned));
		}

		return placed;
	}

	/// <summary>
	/// Where a prompt for <paramref name="button"/> stands among <paramref name="buttons"/>, as the
	/// documents place them: A left and B right on the first row, X under A, Y on B's place (under B
	/// when both show); a row no prompt uses is closed up. Right is the label's end at the orb.
	/// </summary>
	public static (bool Right, int Row) Slot(string button, IReadOnlyCollection<string> buttons)
	{
		bool b = Contains(buttons, "B");
		bool firstRowUsed = Contains(buttons, "A") || b || Contains(buttons, "Y");
		(bool right, int row) = button switch
		{
			"B" => (true, 0),
			"X" => (false, 1),
			"Y" => (true, b ? 1 : 0),
			_ => (false, 0),
		};
		return (right, firstRowUsed ? row : row - 1);
	}

	/// <summary>How many prompt rows <paramref name="buttons"/> take.</summary>
	public static int Rows(IReadOnlyCollection<string> buttons)
	{
		int rows = 0;
		foreach (string button in buttons)
		{
			rows = System.Math.Max(rows, Slot(button, buttons).Row + 1);
		}

		return rows;
	}

	private static bool Contains(IReadOnlyCollection<string> buttons, string button)
	{
		foreach (string each in buttons)
		{
			if (each == button)
			{
				return true;
			}
		}

		return false;
	}

	/// <summary>Every texture a size asks for, each once.</summary>
	public static IEnumerable<string> ArtOf(Size size)
	{
		var seen = new HashSet<string>();
		foreach (Piece piece in size.Pieces)
		{
			if (seen.Add(piece.Art))
			{
				yield return piece.Art;
			}
		}
	}
}
