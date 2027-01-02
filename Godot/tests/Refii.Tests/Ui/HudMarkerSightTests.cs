using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Refii.Ui;
using static GdUnit4.Assertions;

namespace Refii.Tests.Ui;

/// <summary>
/// The world cuts a marker per pixel: the marker shader looks each window pixel up in the scene's
/// depth, which was captured on the frame before (<see cref="Engine_HudSpriteView.Place"/>).
/// </summary>
[TestSuite]
public sealed class HudMarkerSightTests
{
	private static readonly Vector2 Window = new(1920f, 1080f);
	private static readonly Vector3 Point = new(0.7f, 0.4f, -6f);

	[TestCase(Engine_UiSeats.Seat.Whole)]
	[TestCase(Engine_UiSeats.Seat.PlayerTwo)]
	[RequireGodotRuntime]
	public async Task AMarkersPixelIsLookedUpWhereTheCaptureHasIt(Engine_UiSeats.Seat seat)
	{
		SceneTree tree = (SceneTree)Engine.GetMainLoop();
		Camera3D camera = new();
		tree.Root.AddChild(camera);
		Engine_UiSeats.Frame frame = Engine_UiSeats.Of(Window, seat);
		Engine_HudSpriteView view = new()
		{
			Camera = camera,
			Viewport = frame.Window,
			Frame = frame,
			Screen = Window,
		};

		view.Place(Point, clip: false);
		view.Projector.TryProject(Point, out Vector2 captured, out float capturedDepth);
		await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
		camera.Position = new Vector3(0.3f, 0f, 0.5f);
		Engine_HudWorldSprites.Placed? placed = view.Place(Point, clip: false);
		view.Projector.TryProject(Point, out Vector2 now, out _);
		camera.Free();

		AssertThat(now.DistanceTo(captured)).IsGreater(10f);
		AssertThat(placed.HasValue).IsTrue();
		Engine_HudWorldSprites.Placed at = placed.GetValueOrDefault();
		Vector2 windowUv = view.WindowPixel(now) / Window;
		Vector2 lookedUp = new(
			(windowUv.X * at.SightMap.X) + at.SightMap.Z,
			(windowUv.Y * at.SightMap.Y) + at.SightMap.W);
		AssertThat(lookedUp.DistanceTo(captured / view.Viewport)).IsLess(1e-4f);
		AssertThat(at.SightDepth).IsEqual(capturedDepth);
	}

	[TestCase]
	[RequireGodotRuntime]
	public void AViewWithoutACaptureLeavesItsMarkersWhole()
	{
		SceneTree tree = (SceneTree)Engine.GetMainLoop();
		Camera3D camera = new();
		tree.Root.AddChild(camera);
		Engine_HudSpriteView view = new()
		{
			Camera = camera,
			Viewport = Window,
			Frame = Engine_UiSeats.Of(Window, Engine_UiSeats.Seat.Whole),
			Screen = Window,
			TestSight = false,
		};

		Engine_HudWorldSprites.Placed? placed = view.Place(Point, clip: false);
		camera.Free();

		AssertThat(placed.GetValueOrDefault().SightDepth).IsEqual(0f);
	}
}
