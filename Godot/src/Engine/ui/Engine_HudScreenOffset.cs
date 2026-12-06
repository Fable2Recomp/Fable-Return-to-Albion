using Godot;

namespace Refii.Ui;

/// <summary>
/// A world sprite the guest placed on ITS screen: it projected a target anchor through its one camera,
/// settled the sprite at a screen point off it, and turned that point back into the world anchor it
/// states. That anchor reads right only through the camera it was made with. A view of its own (a split
/// half) places the sprite instead at its own projection of the target, nudged by the guest's screen
/// offset in the view's seat units — the same rule the guest used, with the view's camera.
/// </summary>
public static class Engine_HudScreenOffset
{
	/// <summary>What the guest stated for one sprite.</summary>
	/// <param name="Target">The target anchor it projected, in guest world units.</param>
	/// <param name="Offset">The sprite's screen point minus the target's, in the guest camera's pixels (+Y down).</param>
	/// <param name="Height">The guest camera's viewport height, in those pixels.</param>
	public readonly record struct Stated(Vector3 Target, Vector2 Offset, float Height);

	/// <summary>
	/// An offset in the guest's pixels (+Y down) in seat canvas units (+Y up), at
	/// <paramref name="unitsPerGuestPixel"/> (<see cref="Engine_UiSeats.Frame.UnitsPerGuestPixel"/>).
	/// </summary>
	public static Vector2 Nudge(Vector2 guestPixels, float unitsPerGuestPixel) =>
		new(guestPixels.X * unitsPerGuestPixel, -guestPixels.Y * unitsPerGuestPixel);

	/// <summary>
	/// The anchor a sprite is projected from in one view and the nudge added to its place there. One
	/// screen keeps the stated anchor and no nudge: the window draws through the camera the guest made the
	/// anchor with, so the anchor already lands on the guest's screen point. A split half with a
	/// <paramref name="stated"/> placement takes the target and the guest's offset, scaled by
	/// <paramref name="frame"/>; without one, the stated anchor.
	/// </summary>
	public static (Vector3 Anchor, Vector2 Nudge) For(bool split, Vector3 anchor, Stated? stated, Engine_UiSeats.Frame frame) =>
		split && stated is { } placed && placed.Height > 0f
			? (placed.Target, Nudge(placed.Offset, frame.UnitsPerGuestPixel(placed.Height)))
			: (anchor, Vector2.Zero);
}
