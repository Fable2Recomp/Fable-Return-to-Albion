namespace Refii.Titles.Fable3;

/// <summary>
/// The local player a press acts for, as Fable 3's handlers take it in r5: 1 or 2.
/// </summary>
/// <remarks>
/// The guest's GUI input object answers it from its player record (slot 4: `lwz r11,8(r3)` /
/// `lwz r3,0x24(r11)`, TU3 0x82295BA0 / disc 0x822978E0) and hands it to the box router and the
/// dispatcher with every action (TU3 0x82601B9C..0x82601BB4, 0x8260115C..0x82601178). What the
/// handlers do with it: a box with an owner takes the pad only from that player (`+28` against r5:
/// the message box TU3 0x82878FA4..0x82878FB0 / disc 0x8281B3AC..0x8281B3B8, the question TU3
/// 0x82879A68..0x82879A78 / disc 0x8281BD04..0x8281BD14, the adjuster's `+200`); the adjuster
/// reads player record 1 for a 1 and record 2 for anything else (`cmpwi r5,1`, TU3 0x8287A1F0 /
/// disc 0x8281C488); the menu box selects for 1 alone (`cmpwi r4,1`, TU3 0x82B512D4).
/// Which guest pad each local player plays on is the guest's: its Player constructor (TU3 sub_8245ACD0 /
/// disc sub_8243B418) stores the player at +0x24 and the pad at +0x28 (`stw r4,0x24(r31)` / `stw r5,0x28(r31)`
/// TU3 0x8245AD30 / 0x8245AD38, disc 0x8243B478 / 0x8243B480), player one's built with the pad that pressed
/// START (`li r4,1; lwz r5,dword_832DF7BC` TU3 0x8242A6C4 / disc dword_8329ED38 0x8240D4F4), player two's
/// with the pad that joined (`li r4,2` TU3 0x8245A5C4 / disc 0x8243ABF8), and the guest polls a player's
/// pad from +0x28 (TU3 sub_82429AB8 / disc sub_8240CD48). Stated as `@Player.Pad(player, pad)`
/// (player_pads_stated.cpp); until stated, pad 0 is player one's and pad 1 player two's.
/// A Godot-owned surface reads the pad of each local player and posts each press with that
/// player; the guest's own gate decides whose press counts.
/// </remarks>
public static class Fable3ActingPlayer
{
	public const int One = 1;
	public const int Two = 2;

	/// <summary>Player two's guest pad while the guest has stated none; with pad 0, the two local pads.</summary>
	public const int PadOfTwo = 1;

	/// <summary>Per player (one, two): the guest pad its Player was built with (`@Player.Pad`), -1 while unstated.</summary>
	private static readonly int[] _stated = { -1, -1 };

	/// <summary>`@Player.Pad(player, pad)`: the guest built local <paramref name="player"/>'s Player on guest pad <paramref name="pad"/>.</summary>
	public static void StatePad(int player, int pad)
	{
		if (player is One or Two && pad is >= 0 and < 4)
		{
			_stated[player - 1] = pad;
		}
	}

	/// <summary>
	/// The two local players' guest pads from the stated ones (-1 unstated): player one's as stated, else pad 0;
	/// player two's as stated unless that is player one's, else the first of pads 1, 0 that player one does not hold.
	/// </summary>
	public static (int One, int Two) Pads(int statedOne, int statedTwo)
	{
		int one = statedOne is >= 0 and < 4 ? statedOne : 0;
		int two = statedTwo is >= 0 and < 4 && statedTwo != one ? statedTwo : one == PadOfTwo ? 0 : PadOfTwo;
		return (one, two);
	}

	/// <summary>
	/// The player the pointer acts for: the keyboard and mouse are folded into guest pad 0
	/// (GameInput.Publish0), player one's. Every pointer lever passes this, never a literal.
	/// </summary>
	public static int Pointer => One;

	/// <summary>The guest pad of local <paramref name="player"/> (<see cref="Pads"/>): player two's for 2, player one's for any other.</summary>
	public static int PadOf(int player)
	{
		(int one, int two) = Pads(_stated[0], _stated[1]);
		return player == Two ? two : one;
	}

	/// <summary>
	/// What <paramref name="player"/>'s pad (<paramref name="down"/>) hands the guest's boxes: player one's always, player
	/// two's only while player two plays on this machine (<paramref name="twoPlaysHere"/>). The guest's GUI input acts only
	/// for its player record (`lwz r10,8(r31)` / `beq`, CGUIInput_vf1 TU3 0x82600E3C..0x82600E48, disc 0x825D5E98..
	/// 0x825D5EA4, before the skip question and the box router), so a pad no Player was built on answers no box.
	/// </summary>
	public static uint Heard(int player, uint down, bool twoPlaysHere) => player == Two && !twoPlaysHere ? 0u : down;

	/// <summary>The player guest pad <paramref name="pad"/> carries for the mods and the host surfaces: 1, 2, or 0 for a pad no local player holds.</summary>
	public static int LocalOfPad(int pad) => pad == PadOf(One) ? One : pad == PadOf(Two) ? Two : 0;

	/// <summary>
	/// The presses of the two local players' pads, each edge-detected on its own pad: a button one
	/// player holds never hides the other's press of it.
	/// </summary>
	public sealed class Edges
	{
		private readonly uint[] _was = new uint[2];

		/// <summary>The buttons <paramref name="player"/>'s pad pressed since the last call for that player.</summary>
		public uint Pressed(int player, uint down)
		{
			int seat = player == Two ? 1 : 0;
			uint pressed = down & ~_was[seat];
			_was[seat] = down;
			return pressed;
		}

		/// <summary>Takes what is down now as already pressed, for both players.</summary>
		public void Settle(uint downOne, uint downTwo)
		{
			_was[0] = downOne;
			_was[1] = downTwo;
		}
	}

	/// <summary>
	/// Which player a hold is for, 0 for none: player one's pad or the pointer first, else player two's pad.
	/// </summary>
	public static int Holder(bool oneHolds, bool pointerHolds, bool twoHolds) =>
		oneHolds ? One : pointerHolds ? Pointer : twoHolds ? Two : 0;

	/// <summary>The player of guest pad <paramref name="pad"/> (0-based): 1 for player one's pad, 2 for any other.</summary>
	public static int OfPad(int pad) => pad == PadOf(One) ? One : Two;

	/// <summary>
	/// The glyph set of a surface the pads <paramref name="pads"/> drive: player two's when player two's pad is
	/// the only one, else player one's (the shared set: the pointer and the keyboard are player one's).
	/// </summary>
	public static int GlyphsOfPads(System.Collections.Generic.IReadOnlyList<int> pads) =>
		pads.Count == 1 && LocalOfPad(pads[0]) == Two ? Two : One;

	/// <summary>
	/// Where `@Box.Queued` states a box's owner, by kind (display_box_hooks.cpp PostQueued: the message box's
	/// +0x1C after its download and action tag, the adjuster's +0xC8 after its four numbers); -1 for a kind
	/// whose handler takes any player's pad.
	/// </summary>
	public static int BoxOwnerArgument(string kind) => kind switch
	{
		"message" => 7,
		"adjuster" => 9,
		_ => -1,
	};

	/// <summary>
	/// The glyph set of a surface whose own rule says whose presses it takes: player two's when it takes player
	/// two's and not player one's, else player one's (the shared set).
	/// </summary>
	public static int OnlyTaker(System.Func<int, bool> takes) => takes(Two) && !takes(One) ? Two : One;

	/// <summary>A box owner as the guest stores it (-1 any player, else 1 or 2) as a local player: 0 for any.</summary>
	public static int OfBoxOwner(int owner) => owner is One or Two ? owner : 0;

	/// <summary>The lever field for <paramref name="player"/>: any value but 2 is player one.</summary>
	public static string Field(int player) => player == Two ? "2" : "1";
}
