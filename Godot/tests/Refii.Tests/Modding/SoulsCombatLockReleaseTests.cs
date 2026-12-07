namespace Refii.Tests.Modding;

using System;
using System.IO;
using GdUnit4;
using static GdUnit4.Assertions;

/// <summary>
/// Souls Combat's toggled lock honours a release it did not make (B31: <c>Refii.release_lock(1)</c> from game Lua left
/// player one locked — the mod's <c>look_at_button</c> handler wrote the flag back up over the API's own write; B33: the
/// end came only from the 0.5 s no-target drop, said as such). While the lock holds, nothing of the game's writes the
/// flag down (the LT release's write is skipped while the force byte is set) and the mod's own release clears its lock
/// first, so a write down while locked is a release: the lock ends at once, said as one, and the write stands.
/// </summary>
[TestSuite]
public class SoulsCombatLockReleaseTests
{
	[TestCase]
	public void AReleaseThatIsNotTheModsEndsItsLock()
	{
		if (GodotModScripts.RepoRoot() is not { } root)
		{
			return;
		}

		string lockon = File.ReadAllText(Path.Combine(root, "Fable2", "mods-src", "souls_combat", "mod", "lockon.lua"));
		int handler = lockon.IndexOf("Refii.on(\"look_at_button\"", StringComparison.Ordinal);
		AssertThat(handler > 0).IsTrue();
		string body = lockon[handler..lockon.IndexOf("\nend)", handler, StringComparison.Ordinal)];
		AssertThat(body).Contains("if IsLocked(e.hero) and not e.down then");
		AssertThat(body).Contains("S.Locked[e.hero] = nil");
		AssertThat(body).Contains("Refii.cancel(DropKey(e.hero))");
		AssertThat(body).Contains("lock-on OFF (released by release_lock)");
		AssertThat(body).Contains("e.down = IsLocked(e.hero)");
		// No marks to tell writes apart: the guest makes none to tell apart (0x826e5db4..0x826e5e2c).
		AssertThat(lockon.Contains("S.LtUp", StringComparison.Ordinal) || lockon.Contains("S.Writing", StringComparison.Ordinal)).IsFalse();
		// The press the game keeps for a cutscene is said.
		AssertThat(lockon).Contains("left to the game: it holds LT for a cutscene (kinds ");
	}
}
