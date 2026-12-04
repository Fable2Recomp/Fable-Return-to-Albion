using System.Collections.Generic;
using Godot;

namespace Refii.Entities;

/// <summary>
/// The guest's props that STAND STILL, drawn from batches instead of a node apiece.
/// </summary>
/// <remarks>
/// The guest places crates, stall parts, bottles and railings as entities, and the feed gives each
/// a MeshInstance3D: its own draws in the frame and in every shadow pass, its own entry in the
/// renderer's spatial index — which each fixture's shadow cull walks — and its own light pairing.
/// Measured 2026-09-22 in Bowerstone Market: hiding the entities takes the frame from 23.8 to
/// 12.6 ms, about 500 of the ~720 entity bodies are rigid props over at most 145 meshes, and 34 of
/// 4,437 entities change on a walk.
///
/// So a prop the guest has left unchanged for <see cref="StillWalks"/> walks is PROMOTED: its node
/// is hidden — which takes it, and its cast-only child, out of the index — and a slot in the batch
/// for its (mesh, layers, cell) draws it where the node stood. The node stays: every other part of
/// the feed keeps its handle, and the moment the guest states a change the prop is DEMOTED — slot
/// released, node shown — before anything places it. A batch casts through a merged twin exactly
/// as the streamer's do. Only under the unified lighting model, where instance lighting is the
/// theme's and not a per-prop probe sample.
/// </remarks>
public partial class Engine_EntityBatches : Node3D
{
	public const string NodeName = "EntityBatches";

	/// <summary>Walks a prop must go unchanged before it is batched: two seconds of guest frames.</summary>
	public const int StillWalks = 60;

	/// <summary>Debug lever: false demotes everything and promotes nothing.</summary>
	public static bool Enabled = true;

	/// <summary>
	/// Set to true by P4A (<see cref="Engine_StaticWorldRegistry.StaticWorldOwnershipActive"/>) once
	/// stationary `.save` props are 100% VFS-owned, permanently retiring runtime entity batching.
	/// </summary>
	public static bool RetiredByStaticWorldOwnership { get; set; }

	/// <summary>
	/// Minimum entities of the same (mesh, layers, cell, range) required before promoting into a
	/// MultiMesh batch. On Forward+, keeping sparse cells (&lt; 4) as individual MeshInstance3D nodes
	/// preserves per-prop Embree occlusion culling while Forward+ automatic instancing merges draws.
	/// </summary>
	public static int MinInstancesPerCell = 1;

	/// <summary>
	/// The square edge a batch gathers its props over: twice the props' 32 m cell. Android's
	/// `android_entity_batches = "cells"` sets a finer one, only while nothing is batched.
	/// </summary>
	public static float CellMetres = Refii.Level.Engine_LevelProps.BatchCellMetres * 2f;

	/// <summary>Props drawn from a batch now, batches standing, and promotions and demotions as run totals.</summary>
	public static int Batched;

	public static int Batches;

	public static long Promotions;

	public static long Demotions;

	private sealed class Batch
	{
		public MultiMeshInstance3D Node = null!;
		public MultiMesh Mesh = null!;
		public MultiMesh? Caster;
		public readonly List<uint> Owners = new();
		public readonly List<Transform3D> Transforms = new();
		public Aabb Bounds;
		public Aabb Local;
		public bool BoundsDirty;

		/// <summary>The range its entities state (all alike: it is in the key), or null.</summary>
		public float[]? Range;
	}

	/// <summary>
	/// Keyed by the stated range end too, in whole metres: a batch draws its entities to one range,
	/// so two entities of one mesh that state different distances never share one.
	/// </summary>
	private readonly Dictionary<(Mesh Mesh, uint Layers, Vector3I Cell, int RangeEnd), Batch> _batches = new();

	private readonly Dictionary<(Mesh Mesh, uint Layers, Vector3I Cell, int RangeEnd), HashSet<uint>> _pendingCandidates = new();

	private readonly Dictionary<uint, (Batch Batch, int Slot)> _slots = new();

	private long _litGeneration = long.MinValue;

	public bool Contains(uint entity) => _slots.ContainsKey(entity);

	/// <summary>Computes the tight union world-space AABB of <paramref name="transforms"/> over <paramref name="localAabb"/>. Pure.</summary>
	public static Aabb ComputeUnionBounds(System.ReadOnlySpan<Transform3D> transforms, Aabb localAabb)
	{
		if (transforms.Length == 0)
		{
			return new Aabb(Vector3.Zero, Vector3.One);
		}

		Aabb merged = transforms[0] * localAabb;
		for (int i = 1; i < transforms.Length; i++)
		{
			merged = merged.Merge(transforms[i] * localAabb);
		}

		return merged;
	}

	/// <summary>
	/// Draws <paramref name="entity"/> from a batch at <paramref name="local"/>, this node's space,
	/// to <paramref name="range"/> when the entity states one. Main thread.
	/// </summary>
	public bool Promote(uint entity, ArrayMesh mesh, uint layers, Transform3D local, float[]? range)
	{
		if (!Enabled || RetiredByStaticWorldOwnership || _slots.ContainsKey(entity))
		{
			return false;
		}

		float cellMetres = CellMetres;
		var cell = new Vector3I(Mathf.FloorToInt(local.Origin.X / cellMetres),
			0, Mathf.FloorToInt(local.Origin.Z / cellMetres));
		int rangeKey = range is null ? -1 : Mathf.RoundToInt(range[2] / 16f) * 16;
		var key = (mesh, layers, cell, rangeKey);
		if (!_batches.TryGetValue(key, out Batch? batch))
		{
			if (MinInstancesPerCell > 1)
			{
				if (!_pendingCandidates.TryGetValue(key, out HashSet<uint>? candidates))
				{
					candidates = new HashSet<uint>();
					_pendingCandidates[key] = candidates;
				}

				candidates.Add(entity);
				if (candidates.Count < MinInstancesPerCell)
				{
					return false;
				}

				_pendingCandidates.Remove(key);
			}

			batch = Create(mesh, layers);
			batch.Range = range;
			_batches[key] = batch;
			++Batches;
		}

		int slot = batch.Owners.Count;
		if (slot >= batch.Mesh.InstanceCount)
		{
			Grow(batch);
		}

		batch.Owners.Add(entity);
		batch.Transforms.Add(local);
		Aabb box = local * batch.Local;
		batch.Bounds = slot == 0 ? box : batch.Bounds.Merge(box);
		Write(batch, slot, local);
		Cover(batch);
		batch.Mesh.VisibleInstanceCount = batch.Owners.Count;
		if (batch.Caster is not null)
		{
			batch.Caster.VisibleInstanceCount = batch.Owners.Count;
		}

		_slots[entity] = (batch, slot);
		++Batched;
		++Promotions;
		return true;
	}

	/// <summary>Releases <paramref name="entity"/>'s slot; true when it held one. The caller shows the node.</summary>
	public bool Demote(uint entity)
	{
		if (!_slots.Remove(entity, out (Batch Batch, int Slot) held))
		{
			return false;
		}

		// The last slot moves into the freed one: a batch has no holes, only a visible prefix.
		Batch batch = held.Batch;
		int last = batch.Owners.Count - 1;
		if (held.Slot != last)
		{
			uint moved = batch.Owners[last];
			batch.Owners[held.Slot] = moved;
			batch.Transforms[held.Slot] = batch.Transforms[last];
			_slots[moved] = (batch, held.Slot);
			Write(batch, held.Slot, batch.Transforms[last]);
		}

		batch.Owners.RemoveAt(last);
		batch.Transforms.RemoveAt(last);
		batch.Mesh.VisibleInstanceCount = batch.Owners.Count;
		if (batch.Caster is not null)
		{
			batch.Caster.VisibleInstanceCount = batch.Owners.Count;
		}

		if (batch.Owners.Count == 0)
		{
			batch.Bounds = default;
			batch.BoundsDirty = false;
			batch.Mesh.CustomAabb = new Aabb(Vector3.Zero, Vector3.One);
			if (batch.Caster is not null)
			{
				batch.Caster.CustomAabb = new Aabb(Vector3.Zero, Vector3.One);
			}
		}
		else
		{
			batch.BoundsDirty = true;
		}

		--Batched;
		++Demotions;
		return true;
	}

	/// <summary>
	/// Recomputes tight bounds on batches that lost slots via <see cref="Demote"/> so empty or
	/// shrunk batches never retain oversized occlusion/frustum AABBs.
	/// </summary>
	public void TrimDirtyBounds()
	{
		foreach (Batch batch in _batches.Values)
		{
			if (!batch.BoundsDirty || batch.Transforms.Count == 0)
			{
				continue;
			}

			batch.BoundsDirty = false;
			batch.Bounds = ComputeUnionBounds(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(batch.Transforms), batch.Local);
			Cover(batch, ranges: true);
		}
	}

	/// <summary>Once a walk: the theme's lighting reaches the batches when it moves, and shrunk bounds tighten.</summary>
	public void Refresh()
	{
		TrimDirtyBounds();

		long generation = Refii.Lighting.Engine_LevelBakedLighting.LightingGeneration;
		if (generation == _litGeneration)
		{
			return;
		}

		_litGeneration = generation;
		foreach (Batch batch in _batches.Values)
		{
			Light(batch);
		}
	}

	/// <summary>The feed is per level and takes its batches with it; the totals are the process's.</summary>
	public override void _ExitTree()
	{
		Batched -= _slots.Count;
		Batches -= _batches.Count;
		_slots.Clear();
		_batches.Clear();
		_pendingCandidates.Clear();
	}

	private Batch Create(ArrayMesh mesh, uint layers)
	{
		uint staticLayers = layers & ~Refii.Lighting.Engine_LevelLights.EntityCasterLayerMask;
		var batch = new Batch { Local = mesh.GetAabb() };
		batch.Mesh = NewMultiMesh(mesh, 8);
		batch.Node = new MultiMeshInstance3D
		{
			Name = $"Batch_{_batches.Count}",
			Multimesh = batch.Mesh,
			Layers = staticLayers,
			// As the nodes it stands for: lit by the GI's probes, never voxelised into it.
			GIMode = GeometryInstance3D.GIModeEnum.Dynamic,
		};
		AddChild(batch.Node);

		// The same cast-only twin the streamer's batches have; a mesh that merges nothing casts itself.
		bool isLampHost = (staticLayers & (Refii.Lighting.Engine_LevelLights.LampHostLayerMask | Refii.Lighting.Engine_LightZones.IndoorLampHostMask)) != 0u;
		bool indoor = (staticLayers & Refii.Lighting.Engine_LightZones.IndoorMask) != 0u;
		if (!isLampHost && Engine_ShadowProxy.MergedCaster(mesh, out _, always: indoor) is { } caster)
		{
			batch.Caster = NewMultiMesh(caster, 8);
			var twin = new MultiMeshInstance3D
			{
				Name = Engine_ShadowProxy.NodeName,
				Multimesh = batch.Caster,
				CastShadow = GeometryInstance3D.ShadowCastingSetting.ShadowsOnly,
				GIMode = GeometryInstance3D.GIModeEnum.Disabled,
				Layers = staticLayers,
			};
			batch.Node.AddChild(twin);
			batch.Node.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
			Engine_ShadowProxy.MarkProxied(batch.Node.GetInstanceId(), true);
			Refii.Lighting.Engine_ShadowReach.Adopt(twin);
		}
		else if (!isLampHost)
		{
			Refii.Lighting.Engine_ShadowReach.Adopt(batch.Node);
		}
		else
		{
			batch.Node.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
		}

		Light(batch);
		return batch;
	}

	private static MultiMesh NewMultiMesh(Mesh mesh, int capacity) => new()
	{
		TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
		InstanceCount = capacity,
		VisibleInstanceCount = 0,
		// Before any transform: a write marks the bounds dirty and they are recomputed from the
		// mesh unless a custom box stands.
		CustomAabb = new Aabb(Vector3.Zero, Vector3.One),
		Mesh = mesh,
	};

	/// <summary>Doubles the capacity. Setting the count clears the buffer, so every slot is written again.</summary>
	private static void Grow(Batch batch)
	{
		int capacity = batch.Mesh.InstanceCount * 2;
		batch.Mesh.InstanceCount = capacity;
		if (batch.Caster is not null)
		{
			batch.Caster.InstanceCount = capacity;
		}

		for (int i = 0; i < batch.Transforms.Count; i++)
		{
			Write(batch, i, batch.Transforms[i]);
		}
	}

	private static void Write(Batch batch, int slot, Transform3D transform)
	{
		Refii.Core.Engine_InstanceUpdates.Note(Refii.Core.Engine_InstanceUpdates.Source.BatchSlot);
		batch.Mesh.SetInstanceTransform(slot, transform);
		if (batch.Caster is not null)
		{
			Refii.Core.Engine_InstanceUpdates.Note(Refii.Core.Engine_InstanceUpdates.Source.ShadowTwin);
			batch.Caster.SetInstanceTransform(slot, transform);
		}
	}

	/// <summary>
	/// The box grown over a new slot, and the range read again with it. <paramref name="ranges"/>
	/// reads the range again even when the box already holds the slots (a range setting changed).
	/// </summary>
	private static void Cover(Batch batch, bool ranges = false)
	{
		Aabb bounds = batch.Bounds.Grow(0.5f);
		bool enclosed = batch.Mesh.CustomAabb.Encloses(bounds);
		if (enclosed && !ranges)
		{
			return;
		}

		if (!enclosed)
		{
			Refii.Core.Engine_InstanceUpdates.Note(Refii.Core.Engine_InstanceUpdates.Source.PropBounds);
			batch.Mesh.CustomAabb = bounds;
			if (batch.Caster is not null)
			{
				Refii.Core.Engine_InstanceUpdates.Note(Refii.Core.Engine_InstanceUpdates.Source.ShadowTwin);
				batch.Caster.CustomAabb = bounds;
			}
		}

		// The range its entities state, widened by how far the batch spreads from the centre Godot
		// measures to; else the props' screen-size cull, which a batch takes only while it is
		// compact and which reads the box just written.
		if (batch.Range is { } range)
		{
			float[] widened = (float[])range.Clone();
			widened[2] += bounds.Size.Length() * 0.5f;
			Refii.Level.Engine_PropDrawRange.StampEntity(batch.Node, widened);
		}

		Engine_EntityPropLevers.ApplyVisibilityRange(batch.Node, batch.Mesh.Mesh);

		if (batch.Node.GetNodeOrNull<MultiMeshInstance3D>(Engine_ShadowProxy.NodeName) is { } twin)
		{
			twin.VisibilityRangeEnd = batch.Node.VisibilityRangeEnd;
			twin.VisibilityRangeEndMargin = batch.Node.VisibilityRangeEndMargin;
			twin.VisibilityRangeFadeMode = batch.Node.VisibilityRangeFadeMode;
			Refii.Lighting.Engine_ShadowReach.Adopt(twin);
		}
		else
		{
			Refii.Lighting.Engine_ShadowReach.Adopt(batch.Node);
		}
	}

	/// <summary>Re-evaluates visibility ranges across all active entity batches.</summary>
	/// <remarks>Every batch, also one whose box already holds its slots: Cover alone returns early
	/// for those, which left a live range change (prop_cull_distance_scale) off every standing batch.</remarks>
	public void UpdateVisibilityRanges()
	{
		foreach (Batch batch in _batches.Values)
		{
			if (batch.Mesh.Mesh is not null)
			{
				Cover(batch, ranges: true);
			}
		}
	}

	private void Light(Batch batch)
	{
		Refii.Level.Engine_SkyEnvironmentNode? sky = Refii.Level.Engine_SkyEnvironmentNode.Current;
		if (sky is null || !GodotObject.IsInstanceValid(batch.Node))
		{
			return;
		}

		Refii.Lighting.Engine_LevelBakedLighting.ApplyInstanceLighting(batch.Node, sky.Lighting);
	}
}
