namespace Refii.Tests.Ui;

using System;
using System.IO;
using System.Text.RegularExpressions;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Tests.Modding;

/// <summary>
/// The received-item card states its record at its two fills, and an item row's reads of hero one answer the
/// listed hero at each reader on the building thread, instead of the hero-one slot being written. The
/// displacement quads take the backbuffer size its stores state. Every midasm sits on both executables, as
/// many times, with the same registers and the same before/after placement.
/// </summary>
[TestSuite]
public class UiHooksStatedK4LeftTests
{
	private static readonly (string Hook, int Sites)[] Hooks =
	{
		("RefiiCardRecord", 1), ("RefiiCardPeerRecord", 1), ("RefiiItemRowHeroHolder", 2), ("RefiiItemRowHero", 4),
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
			AssertThat(Field(disc, hook, "after_instruction")).IsEqual(Field(tu1, hook, "after_instruction")!);
		}

		AssertThat(Field(tu1, "RefiiItemRowHero", "after_instruction")).IsEqual("set");
		AssertThat(Field(tu1, "RefiiItemRowHeroHolder", "after_instruction")).IsEqual("set");
	}

	[TestCase]
	public void TheHooksReadNoSideState()
	{
		if (GodotModScripts.RepoRoot() is not { } root)
		{
			return;
		}

		string Hook(string name) => File.ReadAllText(Path.Combine(root, "Fable2", "src", "vfs", "src", "hooks", name));

		string card = Hook("gui_screen_stub_receive_items.cpp");
		AssertThat(card.Contains("preview + 124u", StringComparison.Ordinal)).IsFalse();
		AssertThat(card.Contains("LoadU32(base, preview)", StringComparison.Ordinal)).IsFalse();
		AssertThat(card).Contains("CardRecordOf(h)");

		string rows = Hook("item_rows_stated.cpp");
		AssertThat(rows.Contains("ListedHeroScope lend(", StringComparison.Ordinal)).IsFalse();

		string feed = File.ReadAllText(Path.Combine(root, "Fable2", "src", "hostbridge", "src", "world_feed.cpp"));
		AssertThat(feed.Contains("Address(0x834A5FE8u)", StringComparison.Ordinal)).IsFalse();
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
