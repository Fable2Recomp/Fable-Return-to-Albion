namespace Refii.Ui;

using Godot;

/// <summary>
/// The basis each element's GUEST state gives its node, kept apart from host transforms that share
/// the node (the HUD's canvas factor, a seat, a book's widening), so a text can cancel the guest
/// chain above it and keep the host's (<see cref="Engine_UiTextPlacement"/>).
/// </summary>
/// <remarks>
/// Three metas, each absent when it holds its default:
/// <list type="bullet">
/// <item><c>guest_basis</c> — the basis the element's own state gives its node (authored, slide,
/// animation, stated write). Written by the builder and by every writer of element state
/// (<see cref="Stated"/>); a host write leaves it alone. Absent = identity.</item>
/// <item><c>guest_scale</c> — the element's signed scale, kept only while an axis is negative: a basis
/// column alone cannot tell a negative scale from a half turn (<see cref="Engine_UiBasisScale.WithAxis"/>).</item>
/// <item><c>text_chain</c> — on a text node, the guest chain its basis currently cancels.</item>
/// </list>
/// A text's chain is the product of <c>guest_basis</c> over its ancestors; a node with none (a host
/// root, a seat) counts as identity. Texts are re-placed when an ancestor's guest basis changes, at
/// the write, never per frame.
/// </remarks>
public static class Engine_UiElementBasis
{
	private static readonly StringName BasisMeta = "guest_basis";
	private static readonly StringName ScaleMeta = "guest_scale";
	private static readonly StringName ChainMeta = "text_chain";
	private static readonly StringName ElementTypeMeta = "element_type";
	private static readonly string TextType = BgfElementType.Text.ToString();

	/// <summary>Whether a node is a text element's (the builder's <c>element_type</c> meta).</summary>
	public static bool IsText(Node node) =>
		node is MeshInstance3D && node.HasMeta(ElementTypeMeta) && node.GetMeta(ElementTypeMeta).AsString() == TextType;

	/// <summary>The basis the element's guest state gives this node; identity when none is recorded.</summary>
	public static Basis GuestBasisOf(Node node) =>
		node.HasMeta(BasisMeta) ? node.GetMeta(BasisMeta).AsBasis() : Basis.Identity;

	/// <summary>The element's signed scale where an axis is negative; (1,1,1) otherwise (only the signs are read).</summary>
	public static Vector3 GuestScaleOf(Node node) =>
		node.HasMeta(ScaleMeta) ? node.GetMeta(ScaleMeta).AsVector3() : Vector3.One;

	/// <summary>The guest chain a placed text's basis cancels now; identity when none.</summary>
	public static Basis TextChainOf(Node node) =>
		node.HasMeta(ChainMeta) ? node.GetMeta(ChainMeta).AsBasis() : Basis.Identity;

	/// <summary>The basis a bound text's node carries before any host write on it: the cancel of its chain.</summary>
	public static Basis TextBasisOf(Node node) => Engine_UiTextPlacement.Cancelling(TextChainOf(node));

	/// <summary>Records a node's guest state without re-placing anything (the builder, a fresh clone).</summary>
	public static void Stamp(Node node, Basis basis, Vector3 scale)
	{
		Put(node, BasisMeta, basis != Basis.Identity, basis);
		Put(node, ScaleMeta, scale.X < 0f || scale.Y < 0f || scale.Z < 0f, scale);
	}

	/// <summary>Records a freshly built node's guest state and, for a text, its chain: only what is not default.</summary>
	public static void StampBuilt(Node node, Basis basis, Vector3 scale, Basis? chain)
	{
		if (basis != Basis.Identity)
		{
			node.SetMeta(BasisMeta, basis);
		}

		if (scale.X < 0f || scale.Y < 0f || scale.Z < 0f)
		{
			node.SetMeta(ScaleMeta, scale);
		}

		if (chain is { } above && above != Basis.Identity)
		{
			node.SetMeta(ChainMeta, above);
		}
	}

	/// <summary>Records the chain a text node's basis cancels.</summary>
	public static void StampChain(Node node, Basis chain) => Put(node, ChainMeta, chain != Basis.Identity, chain);

	/// <summary>
	/// A writer of ELEMENT state has left <paramref name="basis"/> on a non-text node: record it and,
	/// when it changed, re-place every text below. <paramref name="scale"/> is the signed scale stated,
	/// null where the writer stated none.
	/// </summary>
	public static void Stated(Node3D node, Basis basis, Vector3? scale = null)
	{
		if (scale is { } signed)
		{
			Put(node, ScaleMeta, signed.X < 0f || signed.Y < 0f || signed.Z < 0f, signed);
		}

		if (GuestBasisOf(node) == basis)
		{
			return;
		}

		if (IsText(node))
		{
			Put(node, BasisMeta, basis != Basis.Identity, basis);
			return;
		}

		Put(node, BasisMeta, basis != Basis.Identity, basis);
		Basis below = ChainAbove(node) * basis;
		for (int i = 0, count = node.GetChildCount(); i < count; ++i)
		{
			Restate(node.GetChild(i), below);
		}
	}

	/// <summary>
	/// A host has set a clone root's guest basis (an art clone standing where its source stood, a HUD
	/// piece carrying its authored ancestors): record it and re-place the texts in the clone, the root
	/// included.
	/// </summary>
	public static void Rebase(Node3D root, Basis basis)
	{
		Basis above = ChainAbove(root);
		if (IsText(root))
		{
			// A text root: whatever basis the host gave the fresh clone is its source's, not a host
			// write of its own, so it takes the plain cancel of the chain it now stands under.
			Transform3D at = root.Transform;
			root.Transform = new Transform3D(Engine_UiTextPlacement.Cancelling(above), at.Origin);
			StampChain(root, above);
			return;
		}

		Put(root, BasisMeta, basis != Basis.Identity, basis);
		Restate(root, above);
	}

	/// <summary>The guest chain above a node: <c>guest_basis</c> multiplied down from the topmost ancestor.</summary>
	public static Basis ChainAbove(Node node)
	{
		Basis chain = Basis.Identity;
		for (Node? up = node.GetParent(); up is not null; up = up.GetParent())
		{
			if (up.HasMeta(BasisMeta))
			{
				chain = up.GetMeta(BasisMeta).AsBasis() * chain;
			}
		}

		return chain;
	}

	/// <summary>The guest chain through a node, its own guest basis included — a clone root that stands where it stood.</summary>
	public static Basis ChainThrough(Node node) => ChainAbove(node) * GuestBasisOf(node);

	private static void Restate(Node node, Basis chainAbove)
	{
		if (IsText(node))
		{
			var text = (Node3D)node;
			Basis old = TextChainOf(text);
			if (old != chainAbove)
			{
				Transform3D at = text.Transform;
				text.Transform = new Transform3D(Engine_UiTextPlacement.Restated(at.Basis, old, chainAbove), at.Origin);
				StampChain(text, chainAbove);
			}

			return;
		}

		Basis below = chainAbove * GuestBasisOf(node);
		for (int i = 0, count = node.GetChildCount(); i < count; ++i)
		{
			Restate(node.GetChild(i), below);
		}
	}

	private static void Put(Node node, StringName name, bool keep, Variant value)
	{
		if (keep)
		{
			node.SetMeta(name, value);
		}
		else if (node.HasMeta(name))
		{
			node.RemoveMeta(name);
		}
	}
}
