using System.Collections.Generic;

namespace Refii.Ui;

/// <summary>
/// The options template's placement and art, as the running title states it
/// (<see cref="Refii.Core.Engine_TitleGame.OptionsPageLayout"/>): which authored elements the page's
/// pieces are cloned from — as ART, never as placement — and where the template stands them, in the
/// units of the page leaf the view stands on. Every visible choice is the title's; the drawing and
/// the highlight are <see cref="Engine_UiOptionsPageView"/>'s.
/// </summary>
public sealed class Engine_UiOptionsPageLayout
{
	/// <summary>How many rows the page shows at once; a longer page scrolls a window over them.</summary>
	public int Slots { get; init; } = 5;

	/// <summary>The page leaf the view stands on, per book page (the leaf's paper shows under the rows).</summary>
	public required IReadOnlyList<string> Leaves { get; init; }

	/// <summary>The leaf a page stands on, by page name; a page not named here stands on the first.</summary>
	public IReadOnlyDictionary<string, int> LeafOf { get; init; } = new Dictionary<string, int>();

	/// <summary>The heading's art (a text element) and where it stands.</summary>
	public required string HeadingArt { get; init; }

	public float HeadingX { get; init; }

	public float HeadingY { get; init; }

	/// <summary>A row label's art (a text element).</summary>
	public required string LabelArt { get; init; }

	/// <summary>A pickbox row's value art: the caption text and the two arrows.</summary>
	public required string PickArt { get; init; }

	/// <summary>A slider row's value art: the bar and the pip.</summary>
	public required string SliderArt { get; init; }

	/// <summary>The commit and cancel prompts' art.</summary>
	public required string AcceptArt { get; init; }

	public required string CancelArt { get; init; }

	/// <summary>The prompts' text elements inside their art, and the tags they say.</summary>
	public required string AcceptText { get; init; }

	public required string CancelText { get; init; }

	public required string AcceptTag { get; init; }

	public required string CancelTag { get; init; }

	/// <summary>Where the prompts stand.</summary>
	public float AcceptX { get; init; }

	public float AcceptY { get; init; }

	public float CancelX { get; init; }

	public float CancelY { get; init; }

	/// <summary>The pickbox caption's text element inside <see cref="PickArt"/>.</summary>
	public required string PickText { get; init; }

	/// <summary>The slider's group, whose units the pip travels in, and the pip inside it.</summary>
	public required string SliderGroup { get; init; }

	public required string SliderPip { get; init; }

	/// <summary>The pip's travel: <c>x = level · <see cref="PipSpan"/> − <see cref="PipOrigin"/></c> in the group's units.</summary>
	public float PipSpan { get; init; }

	public float PipOrigin { get; init; }

	/// <summary>How many steps a slider's full travel takes.</summary>
	public int SliderSteps { get; init; } = 20;

	/// <summary>Parts of the cloned art the template shows at full strength (an authored half-opacity caption among them).</summary>
	public IReadOnlyList<string> ShownParts { get; init; } = System.Array.Empty<string>();

	/// <summary>Parts of the cloned art the template never shows (a selection frame, an unused caption).</summary>
	public IReadOnlyList<string> HiddenParts { get; init; } = System.Array.Empty<string>();

	/// <summary>The column the labels and values are centred on.</summary>
	public float RowX { get; init; }

	/// <summary>The first row's label height, the step to the next row, and how far each value kind stands under its label.</summary>
	public float RowTop { get; init; }

	public float RowPitch { get; init; }

	public float PickDrop { get; init; }

	public float SliderDrop { get; init; }

	/// <summary>
	/// A page with placements of its own, by page name: per row, its column, its label's height and its value's.
	/// A page not named here (every host page) stands its rows by <see cref="RowTop"/>, <see cref="RowPitch"/>
	/// and the drops; a row past a page's list does too.
	/// </summary>
	public IReadOnlyDictionary<string, Engine_UiOptionsRowPlace[]> PlacesOf { get; init; } =
		new Dictionary<string, Engine_UiOptionsRowPlace[]>();

	/// <summary>The leaf path for <paramref name="page"/>.</summary>
	public string LeafFor(string page) =>
		Leaves[LeafOf.TryGetValue(page, out int leaf) && leaf >= 0 && leaf < Leaves.Count ? leaf : 0];

	/// <summary>The column slot <paramref name="slot"/> of <paramref name="page"/> is centred on.</summary>
	public float X(string page, int slot) => Place(page, slot) is { } place ? place.X : RowX;

	/// <summary>Slot <paramref name="slot"/>'s label height on <paramref name="page"/>.</summary>
	public float LabelY(string page, int slot) =>
		Place(page, slot) is { } place ? place.LabelY : RowTop - (slot * RowPitch);

	/// <summary>Slot <paramref name="slot"/>'s value height on <paramref name="page"/> for a row of <paramref name="kind"/>.</summary>
	public float ValueY(string page, int slot, Engine_UiOptionsRowKind kind) =>
		Place(page, slot) is { } place
			? place.ValueY
			: LabelY(page, slot) - (kind == Engine_UiOptionsRowKind.Pick ? PickDrop : SliderDrop);

	/// <summary>How far slot <paramref name="slot"/>'s pickbox caption on <paramref name="page"/> stands below the art's own.</summary>
	public float CaptionDrop(string page, int slot) => Place(page, slot)?.CaptionDrop ?? 0f;

	private Engine_UiOptionsRowPlace? Place(string page, int slot) =>
		PlacesOf.TryGetValue(page, out Engine_UiOptionsRowPlace[]? places) && slot >= 0 && slot < places.Length
			? places[slot]
			: null;
}

/// <summary>
/// Where one row of a page with placements of its own stands: the column it is centred on, its label's
/// height and its value's, and how far its pickbox caption stands below where <see cref="Engine_UiOptionsPageLayout.PickArt"/>
/// authors it, in the pickbox group's units.
/// </summary>
public readonly record struct Engine_UiOptionsRowPlace(float X, float LabelY, float ValueY, float CaptionDrop = 0f);
