namespace Refii.Tests.Ui;

using System;
using System.IO;
using GdUnit4;
using Refii.Mods;
using Refii.Ui;
using static GdUnit4.Assertions;

/// <summary>
/// A mod's HUD pieces stand down while their player is in a full or interactive cutscene (MA11b): its copies of a
/// shipped widget and its own pieces, in the one HUD view every title and seat draws through, from the cutscene
/// statement the host hears with or without a mod script. The look-at camera scope keeps them. No Godot runtime
/// object is made.
/// </summary>
[TestSuite]
public class HudCutsceneTests
{
    [TestCase]
    public void FullAndInteractiveCutscenesTakeTheModPiecesDown()
    {
        AssertThat(Engine_HudCutscene.HidesFor(0)).IsFalse();
        AssertThat(Engine_HudCutscene.HidesFor(ModApi.CutsceneFull)).IsTrue();
        AssertThat(Engine_HudCutscene.HidesFor(ModApi.CutsceneInteractive)).IsTrue();
        AssertThat(Engine_HudCutscene.HidesFor(ModApi.CutsceneLookAt)).IsFalse();
        AssertThat(Engine_HudCutscene.HidesFor(ModApi.CutsceneAll)).IsTrue();

        // The kinds the statement carries: a full cutscene's bit is every player's.
        var cutscene = new ModCutscene();
        cutscene.Stated(0, ModApi.CutsceneFull);
        AssertThat(Engine_HudCutscene.HidesFor(cutscene.Kinds(1)) && Engine_HudCutscene.HidesFor(cutscene.Kinds(2))).IsTrue();
        cutscene.Stated(0, 0);
        cutscene.Stated(2, ModApi.CutsceneInteractive);
        AssertThat(Engine_HudCutscene.HidesFor(cutscene.Kinds(1))).IsFalse();
        AssertThat(Engine_HudCutscene.HidesFor(cutscene.Kinds(2))).IsTrue();
    }

    [TestCase]
    public void TheHudViewStandsDownCopiesAndPiecesAndTheHostAlwaysHearsTheStatement()
    {
        if (Refii.Tests.Modding.GodotModScripts.RepoRoot() is not { } root)
        {
            return;
        }

        string view = File.ReadAllText(Path.Combine(root, "Godot", "src", "Engine", "ui", "Engine_HudView.cs"));
        AssertThat(view).Contains("bool modsDown = Engine_HudCutscene.HidesMods(ForPlayerTwo ? 2 : 1);");
        AssertThat(view).Contains("_modPieces.Visible = !modsDown;");
        AssertThat(view).Contains("if (built.Origin is not null &&");
        string host = File.ReadAllText(Path.Combine(root, "Godot", "src", "Engine", "mods", "Engine_RefiiHost.cs"));
        int own = host.IndexOf("ModEventMask own =", StringComparison.Ordinal);
        int scripts = host.IndexOf("if (ScriptsRoot is null", own, StringComparison.Ordinal);
        AssertThat(own > 0 && scripts > own).IsTrue();
        AssertThat(host[own..scripts]).Contains("own = own.With(CutsceneKind);");
    }
}
