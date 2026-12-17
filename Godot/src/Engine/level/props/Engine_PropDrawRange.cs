using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Godot;

namespace Refii.Level;

/// <summary>The render class the guest gives a placed model, from its `.mdl` header.</summary>
public enum PropModelClass
{
	/// <summary>StaticMesh: one model, drawn to its stated distance with a fade.</summary>
	Static,

	/// <summary>TreeMesh (`.mdl` byte 77 == 2): main, `_LOD1` and `_shadow` models.</summary>
	Tree,

	/// <summary>RepeatedMesh (`.mdl` byte 78 != 0): instanced geometry, one model.</summary>
	Repeated,
}

/// <summary>Which of a placement's models a node draws.</summary>
public enum PropRole
{
	Main,
	Lod,
	Shadow,
}

/// <summary>
/// The distances a level file states for one placement. Type-2 instances carry them per
/// instance (<see cref="FromStatic"/>); a type-21 foliage block carries one for the block.
/// </summary>
public readonly record struct StatedRange(
	float Draw, float Fade, float NearDraw, float NearFade, float Shadow, float Lod)
{
	/// <summary>
	/// A type-2 instance's floats (`sub_82AB9CF8`): [13] draw distance, [14] far-fade fraction,
	/// [16] S (msg+0x48), [17] L (msg+0x4C), [18] near-fade distance, [19] its fraction.
	/// </summary>
	public static StatedRange FromStatic(float[] values) =>
		new(values[13], values[14], values[18], values[19], values[16], values[17]);

	/// <summary>A foliage block: its draw distance and the fraction it fades over.</summary>
	public static StatedRange FromFoliage(float draw, float fade) => new(draw, fade, 0f, 0f, 0f, 0f);
}

/// <summary>
/// The guest's draw-distance and model-switch contract for placed props, and its Godot form.
/// </summary>
/// <remarks>
/// Every static placement in a level file carries its own draw distance
/// and fade; a TreeMesh carries a LOD distance L, a shadow distance S, and names a separate
/// `_LOD1` model and a cast-only `_shadow` model in its block header. The guest's rule:
///
/// - StaticMesh / RepeatedMesh (`sub_8221E5F0`): drawn to D, fading out linearly from
///   D·(1 − fade) to D; an optional near fade the same way from NearDraw; the shadow pass cuts
///   hard at D.
/// - TreeMesh (`sub_82208310`, `sub_822DAB20`): with F = max(D, S), the main model below L, the
///   `_LOD1` model from 0.75·L to max(L, F), both in the band between (no alpha on either); the
///   shadow pass draws ONLY the `_shadow` model, while the camera is within S. With no LOD model
///   the main model covers the whole range; with no shadow model the tree casts nothing.
/// - A foliage block (`sub_822261C8`): a hard cut at the block's D.
///
/// Godot's visibility range is measured to the NODE's box centre, so a batch switches as one;
/// the guest switches per placement. A batch spans one 32 m cell, which bounds the difference.
/// Godot's fade runs across end ± margin, so a guest fade from D·(1 − f) to D is end D − f·D/2
/// with margin f·D/2. The range also culls the directional shadow cascades
/// (`renderer_scene_cull.cpp` VIS_CHECK in the cascade loop), as the guest's pass-0 cut does.
/// </remarks>
public static class Engine_PropDrawRange
{
	/// <summary>Node metadata: {begin, begin margin, end, end margin, fade} the build stated.</summary>
	public const string Meta = "stated_range";

	/// <summary>Node metadata: un-spread stated far cutoff used for per-instance GPU indirect culling.</summary>
	public const string PerInstanceEndMeta = "stated_per_instance_end";

	/// <summary>
	/// Node metadata on a classic tree's main or LOD node: the guest's per-placement fade as
	/// {in start, 1/in length, in power, out end, 1/out length, out power}, a zero length
	/// being no fade on that side. The node's own visibility range is then a hard bound.
	/// </summary>
	public const string TreeBandMeta = "tree_fade_band";

	/// <summary>
	/// Whether a TreeMesh's shadow stops at its stated S (`tree_shadow_reach = "stated"`, the
	/// 360's rule) or uses the extended remaster reach ("full").
	/// </summary>
	public static bool TreeShadowStated { get; internal set; } = ReadTreeShadowStated();

	/// <summary>`prop_draw_distance_scale`: every stated distance, times this. 1 is the 360. Live.</summary>
	public static float DistanceScale { get; private set; } = ReadFloat("prop_draw_distance_scale", 1f, 0.25f, 8f);

	/// <summary>`prop_fade_fraction`: the least share of a range that fades rather than pops. Live.</summary>
	public static float FadeFloor { get; private set; } = ReadFloat("prop_fade_fraction", 0.15f, 0f, 0.9f);

	/// <summary>Placements whose stated distances were unusable and kept the screen-size rule. Run total.</summary>
	public static int Unstated;

	private sealed record RawStamp(
		StatedRange Range,
		PropModelClass ModelClass,
		PropRole Role,
		bool HasLod,
		float Spread,
		bool IsEntityDraw);

	private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GeometryInstance3D, RawStamp> RawStamps = new();

	private static readonly ConcurrentDictionary<string, PropModelClass> Classes = new();

	/// <summary>
	/// Re-reads draw-distance and fade CVars on live config change. Returns <c>true</c> if
	/// <paramref name="name"/> is one of the range scales and live nodes should be re-stamped.
	/// </summary>
	internal static bool RefreshLive(string name)
	{
		if (!name.Equals("prop_draw_distance_scale", StringComparison.OrdinalIgnoreCase) &&
			!name.Equals("prop_fade_fraction", StringComparison.OrdinalIgnoreCase) &&
			!name.Equals("entity_draw_distance_scale", StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}

		DistanceScale = ReadFloat("prop_draw_distance_scale", 1f, 0.25f, 8f);
		FadeFloor = ReadFloat("prop_fade_fraction", 0.15f, 0f, 0.9f);
		EntityDistanceScale = ReadFloat("entity_draw_distance_scale", 2f, 0.25f, 8f);
		return true;
	}

	/// <summary>Overrides live scales in unit tests without reading <c>refii.toml</c>.</summary>
	internal static void SetScalesForTesting(float distanceScale, float fadeFloor, float entityDistanceScale)
	{
		DistanceScale = Mathf.Clamp(distanceScale, 0.25f, 8f);
		FadeFloor = Mathf.Clamp(fadeFloor, 0f, 0.9f);
		EntityDistanceScale = Mathf.Clamp(entityDistanceScale, 0.25f, 8f);
	}

	private static float ReadFloat(string key, float fallback, float min, float max)
	{
		try
		{
			IReadOnlyDictionary<string, string> config = Refii.Core.Engine_RefiiConfig.Read(out _);
			return float.TryParse(
				Refii.Core.Engine_RefiiConfig.String(config, key, string.Empty),
				System.Globalization.NumberStyles.Float,
				System.Globalization.CultureInfo.InvariantCulture, out float value) && float.IsFinite(value)
				? Mathf.Clamp(value, min, max)
				: fallback;
		}
		catch (System.Exception)
		{
			return fallback;
		}
	}

	private static bool ReadTreeShadowStated()
	{
		try
		{
			IReadOnlyDictionary<string, string> config = Refii.Core.Engine_RefiiConfig.Read(out _);
			return Refii.Core.Engine_RefiiConfig.String(config, "tree_shadow_reach", "full")
				.Equals("stated", System.StringComparison.OrdinalIgnoreCase);
		}
		catch (System.Exception)
		{
			return false;
		}
	}

	/// <summary>
	/// A model's class from its header. Fable 2 v36 (<c>MeshHeader_ReadFlags</c> 0x82B8F568)
	/// places MeshType at byte 77 and Repeated at byte 78; Fable 3 v46/v47 (<c>sub_82D70950</c>)
	/// places them at bytes 89 and 90 after the 16-byte LodSizes array. Cached per path.
	/// </summary>
	public static PropModelClass ClassifyHeader(ReadOnlySpan<byte> bytes)
	{
		if (Refii.Models.Engine_MdlEngine47.IsMeshFile47(bytes))
		{
			if (bytes.Length <= Refii.Models.Engine_MdlEngine47.RepeatedOffset)
			{
				return PropModelClass.Static;
			}

			return bytes[Refii.Models.Engine_MdlEngine47.MeshTypeOffset] == 2 ? PropModelClass.Tree
				: bytes[Refii.Models.Engine_MdlEngine47.RepeatedOffset] != 0 ? PropModelClass.Repeated
				: PropModelClass.Static;
		}

		if (bytes.Length <= 78)
		{
			return PropModelClass.Static;
		}

		return bytes[77] == 2 ? PropModelClass.Tree
			: bytes[78] != 0 ? PropModelClass.Repeated
			: PropModelClass.Static;
	}

	public static PropModelClass ClassOf(string modelPath) =>
		Classes.GetOrAdd(modelPath, static path =>
		{
			byte[]? bytes = Refii.Models.Engine_BnkMeshLoader.ReadHead(path, 91);
			return bytes is null ? PropModelClass.Static : ClassifyHeader(bytes);
		});

	/// <summary>
	/// Records on <paramref name="node"/> the range it is drawn over, for the streamer to apply
	/// once its mesh stands. False when the stated values cannot describe a range, and the node
	/// keeps the streamer's own rule.
	/// </summary>
	/// <param name="spread">
	/// How far the node's placements sit from its box centre. Godot measures the range to that
	/// centre; the guest measures each placement (a foliage block, to its sphere's surface). The
	/// range is widened by the spread so no placement is dropped before its stated distance.
	/// </param>
	public static bool Stamp(
		GeometryInstance3D node, StatedRange range, PropModelClass modelClass, PropRole role, bool hasLod,
		float spread, bool isEntityDraw = false)
	{
		RawStamps.AddOrUpdate(node, new RawStamp(range, modelClass, role, hasLod, spread, isEntityDraw));
		return StampCore(node, range, modelClass, role, hasLod, spread, isEntityDraw, countUnstated: true);
	}

	/// <summary>Re-stamps <paramref name="node"/> from its unscaled build-time contract using live CVars.</summary>
	internal static bool RestampLive(GeometryInstance3D node)
	{
		if (!RawStamps.TryGetValue(node, out RawStamp? raw))
		{
			return false;
		}

		return StampCore(node, raw.Range, raw.ModelClass, raw.Role, raw.HasLod, raw.Spread, raw.IsEntityDraw, countUnstated: false);
	}

	private static bool StampCore(
		GeometryInstance3D node, StatedRange range, PropModelClass modelClass, PropRole role, bool hasLod,
		float spread, bool isEntityDraw, bool countUnstated)
	{
		StatedRange effective = isEntityDraw
			? range with { Draw = range.Draw * EntityDistanceScale }
			: range;
		StatedRange scaled = Scaled(effective);
		if (!Describe(scaled, modelClass, role, hasLod, out float[] stated))
		{
			if (countUnstated)
			{
				++Unstated;
			}
			return false;
		}

		if (modelClass == PropModelClass.Tree && role != PropRole.Shadow &&
			TreeBand(scaled, role, hasLod, Engine_TreeReach.BillboardsDrawn) is { } band)
		{
			StampBillboard(node, scaled, role, hasLod);
			// Both tree shaders fade each placement themselves (the classic TreeDefines, the
			// modern body's v_tree_fade), so the node's range only bounds where any copy can be
			// drawn: from the fade-in's start to the fade-out's end, widened both ways by the
			// batch's spread.
			float pad = spread > 0f && float.IsFinite(spread) ? spread : 0f;
			float begin = band[1] > 0f ? Mathf.Max(0f, band[0] - pad) : 0f;
			stated = new[] { begin, 0f, band[3] + pad, 0f, 0f };
			node.SetMeta(TreeBandMeta, band);
			node.SetMeta(PerInstanceEndMeta, band[3]);
			node.SetMeta(Meta, stated);
			Engine_TreeReach.StampFarModel(node, role, hasLod);
			return true;
		}

		float perInstanceEnd = stated[2];
		if (spread > 0f && float.IsFinite(spread))
		{
			// Not a tree's LOD start: pulled in by the spread it would put both models over the
			// trees nearest the camera. Only the far edges widen.
			if (stated[0] > 0f && modelClass != PropModelClass.Tree)
			{
				stated[0] = Mathf.Max(0f, stated[0] - spread);
			}

			if (stated[2] > 0f)
			{
				stated[2] += spread;
			}
		}

		if (perInstanceEnd > 0f)
		{
			node.SetMeta(PerInstanceEndMeta, perInstanceEnd);
		}

		node.SetMeta(Meta, stated);
		return true;
	}

	/// <summary>
	/// `entity_draw_distance_scale`: an entity's stated distance, times this. 1 is the 360; the
	/// shipped 2 keeps characters twice as far as the original drew them. Live.
	/// </summary>
	public static float EntityDistanceScale { get; private set; } = ReadFloat("entity_draw_distance_scale", 2f, 0.25f, 8f);

	/// <summary>
	/// The range an ENTITY states: its renderable's D (GDB `MaxDrawDistance` times the guest's
	/// class multiplier) and `DrawDistanceFadeRangeFactor`, carried inline in
	/// <see cref="Refii.Host.HostBridge.EntityDelta"/>. The animated gather
	/// (`sub_82219AB8`) and the rigid one (`sub_8221E5F0`) apply the same rule as a static
	/// placement: a fade to D and a hard shadow cut at D. <paramref name="spread"/> widens it as
	/// <see cref="Stamp"/> does, for a batch measured to its centre. Null when nothing usable is
	/// stated — a zero D is "never drawn" to the guest, and the node keeps the screen-size rule.
	/// </summary>
	public static float[]? EntityRange(float distance, float fadeFactor, float spread = 0f)
	{
		var range = new StatedRange(distance * EntityDistanceScale, Mathf.Max(fadeFactor, FadeFloor), 0f, 0f, 0f, 0f);
		if (!Describe(range, PropModelClass.Static, PropRole.Main, false, out float[] stated))
		{
			return null;
		}

		if (spread > 0f && float.IsFinite(spread))
		{
			stated[2] += spread;
		}

		return stated;
	}

	/// <summary>Records an entity's range on <paramref name="node"/>; <see cref="Apply"/> applies it.</summary>
	public static void StampEntity(GeometryInstance3D node, float[] stated) => node.SetMeta(Meta, stated);

	/// <summary>The farthest the node is drawn at: its range end plus the fade margin, or infinity.</summary>
	public static float Reach(float[] stated) =>
		stated.Length >= 4 && stated[2] > 0f ? stated[2] + stated[3] : float.PositiveInfinity;

	/// <summary>
	/// Applies a stamped range; false when the node carries none. A classic tree's fade band
	/// goes to its instance uniforms with <paramref name="mesh"/>'s box centre, the point the
	/// guest measures from.
	/// </summary>
	public static bool Apply(GeometryInstance3D node, Mesh? mesh = null)
	{
		if (!node.HasMeta(Meta))
		{
			return false;
		}

		float[] stated = node.GetMeta(Meta).AsFloat32Array();
		if (mesh is not null && node.HasMeta(TreeBandMeta) &&
			node.GetMeta(TreeBandMeta).AsFloat32Array() is { Length: >= 6 } band)
		{
			(band, stated) = Engine_TreeReach.Cap(band, stated);
			Engine_PropFade.StateBand(node, new Vector4(band[0], band[1], band[2], 0f),
				new Vector4(band[3], band[4], band[5], 0f), mesh.GetAabb().GetCenter());
		}

		return ApplyStated(node, stated);
	}

	/// <summary>`tree_far_reach`: the farthest any tree model draws, in metres; 0 keeps the stated reach.</summary>
	public const string TreeFarReachKey = Engine_TreeReach.TreeFarReachKey;

	/// <summary>`tree_far_reach` as last read: at start-up, then on each live change.</summary>
	public static float TreeFarReach => Engine_TreeReach.TreeFarReach;

	/// <summary>
	/// Node metadata on a tree node that draws the tree out to its far reach: its `_LOD1` model, or a
	/// main model with none. A main model that hands over to a `_LOD1` at L does not carry it.
	/// </summary>
	public const string TreeFarModelMeta = Engine_TreeReach.TreeFarModelMeta;

	/// <summary>`tree_lod_bias`: Godot's lod_bias on the far tree models; 1 keeps the shared mesh_lod_pixels rule.</summary>
	public const string TreeLodBiasKey = Engine_TreeReach.TreeLodBiasKey;

	/// <summary>`tree_lod_bias` as last read.</summary>
	public static float TreeLodBias => Engine_TreeReach.TreeLodBias;

	/// <summary>A tree node's band and range with its far end pulled in to reach metres.</summary>
	internal static (float[] Band, float[] Stated) CapTreeReach(float[] band, float[] stated, float reach) =>
		Engine_TreeReach.CapTreeReach(band, stated, reach);

	/// <summary>Applies <paramref name="stated"/> ({begin, begin margin, end, end margin, fade}).</summary>
	public static bool ApplyStated(GeometryInstance3D node, float[] stated)
	{
		if (stated.Length < 5)
		{
			return false;
		}

		node.VisibilityRangeBegin = stated[0];
		node.VisibilityRangeBeginMargin = stated[1];
		node.VisibilityRangeEnd = stated[2];
		node.VisibilityRangeEndMargin = stated[3];
		node.VisibilityRangeFadeMode = stated[4] > 0f
			? GeometryInstance3D.VisibilityRangeFadeModeEnum.Self
			: GeometryInstance3D.VisibilityRangeFadeModeEnum.Disabled;
		return true;
	}

	/// <summary>The stated distances times the scale; the fade no shorter than the floor.</summary>
	private static StatedRange Scaled(StatedRange r) => r with
	{
		Draw = r.Draw * DistanceScale,
		Lod = r.Lod * DistanceScale,
		Shadow = r.Shadow * DistanceScale,
		NearDraw = r.NearDraw * DistanceScale,
		Fade = Mathf.Max(r.Fade, FadeFloor),
	};

	/// <summary>
	/// Under classic, the node whose model is the placement's impostor — the LOD model, else the
	/// main one (`sub_822754F8` forces tier 3) — carries {F, cull} for Engine_ClassicBillboards:
	/// F = obj+0x258, the type-2 block's S or the definition's BillboardDistance (`sub_82A708E0`
	/// 0x82A7091C stores msg+0x48), and the cull obj+0x124 = max(D, F) (0x82A70928).
	/// </summary>
	private static void StampBillboard(GeometryInstance3D node, StatedRange r, PropRole role, bool hasLod)
	{
		if (!Engine_TreeReach.BillboardsDrawn || role != (hasLod ? PropRole.Lod : PropRole.Main) ||
			!float.IsFinite(r.Shadow) || r.Shadow <= 0f)
		{
			return;
		}

		node.SetMeta(Refii.Models.Engine_ClassicBillboards.Meta, new[] { r.Shadow, Mathf.Max(r.Draw, r.Shadow) });
	}

	/// <summary>
	/// A tree's per-placement fade (`sub_8220AF90`, verified 0x8220B054..0x8220B2D4), R1 the
	/// LOD distance L and R0 the LOD model's reach, d the eye's distance to the model's world box
	/// centre (`sub_822109B0`):
	///   main  alpha = sat((R1 - d) / 0.125 R1)^2                       — over [0.875, 1] R1
	///   LOD   alpha = sat((d - 0.75 R1) / 0.125 R1)^2 · sat((R0 - d) / 0.125 R0)
	/// (the LOD's fade-in here deviates: see below).
	/// A main model with no LOD model is, to the guest, drawn unfaded to its cull; here it takes
	/// the LOD's linear fade-out at its reach instead of popping (no impostor follows it).
	/// <paramref name="billboards"/>: cards draw the far trees (Engine_TreeReach.BillboardsDrawn).
	/// </summary>
	internal static float[]? TreeBand(StatedRange r, PropRole role, bool hasLod, bool billboards)
	{
		if (!float.IsFinite(r.Draw) || !float.IsFinite(r.Lod) || !float.IsFinite(r.Shadow))
		{
			return null;
		}

		float lod = Mathf.Max(r.Lod, 0f);
		float reach = Mathf.Max(lod, Mathf.Max(r.Draw, r.Shadow));
		// Under classic the impostor's model stops at F, fading out over [0.875, 1] F (tier 4,
		// `sub_8220AF90` 0x8220B054..: fadeOut = sat(1 - (d - 0.875 F) / 0.125 F)); the billboard
		// carries the placement from 0.75 F to the cull.
		bool impostor = role == (hasLod ? PropRole.Lod : PropRole.Main);
		if (billboards && impostor && r.Shadow > 0f)
		{
			reach = r.Shadow;
		}
		if (role == PropRole.Main)
		{
			return hasLod && lod > 0f
				? new[] { 0f, 0f, 1f, lod, 1f / (0.125f * lod), 2f }
				: reach > 0f ? new[] { 0f, 0f, 1f, reach, 1f / (0.125f * reach), 1f } : null;
		}

		// The LOD's fade-in is moved out to the main model's own band [0.875, 1] R1 and made
		// linear, so the two models trade places across one stretch: on the title's
		// [0.75, 0.875] R1 the LOD dithered in over a main model still drawn whole, and the
		// overlap read as a pale ghost on the trunk (user's call, 2026-10-13).
		return lod > 0f && reach > 0.875f * lod
			? new[] { 0.875f * lod, 1f / (0.125f * lod), 1f, reach, 1f / (0.125f * reach), 1f }
			: null;
	}

	internal static bool Describe(
		StatedRange r, PropModelClass modelClass, PropRole role, bool hasLod, out float[] stated)
	{
		stated = System.Array.Empty<float>();
		if (!float.IsFinite(r.Draw) || !float.IsFinite(r.Lod) || !float.IsFinite(r.Shadow))
		{
			return false;
		}

		if (modelClass != PropModelClass.Tree)
		{
			// A zero distance would be "never drawn" to the guest; from a file we parse
			// ourselves it is far likelier a misread, so it keeps the screen-size rule and is counted.
			if (r.Draw <= 0f)
			{
				return false;
			}

			float fade = Mathf.Clamp(r.Fade, 0f, 1f);
			float endMargin = fade * r.Draw * 0.5f;
			float begin = 0f;
			float beginMargin = 0f;
			if (r.NearDraw > 0f && float.IsFinite(r.NearDraw))
			{
				float nearFade = Mathf.Clamp(r.NearFade, 0f, 1f);
				beginMargin = nearFade * r.NearDraw * 0.5f;
				begin = r.NearDraw - beginMargin;
			}

			stated = new[] { begin, beginMargin, r.Draw - endMargin, endMargin,
				endMargin > 0f || beginMargin > 0f ? 1f : 0f };
			return true;
		}

		float far = Mathf.Max(r.Draw, r.Shadow);
		float lod = Mathf.Max(r.Lod, 0f);
		if (far <= 0f && lod <= 0f)
		{
			return false;
		}

		// THE CROSS-FADE (`sub_8220AF90`, modes from `sub_82208310`): with R1 = L the main
		// model fades out over [0.875 L, L] while the LOD model fades in over [0.75 L, 0.875 L]; here
		// the LOD fades in across the main's band instead (TreeBand), and out over the last eighth of its reach. Godot fades
		// across end +- margin, so a band [a, b] is end (a + b) / 2, margin (b - a) / 2.
		float reach = Mathf.Max(lod, far);
		switch (role)
		{
			case PropRole.Main:
				// With a LOD model the main one stops at L; without, modes 2 and 3 become 1 and
				// it covers the LOD's range as well.
				stated = hasLod
					? new[] { 0f, 0f, 0.9375f * lod, 0.0625f * lod, 1f }
					: new[] { 0f, 0f, 0.9375f * reach, 0.0625f * reach, 1f };
				return stated[2] > 0f;

			case PropRole.Lod:
				// Fades in across the main model's own band, as the classic shader's does (TreeBand).
				stated = new[] { 0.9375f * lod, 0.0625f * lod, 0.9375f * reach, 0.0625f * reach, 1f };
				return stated[2] > stated[0];

			default:
				// Cast-only: the guest's cut is S. In remaster "full" mode, extend tree shadows
				// generously (2x stated S, clamped to 100..150 m) so trees down the street and across
				// parks cast full shadows without drawing tree shadow meshes 300..2,000 m away.
				float shadowReach = TreeShadowStated
					? r.Shadow
					: Mathf.Clamp(r.Shadow > 0f ? r.Shadow * 2f : 120f, 100f, 150f);
				stated = new[] { 0f, 0f, shadowReach, 0f, 0f };
				return !TreeShadowStated || r.Shadow > 0f;
		}
	}
}
