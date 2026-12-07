using System.Collections.Generic;
using Godot;

namespace Refii.Ui;

/// <summary>
/// THE CARD TEMPLATE: a small owned card — its texts, prompts, rows, stars and picture — drawn from
/// a title's <see cref="Engine_UiCardLayout"/> over the paper its book keeps.
/// </summary>
/// <remarks>
/// <para>Every piece is a clone of the title's authored art, taken from the screen's pattern book as an
/// asset and stood where the layout says; the book's own copies of those elements are suppressed by the
/// screen template, so nothing of the authored placement draws.</para>
/// <para>The values are the book's own channels as the screen's provider filled them this frame and the
/// guest's registries the book reads (<see cref="Engine_UiCardModel"/>). The book still plays the slides
/// on what it keeps — the paper and the fades the card stands under.</para>
/// </remarks>
public sealed partial class Engine_UiCardView : Node3D
{
	private sealed class Slot
	{
		public required Node3D Root { get; init; }
		public required Node3D?[] Parts { get; init; }
		public required string[] Shown { get; init; }
		public required uint[] Images { get; init; }
		public Vector2 Box { get; init; }
	}

	private Engine_UiTheme _art = null!;
	private Engine_UiCardLayout _layout = null!;
	private readonly List<Slot?> _slots = new();
	private System.Func<uint, Texture2D?>? _texture;

	/// <summary>
	/// Draws <paramref name="layout"/>'s card on <paramref name="book"/> from the statements its provider
	/// filled this frame; a book with no card layout, or of another presentation, is left alone.
	/// </summary>
	public static void Show(Engine_UiOwnedBook book, Engine_UiCardLayout? layout)
	{
		if (layout is null || book.Template?.Presentation != layout.Presentation ||
			Stand(book, layout) is not { } view)
		{
			return;
		}

		view.Show(Engine_UiCardModel.Of(layout, new Engine_UiCardStatements
		{
			Values = book.HostValues,
			Active = book.HostActive,
			Opacities = book.HostOpacity,
			Slides = book.HostSlides,
			RegistryText = book.RegistryText,
			RegistrySlide = book.RegistrySlide,
			RegistryImage = book.RegistryImage,
		}));
	}

	/// <summary>The card on a book: built once per book, under the element the layout stands it on.</summary>
	private static Engine_UiCardView? Stand(Engine_UiOwnedBook book, Engine_UiCardLayout layout)
	{
		Node3D? frame = layout.Stand.Length == 0 ? book : book.NodeFor(layout.Stand);
		if (book.Book is not { } art || frame is null)
		{
			return null;
		}

		if (frame.GetNodeOrNull<Engine_UiCardView>(ViewName) is not { } view)
		{
			view = new Engine_UiCardView { Name = ViewName };
			view._texture = hash => Engine_UiHostTextures.TryGet(hash) ?? book.ResolveTexture?.Invoke(hash);
			view.Build(art, layout);
			frame.AddChild(view);
		}

		view.Transform = new Transform3D(Basis.Identity,
			new Vector3(layout.X, layout.Y, Engine_UiSceneBuilder.ToGodotZ(layout.Z)));
		return view;
	}

	private const string ViewName = "Card";

	/// <summary>Clones the card's pieces out of <paramref name="art"/>.</summary>
	public void Build(Engine_UiTheme art, Engine_UiCardLayout layout)
	{
		_art = art;
		_layout = layout;
		var missing = new List<string>();
		foreach (Engine_UiCardPiece piece in layout.Pieces)
		{
			if (Clone(art, piece.Art) is not { } clone)
			{
				missing.Add(piece.Art);
				_slots.Add(null);
				continue;
			}

			AddChild(clone);
			var parts = new Node3D?[piece.Parts.Count];
			for (int i = 0; i < parts.Length; ++i)
			{
				string name = piece.Parts[i].Name;
				parts[i] = name.Length == 0 ? clone : Within(clone, name);
				if (parts[i] is null)
				{
					missing.Add($"{piece.Art}/{name}");
				}
			}

			_slots.Add(new Slot
			{
				Root = clone,
				Parts = parts,
				Shown = new string[parts.Length],
				Images = new uint[parts.Length],
				Box = clone is MeshInstance3D text && text.HasMeta(TextBox) ? (Vector2)text.GetMeta(TextBox) : Vector2.Zero,
			});
		}

		if (missing.Count != 0)
		{
			GD.PushWarning($"[card] the pattern book '{art.ArtSource}' lacks the card's art: {string.Join(", ", missing)}");
		}
	}

	/// <summary>Draws <paramref name="model"/>.</summary>
	public void Show(Engine_UiCardModel model)
	{
		for (int i = 0; i < _slots.Count && i < model.Pieces.Count; ++i)
		{
			if (_slots[i] is not { } slot)
			{
				continue;
			}

			Engine_UiCardModel.Piece piece = model.Pieces[i];
			slot.Root.Visible = piece.Shown;
			if (!piece.Shown)
			{
				continue;
			}

			slot.Root.Position = new Vector3(piece.X, piece.Y, Engine_UiSceneBuilder.ToGodotZ(piece.Z));
			Reflow(slot, _layout.Pieces[i], piece.Box);
			for (int p = 0; p < slot.Parts.Length && p < piece.Parts.Count; ++p)
			{
				if (slot.Parts[p] is { } node)
				{
					Draw(slot, p, node, piece.Parts[p], node == slot.Root ? piece.Tag : string.Empty);
				}
			}
		}
	}

	private void Draw(Slot slot, int index, Node3D node, Engine_UiCardModel.Part part, string tag)
	{
		if (part.Shown is { } shown && node != slot.Root)
		{
			node.Visible = shown;
		}

		if (!node.Visible)
		{
			return;
		}

		// A part a statement lights stands at full strength: the clone carries the file's rest pose,
		// where a slide-gated part is dark. Every other part keeps its authored opacity.
		if (part.Opacity is { } opacity)
		{
			Engine_UiSceneBuilder.RestateOpacity(node, opacity);
		}
		else if (part.Shown is true)
		{
			Engine_UiSceneBuilder.RestateOpacity(node, 1f);
		}

		string? text = part.Text ?? (tag.Length != 0 ? _art.Resolve(tag) : null);
		if (text is not null && node is MeshInstance3D mesh && text != slot.Shown[index])
		{
			_art.SetMeshText(mesh, text);
			slot.Shown[index] = text;
		}

		if (part.Image is { } image && image != slot.Images[index] && _texture?.Invoke(image) is { } texture &&
			Quad(node) is { } quad && Engine_UiSceneBuilder.SetQuadTexture(quad, texture))
		{
			slot.Images[index] = image;
		}
	}

	/// <summary>A variant that restates a text box re-wraps the piece in it, scaled from the authored one.</summary>
	private void Reflow(Slot slot, Engine_UiCardPiece piece, (float Width, float Height)? box)
	{
		if (slot.Root is not MeshInstance3D text || slot.Box == Vector2.Zero ||
			piece.Box.Width <= 0f || piece.Box.Height <= 0f)
		{
			return;
		}

		(float width, float height) = box ?? piece.Box;
		var wanted = new Vector2(slot.Box.X * width / piece.Box.Width, slot.Box.Y * height / piece.Box.Height);
		if ((Vector2)text.GetMeta(TextBox) == wanted)
		{
			return;
		}

		text.SetMeta(TextBox, wanted);
		for (int i = 0; i < slot.Shown.Length; ++i)
		{
			slot.Shown[i] = "\u0001";
		}
	}

	private static readonly StringName TextBox = "text_box";

	/// <summary>
	/// The clone of the element a dotted path names: the bearer of its last name whose parents end with
	/// the rest, so a name with several bearers picks the one under that parent.
	/// </summary>
	private static Node3D? Clone(Engine_UiTheme art, string path)
	{
		int dot = path.LastIndexOf('.');
		string name = dot < 0 ? path : path[(dot + 1)..];
		for (int bearer = 0; bearer < art.ArtVariants(name); ++bearer)
		{
			if (art.ArtSourceNode(name, bearer) is { } source && Under(source, dot < 0 ? string.Empty : path[..dot]))
			{
				return art.Art(name, bearer, keepAuthoredBasis: true);
			}
		}

		return null;
	}

	private static bool Under(Node source, string parents)
	{
		Node? at = source.GetParent();
		while (parents.Length != 0)
		{
			int dot = parents.LastIndexOf('.');
			string segment = dot < 0 ? parents : parents[(dot + 1)..];
			if (at is null || at.Name != segment)
			{
				return false;
			}

			at = at.GetParent();
			parents = dot < 0 ? string.Empty : parents[..dot];
		}

		return true;
	}

	/// <summary>A named element inside a clone, never the clone itself (`Select` names both the group and its label).</summary>
	private static Node3D? Within(Node root, string name)
	{
		foreach (Node child in root.GetChildren())
		{
			if (child.Name == name && child is Node3D found)
			{
				return found;
			}

			if (Within(child, name) is { } deeper)
			{
				return deeper;
			}
		}

		return null;
	}

	/// <summary>The quad an image element draws through: itself, or its first quad below.</summary>
	private static MeshInstance3D? Quad(Node node)
	{
		if (node is MeshInstance3D mesh)
		{
			return mesh;
		}

		foreach (Node child in node.GetChildren())
		{
			if (Quad(child) is { } found)
			{
				return found;
			}
		}

		return null;
	}
}
