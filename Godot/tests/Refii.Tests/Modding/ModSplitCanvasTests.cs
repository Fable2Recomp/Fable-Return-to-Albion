namespace Refii.Tests.Modding;

using System;
using System.IO;
using GdUnit4;
using static GdUnit4.Assertions;

/// <summary>
/// The bundled mods that draw their own canvas place it per player's drawn view (camera_view, camera_project),
/// never by the window's camera, and a screen opened for one player reads only that player's input
/// (input_player). Read from the scripts.
/// </summary>
[TestSuite]
public class ModSplitCanvasTests
{
    private static string Script(string root, string mod) =>
        File.ReadAllText(Path.Combine(GodotModScripts.ModFolder(root, mod), "godot", mod + ".gd"));

    [TestCase]
    public void EachCanvasStandsInItsPlayersView()
    {
        string? root = GodotModScripts.RepoRoot();
        if (root == null)
        {
            return;
        }

        string satchel = Script(root, "satchel");
        AssertThat(satchel.Contains("if host.input_player(event) != player:", StringComparison.Ordinal)).IsTrue();
        AssertThat(satchel.Contains("var view: Rect2 = host.camera_view(player)", StringComparison.Ordinal)).IsTrue();
        AssertThat(satchel.Contains("var view := canvas.size", StringComparison.Ordinal)).IsTrue();
        AssertThat(satchel.Contains("hit.rect.has_point(_local(event.position))", StringComparison.Ordinal)).IsTrue();

        string skate = Script(root, "skate");
        AssertThat(skate.Contains("var view: Rect2 = host.camera_view(player)", StringComparison.Ordinal)).IsTrue();
        AssertThat(skate.Contains("canvas.anchor_right = view.end.x", StringComparison.Ordinal)).IsTrue();

        string portal = Script(root, "portal_gun");
        AssertThat(portal.Contains("var seen: Dictionary = host.camera_project(player, _to_guest(point))", StringComparison.Ordinal)).IsTrue();
        AssertThat(portal.Contains("is_on_screen()", StringComparison.Ordinal)).OverrideFailureMessage("portal_gun tests the window's camera").IsFalse();
        AssertThat(portal.Contains("var at := view.get_center()", StringComparison.Ordinal)).IsTrue();

        // The couch map: one, at the window's bottom centre, numbered arrows, hidden under a shared screen's wheel;
        // stacked halves by their smaller side; no outer-column placement left.
        string minimap = Script(root, "minimap");
        AssertThat(minimap.Contains("wanted = Vector2(view.position.x + view.size.x * 0.5, view.position.y + y * h)", StringComparison.Ordinal)).IsTrue();
        AssertThat(minimap.Contains("PLAYER_COLOURS[1], \"2\")", StringComparison.Ordinal)).IsTrue();
        AssertThat(minimap.Contains("if _couch() and not _side_by_side() and (wheel_open[0] or wheel_open[1]):", StringComparison.Ordinal)).IsTrue();
        AssertThat(minimap.Contains("SPLIT_BELOW", StringComparison.Ordinal)).IsFalse();

        // Skate's score and panel mirror in the right half; its claims stand only in play.
        AssertThat(skate.Contains("mirrored = view.size.y >= 0.99 and view.position.x > 0.0", StringComparison.Ordinal)).IsTrue();
        string skateLua = File.ReadAllText(Path.Combine(GodotModScripts.ModFolder(root, "skate"), "mod", "init.lua"));
        AssertThat(skateLua.Contains("local wanted = S.On and Refii.in_play(p)", StringComparison.Ordinal)).IsTrue();
        AssertThat(skateLua.Contains("Refii.input_claim(S.Player,", StringComparison.Ordinal)).OverrideFailureMessage("a skate claim outside sync_claims").IsFalse();

        // The satchel's card stays inside the opener's view.
        AssertThat(satchel.Contains("var width := minf(card_w * unit, view.x - 2.0 * margin)", StringComparison.Ordinal)).IsTrue();

        foreach (string mod in new[] { "minimap", "satchel", "skate" })
        {
            AssertThat(Script(root, mod).Contains("get_camera_3d()", StringComparison.Ordinal)).OverrideFailureMessage(mod + " reads the window's camera").IsFalse();
        }

        // An online joiner's window is player two's view (the camera reads every mod above takes by player).
        string split = File.ReadAllText(Path.Combine(root, "Godot", "src", "game", "GameSplitView.cs"));
        AssertThat(split.Contains("int own = Engine_TitleGame.Active.OnlineClient ? 2 : 1;", StringComparison.Ordinal)).IsTrue();

        // An online joiner's pad 0, keyboard and touch are ITS player's (two): actions, claims, presses, sticks and the
        // wheel's choices; a scripted debug press reaches an unfocused window.
        string input = File.ReadAllText(Path.Combine(root, "Godot", "src", "Engine", "mods", "Engine_ModInput.cs"));
        AssertThat(input.Contains("public static int PadPlayer(int player) => player == 1 && Refii.Core.Engine_TitleGame.Active.OnlineClient ? 2 : player;", StringComparison.Ordinal)).IsTrue();
        AssertThat(input.Contains("Post(action, local, keys || pad1 || screen || _fired.Remove((action.Name, local)));", StringComparison.Ordinal)).IsTrue();
        AssertThat(input.Contains("int joypad1 = devices || Refii.Game.GameDebugJoypad.Scripted(seat0) ? seat0 : -1;", StringComparison.Ordinal)).IsTrue();
        AssertThat(input.Split("player = PadPlayer(player);").Length - 1).IsEqual(2);
        string sticks = File.ReadAllText(Path.Combine(root, "Godot", "src", "Engine", "mods", "Engine_ModInputSticks.cs"));
        AssertThat(sticks.Contains("player = ModInput.PadPlayer(player);", StringComparison.Ordinal)).IsTrue();

        string guide = File.ReadAllText(Path.Combine(root, "Godot", "docs", "modding", "ui-and-hud.md"));
        AssertThat(guide.Contains("## Drawing your own canvas on split screen", StringComparison.Ordinal)).IsTrue();
    }
}
