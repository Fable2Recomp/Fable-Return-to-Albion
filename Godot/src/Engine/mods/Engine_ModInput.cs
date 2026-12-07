using System;
using System.Collections.Generic;
using Godot;
using Refii.Host;

namespace Refii.Mods;

/// <summary>
/// A mod's own input actions: <c>input.json</c> in the package, an object keyed by action name
/// whose values bind keys (Godot key names), pad buttons (<see cref="JoyButton"/> names or the
/// Xbox aliases A/B/X/Y/LB/RB/L3/R3/LT/RT/Start/Back) and at most one pad axis, under an optional
/// <c>"chord"</c> (a held LT / RT / LB / RB, or a key). Actions are
/// scoped <c>&lt;mod&gt;.&lt;action&gt;</c>; each is also a Godot <see cref="InputMap"/> action
/// <c>mod.&lt;mod&gt;.&lt;action&gt;</c> so the Godot side sees it. A mod CLAIMS an action for a
/// player (<see cref="Claim"/>: <c>Refii.input_claim</c>, <c>RefiiHost.claim_input</c>,
/// <c>refii_mod_input_claim</c>) to take its buttons away from the guest while keeping the events.
/// An action may also state how a touchscreen presses it (<c>"touch"</c>, <see cref="ModInputTouch"/>).
/// </summary>
/// <remarks>
/// Polled once per frame from <c>GameInput._Process</c>, after the pads are assigned, with the
/// same focus gate the pads have: an unfocused window reads every device as released. Player 1
/// is the keyboard plus the joypad holding guest pad 0; player 2 is the joypad holding guest
/// pad 1 (<c>GameInput.JoypadForPad</c>) — the pad the local drop-in binds. Only EDGES reach the
/// guest: <see cref="HostBridge.PostModInput"/> is called once when an action goes down and once
/// when it comes up, per player, and the mod event bus raises <c>input_action</c>
/// (<c>name</c>, <c>player</c>, <c>pressed</c>) for each. An action that is still down when its
/// set reloads, or when the devices lose focus, is released exactly once.
/// <para>THE PLAYER'S REBINDS STAND OVER THE FILE'S, where the shipped keys' do: refii.toml, as
/// <c>key_&lt;mod&gt;.&lt;action&gt;</c> (a comma list of Godot key names) and
/// <c>pad_&lt;mod&gt;.&lt;action&gt;</c> (a comma list of pad button names or the Xbox aliases,
/// <c>LT</c> / <c>RT</c> the triggers); <c>none</c> unbinds. A key absent or empty leaves the
/// declaration in force. Read with the shipped keys (<see cref="ReadBindings"/>, from
/// <c>GameInput.ReadControlSettings</c>, so a launcher edit lands within two seconds) and written
/// by the Options › Controls page (<see cref="ModInputUi"/>). An axis is never rebound.</para>
/// <para>A PAD BINDING NAMES THE GAME'S BUTTON, not the physical one: the player's controller
/// remap (<c>padmap_*</c>, <see cref="Refii.Core.Engine_PadRemap"/>) applies first, so an action on
/// "A" fires on whatever presses the game's A, and its claim withholds the game's A.</para>
/// </remarks>
public static class ModInput
{
	public const string ModInputPath = "input.json";

	/// <summary>The InputMap prefix every mod action is registered under.</summary>
	public const string ActionPrefix = "mod.";

	/// <summary>A trigger counts as pressed past this much of its travel; a stick axis past this deflection.</summary>
	public const float AxisThreshold = 0.5f;

	/// <summary>
	/// <c>InputMap</c>'s "every device": an event bound with this device matches a press from any
	/// joypad. Held by a test against the running engine, since no binding names the constant.
	/// </summary>
	internal const int AllDevices = -1;

	/// <summary>The refii.toml keys a rebind lives under, before the scoped action name.</summary>
	public const string KeyPrefix = "key_";

	public const string PadPrefix = "pad_";

	/// <summary>The stored value that unbinds a device from an action.</summary>
	public const string Unbound = "none";

	/// <summary>One declared action, as the file states it (the mod's defaults; <see cref="EffectiveKeys"/> is what is read).</summary>
	public sealed record Action(
		string Name,
		string Mod,
		string Label,
		IReadOnlyList<Key> Keys,
		IReadOnlyList<JoyButton> Buttons,
		IReadOnlyList<JoyAxis> Triggers,
		JoyAxis? Axis,
		int AxisSign)
	{
		/// <summary>The Godot InputMap action name.</summary>
		public StringName InputMapAction => ActionPrefix + Name;

		/// <summary>
		/// The held modifier the action fires under (<c>"chord"</c>): LT, RT, LB or RB on the pad, or
		/// a Godot key name on the keyboard; empty for a plain action. While a chord's modifier is
		/// held, a plain action on the same button or key does not fire.
		/// </summary>
		public string Chord { get; init; } = string.Empty;

		/// <summary>What <see cref="Chord"/> names (<see cref="ModInputClaims.ParseModifier"/>).</summary>
		public ModInputClaims.Modifier ChordModifier => ModInputClaims.ParseModifier(Chord);

		/// <summary>The chord's key when it names one, else <see cref="Key.None"/>.</summary>
		public Key ChordKey { get; init; } = Key.None;

		/// <summary>What the controller's mod wheel calls it (<c>"wheel"</c>, <see cref="ModWheel"/>); empty for not on the wheel.</summary>
		public string Wheel { get; init; } = string.Empty;

		/// <summary>The picture on its wedge (<c>"wheel_icon"</c>): a game texture or a PNG the mod ships; empty for none.</summary>
		public string WheelIcon { get; init; } = string.Empty;

		/// <summary>
		/// The players whose wheel offers it (<c>"wheel_players"</c>: 1, 2 or both): an action the mod acts on for
		/// one player only is not offered to the other, so no wedge chooses nothing. Both when the file states none.
		/// </summary>
		public WheelPlayers WheelFor { get; init; } = WheelPlayers.Both;

		/// <summary>Whether <paramref name="player"/>'s (1 or 2) wheel offers it.</summary>
		public bool OnWheelOf(int player) => (WheelFor & (player == 2 ? WheelPlayers.Two : WheelPlayers.One)) != 0;

		/// <summary>How a touchscreen presses it (<c>"touch"</c>, <see cref="ModInputTouch"/>); null for no pill or caption.</summary>
		public ModInputTouch.Spec? Touch { get; init; }
	}

	/// <summary>The players a wheel entry is offered to (<c>"wheel_players"</c>).</summary>
	[Flags]
	public enum WheelPlayers
	{
		One = 1,
		Two = 2,
		Both = One | Two,
	}

	private static List<Action>? _actions;

	/// <summary>The InputMap actions this class registered, erased before the next load.</summary>
	private static readonly List<StringName> _registered = new();

	/// <summary>Down state as last posted, keyed by (action name, player).</summary>
	private static readonly Dictionary<(string, int), bool> _held = new();

	/// <summary>The player's key rebinds by action name (an empty list is "none").</summary>
	private static readonly Dictionary<string, List<Key>> _keyRebinds = new(StringComparer.Ordinal);

	/// <summary>The player's pad rebinds by action name (both empty is "none").</summary>
	private static readonly Dictionary<string, (List<JoyButton> Buttons, List<JoyAxis> Triggers)> _padRebinds =
		new(StringComparer.Ordinal);

	/// <summary>The control settings last read, applied again when the actions reload.</summary>
	private static IReadOnlyDictionary<string, string>? _lastValues;

	/// <summary>
	/// THE CLAIMS: (scoped action name, player) pairs a mod holds. While claimed, the action's
	/// bound pad buttons, triggers and keys are withheld from the pad the guest sees for that
	/// player (<see cref="Withhold"/>, <see cref="WithheldKeys"/>) — and a chord action's modifier
	/// too while the chord is held — but the action's own <c>input_action</c> events still fire.
	/// Cleared when the mod set reloads, when the mods' Lua reloads and when the game goes down.
	/// </summary>
	private static readonly HashSet<(string Action, int Player)> _claims = new();

	/// <summary>Bumped on every claim change, for a caller that caches what it withholds.</summary>
	public static int ClaimGeneration { get; private set; }

	/// <summary>
	/// Claims or releases <paramref name="action"/> (the scoped <c>&lt;mod&gt;.&lt;action&gt;</c> name)
	/// for <paramref name="player"/> (1 or 2; 0 for both). False for an unknown action or player.
	/// </summary>
	public static bool Claim(int player, string action, bool on)
	{
		string name = (action ?? string.Empty).Trim();
		if (name.Length == 0 || player is < 0 or > 2 || !Has(All, name))
		{
			return false;
		}

		bool changed = false;
		foreach (int p in player == 0 ? new[] { 1, 2 } : new[] { player })
		{
			changed |= on ? _claims.Add((name, p)) : _claims.Remove((name, p));
		}

		if (changed)
		{
			++ClaimGeneration;
			GD.Print($"[mod-input] '{name}' {(on ? "claimed" : "released")} for player {(player == 0 ? "1 and 2" : player.ToString())}");
		}

		return true;
	}

	/// <summary>Whether <paramref name="action"/> is claimed for <paramref name="player"/> (1 or 2).</summary>
	public static bool Claimed(int player, string action) => _claims.Contains(((action ?? string.Empty).Trim(), player));

	/// <summary>The actions claimed for <paramref name="player"/>, in declaration order.</summary>
	public static List<string> Claims(int player)
	{
		var list = new List<string>();
		foreach (Action action in All)
		{
			if (_claims.Contains((action.Name, player)))
			{
				list.Add(action.Name);
			}
		}

		return list;
	}

	/// <summary>Releases every claim (a Lua reload, the game going down, the set reloading).</summary>
	public static void ClearClaims()
	{
		if (_claims.Count != 0)
		{
			_claims.Clear();
			++ClaimGeneration;
		}
	}

	/// <summary>
	/// Takes the claimed actions' bindings out of one pad state before the guest reads it:
	/// each claimed action's pad buttons (their XInput bits) and triggers (zeroed), and, for a
	/// chord action whose modifier is held now, the modifier itself. The state is the merged one
	/// GameInput built (keyboard folded in), so a key-driven chord is seen through its pad bits.
	/// SUSPENDED while a menu or box holds that player's input (<see cref="MenuHolds"/>): the claims stay
	/// recorded and the menu gets every button until it closes.
	/// </summary>
	public static void Withhold(int player, ref uint buttons, ref uint leftTrigger, ref uint rightTrigger)
	{
		if (_claims.Count == 0 || _actions is null || MenuHolds(player))
		{
			return;
		}

		player = PadPlayer(player);

		uint before = buttons;
		uint lt = leftTrigger, rt = rightTrigger;
		foreach (Action action in _actions)
		{
			if (!_claims.Contains((action.Name, player)))
			{
				continue;
			}

			ModInputClaims.Modifier modifier = action.ChordModifier;
			bool chordHeld = modifier == ModInputClaims.Modifier.None ||
				(modifier == ModInputClaims.Modifier.Key ? ChordKeyHeld(action) : ModInputClaims.ModifierHeld(modifier, before, lt, rt));
			if (!chordHeld)
			{
				continue;
			}

			(IReadOnlyList<JoyButton> padButtons, IReadOnlyList<JoyAxis> triggers) = EffectivePad(action);
			buttons &= ~ModInputClaims.PadBits(padButtons);
			foreach (JoyAxis trigger in triggers)
			{
				if (trigger == JoyAxis.TriggerLeft) leftTrigger = 0;
				if (trigger == JoyAxis.TriggerRight) rightTrigger = 0;
			}

			// The chord's own modifier goes with it while the chord is active.
			switch (modifier)
			{
				case ModInputClaims.Modifier.LT: leftTrigger = 0; break;
				case ModInputClaims.Modifier.RT: rightTrigger = 0; break;
				case ModInputClaims.Modifier.LB:
				case ModInputClaims.Modifier.RB: buttons &= ~ModInputClaims.ModifierBit(modifier); break;
			}
		}
	}

	/// <summary>
	/// The keys the keyboard's own pad mapping must ignore for player 1: every claimed action's
	/// keys, and a claimed chord's key while it is held. Empty with nothing claimed, and while a menu or
	/// box holds the keyboard's seat (<see cref="MenuHolds"/>).
	/// </summary>
	public static IReadOnlySet<Key> WithheldKeys()
	{
		_withheldKeys.Clear();
		if (_claims.Count == 0 || _actions is null || MenuHolds(1))
		{
			return _withheldKeys;
		}

		foreach (Action action in _actions)
		{
			if (!_claims.Contains((action.Name, 1)))
			{
				continue;
			}

			if (action.ChordModifier == ModInputClaims.Modifier.Key)
			{
				if (!ChordKeyHeld(action))
				{
					continue;
				}

				_withheldKeys.Add(action.ChordKey);
			}
			else if (action.ChordModifier != ModInputClaims.Modifier.None && !PadModifierHeld(action, JoypadOf(1)))
			{
				continue;
			}

			foreach (Key key in EffectiveKeys(action))
			{
				_withheldKeys.Add(key);
			}
		}

		return _withheldKeys;
	}

	private static readonly HashSet<Key> _withheldKeys = new();

	/// <summary>
	/// ORs a mod's presses (<see cref="ModInputPresses"/>) into one pad state, after the claims are
	/// withheld: the guest reads them as that player's own pad. The guest's game tick is read once
	/// per frame, and only while something is pressed. Suspended, as the claims are, while a menu or box
	/// holds that player's input (<see cref="MenuHolds"/>).
	/// </summary>
	public static void Press(int player, ref uint buttons, ref uint leftTrigger, ref uint rightTrigger)
	{
		if (!ModInputPresses.Any || MenuHolds(player))
		{
			return;
		}

		player = PadPlayer(player);

		ulong frame = Engine.GetProcessFrames();
		if (frame != _pressTickFrame)
		{
			_pressTickFrame = frame;
			(double Seconds, uint Tick)? clock = HostBridge.SimClock();
			_pressTickKnown = clock is not null;
			_pressTick = clock?.Tick ?? 0u;
		}

		ModInputPresses.Apply(player, ref buttons, ref leftTrigger, ref rightTrigger, _pressTick, _pressTickKnown, Time.GetTicksMsec());
	}

	/// <summary>
	/// A person used <paramref name="player"/>'s own devices this frame (the keyboard, the touch controls, a
	/// joypad the debug channel is not driving): the debug channel's leases on that player's pad let go
	/// (<see cref="ModInputPresses.ReleaseLeases"/>), so a scripted hold never outlasts the person taking over.
	/// A mod's holds stand.
	/// </summary>
	public static void PersonInput(int player)
	{
		if (!ModInputPresses.Any)
		{
			return;
		}

		player = PadPlayer(player);
		List<string> released = ModInputPresses.ReleaseLeases(player);
		if (released.Count != 0)
		{
			GD.Print($"[input] player {player}'s own pad was used: the debug channel's holds let go ({string.Join(", ", released)})");
		}
	}

	/// <summary>
	/// Keeps a pad state's split of physical and other buttons in step with <see cref="Withhold"/>
	/// and <see cref="Press"/>, given its buttons before each: a withheld bit leaves both, and a
	/// pressed one joins the other buttons. Where the transport publishes that split (Android's
	/// controller mailbox, whose guest reads the physical phases and the other buttons rather than
	/// the plain bits) a press would otherwise never arrive and a claimed button would still reach
	/// the game.
	/// </summary>
	public static void KeepSplit(ref Refii.Game.GameInput.PadState state, uint beforeWithhold, uint beforePress)
	{
		uint withheld = beforeWithhold & ~beforePress;
		state.PhysicalButtons &= ~withheld;
		state.OtherButtons &= ~withheld;
		state.OtherButtons |= state.Buttons & ~beforePress;
	}

	private static ulong _pressTickFrame = ulong.MaxValue;
	private static uint _pressTick;
	private static bool _pressTickKnown;

	private static int JoypadOf(int player) => Refii.Game.GameInput.JoypadForPad(player - 1);

	/// <summary>
	/// Whether a menu or box holds the input of the local seat <paramref name="seat"/> (1 this machine's first pad, 2
	/// local player two's), as the title states it (<see cref="Refii.Game.GameTitleInput.MenuHolds"/>). Per player: player
	/// two's menu leaves player one's claims standing. The mod wheel is not a menu here; it takes its own buttons.
	/// </summary>
	private static bool MenuHolds(int seat) => Refii.Core.Engine_TitleGame.Active.Input.MenuHolds(seat);

	private static bool ChordKeyHeld(Action action) =>
		action.ChordKey != Key.None && !Refii.Game.GameDevMenu.KeyboardCaptured &&
		(Input.IsKeyPressed(action.ChordKey) || Input.IsPhysicalKeyPressed(action.ChordKey));

	/// <summary>Whether a pad chord's modifier is held on a joypad (a key chord: on the keyboard).</summary>
	private static bool PadModifierHeld(Action action, int joypad)
	{
		switch (action.ChordModifier)
		{
			case ModInputClaims.Modifier.None: return true;
			case ModInputClaims.Modifier.Key: return ChordKeyHeld(action);
		}

		if (joypad < 0)
		{
			return false;
		}

		return action.ChordModifier switch
		{
			ModInputClaims.Modifier.LT => Refii.Game.GameInput.GameTrigger(joypad, JoyAxis.TriggerLeft) > AxisThreshold,
			ModInputClaims.Modifier.RT => Refii.Game.GameInput.GameTrigger(joypad, JoyAxis.TriggerRight) > AxisThreshold,
			ModInputClaims.Modifier.LB => Refii.Game.GameInput.GameButtonHeld(joypad, JoyButton.LeftShoulder),
			ModInputClaims.Modifier.RB => Refii.Game.GameInput.GameButtonHeld(joypad, JoyButton.RightShoulder),
			_ => false,
		};
	}

	/// <summary>Every action the enabled mods declare, in load order.</summary>
	public static IReadOnlyList<Action> All => _actions ??= Load();

	/// <summary>Drops the loaded set; the next pump reads the files and registers the actions again.</summary>
	public static void Reload()
	{
		_actions = null;
		ClearClaims();
		ModInputPresses.Clear();
		ModInputTouch.Clear();
	}

	/// <summary>The refii.toml key holding an action's keyboard rebind.</summary>
	public static string KeySettingKey(Action action) => KeyPrefix + action.Name;

	/// <summary>The refii.toml key holding an action's pad rebind.</summary>
	public static string PadSettingKey(Action action) => PadPrefix + action.Name;

	/// <summary>The keys read for an action: the player's rebind when one is stored, else the file's.</summary>
	public static IReadOnlyList<Key> EffectiveKeys(Action action) =>
		_keyRebinds.TryGetValue(action.Name, out List<Key>? keys) ? keys : action.Keys;

	/// <summary>The pad buttons and triggers read for an action: the player's rebind when stored, else the file's.</summary>
	public static (IReadOnlyList<JoyButton> Buttons, IReadOnlyList<JoyAxis> Triggers) EffectivePad(Action action) =>
		_padRebinds.TryGetValue(action.Name, out (List<JoyButton> Buttons, List<JoyAxis> Triggers) pad)
			? (pad.Buttons, pad.Triggers)
			: (action.Buttons, action.Triggers);

	/// <summary>
	/// The player's rebinds from the control settings (refii.toml's values, the dictionary the
	/// shipped keys are read from): every action's <c>key_</c> / <c>pad_</c> entry, and the InputMap
	/// actions registered again with what is now in force. The same instance twice is a no-op.
	/// </summary>
	public static void ReadBindings(IReadOnlyDictionary<string, string> values)
	{
		if (ReferenceEquals(values, _lastValues))
		{
			return;
		}

		_lastValues = values;
		if (_actions is null)
		{
			return;  // applied by Load when the actions are read
		}

		ApplyRebinds(_actions, values);
		foreach (Action action in _actions)
		{
			Register(action);
		}
	}

	private static void ApplyRebinds(IReadOnlyList<Action> actions, IReadOnlyDictionary<string, string>? values)
	{
		_keyRebinds.Clear();
		_padRebinds.Clear();
		if (values is null)
		{
			return;
		}

		foreach (Action action in actions)
		{
			if (values.TryGetValue(KeySettingKey(action), out string? keyText) && Stored(keyText) is { } keys)
			{
				var list = new List<Key>();
				foreach (string name in Names(keys))
				{
					Key key = OS.FindKeycodeFromString(name);
					if (key == Key.None)
					{
						GD.PushWarning($"[mod-input] {KeySettingKey(action)}: unknown key '{name}'; ignored");
						continue;
					}

					list.Add(key);
				}

				_keyRebinds[action.Name] = list;
			}

			if (values.TryGetValue(PadSettingKey(action), out string? padText) && Stored(padText) is { } pad)
			{
				(List<JoyButton> buttons, List<JoyAxis> triggers, List<string> unknown) = ParsePad(pad);
				foreach (string name in unknown)
				{
					GD.PushWarning($"[mod-input] {PadSettingKey(action)}: unknown button '{name}'; ignored");
				}

				_padRebinds[action.Name] = (buttons, triggers);
			}
		}
	}

	/// <summary>A stored rebind's names: null for absent or empty (the file's binding stands), the empty text for <see cref="Unbound"/>.</summary>
	private static string? Stored(string raw)
	{
		string text = raw.Trim().Trim('"').Trim();
		if (text.Length == 0)
		{
			return null;
		}

		return text.Equals(Unbound, StringComparison.OrdinalIgnoreCase) ? string.Empty : text;
	}

	/// <summary>The names of a comma list, trimmed, empties dropped.</summary>
	public static IEnumerable<string> Names(string list)
	{
		foreach (string part in list.Split(','))
		{
			if (part.Trim() is { Length: > 0 } name)
			{
				yield return name;
			}
		}
	}

	/// <summary>A pad rebind's comma list as buttons and triggers, with the names nothing matched.</summary>
	public static (List<JoyButton> Buttons, List<JoyAxis> Triggers, List<string> Unknown) ParsePad(string list)
	{
		var buttons = new List<JoyButton>();
		var triggers = new List<JoyAxis>();
		var unknown = new List<string>();
		foreach (string name in Names(list))
		{
			if (TryButton(name, out JoyButton button))
			{
				buttons.Add(button);
			}
			else if (TryTrigger(name, out JoyAxis trigger))
			{
				triggers.Add(trigger);
			}
			else
			{
				unknown.Add(name);
			}
		}

		return (buttons, triggers, unknown);
	}

	/// <summary>A pad button's name as the file and refii.toml spell it: the Xbox alias where one exists.</summary>
	public static string PadName(JoyButton button) => button switch
	{
		JoyButton.A => "A",
		JoyButton.B => "B",
		JoyButton.X => "X",
		JoyButton.Y => "Y",
		JoyButton.LeftShoulder => "LB",
		JoyButton.RightShoulder => "RB",
		JoyButton.LeftStick => "L3",
		JoyButton.RightStick => "R3",
		JoyButton.Start => "Start",
		JoyButton.Back => "Back",
		_ => button.ToString(),
	};

	/// <summary>A trigger's name: LT or RT.</summary>
	public static string TriggerName(JoyAxis axis) => axis == JoyAxis.TriggerLeft ? "LT" : "RT";

	/// <summary>An action's declared pad binding as the comma list refii.toml would hold.</summary>
	public static string DeclaredPadText(Action action)
	{
		var names = new List<string>();
		foreach (JoyButton button in action.Buttons)
		{
			names.Add(PadName(button));
		}

		foreach (JoyAxis trigger in action.Triggers)
		{
			names.Add(TriggerName(trigger));
		}

		return string.Join(",", names);
	}

	/// <summary>
	/// One frame: reads the devices and posts every edge. <paramref name="devices"/> is whether
	/// the window has focus; false reads every key, button and axis as released so anything
	/// held is released once. Nothing is posted while the guest is down, and the held set
	/// resets so the next guest starts from every action up.
	/// </summary>
	public static void Pump(bool devices)
	{
		if (!HostBridge.IsGuestUp)
		{
			_held.Clear();
			ClearClaims();
			ModInputPresses.Clear();
			return;
		}

		IReadOnlyList<Action> actions = All;
		if (actions.Count == 0 && _held.Count == 0)
		{
			return;
		}

		// A name that left the set on a reload: release it if it was down.
		if (_held.Count != 0)
		{
			var gone = new List<(string, int)>();
			foreach (((string name, int player), bool down) in _held)
			{
				if (down && !Has(actions, name))
				{
					HostBridge.PostModInput(name, player, false);
				}

				if (!Has(actions, name))
				{
					gone.Add((name, player));
				}
			}

			foreach ((string, int) key in gone)
			{
				_held.Remove(key);
			}
		}

		bool keyboard = devices && !Refii.Game.GameDevMenu.KeyboardCaptured;
		// The debug channel's scripted presses reach an unfocused window, as they reach the guest
		// (GameDebugJoypad.Scripted).
		int seat0 = Refii.Game.GameInput.JoypadForPad(0);
		int seat1 = Refii.Game.GameInput.JoypadForPad(1);
		int joypad1 = devices || Refii.Game.GameDebugJoypad.Scripted(seat0) ? seat0 : -1;
		int joypad2 = devices || Refii.Game.GameDebugJoypad.Scripted(seat1) ? seat1 : -1;
		// THIS MACHINE'S FIRST PLAYER is the keyboard, the touchscreen and pad 0: player two on an online
		// joiner (its own hero), player one otherwise; pad 1 is a player (two) only on the couch.
		int local = PadPlayer(1);
		foreach (Action action in actions)
		{
			// A CHORD fires only under its held modifier; a PLAIN action is silent while a chord on
			// the same button or key is held (ModInputClaims.PlainSuppressed).
			bool keys = keyboard && KeysDown(action) && KeyChordHeld(action) &&
				!ModInputClaims.PlainSuppressed(action, actions, KeyChordHeld, keyboard: true);
			bool pad1 = PadDown(action, joypad1) && PadModifierHeld(action, joypad1) &&
				!ModInputClaims.PlainSuppressed(action, actions, a => PadModifierHeld(a, joypad1), keyboard: false);
			bool pad2 = PadDown(action, joypad2) && PadModifierHeld(action, joypad2) &&
				!ModInputClaims.PlainSuppressed(action, actions, a => PadModifierHeld(a, joypad2), keyboard: false);
			// The touchscreen is player one's: a pill, an area, or the on-screen pad's buttons.
			bool screen = devices && ModInputTouch.Down(action);
			Post(action, local, keys || pad1 || screen || _fired.Remove((action.Name, local)));
			if (local == 1)
			{
				Post(action, 2, pad2 || _fired.Remove((action.Name, 2)));
			}
		}
	}

	/// <summary>The actions to press for one pump, per player, as though their buttons had been tapped (<see cref="Fire"/>).</summary>
	private static readonly HashSet<(string, int)> _fired = new();

	/// <summary>
	/// Taps <paramref name="action"/> for <paramref name="player"/> (1 or 2): its <c>input_action</c>
	/// press now, its release on the next pump — the press the player's own button would have made.
	/// </summary>
	public static void Fire(Action action, int player = 1) => _fired.Add((action.Name, PadPlayer(player == 2 ? 2 : 1)));

	/// <summary>
	/// The player a seat's input is for: the title's pad players (1 pad 0 and the keyboard, 2 the couch
	/// partner's pad) with pad 0's moved to player two on an online joiner, whose own hero is player two —
	/// so its actions, claims and presses are its own player's (B30: a joiner's R3 toggled player one's
	/// first person, the host's hero).
	/// </summary>
	public static int PadPlayer(int player) => player == 1 && Refii.Core.Engine_TitleGame.Active.OnlineClient ? 2 : player;

	/// <summary>A key chord's modifier on the keyboard; a pad chord's on player 1's joypad; a plain action's always.</summary>
	private static bool KeyChordHeld(Action action) => action.ChordModifier switch
	{
		ModInputClaims.Modifier.None => true,
		ModInputClaims.Modifier.Key => ChordKeyHeld(action),
		_ => PadModifierHeld(action, Refii.Game.GameInput.JoypadForPad(0)),
	};

	private static bool Has(IReadOnlyList<Action> actions, string name)
	{
		foreach (Action action in actions)
		{
			if (action.Name == name)
			{
				return true;
			}
		}

		return false;
	}

	private static void Post(Action action, int player, bool down)
	{
		(string, int) key = (action.Name, player);
		bool was = _held.TryGetValue(key, out bool held) && held;
		if (was == down)
		{
			return;
		}

		_held[key] = down;
		HostBridge.PostModInput(action.Name, player, down);
	}

	private static bool KeysDown(Action action)
	{
		foreach (Key key in EffectiveKeys(action))
		{
			if (Input.IsKeyPressed(key) || Input.IsPhysicalKeyPressed(key))
			{
				return true;
			}
		}

		return false;
	}

	private static bool PadDown(Action action, int joypad)
	{
		if (joypad < 0)
		{
			return false;
		}

		(IReadOnlyList<JoyButton> buttons, IReadOnlyList<JoyAxis> triggers) = EffectivePad(action);
		// The game's buttons, through the player's controller remap; a button the game has no
		// use for (Guide, a paddle) is read as itself.
		foreach (JoyButton button in buttons)
		{
			if (Refii.Game.GameInput.PadInputOf(button) is null
				? Input.IsJoyButtonPressed(joypad, button)
				: Refii.Game.GameInput.GameButtonHeld(joypad, button))
			{
				return true;
			}
		}

		foreach (JoyAxis trigger in triggers)
		{
			if (Refii.Game.GameInput.GameTrigger(joypad, trigger) > AxisThreshold)
			{
				return true;
			}
		}

		if (action.Axis is { } axis)
		{
			float value = Input.GetJoyAxis(joypad, axis);
			return action.AxisSign switch
			{
				> 0 => value > AxisThreshold,
				< 0 => value < -AxisThreshold,
				_ => Mathf.Abs(value) > AxisThreshold,
			};
		}

		return false;
	}

	// ---------------------------------------------------------------------------------------
	// Loading
	// ---------------------------------------------------------------------------------------

	private static List<Action> Load()
	{
		foreach (StringName registered in _registered)
		{
			if (InputMap.HasAction(registered))
			{
				InputMap.EraseAction(registered);
			}
		}

		_registered.Clear();

		List<Action> actions = ReadDeclared();
		ApplyRebinds(actions, _lastValues);
		foreach (Action action in actions)
		{
			Register(action);
		}

		if (actions.Count != 0)
		{
			GD.Print($"[mod-input] {actions.Count} action(s) declared");
		}

		return actions;
	}

	/// <summary>
	/// Managed JSON reader for declared mod input actions in <paramref name="modsRoot"/> matching
	/// <paramref name="packageExtension"/>. Safe to call in both Godot and headless unit tests.
	/// </summary>
	public static List<Action> ReadDeclaredFromJson(string modsRoot, string packageExtension)
	{
		var actions = new List<Action>();
		foreach ((string mod, string text) in ModEntries.ReadEnabledText(modsRoot, packageExtension, ModInputPath))
		{
			System.Text.Json.JsonDocument doc;
			try
			{
				doc = System.Text.Json.JsonDocument.Parse(text, new System.Text.Json.JsonDocumentOptions
				{
					AllowTrailingCommas = true,
					CommentHandling = System.Text.Json.JsonCommentHandling.Skip,
				});
			}
			catch (Exception)
			{
				continue;
			}

			using (doc)
			{
				if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object)
				{
					continue;
				}

				foreach (System.Text.Json.JsonProperty prop in doc.RootElement.EnumerateObject())
				{
					string actionName = prop.Name.Trim();
					if (actionName.Length == 0 || prop.Value.ValueKind != System.Text.Json.JsonValueKind.Object)
					{
						continue;
					}

					Action? action = ParseJsonElement(mod, actionName, prop.Value);
					if (action is null)
					{
						continue;
					}

					actions.RemoveAll(a => a.Name == action.Name);
					actions.Add(action);
				}
			}
		}

		return actions;
	}

	private static Action? ParseJsonElement(string mod, string actionName, System.Text.Json.JsonElement binding)
	{
		string name = mod + "." + actionName;
		string label = binding.TryGetProperty("label", out var labelEl) && labelEl.ValueKind == System.Text.Json.JsonValueKind.String
			? (labelEl.GetString() ?? actionName)
			: actionName;

		var keys = new List<Key>();
		foreach (string keyName in JsonNames(binding, "keys"))
		{
			Key key = SafeFindKeycode(keyName);
			if (key != Key.None)
			{
				keys.Add(key);
			}
		}

		var buttons = new List<JoyButton>();
		var triggers = new List<JoyAxis>();
		foreach (string buttonName in JsonNames(binding, "buttons"))
		{
			if (TryButton(buttonName, out JoyButton button))
			{
				buttons.Add(button);
			}
			else if (TryTrigger(buttonName, out JoyAxis trigger))
			{
				triggers.Add(trigger);
			}
		}

		JoyAxis? axis = null;
		int axisSign = 0;
		if (binding.TryGetProperty("axis", out var axisEl) && axisEl.ValueKind == System.Text.Json.JsonValueKind.String)
		{
			string axisName = (axisEl.GetString() ?? string.Empty).Trim();
			if (axisName.Length != 0)
			{
				if (axisName[0] == '+' || axisName[0] == '-')
				{
					axisSign = axisName[0] == '+' ? 1 : -1;
					axisName = axisName[1..];
				}

				if (Enum.TryParse(axisName, true, out JoyAxis parsedAxis) && parsedAxis != JoyAxis.Invalid)
				{
					axis = parsedAxis;
				}
				else
				{
					axisSign = 0;
				}
			}
		}

		if (keys.Count == 0 && buttons.Count == 0 && triggers.Count == 0 && axis is null)
		{
			return null;
		}

		string chord = binding.TryGetProperty("chord", out var chordEl) && chordEl.ValueKind == System.Text.Json.JsonValueKind.String
			? (chordEl.GetString() ?? string.Empty).Trim()
			: string.Empty;
		Key chordKey = Key.None;
		if (ModInputClaims.ParseModifier(chord) == ModInputClaims.Modifier.Key)
		{
			chordKey = SafeFindKeycode(chord);
			if (chordKey == Key.None)
			{
				chord = string.Empty;
			}
		}

		return new Action(name, mod, label, keys, buttons, triggers, axis, axisSign)
		{
			Chord = chord,
			ChordKey = chordKey,
		};
	}

	private static Key SafeFindKeycode(string keyName)
	{
		string trimmed = keyName.Trim();
		if (trimmed.Length == 0)
		{
			return Key.None;
		}

		if (Refii.Core.Engine_AppRoot.IsTestHost)
		{
			if (trimmed.Length == 1 && char.IsAsciiDigit(trimmed[0]))
			{
				return Key.Key0 + (trimmed[0] - '0');
			}

			return Enum.TryParse(trimmed, ignoreCase: true, out Key parsed) ? parsed : Key.None;
		}

		return OS.FindKeycodeFromString(trimmed);
	}

	private static IEnumerable<string> JsonNames(System.Text.Json.JsonElement binding, string field)
	{
		if (!binding.TryGetProperty(field, out var value))
		{
			yield break;
		}

		if (value.ValueKind == System.Text.Json.JsonValueKind.String)
		{
			string? single = value.GetString()?.Trim();
			if (!string.IsNullOrEmpty(single))
			{
				yield return single!;
			}
		}
		else if (value.ValueKind == System.Text.Json.JsonValueKind.Array)
		{
			foreach (System.Text.Json.JsonElement item in value.EnumerateArray())
			{
				if (item.ValueKind == System.Text.Json.JsonValueKind.String)
				{
					string? one = item.GetString()?.Trim();
					if (!string.IsNullOrEmpty(one))
					{
						yield return one!;
					}
				}
			}
		}
	}

	/// <summary>
	/// Every action the enabled mods declare, in load order, as the files state them — the read
	/// alone, which the launcher's Controls group also takes; nothing is registered.
	/// </summary>
	public static List<Action> ReadDeclared()
	{
		var actions = new List<Action>();
		foreach ((string mod, string text) in ModEntries.ReadEnabledText(ModInputPath))
		{
			Variant parsed = Json.ParseString(text);
			if (parsed.VariantType != Variant.Type.Dictionary)
			{
				GD.PushWarning($"[mod-input] {mod}:{ModInputPath} is not a JSON object; ignored");
				continue;
			}

			foreach (KeyValuePair<Variant, Variant> entry in parsed.AsGodotDictionary())
			{
				string actionName = entry.Key.AsString().Trim();
				if (actionName.Length == 0 || entry.Value.VariantType != Variant.Type.Dictionary)
				{
					GD.PushWarning($"[mod-input] {mod}: '{actionName}' is not a binding object; ignored");
					continue;
				}

				Action? action = Parse(mod, actionName, entry.Value.AsGodotDictionary());
				if (action is null)
				{
					continue;
				}

				// A later mod (higher priority) declaring the same scoped name replaces the earlier one.
				actions.RemoveAll(a => a.Name == action.Name);
				actions.Add(action);
			}
		}

		return actions;
	}

	private static Action? Parse(string mod, string actionName, Godot.Collections.Dictionary binding)
	{
		string name = mod + "." + actionName;
		string label = binding.TryGetValue("label", out Variant labelValue) && labelValue.VariantType == Variant.Type.String
			? labelValue.AsString()
			: actionName;

		var keys = new List<Key>();
		foreach (string keyName in Names(binding, "keys"))
		{
			Key key = OS.FindKeycodeFromString(keyName);
			if (key == Key.None)
			{
				GD.PushWarning($"[mod-input] {name}: unknown key '{keyName}'; ignored");
				continue;
			}

			keys.Add(key);
		}

		var buttons = new List<JoyButton>();
		var triggers = new List<JoyAxis>();
		foreach (string buttonName in Names(binding, "buttons"))
		{
			if (TryButton(buttonName, out JoyButton button))
			{
				buttons.Add(button);
			}
			else if (TryTrigger(buttonName, out JoyAxis trigger))
			{
				triggers.Add(trigger);
			}
			else
			{
				GD.PushWarning($"[mod-input] {name}: unknown button '{buttonName}'; ignored");
			}
		}

		JoyAxis? axis = null;
		int axisSign = 0;
		if (binding.TryGetValue("axis", out Variant axisValue) && axisValue.VariantType == Variant.Type.String)
		{
			string axisName = axisValue.AsString().Trim();
			if (axisName.Length != 0)
			{
				if (axisName[0] == '+' || axisName[0] == '-')
				{
					axisSign = axisName[0] == '+' ? 1 : -1;
					axisName = axisName[1..];
				}

				if (Enum.TryParse(axisName, true, out JoyAxis parsedAxis) && parsedAxis != JoyAxis.Invalid)
				{
					axis = parsedAxis;
				}
				else
				{
					GD.PushWarning($"[mod-input] {name}: unknown axis '{axisValue.AsString()}'; ignored");
					axisSign = 0;
				}
			}
		}

		ModInputTouch.Spec? touch = ModInputTouch.Parse(name, label, binding);
		string wheel = WheelOf(binding, label);
		if (keys.Count == 0 && buttons.Count == 0 && triggers.Count == 0 && axis is null && touch is not { Pill.Length: > 0 } && wheel.Length == 0)
		{
			GD.PushWarning($"[mod-input] {name}: no key, button or axis bound, nor a touch pill or wheel entry; ignored");
			return null;
		}

		// The chord: LT / RT / LB / RB, or a key name the keyboard holds.
		string chord = binding.TryGetValue("chord", out Variant chordValue) && chordValue.VariantType == Variant.Type.String
			? chordValue.AsString().Trim()
			: string.Empty;
		Key chordKey = Key.None;
		if (ModInputClaims.ParseModifier(chord) == ModInputClaims.Modifier.Key)
		{
			chordKey = OS.FindKeycodeFromString(chord);
			if (chordKey == Key.None)
			{
				GD.PushWarning($"[mod-input] {name}: chord '{chord}' is neither LT, RT, LB, RB nor a key name; ignored");
				chord = string.Empty;
			}
		}

		return new Action(name, mod, label, keys, buttons, triggers, axis, axisSign) { Chord = chord, ChordKey = chordKey, Touch = touch, Wheel = wheel,
			WheelIcon = binding.TryGetValue("wheel_icon", out Variant icon) && icon.VariantType == Variant.Type.String ? icon.AsString().Trim() : string.Empty,
			WheelFor = WheelPlayersOf(name, binding) };
	}

	/// <summary>
	/// The file's <c>"wheel_players"</c>: a player number (1 or 2) or a list of them; absent, empty or naming neither is
	/// both players (warned when stated wrongly).
	/// </summary>
	private static WheelPlayers WheelPlayersOf(string name, Godot.Collections.Dictionary binding)
	{
		if (!binding.TryGetValue("wheel_players", out Variant value))
		{
			return WheelPlayers.Both;
		}

		var numbers = new List<double>();
		if (value.VariantType is Variant.Type.Int or Variant.Type.Float)
		{
			numbers.Add(value.AsDouble());
		}
		else if (value.VariantType == Variant.Type.Array)
		{
			foreach (Variant item in value.AsGodotArray())
			{
				numbers.Add(item.VariantType is Variant.Type.Int or Variant.Type.Float ? item.AsDouble() : 0.0);
			}
		}

		WheelPlayers players = WheelPlayersFrom(numbers);
		if (players == WheelPlayers.Both && !(numbers.Count == 2 && numbers.Contains(1.0) && numbers.Contains(2.0)))
		{
			GD.PushWarning($"[mod-input] {name}: wheel_players is not 1, 2 or [1, 2]; offered to both players");
		}

		return players;
	}

	/// <summary>Player numbers as the wheel's players: 1 and 2 kept, anything else ignored; none of them is both.</summary>
	public static WheelPlayers WheelPlayersFrom(IEnumerable<double> numbers)
	{
		WheelPlayers players = 0;
		foreach (double number in numbers)
		{
			players |= number == 1.0 ? WheelPlayers.One : number == 2.0 ? WheelPlayers.Two : 0;
		}

		return players == 0 ? WheelPlayers.Both : players;
	}

	/// <summary>The file's <c>"wheel"</c>: true for the action's label, a string for its own text, absent for none.</summary>
	private static string WheelOf(Godot.Collections.Dictionary binding, string label)
	{
		if (!binding.TryGetValue("wheel", out Variant wheel))
		{
			return string.Empty;
		}

		return wheel.VariantType switch
		{
			Variant.Type.Bool => wheel.AsBool() ? label : string.Empty,
			Variant.Type.String => wheel.AsString().Trim(),
			_ => string.Empty,
		};
	}

	/// <summary>A binding list: an array of strings, or one string.</summary>
	private static IEnumerable<string> Names(Godot.Collections.Dictionary binding, string field)
	{
		if (!binding.TryGetValue(field, out Variant value))
		{
			yield break;
		}

		switch (value.VariantType)
		{
			case Variant.Type.String:
				if (value.AsString().Trim() is { Length: > 0 } single)
				{
					yield return single;
				}

				break;
			case Variant.Type.Array:
				foreach (Variant item in value.AsGodotArray())
				{
					if (item.VariantType == Variant.Type.String && item.AsString().Trim() is { Length: > 0 } one)
					{
						yield return one;
					}
				}

				break;
		}
	}

	/// <summary>A <see cref="JoyButton"/> name or an Xbox alias; LT/RT are triggers, not buttons.</summary>
	public static bool TryButton(string name, out JoyButton button)
	{
		switch (name.Trim().ToLowerInvariant())
		{
			case "a": button = JoyButton.A; return true;
			case "b": button = JoyButton.B; return true;
			case "x": button = JoyButton.X; return true;
			case "y": button = JoyButton.Y; return true;
			case "lb": button = JoyButton.LeftShoulder; return true;
			case "rb": button = JoyButton.RightShoulder; return true;
			case "l3": button = JoyButton.LeftStick; return true;
			case "r3": button = JoyButton.RightStick; return true;
			case "start": button = JoyButton.Start; return true;
			case "back":
			case "select": button = JoyButton.Back; return true;
			case "lt":
			case "rt":
				button = JoyButton.Invalid;
				return false;
		}

		return Enum.TryParse(name.Trim(), true, out button) && button != JoyButton.Invalid;
	}

	/// <summary>LT / RT, or a trigger axis by its <see cref="JoyAxis"/> name.</summary>
	public static bool TryTrigger(string name, out JoyAxis axis)
	{
		switch (name.Trim().ToLowerInvariant())
		{
			case "lt":
			case "triggerleft": axis = JoyAxis.TriggerLeft; return true;
			case "rt":
			case "triggerright": axis = JoyAxis.TriggerRight; return true;
		}

		axis = JoyAxis.Invalid;
		return false;
	}

	/// <summary>Registers the action in Godot's InputMap with every binding in force: the player's rebinds over the file's.</summary>
	private static void Register(Action action)
	{
		StringName mapped = action.InputMapAction;
		if (InputMap.HasAction(mapped))
		{
			InputMap.EraseAction(mapped);
		}

		InputMap.AddAction(mapped);
		if (!_registered.Contains(mapped))
		{
			_registered.Add(mapped);
		}

		foreach (Key key in EffectiveKeys(action))
		{
			InputMap.ActionAddEvent(mapped, new InputEventKey { Keycode = key });
		}

		// The game's buttons as the physical inputs player one's controller remap binds to them.
		(IReadOnlyList<JoyButton> buttons, IReadOnlyList<JoyAxis> triggers) = EffectivePad(action);
		foreach (JoyButton button in buttons)
		{
			if (Refii.Game.GameInput.PadInputOf(button) is { } game)
			{
				foreach (InputEvent physical in Refii.Game.GameInput.PhysicalPadEvents(game, AllDevices))
				{
					InputMap.ActionAddEvent(mapped, physical);
				}
			}
			else
			{
				InputMap.ActionAddEvent(mapped, new InputEventJoypadButton { ButtonIndex = button, Device = AllDevices });
			}
		}

		foreach (JoyAxis trigger in triggers)
		{
			if (Refii.Game.GameInput.PadInputOf(JoyButton.Invalid, trigger) is { } game)
			{
				foreach (InputEvent physical in Refii.Game.GameInput.PhysicalPadEvents(game, AllDevices))
				{
					InputMap.ActionAddEvent(mapped, physical);
				}
			}
		}

		if (action.Axis is { } axis)
		{
			if (action.AxisSign >= 0)
			{
				InputMap.ActionAddEvent(mapped, new InputEventJoypadMotion { Axis = axis, AxisValue = 1f, Device = AllDevices });
			}

			if (action.AxisSign <= 0)
			{
				InputMap.ActionAddEvent(mapped, new InputEventJoypadMotion { Axis = axis, AxisValue = -1f, Device = AllDevices });
			}
		}
	}
}
