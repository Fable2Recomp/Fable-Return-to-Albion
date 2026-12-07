using System.Collections.Generic;

namespace Refii.Ui;

/// <summary>
/// What a card's statements say this frame, as the card's sources state them: the screen's provider
/// (values, switches, opacities, slides by element path) and the guest's GUI registries by name.
/// </summary>
public readonly struct Engine_UiCardStatements
{
	public IReadOnlyDictionary<string, string>? Values { get; init; }

	public IReadOnlyDictionary<string, bool>? Active { get; init; }

	public IReadOnlyDictionary<string, float>? Opacities { get; init; }

	public IReadOnlyDictionary<string, int>? Slides { get; init; }

	/// <summary>The text registry (6) by name hash, null where nothing is published.</summary>
	public System.Func<uint, string?>? RegistryText { get; init; }

	/// <summary>The slide a registry (index, name hash) last played, null where never.</summary>
	public System.Func<int, uint, int?>? RegistrySlide { get; init; }

	/// <summary>The image registry (12) by name hash, null where never.</summary>
	public System.Func<uint, uint?>? RegistryImage { get; init; }
}

/// <summary>
/// A card's look this frame (<see cref="Engine_UiCardLayout"/> at its statements): the variant, and per
/// piece where it stands and whether it shows, per part its text, switch, opacity and image. Pure:
/// no node is touched; <see cref="Engine_UiCardView"/> draws it.
/// </summary>
public sealed class Engine_UiCardModel
{
	/// <summary>The registry a `SlideToggleName` publishes to (`sub_827F0F00`).</summary>
	public const int ToggleRegistry = 9;

	/// <summary>One part: null members are unstated, and the authored art stands.</summary>
	public readonly record struct Part(string? Text, bool? Shown, float? Opacity, uint? Image);

	/// <summary>One piece: its place in the card's frame, whether it shows, the tag its text says and its box.</summary>
	public readonly record struct Piece(
		float X, float Y, float Z, bool Shown, string Tag, (float Width, float Height)? Box, IReadOnlyList<Part> Parts);

	public required int Variant { get; init; }

	public required IReadOnlyList<Piece> Pieces { get; init; }

	/// <summary>The card <paramref name="layout"/> shows at <paramref name="stated"/>.</summary>
	public static Engine_UiCardModel Of(Engine_UiCardLayout layout, in Engine_UiCardStatements stated)
	{
		int variant = layout.VariantSlide.Length != 0 && Stated(stated.Slides, layout.VariantSlide) is { } slide
			? slide
			: layout.RestVariant;
		var pieces = new List<Piece>(layout.Pieces.Count);
		foreach (Engine_UiCardPiece piece in layout.Pieces)
		{
			Engine_UiCardPose? pose = layout.PoseOf(variant, piece.Art);
			var parts = new List<Part>(piece.Parts.Count);
			bool shown = pose?.Shown ?? piece.Shown;
			foreach (Engine_UiCardPart part in piece.Parts)
			{
				Part state = PartOf(part, stated);
				if (part.Name.Length == 0 && state.Shown is { } own)
				{
					shown = own;
				}

				parts.Add(state);
			}

			pieces.Add(new Piece(
				pose?.X ?? piece.X, pose?.Y ?? piece.Y, piece.Z, shown,
				pose?.Tag ?? string.Empty, pose?.Box, parts));
		}

		return new Engine_UiCardModel { Variant = variant, Pieces = pieces };
	}

	private static Part PartOf(Engine_UiCardPart part, in Engine_UiCardStatements stated)
	{
		string? text = part.Value.Length != 0 && stated.Values is { } values &&
			values.TryGetValue(part.Value, out string? value)
				? value
				: part.Registry.Length != 0
					? stated.RegistryText?.Invoke(Refii.Core.Engine_GameHash.Fnv1(part.Registry))
					: null;

		bool? shown = part.Switch.Length != 0 && stated.Active is { } active &&
			active.TryGetValue(part.Switch, out bool on)
				? on
				: part.ShownOn is { } gate
					? Contains(gate, SlideOf(part, stated))
					: null;

		float? opacity = part.Fade.Length != 0 && stated.Opacities is { } opacities &&
			opacities.TryGetValue(part.Fade, out float fade) && !float.IsNaN(fade)
				? System.Math.Clamp(fade, 0f, 1f)
				: null;

		uint? image = part.Image.Length != 0
			? stated.RegistryImage?.Invoke(Refii.Core.Engine_GameHash.Fnv1(part.Image))
			: null;

		return new Part(text, shown, opacity, image);
	}

	/// <summary>The slide gating a part: the provider's, else the registry toggle's, else the file's first.</summary>
	private static int SlideOf(Engine_UiCardPart part, in Engine_UiCardStatements stated) =>
		part.Slide.Length != 0 && Stated(stated.Slides, part.Slide) is { } slide
			? slide
			: part.Toggle.Length != 0 &&
				stated.RegistrySlide?.Invoke(ToggleRegistry, Refii.Core.Engine_GameHash.Fnv1(part.Toggle)) is { } toggled
				? toggled
				: 1;

	private static int? Stated(IReadOnlyDictionary<string, int>? slides, string key) =>
		slides is not null && slides.TryGetValue(key, out int slide) ? slide : null;

	private static bool Contains(IReadOnlyList<int> slides, int slide)
	{
		foreach (int shown in slides)
		{
			if (shown == slide)
			{
				return true;
			}
		}

		return false;
	}
}
