namespace Refii.Tests.Modding;

using System.Collections.Generic;
using System.IO;
using System.Linq;
using GdUnit4;
using Refii.Mods;
using static GdUnit4.Assertions;

/// <summary>
/// The core's own <c>Refii._</c> names (ModValidate.CoreNameIssues): a mod's Lua or Godot script that calls
/// or assigns one is warned, once per name and use; comments and the public calls are not; no bundled mod
/// uses one.
/// </summary>
[TestSuite]
public class ModValidateCoreNamesTests
{
    [TestCase]
    public void ACallAndAnAssignmentOfACoreNameAreWarned()
    {
        const string lua = """
            -- Refii._fire in a comment is not a use
            --[[ nor Refii._two_is_hero() in a long comment ]]
            local hero = Refii._two_is_hero()
            if Refii._two_is_hero() then Refii.notice("t", "x", 3, 2) end
            Refii._fire = function() end
            if Refii["_menu_rows"] == nil then end
            Refii.player_set(1, "m.k", 1)
            """;
        IReadOnlyList<ModIssue> issues = ModValidate.CoreNameIssues("mod/init.lua", () => lua);
        AssertThat(string.Join(" | ", issues.Select(i => i.Pointer + (i.Message.StartsWith("assigns") ? "=" : string.Empty))))
            .IsEqual("Refii._two_is_hero | Refii._fire= | Refii._menu_rows");
        AssertThat(issues.All(i => !i.Error && i.Path == "mod/init.lua")).IsTrue();
    }

    [TestCase]
    public void AGodotScriptsLuaTextIsCheckedAndOtherFilesAreNot()
    {
        IReadOnlyList<ModIssue> gd = ModValidate.CoreNameIssues("godot/thing.gd",
            () => "# Refii._x in a comment\nfunc f():\n\thost.run_lua(\"Refii._received_card_owner(1)\")\n");
        AssertThat(gd.Count).IsEqual(1);
        AssertThat(gd[0].Pointer).IsEqual("Refii._received_card_owner");
        AssertThat(ModValidate.CoreNameIssues("ui/hud.json", () => "Refii._x()").Count).IsEqual(0);
        AssertThat(ModValidate.CoreNameIssues("mod/init.lua", null).Count).IsEqual(0);
    }

    [TestCase]
    public void NoBundledModUsesACoreName()
    {
        string? root = GodotModScripts.RepoRoot();
        if (root == null)
        {
            return;
        }

        var found = new List<string>();
        foreach (string title in new[] { "Fable2", "Fable3" })
        {
            string mods = Path.Combine(root, title, "mods-src");
            if (!Directory.Exists(mods))
            {
                continue;
            }

            foreach (string folder in Directory.EnumerateDirectories(mods))
            {
                foreach (string file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
                {
                    string relative = Path.GetRelativePath(folder, file);
                    foreach (ModIssue issue in ModValidate.CoreNameIssues(relative, () => File.ReadAllText(file)))
                    {
                        found.Add($"{title}/{Path.GetFileName(folder)}/{issue.Path}: {issue.Pointer}");
                    }
                }
            }
        }

        AssertThat(found.Count == 0).OverrideFailureMessage("bundled mods use the core's own names: " + string.Join(", ", found)).IsTrue();
    }
}
