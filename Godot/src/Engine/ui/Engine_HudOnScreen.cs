namespace Refii.Ui;

/// <summary>
/// WHETHER A HUD PIECE IS ON SCREEN, as the view's report names it (Engine_HudView's
/// <c>visible</c> line): its node stands, and — when its binding holds meshes — at least one of
/// them was left renderable by the frame's resolve (Engine_UiCloneBinding.LitCount). A piece whose
/// every mesh sits at opacity 0 is culled whole though its node stands: the health readout under
/// the guest's timed fade on its trunk (`HealthAndMana.Health`) until a <c>hud_hold</c> lifts it.
/// A piece with no bound mesh (a text label the view paints itself) is its node's word.
/// </summary>
/// <remarks>Pure: no Godot. One direction only — a lit mesh may still be faded by an opacity track
/// later in the frame, so "on screen" is the most it can be; "off" is certain.</remarks>
public static class Engine_HudOnScreen
{
	/// <summary>Whether a piece is on screen: <paramref name="nodeVisible"/>, and some of its <paramref name="meshes"/> <paramref name="lit"/>.</summary>
	public static bool Shows(bool nodeVisible, int meshes, int lit) => nodeVisible && (meshes <= 0 || lit > 0);

	/// <summary>Up but faded to nothing: its node stands and every one of its meshes is culled at opacity 0.</summary>
	public static bool FadedOut(bool nodeVisible, int meshes, int lit) => nodeVisible && meshes > 0 && lit <= 0;

	/// <summary>
	/// Whether a text label is drawn: visible in the tree, not culled, and not faded out. The binding culls a
	/// label at opacity 0 by its <paramref name="layers"/> (0) and skips the opacity write
	/// (Engine_UiCloneBinding.Apply), so a culled label's <paramref name="opacity"/> is whatever it last held —
	/// null (never written, the shader's 1) on a label given its string while dark.
	/// </summary>
	public static bool TextDrawn(bool visibleInTree, uint layers, float? opacity) =>
		visibleInTree && layers != 0u && opacity is not < 0.05f;
}
