using Godot;

namespace Refii.Ui;

/// <summary>
/// A HOST-DRAWN WINDOW'S CLIP on the UI shaders, for text and art a host view scrolls itself (the
/// host box's paper, <see cref="Engine_UiPaperBox"/>; a template page's body,
/// <see cref="Engine_UiTemplatePage"/>). `clip_rect` compares in laid-out space, so the band,
/// stated in a view's own space, goes through that view's layout transform; the seat rides the
/// material as `clip_seat`, restated on every paint because a re-mesh builds a fresh material and
/// the host stamps the seat only as a node enters the tree.
/// </summary>
public static class Engine_UiClipBand
{
	private static readonly StringName ClipRectName = "clip_rect";

	private static readonly StringName ClipSeatName = "clip_seat";

	/// <summary>
	/// Clips <paramref name="mesh"/> and its inline icons to <paramref name="band"/>, stated in
	/// <paramref name="space"/>'s own coordinates. Nothing while the view is out of the tree.
	/// </summary>
	public static void Paint(MeshInstance3D mesh, Node3D space, Rect2 band)
	{
		if (!space.IsInsideTree())
		{
			return;
		}

		Transform3D layout = Engine_UiSeats.LayoutTransform(space);
		Vector3 a = layout * new Vector3(band.Position.X, band.Position.Y, 0f);
		Vector3 b = layout * new Vector3(band.End.X, band.End.Y, 0f);
		var rect = new Vector4(
			Mathf.Min(a.X, b.X), Mathf.Min(a.Y, b.Y), Mathf.Max(a.X, b.X), Mathf.Max(a.Y, b.Y));
		Vector4 seat = SeatOf(space);
		Set(mesh, rect, seat);
		foreach (Node child in mesh.GetChildren())
		{
			if (child is MeshInstance3D icon && Engine_UiTheme.IsInlineIcon(icon))
			{
				Set(icon, rect, seat);
			}
		}
	}

	/// <summary>Takes the clip off <paramref name="mesh"/> again.</summary>
	public static void Clear(MeshInstance3D mesh)
	{
		if (Engine_UiSceneBuilder.EnsureOwnedMaterial(mesh) is { } material)
		{
			material.SetShaderParameter(ClipRectName, new Vector4(-1e9f, -1e9f, 1e9f, 1e9f));
		}
	}

	private static void Set(MeshInstance3D mesh, Vector4 rect, Vector4 seat)
	{
		if (Engine_UiSceneBuilder.EnsureOwnedMaterial(mesh) is not { } material)
		{
			return;
		}

		material.SetShaderParameter(ClipRectName, rect);
		material.SetShaderParameter(ClipSeatName, seat);
	}

	/// <summary>The seat of the menu layer above <paramref name="node"/>, as the shaders take it.</summary>
	private static Vector4 SeatOf(Node3D node)
	{
		for (Node? up = node.GetParent(); up is not null; up = up.GetParent())
		{
			if (up is Node3D layer && layer.IsInGroup(Engine_UiSeats.MenuLayerGroup))
			{
				return new Vector4(layer.Scale.X, layer.Scale.Y, layer.Position.X, layer.Position.Y);
			}
		}

		return new Vector4(1f, 1f, 0f, 0f);
	}
}
