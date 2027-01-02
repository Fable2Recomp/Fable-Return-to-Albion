using System;
using System.Collections.Generic;
using Godot;

namespace Refii.Ui;

/// <summary>
/// The GUI's figure stage — the co-op screen's figures and every menu's item preview: the
/// original's separate GUI 3D world, rebuilt as a <see cref="SubViewport"/> with its own camera
/// and lights, drawn into the page as one quad.
/// </summary>
/// <remarks>
/// <para>WHAT THE ORIGINAL DOES (TU1). The figures are not canvas elements. They stand in the GUI's
/// own 3D world (`dword_8335EC18`, created in `sub_823894E0`) under a fixed perspective camera set
/// up by `sub_821A5F20`: vertical field of view 10.2°, near 0.5, far 60, at (0, −4000, 0) looking
/// along +Y with +Z up. `sub_826D6C90` places a figure from its `model` node: the node's canvas
/// translation becomes `(gx, −gz, gy) · 0.01 + (0, −3960, 0)` (`sub_822A89C0`, 0.01/0.99 at
/// 0x8209CB94/0x8209B840), so the canvas plane stands 40 m from the camera and one canvas unit
/// is a centimetre on it. The node's `rotation.y` is the figure's heading in raw radians, and its
/// `scale.x` — the only scale read — is a percentage (`· 0.01` into `comp3+108`).</para>
/// <para>REGISTERED TO THE CANVAS. The stage's camera covers exactly the canvas the UI camera
/// shows: its vertical angle is the one that puts the visible canvas height at the 40 m plane —
/// the guest's 10.2° to within a fraction of a degree at the remaster's canvas scale — so an
/// anchor's canvas point lands on the same pixel in both, and a figure stood forward of the plane
/// is foreshortened exactly as the original's was.</para>
/// <para>LIT BY THE STAGE, NOT THE WORLD. The original lights its stage with its own spots
/// (`sub_82435B98`: a white key and a cool rim at colour 13:18:20) over a 0.3 grey ambient
/// (`sub_826D5E48`). Their exact falloff parameters are not decoded, so the stage keeps the
/// arrangement — key from the front, cool rim from behind, that ambient — in Godot's terms.</para>
/// </remarks>
public partial class Engine_UiFigureStage : Node3D
{
	/// <summary>Camera to the canvas plane, in metres: (−3960) − (−4000).</summary>
	public const float CanvasPlaneDistance = 40f;

	/// <summary>Metres per canvas unit in the stage (`sub_822A89C0`'s 0.01).</summary>
	public const float MetresPerCanvasUnit = 0.01f;

	/// <summary>The authored figure size, percent (`model.scale.x` in coopscreen.bgf).</summary>
	public const float AuthoredScalePercent = 350f;

	private const float Near = 0.5f;

	private const float Far = 60f;

	private readonly SubViewport _view = NewView("FigureView");

	private readonly Camera3D _camera = new()
	{
		Name = "FigureCamera",
		Projection = Camera3D.ProjectionType.Perspective,
		KeepAspect = Camera3D.KeepAspectEnum.Height,
		Near = Near,
		Far = Far,
		Current = true,
	};

	private readonly MeshInstance3D _screen = new() { Name = "FigureScreen" };

	private readonly Dictionary<int, Figure> _figures = new();

	/// <summary>One figure: the body copy, the entity it shows and the rig it is bound to.</summary>
	private sealed class Figure
	{
		public required MeshInstance3D Body;
		public uint Key;
	}

	/// <summary>Said once per change of outcome, per slot — what the caller prints.</summary>
	public string LastReport { get; private set; } = string.Empty;

	public override void _Ready()
	{
		AddChild(_view);
		_view.AddChild(_camera);
		Light(_view);

		_screen.Mesh = new QuadMesh { Size = Vector2.One };
		_screen.MaterialOverride = new StandardMaterial3D
		{
			ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
			Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
			CullMode = BaseMaterial3D.CullModeEnum.Disabled,
			AlbedoTexture = _view.GetTexture(),
		};
		AddChild(_screen);
		Visible = false;
	}

	/// <summary>
	/// A small lit stage view drawing <paramref name="mesh"/> once in every material a model can be
	/// dressed in, for the start-up shader pass: a stage's antialiased view needs pipelines of its
	/// own, and the first item shown would otherwise build them in the middle of play. The caller
	/// owns the view.
	/// </summary>
	public static SubViewport WarmupView(Mesh mesh)
	{
		SubViewport view = NewView("FigureWarmup");
		view.Size = new Vector2I(64, 64);
		view.RenderTargetUpdateMode = SubViewport.UpdateMode.Always;
		view.AddChild(new Camera3D { Position = new Vector3(0f, 0f, 4f), Current = true });
		Light(view);
		foreach (StandardMaterial3D material in Engine_UiStageMaterial.Variants())
		{
			view.AddChild(new MeshInstance3D { Mesh = mesh, MaterialOverride = material });
		}

		return view;
	}

	private static SubViewport NewView(string name) => new()
	{
		Name = name,
		OwnWorld3D = true,
		TransparentBg = true,
		Msaa3D = Viewport.Msaa.Msaa4X,
		RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
	};

	private static void Light(SubViewport view)
	{
		view.AddChild(new WorldEnvironment
		{
			Environment = new Godot.Environment
			{
				BackgroundMode = Godot.Environment.BGMode.ClearColor,
				AmbientLightSource = Godot.Environment.AmbientSource.Color,
				AmbientLightColor = new Color(0.3f, 0.3f, 0.3f),
				AmbientLightEnergy = 1f,
				TonemapMode = Godot.Environment.ToneMapper.Linear,
			},
		});

		// Key: in front of the figures, above and to the right, white. Rim: behind them, low on the
		// left, at the original's 13:18:20.
		var key = new DirectionalLight3D { Name = "Key", LightEnergy = 1.1f, ShadowEnabled = false };
		key.LookAtFromPosition(new Vector3(1.5f, 2.5f, 2f), Vector3.Zero, Vector3.Up);
		view.AddChild(key);
		var rim = new DirectionalLight3D
		{
			Name = "Rim",
			LightColor = new Color(13f / 20f, 18f / 20f, 1f),
			LightEnergy = 0.9f,
			ShadowEnabled = false,
		};
		rim.LookAtFromPosition(new Vector3(-1.5f, 0.5f, -2f), Vector3.Zero, Vector3.Up);
		view.AddChild(rim);
	}

	/// <summary>
	/// States the visible canvas: <paramref name="halfWidth"/> by <paramref name="height"/> canvas
	/// units centred on this node, <paramref name="pixels"/> on screen. Call once a frame while
	/// the stage is up, before the figures are stood.
	/// </summary>
	public void Frame(float halfWidth, float height, Vector2I pixels)
	{
		_canvas = new Vector2(2f * halfWidth, height);
		_canvasPixels = pixels;
	}

	private Vector2 _canvas;

	private Vector2I _canvasPixels;

	/// <summary>The step a cropped view's size is rounded up to, so a turning model keeps one size.</summary>
	private const int CropStep = 64;

	/// <summary>Pixels left free around a cropped model, for the antialiased edge.</summary>
	private const int CropMargin = 4;

	/// <summary>How long the view keeps its render targets after the last figure went down.</summary>
	private const double ReleaseSeconds = 10.0;

	private static readonly Vector2I ReleasedSize = new(2, 2);

	private double _idle;

	/// <summary>
	/// The part of a <paramref name="pixels"/> view a box covers, in pixels from the view's top
	/// left; it may reach past the view's edge. The whole view when the part would not be smaller,
	/// or when the box reaches the camera. <paramref name="centre"/> and <paramref name="half"/>
	/// (half the box on each axis) are in stage metres, <paramref name="canvas"/> is the visible
	/// canvas in canvas units. Pure.
	/// </summary>
	public static Rect2I CropFor(Vector3 centre, Vector3 half, Vector2 canvas, Vector2I pixels)
	{
		var whole = new Rect2I(Vector2I.Zero, pixels);
		float depth = -centre.Z;
		if (!(half.X > 0f) || !(half.Y > 0f) || !(half.Z >= 0f) || !(depth - half.Z > Near) || !(canvas.X > 0f) || !(canvas.Y > 0f))
		{
			return whole;
		}

		// Pixels per unit of slope: the canvas plane is CanvasPlaneDistance out.
		float slope = CanvasPlaneDistance / MetresPerCanvasUnit;
		var perSlope = new Vector2(slope * pixels.X / canvas.X, slope * pixels.Y / canvas.Y);
		Vector2 middle = new Vector2(centre.X, -centre.Y) / depth;
		Vector2 reach = new(Reach(centre.X, half.X), Reach(centre.Y, half.Y));
		Vector2 cover = reach * perSlope + new Vector2(CropMargin, CropMargin);
		var size = new Vector2I(Step(cover.X), Step(cover.Y));
		if (size.X >= pixels.X || size.Y >= pixels.Y)
		{
			return whole;
		}

		Vector2 corner = middle * perSlope + (Vector2)pixels * 0.5f - (Vector2)size * 0.5f;
		return new Rect2I((Vector2I)corner.Round(), size);

		// The furthest the box reaches from its centre's slope, at its near or far face.
		float Reach(float across, float side)
		{
			float high = across + side;
			float low = across - side;
			float highest = high / (high > 0f ? depth - half.Z : depth + half.Z);
			float lowest = low / (low < 0f ? depth - half.Z : depth + half.Z);
			return Mathf.Max(highest - across / depth, across / depth - lowest);
		}

		// One pixel over for the corner's rounding.
		static int Step(float side) => (Mathf.CeilToInt(2f * side + 1f) + CropStep - 1) / CropStep * CropStep;
	}

	/// <summary>
	/// A box holding a posed model, in the model's own space: every bone where it stands now, and
	/// around them the most the skin stands off the bones of the mesh as it was bound (a tail, a
	/// brim, a coat's hem), never less than an eighth of the mesh. <paramref name="mesh"/> is the
	/// bound mesh's box, <paramref name="bound"/> its bones there. Pure.
	/// </summary>
	public static Aabb PosedBounds(ReadOnlySpan<Vector3> posed, ReadOnlySpan<Vector3> bound, Aabb mesh)
	{
		if (posed.IsEmpty || bound.IsEmpty)
		{
			return mesh;
		}

		Aabb frame = Around(bound);
		Vector3 under = frame.Position - mesh.Position;
		Vector3 over = mesh.End - frame.End;
		float skin = mesh.Size.Length() * 0.125f;
		for (int axis = 0; axis < 3; ++axis)
		{
			skin = Mathf.Max(skin, Mathf.Max(under[axis], over[axis]));
		}

		return Around(posed).Grow(skin);
	}

	private static Aabb Around(ReadOnlySpan<Vector3> points)
	{
		var box = new Aabb(points[0], Vector3.Zero);
		foreach (Vector3 point in points)
		{
			box = box.Expand(point);
		}

		return box;
	}

	/// <summary>
	/// <paramref name="part"/> grown about its middle to the size the view already has, when that
	/// covers it with at most four steps to spare: a breathing figure crosses a step again and again,
	/// and each new size would make new render targets. Pure.
	/// </summary>
	public static Rect2I KeepSize(Rect2I part, Vector2I held)
	{
		Vector2I spare = held - part.Size;
		if (spare.X < 0 || spare.Y < 0 || spare.X > 4 * CropStep || spare.Y > 4 * CropStep)
		{
			return part;
		}

		return new Rect2I(part.Position - spare / 2, held);
	}

	/// <summary>
	/// Points the view, the camera and the quad at one part of the canvas. The camera keeps its
	/// place and looks through that part of the full view, so what it draws lands on the same
	/// pixels as a view of the whole canvas would put it.
	/// </summary>
	private void Look(Rect2I part)
	{
		if (_canvasPixels.X <= 0 || _canvasPixels.Y <= 0)
		{
			return;
		}

		_idle = 0.0;
		if (_view.Size != part.Size)
		{
			_view.Size = part.Size;
		}

		Vector2 unitsPerPixel = _canvas / (Vector2)_canvasPixels;
		Vector2 size = (Vector2)part.Size * unitsPerPixel;
		Vector2 middle = ((Vector2)part.Position + ((Vector2)part.Size - (Vector2)_canvasPixels) * 0.5f) * unitsPerPixel;
		middle.Y = -middle.Y;
		_screen.Scale = new Vector3(size.X, size.Y, 1f);
		_screen.Position = new Vector3(middle.X, middle.Y, 0f);

		float atNear = MetresPerCanvasUnit * Near / CanvasPlaneDistance;
		_camera.SetFrustum(size.Y * atNear, middle * atNear, Near, Far);
	}

	private void LookAtWhole() => Look(new Rect2I(Vector2I.Zero, _canvasPixels));

	/// <summary>
	/// Gives the render targets back once the stage has stood empty for a while. At 4K they are
	/// about 730 MB, which a hidden view would otherwise hold for the rest of the session.
	/// </summary>
	public override void _Process(double delta)
	{
		if (Visible || _view.Size == ReleasedSize)
		{
			return;
		}

		_idle += delta;
		if (_idle >= ReleaseSeconds)
		{
			_view.Size = ReleasedSize;
		}
	}

	/// <summary>
	/// Stands one figure. <paramref name="anchor"/> is the `model` node's canvas point in Godot's
	/// axes (z negated from the file); <paramref name="heading"/> its `rotation.y`, radians;
	/// <paramref name="scalePercent"/> its stated `scale.x`. The body is the entity feed's composed
	/// mesh bound to the feed's own skeleton, so the guest's pose comes through as the feed writes
	/// it; the feed keeps its node.
	/// </summary>
	public bool Show(
		int slot, uint key, Mesh? mesh, Skin? skin, Skeleton3D? rig, Vector3 anchor, float heading,
		float scalePercent)
	{
		if (!_figures.TryGetValue(slot, out Figure? figure))
		{
			if (mesh is null || key == 0u)
			{
				LastReport = $"slot {slot}: no body to show";
				return false;
			}

			figure = new Figure { Body = new MeshInstance3D { Name = $"Figure{slot}" } };
			_view.AddChild(figure.Body);
			_figures[slot] = figure;
		}

		// THE LAST BODY STANDS on a frame the feed has no mesh for the same entity — the preview
		// creatures drop out of the entity walk between samples and the feed retires the node.
		bool sameEntity = figure.Key == key && key != 0u;
		if (mesh is null && !sameEntity)
		{
			figure.Body.Visible = false;
			LastReport = $"slot {slot}: no body for entity 0x{key:X8}";
			return false;
		}

		if (mesh is not null && !ReferenceEquals(figure.Body.Mesh, mesh))
		{
			figure.Body.Mesh = mesh;
			int textured = Dress(figure.Body, mesh);
			LastReport = $"slot {slot}: entity 0x{key:X8} ({textured}/{mesh.GetSurfaceCount()} surface(s) textured)";
		}

		// The rig can be rebuilt a frame after the mesh, so the skin follows on its own. Without the
		// feed's Skin the copy binds by bone ORDER and a redressed body explodes into spikes.
		if (skin is not null && !ReferenceEquals(figure.Body.Skin, skin))
		{
			figure.Body.Skin = skin;
		}

		if (rig is not null && GodotObject.IsInstanceValid(rig) && rig.IsInsideTree() &&
			figure.Body.IsInsideTree())
		{
			NodePath path = figure.Body.GetPathTo(rig);
			if (figure.Body.Skeleton != path)
			{
				figure.Body.Skeleton = path;
			}
		}

		figure.Key = key;

		// The guest's placement: canvas (x, y, file z) → stage (x, y, −(40 − z·0.01)), feet at the
		// anchor, heading about the vertical, one uniform scale from `scale.x`.
		float fileZ = -anchor.Z;
		figure.Body.Position = new Vector3(
			anchor.X * MetresPerCanvasUnit,
			anchor.Y * MetresPerCanvasUnit,
			-(CanvasPlaneDistance - (fileZ * MetresPerCanvasUnit)));
		float scale = (scalePercent > 0f ? scalePercent : AuthoredScalePercent) * 0.01f;
		figure.Body.Basis = new Basis(Vector3.Up, heading).Scaled(Vector3.One * scale);
		figure.Body.Visible = true;
		LookAtWhole();
		Refresh();
		return true;
	}

	/// <summary>The body mesh a slot is drawing, or null.</summary>
	public Mesh? MeshOf(int slot) =>
		_figures.TryGetValue(slot, out Figure? figure) && figure.Body.Visible ? figure.Body.Mesh : null;

	/// <summary>Takes one figure down; the stage stops rendering when none stands.</summary>
	public void Hide(int slot)
	{
		if (_figures.TryGetValue(slot, out Figure? figure))
		{
			figure.Body.Visible = false;
		}

		Refresh();
	}

	/// <summary>Takes every figure down.</summary>
	public void HideAll()
	{
		foreach (Figure figure in _figures.Values)
		{
			figure.Body.Visible = false;
		}

		Refresh();
	}

	private void Refresh()
	{
		bool any = false;
		foreach (Figure figure in _figures.Values)
		{
			any |= figure.Body.Visible;
		}

		Visible = any;
		_view.RenderTargetUpdateMode = any
			? SubViewport.UpdateMode.Always
			: SubViewport.UpdateMode.Disabled;
	}

	/// <summary>Each surface of a figure dressed for the stage (Engine_UiStageMaterial).</summary>
	private static int Dress(MeshInstance3D body, Mesh mesh) => Engine_UiStageMaterial.Dress(body, mesh);

	/// <summary>
	/// A canvas transform (Godot's axes, canvas units — Engine_UiTheme.CanvasTransform) in the
	/// stage: `sub_822A89C0`'s 0.01 metres per unit, the canvas plane 40 m from the camera —
	/// exactly as <see cref="Show"/> stands a figure, rotation and scale carried whole.
	/// </summary>
	public static Transform3D StageFromCanvas(Transform3D canvas) =>
		new Transform3D(Basis.Identity.Scaled(Vector3.One * MetresPerCanvasUnit),
			new Vector3(0f, 0f, -CanvasPlaneDistance)) * canvas;

	/// <summary>
	/// Draws <paramref name="source"/>'s model on the stage in slot <paramref name="slot"/> at
	/// <paramref name="canvas"/> — where it stands, in canvas units measured from the point of the
	/// canvas plane this stage covers (<see cref="StageFromCanvas"/>). A menu's item preview keeps
	/// its own placement (the guest's offsets, axis swizzle and spin) on a hidden node and is drawn
	/// here, lit as the original lights its GUI world. The source's skin and skeleton come with it.
	/// Returns the dressing report when the mesh changed, else null.
	/// </summary>
	public string? Mirror(int slot, MeshInstance3D source, Transform3D canvas)
	{
		if (source.Mesh is not { } mesh)
		{
			Hide(slot);
			return null;
		}

		if (!_figures.TryGetValue(slot, out Figure? figure))
		{
			figure = new Figure { Body = new MeshInstance3D { Name = $"Model{slot}" } };
			_view.AddChild(figure.Body);
			_figures[slot] = figure;
		}

		string? report = null;
		if (!ReferenceEquals(figure.Body.Mesh, mesh))
		{
			figure.Body.Mesh = mesh;
			var notes = new List<string>();
			int textured = Engine_UiStageMaterial.Dress(figure.Body, mesh, notes);
			report = $"{textured}/{mesh.GetSurfaceCount()} surface(s) textured [{string.Join(" ", notes)}]";
		}

		if (!ReferenceEquals(figure.Body.Skin, source.Skin))
		{
			figure.Body.Skin = source.Skin;
		}

		Skeleton3D? rig = source.Skeleton.IsEmpty ? null : source.GetNodeOrNull<Skeleton3D>(source.Skeleton);
		if (rig is not null && rig.IsInsideTree() && figure.Body.IsInsideTree())
		{
			NodePath path = figure.Body.GetPathTo(rig);
			if (figure.Body.Skeleton != path)
			{
				figure.Body.Skeleton = path;
			}
		}

		figure.Body.Transform = StageFromCanvas(canvas);
		figure.Body.Visible = true;

		if (rig is not null && source.Skin is null)
		{
			// Posed, with nothing stating where its bones were bound.
			LookAtWhole();
			Refresh();
			return report;
		}

		Aabb box = mesh.GetAabb();
		Vector3 centre;
		Vector3 half;
		if (rig is not null && source.Skin is { } skin)
		{
			box = figure.Body.Transform * PosedBounds(PosedBones(rig), BoundBones(skin), box);
			centre = box.GetCenter();
			half = box.Size * 0.5f;
		}
		else
		{
			// An item spins; the sphere around it keeps one size at every angle.
			Vector3 scale = figure.Body.Transform.Basis.Scale.Abs();
			centre = figure.Body.Transform * box.GetCenter();
			half = Vector3.One * (box.Size.Length() * 0.5f * Mathf.Max(scale.X, Mathf.Max(scale.Y, scale.Z)));
		}

		Look(KeepSize(CropFor(centre, half, _canvas, _canvasPixels), _view.Size));

		Refresh();
		return report;
	}

	private Vector3[] _posed = Array.Empty<Vector3>();
	private Vector3[] _bound = Array.Empty<Vector3>();
	private Skin? _boundSkin;

	/// <summary>Where each bone of <paramref name="rig"/> stands now, in the skinned mesh's own space.</summary>
	private Vector3[] PosedBones(Skeleton3D rig)
	{
		int count = rig.GetBoneCount();
		if (_posed.Length != count)
		{
			_posed = new Vector3[count];
		}

		for (int bone = 0; bone < count; ++bone)
		{
			_posed[bone] = rig.GetBoneGlobalPose(bone).Origin;
		}

		return _posed;
	}

	/// <summary>Where each bone of <paramref name="skin"/> stood when the mesh was bound to it.</summary>
	private Vector3[] BoundBones(Skin skin)
	{
		if (!ReferenceEquals(_boundSkin, skin))
		{
			_boundSkin = skin;
			_bound = new Vector3[skin.GetBindCount()];
			for (int bind = 0; bind < _bound.Length; ++bind)
			{
				_bound[bind] = skin.GetBindPose(bind).AffineInverse().Origin;
			}
		}

		return _bound;
	}
}
