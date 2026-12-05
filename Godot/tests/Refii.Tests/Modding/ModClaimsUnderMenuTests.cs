namespace Refii.Tests.Modding;

using System.IO;
using GdUnit4;
using static GdUnit4.Assertions;

/// <summary>
/// A MENU ALWAYS GETS THE BUTTONS (user 2026-12-05): while a player has a menu or a box up, that player's mod claims and
/// presses are suspended, per player, through the title's one statement of it (GameTitleInput.MenuHolds). Wiring only:
/// the rule reads the running title's pads, which the test host does not load.
/// </summary>
[TestSuite]
public class ModClaimsUnderMenuTests
{
	private static string? Read(params string[] parts)
	{
		string? root = GodotModScripts.RepoRoot();
		return root == null ? null : File.ReadAllText(Path.Combine(root, Path.Combine(parts)));
	}

	[TestCase]
	public void ClaimsPressesAndKeysStandDownUnderTheSeatsMenu()
	{
		if (Read("Godot", "src", "Engine", "mods", "Engine_ModInput.cs") is not { } input)
		{
			return;
		}

		AssertThat(input).Contains("if (_claims.Count == 0 || _actions is null || MenuHolds(player))");
		AssertThat(input).Contains("if (!ModInputPresses.Any || MenuHolds(player))");
		AssertThat(input).Contains("if (_claims.Count == 0 || _actions is null || MenuHolds(1))");
		AssertThat(input).Contains("Refii.Core.Engine_TitleGame.Active.Input.MenuHolds(seat)");
		// The seat is asked before it becomes the mods' player (an online joiner's seat 1 is player two).
		AssertThat(input.IndexOf("MenuHolds(player))", System.StringComparison.Ordinal))
			.IsLess(input.IndexOf("player = PadPlayer(player);", System.StringComparison.Ordinal));
	}

	[TestCase]
	public void Fable2SaysWhoseMenuItIsAsItsMasksDo()
	{
		if (Read("Godot", "src", "Titles", "Fable2", "game", "Fable2Input.cs") is not { } fable2 ||
			Read("Godot", "src", "game", "GameTitleInput.cs") is not { } shell ||
			Read("Godot", "src", "Titles", "Fable3", "Fable3Input.cs") is not { } fable3)
		{
			return;
		}

		AssertThat(shell).Contains("public virtual bool MenuHolds(int seat) => !WorldHasInput;");
		AssertThat(fable2).Contains("public override bool MenuHolds(int seat) => !WorldHasInput && MasksPad(seat == 2 ? PlayerTwoPad : 0);");
		AssertThat(fable3).Contains("public override bool MenuHolds(int seat) => !PlayOf(Fable3ActingPlayer.PadOf(seat));");
	}
}
