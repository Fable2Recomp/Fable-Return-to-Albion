namespace Refii.Tests;

using GdUnit4;
using static GdUnit4.Assertions;
using Godot;
using Refii.Ui;

/// <summary>
/// When a sliding list swallows A. The guest's `WaitForInput` blocks on a set's `time_delay`, which only
/// folding rows in or out carries: a scroll never blocks, not even one that brings a row in at the edge.
/// </summary>
[TestSuite]
[RequireGodotRuntime]
public class FrontEndMenuPressGateTests
{
	private const int Folder = 5;

	private static Engine_FrontEndMenu List()
	{
		var menu = new Engine_FrontEndMenu();
		for (int i = 0; i < 20; ++i)
		{
			var row = new Engine_UiExpandableMenu.Item($"Row{i}", $"Row{i}") { Command = $"Run:{i}" };
			if (i == Folder)
			{
				for (int child = 0; child < 3; ++child)
				{
					row.Children.Add(new Engine_UiExpandableMenu.Item($"Child{child}", $"Child{child}")
						{ Command = $"RunChild:{child}" });
				}
			}

			menu.Add(row);
		}

		return menu;
	}

	/// <summary>Runs <paramref name="check"/> on a view in the tree whose clock only the test moves.</summary>
	private static void With(System.Action<Engine_FrontEndMenuView, Engine_FrontEndMenu> check)
	{
		var menu = List();
		var view = new Engine_FrontEndMenuView { ProcessMode = Node.ProcessModeEnum.Disabled };
		view.Bind(menu);
		((SceneTree)Engine.GetMainLoop()).Root.AddChild(view);
		try
		{
			check(view, menu);
		}
		finally
		{
			view.Free();
		}
	}

	private static float LeftmostRow(Engine_FrontEndMenuView view)
	{
		float left = float.PositiveInfinity;
		foreach (Node child in view.GetChildren())
		{
			if (child is Node3D { Visible: true } row)
			{
				left = Mathf.Min(left, row.Position.X);
			}
		}

		return left;
	}

	private static void PutCursorOn(Engine_FrontEndMenuView view, Engine_FrontEndMenu menu, string name)
	{
		menu.Highlight(name);
		view.Refresh();
	}

	[TestCase]
	public void AListThatJustAppearedTakesThePress() => With((view, menu) =>
		AssertThat(view.Activate()).IsEqual("Run:0"));

	[TestCase]
	public void AScrollThatBringsARowInTakesThePress() => With((view, menu) =>
	{
		view._Process(1.0);
		for (int i = 1; i < 12; ++i)
		{
			if (i == Folder)
			{
				continue;
			}

			PutCursorOn(view, menu, $"Row{i}");
			AssertThat(view.Sliding).IsTrue();
			AssertThat(view.Activate()).OverrideFailureMessage($"row {i}").IsEqual($"Run:{i}");
		}
	});

	[TestCase]
	public void AFoldSwallowsThePressForItsDelayAndNoLonger() => With((view, menu) =>
	{
		PutCursorOn(view, menu, $"Row{Folder}");
		view._Process(1.0);

		AssertThat(view.Activate()).IsNull();
		AssertThat(menu.Highlighted!.Name).IsEqual("Child0");
		AssertThat(LeftmostRow(view) < Engine_UiMenuConstants.Slots[0].Position.X - 300f)
			.OverrideFailureMessage("the children fly in from the left").IsTrue();
		AssertThat(view.Activate()).IsNull();
		view._Process(Engine_UiMenuConstants.AnimateInTime / 2);
		AssertThat(view.PressGated).IsTrue();
		view._Process(Engine_UiMenuConstants.AnimateInTime);
		AssertThat(view.Sliding).IsTrue();
		AssertThat(view.Activate()).IsEqual("RunChild:0");

		view._Process(1.0);
		AssertThat(view.Back()).IsTrue();
		AssertThat(view.PressGated).IsTrue();
		view._Process(Engine_UiMenuConstants.AnimateOutTime * 1.5);
		AssertThat(view.PressGated).IsFalse();
	});

	[TestCase]
	public void AScrollDuringAFoldLeavesTheGateUp() => With((view, menu) =>
	{
		PutCursorOn(view, menu, $"Row{Folder}");
		view._Process(1.0);
		view.Activate();
		PutCursorOn(view, menu, "Child1");
		AssertThat(view.Activate()).IsNull();
		view._Process(Engine_UiMenuConstants.AnimateInTime * 1.5);
		AssertThat(view.Activate()).IsEqual("RunChild:1");
	});
}
