namespace Refii.Tests.Titles;

using GdUnit4;
using Refii.Titles.Fable2;
using Refii.Ui;
using static GdUnit4.Assertions;

/// <summary>Go to Partner on the mod wheel: when it stands, whose hero it moves, what a refusal says.</summary>
[TestSuite]
public class PartnerPortRuleTests
{
    [TestCase]
    public void ItStandsOnlyInTheGameWithAPartner()
    {
        AssertThat(PartnerPortRule.Shown(inGame: true, localCoop: true, peerStanding: false)).IsTrue();
        AssertThat(PartnerPortRule.Shown(inGame: true, localCoop: false, peerStanding: true)).IsTrue();
        AssertThat(PartnerPortRule.Shown(inGame: true, localCoop: false, peerStanding: false)).IsFalse();
        AssertThat(PartnerPortRule.Shown(inGame: false, localCoop: true, peerStanding: true)).IsFalse();
    }

    [TestCase]
    public void EachSeatMovesItsOwnPlayer()
    {
        // Local co-op and an online host: the first seat is player one, player two's pad is player two.
        AssertThat(PartnerPortRule.Mover(1, joiner: false)).IsEqual(1);
        AssertThat(PartnerPortRule.Mover(2, joiner: false)).IsEqual(2);
        // An online joiner's own seat is player two: it never moves the host's hero.
        AssertThat(PartnerPortRule.Mover(1, joiner: true)).IsEqual(2);
    }

    [TestCase]
    public void PlayerTwosBackNeverReachesTheGuest()
    {
        // Local player two's own pad: always the wheel's (as before PP2).
        AssertThat(PartnerPortRule.BackIsTheWheels(pad: 1, playerTwoPad: 1, client: false, inGame: true)).IsTrue();
        AssertThat(PartnerPortRule.BackIsTheWheels(pad: 2, playerTwoPad: 2, client: false, inGame: false)).IsTrue();
        // An online joiner's pad 0 is player two's in play — the B12 teleport on Back alone.
        AssertThat(PartnerPortRule.BackIsTheWheels(pad: 0, playerTwoPad: -1, client: true, inGame: true)).IsTrue();
        AssertThat(PartnerPortRule.BackIsTheWheels(pad: 0, playerTwoPad: -1, client: true, inGame: false)).IsFalse();
        // Player one's pad, alone, in local co-op or hosting: untouched.
        AssertThat(PartnerPortRule.BackIsTheWheels(pad: 0, playerTwoPad: -1, client: false, inGame: true)).IsFalse();
        AssertThat(PartnerPortRule.BackIsTheWheels(pad: 0, playerTwoPad: 1, client: false, inGame: true)).IsFalse();
        // No player two pad stated: no other pad is withheld.
        AssertThat(PartnerPortRule.BackIsTheWheels(pad: 1, playerTwoPad: -1, client: false, inGame: true)).IsFalse();
    }

    [TestCase]
    public void TheKeyChoosesOnItsPressWhileTheEntryStands()
    {
        AssertThat(PartnerPortRule.KeyChooses(held: true, wasHeld: false, available: true)).IsTrue();
        AssertThat(PartnerPortRule.KeyChooses(held: true, wasHeld: true, available: true)).IsFalse();
        AssertThat(PartnerPortRule.KeyChooses(held: false, wasHeld: true, available: true)).IsFalse();
        AssertThat(PartnerPortRule.KeyChooses(held: true, wasHeld: false, available: false)).IsFalse();
    }

    /// <summary>
    /// The keyboard reaches Go to Partner as it reaches Photo Mode: its own key in play (photo mode's F11, ours P),
    /// and on a mods' wheel standing under the keyboard the interact key presses A, the wheel's choose.
    /// </summary>
    [TestCase]
    public void TheKeyboardHasItsOwnKeyAndTheWheelsSelect()
    {
        Refii.Game.GameInput.KeyAction? partner = null;
        foreach (Refii.Game.GameInput.KeyAction action in Refii.Game.GameInput.DefaultKeyActions)
        {
            if (action.Name == "go_to_partner")
            {
                partner = action;
            }
            else
            {
                foreach (string key in action.Defaults.Split(','))
                {
                    AssertThat(key.Trim()).OverrideFailureMessage($"{action.Name} also defaults to P").IsNotEqual("P");
                }
            }

            if (action.Name == "interact")
            {
                AssertThat(action.Press).IsEqual(Refii.Game.GameInput.KeyPress.A);
            }
        }

        AssertThat(partner.HasValue).IsTrue();
        Refii.Game.GameInput.KeyAction found = partner.GetValueOrDefault();
        AssertThat(found.Defaults).IsEqual("P");
        AssertThat(found.Press).IsEqual(Refii.Game.GameInput.KeyPress.None);
        AssertThat(found.When).IsEqual(Refii.Game.GameInput.KeyContext.Play);

        string? root = Refii.Tests.Modding.GodotModScripts.RepoRoot();
        if (root == null)
        {
            return;
        }

        foreach (string input in System.IO.Directory.EnumerateFiles(System.IO.Path.Combine(root, "Fable2", "mods-src"), "input.json", System.IO.SearchOption.AllDirectories))
        {
            AssertThat(System.Text.RegularExpressions.Regex.IsMatch(System.IO.File.ReadAllText(input), "\"keys\":\\s*\\[[^\\]]*\"P\""))
                .OverrideFailureMessage($"{input} binds P").IsFalse();
        }

        string ui = System.IO.File.ReadAllText(System.IO.Path.Combine(root, "Godot", "src", "Titles", "Fable2", "game", "GameUi.cs"));
        AssertThat(ui).Contains("Refii.Mods.ModWheel.Choose(_wheelSector);");
        string input2 = System.IO.File.ReadAllText(System.IO.Path.Combine(root, "Godot", "src", "Titles", "Fable2", "game", "Fable2Input.cs"));
        AssertThat(input2).Contains("GamePartnerPort.FollowKey(GoToPartnerKeyHeld, Instance.WorldHasInput);");
    }

    /// <summary>
    /// THE HYBRID CHOOSE. A wheel opened from the pad stays open when the keyboard and mouse are taken up, and
    /// the keyboard's Select (interact, pad A) chooses through the same call as the click: Photo Mode's wedge and
    /// Go to Partner's alike, for the player whose wheel it is.
    /// </summary>
    [TestCase]
    public void TheKeyboardsSelectChoosesOnAWheelThePadOpened()
    {
        bool savedKeys = Engine_UiInputMode.KeyboardMouse, savedTouch = Engine_UiInputMode.Touch;
        Refii.Mods.ModWheel.Fixed? top = Refii.Mods.ModWheel.Top;
        int photo = 0, partner = 0;
        try
        {
            Refii.Mods.ModWheel.SetTop(new Refii.Mods.ModWheel.Fixed("Photo Mode", string.Empty, () => photo++));
            Refii.Mods.ModWheel.SetCore(GamePartnerPort.WheelSector, new Refii.Mods.ModWheel.Fixed("{REFII_F2_GO_TO_PARTNER}", string.Empty, () => partner = -1)
            {
                Shown = _ => true,
                ChooseFor = player => partner = player,
            });
            foreach ((int sector, System.Func<int> chosen) in new (int, System.Func<int>)[]
            {
                (GamePartnerPort.WheelSector, () => partner), (Refii.Mods.ModWheel.TopSector, () => photo),
            })
            {
                Refii.Mods.ModWheel.Close(1);
                Engine_UiInputMode.KeyboardMouse = false;                         // the pad opens it
                AssertThat(Refii.Mods.ModWheel.Follow(1, back: true, inWorld: true, out bool held)).IsTrue();
                AssertThat(held).IsTrue();
                AssertThat(Refii.Mods.ModWheel.Follow(1, back: false, inWorld: true, out _)).IsTrue();
                Engine_UiInputMode.KeyboardMouse = true;                          // the mouse moves: keycaps
                AssertThat(Refii.Mods.ModWheel.Follow(1, back: false, inWorld: true, out bool still)).IsTrue();
                AssertThat(still).IsTrue();                                       // a device switch never closes it
                Refii.Mods.ModWheel.Choose(1, sector);                            // E (A) or the click
                AssertThat(chosen()).IsEqual(1);
                AssertThat(Refii.Mods.ModWheel.IsOpen(1)).IsFalse();
            }
        }
        finally
        {
            Refii.Mods.ModWheel.SetCore(GamePartnerPort.WheelSector, null);
            Refii.Mods.ModWheel.SetTop(top);
            Refii.Mods.ModWheel.Close(1);
            Engine_UiInputMode.KeyboardMouse = savedKeys;
            if (savedTouch) Engine_UiInputMode.Touch = true;
        }

        string? root = Refii.Tests.Modding.GodotModScripts.RepoRoot();
        if (root == null)
        {
            return;
        }

        // The chain in source: E is interact, interact presses A (TheKeyboardHasItsOwnKeyAndTheWheelsSelect); the
        // keyboard joins pad 0 only under the focus gate; pad 0's A edge is MenuAcceptPressed; on the mods' wheel
        // both the A edge and the click are ModWheel.Choose of the pointed sector.
        string Read(params string[] parts) => System.IO.File.ReadAllText(System.IO.Path.Combine(root, System.IO.Path.Combine(parts)));
        string input = Read("Godot", "src", "game", "GameInput.cs");
        AssertThat(input).Contains("KeyboardLive = devices || GameDebugServer.KeyboardScripted;");
        AssertThat(input).Contains("KeyboardMouseState(ref own);");
        AssertThat(Read("Godot", "src", "game", "GameInput.KeyboardMouse.cs")).Contains("GoToPartnerKeyHeld => KeyboardLive && Down(\"go_to_partner\")");
        AssertThat(Read("Godot", "src", "Titles", "Fable2", "game", "Fable2Input.cs")).Contains("MenuAcceptPressed = a && !_acceptWasDown;");
        string wheel = Read("Godot", "src", "Titles", "Fable2", "game", "GameUi.ModWheel.cs");
        AssertThat(wheel).Contains("if (Fable2Input.MenuAcceptPressed)\n\t\t{\n\t\t\tModWheel.Choose(_wheelSector);");
        AssertThat(Read("Godot", "src", "Titles", "Fable2", "game", "GameUi.cs")).Contains("Refii.Mods.ModWheel.Choose(_wheelSector);");
    }

    [TestCase]
    public void ARefusalSaysWhy()
    {
        AssertThat(PartnerPortRule.RefusalKey(PartnerPortRule.Moving)).IsNull();
        AssertThat(PartnerPortRule.RefusalKey(PartnerPortRule.Absent)).IsEqual("REFII_F2_PARTNER_NOT_HERE");
        foreach (int outcome in new[] { PartnerPortRule.Refused, PartnerPortRule.NotHere, PartnerPortRule.Cutscene })
        {
            AssertThat(PartnerPortRule.RefusalKey(outcome)).IsEqual("REFII_F2_PARTNER_NOT_NOW");
        }
    }

    [TestCase]
    public void TheOutcomesAreTheHeadersAndTheCatalogs()
    {
        foreach ((string name, int value) in new[]
        {
            ("PARTNER_MOVING", PartnerPortRule.Moving), ("PARTNER_REFUSED", PartnerPortRule.Refused),
            ("PARTNER_ABSENT", PartnerPortRule.Absent), ("PARTNER_NOT_HERE", PartnerPortRule.NotHere),
            ("PARTNER_CUTSCENE", PartnerPortRule.Cutscene),
        })
        {
            AssertThat(System.Linq.Enumerable.Contains(Refii.Mods.ModApi.Constants, (name, value))).IsTrue();
        }

        foreach (string key in new[] { "REFII_F2_GO_TO_PARTNER", "REFII_F2_PARTNER_NOT_HERE", "REFII_F2_PARTNER_NOT_NOW" })
        {
            AssertThat(Refii.Text.Engine_OwnWords.Fable2.Has(key)).IsTrue();
            foreach (string culture in Refii.Text.Engine_OwnWords.Cultures)
            {
                AssertThat(string.IsNullOrEmpty(Refii.Text.Engine_OwnWords.Fable2.Get(key, culture))).IsFalse();
            }
        }
    }
}
