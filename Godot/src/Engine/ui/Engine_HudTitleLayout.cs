using System;
using System.Collections.Generic;
using Godot;

namespace Refii.Ui;

/// <summary>
/// What one title's `hud.bgf` is to the shared layout (<see cref="Engine_HudLayout"/>) and view
/// (<see cref="Engine_HudView"/>): the widgets cut whole for a caller that states none, the shipped
/// placements over the derived ones, whether the widgets drawn by their own readers stand as
/// pieces, the view's default layout, and the seat rules — whose each piece is on a shared screen.
/// A title states its own through <see cref="Refii.Core.Engine_TitleGame.HudLayout"/>.
/// </summary>
/// <remarks>
/// This base states nothing: no groups, no placements, no widgets, and every piece is the
/// screen's (<see cref="Engine_UiSeats.Seat.Whole"/>) with no player-two source.
/// </remarks>
public class Engine_HudTitleLayout
{
    /// <summary>A title that states nothing about its HUD.</summary>
    public static readonly Engine_HudTitleLayout None = new();

    private static readonly Dictionary<string, (Engine_HudLayout.Anchor Anchor, Vector2 Offset)> NoArrangement = new();

    /// <summary>The widgets cut whole when a caller of <see cref="Engine_HudLayout.FromBindings"/> states none.</summary>
    public virtual IReadOnlyList<Engine_HudLayout.GroupSubtree> Groups => Array.Empty<Engine_HudLayout.GroupSubtree>();

    /// <summary>Placements, by piece id, over the derived ones of a layout cut from <see cref="Groups"/>.</summary>
    public virtual IReadOnlyDictionary<string, (Engine_HudLayout.Anchor Anchor, Vector2 Offset)> Arrangement => NoArrangement;

    /// <summary>Whether a layout cut from <see cref="Groups"/> adds the own-reader widgets (<see cref="Engine_HudLayout.AddWidgets"/>).</summary>
    public virtual bool AddsWidgets => false;

    /// <summary>The layout a view holds before it is given one.</summary>
    public virtual Engine_HudLayout Shipped() => new();

    /// <summary>Whose piece this is on a screen both players share.</summary>
    public virtual Engine_UiSeats.Seat OwnerOf(Engine_HudLayout.Piece piece) => Engine_UiSeats.Seat.Whole;

    /// <summary>A screen's piece each half draws from its own player's values on split screen.</summary>
    public virtual bool EachPlayerOnSplit(Engine_HudLayout.Piece piece) => false;

    /// <summary>
    /// The elements one couch player owns inside a piece both halves draw (<see cref="SharedOnSplit"/>), by element
    /// name: a title whose shared couch screen authors one widget with a box per player. A seated half draws only its
    /// own player's and the piece's other elements (<see cref="Engine_HudLayout.HidesInSeat"/>); the whole window
    /// draws them all. Empty for a piece with none.
    /// </summary>
    public virtual IReadOnlyList<(string Element, Engine_UiSeats.Seat Owner)> SeatedElements(Engine_HudLayout.Piece piece) =>
        NoSeatedElements;

    private static readonly (string Element, Engine_UiSeats.Seat Owner)[] NoSeatedElements =
        Array.Empty<(string Element, Engine_UiSeats.Seat Owner)>();

    /// <summary>
    /// Where a seated element's contents stand across the piece on the cut (<see cref="SeatedElements"/>), in the
    /// piece's own units: a seated half that draws the element moves it onto the half's centre line, where a screen of
    /// its own has its one box. 0 leaves it where the cut has it; the whole window always does.
    /// </summary>
    public virtual float SeatedElementCentre(Engine_HudLayout.Piece piece, string element) => 0f;

    /// <summary>
    /// A player-two widget that player two's half draws itself, where the file authors it, in place of player
    /// one's widget keyed to it (<see cref="PlayerTwoSourceId"/>): a title whose shared couch screen authors the
    /// widget for player two's own side. Such a widget is never mirrored (<see cref="MirrorsSideBySide"/>).
    /// </summary>
    public virtual bool StandsAsAuthored(Engine_HudLayout.Piece piece) => false;

    /// <summary>A piece of the d-pad.</summary>
    public virtual bool IsDpad(Engine_HudLayout.Piece piece) => false;

    /// <summary>The expression wheel, which stands in its owner's half on split screen.</summary>
    public virtual bool IsExpressionWheel(Engine_HudLayout.Piece piece) => false;

    /// <summary>A screen's piece both halves show from the one shared feed on split screen.</summary>
    public virtual bool SharedOnSplit(Engine_HudLayout.Piece piece) => false;

    /// <summary>The timing meter, which belongs to whichever player armed it.</summary>
    public virtual bool IsExpressionMeter(Engine_HudLayout.Piece piece) => false;

    /// <summary>
    /// Where a piece stands in a view seated in one player's half (<see cref="Engine_HudView.Seat"/> not
    /// Whole): the piece as it is, unless the title places it otherwise in a half. The whole window always
    /// places the piece as it is.
    /// </summary>
    public virtual Engine_HudLayout.Piece SeatedPiece(Engine_HudLayout.Piece piece) => piece;

    /// <summary>The id of the piece stating player two's version of player one's piece <paramref name="id"/>, or null.</summary>
    public virtual string? PlayerTwoSourceId(string id) => null;

    /// <summary>The id of player one's piece that player two's source <paramref name="id"/> keys, or null.</summary>
    public virtual string? PlayerOneIdOf(string id) => null;

    /// <summary>
    /// Whether a view seated in one player's half draws nothing outside that half
    /// (<see cref="Engine_HudView"/>, the UI shaders' `seat_rect`): the half is that player's screen,
    /// and art the file authors past a 1280-wide screen's edge (a slid-off alert, an edge highlight)
    /// stays off it instead of landing in the other player's half.
    /// </summary>
    public virtual bool KeepsToSeat => false;

    /// <summary>
    /// Whether player two's half of a SIDE-BY-SIDE split mirrors player one's: the title's shared couch
    /// screen keeps player one's HUD at the left edge and player two's at the right, so the split looks
    /// like the one picture cut down the middle (<see cref="Engine_HudLayout.MirrorsSeat"/>).
    /// </summary>
    public virtual bool MirrorsSideBySide => false;

    /// <summary>
    /// A side-anchored piece a mirrored half moves without turning it over, keeping its parts' order
    /// (the d-pad: its left slot stays left of its right one); the rest are mirror images.
    /// </summary>
    public virtual bool KeepsReadingOrder(Engine_HudLayout.Piece piece) => false;

    /// <summary>
    /// An element of a turned-over piece whose pictures keep their own orientation: its place mirrors with
    /// the piece, its art reads as authored (a readout's icon, a column's spell icons). The whole subtree
    /// under such an element reads upright.
    /// </summary>
    public virtual bool ReadsUpright(string element) => false;

    /// <summary>
    /// The screen's one top-centre notification (the quest / info box): on split couch screen it is drawn
    /// once, where the shared screen has it, unless it is addressed to one player
    /// (<see cref="Engine_HudLayout.AdmitsOnce"/>).
    /// </summary>
    public virtual bool OnceForTheWindow(Engine_HudLayout.Piece piece) => false;

    /// <summary>
    /// The once-for-the-window piece a notice can be addressed to one player in (the quest / info box); any other
    /// <see cref="OnceForTheWindow"/> piece is always the window's.
    /// </summary>
    public virtual bool TakesAddressedNotice(Engine_HudLayout.Piece piece) => OnceForTheWindow(piece);

    /// <summary>
    /// A piece of the running job (the corner box's readouts, the job multiplier): while the job's worker is stated
    /// it stands only on that player's screen (<see cref="Engine_HudLayout.AdmitsJob"/>); otherwise it is the
    /// screen's piece it always is.
    /// </summary>
    public virtual bool IsJobPiece(Engine_HudLayout.Piece piece) => false;

    /// <summary>
    /// The text box a piece's text is laid in by Godot (<see cref="Engine_HudTextBlock"/>): the subtitle line, the corner
    /// box's counters. The guest's text is re-wrapped at the box's measure and the box stands at its rule's corner. Null
    /// for a piece laid otherwise — every piece of a title that states none (Fable 3 lays its boxes through
    /// Engine_UiTextBoxStack).
    /// </summary>
    public virtual Engine_HudTextBlock.Rule? TextBlock(Engine_HudLayout.Piece piece) => null;

    /// <summary>
    /// A piece the title's original raised above its subtitle box (it rides the box's height meter in the file): drawn
    /// where it stands, it is moved straight up past the subtitle block while it would meet it (Engine_HudView).
    /// </summary>
    public virtual bool RidesSubtitle(Engine_HudLayout.Piece piece) => false;
}
