using Godot;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Refii.Core;
using Refii.Text;
using Refii.Ui;

using static Refii.Ui.Engine_UiModel;

namespace Refii.Host;

public static partial class HostBridge
{
	/// <summary>
	/// Tears the guest down. Idempotent; call from <c>_ExitTree</c> so guest threads are not live at exit.
	/// </summary>
	/// <summary>One clip leaf of the guest's stated blend tree for a rig.</summary>
	/// <param name="Key">The animation TOC key (the guest's clip hash).</param>
	/// <param name="Time">The guest's current clip time, seconds, as of its last tick.</param>
	/// <param name="PreviousTime">The clip time at the tick before.</param>
	/// <param name="Weight">The product of the weights down the tree.</param>
	/// <param name="Overlay">
	/// From the controller's second list: composited per bone through <paramref name="Mask"/>
	/// onto the primaries' pose, never a primary itself.
	/// </param>
	/// <param name="Mask">The guest mask node above this leaf (0 = whole body); see GetAnimMask.</param>
	/// <param name="PriorityMask">The record's priority bitmask; an overlay plays only when it ANDs with the top primary's priority.</param>
	/// <remarks>
	/// <paramref name="Weight"/> is this leaf's share of
	/// its record, already scaled by the blend tree above it; <paramref name="RecordPrevious"/>
	/// and <paramref name="RecordCurrent"/> are the record's OWN weight pair, unscaled, latched
	/// at the tick start and live respectively — the same prev/cur contract as
	/// <paramref name="PreviousTime"/> and <paramref name="Time"/> beside them. The guest's
	/// crossfade factor is `(1 - alpha) * RecordPrevious + alpha * RecordCurrent`
	/// (`sub_82211660` 0x82211B08..0x82211B24, reading 0x18 and 0x14 off the winner record).
	/// </remarks>
	public readonly record struct GuestAnimLeaf(
		uint Key, float Time, float PreviousTime, float Weight, bool Loop, bool Additive,
		int Priority, int Track, uint Uid, float BlendIn, float BlendOut,
		bool Overlay, uint Mask, uint PriorityMask,
		float RecordPrevious, float RecordCurrent, bool Network = false,
		bool IsWinner = false, bool IsRunner = false);

	private const int AnimLeafWords = 12;

	/// <summary>
	/// One post-fold aim or look op: the record it belongs to, which chain (0 aim, 1 look),
	/// the blend mode and weight, the record's weight, and one target rotation per chain bone.
	/// </summary>
	public readonly record struct GuestPostOp(uint RecordUid, int Kind, int Mode, float Weight,
		float RecordWeight, Quaternion[] Targets);

	/// <summary>The skeleton's aim and look chains plus every op the playing records carry.</summary>
	public readonly record struct GuestPostOps(bool AimOn, bool LookOn, int[] AimBones, int[] LookBones,
		List<GuestPostOp> Ops);

	/// <summary>
	/// The guest's post-fold aim and look records for the entity (`sub_822DC980` tail): per
	/// chain bone, a target rotation the folded pose is blended toward. Null without a skeleton.
	/// </summary>
	private static uint[]? _postOpWords;

	public static GuestPostOps? GetAnimPostOps(uint entity)
	{
		if (entity == 0 ||
			Refii.Core.Engine_Title.Active != Refii.Core.Engine_Title.Fable2 ||
			TryGetAbiVersion() is null ||
			!IsGuestUp)
		{
			return null;
		}

		uint[] words = _postOpWords ??= new uint[13 + 64 * 29];
		System.Array.Clear(words, 0, 13);
		uint count;
		try
		{
			count = RefiiHostGetAnimPostOps(entity, words, (uint)words.Length);
		}
		catch (EntryPointNotFoundException)
		{
			return null;
		}

		return DecodePostOps(words, (int)count);
	}

	/// <summary>Decodes a packed post-op buffer (13-word header + <paramref name="opCount"/> ops) into shared scratch.</summary>
	public static GuestPostOps? DecodePostOps(ReadOnlySpan<uint> words, int opCount)
	{
		if (words.Length < 13 || (words[0] == 0 && words[1] == 0 && words[2] == 0 && words[7] == 0))
		{
			return null;
		}

		int[] aim = _postAim;
		int[] look = _postLook;
		for (int i = 0; i < 5; i++)
		{
			aim[i] = (int)words[2 + i];
		}

		for (int i = 0; i < 6; i++)
		{
			look[i] = (int)words[7 + i];
		}

		List<GuestPostOp> ops = _postOps;
		ops.Clear();
		int at = 13;
		for (int i = 0; i < opCount; i++)
		{
			if (at + 5 > words.Length)
			{
				break;
			}

			int kind = (int)words[at + 1];
			int bones = kind == 0 ? 5 : 6;
			if (at + 5 + 4 * bones > words.Length)
			{
				break;
			}

			Quaternion[] targets = ops.Count < _postTargets.Length
				? (_postTargets[ops.Count] ??= new Quaternion[6])
				: new Quaternion[6];
			for (int b = 0; b < bones; b++)
			{
				int q = at + 5 + 4 * b;
				targets[b] = new Quaternion(
					BitConverter.Int32BitsToSingle((int)words[q]),
					BitConverter.Int32BitsToSingle((int)words[q + 1]),
					BitConverter.Int32BitsToSingle((int)words[q + 2]),
					BitConverter.Int32BitsToSingle((int)words[q + 3]));
			}

			ops.Add(new GuestPostOp(words[at], kind, (int)words[at + 2],
				BitConverter.Int32BitsToSingle((int)words[at + 3]),
				BitConverter.Int32BitsToSingle((int)words[at + 4]), targets));
			at += 5 + 4 * bones;
		}

		return new GuestPostOps(words[0] != 0, words[1] != 0, aim, look, ops);
	}

	private static readonly int[] _postAim = new int[5];

	private static readonly int[] _postLook = new int[6];

	private static readonly List<GuestPostOp> _postOps = new();

	private static readonly Quaternion[]?[] _postTargets = new Quaternion[]?[64];

	/// <summary>
	/// Whether the guest poses this entity's rig on its current tick (RefiiHostGetEntityPoseGate):
	/// true posed, false held, null when the title does not state it (Fable 2, no world, a native
	/// library that predates the call) and the shell's own view test decides.
	/// </summary>
	public static bool? GetEntityPoseGate(uint entity)
	{
		if (entity == 0 ||
			_poseGateMissing ||
			TryGetAbiVersion() is null ||
			!IsGuestUp)
		{
			return null;
		}

		try
		{
			return RefiiHostGetEntityPoseGate(entity) switch
			{
				0u => false,
				1u => true,
				_ => null,
			};
		}
		catch (EntryPointNotFoundException)
		{
			_poseGateMissing = true;
			return null;
		}
	}

	/// <summary>One bone's skeletal morph: a translation offset and a scale, guest bone index.</summary>
	public readonly record struct GuestBoneMorph(int Bone, Vector3 Offset, Vector3 Scale);

	private const int BoneMorphWords = 7;

	private static readonly uint[] _boneMorphWords = new uint[BoneMorphWords * 256];

	private static readonly List<GuestBoneMorph> _boneMorphs = new();

	/// <summary>
	/// The entity's combined skeletal morph record — what makes a fat villager fat in the rig.
	/// Empty for an entity without a mesh component or a record.
	/// </summary>
	/// <remarks>Fills a shared list, valid until the next call.</remarks>
	public static List<GuestBoneMorph> GetBoneMorph(uint entity)
	{
		List<GuestBoneMorph> result = _boneMorphs;
		result.Clear();
		if (entity == 0 || TryGetAbiVersion() is null || !IsGuestUp)
		{
			return result;
		}

		uint[] words = _boneMorphWords;
		uint count;
		try
		{
			count = RefiiHostGetBoneMorph(entity, words, (uint)words.Length);
		}
		catch (EntryPointNotFoundException)
		{
			return result;
		}

		for (int i = 0; i < count; i++)
		{
			int at = i * BoneMorphWords;
			result.Add(new GuestBoneMorph(
				(int)words[at],
				new Vector3(BitConverter.Int32BitsToSingle((int)words[at + 1]),
					BitConverter.Int32BitsToSingle((int)words[at + 2]),
					BitConverter.Int32BitsToSingle((int)words[at + 3])),
				new Vector3(BitConverter.Int32BitsToSingle((int)words[at + 4]),
					BitConverter.Int32BitsToSingle((int)words[at + 5]),
					BitConverter.Int32BitsToSingle((int)words[at + 6]))));
		}

		return result;
	}

	public static byte[] GetAnimMask(uint node, out uint skeletonId)
	{
		skeletonId = 0;
		if (node == 0 || TryGetAbiVersion() is null || !IsGuestUp)
		{
			return System.Array.Empty<byte>();
		}

		byte[] scratch = _animMaskScratch ??= new byte[MaxBones];
		uint count = RefiiHostGetAnimMask(node, scratch, (uint)scratch.Length, out skeletonId);
		if (count == 0)
		{
			return System.Array.Empty<byte>();
		}

		int exact = (int)System.Math.Min(count, (uint)scratch.Length);
		var bytes = new byte[exact];
		System.Array.Copy(scratch, bytes, exact);
		return bytes;
	}

	/// <summary>
	/// The guest's stated animation for one rig: the clip leaves of its controller's blend
	/// tree (see RefiiHostGetEntityAnimState). Empty when the entity has no active controller.
	/// <paramref name="flags"/>: bit0 controller active, bit1 a procedural IK component is
	/// present, bit2 the tree is netplay-replicated and was not walked. A leaf's
	/// <see cref="GuestAnimLeaf.Network"/> marks clip times extrapolated from a replica's packet
	/// alpha: their tick-to-tick continuity is not stated.
	/// </summary>
	public static int GetEntityAnimState(uint entity, List<GuestAnimLeaf> into, out uint flags)
	{
		into.Clear();
		flags = 0;
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return 0;
		}

		_animWords ??= new uint[AnimLeafWords * 64];
		uint leaves = RefiiHostGetEntityAnimState(entity, _animWords, (uint)_animWords.Length, out flags);
		return DecodeAnimLeaves(_animWords, (int)leaves, into);
	}

	/// <summary>Decodes <paramref name="leafCount"/> 12-word leaves from <paramref name="words"/> into <paramref name="into"/>.</summary>
	public static int DecodeAnimLeaves(ReadOnlySpan<uint> words, int leafCount, List<GuestAnimLeaf> into)
	{
		into.Clear();
		int maxByCapacity = words.Length / AnimLeafWords;
		int count = Math.Min(leafCount, maxByCapacity);
		for (int i = 0; i < count; ++i)
		{
			int at = i * AnimLeafWords;
			uint f = words[at + 4];
			into.Add(new GuestAnimLeaf(
				words[at],
				System.BitConverter.Int32BitsToSingle((int)words[at + 1]),
				System.BitConverter.Int32BitsToSingle((int)words[at + 2]),
				System.BitConverter.Int32BitsToSingle((int)words[at + 3]),
				(f & 1) != 0, (f & 2) != 0, (int)((f >> 8) & 0xFFFFu), (int)((f >> 24) & 0xFFu),
				words[at + 5],
				System.BitConverter.Int32BitsToSingle((int)words[at + 6]),
				System.BitConverter.Int32BitsToSingle((int)words[at + 7]),
				(f & 4) != 0,
				words[at + 8],
				words[at + 9],
				System.BitConverter.Int32BitsToSingle((int)words[at + 10]),
				System.BitConverter.Int32BitsToSingle((int)words[at + 11]),
				(f & 8) != 0,
				(f & 16) != 0,
				(f & 32) != 0));
		}

		return count;
	}

	/// <summary>The most bones a character rig is read at. Fable's rigs are well under this.</summary>
	public const int MaxBones = 256;

	/// <summary>
	/// A live character's skeleton pose. <see cref="BonePose.Space"/> is the guest's own statement:
	/// 2 model, 1 local. The update writes local then converts in place, so mid-update samples are local.
	/// </summary>
	public readonly record struct BonePose(
		int BoneCount, uint Space, bool Torn, float[] Transforms, int[] Parents)
	{
		/// <summary>True when the bones are already object-space — no parent walk needed.</summary>
		public bool IsModelSpace => Space == 2;

		/// <summary>Bone <paramref name="index"/>'s rotation.</summary>
		public Quaternion Rotation(int index) => new(
			Transforms[(index * 12) + 0], Transforms[(index * 12) + 1],
			Transforms[(index * 12) + 2], Transforms[(index * 12) + 3]);

		/// <summary>Bone <paramref name="index"/>'s translation.</summary>
		public Vector3 Translation(int index) => new(
			Transforms[(index * 12) + 4], Transforms[(index * 12) + 5],
			Transforms[(index * 12) + 6]);

		/// <summary>Bone <paramref name="index"/>'s scale.</summary>
		public Vector3 Scale(int index) => new(
			Transforms[(index * 12) + 8], Transforms[(index * 12) + 9],
			Transforms[(index * 12) + 10]);
	}

	/// <summary>
	/// The pose of one entity, or null when it carries no animated mesh — which most entities
	/// do not, so null is the ordinary answer and not a failure.
	///
	/// The buffers are reused across calls, so the returned arrays are only valid until the
	/// next call. Callers copy what they keep.
	/// </summary>
	public static BonePose? GetEntityPose(uint entity)
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return null;
		}

		_poseTransforms ??= new float[MaxBones * 12];
		_poseParents ??= new int[MaxBones];

		uint bones = RefiiHostGetEntityPose(
			entity, _poseTransforms, _poseParents, MaxBones, out uint space, out uint torn);

		return bones == 0
			? null
			: new BonePose((int)bones, space, torn != 0, _poseTransforms, _poseParents);
	}

	/// <summary>
	/// A character's REST pose — the bind pose, read once per model rather than per frame.
	/// Unlike the live pose this is LOCAL and the caller composes it through the parent chain.
	/// Returns a copy, not the shared buffer, since it is kept for the life of the skeleton.
	/// Cheap to ask and usually null: the bridge answers from one bit at `entity+0x24`, and
	/// nothing is allocated until the entity turns out to have a rig.
	/// </summary>
	public static BonePose? GetEntityRestPose(uint entity)
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return null;
		}

		_poseTransforms ??= new float[MaxBones * 12];
		_poseParents ??= new int[MaxBones];

		uint bones = RefiiHostGetEntityRestPose(entity, _poseTransforms, _poseParents, MaxBones);
		if (bones == 0)
		{
			return null;
		}

		var transforms = new float[bones * 12];
		var parents = new int[bones];
		System.Array.Copy(_poseTransforms, transforms, transforms.Length);
		System.Array.Copy(_poseParents, parents, parents.Length);

		// Space 1 — local, unlike the live pose. Never torn: this is the SKELETON's array,
		// written once at load, not the component's.
		return new BonePose((int)bones, 1, false, transforms, parents);
	}

	/// <summary>
	/// The guest's own name for each bone of a character's rig, or null when it has none. The
	/// name is the ONLY key the two skeletons share: a `.mdl` numbers its bones differently from
	/// the guest's runtime rig, so an index means different things on the two sides. An empty
	/// entry is a real answer (an unnamed bone), and names are interned, so duplicates occur.
	/// </summary>
	public static string[]? GetEntityBoneNames(uint entity)
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return null;
		}

		_boneNames ??= new byte[MaxBones * BoneNameStride];
		uint bones = RefiiHostGetEntityBoneNames(entity, _boneNames, BoneNameStride, MaxBones);
		if (bones == 0)
		{
			return null;
		}

		var names = new string[bones];
		for (int i = 0; i < bones; ++i)
		{
			int start = i * (int)BoneNameStride;
			int length = 0;
			while (length < BoneNameStride && _boneNames[start + length] != 0)
			{
				++length;
			}

			names[i] = System.Text.Encoding.ASCII.GetString(_boneNames, start, length);
		}

		return names;
	}

	/// <summary>
	/// Each guest skeleton bone's parent index (-1 a root), in <see cref="GetEntityBoneNames"/>'s
	/// order; null when the bridge does not state them.
	/// </summary>
	public static int[]? GetEntityBoneParents(uint entity)
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return null;
		}

		_boneParents ??= new int[MaxBones];
		uint bones;
		try
		{
			bones = RefiiHostGetEntityBoneParents(entity, _boneParents, MaxBones);
		}
		catch (EntryPointNotFoundException)
		{
			return null;
		}

		return bones == 0 ? null : _boneParents.AsSpan(0, (int)bones).ToArray();
	}

	private static int[]? _boneParents;

	/// <summary>
	/// Bytes per name in the bone-name buffer, passed to the bridge rather than agreed with it.
	/// The longest name in the shipped rigs is 40 (`Carry_SheathRangedWeaponBack_DummyObject`).
	/// </summary>
	private const uint BoneNameStride = 64;

	private static byte[]? _boneNames;

	/// <summary>
	/// Component pairs read per entity. The class registry in `sub_826399A8` holds 264 classes,
	/// so no entity can carry more than that and 128 is far past anything real.
	/// </summary>
	private const uint MaxComponents = 128;

	private static uint[]? _componentPairs;

	/// <summary>
	/// Why rigs are not clip-driven: no component bit, component unresolved, controller found,
	/// controller found but empty — and rigs a linked animation posed. See RefiiHostGetAnimWalkStats.
	/// </summary>
	public static (uint NoBit, uint Unresolved, uint Found, uint Empty, uint Linked)? AnimWalkStats()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return null;
		}

		// Five words from a bridge that counts linked animations, four from one that does not.
		_animStatWords ??= new uint[5];
		uint words = RefiiHostGetAnimWalkStats(_animStatWords, 5u);
		return words >= 4u
			? (_animStatWords[0], _animStatWords[1], _animStatWords[2], _animStatWords[3],
				words >= 5u ? _animStatWords[4] : 0u)
			: null;
	}

	[DllImport(Library)]
	private static extern uint RefiiHostGetAnimWalkStats(uint[] outWords, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetEntityPose(
		uint entity, float[] outTransforms, int[] outParents, uint maxBones, out uint outSpace,
		out uint outTorn);

	[DllImport(Library)]
	private static extern uint RefiiHostGetEntityRestPose(
		uint entity, float[] outTransforms, int[] outParents, uint maxBones);

	[DllImport(Library)]
	private static extern uint RefiiHostGetEntityBoneNames(
		uint entity, byte[] outNames, uint stride, uint maxBones);

	[DllImport(Library)]
	private static extern uint RefiiHostGetEntityBoneParents(uint entity, int[] outParents, uint maxBones);

	[DllImport(Library)]
	private static extern uint RefiiHostGetEntityAnimState(uint entity, [Out] uint[] outWords, uint wordCapacity, out uint outFlags);

	[DllImport(Library)]
	private static extern uint RefiiHostGetBoneMorph(uint entity, [Out] uint[] outWords, uint wordCapacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetAnimPostOps(uint entity, [Out] uint[] outWords, uint wordCapacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetEntityPoseGate(uint entity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetAnimMask(
		uint node, [Out] byte[] outBytes, uint capacity, out uint outSkeletonId);

	/// <summary>Matches native <c>RefiiAnimBatchHeader</c> (24 bytes) in <c>anim_batch_cache.h</c>.</summary>
	[StructLayout(LayoutKind.Sequential)]
	public struct AnimBatchHeader
	{
		public uint Entity;
		public uint AnimFlags;
		public uint LeafOffset;
		public uint PostOpOffset;
		public ushort LeafCount;
		public ushort PostOpCount;
		public byte PoseGate;
		public byte Status;
		public ushort Reserved;

		public const byte StatusAnimUnchanged = 1 << 0;
		public const byte StatusPostOpsUnchanged = 1 << 1;
		public const byte StatusHasPostOpHeader = 1 << 2;
		public const byte StatusLeavesTruncated = 1 << 3;
		public const byte StatusPostOpsTruncated = 1 << 4;

		public const uint RequestWantPostOps = 1u << 0;
		public const uint RequestForceRefresh = 1u << 1;
	}

	/// <summary>Matches native <c>RefiiPoseDeltaRequest</c> (8 bytes) in <c>anim_batch_cache.h</c>.</summary>
	[StructLayout(LayoutKind.Sequential)]
	public struct PoseDeltaRequest
	{
		public uint Entity;
		public uint RequestFlags;

		public const uint RequestSparseScales = 1u << 0;
		public const uint RequestFacialQuats = 1u << 1;
		public const uint RequestForceRefresh = 1u << 2;
	}

	/// <summary>Matches native <c>RefiiPoseDeltaHeader</c> (20 bytes) in <c>anim_batch_cache.h</c>.</summary>
	[StructLayout(LayoutKind.Sequential)]
	public struct PoseDeltaHeader
	{
		public uint Entity;
		public uint ScaleOffset;
		public uint FacialOffset;
		public ushort ScaleCount;
		public ushort FacialCount;
		public byte Status;
		public byte Reserved0;
		public ushort Reserved1;

		public const byte StatusUnchanged = 1 << 0;
		public const byte StatusScalesTruncated = 1 << 1;
		public const byte StatusFacialTruncated = 1 << 2;
		public const byte StatusInvalidRig = 1 << 3;
	}

	/// <summary>Matches native <c>RefiiFacialQuat</c> (20 bytes) in <c>anim_batch_cache.h</c>.</summary>
	[StructLayout(LayoutKind.Sequential)]
	public struct FacialQuat
	{
		public ushort GuestBone;
		public ushort Pad;
		public float Qx;
		public float Qy;
		public float Qz;
		public float Qw;
	}

	/// <summary>Matches native <c>RefiiFacialBonePair</c> (4 bytes) in <c>anim_batch_cache.h</c>.</summary>
	[StructLayout(LayoutKind.Sequential)]
	public struct FacialBonePair
	{
		public ushort GuestBone;
		public short ParentGuestBone;
	}

	public static unsafe uint GetDirtyAnimStates(
		ReadOnlySpan<uint> entities,
		ReadOnlySpan<uint> requestFlags,
		Span<AnimBatchHeader> outHeaders,
		Span<uint> outLeafWords,
		Span<uint> outPostOpWords)
	{
		if (entities.IsEmpty || outHeaders.Length < entities.Length ||
			(!requestFlags.IsEmpty && requestFlags.Length < entities.Length) ||
			TryGetAbiVersion() is null || !IsGuestUp)
		{
			return 0u;
		}

		fixed (uint* entPtr = entities)
		fixed (uint* reqPtr = requestFlags)
		fixed (AnimBatchHeader* hdrPtr = outHeaders)
		fixed (uint* leafPtr = outLeafWords)
		fixed (uint* postPtr = outPostOpWords)
		{
			return RefiiHostGetDirtyAnimStates(
				entPtr,
				requestFlags.IsEmpty ? null : reqPtr,
				(uint)entities.Length,
				hdrPtr,
				outLeafWords.IsEmpty ? null : leafPtr,
				(uint)outLeafWords.Length,
				outPostOpWords.IsEmpty ? null : postPtr,
				(uint)outPostOpWords.Length);
		}
	}

	public static unsafe uint GetPoseDeltas(
		ReadOnlySpan<PoseDeltaRequest> requests,
		Span<PoseDeltaHeader> outHeaders,
		Span<SparseScale> outScales,
		Span<FacialQuat> outFacialQuats)
	{
		if (requests.IsEmpty || outHeaders.Length < requests.Length ||
			TryGetAbiVersion() is null || !IsGuestUp)
		{
			return 0u;
		}

		fixed (PoseDeltaRequest* reqPtr = requests)
		fixed (PoseDeltaHeader* hdrPtr = outHeaders)
		fixed (SparseScale* scalePtr = outScales)
		fixed (FacialQuat* facePtr = outFacialQuats)
		{
			return RefiiHostGetPoseDeltas(
				reqPtr,
				(uint)requests.Length,
				hdrPtr,
				outScales.IsEmpty ? null : scalePtr,
				(uint)outScales.Length,
				outFacialQuats.IsEmpty ? null : facePtr,
				(uint)outFacialQuats.Length);
		}
	}

	public static ulong GetEntitySkeletonKey(uint entity)
	{
		if (entity == 0u || TryGetAbiVersion() is null || !IsGuestUp)
		{
			return 0ul;
		}
		return RefiiHostGetEntitySkeletonKey(entity);
	}

	public static unsafe void RegisterFacialBones(ulong skeletonKey, ReadOnlySpan<FacialBonePair> pairs)
	{
		if (skeletonKey == 0ul || pairs.IsEmpty || TryGetAbiVersion() is null)
		{
			return;
		}
		fixed (FacialBonePair* ptr = pairs)
		{
			RefiiHostRegisterFacialBones(skeletonKey, ptr, (uint)pairs.Length);
		}
	}

	public static void SetKeepAnimatedInView(bool enabled)
	{
		if (TryGetAbiVersion() is null)
		{
			return;
		}
		RefiiHostSetKeepAnimatedInView(enabled ? 1 : 0);
	}

	[DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
	private static unsafe extern uint RefiiHostGetDirtyAnimStates(
		uint* entities, uint* requestFlags, uint count,
		AnimBatchHeader* outHeaders,
		uint* outLeafWords, uint leafWordCapacity,
		uint* outPostOpWords, uint postOpWordCapacity);

	[DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
	private static unsafe extern uint RefiiHostGetPoseDeltas(
		PoseDeltaRequest* requests, uint requestCount,
		PoseDeltaHeader* outHeaders,
		SparseScale* outScales, uint scaleCapacity,
		FacialQuat* outFacialQuats, uint facialCapacity);

	[DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
	private static extern ulong RefiiHostGetEntitySkeletonKey(uint entity);

	[DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
	private static unsafe extern void RefiiHostRegisterFacialBones(
		ulong skeletonKey, FacialBonePair* pairs, uint count);

	[DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
	private static extern void RefiiHostSetKeepAnimatedInView(int enabled);

	private static bool _poseGateMissing;


	[System.ThreadStatic]
	private static byte[]? _animMaskScratch;


	private static uint[]? _animWords;


	private static float[]? _poseTransforms;

	private static int[]? _poseParents;


	private static uint[]? _animStatWords;


	/// <summary>Matches native <c>RefiiSparseScale</c> (16 bytes) in <c>anim_batch_cache.h</c>.</summary>
	[StructLayout(LayoutKind.Sequential)]
	public struct SparseScale
	{
		public ushort GuestBone;
		public ushort Pad;
		public float Sx;
		public float Sy;
		public float Sz;
	}
}
