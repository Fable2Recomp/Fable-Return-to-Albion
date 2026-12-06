using System.Collections.Generic;
using System.Globalization;
using Godot;
using Refii.Host;
using Refii.Mods;
using Refii.Ui;

namespace Refii.Titles.Fable2;

/// <summary>
/// GO TO PARTNER on the controller's mod wheel: the player who chooses it is brought beside their co-op
/// partner by the game's own teleport (<c>refii_mod_go_to_partner</c>, mod_partner_port.cpp; the mods'
/// <c>go_to_partner</c> on every surface). It stands on each player's own wheel while a partner is in the
/// game, and moves only the player who chose it: player two goes as the henchman's shipped teleport goes,
/// player one through the same placement. Never a level change — only the host moves the party between
/// regions.
/// </summary>
/// <remarks>
/// WHO MOVES, AND WHERE. The machine that simulates a body moves it (<c>sub_82214AF8</c>): in local co-op
/// one machine has both — player one's wheel moves the hero, player two's wheel the partner; online each
/// machine's own player is its wheel's (an online joiner's seat 1 is player two), so a host's wheel moves
/// the host's hero to the joiner and a joiner's moves the joiner's body to the host. No relay: the moved
/// body replicates as every move does. A refusal is told to the player who chose, in our own words.
/// </remarks>
public static class GamePartnerPort
{
	/// <summary>The wedge beside photo mode's, north-west, in the guest's sector numbering.</summary>
	public const int WheelSector = 4;

	/// <summary>Its picture: our own art (tools/mod_wheel_icons.py), nothing of the game's.</summary>
	public const string WheelIcon = "res://assets/ui/wheel/go_to_partner.png";

	public const string LabelKey = "REFII_F2_GO_TO_PARTNER";
	public const string AbsentKey = "REFII_F2_PARTNER_NOT_HERE";
	public const string NotNowKey = "REFII_F2_PARTNER_NOT_NOW";

	/// <summary>The wheel's entry: shown while a partner is in the game, chosen for the player who chose it.</summary>
	public static readonly ModWheel.Fixed WheelEntry =
		new("{" + LabelKey + "}", WheelIcon, () => Request(1))
		{
			Shown = _ => PartnerPortRule.Shown(HostBridge.IsInGame, CoopSession.LocalCoop, CoopSession.PeerStanding),
			ChooseFor = Request,
		};

	/// <summary>Seat <paramref name="seat"/>'s player (1 this machine's first pad, 2 local player two's) asks to go.</summary>
	public static void Request(int seat) => Request(seat, "wheel");

	private static bool _keyWasDown;

	/// <summary>
	/// The keyboard's Go to Partner (the <c>go_to_partner</c> key, P by default, in play): its press asks for
	/// this machine's first seat — the keyboard is pad 0's — while the entry stands. Called every frame.
	/// </summary>
	public static void FollowKey(bool held, bool inWorld)
	{
		bool shown = PartnerPortRule.Shown(HostBridge.IsInGame, CoopSession.LocalCoop, CoopSession.PeerStanding);
		bool pressed = PartnerPortRule.KeyChooses(held, _keyWasDown, inWorld && shown);
		if (held && !_keyWasDown && !pressed)
		{
			GD.Print($"[partner-port] key: not now (in world {inWorld}, partner {shown})");
		}

		_keyWasDown = held;
		if (pressed)
		{
			Request(1, "key");
		}
	}

	private static void Request(int seat, string via)
	{
		int mover = PartnerPortRule.Mover(seat, CoopSession.IsClient);
		GD.Print($"[partner-port] seat {seat}: player {mover} goes to their partner ({via})");
		long asked = ModHostQueries.Ask("go_to_partner", mover.ToString(CultureInfo.InvariantCulture),
			fields => Answered(mover, fields));
		if (asked == 0)
		{
			Refuse(mover, PartnerPortRule.Refused);
		}
	}

	private static void Answered(int mover, IReadOnlyDictionary<string, object> fields)
	{
		int outcome = fields.TryGetValue("outcome", out object? value) && value is long number
			? (int)number
			: PartnerPortRule.Refused;
		GD.Print($"[partner-port] player {mover}: outcome {outcome}");
		Refuse(mover, outcome);
	}

	private static void Refuse(int mover, int outcome)
	{
		if (PartnerPortRule.RefusalKey(outcome) is not { } key)
		{
			return;
		}

		Engine_UiNotices.Post(0u, Engine_UiModBoxes.Resolve(mover), string.Empty, Refii.Text.Engine_OwnWords.Say(key),
			Engine_UiCoopNotices.Seconds, Engine_UiCoopNotices.BoxName);
	}
}

/// <summary>Go to Partner's rules, pure: whether the entry stands, who moves, what a refusal says.</summary>
public static class PartnerPortRule
{
	/// <summary>REFII_PARTNER_* (core/refii_mod.h), as the <c>go_to_partner</c> query answers them.</summary>
	public const int Moving = 1;
	public const int Refused = 0;
	public const int Absent = -1;
	public const int NotHere = -2;
	public const int Cutscene = -3;

	/// <summary>Whether the entry stands on a wheel: in the game, with a partner (local player two, or a peer online).</summary>
	public static bool Shown(bool inGame, bool localCoop, bool peerStanding) => inGame && (localCoop || peerStanding);

	/// <summary>
	/// The player whose hero a seat moves: local player two's seat moves player two; this machine's first
	/// seat moves its own player — player two on an online joiner, player one everywhere else.
	/// </summary>
	public static int Mover(int seat, bool joiner) => seat == 2 || joiner ? 2 : 1;

	/// <summary>
	/// Whether <paramref name="pad"/>'s Back is withheld from the guest: it is player two's pad — local player
	/// two's own (<paramref name="playerTwoPad"/>, 1 and up), or on an online joiner (<paramref name="client"/>)
	/// pad 0 in play. The guest's one arm for player two's Back is the henchman teleport (GUI input code 0xD,
	/// button 6: `sub_82403920` / disc `sub_823B4B60`, its pad matched against player two's record +0x28), so
	/// the wheel's entry is the only way to it. Player one's Back never matches that record and stays as it is.
	/// </summary>
	public static bool BackIsTheWheels(int pad, int playerTwoPad, bool client, bool inGame) =>
		(pad == playerTwoPad && playerTwoPad >= 1) || (client && inGame && pad == 0);

	/// <summary>Whether the key chooses this frame: its press edge, while the entry stands and the world has the input.</summary>
	public static bool KeyChooses(bool held, bool wasHeld, bool available) => held && !wasHeld && available;

	/// <summary>What the player is told for an outcome: nothing on the way, else why not.</summary>
	public static string? RefusalKey(int outcome) => outcome switch
	{
		Moving => null,
		Absent => GamePartnerPort.AbsentKey,
		_ => GamePartnerPort.NotNowKey,
	};
}
