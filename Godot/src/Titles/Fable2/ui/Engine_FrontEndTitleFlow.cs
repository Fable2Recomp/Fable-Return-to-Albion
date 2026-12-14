namespace Refii.Titles.Fable2;

using System.Collections.Generic;

/// <summary>
/// THE TITLE'S MODES, GODOT'S OWN. The guest's title (front-end screen GUI+180) is ported
/// (gui_screen_stub_frontend_title.cpp): its slots and event handlers are stubs and no call of the guest
/// states a mode. This is the title the guest's handlers kept in `+24`, driven by Godot's playback of
/// `frontendstartupscreen` (its behaviours END_LEGAL, CAN_PRESS_A, END_STARTED), the pads, and the
/// outcomes the levers state back; it pulls the levers at the points the guest's handlers acted:
/// <list type="bullet">
/// <item>9 the legal sequence (activate) → 0 idle on END_LEGAL;</item>
/// <item>CAN_PRESS_A: ready (the guest's latch `+80`) and <c>TitleReady</c> (its audio loader);</item>
/// <item>A on a ready title: <c>TitleStart:&lt;pad&gt;</c>; taken (<c>@FrontEnd.TitleStart</c>), 10 — the
/// root's slide 3 and the voice cue (TU1 0x826E3090..0x826E30D0 / disc 0x826C6324..0x826C6364);</item>
/// <item>END_STARTED in 10: 11 and <c>TitleHandover</c> (sign-in, profile, the main menu);</item>
/// <item>0 for 30 s with no warning up (the Update's `LHTiming_GetTime() - +72 > dbl_83319630`,
/// 0x826E3214..0x826E3240 / disc `dbl_833194F0`, a read-only 30.0): <c>TitleAttract</c>; 8 while the game
/// states its movie playing; A or Start (36, 7) in 8: <c>TitleAttractSkip</c>;</item>
/// <item>a title warning raised in 9 ends the legal sequence (the root's slide 2 and the loader, as the
/// guest's message opener did in mode 9, 0x826E3608..0x826E3660); raised in 8, the movie is skipped and the
/// warning waits for the attract's end (the opener parked it, `+81/+84`).</item>
/// </list>
/// Every press, the legal sequence's end, the ready point, the start's end, a warning's close and the
/// attract's end restart the idle clock, as the guest's stamps of `+72` did.
/// </summary>
public sealed class Engine_FrontEndTitleFlow
{
	public enum Mode
	{
		Idle = 0,
		Attract = 8,
		Legal = 9,
		Started = 10,
		Handover = 11,
	}

	/// <summary>The guest's idle time before the attract, `dbl_83319630` / disc `dbl_833194F0`: 30.0, a constant.</summary>
	public const double AttractAfterSeconds = 30.0;

	/// <summary>The root's slide on a taken A and on a legal sequence cut short.</summary>
	public const int StartSlide = 3;
	public const int IdleSlide = 2;

	/// <summary>The title Godot is driving, for the input that reaches it; set by GameUi.</summary>
	public static Engine_FrontEndTitleFlow? Active { get; set; }

	public Mode Current { get; private set; } = Mode.Legal;

	/// <summary>Taking A: the ready point passed and no start is under way.</summary>
	public bool Ready { get; private set; }

	/// <summary>A title warning is up (GameUi states it every frame).</summary>
	public bool WarningUp { get; set; }

	/// <summary>A warning must wait: the attract is playing (the guest parked its message until it ended).</summary>
	public bool HoldsWarnings => Current == Mode.Attract || _attractAsked;

	private double _idle;
	private bool _startAsked;
	private bool _attractAsked;
	private readonly List<string> _levers = new();
	private int? _slide;
	private bool _cue;
	private int _warningPress;

	/// <summary>The title was made active (each activation, as its activate ran).</summary>
	public void Activated()
	{
		Current = Mode.Legal;
		Ready = false;
		_idle = 0;
		_startAsked = false;
		_attractAsked = false;
	}

	/// <summary>One behaviour of `frontendstartupscreen`'s root went from live to not live.</summary>
	public void Behaviour(string fired)
	{
		switch (fired)
		{
			case "END_LEGAL" when Current == Mode.Legal:
				Current = Mode.Idle;
				_idle = 0;
				break;
			case "CAN_PRESS_A":
				if (!Ready && Current is Mode.Idle or Mode.Legal)
				{
					Ready = true;
					_levers.Add("TitleReady");
				}
				_idle = 0;
				break;
			case "END_STARTED" when Current == Mode.Started:
				Current = Mode.Handover;
				_idle = 0;
				_levers.Add("TitleHandover");
				break;
		}
	}

	/// <summary>
	/// A pad's press on the title: 36 A, 7 Start, 38 X. With a warning up, A and X are its answer (any pad,
	/// as the title's dialog took them: 36, and 38 for its marketplace offer), taken by
	/// <see cref="TakeWarningPress"/>.
	/// </summary>
	public void Press(int pad, int code)
	{
		_idle = 0;
		if (WarningUp)
		{
			if (code is 36 or 38)
			{
				_warningPress = code;
			}

			return;
		}

		if (Current == Mode.Attract)
		{
			if (code is 36 or 7)
			{
				_levers.Add("TitleAttractSkip");
			}

			return;
		}

		if (code == 36 && Ready && !_startAsked && Current is Mode.Idle or Mode.Legal)
		{
			_startAsked = true;
			_levers.Add(Fable2FrontEndLevers.TitleStart(pad));
		}
	}

	/// <summary>`@FrontEnd.TitleStart`: the lever took the pad as the session's, or refused it.</summary>
	public void StartAnswered(bool taken)
	{
		_startAsked = false;
		if (!taken || !Ready)
		{
			return;
		}

		Ready = false;
		Current = Mode.Started;
		_slide = StartSlide;
		_cue = true;
	}

	/// <summary>`@FrontEnd.Attract`: the game's attract movie plays (1) or ended (0).</summary>
	public void AttractStated(bool playing)
	{
		_attractAsked = false;
		if (playing)
		{
			Current = Mode.Attract;
		}
		else if (Current == Mode.Attract)
		{
			Current = Mode.Idle;
		}

		_idle = 0;
	}

	/// <summary>A warning was stated over the title.</summary>
	public void WarningRaised()
	{
		if (Current == Mode.Legal)
		{
			Current = Mode.Idle;
			_slide = IdleSlide;
			if (!Ready)
			{
				Ready = true;
				_levers.Add("TitleReady");
			}
		}
		else if (Current == Mode.Attract)
		{
			_levers.Add("TitleAttractSkip");
		}
	}

	/// <summary>A warning over the title was answered.</summary>
	public void WarningClosed() => _idle = 0;

	/// <summary>The idle clock: <paramref name="delta"/> seconds passed.</summary>
	public void Tick(double delta)
	{
		if (Current != Mode.Idle || WarningUp || _attractAsked || _startAsked)
		{
			return;
		}

		_idle += delta;
		if (_idle > AttractAfterSeconds)
		{
			_idle = 0;
			_attractAsked = true;
			_levers.Add("TitleAttract");
		}
	}

	/// <summary>The levers to post, in order; taking them empties the list.</summary>
	public List<string> TakeLevers()
	{
		var taken = new List<string>(_levers);
		_levers.Clear();
		return taken;
	}

	/// <summary>The root slide to state (restarted), once; null for none.</summary>
	public int? TakeSlide()
	{
		int? slide = _slide;
		_slide = null;
		return slide;
	}

	/// <summary>The answer a pad gave the title's warning (36 or 38), once; 0 for none.</summary>
	public int TakeWarningPress()
	{
		int code = _warningPress;
		_warningPress = 0;
		return code;
	}

	/// <summary>Whether the start's voice cue is owed (`UiCue:fe:title`), once.</summary>
	public bool TakeCue()
	{
		bool cue = _cue;
		_cue = false;
		return cue;
	}
}
