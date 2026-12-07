namespace Refii.Ui;

using Refii.Mods;

/// <summary>
/// MODS' HUD PIECES STAND DOWN IN A CUTSCENE: every piece a mod's <c>ui/hud.json</c> adds — its copies of a shipped
/// widget (<c>clones</c>: Souls Combat's mana and stamina bars) and its own meters, panels, pictures and texts — is
/// drawn for a player only while no full or interactive cutscene holds for them, as the cutscene event states it
/// (<see cref="RefiiHost.in_cutscene(int, int)"/>; the host hears it with or without a mod script). The shipped
/// pieces, the one a copy is cut from included, keep the guest's own show and fade. A look-at camera scope keeps
/// them, as it keeps Souls Combat's hold on the readout (its in-play rule). A mod's own canvas is the mod's:
/// minimap, hotbar and skate test <c>in_cutscene</c> themselves.
/// </summary>
public static class Engine_HudCutscene
{
	/// <summary>The cutscene kinds that take a player's mod pieces down: full and interactive.</summary>
	public const int Kinds = ModApi.CutsceneFull | ModApi.CutsceneInteractive;

	/// <summary>Whether cutscene kinds <paramref name="held"/> (the bits <c>cutscene_kinds</c> answers) take the pieces down.</summary>
	public static bool HidesFor(int held) => (held & Kinds) != 0;

	/// <summary>Whether player <paramref name="player"/>'s (1 or 2) mod pieces stand down this frame.</summary>
	public static bool HidesMods(int player) =>
		ModGodot.Host is { } host && HidesFor(host.cutscene_kinds(player == 2 ? 2 : 1));
}
