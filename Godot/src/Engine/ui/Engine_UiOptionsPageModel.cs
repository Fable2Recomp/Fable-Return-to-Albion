using System;

namespace Refii.Ui;

/// <summary>What one options row shows: a pickbox caption between two arrows, or a slider's level.</summary>
public enum Engine_UiOptionsRowKind
{
	Pick,
	Slider,
}

/// <summary>
/// One options row: its label and either a pickbox caption or a slider level in 0..1. A level of
/// <see cref="float.NaN"/> is a slider the game has not stated yet; the view leaves its pip where it is.
/// </summary>
public readonly record struct Engine_UiOptionsRow(
	string Label, Engine_UiOptionsRowKind Kind, string Caption, float Level)
{
	public static Engine_UiOptionsRow Pick(string label, string caption) =>
		new(label, Engine_UiOptionsRowKind.Pick, caption, 0f);

	public static Engine_UiOptionsRow Slider(string label, float level) =>
		new(label, Engine_UiOptionsRowKind.Slider, string.Empty, level);
}

/// <summary>
/// One options page as the options template draws it, for every category alike — a guest page
/// (the game's own settings) or a host page (<see cref="Engine_UiHostOptionsPage"/>): a heading,
/// rows, the cursor, and whether the page has the input or is the list level's preview.
/// </summary>
/// <remarks>
/// <para>THE HIGHLIGHT IS ONE RULE (<see cref="Strength"/>): while a page has the input, the cursor's
/// row is at full strength and every other row's value is at <see cref="Dimmed"/>; the preview shows
/// every row at full strength.</para>
/// <para>THE WINDOW: a page longer than the template's slots scrolls so the cursor stays on the last
/// slot (<see cref="WindowStart"/>), and the heading says where the window is
/// (<see cref="HeadingFor"/>). The preview shows the top of the page.</para>
/// <para>Rows are asked for by index (<see cref="Row"/>) so a long page builds only the rows its
/// window shows.</para>
/// </remarks>
public sealed class Engine_UiOptionsPageModel
{
	/// <summary>The strength of a row the cursor is not on while the page has the input.</summary>
	public const float Dimmed = 0.6f;

	/// <summary>The page's identity: a guest category's name, or a host page's <see cref="Engine_UiHostOptionsPage.Name"/>.</summary>
	public required string Page { get; init; }

	/// <summary>The heading, before the window position is appended.</summary>
	public required string Heading { get; init; }

	/// <summary>How many rows the page has.</summary>
	public required int Count { get; init; }

	/// <summary>A row, by index.</summary>
	public required Func<int, Engine_UiOptionsRow> Row { get; init; }

	/// <summary>The row the cursor is on; 0 for the preview.</summary>
	public int Cursor { get; init; }

	/// <summary>Whether the page has the input (its prompts up, the cursor's row lit) rather than being the list level's preview.</summary>
	public bool Open { get; init; }

	/// <summary>The value strength of <paramref name="row"/> with the cursor on <paramref name="cursor"/>.</summary>
	public static float Strength(int row, int cursor, bool open) => !open || row == cursor ? 1f : Dimmed;

	/// <summary>This page's value strength for <paramref name="row"/>.</summary>
	public float StrengthOf(int row) => Strength(row, Cursor, Open);

	/// <summary>The first row of a <paramref name="slots"/>-row window that keeps <paramref name="cursor"/> on its last slot once the page scrolls.</summary>
	public static int WindowStart(int cursor, int count, int slots) =>
		Math.Clamp(cursor - slots + 1, 0, Math.Max(0, count - slots));

	/// <summary>The first row this page's window shows in <paramref name="slots"/> slots.</summary>
	public int First(int slots) => Open ? WindowStart(Cursor, Count, slots) : 0;

	/// <summary>The heading over a <paramref name="slots"/>-row window: the window's span appended when the page scrolls.</summary>
	public string HeadingFor(int slots)
	{
		if (Count <= slots)
		{
			return Heading;
		}

		int first = First(slots);
		return $"{Heading} ({first + 1}-{Math.Min(first + slots, Count)}/{Count})";
	}
}
