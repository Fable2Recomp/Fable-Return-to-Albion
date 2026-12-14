using System.Collections.Generic;

namespace Refii.Titles.Fable2;

using Refii.Ui;

/// <summary>
/// THE CO-OP SCREEN'S PAGES (screen 24), composed from what the screen's own calls state
/// (<see cref="Engine_UiCoopStated"/>). What <c>CoopProvider</c> already owns (names, statuses, the
/// hero/henchman choice, the hidden sliders and save picker) stays there.
///
/// <list type="bullet">
/// <item>PICKBOXES (`sub_82881F58`): the caption is the option SetIndex (`sub_828821D0`) handed the box's
/// text element, as stated (<see cref="Engine_UiPickBoxes"/>); the frame normal / focused (the row cursor's
/// `@Widget.Select`) / disabled (the enter's child-level flag).</item>
/// <item>PROMPTS: the remaster's layout of the right page, from the four answers the guest's button writer
/// asks for (`@Coop.Prompts`: save source, save chosen, signed in, ask sign-in). Player two's save prompt
/// shows when the source is 2 and nothing is chosen or accepted; with no sign-in the profile selector asks
/// for one (<c>AskSignIn</c>) or offers player one's saves (source 1). Each page's name block shows for a
/// present player (player one always, player two once signed in); the names are Godot's.</item>
/// <item>ACCEPT: each side's accept group dims once that side accepted (`@Coop.Accepted`); with player two
/// on a hero the cancel groups light while accepted.</item>
/// <item>CONNECTING: while the screen states its connecting line (`@Coop.Connecting`), the right page's
/// selector, pickboxes and buttons hide and the line names the partner.</item>
/// </list>
/// </summary>
public static class Engine_UiCoopPage
{
	private const string Right = "Foreground.RightPage.";

	private const string Left = "Foreground.LeftPage.";

	/// <summary>One frame's statements, or empty when the screen state is unknown.</summary>
	public sealed class Statements
	{
		public readonly Dictionary<string, string> Values = new();
		public readonly Dictionary<string, int> Slides = new();
		public readonly Dictionary<string, float> Opacities = new();
		public readonly Dictionary<string, bool> Active = new();
	}

	private static ulong _frame = ulong.MaxValue;

	private static Statements _said = new();

	public static Statements State(Refii.Text.Engine_BabelDatabase? strings, string peerName, bool remotePlayerTwo)
	{
		ulong frame = Godot.Engine.GetProcessFrames();
		if (frame == _frame)
		{
			return _said;
		}

		_frame = frame;
		_said = Engine_UiCoopStated.Current is { } stated
			? Compute(stated, strings, peerName, remotePlayerTwo)
			: new Statements();
		return _said;
	}

	private static string Text(Refii.Text.Engine_BabelDatabase? strings, string tag) =>
		strings is not null && strings.TryGetString(tag, out string text) ? text : tag;

	/// <summary>One frame's statements from the stated screen (pure; the tests call it).</summary>
	internal static Statements Compute(
		Engine_UiCoopStated.State stated,
		Refii.Text.Engine_BabelDatabase? strings, string peerName, bool remotePlayerTwo)
	{
		var said = new Statements();

		// The pickboxes: each caption as SetIndex stated it, under the text element Init named.
		for (int k = 0; k < 3; ++k)
		{
			string path = $"{Right}Pickbox.pickbox{k + 1}";
			if (Engine_UiPickBoxes.Caption(path + ".grp.text") is { } caption)
			{
				said.Values[path + ".grp.text"] = caption;
			}

			// The frame: 3 off (rows 1 and 2 are disabled for a child away from its level, the OnEnter's
			// `SetEnabled(!+271)`), 2 under the row cursor (`@Widget.Select`), else 1.
			said.Slides[path] = k > 0 && stated.Enter.ChildLevel ? 3 : stated.RightFocus == k ? 2 : 1;
		}

		bool acceptedLeft = stated.LeftAccepted;
		bool acceptedRight = stated.RightAccepted;
		Engine_UiCoopStated.Prompts prompt = stated.Prompt;
		bool signedIn = prompt.SignedIn;
		bool savePrompt = prompt.Source == 2 && !prompt.SaveChosen && !acceptedRight;
		said.Slides[Right + "buttons"] = signedIn ? (savePrompt ? 2 : 3) : 1;

		// Local player two with no profile takes player one's saves (source 1): the save prompt and the name
		// block show as a signed-in pad's do.
		if (!signedIn && prompt.Source == 1)
		{
			said.Active[Right + "buttons.LoadGroup.LoadText"] = true;
			said.Active[Right + "buttons.LoadGroup.LoadButton"] = true;
			said.Active[Right + "ProfileSelector.gamertag"] = true;
			said.Active[Right + "ProfileSelector.gamertag.gamertag"] = true;
		}

		if (!remotePlayerTwo)
		{
			said.Values[Right + "buttons.LoadGroup.LoadText"] =
				Text(strings, prompt.SaveChosen ? "GUI_BUTTONS_CHANGE_SAVE" : "GUI_BUTTONS_SELECT_SAVE");
		}

		// The profile selectors: the name block for a present player; for player two not signed in, the
		// sign-in ask (3: player one's saves, 4: sign in) or nothing (5).
		said.Slides[Left + "ProfileSelector"] = 2;
		said.Slides[Right + "ProfileSelector"] = signedIn
			? 2
			: prompt.SaveChosen || !prompt.AskSignIn || acceptedRight ? 5 : prompt.Source == 1 ? 3 : 4;

		// Accept and cancel.
		said.Opacities[Left + "buttons.AcceptGroup"] = acceptedLeft ? 0.5f : 1f;
		said.Opacities[Right + "buttons.AcceptGroup"] = acceptedRight ? 0.5f : 1f;
		if (stated.Enter.Hero)
		{
			said.Opacities[Left + "buttons.CancelGroup"] = acceptedLeft ? 1f : 0.5f;
			said.Opacities[Right + "buttons.CancelGroup"] = acceptedRight ? 1f : 0.5f;
		}

		said.Values[Left + "buttons.CancelGroup.CancelText"] = Text(strings, "GUI_SCREEN_COOP_REJECT");

		// Connecting: the screen's own connecting line.
		said.Slides["Foreground.Connecting.Text"] = stated.Connecting ? 2 : 1;
		if (stated.Connecting)
		{
			said.Values["Foreground.Connecting.Text.Connecting"] = peerName.Length != 0
				? Text(strings, "GUI_SCREEN_COOP_CONNECTING_TO_X").Replace("%1", peerName, System.StringComparison.Ordinal)
				: Text(strings, "GUI_SCREEN_COOP_CONNECTING");
			said.Active[Right + "ProfileSelector"] = false;
			said.Active[Right + "Pickbox"] = false;
			said.Active[Right + "buttons"] = false;
		}

		return said;
	}
}
