namespace Refii.Titles.Fable3;

using Refii.Ui;

/// <summary>
/// WHOSE INTERACTION MODE IS UP. The guest runs one interaction mode (`*(GUI+0x48)`) for one hero at a time
/// and states, at every open, the player that hero is (`@Interaction.Owner(player)`, interaction_hooks.cpp:
/// the hero each opener stores at IM+0x2C past its clear). The interaction document (`interactionmode.bgf`:
/// the shop's item card, the buttons, the bars) stands in that player's half while the screen is split, as
/// the HUD and the world sprites stand in theirs (<see cref="Engine_UiSeats.For"/>), and on the whole window
/// otherwise. A hero that is no player's (0) is the whole screen's, as before any open. Pure.
/// </summary>
public static class Fable3InteractionOwner
{
	/// <summary>The player the last open stated: 1, 2, or 0 before any (or for a hero that is no player's).</summary>
	public static int Player { get; private set; }

	public static void Register(Engine_UiGuiNatives router) =>
		router.Register("@Interaction.Owner", call => Stated((int)call.Argument(0).Number));

	/// <summary>One open's statement.</summary>
	public static void Stated(int player)
	{
		int was = Player;
		Player = player is Fable3ActingPlayer.One or Fable3ActingPlayer.Two ? player : 0;
		if (was != Player)
		{
			Godot.GD.Print($"[fable3-interaction] the interaction mode is player {Player}'s");
		}
	}

	/// <summary>The seat the interaction document takes: the owner's half while split, else the whole window.</summary>
	public static Engine_UiSeats.Seat SeatOf(int player, bool split) =>
		player is Fable3ActingPlayer.One or Fable3ActingPlayer.Two ? Engine_UiSeats.For(player, split) : Engine_UiSeats.Seat.Whole;
}
