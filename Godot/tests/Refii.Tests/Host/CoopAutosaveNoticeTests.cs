namespace Refii.Tests;

using System.IO;
using GdUnit4;
using static GdUnit4.Assertions;

/// <summary>
/// CO-OP GAP SV1: the host's autosave notice (TUTORIAL_AUTOSAVE) is shown on the host and not sent to an online
/// joiner, whose own save is written only when it leaves (user Q15).
/// </summary>
[TestSuite]
public class CoopAutosaveNoticeTests
{
	[TestCase]
	public void TheHostsAutosaveNoticeIsNotSentToTheJoiner()
	{
		if (Refii.Tests.Modding.GodotModScripts.RepoRoot() is not { } root)
		{
			return;
		}

		string ui = Path.Combine(root, "Fable2", "src", "hooks", "src", "coop_ui_hooks.cpp");
		if (!File.Exists(ui))
		{
			return;
		}

		string src = Norm(File.ReadAllText(ui));
		AssertThat(src).Contains("void RefiiCoopAutosaveNoticeHere(PPCRegister& r5, PPCRegister& r20) { constexpr uint32_t kTutorialAutosave = 5u; if (r20.u32 == kTutorialAutosave) { r5.u64 = 0u; } }");
		// At the box call's `mr r4,r31`, after `mr r5,r30`, on both builds.
		foreach ((string build, string address) in new[] { ("Fable2TU1", "0x8227C758"), ("Fable2", "0x8227C5D0") })
		{
			string config = Norm(File.ReadAllText(Path.Combine(root, "Fable2", "versions", build, "refii_config.toml")));
			AssertThat(config).Contains("[[midasm_hook]] name = \"RefiiCoopAutosaveNoticeHere\" address = " + address + " registers = [\"r5\", \"r20\"]");
		}
	}

	private static string Norm(string text) => System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ");
}
