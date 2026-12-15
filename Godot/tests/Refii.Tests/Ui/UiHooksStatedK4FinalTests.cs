namespace Refii.Tests.Ui;

using System;
using System.IO;
using System.Text.RegularExpressions;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Tests.Modding;

/// <summary>
/// An item row's listed hero is the holder its populate's own pick loaded, taken at that load on both
/// executables (six populates each, same registers), not re-derived from the session bytes; the startup audit
/// no longer reads the render-poll global.
/// </summary>
[TestSuite]
public class UiHooksStatedK4FinalTests
{
	[TestCase]
	public void ThePickHookIsOnBothExecutablesWithTheSameRegisters()
	{
		if (GodotModScripts.RepoRoot() is not { } root)
		{
			return;
		}

		string tu1 = File.ReadAllText(Path.Combine(root, "Fable2", "versions", "Fable2TU1", "refii_config.toml"));
		string disc = File.ReadAllText(Path.Combine(root, "Fable2", "versions", "Fable2", "refii_config.toml"));
		AssertThat(Sites(tu1, "RefiiItemListPicked")).IsEqual(6);
		AssertThat(Sites(disc, "RefiiItemListPicked")).IsEqual(6);
		AssertThat(Registers(tu1, "RefiiItemListPicked")).IsEqual("[\"r11\"]");
		AssertThat(Registers(disc, "RefiiItemListPicked")).IsEqual("[\"r11\"]");
	}

	[TestCase]
	public void TheRowsAndTheAuditReadNoSideState()
	{
		if (GodotModScripts.RepoRoot() is not { } root)
		{
			return;
		}

		string rows = File.ReadAllText(Path.Combine(root, "Fable2", "src", "vfs", "src", "hooks", "item_rows_stated.cpp"));
		AssertThat(rows.Contains("ListedHeroOf(", StringComparison.Ordinal)).IsFalse();
		AssertThat(rows).Contains("void RefiiItemListPicked(PPCRegister& r11)");

		string audit = File.ReadAllText(Path.Combine(root, "Fable2", "src", "vfs", "src", "frontend", "post_video_handoff_state.cpp"));
		AssertThat(audit.Contains("0x8349E9EC", StringComparison.Ordinal)).IsFalse();
	}

	private static int Sites(string toml, string hook) =>
		Regex.Matches(toml, "name = \"" + hook + "\"\\s*\\n").Count;

	private static string? Registers(string toml, string hook)
	{
		Match m = Regex.Match(toml, "name = \"" + hook + "\"\\s*\\naddress = 0x[0-9A-F]+\\s*\\nregisters = ([^\\n]*)\\n");
		return m.Success ? m.Groups[1].Value : null;
	}
}
