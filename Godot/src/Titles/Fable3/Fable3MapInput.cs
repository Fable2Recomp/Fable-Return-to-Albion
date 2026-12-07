namespace Refii.Titles.Fable3;

using System.Collections.Generic;

/// <summary>
/// The world map's INPUT as Godot's levers (Fable3/src/hooks/src/map_input.cpp): while the map's game
/// mode has the input (<see cref="Fable3WorldMapMode.Owner"/>), each press of its owner's pad — and of
/// the keys and mouse buttons bound onto it — is handed to the map's own action forwarder as that
/// player, LB / RB are stated held and released, and the two sticks are stated as the input map makes
/// them. The guest's pad no longer reaches the forwarders. Pure, so the tests run it.
/// <para>THE OWNER IS THE GUEST'S, THE HANDS ARE WHOEVER IS HERE (<see cref="ActsAs"/>). The mode's
/// enter registers player one's receiver only when the switch manager's entity is player one's hero
/// or the game world's hero, and player two's otherwise (TU3 0x824EC048..0x824EC060: `cmplw r29,r30;
/// beq; cmplw r29,r3; beq; lwz r4,0x74(r27)` else `lwz r4,0x6C(r27)`; disc 0x824CC9A8..0x824CC9C0, +0x70
/// / +0x68) — a map opened in the world, outside the Sanctuary's map room, is player two's in a solo
/// game. The owner stands; a map whose owner has no pad connected here is driven by player one's pad,
/// keys and mouse, posted as that owner, so no map is ever left with no hands.</para>
/// </summary>
/// <remarks>
/// The actions are `worldmap/input.lua`'s own compares (EGameAction): 120 WORLD_MAP_ACCEPT (A), 121
/// WORLD_MAP_CANCEL (B), 123 / 124 the context actions (Y / X), 125 WORLD_MAP_MOVE_MAP_ITEM_TOGGLE (LT),
/// 14 PAUSE (START); held LB / RB are raw buttons 9 / 10 (`ProcessButtonHeld`: the camera's tilt). The
/// sticks are CAMERA_MOVEMENT 3 (left: the cursor) and WORLD_MAP_ORBIT_CAMERA 122 (right), made by the
/// same input types as the GUI sticks 26 / 27 (shipped globals.gdb #7fffbb68 / #0fadc1ff), so their
/// values are <see cref="Fable3GuiStick.Map"/>'s; `map:&lt;p&gt;:&lt;3|122&gt;:&lt;x&gt;:&lt;y&gt;` is posted when
/// the value changes and the native side hands it once a pass of the input map. LT is XboxButton 15,
/// which the pad read makes when the trigger passes <see cref="TriggerThreshold"/> (sub_82281540: `(v - 5)
/// * 256 / 251` non-zero); 125 is made on its press as 120 is on A's.
/// </remarks>
public static class Fable3MapInput
{
	private const uint ButtonStart = 0x0010u;
	private const uint ButtonLeftBumper = 0x0100u;
	private const uint ButtonRightBumper = 0x0200u;
	private const uint ButtonA = 0x1000u;
	private const uint ButtonB = 0x2000u;
	private const uint ButtonX = 0x4000u;
	private const uint ButtonY = 0x8000u;

	/// <summary>The left trigger past <see cref="TriggerThreshold"/>, folded in with the buttons.</summary>
	private const uint LeftTriggerDown = 0x10000u;

	/// <summary>The trigger value the pad read's XboxButton 15 needs to exceed (TU3 sub_82281540 / disc sub_82283340).</summary>
	public const uint TriggerThreshold = 5u;

	/// <summary>CAMERA_MOVEMENT (the left stick: the cursor) and WORLD_MAP_ORBIT_CAMERA (the right).</summary>
	public const int CursorStick = 3, OrbitStick = 122;

	/// <summary>The map's pad buttons and the action each makes, in the order they are posted.</summary>
	private static readonly (uint Button, int Action)[] Pressed =
	{
		(ButtonA, 120), (ButtonB, 121), (ButtonY, 123), (ButtonX, 124), (LeftTriggerDown, 125), (ButtonStart, 14),
	};

	private static readonly uint[] Was = new uint[4];
	private static readonly (float X, float Y)[,] Sticks = new (float X, float Y)[4, 2];
	private static readonly bool[] Connected = new bool[4];
	private static int _lent;

	/// <summary>
	/// The player guest pad <paramref name="pad"/> (0-based) acts as on a map of <paramref name="owner"/>
	/// (0 = no map mode): the owner for the owner's own pad, and for player one's (pad 0, the keys and
	/// mouse folded in) while no pad of the owner's is connected; else the pad's own player, which the
	/// map does not read.
	/// </summary>
	public static int ActsAs(int pad, int owner, bool ownersPadConnected)
	{
		if (owner == 0)
		{
			return 0;
		}

		int ownersPad = Fable3ActingPlayer.PadOf(owner);
		if (pad == ownersPad || (pad == 0 && !ownersPadConnected))
		{
			return owner;
		}

		return Fable3ActingPlayer.OfPad(pad);
	}

	/// <summary>
	/// The levers for one pad's buttons going from <paramref name="was"/> to <paramref name="now"/>
	/// while the map is <paramref name="owner"/>'s (0 = no map mode): nothing unless
	/// <paramref name="player"/> is the owner.
	/// </summary>
	public static List<string> Levers(uint was, uint now, int player, int owner)
	{
		var levers = new List<string>();
		if (owner == 0 || player != owner)
		{
			return levers;
		}

		string p = Fable3ActingPlayer.Field(player);
		uint down = now & ~was;
		foreach ((uint button, int action) in Pressed)
		{
			if ((down & button) != 0u)
			{
				levers.Add("map:" + p + ":" + action.ToString(System.Globalization.CultureInfo.InvariantCulture));
			}
		}

		foreach ((uint button, int raw) in new[] { (ButtonLeftBumper, 9), (ButtonRightBumper, 10) })
		{
			if (((now ^ was) & button) != 0u)
			{
				levers.Add("map-held:" + p + ":" + raw.ToString(System.Globalization.CultureInfo.InvariantCulture) +
					((now & button) != 0u ? ":down" : ":up"));
			}
		}

		return levers;
	}

	/// <summary><paramref name="buttons"/> with the left trigger folded in as a button (<see cref="TriggerThreshold"/>).</summary>
	public static uint WithTrigger(uint buttons, uint leftTrigger) =>
		buttons | (leftTrigger > TriggerThreshold ? LeftTriggerDown : 0u);

	/// <summary>
	/// The lever for stick <paramref name="code"/> going from <paramref name="was"/> to <paramref name="now"/>
	/// (each as <see cref="Fable3GuiStick.Map"/> makes it, rounded), or null when it did not change.
	/// </summary>
	public static string? StickLever(int player, int code, (float X, float Y) was, (float X, float Y) now)
	{
		if (now == was)
		{
			return null;
		}

		return "map:" + Fable3ActingPlayer.Field(player) + ":" + code.ToString(System.Globalization.CultureInfo.InvariantCulture) +
			":" + now.X.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) +
			":" + now.Y.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
	}

	/// <summary>
	/// One published pad state of guest pad <paramref name="pad"/> (0-based): <paramref name="buttons"/> down,
	/// the left trigger at <paramref name="leftTrigger"/> and the thumbs as published (XInput, y up). Posts the
	/// map's levers for it. When the mode leaves, a bumper still down is released; the sticks start again
	/// from rest (the native side drops them with the mode).
	/// </summary>
	public static void Drive(int pad, bool connected, uint buttons, uint leftTrigger, (int X, int Y) left, (int X, int Y) right,
		System.Action<string> post)
	{
		buttons = WithTrigger(buttons, leftTrigger);
		if (pad < 0 || pad >= Was.Length)
		{
			return;
		}

		Connected[pad] = connected;
		int owner = Fable3WorldMapMode.Owner;
		int ownersPad = Fable3ActingPlayer.PadOf(owner);
		bool ownersConnected = ownersPad >= 0 && ownersPad < Connected.Length && Connected[ownersPad];
		int player = ActsAs(pad, owner, ownersConnected);
		if (owner != 0 && player == owner && pad != ownersPad && _lent != owner)
		{
			_lent = owner;
			Fable3WorldMapMode.Log($"[map-table] the world map is player {owner}'s and no pad of that player's is connected: " +
				$"player one's pad, keys and mouse drive it as player {owner}");
		}
		else if (owner == 0)
		{
			_lent = 0;
		}

		foreach (string lever in Levers(owner == 0 ? buttons : Was[pad], buttons, player, owner))
		{
			post(lever);
		}

		Was[pad] = buttons;

		bool owns = owner != 0 && player == owner;
		(int X, int Y)[] thumbs = { left, right };
		int[] codes = { CursorStick, OrbitStick };
		for (int stick = 0; stick < 2; ++stick)
		{
			(float X, float Y) now = (0f, 0f);
			if (owns)
			{
				(float x, float y) = Fable3GuiStick.Map(thumbs[stick].X, thumbs[stick].Y);
				now = (Fable3GuiStick.Rounded(x), Fable3GuiStick.Rounded(y));
				if (StickLever(player, codes[stick], Sticks[pad, stick], now) is { } lever)
				{
					post(lever);
				}
			}

			Sticks[pad, stick] = now;
		}
	}
}
