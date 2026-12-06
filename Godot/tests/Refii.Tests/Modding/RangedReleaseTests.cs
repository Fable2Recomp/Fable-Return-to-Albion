namespace Refii.Tests.Modding;

using System;
using System.IO;
using System.Linq;
using GdUnit4;
using Refii.Mods;
using static GdUnit4.Assertions;

/// <summary>
/// The ranged release's two statements (MA12): ranged_aim_ready after RangedAimSet / its failsafe write the aim-set
/// byte the release needs, ranged_declined after the release's failsafe (no shot) — each a hook on the ability
/// action's Start on both builds, on every surface — and Portal Gun letting the game's button go on the first and
/// asking again on the second, with no fixed hold. Read from the code; no Godot runtime object is made.
/// </summary>
[TestSuite]
public class RangedReleaseTests
{
    private static string Read(string root, params string[] parts) => File.ReadAllText(Path.Combine(new[] { root }.Concat(parts).ToArray()));

    [TestCase]
    public void TheCatalogStatesBothEventsReadOnlyOnFable2()
    {
        ModApiEvent ready = ModApi.Find("ranged_aim_ready")!;
        ModApiEvent declined = ModApi.Find("ranged_declined")!;
        AssertThat(ready.Kind).IsEqual(173);
        AssertThat(declined.Kind).IsEqual(174);
        AssertThat(string.Join(",", ready.Fields.Select(f => f.Name))).IsEqual("entity,aimed,player");
        AssertThat(string.Join(",", declined.Fields.Select(f => f.Name))).IsEqual("entity,player");
        AssertThat(ready.Fields.Any(f => f.Writable) || declined.Fields.Any(f => f.Writable)).IsFalse();
        AssertThat(ready.Cancellable || declined.Cancellable).IsFalse();
        AssertThat(ModApi.Fable3Raised.ContainsKey(173) || ModApi.Fable3Raised.ContainsKey(174)).IsFalse();
    }

    [TestCase]
    public void EachHookRaisesAfterTheGameOnBothBuilds()
    {
        if (GodotModScripts.RepoRoot() is not { } root)
        {
            return;
        }

        string tu1 = Read(root, "Fable2", "versions", "Fable2TU1", "refii_config.toml");
        string disc = Read(root, "Fable2", "versions", "Fable2", "refii_config.toml");
        foreach ((string name, string atTu1, string atDisc) in new[]
                 {
                     ("rex_CAbilityActionRangedAimSet_Start", "0x82833B88", "0x827E5750"),
                     ("rex_CAbilityActionRangedAimSetFailsafe_Start", "0x82834130", "0x827E5CF8"),
                     ("rex_CAbilityActionRangedAttackFailsafe_Start", "0x82835AC0", "0x827E7688"),
                 })
        {
            AssertThat(tu1).Contains($"{atTu1} = {{ name = \"{name}\" }}");
            AssertThat(disc).Contains($"{atDisc} = {{ name = \"{name}\" }}");
        }

        string bus = Read(root, "Fable2", "src", "vfs", "src", "hooks", "mod_events.cpp");
        AssertThat(bus).Contains("__imp__rex_CAbilityActionRangedAimSet_Start(ctx, base);\n  RaiseRangedAimReady(ctx, base, entity, true);");
        AssertThat(bus).Contains("__imp__rex_CAbilityActionRangedAimSetFailsafe_Start(ctx, base);\n  RaiseRangedAimReady(ctx, base, entity, false);");
        AssertThat(bus).Contains("__imp__rex_CAbilityActionRangedAttackFailsafe_Start(ctx, base);\n  if (AnySubscriber(REFII_EVENT_RANGED_DECLINED)) {");
        AssertThat(bus).Contains("{\"ranged_aim_ready\", 173}, {\"ranged_declined\", 174}");
    }

    [TestCase]
    public void PortalGunLetsGoOnTheAimAndAsksAgainOnARefusal()
    {
        if (GodotModScripts.RepoRoot() is not { } root)
        {
            return;
        }

        string gd = Read(root, "Fable2", "mods-src", "portal_gun", "godot", "portal_gun.gd");
        int ready = gd.IndexOf("func _on_aim_ready(e: Dictionary) -> void:", StringComparison.Ordinal);
        AssertThat(ready > 0).IsTrue();
        AssertThat(gd[ready..]).Contains("if pending != 0 and shot_wait <= 0.0 and y_down:\n\t\t_shoot()");
        int declined = gd.IndexOf("func _on_declined(e: Dictionary) -> void:", StringComparison.Ordinal);
        AssertThat(declined > 0).IsTrue();
        AssertThat(gd[declined..]).Contains("pending = colour\n\t_press_gun()");
        // The button stays up for the shot: the fire signal while a release waits is the trigger's portal.
        AssertThat(gd).Contains("if shot_wait > 0.0:\n\t\t\t\tshot_wait = 0.0\n\t\t\t\tdeclines = 0\n\t\t\t\t_fire(colour)");

        // "taken for a portal" is said only for a shot the script took (P.fire), never for Y let go with no trigger.
        string lua = Read(root, "Fable2", "mods-src", "portal_gun", "mod", "init.lua");
        int fire = lua.IndexOf("function P.fire(", StringComparison.Ordinal);
        int shot = lua.IndexOf("Refii.on(\"ranged_shot\"", StringComparison.Ordinal);
        AssertThat(lua.IndexOf("taken for a portal", StringComparison.Ordinal) > fire && fire > 0).IsTrue();
        AssertThat(lua[shot..lua.IndexOf("\nend)", shot, StringComparison.Ordinal)].Contains("taken", StringComparison.Ordinal)).IsFalse();
        // The other player's G is told, in their own view.
        AssertThat(lua).Contains("Refii.notice(\"{PORTAL_GUN_MOD_NAME}\", Refii.text(\"PORTAL_GUN_TAKEN\"), 0, p)");
    }
}
