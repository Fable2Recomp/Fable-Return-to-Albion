using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Godot;

namespace Refii.Level;

/// <summary>
/// One draw per shadow pass for a batch of props, instead of one per surface.
/// </summary>
/// <remarks>
/// A shadow draw is one per surface per instance: no lit shader here qualifies for Godot's shared
/// shadow material, so nothing merges. Measured 2026-09-21 in Bowerstone Market, the streamer owns
/// 4,458 shadow-casting surfaces over 1,801 casters — 2.5 draws each, in every cascade that
/// reaches them — and the render thread is draw-call bound.
///
/// So a batch that casts gets a cast-only twin: a second MultiMesh holding the SAME transforms
/// over <see cref="Refii.Entities.Engine_ShadowProxy.MergedCaster"/>'s mesh — every opaque
/// surface as one, alpha-tested surfaces kept with their material, LODs carried — and the batch
/// itself stops casting. A single-node prop goes through <c>Engine_ShadowProxy.Sync</c> as an
/// entity does. The batch is what <c>Engine_ShadowReach</c> stops writing; the twin is what it
/// is handed.
///
/// A static twin collapses and restores single copies of a batch; those writes go through
/// <see cref="SetInstanceTransform"/> and <see cref="CoverBounds"/> so the shadow keeps step.
/// </remarks>
public static class Engine_PropShadow
{
	public const string NodeName = "ShadowProxy";

	/// <summary>Batches casting through a twin, and the surfaces those twins stand for. Run totals.</summary>
	public static int Batches;

	public static int SurfacesMerged;

	/// <summary>True when <paramref name="batch"/> casts shadows via a merged shadow twin (leaving the batch itself CastShadow.Off).</summary>
	public static bool HasShadowTwin(MultiMesh? batch) =>
		batch is not null && Twins.TryGetValue(batch, out _);

	private static readonly ConditionalWeakTable<MultiMesh, MultiMesh> Twins = new();

	private static readonly List<(MultiMeshInstance3D Batch, MultiMeshInstance3D Twin, float LongestAxis, float BatchSpread)> Pairs = new();

	private static bool _enabled = true;

	/// <summary>Debug lever: false hands every batch its own shadow back, for reading the cost as a difference.</summary>
	public static bool Enabled
	{
		get => _enabled;
		set
		{
			if (_enabled == value)
			{
				return;
			}

			_enabled = value;
			for (int i = Pairs.Count - 1; i >= 0; i--)
			{
				(MultiMeshInstance3D batch, MultiMeshInstance3D twin, _, _) = Pairs[i];
				if (!GodotObject.IsInstanceValid(batch) || !GodotObject.IsInstanceValid(twin))
				{
					Pairs.RemoveAt(i);
					continue;
				}

				Hand(batch, twin, toTwin: value);
			}
		}
	}

	/// <summary>For a level change, where the batches go away.</summary>
	public static void Forget()
	{
		Pairs.Clear();
		Deferred.Clear();
		Stated.Clear();
		StatedColors.Clear();
	}

	/// <summary>
	/// Each level batch's instance transforms, as the region build wrote them and every later
	/// write through <see cref="SetInstanceTransform"/> changed them.
	/// </summary>
	/// <remarks>
	/// Keyed by native <see cref="GodotObject.GetInstanceId"/> in a <see cref="ConcurrentDictionary{TKey, TValue}"/>
	/// cleared by <see cref="Forget"/> rather than <see cref="ConditionalWeakTable{TKey, TValue}"/>:
	/// <see cref="MultiMesh"/> is a <see cref="RefCounted"/> resource whose C# wrapper can be
	/// collected by Gen0/Gen2 GC while the native MultiMesh stays alive, which previously evicted
	/// cached transforms and caused 8,994 main-thread <c>MultimeshTransform</c> server syncs.
	/// </remarks>
	private static readonly ConcurrentDictionary<ulong, Transform3D[]> Stated = new();
	private static readonly ConcurrentDictionary<ulong, Color[]> StatedColors = new();

	/// <summary>Records a batch's instance transforms by native instance ID (pure-managed friendly).</summary>
	internal static void RecordBuiltById(ulong instanceId, Transform3D[] transforms)
	{
		if (instanceId != 0UL && transforms is not null)
		{
			Stated[instanceId] = transforms;
		}
	}

	/// <summary>Retrieves a batch's recorded transforms by native instance ID without touching native wrappers.</summary>
	internal static bool TryGetStatedTransformsById(ulong instanceId, int expectedCount, out Transform3D[]? transforms)
	{
		if (instanceId != 0UL &&
			Stated.TryGetValue(instanceId, out Transform3D[]? found) &&
			found.Length == expectedCount)
		{
			transforms = found;
			return true;
		}

		transforms = null;
		return false;
	}

	/// <summary>Records a batch's instance transforms as built. Any thread.</summary>
	public static void RecordBuilt(MultiMesh batch, Transform3D[] transforms) =>
		RecordBuiltById(batch.GetInstanceId(), transforms);

	/// <summary>Records a batch's per-instance colours from its packed upload buffer so readers avoid server syncs.</summary>
	public static void RecordBuiltColors(MultiMesh batch, float[] slots, int stride, int count)
	{
		if (count <= 0 || stride < 16 || slots.Length < count * stride)
		{
			return;
		}

		var colors = new Color[count];
		for (int i = 0; i < count; i++)
		{
			int baseIdx = i * stride + 12;
			colors[i] = new Color(slots[baseIdx], slots[baseIdx + 1], slots[baseIdx + 2], slots[baseIdx + 3]);
		}

		StatedColors[batch.GetInstanceId()] = colors;
	}

	/// <summary>Returns instance <paramref name="index"/>'s colour from C# when recorded, avoiding a server sync.</summary>
	public static Color InstanceColor(MultiMesh batch, int index)
	{
		if ((uint)index < (uint)batch.InstanceCount &&
			StatedColors.TryGetValue(batch.GetInstanceId(), out Color[]? colors) &&
			(uint)index < (uint)colors.Length)
		{
			return colors[index];
		}

		return Refii.Core.Engine_ServerSyncs.InstanceColor(batch, index);
	}

	/// <summary>Whether the build recorded this batch at all (whatever its count now).</summary>
	public static bool HasRecord(MultiMesh batch) => Stated.ContainsKey(batch.GetInstanceId());

	/// <summary>The batch's instance transforms without a readback, or null for a batch built elsewhere.</summary>
	public static Transform3D[]? StatedTransforms(MultiMesh batch) =>
		TryGetStatedTransformsById(batch.GetInstanceId(), batch.InstanceCount, out Transform3D[]? transforms)
			? transforms
			: null;

	/// <summary>
	/// Returns cached transforms if recorded, otherwise performs at most one bulk buffer readback
	/// per batch and caches the decoded transforms so callers never issue per-instance server syncs.
	/// </summary>
	public static Transform3D[]? EnsureStatedTransforms(MultiMesh batch)
	{
		int count = batch.InstanceCount;
		if (count <= 0)
		{
			return System.Array.Empty<Transform3D>();
		}

		if (TryGetStatedTransformsById(batch.GetInstanceId(), count, out Transform3D[]? cached))
		{
			return cached;
		}

		float[] buffer = Refii.Core.Engine_ServerSyncs.Buffer(batch);
		int stride = count > 0 ? buffer.Length / count : 0;
		if (stride < 12)
		{
			return null;
		}

		var parsed = new Transform3D[count];
		for (int i = 0; i < count; i++)
		{
			int at = i * stride;
			var basis = new Basis(
				new Vector3(buffer[at], buffer[at + 4], buffer[at + 8]),
				new Vector3(buffer[at + 1], buffer[at + 5], buffer[at + 9]),
				new Vector3(buffer[at + 2], buffer[at + 6], buffer[at + 10]));
			parsed[i] = new Transform3D(basis, new Vector3(buffer[at + 3], buffer[at + 7], buffer[at + 11]));
		}

		RecordBuilt(batch, parsed);
		return parsed;
	}

	/// <summary>Gives a batch whose mesh has just arrived its cast-only twin. Main thread.</summary>
	public static void Attach(MultiMeshInstance3D batch, ArrayMesh mesh)
	{
		if (!Refii.Entities.Engine_ShadowProxy.AnyShadowsEnabled(
				Refii.Entities.Engine_ShadowProxy.Enabled,
				Refii.Lighting.Engine_LevelLights.PlacedShadowsEnabled) ||
			batch.CastShadow == GeometryInstance3D.ShadowCastingSetting.Off ||
			batch.Multimesh is not { } source || batch.HasNode(NodeName) ||
			Refii.Entities.Engine_ShadowProxy.MergedCaster(mesh, out int merged, allowSingleOpaque: true) is not { } caster)
		{
			return;
		}

		int count = source.InstanceCount;
		float[] transforms;
		if (StatedTransforms(source) is { } stated)
		{
			transforms = new float[count * 12];
			for (int i = 0; i < count; i++)
			{
				WriteSlot(transforms, i * 12, stated[i]);
			}
		}
		else
		{
			float[] buffer = count > 0 ? Refii.Core.Engine_ServerSyncs.Buffer(source) : System.Array.Empty<float>();
			int stride = count > 0 ? buffer.Length / count : 0;
			if (stride < 12)
			{
				return;
			}

			// The transform is the first twelve floats of each slot; the colours behind it are
			// the lit batch's and the caster reads none.
			transforms = new float[count * 12];
			for (int i = 0; i < count; i++)
			{
				System.Array.Copy(buffer, i * stride, transforms, i * 12, 12);
			}
		}

		// The bounds before the buffer, as the batch itself is built: a transform write marks the
		// bounds dirty and they are recomputed from the mesh unless a custom box stands.
		var shadow = new MultiMesh
		{
			TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
			InstanceCount = count,
			CustomAabb = source.CustomAabb,
			Mesh = caster,
		};
		shadow.Buffer = transforms;

		var twin = new MultiMeshInstance3D
		{
			Name = NodeName,
			Multimesh = shadow,
			CastShadow = GeometryInstance3D.ShadowCastingSetting.ShadowsOnly,
			GIMode = GeometryInstance3D.GIModeEnum.Disabled,
			Layers = batch.Layers,
		};
		Vector3 itemSize = mesh.GetAabb().Size;
		float longestAxis = System.MathF.Max(itemSize.X, System.MathF.Max(itemSize.Y, itemSize.Z));
		float batchSpread = batch.HasMeta(Engine_PropStreamer.BatchSpreadMeta)
			? batch.GetMeta(Engine_PropStreamer.BatchSpreadMeta).AsSingle()
			: source.CustomAabb.Size.Length() * 0.5f;
		ApplyTwinNativeShadowRange(batch, twin, longestAxis, batchSpread);
		batch.AddChild(twin);
		Refii.Entities.Engine_ShadowTwinDither.Register(twin);
		// And the batch's dither band: the shadow fades with the copy, not at the cell's cut.
		Engine_PropFade.Copy(batch, twin);

		Twins.AddOrUpdate(source, shadow);
		Pairs.Add((batch, twin, longestAxis, batchSpread));
		++Batches;
		SurfacesMerged += merged;
		Hand(batch, twin, toTwin: _enabled);
	}

	private static void ApplyTwinNativeShadowRange(
		MultiMeshInstance3D batch, MultiMeshInstance3D twin, float longestAxis, float batchSpread)
	{
		float reachScale = Refii.Lighting.Engine_ShadowReach.ReadShadowReachScale();
		(float end, float margin) = Refii.Lighting.Engine_ShadowReach.ComputeNativeShadowRange(
			batch.VisibilityRangeEnd, longestAxis, batchSpread, reachScale);
		if (twin.VisibilityRangeEnd != end)
		{
			twin.VisibilityRangeEnd = end;
		}

		float appliedMargin = batch.VisibilityRangeEnd > 0f && end == batch.VisibilityRangeEnd
			? batch.VisibilityRangeEndMargin
			: margin;
		if (twin.VisibilityRangeEndMargin != appliedMargin)
		{
			twin.VisibilityRangeEndMargin = appliedMargin;
		}

		var fadeMode = batch.VisibilityRangeEnd > 0f && end == batch.VisibilityRangeEnd
			? batch.VisibilityRangeFadeMode
			: GeometryInstance3D.VisibilityRangeFadeModeEnum.Disabled;
		if (twin.VisibilityRangeFadeMode != fadeMode)
		{
			twin.VisibilityRangeFadeMode = fadeMode;
		}

		float shadowLodBias = Refii.Lighting.Engine_ShadowReach.ComputeShadowLodBias(reachScale);
		if (twin.LodBias != shadowLodBias)
		{
			twin.LodBias = shadowLodBias;
		}

		Refii.Lighting.Engine_ShadowReach.MarkNativeRangeGoverned(twin.GetInstanceId());
	}

	/// <summary>Re-stamps native <c>VisibilityRangeEnd</c> on all batch shadow twins after a CVar scale change.</summary>
	public static void RefreshNativeShadowRanges()
	{
		for (int i = Pairs.Count - 1; i >= 0; i--)
		{
			(MultiMeshInstance3D batch, MultiMeshInstance3D twin, float longestAxis, float batchSpread) = Pairs[i];
			if (!GodotObject.IsInstanceValid(batch) || !GodotObject.IsInstanceValid(twin))
			{
				Pairs.RemoveAt(i);
				continue;
			}

			ApplyTwinNativeShadowRange(batch, twin, longestAxis, batchSpread);
		}
	}

	/// <summary>Who casts: the twin, with the batch out of the reach policy's hands, or the reverse.</summary>
	private static void Hand(MultiMeshInstance3D batch, MultiMeshInstance3D twin, bool toTwin)
	{
		Refii.Entities.Engine_ShadowProxy.MarkProxied(batch.GetInstanceId(), toTwin);
		Refii.Entities.Engine_ShadowProxy.MarkProxied(twin.GetInstanceId(), !toTwin);
		batch.CastShadow = toTwin
			? GeometryInstance3D.ShadowCastingSetting.Off
			: GeometryInstance3D.ShadowCastingSetting.On;
		twin.CastShadow = toTwin
			? GeometryInstance3D.ShadowCastingSetting.ShadowsOnly
			: GeometryInstance3D.ShadowCastingSetting.Off;
		twin.Visible = toTwin;
		if (!toTwin)
		{
			Refii.Lighting.Engine_ShadowReach.Adopt(batch);
		}
	}

	/// <summary>
	/// Writes one copy's transform to the batch, and to its cast-only twin at the guest's
	/// half rate.
	/// </summary>
	/// <remarks>
	/// A MultiMesh slot write has no equality check in the server: it marks the buffer dirty,
	/// the instance updates, and every lamp paired with a CASTING instance redraws its map
	/// (`_update_instance`: `can_cast_shadows` → `make_shadow_dirty`, count 2). The lit batch
	/// does not cast once its twin does, so its slot can follow the guest every display frame
	/// for free; the twin is the caster, and it takes the slot on the same frames the
	/// villagers' shadow skeletons move (`Engine_GuestFrame.HalfRate`, 15 Hz), so a bobbing
	/// barge or a swinging sign under a lamp costs the map two redraws in eight frames, not
	/// eight. An unchanged transform is not written at all.
	/// </remarks>
	public static void SetInstanceTransform(MultiMesh batch, int instance, Transform3D transform)
	{
		Transform3D[]? stated = Stated.TryGetValue(batch.GetInstanceId(), out Transform3D[]? recorded) &&
			instance >= 0 && instance < recorded.Length
			? recorded
			: null;
		if (stated is not null && stated[instance].IsEqualApprox(transform))
		{
			return;
		}

		batch.SetInstanceTransform(instance, transform);
		if (stated is not null)
		{
			stated[instance] = transform;
		}
		Refii.Models.Engine_ClassicCasters.BatchChanged(batch);

		if (!Twins.TryGetValue(batch, out MultiMesh? shadow) || instance >= shadow.InstanceCount)
		{
			return;
		}

		if (stated is null || Refii.Core.Engine_GuestFrame.HalfRate || Immediate.TryGetValue(shadow, out _))
		{
			Refii.Core.Engine_InstanceUpdates.Note(Refii.Core.Engine_InstanceUpdates.Source.ShadowTwin);
			shadow.SetInstanceTransform(instance, transform);
			Deferred.Remove((batch, instance));
		}
		else
		{
			Deferred.Add((batch, instance));
		}
	}

	/// <summary>
	/// A classic batch caster's twin: the batch's recorded transforms over <paramref name="caster"/>
	/// (Engine_ClassicCasterMerge), kept in step by <see cref="SetInstanceTransform"/> and
	/// <see cref="CoverBounds"/>. Null for a batch built elsewhere (no record: no readback). Not
	/// a node; the classic cascades' own instance draws it. Main thread.
	/// </summary>
	public static MultiMesh? ClassicTwin(MultiMesh batch, ArrayMesh caster)
	{
		if (Twins.TryGetValue(batch, out MultiMesh? existing) && ReferenceEquals(existing.Mesh, caster))
		{
			return existing;
		}
		if (StatedTransforms(batch) is not { } stated)
		{
			return null;
		}
		var transforms = new float[stated.Length * 12];
		for (int i = 0; i < stated.Length; i++)
		{
			WriteSlot(transforms, i * 12, stated[i]);
		}
		var twin = new MultiMesh
		{
			TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
			InstanceCount = stated.Length,
			CustomAabb = batch.CustomAabb,
			Mesh = caster,
		};
		twin.Buffer = transforms;
		Twins.AddOrUpdate(batch, twin);
		Immediate.AddOrUpdate(twin, Marked);
		return twin;
	}

	/// <summary>Twins that take every slot write at once: the classic cascades redraw every frame anyway.</summary>
	private static readonly ConditionalWeakTable<MultiMesh, object> Immediate = new();

	private static readonly object Marked = new();

	/// <summary>Twin slots whose batch moved on a frame the twin does not take.</summary>
	private static readonly HashSet<(MultiMesh Batch, int Instance)> Deferred = new();

	/// <summary>
	/// Once per frame after the entities are placed: on a half-rate frame, the twins take every
	/// slot that moved since the last one. A twin never reads its slot back from the server.
	/// </summary>
	public static void FlushDeferred()
	{
		if (Deferred.Count == 0 || !Refii.Core.Engine_GuestFrame.HalfRate)
		{
			return;
		}

		if (Refii.Core.Engine_RdHealth.IsDeviceLost)
		{
			Refii.Core.Engine_RdHealth.NoteSuppressed();
			Deferred.Clear();
			return;
		}

		foreach ((MultiMesh batch, int instance) in Deferred)
		{
			if (Twins.TryGetValue(batch, out MultiMesh? shadow) && instance < shadow.InstanceCount &&
				Stated.TryGetValue(batch.GetInstanceId(), out Transform3D[]? stated) && instance < stated.Length)
			{
				Refii.Core.Engine_InstanceUpdates.Note(Refii.Core.Engine_InstanceUpdates.Source.ShadowTwin);
				shadow.SetInstanceTransform(instance, stated[instance]);
			}
		}

		Deferred.Clear();
	}

	/// <summary>The batch's bounds grew; the twin is culled by the same box.</summary>
	public static void CoverBounds(MultiMesh batch)
	{
		if (Twins.TryGetValue(batch, out MultiMesh? shadow))
		{
			Refii.Core.Engine_InstanceUpdates.Note(Refii.Core.Engine_InstanceUpdates.Source.ShadowTwin);
			shadow.CustomAabb = batch.CustomAabb;
		}
	}

	/// <summary>
	/// One Transform3D in MultiMesh buffer order: three rows of the basis, each followed by that
	/// row's origin component — the layout `Engine_PropStreamer` reads the buffer back in.
	/// </summary>
	public static void WriteSlot(float[] buffer, int at, Transform3D t) =>
		WriteSlot(System.MemoryExtensions.AsSpan(buffer), at, t);

	/// <inheritdoc cref="WriteSlot(float[], int, Transform3D)"/>
	public static void WriteSlot(System.Span<float> buffer, int at, Transform3D t)
	{
		buffer[at] = t.Basis.Column0.X;
		buffer[at + 1] = t.Basis.Column1.X;
		buffer[at + 2] = t.Basis.Column2.X;
		buffer[at + 3] = t.Origin.X;
		buffer[at + 4] = t.Basis.Column0.Y;
		buffer[at + 5] = t.Basis.Column1.Y;
		buffer[at + 6] = t.Basis.Column2.Y;
		buffer[at + 7] = t.Origin.Y;
		buffer[at + 8] = t.Basis.Column0.Z;
		buffer[at + 9] = t.Basis.Column1.Z;
		buffer[at + 10] = t.Basis.Column2.Z;
		buffer[at + 11] = t.Origin.Z;
	}
}
