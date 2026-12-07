namespace Refii.Titles.Fable3;

using System.Collections.Generic;
using Godot;
using Refii.Text;
using Refii.Mods;
using Refii.Ui;

/// <summary>
/// Fable 3's boxes, drawn from the model the `GUI.*` natives fill (<see cref="Fable3GuiNatives"/>):
/// the front message or question box, the intermission card and the menu box. The counters and
/// timers are hud.bgf's `CornerBox`, on the shared HUD view (<see cref="Fable3Hud"/>).
/// </summary>
/// <remarks>
/// GODOT TAKES THE PAD; THE GUEST'S OWN ANSWER RUNS. For the boxes Godot owns (questions, the
/// numeric adjuster, messages, quest boxes, notices, the pause screen's message box) and the menu
/// box, the guest's pad handlers do nothing (display_box_hooks.cpp); a press here becomes the
/// guest tick action <see cref="Fable3BoxAnswers"/> names, which the guest's thread hands to the
/// box's own answer function — so the reply still reaches the scripts through the guest's message
/// bus, and the box still closes on the guest's own lifetime (@Box.Close). What it draws is the
/// box's own text; the labels are the box's stated overrides or the guest's defaults (GUI_YES /
/// GUI_NO, GUI_DIALOG_ACCEPT), each behind the shared keycap for its button
/// (<see cref="Fable3Prompts"/>).
///
/// THE LOOK IS FABLE 3'S OWN BOX ART, THE PLACE IS OURS: every box stands in the black band and gold
/// lines of `querybox.bgf` (a question) or `messageboxmulti.bgf` (everything else), read in place from
/// the player's banks and fitted to its text (<see cref="Fable3BoxFrame"/>), centred in the seat it
/// belongs to — a box one player owns stands in that player's half while the screen is split. Laid
/// out in a 720-high reference and scaled with the seat so the text stays legible at any size. Where
/// the art is not in the banks the band is a plain dark panel, so the box still reads.
/// </remarks>
public partial class Fable3Boxes : Control
{
	private const float ReferenceHeight = Fable3BoxFrame.ReferenceHeight;

	/// <summary>The intermission strip's space around its line.</summary>
	private const float Padding = 16f;

	/// <summary>The band where the box art is not in the banks.</summary>
	private static readonly Color Panel = new(0f, 0f, 0f, 0.7f);
	private static readonly Color TitleColour = new(Fable3BoxFrame.TitleColour.R, Fable3BoxFrame.TitleColour.G, Fable3BoxFrame.TitleColour.B);
	private static readonly Color Disabled = new(0.6f, 0.6f, 0.6f);

	private readonly Fable3GuiNatives _natives;
	private UiFont? _font;
	private string _culture = string.Empty;
	private ulong _drawn = ulong.MaxValue;
	private (bool Split, bool Stacked, Vector2 Window, bool Mounted) _seatsDrawn;

	public Fable3Boxes(Fable3GuiNatives natives) => _natives = natives;

	public override void _Ready()
	{
		SetAnchorsPreset(LayoutPreset.FullRect);
		MouseFilter = MouseFilterEnum.Ignore;
		Engine_UiHostScreens.Books = OpenHostScreen;

		var layer = new CanvasLayer { Name = "OverLoading", Layer = Engine_UiLoadingScreen.ConsoleLayer };
		_overLoading = new Control { Name = "RefiiBoxes", MouseFilter = MouseFilterEnum.Ignore };
		_overLoading.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		_overLoading.Draw += DrawOverLoading;
		layer.AddChild(_overLoading);
		AddChild(layer);
	}

	public override void _ExitTree()
	{
		if (Engine_UiHostScreens.Books == OpenHostScreen)
		{
			Engine_UiHostScreens.Books = null;
		}
	}

	public override void _Process(double delta)
	{
		if (_culture != Engine_GameCulture.Current)
		{
			_culture = Engine_GameCulture.Current;
			Engine_UiFontLibrary fonts = Fable3Fonts.For(_culture);
			Fable3Prompts.UseFonts(fonts);
			_font = fonts.Get(UiFontBucket.Normal);
			QueueRedraw();
		}

		Engine_UiGuiBoxes boxes = _natives.Boxes;
		// The game's own dialog or menu box comes first; its headline, counters and messages do not hold Refii's off.
		// A system message box the guest waits on is the console's and stands over them (the guest cannot
		// step until it is answered).
		bool guestBox = (boxes.Boxes.Count != 0 || boxes.Menu is not null) && !Engine_UiSystemBoxes.Up;
		GuestUp = guestBox;
		bool guestUp = Refii.Host.HostBridge.IsGuestUp;
		string? refiiShown = RefiiShown();
		RefiiUp = !guestBox && guestUp && refiiShown is not null;
		bool hasFont = _font is not null;
		if (!System.String.Equals(refiiShown, _lastLoggedRefiiShown, System.StringComparison.Ordinal) ||
			guestBox != _lastLoggedGuestBox ||
			guestUp != _lastLoggedGuestUp ||
			hasFont != _lastLoggedHasFont)
		{
			_lastLoggedRefiiShown = refiiShown;
			_lastLoggedGuestBox = guestBox;
			_lastLoggedGuestUp = guestUp;
			_lastLoggedHasFont = hasFont;
			string state = $"{refiiShown ?? "none"} guestBox={guestBox} guestUp={guestUp} font={hasFont}";
			_refiiState = state;
			GD.Print($"[fable3-boxes] refii: {state}");
		}
		// A box a mod's menu row raises draws and answers over the menu; the menu takes the pad otherwise.
		bool menuInput = !guestBox && !RefiiUp;
		bool menuUp = DriveModMenu(delta, menuInput);
		WatchModWheel();
		if (RefiiUp)
		{
			AnswerRefii(delta);
		}
		else if (!menuUp)
		{
			Answer(boxes, delta);
		}

		// The router gives the pad to a showing box (not an intermission) before the TopBox, and the
		// menu box takes A; the hook checks the guest's own queues again (PadTakenAheadOfTopBox).
		DriveTopBox(Refii.Game.GameInput.Seen(Fable3ActingPlayer.PadOf(Fable3ActingPlayer.One)).Buttons, !RefiiUp && !menuUp && _natives.FrontOwned is null &&
			boxes.Menu is null && Refii.Host.HostBridge.IsGuestUp && !Fable3HostOptions.IsOpen, delta);

		string shown = RefiiUp ? refiiShown ?? string.Empty : string.Empty;
		bool overLoading = RefiiUp && Engine_UiLoadingScreen.Up;
		// A box stands in its owner's half while the screen is split, and wears the art once the banks are mounted.
		var seats = (Refii.Core.Engine_Views.Split, Refii.Core.Engine_Views.Stacked, GetViewportRect().Size,
			Refii.Assets.Engine_GameAssets.Instance is { IsMounted: true });
		if (boxes.Generation != _drawn || shown != _refiiDrawn || seats != _seatsDrawn || overLoading != _isOverLoading)
		{
			_drawn = boxes.Generation;
			_refiiDrawn = shown;
			_seatsDrawn = seats;
			_isOverLoading = overLoading;
			QueueRedraw();
			_overLoading?.QueueRedraw();
		}
	}

	// ---------------------------------------------------------------- Refii's own boxes
	// A mod's menu box (Engine_UiModMenuBox), and the host's questions and notices (Engine_UiHostBoxes: a mod's
	// message box, the co-op and mod questions), drawn as Fable 3's own boxes when the game shows none; the
	// pad is held from the game meanwhile (Fable3Input, RefiiUp).

	/// <summary>A Refii box is up and has the pad.</summary>
	public static bool RefiiUp { get; private set; }

	/// <summary>The game's own box (a dialog, question or menu box) is up and drawn here.</summary>
	public static bool GuestUp { get; private set; }

	private string _refiiDrawn = string.Empty;
	private string _refiiState = string.Empty;
	private string? _lastLoggedRefiiShown = string.Empty;
	private bool _lastLoggedGuestBox;
	private bool _lastLoggedGuestUp;
	private bool _lastLoggedHasFont;

	/// <summary>
	/// Refii's boxes while a loading screen is up: drawn on <see cref="Engine_UiLoadingScreen.ConsoleLayer"/>, over the
	/// loading picture, as the console's own system box stands over the title's frame (they take the pad, so they
	/// must be seen). The guest's own boxes stay on this layer, under the loading screen.
	/// </summary>
	private Control? _overLoading;
	private bool _isOverLoading;

	/// <summary>Where this surface's drawing goes: this control, or <see cref="_overLoading"/> while it draws.</summary>
	private CanvasItem? _penOverride;
	private CanvasItem Pen => _penOverride ?? this;

	private void DrawOverLoading()
	{
		if (_overLoading is null)
		{
			return;
		}

		Fable3Prompts.Begin(_overLoading);
		if (!_isOverLoading || !RefiiUp || _font is null)
		{
			return;
		}

		_menuRows.Clear();
		_prompts.Clear();
		_penOverride = _overLoading;
		try
		{
			DrawRefii(Engine_BabelBookWatcher.Current);
		}
		finally
		{
			_penOverride = null;
		}
	}

	/// <summary>What Refii shows now, as a key that changes when it does; null for nothing.</summary>
	private static string? RefiiShown()
	{
		if (Engine_UiModMenuBox.Active is { Menu: { } menu } box)
		{
			return "menu:" + box.Id + ":" + menu.Highlight + ":" + menu.Text.GetHashCode() + ":" + menu.Options.Count;
		}

		if (Engine_UiHostBoxes.Question is { } question)
		{
			return "question:" + question.GetHashCode() + ":" + (Engine_UiHostBoxes.ThirdCaption?.GetHashCode() ?? 0);
		}

		return Engine_UiHostBoxes.Notice is { } notice ? "notice:" + notice.GetHashCode() : null;
	}

	private void AnswerRefii(double delta)
	{
		// The host's own boxes are for whoever is at the screen: either local player's pad answers.
		uint pressed = _edges.Pressed(Fable3ActingPlayer.One, PadDown(Fable3ActingPlayer.One)) |
			_edges.Pressed(Fable3ActingPlayer.Two, PadDown(Fable3ActingPlayer.Two));
		bool a = (pressed & Refii.Game.GameInput.ButtonA) != 0;
		bool b = (pressed & Refii.Game.GameInput.ButtonB) != 0;
		bool x = (pressed & Refii.Game.GameInput.ButtonX) != 0;
		if (Engine_UiModMenuBox.Active is { } box)
		{
			int direction = (pressed & Refii.Game.GameInput.DpadDown) != 0 ? 1 : (pressed & Refii.Game.GameInput.DpadUp) != 0 ? -1 : 0;
			box.Drive(delta, direction, a, b);
			if (a || b)
			{
				Refii.Core.Engine_TitleGame.Active.Input.HoldUntilReleased();
			}

			return;
		}

		if (Engine_UiHostBoxes.Question is not null)
		{
			// X is the third answer of a question that has one (a guest's three-button system box).
			bool third = x && Engine_UiHostBoxes.ThirdCaption is not null;
			if (a || b || third)
			{
				Engine_UiHostBoxes.Answer(a ? 0 : b ? 1 : 2);
				Refii.Core.Engine_TitleGame.Active.Input.HoldUntilReleased();
			}

			return;
		}

		if (Engine_UiHostBoxes.Notice is not null && (a || b))
		{
			Engine_UiHostBoxes.Dismiss();
			Refii.Core.Engine_TitleGame.Active.Input.HoldUntilReleased();
		}
	}

	/// <summary>The host's own boxes are for whoever is at the screen: the whole window, either player's pad.</summary>
	private void DrawRefii(Engine_BabelDatabase? strings)
	{
		if (Engine_UiModMenuBox.Active is { Menu: { } menu })
		{
			DrawMenu(menu, strings);
			return;
		}

		if (Engine_UiHostBoxes.Question is not null)
		{
			var prompts = new List<(string, string)>
			{
				("A", Engine_UiHostBoxes.AcceptCaption ?? Label(null, "GUI_YES", strings)),
				("B", Engine_UiHostBoxes.CancelCaption ?? Label(null, "GUI_NO", strings)),
			};
			if (Engine_UiHostBoxes.ThirdCaption is { } third)
			{
				prompts.Add(("X", third));
			}

			Engine_UiHostBoxes.Said asked = Engine_UiHostBoxes.QuestionSaid;
			DrawBox(Fable3BoxFrame.Kind.Question, 0, Engine_UiHostBoxes.PageTitle ?? asked.Title, asked.Text, prompts);
			return;
		}

		if (Engine_UiHostBoxes.Notice is not null)
		{
			Engine_UiHostBoxes.Said told = Engine_UiHostBoxes.NoticeSaid;
			DrawBox(Fable3BoxFrame.Kind.Message, 0, told.Title, told.Text,
				new List<(string, string)> { ("A", Label(null, "GUI_DIALOG_ACCEPT", strings)) });
		}
	}

	/// <summary>The box last answered and how long ago: one answer per box until the guest drops it.</summary>
	private uint _answered;
	private double _answeredAge;

	/// <summary>Each local player's presses, on that player's own pad.</summary>
	private readonly Fable3ActingPlayer.Edges _edges = new();

	/// <summary>The buttons down on local <paramref name="player"/>'s pad (GameInput.Seen: every source folded).</summary>
	private static uint PadDown(int player) => Refii.Game.GameInput.Seen(Fable3ActingPlayer.PadOf(player)).Buttons;

	/// <summary>The answer is the guest's to act on; a second press inside this is the same press.</summary>
	private const double AnswerLatch = 0.5;

	/// <summary>
	/// Reads each local player's pad for the menu box or the front owned box and posts the answer as
	/// the player who pressed (<see cref="Fable3ActingPlayer"/>): the box's own handler decides whose
	/// press counts (its owner `+28`, the adjuster's `+200`).
	/// </summary>
	private ulong _cachedLocalCoopGuestFrame = ulong.MaxValue;
	private bool _cachedLocalCoop;

	private void Answer(Engine_UiGuiBoxes boxes, double delta)
	{
		ulong gf = Refii.Core.Engine_GuestFrame.Frame;
		if (gf != _cachedLocalCoopGuestFrame || Refii.Core.Engine_GuestFrame.Changed)
		{
			_cachedLocalCoopGuestFrame = gf;
			_cachedLocalCoop = Refii.Core.Engine_TitleGame.Active.LocalCoop;
		}

		uint downOne = PadDown(Fable3ActingPlayer.One);
		uint downTwo = Fable3ActingPlayer.Heard(Fable3ActingPlayer.Two, PadDown(Fable3ActingPlayer.Two),
			_cachedLocalCoop);
		uint pressedOne = _edges.Pressed(Fable3ActingPlayer.One, downOne);
		uint pressedTwo = _edges.Pressed(Fable3ActingPlayer.Two, downTwo);
		_answeredAge += delta;
		if (boxes.Menu is { } pointed && Refii.Host.HostBridge.IsGuestUp && !Fable3HostOptions.IsOpen && PointMenu(pointed))
		{
			return;
		}

		if (!Refii.Host.HostBridge.IsGuestUp || Fable3HostOptions.IsOpen)
		{
			return;
		}

		if (boxes.Menu is null && _natives.FrontOwned is { Kind: "card", Box.Buttons: { ShowA: true, HoldA: true } } held)
		{
			// The card's handler has no player test (display_box_hooks.cpp): whoever holds fills it.
			int holder = Fable3ActingPlayer.Holder((downOne & Refii.Game.GameInput.ButtonA) != 0, PointerHolds("A"),
				(downTwo & Refii.Game.GameInput.ButtonA) != 0);
			HoldCard(held, holder != 0, delta, holder != 0 ? holder : Fable3ActingPlayer.One);
		}
		else
		{
			_holding = 0u;
		}

		// Each player's press, player one's first. On the menu box either player moves and cancels
		// and only player one selects: its mapper turns 72 into the select for player 1 alone
		// (`cmpwi r11,0x48` / `cmpwi r4,1` / `li r29,0x1C`, TU3 0x82B512CC..0x82B512DC / disc
		// 0x82B133D4..0x82B133E4) — Fable3BoxAnswers.MenuPick answers nothing for player two.
		AnswerAs(boxes, Fable3ActingPlayer.One, pressedOne);
		AnswerAs(boxes, Fable3ActingPlayer.Two, pressedTwo);
	}

	/// <summary>One player's presses on the menu box or the front owned box.</summary>
	private void AnswerAs(Engine_UiGuiBoxes boxes, int player, uint pressedBits)
	{
		if (pressedBits == 0u)
		{
			return;
		}

		// An end screen with no box in front of it: the epilogue's close, the credits' skip.
		if (boxes.Menu is null && _natives.FrontOwned is null &&
			Fable3EndScreens.Answer((pressedBits & Refii.Game.GameInput.ButtonA) != 0, (pressedBits & Refii.Game.GameInput.ButtonB) != 0, player) is { } end)
		{
			Post(end, 0u);
			return;
		}

		var press = new Fable3BoxAnswers.Press(
			(pressedBits & Refii.Game.GameInput.ButtonA) != 0, (pressedBits & Refii.Game.GameInput.ButtonB) != 0,
			(pressedBits & Refii.Game.GameInput.ButtonX) != 0, (pressedBits & Refii.Game.GameInput.ButtonY) != 0,
			(pressedBits & Refii.Game.GameInput.DpadUp) != 0, (pressedBits & Refii.Game.GameInput.DpadDown) != 0,
			(pressedBits & Refii.Game.GameInput.DpadLeft) != 0, (pressedBits & Refii.Game.GameInput.DpadRight) != 0);

		if (boxes.Menu is { } menu)
		{
			if (press.Up || press.Down)
			{
				menu.Highlight = Fable3BoxAnswers.MenuStep(menu.Highlight, menu.Options.Count, press.Down);
				QueueRedraw();
			}
			else if (press.A && menu.Options.Count > 0 && Fable3BoxAnswers.MenuPick(menu.Highlight, player) is { } pick)
			{
				Post(pick, 0u);
			}
			else if (press.B && menu.Cancelable)
			{
				Post(Fable3BoxAnswers.MenuCancel(player), 0u);
			}

			return;
		}

		if (_natives.FrontOwned is not { } front)
		{
			return;
		}

		if (front.Kind == "adjuster" && boxes.Adjusting is not null && (press.Left || press.Right || press.Up || press.Down))
		{
			// The value is Godot's until the answer: it is stored where the guest's answer reads it.
			if (boxes.StepAdjuster(press.Right || press.Up))
			{
				QueueRedraw();
			}

			return;
		}

		if (front.Address == _answered && _answeredAge < AnswerLatch)
		{
			return;
		}

		string? action = Fable3BoxAnswers.ForBox(front.Kind, front.Address, press, boxes.Adjusting?.Value ?? 0, front.Download, player,
			front.Box.Buttons is { HoldA: true });
		if (action is not null)
		{
			Post(action, front.Address);
		}
	}

	// ---------------------------------------------------------------- the held info card
	// A card whose A must be held fills on Godot's clock (Fable3BoxAnswers.CardHoldSeconds) while
	// the pad's A, its key, or the mouse on the drawn A prompt is held, and drains when let go, as
	// the guest's own fill did; the step it reaches full posts the accept once
	// (display_box_hooks.cpp: PostButtonAnswer(1)). The card stays until its script removes it.

	private readonly Engine_UiHoldMeter _cardHold = new(Fable3BoxAnswers.CardHoldSeconds);
	private uint _holding;

	private void HoldCard(Fable3GuiNatives.OwnedBox card, bool held, double delta, int player)
	{
		if (_holding != card.Address)
		{
			_holding = card.Address;
			_cardHold.Reset();
		}

		float before = _cardHold.Progress;
		if (_cardHold.Step(delta, held))
		{
			Post(Fable3BoxAnswers.CardHold(card.Address, player), 0u);
		}

		if (_cardHold.Progress != before)
		{
			QueueRedraw();
		}
	}

	/// <summary>The fill of the held card <paramref name="box"/> as drawn, or -1 for a box with no hold.</summary>
	private float HoldShown(Engine_UiGuiBoxes.Box box)
	{
		if (box.Buttons is not { ShowA: true, HoldA: true })
		{
			return -1f;
		}

		return _natives.FrontOwned is { } front && ReferenceEquals(front.Box, box) && _holding == front.Address ? _cardHold.Progress : 0f;
	}

	/// <summary>The left button held down on this surface's drawn <paramref name="button"/> prompt, the menus' pointer free.</summary>
	private bool PointerHolds(string button) =>
		Engine_UiPointer.Free && Engine_UiInputMode.KeyboardMouse && Input.IsMouseButtonPressed(MouseButton.Left) &&
		Fable3Prompts.ButtonAt(_prompts, Engine_UiPointer.LocalTo(this)) == button;

	/// <summary>The prompts as last drawn, in this control's space.</summary>
	private readonly List<(Rect2 Rect, string Button)> _prompts = new();

	// ---------------------------------------------------------------- the TopBox's A and Y
	// The TopBox's buttons are its own input's (topbox_answer.cpp): their going down and up is handed
	// to it, and it decides — the message it shows, player one's pad, press or hold, the moving hero.
	// Only while the message up shows that button and nothing of Godot's or the guest's ahead of the
	// TopBox has the pad; a button handed down is always handed up. A button the message asks to be
	// held fills on Godot's clock (Fable3TopBoxHold) and its fill is stated back.

	private readonly bool[] _topBoxDown = new bool[2];
	private readonly Fable3TopBoxHold _topBoxHold = new();
	private readonly List<string> _topBoxLevers = new();

	private void DriveTopBox(uint down, bool open, double delta)
	{
		Fable3UiStatements.TopBoxMessage? up = Fable3UiStatements.TopBox.Current;
		for (int i = 0; i < 2; ++i)
		{
			bool a = i == 0;
			bool held = (down & (a ? Refii.Game.GameInput.ButtonA : Refii.Game.GameInput.ButtonY)) != 0;
			if (held && !_topBoxDown[i] && open && up is { } message && (a ? message.ShowA : message.ShowY))
			{
				_topBoxDown[i] = true;
				Refii.Host.HostBridge.PostFrontEndAction(Fable3BoxAnswers.TopBox(a, true, Fable3ActingPlayer.One));
			}
			else if (!held && _topBoxDown[i])
			{
				_topBoxDown[i] = false;
				Refii.Host.HostBridge.PostFrontEndAction(Fable3BoxAnswers.TopBox(a, false, Fable3ActingPlayer.One));
			}
		}

		_topBoxLevers.Clear();
		_topBoxHold.Step(delta, up?.Id ?? 0u,
			new Fable3TopBoxHold.Button(up is { ShowA: true, HoldA: true }, _topBoxDown[0], Fable3UiStatements.TopBoxHeld[0]),
			new Fable3TopBoxHold.Button(up is { ShowY: true, HoldY: true }, _topBoxDown[1], Fable3UiStatements.TopBoxHeld[1]),
			Fable3ActingPlayer.One, _topBoxLevers);
		foreach (string lever in _topBoxLevers)
		{
			Refii.Host.HostBridge.PostFrontEndAction(lever);
		}
	}

	/// <summary>The menu box's rows as last drawn, top to bottom, in this control's space.</summary>
	private readonly List<Rect2> _menuRows = new();
	private Vector2 _pointerAt;

	/// <summary>
	/// THE POINTER ON THE MENU BOX. Its highlight is Godot's and its pick is a stated row
	/// (<see cref="Fable3BoxAnswers.MenuPick"/>: the guest's own highlight then select), so the
	/// pointer needs no walk: moving onto a row highlights it, a click on a row picks that row.
	/// A pointer at rest sets nothing, so the pad's steps stand until the mouse moves again.
	/// The pointer's player (<see cref="Fable3ActingPlayer.Pointer"/>). True when a click picked.
	/// </summary>
	private bool PointMenu(Engine_UiGuiBoxes.MenuBoxModel menu)
	{
		if (!Engine_UiPointer.Free || !Engine_UiInputMode.KeyboardMouse)
		{
			return false;
		}

		Vector2 at = Engine_UiPointer.LocalTo(this);
		bool moved = at.DistanceSquaredTo(_pointerAt) > 4f;
		if (moved)
		{
			_pointerAt = at;
		}

		int row = Fable3BoxAnswers.RowAt(_menuRows, at);
		if (row < 0 || row >= menu.Options.Count)
		{
			return false;
		}

		if (Engine_UiPointer.LeftPressed && Fable3BoxAnswers.MenuPick(row, Fable3ActingPlayer.Pointer) is { } pick)
		{
			Engine_UiPointer.TakeLeft();
			menu.Highlight = row;
			Post(pick, 0u);
			QueueRedraw();
			return true;
		}

		if (moved && menu.Highlight != row)
		{
			menu.Highlight = row;
			QueueRedraw();
		}

		return false;
	}

	private void Post(string action, uint address)
	{
		Refii.Host.HostBridge.PostFrontEndAction(action);
		_answered = address;
		_answeredAge = 0.0;
		// The press that answered is not a press on whatever the guest shows next.
		Refii.Core.Engine_TitleGame.Active.Input.HoldUntilReleased();
		GD.Print($"[fable3-boxes] answered: {action}");
	}

	public override void _Draw()
	{
		Fable3Prompts.Begin(this);
		if (!_isOverLoading)
		{
			_menuRows.Clear();
			_prompts.Clear();
		}

		if (_font is null)
		{
			return;
		}

		Engine_UiGuiBoxes boxes = _natives.Boxes;
		Vector2 size = GetViewportRect().Size;
		float scale = size.Y / ReferenceHeight;
		Engine_BabelDatabase? strings = Engine_BabelBookWatcher.Current;
		if (ModMenuUp && !(boxes.Boxes.Count != 0 || boxes.Menu is not null))
		{
			DrawModMenu(strings);
		}

		if (ModWheel.OpenPlayer != 0)
		{
			DrawModWheels(size, scale, strings);
		}

		if (RefiiUp)
		{
			if (!_isOverLoading)
			{
				DrawRefii(strings);
			}

			return;
		}

		if (!boxes.Any)
		{
			return;
		}

		Engine_UiGuiBoxes.Box? card = null;
		Engine_UiGuiBoxes.Box? front = null;
		foreach (Engine_UiGuiBoxes.Box box in boxes.Boxes)
		{
			if (_natives.IsIntermission(box))
			{
				card ??= box;
			}
			else
			{
				front ??= box;
			}
		}

		if (card is not null)
		{
			DrawIntermission(card, size, scale);
		}

		if (boxes.Menu is { } menu)
		{
			DrawMenu(menu, strings);
		}
		else if (front is not null)
		{
			// A box one player's pad answers (its owner, display_box_hooks.cpp) in that player's glyphs and half.
			int owner = _natives.OwnerOf(front);
			using (Engine_UiKeyGlyphs.Surface(owner))
			{
				DrawFront(front, owner, strings);
			}
		}
	}

	private void DrawFront(Engine_UiGuiBoxes.Box box, int owner, Engine_BabelDatabase? strings)
	{
		var buttons = new List<(string Button, string Label)>();
		if (_natives.OwnedKind(box) is "card" or "buttons" && box.Buttons is { } stated)
		{
			// The info card and the button box: the title and the labels they state (the button box
			// states none: GUI_ACCEPTANCE_BOX, its script's accept and help), each behind its button.
			if (stated.ShowA)
			{
				buttons.Add(("A", Label(stated.AcceptText, "GUI_DIALOG_ACCEPT", strings)));
			}

			if (stated.ShowY)
			{
				buttons.Add(("Y", Label(stated.HelpText, "GUI_DIALOG_HELP", strings)));
			}

			string heading = box.Title.Length == 0 ? string.Empty : Label(box.Title, box.Title, strings);
			DrawBox(Fable3BoxFrame.Kind.Message, owner, heading, box.Text, buttons, HoldShown(box));
			return;
		}

		if (box.Kind == Engine_UiGuiBoxes.BoxKind.Question)
		{
			buttons.Add(("A", Label(box.Buttons?.AcceptText, "GUI_YES", strings)));
			buttons.Add(("B", Label(box.Buttons?.HelpText, "GUI_NO", strings)));
		}
		else
		{
			// A box stated without its A (TU3's non-interactive message box) draws no prompt row.
			if (box.Buttons is not { ShowA: false })
			{
				buttons.Add(("A", Label(null, "GUI_DIALOG_ACCEPT", strings)));
			}

			if (box.Kind == Engine_UiGuiBoxes.BoxKind.Adjuster)
			{
				// sub_8281C638(box, 0): B finishes it without the value (event 70).
				buttons.Add(("B", Label(null, "GUI_DIALOG_BACK", strings)));
			}

			// The download form: sub_8281AFA8 shows `paper.MessageBox.Action` and names its X
			// button by the tag at box+36 (0x8281B048 / 0x8281B07C); X (76) is taken only then
			// (sub_8281B390 at 0x8281B410) and opens the marketplace itself.
			if (box.AcceptCaption.Length > 0)
			{
				buttons.Add(("X", Label(box.AcceptCaption, "GUI_DIALOG_ACCEPT", strings)));
			}
		}

		// The adjuster's value is Godot's until it answers: shown under the question.
		string body = box.Kind == Engine_UiGuiBoxes.BoxKind.Adjuster && _natives.Boxes.Adjusting is { } adjusting
			? box.Text + "\n" + adjusting.Display
			: box.Text;
		DrawBox(box.Kind == Engine_UiGuiBoxes.BoxKind.Question ? Fable3BoxFrame.Kind.Question : Fable3BoxFrame.Kind.Message,
			owner, box.Title, body, buttons);
	}

	// ---------------------------------------------------------------- the box template
	// One template for every box this surface draws (the guest's boxes, its menu box, Refii's questions,
	// notices and mod menus): the frame (Fable3BoxFrame) fitted to the box's text in its seat, the title
	// above the top line, the text or rows in the band, the prompts under the bottom line.

	/// <summary>A seat's place: its centre in this control's space and its pixels per canvas unit, and its size in canvas units.</summary>
	private readonly record struct Seat(Vector2 Centre, float Scale, float Width, float Height)
	{
		/// <summary>A canvas point (y up, about the band's middle) in this control's space.</summary>
		public Vector2 At(float x, float y) => Centre + (new Vector2(x, -y) * Scale);
	}

	/// <summary>
	/// The seat a box of <paramref name="owner"/> stands in: that player's half while split, else the whole window.
	/// A box on the whole window while split stands over both halves: the window's dim is drawn first, under it.
	/// </summary>
	private Seat SeatOf(int owner)
	{
		Vector2 window = GetViewportRect().Size;
		Engine_UiSeats.Seat seat = owner is Fable3ActingPlayer.One or Fable3ActingPlayer.Two
			? Engine_UiSeats.For(owner, Refii.Core.Engine_Views.Split)
			: Engine_UiSeats.Seat.Whole;
		if (Engine_UiSeats.CoversBothHalves(seat, Refii.Core.Engine_Views.Split))
		{
			Pen.DrawRect(new Rect2(Vector2.Zero, window), Fable3ListScreen.WindowDim);
		}

		Engine_UiSeats.Frame frame = Engine_UiSeats.Of(window, seat);
		float scale = Fable3BoxFrame.SeatScale(frame.Window.Y, window.Y);
		return new Seat(frame.Origin + (frame.Window * 0.5f), scale, frame.Window.X / scale, frame.Window.Y / scale);
	}

	/// <summary>The box template, with the art this surface has loaded.</summary>
	private readonly Fable3BoxPainter _painter = new("fable3-boxes");

	/// <summary>Where <paramref name="seat"/> stands a box, for the template.</summary>
	private static Fable3BoxPainter.Spot SpotOf(Seat seat) => new(seat.Centre, seat.Scale, seat.Width, seat.Height);

	/// <summary>A message or a question: the box template in <paramref name="owner"/>'s seat.</summary>
	private void DrawBox(Fable3BoxFrame.Kind kind, int owner, string title, string body, List<(string Button, string Label)> buttons,
		float hold = -1f) =>
		_painter.Box(Pen, _font!, SpotOf(SeatOf(owner)), kind, title, body, buttons, hold, _prompts);

	/// <summary>One row of a box's list: its label, whether it can be picked, and its indent in canvas units.</summary>
	private readonly record struct Row(string Label, bool Enabled, float Indent);

	/// <summary>
	/// A box's list on the whole window: the title above the band, the rows in it — centred on the
	/// box's centre line as a choice list, or from the column's left with their indents — the
	/// highlighted one under the boxes' cursor, and Back under the band when it closes. Each row's
	/// rect goes to <paramref name="rects"/> for the pointer.
	/// </summary>
	private void DrawList(string title, IReadOnlyList<Row> rows, int highlight, bool centred, string? back, List<Rect2>? rects)
	{
		Seat seat = SeatOf(0);
		UiFont font = _font!;
		float line = font.Font.LineHeight;
		float pitch = line * 1.4f;
		float column = Fable3BoxFrame.Across(seat.Width).Column;
		float titleHeight = Fable3BoxPainter.TitleHeight(font, title, column);
		var buttons = new List<(string Button, string Label)>();
		if (back is not null)
		{
			buttons.Add(("B", back));
		}

		int promptRows = Fable3BoxFrame.Rows(buttons.ConvertAll(prompt => prompt.Button));
		float listHeight = System.Math.Max(rows.Count, 1) * pitch;
		Fable3BoxFrame.Fit fit = Fable3BoxFrame.FitFor(Fable3BoxFrame.Kind.Message, listHeight, titleHeight, promptRows,
			Fable3BoxPainter.PromptPitch(font), seat.Width, seat.Height);
		(float above, float below) = Fable3BoxPainter.Outside(font, titleHeight, promptRows);
		_painter.Frame(Pen, SpotOf(seat), fit, above, below);
		Fable3BoxPainter.Title(Pen, font, SpotOf(seat), fit, title, titleHeight);

		// Rows past what the band holds are drawn closer (the fit's text scale), never off the band.
		float scale = fit.TextScale;
		float rowPitch = pitch * scale;
		float top = rows.Count * rowPitch * 0.5f;
		Texture2D?[] cursor = _painter.CursorArt();
		for (int i = 0; i < rows.Count; ++i)
		{
			Row row = rows[i];
			float middle = top - ((i + 0.5f) * rowPitch);
			Vector2 rowTopLeft = seat.At(-fit.Width * 0.5f, middle + (rowPitch * 0.5f));
			var rowRect = new Rect2(rowTopLeft, new Vector2(fit.Width, rowPitch) * seat.Scale);
			if (i == highlight)
			{
				DrawCursor(seat, fit, middle, scale, cursor, rowRect);
			}

			rects?.Add(rowRect);
			float width = Engine_UiCanvasText.Measure(font, row.Label) * scale;
			float x = centred ? -width * 0.5f : (-fit.Column * 0.5f) + row.Indent;
			Engine_UiCanvasText.DrawLine(Pen, font, row.Label, seat.At(x, middle + (line * scale * 0.5f)), seat.Scale * scale,
				row.Enabled ? Colors.White : Disabled);
		}

		Fable3BoxPainter.Prompts(Pen, font, SpotOf(seat), fit, buttons, -1f, _prompts);
	}

	/// <summary>The cursor on the row whose line is at <paramref name="middle"/>: the bar's art across the box, or a plain light band.</summary>
	private void DrawCursor(Seat seat, Fable3BoxFrame.Fit fit, float middle, float scale, Texture2D?[] art, Rect2 row)
	{
		if (System.Array.IndexOf(art, null) >= 0)
		{
			Pen.DrawRect(row, new Color(1f, 1f, 1f, 0.15f));
			return;
		}

		for (int i = 0; i < art.Length; ++i)
		{
			Fable3BoxFrame.Piece piece = Fable3BoxFrame.Cursor[i];
			var extent = new Vector2(fit.Width, piece.Height * scale) * seat.Scale;
			Pen.DrawTextureRect(art[i]!, new Rect2(seat.At(0f, middle) - (extent * 0.5f), extent), false, new Color(1f, 1f, 1f, piece.Opacity));
		}
	}

	/// <summary>
	/// The intermission line as intermissionbox.bgf lays it out (canvas units about the screen
	/// centre, y up): `Layer.Group` at y −19 holding `TargetBox`, a 512×32 strip at 50% opacity
	/// at y −289, and `Text` (fertigo 16, white, box 0.9 of the width) at y −302 — a single line
	/// in a strip near the bottom centre, not a title card. It fades with the model's close fade.
	/// The text is the guest's and carries its markup (the chooser's `&lt;start.img&gt;`): each line is
	/// drawn marked, an icon as its button art, which follows the device (Fable3Art.Load).
	/// </summary>
	private void DrawIntermission(Engine_UiGuiBoxes.Box card, Vector2 size, float scale)
	{
		float alpha = card.Persistent ? 1f : Mathf.Clamp(card.Remaining / Engine_UiGuiBoxes.CloseFadeSeconds, 0f, 1f);
		if (card.Text.Length == 0)
		{
			return;
		}

		Engine_UiTextContract contract = Engine_UiTextContract.Fable3;
		float inner = Mathf.Min(IntermissionTextWidth * scale, size.X - (2f * Padding * scale));
		string[] lines = Engine_UiCanvasText.WrapLines(_font!, card.Text, inner, scale);
		float lineHeight = _font!.Font.LineHeight * scale;
		float textWidth = lines.Length > 1 ? inner : Engine_UiCanvasText.MeasureMarked(_font, card.Text, contract) * scale;
		float stripWidth = Mathf.Max(IntermissionStripWidth * scale, textWidth + (2f * Padding * scale));
		float stripHeight = Mathf.Max(IntermissionStripHeight * scale, (lines.Length * lineHeight) + (Padding * scale));
		float centreY = (size.Y * 0.5f) - (IntermissionStripY * scale);
		var strip = new Rect2(new Vector2((size.X - stripWidth) * 0.5f, centreY - (stripHeight * 0.5f)), new Vector2(stripWidth, stripHeight));
		DrawRect(strip, new Color(0f, 0f, 0f, 0.5f * alpha));
		var pen = new Vector2((size.X - textWidth) * 0.5f, centreY - (lines.Length * lineHeight * 0.5f));
		for (int i = 0; i < lines.Length; ++i)
		{
			Engine_UiCanvasText.DrawMarked(this, _font, lines[i], pen + new Vector2(0f, i * lineHeight), scale,
				new Color(1f, 1f, 1f, alpha), contract, Fable3Art.Load);
		}
	}

	/// <summary>intermissionbox.bgf `Layer.Group` (−19) + `Group.TargetBox` (−289): the strip's centre.</summary>
	private const float IntermissionStripY = -308f;
	private const float IntermissionStripWidth = 512f;
	private const float IntermissionStripHeight = 32f;
	private const float IntermissionTextWidth = 0.9f * 1280f;

	/// <summary>The menu box: its question as the title, its options as a choice list, Back when it can be cancelled.</summary>
	private void DrawMenu(Engine_UiGuiBoxes.MenuBoxModel menu, Engine_BabelDatabase? strings)
	{
		var rows = new List<Row>(menu.Options.Count);
		foreach (Engine_UiGuiBoxes.MenuOption option in menu.Options)
		{
			rows.Add(new Row(option.Label, option.Enabled, 0f));
		}

		DrawList(menu.Text, rows, menu.Highlight, centred: true, menu.Cancelable ? Label(null, "GUI_DIALOG_BACK", strings) : null, _menuRows);
	}

	/// <summary>A stated label tag, else the guest's default tag, resolved.</summary>
	private static string Label(string? stated, string fallback, Engine_BabelDatabase? strings)
	{
		string tag = string.IsNullOrEmpty(stated) ? fallback : stated;
		string text = Engine_UiGuiText.Resolve(tag, strings);
		// A prompt tag Fable 3's text does not carry (GUI_DIALOG_BACK is Fable 2's) reads as its word, not the tag.
		return text != tag ? text : tag switch
		{
			"GUI_DIALOG_BACK" => "Back",
			"GUI_DIALOG_ACCEPT" => "Accept",
			"GUI_DIALOG_HELP" => "Help",
			"GUI_ACCEPTANCE_BOX" => "Accept",
			"GUI_YES" => "Yes",
			"GUI_NO" => "No",
			_ => text,
		};
	}
}
