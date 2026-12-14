namespace Refii.Tests.Ui;

using System;
using System.IO;
using System.Text.RegularExpressions;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Tests.Modding;

/// <summary>
/// The Fable 2 UI hooks take what the guest STATES at its own stores, not what its memory holds later: the
/// reticule's player and record at the setter's record store, an item turning viewed at the page fills'
/// store, the received card's extra line at its fills, and the in-game flag at Game_InitDatabases' store.
/// Every midasm sits on both executables, as many times, with the same registers.
/// </summary>
[TestSuite]
public class UiHooksStatedNotReadTests
{
	private static readonly (string Hook, int Sites)[] Hooks =
	{
		("RefiiReticuleRecordChosen", 1), ("RefiiItemMarkedViewed", 2), ("RefiiCardItemLine", 1),
		("RefiiCardAmountLine", 2), ("RefiiInGameFlagSet", 1), ("RefiiFrontEndSaveLimit", 1),
	};

	[TestCase]
	public void EveryUiMidasmIsOnBothExecutablesWithTheSameRegisters()
	{
		if (GodotModScripts.RepoRoot() is not { } root)
		{
			return;
		}

		string tu1 = File.ReadAllText(Path.Combine(root, "Fable2", "versions", "Fable2TU1", "refii_config.toml"));
		string disc = File.ReadAllText(Path.Combine(root, "Fable2", "versions", "Fable2", "refii_config.toml"));
		foreach ((string hook, int sites) in Hooks)
		{
			AssertThat(Sites(tu1, hook)).IsEqual(sites);
			AssertThat(Sites(disc, hook)).IsEqual(sites);
			AssertThat(Registers(disc, hook)).IsEqual(Registers(tu1, hook) ?? "missing");
		}

		AssertThat(tu1.Contains("rex_lhGui_Reticule_SetActiveForObject", StringComparison.Ordinal)).IsFalse();
		AssertThat(disc.Contains("rex_lhGui_Reticule_SetActiveForObject", StringComparison.Ordinal)).IsFalse();
	}

	[TestCase]
	public void TheUiHooksReadNoSideState()
	{
		if (GodotModScripts.RepoRoot() is not { } root)
		{
			return;
		}

		string Hook(string name) => File.ReadAllText(Path.Combine(root, "Fable2", "src", "vfs", "src", "hooks", name));

		string reticule = Hook("reticule_hooks.cpp");
		AssertThat(reticule.Contains("0x83496A5E", StringComparison.Ordinal)).IsFalse();
		AssertThat(reticule.Contains("LoadGuestU32", StringComparison.Ordinal)).IsFalse();

		AssertThat(Hook("hud_sprites_stated.cpp")).Contains("ReticuleRecordPlayer(record)");

		string card = Hook("gui_screen_stub_receive_items.cpp");
		AssertThat(card.Contains("h + 72u", StringComparison.Ordinal)).IsFalse();
		AssertThat(card.Contains("h + 68u", StringComparison.Ordinal)).IsFalse();

		AssertThat(Hook("gui_screen_stub_items.cpp").Contains("item + 0x14u", StringComparison.Ordinal)).IsFalse();
		AssertThat(Hook("gui_screen_stub_clothing.cpp").Contains("item + 0x14u", StringComparison.Ordinal)).IsFalse();

		string handoff = Hook("frontend_video_handoff.cpp");
		foreach (string word in new[] { "0x83496A5E", "0x83496AC4", "0x83360350", "0x8336035C", "0x83496B0C" })
		{
			AssertThat(handoff.Contains(word, StringComparison.Ordinal)).IsFalse();
		}
	}

	private static int Sites(string toml, string hook) =>
		Regex.Matches(toml, "name = \"" + hook + "\"").Count;

	private static string? Registers(string toml, string hook)
	{
		Match m = Regex.Match(toml, "name = \"" + hook + "\"[^\\[]*?registers = (\\[[^\\]]*\\])");
		return m.Success ? m.Groups[1].Value : null;
	}
}
