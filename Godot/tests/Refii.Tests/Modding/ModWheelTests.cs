namespace Refii.Tests.Modding;

using System.IO;
using System.Linq;
using GdUnit4;
using Refii.Mods;
using static GdUnit4.Assertions;

/// <summary>The controller's mod wheel: each mod's entry takes the next wedge, and the south wedge stays Close.</summary>
[TestSuite]
public class ModWheelTests
{
    private static string Read(string root, string mod, params string[] parts)
    {
        string path = GodotModScripts.ModFolder(root, mod);
        foreach (string part in parts) path = Path.Combine(path, part);
        return File.ReadAllText(path);
    }

    [TestCase]
    public void EntriesFillTheWedgesInOrder()
    {
        AssertThat(ModWheel.EntryAt(0, 1, 3)).IsEqual(0);
        AssertThat(ModWheel.EntryAt(0, 3, 3)).IsEqual(2);
        AssertThat(ModWheel.EntryAt(0, 4, 3)).IsEqual(-1);
    }

    [TestCase]
    public void TheCloseAndDogWedgesAreNeverEntries()
    {
        AssertThat(ModWheel.EntryAt(0, ModWheel.CloseSector, 20)).IsEqual(-1);
        AssertThat(ModWheel.EntryAt(0, 0, 20)).IsEqual(-1);
        AssertThat(ModWheel.EntryAt(0, -1, 20)).IsEqual(-1);
    }

    [TestCase]
    public void ASeventhEntryGoesOnASecondPage()
    {
        AssertThat(ModWheel.PageCount(0)).IsEqual(1);
        AssertThat(ModWheel.PageCount(ModWheel.Slots)).IsEqual(1);
        AssertThat(ModWheel.PageCount(ModWheel.Slots + 1)).IsEqual(2);
        AssertThat(ModWheel.EntryAt(1, 1, ModWheel.Slots + 1)).IsEqual(ModWheel.Slots);
        AssertThat(ModWheel.EntryAt(1, 2, ModWheel.Slots + 1)).IsEqual(-1);
    }

    [TestCase]
    public void TheTopWedgeIsTheCoresAndTheModsRunOnPastIt()
    {
        AssertThat(ModWheel.TopSector).IsEqual(3);
        AssertThat(ModWheel.EntryAt(0, ModWheel.TopSector, 20, topTaken: true)).IsEqual(-1);
        AssertThat(ModWheel.EntryAt(0, 1, 20, topTaken: true)).IsEqual(0);
        AssertThat(ModWheel.EntryAt(0, 2, 20, topTaken: true)).IsEqual(1);
        AssertThat(ModWheel.EntryAt(0, 4, 20, topTaken: true)).IsEqual(2);
        AssertThat(ModWheel.EntryAt(0, 6, 20, topTaken: true)).IsEqual(4);
        AssertThat(ModWheel.EntryAt(1, 1, 20, topTaken: true)).IsEqual(5);
        AssertThat(ModWheel.EntryAt(0, ModWheel.CloseSector, 20, topTaken: true)).IsEqual(-1);
    }

    [TestCase]
    public void EachPlayerHasTheirOwnWheel()
    {
        ModWheel.Fixed? before = ModWheel.Top;
        int chosen = 0;
        try
        {
            ModWheel.SetTop(new ModWheel.Fixed("Photo Mode", string.Empty, () => chosen++));
            ModWheel.Close(1);
            ModWheel.Close(2);

            AssertThat(ModWheel.Follow(2, back: true, inWorld: true, out bool held)).IsTrue();
            AssertThat(held).IsTrue();
            AssertThat(ModWheel.IsOpen(2)).IsTrue();
            AssertThat(ModWheel.IsOpen(1)).IsFalse();
            AssertThat(ModWheel.OpenPlayer).IsEqual(2);

            ModWheel.Choose(2, ModWheel.TopSector);
            AssertThat(chosen).IsEqual(1);
            AssertThat(ModWheel.IsOpen(2)).IsFalse();
            AssertThat(ModWheel.OpenPlayer).IsEqual(0);

            AssertThat(ModWheel.Follow(2, back: false, inWorld: true, out _)).IsFalse();
        }
        finally
        {
            ModWheel.Close(2);
            ModWheel.SetTop(before);
        }
    }

    [TestCase]
    public void TheCoresWedgesAreSkippedAndTheModsRunOnPastThem()
    {
        uint core = (1u << ModWheel.TopSector) | (1u << 4);
        AssertThat(ModWheel.FreeSlots(core)).IsEqual(ModWheel.Slots - 2);
        AssertThat(ModWheel.EntryAt(0, 1, 20, core)).IsEqual(0);
        AssertThat(ModWheel.EntryAt(0, 2, 20, core)).IsEqual(1);
        AssertThat(ModWheel.EntryAt(0, ModWheel.TopSector, 20, core)).IsEqual(-1);
        AssertThat(ModWheel.EntryAt(0, 4, 20, core)).IsEqual(-1);
        AssertThat(ModWheel.EntryAt(0, 5, 20, core)).IsEqual(2);
        AssertThat(ModWheel.EntryAt(0, 6, 20, core)).IsEqual(3);
        AssertThat(ModWheel.EntryAt(1, 1, 20, core)).IsEqual(4);
        AssertThat(ModWheel.PageCount(4, core)).IsEqual(1);
        AssertThat(ModWheel.PageCount(5, core)).IsEqual(2);
        // The top alone is the old rule, word for word.
        for (int sector = 0; sector <= ModWheel.CloseSector; ++sector)
        {
            AssertThat(ModWheel.EntryAt(1, sector, 20, 1u << ModWheel.TopSector))
                .IsEqual(ModWheel.EntryAt(1, sector, 20, topTaken: true));
        }
    }

    [TestCase]
    public void ACoreWedgeStandsOnlyForThePlayersItIsShownTo()
    {
        ModWheel.Fixed? before = ModWheel.Top;
        int chosenBy = 0;
        try
        {
            ModWheel.SetTop(new ModWheel.Fixed("Photo Mode", string.Empty, () => { }));
            ModWheel.SetCore(4, new ModWheel.Fixed("Partner", string.Empty, () => chosenBy = -1)
            {
                Shown = player => player == 2,
                ChooseFor = player => chosenBy = player,
            });
            AssertThat(ModWheel.CoreAt(1, 4)).IsNull();
            AssertThat(ModWheel.CoreAt(2, 4)).IsNotNull();
            AssertThat(ModWheel.CoreMask(1)).IsEqual(1u << ModWheel.TopSector);
            AssertThat(ModWheel.CoreMask(2)).IsEqual((1u << ModWheel.TopSector) | (1u << 4));

            ModWheel.Close(2);
            AssertThat(ModWheel.Follow(2, back: true, inWorld: true, out _)).IsTrue();
            ModWheel.Choose(2, 4);
            AssertThat(chosenBy).IsEqual(2);
            AssertThat(ModWheel.IsOpen(2)).IsFalse();
            AssertThat(ModWheel.Follow(2, back: false, inWorld: true, out _)).IsFalse();
        }
        finally
        {
            ModWheel.SetCore(4, null);
            ModWheel.Close(2);
            ModWheel.SetTop(before);
        }
    }

    [TestCase]
    public void GoToPartnerStandsBesidePhotoModeWithItsIcon()
    {
        string? root = GodotModScripts.RepoRoot();
        if (root == null)
        {
            return;
        }

        string wheel = File.ReadAllText(Path.Combine(root, "Godot", "src", "Titles", "Fable2", "game", "GameUi.ModWheel.cs"));
        AssertThat(wheel).Contains("ModWheel.SetCore(GamePartnerPort.WheelSector, GamePartnerPort.WheelEntry)");
        AssertThat(File.Exists(Path.Combine(root, "Godot", "assets", "ui", "wheel", "go_to_partner.png"))).IsTrue();
        AssertThat(File.Exists(Path.Combine(root, "Godot", "assets", "ui", "wheel", "go_to_partner.png.import"))).IsTrue();
    }

    /// <summary>
    /// Both titles' wheels draw what <see cref="ModWheel.Choose"/> and <see cref="ModWheel.StepPage"/> answer:
    /// each wedge the core's (<see cref="ModWheel.CoreAt"/>) for that player, else the mods' entry by that
    /// player's <see cref="ModWheel.CoreMask"/>. Fable 3's draw once paged by the top wedge alone.
    /// </summary>
    [TestCase]
    public void Fable3DrawsTheWedgesItsPlayersChooseFrom()
    {
        ModWheel.Fixed? before = ModWheel.Top;
        try
        {
            ModWheel.SetTop(null);
            ModWheel.SetCore(4, new ModWheel.Fixed("Partner", string.Empty, () => { }) { Shown = player => player == 2 });
            // The wedges as Fable3BoxesModWheel.DrawModWheel lays them out, for 9 entries on page 1.
            string Drawn(int player)
            {
                uint core = ModWheel.CoreMask(player);
                var wedges = new System.Collections.Generic.List<string>();
                for (int sector = 0; sector < ModWheel.CloseSector; ++sector)
                {
                    wedges.Add(ModWheel.CoreAt(player, sector) is { } entry ? entry.Label : ModWheel.EntryAt(1, sector, 9, core).ToString());
                }

                return string.Join(",", wedges) + "|" + ModWheel.PageCount(9, core);
            }

            AssertThat(Drawn(1)).IsEqual("-1,6,7,8,-1,-1,-1|2");
            AssertThat(Drawn(2)).IsEqual("-1,5,6,7,Partner,8,-1|2");
        }
        finally
        {
            ModWheel.SetCore(4, null);
            ModWheel.SetTop(before);
        }

        string? root = GodotModScripts.RepoRoot();
        if (root == null)
        {
            return;
        }

        string f3 = File.ReadAllText(Path.Combine(root, "Godot", "src", "Titles", "Fable3", "Fable3BoxesModWheel.cs"));
        AssertThat(f3).Contains("uint core = ModWheel.CoreMask(player);");
        AssertThat(f3).Contains("ModWheel.CoreAt(player, sector) is { } fixedEntry");
        AssertThat(f3).Contains("ModWheel.EntryAt(page, sector, entries.Count, core)");
        AssertThat(f3).Contains("ModWheel.PageCount(entries.Count, core)");
        AssertThat(f3).NotContains("TopTaken");
    }

    [TestCase]
    public void WithTheTopTakenAPageHoldsFive()
    {
        AssertThat(ModWheel.FreeSlots(topTaken: true)).IsEqual(ModWheel.Slots - 1);
        AssertThat(ModWheel.PageCount(5, topTaken: true)).IsEqual(1);
        AssertThat(ModWheel.PageCount(6, topTaken: true)).IsEqual(2);
        AssertThat(ModWheel.EntryAt(1, 1, 6, topTaken: true)).IsEqual(5);
        AssertThat(ModWheel.EntryAt(1, 2, 6, topTaken: true)).IsEqual(-1);
    }

    [TestCase]
    public void PhotoModeIsOnTheTopWedgeWithItsIcon()
    {
        string? root = GodotModScripts.RepoRoot();
        if (root == null)
        {
            return;
        }

        string wheel = File.ReadAllText(Path.Combine(root, "Godot", "src", "Titles", "Fable2", "game", "GameUi.ModWheel.cs"));
        AssertThat(wheel).Contains("ModWheel.SetTop(new ModWheel.Fixed(\"{REFII_PHOTO_MODE}\", PhotoModeWheelIcon, GamePhotoMode.RequestOpen)");
        // Player one's alone (D4, 2026-12-05): an online joiner's seat 1 plays player two.
        AssertThat(wheel).Contains("Shown = seat => ModInput.PadPlayer(seat) == 1,");
        AssertThat(File.Exists(Path.Combine(root, "Godot", "assets", "ui", "wheel", "photo_mode.png"))).IsTrue();
    }

    /// <summary>
    /// A top entry offered to player one alone: player two's wheel has no core wedge on top, and the mods' entries
    /// take it there, while player one's keeps it and runs on past it.
    /// </summary>
    [TestCase]
    public void ATopEntryForPlayerOneAloneLeavesPlayerTwosTopToTheMods()
    {
        ModWheel.Fixed? before = ModWheel.Top;
        try
        {
            ModWheel.SetTop(new ModWheel.Fixed("Photo Mode", string.Empty, () => { }) { Shown = seat => seat == 1 });
            AssertThat(ModWheel.CoreAt(1, ModWheel.TopSector)).IsNotNull();
            AssertThat(ModWheel.CoreAt(2, ModWheel.TopSector)).IsNull();
            AssertThat(ModWheel.CoreMask(1) & (1u << ModWheel.TopSector)).IsEqual(1u << ModWheel.TopSector);
            AssertThat(ModWheel.CoreMask(2) & (1u << ModWheel.TopSector)).IsEqual(0u);
            AssertThat(ModWheel.EntryAt(0, ModWheel.TopSector, 6, ModWheel.CoreMask(2))).IsEqual(2);
            AssertThat(ModWheel.EntryAt(0, ModWheel.TopSector, 6, ModWheel.CoreMask(1))).IsEqual(-1);
        }
        finally
        {
            ModWheel.SetTop(before);
        }
    }

    [TestCase]
    public void PagesWrapBothWays()
    {
        AssertThat(ModWheel.Stepped(0, -1, 3)).IsEqual(2);
        AssertThat(ModWheel.Stepped(2, 1, 3)).IsEqual(0);
        AssertThat(ModWheel.Stepped(0, 1, 1)).IsEqual(0);
    }

    /// <summary>The mods' controller shortcuts are wheel entries now, with no button of their own.</summary>
    [TestCase]
    public void TheBundledShortcutsAreOnTheWheel()
    {
        string? root = GodotModScripts.RepoRoot();
        if (root == null)
        {
            return;
        }

        foreach ((string mod, string entry) in new[]
        {
            ("quicksave", "\"wheel\": \"{QUICKSAVE_TOUCH_QUICKSAVE}\""),
            ("quicksave", "\"wheel\": \"{QUICKSAVE_TOUCH_QUICKLOAD}\""),
            ("skate", "\"wheel\": \"{SKATE_TOUCH_TOGGLE}\""),
            ("portal_gun", "\"wheel\": \"{PORTAL_GUN_TOUCH_TOGGLE}\""),
            ("satchel", "\"wheel\": \"{SATCHEL_TOUCH_OPEN}\""),
            ("minimap", "\"wheel\": true"),
        })
        {
            string input = Read(root, mod, "input.json");
            AssertThat(input).Contains(entry);
            AssertThat(input).NotContains("\"chord\": \"LB\"");
        }
    }

    /// <summary>Every entry names a picture its mod really ships.</summary>
    [TestCase]
    public void EveryBundledEntryShipsItsIcon()
    {
        string? root = GodotModScripts.RepoRoot();
        if (root == null)
        {
            return;
        }

        foreach ((string mod, string icon) in new[]
        {
            ("quicksave", "quicksave.png"), ("quicksave", "quickload.png"), ("skate", "skateboard.png"),
            ("minimap", "map.png"), ("portal_gun", "portal.png"), ("satchel", "satchel.png"),
        })
        {
            AssertThat(Read(root, mod, "input.json")).Contains($"\"wheel_icon\": \"art/gui/wheel/{icon}\"");
            AssertThat(File.Exists(Path.Combine(GodotModScripts.ModFolder(root, mod), "art", "gui", "wheel", icon))).IsTrue();
        }
    }

    /// <summary>A wheel entry is a binding: an action with nothing else bound still loads and validates.</summary>
    [TestCase]
    public void AWheelEntryAloneCountsAsABinding()
    {
        string? root = GodotModScripts.RepoRoot();
        if (root == null)
        {
            return;
        }

        string mods = Path.Combine(root, "Godot", "src", "Engine", "mods");
        AssertThat(File.ReadAllText(Path.Combine(mods, "Engine_ModInput.cs"))).Contains("touch is not { Pill.Length: > 0 } && wheel.Length == 0");
        AssertThat(File.ReadAllText(Path.Combine(mods, "Engine_ModValidate.cs"))).Contains("wheel.ValueKind == System.Text.Json.JsonValueKind.True");
    }

    /// <summary>The expression wheel gives Back up to the mods' wheel, and A chooses without the wheel's own select.</summary>
    [TestCase]
    public void BackDrivesTheModWheelInsteadOfHoldingTheExpressionWheel()
    {
        string? root = GodotModScripts.RepoRoot();
        if (root == null)
        {
            return;
        }

        string game = Path.Combine(root, "Godot", "src", "Titles", "Fable2", "game");
        AssertThat(File.ReadAllText(Path.Combine(game, "Fable2Input.cs")))
            .Contains("Refii.Mods.ModWheel.Follow(wheel, Instance.WorldHasInput, out bool held)");
        string ui = File.ReadAllText(Path.Combine(game, "GameUi.cs"));
        AssertThat(ui).Contains("if (modWheel)\n\t\t\t\t{\n\t\t\t\t\tFollowModWheelButtons();");
        AssertThat(ui).Contains("if (clicked && !modWheel)");
    }

    /// <summary>
    /// A wheel entry is offered only to the players it names (<c>"wheel_players"</c>; B33: couch player two and an online
    /// joiner chose Quicksave / Quickload and nothing happened, the mod acting for player one only). The quicksave mod
    /// names player one for both, so player two's wheel (an online joiner's seat 1 too) closes up over them.
    /// </summary>
    [TestCase]
    public void AnEntryIsOfferedOnlyToThePlayersItNames()
    {
        var both = new ModInput.Action("a.b", "a", "b", System.Array.Empty<Godot.Key>(), System.Array.Empty<Godot.JoyButton>(),
            System.Array.Empty<Godot.JoyAxis>(), null, 0) { Wheel = "b" };
        ModInput.Action one = both with { WheelFor = ModInput.WheelPlayers.One };
        ModInput.Action two = both with { WheelFor = ModInput.WheelPlayers.Two };
        AssertThat(both.OnWheelOf(1) && both.OnWheelOf(2)).IsTrue();
        AssertThat(one.OnWheelOf(1)).IsTrue();
        AssertThat(one.OnWheelOf(2)).IsFalse();
        AssertThat(two.OnWheelOf(1)).IsFalse();
        AssertThat(two.OnWheelOf(2)).IsTrue();

        AssertThat(ModInput.WheelPlayersFrom(new[] { 1.0 })).IsEqual(ModInput.WheelPlayers.One);
        AssertThat(ModInput.WheelPlayersFrom(new[] { 2.0 })).IsEqual(ModInput.WheelPlayers.Two);
        AssertThat(ModInput.WheelPlayersFrom(new[] { 1.0, 2.0 })).IsEqual(ModInput.WheelPlayers.Both);
        AssertThat(ModInput.WheelPlayersFrom(System.Array.Empty<double>())).IsEqual(ModInput.WheelPlayers.Both);
        AssertThat(ModInput.WheelPlayersFrom(new[] { 3.0 })).IsEqual(ModInput.WheelPlayers.Both);

        // The mod check reads the field as the loader does.
        System.Collections.Generic.List<ModIssue> good = ModValidate.Validate("input.json",
            "{ \"q\": { \"keys\": [\"F8\"], \"wheel\": true, \"wheel_players\": 1 }, \"r\": { \"wheel\": true, \"wheel_players\": [1, 2] } }").ToList();
        AssertThat(good.Any(i => i.Pointer.Contains("wheel_players", System.StringComparison.Ordinal))).IsFalse();
        System.Collections.Generic.List<ModIssue> bad = ModValidate.Validate("input.json",
            "{ \"q\": { \"wheel\": true, \"wheel_players\": 3 }, \"r\": { \"wheel\": true, \"wheel_players\": [] } }").ToList();
        AssertThat(bad.Any(i => i.Error && i.Pointer == "q.wheel_players")).IsTrue();
        AssertThat(bad.Any(i => i.Error && i.Pointer == "r.wheel_players")).IsTrue();

        if (GodotModScripts.RepoRoot() is not { } root)
        {
            return;
        }

        // The wheel's entries are the seat's player's: what is drawn, chosen and paged (both titles).
        string wheel = File.ReadAllText(Path.Combine(root, "Godot", "src", "Engine", "mods", "Engine_ModWheel.cs"));
        AssertThat(wheel).Contains("int player = ModInput.PadPlayer(seat == 2 ? 2 : 1);");
        AssertThat(wheel).Contains("action.Wheel.Length != 0 && action.OnWheelOf(player)");
        AssertThat(wheel.Contains("Entries()", System.StringComparison.Ordinal)).IsFalse();
        foreach (string drawn in new[]
                 {
                     Path.Combine(root, "Godot", "src", "Titles", "Fable2", "game", "GameUi.ModWheel.cs"),
                     Path.Combine(root, "Godot", "src", "Titles", "Fable3", "Fable3BoxesModWheel.cs"),
                 })
        {
            string text = File.ReadAllText(drawn);
            AssertThat(text.Contains("ModWheel.Entries()", System.StringComparison.Ordinal)).IsFalse();
            AssertThat(text).Contains("ModWheel.Entries(player)");
        }

        string input = Read(root, "quicksave", "input.json");
        AssertThat(System.Text.RegularExpressions.Regex.Matches(input, "\"wheel_players\": 1").Count).IsEqual(2);
        // Player two's keys and pills are told it is player one's, on their own screen; player one in co-op is told it
        // works alone only.
        string quicksave = Read(root, "quicksave", "godot", "quicksave.gd");
        AssertThat(quicksave).Contains("_notice(\"QUICKSAVE_SAVE_PLAYER_ONE_ONLY\", [], from)");
        AssertThat(quicksave).Contains("_notice(\"QUICKSAVE_LOAD_PLAYER_ONE_ONLY\", [], from)");
        AssertThat(quicksave).Contains("_notice(\"QUICKSAVE_SAVE_ALONE_ONLY\")");
        AssertThat(quicksave).Contains("_notice(\"QUICKSAVE_LOAD_ALONE_ONLY\")");
    }
}
