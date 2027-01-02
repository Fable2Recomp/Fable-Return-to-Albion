using System;
using System.Collections.Generic;
using Godot;

using Refii.Core;

using Refii.Text;

using Refii.Textures;

namespace Refii.Ui;

/// <summary>
/// Turns a <see cref="Engine_UiScreen"/> into a Godot node tree.
///
/// Fable 2's UI is a lit 3D scene — every screen carries a camera and lights — so the
/// output is <see cref="Node3D"/>-based rather than a Control tree. Building it through
/// Godot's own API (instead of writing <c>.tscn</c> text) means the engine does the
/// serialising: call <see cref="SaveAsScene"/> to get a real scene file out.
///
/// The presentation's <c>node → material → texture</c> chain is collapsed into a single
/// <see cref="MeshInstance3D"/>. That is safe because material and texture elements are
/// effectively properties, not structure: across all 52 shipped screens a texture is
/// always a leaf and a material has at most one child.
/// </summary>
public sealed class Engine_UiSceneBuilder
{
	/// <summary>
	/// Supplies a texture for a resolved asset path such as <c>art\gui\frames\frames_04.tex</c>.
	/// Return null and the quad still builds, just untextured — useful before a
	/// <c>.tex</c> decoder exists.
	/// </summary>
	public Func<string, Texture2D?>? TextureResolver;

	/// <summary>
	/// Supplies the bitmap font for a text element's point size. Return null and the text element
	/// still builds, carrying its placement metadata but drawing nothing.
	/// </summary>
	public Func<int, (UiFont Font, float Scale)?>? FontResolver;

	/// <summary>
	/// Authored rotations are RADIANS: every non-zero rotation in the shipped `.bgf` is a
	/// multiple of π/4, and the guest's transform build (`sub_821E52F8`) feeds the raw floats to
	/// `sin`/`cos` with no π/180 anywhere.
	/// </summary>

	/// <summary>Emit <see cref="BgfElementType.Behavior"/> elements as marker nodes.</summary>
	public bool IncludeBehaviors = true;

	/// <summary>
	/// Honour the slide baseline. On, a screen renders the state it was authored to
	/// show; off, it renders the authored SUPERSET — every stacked variant at once,
	/// which is useful for seeing what a screen contains but is not what the game shows.
	/// </summary>
	public bool ApplySlideVisibility = true;

	/// <summary>
	/// Keep slide-inactive subtrees in the tree — built, hidden, marked `slide_inactive` —
	/// instead of dropping them. For the pattern book, which is a catalogue: owned screens take
	/// their art from the file-only build, so a parked element must still have a bearer. The kept
	/// subtree is invisible, so a drawn consumer that ignores the flag renders identically.
	/// </summary>
	public bool KeepInactiveForCatalogue;

	/// <summary>
	/// Authored scales are relative to a 100-unit quad — it spans -50..+50 — not a unit
	/// one. The <c>pivot</c> attribute is in the same units, which is why the shipped
	/// values are exactly ±50: they anchor a slice to its own edge.
	///
	/// Solved from menubox's <c>top</c> band, whose three slices share scale.x = 0.256
	/// and sit at pos.x = 0, 12.80, 25.60 with pivot.x = +50, 0, -50. Requiring the left
	/// slice's right edge to meet the middle's left edge, for a quad spanning ±H:
	///
	///     (H - 50)(0.256) = -H(0.256) + 12.8   =>   0.512H = 25.6   =>   H = 50
	///
	/// giving extents [-25.6, 0], [0, 25.6], [25.6, 51.2] — exactly edge to edge.
	///
	/// Holds only with the pivot term in <see cref="BuildTransform"/>; a base of 50 without it
	/// only cancels the missing pivot offset for this band and fails for any pivot but ±50.
	/// </summary>
	public const float QuadBaseSize = 100f;

	private static readonly ArrayMesh SharedQuad = BuildQuadMesh(QuadBaseSize);

	private static Shader? LoadShaderIfPresent(string path) =>
		ResourceLoader.Exists(path) ? GD.Load<Shader>(path) : null;

	/// <summary>
	/// The one shader every Gameface quad draws through, loaded once — a Shader is the program,
	/// a ShaderMaterial the parameter set, so per-material copies would each compile.
	/// </summary>
	private static readonly Shader? QuadShader =
		LoadShaderIfPresent("res://src/Engine/ui/ui_quad.gdshader");

	/// <summary>
	/// Builds the shared quad: U increases with +X, V downward from the top-left, normal toward
	/// +Z where <see cref="BuildTransform"/> puts the viewer. No mirror is baked in — the
	/// handedness belongs in the transform, once; compensating here fixes textures and leaves
	/// geometry mirrored.
	/// </summary>
	private static ArrayMesh BuildQuadMesh(float size)
	{
		float h = size * 0.5f;

		// Wound counter-clockwise as seen from +Z, so the front face is the viewer's.
		var vertices = new[]
		{
			new Vector3(-h, +h, 0f),
			new Vector3(-h, -h, 0f),
			new Vector3(+h, -h, 0f),
			new Vector3(+h, +h, 0f),
		};
		var uvs = new[]
		{
			new Vector2(0f, 0f),
			new Vector2(0f, 1f),
			new Vector2(1f, 1f),
			new Vector2(1f, 0f),
		};
		var normals = new[]
		{
			// Facing the viewer, so lighting behaves as authored.
			new Vector3(0f, 0f, 1f),
			new Vector3(0f, 0f, 1f),
			new Vector3(0f, 0f, 1f),
			new Vector3(0f, 0f, 1f),
		};
		var indices = new[] { 0, 1, 2, 0, 2, 3 };

		var arrays = new Godot.Collections.Array();
		arrays.Resize((int)Mesh.ArrayType.Max);
		arrays[(int)Mesh.ArrayType.Vertex] = vertices;
		arrays[(int)Mesh.ArrayType.TexUV] = uvs;
		arrays[(int)Mesh.ArrayType.Normal] = normals;
		arrays[(int)Mesh.ArrayType.Index] = indices;

		var mesh = new ArrayMesh();
		Refii.Core.Engine_ArrayMeshes.AddSurface(mesh, Mesh.PrimitiveType.Triangles, arrays);
		return mesh;
	}

	public int QuadsBuilt { get; private set; }

	/// <summary>Quads whose atlas rectangle has no area — see <see cref="UiQuad.IsDegenerate"/>.</summary>
	public int DegenerateQuads { get; private set; }
	public int TexturesResolved { get; private set; }
	public int TextsBuilt { get; private set; }

	/// <summary>Glyph quads emitted. Zero with a non-zero <see cref="TextsBuilt"/> means no font resolved.</summary>
	public int TextGlyphsBuilt { get; private set; }

	/// <summary>Elements dropped by the slide baseline, subtrees included.</summary>
	public int SkippedInactive { get; private set; }

	/// <summary>
	/// The built node for each element ORDINAL, or null where the slide baseline dropped one.
	/// Everything the guest states arrives keyed by ordinal, so this is what lets a live screen
	/// be updated rather than rebuilt. Empty until <see cref="Build"/> has run.
	/// </summary>
	public Node3D?[] ByOrdinal { get; private set; } = System.Array.Empty<Node3D?>();

	/// <summary>Each element's pivot, in Godot space, for a live position's origin term.</summary>
	public Vector3[] PivotByOrdinal { get; private set; } = System.Array.Empty<Vector3>();

	/// <summary>
	/// Writes a live X and/or Y POSITION onto a built element, pivot term included. The only
	/// route for outside writers (the widescreen layout): assigning `transform.Origin` directly
	/// drops the pivot term and displaces the element by `basis * pivot`.
	/// </summary>
	public bool SetLivePosition(int ordinal, float? x, float? y)
	{
		if (ordinal < 0 || ordinal >= ByOrdinal.Length || ByOrdinal[ordinal] is not { } node)
		{
			return false;
		}

		Vector3 position = PositionByOrdinal[ordinal];
		if (x is { } px) position.X = px;
		if (y is { } py) position.Y = py;

		// A text's node basis cancels its chain (Engine_UiTextPlacement); its origin's pivot term is
		// its own element basis.
		Transform3D before = node.Transform;
		Basis own = Engine_UiElementBasis.IsText(node) ? Engine_UiElementBasis.GuestBasisOf(node) : before.Basis;
		var after = new Transform3D(before.Basis, position - own * PivotByOrdinal[ordinal]);
		PositionByOrdinal[ordinal] = position;

		if (after == before)
		{
			return false;
		}

		node.Transform = after;
		return true;
	}

	/// <summary>
	/// A node's authored pivot, in Godot space — the meta <see cref="Build"/> stamps and
	/// <c>Duplicate()</c> carries onto a clone. Zero when absent.
	/// </summary>
	public static Vector3 PivotOf(Node3D node) =>
		node.HasMeta(PivotMeta) ? node.GetMeta(PivotMeta).AsVector3() : Vector3.Zero;

	/// <summary>Static: read per animated element per frame, and a literal allocates a StringName.</summary>
	private static readonly StringName PivotMeta = "pivot";

	// Shader uniforms and metadata keys written on per-frame paths (opacity chains, tints, UV
	// scrubs, clip bands): one StringName each, never a literal — a literal is a fresh StringName
	// per call, and every one is a weak handle the next GC frees inside its pause.
	private static readonly StringName OpacityName = "opacity";
	private static readonly StringName ColourName = "colour";
	private static readonly StringName ClipRectName = "clip_rect";
	private static readonly StringName DiffuseTexName = "diffuse_tex";
	private static readonly StringName HasDiffuseName = "has_diffuse";
	private static readonly StringName DetailTexName = "detail_tex";
	private static readonly StringName KeycapTexName = "keycap_tex";
	private static readonly StringName HasKeycapName = "has_keycap";
	private static readonly StringName TintRgbName = "tint_rgb";
	private static readonly StringName TintAmountName = "tint_amount";
	private static readonly StringName Uv1OffsetName = "uv1_offset";
	private static readonly StringName Uv1ScaleName = "uv1_scale";
	private static readonly StringName DetailMappedName = "detail_mapped";
	private static readonly StringName AtlasName = "atlas";
	private static readonly StringName OpacityLiveMeta = "opacity_live";
	private static readonly StringName LiveAccumMeta = "live_accum";
	private static readonly StringName OpacityAccumulatedMeta = "opacity_accumulated";
	private static readonly StringName LookAtPointMeta = "lookatpoint";
	internal static readonly StringName ObjectIdMeta = "object_id";
	private static readonly StringName OrdinalMeta = "ordinal";
	private static readonly StringName ElementTypeMeta = "element_type";
	private static readonly StringName NameSynthesisedMeta = "name_synthesised";
	private static readonly StringName SlideInactiveMeta = "slide_inactive";
	private static readonly StringName OpacityInheritedMeta = "opacity_inherited";
	private static readonly StringName TextMeta = "text";
	private static readonly StringName TextTagMeta = "text_tag";
	private static readonly StringName TextLocalisedMeta = "text_localised";
	private static readonly StringName TextSizeMeta = "text_size";
	private static readonly StringName TextHalignMeta = "text_halign";
	private static readonly StringName TextValignMeta = "text_valign";
	private static readonly StringName TextWrapMeta = "text_wrap";
	private static readonly StringName TextBoxMeta = "text_box";
	private static readonly StringName TextColourMeta = "text_colour";
	private static readonly StringName TextTruncateMeta = "text_truncate";
	private static readonly StringName TextStyleMeta = "text_style";
	private static readonly StringName TextLinesMeta = "text_lines";
	private static readonly StringName TexturePathMeta = "texture_path";
	private static readonly StringName TextureHashMeta = "texture_hash";
	private static readonly StringName DegenerateUvMeta = "degenerate_uv";
	private static readonly StringName BaseSizeMeta = "base_size";
	private static readonly StringName AuthoredAlphaMetaName = AuthoredAlphaMeta;

	private static ImageTexture? _fallbackWhiteTexture;
	private static Godot.Environment? _canvasEnvironment;

	/// <summary>
	/// Shared 4x4 white RGBA8 texture bound to unused sampler slots (<c>diffuse_tex</c>,
	/// <c>detail_tex</c>, <c>keycap_tex</c>) on <c>ui_quad.gdshader</c> materials so D3D12
	/// descriptor tables never sample unbound/null SRVs.
	/// </summary>
	public static ImageTexture FallbackWhiteTexture
	{
		get
		{
			if (_fallbackWhiteTexture is null || !GodotObject.IsInstanceValid(_fallbackWhiteTexture))
			{
				Image img = Image.CreateEmpty(4, 4, false, Image.Format.Rgba8);
				img.Fill(Colors.White);
				_fallbackWhiteTexture = Refii.Textures.Engine_TextureUpload.CreateFromImageSafe(img);
			}
			return _fallbackWhiteTexture;
		}
	}

	/// <summary>
	/// Shared unlit, linear-tonemapped <see cref="Godot.Environment"/> with all 3D post-processing
	/// (ambient light, reflections, glow, SSR/SSAO/SSIL/SDFGI, fog) explicitly disabled for UI canvases.
	/// </summary>
	public static Godot.Environment CanvasEnvironment
	{
		get
		{
			if (_canvasEnvironment is null || !GodotObject.IsInstanceValid(_canvasEnvironment))
			{
				_canvasEnvironment = new Godot.Environment
				{
					BackgroundMode = Godot.Environment.BGMode.ClearColor,
					BackgroundColor = new Color(0f, 0f, 0f, 0f),
					TonemapMode = Godot.Environment.ToneMapper.Linear,
					AmbientLightSource = Godot.Environment.AmbientSource.Disabled,
					ReflectedLightSource = Godot.Environment.ReflectionSource.Disabled,
					GlowEnabled = false,
					SsrEnabled = false,
					SsaoEnabled = false,
					SsilEnabled = false,
					SdfgiEnabled = false,
					VolumetricFogEnabled = false,
					FogEnabled = false,
					AdjustmentEnabled = false,
				};
			}
			return _canvasEnvironment;
		}
	}

	/// <summary>
	/// Writes a live SCALE onto a built or cloned node, keeping the position it states.
	/// </summary>
	/// <remarks>
	/// THE ORIGIN DEPENDS ON THE SCALE. <see cref="BuildTransform"/> folds the pivot in as
	/// <c>origin = position - basis * pivot</c> and the basis carries the scale, so assigning
	/// <c>Scale</c> alone leaves the term computed for the old one and displaces the element by
	/// <c>(basisOld - basisNew) * pivot</c>. Under a rotated element the displacement is
	/// sideways: `messageboxmulti`'s `paperbox` is <c>pivot = (0, -26)</c> and every size slide
	/// turns it a quarter turn, giving <c>26 * deltaScale</c> of horizontal drift.
	///
	/// <see cref="PositionByOrdinal"/> is the built path's answer to this. A clone has no such
	/// table, so the position is recovered from the node — sound only while the origin still
	/// agrees with its basis, which holds iff every scale write comes through here.
	/// </remarks>
	public static void SetLiveScale(Node3D node, Vector3 scale)
	{
		if (Engine_UiElementBasis.IsText(node))
		{
			RestateTextOwn(node, Basis.FromEuler(OwnEuler(node)) * Basis.FromScale(scale));
			return;
		}

		Vector3 pivot = PivotOf(node);
		Vector3 stated = node.Position + (node.Transform.Basis * pivot);
		node.Scale = scale;
		node.Position = stated - (node.Transform.Basis * pivot);
		Engine_UiElementBasis.Stated(node, node.Transform.Basis, scale);
	}

	/// <summary>
	/// Writes a live rotation.z onto a built or cloned node, turning it about its authored pivot.
	/// The same origin contract as <see cref="SetLiveScale"/>: the basis carries the rotation, so
	/// assigning <c>Rotation</c> alone turns the element about its own middle instead.
	/// </summary>
	public static void SetLiveRotationZ(Node3D node, float radians)
	{
		if (Engine_UiElementBasis.IsText(node))
		{
			Basis own = Engine_UiElementBasis.GuestBasisOf(node);
			RestateTextOwn(node, Basis.FromEuler(OwnEuler(node) with { Z = radians }) * Basis.FromScale(own.Scale));
			return;
		}

		Vector3 pivot = PivotOf(node);
		Vector3 stated = node.Position + (node.Transform.Basis * pivot);
		node.Rotation = node.Rotation with { Z = radians };
		node.Position = stated - (node.Transform.Basis * pivot);
		Engine_UiElementBasis.Stated(node, node.Transform.Basis);
	}

	/// <summary>
	/// A text element's own scale or rotation, stated live: its glyphs take neither
	/// (<see cref="Engine_UiTextPlacement"/>), so only the pivot term of its origin moves and its
	/// node basis is left to the chain it cancels.
	/// </summary>
	private static void RestateTextOwn(Node3D node, Basis own)
	{
		Vector3 pivot = PivotOf(node);
		Basis before = Engine_UiElementBasis.GuestBasisOf(node);
		node.Position += (before * pivot) - (own * pivot);
		Engine_UiElementBasis.Stamp(node, own, Engine_UiElementBasis.GuestScaleOf(node));
	}

	/// <summary>A text element's own rotation, from its recorded guest basis (zero when unturned).</summary>
	private static Vector3 OwnEuler(Node3D node)
	{
		Basis own = Engine_UiElementBasis.GuestBasisOf(node);
		return own == Basis.Identity || own.Determinant() <= 1e-12f ? Vector3.Zero : own.Orthonormalized().GetEuler();
	}

	/// <summary>
	/// Each element's POSITION, in Godot space — not its node origin, which has the pivot term
	/// folded in and cannot be separated once a scale has changed underneath it.
	/// </summary>
	public Vector3[] PositionByOrdinal { get; private set; } = System.Array.Empty<Vector3>();

	public Node3D Build(Engine_UiScreen screen)
	{
		QuadsBuilt = TexturesResolved = TextsBuilt = DegenerateQuads = TextGlyphsBuilt = 0;
		MasksApplied = 0;
		MasksSkipped = 0;
		_textLayouts.Clear();
		_quadMaterials.Clear();
		_textMaterials.Clear();
		_screen = screen;
		_inheritedOpacity = 1f;
		_guestChain = Basis.Identity;
		ByOrdinal = new Node3D?[screen.Nodes.Length];
		PivotByOrdinal = new Vector3[screen.Nodes.Length];
		PositionByOrdinal = new Vector3[screen.Nodes.Length];

		var root = new Node3D { Name = SanitizeName(screen.Name) };
		root.SetMeta("canvas_width", screen.CanvasWidth);
		root.SetMeta("canvas_height", screen.CanvasHeight);
		if (screen.ContractNames.Count > 0)
		{
			var contract = new Godot.Collections.Array(screen.ContractNames.ConvertAll(n => Variant.From(n)));
			root.SetMeta("contract", contract);
			GC.KeepAlive(contract);
		}

		foreach (UiNode n in screen.Roots)
		{
			Node3D? child = BuildNode(n);
			if (child is not null)
				root.AddChild(child);
		}
		return root;
	}

	/// <summary>
	/// States one element's OWN opacity on a built or cloned tree and re-derives its subtree —
	/// for an owned surface standing on a slide other than the one its art was built from.
	/// </summary>
	public static void RestateOpacity(Node node, float own)
	{
		node.SetMeta(OpacityLiveMeta, Mathf.Clamp(own, 0f, 1f));
		ReapplyOpacityChain(node, ParentAccumulated(node));
	}

	/// <summary>The accumulated opacity ABOVE a node — live where a live value has been applied.</summary>
	private static float ParentAccumulated(Node node) =>
		node.GetParent() is { } parent
			? (parent.HasMeta(LiveAccumMeta)
				? (float)parent.GetMeta(LiveAccumMeta)
				: parent.HasMeta(OpacityAccumulatedMeta)
					? (float)parent.GetMeta(OpacityAccumulatedMeta)
					: 1f)
			: 1f;

	/// <summary>Recomputes one subtree's accumulated products and writes them to the materials.</summary>
	private static void ReapplyOpacityChain(Node node, float parentAccumulated)
	{
		float own = node.HasMeta(OpacityLiveMeta)
			? (float)node.GetMeta(OpacityLiveMeta)
			: node.HasMeta(OpacityName) ? (float)node.GetMeta(OpacityName) : 1f;
		float accumulated = parentAccumulated * own;
		node.SetMeta(LiveAccumMeta, accumulated);

		if (Engine_UiTheme.SetIconOpacity(node, accumulated))
		{
			return;
		}

		if (node is MeshInstance3D mesh && EnsureOwnedMaterial(mesh) is { } material)
		{
			if (material.Shader == QuadShader)
			{
				material.SetShaderParameter(OpacityName, accumulated);
				SetVisibilityLayer(mesh, accumulated);
			}
			else if (material.Shader == TextShader)
			{
				Color colour = material.GetShaderParameter(ColourName).AsColor();
				material.SetShaderParameter(
					ColourName, new Color(colour.R, colour.G, colour.B, accumulated));
				SetVisibilityLayer(mesh, accumulated);
			}
		}

		for (int i = 0, count = node.GetChildCount(); i < count; ++i)
		{
			ReapplyOpacityChain(node.GetChild(i), accumulated);
		}
	}

	/// <summary>
	/// Opacity accumulated from the root down to the element being built, 0..1.
	///
	/// Opacity is a chain, not a per-element value: <c>sub_8229E250</c> multiplies the parent
	/// frame's accumulated value by this element's own <c>opacity/100</c> and stores the product
	/// on the render association, so an element at 100 under a group at 0 draws at 0. That is how
	/// <c>hud.lua</c>'s <c>Enable</c>/<c>Disable</c> hides the whole HUD with one
	/// <c>setAttribute(getElement('Scene.Layer'), 'opacity', 100 | 0)</c>.
	///
	/// Not a visibility gate: the traversal <c>sub_822849A0</c> never reads opacity, so at 0 the
	/// subtree is still walked, still reports <c>globalactive</c> true and is still submitted.
	/// Collapsing it to <c>Visible = false</c> gives the right pixels and the wrong element state.
	/// </summary>
	private float _inheritedOpacity = 1f;

	/// <summary>
	/// The guest basis accumulated from the root down to the element being built — the chain a text
	/// cancels (<see cref="Engine_UiTextPlacement"/>), as the scene walk concatenates parent × local into
	/// element+0x7C (sub_8229E250).
	/// </summary>
	private Basis _guestChain = Basis.Identity;

	private Node3D? BuildNode(UiNode n)
	{
		// Material and texture elements carry parameters folded into the parent's quad rather
		// than emitted — but they are not always leaves: the nine-slice dialogs author real
		// geometry inside them (`querybox`'s and the title dialog's `paperA/B/C` groups and
		// `middle` quads under `Material574/590`). A childless material stays un-emitted; one
		// with children becomes a bare pass-through node so its subtree builds.
		if (n.Type is BgfElementType.Material or BgfElementType.Texture)
		{
			if (n.Children.Count == 0)
				return null;

			var passthrough = new Node3D { Name = SanitizeName(n.Name) };
			passthrough.SetMeta(ElementTypeMeta, "Material");
			foreach (UiNode materialChild in n.Children)
			{
				Node3D? builtChild = BuildNode(materialChild);
				if (builtChild is not null)
					passthrough.AddChild(builtChild);
			}

			if (passthrough.GetChildCount() != 0)
				return passthrough;

			// Never parented, so nothing else frees it: an orphan at exit otherwise.
			passthrough.Free();
			return null;
		}

		if (n.Type == BgfElementType.Behavior && !IncludeBehaviors)
			return null;

		// An inactive element takes its whole subtree with it: sub_8229E400 tests the cached
		// globalactive byte and branches straight to the next SIBLING.
		bool parked = ApplySlideVisibility && !n.Visible;
		if (parked && !KeepInactiveForCatalogue)
		{
			SkippedInactive++;
			return null;
		}

		// This element's own opacity folded into the chain, BEFORE the node is created —
		// CreateNodeFor builds the quad and needs the accumulated alpha, not the local one.
		float parentOpacity = _inheritedOpacity;
		_inheritedOpacity = parentOpacity * (n.Opacity / 100f);

		Node3D node = CreateNodeFor(n);
		node.Name = SanitizeName(n.Name);
		Transform3D own = BuildTransform(n);
		Basis chainAbove = _guestChain;
		bool text = n.Type == BgfElementType.Text;
		node.Transform = text ? Engine_UiTextPlacement.Placed(own, chainAbove) : own;
		Engine_UiElementBasis.StampBuilt(node, own.Basis, new Vector3(n.ScaleX, n.ScaleY, n.ScaleZ),
			text ? chainAbove : null);

		_guestChain = chainAbove * own.Basis;

		if (n.Ordinal >= 0 && n.Ordinal < ByOrdinal.Length)
		{
			ByOrdinal[n.Ordinal] = node;

			// The two terms `SetLivePosition` rebuilds the origin from: an origin is
			// `position - basis * pivot`, so it needs both, for stated axes and unstated.
			PivotByOrdinal[n.Ordinal] = new Vector3(n.PivotX, n.PivotY, ToGodotZ(n.PivotZ));
			PositionByOrdinal[n.Ordinal] =
				new Vector3(n.PositionX, n.PositionY, ToGodotZ(n.PositionZ));
		}

		node.SetMeta(ObjectIdMeta, n.ObjectId);
		node.SetMeta(OrdinalMeta, n.Ordinal);

		// A clone inherits its pivot and nothing restates it: `framecloning.dis main.1/main.2`
		// call clone(source, self.parent) and set nothing, and the placement pass writes only
		// position.x/y, opacity, scale.x/y (`framesizeandpositioning.dis main.6` constant table).
		// Duplicate() carries this meta across.
		node.SetMeta(PivotMeta, new Vector3(n.PivotX, n.PivotY, ToGodotZ(n.PivotZ)));

		node.SetMeta(ElementTypeMeta, n.Type.ToString());
		if (!n.HasAuthoredName)
			node.SetMeta(NameSynthesisedMeta, true);
		if (parked)
		{
			// Present for the catalogue, absent from the frame — see KeepInactiveForCatalogue.
			node.SetMeta(SlideInactiveMeta, true);
			node.Visible = false;
		}
		if (n.Opacity < 100f)
			node.SetMeta(OpacityName, n.Opacity / 100f);
		// The accumulated value, separately: a consumer must tell "this element is transparent"
		// from "something above it is".
		if (_inheritedOpacity < 1f)
			node.SetMeta(OpacityAccumulatedMeta, _inheritedOpacity);
		// What was inherited FROM ABOVE — the one of the three that cannot be derived from the
		// other two, since dividing the accumulated by the group's own value fails exactly when
		// the group sits at zero. A host re-running a group opacity write needs it.
		if (parentOpacity < 1f)
			node.SetMeta(OpacityInheritedMeta, parentOpacity);

		foreach (UiNode child in n.Children)
		{
			Node3D? built = BuildNode(child);
			if (built is not null)
				node.AddChild(built);
		}

		// Restore on the way back up, or later siblings inherit the child's transparency and chain.
		_inheritedOpacity = parentOpacity;
		_guestChain = chainAbove;
		return node;
	}

	private Node3D CreateNodeFor(UiNode n)
	{
		// A mask publishes a rect and draws nothing — `sub_8286E748` returns at 0x8286E784
		// before emitting the quad. The node is still built: the clone binding reads its transform.
		if (_screen is { } screen && n.Ordinal >= 0 &&
			n.Ordinal < screen.MaskByOrdinal.Length && screen.MaskElements.Contains(n.Ordinal))
		{
			++MasksSkipped;
			return new Node3D();
		}

		switch (n.Type)
		{
			case BgfElementType.Camera:
			{
				var cam = new Camera3D();
				if (n.Element.TryGetAttribute("fov", out var fov) && fov.Type == BgfValueType.Float)
					cam.Fov = fov.AsFloat();
				if (n.Element.TryGetAttribute("clipnear", out var cn) && cn.Type == BgfValueType.Float && cn.AsFloat() > 0f)
					cam.Near = cn.AsFloat();
				if (n.Element.TryGetAttribute("clipfar", out var cf) && cf.Type == BgfValueType.Float && cf.AsFloat() > 0f)
					cam.Far = cf.AsFloat();
				if (n.Element.TryGetAttribute("orthographic", out var ortho) && ortho.AsBool())
					cam.Projection = Camera3D.ProjectionType.Orthogonal;

				// Cameras are aimed by an explicit look-at point, not by their own rotation.
				if (TryReadVector(n, "lookatpoint", out Vector3 target))
					cam.SetMeta(LookAtPointMeta, new Vector3(target.X, target.Y, ToGodotZ(target.Z)));

				cam.Current = false;
				return cam;
			}

			case BgfElementType.Light:
			{
				// Every shipped light is near-white and local in extent; omni is the closest
				// match without a decoded light-type attribute.
				var light = new OmniLight3D();
				light.LightColor = ReadColour(n, "lightdiffuse", Colors.White);
				if (n.Element.TryGetAttribute("brightness", out var b) && b.Type == BgfValueType.Float)
					light.LightEnergy = b.AsFloat();
				return light;
			}

			case BgfElementType.Text:
				return BuildTextNode(n);

			default:
				return n.Quad is not null ? BuildQuad(n) : new Node3D();
		}
	}

	private Node3D BuildTextNode(UiNode n)
	{
		if (n.Text is null)
			return new Node3D();

		UiText text = n.Text;
		TextsBuilt++;

		// A MeshInstance3D even when nothing draws, so the metadata always hangs off the same
		// node type.
		var node = new MeshInstance3D
		{
			CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
		};
		node.SetMeta(TextMeta, text.Display);
		node.SetMeta(TextTagMeta, text.Tag);
		node.SetMeta(TextLocalisedMeta, text.Localised);
		node.SetMeta(TextSizeMeta, text.Size);
		node.SetMeta(TextHalignMeta, text.HorzAlign);
		node.SetMeta(TextValignMeta, text.VertAlign);
		node.SetMeta(TextWrapMeta, text.WrapMode);
		node.SetMeta(TextBoxMeta, new Vector2(text.BoxWidth, text.BoxHeight));
		node.SetMeta(TextColourMeta, new Color(text.R, text.G, text.B));
		if (text.Truncate > 0)
		{
			node.SetMeta(TextTruncateMeta, text.Truncate);
		}

		// The draw style rides the node as the truncate does, so a re-mesh keeps the outline.
		if (Engine_UiTextContract.Active.Outlines && text.Style != 3)
		{
			node.SetMeta(TextStyleMeta, text.Style);
		}

		if (FontResolver?.Invoke(text.Size) is not { } selection)
			return node;

		(UiFont font, float scale) = selection;
		Engine_UiTextMesh.Built built = LayOut(text, font, scale);
		int lines = built.LineCount;

		// Icons first: a string can carry them with no glyphs at all (a lone `<gold_img>` is a
		// legitimate label), so an early return on a null mesh would drop them.
		foreach (Engine_UiTextMesh.IconPlacement icon in built.Icons)
		{
			if (TextureResolver?.Invoke(icon.Tag.Texture + ".tex") is not { } art)
				continue;

			var iconMaterial = Engine_UiTheme.IconMaterial(art, _inheritedOpacity);
			var quad = Engine_UiTheme.MarkInlineIcon(new MeshInstance3D
			{
				Mesh = Engine_UiTheme.IconQuad(icon.Size),
				Position = new Vector3(icon.TopLeft.X, icon.TopLeft.Y, 0f),
				MaterialOverride = iconMaterial,
				CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
				Layers = _inheritedOpacity > 0.001f ? 1u : 0u,
			});
			MarkOwnedMaterial(quad, iconMaterial);
			node.AddChild(quad);
		}

		ArrayMesh? mesh = built.Mesh;
		if (mesh is null)
			return node;

		node.Mesh = mesh;
		// The authored alpha is overwritten with 1.0 by the engine — a .bgf's text colour is
		// always opaque. The opacity CHAIN is a separate value and does apply, so a label under
		// a group faded to 0 fades with it.
		var look = new TextLook(
			new Color(text.R, text.G, text.B, _inheritedOpacity), font.Atlas, ClipFor(n));
		Paint(node, _textMaterials, look, TextMaterialFor);
		SetVisibilityLayer(node, _inheritedOpacity);

		node.SetMeta(TextLinesMeta, lines);
		TextGlyphsBuilt += mesh.SurfaceGetArrayLen(0) / 4;
		return node;
	}

	/// <summary>
	/// The material every piece of UI text is drawn with, `.bgf` or native. Unshaded, because a
	/// glyph atlas is emissive art and shading it against the screen's lights leaves the text
	/// black; alpha SCISSOR rather than blending, because the atlas is padded with transparent
	/// black and the bilinear tail of the neighbouring cell shows as a halo otherwise.
	///
	/// <paramref name="colour"/> carries its own alpha; the scene builder passes 1.
	/// </summary>
	private static bool _textStyleRead;

	/// <summary>`ui_text_style`: "console" (the default) or "smooth"; read once per run.</summary>
	private static void ReadTextStyle()
	{
		if (_textStyleRead)
		{
			return;
		}

		_textStyleRead = true;
		try
		{
			string style = Engine_RefiiConfig.String(Engine_RefiiConfig.Read(out _), "ui_text_style", "console");
			Engine_UiTextContract.ConsoleLook = !style.Equals("smooth", System.StringComparison.OrdinalIgnoreCase);
		}
		catch (System.Exception)
		{
			Engine_UiTextContract.ConsoleLook = true;
		}
	}

	public static ShaderMaterial TextMaterial(Color colour, Texture2D? atlas)
	{
		var material = new ShaderMaterial { Shader = TextShader };
		material.SetShaderParameter(ColourName, colour);
		ReadTextStyle();
		Engine_UiTextContract contract = Engine_UiTextContract.Active;
		material.SetShaderParameter("snap_glyphs", contract.SnapGlyphs);
		material.SetShaderParameter("contrast_floor", contract.ContrastFloor);
		material.SetShaderParameter("coverage_gamma", contract.CoverageGamma);
		material.SetShaderParameter("alpha_floor", contract.AlphaFloor);
		material.SetShaderParameter("has_uv2_modes", contract.ColourRunsReplace || contract.Outlines);
		material.SetShaderParameter("outline", contract.Outlines);
		if (atlas is not null)
		{
			material.SetShaderParameter(AtlasName, atlas);
			material.SetShaderParameter("supersample", Engine_BitmapFontTexture.SupersampleOf(atlas));
			material.SetShaderParameter("use_distance_field", Engine_BitmapFontTexture.HasDistanceField(atlas));
		}

		return material;
	}

	/// <summary>Whether a material draws through the UI quad or text shader (the clipped ones).</summary>
	public static bool IsUiShader(Shader? shader) => shader == QuadShader || shader == TextShader;

	/// <summary>The text shader, loaded once — see <see cref="QuadShader"/> for why it is shared.</summary>
	private static readonly Shader? TextShader =
		LoadShaderIfPresent("res://src/Engine/ui/ui_text.gdshader");

	/// <summary>A built label's colour, or white when the node is not one.</summary>
	public static Color TextColour(MeshInstance3D label) =>
		LabelMaterial(label) is { } m ? m.GetShaderParameter(ColourName).AsColor() : Colors.White;

	/// <summary>Recolours a built label. Silently does nothing if it has no material.</summary>
	public static bool SetTextColour(MeshInstance3D label, Color colour)
	{
		if (LabelMaterial(label) is null || EnsureOwnedMaterial(label) is not { } m)
		{
			return false;
		}

		m.SetShaderParameter(ColourName, colour);
		SetVisibilityLayer(label, colour.A);
		Engine_UiTheme.FadeInlineIcons(label, colour.A);
		return true;
	}

	/// <summary>
	/// An inline icon's material (`<gold_img>` in a string): the same quad shader every Gameface
	/// quad draws through, the whole texture, at the label's alpha — so a mask's `clip_rect` and
	/// a seated book's `clip_seat` reach it as they reach the glyphs beside it.
	/// </summary>
	public static ShaderMaterial IconMaterial(Texture2D art, float alpha)
	{
		var material = new ShaderMaterial { Shader = QuadShader };
		material.SetShaderParameter(DiffuseTexName, art ?? FallbackWhiteTexture);
		material.SetShaderParameter(DetailTexName, FallbackWhiteTexture);
		material.SetShaderParameter(KeycapTexName, FallbackWhiteTexture);
		material.SetShaderParameter(HasDiffuseName, art is not null);
		material.SetShaderParameter(DetailMappedName, false);
		material.SetShaderParameter(HasKeycapName, false);
		material.SetShaderParameter(OpacityName, alpha);
		return material;
	}

	private MeshInstance3D BuildQuad(UiNode n)
	{
		UiQuad q = n.Quad!;
		QuadsBuilt++;
		if (q.IsDegenerate)
			DegenerateQuads++;

		var mesh = new MeshInstance3D
		{
			Mesh = SharedQuad,
			CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
			Layers = _inheritedOpacity > 0.001f ? 1u : 0u,
		};

		// The atlas rectangle rides on the material rather than custom mesh UVs, so
		// every quad can share one QuadMesh. Colour and WEIGHT are kept apart: the weight is 0 on
		// most records, so most quads are untinted. The opacity is the accumulated alpha: BuildNode
		// has already folded n.Opacity into _inheritedOpacity.
		var look = new QuadLook
		{
			Opacity = _inheritedOpacity,
			Tint = new Vector3(q.R, q.G, q.B),
			TintAmount = q.TintAmount,
			UvOffset = new Vector2(q.UMin, q.VMin),
			UvScale = new Vector2(q.UMax - q.UMin, q.VMax - q.VMin),
			Clip = ClipFor(n),
		};

		// A controller button cut from a shared atlas — an `abyx` prompt, the menu cursor's select
		// orb — carries the glyph it shows off the shipped art: keycap, style, pack or remap.
		if (Engine_UiKeyGlyphs.AtlasButton(q.TexturePath, n, q.UMin, q.VMax) is { } button &&
			Engine_UiKeyGlyphs.KeycapFor(button) is { } keycapTex)
		{
			look = look with { Keycap = keycapTex, PlayerTwo = Engine_UiKeyGlyphs.SurfacePlayer == 2 };
		}
		else if (Engine_UiKeyGlyphs.OrbFor(q.TexturePath, q.UMin, q.UMax, q.VMin, q.VMax) is { } orb)
		{
			look = look with { Keycap = orb };
		}

		if (DetailFor(q) is { } detail)
		{
			// Deterministic where the guest is random (`sub_8286F830` uses two
			// LHMath_GFFloatRandom(1.0)); hashing the ordinal keeps a rebuild pixel-identical.
			uint h = (uint)n.Ordinal * 2654435761u;
			look = look with
			{
				Detail = detail,
				DetailOrigin = new Vector2((h & 0xFFFF) / 65535f, ((h >> 16) & 0xFFFF) / 65535f),
			};
			++DetailQuads;
		}

		if (q.TexturePath.Length > 0)
		{
			Texture2D? tex = TextureResolver?.Invoke(q.TexturePath);
			if (tex is not null)
			{
				TexturesResolved++;

				// Inset half a texel off every edge. Frame art is CELLS of a shared atlas
				// (`frames_elements.tex`, `frames_04.tex`) selected by a sub-rect, so a bilinear
				// tap on a cell boundary reaches into the neighbouring cell and no wrap mode
				// helps — the sampler never leaves the texture. Skipped for a degenerate rect.
				//
				// Sized at build time: an enhanced texture replaces its image in place, so a
				// material built at 512 over-insets by half an original texel when sampling 1024,
				// which crops rather than bleeds. Layout is unaffected — the quad is the shared
				// mesh scaled by the node transform.
				Vector2I baseSize = tex.HasMeta(BaseSizeMeta)
					? tex.GetMeta(BaseSizeMeta).AsVector2I()
					: new Vector2I(tex.GetWidth(), tex.GetHeight());
				float du = 0.5f / Mathf.Max(baseSize.X, 1);
				float dv = 0.5f / Mathf.Max(baseSize.Y, 1);

				// Per axis: a nine-slice's edge cells are zero-extent on ONE axis only —
				// `UpperMiddle/Rim` is authored u[0.5..0.5] v[0.25..0.5], a single atlas column
				// stretched along the top edge.
				(float uOffset, float uScale) = InsetAxis(q.UMin, q.UMax, du);
				(float vOffset, float vScale) = InsetAxis(q.VMin, q.VMax, dv);

				look = look with
				{
					Diffuse = tex,
					UvOffset = new Vector2(uOffset, vOffset),
					UvScale = new Vector2(uScale, vScale),
				};
			}
			mesh.SetMeta(TexturePathMeta, q.TexturePath);
		}
		mesh.SetMeta(TextureHashMeta, q.TextureHash);
		if (q.IsDegenerate)
			mesh.SetMeta(DegenerateUvMeta, true);

		Paint(mesh, _quadMaterials, look, QuadMaterialFor);
		return mesh;
	}

	/// <summary>Everything a built quad's material states: quads of equal looks draw identically.</summary>
	private readonly record struct QuadLook
	{
		public float Opacity { get; init; }
		public Vector3 Tint { get; init; }
		public float TintAmount { get; init; }
		public Vector2 UvOffset { get; init; }
		public Vector2 UvScale { get; init; }
		public Texture2D? Diffuse { get; init; }
		public Texture2D? Keycap { get; init; }
		public bool PlayerTwo { get; init; }
		public Texture2D? Detail { get; init; }
		public Vector2 DetailOrigin { get; init; }
		public Vector4? Clip { get; init; }
	}

	/// <summary>Everything a built label's material states.</summary>
	private readonly record struct TextLook(Color Colour, Texture2D? Atlas, Vector4? Clip);

	/// <summary>Everything a built label's glyphs are laid out from; the size picks the font and its scale.</summary>
	private readonly record struct TextLayout(string Display, int Size, int HorzAlign, int VertAlign, int WrapMode,
		float BoxWidth, int Truncate, int Style);

	private readonly Dictionary<TextLayout, Engine_UiTextMesh.Built> _textLayouts = new();
	private readonly Dictionary<QuadLook, ShaderMaterial> _quadMaterials = new();
	private readonly Dictionary<TextLook, ShaderMaterial> _textMaterials = new();

	/// <summary>
	/// A label's glyph mesh. Equal labels of a pattern book share one, as its materials do
	/// (<see cref="Paint"/>): a mesh is three such buffers, and new text replaces it, never edits it.
	/// </summary>
	private Engine_UiTextMesh.Built LayOut(UiText text, UiFont font, float scale)
	{
		if (!KeepInactiveForCatalogue)
		{
			return Engine_UiTextMesh.Build(text, font.Font, scale);
		}

		var layout = new TextLayout(text.Display, text.Size, text.HorzAlign, text.VertAlign, text.WrapMode,
			text.BoxWidth, text.Truncate, text.Style);
		if (!_textLayouts.TryGetValue(layout, out Engine_UiTextMesh.Built built))
		{
			built = Engine_UiTextMesh.Build(text, font.Font, scale);
			_textLayouts[layout] = built;
		}

		return built;
	}

	/// <summary>
	/// Gives a built mesh its material. In a pattern book, elements of equal looks take the SAME one:
	/// a book is never drawn, and on Direct3D 12 every material holds a 64 KB buffer of its own, so the
	/// thousand quads of one menu page cost 65 MB of video memory for some 250 looks. A shared one
	/// belongs to no mesh, so the first write through <see cref="EnsureOwnedMaterial"/> takes a copy.
	/// </summary>
	private void Paint<TLook>(MeshInstance3D mesh, Dictionary<TLook, ShaderMaterial> shared, TLook look,
		Func<TLook, ShaderMaterial> make) where TLook : struct
	{
		if (!KeepInactiveForCatalogue)
		{
			ShaderMaterial own = make(look);
			mesh.MaterialOverride = own;
			MarkOwnedMaterial(mesh, own);
			return;
		}

		if (!shared.TryGetValue(look, out ShaderMaterial? material))
		{
			material = make(look);
			OwnedMaterialMeshes.AddOrUpdate(material, SharedByBook);
			shared[look] = material;
		}

		mesh.MaterialOverride = material;
	}

	/// <summary>
	/// One shader for every quad, as the guest has: a single `guiquad` with a `g_DetailMapped`
	/// branch. See ui_quad.gdshader for the contract.
	/// </summary>
	private static ShaderMaterial QuadMaterialFor(QuadLook look)
	{
		var mat = new ShaderMaterial { Shader = QuadShader };
		mat.SetShaderParameter(OpacityName, look.Opacity);
		mat.SetShaderParameter("quad_base_size", QuadBaseSize);
		mat.SetShaderParameter(DiffuseTexName, look.Diffuse ?? FallbackWhiteTexture);
		mat.SetShaderParameter(DetailTexName, look.Detail ?? FallbackWhiteTexture);
		mat.SetShaderParameter(KeycapTexName, look.Keycap ?? FallbackWhiteTexture);
		mat.SetShaderParameter(HasDiffuseName, look.Diffuse is not null);
		mat.SetShaderParameter(DetailMappedName, look.Detail is not null);
		mat.SetShaderParameter(HasKeycapName, look.Keycap is not null);
		mat.SetShaderParameter(TintRgbName, look.Tint);
		mat.SetShaderParameter(TintAmountName, look.TintAmount);
		mat.SetShaderParameter(Uv1ScaleName, look.UvScale);
		mat.SetShaderParameter(Uv1OffsetName, look.UvOffset);
		if (look.PlayerTwo)
		{
			mat.SetShaderParameter(Engine_UiKeyGlyphs.PlayerTwoParameter, true);
		}

		if (look.Detail is not null)
		{
			mat.SetShaderParameter("detail_origin", look.DetailOrigin);
		}

		if (look.Clip is { } clip)
		{
			mat.SetShaderParameter(ClipRectName, clip);
		}

		return mat;
	}

	private static ShaderMaterial TextMaterialFor(TextLook look)
	{
		ShaderMaterial mat = TextMaterial(look.Colour, look.Atlas);
		if (look.Clip is { } clip)
		{
			mat.SetShaderParameter(ClipRectName, clip);
		}

		return mat;
	}

	/// <summary>
	/// A built quad's material, or null when the node is not one.
	/// </summary>
	private static ShaderMaterial? QuadMaterial(MeshInstance3D mesh) =>
		mesh.MaterialOverride is ShaderMaterial m && m.Shader == QuadShader ? m : null;

	/// <summary>
	/// A built label's material, or null when the node is not one. The SHADER discriminates —
	/// text and quads are both ShaderMaterial with different uniforms.
	/// </summary>
	private static ShaderMaterial? LabelMaterial(MeshInstance3D mesh) =>
		mesh.MaterialOverride is ShaderMaterial m && m.Shader == TextShader ? m : null;

	private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ShaderMaterial, object> OwnedMaterialMeshes = new();

	/// <summary>The owner of a material several elements of one pattern book share: no mesh.</summary>
	private static readonly object SharedByBook = new();

	internal static bool IsOwnedMaterial(MeshInstance3D mesh, ShaderMaterial material) =>
		!OwnedMaterialMeshes.TryGetValue(material, out object? owner) || ReferenceEquals(owner, mesh);

	internal static void MarkOwnedMaterial(MeshInstance3D mesh, ShaderMaterial material) =>
		OwnedMaterialMeshes.AddOrUpdate(material, mesh);

	/// <summary>
	/// <paramref name="material"/> when it is marked as <paramref name="mesh"/>'s own, else a private copy
	/// assigned to the mesh: a write through it never reaches a shared or unmarked material.
	/// </summary>
	internal static ShaderMaterial PrivateMaterial(MeshInstance3D mesh, ShaderMaterial material)
	{
		if (OwnedMaterialMeshes.TryGetValue(material, out object? owner) && ReferenceEquals(owner, mesh))
		{
			return material;
		}

		ShaderMaterial copy = Refii.Models.Engine_MaterialCopy.Shallow(material);
		mesh.MaterialOverride = copy;
		MarkOwnedMaterial(mesh, copy);
		return copy;
	}

	/// <summary>
	/// Copy-on-write material ownership for cloned UI meshes: returns <paramref name="mesh"/>'s private
	/// <see cref="ShaderMaterial"/>, duplicating a shared pattern-book material on first mutation while
	/// claiming freshly assigned standalone materials in-place.
	/// </summary>
	public static ShaderMaterial? EnsureOwnedMaterial(MeshInstance3D mesh)
	{
		if (mesh.MaterialOverride is not ShaderMaterial shared)
		{
			return null;
		}

		if (!OwnedMaterialMeshes.TryGetValue(shared, out object? owner))
		{
			MarkOwnedMaterial(mesh, shared);
			return shared;
		}

		if (ReferenceEquals(owner, mesh))
		{
			return shared;
		}

		ShaderMaterial copy = Refii.Models.Engine_MaterialCopy.Shallow(shared);
		mesh.MaterialOverride = copy;
		MarkOwnedMaterial(mesh, copy);
		return copy;
	}

	/// <summary>Gives a cloned quad a private material, so writing it cannot leak.</summary>
	public static bool OwnQuadMaterial(MeshInstance3D mesh) =>
		QuadMaterial(mesh) is not null && EnsureOwnedMaterial(mesh) is not null;

	/// <summary>Replaces a built quad's primary texture. Used where the guest names art we clone.</summary>
	public static bool SetQuadTexture(MeshInstance3D mesh, Texture2D? texture)
	{
		if (QuadMaterial(mesh) is null || EnsureOwnedMaterial(mesh) is not { } material)
		{
			return false;
		}

		material.SetShaderParameter(DiffuseTexName, texture ?? FallbackWhiteTexture);
		material.SetShaderParameter(HasDiffuseName, texture is not null);
		return true;
	}

	/// <summary>
	/// What a built mesh will actually paint — the one reader that knows every material kind.
	/// </summary>
	/// <param name="Painted">False when the mesh cannot draw at all — no material, or fully transparent.</param>
	/// <param name="Texture">The primary texture, or null for an untextured quad.</param>
	/// <param name="Opacity">Accumulated opacity.</param>
	/// <param name="Tint">The authored tint colour. Only acts at <paramref name="TintAmount"/>.</param>
	/// <param name="TintAmount">The subtractive weight. Zero means the tint does nothing.</param>
	/// <param name="DetailMapped">True when the RGB comes from a detail map, not from <paramref name="Texture"/>.</param>
	public readonly record struct QuadPaint(
		bool Painted, Texture2D? Texture, float Opacity, Color Tint, float TintAmount,
		bool DetailMapped);

	/// <summary>Reads what a mesh paints, whichever kind of material it carries.</summary>
	public static QuadPaint DescribeQuad(MeshInstance3D mesh)
	{
		if (QuadMaterial(mesh) is { } shader)
		{
			float opacity = shader.GetShaderParameter(OpacityName).AsSingle();
			Vector3 tint = shader.GetShaderParameter(TintRgbName).AsVector3();
			bool hasDiffuse = shader.GetShaderParameter(HasDiffuseName).AsBool();
			return new QuadPaint(
				opacity > 0.01f,
				hasDiffuse ? shader.GetShaderParameter(DiffuseTexName).As<Texture2D>() : null,
				opacity,
				new Color(tint.X, tint.Y, tint.Z),
				shader.GetShaderParameter(TintAmountName).AsSingle(),
				shader.GetShaderParameter(DetailMappedName).AsBool());
		}

		// A label carries its colour and coverage rather than a tint and an atlas rect.
		if (LabelMaterial(mesh) is { } label)
		{
			Color c = label.GetShaderParameter(ColourName).AsColor();
			return new QuadPaint(
				c.A > 0.01f, label.GetShaderParameter(AtlasName).As<Texture2D>(), c.A, c, 1f, false);
		}

		// Anything a host-authored screen built with a plain material of its own.
		if ((mesh.MaterialOverride ?? mesh.GetActiveMaterial(0)) is BaseMaterial3D basic)
		{
			Color albedo = basic.AlbedoColor;
			return new QuadPaint(
				albedo.A > 0.01f, basic.AlbedoTexture, albedo.A, albedo, 1f, false);
		}

		return new QuadPaint(false, null, 0f, Colors.White, 0f, false);
	}

	/// <summary>A built quad's accumulated opacity, or 1 when it is not one of ours.</summary>
	/// <summary>Where a cloned quad's authored alpha is kept, so fading never compounds.</summary>
	public const string AuthoredAlphaMeta = "authored_alpha";

	/// <summary>
	/// Gives every mesh in a cloned subtree a private material and records its authored alpha, so
	/// a later <see cref="FadeSubtree"/> is relative to the artist's value and cannot restyle the
	/// pattern book the clone came from.
	/// </summary>
	public static void OwnSubtreeMaterials(Node node)
	{
		if (node is MeshInstance3D mesh && OwnQuadMaterial(mesh))
		{
			mesh.SetMeta(AuthoredAlphaMetaName, QuadOpacity(mesh));
		}

		for (int i = 0, count = node.GetChildCount(); i < count; ++i)
		{
			OwnSubtreeMaterials(node.GetChild(i));
		}
	}

	/// <summary>Scales a whole subtree's art by an opacity, from each quad's authored alpha.
	/// Meshes without the recorded alpha are skipped — they were never owned.</summary>
	public static void FadeSubtree(Node node, float opacity)
	{
		if (node is MeshInstance3D mesh && mesh.HasMeta(AuthoredAlphaMetaName))
		{
			SetQuadOpacity(mesh, (float)mesh.GetMeta(AuthoredAlphaMetaName) * opacity);
		}

		for (int i = 0, count = node.GetChildCount(); i < count; ++i)
		{
			FadeSubtree(node.GetChild(i), opacity);
		}
	}

	public static float QuadOpacity(MeshInstance3D mesh) =>
		QuadMaterial(mesh)?.GetShaderParameter(OpacityName).AsSingle() ?? 1f;

	/// <summary>
	/// Writes a built quad's tint — the pair `SetTintingAmountAndDiffuseColour` writes. Both
	/// together: the subtract is `rgb -= (1 - tint) * amount`.
	/// </summary>
	public static bool SetQuadTint(MeshInstance3D mesh, Color colour, float amount)
	{
		if (QuadMaterial(mesh) is null || EnsureOwnedMaterial(mesh) is not { } material)
		{
			return false;
		}

		material.SetShaderParameter(TintRgbName, new Vector3(colour.R, colour.G, colour.B));
		material.SetShaderParameter(TintAmountName, amount);
		return true;
	}

	/// <summary>Updates visibility layer bit 0 only when the opaque threshold changes.</summary>
	public static void SetVisibilityLayer(MeshInstance3D mesh, float alpha)
	{
		uint wantLayers = alpha > 0.001f ? 1u : 0u;
		if (mesh.Layers != wantLayers)
		{
			mesh.Layers = wantLayers;
		}
	}

	/// <summary>Scales a built quad's opacity.</summary>
	public static bool SetQuadOpacity(MeshInstance3D mesh, float opacity)
	{
		if (QuadMaterial(mesh) is not { } existing)
		{
			return false;
		}

		SetVisibilityLayer(mesh, opacity);

		float current = existing.GetShaderParameter(OpacityName).AsSingle();
		if (Mathf.IsEqualApprox(current, opacity))
		{
			return true;
		}

		if (EnsureOwnedMaterial(mesh) is not { } material)
		{
			return false;
		}

		material.SetShaderParameter(OpacityName, opacity);
		return true;
	}

	/// <summary>
	/// A quad's detail map, when the record asks for one — the rule, the
	/// same on both titles, is <see cref="Engine_UiDetailMaps"/>. That branch's write of
	/// `buttondetailmap`'s hash to `+0x20C` is a dead store overwritten by the theme pick, so the
	/// slot alone chooses the texture. Null when it asks for none or the map is missing: without one
	/// the primary's RGB stands, which for these quads is flat magenta.
	/// </summary>
	private Texture2D? DetailFor(UiQuad q)
	{
		if (!Engine_UiDetailMaps.Asks(q.Source.DetailMapMode))
		{
			return null;
		}

		string path = Engine_UiDetailMaps.PathFor(q.Source.SecondaryTexture);
		if (!_detailMaps.TryGetValue(path, out Texture2D? detail))
		{
			detail = TextureResolver?.Invoke(path);
			_detailMaps[path] = detail;
		}

		if (detail is null)
		{
			++DetailMapsMissing;
		}

		return detail;
	}

	private Engine_UiScreen? _screen;

	/// <summary>Quads clipped to a mask's rect. Zero on a screen that authors none.</summary>
	public int MasksApplied;

	/// <summary>Mask elements built as bare nodes rather than drawn. One per mask.</summary>
	public int MasksSkipped;

	/// <summary>
	/// The rect an element is clipped to, its mask's, or null without one. The binding is by NAME, not hierarchy, so this reads
	/// <see cref="Engine_UiScreen.MaskByOrdinal"/> rather than walking the tree. The region is
	/// the mask's own quad, `position ± 50·scale`; its texture plays no part.
	/// </summary>
	private Vector4? ClipFor(UiNode n)
	{
		if (_screen is not { } screen || n.Ordinal < 0 ||
			n.Ordinal >= screen.MaskByOrdinal.Length)
		{
			return null;
		}

		int mask = screen.MaskByOrdinal[n.Ordinal];
		if (mask < 0 || mask >= screen.Nodes.Length)
		{
			return null;
		}

		// Centre and half-extent, from the slide-resolved values BuildTransform uses.
		UiNode m = screen.Nodes[mask];
		float halfW = 0.5f * QuadBaseSize * Mathf.Abs(m.ScaleX);
		float halfH = 0.5f * QuadBaseSize * Mathf.Abs(m.ScaleY);
		float cx = m.PositionX;
		float cy = m.PositionY;

		for (UiNode? up = m.Parent; up is not null; up = up.Parent)
		{
			cx = cx * up.ScaleX + up.PositionX;
			cy = cy * up.ScaleY + up.PositionY;
			halfW *= Mathf.Abs(up.ScaleX);
			halfH *= Mathf.Abs(up.ScaleY);
		}

		++MasksApplied;
		return new Vector4(cx - halfW, cy - halfH, cx + halfW, cy + halfH);
	}

	private readonly Dictionary<string, Texture2D?> _detailMaps = new();

	/// <summary>Quads drawn through a detail map — the frames, the wheels, the beams.</summary>
	public int DetailQuads;

	/// <summary>Quads that asked for a detail map and did not get one. Should be zero.</summary>
	public int DetailMapsMissing;

	/// <summary>
	/// Insets one axis of an atlas rect to texel centres, returning its offset and scale. A rect
	/// wider than a texel is pulled in half a texel each side, signed so a flipped rect
	/// (max &lt; min) insets inward. A zero-extent rect (a nine-slice stretch strip) keeps scale
	/// 0 and moves to the centre of the texel at <paramref name="min"/>. Anything narrower than
	/// a texel is left alone.
	/// </summary>
	private static (float Offset, float Scale) InsetAxis(float min, float max, float half)
	{
		float span = max - min;

		if (Mathf.Abs(span) > 2f * half)
		{
			float step = Mathf.Sign(span) * half;
			return (min + step, span - (2f * step));
		}

		return span == 0f ? (min + half, 0f) : (min, span);
	}

	private Transform3D BuildTransform(UiNode n)
	{
		var basis = Basis.Identity;
		if (n.RotationX != 0f || n.RotationY != 0f || n.RotationZ != 0f)
		{
			float sx = n.RotationX, sy = n.RotationY, sz = n.RotationZ;
			// Handedness, half one: conjugating a rotation by diag(1,1,-1) negates the
			// angles about X and Y and leaves the one about Z alone.
			basis = Basis.FromEuler(new Vector3(-sx, -sy, sz));
		}
		basis = basis.Scaled(new Vector3(n.ScaleX, n.ScaleY, n.ScaleZ));

		// The engine's local transform is ((p - pivot) * scale) * R + position — sub_8229E4B8
		// seeds the matrix translation with -(scale * pivot) BEFORE concatenating the rotation,
		// then adds position. In column-vector form T(position) * R * S * T(-pivot), so the
		// origin carries an extra -(R*S)*pivot term; dropping it displaces by pivot*scale.
		var pivot = new Vector3(n.PivotX, n.PivotY, ToGodotZ(n.PivotZ));
		var origin = new Vector3(n.PositionX, n.PositionY, ToGodotZ(n.PositionZ)) - basis * pivot;
		return new Transform3D(basis, origin);
	}

	/// <summary>
	/// Fable authors UI left-handed (X right, Y up, +Z away from the viewer); Godot is
	/// right-handed, so negate Z — not X, which renders mirrored. Applied per node rather than
	/// as one flip on the root, so no transform ends with a negative determinant.
	///
	/// Public because the clone path needs the same flip: an owned book writes the guest's
	/// stated transforms onto cloned nodes and must convert depth exactly as the build did.
	/// </summary>
	public static float ToGodotZ(float fableZ) => -fableZ;

	/// <summary>Reads an <c>x/y/z</c> attribute triple, if all three are present.</summary>
	public static bool TryReadVector(UiNode n, string prefix, out Vector3 value)
	{
		value = Vector3.Zero;
		if (!n.Element.TryGetAttribute(prefix + ".x", out var ax) || ax.Type != BgfValueType.Float)
			return false;
		if (!n.Element.TryGetAttribute(prefix + ".y", out var ay) || ay.Type != BgfValueType.Float)
			return false;
		if (!n.Element.TryGetAttribute(prefix + ".z", out var az) || az.Type != BgfValueType.Float)
			return false;
		value = new Vector3(ax.AsFloat(), ay.AsFloat(), az.AsFloat());
		return true;
	}

	/// <summary>
	/// Aims every camera in a built tree at its authored look-at point. Call after the
	/// tree is in the scene, since <see cref="Node3D.LookAt"/> needs global transforms.
	/// </summary>
	public static void ApplyCameraAiming(Node root)
	{
		// Not while detached: the aim comes from GLOBAL transforms and a detached node's is the
		// identity. `BuildDetached` calls this before attaching; the attaching caller calls it
		// again.
		if (root is Camera3D cam && cam.HasMeta(LookAtPointMeta) && cam.IsInsideTree())
		{
			// The look-at point is authored in the camera's parent space, so it rides through
			// the parent's global transform, handedness flip included.
			var local = (Vector3)cam.GetMeta(LookAtPointMeta);
			Vector3 target = cam.GetParent() is Node3D parent
				? parent.GlobalTransform * local
				: local;

			if (!cam.GlobalPosition.IsEqualApprox(target))
				cam.LookAt(target, Vector3.Up);
		}
		for (int i = 0, count = root.GetChildCount(); i < count; ++i)
			ApplyCameraAiming(root.GetChild(i));
	}

	/// <summary>
	/// Makes one camera current — every camera built from screen data starts off. Returns the
	/// camera activated; when the screen ships none, a framing camera is added under
	/// <paramref name="root"/>.
	/// </summary>
	public static Camera3D ActivateCamera(Node3D root, bool preferFraming = false)
	{
		if (preferFraming)
		{
			return AddFramingCamera(root);
		}

		return AddCanvasCamera(root);
	}

	/// <summary>
	/// The reference height a Gameface screen is RENDERED against — a fixed 720, not the
	/// presentation's own authored canvas (960x720 on 40 shipped presentations, 1280x720 on 8,
	/// 800x450 on 4; all scale-mode 1 "Fixed", so the aspect-fit branch at 0x82BB89B0 is dead).
	///
	/// The render scale divides by a literal 720: sub_822271A0 stores screenHeight * (1/720)
	/// (flt_82000BD4) into both axis scales before the draw (0x822272DC / 0x822272E4), and
	/// sub_826D6878 computes the same ratio at 0x826D697C-0x826D699C. A screen authored at
	/// 800x450 occupies 450 of the same 720 units, which is what makes it an overlay.
	/// </summary>
	public const float CanvasHeight = 720f;

	/// <summary>
	/// The guest ignores the authored camera: sub_82226DE0 hands the layer's camera and fov to
	/// SetCamera at vtable+0x20, which for the Gameface renderer (vtable 0x82006CC0) is
	/// 0x82B96E78 — <c>nullsub_1</c>, a single <c>blr</c>. clipnear/clipfar (0x834BE554 /
	/// 0x834BE558) have no readers at all.
	///
	/// Instead it scales uniformly by HEIGHT: sub_822271A0 stores screenHeight * (1/720) into
	/// both axis scales (+0xB0, +0xAC) before the draw, overwriting the constructor's
	/// aspect-corrected X. No letterbox, pillarbox or stretch — 720 units fill the viewport
	/// height and a wider window sees more. An orthographic camera of size 720 with
	/// KeepAspect.Height is that contract, with no perspective foreshortening by position.z.
	/// </summary>
	/// <summary>
	/// The widescreen design box the shipped screens paint into. The <c>.bgf</c> canvas field
	/// says 960x720, but the 16:9 art reaches ±640 (`pausemainmenu`'s backdrop is 1280 wide, its
	/// outermost frames end at ±636). Some screens overscan beyond it (`giftgivingscreen`'s
	/// backdrop is 1472), which is what makes an ultra-wide window safe.
	/// </summary>
	public const float DesignWidth = 1280f;

	/// <summary>
	/// The canvas scale. The console's is UI camera desc B (`sub_821A5F20`): fovY 10.2° at
	/// y -4000 over a 1280x720 backbuffer, one unit = 360 / (4000 · tan 5.1°) = 1.00843 px, a
	/// visible 16:9 canvas of 1269.3 units — and the in-game books are authored -636..+633, so
	/// even at the console's scale the narrower right cover stops 1.7 px short of the edge,
	/// hidden there by overscan. The remaster has no overscan: the scale is set so the +633
	/// side meets the edge exactly (640 / 633), which crops 3 px of leather on the left.
	/// </summary>
	public const float PixelsPerUnit = 640f / 633f;

	/// <summary>
	/// Sizes a canvas camera to the console's scale: <see cref="CanvasHeight"/> units of height
	/// at <see cref="PixelsPerUnit"/>, so the width the display shows follows its aspect. A
	/// deliberate step past the guest's `sub_822271A0`, which scales both axes from screen
	/// height alone and loses the sides on a narrow window; identical at 16:9.
	/// </summary>
	public static void FitCanvasCamera(Camera3D camera, Vector2 viewport)
	{
		if (viewport.X <= 0f || viewport.Y <= 0f)
		{
			return;
		}

		// Height is the anchor until the display is narrower than the authored 4:3 box. Both
		// layouts are 720 tall (in-game 960x720, front end 1280x720, widescreen markers moving
		// in-game furniture out to 1280 at 16:9), so pinning height gives 960 units at 4:3,
		// 1280 at 16:9, 1680 at 21:9. Below 4:3 pin the WIDTH instead, or authored content is
		// cropped; the slack goes vertical.
		if (viewport.X / viewport.Y >= MinimumWidth / CanvasHeight)
		{
			camera.KeepAspect = Camera3D.KeepAspectEnum.Height;
			camera.Size = CanvasHeight / PixelsPerUnit;
			VisibleHalfWidth = camera.Size * (viewport.X / viewport.Y) / 2f;
		}
		else
		{
			camera.KeepAspect = Camera3D.KeepAspectEnum.Width;
			camera.Size = MinimumWidth / PixelsPerUnit;
			VisibleHalfWidth = camera.Size / 2f;
		}
	}

	/// <summary>
	/// Half of the canvas width the fitted camera shows, in canvas units: 633 at 16:9, more on
	/// a wider window. A page whose art is authored to a 1280 box and has no backdrop (the
	/// co-op screen's frames stop at +630 / −672) anchors its outer pieces to this edge.
	/// </summary>
	public static float VisibleHalfWidth { get; private set; } = DesignWidth / 2f / PixelsPerUnit;

	/// <summary>
	/// Half of the menu canvas width allowed by <see cref="Engine_UiAspectLock.MenuMaxAspect"/>,
	/// clamped to <see cref="VisibleHalfWidth"/>. Keeps physical camera projection unchanged while
	/// constraining menu book spread and wide background scaling.
	/// </summary>
	public static float MenuHalfWidth
	{
		get
		{
			float maxAspect = Engine_UiAspectLock.MenuMaxAspect;
			if (!float.IsFinite(maxAspect) || maxAspect <= 0f)
			{
				return VisibleHalfWidth;
			}

			float maxHalf = (CanvasHeight / PixelsPerUnit) * maxAspect * 0.5f;
			return Mathf.Min(VisibleHalfWidth, maxHalf);
		}
	}

	/// <summary>Half of the 16:9 canvas, in canvas units — where the books' covers end.</summary>
	public const float DesignHalfWidth = DesignWidth / 2f / PixelsPerUnit;

	/// <summary>
	/// How far each half of a two-page book rides outward on a window wider than 16:9, in
	/// canvas units; 0 at 16:9 and narrower (or when locked to 16:9). The books are authored
	/// to the 16:9 edges, so a wider window opens the book — left half to the left edge, right
	/// half to the right — over the backdrop, rather than leaving it centred with bare sides.
	/// </summary>
	public static float WideShift => Mathf.Max(0f, MenuHalfWidth - DesignHalfWidth);

	/// <summary>
	/// The narrowest canvas the game authors — 960x720, the 4:3 layout 31 of the 36 shipped
	/// presentations are built on (the other five are the 1280-wide front end and co-op screens).
	/// Below this aspect the camera pins width instead of revealing more.
	/// </summary>
	public const float MinimumWidth = 960f;

	/// <summary>
	/// Creates a shared orthographic canvas camera using <see cref="CanvasEnvironment"/> so both
	/// Fable 2 and Fable 3 UI canvases isolate their world from main scene tone mapping.
	/// </summary>
	public static Camera3D CreateCanvasCamera(
		string name = "CanvasCamera",
		float near = 0.05f,
		float far = 100_000f,
		float z = 10_000f) =>
		new()
		{
			Name = name,
			Projection = Camera3D.ProjectionType.Orthogonal,
			Size = CanvasHeight,
			KeepAspect = Camera3D.KeepAspectEnum.Height,
			Near = near,
			Far = far,
			Current = true,
			Environment = CanvasEnvironment,
			Position = new Vector3(0f, 0f, z),
		};

	private static Camera3D AddCanvasCamera(Node3D root)
	{
		Camera3D camera = CreateCanvasCamera("CanvasCamera");

		root.AddChild(camera);

		// Sized from the viewport, so a non-16:9 window is right on the first frame.
		if (root.IsInsideTree())
		{
			FitCanvasCamera(camera, root.GetViewport().GetVisibleRect().Size);
		}

		return camera;
	}

	/// <summary>
	/// Adds an orthographic camera that frames every quad in the tree — orthographic because a
	/// UI screen is authored flat.
	/// </summary>
	private static Camera3D AddFramingCamera(Node3D root)
	{
		Aabb bounds = ComputeBounds(root);
		var camera = new Camera3D
		{
			Name = "FramingCamera",
			Projection = Camera3D.ProjectionType.Orthogonal,
			Near = 0.05f,
			Far = 100_000f,
			Current = true,
		};
		root.AddChild(camera);

		if (bounds.Size == Vector3.Zero)
		{
			camera.Size = 1000f;
			camera.GlobalPosition = new Vector3(0f, 0f, 1000f);
		}
		else
		{
			Vector3 centre = bounds.GetCenter();
			// After the handedness conversion the viewer is on the +Z side, which is
			// where the authored cameras land too.
			camera.Size = Mathf.Max(bounds.Size.X, bounds.Size.Y) * 1.05f;
			camera.GlobalPosition = new Vector3(centre.X, centre.Y, centre.Z + Mathf.Max(bounds.Size.Z, 1f) + 1000f);
		}

		camera.LookAt(bounds.Size == Vector3.Zero ? Vector3.Zero : bounds.GetCenter(), Vector3.Up);
		return camera;
	}

	/// <summary>Union of every visual's world-space AABB, or a zero box when the tree has none.</summary>
	private static Aabb ComputeBounds(Node root)
	{
		Aabb acc = default;
		bool seeded = false;
		Accumulate(root, ref acc, ref seeded);
		return acc;

		static void Accumulate(Node node, ref Aabb acc, ref bool seeded)
		{
			if (node is VisualInstance3D visual)
			{
				Aabb world = visual.GlobalTransform * visual.GetAabb();
				acc = seeded ? acc.Merge(world) : world;
				seeded = true;
			}
			for (int i = 0, count = node.GetChildCount(); i < count; ++i)
				Accumulate(node.GetChild(i), ref acc, ref seeded);
		}
	}

	private static Color ReadColour(UiNode n, string prefix, Color fallback)
	{
		bool any = false;
		float Read(string suffix, float d)
		{
			if (n.Element.TryGetAttribute(prefix + suffix, out var a) && a.Type == BgfValueType.Float)
			{
				any = true;
				// Authored colour channels are 0..255.
				return a.AsFloat() / 255f;
			}
			return d;
		}
		float r = Read(".r", fallback.R);
		float g = Read(".g", fallback.G);
		float b = Read(".b", fallback.B);
		return any ? new Color(r, g, b) : fallback;
	}

	/// <summary>
	/// The node name a document element is built under — Godot node names cannot contain
	/// <c>. : @ / " %</c> and authored names do. Public because a caller joining a built subtree
	/// back to the document must key on the same string.
	/// </summary>
	public static string NodeNameFor(string name) => SanitizeName(name);

	private static string SanitizeName(string name)
	{
		if (name.Length == 0)
			return "Node";

		Span<char> buf = stackalloc char[name.Length];
		for (int i = 0; i < name.Length; i++)
		{
			char c = name[i];
			buf[i] = c is '.' or ':' or '@' or '/' or '"' or '%' ? '_' : c;
		}
		return new string(buf);
	}

	/// <summary>
	/// Creates a shared 8-bit SDR (<c>UseHdr2D = false</c>) 3D UI <see cref="SubViewport"/> used by
	/// both Fable 2 (<c>GameUi</c>) and Fable 3 (<c>Fable3Canvas</c>, <c>Fable3WorldIcons</c>), halving
	/// full-window UI render-target memory and bandwidth compared to <c>RGBA16F</c>.
	/// </summary>
	public static SubViewport CreateCanvasViewport(
		string name,
		SubViewport.UpdateMode initialMode = SubViewport.UpdateMode.Disabled) =>
		new()
		{
			Name = name,
			OwnWorld3D = true,
			World3D = new World3D { Environment = CanvasEnvironment },
			TransparentBg = true,
			UseHdr2D = false,
			Msaa3D = Viewport.Msaa.Disabled,
			PositionalShadowAtlasSize = 0,
			UseOcclusionCulling = false,
			HandleInputLocally = false,
			GuiDisableInput = true,
			RenderTargetUpdateMode = initialMode,
		};

	/// <summary>
	/// Enables or disables a UI <see cref="SubViewport"/> only when its <see cref="SubViewport.RenderTargetUpdateMode"/>
	/// actually changes, avoiding redundant <see cref="RenderingServer"/> updates every frame.
	/// </summary>
	public static void SetViewportActive(SubViewport? viewport, bool active)
	{
		if (viewport is null)
		{
			return;
		}

		if (Refii.Core.Engine_RdHealth.IsDeviceLost)
		{
			active = false;
		}

		SubViewport.UpdateMode want = active ? SubViewport.UpdateMode.Always : SubViewport.UpdateMode.Disabled;
		if (viewport.RenderTargetUpdateMode != want)
		{
			viewport.RenderTargetUpdateMode = want;
		}
	}

	/// <summary>
	/// Packs a built tree into a scene file; Godot does the serialising.
	/// </summary>
	public static Error SaveAsScene(Node3D root, string path)
	{
		// PackedScene only keeps descendants whose owner is the root.
		SetOwnerRecursive(root, root);
		var packed = new PackedScene();
		Error err = packed.Pack(root);
		return err != Error.Ok ? err : ResourceSaver.Save(packed, path);
	}

	private static void SetOwnerRecursive(Node node, Node owner)
	{
		foreach (Node child in node.GetChildren())
		{
			child.Owner = owner;
			SetOwnerRecursive(child, owner);
		}
	}
}
