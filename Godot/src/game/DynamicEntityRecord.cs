using System;
using System.Collections.Generic;
using Godot;
using Refii.Animations;
using Refii.Core;
using Refii.Entities;
using Refii.Host;
using Refii.Physics;

namespace Refii.Game;

/// <summary>
/// Consolidated hot-path & lifecycle bitflags for a single live guest entity tracked in
/// <see cref="GameEntities"/> (<c>P4.4</c>).
/// </summary>
[Flags]
public enum EntityStateFlags : uint
{
	None = 0,
	Drawable = 1u << 0,
	Highlighted = 1u << 1,
	Principal = 1u << 2,
	MultiMesh = 1u << 3,
	HasInteriorMesh = 1u << 4,
	HasDrawRange = 1u << 5,
	Interpolate = 1u << 6,
	DeadCreature = 1u << 7,
	Composite = 1u << 8,
	Rigged = 1u << 9,
	Animating = 1u << 10,
	Reblending = 1u << 11,
	Attached = 1u << 12,
	Disarticulated = 1u << 13,
	NonSkeletonVis = 1u << 14,
	Mover = 1u << 15,
	NothingToDraw = 1u << 16,
	Unrigged = 1u << 17,
	AwaitingRig = 1u << 18,
	SawEtherealAlive = 1u << 19,
	Relit = 1u << 20,
	Follower = 1u << 21,
	JustDetached = 1u << 22,
	OracleShadowCulled = 1u << 23,
	OracleMeshCulled = 1u << 24,
	StaleDuringResync = 1u << 25,
	PendingMeshBuild = 1u << 26,
	Indoors = 1u << 27,
	NeedsObserveRetry = 1u << 28,
	NeedsAnimWakeRefresh = 1u << 29,
	OracleRidHidden = 1u << 30,
	AwaitingComposite = 1u << 31,
}

/// <summary>
/// Unified record per active dynamic guest entity, replacing the 51 parallel dictionaries/sets in
/// <see cref="GameEntities"/>. Pure managed fields only (no static Godot native initializers) so
/// unit tests can construct and verify lifecycle/swap-remove invariants headlessly.
/// </summary>
public sealed class DynamicEntityRecord
{
	public uint Address;
	public ulong UniqueId;
	public uint RecordHash;
	public uint ModelHash;
	public uint LastModelHash;
	public EntityStateFlags Flags;

	public uint HighlightRgba = 0x000000FFu;
	public uint CasterFlags = 0xFFFFFFFFu;
	public uint LightZone = 1u;
	public uint OwnLightZone = 1u;
	public uint EntityLayers;
	public float DrawDistance;
	public float DrawFadeFactor;
	public float[]? DrawRange;

	public Vector3 Position;
	public Quaternion Rotation = Quaternion.Identity;
	public Vector3 PreviousPosition;
	public Quaternion PreviousRotation = Quaternion.Identity;
	public bool HasUsablePlacement;
	public bool LastDeltaChanged = true;
	public uint LastDeltaSeq;

	public HostBridge.EntityAppearance Appearance = HostBridge.EntityAppearance.Constructed;
	public HostBridge.EntityAppearance LastLook = HostBridge.EntityAppearance.Constructed;
	public Vector3 LastObservedPosition;
	public bool HasLastObservedPosition;

	// Scene / runtime node handles
	public MeshInstance3D? Node;
	public Mesh? NodeMesh;
	public ulong UidOnNode;
	public bool HasDrawn;
	public Transform3D DrawnTransform = Transform3D.Identity;
	public ulong MeshlessDrawnFrame = ulong.MaxValue;
	public uint MeshlessObservedSeq;
	public Aabb CachedLocalAabb;
	public bool HasCachedLocalAabb;
	public Aabb CachedScaledAabb;
	public bool HasCachedScaledAabb;
	public int OracleSlot = -1;

	public Engine_EntitySkeleton? Skeleton;
	public Engine_ClipAnimator? Animator;
	public Engine_TickTimeline? Timeline;
	public Engine_DisarticulatedRig? Disarticulated;
	public PendingCrumbleState? PendingCrumble;
	public byte CachedPoseGate = 1;
	public sbyte CachedEveryFrame = -1;
	public sbyte CachedDedicatedShadowSkel = -1;
	public int AwaitingRigAttempts;
	public int ExtentHeldStreak;
	/// <summary>Whether the current rig has supplied a usable posed extent.</summary>
	public bool HasMeasuredPoseExtent;
	/// <summary>Local culling bounds when the pose extends materially outside the bind mesh.</summary>
	public Aabb? PoseCullBounds;
	public ulong BoneWriteAskedMs;
	public Vector3 LastLitAt;
	public long LastLitGen = -1;
	public string? ModelKey;
	public uint CollectedKeyMask;

	// Generation-gated P4.3 appearance state
	public HostBridge.AppearanceDirtyMask DirtyMask = HostBridge.AppearanceDirtyMask.All;
	public uint MorphPartsGen = HostBridge.StatedUnchangedSentinel;
	public uint PartHidesGen = HostBridge.StatedUnchangedSentinel;
	public uint PartMorphsGen = HostBridge.StatedUnchangedSentinel;
	public uint TextureLayersGen = HostBridge.StatedUnchangedSentinel;

	// O(1) swap-remove indices in hot iteration lists (-1 when absent)
	public int MoverIndex = -1;
	public int RiggedIndex = -1;
	public int AnimatingIndex = -1;
	public int ReblendingIndex = -1;
	public int AttachedIndex = -1;
	public int DisarticulatedIndex = -1;
	public int NonSkeletonVisIndex = -1;

	// Lazy rare sub-objects
	public CompositeData? Composite;
	public MultiMeshData? MultiMesh;
	public CorpseData? Corpse;
	public FollowerData? Follower;

	public CompositeData GetOrCreateComposite() => Composite ??= new CompositeData();
	public MultiMeshData GetOrCreateMultiMesh() => MultiMesh ??= new MultiMeshData();
	public CorpseData GetOrCreateCorpse() => Corpse ??= new CorpseData();
	public FollowerData GetOrCreateFollower() => Follower ??= new FollowerData();

	public bool HasFlag(EntityStateFlags flag) => (Flags & flag) != 0;

	/// <summary>Requests a fresh pose and extent after a rig change or placement discontinuity.</summary>
	public void InvalidatePoseExtent()
	{
		HasMeasuredPoseExtent = false;
		PoseCullBounds = null;
		ExtentHeldStreak = 0;
		BoneWriteAskedMs = 0ul;
	}

	public void SetFlag(EntityStateFlags flag, bool value)
	{
		if (value)
		{
			Flags |= flag;
		}
		else
		{
			Flags &= ~flag;
		}
	}

	public HostBridge.GuestEntity ToGuestEntity(bool? changedOverride = null) =>
		new(
			Position,
			Rotation,
			ModelHash,
			Address,
			UniqueId,
			RecordHash,
			changedOverride ?? LastDeltaChanged,
			PreviousPosition,
			PreviousRotation,
			HasFlag(EntityStateFlags.Interpolate),
			HighlightRgba,
			Appearance);

	public sealed class CompositeData
	{
		public uint[]? Parts;
		public ulong DisplacedMask;
		public ulong EyesUid;
		public uint[]? Eyes;
		public uint BodyAndEyesModel;
		public uint[]? BodyAndEyesEyes;
		public uint[]? BodyAndEyes;
		public uint[]? SinglePart;
		public HostBridge.GuestPartMorph[] PartMorphs = Array.Empty<HostBridge.GuestPartMorph>();
		public HostBridge.GuestTextureComposite[] TextureLayers = Array.Empty<HostBridge.GuestTextureComposite>();
	}

	public sealed class MultiMeshData
	{
		public uint[]? MeshParts;
		public uint[] ExteriorParts = Array.Empty<uint>();
		public uint[] InteriorParts = Array.Empty<uint>();
		public bool HasSplit;
		public Mesh? InteriorPending;
		public MeshInstance3D? InteriorNode;
		public int InteriorOracleSlot = -1;
	}

	public void ClearDirtyAppearance()
	{
		DirtyMask = HostBridge.AppearanceDirtyMask.All;
		MorphPartsGen = HostBridge.StatedUnchangedSentinel;
		PartHidesGen = HostBridge.StatedUnchangedSentinel;
		PartMorphsGen = HostBridge.StatedUnchangedSentinel;
		TextureLayersGen = HostBridge.StatedUnchangedSentinel;
	}

	public sealed class CorpseData
	{
		public uint RecordHash;
		public string? ModelPath;
		public Engine_CorpsePolicy.CorpseDeathMode DeathMode;
		public bool RecordClassified;
		public bool ClassifiedFromGdb;
		public bool GuestCorpse;
		public bool SawVisibleWhileDead;
		public bool SawPosedWhileDead;
		public bool SawRagdollWhileDead;
		public bool SawDisarticulatedWhileDead;
		public bool SawCollapsedPoseWhileDead;
		public bool FadePinned;
		public bool HasPinnedPos;
		public Vector3 PinnedPos;
		public HostBridge.EntityAppearance LastDeadLook = HostBridge.EntityAppearance.Constructed;
		public float DeathAge;
	}

	public sealed class FollowerData
	{
		public Transform3D StatedTransform = Transform3D.Identity;
		public string? ChildModel;
		public bool IsFurniture;
		public bool FactsResolved;
		public MeshInstance3D? FactsNode;
		public Mesh? FactsShown;
		public int FactsIndexVersion = -1;
	}

	public sealed class PendingCrumbleState
	{
		public ulong UniqueId;
		public uint SourceModelHash;
		public uint TargetModelHash;
		public Transform3D EntityWorld;
		public Vector3 InheritedVelocity;
		public readonly Dictionary<string, (Vector3 Pos, Quaternion Rot)> Bones =
			new(StringComparer.OrdinalIgnoreCase);
	}

	/// <summary>Adds <paramref name="record"/> to <paramref name="list"/> in O(1) if not already present.</summary>
	public static void HotAdd(List<DynamicEntityRecord> list, DynamicEntityRecord record, ref int slotIndex)
	{
		if (slotIndex >= 0)
		{
			return;
		}
		slotIndex = list.Count;
		list.Add(record);
	}

	public static void RemoveMover(List<DynamicEntityRecord> list, DynamicEntityRecord record)
	{
		int index = record.MoverIndex;
		if ((uint)index >= (uint)list.Count)
		{
			record.MoverIndex = -1;
			return;
		}
		int last = list.Count - 1;
		if (index != last)
		{
			DynamicEntityRecord swapped = list[last];
			list[index] = swapped;
			swapped.MoverIndex = index;
		}
		list.RemoveAt(last);
		record.MoverIndex = -1;
	}

	public static void RemoveRigged(List<DynamicEntityRecord> list, DynamicEntityRecord record)
	{
		int index = record.RiggedIndex;
		if ((uint)index >= (uint)list.Count)
		{
			record.RiggedIndex = -1;
			return;
		}
		int last = list.Count - 1;
		if (index != last)
		{
			DynamicEntityRecord swapped = list[last];
			list[index] = swapped;
			swapped.RiggedIndex = index;
		}
		list.RemoveAt(last);
		record.RiggedIndex = -1;
	}

	public static void RemoveAnimating(List<DynamicEntityRecord> list, DynamicEntityRecord record)
	{
		int index = record.AnimatingIndex;
		if ((uint)index >= (uint)list.Count)
		{
			record.AnimatingIndex = -1;
			return;
		}
		int last = list.Count - 1;
		if (index != last)
		{
			DynamicEntityRecord swapped = list[last];
			list[index] = swapped;
			swapped.AnimatingIndex = index;
		}
		list.RemoveAt(last);
		record.AnimatingIndex = -1;
	}

	public static void RemoveReblending(List<DynamicEntityRecord> list, DynamicEntityRecord record)
	{
		int index = record.ReblendingIndex;
		if ((uint)index >= (uint)list.Count)
		{
			record.ReblendingIndex = -1;
			return;
		}
		int last = list.Count - 1;
		if (index != last)
		{
			DynamicEntityRecord swapped = list[last];
			list[index] = swapped;
			swapped.ReblendingIndex = index;
		}
		list.RemoveAt(last);
		record.ReblendingIndex = -1;
	}

	public static void RemoveAttached(List<DynamicEntityRecord> list, DynamicEntityRecord record)
	{
		int index = record.AttachedIndex;
		if ((uint)index >= (uint)list.Count)
		{
			record.AttachedIndex = -1;
			return;
		}
		int last = list.Count - 1;
		if (index != last)
		{
			DynamicEntityRecord swapped = list[last];
			list[index] = swapped;
			swapped.AttachedIndex = index;
		}
		list.RemoveAt(last);
		record.AttachedIndex = -1;
	}

	public static void RemoveDisarticulated(List<DynamicEntityRecord> list, DynamicEntityRecord record)
	{
		int index = record.DisarticulatedIndex;
		if ((uint)index >= (uint)list.Count)
		{
			record.DisarticulatedIndex = -1;
			return;
		}
		int last = list.Count - 1;
		if (index != last)
		{
			DynamicEntityRecord swapped = list[last];
			list[index] = swapped;
			swapped.DisarticulatedIndex = index;
		}
		list.RemoveAt(last);
		record.DisarticulatedIndex = -1;
	}

	public static void RemoveNonSkeletonVis(List<DynamicEntityRecord> list, DynamicEntityRecord record)
	{
		int index = record.NonSkeletonVisIndex;
		if ((uint)index >= (uint)list.Count)
		{
			record.NonSkeletonVisIndex = -1;
			return;
		}
		int last = list.Count - 1;
		if (index != last)
		{
			DynamicEntityRecord swapped = list[last];
			list[index] = swapped;
			swapped.NonSkeletonVisIndex = index;
		}
		list.RemoveAt(last);
		record.NonSkeletonVisIndex = -1;
	}
}
