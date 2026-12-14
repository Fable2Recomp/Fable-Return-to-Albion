namespace Refii.Titles.Fable2;

/// <summary>
/// Player two's save picker on the co-op screen: the page turns of its fan. Pure arithmetic over indexes.
/// </summary>
/// <remarks>
/// The guest keeps the picker (gui_screen_stub_coop.cpp): its cursor setter takes every listed save, and
/// player two's left, right, A and B are the guest's own (the right page, `sub_82438CF8`). A page turn and
/// the pointer move the cursor by index (`CoopPickCursor:N`), a click loads (`CoopPickSave:N`). Left and right
/// step over the save the opener names (`sub_82439630`, looped past at 0x82438e04 / 0x82438e78).
/// </remarks>
public static class Engine_CoopSavePicker
{
	/// <summary>Player two's page turns on the picker.</summary>
	[System.Flags]
	public enum Press
	{
		None = 0,
		PageNext = 8,
		PagePrevious = 16,
	}

	/// <summary>
	/// The save a sideways step from <paramref name="cursor"/> lands on, stepping over
	/// <paramref name="ownSave"/> as the guest's loop does; -1 past either end.
	/// </summary>
	public static int Step(int cursor, int direction, int saves, int ownSave)
	{
		int dir = System.Math.Sign(direction);
		if (dir == 0)
		{
			return -1;
		}

		int next = cursor + dir;
		if (next == ownSave)
		{
			next += dir;
		}

		return next >= 0 && next < saves ? next : -1;
	}

	/// <summary>
	/// The save a page turn lands on (<see cref="Engine_FrontEndSavePages.Turn"/>), moved off
	/// <paramref name="ownSave"/> onward in the turn's direction, or back when that is the end.
	/// </summary>
	public static int Turn(int cursor, int direction, int saves, int ownSave)
	{
		int to = Engine_FrontEndSavePages.Turn(cursor, direction, saves);
		if (to < 0 || to != ownSave)
		{
			return to;
		}

		int onward = Step(to, direction, saves, ownSave);
		int back = Step(to, -direction, saves, ownSave);
		int landed = onward >= 0 ? onward : back;
		return landed == cursor ? -1 : landed;
	}

	/// <summary>
	/// The left stick counts as a direction from this far out, of 1 — `sub_826E39C0` compares the
	/// dead-zoned X against ±0.75 and emits code 30 / 31 (0x826E3B3C / 0x826E3B98).
	/// </summary>
	public const double StickPush = 0.75;

	/// <summary>And stops counting below this — the shipped `THUMBSTICK_RELEASE_THRESHOLD`.</summary>
	public const double StickRelease = 0.65;

	/// <summary>Player two's page turns on the picker, edge-detected off their own pad.</summary>
	public struct PadEdges
	{
		private Engine_FrontEndSavePages.PageButtons _pages;

		/// <summary>This frame's new page turns from the shoulder buttons and the triggers.</summary>
		public Press Feed(bool lb, bool rb, uint lt, uint rt)
		{
			(bool next, bool previous) = _pages.Feed(lb, rb, lt, rt);
			return (next ? Press.PageNext : Press.None) | (previous ? Press.PagePrevious : Press.None);
		}
	}
}
