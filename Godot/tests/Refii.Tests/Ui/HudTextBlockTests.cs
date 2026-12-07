namespace Refii.Tests.Ui;

using System;
using System.Collections.Generic;
using System.IO;
using GdUnit4;
using Godot;
using Refii.Ui;
using static GdUnit4.Assertions;

/// <summary>
/// THE TEXT BLOCKS (<see cref="Engine_HudTextBlock"/>), the subtitle's and the corner box's: the guest's page with its wrap breaks joined back
/// (its wrap inserts a `\n` after the row's own trailing space, `sub_82B71720` 0x82b71924 / 0x82b71aa0), wrapped at a
/// reading measure that widens before it adds rows and never cuts text, its bottom centre fixed above the window's
/// bottom edge. The measure is checked with a fixed-advance stand-in at 16:9, 21:9, 4:3 and a narrow window, and with
/// the game's own font on the int24 lines where the package is beside the tree. No Godot object is made.
/// </summary>
[TestSuite]
public sealed class HudTextBlockTests
{
	private const float Advance = 9f;
	private const float Line = 28f;

	/// <summary>A stand-in measure: every character <see cref="Advance"/> wide, rows broken at spaces (a longer word alone on its row).</summary>
	private static (int Rows, float Width, float Height) Stand(string text, float wrap)
	{
		int rows = 0;
		float widest = 0f;
		foreach (string paragraph in text.Split('\n'))
		{
			float row = 0f;
			rows++;
			foreach (string word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
			{
				float w = word.Length * Advance;
				float with = row == 0f ? w : row + Advance + w;
				if (row > 0f && with > wrap)
				{
					widest = Math.Max(widest, row);
					rows++;
					row = w;
				}
				else
				{
					row = with;
				}
			}

			widest = Math.Max(widest, row);
		}

		return (rows, widest, rows * Line);
	}

	private static readonly Vector2[] Windows =
	{
		Engine_HudLayout.CanvasExtent(new Vector2(2560f, 1440f)),
		Engine_HudLayout.CanvasExtent(new Vector2(3440f, 1440f)),
		Engine_HudLayout.CanvasExtent(new Vector2(1024f, 768f)),
	};

	[TestCase]
	public void TheGuestsWrapBreaksAreJoinedAndItsOwnBreaksKept()
	{
		// Rows broken at a space keep the space; the break goes.
		AssertThat(Engine_HudTextBlock.Reflow("Rose: But he must \nbe really lonely \nsince his wife and"))
			.IsEqual("Rose: But he must be really lonely since his wife and");
		AssertThat(Engine_HudTextBlock.Reflow("having roast duck \nthis time of year.\n")).IsEqual("having roast duck this time of year.");

		// CJK text has no spaces: a break between two of its characters goes too.
		AssertThat(Engine_HudTextBlock.Reflow("これは字幕\nのテストです")).IsEqual("これは字幕のテストです");

		// Any other break is the line's own (an authored <br>): kept, its trailing space dropped.
		AssertThat(Engine_HudTextBlock.Reflow("Hello. 　\nNo.")).IsEqual("Hello. No.");
		AssertThat(Engine_HudTextBlock.Reflow("Hello.\nNo.")).IsEqual("Hello.\nNo.");
		AssertThat(Engine_HudTextBlock.Reflow("  two  spaces  ")).IsEqual("two spaces");
		AssertThat(Engine_HudTextBlock.Reflow(string.Empty)).IsEqual(string.Empty);
	}

	[TestCase]
	public void AShortLineTakesThePreferredMeasureOnOneRow()
	{
		foreach (Vector2 window in Windows)
		{
			string text = "Arfur: Hello there, young one.";
			Engine_HudTextBlock.Laid laid = Engine_HudTextBlock.Lay(window, 18f, 1, Engine_HudTextBlock.Subtitle, w => Stand(text, w));
			AssertThat(laid.WrapWidth).IsEqual(Engine_HudTextBlock.Subtitle.PreferredEms * 18f);
			AssertThat(laid.Rows).IsEqual(1);
		}
	}

	[TestCase]
	public void AThreeRowPageKeepsThePreferredMeasure()
	{
		// 38 four-letter words of 9-unit characters (189 characters): 18 words a row at the preferred 828, three rows —
		// the guest's page.
		string text = string.Join(' ', System.Linq.Enumerable.Repeat("word", 38));
		foreach (Vector2 window in Windows)
		{
			Engine_HudTextBlock.Laid laid = Engine_HudTextBlock.Lay(window, 18f, 1, Engine_HudTextBlock.Subtitle, w => Stand(text, w));
			AssertThat(laid.Rows).IsEqual(3);
			AssertThat(laid.WrapWidth).IsEqual(Engine_HudTextBlock.Subtitle.PreferredEms * 18f);
		}
	}

	[TestCase]
	public void AFourRowPageWidensToThreeRowsBeforeAddingAny()
	{
		// 56 four-letter words of 9-unit characters (279 characters): 18 words a row at the preferred 828 (four rows),
		// 19 a row from 846 (three rows), inside the widest on every window (4:3: 864).
		string text = string.Join(' ', System.Linq.Enumerable.Repeat("word", 56));
		foreach (Vector2 window in Windows)
		{
			AssertThat(Stand(text, Engine_HudTextBlock.Subtitle.PreferredEms * 18f).Rows).IsGreater(3);
			Engine_HudTextBlock.Laid laid = Engine_HudTextBlock.Lay(window, 18f, 1, Engine_HudTextBlock.Subtitle, w => Stand(text, w));
			AssertThat(laid.Rows).IsLessEqual(3);
			AssertThat(laid.WrapWidth).IsGreater(Engine_HudTextBlock.Subtitle.PreferredEms * 18f);
			AssertThat(laid.WrapWidth).IsLessEqual(Engine_HudTextBlock.Subtitle.WidestEms * 18f);

			// The narrowest that does: a little less takes four rows again.
			AssertThat(Stand(text, laid.WrapWidth - 2f).Rows).IsGreater(3);
		}
	}

	[TestCase]
	public void AVeryLongPageAddsRowsAndLosesNothing()
	{
		string text = string.Join(' ', System.Linq.Enumerable.Repeat("lonely", 60));
		foreach (Vector2 window in Windows)
		{
			Engine_HudTextBlock.Laid laid = Engine_HudTextBlock.Lay(window, 18f, 1, Engine_HudTextBlock.Subtitle, w => Stand(text, w));
			AssertThat(laid.Rows).IsGreater(2);

			// Every character is on a row: no row is wider than the measure, so the rows hold the whole text.
			AssertThat(laid.Rows * laid.WrapWidth).IsGreaterEqual(text.Replace(" ", string.Empty).Length * Advance);
			AssertThat(laid.Rows).IsEqual(Stand(text, laid.WrapWidth).Rows);
			AssertThat(laid.WrapWidth).IsLessEqual(window.X * Engine_HudTextBlock.SafeWidth);
		}
	}

	[TestCase]
	public void ANarrowWindowKeepsTheBlockInsideItsSafeWidth()
	{
		var window = new Vector2(400f, 711f);
		string text = "Rose: If only we could do something for him, he must be really lonely since his wife";
		Engine_HudTextBlock.Laid laid = Engine_HudTextBlock.Lay(window, 18f, 1, Engine_HudTextBlock.Subtitle, w => Stand(text, w));
		AssertThat(laid.WrapWidth).IsLessEqual(400f * Engine_HudTextBlock.SafeWidth);
		AssertThat(laid.Width).IsLessEqual(400f * Engine_HudTextBlock.SafeWidth);
	}

	[TestCase]
	public void TheBlockStandsAtTheBottomCentreAboveTheEdge()
	{
		foreach (Vector2 window in Windows)
		{
			Vector2 bottom = Engine_HudTextBlock.Place(Engine_HudTextBlock.Subtitle, window, new Vector2(300f, 56f));
			AssertThat(bottom.X).IsEqual(-150f);
			AssertThat(bottom.Y).IsEqualApprox(-window.Y * 0.5f + window.Y * Engine_HudTextBlock.BottomMargin, 1e-3f);
			AssertThat(bottom.Y).IsGreater(-window.Y * 0.5f);
		}
	}

	/// <summary>
	/// The pieces that ride the subtitle (the LT look-at prompt): raised past the block, a gap beyond, only while they
	/// would meet it; never down; eased there. Canvas rectangles, +Y up, Position the bottom-left.
	/// </summary>
	[TestCase]
	public void ARiderClearsTheBlockOnlyWhereItMeetsIt()
	{
		var block = new Rect2(-200f, -322f, 400f, 74f);
		var prompt = new Rect2(-35f, -334f, 64f, 64f);
		float lift = Engine_HudTextBlock.Lift(prompt, block, 8f);
		AssertThat(prompt.Position.Y + lift).IsEqualApprox(block.End.Y + 8f, 1e-3f);

		AssertThat(Engine_HudTextBlock.Lift(new Rect2(400f, -334f, 64f, 64f), block, 8f)).IsEqual(0f);
		AssertThat(Engine_HudTextBlock.Lift(new Rect2(-35f, -248f, 64f, 64f), block, 8f)).IsEqual(0f);
		AssertThat(Engine_HudTextBlock.Lift(prompt, new Rect2(), 8f)).IsEqual(0f);

		float now = 0f;
		float first = Engine_HudTextBlock.Ease(now, lift, 1f / 60f, 12f);
		AssertThat(first).IsGreater(0f);
		AssertThat(first).IsLess(lift);
		for (int frame = 0; frame < 60; frame++)
		{
			now = Engine_HudTextBlock.Ease(now, lift, 1f / 60f, 12f);
		}

		AssertThat(now).IsEqual(lift);
	}

	/// <summary>
	/// The subtitle line is the WINDOW'S (one subtitler for the screen, 0x82293b48): Fable 2 lays it once instead of
	/// each half showing a copy, and the look-at prompt rides it; Fable 3 lays its subtitles its own way.
	/// </summary>
	[TestCase]
	public void FableTwosSubtitleIsTheWindowsAndThePromptRidesIt()
	{
		static Engine_HudLayout.Piece Piece(string id) => new(id, string.Empty, new Engine_HudLayout.Anchor(0.5f, 1f), Vector2.Zero);
		Refii.Titles.Fable2.Fable2HudLayout f2 = Refii.Titles.Fable2.Fable2HudLayout.Instance;
		AssertThat(ReferenceEquals(f2.TextBlock(Piece("text.Subtitles.Text")), Engine_HudTextBlock.Subtitle)).IsTrue();
		AssertThat(f2.SharedOnSplit(Piece("text.Subtitles.Text"))).IsFalse();
		AssertThat(f2.SharedOnSplit(Piece("slidefader2.Subtitles.Subtitles"))).IsTrue();
		AssertThat(f2.RidesSubtitle(Piece("group.LookAt.LookAt"))).IsTrue();
		AssertThat(f2.RidesSubtitle(Piece("meter.SubtitlesY.dpad"))).IsFalse();
		AssertThat(Refii.Titles.Fable3.Fable3HudLayout.Instance.TextBlock(Piece("text.Subtitles.Text"))).IsNull();
		AssertThat(Refii.Titles.Fable3.Fable3HudLayout.Instance.RidesSubtitle(Piece("group.LookAt.LookAt"))).IsFalse();
	}

	/// <summary>
	/// int24's pages in the game's font (Fable 2, 18 pt → gui_normal.bft): every page the guest made at its 174.3-unit
	/// box, joined, fits two rows at the laid measure on a 16:9 window, and is never cut.
	/// </summary>
	[TestCase]
	public void TheInt24PagesFitTwoRowsInTheGamesFont()
	{
		if (Font() is not { } font)
		{
			Console.WriteLine("[hud-subtitle] no Fable 2 package beside the tree; the game's font is not checked here");
			return;
		}

		Engine_UiTextContract contract = Engine_UiTextContract.Fable2;
		(UiFontBucket _, float scale) = contract.SelectFor(18);
		(int, float, float) Measure(string text, float wrap) =>
			Engine_UiTextMesh.Measure(new UiText { Display = text, Size = 18, WrapMode = 1, BoxWidth = wrap }, font, scale, contract);

		foreach (string page in new[]
		{
			"Rose: But he must \nbe really lonely \nsince his wife and",
			"Arfur: Hello there, \nyoung one. Got time \nto hear about a",
			"as you look into it, \nit will make you \nthis time of year.",
			"Rose: If only we \ncould have some \nhaving roast duck",
		})
		{
			string text = Engine_HudTextBlock.Reflow(page);
			foreach (Vector2 window in Windows)
			{
				Engine_HudTextBlock.Laid laid = Engine_HudTextBlock.Lay(window, 18f, 1, Engine_HudTextBlock.Subtitle, w => Measure(text, w));
				AssertThat(laid.Rows).OverrideFailureMessage(text).IsLessEqual(2);
				AssertThat(laid.WrapWidth).IsLessEqual(Engine_HudTextBlock.Subtitle.WidestEms * 18f);
				(int lines, float width, float _) = Measure(text, 0f);
				AssertThat(lines).IsEqual(1);
				AssertThat(laid.Rows * laid.WrapWidth).IsGreaterEqual(width);
			}
		}
	}

	/// <summary>The job's counters (int: the Bartender job at 2560x1440), each item one counter.</summary>
	private static readonly string[] Job = { "Gold until promotion: 74", "Gold Multiplier: 1", "Current Gold: 1234" };

	/// <summary>The views a corner box stands in: whole windows, and a side-by-side and a stacked half of 2560x1440.</summary>
	private static readonly Vector2[] Views =
	{
		Engine_HudLayout.CanvasExtent(new Vector2(2560f, 1440f)),
		Engine_HudLayout.CanvasExtent(new Vector2(3440f, 1440f)),
		Engine_HudLayout.CanvasExtent(new Vector2(1024f, 768f)),
		Engine_HudLayout.CanvasExtent(new Vector2(1280f, 1440f)),
		Engine_HudLayout.CanvasExtent(new Vector2(2560f, 720f)),
	};

	[TestCase]
	public void EachCounterKeepsItsLabelAndValueOnOneRowInsideTheView()
	{
		string text = string.Join('\n', Job);
		foreach (Vector2 view in Views)
		{
			Engine_HudTextBlock.Laid laid = Engine_HudTextBlock.Lay(view, 18f, Job.Length, Engine_HudTextBlock.Corner, w => Stand(text, w));
			AssertThat(laid.Rows).OverrideFailureMessage($"{view}").IsEqual(Job.Length);
			foreach (string item in Job)
			{
				AssertThat(Stand(item, laid.WrapWidth).Rows).IsEqual(1);
			}

			// The block: inside the right edge by the margin, nothing past the left or below the bottom edge.
			var size = new Vector2(laid.Width, laid.Height);
			Vector2 corner = Engine_HudTextBlock.Place(Engine_HudTextBlock.Corner, view, size);
			AssertThat(corner.X + size.X).IsEqualApprox(view.X * 0.5f - view.Y * Engine_HudTextBlock.SideMargin, 1e-3f);
			AssertThat(corner.X).IsGreaterEqual(-view.X * 0.5f);
			AssertThat(corner.Y).IsGreater(-view.Y * 0.5f);
			AssertThat(corner.Y + size.Y).IsLess(view.Y * 0.5f);
		}
	}

	[TestCase]
	public void AnItemLongerThanTheWidestWrapsAndIsNeverCut()
	{
		string longItem = "Trade: " + string.Join(' ', System.Linq.Enumerable.Repeat("goods", 30));
		string text = string.Join('\n', new[] { longItem, "Current Gold: 1234" });
		foreach (Vector2 view in Views)
		{
			Engine_HudTextBlock.Laid laid = Engine_HudTextBlock.Lay(view, 18f, 2, Engine_HudTextBlock.Corner, w => Stand(text, w));
			AssertThat(laid.WrapWidth).IsLessEqual(view.X * Engine_HudTextBlock.Corner.WidestOfView + 1f);
			AssertThat(laid.Rows).IsGreater(2);
			AssertThat(laid.Rows).IsEqual(Stand(text, laid.WrapWidth).Rows);
		}
	}

	[TestCase]
	public void TheItemsStandInTheOrderTheGuestStackedThem()
	{
		// The fit writes each line below the one before: highest first; an unplaced item after, in its own order.
		AssertThat(Engine_HudTextBlock.Order(new float?[] { -20f, 0f, -40f })).ContainsExactly(1, 0, 2);
		AssertThat(Engine_HudTextBlock.Order(new float?[] { null, -5f, null })).ContainsExactly(1, 0, 2);
	}

	/// <summary>The job's counters in the game's font (Fable 2, 18 pt): one row each at the laid measure, in every view.</summary>
	[TestCase]
	public void TheJobCountersTakeOneRowEachInTheGamesFont()
	{
		if (Font() is not { } font)
		{
			Console.WriteLine("[hud-textblock] no Fable 2 package beside the tree; the game's font is not checked here");
			return;
		}

		Engine_UiTextContract contract = Engine_UiTextContract.Fable2;
		(UiFontBucket _, float scale) = contract.SelectFor(18);
		(int, float, float) Measure(string text, float wrap) =>
			Engine_UiTextMesh.Measure(new UiText { Display = text, Size = 18, WrapMode = 1, BoxWidth = wrap }, font, scale, contract);

		// The guest's rows at its authored 150-unit box, joined back.
		string[] stated = { "Gold until \npromotion: 74", "Gold Multiplier: \n1", "Current Gold: \n1234" };
		var items = Array.ConvertAll(stated, Engine_HudTextBlock.Reflow);
		AssertThat(items).ContainsExactly(Job);
		foreach (Vector2 view in Views)
		{
			Engine_HudTextBlock.Laid laid = Engine_HudTextBlock.Lay(view, 18f, items.Length, Engine_HudTextBlock.Corner, w =>
			{
				int rows = 0;
				float widest = 0f, height = 0f;
				foreach (string item in items)
				{
					(int r, float wi, float h) = Measure(item, w);
					rows += r;
					widest = Math.Max(widest, wi);
					height += h;
				}

				return (rows, widest, height);
			});
			AssertThat(laid.Rows).OverrideFailureMessage($"{view}").IsEqual(items.Length);
			AssertThat(laid.WrapWidth).IsGreater(150f);
		}
	}

	private static Engine_BitmapFont? Font()
	{
		string data = Path.Combine("assets", "Fable2", "game", "data", "language", "en-uk", "fonts", "gui_normal.bft");
		for (string? at = AppContext.BaseDirectory; at is not null; at = Path.GetDirectoryName(at))
		{
			string packages = Path.Combine(at, "out", "package");
			if (!Directory.Exists(packages))
			{
				continue;
			}

			foreach (string package in Directory.EnumerateDirectories(packages))
			{
				if (File.Exists(Path.Combine(package, data)))
				{
					return Engine_BitmapFont.Load(Path.Combine(package, data));
				}
			}
		}

		return null;
	}
}
