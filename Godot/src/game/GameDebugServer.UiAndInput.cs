using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using Godot;
using Refii.Ui;

namespace Refii.Game;

/// <summary>
/// A local debug channel into the RUNNING game — one newline-delimited JSON request per line,
/// one response per line, on 127.0.0.1.
///
/// WHY. Every diagnostic in this project is a `GD.Print` decided before the run: a question
/// nobody anticipated costs an edit, a package build, a codegen and a load — ten minutes to ask
/// one thing, which is why so much of the logging is speculative and so much of it is noise.
/// And nothing here could SEE: every visual defect on these screens was found by a person
/// looking at the game and describing it, while the logs said `slide=1 contents.x=0` and left
/// the geometry to be inferred.
///
/// This makes the running game answerable instead. `shot` writes a PNG of the window, `state`
/// says which screen the guest has up and what the owned list holds, `press` drives the pad,
/// and `elements` dumps a presentation's tree with the positions and opacities that a page bug
/// actually lives in.
///
/// The `threads`, `objects`, `perf`, `exports`, `cvars`, `cvar-set`, `vfs` and `sockets` ops
/// reach through the host bridge into the ReXGlue runtime itself — guest backtraces, the kernel
/// handle table, live counters, the export tables, the cvar registry and the VFS — so a frozen
/// run names its own stuck thread instead of needing gdb as a parent.
///
/// OFF UNLESS ASKED, AND LOOPBACK ONLY. `REFII_DEBUG_PORT` turns it on; it binds 127.0.0.1 and
/// nothing else, so it is not reachable from another machine. A shipped run never sets it.
///
/// The socket is served from `_Process`, on Godot's own thread, because everything it reads —
/// the scene tree, the viewport, the UI model — belongs to that thread. There is no locking
/// here and there must not need to be.
/// </summary>
public partial class GameDebugServer
{

	/// <summary>The key the `key` op is holding and the frames left before its release.</summary>
	private static Key _heldKey = Key.None;

	private static int _keyFrames;

	/// <summary>The window pixel the `mouse` op last put the pointer at; null before its first call.</summary>
	private static Vector2? _mouseAt;

	/// <summary>The button the `mouse` op is holding, the frames left before its release, and the held mask.</summary>
	private static MouseButton _heldMouse = MouseButton.None;
	private static int _mouseFrames;
	private static MouseButtonMask _mouseMask;

	/// <summary>When the `mouse` op last injected anything (engine ticks, ms); 0 never.</summary>
	private static ulong _mouseScriptedAt;

	/// <summary>
	/// The pointer is the debug channel's: a `mouse` op ran within the last two seconds, or its click is
	/// held. The pad presses its leftovers make (a right click's B, the wheel's D-pad steps, a prompt's
	/// button) then reach the guest with the window unfocused, as the channel's own presses do
	/// (GameInput.Publish0); two seconds covers the longest wheel play-out (eight notches).
	/// </summary>
	public static bool PointerScripted =>
		_heldMouse != MouseButton.None ||
		(_mouseScriptedAt != 0 && Time.GetTicksMsec() - _mouseScriptedAt < 2000);

	/// <summary>The keyboard or the pointer is the debug channel's now (a `key` held, a `mouse` op within two
	/// seconds): what they press is not a person's.</summary>
	public static bool KeyboardScripted => _heldKey != Key.None || PointerScripted;

	/// <summary>The `hold` op's lease when the call names none.</summary>
	private const ulong DefaultLeaseMs = 3000;

	/// <summary>
	/// A person used guest pad <paramref name="pad"/>'s own devices: a `press` aimed at it (buttons, sticks
	/// and triggers) lets go at once, so a scripted press never outlasts the person taking over.
	/// </summary>
	public static void PersonInput(int pad)
	{
		if (pad != _pressPad || (_pressFrames <= 0 && _stickFrames <= 0))
		{
			return;
		}

		_pressFrames = 0;
		_stickFrames = 0;
		GD.Print($"[input] guest pad {pad}'s own devices were used: the debug channel's press lets go");
	}

	/// <summary>Pads a `press` has aimed at, connected from then on: a pad that vanished
	/// between presses would read to the guest as unplugged.</summary>
	private static int _debugPads = 1;

	public static bool PadConnected(int pad) => (_debugPads & (1 << pad)) != 0;

	/// <summary>Consumed once per input frame alongside <see cref="Buttons"/>.</summary>
	public static bool Sticks(int pad, out int lx, out int ly, out int rx, out int ry,
		out uint lt, out uint rt)
	{
		bool live = pad == _pressPad && _stickFrames > 0 && --_stickFrames >= 0;
		lx = live ? _stickLX : 0;
		ly = live ? _stickLY : 0;
		rx = live ? _stickRX : 0;
		ry = live ? _stickRY : 0;
		lt = live ? _trigL : 0;
		rt = live ? _trigR : 0;
		return live;
	}

	// ---- input recording and replay ----

	/// <summary>One published pad frame, raw and pre-mask: the masks are game-state driven
	/// and re-apply naturally on replay.</summary>
	public readonly record struct PadFrame(
		uint Buttons, uint Lt, uint Rt, int Lx, int Ly, int Rx, int Ry);

	private static List<PadFrame>? _recording;

	private static PadFrame[]? _replay;

	private static int _replayAt;

	public static void RecordInputFrame(uint buttons, uint lt, uint rt, int lx, int ly,
		int rx, int ry)
	{
		if (_recording is { } tape && tape.Count < 4_000_000)
		{
			tape.Add(new PadFrame(buttons, lt, rt, lx, ly, rx, ry));
		}
	}

	public static bool ReplayFrame(out PadFrame frame)
	{
		frame = default;
		if (_replay is not { } tape || _replayAt >= tape.Length)
		{
			_replay = null;
			return false;
		}

		frame = tape[_replayAt++];
		return true;
	}

	/// <summary>The buttons the debug channel is holding on <paramref name="pad"/> this
	/// frame, or 0. Read once per pad per input frame.</summary>
	public static uint Buttons(int pad) =>
		pad == _pressPad && _pressFrames > 0 && --_pressFrames >= 0 ? _pressed : 0u;

	/// <summary>
	/// The `press` op's JOYPAD mode: the press raised as joypad events on the joypad the game treats as
	/// the pad's (<see cref="GameInput.JoypadForPress"/>; `player` names the pad by
	/// <see cref="GameInput.PadOfPlayer"/>, and then only a joypad already holding it or the dummy —
	/// never a free real joypad), through <see cref="GameDebugJoypad"/>. Nothing is put in
	/// the scripted mask: the guest gets it through the device path, as a player's controller.
	/// `dummy` names the dummy controller's pad (<see cref="GameDebugDummyPad"/>), and so does
	/// player 2 while no pad is player two's yet and the dummy is connected.
	/// </summary>
	private Dictionary<string, object?> JoypadPress(JsonElement root, uint mask, int frames, int pad)
	{
		bool byPlayer = false;
		if (root.TryGetProperty("dummy", out JsonElement dm) && dm.ValueKind == JsonValueKind.True)
		{
			pad = GameDebugDummyPad.PressPad(out string? refused);
			if (refused is not null)
			{
				return new Dictionary<string, object?> { ["ok"] = false, ["error"] = refused };
			}
		}
		else if (root.TryGetProperty("player", out JsonElement pl))
		{
			int player = pl.GetInt32();
			byPlayer = true;
			pad = GameInput.PadOfPlayer(player);
			if (pad < 0 && player == 2 && Refii.Core.Engine_DummyJoypad.Connected)
			{
				pad = GameDebugDummyPad.PressPad(out _);
			}

			if (pad < 0)
			{
				return new Dictionary<string, object?>
				{
					["ok"] = false,
					["error"] = $"no guest pad is player {player}'s (name the pad instead)",
				};
			}
		}

		int device = GameInput.JoypadForPress(pad);
		if (byPlayer && device >= 0 && device != GameInput.JoypadForPad(pad) &&
			!Refii.Core.Engine_DummyJoypad.Is(device))
		{
			// A player's press goes to the joypad already playing that player, or the dummy: a free
			// real joypad would be drafted to the pad by the press, someone's own controller.
			return new Dictionary<string, object?>
			{
				["ok"] = false,
				["error"] = $"no joypad plays guest pad {pad} yet, and the press would draft joypad {device} " +
					$"'{Refii.Core.Engine_Joypads.Name(device)}' — connect the dummy (refii_pads do=connect) " +
					"or press in the scripted mode",
			};
		}

		if (device < 0)
		{
			return new Dictionary<string, object?>
			{
				["ok"] = false,
				["error"] = $"no joypad holds guest pad {pad} or would take it on a press: {GameInput.DescribeJoypads()}",
			};
		}

		static float? Axis(JsonElement parent, string name) =>
			parent.TryGetProperty(name, out JsonElement axis) ? (float)axis.GetDouble() : null;
		JoyButton[] buttons = GameDebugJoypad.Buttons(mask);
		(JoyAxis Axis, float Value)[] axes = GameDebugJoypad.Axes(Axis(root, "lx"), Axis(root, "ly"),
			Axis(root, "rx"), Axis(root, "ry"), Axis(root, "lt"), Axis(root, "rt"));
		bool keyboardMouse = Engine_UiInputMode.KeyboardMouse;
		GameDebugJoypad.Press(device, buttons, axes, frames);
		GD.Print($"[input] debug joypad press on joypad {device} '{Refii.Core.Engine_Joypads.Name(device)}' (guest pad {pad}): " +
			$"{string.Join("+", System.Array.ConvertAll(buttons, b => b.ToString()))}" +
			$"{(axes.Length > 0 ? $" axes {string.Join(" ", System.Array.ConvertAll(axes, a => $"{a.Axis}={a.Value:0.##}"))}" : string.Empty)}" +
			$" for {System.Math.Max(1, frames)} frame(s)");
		return Ok(new Dictionary<string, object?>
		{
			["mode"] = "joypad",
			["device"] = device,
			["name"] = Refii.Core.Engine_Joypads.Name(device),
			["known"] = Refii.Core.Engine_Joypads.Known(device),
			["dummy"] = Refii.Core.Engine_DummyJoypad.Is(device),
			["pad"] = pad,
			["buttons"] = System.Array.ConvertAll(buttons, b => b.ToString()),
			["axes"] = System.Array.ConvertAll(axes, a => $"{a.Axis}={a.Value:0.##}"),
			["frames"] = System.Math.Max(1, frames),
			["keyboardMouseBefore"] = keyboardMouse,
			// Bumped on every device switch: two presses a while apart whose generations differ by
			// one at most saw no switch in between.
			["inputModeGenerationBefore"] = Engine_UiInputMode.Generation,
			["focused"] = GetWindow().HasFocus(),
		});
	}

	/// <summary>
	/// Ends the `mouse` op's click once its frames are spent, through the same pipeline as the press,
	/// so the bindings and the pointer see the button go up where the pointer is.
	/// </summary>
	private static void ReleaseHeldMouse()
	{
		if (_heldMouse == MouseButton.None || --_mouseFrames > 0)
		{
			return;
		}

		_mouseMask &= ~MaskOf(_heldMouse);
		Vector2 at = _mouseAt ?? Vector2.Zero;
		Input.ParseInputEvent(new InputEventMouseButton
		{
			Position = at, GlobalPosition = at, ButtonIndex = _heldMouse, Pressed = false, ButtonMask = _mouseMask,
		});
		_heldMouse = MouseButton.None;
	}

	private static MouseButtonMask MaskOf(MouseButton button) => button switch
	{
		MouseButton.Left => MouseButtonMask.Left,
		MouseButton.Right => MouseButtonMask.Right,
		MouseButton.Middle => MouseButtonMask.Middle,
		MouseButton.WheelUp => (MouseButtonMask)(1 << ((int)MouseButton.WheelUp - 1)),
		MouseButton.WheelDown => (MouseButtonMask)(1 << ((int)MouseButton.WheelDown - 1)),
		_ => 0,
	};

	/// <summary>
	/// Ends the `key` op's hold once its frames are spent: the release goes through the same input
	/// pipeline as the press, so the device switch and the bindings see a real key go up.
	/// </summary>
	private static void ReleaseHeldKey()
	{
		if (_heldKey == Key.None || --_keyFrames > 0)
		{
			return;
		}

		Input.ParseInputEvent(new InputEventKey { Keycode = _heldKey, PhysicalKeycode = _heldKey, Pressed = false });
		_heldKey = Key.None;
	}

	/// <summary>The marker a deferred op returns: no reply now, ServeWaits sends it later.</summary>
	private static readonly Dictionary<string, object?> Deferred = new() { ["__deferred"] = true };

	/// <summary>One caller's outstanding wait: answered from _Process when its condition holds.
	/// A class, not a record: a log wait carries a read offset that advances every frame.</summary>
	private sealed class PendingWait
	{
		public PendingWait(StreamPeerTcp client, string until, uint wantScreen,
			System.DateTime deadline, string logMatch, long logOffset)
		{
			Client = client;
			Until = until;
			WantScreen = wantScreen;
			Deadline = deadline;
			LogMatch = logMatch;
			LogOffset = logOffset;
		}

		public StreamPeerTcp Client { get; }
		public string Until { get; }
		public uint WantScreen { get; }
		public System.DateTime Deadline { get; }
		public string LogMatch { get; }
		public long LogOffset;
	}

	private readonly List<PendingWait> _waits = new();

	/// <summary>
	/// DEFERRED, NEVER BLOCKING: this server is served from `_Process` on Godot's main thread,
	/// so a wait that slept here would freeze the game for its own duration — the tool built to
	/// watch the game must not stop it. The condition is recorded and re-checked once per frame;
	/// the reply goes out on the frame it first holds.
	/// </summary>
	private Dictionary<string, object?>? Wait(
		StreamPeerTcp client, string until, uint wantScreen, double timeout, string logMatch = "")
	{
		if (until.Length == 0)
		{
			return new Dictionary<string, object?> { ["ok"] = false, ["error"] = "wait needs 'for'" };
		}

		long offset = 0;
		if (until == "log")
		{
			if (logMatch.Length == 0)
			{
				return new Dictionary<string, object?>
				{
					["ok"] = false, ["error"] = "wait for='log' needs 'match'",
				};
			}

			// From HERE forward: a wait must never be satisfied by history.
			try
			{
				offset = new System.IO.FileInfo(GameLogPaths.GodotLog).Length;
			}
			catch (System.Exception)
			{
				offset = 0;
			}
		}

		_waits.Add(new PendingWait(
			client, until, wantScreen,
			System.DateTime.UtcNow.AddSeconds(System.Math.Clamp(timeout, 1.0, 570.0)),
			logMatch, offset));
		return null;   // answered later, from ServeWaits
	}

	/// <summary>New godot.log bytes since the wait began, scanned for its match.</summary>
	private static bool LogMatched(PendingWait wait)
	{
		try
		{
			string path = GameLogPaths.GodotLog;
			using var stream = new System.IO.FileStream(
				path, System.IO.FileMode.Open, System.IO.FileAccess.Read,
				System.IO.FileShare.ReadWrite);
			if (stream.Length <= wait.LogOffset)
			{
				return false;
			}

			stream.Seek(wait.LogOffset, System.IO.SeekOrigin.Begin);
			using var reader = new System.IO.StreamReader(stream);
			string added = reader.ReadToEnd();
			wait.LogOffset = stream.Length;
			return added.Contains(wait.LogMatch, System.StringComparison.OrdinalIgnoreCase);
		}
		catch (System.Exception)
		{
			return false;
		}
	}

	/// <summary>Once per frame: answer every wait whose condition holds or whose time is up.</summary>
	private void ServeWaits()
	{
		for (int i = _waits.Count - 1; i >= 0; --i)
		{
			PendingWait wait = _waits[i];
			if (wait.Client.GetStatus() != StreamPeerTcp.Status.Connected)
			{
				_waits.RemoveAt(i);
				continue;
			}

			bool met = wait.Until switch
			{
				// The title's armed byte — the press that "does not land" is this being false — outside
				// its idle attract: in mode 8 the title's input slot takes A as the movie's skip alone
				// (TU1 0x826E301C `cmpwi r11,8` .. 0x826E3064, disc 0x826C62B0 .. 0x826C62F8).
				// A title whose front end is its own (Fable 3's splash) answers for it.
				"frontend-armed" => TitleFrontEnd() is { } titleArmed ? titleArmed.Armed :
					Refii.Host.HostBridge.TryGetFrontEnd(
					out Engine_UiModel.FrontEndScreen armedScreen, out uint armedState, out bool canPressA, out _) &&
					canPressA &&
					!(armedScreen == Engine_UiModel.FrontEndScreen.Title && armedState == Refii.Host.HostBridge.TitleAttractMode),

				// The front end exists at all (title or menu).
				"frontend" => TitleFrontEnd() is { } titleUp ? titleUp.Up :
					Refii.Host.HostBridge.TryGetFrontEnd(out _, out _, out _, out _),

				// The guest states it is in game — the world is up.
				"world" => HostBridgeUp() && Refii.Host.HostBridge.IsInGame,

				// A specific in-game screen is current (the pause root is 0).
				"screen" => CurrentScreen() is { } screen && screen.Id == wait.WantScreen,

				// No screen is up and no loading screen (Engine_UiLoadingScreen) — back in gameplay.
				"gameplay" => CurrentScreen() is { } up && up.Id == NoScreen && !Engine_UiLoadingScreen.Up,

				// A line containing the match arrived in godot.log AFTER the wait began.
				"log" => LogMatched(wait),

				_ => true,
			};

			bool expired = System.DateTime.UtcNow >= wait.Deadline;
			if (!met && !expired)
			{
				continue;
			}

			var reply = new Dictionary<string, object?>
			{
				["for"] = wait.Until,
				["met"] = met,
			};
			if (!met)
			{
				reply["timeout"] = true;
			}

			wait.Client.PutData(Encoding.UTF8.GetBytes(
				Refii.Core.Engine_Json.Serialize(Ok(reply)) + "\n"));
			_waits.RemoveAt(i);
		}
	}

	/// <summary>
	/// THE FRONT END, which `state` cannot describe: it is a different GUI object from the
	/// in-game screen manager, so a run parked on the title or the gender card reports "no
	/// manager" and nothing more. That is precisely the state an unattended run gets stuck in,
	/// and the one this could not see.
	/// </summary>
	private static Dictionary<string, object?> FrontEnd()
	{
		if (!Refii.Host.HostBridge.TryGetFrontEnd(
				out Engine_UiModel.FrontEndScreen screen, out uint state, out bool canPressA,
				out uint cursor))
		{
			return new Dictionary<string, object?> { ["up"] = false };
		}

		return new Dictionary<string, object?>
		{
			["up"] = true,
			["screen"] = screen.ToString(),
			["state"] = state,

			// The title's A is gated by an armed byte; a press that "does not land" is usually
			// this being false rather than the press being lost.
			["canPressA"] = canPressA,
			["cursor"] = cursor,
		};
	}

	/// <summary>The guest's "no screen is up" (31) — Fable 2's screen manager and Fable 3's pause state alike.</summary>
	private const uint NoScreen = 31u;

	/// <summary>
	/// The in-game screen for state and waits: the title's screen manager where its UI source has one
	/// (Fable 2), else the screen the guest states while its GUI pause mode is on top (Fable 3's
	/// RefiiHostGetPauseState: 31 when that mode is not on top). Null outside the game.
	/// </summary>
	private static (uint Id, string Name)? CurrentScreen()
	{
		if (Engine_UiSource.Current.GetInGameScreens() is { } screens)
		{
			return ((uint)screens.Current, screens.Current.ToString());
		}

		if (!HostBridgeUp() || !Refii.Host.HostBridge.IsInGame)
		{
			return null;
		}

		uint id = Refii.Host.HostBridge.GetPauseState() is { } pause ? pause.ScreenId : NoScreen;
		return (id, id == NoScreen ? "None" : $"gui screen {id}");
	}

	/// <summary>The title's own front end (Fable 3's splash), or null when the title has none of its own.</summary>
	private static (bool Up, bool Armed)? TitleFrontEnd()
	{
		if (Refii.Core.Engine_TitleGame.Active.DebugRequest("frontend", default) is not { } front)
		{
			return null;
		}

		return (front.TryGetValue("up", out object? up) && up is true,
			front.TryGetValue("canPressA", out object? armed) && armed is true);
	}

	/// <summary>
	/// The stated world-icon table (HostBridge.GetWorldSprites: the guest's prompt manager and icon
	/// statements), copied at once — the list is the bridge's own and reused. A pooled icon (a prompt
	/// drawn by the HUD element `WorldIcon{slot+1}`) may carry its text on that element, not here.
	/// </summary>
	private static Dictionary<string, object?> WorldIcons()
	{
		var icons = new List<Dictionary<string, object?>>();
		foreach (Refii.Host.HostBridge.WorldSprite icon in Refii.Host.HostBridge.GetWorldSprites())
		{
			icons.Add(new Dictionary<string, object?>
			{
				["type"] = icon.Type,
				["entity"] = $"{icon.Entity:X8}",
				["title"] = icon.Title,
				["opinion"] = icon.Opinion,
				["anchor"] = new[] { icon.Anchor.X, icon.Anchor.Y, icon.Anchor.Z },
				["alpha"] = icon.Colour.A,
				["texture"] = $"{icon.TextureHash:X8}",
				["persistent"] = icon.Persistent,
				["fading"] = icon.Fading,
				["pooled"] = icon.Pooled,
				["slot"] = icon.Slot,
				["object"] = $"{icon.Object:X8}",
				["player"] = icon.PlayerTwo ? 2 : 1,
			});
		}

		return new Dictionary<string, object?> { ["count"] = icons.Count, ["icons"] = icons };
	}

	/// <summary>
	/// A PNG of the game window. Written where the caller asks — never into the package or the
	/// repo, because these are frames of the player's own game data.
	/// </summary>
	private Dictionary<string, object?> Shot(string path)
	{
		if (path.Length == 0)
		{
			return new Dictionary<string, object?> { ["error"] = "no path" };
		}

		if (!IsInsideTree() || GetWindow() is not { } window)
		{
			return new Dictionary<string, object?> { ["error"] = "no window" };
		}

		System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
		Image image = window.GetTexture().GetImage();
		// AN HDR-2D VIEWPORT HOLDS LINEAR LIGHT, whatever the display: the PNG takes the sRGB
		// encode (values past 1 clip). Skipped on an HDR display before, every shot there was
		// linear bytes read as sRGB, ~6x too dark at night. A non-HDR viewport is sRGB already.
		if (window.UseHdr2D && image.GetFormat() is Image.Format.Rgbah or Image.Format.Rgbaf or Image.Format.Rgba8)
		{
			image.LinearToSrgb();
		}

		Error error = image.SavePng(path);
		return new Dictionary<string, object?>
		{
			["path"] = path,
			["width"] = image.GetWidth(),
			["height"] = image.GetHeight(),
			["saved"] = error == Error.Ok,
		};
	}

	/// <summary>`rumble`'s pad 0 on a handheld device's built-in vibrator.</summary>
	private static Dictionary<string, object?> HandheldRumble()
	{
		(bool running, float amplitude) = GameInput.HandheldRumbleReadout();
		return new Dictionary<string, object?>
		{
			["running"] = running,
			["amplitude"] = amplitude,
		};
	}

	private Dictionary<string, object?>? TryAnswerUiAndInputOp(string op, StreamPeerTcp client, JsonElement root)
	{
		switch (op)
		{
			case "frontend":
				return Ok(Refii.Core.Engine_TitleGame.Active.DebugRequest("frontend", root) ?? FrontEnd());

			case "worldicons":
				return Ok(WorldIcons());

			case "uirecord":
			{
				// Every UI statement the host receives, to a file (Engine_UiStatementRecord):
				// action start + path, stop, or status.
				string action = Text(root, "action", "status");
				if (action == "start")
				{
					string path = Text(root, "path", string.Empty);
					if (path.Length == 0)
					{
						return Refused("uirecord start needs a path");
					}

					Refii.Ui.Engine_UiStatementRecord.Start(path);
				}
				else if (action == "stop")
				{
					Refii.Ui.Engine_UiStatementRecord.Stop();
				}

				return Ok(new Dictionary<string, object?>
				{
					["recording"] = Refii.Ui.Engine_UiStatementRecord.Recording,
					["path"] = Refii.Ui.Engine_UiStatementRecord.Path,
					["lines"] = Refii.Ui.Engine_UiStatementRecord.Lines,
				});
			}

			case "wait":
			{
				// THE WAIT BELONGS TO THE GAME, NOT TO A SHELL LOOP. Driving through the
				// channel kept regressing into scripted sleeps because boot, load and settle
				// take minutes — and those blind sequences pressed into gameplay more than
				// once. The game knows its own state; a caller names the condition and this
				// answers when it holds, so one call replaces a polling loop that could not
				// see what it was waiting for.
				string until = root.TryGetProperty("for", out JsonElement f)
					? f.GetString() ?? string.Empty
					: string.Empty;
				double timeout = root.TryGetProperty("timeout", out JsonElement t)
					? t.GetDouble()
					: 120.0;
				uint wantScreen = root.TryGetProperty("screen", out JsonElement w)
					? (uint)w.GetInt64()
					: 0u;
				// Null means DEFERRED: the reply goes out from ServeWaits when the condition
				// holds. Signalled upward with a marker the responder recognises.
				string logMatch = root.TryGetProperty("match", out JsonElement lm)
					? lm.GetString() ?? string.Empty
					: string.Empty;
				return Wait(client, until, wantScreen, timeout, logMatch) ?? Deferred;
			}

			case "rumble":
			{
				// Per guest pad: the joypad holding it, the motors the guest states this frame
				// (XInput 0..65535, left = low-frequency), and what the joypad was last told.
				var pads = new List<object?>();
				for (int pad = 0; pad < 4; ++pad)
				{
					(int joypad, uint left, uint right, bool running, float weak, float strong) =
						GameInput.RumbleReadout(pad);
					pads.Add(new Dictionary<string, object?>
					{
						["pad"] = pad,
						["joypad"] = joypad,
						["left"] = left,
						["right"] = right,
						["running"] = running,
						["weak"] = weak,
						["strong"] = strong,
					});
				}

				return Ok(new Dictionary<string, object?>
				{
					// Both gates: the guest's SetRumbleEnabled switch and the launcher's controller_vibration.
					["guestSwitch"] = Refii.Core.Engine_TitleGame.Active.GuestVibrationEnabled,
					["launcherSwitch"] = GameInput.ControllerVibration,
					["pads"] = pads,
					["handheld"] = HandheldRumble(),
				});
			}

			case "menu":
			{
				// The guest's own menu verbs, not synthesized pad input. A direction is the screen's
				// own directional code (28 up, 29 down, 30 left, 31 right; +4 the release), the codes
				// `ScreenAction` accepts — the options page answers them natively, list screens
				// swallow them (their cursor is Godot's).
				string verb = root.TryGetProperty("verb", out JsonElement v)
					? v.GetString() ?? string.Empty
					: string.Empty;
				bool held = root.TryGetProperty("held", out JsonElement h) && h.GetBoolean();
				uint release = held ? 0u : 4u;
				uint result;
				switch (verb)
				{
					case "up":
						result = Refii.Host.HostBridge.ScreenAction(28u + release);
						break;
					case "down":
						result = Refii.Host.HostBridge.ScreenAction(29u + release);
						break;
					case "left":
						result = Refii.Host.HostBridge.ScreenAction(30u + release);
						break;
					case "right":
						result = Refii.Host.HostBridge.ScreenAction(31u + release);
						break;
					case "select":
						// The screen's own A (code 36): its arm reads the row Godot states.
						result = Refii.Host.HostBridge.ScreenAction(36u);
						break;
					case "action":
					{
						uint code = root.TryGetProperty("code", out JsonElement c)
							? (uint)c.GetInt64()
							: 36u;
						result = Refii.Host.HostBridge.ScreenAction(code);
						break;
					}
					case "event":
					{
						string name = root.TryGetProperty("name", out JsonElement n)
							? n.GetString() ?? string.Empty
							: string.Empty;
						int type = root.TryGetProperty("type", out JsonElement t2)
							? t2.GetInt32()
							: 0;
						uint id = root.TryGetProperty("id", out JsonElement i2)
							? (uint)i2.GetInt64()
							: 0u;

						// The title presses the row on its own list when its lists are Godot's (Fable 2:
						// the A path, its levers); otherwise the guest's MenuEvent.
						if (Refii.Core.Engine_TitleGame.Active.DebugMenuEvent(name, type, id) is { } pressed)
						{
							pressed["verb"] = verb;
							return pressed.TryGetValue("ok", out object? refused) && refused is false ? pressed : Ok(pressed);
						}

						result = Refii.Host.HostBridge.MenuEvent(name, type, id);
						break;
					}
					default:
						return new Dictionary<string, object?>
						{
							["ok"] = false,
							["error"] = "verb must be up/down/left/right/select/action/event",
						};
				}

				return Ok(new Dictionary<string, object?> { ["verb"] = verb, ["result"] = result });
			}

			case "action":
			{
				string name = root.TryGetProperty("name", out JsonElement n)
					? n.GetString() ?? string.Empty
					: string.Empty;
				if (name.Length == 0)
				{
					return new Dictionary<string, object?>
					{
						["ok"] = false, ["error"] = "action needs a name",
					};
				}

				// The mods' fx/recipes.json re-read and every dressed effect re-dressed, so a look
				// saved from the FX Lab shows in the running game without a restart.
				if (name == "fx-recipes-reload")
				{
					Refii.Fx.Engine_FxRecipes.Reload();
					return Ok(new Dictionary<string, object?> { ["recipes"] = Refii.Fx.Engine_FxRecipes.All.Count });
				}

				// A mod's tunable, live: "mod-setting <key> <value>" (Engine_ModSettings pushes the
				// files' values; this holds until the next push).
				if (name.StartsWith("mod-setting ", System.StringComparison.Ordinal))
				{
					string[] parts = name.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
					if (parts.Length != 3 || !float.TryParse(parts[2], System.Globalization.NumberStyles.Float,
						System.Globalization.CultureInfo.InvariantCulture, out float setting))
					{
						return new Dictionary<string, object?>
						{
							["ok"] = false, ["error"] = "mod-setting needs <key> <number>",
						};
					}

					Refii.Mods.ModSettings.Set(parts[1], setting);
					return Ok(new Dictionary<string, object?> { ["setting"] = parts[1], ["value"] = setting });
				}

				// What a mod's native code has published, live: "mod-value <key> [<key> ...]" —
				// what the HUD, the abilities page and the recipes are reading right now.
				if (name.StartsWith("mod-value ", System.StringComparison.Ordinal))
				{
					var values = new Dictionary<string, object?>();
					foreach (string key in name.Split(' ', System.StringSplitOptions.RemoveEmptyEntries).Skip(1))
					{
						values[key] = Refii.Host.HostBridge.TryGetModValue(key, out float value) ? value : null;
					}

					return Ok(new Dictionary<string, object?> { ["values"] = values });
				}

				// A player's store, live: "player-value <player> <key> [<key> ...]" — what this
				// machine reads for that player (the owner's values), saved or session alike.
				if (name.StartsWith("player-value ", System.StringComparison.Ordinal))
				{
					string[] words = name.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
					var values = new Dictionary<string, object?>();
					if (words.Length >= 2 && int.TryParse(words[1], out int player))
					{
						foreach (string key in words.Skip(2))
						{
							values[key] = Refii.Host.HostBridge.GetPlayerValue(player, key);
						}
					}

					return Ok(new Dictionary<string, object?> { ["values"] = values });
				}

				return Ok(new Dictionary<string, object?>
				{
					["queued"] = Refii.Host.HostBridge.PostFrontEndAction(name),
				});
			}

			case "call":
			{
				// debug-call on the guest's tick thread; the caller polls call-result until
				// seq passes the one returned here.
				string addr = root.TryGetProperty("addr", out JsonElement a)
					? a.GetString() ?? string.Empty
					: string.Empty;
				var pieces = new List<string> { addr };
				if (root.TryGetProperty("args", out JsonElement args))
				{
					foreach (JsonElement arg in args.EnumerateArray())
					{
						pieces.Add(arg.ValueKind == JsonValueKind.String
							? arg.GetString() ?? "0"
							: ((ulong)arg.GetInt64()).ToString("X"));
					}
				}

				ulong before = Refii.Host.HostBridge.DebugCallResult()?.Seq ?? 0;
				uint queued = Refii.Host.HostBridge.PostFrontEndAction(
					"debug-call:" + string.Join(":", pieces));
				return Ok(new Dictionary<string, object?>
				{
					["queued"] = queued, ["seqBefore"] = before,
				});
			}

			case "lua":
			{
				string chunk = root.TryGetProperty("chunk", out JsonElement c)
					? c.GetString() ?? string.Empty
					: string.Empty;
				if (chunk.Length == 0)
				{
					return new Dictionary<string, object?>
					{
						["ok"] = false, ["error"] = "lua needs a chunk",
					};
				}

				// "@game <chunk>" runs in the GAME VM (game scripts, mods' Lua) instead of the GUI's;
				// "@frontend <chunk>" in the mods' front-end Lua, as RefiiHost.frontend_lua posts it.
				const string gamePrefix = "@game ";
				const string frontendPrefix = "@frontend ";
				if (chunk.StartsWith(frontendPrefix, System.StringComparison.Ordinal))
				{
					Refii.Host.HostBridge.PostModCommand(Refii.Mods.ModLua.FrontendCommand + chunk.Substring(frontendPrefix.Length));
					return Ok(new Dictionary<string, object?> { ["posted"] = "frontend_lua" });
				}

				// The guest's GUI Lua is cut on both titles: no presentation carries a script library
				// to run a bare chunk in. Answered here, at once, with what does run.
				if (!chunk.StartsWith(gamePrefix, System.StringComparison.Ordinal))
				{
					return new Dictionary<string, object?>
					{
						["ok"] = false,
						["error"] = "the guest's GUI Lua is cut — run the chunk in the game VM: refii_eval " +
							"(returns its value), or refii_lua with the chunk prefixed '@game ' (ran or not)",
					};
				}

				string action = "debug-gamelua:" + chunk.Substring(gamePrefix.Length);
				ulong before = Refii.Host.HostBridge.DebugCallResult()?.Seq ?? 0;
				uint queued = Refii.Host.HostBridge.PostFrontEndAction(action);
				return Ok(new Dictionary<string, object?>
				{
					["queued"] = queued, ["seqBefore"] = before,
				});
			}

			case "call-result":
			{
				if (Refii.Host.HostBridge.DebugCallResult() is not { } result)
				{
					return new Dictionary<string, object?>
					{
						["ok"] = false, ["error"] = "no bridge",
					};
				}

				return Ok(new Dictionary<string, object?>
				{
					["seq"] = result.Seq,
					["addr"] = $"{result.Addr:X8}",
					["r3"] = $"{result.R3:X}",
					["note"] = result.Note,
				});
			}

			case "mod-errors":
			{
				// The mods' Lua errors numbered after `since` (0: every one kept), oldest first;
				// `seq` is the newest number, the `since` of the next ask.
				long since = root.TryGetProperty("since", out JsonElement s) && s.TryGetInt64(out long after)
					? after
					: 0;
				var errors = new List<Dictionary<string, object?>>();
				foreach (Refii.Mods.ModErrors.Entry entry in Refii.Mods.ModErrors.Recent(since))
				{
					errors.Add(new Dictionary<string, object?>
					{
						["seq"] = entry.Seq,
						["time"] = entry.Time.ToString("O"),
						["mod"] = entry.Mod,
						["text"] = entry.Text,
					});
				}

				return Ok(new Dictionary<string, object?>
				{
					["seq"] = Refii.Mods.ModErrors.Sequence,
					["errors"] = errors,
				});
			}

			case "mods-remount":
			{
				// The mods folded in again for this session (Refii.Mods.ModRemount); `lua: true` also
				// runs the composed init chunk in the game VM. Answered when the remount finishes —
				// the mount's passes run on its worker — with what refreshed and what needs a relaunch.
				bool lua = root.TryGetProperty("lua", out JsonElement l) && l.ValueKind == JsonValueKind.True;
				if (!Refii.Mods.ModRemount.Start(lua, report =>
					{
						Dictionary<string, object?> body = report.ToJson();
						if (report.Ok)
						{
							body = Ok(body);
						}

						if (client.GetStatus() == StreamPeerTcp.Status.Connected)
						{
							client.PutData(Encoding.UTF8.GetBytes(Refii.Core.Engine_Json.Serialize(body) + "\n"));
						}
					}, out string refused))
				{
					return new Dictionary<string, object?>
					{
						["ok"] = false, ["error"] = refused,
					};
				}

				return Deferred;
			}

			case "input-record":
			{
				string what = root.TryGetProperty("do", out JsonElement d)
					? d.GetString() ?? string.Empty
					: string.Empty;
				if (what == "start")
				{
					_recording = new List<PadFrame>();
					return Ok(new Dictionary<string, object?> { ["recording"] = true });
				}

				if (what == "stop")
				{
					List<PadFrame>? tape = _recording;
					_recording = null;
					if (tape is null || tape.Count == 0)
					{
						return new Dictionary<string, object?>
						{
							["ok"] = false, ["error"] = "nothing recorded",
						};
					}

					string path = root.TryGetProperty("path", out JsonElement p) &&
						p.GetString() is { Length: > 0 } given
							? given
							: ProjectSettings.GlobalizePath(
								$"user://logs/pad-{System.DateTime.Now:HHmmss}.jsonl");
					var text = new StringBuilder();
					foreach (PadFrame frame in tape)
					{
						text.AppendLine(JsonSerializer.Serialize(frame, Refii.Core.Engine_JsonContext.Default.PadFrame));
					}

					System.IO.File.WriteAllText(path, text.ToString());
					return Ok(new Dictionary<string, object?>
					{
						["frames"] = tape.Count, ["path"] = path,
					});
				}

				return new Dictionary<string, object?>
				{
					["ok"] = false, ["error"] = "do must be start or stop",
				};
			}

			case "input-replay":
			{
				string path = root.TryGetProperty("path", out JsonElement p)
					? p.GetString() ?? string.Empty
					: string.Empty;
				try
				{
					var frames = new List<PadFrame>();
					foreach (string line in System.IO.File.ReadLines(path))
					{
						if (line.Length != 0)
						{
							frames.Add(JsonSerializer.Deserialize(line, Refii.Core.Engine_JsonContext.Default.PadFrame));
						}
					}

					_replay = frames.ToArray();
					_replayAt = 0;
					return Ok(new Dictionary<string, object?> { ["frames"] = frames.Count });
				}
				catch (System.Exception error)
				{
					return new Dictionary<string, object?>
					{
						["ok"] = false, ["error"] = error.Message,
					};
				}
			}

			case "achievements":
			{
				// The achievement system end to end: `do` = state (default) | list | unlock |
				// lock | reset | toast. `unlock` takes the path the guest's own write takes
				// (store, file, toast queue, the set stated down to the guest's enumerator);
				// `toast` shows the presentation alone and unlocks nothing.
				string verb = root.TryGetProperty("do", out JsonElement dv)
					? dv.GetString() ?? "state"
					: "state";
				uint id = root.TryGetProperty("id", out JsonElement iv) && iv.ValueKind == JsonValueKind.Number
					? iv.GetUInt32()
					: 0u;
				Refii.Ui.Engine_AchievementToast? toast = Refii.Ui.Engine_AchievementToast.Current;
				var reply = new Dictionary<string, object?>();
				switch (verb)
				{
					case "state":
					case "list":
						break;

					case "unlock":
					case "toast":
						if (Refii.Achievements.Engine_Achievements.Definition(id) is null)
						{
							return new Dictionary<string, object?>
							{
								["ok"] = false,
								["error"] = $"{id} is not an achievement this title defines — `do: list` names them",
							};
						}

						if (verb == "unlock")
						{
							// NOT "unlocked": the state merged in below carries that key as the COUNT,
							// and it overwrote this answer — the first test read `unlocked: 3`.
							reply["newlyUnlocked"] = Refii.Achievements.Engine_Achievements.DebugUnlock(id);
							reply["note"] = (bool)reply["newlyUnlocked"]!
								? "unlocked — the toast is queued and the store is written"
								: "already unlocked — `do: lock` first to see it unlock again";
						}
						else
						{
							toast?.ShowNow(id, now: true);
							reply["toasting"] = toast is not null;
						}

						break;

					case "dial":
					{
						// One of the toast's look dials — see Engine_AchievementToast.Dials.
						string dial = root.TryGetProperty("name", out JsonElement dn)
							? dn.GetString() ?? string.Empty
							: string.Empty;
						if (!root.TryGetProperty("value", out JsonElement dval) ||
							dval.ValueKind != JsonValueKind.Number ||
							!Refii.Ui.Engine_AchievementToast.SetDial(dial, dval.GetSingle()))
						{
							return new Dictionary<string, object?>
							{
								["ok"] = false,
								["error"] = $"dial needs a known name and a number — got '{dial}'",
								["dials"] = Refii.Ui.Engine_AchievementToast.Dials,
							};
						}

						break;
					}

					case "lock":
						if (id == 0u)
						{
							return new Dictionary<string, object?>
							{
								["ok"] = false, ["error"] = "lock needs an id — `do: reset` re-locks everything",
							};
						}

						reply["relocked"] = Refii.Achievements.Engine_Achievements.DebugLock(id);
						break;

					case "reset":
						reply["relocked"] = Refii.Achievements.Engine_Achievements.DebugLock(0u);
						break;

					default:
						return new Dictionary<string, object?>
						{
							["ok"] = false,
							["error"] = $"unknown verb '{verb}' — state, list, unlock, lock, reset, toast or dial",
						};
				}

				foreach ((string key, object? value) in
					Refii.Achievements.Engine_Achievements.Describe(rows: verb == "list"))
				{
					reply[key] = value;
				}

				reply["dials"] = Refii.Ui.Engine_AchievementToast.Dials;
				reply["toast"] = toast?.State ?? "no toast node (no game window)";
				reply["toastsShown"] = toast?.Shown ?? 0;
				reply["lastToast"] = toast?.LastShown;
				return Ok(reply);
			}

			case "elements":
			{
				string match = root.TryGetProperty("match", out JsonElement m)
					? m.GetString() ?? string.Empty
					: string.Empty;
				int limit = root.TryGetProperty("limit", out JsonElement l) ? l.GetInt32() : 40;
				if (match.Length == 0)
				{
					return new Dictionary<string, object?>
					{
						["ok"] = false, ["error"] = "elements needs a match",
					};
				}

				// The RESOLVED state of matching elements across every live book — active,
				// drawn, opacity, node position. The ground truth a bound-but-ineffective
				// channel write is caught against.
				return Ok(new Dictionary<string, object?>
				{
					["elements"] = Engine_UiOwnedBook.DescribeLive(match, limit),
				});
			}

			case "log":
			{
				int lines = root.TryGetProperty("lines", out JsonElement n) ? n.GetInt32() : 40;
				string match = root.TryGetProperty("match", out JsonElement m)
					? m.GetString() ?? string.Empty
					: string.Empty;
				return Ok(Tail(lines, match));
			}

			case "hud":
			{
				string match = root.TryGetProperty("match", out JsonElement hm) ? hm.GetString() ?? string.Empty : string.Empty;
				Refii.Ui.Engine_UiModel.SpellAssignState spells = Refii.Host.HostBridge.GetSpellAssign();
				// The HUD walk's time, in milliseconds since the last read: the sections of
				// `Engine_UiCloneBinding.Apply` summed across every binding. Reading zeroes them,
				// and the first read starts them: the first reply's times are zero.
				double perTick = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
				var bindProfile = new Dictionary<string, object?>
				{
					["calls"] = Refii.Ui.Engine_UiCloneBinding.AppliedCalls,
					["nodes"] = Refii.Ui.Engine_UiCloneBinding.AppliedNodes,
					["transformMs"] = Refii.Ui.Engine_UiCloneBinding.TicksTransform * perTick,
					["drawMs"] = Refii.Ui.Engine_UiCloneBinding.TicksDraw * perTick,
					["materialMs"] = Refii.Ui.Engine_UiCloneBinding.TicksMaterial * perTick,
					["textureMs"] = Refii.Ui.Engine_UiCloneBinding.TicksTexture * perTick,
					["masksMs"] = Refii.Ui.Engine_UiCloneBinding.TicksMasks * perTick,
				};
				Refii.Ui.Engine_UiCloneBinding.ResetProfile();

				// The view's own sections around the binding.
				var walkProfile = new Dictionary<string, object?>
				{
					["walks"] = Refii.Ui.Engine_HudView.Walks,
					["pieces"] = Refii.Ui.Engine_HudView.WalkedPieces,
					["valuesMs"] = Refii.Ui.Engine_HudView.TicksValues * perTick,
					["gatesMs"] = Refii.Ui.Engine_HudView.TicksGates * perTick,
					["applyMs"] = Refii.Ui.Engine_HudView.TicksApply * perTick,
					["pipMs"] = Refii.Ui.Engine_HudView.TicksPip * perTick,
					["textsMs"] = Refii.Ui.Engine_HudView.TicksTexts * perTick,
					["placeMs"] = Refii.Ui.Engine_HudView.TicksPlace * perTick,
					["transformMs"] = Refii.Ui.Engine_HudView.TicksTransform * perTick,
					["driveMs"] = Refii.Ui.Engine_HudView.TicksDrive * perTick,
				};
				Refii.Ui.Engine_HudView.ResetWalkProfile();

				// The guest's stated health meters, 0..100: the bar's fill and its max track.
				Refii.Ui.Engine_HudValues? hudValues = Refii.Ui.Engine_HudView.Current?.Values;
				var healthMeters = new Dictionary<string, object?>();
				foreach (string name in new[] { "PlayerHealth", "PlayerHealthMax", "CoopHealth", "CoopHealthMax" })
				{
					healthMeters[name] = hudValues?.Meter(Refii.Ui.Engine_HudValues.Handle.For(name));
				}

				return Ok(new Dictionary<string, object?>
				{
					["healthMeters"] = healthMeters,
					["bindProfile"] = bindProfile,
					["walkProfile"] = walkProfile,
					["pieces"] = Refii.Ui.Engine_HudView.Current?.Describe(match),

					// Whether the pip marker exists. The pip is a `PrimDescName` inside the meter element in
					// the `.bgf`, which our builder makes no node from.
					["pipAnchorsFound"] = string.Join(",", Refii.Ui.Engine_HudView.PipAnchorsFound),
					["pipAnchorsMissing"] = string.Join(",", Refii.Ui.Engine_HudView.PipAnchorsMissing),

					// The guest's own meter, to split "not running one" from "not drawing it". The anchor
					// sets above are a running record, never cleared.
					["meter"] = Meter(),
					["spell"] = new Dictionary<string, object?>
					{
						["known"] = spells.Known,
						["assigned"] = spells.Assigned,
						["offered"] = spells.Offered,
						["abilitiesMode"] = spells.AbilitiesMode,
						["wheelOpen"] = spells.WheelOpen,
					},
				});
			}

			case "watch":
			{
				// One rig's drawn motion, frame by frame: `{"op":"watch","address":"4286C110"}` pins it,
				// `{"op":"watch"}` reads the ring back. `moved` is the total distance every bone on the
				// rig travelled between two consecutive drawn frames, beside the alpha and crossfade ratio.
				if (root.TryGetProperty("address", out JsonElement wantWatch))
				{
					string text = wantWatch.GetString() ?? string.Empty;
					if (text.StartsWith("0x", System.StringComparison.OrdinalIgnoreCase))
					{
						text = text[2..];
					}

					Refii.Animations.Engine_ClipAnimator.WatchAddress =
						uint.TryParse(text, System.Globalization.NumberStyles.HexNumber,
							System.Globalization.CultureInfo.InvariantCulture, out uint picked) ? picked : 0u;
				}

				return Ok(new Dictionary<string, object?>
				{
					["watching"] = $"{Refii.Animations.Engine_ClipAnimator.WatchAddress:X8}",
					["trace"] = Refii.Animations.Engine_ClipAnimator.WatchTrace(),
				});
			}

			case "alpha":
			{
				// The pose-blended rigs' alpha as a per-frame sequence; for clip-driven rigs, how
				// often a playhead re-timed and how often its correction ran at the speed limit
				// (Engine_ClipPlayhead) — both should stay near zero while a clip plays on.
				return Ok(new Dictionary<string, object?>
				{
					["trace"] = Refii.Entities.Engine_EntitySkeleton.AlphaTrace(),
					["clipRestarts"] = Refii.Animations.Engine_ClipPlayhead.Restarts,
					["clipSaturated"] = Refii.Animations.Engine_ClipPlayhead.Saturated,
				});
			}

			case "shot":
			{
				string path = root.TryGetProperty("path", out JsonElement p)
					? p.GetString() ?? string.Empty
					: string.Empty;

				// A CLOSE-UP: `addr` frames that entity in a private viewport. Call once with
				// `arm` to queue the render, then again with `path` a frame later to save it.
				if (root.TryGetProperty("addr", out JsonElement ca) && ca.ValueKind == JsonValueKind.String)
				{
					uint who = System.Convert.ToUInt32(ca.GetString(), 16);
					if (root.TryGetProperty("arm", out JsonElement arm) && arm.ValueKind == JsonValueKind.True)
					{
						string headBone = Refii.Core.Engine_TitleGame.Active.Rig.BoneName(Refii.Animations.Engine_TitleRig.RigRole.Head) ?? string.Empty;
						string bone = root.TryGetProperty("bone", out JsonElement bn) ? bn.GetString() ?? headBone : headBone;
						float distance = root.TryGetProperty("distance", out JsonElement di) ? (float)di.GetDouble() : 0.6f;
						int size = root.TryGetProperty("size", out JsonElement sz) ? sz.GetInt32() : 512;
						bool armed = GameEntities.Current?.ArmCloseup(who, bone, distance, size) ?? false;
						return Ok(new Dictionary<string, object?> { ["armed"] = armed });
					}

					Image? image = GameEntities.Current?.CloseupImage();
					if (image is null || path.Length == 0)
					{
						return Ok(new Dictionary<string, object?> { ["error"] = "not armed" });
					}

					System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
					return Ok(new Dictionary<string, object?>
					{
						["path"] = path,
						["saved"] = image.SavePng(path) == Error.Ok,
						["width"] = image.GetWidth(),
					});
				}

				return Ok(Shot(path));
			}

			case "press":
			{
				uint mask = root.TryGetProperty("buttons", out JsonElement b)
					? (uint)b.GetInt64()
					: 0u;
				int frames = root.TryGetProperty("frames", out JsonElement f) ? f.GetInt32() : 8;
				int pad = root.TryGetProperty("pad", out JsonElement p) ? p.GetInt32() : 0;
				if (pad is < 0 or > 3)
				{
					return new Dictionary<string, object?>
					{
						["ok"] = false,
						["error"] = $"pad {pad} is not 0..3",
					};
				}

				if (root.TryGetProperty("joypad", out JsonElement jp) && jp.ValueKind == JsonValueKind.True)
				{
					return JoypadPress(root, mask, frames, pad);
				}

				_pressPad = pad;
				_debugPads |= 1 << pad;
				_pressed = mask;
				_pressFrames = frames < 1 ? 1 : frames;

				// Sticks and triggers ride the same hold: -1..1 floats, XInput-scaled here.
				static int Scale(JsonElement parent, string name) =>
					parent.TryGetProperty(name, out JsonElement axis)
						? (int)(Mathf.Clamp((float)axis.GetDouble(), -1f, 1f) * 32767f)
						: 0;
				_stickLX = Scale(root, "lx");
				_stickLY = Scale(root, "ly");
				_stickRX = Scale(root, "rx");
				_stickRY = Scale(root, "ry");
				_trigL = root.TryGetProperty("lt", out JsonElement lt)
					? (uint)(Mathf.Clamp((float)lt.GetDouble(), 0f, 1f) * 255f)
					: 0u;
				_trigR = root.TryGetProperty("rt", out JsonElement rt)
					? (uint)(Mathf.Clamp((float)rt.GetDouble(), 0f, 1f) * 255f)
					: 0u;
				_stickFrames = _stickLX != 0 || _stickLY != 0 || _stickRX != 0 ||
					_stickRY != 0 || _trigL != 0 || _trigR != 0
						? _pressFrames
						: 0;
				return Ok(new Dictionary<string, object?>
				{
					["buttons"] = mask,
					["pad"] = pad,
					["frames"] = _pressFrames,
					["sticks"] = _stickFrames > 0,
				});
			}

			case "hold":
			{
				// A LEASED hold on a player's pad (ModInputPresses.Lease): `player` 1 or 2, `button` input.json's
				// name or LT / RT, `held` true / a trigger's pull (false or 0 releases), `ms` the lease. Down until
				// the lease runs out unless held again, or until a person uses that player's own devices.
				int holdPlayer = root.TryGetProperty("player", out JsonElement holdP) ? holdP.GetInt32() : 1;
				string holdButton = root.TryGetProperty("button", out JsonElement holdB) ? holdB.GetString() ?? string.Empty : string.Empty;
				long holdHeld = !root.TryGetProperty("held", out JsonElement holdH) ? 1L : holdH.ValueKind switch
				{
					JsonValueKind.True => 1L,
					JsonValueKind.False or JsonValueKind.Null => 0L,
					JsonValueKind.Number => holdH.GetInt64(),
					_ => 1L,
				};
				ulong leaseMs = root.TryGetProperty("ms", out JsonElement holdMs) && holdMs.TryGetInt64(out long holdMsValue) && holdMsValue > 0
					? (ulong)holdMsValue
					: DefaultLeaseMs;
				if (!Refii.Mods.ModInputPresses.Lease(holdPlayer, holdButton, holdHeld, Time.GetTicksMsec(), leaseMs))
				{
					return new Dictionary<string, object?>
					{
						["ok"] = false,
						["error"] = $"no pad button '{holdButton}' for player {holdPlayer} (1 or 2; input.json's names, LT / RT)",
					};
				}

				return Ok(new Dictionary<string, object?>
				{
					["player"] = holdPlayer,
					["button"] = holdButton,
					["leaseMs"] = holdHeld > 0 ? (long)System.Math.Min(leaseMs, Refii.Mods.ModInputPresses.MaxLeaseMs) : 0L,
					["held"] = Refii.Mods.ModInputPresses.For(holdPlayer).Held.ToArray(),
				});
			}

			case "input":
				return Ok(new Dictionary<string, object?> { ["keys"] = GameInput.DescribeKeys() });

			case "pads":
			{
				Dictionary<string, object?> pads = GameDebugDummyPad.Answer(
					root.TryGetProperty("do", out JsonElement padsDo) ? padsDo.GetString() : null,
					root.TryGetProperty("pad", out JsonElement padsSeat) ? padsSeat.GetInt32() : null,
					root.TryGetProperty("family", out JsonElement padsFamily) ? padsFamily.GetString() : null);
				return pads.ContainsKey("error") ? pads : Ok(pads);
			}

			case "mouse":
			{
				// THE MOUSE through Godot's own input pipeline, as a player's arrives: a move to a
				// window pixel (or 0..1 of the window), a button held `frames` frames and released by
				// ReleaseHeldMouse, wheel notches as press/release pairs. The device switch
				// (GameInput.DetectDevice), the pointer (Engine_UiPointer) and the play bindings
				// (Input.IsMouseButtonPressed) see what a player's mouse would make.
				_mouseScriptedAt = Time.GetTicksMsec();
				Vector2I window = GetWindow().Size;
				Vector2 from = _mouseAt ?? (Vector2)(DisplayServer.MouseGetPosition() - GetWindow().Position);
				Vector2 at = from;
				bool move = root.TryGetProperty("x", out JsonElement mx) & root.TryGetProperty("y", out JsonElement my);
				if (move)
				{
					bool normalized = root.TryGetProperty("normalized", out JsonElement nz) && nz.ValueKind == JsonValueKind.True;
					(float px, float py) = GameDebugMouse.WindowPoint(
						(float)mx.GetDouble(), (float)my.GetDouble(), normalized, window.X, window.Y);
					at = new Vector2(px, py);
					Input.ParseInputEvent(new InputEventMouseMotion
					{
						Position = at, GlobalPosition = at, Relative = at - from, ScreenRelative = at - from,
						Velocity = (at - from) * 60f, ButtonMask = _mouseMask,
					});
				}

				_mouseAt = at;
				string click = root.TryGetProperty("click", out JsonElement c) ? c.GetString() ?? string.Empty : string.Empty;
				MouseButton button = click switch
				{
					"left" => MouseButton.Left,
					"right" => MouseButton.Right,
					"middle" => MouseButton.Middle,
					_ => MouseButton.None,
				};
				int holdFrames = 0;
				if (button != MouseButton.None)
				{
					if (_heldMouse != MouseButton.None)
					{
						_mouseFrames = 1;
						ReleaseHeldMouse();
					}

					holdFrames = root.TryGetProperty("frames", out JsonElement hf) ? System.Math.Max(1, hf.GetInt32()) : 3;
					_mouseMask |= MaskOf(button);
					Input.ParseInputEvent(new InputEventMouseButton
					{
						Position = at, GlobalPosition = at, ButtonIndex = button, Pressed = true, ButtonMask = _mouseMask,
					});
					_heldMouse = button;
					_mouseFrames = holdFrames;
				}

				int wheel = root.TryGetProperty("wheel", out JsonElement w) ? w.GetInt32() : 0;
				for (int i = 0; i < System.Math.Abs(wheel); ++i)
				{
					MouseButton notch = wheel < 0 ? MouseButton.WheelUp : MouseButton.WheelDown;
					Input.ParseInputEvent(new InputEventMouseButton
					{
						Position = at, GlobalPosition = at, ButtonIndex = notch, Pressed = true, Factor = 1f,
						ButtonMask = _mouseMask | MaskOf(notch),
					});
					Input.ParseInputEvent(new InputEventMouseButton
					{
						Position = at, GlobalPosition = at, ButtonIndex = notch, Pressed = false, Factor = 1f,
						ButtonMask = _mouseMask,
					});
				}

				return Ok(new Dictionary<string, object?>
				{
					["x"] = at.X, ["y"] = at.Y, ["window"] = new[] { window.X, window.Y },
					["moved"] = move, ["click"] = click, ["frames"] = holdFrames, ["wheel"] = wheel,
					["keyboardMouse"] = Engine_UiInputMode.KeyboardMouse,
					["focused"] = GetWindow().HasFocus(),
				});
			}

			case "key":
			{
				// A KEYBOARD key through Godot's own input pipeline, as a player's would arrive: the
				// device switch takes the keyboard, the bindings (key_*) read it down, the prompts
				// turn to keycaps. Held for `frames` frames, then released the same way.
				string name = root.TryGetProperty("name", out JsonElement n) ? n.GetString() ?? string.Empty : string.Empty;
				Key key = OS.FindKeycodeFromString(name);
				if (key == Key.None)
				{
					return new Dictionary<string, object?> { ["ok"] = false, ["error"] = $"no key named '{name}'" };
				}

				if (_heldKey != Key.None)
				{
					_keyFrames = 1;
					ReleaseHeldKey();
				}

				int frames = root.TryGetProperty("frames", out JsonElement kf) ? kf.GetInt32() : 8;
				Input.ParseInputEvent(new InputEventKey { Keycode = key, PhysicalKeycode = key, Pressed = true });
				_heldKey = key;
				_keyFrames = frames < 1 ? 1 : frames;
				return Ok(new Dictionary<string, object?> { ["key"] = OS.GetKeycodeString(key), ["frames"] = _keyFrames });
			}

			default:
				return null;
		}
	}
}
