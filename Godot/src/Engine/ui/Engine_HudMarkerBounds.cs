using Godot;

namespace Refii.Ui;

/// <summary>
/// Where an off-screen co-op marker (the partner hero's badge, types 52/53) may stand in a seat. The guest
/// pins it inside its viewport rect (x0, y0, x1, y1) less margins taken from that rect (TU1 `sub_82824BD0`:
/// x0 + 0.1w + 10 at 0x82824C2C, y0 + 0.1h + 40 at 0x82824C58, x1 - 0.1(x1 - x0 - 0.1w) - 10 at 0x82824C94,
/// y1 - 0.1(y1 - y0 - 0.1h) at 0x82824C30; the fixed terms in its 720-line pixels). Its viewport is the one
/// shared screen. A split half is that screen cut in two: the margins are the WINDOW's, kept at the HUD's
/// scale and measured in from the half's own edges, so a pinned badge stands against the half's HUD (the
/// d-pad bottom-left, the readout top-left) where it stands against them on the shared screen. Measured
/// from the half's own extent the percentages shrink across a narrow half and grow down a tall one, and a
/// bottom corner lands on the d-pad. A whole window is its own screen and is unchanged.
/// </summary>
public static class Engine_HudMarkerBounds
{
	/// <summary>
	/// The rectangle a marker's point is clamped to, on <paramref name="seat"/>'s centre-origin canvas (+Y up):
	/// <paramref name="seat"/> is the seat's visible canvas extent, <paramref name="screen"/> the whole window's
	/// (<see cref="Engine_HudLayout.CanvasExtent"/> of each). Position is the bottom-left corner.
	/// </summary>
	public static Rect2 Of(Vector2 seat, Vector2 screen)
	{
		float unit = screen.Y / 720f;
		float hud = Engine_HudLayout.Scale(screen) > 0f
			? Engine_HudLayout.Scale(seat) / Engine_HudLayout.Scale(screen)
			: 1f;
		float left = ((screen.X * 0.1f) + (10f * unit)) * hud;
		float right = ((screen.X * 0.09f) + (10f * unit)) * hud;
		float top = ((screen.Y * 0.1f) + (40f * unit)) * hud;
		float bottom = screen.Y * 0.09f * hud;

		float x0 = (-seat.X * 0.5f) + left;
		float x1 = (seat.X * 0.5f) - right;
		float y0 = (-seat.Y * 0.5f) + bottom;
		float y1 = (seat.Y * 0.5f) - top;
		return new Rect2(x0, y0, Mathf.Max(x1 - x0, 0f), Mathf.Max(y1 - y0, 0f));
	}

	/// <summary>A seat canvas point held inside <see cref="Of"/>.</summary>
	public static Vector2 Clamp(Vector2 point, Vector2 seat, Vector2 screen)
	{
		Rect2 bounds = Of(seat, screen);
		return new Vector2(
			Mathf.Clamp(point.X, bounds.Position.X, bounds.End.X),
			Mathf.Clamp(point.Y, bounds.Position.Y, bounds.End.Y));
	}
}
