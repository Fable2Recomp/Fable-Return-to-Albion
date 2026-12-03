namespace Refii.Tests.Modding;

using System.IO;
using System.Runtime.CompilerServices;
using GdUnit4;
using static GdUnit4.Assertions;

/// <summary>
/// Both hosts drive mod frame callbacks through <c>ModFrame</c> inside <c>GameSession</c>, ensuring one
/// shared pump and stop path across platforms.
/// </summary>
[TestSuite]
public class ModFrameTests
{
	private static string Source(string relative, [CallerFilePath] string here = "") =>
		File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "../../../src", relative)));

	private static readonly string[] Hosts = { "game/GameSession.cs" };

	[TestCase]
	public void EveryHostPumpsAndStopsTheMods()
	{
		foreach (string host in Hosts)
		{
			string text = Source(host);
			AssertThat(text.Contains("ModFrame.Pump(this,")).OverrideFailureMessage(host + " does not pump the mods").IsTrue();
			AssertThat(text.Contains("ModFrame.Stop()")).OverrideFailureMessage(host + " does not stop the mods").IsTrue();
		}
	}

	[TestCase]
	public void NoHostPumpsAModPieceOfItsOwn()
	{
		foreach (string host in Hosts)
		{
			string text = Source(host);
			foreach (string piece in new[] { "ModSettings.Pump", "Engine_UiModAbilities.Pump", "ModErrors.Pump", "ModGodot.Pump", "ModGodot.Stop" })
			{
				AssertThat(text.Contains(piece)).OverrideFailureMessage(host + " calls " + piece + " itself").IsFalse();
			}
		}
	}

	[TestCase]
	public void TheFramePumpsEveryPiece()
	{
		string text = Source("Engine/mods/Engine_ModFrame.cs");
		// The title-side declarations (Fable 2's mod abilities) are the title's pump, not a shell piece.
		foreach (string piece in new[] { "ModSettings.Pump(guestUp)", "Engine_TitleGame.Active.PumpMods(guestUp)", "ModErrors.Pump()",
			"ModGodot.Pump(session, driven && guestUp)", "ModGodot.Stop()" })
		{
			AssertThat(text.Contains(piece)).OverrideFailureMessage("ModFrame lost " + piece).IsTrue();
		}
	}
}
