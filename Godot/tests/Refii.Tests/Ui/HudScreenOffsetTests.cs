namespace Refii.Tests.Ui;

using GdUnit4;
using Godot;
using Refii.Ui;
using static GdUnit4.Assertions;

/// <summary>
/// A world sprite the guest placed on its own screen (Engine_HudScreenOffset): one screen keeps the stated
/// anchor untouched, a split half places it at its own projection of the target plus the guest's offset in
/// the half's seat units, and the rule lands where the stated anchor lands through the guest's own camera.
/// Pure arithmetic on Godot's value types; no Godot object is built.
/// </summary>
[TestSuite]
public class HudScreenOffsetTests
{
	private static readonly Engine_HudScreenOffset.Stated Placed =
		new(new Vector3(10f, 20f, 3f), new Vector2(-48f, 30f), 720f);

	/// <summary>One screen: the stated anchor and no nudge, with or without a stated placement.</summary>
	[TestCase]
	public void OneScreenKeepsTheStatedAnchor()
	{
		var anchor = new Vector3(1f, 2f, 3f);
		Engine_UiSeats.Frame whole = Engine_UiSeats.Of(new Vector2(1920f, 1080f), Engine_UiSeats.Seat.Whole);
		foreach (Engine_HudScreenOffset.Stated? stated in new Engine_HudScreenOffset.Stated?[] { null, Placed })
		{
			(Vector3 at, Vector2 nudge) = Engine_HudScreenOffset.For(false, anchor, stated, whole);
			AssertThat(at == anchor).IsTrue();
			AssertThat(nudge == Vector2.Zero).IsTrue();
		}
	}

	/// <summary>A split half with nothing stated (any icon but a placed one): the stated anchor, no nudge.</summary>
	[TestCase]
	public void AHalfWithoutAPlacementKeepsTheStatedAnchor()
	{
		var anchor = new Vector3(1f, 2f, 3f);
		var half = new Engine_UiSeats.Frame(Engine_UiSeats.Seat.PlayerTwo, new Vector2(1280f, 1440f),
			new Vector2(1280f, 0f), new Vector2(474f, 0f), 0.6667f);
		(Vector3 at, Vector2 nudge) = Engine_HudScreenOffset.For(true, anchor, null, half);
		AssertThat(at == anchor).IsTrue();
		AssertThat(nudge == Vector2.Zero).IsTrue();

		(at, nudge) = Engine_HudScreenOffset.For(true, anchor, Placed with { Height = 0f }, half);
		AssertThat(at == anchor).IsTrue();
		AssertThat(nudge == Vector2.Zero).IsTrue();
	}

	/// <summary>
	/// A split half takes the target and the guest's offset at the half's units per guest pixel, y flipped onto
	/// the canvas (guest pixels run down, the canvas up).
	/// </summary>
	[TestCase]
	public void AHalfTakesTheTargetAndTheGuestsOffset()
	{
		var half = new Engine_UiSeats.Frame(Engine_UiSeats.Seat.PlayerTwo, new Vector2(1280f, 1440f),
			new Vector2(1280f, 0f), new Vector2(474f, 0f), 0.6667f);
		float unit = half.UnitsPerGuestPixel(720f);
		(Vector3 at, Vector2 nudge) = Engine_HudScreenOffset.For(true, new Vector3(1f, 2f, 3f), Placed, half);
		AssertThat(at == Placed.Target).IsTrue();
		AssertThat(nudge.X).IsEqual(-48f * unit);
		AssertThat(nudge.Y).IsEqual(-30f * unit);
		AssertThat(Engine_HudScreenOffset.Nudge(new Vector2(30f, -20f), 0.5f) == new Vector2(15f, 10f)).IsTrue();
	}

	/// <summary>
	/// THE RULE IS THE GUEST'S SCREEN POINT. Through a camera that shows the guest's frame over the window's
	/// height, the target's place plus the nudge is the place of the guest's own screen point (target pixel plus
	/// the offset scaled to window pixels) — where the stated anchor, the unprojection of that point, lands.
	/// So the halves move the icon by the guest's offset, and one screen, which keeps the anchor, is unchanged.
	/// </summary>
	[TestCase]
	public void TheNudgeLandsOnTheGuestsScreenPoint()
	{
		foreach (Vector2 window in new[] { new Vector2(1920f, 1080f), new Vector2(2560f, 1440f), new Vector2(1280f, 720f) })
		{
			Engine_UiSeats.Frame whole = Engine_UiSeats.Of(window, Engine_UiSeats.Seat.Whole);
			var target = new Vector2(700f, 400f);
			Vector2 guestPoint = target + (Placed.Offset * (window.Y / Placed.Height));
			Vector2 expected = whole.FromPixel(guestPoint);
			Vector2 ruled = whole.FromPixel(target) + Engine_HudScreenOffset.Nudge(Placed.Offset, whole.UnitsPerGuestPixel(Placed.Height));
			AssertThat(Mathf.Abs(ruled.X - expected.X) < 1e-3f).IsTrue();
			AssertThat(Mathf.Abs(ruled.Y - expected.Y) < 1e-3f).IsTrue();
		}
	}

	/// <summary>A sprite states no nudge unless it is given one: every other sprite (Fable 2's, the mods') is placed at its anchor.</summary>
	[TestCase]
	public void ASpriteHasNoNudgeByDefault()
	{
		var sprite = new Engine_HudWorldSprites.Sprite(1u, 0u, Colors.White, 0u, Vector3.One, 1f, string.Empty, string.Empty);
		AssertThat(sprite.Nudge == Vector2.Zero).IsTrue();
	}
}
