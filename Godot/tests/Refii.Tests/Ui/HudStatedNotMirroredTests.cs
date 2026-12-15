namespace Refii.Tests.Ui;

using System;
using System.IO;
using System.Text.RegularExpressions;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Tests.Modding;

/// <summary>
/// The Fable 2 HUD values the host takes from what the guest STATES, not from its memory: the reticule's aim
/// point (<c>@Reticule.Point</c>), player two's experience (<c>Lua_Experience_Get</c> per player), the gamma
/// preview (stated level 7), the hero text suffix (stated value 58, <c>sub_8230FC40</c>), the local hero
/// (<c>RefiiHostGetLocalHero</c>), player two's targeted readout (the guest's own driver, <c>sub_82176808</c>),
/// and the slow-time dial keyed by player. Each midasm row is on both executables with the same registers.
/// </summary>
[TestSuite]
public class HudStatedNotMirroredTests
{
	private static readonly string[] Hooks =
	{
		"RefiiAbilityLevelSet", "RefiiAbilityLevelRead", "RefiiReticuleAimPoint",
		"RefiiVideoGammaPreview", "RefiiVideoGammaRevert",
	};

	[TestCase]
	public void TheHudReadsNoGuestMemory()
	{
		if (GodotModScripts.RepoRoot() is not { } root)
		{
			return;
		}

		string Read(params string[] parts) => File.ReadAllText(Path.Combine(root, Path.Combine(parts)));

		string ui = Read("Godot", "src", "Titles", "Fable2", "game", "GameUi.cs");
		AssertThat(ui.Contains("HostBridge.Peek(", StringComparison.Ordinal)).IsFalse();
		AssertThat(ui.Contains("EntityComponentAddress", StringComparison.Ordinal)).IsFalse();
		AssertThat(ui).Contains("Fable2Bridge.PlayerExperience(2, balance)");

		string bridge = Read("Godot", "src", "Titles", "Fable2", "host", "Fable2Bridge.cs");
		AssertThat(bridge.Contains("GuestBrightness", StringComparison.Ordinal)).IsFalse();

		string entities = Read("Godot", "src", "host", "HostBridge.Entities.cs");
		AssertThat(entities).Contains("Stated(StatedValue.HeroTextSuffix)");
		AssertThat(entities).Contains("RefiiHostGetLocalHero()");

		string pump = Read("Fable2", "src", "vfs", "src", "hooks", "guest_tick_pump.cpp");
		AssertThat(pump.Contains("SamplePlayerTwoHud", StringComparison.Ordinal)).IsFalse();
		string twoHud = Read("Fable2", "src", "vfs", "src", "hooks", "p2_hud_stated.cpp");
		AssertThat(twoHud).Contains("DrivePlayerTwoTargeted(ctx, base, hero);");

		string coop = Read("Fable2", "src", "hostbridge", "src", "coop_feed.cpp");
		AssertThat(coop).Contains("refii_bridge_player_two_targeted(out_words, capacity)");
	}

	[TestCase]
	public void EveryNewMidasmIsOnBothExecutablesWithTheSameRegisters()
	{
		if (GodotModScripts.RepoRoot() is not { } root)
		{
			return;
		}

		string tu1 = File.ReadAllText(Path.Combine(root, "Fable2", "versions", "Fable2TU1", "refii_config.toml"));
		string disc = File.ReadAllText(Path.Combine(root, "Fable2", "versions", "Fable2", "refii_config.toml"));
		foreach (string hook in Hooks)
		{
			string? a = Registers(tu1, hook);
			string? b = Registers(disc, hook);
			AssertThat(a).IsNotNull();
			AssertThat(b).IsEqual(a!);
		}
	}

	[TestCase]
	public void BothBridgesAnswerTheLocalHero()
	{
		if (GodotModScripts.RepoRoot() is not { } root)
		{
			return;
		}

		const string export = "REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetLocalHero(void)";
		AssertThat(File.ReadAllText(Path.Combine(root, "Fable2", "src", "hostbridge", "src", "quest_feed.cpp"))).Contains(export);
		AssertThat(File.ReadAllText(Path.Combine(root, "Fable3", "src", "hostbridge", "src", "entity_feed.cpp"))).Contains(export);
	}

	/// <summary>The registers line of the midasm block named <paramref name="hook"/>, or null when it has none.</summary>
	private static string? Registers(string toml, string hook)
	{
		Match m = Regex.Match(toml, "name = \"" + hook + "\"[^\\[]*?registers = (\\[[^\\]]*\\])");
		return m.Success ? m.Groups[1].Value : null;
	}
}
