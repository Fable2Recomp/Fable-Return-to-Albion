namespace Refii.Titles.Fable2;

using Refii.Ui;

/// <summary>
/// Input cadence for the options screen's page level. The page is Godot's record
/// (<see cref="Engine_UiOptionsPending"/>): this supplies the auto-repeat the guest's stick translator
/// would and steps the record; the record posts the guest's setters as levers. Each axis has its own
/// clock, on the page widgets' repeat numbers.
/// </summary>
public sealed class Engine_UiScreenLevel
{
	private Engine_UiNavigationClock? _vertical;

	private Engine_UiNavigationClock? _horizontal;

	private string _page = string.Empty;

	private int _dragRow = -1;

	/// <summary>The row the pointer is walking the cursor to, or -1.</summary>
	private int _walkTarget = -1;

	/// <summary>A clock on the page gate's repeat numbers, not the menu's.</summary>
	private static Engine_UiNavigationClock PageClock() => new()
	{
		FirstInterval = Engine_UiScreenInput.PageFirstRepeat,
		SubsequentInterval = Engine_UiScreenInput.PageRepeat,
	};

	public void Drive(Engine_UiSurfaceInput input)
	{
		Follow();
		_vertical ??= PageClock();
		_horizontal ??= PageClock();

		for (int step = _vertical.Steps(input.Direction, input.Delta);
			step > 0; --step)
		{
			Send(input.Direction < 0 ? Engine_UiScreenInput.Up : Engine_UiScreenInput.Down);
		}

		for (int step = _horizontal.Steps(input.Horizontal, input.Delta);
			step > 0; --step)
		{
			Send(input.Horizontal < 0 ? Engine_UiScreenInput.Left : Engine_UiScreenInput.Right);
		}

		if (input.Accept)
		{
			Send(Engine_UiScreenInput.Select);
		}
		else if (input.Back)
		{
			Send(Engine_UiScreenInput.Back);
		}
	}

	/// <summary>Resets the pointer's drag and walk when the open page changes.</summary>
	private void Follow()
	{
		string page = Engine_UiOptionsPending.Page;
		if (page != _page)
		{
			_page = page;
			_dragRow = -1;
			_walkTarget = -1;
		}
	}

	/// <summary>One code to the open page's record.</summary>
	private static void Send(uint code) => Engine_UiOptionsPending.Track(code);

	// ---------------------------------------------------------------------------------------
	// THE MOUSE ON AN OPTIONS PAGE
	// ---------------------------------------------------------------------------------------
	//
	// The pointer steps the same record the keys do.
	// Hovering a row walks the cursor to it; a click or drag on a slider steps it to the point
	// under the pointer; a pickbox steps back on its left half and forward on its right; the
	// wheel over a value row steps it; the page's A and B prompts commit and cancel. Every other
	// click is taken, so a stray one cannot commit the page.

	/// <summary>One frame of the pointer on the open page the options template draws in <paramref name="view"/>.</summary>
	public void Pointer(Engine_UiOptionsPageView view, double delta)
	{
		Follow();
		if (!Engine_UiOptionsPending.Open || Engine_UiPointer.Canvas is not { } at)
		{
			return;
		}

		bool left = Engine_UiPointer.TakeLeft();
		int wheel = Engine_UiPointer.TakeWheel();
		Walk();

		// A slider drag holds its row while the button is down, wherever the pointer goes.
		if (_dragRow >= 0)
		{
			if (Godot.Input.IsMouseButtonPressed(Godot.MouseButton.Left))
			{
				SetSlider(view, _dragRow, at);
				return;
			}

			_dragRow = -1;
		}

		if (left && view.PromptAt(at) is { } accept)
		{
			Send(accept ? Engine_UiScreenInput.Select : Engine_UiScreenInput.Back);
			return;
		}

		if (Engine_UiHostOptionsPage.Current is { } host && wheel != 0)
		{
			WalkTo(System.Math.Clamp(Engine_UiOptionsPending.Row - wheel, 0, host.Count - 1));
			return;
		}

		int row = view.RowAt(at);
		if (row < 0)
		{
			return;
		}

		if (Engine_UiPointer.Moved || left || wheel != 0)
		{
			WalkTo(row);
		}

		// A value step lands on the cursor's row: none goes out until the cursor is on this one.
		if (Engine_UiOptionsPending.Row != row)
		{
			return;
		}

		bool slider = Engine_UiOptionsPending.SliderValue(row) is not null;
		if (left)
		{
			if (slider)
			{
				_dragRow = row;
				SetSlider(view, row, at);
			}
			else if (view.ValueBounds(row) is { } bounds)
			{
				Step(at.X < bounds.GetCenter().X ? -1 : 1);
			}
		}

		if (wheel != 0)
		{
			// Wheel up raises the value, as on a PC slider or spinner.
			for (int i = 0; i < System.Math.Abs(wheel); ++i)
			{
				Step(wheel < 0 ? 1 : -1);
			}
		}
	}

	/// <summary>Starts walking the cursor to <paramref name="row"/>.</summary>
	private void WalkTo(int row)
	{
		_walkTarget = row;
		Walk();
	}

	/// <summary>
	/// One step per row the cursor has still to move; the record moves at once, so the walk
	/// completes here unless the cursor is at its last row.
	/// </summary>
	private void Walk()
	{
		for (int i = 0; i < 32 && _walkTarget >= 0 && Engine_UiOptionsPending.Row != _walkTarget; ++i)
		{
			int before = Engine_UiOptionsPending.Row;
			Send(_walkTarget < before ? Engine_UiScreenInput.Up : Engine_UiScreenInput.Down);
			if (Engine_UiOptionsPending.Row == before)
			{
				return;
			}
		}

		_walkTarget = -1;
	}

	/// <summary>One value step on the cursor's row.</summary>
	private static void Step(int direction) =>
		Send(direction < 0 ? Engine_UiScreenInput.Left : Engine_UiScreenInput.Right);

	/// <summary>
	/// Steps a slider to the level under the pointer, in the widget's own steps. Nothing until the
	/// cursor is on the row — a step lands on the cursor's widget.
	/// </summary>
	private void SetSlider(Engine_UiOptionsPageView view, int row, Godot.Vector2 at)
	{
		if (view.SliderLevelAt(row, at) is not { } wanted ||
			Engine_UiOptionsPending.SliderValue(row) is not { } value)
		{
			return;
		}

		WalkTo(row);
		if (Engine_UiOptionsPending.Row != row)
		{
			return;
		}

		int steps = Godot.Mathf.RoundToInt((wanted - value) / Engine_UiOptionsPending.SliderStep);
		for (int i = 0; i < System.Math.Abs(steps); ++i)
		{
			Step(steps < 0 ? -1 : 1);
		}
	}
}
