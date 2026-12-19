namespace Refii.Tests.Ui;

using System;
using System.IO;
using System.Text.RegularExpressions;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Tests.Modding;

/// <summary>
/// The rest of the Fable 2 UI hooks take what the guest states: a box queued for a seated player at the
/// queue's own push, the backbuffer's size at its two stores, the HUD registries' indices from their build,
/// and the Options rows through the pages' own commits. The front-end GUI's Enter and Update skip only what
/// draws. Every midasm sits on both executables, as many times, with the same registers.
/// </summary>
[TestSuite]
public class UiHooksStatedK4UiTests
{
	private static readonly (string Hook, int Sites)[] Hooks =
	{
		("RefiiBoxQueued", 1), ("RefiiBackbufferCreated", 1), ("RefiiBackbufferReset", 1),
		("RefiiFrontEndEnterSkipTextures", 1), ("RefiiFrontEndEnterSkipPrestream", 1),
		("RefiiFrontEndEnterSkipClearCommand", 1), ("RefiiFrontEndEnterSkipTail", 1),
		("RefiiFrontEndUpdateSkipGate", 1), ("RefiiFrontEndUpdateSkipCamera", 1), ("RefiiFrontEndUpdateSkipTail", 1),
	};

	[TestCase]
	public void EveryMidasmIsOnBothExecutablesWithTheSameRegisters()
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
			AssertThat(Field(disc, hook, "registers")).IsEqual(Field(tu1, hook, "registers")!);
			AssertThat(Field(disc, hook, "jump_address") is null).IsEqual(Field(tu1, hook, "jump_address") is null);
		}

		// The texture skip and the Update's texture wait ship together: without the wait's skip every
		// front-end Update returns at the wait.
		AssertThat(Sites(tu1, "RefiiFrontEndEnterSkipTextures")).IsEqual(Sites(tu1, "RefiiFrontEndUpdateSkipGate"));
	}

	[TestCase]
	public void TheHooksReadNoSideState()
	{
		if (GodotModScripts.RepoRoot() is not { } root)
		{
			return;
		}

		string Hook(string name) => File.ReadAllText(Path.Combine(root, "Fable2", "src", "vfs", "src", "hooks", name));

		string box = Hook("display_box_hooks.cpp");
		AssertThat(box.Contains("QueuedBoxes", StringComparison.Ordinal)).IsFalse();
		AssertThat(box.Contains("holder + 52u", StringComparison.Ordinal)).IsFalse();
		AssertThat(box.Contains("thread_local std::vector<int32_t> t_seat_scopes", StringComparison.Ordinal)).IsTrue();

		AssertThat(Hook("hud_sprites_stated.cpp").Contains("0x834A5FE8", StringComparison.Ordinal)).IsFalse();
		AssertThat(Hook("gui_registry_hooks.cpp").Contains("0x83496B08", StringComparison.Ordinal)).IsFalse();

		string options = Hook("gui_screen_stub_options.cpp");
		AssertThat(options.Contains("comp33 + 0x2Au", StringComparison.Ordinal)).IsFalse();
		AssertThat(options.Contains("comp33 + 0x28u", StringComparison.Ordinal)).IsFalse();
		AssertThat(options.Contains("subtitles + 4u", StringComparison.Ordinal)).IsFalse();
		AssertThat(options.Contains("rex_lhGuiPickBox_SetIndex(set, base)", StringComparison.Ordinal)).IsTrue();

		string addresses = File.ReadAllText(Path.Combine(root, "Fable2", "versions", "Fable2", "guest_addresses.inc"));
		foreach (string row in new[] { "{0x820F03ECu, 0x820E44E4u}", "{0x820F0440u, 0x820E4538u}", "{0x829BF698u, 0x828D8AF0u}", "{0x829C00E0u, 0x828D9658u}" })
		{
			AssertThat(addresses.Contains(row, StringComparison.Ordinal)).IsTrue();
		}
	}

	private static int Sites(string toml, string hook) =>
		Regex.Matches(toml, "name = \"" + hook + "\"\\s*\\n").Count;

	private static string? Field(string toml, string hook, string field)
	{
		Match m = Regex.Match(toml, "name = \"" + hook + "\"\\s*\\naddress = 0x[0-9A-F]+\\s*\\n((?:[a-z_]+ = [^\\n]*\\n)*)");
		if (!m.Success)
		{
			return null;
		}

		Match f = Regex.Match(m.Groups[1].Value, field + " = ([^\\n]*)");
		return f.Success && field == "registers" ? f.Groups[1].Value : f.Success ? "set" : null;
	}
}
