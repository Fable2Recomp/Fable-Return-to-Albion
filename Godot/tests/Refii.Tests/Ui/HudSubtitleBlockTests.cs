namespace Refii.Tests.Ui;

using System;
using System.Collections.Generic;
using System.IO;
using GdUnit4;
using Godot;
using Refii.Ui;
using static GdUnit4.Assertions;

/// <summary>
/// THE SUBTITLE BLOCK (<see cref="Engine_HudSubtitleBlock"/>): the guest's page with its wrap breaks joined back
/// (its wrap inserts a `\n` after the row's own trailing space, `sub_82B71720` 0x82b71924 / 0x82b71aa0), wrapped at a
/// reading measure that widens before it adds rows and never cuts text, its bottom centre fixed above the window's
/// bottom edge. The measure is checked with a fixed-advance stand-in at 16:9, 21:9, 4:3 and a narrow window, and with
/// the game's own font on the int24 lines where the package is beside the tree. No Godot object is made.
/// </summary>
[TestSuite]
public sealed class HudSubtitleBlockTests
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
		AssertThat(Engine_HudSubtitleBlock.Reflow("Rose: But he must \nbe really lonely \nsince his wife and"))
			.IsEqual("Rose: But he must be really lonely since his wife and");
		AssertThat(Engine_HudSubtitleBlock.Reflow("having roast duck \nthis time of year.\n")).IsEqual("having roast duck this time of year.");

		// CJK text has no spaces: a break between two of its characters goes too.
		AssertThat(Engine_HudSubtitleBlock.Reflow("これは字幕\nのテストです")).IsEqual("これは字幕のテストです");

		// Any other break is the line's own (an authored <br>): kept, its trailing space dropped.
		AssertThat(Engine_HudSubtitleBlock.Reflow("Hello. 　\nNo.")).IsEqual("Hello. No.");
		AssertThat(Engine_HudSubtitleBlock.Reflow("Hello.\nNo.")).IsEqual("Hello.\nNo.");
		AssertThat(Engine_HudSubtitleBlock.Reflow("  two  spaces  ")).IsEqual("two spaces");
		AssertThat(Engine_HudSubtitleBlock.Reflow(string.Empty)).IsEqual(string.Empty);
	}

	[TestCase]
	public void AShortLineTakesThePreferredMeasureOnOneRow()
	{
		foreach (Vector2 window in Windows)
		{
			string text = "Arfur: Hello there, young one.";
			Engine_HudSubtitleBlock.Laid laid = Engine_HudSubtitleBlock.Lay(window, 18f, w => Stand(text, w));
			AssertThat(laid.WrapWidth).IsEqual(Engine_HudSubtitleBlock.PreferredEms * 18f);
			AssertThat(laid.Rows).IsEqual(1);
		}
	}

	[TestCase]
	public void AThreeRowPageWidensToTwoRowsBeforeAddingAny()
	{
		// 113 characters of 9 units: three rows at the preferred 396, two at the widest 648.
		string text = "Rose: If only we could do something for him. He must be really lonely since his wife and the children went away";
		foreach (Vector2 window in Windows)
		{
			AssertThat(Stand(text, Engine_HudSubtitleBlock.PreferredEms * 18f).Rows).IsGreater(2);
			Engine_HudSubtitleBlock.Laid laid = Engine_HudSubtitleBlock.Lay(window, 18f, w => Stand(text, w));
			AssertThat(laid.Rows).IsLessEqual(2);
			AssertThat(laid.WrapWidth).IsGreater(Engine_HudSubtitleBlock.PreferredEms * 18f);
			AssertThat(laid.WrapWidth).IsLessEqual(Engine_HudSubtitleBlock.WidestEms * 18f);

			// The narrowest that does: a little less takes three rows again.
			AssertThat(Stand(text, laid.WrapWidth - 2f).Rows).IsGreater(2);
		}
	}

	[TestCase]
	public void AVeryLongPageAddsRowsAndLosesNothing()
	{
		string text = string.Join(' ', System.Linq.Enumerable.Repeat("lonely", 60));
		foreach (Vector2 window in Windows)
		{
			Engine_HudSubtitleBlock.Laid laid = Engine_HudSubtitleBlock.Lay(window, 18f, w => Stand(text, w));
			AssertThat(laid.Rows).IsGreater(2);

			// Every character is on a row: no row is wider than the measure, so the rows hold the whole text.
			AssertThat(laid.Rows * laid.WrapWidth).IsGreaterEqual(text.Replace(" ", string.Empty).Length * Advance);
			AssertThat(laid.Rows).IsEqual(Stand(text, laid.WrapWidth).Rows);
			AssertThat(laid.WrapWidth).IsLessEqual(window.X * Engine_HudSubtitleBlock.SafeWidth);
		}
	}

	[TestCase]
	public void ANarrowWindowKeepsTheBlockInsideItsSafeWidth()
	{
		var window = new Vector2(400f, 711f);
		string text = "Rose: If only we could do something for him, he must be really lonely since his wife";
		Engine_HudSubtitleBlock.Laid laid = Engine_HudSubtitleBlock.Lay(window, 18f, w => Stand(text, w));
		AssertThat(laid.WrapWidth).IsLessEqual(400f * Engine_HudSubtitleBlock.SafeWidth);
		AssertThat(laid.Width).IsLessEqual(400f * Engine_HudSubtitleBlock.SafeWidth);
	}

	[TestCase]
	public void TheBlockStandsAtTheBottomCentreAboveTheEdge()
	{
		foreach (Vector2 window in Windows)
		{
			Vector2 bottom = Engine_HudSubtitleBlock.Bottom(window);
			AssertThat(bottom.X).IsEqual(0f);
			AssertThat(bottom.Y).IsEqualApprox(-window.Y * 0.5f + window.Y * Engine_HudSubtitleBlock.BottomMargin, 1e-3f);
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
		float lift = Engine_HudSubtitleBlock.Lift(prompt, block, 8f);
		AssertThat(prompt.Position.Y + lift).IsEqualApprox(block.End.Y + 8f, 1e-3f);

		AssertThat(Engine_HudSubtitleBlock.Lift(new Rect2(400f, -334f, 64f, 64f), block, 8f)).IsEqual(0f);
		AssertThat(Engine_HudSubtitleBlock.Lift(new Rect2(-35f, -248f, 64f, 64f), block, 8f)).IsEqual(0f);
		AssertThat(Engine_HudSubtitleBlock.Lift(prompt, new Rect2(), 8f)).IsEqual(0f);

		float now = 0f;
		float first = Engine_HudSubtitleBlock.Ease(now, lift, 1f / 60f, 12f);
		AssertThat(first).IsGreater(0f);
		AssertThat(first).IsLess(lift);
		for (int frame = 0; frame < 60; frame++)
		{
			now = Engine_HudSubtitleBlock.Ease(now, lift, 1f / 60f, 12f);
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
		AssertThat(f2.IsSubtitle(Piece("text.Subtitles.Text"))).IsTrue();
		AssertThat(f2.SharedOnSplit(Piece("text.Subtitles.Text"))).IsFalse();
		AssertThat(f2.SharedOnSplit(Piece("slidefader2.Subtitles.Subtitles"))).IsTrue();
		AssertThat(f2.RidesSubtitle(Piece("group.LookAt.LookAt"))).IsTrue();
		AssertThat(f2.RidesSubtitle(Piece("meter.SubtitlesY.dpad"))).IsFalse();
		AssertThat(Refii.Titles.Fable3.Fable3HudLayout.Instance.IsSubtitle(Piece("text.Subtitles.Text"))).IsFalse();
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
			string text = Engine_HudSubtitleBlock.Reflow(page);
			foreach (Vector2 window in Windows)
			{
				Engine_HudSubtitleBlock.Laid laid = Engine_HudSubtitleBlock.Lay(window, 18f, w => Measure(text, w));
				AssertThat(laid.Rows).OverrideFailureMessage(text).IsLessEqual(2);
				AssertThat(laid.WrapWidth).IsLessEqual(Engine_HudSubtitleBlock.WidestEms * 18f);
				(int lines, float width, float _) = Measure(text, 0f);
				AssertThat(lines).IsEqual(1);
				AssertThat(laid.Rows * laid.WrapWidth).IsGreaterEqual(width);
			}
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
