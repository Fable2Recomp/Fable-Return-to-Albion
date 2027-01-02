namespace Refii.Tests.Ui;

using GdUnit4;
using static GdUnit4.Assertions;
using Godot;
using Refii.Ui;

/// <summary>
/// The part of the canvas a single previewed model is drawn at (<see cref="Engine_UiFigureStage.CropFor"/>).
/// Pure arithmetic — no Godot node is built.
/// </summary>
[TestSuite]
public class UiFigureStageCropTests
{
	private static readonly Vector2I Screen = new(3840, 2160);

	/// <summary>The visible canvas in canvas units, square pixels: 3 pixels to a unit.</summary>
	private static readonly Vector2 Canvas = new(1280f, 720f);

	private const float Plane = Engine_UiFigureStage.CanvasPlaneDistance;

	/// <summary>An item card's model needs a small share of a 4K view, not all of it.</summary>
	[TestCase]
	public void AnItemTakesASmallPartOfTheScreen()
	{
		Rect2I part = Engine_UiFigureStage.CropFor(new Vector3(0f, 0f, -Plane), Vector3.One * 1.5f, Canvas, Screen);
		AssertThat((long)part.Size.X * part.Size.Y * 6L).IsLess((long)Screen.X * Screen.Y);
	}

	/// <summary>Every corner of the model's box, near and far, lands inside the part on both axes.</summary>
	[TestCase]
	public void ThePartHoldsTheWholeModel()
	{
		foreach (Vector3 centre in new[]
		{
			new Vector3(0f, 0f, -Plane), new Vector3(3f, 2f, -Plane), new Vector3(-4f, -1f, -36f),
			new Vector3(0.5f, -2f, -44f), new Vector3(-6f, 3f, -Plane),
		})
		{
			foreach (Vector3 half in new[] { Vector3.One * 0.2f, Vector3.One * 1.7f, new Vector3(0.4f, 1.6f, 0.9f) })
			{
				Rect2I part = Engine_UiFigureStage.CropFor(centre, half, Canvas, Screen);
				for (int corner = 0; corner < 8; ++corner)
				{
					Vector3 at = centre + half * new Vector3(
						(corner & 1) == 0 ? 1f : -1f,
						(corner & 2) == 0 ? 1f : -1f,
						(corner & 4) == 0 ? 1f : -1f);
					Vector2 pixel = Pixel(at);
					AssertThat(pixel.X).IsBetween(part.Position.X, part.End.X);
					AssertThat(pixel.Y).IsBetween(part.Position.Y, part.End.Y);
				}
			}
		}
	}

	/// <summary>A model as large as the screen, or one reaching the camera, takes the whole view.</summary>
	[TestCase]
	public void TooLargeFallsBackToTheWholeView()
	{
		var whole = new Rect2I(Vector2I.Zero, Screen);
		AssertThat(Engine_UiFigureStage.CropFor(new Vector3(0f, 0f, -Plane), Vector3.One * 12f, Canvas, Screen)).IsEqual(whole);
		AssertThat(Engine_UiFigureStage.CropFor(new Vector3(0f, 0f, -1f), Vector3.One, Canvas, Screen)).IsEqual(whole);
		AssertThat(Engine_UiFigureStage.CropFor(new Vector3(0f, 0f, -Plane), Vector3.Zero, Canvas, Screen)).IsEqual(whole);
	}

	/// <summary>
	/// A posed figure's box follows its bones, not the pose it was bound in, and keeps room for
	/// what stands off them: arms spread when bound and hanging now, a tail behind.
	/// </summary>
	[TestCase]
	public void APosedFigureIsHeldByItsBones()
	{
		Vector3[] bound = { new(-0.8f, 1.5f, 0f), new(0.8f, 1.5f, 0f), new(0f, 0.1f, 0f), new(0f, 1.7f, 0f) };
		Vector3[] hanging = { new(-0.3f, 0.8f, 0f), new(0.3f, 0.8f, 0f), new(0f, 0.1f, 0f), new(0f, 1.7f, 0f) };
		var mesh = new Aabb(new Vector3(-0.9f, 0f, -0.6f), new Vector3(1.8f, 1.9f, 0.8f));

		Aabb box = Engine_UiFigureStage.PosedBounds(hanging, bound, mesh);
		AssertThat(box.Size.X).IsLess(mesh.Size.X + 0.05f);
		AssertThat(box.HasPoint(new Vector3(0f, 0.9f, -0.59f))).IsTrue();
		AssertThat(box.HasPoint(new Vector3(0f, 1.9f, 0f))).IsTrue();
		AssertThat(Engine_UiFigureStage.PosedBounds(default, bound, mesh)).IsEqual(mesh);
	}

	/// <summary>A figure breathing across a size step keeps its view; one that outgrows it, or shrinks far, does not.</summary>
	[TestCase]
	public void ASmallChangeKeepsTheSize()
	{
		var held = new Vector2I(640, 1024);
		var part = new Rect2I(100, 200, 512, 960);
		Rect2I kept = Engine_UiFigureStage.KeepSize(part, held);
		AssertThat(kept.Size).IsEqual(held);
		AssertThat(kept.Encloses(part)).IsTrue();

		var taller = new Rect2I(100, 200, 512, 1088);
		AssertThat(Engine_UiFigureStage.KeepSize(taller, held)).IsEqual(taller);
		var small = new Rect2I(100, 200, 128, 128);
		AssertThat(Engine_UiFigureStage.KeepSize(small, held)).IsEqual(small);
	}

	/// <summary>Where a stage point falls on the whole view: 100 units a metre at the canvas plane.</summary>
	private static Vector2 Pixel(Vector3 at)
	{
		float units = Plane / -at.Z / Engine_UiFigureStage.MetresPerCanvasUnit;
		return new Vector2(Screen.X * 0.5f + at.X * units * 3f, Screen.Y * 0.5f - at.Y * units * 3f);
	}
}
