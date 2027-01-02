using System.Collections.Generic;
using Godot;

namespace Refii.Lighting;

/// <summary>
/// How far each piece of a region casts a sun shadow, by how big it is.
/// </summary>
/// <remarks>
/// THE FAR CASCADE IS FOR THE LANDSCAPE, NOT FOR CRATES. The sun's shadow reaches 300 m because
/// anything outside the cascades stops existing to the light, and a horizon-low sun then shines
/// straight through the hills. But every barrel, sign and flowerpot in that 300 m is drawn into
/// the cascades too: measured 2026-09-04 in Bowerstone Market, the sun's four cascades were
/// 10,466 draw calls and 105M primitives of a 130M-primitive frame, and turning them off took
/// the frame from 15 to 23 fps. What a player can see of a hand-cart's shadow at 80 m is
/// nothing.
///
/// So the reach is per object and keyed on its own size: small dressing stops casting a long way
/// before the buildings do, and the terrain and the big geometry that motivated the 300 m keep
/// casting all the way out. Nothing is hidden — only its shadow stops being drawn — and the
/// cascades near the camera, which is all anyone inspects, are untouched.
///
/// The distance is to the NEAREST view's eye (<see cref="Refii.Core.Engine_Views"/>): on split
/// screen the cascades are drawn for both players, so a prop near either keeps its shadow.
/// </remarks>
public partial class Engine_ShadowReach : Node
{
	public const string NodeName = "ShadowReach";

	/// <summary>Debug lever: false leaves every instance casting, the way Godot built it.</summary>
	public static bool Enabled = true;

	/// <summary>Instances whose shadow is currently switched off.</summary>
	public static int Suppressed;

	/// <summary>Instances considered on the last pass.</summary>
	public static int Considered;

	/// <summary>Buffer distance to prevent boundary flickering when camera moves near cutoff.</summary>
	private const float HysteresisMetres = 8.0f;

	/// <summary>
	/// Computes the tiered sun shadow reach distance based on the object's longest extent.
	/// &lt;0.6m: 18m * scale (clutter / tableware / small debris)
	/// &lt;1.5m: 30m * scale (crates, barrels, stools, gravestones)
	/// &lt;3.5m: 55m * scale (carts, market stalls, tables, lamp posts, fences, bushes)
	/// &lt;8.0m: 95m * scale (modular building facades, canopies, sheds)
	/// &gt;=8.0m: PositiveInfinity (landscape, cliffs, hills, large trees, clocktowers, bridges)
	/// Returns PositiveInfinity when scale &lt;= 0 (culling disabled).
	/// </summary>
	public static float CalculateShadowReach(float longest, float reachScale)
	{
		if (reachScale <= 0f)
		{
			return float.PositiveInfinity;
		}

		return longest switch
		{
			< 0.6f => 18f * reachScale,
			< 1.5f => 30f * reachScale,
			< 3.5f => 55f * reachScale,
			< 8.0f => 95f * reachScale,
			_ => float.PositiveInfinity
		};
	}

	/// <summary>
	/// Resolves the Godot <see cref="GeometryInstance3D.CastShadow"/> and optional
	/// <see cref="Node3D.Visible"/> writes for an adopted instance. Cast-only proxies
	/// (<see cref="GeometryInstance3D.ShadowCastingSetting.ShadowsOnly"/>) MUST keep
	/// <c>ShadowsOnly</c> and toggle <c>Visible</c> instead of switching to <c>Off</c>,
	/// because in Godot 4 changing <c>ShadowsOnly</c> to <c>Off</c> enables main-camera
	/// color rendering and causes unlit/black coplanar Z-fighting against the real mesh.
	/// </summary>
	public static (GeometryInstance3D.ShadowCastingSetting CastShadow, bool? Visible) ResolveReachApplication(
		GeometryInstance3D.ShadowCastingSetting granted, bool withinReach)
	{
		if (granted == GeometryInstance3D.ShadowCastingSetting.ShadowsOnly)
		{
			return (GeometryInstance3D.ShadowCastingSetting.ShadowsOnly, withinReach);
		}

		return (withinReach ? granted : GeometryInstance3D.ShadowCastingSetting.Off, null);
	}

	/// <summary>
	/// Computes the CVar-scaled shadow range for skinned entity proxies (NPCs/creatures) from
	/// <c>sun_shadow_reach_scale</c>, <c>sun_shadow_distance</c>, and optional entity height
	/// (keeping large creatures/bosses casting across longer ranges while tightening humanoid clutter). Pure.
	/// </summary>
	public static float ComputeSkinnedShadowRange(float reachScale, float sunFarDepth, float entityHeight = 0f)
	{
		float scale = System.Math.Clamp(float.IsFinite(reachScale) ? reachScale : 1.0f, 0.1f, 5.0f);
		float heightScale = entityHeight > 2.5f && float.IsFinite(entityHeight)
			? System.Math.Clamp(entityHeight / 2.2f, 1.0f, 2.0f)
			: 1.0f;
		float scaled = 55.0f * scale * heightScale;
		return sunFarDepth > 0f ? System.MathF.Min(sunFarDepth, scaled) : scaled;
	}

	/// <summary>
	/// Combines an entity body's draw cutoff with its skinned shadow range so proxies never ignore
	/// <see cref="ComputeSkinnedShadowRange"/> when <paramref name="bodyVisibilityRangeEnd"/> is larger. Pure.
	/// </summary>
	public static float ResolveSkinnedShadowRangeEnd(float bodyVisibilityRangeEnd, float skinnedRange)
	{
		if (bodyVisibilityRangeEnd > 0f && skinnedRange > 0f)
		{
			return System.MathF.Min(bodyVisibilityRangeEnd, skinnedRange);
		}

		return bodyVisibilityRangeEnd > 0f ? bodyVisibilityRangeEnd : skinnedRange;
	}

	/// <summary>
	/// Computes the <c>LodBias</c> applied strictly to <c>ShadowsOnly</c> caster proxies so PCF-blurred
	/// shadow maps transition to coarser LODs earlier without altering main-camera visual detail. Pure.
	/// </summary>
	public static float ComputeShadowLodBias(float reachScale)
	{
		if (!float.IsFinite(reachScale) || reachScale <= 0f)
		{
			return 1.0f;
		}

		if (reachScale >= 1.4f)
		{
			return 1.0f;
		}

		return reachScale >= 1.15f ? 0.75f : 0.55f;
	}

	/// <summary>
	/// Conservative shadow-caster visibility decision combining distance reach, camera frustum,
	/// and CVar-scaled shadow-bleed radius. Large structures (&gt;= 8 m: buildings, cliffs, hills)
	/// always keep 360-degree shadow casting within reach so long shadows from behind the camera never pop;
	/// small/medium clutter (&lt; 8 m) outside both the expanded frustum and bleed radius skips shadow cascades. Pure.
	/// </summary>
	public static bool ShouldCastShadowWithFrustum(
		float itemExtent,
		float distanceToEye,
		float reachThreshold,
		bool inExpandedFrustum,
		float bleedRadius)
	{
		if (distanceToEye > reachThreshold)
		{
			return false;
		}

		if (itemExtent >= 8.0f)
		{
			return true;
		}

		return inExpandedFrustum || distanceToEye <= bleedRadius;
	}

	/// <summary>
	/// Computes the native <see cref="GeometryInstance3D.VisibilityRangeEnd"/> and margin for a
	/// cast-only proxy twin so Godot C++ <c>VIS_CHECK</c> handles sun-shadow cascade culling
	/// directly without per-frame C# polling. Pure.
	/// </summary>
	public static (float End, float Margin) ComputeNativeShadowRange(
		float drawRangeEnd, float itemLongestAxis, float batchSpread, float reachScale)
	{
		float shadowReach = CalculateShadowReach(itemLongestAxis, reachScale);
		float effectiveShadow = float.IsFinite(shadowReach)
			? shadowReach + System.MathF.Max(0f, batchSpread)
			: float.PositiveInfinity;
		float combined = drawRangeEnd > 0f
			? (float.IsFinite(effectiveShadow) ? System.MathF.Min(drawRangeEnd, effectiveShadow) : drawRangeEnd)
			: (float.IsFinite(effectiveShadow) ? effectiveShadow : 0f);
		float margin = combined > 0f ? System.MathF.Min(4f, combined * 0.1f) : 0f;
		return (combined, margin);
	}

	private static readonly HashSet<ulong> _nativeRangeGoverned = new();

	/// <summary>Marks a cast-only twin whose sun shadow reach is enforced natively via Godot VisibilityRangeEnd.</summary>
	public static void MarkNativeRangeGoverned(ulong id) => _nativeRangeGoverned.Add(id);

	/// <summary>True when <paramref name="id"/> is culled natively via VisibilityRangeEnd and must skip C# polling.</summary>
	public static bool IsNativeRangeGoverned(ulong id) => _nativeRangeGoverned.Contains(id);

	/// <summary>Clears region-scoped shadow reach tracking caches.</summary>
	public static void ClearCaches()
	{
		_offered.Clear();
		_withdrawn.Clear();
		_excluded.Clear();
		_nativeRangeGoverned.Clear();
	}

	private static bool _scaleHooked;

	private static void EnsureScaleHook()
	{
		if (_scaleHooked || Refii.Core.Engine_AppRoot.IsTestHost)
		{
			return;
		}

		_scaleHooked = true;
		Refii.Core.Engine_RefiiConfig.OnConfigChanged += (name, _) =>
		{
			if (string.Equals(name, "sun_shadow_reach_scale", System.StringComparison.OrdinalIgnoreCase))
			{
				Refii.Level.Engine_PropShadow.RefreshNativeShadowRanges();
				Refii.Entities.Engine_ShadowProxy.RefreshStaticNativeShadowRanges();
			}
		};
	}

	private static int _cachedScaleGen = int.MinValue;
	private static float _cachedReachScale = 1.0f;

	public static float ReadShadowReachScale()
	{
		EnsureScaleHook();
		int gen = Refii.Core.Engine_Switches.Generation;
		if (gen == _cachedScaleGen)
		{
			return _cachedReachScale;
		}

		float scale = 1.0f;
		try
		{
			scale = Mathf.Clamp(
				Refii.Core.Engine_RefiiConfig.Float(
					Refii.Core.Engine_RefiiConfig.Read(out _), "sun_shadow_reach_scale", 1.0f),
				0.1f, 5.0f);
		}
		catch (System.Exception)
		{
			scale = 1.0f;
		}

		_cachedReachScale = scale;
		_cachedScaleGen = gen;
		return scale;
	}

	/// <summary>Seconds a full pass over the region takes: the work is a slice per frame.</summary>
	private const double PassSeconds = 0.5;

	/// <summary>O(1) unordered removal of an entry in the active list.</summary>
	internal static void SwapRemoveAt<T>(List<T> list, int index)
	{
		int last = list.Count - 1;
		if (index < last)
		{
			list[index] = list[last];
		}

		list.RemoveAt(last);
	}

	private sealed class Entry
	{
		public GeometryInstance3D Node = null!;

		/// <summary>
		/// Taken WHEN THE NODE WAS ALIVE and never asked for again. A freed Godot object leaves a
		/// DISPOSED C# wrapper behind, and every member on it — `GetInstanceId` included — throws
		/// `ObjectDisposedException`; guest-drawn props retire constantly.
		/// </summary>
		public ulong Id;
		public bool Measured;
		public Aabb Bounds;
		public float ItemExtent;
		public GeometryInstance3D.ShadowCastingSetting Applied = (GeometryInstance3D.ShadowCastingSetting)(-1);

		/// <summary>What the instance cast with when taken — On, or ShadowsOnly for a cast-only proxy.</summary>
		public GeometryInstance3D.ShadowCastingSetting Granted = GeometryInstance3D.ShadowCastingSetting.On;
	}

	/// <summary>
	/// Instances outside the region the feed hands over: the props the GUEST draws, which hang
	/// beside the region where the walk below cannot reach them. Only entities with no skeleton
	/// are offered: a character is what the player is looking at and keeps its shadow.
	/// </summary>
	private static readonly List<GeometryInstance3D> _offered = new();

	/// <summary>Instances taken back, by id: a prop that turned out to be a character.</summary>
	private static readonly HashSet<ulong> _withdrawn = new();

	/// <summary>Offers this policy a guest-drawn prop. Main thread only.</summary>
	public static void Adopt(GeometryInstance3D instance)
	{
		// Not mounted under classic (GameWorld): nothing would drain the list.
		if (!Refii.Models.Engine_ClassicMaterial.Active && GodotObject.IsInstanceValid(instance) &&
			!_nativeRangeGoverned.Contains(instance.GetInstanceId()))
		{
			_offered.Add(instance);
		}
	}

	/// <summary>Takes one back and restores its shadow. Main thread only.</summary>
	public static void Release(GeometryInstance3D instance)
	{
		// A caller may hand over something already gone. Touching a freed node's wrapper throws
		// rather than returning; the pass drops what it no longer holds by itself.
		if (Refii.Core.Engine_CullingAudit.FreezeFreeCamActive || !GodotObject.IsInstanceValid(instance))
		{
			return;
		}

		if (instance.CastShadow == GeometryInstance3D.ShadowCastingSetting.ShadowsOnly)
		{
			instance.Visible = true;
		}
		else
		{
			instance.CastShadow = GeometryInstance3D.ShadowCastingSetting.On;
		}
		_withdrawn.Add(instance.GetInstanceId());
	}

	/// <summary>Instances whose OWNER switched the caster off, by id: never written again.</summary>
	private static readonly HashSet<ulong> _excluded = new();

	/// <summary>
	/// The owner's "this never casts", for an instance this policy may already hold — the
	/// streamer learns a plant sways only when its mesh arrives. Main thread only.
	/// </summary>
	public static void Exclude(GeometryInstance3D instance)
	{
		if (!GodotObject.IsInstanceValid(instance))
		{
			return;
		}

		instance.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
		_excluded.Add(instance.GetInstanceId());
	}

	private readonly List<GeometryInstance3D> _instances = new();
	private readonly List<Entry> _entries = new();
	private readonly Dictionary<ulong, Entry> _known = new();
	private int _cursor;
	private bool _collectedInitial;
	private Node? _watchedRegion;
	private int _suppressedThisPass;
	private readonly Vector3[] _eyes = new Vector3[2];

	private static Engine_ShadowReach? _activeInstance;

	/// <summary>
	/// Yields static shadow ownership of <paramref name="instance"/> to <see cref="Refii.Level.Engine_StaticHiZCuller"/>
	/// and immediately restores its granted shadow state if previously suppressed by <see cref="Engine_ShadowReach"/>.
	/// </summary>
	public static void YieldToStaticHiZ(GeometryInstance3D? instance)
	{
		if (instance is null || !GodotObject.IsInstanceValid(instance))
		{
			return;
		}

		if (_activeInstance is { } inst &&
			inst._known.TryGetValue(instance.GetInstanceId(), out Entry? entry) &&
			entry.Applied == GeometryInstance3D.ShadowCastingSetting.Off)
		{
			var (castShadow, visible) = ResolveReachApplication(entry.Granted, withinReach: true);
			if (instance.CastShadow != castShadow)
			{
				instance.CastShadow = castShadow;
			}
			if (visible.HasValue && instance.Visible != visible.Value)
			{
				instance.Visible = visible.Value;
			}
			entry.Applied = entry.Granted;
		}
	}

	private void OnRegionChildEntered(Node child)
	{
		_instances.Clear();
		if (child is GeometryInstance3D instance)
		{
			_instances.Add(instance);
		}
		if (child is not Skeleton3D)
		{
			Walk(child);
		}
		for (int i = 0; i < _instances.Count; i++)
		{
			Take(_instances[i]);
		}
	}

	public override void _EnterTree()
	{
		if (!IsNodeReady())
		{
			return;
		}

		_activeInstance = this;
		if (GetParent() is Node parent && !ReferenceEquals(_watchedRegion, parent))
		{
			_watchedRegion = parent;
			parent.ChildEnteredTree += OnRegionChildEntered;
		}
	}

	public override void _ExitTree()
	{
		if (ReferenceEquals(_activeInstance, this))
		{
			_activeInstance = null;
		}
		if (_watchedRegion is not null && GodotObject.IsInstanceValid(_watchedRegion))
		{
			_watchedRegion.ChildEnteredTree -= OnRegionChildEntered;
		}
		_watchedRegion = null;
	}

	/// <summary>
	/// A slice of the region per frame, never the whole of it. Bounds are measured once — the
	/// region's props do not move — the tree is walked once on attach and updated incrementally via
	/// <c>ChildEnteredTree</c> + <see cref="Adopt"/>, and the caster flag is written only when it changes.
	/// </summary>
	public override void _Process(double delta)
	{
		_activeInstance = this;
		if (Refii.Core.Engine_CullingAudit.FreezeFreeCamActive)
		{
			return;
		}

		using var _framePhase = Refii.Core.Engine_FramePhases.Measure("shadowreach");
		Camera3D? camera = Refii.Core.Engine_Views.Primary(GetViewport()?.GetCamera3D());
		if (camera is null || GetParent() is not Node region)
		{
			return;
		}

		if (!_collectedInitial)
		{
			_collectedInitial = true;
			_watchedRegion = region;
			region.ChildEnteredTree += OnRegionChildEntered;
			Collect(region);
			foreach (GeometryInstance3D instance in _instances)
			{
				Take(instance);
			}
		}

		if (_offered.Count != 0)
		{
			foreach (GeometryInstance3D instance in _offered)
			{
				if (GodotObject.IsInstanceValid(instance))
				{
					Take(instance);
				}
			}

			_offered.Clear();
		}

		if (_entries.Count == 0)
		{
			return;
		}

		// THE NEAREST EYE. On split screen a prop casts while it is within reach of either view.
		int eyes = 0;
		foreach (Camera3D view in Refii.Core.Engine_Views.Cameras(camera))
		{
			if (eyes < _eyes.Length)
			{
				_eyes[eyes++] = view.GlobalPosition;
			}
		}

		float reachScale = ReadShadowReachScale();
		float sunFarDepth = Engine_LevelLighting.ActiveSunShadowDistance;
		Vector3 lightTravel = Engine_LevelLighting.ActiveDirectionalLightTravelWorld;
		bool outdoorsInSunlight = sunFarDepth > 0f && !Engine_LightingFrame.CurrentInterior;
		int slice = System.Math.Max(1, (int)System.Math.Ceiling(_entries.Count * delta / PassSeconds));
		for (int n = 0; n < slice && _entries.Count != 0; n++)
		{
			if (_cursor >= _entries.Count)
			{
				_cursor = 0;
				Suppressed = _suppressedThisPass;
				Considered = _entries.Count;
				_suppressedThisPass = 0;

				// Every entry has been offered a withdrawal by now; what is left names
				// something this policy does not hold, and would otherwise never be dropped.
				_withdrawn.Clear();
			}

			Entry entry = _entries[_cursor];
			// A body that casts through Engine_ShadowProxy is not this policy's: its proxy is.
			if (!GodotObject.IsInstanceValid(entry.Node) || _withdrawn.Contains(entry.Id) ||
				_excluded.Contains(entry.Id) || Refii.Entities.Engine_ShadowProxy.IsProxied(entry.Id))
			{
				_known.Remove(entry.Id);
				_withdrawn.Remove(entry.Id);
				_excluded.Remove(entry.Id);
				SwapRemoveAt(_entries, _cursor);
				continue;
			}

			++_cursor;
			if (Refii.Level.Engine_StaticHiZCuller.Enabled &&
				Refii.Level.Engine_StaticHiZCuller.IsTracked(entry.Id))
			{
				continue;
			}
			if (!entry.Measured)
			{
				if (!TryMeasure(entry.Node, out entry.Bounds, out entry.ItemExtent))
				{
					continue;
				}

				entry.Measured = true;
			}

			float baseReach = CalculateShadowReach(entry.ItemExtent, reachScale);
			float distance = float.PositiveInfinity;
			for (int e = 0; e < eyes; e++)
			{
				Vector3 eye = _eyes[e];
				distance = Mathf.Min(distance, eye.Clamp(entry.Bounds.Position, entry.Bounds.End).DistanceTo(eye));
			}

			float reachThreshold = entry.Applied != GeometryInstance3D.ShadowCastingSetting.Off &&
				entry.Applied != (GeometryInstance3D.ShadowCastingSetting)(-1)
				? baseReach + HysteresisMetres
				: baseReach;
			bool withinReach = !Refii.Level.Engine_StaticHiZCuller.IsShadowSuppressedByHiZ(entry.Id);
			if (withinReach && Enabled)
			{
				if (distance > reachThreshold)
				{
					withinReach = false;
				}
				else if (outdoorsInSunlight)
				{
					bool casterIndoors = (entry.Node.Layers & Engine_LightZones.IndoorMask) != 0u &&
						Engine_LightZones.IsEnclosed(entry.Node.Layers);
					Vector3 boxCenter = entry.Bounds.GetCenter();
					Vector3 boxHalf = entry.Bounds.Size * 0.5f;
					Refii.Core.Engine_VisibilityOracle.VisibilityTier approxTier =
						Refii.Core.Engine_VisibilityOracle.IsAabbInAnyView(boxCenter, boxHalf, 0.25f)
							? Refii.Core.Engine_VisibilityOracle.VisibilityTier.VisibleNear
							: Refii.Core.Engine_VisibilityOracle.VisibilityTier.FrustumCulled;
					withinReach = Refii.Core.Engine_VisibilityOracle.EvaluateSunShadowVisibilityForBounds(
						boxCenter,
						boxHalf,
						lightTravel,
						sunFarDepth,
						reachScale,
						entry.ItemExtent,
						casterIndoors: casterIndoors,
						outdoorsInSunlight: true,
						approxTier);
				}
			}
			GeometryInstance3D.ShadowCastingSetting wanted =
				withinReach
					? entry.Granted
					: GeometryInstance3D.ShadowCastingSetting.Off;

			if (wanted == GeometryInstance3D.ShadowCastingSetting.Off)
			{
				++_suppressedThisPass;
			}

			if (entry.Applied != wanted)
			{
				var (castShadow, visible) = ResolveReachApplication(entry.Granted, withinReach);
				if (entry.Node.CastShadow != castShadow)
				{
					entry.Node.CastShadow = castShadow;
				}

				if (visible.HasValue && entry.Node.Visible != visible.Value)
				{
					entry.Node.Visible = visible.Value;
				}

				entry.Applied = wanted;
			}
		}
	}

	private static bool TryMeasure(GeometryInstance3D node, out Aabb worldBounds, out float longestItemAxis)
	{
		if (node is MultiMeshInstance3D mmi)
		{
			if (mmi.Multimesh is not { } mm || mm.Mesh is not { } batchMesh)
			{
				worldBounds = default;
				longestItemAxis = 0f;
				return false;
			}

			Aabb localBounds = mm.CustomAabb.Size != Vector3.Zero ? mm.CustomAabb : batchMesh.GetAabb();
			worldBounds = mmi.GlobalTransform * localBounds;
			Vector3 itemSize = batchMesh.GetAabb().Size;
			longestItemAxis = Mathf.Max(itemSize.X, Mathf.Max(itemSize.Y, itemSize.Z));
			return true;
		}

		if (node is MeshInstance3D mi)
		{
			if (mi.Mesh is not { } mesh)
			{
				worldBounds = default;
				longestItemAxis = 0f;
				return false;
			}

			Aabb meshAabb = mesh.GetAabb();
			Aabb local = mi.CustomAabb.Size != Vector3.Zero ? mi.CustomAabb : meshAabb;
			worldBounds = mi.GlobalTransform * local;
			Vector3 itemSize = meshAabb.Size * mi.GlobalTransform.Basis.Scale.Abs();
			longestItemAxis = Mathf.Max(itemSize.X, Mathf.Max(itemSize.Y, itemSize.Z));
			return true;
		}

		Aabb custom = node.CustomAabb;
		if (custom.Size == Vector3.Zero)
		{
			worldBounds = default;
			longestItemAxis = 0f;
			return false;
		}

		worldBounds = node.GlobalTransform * custom;
		Vector3 size = worldBounds.Size;
		longestItemAxis = Mathf.Max(size.X, Mathf.Max(size.Y, size.Z));
		return true;
	}

	private void Take(GeometryInstance3D instance)
	{
		if (!GodotObject.IsInstanceValid(instance))
		{
			return;
		}

		ulong id = instance.GetInstanceId();
		if (_nativeRangeGoverned.Contains(id))
		{
			return;
		}

		// Taking back cancels a withdrawal, and this runs before the pass that acts on one.
		// A prop that changes mesh releases and re-offers itself on the same frame; without
		// this the pass would find the id still withdrawn and drop the entry for good.
		if (_known.TryGetValue(id, out Entry? held))
		{
			_withdrawn.Remove(id);
			held.Measured = false;
			return;
		}

		// The policy withdraws a shadow; it never grants one. An instance its owner built
		// with the caster off (foliage, FX) is not this policy's to switch on.
		GeometryInstance3D.ShadowCastingSetting granted = instance.CastShadow;
		if (granted == GeometryInstance3D.ShadowCastingSetting.Off ||
			Refii.Entities.Engine_ShadowProxy.IsProxied(id))
		{
			return;
		}

		_withdrawn.Remove(id);
		var entry = new Entry { Node = instance, Id = id, Granted = granted };
		_known[id] = entry;
		_entries.Add(entry);
	}

	private void Collect(Node region)
	{
		_instances.Clear();
		Walk(region);
	}

	private void Walk(Node node)
	{
		int count = node.GetChildCount();
		for (int i = 0; i < count; i++)
		{
			Node child = node.GetChild(i);
			// Characters and the entities the guest places are NOT dressing: they are what the
			// player is looking at, they move, and there are few of them. The feed hangs them
			// beside the region, so this walk does not reach them at all — but a rig inside a
			// region (a level's own animated piece) is left alone here as well.
			if (child is Skeleton3D)
			{
				continue;
			}

			if (child is GeometryInstance3D instance)
			{
				_instances.Add(instance);
			}

			Walk(child);
		}
	}
}
