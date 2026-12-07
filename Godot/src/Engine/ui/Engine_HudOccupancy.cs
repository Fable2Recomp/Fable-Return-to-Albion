using System.Collections.Generic;
using Godot;

namespace Refii.Ui;

/// <summary>
/// WHERE THE HUD STANDS NOW, for a mod's own canvas: each piece the HUD view of a player draws this frame, as a
/// rectangle in the window's canvas pixels (from its top left), only what it DRAWS (<see cref="Draws"/>: a piece faded out
/// or holding no text occupies nothing) — what a mod places its pieces against, so it is right
/// wherever the guest moves a piece (the health readout stands lower while the objective box is up, higher without
/// it) and whoever's view it is (alone, a shared couch screen, either half of a split, an online joiner's window).
/// The title states its views (<see cref="State"/>): the one drawing this machine's HUD (the window, or player one's
/// half of a split) and local player two's half. A piece's rectangle is the union of its visible quads and text,
/// carried out of the canvas the HUD views share (centre-origin, +Y up, <see cref="Engine_HudLayout.CanvasExtent"/>
/// across the window) into pixels. Read once per frame.
/// </summary>
public static class Engine_HudOccupancy
{
	private static Engine_HudView? _one;
	private static Engine_HudView? _two;
	private static readonly Dictionary<Engine_HudView, List<(string Id, Rect2 Rect)>> _read = new();
	private static ulong _readFrame = ulong.MaxValue;

	/// <summary>
	/// The title's views: <paramref name="one"/> draws this machine's HUD (the whole window, or player one's half of a
	/// split); <paramref name="two"/> local player two's half while split, null otherwise.
	/// </summary>
	public static void State(Engine_HudView? one, Engine_HudView? two)
	{
		_one = one;
		_two = two;
	}

	/// <summary>
	/// The view player <paramref name="player"/>'s HUD is drawn in on this machine: player two's half while split,
	/// else the one view (a shared couch screen is both players', an online joiner's window its own player's). The
	/// caller asks only for a player drawn here (camera_view).
	/// </summary>
	public static Engine_HudView? ViewOf(int player) =>
		player == 2 && Valid(_two) ? _two : Valid(_one) ? _one : null;

	/// <summary>Player <paramref name="player"/>'s HUD pieces drawn now, by piece id, in the window's canvas pixels.</summary>
	public static IReadOnlyList<(string Id, Rect2 Rect)> Of(int player)
	{
		if (ViewOf(player) is not { } view)
		{
			return System.Array.Empty<(string, Rect2)>();
		}

		ulong frame = Engine.GetProcessFrames();
		if (frame != _readFrame)
		{
			_readFrame = frame;
			_read.Clear();
		}

		if (!_read.TryGetValue(view, out List<(string Id, Rect2 Rect)>? pieces))
		{
			pieces = Read(view);
			_read[view] = pieces;
		}

		return pieces;
	}

	private static bool Valid(Engine_HudView? view) =>
		view is not null && GodotObject.IsInstanceValid(view) && view.IsVisibleInTree();

	private static List<(string Id, Rect2 Rect)> Read(Engine_HudView view)
	{
		var pieces = new List<(string, Rect2)>();
		Vector2 window = view.Window;
		// The canvas the views share is their parent's (the presentation's) frame.
		Transform3D frame = view.GetParent() is Node3D parent ? parent.GlobalTransform.AffineInverse() : Transform3D.Identity;
		foreach ((string id, Node3D node) in view.DrawnPieces())
		{
			Aabb? box = null;
			Gather(node, frame, ref box);
			if (box is { } found && found.Size.X > 0f && found.Size.Y > 0f)
			{
				pieces.Add((id, ToWindow(found, window)));
			}
		}

		return pieces;
	}

	/// <summary>The shader parameter a HUD quad's and text's fade is written to (Engine_UiCloneBinding, Engine_UiSceneBuilder).</summary>
	private static readonly StringName OpacityName = "opacity";

	/// <summary>
	/// The union of every DRAWN quad and text under <paramref name="node"/>, in the canvas. A node in the tree is not
	/// drawn when its subtree is hidden (<c>Visible</c>), when it has nothing to draw (no mesh: an empty label keeps
	/// none; a glyph mesh is its text's own extent, never the wrap box), or when its fade is out: the clone binding
	/// and the scene builder cull a mesh whose opacity is at or under 0.001 by its render <c>Layers</c> (0) without
	/// touching <c>Visible</c> (Engine_UiCloneBinding's draw loop, Engine_UiSceneBuilder.SetVisibilityLayer).
	/// </summary>
	private static void Gather(Node node, Transform3D frame, ref Aabb? box)
	{
		if (node is Node3D spatial && !spatial.Visible)
		{
			return;
		}

		if (node is GeometryInstance3D geometry)
		{
			Aabb local = geometry.GetAabb();
			bool hasGeometry = geometry is not MeshInstance3D { Mesh: null };
			if (Draws(hasGeometry, geometry.Layers, OpacityOf(geometry), local.Size.X, local.Size.Y))
			{
				Aabb placed = (frame * geometry.GlobalTransform) * local;
				box = box is { } soFar ? soFar.Merge(placed) : placed;
			}
		}

		for (int i = 0, count = node.GetChildCount(); i < count; i++)
		{
			Gather(node.GetChild(i), frame, ref box);
		}
	}

	/// <summary>The fade a mesh's material states, NaN where it states none (the art's own opacity stands).</summary>
	private static float OpacityOf(GeometryInstance3D geometry)
	{
		if (geometry.MaterialOverride is not ShaderMaterial material)
		{
			return float.NaN;
		}

		Variant opacity = material.GetShaderParameter(OpacityName);
		return opacity.VariantType is Variant.Type.Float or Variant.Type.Int ? (float)opacity.AsDouble() : float.NaN;
	}

	/// <summary>
	/// WHETHER A HUD NODE OCCUPIES ITS PLACE: it has something to draw, a render layer (a faded-out mesh has none), a
	/// fade above 0.001 where its material states one (NaN: none stated), and an extent in both directions (an empty
	/// glyph mesh has none). Its subtree being shown is the walk's own test.
	/// </summary>
	public static bool Draws(bool hasGeometry, uint layers, float opacity, float width, float height) =>
		hasGeometry && layers != 0u && !(opacity <= 0.001f) && width > 0f && height > 0f;

	/// <summary>
	/// A canvas box (centre-origin, +Y up, in canvas units) as a rectangle in <paramref name="window"/>'s pixels from
	/// its top left: the canvas spans <see cref="Engine_HudLayout.CanvasExtent"/> of the window, centred.
	/// </summary>
	public static Rect2 ToWindow(Aabb canvas, Vector2 window)
	{
		Vector2 extent = Engine_HudLayout.CanvasExtent(window);
		if (extent.X <= 0f || extent.Y <= 0f)
		{
			return new Rect2();
		}

		float left = ((canvas.Position.X / extent.X) + 0.5f) * window.X;
		float right = (((canvas.Position.X + canvas.Size.X) / extent.X) + 0.5f) * window.X;
		float top = (0.5f - ((canvas.Position.Y + canvas.Size.Y) / extent.Y)) * window.Y;
		float bottom = (0.5f - (canvas.Position.Y / extent.Y)) * window.Y;
		return new Rect2(left, top, right - left, bottom - top);
	}
}
