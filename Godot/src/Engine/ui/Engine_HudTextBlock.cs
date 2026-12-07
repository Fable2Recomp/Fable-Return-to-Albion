using System.Collections.Generic;
using System.Text;
using Godot;

namespace Refii.Ui;

/// <summary>
/// A HUD TEXT BOX LAID BY GODOT: the guest states the DATA — the text of each item on screen now, when it shows and how
/// long — and Godot lays it out. One rule for every such box (<see cref="Rule"/>): the subtitle line
/// (<see cref="Subtitle"/>) and the corner box's counters (<see cref="Corner"/>, the job and trade readouts).
/// <para>
/// WHY THE GUEST'S OWN LAYOUT CANNOT STAND. Every one of these is a text group the guest fits to an expandable box
/// (`sub_823FCEB0` → `sub_823FC510`): each item is wrapped at the box's MAX width (`sub_823FCAD8`, the rect
/// `{0, 0, max}` taken from r8 at 0x823fcae8), the box's size is the text's, clamped to its calibrated min..max, its
/// meters are set from that size (`sub_823FE638`) and its lines are stacked from the top down (`sub_823FC8F0`, `y -=` each
/// line's height, 0x823fcabc). The min and max are the box's calibration, `sub_8218C9C0`: both meters to 100, 500 ms,
/// 100 × the scale product up the element chain (`sub_82425850`) → max; meters to 0 → min. In our runtime that read is
/// answered by the headless presentation's record of each element (`StatedRecord`, core/headless_presentation.cpp: the
/// file's AUTHORED value, or one the guest stored), where no meter track plays, so max = min = the authored chain:
/// Subtitles 174.3 × 90 (the 360: 174.3..827.9 × 90..150), Corner 150 × 100 (the 360: 150..400 × 30..200). So the
/// guest wraps at the authored width, its fit never sets the meters (`if (max != min)` 0x823fe674 / 0x823fe6d0), and
/// its box keeps the authored height while its lines go on down past it — off the bottom of the screen for the corner
/// box, whose box stands on its bottom edge.
/// </para>
/// <para>
/// THE LAYOUT IS OURS (the .bgf is an asset source): each item's text has the guest's wrap breaks joined back
/// (<see cref="Reflow"/>), the block takes a measure by its rule (<see cref="Lay"/>) and is wrapped in the game's font
/// at it, and stands at its rule's corner of the view (<see cref="Place"/>), growing up (and left, at a right corner)
/// from a fixed margin, so it never leaves the screen and never cuts text.
/// </para>
/// </summary>
public static class Engine_HudTextBlock
{
	/// <summary>Where a block stands: the bottom centre of its view, or its bottom right corner.</summary>
	public enum Anchor
	{
		BottomCentre,
		BottomRight,
	}

	/// <summary>
	/// ONE BOX'S RULE. <paramref name="PreferredEms"/>: the measure tried first, in ems of the point size;
	/// <paramref name="RowsPerItem"/>: the rows each item may take before the block widens (the subtitle's one page three
	/// rows; a counter one, its label and value kept together); <paramref name="WidestEms"/> and
	/// <paramref name="WidestOfView"/>: the widest measure before rows are added; <paramref name="OnceForTheWindow"/>: drawn
	/// once on the whole window (a split screen too) rather than in its player's view.
	/// </summary>
	public sealed record Rule(
		string Name, Anchor At, float PreferredEms, int RowsPerItem, float WidestEms, float WidestOfView, bool OnceForTheWindow);

	/// <summary>
	/// The subtitle line: one page at 46 em (the 360's 827.9-unit box at 18 pt) in up to three rows, the guest's page
	/// (`cmpwi r31,3` TU1 0x827E88A8: every third line ends a page), widened up to 64 em or 90% of the window to keep
	/// three, bottom centre of the WINDOW (the guest's one subtitler for the screen, 0x82293b48).
	/// </summary>
	public static readonly Rule Subtitle = new("subtitle", Anchor.BottomCentre, 46f, 3, 64f, SafeWidth, true);

	/// <summary>
	/// The corner box (CHUDCornerCounter: the job readouts, a trade item's info): each counter on one row, label and value
	/// together, as narrow as the longest counter, up to 36 em or 45% of the view; bottom right of its view.
	/// </summary>
	public static readonly Rule Corner = new("corner", Anchor.BottomRight, 6f, 1, 36f, 0.45f, false);

	/// <summary>The part of the view's width any block may span (title safe).</summary>
	public const float SafeWidth = 0.9f;

	/// <summary>The part of the view's height a block may stand up to; taller at its widest takes the safe width.</summary>
	public const float SafeHeight = 0.4f;

	/// <summary>A block's bottom above the view's bottom edge, of the view's height (title safe).</summary>
	public const float BottomMargin = 0.06f;

	/// <summary>A right-corner block's right edge inside the view's right edge, of the view's height (title safe).</summary>
	public const float SideMargin = 0.06f;

	/// <summary>
	/// THE GUEST'S ROWS JOINED BACK INTO ITS TEXT. The wrap inserts its breaks: each row is the text from one row start
	/// to the next (`sub_82B3F698(&amp;v59, a3, (v30 - a3) >> 1)`, 0x82b71924), so a row broken at a space keeps that
	/// space, and a `\n` is appended after it (`sub_82B3EF20(a1, word_820ADF4C)`, 0x82b71aa0). The break search
	/// (`sub_82B907B8`) breaks after a space (tab, CR, space, U+3000, 0x82b90998), at a character its own class allows
	/// (`sub_82B90650`: CJK text, which has no spaces) or, with neither, mid-word. So a `\n` after white space is a
	/// wrap break and goes (its space stays), as does one between two CJK characters; any other `\n` is kept as a line
	/// break — an authored `&lt;br&gt;` (replaced by `\n` before the wrap, 0x827e877c) or a word wider than the box,
	/// which our measure is wider than anyway. Runs of white space collapse to one space; the ends are trimmed.
	/// </summary>
	public static string Reflow(string page)
	{
		if (string.IsNullOrEmpty(page))
		{
			return string.Empty;
		}

		var text = new StringBuilder(page.Length);
		for (int i = 0; i < page.Length; i++)
		{
			char c = page[i];
			if (c == '\r')
			{
				continue;
			}

			if (c == '\n')
			{
				char before = text.Length > 0 ? text[^1] : ' ';
				char after = NextVisible(page, i + 1);
				bool wrapped = IsSpace(before) || (IsWide(before) && IsWide(after));
				if (!wrapped && text.Length > 0 && after != '\0')
				{
					TrimEndSpaces(text);
					text.Append('\n');
				}

				continue;
			}

			if (IsSpace(c))
			{
				if (text.Length == 0 || IsSpace(text[^1]) || text[^1] == '\n')
				{
					continue;
				}

				text.Append(' ');
				continue;
			}

			text.Append(c);
		}

		TrimEndSpaces(text);
		return text.ToString();
	}

	/// <summary>One laid block: the measure it wraps at, its rows, and its widest row and height (point-size units).</summary>
	public readonly record struct Laid(float WrapWidth, int Rows, float Width, float Height);

	/// <summary>
	/// THE MEASURE for <paramref name="items"/> items under <paramref name="rule"/>: its preferred measure; if the items
	/// take more than <see cref="Rule.RowsPerItem"/> rows each there, the narrowest measure that does not, up to its
	/// widest (ems, or that part of the view, whichever is less); past that the rows grow — no text is ever cut. A block
	/// that would stand taller than <see cref="SafeHeight"/> of the view even so takes the whole safe width.
	/// <paramref name="view"/> is the view's size in the units <paramref name="measure"/> answers in (a measure: the wrap
	/// width in; the rows, widest row and height of all the items wrapped at it out).
	/// </summary>
	public static Laid Lay(Vector2 view, float pointSize, int items, Rule rule,
		System.Func<float, (int Rows, float Width, float Height)> measure)
	{
		int allowed = System.Math.Max(items, 1) * System.Math.Max(rule.RowsPerItem, 1);
		float safe = Mathf.Max(view.X * SafeWidth, 1f);
		float widest = Mathf.Min(Mathf.Min(rule.WidestEms * pointSize, view.X * rule.WidestOfView), safe);
		float preferred = Mathf.Max(Mathf.Min(rule.PreferredEms * pointSize, widest), 1f);

		(int rows, float width, float height) = measure(preferred);
		if (rows <= allowed)
		{
			return new Laid(preferred, rows, width, height);
		}

		(int Rows, float Width, float Height) atWidest = measure(widest);
		if (atWidest.Rows > allowed)
		{
			if (atWidest.Height > view.Y * SafeHeight && safe > widest)
			{
				(int Rows, float Width, float Height) atSafe = measure(safe);
				return new Laid(safe, atSafe.Rows, atSafe.Width, atSafe.Height);
			}

			return new Laid(widest, atWidest.Rows, atWidest.Width, atWidest.Height);
		}

		// The narrowest measure in (preferred, widest] that keeps the rows: the rows only fall as the measure grows.
		float low = preferred, high = widest;
		(int Rows, float Width, float Height) best = atWidest;
		for (int step = 0; step < 12 && high - low > 1f; step++)
		{
			float mid = (low + high) * 0.5f;
			(int Rows, float Width, float Height) at = measure(mid);
			if (at.Rows <= allowed)
			{
				high = mid;
				best = at;
			}
			else
			{
				low = mid;
			}
		}

		return new Laid(Mathf.Ceil(high), best.Rows, best.Width, best.Height);
	}

	/// <summary>
	/// Where a block of <paramref name="size"/> (canvas units) stands on a view of canvas <paramref name="extent"/>
	/// (centre-origin, +Y up): its BOTTOM-LEFT corner. Bottom centre: on the view's centre line; bottom right: its right
	/// edge <see cref="SideMargin"/> of the height inside the right edge. Its bottom is <see cref="BottomMargin"/> of the
	/// height above the bottom edge; it grows up from there whatever else is on the HUD.
	/// </summary>
	public static Vector2 Place(Rule rule, Vector2 extent, Vector2 size)
	{
		float bottom = (-0.5f + BottomMargin) * extent.Y;
		float left = rule.At == Anchor.BottomRight
			? (0.5f * extent.X) - (SideMargin * extent.Y) - size.X
			: -0.5f * size.X;
		return new Vector2(left, bottom);
	}

	/// <summary>
	/// THE ITEMS IN THE GUEST'S ORDER: the text group's lines stand top to bottom in the order the guest stacks them
	/// (`sub_823FC8F0`: each line's position written below the one before, 0x823fcabc) — by their stated height,
	/// highest first; items the guest has not placed keep their given order after it.
	/// </summary>
	public static List<int> Order(IReadOnlyList<float?> statedY)
	{
		var order = new List<int>(statedY.Count);
		for (int i = 0; i < statedY.Count; i++)
		{
			order.Add(i);
		}

		order.Sort((a, b) =>
		{
			float ya = statedY[a] ?? float.NegativeInfinity, yb = statedY[b] ?? float.NegativeInfinity;
			int byHeight = yb.CompareTo(ya);
			return byHeight != 0 ? byHeight : a.CompareTo(b);
		});
		return order;
	}

	/// <summary>The space a piece raised past the block keeps from it, of the view's height.</summary>
	public const float ClearGap = 0.012f;

	/// <summary>
	/// HOW FAR A PIECE IS RAISED TO CLEAR THE BLOCK: <paramref name="span"/> (canvas, +Y up, Position its bottom-left)
	/// is moved straight up until its bottom stands <paramref name="gap"/> above <paramref name="block"/>'s top, when
	/// the two overlap where the piece stands; zero otherwise (edges only touching do not count), never down.
	/// </summary>
	public static float Lift(Rect2 span, Rect2 block, float gap)
	{
		bool meets = span.Position.X < block.End.X && block.Position.X < span.End.X &&
			span.Position.Y < block.End.Y && block.Position.Y < span.End.Y;
		return meets && block.Size.X > 0f && block.Size.Y > 0f ? Mathf.Max(block.End.Y + gap - span.Position.Y, 0f) : 0f;
	}

	/// <summary>One frame of a raise easing toward <paramref name="target"/> at <paramref name="rate"/> per second; within half a unit it is there.</summary>
	public static float Ease(float now, float target, float delta, float rate)
	{
		float next = now + ((target - now) * (1f - Mathf.Exp(-rate * Mathf.Max(delta, 0f))));
		return Mathf.Abs(target - next) < 0.5f ? target : next;
	}

	private static bool IsSpace(char c) => c is ' ' or '\t' or '　';

	/// <summary>A character of a script written without spaces: CJK ideographs, kana, their punctuation and full-width forms.</summary>
	private static bool IsWide(char c) =>
		c is >= '⺀' and <= '鿿' or >= '豈' and <= '﫿' or >= '＀' and <= '￯';

	private static char NextVisible(string page, int from)
	{
		for (int i = from; i < page.Length; i++)
		{
			if (page[i] is not ('\r' or '\n') && !IsSpace(page[i]))
			{
				return page[i];
			}
		}

		return '\0';
	}

	private static void TrimEndSpaces(StringBuilder text)
	{
		while (text.Length > 0 && IsSpace(text[^1]))
		{
			text.Length--;
		}
	}
}
