namespace Refii.Tests.Modding;

using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using GdUnit4;
using Refii.Mods;
using static GdUnit4.Assertions;

/// <summary>
/// The co-op primitives a mod needs to serve both players (MA2): camera_project, player two's standing
/// (partner, partner_changed), the host-only rules (can_travel, can_select_quest), the item rule's and the
/// received card's events, and Godot's per-player devices — each on every surface and on both titles, read
/// from the code. No Godot runtime object is made.
/// </summary>
[TestSuite]
public class ModCoopStandingTests
{
    private static string Read(string root, params string[] parts) => File.ReadAllText(Path.Combine(new[] { root }.Concat(parts).ToArray()));

    [TestCase]
    public void TheCoopPrimitivesAreOnEverySurfaceAndBothTitles()
    {
        string? root = GodotModScripts.RepoRoot();
        if (root == null)
        {
            return;
        }

        string header = Read(root, "Fable2", "src", "vfs", "include", "core", "refii_mod.h");
        string requests = Read(root, "src", "runtime", "include", "core", "refii_mod_requests.h");
        foreach (string declared in new[]
                 {
                     "extern \"C\" uint32_t refii_mod_partner(uint8_t* base, uint32_t* out_flags);",
                     "extern \"C\" int32_t refii_mod_can_travel(int32_t player);",
                     "extern \"C\" int32_t refii_mod_can_select_quest(int32_t player);",
                 })
        {
            AssertThat(header.Contains(declared, StringComparison.Ordinal)).OverrideFailureMessage("refii_mod.h lacks " + declared).IsTrue();
        }

        AssertThat(requests.Contains("extern \"C\" int32_t refii_mod_camera_project(int32_t player, float x, float y, float z, float* out7);", StringComparison.Ordinal)).IsTrue();

        // Fable 2 and Fable 3 define every one (a native mod links on either title).
        string f2 = Read(root, "Fable2", "src", "vfs", "src", "hooks", "mod_api.cpp");
        string f3 = Read(root, "Fable3", "src", "hooks", "src", "mod_api.cpp");
        foreach (string defined in new[] { "uint32_t refii_mod_partner(", "int32_t refii_mod_can_travel(", "int32_t refii_mod_can_select_quest(" })
        {
            AssertThat(f2.Contains("extern \"C\" " + defined, StringComparison.Ordinal)).OverrideFailureMessage("Fable 2 lacks " + defined).IsTrue();
            AssertThat(f3.Contains("extern \"C\" " + defined, StringComparison.Ordinal)).OverrideFailureMessage("Fable 3 lacks " + defined).IsTrue();
        }

        AssertThat(f3.Contains("extern \"C\" int32_t refii_mod_go_to_partner(", StringComparison.Ordinal)).IsTrue();
        AssertThat(Read(root, "src", "payload", "src", "core", "mod_requests.cpp").Contains("extern \"C\" int32_t refii_mod_camera_project(", StringComparison.Ordinal)).IsTrue();

        // Lua: both titles' _camera_read answer 6 (project); the natives and the F3 chunk state the rest.
        foreach (string natives in new[]
                 {
                     Read(root, "Fable2", "src", "vfs", "src", "hooks", "mod_lua_natives.cpp"),
                     Read(root, "Fable3", "src", "hooks", "src", "mod_lua_hooks.cpp"),
                 })
        {
            AssertThat(natives.Contains("what == 6", StringComparison.Ordinal) && natives.Contains("refii_mod_camera_project(player,", StringComparison.Ordinal)).IsTrue();
        }

        string f2natives = Read(root, "Fable2", "src", "vfs", "src", "hooks", "mod_lua_natives.cpp");
        foreach (string native in new[] { "_partner", "can_travel", "can_select_quest", "_received_card_stated", "_item_rule_stated" })
        {
            AssertThat(Regex.IsMatch(f2natives, "\\{\"" + native + "\", &Native\\w+, 0\\}")).OverrideFailureMessage("Fable 2 native " + native).IsTrue();
        }

        string f3chunk = Refii.Titles.Fable3.Fable3CoreLua.Source;
        foreach (string function in new[] { "function Refii._partner()", "function Refii.can_travel(p)", "function Refii.can_select_quest(p)" })
        {
            AssertThat(f3chunk.Contains(function, StringComparison.Ordinal)).OverrideFailureMessage("Fable 3 lacks " + function).IsTrue();
        }

        string preamble = ModLua.RuntimePreamble(Array.Empty<(string, float)>());
        AssertThat(preamble.Contains("function Refii.partner()", StringComparison.Ordinal)).IsTrue();
        AssertThat(preamble.Contains("function Refii.camera_project(p, x, y, z)", StringComparison.Ordinal)).IsTrue();

        // Godot: the methods, and coop_state carries what they answer on both titles.
        foreach (string method in new[] { "camera_project", "partner", "can_travel", "can_select_quest", "pad_device", "keyboard_player", "input_player" })
        {
            AssertThat(typeof(RefiiHost).GetMethods().Any(m => m.Name == method)).OverrideFailureMessage("RefiiHost." + method).IsTrue();
        }

        string commands = Read(root, "Fable2", "src", "vfs", "src", "hooks", "mod_commands.cpp");
        foreach (string field in new[] { "partner=%u", "partner_flags=%u", "travel=%d", "quest=%d" })
        {
            AssertThat(commands.Contains(field, StringComparison.Ordinal)).OverrideFailureMessage("coop_state " + field).IsTrue();
        }

        foreach (string field in new[] { "\"partner\", partner or 0", "\"partner_flags\", flags or 0", "\"travel\", 3", "\"quest\", 3" })
        {
            AssertThat(f3chunk.Contains(field, StringComparison.Ordinal)).OverrideFailureMessage("Fable 3 coop_state " + field).IsTrue();
        }

        // The events: catalog, the bus's name table and its Lua fields; Fable 3's typed table too.
        string bus = Read(root, "Fable2", "src", "vfs", "src", "hooks", "mod_events.cpp");
        foreach ((string name, int kind) in new[] { ("partner_changed", 169), ("item_rule", 170), ("received_card", 171) })
        {
            AssertThat(ModApi.Find(name)?.Kind).IsEqual(kind);
            AssertThat(bus.Contains("{\"" + name + "\", " + kind + "}", StringComparison.Ordinal)).IsTrue();
            AssertThat(f3.Contains("case REFII_EVENT_" + name.ToUpperInvariant() + ":", StringComparison.Ordinal)).IsTrue();
            AssertThat(RefiiHost.SignalNames.Contains(name)).IsTrue();
        }
    }

    /// <summary>The host-only rules are player one's, and one rule answers every surface (joiner_world_rule.h).</summary>
    [TestCase]
    public void OnlyPlayerOneTravelsAndChoosesTheQuest()
    {
        string? root = GodotModScripts.RepoRoot();
        if (root == null)
        {
            return;
        }

        string rule = Read(root, "Fable2", "src", "vfs", "include", "core", "joiner_world_rule.h");
        AssertThat(rule.Contains("constexpr bool PlayerMayTravel(int32_t player) { return player == 1; }", StringComparison.Ordinal)).IsTrue();
        AssertThat(rule.Contains("constexpr bool PlayerMaySelectQuest(int32_t player) { return player == 1; }", StringComparison.Ordinal)).IsTrue();
        string api = Read(root, "Fable2", "src", "vfs", "src", "hooks", "mod_api.cpp");
        AssertThat(api.Contains("refii::coop::PlayerMayTravel(player)", StringComparison.Ordinal)).IsTrue();
        AssertThat(api.Contains("refii::coop::PlayerMaySelectQuest(player)", StringComparison.Ordinal)).IsTrue();
    }
}
