using System.Text;
using Godot;

namespace Refii.Ui;

/// <summary>
/// THE SUBTITLE, LAID BY GODOT. The guest states the DATA: the line on screen now and how long it stays. Its subtitler
/// is ONE object for the whole screen (the GUI manager's +0x44, ticked at 0x82293b50), and it pages a line itself:
/// `sub_827E8560` wraps the formatted line ("Speaker: text") at its Subtitles box's width (`sub_82803138` 0x827e8814 →
/// `sub_82B71720`) and pushes every three rows as one page (0x827e8920), and the tick shows the pages in turn, each for
/// its own word count × the time per word, the last held 3 s more (`sub_827E81B8`, `sub_822BD498` 0x822bd6c8..0x822bd6f0).
/// The page text and that timing stand as the guest states them; nothing is cut, every page is shown.
/// <para>
/// THE LAYOUT IS OURS. The width the guest wraps at is its box's calibration: `sub_8218C9C0` sets both meters to 100,
/// waits 500 ms, and stores 100 × the scale product up the element chain (`sub_82425850`) — read in our runtime from the
/// headless presentation's record of each element (core/headless_presentation.cpp StatedRecord: the file's authored
/// value, or one the guest stored), where no meter track plays, so it answers the authored chain (174.3 units, about
/// 19 characters), not the 360's 827.9. The box is the old renderer's layout, which the .bgf no longer has a say in:
/// the rows are joined back into the page's text (<see cref="Reflow"/>) and wrapped here in the game's font, at a
/// reading measure (<see cref="Lay"/>), bottom centre of the WINDOW, growing upward from a fixed bottom margin
/// (<see cref="Bottom"/>).
/// </para>
/// </summary>
public static class Engine_HudSubtitleBlock
{
	/// <summary>The measure a subtitle wraps at first, in ems of its point size (22 em at 18 pt: 396 units, ~45 characters).</summary>
	public const float PreferredEms = 22f;

	/// <summary>The widest measure, in ems, before rows are added (36 em at 18 pt: 648 units).</summary>
	public const float WidestEms = 36f;

	/// <summary>The rows a page may take at the preferred measure before the block widens.</summary>
	public const int RowsBeforeWidening = 2;

	/// <summary>The part of the window's width a subtitle may span (title safe).</summary>
	public const float SafeWidth = 0.9f;

	/// <summary>The part of the window's height a subtitle may stand up to; taller at the widest measure takes the safe width.</summary>
	public const float SafeHeight = 0.4f;

	/// <summary>The block's bottom above the window's bottom edge, of the window's height (title safe).</summary>
	public const float BottomMargin = 0.06f;

	/// <summary>
	/// THE GUEST'S ROWS JOINED BACK INTO ITS PAGE. The wrap inserts its breaks: each row is the text from one row start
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

	/// <summary>One laid subtitle: the measure it wraps at, its rows, and its block's size (point-size units).</summary>
	public readonly record struct Laid(float WrapWidth, int Rows, float Width, float Height);

	/// <summary>
	/// THE MEASURE: <see cref="PreferredEms"/> of the point size; if that takes more than <see cref="RowsBeforeWidening"/>
	/// rows, the narrowest measure that does not, up to <see cref="WidestEms"/> or <see cref="SafeWidth"/> of the window,
	/// whichever is less; past that the rows grow — no text is ever cut. A block that would stand taller than
	/// <see cref="SafeHeight"/> of the window even so takes the whole safe width. <paramref name="window"/> is the window's
	/// size in the same units as <paramref name="measure"/> answers (a measure: the wrap width in, the rows, widest row
	/// and height of the wrapped text out).
	/// </summary>
	public static Laid Lay(Vector2 window, float pointSize, System.Func<float, (int Rows, float Width, float Height)> measure)
	{
		float safe = Mathf.Max(window.X * SafeWidth, 1f);
		float widest = Mathf.Min(WidestEms * pointSize, safe);
		float preferred = Mathf.Min(PreferredEms * pointSize, widest);

		(int rows, float width, float height) = measure(preferred);
		if (rows <= RowsBeforeWidening)
		{
			return new Laid(preferred, rows, width, height);
		}

		(int Rows, float Width, float Height) atWidest = measure(widest);
		if (atWidest.Rows > RowsBeforeWidening)
		{
			if (atWidest.Height > window.Y * SafeHeight && safe > widest)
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
			if (at.Rows <= RowsBeforeWidening)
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
	/// Where the block's BOTTOM CENTRE stands on a window of canvas <paramref name="extent"/> (centre-origin, +Y up): on
	/// its vertical centre line, <see cref="BottomMargin"/> of its height above the bottom edge. The block grows upward
	/// from there, whatever else is on the HUD.
	/// </summary>
	public static Vector2 Bottom(Vector2 extent) => new(0f, (-0.5f + BottomMargin) * extent.Y);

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
