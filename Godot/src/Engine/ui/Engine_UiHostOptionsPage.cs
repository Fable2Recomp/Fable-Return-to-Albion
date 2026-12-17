using System;
using System.Collections.Generic;

namespace Refii.Ui;

/// <summary>
/// A HOST OPTIONS PAGE: value rows the host owns, drawn by the options template
/// (<see cref="Engine_UiOptionsPageView"/>) like every other options page. One kind for every
/// such page — the dynamic sky's switches, a mod's settings — so the cursor, the left/right
/// stepping, the captions and the commit are written once and every page gets them.
/// </summary>
/// <remarks>
/// <para>The page opens through the title's options cursor like a guest category page, so the
/// same pending index per row and the same commit/cancel drive it; only the guest is not told,
/// because it has no page behind this one. <see cref="Model"/> is what the template draws.</para>
/// <para>A row is a PICKBOX: an index over <see cref="Choices"/> captions, stepped by left and
/// right by the title's options driver, which decides whether a row wraps. A numeric range is a pickbox
/// too: index <c>i</c> stands for <c>min + i·step</c>, which is what the shipped breadcrumb
/// size row is.</para>
/// <para>A page is reached by a menu row's <see cref="Engine_UiMenuEntry.Command"/>; the
/// registry maps the command's prefix to the page it opens (<see cref="Register"/>), and the
/// same lookup gives the list level its preview of a highlighted row's page.</para>
/// </remarks>
public abstract class Engine_UiHostOptionsPage
{
	/// <summary>The identity the options cursor's page carries while this page is open.</summary>
	public abstract string Name { get; }

	/// <summary>The heading, before the window position is appended.</summary>
	public abstract string Title { get; }

	/// <summary>How many rows the page has.</summary>
	public abstract int Count { get; }

	/// <summary>A row's label.</summary>
	public abstract string RowTitle(int row);

	/// <summary>How many positions a row's index can take.</summary>
	public abstract int Choices(int row);

	/// <summary>The caption a row shows at an index.</summary>
	public abstract string Caption(int row, int index);

	/// <summary>
	/// The caption where the page's commit is the button named <paramref name="commitButton"/>: a
	/// caption that names the commit button (a reset row's) says that one.
	/// </summary>
	public virtual string Caption(int row, int index, string commitButton) => Caption(row, index);

	/// <summary>Every row's index as the committed values put it — the page's seed on entry and its preview at the list level.</summary>
	public abstract int[] Read();

	/// <summary>A row's index moved by left or right. A page that applies as it goes does it here.</summary>
	public virtual void Changed(int row, int index)
	{
	}

	/// <summary>Called when leaving the page without committing so any live preview can revert.</summary>
	public virtual void Closed()
	{
	}

	/// <summary>A on the page; false keeps the page open. <paramref name="index"/> is each row's pending index.</summary>
	public virtual bool Commit(Func<int, int> index) => true;

	/// <summary>
	/// Whether A (Enter, a click) acts on the cursor ROW (<see cref="Accepted"/>) — a rebind row
	/// arms its capture, an opener opens its page — so the page's commit is another button of the
	/// driver's. False: A is the commit. A capability of the page; a driver opts in by reading it.
	/// </summary>
	public virtual bool RowsTakeAccept => false;

	/// <summary>Whether the page has values to commit; false for a page of openers.</summary>
	public virtual bool Commits => true;

	/// <summary>
	/// A on <paramref name="row"/> standing at <paramref name="index"/>: the index the row goes
	/// to. The driver stores it and calls <see cref="Changed"/>, which is where a capture arms. A
	/// row that opens another page does it here and answers <paramref name="index"/>.
	/// </summary>
	public virtual int Accepted(int row, int index) => index;

	/// <summary>The page open now, or null while the list level or a guest page is up.</summary>
	public static Engine_UiHostOptionsPage? Current { get; internal set; }

	public static bool Open => Current is not null;

	/// <summary>
	/// The page as the options template draws it: <paramref name="index"/> each row's index,
	/// <paramref name="open"/> whether the page has the input or is the list level's preview,
	/// <paramref name="cursor"/> the row the cursor is on. The game's options screen and the Mod
	/// Studio's preview both draw this.
	/// </summary>
	public Engine_UiOptionsPageModel Model(Func<int, int> index, bool open, int cursor) => new()
	{
		Page = Name,
		Heading = Title,
		Count = Count,
		Row = row => Engine_UiOptionsRow.Pick(RowTitle(row), Caption(row, index(row))),
		Cursor = open ? cursor : 0,
		Open = open,
	};

	/// <summary>The page at its committed indices — the list level's preview of a highlighted row's page.</summary>
	public Engine_UiOptionsPageModel Preview()
	{
		int[] committed = Read();
		return Model(row => row < committed.Length ? committed[row] : 0, open: false, cursor: 0);
	}

	// ---------------------------------------------------------------------------------------
	// THE REGISTRY: a row's command names the page it opens.
	// ---------------------------------------------------------------------------------------

	private static readonly Dictionary<string, Func<string, Engine_UiHostOptionsPage?>> Openers =
		new(StringComparer.Ordinal);

	/// <summary>
	/// Adds a page family: a command starting with <paramref name="commandPrefix"/> resolves
	/// through <paramref name="resolve"/>, handed the rest of the command.
	/// </summary>
	public static void Register(string commandPrefix, Func<string, Engine_UiHostOptionsPage?> resolve) =>
		Openers[commandPrefix] = resolve;

	/// <summary>The page a command opens, or null when no family claims it.</summary>
	public static Engine_UiHostOptionsPage? For(string? command)
	{
		if (string.IsNullOrEmpty(command))
		{
			return null;
		}

		foreach ((string prefix, Func<string, Engine_UiHostOptionsPage?> resolve) in Openers)
		{
			if (command.StartsWith(prefix, StringComparison.Ordinal))
			{
				return resolve(command[prefix.Length..]);
			}
		}

		return null;
	}

	/// <summary>Opens the page a command names. False when the command is not a page's.</summary>
	public static bool Run(string action)
	{
		if (For(action) is not { } page)
		{
			return false;
		}

		Refii.Core.Engine_TitleGame.Active.EnterHostOptions(page);
		return true;
	}

	static Engine_UiHostOptionsPage()
	{
		Register(Engine_UiWeatherOptions.OpenCommand, _ => Engine_UiWeatherOptions.Page);
		Register(Refii.Mods.ModSettingsUi.OpenCommandPrefix, Refii.Mods.ModSettingsUi.PageFor);
		Register(Engine_UiControlsPage.OpenCommand, _ => Engine_UiControlsPage.Page);
		Register(Engine_UiDisplayOptions.OpenCommand, _ => Engine_UiDisplayOptions.Page);
	}
}
