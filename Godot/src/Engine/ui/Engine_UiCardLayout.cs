using System.Collections.Generic;

namespace Refii.Ui;

/// <summary>
/// A card template's art and placement, as the running title states it per screen
/// (<see cref="Refii.Core.Engine_TitleGame.CardLayout"/>): which authored elements the card's pieces
/// are cloned from — as ART, never as placement — where the card stands them, and which statement
/// each piece shows. The book keeps only the card's paper; the drawing is
/// <see cref="Engine_UiCardView"/>'s and the values are <see cref="Engine_UiCardModel"/>'s.
/// </summary>
public sealed class Engine_UiCardLayout
{
	/// <summary>The presentation the card's art comes from; a book of any other file is not a card.</summary>
	public required string Presentation { get; init; }

	/// <summary>The book element the card stands under (its fade carries the card), or empty for the book itself.</summary>
	public string Stand { get; init; } = string.Empty;

	/// <summary>Where the card's frame stands in <see cref="Stand"/>'s units.</summary>
	public float X { get; init; }

	public float Y { get; init; }

	public float Z { get; init; }

	/// <summary>The card's pieces, drawn in order.</summary>
	public required IReadOnlyList<Engine_UiCardPiece> Pieces { get; init; }

	/// <summary>The provider slide that picks the card's variant (<see cref="Variants"/>), or empty for one look.</summary>
	public string VariantSlide { get; init; } = string.Empty;

	/// <summary>The variant the card rests on when nothing states one: the file's first slide.</summary>
	public int RestVariant { get; init; } = 1;

	/// <summary>Per variant, the pieces it places, shows or retitles, by <see cref="Engine_UiCardPiece.Art"/>.</summary>
	public IReadOnlyDictionary<int, IReadOnlyDictionary<string, Engine_UiCardPose>> Variants { get; init; } =
		new Dictionary<int, IReadOnlyDictionary<string, Engine_UiCardPose>>();

	/// <summary>The piece's pose in <paramref name="variant"/>, or null where the variant leaves it as authored.</summary>
	public Engine_UiCardPose? PoseOf(int variant, string art) =>
		Variants.TryGetValue(variant, out IReadOnlyDictionary<string, Engine_UiCardPose>? poses) &&
		poses.TryGetValue(art, out Engine_UiCardPose? pose)
			? pose
			: null;
}

/// <summary>
/// One piece of a card: a clone of the authored element <see cref="Art"/> names (a dotted path, so a
/// name with several bearers picks the one under that parent), stood at <see cref="X"/>,
/// <see cref="Y"/>, <see cref="Z"/> in the card's frame, carrying the statements its parts show.
/// </summary>
public sealed class Engine_UiCardPiece
{
	public required string Art { get; init; }

	public float X { get; init; }

	public float Y { get; init; }

	/// <summary>The authored depth (the file's z, toward the viewer is negative).</summary>
	public float Z { get; init; }

	/// <summary>Whether the piece shows when no variant and no statement says.</summary>
	public bool Shown { get; init; } = true;

	/// <summary>The piece's text box as authored, for a variant that restates it (<see cref="Engine_UiCardPose.Box"/>).</summary>
	public (float Width, float Height) Box { get; init; }

	public IReadOnlyList<Engine_UiCardPart> Parts { get; init; } = System.Array.Empty<Engine_UiCardPart>();
}

/// <summary>
/// One statement a piece shows: on the piece itself (<see cref="Name"/> empty) or on a named element
/// inside its clone. Each source is optional; the first that states wins, else the authored art stands.
/// </summary>
public sealed class Engine_UiCardPart
{
	/// <summary>The element inside the piece's clone, or empty for the piece.</summary>
	public string Name { get; init; } = string.Empty;

	/// <summary>The provider value path whose text this part shows.</summary>
	public string Value { get; init; } = string.Empty;

	/// <summary>The GUI text registry name (`TextName`) whose text this part shows when no value does.</summary>
	public string Registry { get; init; } = string.Empty;

	/// <summary>The provider switch that shows or hides this part.</summary>
	public string Switch { get; init; } = string.Empty;

	/// <summary>The provider opacity this part takes.</summary>
	public string Fade { get; init; } = string.Empty;

	/// <summary>The provider slide this part is shown by (<see cref="ShownOn"/>).</summary>
	public string Slide { get; init; } = string.Empty;

	/// <summary>The registry toggle (`SlideToggleName`) this part is shown by when no provider slide is stated.</summary>
	public string Toggle { get; init; } = string.Empty;

	/// <summary>The slides that show this part; the rest hide it, so an empty list never shows it. Null: no slide gates it.</summary>
	public IReadOnlyList<int>? ShownOn { get; init; }

	/// <summary>The image registry name (`ImageName`) whose texture this part's quad shows.</summary>
	public string Image { get; init; } = string.Empty;
}

/// <summary>
/// A piece's pose in one variant: where it stands, whether it shows, the tag its text says and the
/// text box it wraps in. Null members leave the piece as the layout has it.
/// </summary>
public sealed record Engine_UiCardPose(
	float? X = null, float? Y = null, bool? Shown = null, string Tag = "", (float Width, float Height)? Box = null);
