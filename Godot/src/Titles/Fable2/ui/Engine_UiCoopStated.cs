namespace Refii.Titles.Fable2;

using System.Collections.Generic;
using System.Globalization;
using Refii.Ui;

/// <summary>
/// The co-op screen (24) as its own calls STATE it (hooks/gui_headless_presentation.cpp): the enter
/// (`@Coop.Enter`, which clears both pages' accepted and the closing byte), each page's SetAccepted
/// (`@Coop.Accepted`), the finish (`@Coop.Closing`), and the save picker's open, shown flag and
/// cursor (`@CoopPicker.Open` / `.Shown` / `.Cursor`), and each save's portrait
/// (`@CoopPicker.Portrait`, every listed save); the button writer's four queries
/// (`@Coop.Prompts`, gui_screen_stub_coop.cpp) and the connecting line (`@Coop.Connecting`). The right
/// page's focus is the row cursor's statement on its pickboxes (<see cref="Engine_UiRowWidgets"/>).
/// Nothing here reads the guest.
/// </summary>
public static class Engine_UiCoopStated
{
	/// <summary>The screen's state; null until the screen has been entered.</summary>
	public readonly record struct State(
		bool LeftAccepted, int RightFocus, bool RightAccepted, bool PickerOpen, int PickerCursor,
		IReadOnlyList<(string Text, bool Valid)> Saves, int FirstCard, bool Closing, int OwnSave,
		IReadOnlyDictionary<int, uint> Portraits, Prompts Prompt, bool Connecting, Entered Enter, bool Peer)
	{
		/// <summary>A bit per save whose header parsed, as the open stated them.</summary>
		public uint ValidBits
		{
			get
			{
				uint bits = 0u;
				for (int i = 0; i < Saves.Count && i < 32; ++i)
				{
					bits |= Saves[i].Valid ? 1u << i : 0u;
				}

				return bits;
			}
		}
	}

	/// <summary>
	/// The button writer's four queries, as `@Coop.Prompts` stated them: <paramref name="Source"/> is
	/// `sub_8243A3E8`'s answer (0 no save source, 1 local co-op with no profile — player one's saves, 2
	/// signed in), <paramref name="SaveChosen"/> `sub_8243AE90`'s (a hero save is chosen),
	/// <paramref name="SignedIn"/> player two's sign-in state, <paramref name="AskSignIn"/> `sub_8243A318`'s
	/// (X asks for player two's sign-in).
	/// </summary>
	public readonly record struct Prompts(int Source, bool SaveChosen, bool SignedIn, bool AskSignIn);

	/// <summary>
	/// What the screen's OnEnter stated (`@Coop.Enter`): <paramref name="Role"/> 0 local co-op, 1 the online host,
	/// 2 the online joiner; <paramref name="PlayerTwo"/> player two exists (+297), <paramref name="Hero"/> player two
	/// plays a hero from a save (+298), <paramref name="Child"/> player two is a child (+270) and
	/// <paramref name="ChildLevel"/> a child away from its own level (+271: the henchman rows are disabled),
	/// <paramref name="Changed"/> the hero changed age (+299), and the two players' user indexes (-1 none).
	/// </summary>
	public readonly record struct Entered(
		int Role, bool PlayerTwo, bool Hero, bool Child, bool ChildLevel, bool Changed, int UserOne, int UserTwo);

	private const string RightPickbox = "Foreground.RightPage.Pickbox.pickbox";

	private static uint _screen;
	private static bool _leftAccepted;
	private static bool _rightAccepted;
	private static bool _closing;
	private static bool _pickerShown;
	private static int _pickerCursor;
	private static int _firstCard;
	private static List<(string Text, bool Valid)> _saves = new();
	private static int _ownSave = -1;
	private static Dictionary<int, uint> _portraits = new();
	private static Prompts _prompts;
	private static bool _connecting;
	private static Entered _entered;
	private static bool _peer;

	/// <summary>The screen's state as last stated, or null before its first enter.</summary>
	public static State? Current =>
		_screen == 0u
			? null
			: new State(_leftAccepted, RightFocus(), _rightAccepted, _pickerShown, _pickerCursor, _saves,
				_firstCard, _closing, _ownSave, _portraits, _prompts, _connecting, _entered, _peer);

	/// <summary>
	/// `@Coop.Enter`: screen (hex), role, then 0|1 for player two present, hero, child, child off its level,
	/// changed, then the two user indexes. A different screen object starts with the picker closed. The prompts and
	/// the connecting line are not cleared: the enter's own calls state them around it.
	/// </summary>
	public static void Enter(Engine_UiModel.GuiNativeCall call)
	{
		uint screen = Hex(call.Argument(0).Text);
		if (screen != _screen)
		{
			_pickerShown = false;
			_pickerCursor = 0;
			_firstCard = 0;
			_saves = new List<(string Text, bool Valid)>();
			_ownSave = -1;
			_portraits = new Dictionary<int, uint>();
		}

		_screen = screen;
		_entered = new Entered(Int(call.Argument(1).Text), call.Argument(2).Text == "1", call.Argument(3).Text == "1",
			call.Argument(4).Text == "1", call.Argument(5).Text == "1", call.Argument(6).Text == "1",
			Int(call.Argument(7).Text), Int(call.Argument(8).Text));
		_leftAccepted = false;
		_rightAccepted = false;
		_closing = false;
		_peer = false;
	}

	/// <summary>`@Coop.Accepted`: map (hex), the page's name prefix, 0|1.</summary>
	public static void Accepted(Engine_UiModel.GuiNativeCall call)
	{
		string page = call.Argument(1).Text;
		bool accepted = call.Argument(2).Text == "1";
		if (page.Contains("RightPage", System.StringComparison.Ordinal))
		{
			_rightAccepted = accepted;
		}
		else if (page.Contains("LeftPage", System.StringComparison.Ordinal))
		{
			_leftAccepted = accepted;
		}
	}

	/// <summary>`@Coop.Prompts`: screen (hex), source 0|1|2, chosen, signed in, ask sign-in (each 0|1).</summary>
	public static void Prompt(Engine_UiModel.GuiNativeCall call) =>
		_prompts = new Prompts(Int(call.Argument(1).Text), call.Argument(2).Text == "1",
			call.Argument(3).Text == "1", call.Argument(4).Text == "1");

	/// <summary>`@Coop.Connecting`: screen (hex), 0|1.</summary>
	public static void Connecting(Engine_UiModel.GuiNativeCall call) =>
		_connecting = call.Argument(1).Text == "1";

	/// <summary>`@Coop.Peer`: screen (hex), 1 — the partner is present (the Update stub set +296).</summary>
	public static void Peer(Engine_UiModel.GuiNativeCall call) => _peer = call.Argument(1).Text == "1";

	/// <summary>`@Coop.Exit`: screen (hex) — the screen's OnExit ran; its picker is down with it.</summary>
	public static void Exit(Engine_UiModel.GuiNativeCall call) => _pickerShown = false;

	/// <summary>`@Coop.Closing`: screen (hex).</summary>
	public static void Closing(Engine_UiModel.GuiNativeCall call) => _closing = true;

	/// <summary>`@CoopPicker.Shown`: screen (hex), 0|1.</summary>
	public static void PickerShown(Engine_UiModel.GuiNativeCall call) =>
		_pickerShown = call.Argument(1).Text == "1";

	/// <summary>`@CoopPicker.Cursor`: screen (hex), the save the cursor is on.</summary>
	public static void PickerCursor(Engine_UiModel.GuiNativeCall call) =>
		_pickerCursor = Int(call.Argument(1).Text);

	/// <summary>
	/// `@CoopPicker.Open`: screen (hex), first card, saves, cursor, a bit per save whose header
	/// parsed, the save the cursor steps over (-1 none), then each save's card text. The later
	/// portraits follow it (<see cref="PickerPortrait"/>).
	/// </summary>
	public static void PickerOpen(Engine_UiModel.GuiNativeCall call)
	{
		_firstCard = Int(call.Argument(1).Text);
		int count = Int(call.Argument(2).Text);
		_pickerCursor = Int(call.Argument(3).Text);
		uint valid = uint.TryParse(call.Argument(4).Text, NumberStyles.Integer, CultureInfo.InvariantCulture,
			out uint bits) ? bits : 0u;
		_ownSave = Int(call.Argument(5).Text);
		var saves = new List<(string Text, bool Valid)>(count);
		for (int i = 0; i < count && i < 32; ++i)
		{
			saves.Add((call.Argument(6 + i).Text, (valid & (1u << i)) != 0u));
		}

		_saves = saves;
		_portraits = new Dictionary<int, uint>();
	}

	/// <summary>`@CoopPicker.Portrait`: screen (hex), save, texture hash (hex).</summary>
	public static void PickerPortrait(Engine_UiModel.GuiNativeCall call) =>
		_portraits[Int(call.Argument(1).Text)] = Hex(call.Argument(2).Text);

	/// <summary>The right page's focused row: the pickbox the row cursor is on, -1 for none.</summary>
	private static int RightFocus()
	{
		for (int k = 0; k < 3; ++k)
		{
			if (Engine_UiRowWidgets.IsSelected(RightPickbox + (k + 1).ToString(CultureInfo.InvariantCulture)))
			{
				return k;
			}
		}

		return -1;
	}

	private static uint Hex(string text) =>
		uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint value) ? value : 0u;

	private static int Int(string text) =>
		int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : 0;
}
