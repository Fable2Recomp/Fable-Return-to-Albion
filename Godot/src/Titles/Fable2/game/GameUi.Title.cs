using Godot;
using Refii.Host;
using Refii.Ui;

namespace Refii.Titles.Fable2;

/// <summary>
/// THE TITLE, GODOT'S (the guest's title is ported: gui_screen_stub_frontend_title.cpp). Its modes are
/// <see cref="Engine_FrontEndTitleFlow"/>'s, moved by this book's own behaviours, the pads and the
/// levers' stated outcomes; and the front end's STATED WARNINGS (hooks/frontend_warning.cpp) are drawn
/// and answered here.
/// </summary>
public partial class GameUi
{
	private readonly Engine_FrontEndTitleFlow _titleFlow = new();

	/// <summary>The front-end screen the last <see cref="FollowGuest"/> was on.</summary>
	private Engine_UiModel.FrontEndScreen _titleFollowed;

	/// <summary>The stated warning the box shows, 0 for none; and the last one whose raise was noted.</summary>
	private int _statedWarningShown;
	private int _statedWarningNoted;
	private bool _menuHiddenForWarning;

	/// <summary>The main menu's outro plays after B at the list's root; its end returns to the title.</summary>
	private bool _menuLeaving;

	/// <summary>
	/// A behaviour of a front-end book went from live to not live: the title's drive Godot's title flow,
	/// the main menu's OUTRO_FINISHED (the root's, `sub_826E13F0` / disc `sub_826C9810`, a stub) ends
	/// <see cref="LeaveForTitle"/>, every other one is posted to the callback the guest registered
	/// (PostPresentationEvent).
	/// </summary>
	private void OnBehaviourFired(string presentation, Engine_UiBehaviourEvents.Fired fired)
	{
		string file = System.IO.Path.GetFileNameWithoutExtension(presentation.Replace('\\', '/')).ToLowerInvariant();
		if (file == TitlePresentation)
		{
			_titleFlow.Behaviour(fired.Event);
			GD.Print($"[title] {fired.Event} on '{fired.ParentName}' — the title is {_titleFlow.Current}" +
				(_titleFlow.Ready ? ", ready" : string.Empty));
			return;
		}

		if (file == FrontEndMenuPresentation && fired.Event == "OUTRO_FINISHED")
		{
			if (_menuLeaving)
			{
				HostBridge.PostFrontEndAction(Fable2FrontEndLevers.ToTitle);
				GD.Print($"[game-ui] the main menu's outro ended — posted '{Fable2FrontEndLevers.ToTitle}'");
			}

			return;
		}

		PostPresentationEvent(presentation, fired);
	}

	/// <summary>The screen the front end stands on, every frame: a title made active starts its flow afresh.</summary>
	private void FollowTitleFlow(Engine_UiModel.FrontEndScreen screen)
	{
		if (screen != Engine_UiModel.FrontEndScreen.MainMenu)
		{
			_menuLeaving = false;
		}

		if (screen == Engine_UiModel.FrontEndScreen.Title && _titleFollowed != Engine_UiModel.FrontEndScreen.Title)
		{
			_titleFlow.Activated();
			Engine_FrontEndTitleFlow.Active = _titleFlow;
			GD.Print("[title] the title is active — its legal sequence plays");
		}

		_titleFollowed = screen;
	}

	/// <summary>`@FrontEnd.TitleStart`: pad, 1 taken / 0 refused.</summary>
	private void OnTitleStartStated(Engine_UiModel.GuiNativeCall call)
	{
		bool taken = call.Argument(1).Text == "1";
		_titleFlow.StartAnswered(taken);
		GD.Print($"[title] pad {call.Argument(0).Text}'s start {(taken ? "taken — the start sequence plays" : "refused")}");
	}

	/// <summary>`@FrontEnd.Attract`: 1 the game's attract movie plays, 0 it ended.</summary>
	private void OnAttractStated(Engine_UiModel.GuiNativeCall call)
	{
		bool playing = call.Argument(0).Text == "1";
		_titleFlow.AttractStated(playing);
		GD.Print($"[title] the attract movie {(playing ? "plays" : "ended")}");
	}

	/// <summary>
	/// The title flow's frame: its idle clock, then what it asks for — the levers, the root's slide (a
	/// statement Godot makes to its own book, on the title's presentation), the start's voice cue.
	/// </summary>
	private void DriveTitleFlow(double delta)
	{
		if (_titleFollowed != Engine_UiModel.FrontEndScreen.Title || HostBridge.IsInGame)
		{
			return;
		}

		_titleFlow.Tick(delta);
		foreach (string lever in _titleFlow.TakeLevers())
		{
			HostBridge.PostFrontEndAction(lever);
			GD.Print($"[title] posted '{lever}'");
		}

		if (_titleFlow.TakeSlide() is int slide &&
			_books.Book(Engine_UiBookSet.TitleScreenId) is { Document: { } document } book &&
			book.PresentationAddress != 0 && document.Nodes.Length > 0)
		{
			Engine_UiSlideStatements.GotoSlideAndRestart(book.PresentationAddress, document.Nodes[0].Element.NameHash,
				document.Nodes[0].Ordinal, slide);
			GD.Print($"[title] the root's slide {slide}");
		}

		if (_titleFlow.TakeCue())
		{
			HostBridge.PostFrontEndAction("UiCue:fe:title");
		}
	}

	/// <summary>
	/// B at the main menu's list root, with nothing of Godot's answering it: the root's slide 3, the
	/// outro, as the guest's B arm played it (`GoToSlideAndRestart(root, 3)` TU1 0x826DFBA8 / disc
	/// 0x826C7FFC) — a statement Godot makes to its own book, restarted as that call does: `Outro` is
	/// authored paused (flags 13), and only its clock passing `BehaviorOutroFinished`'s `endtime` (445 of
	/// 500 ms) deactivates the behaviour, whose `onDeactivate` fires OUTRO_FINISHED. Input stands still
	/// until that event posts `FrontEndToTitle`.
	/// </summary>
	private void LeaveForTitle()
	{
		if (_books.Book(_books.FrontEndBookId) is not { Document: { } document } book ||
			book.PresentationAddress == 0 || document.Nodes.Length == 0)
		{
			GD.Print("[game-ui] B at the main menu's root — no menu book to play the outro on");
			return;
		}

		_menuLeaving = true;
		Engine_UiSlideStatements.GotoSlideAndRestart(book.PresentationAddress, document.Nodes[0].Element.NameHash,
			document.Nodes[0].Ordinal, 3);
		GD.Print("[game-ui] B at the main menu's root — its outro plays, then the title");
	}

	/// <summary>
	/// THE STATED WARNINGS, oldest first, in the front end's warning box: answered with
	/// `FrontEndWarningAnswer:&lt;id&gt;:&lt;code&gt;` — 36 accept, 37 cancel where it may be cancelled, 38 its
	/// marketplace offer. A title warning waits while the title's attract plays (the guest's opener parked
	/// it until the movie ended) and takes A or X from any pad; the mouse answers every one. True while one
	/// stands.
	///
	/// UNDER A LIST BOOK A NOTICE GOES ON THE PAGE. The Multiplayer book (and the mods book) is drawn over
	/// the front end, the box under it. A one-button warning raised over the main menu while a list book
	/// is open — the answer to a join: "This co-op game is already full.", a different version, no longer
	/// available, the connection failed — is written onto the row's page
	/// (<see cref="Engine_UiNetworkSource.Say"/>, which also replaces a held "Joining") and accepted for
	/// the player at once.
	/// </summary>
	private bool DriveStatedWarning()
	{
		Engine_FrontEndStated.Warning? first = _frontEndStated.Warnings.Count > 0 && IsRevealed && !HostBridge.IsInGame
			? _frontEndStated.Warnings[0]
			: null;
		if (first is { } raised && raised.Id != _statedWarningNoted)
		{
			_statedWarningNoted = raised.Id;
			if (raised.Title)
			{
				_titleFlow.WarningRaised();
			}
			else if (!raised.Cancel && OpenListBook is not null)
			{
				Engine_UiNetworkSource.Say(raised.Body);
				HostBridge.PostFrontEndAction(Fable2FrontEndLevers.WarningAnswer(raised.Id, 36));
				_frontEndStated.Answered(raised.Id, 36);
				GD.Print($"[game-ui] front-end warning {raised.Id} — '{raised.Body}' — written on the open list " +
					"book's page and accepted, not boxed");
				return false;
			}
		}

		if (first is not { } warning || (warning.Title && _titleFlow.HoldsWarnings))
		{
			_titleFlow.WarningUp = false;
			if (_statedWarningShown != 0)
			{
				_statedWarningShown = 0;
				if (_warningView is not null)
				{
					_warningView.Visible = false;
				}

				if (_menuHiddenForWarning && _menuView is not null)
				{
					_menuView.Visible = true;
				}

				_menuHiddenForWarning = false;
			}

			return false;
		}

		if (_warningView is null && _presentation?.Theme is { } theme)
		{
			AdoptWarning(theme);
		}

		if (_warningView is null)
		{
			return false;
		}

		if (_statedWarningShown != warning.Id)
		{
			_statedWarningShown = warning.Id;
			_warningView.Show(_presentation?.Theme, warning.Body, warning.Ok.Length > 0 ? warning.Ok : "GUI_OK",
				twoButton: warning.Cancel, cancelTag: warning.Cancel ? "GUI_BUTTONS_CANCEL" : null, glyph: warning.Cancel);
			_warningView.AcceptOpens = null;
			GD.Print($"[game-ui] front-end warning {warning.Id} stated over the {(warning.Title ? "title" : "main menu")} — " +
				$"'{warning.Body}' ({(warning.Cancel ? "two" : "one")}-button{(warning.Offer ? ", marketplace offer" : string.Empty)})");
		}

		if (!warning.Title && _menuView is { Visible: true })
		{
			_menuView.Visible = false;
			_menuHiddenForWarning = true;
		}

		_titleFlow.WarningUp = warning.Title;
		int clicked = _warningView.Click();
		int pressed = warning.Title ? _titleFlow.TakeWarningPress() : 0;
		int code = clicked > 0 || pressed == 36 || (!warning.Title && Fable2Input.MenuAcceptPressed) ? 36
			: (clicked < 0 || (!warning.Title && Fable2Input.MenuBackPressed)) && warning.Cancel ? 37
			: (pressed == 38 || (!warning.Title && Fable2Input.MenuEquipPressed)) && warning.Offer ? 38
			: 0;
		if (code != 0)
		{
			HostBridge.PostFrontEndAction(Fable2FrontEndLevers.WarningAnswer(warning.Id, code));
			_frontEndStated.Answered(warning.Id, code);
			if (warning.Title && code != 38)
			{
				_titleFlow.WarningClosed();
			}

			// The raiser's continuation for Godot's own screens: New Game's D1/D2 go on to the card, a
			// pulled device under the load fan closes it (D9); a refused card leaves it standing (D10).
			string next = code == 36 ? warning.OnAccept : code == 37 ? warning.OnCancel : string.Empty;
			if (!warning.Title && next == "fan-closed")
			{
				CloseSaveCards();
			}

			if (!warning.Title && next == "card")
			{
				_menuHiddenForWarning = false;
				_statedWarningShown = 0;
				_warningView.Visible = false;
				OpenScreen(Fable2FrontEndRoot.HeroCardScreen);
			}

			GD.Print($"[game-ui] front-end warning {warning.Id} answered {code}");
		}

		return true;
	}
}
