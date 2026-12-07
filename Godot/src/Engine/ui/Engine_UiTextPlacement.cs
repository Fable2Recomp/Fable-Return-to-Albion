namespace Refii.Ui;

using Godot;

/// <summary>
/// Where a text element's glyphs stand: at the element's WORLD translation, never scaled or turned
/// by its own <c>scale</c>/<c>rotation</c> nor by any ancestor element's.
/// </summary>
/// <remarks>
/// The world matrix: the scene walk concatenates parent × local and stores it at element+0x7C
/// (Fable 2 TU1 sub_8229E250 0x8229E2D8..0x8229E300 <c>addi r4, r30, 0x3C</c> / <c>bl sub_8229DEA0</c>
/// / <c>addi r11, r30, 0x7C</c> / <c>memcpy</c>; disc sub_8229DEE0 0x8229DF68; Fable 3 TU3 sub_821C9830
/// 0x821C98B8; disc sub_821C97C0 0x821C9848). The render engine's per-element pass hands exactly
/// that matrix to the asset: vf31 <c>addi r27, r30, 0x7C</c> / <c>mr r5, r27</c> / <c>lwz r4, 0(r30)</c>
/// then vf5 <c>lwz r10, 0x10(r11)</c> / <c>bctr</c> — CTextAsset slot 4 (Fable 2 TU1 0x82227054 /
/// 0x82227030, disc 0x82227174 / 0x82227150; Fable 3 TU3 0x82204B38 / 0x822048E8, disc 0x822052C0 /
/// 0x82205070). Slot 4 reads the translation row and nothing else: Fable 2 TU1 sub_82871340
/// (<c>li r11, 0x34</c> / <c>li r10, 0x30</c> / <c>li r7, 0x38</c> + <c>lvlx</c>, stored at T+0x20),
/// disc sub_82818398; Fable 3 TU3 sub_82B7B6A0, disc sub_82B46480 (<c>lfs 0x30</c> / <c>0x34</c> /
/// <c>0x38(r4)</c> → T+0x20). The glyph size comes from the font and the two per-axis multipliers the
/// type-5 draw overwrites with <c>screen height × 1/720</c> (Fable 2 TU1 0x822272DC / 0x822272E4, disc
/// 0x822273FC / 0x82227404; Fable 3 TU3 0x82212758 / 0x82212760, disc 0x822135D0 / 0x822135D8).
/// <para>
/// In Godot a text node is a child of its parent element's node, so it inherits the parent chain's
/// basis. Its local basis is the inverse of the GUEST chain above it (<see cref="Engine_UiElementBasis"/>):
/// the guest's scale and rotation cancel on the glyphs, a HOST transform on the same nodes (a seat,
/// the HUD's canvas factor) still applies, and the local origin keeps the node at the element's world
/// translation. Its own translation is <c>position − R·S·pivot</c> (sub_8229E4B8) with its own R·S.
/// </para>
/// <para>
/// A singular chain (an ancestor at scale 0) has no inverse. The 360 still draws the text at its
/// translation; a Godot child of a collapsed node cannot be drawn, so the text collapses with it
/// until the ancestor's scale leaves 0 (the intros that grow a group from 0).
/// </para>
/// </remarks>
public static class Engine_UiTextPlacement
{
	/// <summary>Below this |determinant| a guest chain is treated as collapsed.</summary>
	private const float Singular = 1e-12f;

	/// <summary>The transform a text element's node carries with no guest scale or rotation above it.</summary>
	public static Transform3D Placed(Transform3D element) => new(Basis.Identity, element.Origin);

	/// <summary>
	/// The transform a text element's node carries under a guest chain whose accumulated basis is
	/// <paramref name="chainAbove"/>: the element's origin, and the basis that cancels the chain.
	/// </summary>
	public static Transform3D Placed(Transform3D element, Basis chainAbove) =>
		new(Cancelling(chainAbove), element.Origin);

	/// <summary>The local basis that cancels a guest chain: its inverse; identity for a collapsed one.</summary>
	public static Basis Cancelling(Basis chain)
	{
		if (chain == Basis.Identity)
		{
			return Basis.Identity;
		}

		float determinant = chain.Determinant();
		if (!float.IsFinite(determinant) || Mathf.Abs(determinant) <= Singular)
		{
			return Basis.Identity;
		}

		Basis inverse = chain.Inverse();
		return inverse.X.IsFinite() && inverse.Y.IsFinite() && inverse.Z.IsFinite() ? inverse : Basis.Identity;
	}

	/// <summary>
	/// A placed text's basis moved from one guest chain to another, keeping whatever the HOST put on
	/// the node itself (a line fitted smaller to its page): <c>cancel(new) · old · current</c>.
	/// </summary>
	public static Basis Restated(Basis current, Basis oldChain, Basis newChain)
	{
		if (oldChain == newChain)
		{
			return current;
		}

		Basis own = Cancelling(oldChain) == Basis.Identity && oldChain != Basis.Identity
			? Basis.Identity
			: oldChain * current;
		return Cancelling(newChain) * own;
	}
}
