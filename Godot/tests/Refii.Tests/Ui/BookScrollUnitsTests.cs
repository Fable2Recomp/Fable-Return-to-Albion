using GdUnit4;
using Godot;
using Refii.Ui;
using static GdUnit4.Assertions;

namespace Refii.Tests.Ui;

/// <summary>
/// A book page's scroll distance is measured on the canvas and applied to a node inside a group
/// that may be scaled, as the pause page's map legend is.
/// </summary>
[TestSuite]
public sealed class BookScrollUnitsTests
{
	[TestCase]
	[RequireGodotRuntime]
	public void ScrollingInAScaledGroupReachesTheLastLine()
	{
		SceneTree tree = (SceneTree)Engine.GetMainLoop();
		Node3D book = new() { Position = new Vector3(5f, 7f, 0f), Scale = Vector3.One * 2f };
		Node3D group = new() { Scale = Vector3.One * 0.8f };
		Node3D rows = new();
		tree.Root.AddChild(book);
		book.AddChild(group);
		group.AddChild(rows);
		Transform3D toCanvas = book.GlobalTransform.AffineInverse();

		rows.Position += Vector3.Up * Engine_UiOwnedBook.InParentUnits(rows, toCanvas, 100f);
		float moved = (toCanvas * rows.GlobalTransform).Origin.Y;
		book.Free();

		AssertThat(moved).IsEqualApprox(100f, 0.01f);
	}
}
