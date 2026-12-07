namespace Refii.Titles.Fable3;

using Godot;
using Refii.Ui;
using static Refii.Ui.Engine_HudLayout;

/// <summary>
/// Fable 3's `hud.bgf` seat rules for the shared HUD view (<see cref="Engine_HudTitleLayout"/>): whose each
/// widget is, so a split couch screen draws each player's HUD in their own half (<see cref="Engine_HudView.Seat"/>).
/// Fable 3 authors both couch players' widgets in the one file, player one's at the left of the shared screen and
/// player two's at the right — `dpad` / `dpad2`, `MoneyAlert` / `MoneyAlertSecondPlayer`, `FollowerCollection` /
/// `FollowerCollection2` (the cut groups, <see cref="Fable3Hud.Groups"/>).
/// THE SPLIT IS THAT SHARED SCREEN CUT IN TWO:
/// <list type="bullet">
/// <item>the screen's one message and one subtitle line are drawn once, where the shared screen has them
/// (<see cref="OnceForTheWindow"/>);</item>
/// <item>each player's widgets stand in their own half: player two's half draws player one's d-pad and seal
/// counter keyed to player two's copies (<see cref="PlayerTwoSourceId"/>), at the outer (right) edge of a
/// side-by-side half and at the left of a stacked one (<see cref="MirrorsSideBySide"/>), and its own money
/// alert as the file authors it, off the right edge (<see cref="StandsAsAuthored"/>);</item>
/// <item>a half taller than the 16:9 screen keeps each widget by the top or bottom edge it stands by there
/// (<see cref="SeatedPiece"/>).</item>
/// </list>
/// The groups, placements and widgets stay the title's own (<see cref="Fable3Hud"/> states its groups), so
/// nothing here changes a whole-window HUD: every piece is admitted on the whole window, placed as cut.
/// </summary>
public sealed class Fable3HudLayout : Engine_HudTitleLayout
{
    /// <summary>The one instance <see cref="Fable3Title.HudLayout"/> answers.</summary>
    public static readonly Fable3HudLayout Instance = new();

    private Fable3HudLayout()
    {
    }

    /// <summary>
    /// Player one's widget and player two's copy of it, by piece id (`group.{label}.{name}`): player two's half
    /// draws player one's, keyed to the copy.
    /// </summary>
    public static readonly (string One, string Two)[] Pairs =
    {
        ("group.Dpad.dpad", "group.Dpad2.dpad2"),
        (SealsOne, "group.FollowerCollection2.FollowerCollection2"),
    };

    /// <summary>
    /// Each player's widget that their own half draws as the file authors it: the money alerts. Each slides in from
    /// its own side of the shared screen (`MoneyAlert…MainPlayer` rests at -800, `MoneyAlertSecondPlayer…SecondPlayer`
    /// at +1450), so player one's drawn for player two would enter player two's half from the seam.
    /// </summary>
    public static readonly (string One, string Two)[] Own =
    {
        (MoneyOne, MoneyTwo),
    };

    /// <summary>Player one's guild seal counter, by piece id.</summary>
    public const string SealsOne = "group.FollowerCollection.FollowerCollection";

    /// <summary>The counters and timers, by piece id.</summary>
    public const string Counters = "group.Counters.CornerBox";

    /// <summary>The quest / info box and the subtitles, by piece id; `slideset.TopBox.TopBoxRefined` is the box's holder.</summary>
    public const string TopBox = "group.QuestBox.TopBox", TopBoxHolder = "slideset.TopBox.TopBoxRefined",
        Subtitles = "group.Subtitles.Subtitles";

    /// <summary>
    /// The widgets of the one shared world each half shows from the same feed: the quest / info box, the
    /// subtitles, the counters and timers and the objective list.
    /// </summary>
    public static readonly string[] Shared =
    {
        TopBox, Subtitles, Counters,
        "group.ObjectiveList.ObjectiveList",
    };

    public override Engine_UiSeats.Seat OwnerOf(Piece piece)
    {
        foreach ((string One, string Two)[] widgets in new[] { Pairs, Own })
        {
            foreach ((string one, string two) in widgets)
            {
                if (piece.Id == two)
                {
                    return Engine_UiSeats.Seat.PlayerTwo;
                }

                if (piece.Id == one)
                {
                    return Engine_UiSeats.Seat.PlayerOne;
                }
            }
        }

        return Engine_UiSeats.Seat.Whole;
    }

    public override bool StandsAsAuthored(Piece piece) => piece.Id == MoneyTwo;

    /// <summary>
    /// THE SCREEN'S ONE MESSAGE AND ONE LINE. The TopBox is one queue for the screen (M = `*(H+0x4C)`), and a post's
    /// player names a MACHINE of a network session, never a couch seat. TU3 sub_824D0CC8 (target in r29): target 2
    /// (`cmpwi cr6,r29,2` 0x824D0E40) is dropped only with the session's bytes +0x1C and +0x1D set
    /// (0x824D0E4C / 0x824D0E58, session = `*(dword_835979F8+0x10)`) in a live game (Lua_Network_IsInLiveGame
    /// 0x824D0E78, `li r3,0` 0x824D0E88); target 1 (`cmpwi cr6,r29,1` 0x824D0E94) only with +0x1C and +0x1E
    /// (0x824D0EA0 / 0x824D0EAC); every other post is pushed onto the one channel table (`lwz r11,0x4C(r25)`
    /// 0x824D0EE0). Disc sub_824B5EE0 (player in r28): player 2 (`cmpwi cr6,r28,2` 0x824B6198) with +0x1C and
    /// +0x1D (0x824B61A8 / 0x824B61B4, session = `*(dword_83556EF8+0x10)`) is queued only on the couch session
    /// (`lwz r11,0x7C(r10)` / `cmpwi cr6,r11,1` 0x824B61D4 / 0x824B61D8), player 1 (0x824B61E0) dropped with
    /// +0x1C and +0x1E (0x824B61F0 / 0x824B61FC); the push follows at 0x824B621C. So on a couch every message is
    /// the one screen's. The subtitles are one box for the HUD (Fable3TextBoxes). Both are drawn once, on the
    /// whole window, where the shared couch screen has them.
    /// </summary>
    public override bool OnceForTheWindow(Piece piece) => piece.Id is TopBox or TopBoxHolder or Subtitles;

    /// <summary>
    /// The shared couch screen has player one's d-pad and seal counter at the left edge and player two's
    /// (`dpad2`, `FollowerCollection2`) at the right: a side-by-side half for player two has them at its right edge.
    /// </summary>
    public override bool MirrorsSideBySide => true;

    /// <summary>
    /// No Fable 3 widget is turned over: each holds icons, counts or text that read one way, so a mirrored half
    /// moves it to the other edge as it is.
    /// </summary>
    public override bool KeepsReadingOrder(Piece piece) => true;

    public override bool SharedOnSplit(Piece piece) =>
        System.Array.IndexOf(Shared, piece.Id) >= 0 || piece.Id is TargetNames or RelationshipBar;

    /// <summary>The looked-at villager's relationship bars (`RelationshipBar`): one widget holding each couch player's bar.</summary>
    public const string RelationshipBar = "group.RelationshipBar.RelationshipBar";

    /// <summary>
    /// The relationship bars by owner. The names widget that shows a name shows its own player's bar of the target
    /// (TU3 sub_82604EF8 / disc sub_825D9FC8): `lbz r11,0x1C(r30)` 0x82605100 / `lbz r11,0x1C(r31)` 0x825DA1D0 — the
    /// player flag its ctor stores (<see cref="TargetNameBoxes"/>) — picks the SlideSet name `RelBar2` (dword_83599B70 /
    /// dword_83558ED0) for player two's widget, else `RelBar1` (dword_83599B6C / dword_83558ECC, FNV-1 of "RelBar1" at
    /// 0x831EB7F0..0x831EB828 / 0x831B8330..0x831B8368), and slides it to 3 `Couch` on the couch session (session
    /// +0x80 == 1, `cmpwi cr6,r10,1` 0x826050E4 / +0x7C `cmpwi cr6,r9,1` 0x825DA1B4; `li r5,3` 0x826050F0 / 0x825DA1C0)
    /// unless the show's last argument is set (the interaction mode's own call, `li r6,1` CInteractionModeMenuNPC_vf1
    /// 0x829A9850), else 2 `Normal` (`li r5,2` 0x826050FC / 0x825DA1CC), through the SlideSet writer (`bl sub_829B4CA0`
    /// 0x82605134 / `bl sub_8218D8A0` 0x825DA204). In `hud.bgf` the components `RelationshipBar1` / `RelationshipBar2`
    /// own those names. A split half shows its own player's bar where the one-player screen has it.
    /// </summary>
    private static readonly (string Element, Engine_UiSeats.Seat Owner)[] RelationshipBars =
    {
        ("RelationshipBar1", Engine_UiSeats.Seat.PlayerOne),
        ("RelationshipBar2", Engine_UiSeats.Seat.PlayerTwo),
    };

    /// <summary>
    /// Each bar's SlideSet name, its `Couch` slide and where that slide stands the bar across the widget: `hud.bgf`'s
    /// slide 3 `Couch` moves the inner `RelationshipBar1` node to x -200 and `RelationshipBar2`'s to +200, where 2
    /// `Normal` (the one-player screen's) and 1 `Hidden` keep both at 0.
    /// </summary>
    private static readonly (string Element, uint Name, float CouchX)[] RelationshipBarPlaces =
    {
        ("RelationshipBar1", Refii.Core.Engine_GameHash.Fnv1("RelBar1"), -200f),
        ("RelationshipBar2", Refii.Core.Engine_GameHash.Fnv1("RelBar2"), 200f),
    };

    /// <summary>The relationship bars' `Couch` slide.</summary>
    public const int RelationshipBarCouchSlide = 3;

    /// <summary>The looked-at names (`TargetNames`): one widget holding each couch player's box.</summary>
    public const string TargetNames = "group.TargetNames.TargetNames";

    /// <summary>
    /// The looked-at names' boxes by owner. The guest keeps a names widget per player (HUD +0x70 player one's, +0x74
    /// player two's: TU3 sub_824CD3F8 `li r4,0` 0x824CD5E8 / `li r4,1` 0x824CD5FC into the ctor sub_82604E58, which
    /// stores the flag at +0x1C 0x82604EBC; disc sub_825C18C0 0x825C1AB0 / 0x825C1AC4, ctor sub_825D9F28 0x825D9F8C)
    /// and each writes its name into one box of the one `TargetNames` component (TU3 sub_826053D8 / disc sub_825DA470):
    /// on the couch screen (session mode 1, `cmpwi cr6,r9,1` TU3 0x826054D8 / disc 0x825DA570) player two's goes to
    /// box 3 (`li r11,3` 0x826054EC / 0x825DA584), player one's to box 2 (`li r11,2` 0x82605504 / 0x825DA59C) or, when
    /// the show's last argument is set (+0x1D, `stb r6,0x1D(r3)` TU3 0x82604F48 / disc 0x825DA018), box 1 (`stw r28,0x24(r29)` with
    /// r28 = 1, 0x82605510 / 0x825DA5A8); off the couch screen always box 1. The
    /// boxes are the components whose SlideSetName is TargetName1 (`SingleBox`, centred), TargetName2 (`CouchBox1`,
    /// left) and TargetName3 (`CouchBox2`, right). A split half shows its own player's: player one's half the first
    /// two, player two's half the third, on the half's centre line (<see cref="SeatedElementCentre"/>).
    /// </summary>
    private static readonly (string Element, Engine_UiSeats.Seat Owner)[] TargetNameBoxes =
    {
        ("SingleBox", Engine_UiSeats.Seat.PlayerOne),
        ("CouchBox1", Engine_UiSeats.Seat.PlayerOne),
        ("CouchBox2", Engine_UiSeats.Seat.PlayerTwo),
    };

    public override System.Collections.Generic.IReadOnlyList<(string Element, Engine_UiSeats.Seat Owner)> SeatedElements(Piece piece) =>
        piece.Id switch
        {
            TargetNames => TargetNameBoxes,
            RelationshipBar => RelationshipBars,
            _ => base.SeatedElements(piece),
        };

    /// <summary>
    /// Where each looked-at box's name stands across the widget in `hud.bgf`: `SingleBox` on the centre, `CouchBox1`
    /// at -143 with its `Group` at -60 (-203), `CouchBox2` at +184 with its `Group` at +20 (+204). The shared couch
    /// screen keeps player one's name left of the centre and player two's right of it; a split half is a screen of its
    /// own, so its player's box stands on the half's centre line, where the one-player screen has `SingleBox`.
    /// </summary>
    private static readonly (string Element, float Centre)[] TargetNameCentres =
    {
        ("SingleBox", 0f),
        ("CouchBox1", -203f),
        ("CouchBox2", 204f),
    };

    public override float SeatedElementCentre(Piece piece, string element)
    {
        if (piece.Id == TargetNames)
        {
            foreach ((string box, float centre) in TargetNameCentres)
            {
                if (box == element)
                {
                    return centre;
                }
            }
        }

        if (piece.Id == RelationshipBar)
        {
            foreach ((string bar, uint name, float couchX) in RelationshipBarPlaces)
            {
                if (bar == element)
                {
                    return Fable3HudRegistry.StatedSlide(Engine_UiBindings.Kind.SlideSet, name) == RelationshipBarCouchSlide ? couchX : 0f;
                }
            }
        }

        return 0f;
    }

    /// <summary>
    /// Fable 3 authors its HUD for one shared 1280-wide screen: art past that screen's edge is off it
    /// (the quest box's `TopBox_Style4_Highlight` at -476 under `TopBox.Group`, 512 wide; the money
    /// alerts' `MainPlayer` slid to -800 at rest). In a 950-unit half that art crosses the divider, so
    /// each seated view is clipped to its half.
    /// </summary>
    public override bool KeepsToSeat => true;

    public override string? PlayerTwoSourceId(string id)
    {
        foreach ((string one, string two) in Pairs)
        {
            if (id == one)
            {
                return two;
            }
        }

        return null;
    }

    public override string? PlayerOneIdOf(string id)
    {
        foreach ((string one, string two) in Pairs)
        {
            if (id == two)
            {
                return one;
            }
        }

        return null;
    }

    /// <summary>Player one's and player two's money alert, by piece id.</summary>
    public const string MoneyOne = "group.MoneyAlert.MoneyAlert", MoneyTwo = "group.MoneyAlertSecondPlayer.MoneyAlertSecondPlayer";

    /// <summary>
    /// THE EDGE A WIDGET STANDS BY IN A HALF, where the cut's own anchor does not say it. The cut anchors a widget
    /// from where its contents sit (Engine_HudLayout.GroupSubtree), and a widget whose art spreads, or slides in
    /// from off the screen, snaps to the centre; on a 16:9 window that changes nothing. A half is not 16:9 — side by
    /// side it is narrower and half as tall again — so there the widget hangs from the edge it stands by on the
    /// 16:9 screen, at its distance from that edge there (<see cref="SeatedPiece"/>). -1 the left / top edge, +1
    /// the right / bottom, 0 the axis as cut.
    /// <list type="bullet">
    /// <item>The money alerts: `hud.bgf` authors each component near the centre (MoneyAlert widescreenXPos 125,
    /// MoneyAlertSecondPlayer -210) and slides the art beneath in from past the screen's edge — player one's off
    /// the left, player two's off the right.</item>
    /// <item>The seal counter: 105 units in from the left edge and 149 below the top one.</item>
    /// <item>The counters: their lines stand right of the centre and low, between the centre and where the shared
    /// screen has player two's d-pad; hung from the bottom right they keep clear of a d-pad at either edge of a
    /// half, as they do of both on the shared screen.</item>
    /// </list>
    /// </summary>
    private static readonly (string Id, float X, float Y)[] SeatEdges =
    {
        (MoneyOne, -1f, 0f),
        (MoneyTwo, 1f, 0f),
        (SealsOne, 0f, -1f),
        (Counters, 1f, 1f),
    };

    /// <summary>
    /// A widget in a split half: hung from the edges <see cref="SeatEdges"/> names, each at the distance the widget
    /// has from that edge of a 16:9 window; every other widget, and every other axis, as cut. An axis the player has
    /// moved off the centre is left as moved.
    /// </summary>
    public override Piece SeatedPiece(Piece piece)
    {
        foreach ((string id, float x, float y) in SeatEdges)
        {
            if (piece.Id == id)
            {
                Vector2 half = CanvasExtent(new Vector2(16f, 9f)) * 0.5f;
                (float anchorX, float offsetX) = Hung(piece.Anchor.X, piece.Offset.X, x, half.X);
                (float anchorY, float offsetY) = Hung(piece.Anchor.Y, piece.Offset.Y, y, half.Y);
                return piece with
                {
                    Anchor = new Engine_HudLayout.Anchor(anchorX, anchorY),
                    Offset = new Vector2(offsetX, offsetY),
                };
            }
        }

        return piece;
    }

    /// <summary>One axis of a centre-anchored piece hung from an edge (-1 / +1), keeping its place on a 16:9 window.</summary>
    private static (float Anchor, float Offset) Hung(float anchor, float offset, float edge, float half) =>
        edge == 0f || anchor != 0.5f ? (anchor, offset) : (edge < 0f ? 0f : 1f, offset - (edge * half));
}
