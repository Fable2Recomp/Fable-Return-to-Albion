namespace Refii.Tests.Modding;

using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using GdUnit4;
using Refii.Mods;
using static GdUnit4.Assertions;

/// <summary>
/// A refused wheel is an event (wheel_refused, 172) on every surface, and a handler that ended the cause has the core
/// ask the game again (MA11). The game refuses the wheel while a look-at or target lock holds
/// (CanPlayerOpenQuickMenu) and drops its TARGET_LOCK mode only on every eighth targeting update
/// (CECTargetingPlayer_vf14 0x8218203c..0x821822a4), so the asks again run for ten guest ticks, inside the mods'
/// wheel's grace (counted in guest ticks). Souls Combat ends its sticky lock on the refusal. Read from the code; no
/// Godot runtime object is made.
/// </summary>
[TestSuite]
public class WheelRefusedTests
{
    private static string Read(string root, params string[] parts) => File.ReadAllText(Path.Combine(new[] { root }.Concat(parts).ToArray()));

    [TestCase]
    public void TheCatalogStatesTheEventAndItsAskAgain()
    {
        ModApiEvent e = ModApi.Find("wheel_refused")!;
        AssertThat(e.Kind).IsEqual(172);
        AssertThat(string.Join(",", e.Fields.Select(f => f.Name))).IsEqual("reason,button,ask_again,player");
        AssertThat(ModApi.WritableFields.Contains((172, "ask_again"))).IsTrue();
        AssertThat(e.Fields.Count(f => f.Writable)).IsEqual(1);
        AssertThat(e.Cancellable).IsFalse();
        // Fable 3 does not raise it.
        AssertThat(ModApi.Fable3Raised.ContainsKey(172)).IsFalse();
    }

    [TestCase]
    public void ThePumpRaisesItAtBothLeversAndAsksAgainInsideTheWheelsGrace()
    {
        if (GodotModScripts.RepoRoot() is not { } root)
        {
            return;
        }

        string pump = Read(root, "Fable2", "src", "vfs", "src", "hooks", "guest_tick_pump.cpp");
        AssertThat(pump).Contains("RaiseWheelRefused(ctx, base, two, player, refused, 1);");
        AssertThat(pump).Contains("RaiseWheelRefused(ctx, base, two, player, refused, 2);");
        AssertThat(pump).Contains("again.ticks = e.ask_again ? kWheelAskAgainTicks : 0;");
        AssertThat(Regex.IsMatch(pump, @"DrainOnGuestThread\(ctx, base, DrainPass::kTick\);\s*AskForQuickWheelAgain\(ctx, base\);")).IsTrue();
        // Back let go (or the mods' wheel closed) ends the asks; so does RB let go in hold mode.
        AssertThat(Regex.IsMatch(pump, @"if \(verb == ""close""\) \{\s*g_wheel_ask_again\[two \? 1 : 0\]\.ticks = 0;")).IsTrue();
        AssertThat(pump).Contains("verb == \"rb:release\" && !toggles");

        Match asks = Regex.Match(pump, @"constexpr int32_t kWheelAskAgainTicks = (\d+);");
        AssertThat(asks.Success).IsTrue();
        int askTicks = int.Parse(asks.Groups[1].Value);
        AssertThat(askTicks >= 9).OverrideFailureMessage("eight targeting updates and the refusing tick").IsTrue();

        string wheel = Read(root, "Godot", "src", "Titles", "Fable2", "game", "GameUi.ModWheel.cs");
        Match grace = Regex.Match(wheel, @"public const ulong ModWheelOpenGraceTicks = (\d+);");
        AssertThat(grace.Success).IsTrue();
        AssertThat(int.Parse(grace.Groups[1].Value) > askTicks + 1).OverrideFailureMessage("the mods' wheel closes before the asks again end").IsTrue();
        AssertThat(wheel).Contains("ulong ticks = HostBridge.GuestTickPump().Ticks;");
        AssertThat(wheel.Contains("ModWheelOpenGrace)", StringComparison.Ordinal)).OverrideFailureMessage("a frame-counted grace is back").IsFalse();

        // The bus sends the field and takes it back (the gate and the writer pinned in ModApiTests).
        string bus = Read(root, "Fable2", "src", "vfs", "src", "hooks", "mod_events.cpp");
        AssertThat(bus).Contains("\"reason=%d,button=%d,ask_again=%s,player=%d\"");
        AssertThat(bus).Contains("static_cast<WheelRefusedEvent*>(event)->ask_again = value != 0.0;");
        AssertThat(bus).Contains("{\"wheel_refused\", 172}");
    }

    [TestCase]
    public void SoulsCombatEndsItsLockWhenTheWheelIsAskedFor()
    {
        if (GodotModScripts.RepoRoot() is not { } root)
        {
            return;
        }

        string lockon = Read(root, "Fable2", "mods-src", "souls_combat", "mod", "lockon.lua");
        int handler = lockon.IndexOf("Refii.on(\"wheel_refused\"", StringComparison.Ordinal);
        AssertThat(handler > 0).IsTrue();
        string body = lockon[handler..lockon.IndexOf("\nend)", handler, StringComparison.Ordinal)];
        AssertThat(body).Contains("if e.reason ~= 1 or not IsPlayer(e.player) then");
        AssertThat(body).Contains("local hero = Refii.player_hero(e.player)");
        int unlock = body.IndexOf("Unlock(hero, \"the wheel was asked for\")", StringComparison.Ordinal);
        int again = body.IndexOf("e.ask_again = true", StringComparison.Ordinal);
        AssertThat(unlock > 0 && again > unlock).OverrideFailureMessage("the lock ends before the ask again").IsTrue();

        string docs = Read(root, "Godot", "docs", "modding", "reference-events.md");
        AssertThat(docs).Contains("| 172 | WheelRefused / wheel_refused |");
    }
}
