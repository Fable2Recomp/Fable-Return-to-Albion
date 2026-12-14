namespace Refii.Titles.Fable2;

/// <summary>
/// THE FRONT END'S LEVERS. The title's A (`TitleStart:&lt;pad&gt;`, gui_screen_stub_frontend_title.cpp:
/// the pad that pressed becomes the session's, TU1 0x826E30DC / disc 0x826C6370); a stated warning's
/// answer; the main menu's rows, the gender card's A and the main menu's return to the title
/// (gui_screen_stub_frontend_root.cpp).
/// </summary>
public static class Fable2FrontEndLevers
{
	/// <summary>The title's A (`TitleStart:&lt;pad&gt;`): the pad becomes the session's; the lever states
	/// whether it took it (`@FrontEnd.TitleStart`).</summary>
	public static string TitleStart(int pad) => $"TitleStart:{pad}";

	/// <summary>The answer to a stated front-end warning (`FrontEndWarningAnswer:&lt;id&gt;:&lt;code&gt;`): 36
	/// accept, 37 cancel, 38 the marketplace offer (hooks/frontend_warning.cpp).</summary>
	public static string WarningAnswer(int id, int code) => $"FrontEndWarningAnswer:{id}:{code}";

	/// <summary>The main menu's outro after B at the list's root ended (`FrontEndToTitle`): the title is
	/// made active.</summary>
	public const string ToTitle = "FrontEndToTitle";

	/// <summary>A main-menu row activated (`FrontEndRow:&lt;row&gt;`, gui_screen_stub_frontend_root.cpp): the
	/// row's name, or a language row's `Language:&lt;index&gt;`. New Game's outcome comes back as
	/// `@FrontEnd.Row`.</summary>
	public static string Row(string row) => $"FrontEndRow:{row}";

	/// <summary>The gender card's A (`NewGame:boy` / `NewGame:girl`, gui_screen_stub_frontend_root.cpp): the
	/// guest's device check — a pulled device states its warning, whose accept commits — then the commit as
	/// that hero.</summary>
	public static string NewGame(bool girl) => girl ? "NewGame:girl" : "NewGame:boy";

	/// <summary>
	/// Whether the stated title takes A as its lever. Not while a guest movie plays outside the
	/// title's attract (<paramref name="attractPlaying"/>, Godot's title flow): the startup logos play
	/// in `lhApp_RunStartupLoop` (TU1 0x82377A00 / disc 0x823784A0), and the front-end GUI is
	/// constructed during them, before the title activates. Their skip is the startup object's own
	/// listener `lhApp_OnSkipMovieInput` (TU1 0x82377DC8 / disc 0x82378868): any press (`cmpwi
	/// r11,0xD`), once the movie's elapsed +8 exceeds its threshold +4 of 5.0 (`fcmpu; blelr`), sets
	/// the skip byte +0xF4 (`stb r10,0xF4(r11)` 0x82377E04 / 0x823788A4). Elapsed grows 1/60 per shown
	/// frame (TU1 0x82389234 / disc 0x8236D0CC, f1 = flt 0.016667), so the skip needs 300 frames: the
	/// shipped logos are shorter and are never skipped. A has to reach the guest for that record to exist.
	/// </summary>
	public static bool TitleTakesA(bool guestMovieOpen, bool attractPlaying) =>
		!guestMovieOpen || attractPlaying;
}
