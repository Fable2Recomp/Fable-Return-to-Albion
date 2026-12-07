using System;

namespace Refii.Titles.Fable2;

using Refii.Ui;

/// <summary>
/// Fable 2's four options categories — Game, Controls, Video (gamma) and Audio — as options
/// template pages (<see cref="Engine_UiOptionsPageModel"/>), drawn by the same view as every host page.
/// </summary>
/// <remarks>
/// <para>Every value is the guest's statement. The screen's enter runs each page's populate (TU1
/// `sub_826D9D40` → `sub_82990610`, vtable +4 per page; disc `sub_82582968`), which sets every pickbox
/// to the committed setting (`@PickBox.Set`): Game `sub_829BE130` (disc `sub_828D7588`) — subtitles,
/// breadcrumb, tutorials, orbs, auto-joinable — and Controls `sub_829BFCF0` (disc `sub_828D9268`) —
/// invert; the Audio page's reader `sub_829C0F40` states its sliders (`@Slider.Set`). Gamma and the
/// committed audio levels are the profile's and the audio manager's own getters
/// (<see cref="Refii.Host.HostBridge.GetOptionSliders"/>). While a page has the input its values are
/// <see cref="Engine_UiOptionsPending"/>'s pending ones, stepped with the widgets' own arithmetic.</para>
/// <para>The captions are the guest's Babel tags by pickbox index; the labels and headings are the
/// tags the page's text elements carry in `optionsscreen.bgf`.</para>
/// </remarks>
public static class Engine_UiOptionsPage
{
	/// <summary>The two-state tags. OFF is index 0 — `sub_829BE2C0` pushes OFF before ON and selects on `value != 0`.</summary>
	private static readonly string[] Toggle = { "GUI_CONTROLS_OFF", "GUI_CONTROLS_ON" };

	/// <summary>
	/// The breadcrumb row's captions by pickbox index: sizes 0, 0.5, 1, 1.5, 2 (`flt_8209B4A8`, the
	/// thresholds its populate `sub_829BE4C8` steps the index through).
	/// </summary>
	private static readonly string[] BreadcrumbTags =
	{
		"GUI_OPTIONS_BCRUMB_OFF",
		"GUI_OPTIONS_BCRUMB_LOW",
		"GUI_OPTIONS_BCRUMB_MEDIUM",
		"GUI_OPTIONS_BCRUMB_HIGH",
		"GUI_OPTIONS_BCRUMB_VERYHIGH",
	};

	/// <summary>Multiplayer orbs is three-state, not a toggle.</summary>
	private static readonly string[] OrbModes =
	{
		"GUI_CONTROLS_OFF",
		"GUI_SCREEN_OPTIONS_ORBS_FRIENDS",
		"GUI_SCREEN_OPTIONS_ORBS_ALL",
	};

	private static readonly string[] SpeakerModes =
	{
		"GUI_SCREEN_OPTIONS_AUDIO_TV",
		"GUI_SCREEN_OPTIONS_AUDIO_HIFI",
		"GUI_SCREEN_OPTIONS_AUDIO_SURROUND",
	};

	/// <summary>Each category's heading tag.</summary>
	private static string HeadingTag(string page) => page switch
	{
		"Controls" => "GUI_SCREEN_OPTIONS_CONTROLS",
		"Video" => "GUI_SCREEN_OPTIONS_VIDEO",
		"Audio" => "GUI_SCREEN_OPTIONS_AUDIO",
		_ => "GUI_SCREEN_OPTIONS_GAME",
	};

	/// <summary>
	/// The page the options screen shows for a list row: the open page, else the row's own; a row
	/// with no category page of its own (a fold) shows the Game page, as the book always has.
	/// </summary>
	public static string PageFor(string? row) =>
		Engine_UiOptionsPending.Open ? Engine_UiOptionsPending.Page
		: row is not null && Engine_UiOptionsPending.IsGuestPage(row) ? row
		: "Game";

	/// <summary>
	/// One guest category as the template draws it. <paramref name="open"/>: the page has the input,
	/// so its values are the pending ones and the cursor is the page's; otherwise the list level's
	/// preview at the stated values. <paramref name="playerTwo"/>: player two's Game page is its
	/// subtitle row alone — the page's build `sub_829BE130` makes widgets 1..4 only while the pause
	/// root's player (`FindScreenHandler(gui, 0) + 4`) is zero (0x829BE1AC..0x829BE1B8; disc
	/// `sub_828D7470` 0x828D749C..0x828D74BC).
	/// </summary>
	public static Engine_UiOptionsPageModel Model(
		string page,
		Refii.Host.HostBridge.OptionSliders sliders,
		Refii.Text.Engine_BabelDatabase? strings,
		bool open,
		bool playerTwo)
	{
		if (!Engine_UiOptionsPending.IsGuestPage(page))
		{
			page = "Game";
		}

		Func<int, int> index = open
			? Engine_UiOptionsPending.IndexOf
			: row => Engine_UiOptionsPending.StatedIndex(page, row);
		Refii.Host.HostBridge.OptionSliders levels = Engine_UiOptionsPending.Pending(sliders);
		float Level(float value) => levels.Known ? value : float.NaN;
		string Say(string tag) => Babel(strings, tag);

		Engine_UiOptionsRow[] rows = page switch
		{
			"Controls" => new[]
			{
				Engine_UiOptionsRow.Pick(Say("GUI_SCREEN_OPTIONS_INVERT_AIM"), Pick(strings, Toggle, index(0))),
			},
			"Video" => new[]
			{
				Engine_UiOptionsRow.Slider(Say("GUI_SCREEN_OPTIONS_GAMMA"), Level(levels.Gamma)),
			},
			"Audio" => new[]
			{
				Engine_UiOptionsRow.Slider(Say("GUI_SCREEN_OPTIONS_SOUNDS"), Level(levels.Sfx)),
				Engine_UiOptionsRow.Slider(Say("GUI_SCREEN_OPTIONS_MUSIC"), Level(levels.Music)),
				Engine_UiOptionsRow.Slider(Say("GUI_SCREEN_OPTIONS_VOICE"), Level(levels.Speech)),
				Engine_UiOptionsRow.Pick(Say("GUI_SCREEN_OPTIONS_AUDIO_SPEAKERS"),
					levels.Known ? Pick(strings, SpeakerModes, levels.Speaker) : string.Empty),
			},
			_ => new[]
			{
				Engine_UiOptionsRow.Pick(Say("GUI_SCREEN_OPTIONS_SUBTITLES"), Pick(strings, Toggle, index(0))),
				Engine_UiOptionsRow.Pick(Say("GUI_SCREEN_OPTIONS_BREADCRUMB_SIZE"), Pick(strings, BreadcrumbTags, index(1))),
				Engine_UiOptionsRow.Pick(Say("GUI_SCREEN_OPTIONS_TUTORIAL_BOXES"), Pick(strings, Toggle, index(2))),
				Engine_UiOptionsRow.Pick(Say("GUI_SCREEN_OPTIONS_MULTIPLAYER_ORBS"), Pick(strings, OrbModes, index(3))),
				Engine_UiOptionsRow.Pick(Say("GUI_SCREEN_OPTIONS_MULTIPLAYER_JOINABLE"), Pick(strings, Toggle, index(4))),
			},
		};

		return new Engine_UiOptionsPageModel
		{
			Page = page,
			Heading = Say(HeadingTag(page)),
			Count = page == "Game" && playerTwo ? 1 : rows.Length,
			Row = row => rows[row],
			Cursor = open ? Engine_UiOptionsPending.Row : 0,
			Open = open,
		};
	}

	/// <summary>
	/// A pickbox's caption at its index; blank when unstated or past its table. A two-state row
	/// reads any index but 0 as ON, as its populate selects on `value != 0`.
	/// </summary>
	private static string Pick(Refii.Text.Engine_BabelDatabase? strings, string[] tags, int index) =>
		index < 0 ? string.Empty
		: tags == Toggle ? Babel(strings, Toggle[index != 0 ? 1 : 0])
		: index < tags.Length ? Babel(strings, tags[index])
		: string.Empty;

	private static string Babel(Refii.Text.Engine_BabelDatabase? strings, string tag) =>
		strings is not null && strings.TryGetString(tag, out string value) ? value : string.Empty;
}
