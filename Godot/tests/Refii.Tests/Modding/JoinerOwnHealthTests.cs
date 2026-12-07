namespace Refii.Tests.Modding;

using System.IO;
using GdUnit4;
using static GdUnit4.Assertions;

/// <summary>
/// AN ONLINE JOINER'S OWN HEALTH FOR MODS (user 2026-12-05: the host states it): a client builds no Health component, and
/// the host's HUD statement of player two's health (net packet 234, received into the HUD widget's player-two update) is
/// what <c>refii_mod_health</c> answers there for the joiner's own hero. Lua (<c>Refii.health</c>) and Godot
/// (<c>health</c> query) both read <c>refii_mod_health</c>, so the surfaces stay at parity.
/// </summary>
[TestSuite]
public class JoinerOwnHealthTests
{
	[TestCase]
	public void TheJoinersOwnHeroReadsWhatTheHostStates()
	{
		string? root = GodotModScripts.RepoRoot();
		if (root == null)
		{
			return;
		}

		string hooks = Path.Combine(root, "Fable2", "src", "vfs", "src", "hooks");
		string stated = File.ReadAllText(Path.Combine(hooks, "hud_health_stated.cpp"));
		AssertThat(stated).Contains("REX_EXTERN(rex_lhHudHealthWidget_UpdatePlayerTwo)");
		AssertThat(stated).Contains("g_current = static_cast<int32_t>(ctx.r4.u32);");
		AssertThat(stated).Contains("g_max = static_cast<int32_t>(ctx.r5.u32);");

		string api = File.ReadAllText(Path.Combine(hooks, "mod_api.cpp"));
		int health = api.IndexOf("extern \"C\" int32_t refii_mod_health(", System.StringComparison.Ordinal);
		int next = api.IndexOf("extern \"C\"", health + 10, System.StringComparison.Ordinal);
		string body = api[health..next];
		AssertThat(body).Contains("entity != refii_mod_player_hero(base, 2)");
		AssertThat(body).Contains("refii::vfs::StatedPlayerTwoHealth(&current, &max)");
		AssertThat(body).Contains("refii::vfs::IsCoopJoiner(base)");

		string lua = File.ReadAllText(Path.Combine(hooks, "mod_lua_natives.cpp"));
		string commands = File.ReadAllText(Path.Combine(hooks, "mod_commands.cpp"));
		AssertThat(lua).Contains("refii_mod_health(lua.base, lua.Entity(1), &current, &max)");
		AssertThat(commands).Contains("refii_mod_health(base, E(w, 3), &current, &max)");

		string cmake = File.ReadAllText(Path.Combine(root, "Fable2", "src", "vfs", "CMakeLists.txt"));
		AssertThat(cmake).Contains("${REFII_VFS_ROOT}/src/hooks/hud_health_stated.cpp");
	}
}
