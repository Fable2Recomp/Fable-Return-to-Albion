namespace Refii.Tests.Achievements;

using System.IO;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Tests.Modding;

/// <summary>
/// A NEW GAME'S HERO HAS ITS OWN ACHIEVEMENTS (user 2026-12-05): the New Game commit binds the signed-in user to a hero
/// no save holds yet, with the call a load uses, before the guest commits.
/// </summary>
[TestSuite]
public class AchievementNewGameBindTests
{
	[TestCase]
	public void TheCommitBindsTheNewHeroFirst()
	{
		string? root = GodotModScripts.RepoRoot();
		if (root == null)
		{
			return;
		}

		string hooks = File.ReadAllText(Path.Combine(root, "Fable2", "src", "vfs", "src", "hooks", "player_state_hooks.cpp"));
		int commit = hooks.IndexOf("REX_EXTERN(rex_lhFrontEnd_CommitNewGame)", System.StringComparison.Ordinal);
		AssertThat(commit).IsGreater(0);
		int bind = hooks.IndexOf("RefiiAchievementBindUser(user, \"\");", commit, System.StringComparison.Ordinal);
		int guest = hooks.IndexOf("__imp__rex_lhFrontEnd_CommitNewGame(ctx, base);", commit, System.StringComparison.Ordinal);
		AssertThat(bind).IsGreater(commit);
		AssertThat(bind).IsLess(guest);
	}
}
