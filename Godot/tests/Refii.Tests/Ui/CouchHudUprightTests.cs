namespace Refii.Tests.Ui;

using GdUnit4;
using Godot;
using Refii.Titles.Fable2;
using Refii.Titles.Fable3;
using Refii.Ui;
using static GdUnit4.Assertions;

/// <summary>
/// Player two's mirrored half of a side-by-side split: a turned readout's pictures read upright in their
/// mirrored places, a piece holding text is never turned, a mod picture beside a turned piece keeps to the
/// same side of it, and the off-screen partner badge stands in a half's corner as far in as on the shared
/// screen (Engine_HudMarkerBounds). Pure.
/// </summary>
[TestSuite]
public class CouchHudUprightTests
{
	[TestCase]
	public void FableTwosIconsReadUprightAndItsBarsTurn()
	{
		// hud.bgf: PlayerHealth.HealthAndMana.Health.{Bar, Icon.{Component.Base, Heart}, BarMax};
		// SpellCharging.Group.SpellN.{Circles.*, Icon}.
		AssertThat(Fable2HudLayout.Instance.ReadsUpright("Icon")).IsTrue();
		AssertThat(Fable2HudLayout.Instance.ReadsUpright("Bar")).IsFalse();
		AssertThat(Fable2HudLayout.Instance.ReadsUpright("BarEnd")).IsFalse();
		AssertThat(Fable2HudLayout.Instance.ReadsUpright("BarMax")).IsFalse();
		AssertThat(Fable2HudLayout.Instance.ReadsUpright("charging")).IsFalse();
		AssertThat(Fable3HudLayout.Instance.ReadsUpright("Icon")).IsFalse();
	}

	[TestCase]
	public void OnlyATextlessGroupThatDoesNotKeepItsOrderTurns()
	{
		AssertThat(Engine_HudLayout.Turns("group.PlayerHealth.PlayerHealth", false, false)).IsTrue();
		AssertThat(Engine_HudLayout.Turns("group.SpellCharging.SpellCharging", false, false)).IsTrue();
		AssertThat(Engine_HudLayout.Turns("group.PlayerHealth.PlayerHealth", false, true)).IsFalse();
		AssertThat(Engine_HudLayout.Turns("group.Some.Thing", true, false)).IsFalse();
		AssertThat(Engine_HudLayout.Turns("slidetoggle.DPadLeft.left", false, false)).IsFalse();
	}

	[TestCase]
	public void AFollowerBesideATurnedPieceKeepsToItsOuterSide()
	{
		// spell_weaving's partner icon: 30 wide, 34 left of the column's left edge (the outer side in
		// player one's half). In player two's half the column is turned over at the right edge.
		const float width = 30f, offset = -34f, column = 54f;
		float mirroredColumnLeft = Engine_HudLayout.Reflect(-550f, column);
		float left = Engine_HudLayout.FollowTurned(mirroredColumnLeft, column, offset, width);
		AssertThat(left).IsEqualApprox(mirroredColumnLeft + column + 4f, 0.001f);

		// Reflected as a whole, the follower lands where player one's sits, the other way round.
		float playerOnes = -550f + offset;
		AssertThat(Engine_HudLayout.Reflect(left, width)).IsEqualApprox(playerOnes, 0.001f);
	}

	private static Rect2 OwnExtentBounds(Vector2 extent)
	{
		// The rule as it stood: the guest's margins taken from the seat's own extent.
		float unit = extent.Y / 720f;
		float left = (-extent.X * 0.5f) + (extent.X * 0.1f) + (10f * unit);
		float right = (extent.X * 0.5f) - (extent.X * 0.09f) - (10f * unit);
		float top = (extent.Y * 0.5f) - (extent.Y * 0.1f) - (40f * unit);
		float bottom = (-extent.Y * 0.5f) + (extent.Y * 0.09f);
		return new Rect2(left, bottom, right - left, top - bottom);
	}

	[TestCase]
	public void AWholeWindowKeepsTheGuestsMarginsOnItsOwnExtent()
	{
		foreach (Vector2 window in new[] { new Vector2(1920f, 1080f), new Vector2(3440f, 1440f), new Vector2(1024f, 768f) })
		{
			Vector2 extent = Engine_HudLayout.CanvasExtent(window);
			Rect2 now = Engine_HudMarkerBounds.Of(extent, extent);
			Rect2 was = OwnExtentBounds(extent);
			AssertThat(now.Position.X).IsEqualApprox(was.Position.X, 0.001f);
			AssertThat(now.Position.Y).IsEqualApprox(was.Position.Y, 0.001f);
			AssertThat(now.End.X).IsEqualApprox(was.End.X, 0.001f);
			AssertThat(now.End.Y).IsEqualApprox(was.End.Y, 0.001f);
		}
	}

	[TestCase]
	public void AHalfIsInsetFromItsEdgesByTheSharedScreensMargins()
	{
		var window = new Vector2(1920f, 1080f);
		Vector2 screen = Engine_HudLayout.CanvasExtent(window);
		Rect2 shared = Engine_HudMarkerBounds.Of(screen, screen);

		foreach (Vector2 size in new[] { new Vector2(960f, 1080f), new Vector2(1920f, 540f) })
		{
			Vector2 half = Engine_HudLayout.CanvasExtent(size);
			Rect2 bounds = Engine_HudMarkerBounds.Of(half, screen);

			// Each margin, measured in from the half's own edge, is the shared screen's.
			AssertThat(bounds.Position.X + (half.X * 0.5f)).IsEqualApprox(shared.Position.X + (screen.X * 0.5f), 0.001f);
			AssertThat((half.X * 0.5f) - bounds.End.X).IsEqualApprox((screen.X * 0.5f) - shared.End.X, 0.001f);
			AssertThat(bounds.Position.Y + (half.Y * 0.5f)).IsEqualApprox(shared.Position.Y + (screen.Y * 0.5f), 0.001f);
			AssertThat((half.Y * 0.5f) - bounds.End.Y).IsEqualApprox((screen.Y * 0.5f) - shared.End.Y, 0.001f);
		}
	}

	[TestCase]
	public void ASideBySideHalfsBottomCornerNoLongerClimbsOntoTheDpad()
	{
		// The side-by-side half of a 1920x1080 window: its own extent is 960x1080 (narrower than 4:3,
		// so taller), and the d-pad stands at the same design units from its bottom-left corner as on
		// the shared screen. The badge's lowest point was 9% of the half's height up; it is now 9% of
		// the shared screen's, as on the shared screen.
		Vector2 screen = Engine_HudLayout.CanvasExtent(new Vector2(1920f, 1080f));
		Vector2 half = Engine_HudLayout.CanvasExtent(new Vector2(960f, 1080f));
		Rect2 was = OwnExtentBounds(half);
		Rect2 now = Engine_HudMarkerBounds.Of(half, screen);
		float wasUp = was.Position.Y + (half.Y * 0.5f);
		float nowUp = now.Position.Y + (half.Y * 0.5f);
		AssertThat(wasUp).IsGreater(nowUp + 30f);
		AssertThat(nowUp).IsEqualApprox(screen.Y * 0.09f, 0.001f);

		// A point behind the camera, pushed to the bottom-right, lands in player two's corner.
		Vector2 pinned = Engine_HudMarkerBounds.Clamp(new Vector2(100000f, -100000f), half, screen);
		AssertThat(pinned.X).IsEqualApprox(now.End.X, 0.001f);
		AssertThat(pinned.Y).IsEqualApprox(now.Position.Y, 0.001f);
	}
}
