using System.Collections.Generic;
using Godot;

namespace Refii.Ui;

/// <summary>
/// THE OPTIONS TEMPLATE'S PAGE: heading, rows (label over a pickbox or a slider), the scroll window
/// and the A/B prompts, for every options category — the game's own pages and every host page.
/// </summary>
/// <remarks>
/// <para>Every piece is a clone of the title's authored art (<see cref="Engine_UiOptionsPageLayout"/>),
/// taken from the screen's pattern book as an asset and stood where the layout says, on the page leaf
/// the shown page names. The book's own copies of those elements are suppressed by the screen
/// template, so nothing of the authored placement draws.</para>
/// <para>The highlight is <see cref="Engine_UiOptionsPageModel.Strength"/>, restated on every
/// <see cref="Show"/>: the value art (caption, arrows, slider) of each row at its strength.</para>
/// </remarks>
public sealed partial class Engine_UiOptionsPageView : Node3D
{
	private sealed class Slot
	{
		public required Node3D Root { get; init; }
		public MeshInstance3D? Label { get; init; }
		public Node3D? Pick { get; init; }
		public MeshInstance3D? PickText { get; init; }

		/// <summary>The caption's own place in the cloned pickbox.</summary>
		public Vector3 PickTextAt { get; init; }
		public Node3D? Slider { get; init; }
		public Node3D? SliderGroup { get; init; }
		public Node3D? Pip { get; init; }
		public string ShownLabel = "\u0001";
		public string ShownCaption = "\u0001";
	}

	private Engine_UiTheme _art = null!;
	private Engine_UiOptionsPageLayout _layout = null!;
	private readonly List<Slot> _slots = new();
	private MeshInstance3D? _heading;
	private string _shownHeading = "\u0001";
	private Node3D? _accept;
	private Node3D? _cancel;
	private int _first;
	private int _count;

	/// <summary>The view on an options book: built once per book, moved to the leaf <paramref name="page"/> stands on.</summary>
	public static Engine_UiOptionsPageView? Stand(
		ref Engine_UiOptionsPageView? view, Engine_UiOwnedBook book, Engine_UiOptionsPageLayout layout, string page)
	{
		if (book.Book is not { } art || book.NodeFor(layout.LeafFor(page)) is not { } leaf)
		{
			return null;
		}

		if (view is null || !IsInstanceValid(view) || view.IsQueuedForDeletion())
		{
			view = new Engine_UiOptionsPageView { Name = "OptionsPage" };
			view.Build(art, layout);
		}

		if (view.GetParent() != leaf)
		{
			view.GetParent()?.RemoveChild(view);
			leaf.AddChild(view);
			view.Transform = Transform3D.Identity;
		}

		return view;
	}

	/// <summary>Clones the template's pieces out of <paramref name="art"/>.</summary>
	public void Build(Engine_UiTheme art, Engine_UiOptionsPageLayout layout)
	{
		_art = art;
		_layout = layout;
		_heading = Place(art.Art(layout.HeadingArt, keepAuthoredBasis: true), layout.HeadingX, layout.HeadingY) as MeshInstance3D;
		for (int i = 0; i < layout.Slots; ++i)
		{
			var root = new Node3D { Name = $"Row{i}" };
			AddChild(root);
			Node3D? pick = Prepare(art.Art(layout.PickArt, keepAuthoredBasis: true));
			Node3D? slider = Prepare(art.Art(layout.SliderArt, keepAuthoredBasis: true));
			Node3D? label = Prepare(art.Art(layout.LabelArt, keepAuthoredBasis: true));
			foreach (Node3D? part in new[] { label, pick, slider })
			{
				if (part is not null)
				{
					root.AddChild(part);
				}
			}

			Node3D? group = slider is null ? null : Find(slider, layout.SliderGroup);
			_slots.Add(new Slot
			{
				Root = root,
				Label = label as MeshInstance3D,
				Pick = pick,
				PickText = pick is null ? null : Find(pick, layout.PickText) as MeshInstance3D,
				PickTextAt = pick is not null && Find(pick, layout.PickText) is { } caption ? caption.Position : Vector3.Zero,
				Slider = slider,
				SliderGroup = group,
				Pip = group is null ? null : Find(group, layout.SliderPip),
			});
		}

		_accept = Place(art.Art(layout.AcceptArt, keepAuthoredBasis: true), layout.AcceptX, layout.AcceptY);
		_cancel = Place(art.Art(layout.CancelArt, keepAuthoredBasis: true), layout.CancelX, layout.CancelY);
		if (_accept is not null && Find(_accept, layout.AcceptText) is MeshInstance3D accept)
		{
			art.SetMeshText(accept, art.Resolve(layout.AcceptTag));
		}

		if (_cancel is not null && Find(_cancel, layout.CancelText) is MeshInstance3D cancel)
		{
			art.SetMeshText(cancel, art.Resolve(layout.CancelTag));
		}

		if (_heading is null || _slots.Exists(slot => slot.Label is null || slot.PickText is null || slot.Pip is null))
		{
			GD.PushWarning($"[options-page] the pattern book '{art.ArtSource}' lacks some of the template's art " +
				$"('{layout.HeadingArt}', '{layout.LabelArt}', '{layout.PickArt}', '{layout.SliderArt}')");
		}
	}

	/// <summary>Draws <paramref name="model"/>; hides the view for none.</summary>
	public void Show(Engine_UiOptionsPageModel? model)
	{
		Visible = model is not null;
		if (model is null)
		{
			_count = 0;
			return;
		}

		int slots = _slots.Count;
		_count = model.Count;
		_first = model.First(slots);
		if (_heading is not null)
		{
			Text(_heading, model.HeadingFor(slots), ref _shownHeading);
			Engine_UiSceneBuilder.RestateOpacity(_heading, 1f);
		}

		for (int i = 0; i < slots; ++i)
		{
			Slot slot = _slots[i];
			int row = _first + i;
			slot.Root.Visible = row < model.Count;
			if (!slot.Root.Visible)
			{
				continue;
			}

			Engine_UiOptionsRow shown = model.Row(row);
			bool pick = shown.Kind == Engine_UiOptionsRowKind.Pick;
			float x = _layout.X(model.Page, i);
			float labelY = _layout.LabelY(model.Page, i);
			if (slot.Label is not null)
			{
				slot.Label.Position = new Vector3(x, labelY, 0f);
				Text(slot.Label, shown.Label, ref slot.ShownLabel);
				Engine_UiSceneBuilder.RestateOpacity(slot.Label, 1f);
			}

			if (slot.Pick is not null)
			{
				slot.Pick.Visible = pick;
				slot.Pick.Position = new Vector3(x, _layout.ValueY(model.Page, i, Engine_UiOptionsRowKind.Pick), 0f);
				if (pick && slot.PickText is not null)
				{
					slot.PickText.Position = slot.PickTextAt - new Vector3(0f, _layout.CaptionDrop(model.Page, i), 0f);
					Text(slot.PickText, shown.Caption, ref slot.ShownCaption);
					Engine_UiSceneBuilder.RestateOpacity(slot.PickText, 1f);
				}
			}

			if (slot.Slider is not null)
			{
				slot.Slider.Visible = !pick;
				slot.Slider.Position = new Vector3(x, _layout.ValueY(model.Page, i, Engine_UiOptionsRowKind.Slider), 0f);
				if (!pick && slot.Pip is { } pip && !float.IsNaN(shown.Level))
				{
					float level = Mathf.Clamp(shown.Level, 0f, 1f);
					pip.Position = new Vector3((level * _layout.PipSpan) - _layout.PipOrigin, pip.Position.Y, pip.Position.Z);
				}
			}

			if ((pick ? slot.Pick : slot.Slider) is { } value)
			{
				Engine_UiSceneBuilder.RestateOpacity(value, model.StrengthOf(row));
			}
		}

		if (_accept is not null)
		{
			_accept.Visible = model.Open;
		}

		if (_cancel is not null)
		{
			_cancel.Visible = model.Open;
		}
	}

	/// <summary>The page's row under a canvas point — within the row's value height, anywhere across the page — or -1.</summary>
	public int RowAt(Vector2 at)
	{
		for (int i = 0; i < _slots.Count && _first + i < _count; ++i)
		{
			if (ValueBounds(_first + i) is { } bounds &&
				at.Y >= bounds.Position.Y - 6f && at.Y <= bounds.End.Y + 6f &&
				at.X >= bounds.Position.X - 460f && at.X <= bounds.End.X + 40f)
			{
				return _first + i;
			}
		}

		return -1;
	}

	/// <summary>The canvas bounds of a shown row's value (its pickbox or slider), or null.</summary>
	public Rect2? ValueBounds(int row)
	{
		if (SlotOf(row) is not { } slot)
		{
			return null;
		}

		Node3D? value = slot.Pick is { Visible: true } ? slot.Pick : slot.Slider;
		return value is not null && value.IsVisibleInTree() ? Engine_UiPointer.CanvasBounds(value) : null;
	}

	/// <summary>A shown slider row's group, whose local x the pip travels in, or null.</summary>
	public Node3D? SliderGroupOf(int row) =>
		SlotOf(row) is { Slider.Visible: true } slot ? slot.SliderGroup : null;

	/// <summary>The level a canvas point stands for on a slider row's bar, in steps of the layout's, or null.</summary>
	public float? SliderLevelAt(int row, Vector2 at)
	{
		if (SliderGroupOf(row) is not { } group)
		{
			return null;
		}

		Vector3 local = group.GlobalTransform.AffineInverse() * new Vector3(at.X, at.Y, group.GlobalPosition.Z);
		float level = Mathf.Clamp((local.X + _layout.PipOrigin) / _layout.PipSpan, 0f, 1f);
		return Mathf.Round(level * _layout.SliderSteps) / _layout.SliderSteps;
	}

	/// <summary>True on the drawn commit prompt, false on the cancel prompt, null elsewhere.</summary>
	public bool? PromptAt(Vector2 at)
	{
		foreach ((Node3D? prompt, bool accept) in new[] { (_accept, true), (_cancel, false) })
		{
			if (prompt is not null && prompt.IsVisibleInTree() &&
				Engine_UiPointer.CanvasBounds(prompt) is { } bounds && bounds.Grow(4f).HasPoint(at))
			{
				return accept;
			}
		}

		return null;
	}

	private Slot? SlotOf(int row)
	{
		int slot = row - _first;
		return Visible && row < _count && slot >= 0 && slot < _slots.Count && _slots[slot].Root.Visible
			? _slots[slot]
			: null;
	}

	private void Text(MeshInstance3D node, string display, ref string shown)
	{
		if (display != shown)
		{
			_art.SetMeshText(node, display);
			shown = display;
		}
	}

	/// <summary>Adds a clone to the view at a template position.</summary>
	private Node3D? Place(Node3D? clone, float x, float y)
	{
		if (Prepare(clone) is not { } part)
		{
			return null;
		}

		AddChild(part);
		part.Position = new Vector3(x, y, 0f);
		return part;
	}

	/// <summary>
	/// Shows the parts the template draws at full strength and hides the ones it never draws: a
	/// clone carries the pattern book's resting pose, not the slide the page would stand on.
	/// </summary>
	private Node3D? Prepare(Node3D? clone)
	{
		if (clone is null)
		{
			return null;
		}

		foreach (string name in _layout.HiddenParts)
		{
			if (Find(clone, name) is { } hidden)
			{
				hidden.Visible = false;
			}
		}

		foreach (string name in _layout.ShownParts)
		{
			if (Find(clone, name) is { } shown)
			{
				shown.Visible = true;
				Engine_UiSceneBuilder.RestateOpacity(shown, 1f);
			}
		}

		clone.Visible = true;
		Engine_UiSceneBuilder.RestateOpacity(clone, 1f);
		return clone;
	}

	private static Node3D? Find(Node root, string name) => Engine_UiTheme.FindByName(root, name) as Node3D;
}
