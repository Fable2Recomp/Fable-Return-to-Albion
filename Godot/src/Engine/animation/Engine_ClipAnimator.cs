using System;
using System.Collections.Generic;
using Godot;
using Refii.Host;

namespace Refii.Animations;

/// <summary>
/// Plays the guest's STATED clips on a rig, on Godot's clock. The guest keeps a blend tree
/// per rig (component 19) whose leaves are clip key, time and loop, folded by weights; the
/// bridge flattens it to <see cref="HostBridge.GuestAnimLeaf"/>s each frame. Each leaf's clip
/// is built once from the animation data (<see cref="Engine_AnimBuilder"/>, the same clips
/// the game ships) and sampled here per bone at the leaf's time, advanced on the host clock
/// between the guest's ticks; the leaves are blended by their weights and written as local
/// bone poses. No bone is copied from the guest. When a leaf's clip is unknown, the tree is
/// replicated, or the rig carries a procedural layer (dog paw IK), <see cref="Apply"/> answers
/// false and the caller keeps the pose feed for that frame — a correctness fallback, not a mode.
/// </summary>
public sealed partial class Engine_ClipAnimator : System.Threading.IThreadPoolWorkItem, Engine_ClipAnimator.IPoseBatchItem
{

	/// <summary>The main thread's pose write (clip.publish), summed across all rigs once per entity
	/// frame; the other three phases are not timed yet and report 0.</summary>
	internal static readonly Refii.Core.Engine_FrameWork FrameWork = new("clip.prepare", "clip.sampleblend", "clip.post", "clip.publish");

	private sealed class Built
	{
		/// <summary>Only on the resource path (<see cref="ManagedClipSampling"/> off).</summary>
		public Animation? Animation;
		public int[] RotationTrack = System.Array.Empty<int>();
		public int[] PositionTrack = System.Array.Empty<int>();
		public int[] ScaleTrack = System.Array.Empty<int>();
		public float Length;
		public bool Failed;

		/// <summary>The clip's keys, lifted out of the `Animation` resource ONCE.</summary>
		/// <remarks>
		/// Reading a key through `RotationTrackInterpolate` costs an interop crossing and a binary
		/// search (`Animation::_find`) per bone per rig per step; held here, a sample is a cursor
		/// step and a lerp in managed code.
		///
		/// Exactly Godot's arithmetic. Every track is built `InterpolationType.Linear`, and
		/// Godot's linear case is
		/// `_interpolate(keys[idx], keys[next], c)`, which for a Quaternion is
		/// `p_a.slerp(p_b, p_c)` (`scene/resources/animation.cpp:2456`). Slerp and lerp below
		/// reproduce that; anything that is NOT Linear must keep using the resource.
		/// </remarks>
		public Keys[] RotationKeys = System.Array.Empty<Keys>();

		public Keys[] PositionKeys = System.Array.Empty<Keys>();

		public Keys[] ScaleKeys = System.Array.Empty<Keys>();

		public bool KeysLifted;

		/// <summary>
		/// True when every bone track mapped to this rig contains at most one keyframe (e.g., static
		/// prop Idle or marker poses), so advancing playhead time never changes the sampled bone pose.
		/// </summary>
		public bool IsStatic;
	}

	/// <summary>
	/// A clip's keys, decoded once and shared by every rig. They depend only on the clip and the
	/// decoder (<see cref="Engine_AnimBuilder.DecodeKeys"/>); the skeleton only picks which bone
	/// each clip track lands on, and almost no two rigs share a bone list (clothing and hair).
	/// </summary>
	private sealed class SharedClip
	{
		public float Length;
		public Keys[] Rotations = System.Array.Empty<Keys>();
		public Keys[] Positions = System.Array.Empty<Keys>();
		public Keys[]? Scales;
		public long LastTaken;
		public bool IsStatic;
	}

	private readonly record struct SharedKey(Engine_AnimDecoder Decoder, uint Clip);

	private static readonly Dictionary<SharedKey, SharedClip?> SharedClips = new();

	/// <summary>Above this many shared clips the least recently taken half is dropped.</summary>
	private const int SharedClipCap = 2048;

	/// <summary>The shared clips held and the bytes of their key arrays, for the heap census.</summary>
	/// <remarks>A clip's tracks share one times array, counted once. Clips dropped from the table
	/// but still held by a rig are not counted.</remarks>
	internal static (long Clips, long Bytes) SharedCensus()
	{
		lock (SharedClips)
		{
			long clips = 0, bytes = 0;
			foreach (SharedClip? clip in SharedClips.Values)
			{
				if (clip is null)
				{
					continue;
				}

				++clips;
				var times = new HashSet<float[]>(ReferenceEqualityComparer.Instance);
				for (int i = 0; i < clip.Rotations.Length; i++)
				{
					Keys rotation = clip.Rotations[i];
					Keys position = clip.Positions[i];
					bytes += rotation.Rotations.LongLength * 16 + position.Positions.LongLength * 12;
					if (times.Add(rotation.Times))
					{
						bytes += rotation.Times.LongLength * 4;
					}

					if (times.Add(position.Times))
					{
						bytes += position.Times.LongLength * 4;
					}

					if (clip.Scales is not null && i < clip.Scales.Length && clip.Scales[i] is { } scaleKeys)
					{
						bytes += scaleKeys.Scales.LongLength * 12;
						if (times.Add(scaleKeys.Times))
						{
							bytes += scaleKeys.Times.LongLength * 4;
						}
					}
				}
			}

			return (clips, bytes);
		}
	}

	/// <summary>One track's keys, plus the cursor that makes a monotonic playhead O(1).</summary>
	private sealed class Keys
	{
		public float[] Times = System.Array.Empty<float>();
		public Quaternion[] Rotations = System.Array.Empty<Quaternion>();
		public Vector3[] Positions = System.Array.Empty<Vector3>();
		public Vector3[] Scales = System.Array.Empty<Vector3>();
		public int Cursor;

		/// <summary>The track was decoded with more than one key, before any collapse: what
		/// makes a clip static is its decoded key count, not how it is stored.</summary>
		public bool Animated;

		/// <summary>The key index whose span contains <paramref name="t"/>, and the blend.</summary>
		/// <remarks>
		/// A playhead mostly moves forward by one span, so the cursor is stepped and only falls
		/// back to a search when overtaken (a wrap or a re-seek).
		/// </remarks>
		public int Span(float t, out float c)
		{
			c = 0f;
			int n = Times.Length;
			if (n <= 1)
			{
				return 0;
			}

			if (t <= Times[0])
			{
				return 0;
			}

			if (t >= Times[n - 1])
			{
				return n - 1;
			}

			// The cursor is shared by every rig and every leaf sampling this clip, so a miss
			// is common: step at most one span forward, otherwise binary-search.
			int i = Cursor;
			if (i < 0 || i >= n - 1 || Times[i] > t)
			{
				i = LastAtOrBefore(t);
			}
			else if (i < n - 2 && Times[i + 1] <= t)
			{
				++i;
				if (i < n - 2 && Times[i + 1] <= t)
				{
					i = LastAtOrBefore(t);
				}
			}

			Cursor = i;
			float span = Times[i + 1] - Times[i];
			c = span > 0f ? (t - Times[i]) / span : 0f;
			return i;
		}

		/// <summary>The last key index whose time is at or before <paramref name="t"/>, below n-1.</summary>
		private int LastAtOrBefore(float t)
		{
			int lo = 0, hi = Times.Length - 2;
			while (lo < hi)
			{
				int mid = (lo + hi + 1) >> 1;
				if (Times[mid] <= t)
				{
					lo = mid;
				}
				else
				{
					hi = mid - 1;
				}
			}

			return lo;
		}
	}

	/// <summary>Whether clips are sampled from the managed key cache instead of the resource.</summary>
	/// <remarks>A lever, not a setting: it exists so the two paths can be A/B'd on one run.</remarks>
	public static bool ManagedClipSampling = true;

	/// <summary>Copies a clip's keys out of the `Animation` resource, once.</summary>
	/// <remarks>
	/// Only linear tracks are lifted: the managed sample reproduces Godot's linear case and
	/// nothing else, so any other interpolation keeps using the resource.
	/// </remarks>
	private static void LiftKeys(Built built)
	{
		if (built.KeysLifted)
		{
			return;
		}

		built.KeysLifted = true;
		if (built.Animation is null)
		{
			return;
		}

		built.RotationKeys = new Keys[built.RotationTrack.Length];
		built.PositionKeys = new Keys[built.PositionTrack.Length];
		for (int b = 0; b < built.RotationTrack.Length; ++b)
		{
			int rt = built.RotationTrack[b];
			if (rt < 0 ||
				built.Animation.TrackGetInterpolationType(rt) != Animation.InterpolationType.Linear)
			{
				continue;
			}

			int n = built.Animation.TrackGetKeyCount(rt);
			var keys = new Keys { Times = new float[n], Rotations = new Quaternion[n], Animated = n > 1 };
			for (int i = 0; i < n; ++i)
			{
				keys.Times[i] = (float)built.Animation.TrackGetKeyTime(rt, i);
				keys.Rotations[i] = built.Animation.TrackGetKeyValue(rt, i).AsQuaternion();
			}

			built.RotationKeys[b] = keys;
		}

		for (int b = 0; b < built.PositionTrack.Length; ++b)
		{
			int pt = built.PositionTrack[b];
			if (pt < 0 ||
				built.Animation.TrackGetInterpolationType(pt) != Animation.InterpolationType.Linear)
			{
				continue;
			}

			int n = built.Animation.TrackGetKeyCount(pt);
			var keys = new Keys { Times = new float[n], Positions = new Vector3[n], Animated = n > 1 };
			for (int i = 0; i < n; ++i)
			{
				keys.Times[i] = (float)built.Animation.TrackGetKeyTime(pt, i);
				keys.Positions[i] = built.Animation.TrackGetKeyValue(pt, i).AsVector3();
			}

			built.PositionKeys[b] = keys;
		}
	}

	/// <summary>The clip's rotation for one bone, from the key cache when it has one.</summary>
	private static Quaternion SampleRotation(Built built, int bone, int track, float time)
	{
		Keys? keys = ManagedClipSampling && bone < built.RotationKeys.Length
			? built.RotationKeys[bone]
			: null;
		if (keys is null || keys.Times.Length == 0)
		{
			return built.Animation?.RotationTrackInterpolate(track, time) ?? Quaternion.Identity;
		}

		int i = keys.Span(time, out float c);
		return i >= keys.Times.Length - 1
			? keys.Rotations[i]
			: keys.Rotations[i].Slerp(keys.Rotations[i + 1], c);
	}

	/// <summary>The clip's translation for one bone, from the key cache when it has one.</summary>
	private static Vector3 SamplePosition(Built built, int bone, int track, float time)
	{
		Keys? keys = ManagedClipSampling && bone < built.PositionKeys.Length
			? built.PositionKeys[bone]
			: null;
		if (keys is null || keys.Times.Length == 0)
		{
			return built.Animation?.PositionTrackInterpolate(track, time) ?? Vector3.Zero;
		}

		int i = keys.Span(time, out float c);
		return i >= keys.Times.Length - 1
			? keys.Positions[i]
			: keys.Positions[i].Lerp(keys.Positions[i + 1], c);
	}

	/// <summary>The clip's local bone scale for one bone, or <see cref="Vector3.One"/> when unscaled.</summary>
	private static Vector3 SampleScale(Built built, int bone, float time)
	{
		Keys? keys = ManagedClipSampling && bone < built.ScaleKeys.Length
			? built.ScaleKeys[bone]
			: null;
		if (keys is null || keys.Times.Length == 0 || keys.Scales.Length == 0)
		{
			return Vector3.One;
		}

		int i = keys.Span(time, out float c);
		return i >= keys.Times.Length - 1
			? keys.Scales[i]
			: keys.Scales[i].Lerp(keys.Scales[i + 1], c);
	}

	/// <summary>One clip playing on this rig. The guest's leaf states the record's clip time
	/// and weight once per game tick; both are kept as tick-stamped scalars and drawn at the
	/// shared clock's draw point, which is the guest's own `lerp(prev, cur, alpha)` render rule.
	/// A leaf that vanishes leaves its channel ramping out before it is dropped.</summary>
	private sealed class Channel
	{
		public HostBridge.GuestAnimLeaf Leaf;
		public Built Built = null!;
		public float StatedTime;
		public float Time;
		public float Weight;
		public float TargetWeight;

		/// <summary>The clip's playhead, on Godot's clock, steered by the guest's stated pair.</summary>
		public readonly Engine_ClipPlayhead Playhead = new();

		/// <summary>
		/// The record's OWN weight pair: joined continuously across ticks so steady-state
		/// civilian mood overlays (`MoodPose*Loop`, whose guest `record+24u` stays parked one
		/// ramp step below `record+28u`) never sawtooth at 15 Hz.
		/// </summary>
		public float RecordPrevious;

		public float RecordCurrent;

		/// <summary>
		/// The leaf's intra-record blend-tree share (<c>TargetWeight / RecordCurrent</c>), smoothed
		/// continuously on the Host clock so locomotion footstep transitions (<c>WalkFootstep</c> +
		/// <c>WalkFootstepMirror</c> / <c>WalkFootstepTurn*</c>) never lag behind the playhead or step
		/// at 15 Hz.
		/// </summary>
		public float SmoothedShare = 1f;

		public float TargetShare = 1f;
		public float ShareStepRate = 4f;

		/// <summary>
		/// The record's weight pair one tick earlier, and the tick the current pair was read on.
		/// </summary>
		public float OlderPrevious;

		public float OlderCurrent;
		public bool HasOlder;
		public uint WeightPairTick = uint.MaxValue;

		/// <summary>The tick the playhead was last stated on; MaxValue before the first.</summary>
		public uint PlayheadTick = uint.MaxValue;

		public float BlendIn = 0.2f;
		public float BlendOut = 0.2f;
		public float OverlayFade = 1f;
		public ulong LastUsec;
		public bool Seen;

		/// <summary>Position in this tick's export, front to back: the guest's list order.</summary>
		public int Order;

		/// <summary>State last committed in <see cref="Write"/>, for static/clamped prop culling.</summary>
		public float WrittenTime = float.NaN;
		public float WrittenWeight = float.NaN;
		public int WrittenOrder = -1;
		public bool HasWritten;
	}

	private readonly Skeleton3D _skeleton;

	private ulong[] _shadowDirty = System.Array.Empty<ulong>();

	private bool _shadowNeedsFullSync = true;

	private ulong _lastShadowId;

	private bool HasPendingShadowSync()
	{
		if (_shadowNeedsFullSync)
		{
			return true;
		}

		for (int i = 0; i < _shadowDirty.Length; ++i)
		{
			if (_shadowDirty[i] != 0UL)
			{
				return true;
			}
		}

		return false;
	}

	internal static void EnsureBitCapacity(ref ulong[] bits, int count)
	{
		int words = (count + 63) >> 6;
		if (bits.Length >= words)
		{
			return;
		}

		ulong[] next = new ulong[words];
		if (bits.Length > 0)
		{
			System.Array.Copy(bits, next, bits.Length);
		}
		bits = next;
	}

	internal static void SetBit(ulong[] bits, int index)
	{
		int word = index >> 6;
		if ((uint)word < (uint)bits.Length)
		{
			bits[word] |= 1UL << (index & 63);
		}
	}

	internal static bool HasBit(ulong[] bits, int index)
	{
		int word = index >> 6;
		return (uint)word < (uint)bits.Length && (bits[word] & (1UL << (index & 63))) != 0UL;
	}

	/// <summary>Number of channels present when <see cref="Write"/> last committed a pose.</summary>
	private int _writtenChannelCount = -1;

	/// <summary>
	/// True when every active channel's sampled pose and weight are identical to the pose already
	/// written to the skeleton (e.g., stationary doors, chests, signs, or 1-keyframe prop idles).
	/// When true, <see cref="GameEntities"/> omits this rig from per-frame <c>_animating</c>
	/// resampling until the guest changes its animation state on a subsequent walk.
	/// </summary>
	public bool IsSettled { get; private set; }

	private readonly string _skeletonName;

	private readonly Dictionary<uint, Built> _clips = new();

	private Dictionary<string, List<int>>? _boneCandidates;

	/// <summary>
	/// One channel per stated leaf, not per clip. The guest's type-2 weighted node samples a
	/// single clip at several times and blends them by each child's weight — a viseme is four
	/// samples of the clip "Phonemes" (`sub_822B0618`), and a record crossfading a clip into
	/// itself states the same shape. The bridge lists leaves in a stable tree order, so the
	/// occurrence index names each sample.
	/// </summary>
	private readonly record struct ChannelKey(uint Uid, uint Clip, int At);

	private readonly Dictionary<ChannelKey, Channel> _channels = new();

	/// <summary>How many times each (record, clip) has been seen so far in the leaf walk.</summary>
	private readonly Dictionary<ulong, int> _keyOccurrences = new();

	private readonly HashSet<uint> _activeRecordUids = new();

	private readonly HashSet<uint> _seenRecordUids = new();

	private readonly List<ChannelKey> _dropped = new();

	public int Driven;

	public string LastFallback = string.Empty;

	private static ulong PlayheadKey(HostBridge.GuestAnimLeaf leaf) => ((ulong)leaf.Uid << 32) | leaf.Key;

	private readonly List<HostBridge.GuestAnimLeaf> _leaves = new();

	/// <summary>The guest's leaves as last read, the guest frame and entity they were read on, and the read's answers.</summary>
	private readonly List<HostBridge.GuestAnimLeaf> _read = new();

	private uint _readFrame;

	private uint _readEntity;

	private int _readCount;

	private uint _readFlags;

	private bool _batchAnimPrimed;

	private bool _batchPoseDeltaPrimed;

	private ulong _lastMorphState = ulong.MaxValue;

	private static int _facialDistGen = -1;

	public bool NeedsBatchAnimRefresh(uint entity) => entity != _readEntity || !_batchAnimPrimed;

	public bool NeedsPoseDeltaRefresh(uint entity) => entity != _faceEntity || !_batchPoseDeltaPrimed;

	private Quaternion[] _rotation = System.Array.Empty<Quaternion>();

	private Vector3[] _position = System.Array.Empty<Vector3>();

	private float[] _rotationWeight = System.Array.Empty<float>();

	private float[] _positionWeight = System.Array.Empty<float>();

	private Quaternion[] _restRotation = System.Array.Empty<Quaternion>();

	private Vector3[] _restPosition = System.Array.Empty<Vector3>();

	public static int ClipDrivenFrames;

	public static int FallbackUnknownClip;

	public static int SkippedNonFiniteLeaves;

	public static int FallbackProcedural;

	public static int FallbackNoLeaves;

	/// <summary>Frames a rig yielded to the guest's physics-written pose (flag 8).</summary>
	public static int FallbackRagdoll;

	private readonly int[] _modelToGuest;

	private readonly Dictionary<ulong, byte[]> _masks = new();

	private Quaternion[] _layerRotation = System.Array.Empty<Quaternion>();

	private Vector3[] _layerPosition = System.Array.Empty<Vector3>();

	private float[] _layerRotationWeight = System.Array.Empty<float>();

	private float[] _layerPositionWeight = System.Array.Empty<float>();

	private readonly Dictionary<uint, float> _recordWeight = new();

	/// <summary>Each record's position in the guest's list — the runner-up's tie-break.</summary>
	private readonly Dictionary<uint, int> _recordOrder = new();

	/// <summary>
	/// Partner records beyond the heaviest, when the guest's partner is a SET (Fable 3,
	/// `sub_826BC358`: every primary below the top takes a greedy share, normalised). Empty for
	/// Fable 2, whose partner is one record.
	/// </summary>
	private readonly HashSet<uint> _extraRunners = new();

	private readonly List<Channel> _overlays = new();

	/// <summary>The title's rigs: bones by role, the face, the pick's rules. Read once, at construction.</summary>
	private readonly Engine_TitleRig _titleRig;

	/// <summary>The title's hip bone (<see cref="Engine_TitleRig.RigRole.Hip"/>), or -1.</summary>
	private int _hipBone = -1;

	/// <summary>The hip children an overlay rewrites, at most <see cref="HipChildSlots"/>, in the guest's bone order.</summary>
	private readonly int[] _hipChildren = System.Array.Empty<int>();

	private int _headBone = -1;

	private int _faceRootBone = -1;

	private int _jawBone = -1;

	private int _leftEyeBone = -1;

	private int _rightEyeBone = -1;

	private ulong _lastFrameUsec;

	/// <summary>True when this animator drives a character or creature rig rather than a simple prop (door, chest, clock, sign).</summary>
	/// <remarks>
	/// Decided once, at construction: the bone count is the skeleton's topology, which every
	/// per-bone array here is sized from, and asking the engine for it again was a crossing per
	/// leaf and per channel of every apply.
	/// </remarks>
	public bool IsCharacterRig => _isCharacterRig;

	private readonly bool _isCharacterRig;

	/// <summary>A character or creature rig: one with a face, or with 20 bones or more.</summary>
	public static bool IsCharacterRigShape(bool hasFace, int boneCount) => hasFace || boneCount >= 20;

	/// <summary>The guest's hip-child slots: six words from skeleton+116 (Fable 2) / +128 (Fable 3).</summary>
	public const int HipChildSlots = 6;

	/// <summary>Whether this animator drives that skeleton — the identity a re-created rig fails.</summary>
	public bool Drives(Skeleton3D skeleton) => ReferenceEquals(_skeleton, skeleton) && Alive;

	/// <summary>False once the skeleton has been freed; nothing here may touch it then.</summary>
	public bool Alive => GodotObject.IsInstanceValid(_skeleton);

	/// <summary>Whether the guest states clips for this rig and every one of them is playable
	/// here; when true the bones were written and the pose feed must not run this frame.</summary>
	/// <summary>The skeleton's parent table, read once — see Apply.</summary>
	private int[]? _parents;

	/// <summary>Maximum guest ticks (~400 ms at 15 Hz) to hold an active character rig on transient empty leaf lists.</summary>
	public const int CharacterEmptyGraceTicks = 6;

	private int _transientEmptyTicks;

	private uint _transientEmptyGuestFrame;

	/// <summary>
	/// Number of guest frames to skip polling after consecutive empty controller reads.
	/// Character rigs always poll continuously so combat transitions never freeze for a full second.
	/// </summary>
	/// <remarks>
	/// <see cref="Begin"/> does not apply this: every rig reads the guest's records on every guest
	/// frame. A skip reuses a stale empty read, so a non-character rig whose records come and go
	/// (a target's "PopUp"/"GoodHit") can miss a whole action inside the window.
	/// </remarks>
	public static int NextEmptySkipFrames(bool isCharacterRig, int emptyStreak) =>
		!isCharacterRig && emptyStreak >= 3 ? 15 : 0;

	/// <summary>
	/// Whether a clip-driven character rig should keep holding its host pose across a transient
	/// zero-leaf guest snapshot rather than snapping to <see cref="Engine_EntitySkeleton.Follow"/>.
	/// </summary>
	public static bool ShouldHoldCharacterOnTransientEmpty(
		bool isCharacterRig, bool hasWritten, int activeChannels,
		uint flags, int emptyTicks) =>
		isCharacterRig && hasWritten && activeChannels > 0 &&
		(flags & 10u) == 0u && emptyTicks <= CharacterEmptyGraceTicks;

	/// <summary>
	/// Advances this rig's clips and, when <paramref name="writeBones"/>, poses the skeleton.
	/// </summary>
	/// <remarks>
	/// THE ADVANCE IS NOT OPTIONAL; THE WRITE IS. Channels advance by wall-clock delta and
	/// self-correct, so a rig whose bones are not written still holds the right time and poses
	/// correctly on the first frame it is written again. That is the distinction the frustum gate
	/// this file used to have got wrong: it skipped BOTH, so a villager culled from birth never
	/// advanced and slid down the street in its bind pose.
	///
	/// Everything after the advance is per bone — sampling every clip into accumulation buffers,
	/// folding them, and two engine crossings each to write the pose — and that is what a rig
	/// nobody can see does not need.
	/// </remarks>
	public bool Apply(uint entity, bool writeBones = true)
	{
		bool clips = Begin(entity, writeBones, out bool fold);
		if (fold)
		{
			Fold();
			Write();
		}

		return clips;
	}

	internal interface IPoseBatchItem
	{
		bool FoldOnMain { get; }
		uint Address { get; }
		bool InBatch { get; set; }
		System.Exception? FoldError { get; set; }
		void Fold();
		void Write();
	}

	uint IPoseBatchItem.Address => _entity;

	bool IPoseBatchItem.InBatch { get => _inBatch; set => _inBatch = value; }

	System.Exception? IPoseBatchItem.FoldError { get => _foldError; set => _foldError = value; }

	private PoseBatch? _batch;

	private bool _inBatch;

	private System.Exception? _foldError;

	/// <summary>The thread pool's entry (unused directly now that <see cref="PoseBatch"/> owns worker tokens).</summary>
	void System.Threading.IThreadPoolWorkItem.Execute()
	{
		Fold();
	}

	/// <summary>Whether <see cref="Fold"/> must run on the main thread (a clip read through its resource).</summary>
	public bool FoldOnMain => _foldOnMain;

	private int _foldBones;

	private double _foldPairAt;

	private float _foldSeconds;

	private Engine_CrossfadeHandover _handover = new(0);

	private float _foldAlpha;

	private bool _foldOnMain;

	private float _foldTopShare;

	private float _foldShareStep;

	private uint _foldTopKey;

	private int _foldRestBones;

	/// <summary>Bones written as rest on the last applied frame — no live channel covered them.</summary>
	public int LastRestBones { get; private set; }

	/// <summary>The clip key of the top (highest-priority) channel on the last frame, or 0.</summary>
	public uint LastTopKey { get; private set; }

	public float LastTopShare { get; private set; }

	public int LastChannels { get; private set; }

	/// <summary>Frames on this rig where more than half the bones were written as rest.</summary>
	public int MostlyRestFrames { get; private set; }

	public int BoneCount => _restRotation.Length;

	public int LastOverlays { get; private set; }

	/// <summary>
	/// Frames the crossfade partner changed identity. A flip moves `topShare`, and therefore the
	/// drawn pose; on a rig standing still this should not climb.
	/// </summary>
	public static long RunnerFlips;

	private uint _lastRunnerUid;

	/// <summary>
	/// This rig's own flip count and its current crossfade partner.
	/// </summary>
	public long RigRunnerFlips { get; private set; }

	public uint LastTopUid { get; private set; }

	public uint LastRunnerUid => _lastRunnerUid;

	/// <summary>Whether this rig's bones were written in the current process frame.</summary>
	public bool WroteThisFrame => _wroteFrame == Refii.Core.Engine_ProcessFrame.Current;

	private ulong _wroteFrame = ulong.MaxValue;

	/// <summary>The guest entity this animator drives; 0 until it is adopted.</summary>
	public uint Address;

	/// <summary>
	/// The rig being watched, set from the debug channel. Pinned to a single rig so consecutive
	/// rows are that rig on consecutive frames; the other alpha rings mix subjects and cannot
	/// show a per-subject phase (clip time, blend weight, bone).
	/// </summary>
	/// <remarks>
	/// Setting this clears the ring, so no row from the previously watched rig survives.
	/// </remarks>
	public static uint WatchAddress
	{
		get => _watchAddress;
		set
		{
			_watchAddress = value;
			System.Array.Clear(Watch, 0, Watch.Length);
			_watchAt = 0;
		}
	}

	private static uint _watchAddress;

	private static readonly (ulong Usec, float Moved, float Alpha, float TopShare, int Channels, int Bones)[]
		Watch = new (ulong, float, float, float, int, int)[256];

	private static int _watchAt;

	private static void NoteWatch(float moved, float alpha, float topShare, int channels, int bones)
	{
		int at = System.Threading.Interlocked.Increment(ref _watchAt);
		Watch[at & 255] = (Godot.Time.GetTicksUsec(), moved, alpha, topShare, channels, bones);
	}

	/// <summary>Frames the crossfade ratio moved more than a tenth in a single frame.</summary>
	public static long ShareSteps;

	/// <summary>The largest single-frame move of the crossfade ratio seen on any rig.</summary>
	public static float LargestShareStep;

	public long RigShareSteps { get; private set; }

	private float _lastShare;

	private bool _haveLastShare;

	/// <summary>Frames a rig kept its last pose because the guest listed no primary record.</summary>
	public static int HeldNoPrimaryFrames;

	private static int RestLogs;

	private ulong _lastRestLogMs;

	/// <summary>A mask <see cref="Begin"/> already read; the fold never reads the guest.</summary>
	private byte[] MaskTaken(uint uid, uint maskNode) =>
		maskNode == 0 || !_masks.TryGetValue(((ulong)uid << 32) | maskNode, out byte[]? bytes)
			? System.Array.Empty<byte>()
			: bytes;

	/// <summary>Seconds between re-reads of the morph record; it moves with the character, slowly.</summary>
	private const double MorphRefreshSeconds = 1.0;

	private double _morphReadAt = double.NegativeInfinity;

	private Vector3[] _morphOffset = System.Array.Empty<Vector3>();

	private Vector3[] _morphScale = System.Array.Empty<Vector3>();

	private Vector3[] _finalPosition = System.Array.Empty<Vector3>();

	/// <summary>The pose being assembled this frame; written to the skeleton once per bone at the end.</summary>
	private Quaternion[] _finalRotation = System.Array.Empty<Quaternion>();

	private Vector3[] _finalScale = System.Array.Empty<Vector3>();

	private Vector3[] _scale = System.Array.Empty<Vector3>();

	private float[] _scaleWeight = System.Array.Empty<float>();

	private Vector3[] _layerScale = System.Array.Empty<Vector3>();

	private float[] _layerScaleWeight = System.Array.Empty<float>();

	private Vector3[] _clipScale = System.Array.Empty<Vector3>();

	private bool _hasClipScale;

	private bool _lastHadClipScale;

	private bool _hasMorph;

	/// <summary>
	/// THE BODY'S PROPORTIONS, after the fold: the guest's `sub_822BF9B8` adds each morphed
	/// bone's offset (pre-divided by the parent's scale) and multiplies its scale, and its
	/// model-space compose carries NO scale — a bone's scale is its own, never inherited —
	/// while `sub_821E5AC0` scales each child's translation by the parent's. Godot inherits
	/// scale down the chain, which gives the translation scaling for free and would also scale
	/// every descendant's geometry; dividing each bone's scale by its parent's leaves every
	/// bone at exactly its own scale, the guest's result.
	/// </summary>
	/// <summary>Ops applied on the last frame, for the readout.</summary>
	public int PostOpsApplied { get; private set; }

	/// <summary>
	/// Smoothly interpolates a post-op bone target quaternion toward <paramref name="target"/>
	/// on the Host clock with hemisphere alignment.
	/// </summary>
	public static Quaternion SmoothPostOpTarget(Quaternion current, Quaternion target, float blend)
	{
		if (!target.IsFinite() || target.LengthSquared() < 1e-8f)
		{
			return target;
		}
		if (!current.IsFinite() || current.LengthSquared() < 1e-8f || blend >= 0.9999f)
		{
			return target.Normalized();
		}

		Quaternion c = current.Normalized();
		Quaternion t = target.Normalized();
		if (c.Dot(t) < 0f)
		{
			t = -t;
		}

		return c.Slerp(t, Mathf.Clamp(blend, 0f, 1f));
	}

	private uint _postOpsFrame;

	private uint _postOpsEntity;

	private const int MaxTakenPostOps = 8;

	private int _postKinds;

	private int _takenPostOpCount;

	private readonly int[]?[] _postChain = new int[]?[2];

	private readonly int[] _postChainLen = new int[2];

	private readonly uint[] _postOpUid = new uint[MaxTakenPostOps];

	private readonly int[] _postOpKind = new int[MaxTakenPostOps];

	private readonly int[] _postOpMode = new int[MaxTakenPostOps];

	private readonly float[] _postOpWeight = new float[MaxTakenPostOps];

	private readonly float[] _postOpRecordWeight = new float[MaxTakenPostOps];

	private readonly int[] _postOpTargetCount = new int[MaxTakenPostOps];

	private readonly bool[] _postOpActive = new bool[MaxTakenPostOps];

	private readonly bool[] _postOpSeen = new bool[MaxTakenPostOps];

	private readonly Quaternion[]?[] _postOpTargets = new Quaternion[]?[MaxTakenPostOps];

	/// <summary>Each facial bone's local rotation as the guest's published pose states it.</summary>
	private Quaternion[] _faceRotation = System.Array.Empty<Quaternion>();

	/// <summary>The latest stated rotation each <see cref="_faceRotation"/> entry eases to.</summary>
	private Quaternion[] _faceTarget = System.Array.Empty<Quaternion>();

	private bool[] _faceHas = System.Array.Empty<bool>();

	private bool _faceStated;

	private uint _faceFrame;

	private uint _faceEntity;

	private bool _morphDirty = true;

	public void InvalidateMorph()
	{
		_morphDirty = true;
		_morphReadAt = double.NegativeInfinity;
		_lastMorphState = ulong.MaxValue;
		_scaleDirty = true;
	}

	private bool _morphWasApplied;

	/// <summary>
	/// One bone's skin scale: the guest's stated pose lane with the record it was folded with
	/// swapped for the record in force now. The lane ALREADY CARRIES the record on both titles —
	/// Fable 2 `sub_822BF9B8` (0x822bfb20 the lane, 0x822bfb34 `vmulfp128` by the record's `sc`,
	/// 0x822bfb3c stored back to +0x20; bitwise `sc` on all 74 scaled bones of a live hero, One
	/// on the other 86) and Fable 3 `sub_8222AB68` (0x8222ac80, stored at 0x8222ac88) — so
	/// `lane * record` bound `sc²`. Dividing out the record at capture keeps the clip's own part
	/// of the lane: One on Fable 2, a Fable 3 helper's collapse (3e-5) or 4.5x even where that
	/// title's strong/tall records also scale the bone (hat, ponytail, pigtail chains).
	/// A lane of exactly One beside a record that is not is a pose the fold never reached — a
	/// load's pose stated before the guest's first update of the body — and its clip part is One:
	/// a folded clip part of One is the record itself.
	/// </summary>
	internal static Vector3 SkinScale(Vector3 guestLane, Vector3 recordAtCapture, Vector3 recordNow) =>
		new(Swap(guestLane.X, recordAtCapture.X, recordNow.X),
			Swap(guestLane.Y, recordAtCapture.Y, recordNow.Y),
			Swap(guestLane.Z, recordAtCapture.Z, recordNow.Z));

	private static float Swap(float lane, float atCapture, float now) =>
		lane == 1f ? now : Mathf.Abs(atCapture) > 1e-6f ? lane / atCapture * now : lane;

	/// <summary>
	/// Chooses the skin scale for one bone: once a host clip has authored a non-unit scale on
	/// <paramref name="boneEverClipScaled"/>, the host's <paramref name="finalScale"/>
	/// (<c>_morphScale * _clipScale</c>) owns the bone directly so the guest's clip scale in
	/// <paramref name="guestLane"/> is never applied a second time (squared) and stale lanes
	/// never flash back when cutting to an unscaled clip. Bones never scaled by clips keep
	/// <see cref="SkinScale"/> so Fable 3's <c>3e-5</c> and Fable 2's <c>(0,0,0)</c> procedural
	/// helper collapses remain intact.
	/// </summary>
	internal static Vector3 ResolveSkinScale(
		bool boneEverClipScaled,
		int laneCapturesSeen,
		Vector3 guestLane,
		Vector3 recordAtCapture,
		Vector3 finalScale) =>
		boneEverClipScaled || laneCapturesSeen == 0
			? finalScale
			: SkinScale(guestLane, recordAtCapture, finalScale);

	/// <summary>Per-bone sticky flag: true once any clip on the current entity authored a non-unit scale on this bone.</summary>
	private bool[] _boneEverClipScaled = System.Array.Empty<bool>();

	/// <summary>True once any bone on the current entity has been claimed by host clip scale tracks.</summary>
	private bool _anyBoneEverClipScaled;

	private void ResetClipScaleOwnership()
	{
		if (_anyBoneEverClipScaled)
		{
			System.Array.Clear(_boneEverClipScaled);
			_anyBoneEverClipScaled = false;
			_scaleDirty = true;
		}
	}

	/// <summary>The rig's <c>FoldedCaptures</c> the skin was last composed from.</summary>
	private int _laneCapturesSeen;

	/// <summary>The skin's scale per bone, composed by <see cref="SkinScale"/> on each push.</summary>
	private Vector3[]? _skinScale;

	/// <summary>Set when <see cref="_finalScale"/> was re-read, so the rig's skin takes it once.</summary>
	private bool _scaleDirty;

	private Refii.Entities.Engine_EntitySkeleton? _rig;

	/// <summary>The record's height factor (rec+36) and the model bone it rewrites, -1 for none.</summary>
	private float _morphHeight;

	private int _morphHeightBone = -1;

	private uint _entity;

	/// <summary>Guest bone index → model bone, the inverse of the map the rig was built with.</summary>
	private int[] _guestToModel = System.Array.Empty<int>();

	/// <summary>A bone's current accumulated pose as a local transform (rest where unwritten).</summary>
	private Transform3D PoseOf(int b)
	{
		Quaternion q = _rotationWeight[b] > 0f ? _rotation[b].Normalized() : _restRotation[b];
		Vector3 p = _positionWeight[b] > 1e-5f ? _position[b] / _positionWeight[b] : _restPosition[b];
		return new Transform3D(new Basis(q), p);
	}

	private bool HasSiblingInRecord(uint uid, Channel self)
	{
		foreach (Channel other in _channels.Values)
		{
			if (!ReferenceEquals(other, self) && other.Leaf.Uid == uid &&
				other.Leaf.Overlay == self.Leaf.Overlay && other.Leaf.Additive == self.Leaf.Additive)
			{
				return true;
			}
		}

		return false;
	}

	/// <summary>
	/// Computes the Host-clock step rate (<c>share / second</c>) for an intra-record blend-tree
	/// share transition so 15 Hz footstep crossfades track the guest's target share rate while
	/// honoring a minimum blend rate from <paramref name="blendSeconds"/>.
	/// </summary>
	public static float ComputeShareStepRate(float currentShare, float targetShare, float blendSeconds) =>
		Mathf.Max(Mathf.Abs(targetShare - currentShare) * 15f, 1f / Mathf.Max(blendSeconds, 0.133f));

	/// <summary>
	/// Crossfades one bone's primary rotation between partner and top records. A primary record
	/// that omits a bone evaluates to the skeleton rest pose (guest <c>sub_822351B0</c>), so
	/// bones keyed in locomotion and omitted in idle (such as back-sheath dummies) blend smoothly
	/// across <paramref name="topShare"/> instead of snapping at the end of the crossfade.
	/// </summary>
	public static Quaternion CrossfadePrimaryRotation(
		bool hasTop, Quaternion topRotation,
		bool hasPartner, Quaternion partnerRotation,
		Quaternion restRotation, float topShare)
	{
		Quaternion topQ = hasTop ? topRotation.Normalized() : restRotation;
		Quaternion partQ = hasPartner ? partnerRotation.Normalized() : restRotation;
		return partQ.Slerp(topQ, topShare);
	}

	/// <summary>
	/// Crossfades one bone's primary local position between partner and top records, falling back
	/// to <paramref name="restPosition"/> for any side that omits a position track.
	/// </summary>
	public static Vector3 CrossfadePrimaryPosition(
		float topWeight, Vector3 topAccum,
		float partnerWeight, Vector3 partnerAccum,
		Vector3 restPosition, float topShare)
	{
		Vector3 topP = topWeight > 1e-5f ? topAccum / topWeight : restPosition;
		Vector3 partP = partnerWeight > 1e-5f ? partnerAccum / partnerWeight : restPosition;
		return partP.Lerp(topP, topShare);
	}

	/// <summary>
	/// Gives each bone the share of the clips that omit it, once every leaf of one record is sampled.
	/// The guest evaluates each leaf to a whole pose and copies the skeleton rest pose for a bone the
	/// clip does not key (<c>sub_822351B0</c>), so in a tree of several clips the omitting ones pull
	/// that bone toward rest by their weight. Without it the one clip that keys the bone draws it at
	/// full strength. A bone no clip keys keeps weight 0 and is drawn at rest by the caller.
	/// </summary>
	internal static void AccumulateOmittedAsRest(
		float sampledWeight, int bones,
		Quaternion[] rotation, float[] rotationWeight, Quaternion[] restRotation,
		Vector3[] position, float[] positionWeight, Vector3[] restPosition,
		Vector3[] scale, float[] scaleWeight)
	{
		for (int b = 0; b < bones; ++b)
		{
			float omitted = sampledWeight - rotationWeight[b];
			if (rotationWeight[b] > 0f && omitted > 1e-4f)
			{
				Accumulate(ref rotation[b], ref rotationWeight[b], restRotation[b], omitted);
			}

			omitted = sampledWeight - positionWeight[b];
			if (positionWeight[b] > 0f && omitted > 1e-4f)
			{
				position[b] += restPosition[b] * omitted;
				positionWeight[b] += omitted;
			}

			omitted = sampledWeight - scaleWeight[b];
			if (scaleWeight[b] > 0f && omitted > 1e-4f)
			{
				scale[b] += Vector3.One * omitted;
				scaleWeight[b] += omitted;
			}
		}
	}

	private static void Accumulate(ref Quaternion sum, ref float sumWeight, Quaternion q, float weight)
	{
		if (sumWeight <= 0f)
		{
			sum = q.Normalized();
			sumWeight = weight;
			return;
		}

		// Normalized spherical interpolation with hemisphere alignment, matching the guest's
		// `sub_82293278` quaternion blend across 2-leaf and 3-leaf locomotion trees.
		Quaternion baseQ = sum.Normalized();
		Quaternion unitQ = q.Normalized();
		Quaternion aligned = baseQ.Dot(unitQ) < 0f ? new Quaternion(-unitQ.X, -unitQ.Y, -unitQ.Z, -unitQ.W) : unitQ;
		float total = sumWeight + weight;
		float t = Mathf.Clamp(weight / total, 0f, 1f);
		sum = baseQ.Slerp(aligned, t);
		sumWeight = total;
	}

	/// <summary>The last pose written per bone, so an unchanged bone is not written again.</summary>
	private Transform3D[] _written = System.Array.Empty<Transform3D>();

	/// <summary>The rotation and translation each <see cref="_written"/> pose was built from.</summary>
	private Quaternion[] _writtenRotation = System.Array.Empty<Quaternion>();

	private Vector3[] _writtenPosition = System.Array.Empty<Vector3>();

	private bool _hasWritten;

	/// <summary>Bones actually written on the last pose; reported.</summary>
	public int LastMovedBones { get; private set; }

	/// <summary>Bone writes skipped because the pose was unchanged; reported.</summary>
	public static long SkippedBoneWrites;

	/// <summary>Bone writes actually made, and how many skeletons they touched. Against
	/// <see cref="SkippedBoneWrites"/> these say whether the frustum gate is doing anything in
	/// a given scene, and whether dirty skeletons are what `frameSetupCpuMs` is spending on.</summary>
	public static long BoneWrites;

	public static long SkeletonsWritten;

	/// <summary>How far short of a one-shot clip's end its playhead may rest: one sample under
	/// the last key, so the sample never lands on the wrap.</summary>
	private const float EndMargin = 1e-3f;

	/// <summary>
	/// The guest's transform playback delay for a replica: `sub_8239E9E0` stamps each received
	/// sample `arrival + flt_8209B650` (0.1 s) and the replica tick plays it then.
	/// </summary>
	private const double NetworkPlaybackDelayUsec = 100_000.0;

	private readonly Stack<List<HostBridge.GuestAnimLeaf>> _spareLeafLists = new();

	/// <summary>Built clips of this rig with their track coverage, for the debug channel.</summary>
	public List<Dictionary<string, object?>> DescribeClips()
	{
		var rows = new List<Dictionary<string, object?>>();
		foreach ((uint key, Built built) in _clips)
		{
			int found = 0;
			foreach (int t in built.RotationTrack)
			{
				if (t >= 0) ++found;
			}

			rows.Add(new Dictionary<string, object?>
			{
				["key"] = $"{key:X8}",
				["failed"] = built.Failed,
				["tracks"] = built.Failed ? 0 : built.Animation?.GetTrackCount() ?? -1,
				["shared"] = built.Animation is null,
				["bonesWithRotation"] = found,
				["bones"] = _skeleton.GetBoneCount(),
				["firstTrackPath"] = built.Animation is { } a && a.GetTrackCount() > 0 ? a.TrackGetPath(0).ToString() : null,
				["skeletonName"] = _skeletonName,
				["length"] = built.Length,
			});
		}

		return rows;
	}

	/// <summary>The rig's leaves as the guest states them, for the debug channel.</summary>
	public List<Dictionary<string, object?>> Describe(uint entity)
	{
		var rows = new List<Dictionary<string, object?>>();
		HostBridge.GetEntityAnimState(entity, _leaves, out uint flags);
		_keyOccurrences.Clear();
		foreach (HostBridge.GuestAnimLeaf leaf in _leaves)
		{
			ulong baseKey = PlayheadKey(leaf);
			int occ = _keyOccurrences.TryGetValue(baseKey, out int seen) ? seen : 0;
			_keyOccurrences[baseKey] = occ + 1;
			if (!_channels.TryGetValue(new ChannelKey(leaf.Uid, leaf.Key, occ), out Channel? ch))
			{
				float bestDiff = float.MaxValue;
				foreach ((ChannelKey ck, Channel cand) in _channels)
				{
					if (ck.Uid == leaf.Uid && ck.Clip == leaf.Key)
					{
						float diff = Mathf.Abs(cand.StatedTime - leaf.Time);
						if (diff < bestDiff)
						{
							bestDiff = diff;
							ch = cand;
						}
					}
				}
			}

			AnimClip? clip = Engine_AnimCatalog.Find(leaf.Key);
			rows.Add(new Dictionary<string, object?>
			{
				["clip"] = clip?.Name ?? $"{leaf.Key:X8}",
				["time"] = leaf.Time,
				["prev"] = leaf.PreviousTime,
				["weight"] = leaf.Weight,
				["loop"] = leaf.Loop,
				["additive"] = leaf.Additive,
				["priority"] = leaf.Priority,
				["uid"] = leaf.Uid,
				["playhead"] = ch?.Time,
				["hostWeight"] = ch?.Weight,
				["rate"] = ch?.Playhead.Rate,
				["error"] = ch?.Playhead.Error,
				["stamp"] = ch?.Playhead.Stamp,
				["target"] = ch?.TargetWeight,
				["overlay"] = leaf.Overlay,
				["mask"] = $"{leaf.Mask:X8}",
				["maskBytes"] = leaf.Mask != 0 ? Mask(leaf.Uid, leaf.Mask).Length : 0,
				["prioMask"] = $"{leaf.PriorityMask:X}",
				["track"] = leaf.Track,
				["blendIn"] = leaf.BlendIn,
				["blendOut"] = leaf.BlendOut,
				["driven"] = Driven,
				["lastFallback"] = LastFallback,
				["length"] = clip?.DurationSeconds,
			});
		}

		return rows;
	}

	private Built? Ensure(uint key, out bool pending)
	{
		pending = false;
		if (_clips.TryGetValue(key, out Built? built))
		{
			// The A/B lever turned off after a shared build: that build has no resource to read.
			if (ManagedClipSampling || built.Failed || built.Animation is not null)
			{
				return built.Failed ? null : built;
			}
		}

		if (ManagedClipSampling)
		{
			built = BuildShared(key, out pending);
			if (pending)
			{
				return null;
			}
		}
		else
		{
			built = BuildFromResource(key);
		}

		_clips[key] = built;
		return built.Failed ? null : built;
	}

	/// <summary>This rig's view of a shared clip: its bones pointed at the clip's tracks.</summary>
	/// <remarks>
	/// The same assignment <see cref="Engine_AnimBuilder.Build"/> + <c>FindTrack</c> made: a bone
	/// takes the FIRST clip track mapped to it, and only a bone with a parent takes translation.
	/// </remarks>
	private Built BuildShared(uint key, out bool pending)
	{
		pending = false;
		var built = new Built { KeysLifted = true };
		AnimClip? clip = Engine_AnimCatalog.Find(key);
		SharedClip? shared = clip is null ? null : SharedFor(clip, key, out pending);
		if (pending || clip is null || shared is null)
		{
			built.Failed = true;
			return built;
		}

		_boneCandidates ??= Engine_AnimBuilder.BoneCandidates(_skeleton);
		int[] map = Engine_AnimBuilder.MapTracks(clip, _skeleton, _boneCandidates);
		if (map.Length == 0)
		{
			built.Failed = true;
			return built;
		}

		int bones = _parents?.Length ?? _skeleton.GetBoneCount();
		built.Length = shared.Length;
		built.IsStatic = shared.IsStatic;
		built.RotationTrack = new int[bones];
		built.PositionTrack = new int[bones];
		built.RotationKeys = new Keys[bones];
		built.PositionKeys = new Keys[bones];
		bool hasSharedScales = shared.Scales is not null;
		built.ScaleTrack = hasSharedScales ? new int[bones] : System.Array.Empty<int>();
		built.ScaleKeys = hasSharedScales ? new Keys[bones] : System.Array.Empty<Keys>();
		System.Array.Fill(built.RotationTrack, -1);
		System.Array.Fill(built.PositionTrack, -1);
		if (hasSharedScales)
		{
			System.Array.Fill(built.ScaleTrack, -1);
		}
		bool mappedStatic = true;
		for (int track = 0; track < map.Length; ++track)
		{
			int b = map[track];
			if (b < 0 || b >= bones || built.RotationTrack[b] >= 0)
			{
				continue;
			}

			built.RotationTrack[b] = track;
			built.RotationKeys[b] = shared.Rotations[track];
			if (shared.Rotations[track].Animated)
			{
				mappedStatic = false;
			}

			int parent = _parents is not null && b < _parents.Length ? _parents[b] : _skeleton.GetBoneParent(b);
			if (parent >= 0)
			{
				built.PositionTrack[b] = track;
				built.PositionKeys[b] = shared.Positions[track];
				if (shared.Positions[track].Animated)
				{
					mappedStatic = false;
				}
				if (hasSharedScales && shared.Scales![track] is { Scales.Length: > 0 } scaleKeys)
				{
					built.ScaleTrack[b] = track;
					built.ScaleKeys[b] = scaleKeys;
					if (scaleKeys.Animated)
					{
						mappedStatic = false;
					}
				}
			}
		}

		built.IsStatic |= mappedStatic;
		return built;
	}

	/// <summary>
	/// `anim_collapse_constant_tracks` (default off): a decoded track whose keys are all exactly
	/// equal is kept as its first key alone. Read once, at the first clip decoded.
	/// </summary>
	/// <remarks>
	/// The decoder resamples every track at every frame, so a two-second clip of an 80-bone rig
	/// holds 60 keys per bone whether the bone moves or not: 28 bytes a key, a few hundred KB a
	/// clip, and up to <see cref="SharedClipCap"/> clips shared, all in gen2. Most bones keep
	/// their bind translation and many (fingers, face, held props) keep their rotation for the
	/// whole clip. A one-key track samples as that key; the full track interpolated between equal
	/// keys gave the same translation exactly and the same rotation to the last bit of a slerp.
	/// The clip's static flag still comes from the decoded key counts (<see cref="Keys.Animated"/>).
	/// </remarks>
	private static readonly bool CollapseConstantTracks = ReadCollapseConstantTracks();

	private static bool ReadCollapseConstantTracks()
	{
		try
		{
			return Refii.Core.Engine_RefiiConfig.Bool(
				Refii.Core.Engine_RefiiConfig.Read(out _), "anim_collapse_constant_tracks", true);
		}
		catch (System.Exception)
		{
			return true;
		}
	}

	private static bool Constant(Quaternion[] keys)
	{
		for (int k = 1; k < keys.Length; k++)
		{
			if (keys[k] != keys[0])
			{
				return false;
			}
		}

		return keys.Length > 1;
	}

	private static bool Constant(Vector3[] keys)
	{
		for (int k = 1; k < keys.Length; k++)
		{
			if (keys[k] != keys[0])
			{
				return false;
			}
		}

		return keys.Length > 1;
	}

	private static readonly HashSet<SharedKey> SharedPending = new();

	private static long _decodeBudgetFrame = -1L;

	private static long _decodeBudgetTicks;

	private static readonly long MaxSyncDecodeTicksPerFrame =
		(long)(0.00035 * System.Diagnostics.Stopwatch.Frequency);

	private static SharedClip? DecodeToSharedClip(AnimClip clip, Engine_AnimDecoder decoder)
	{
		Engine_AnimBuilder.DecodedKeys? decoded = Engine_AnimBuilder.DecodeKeys(clip, decoder);
		if (decoded is null)
		{
			return null;
		}

		int tracks = decoded.Times.Length;
		bool isStatic = true;
		bool collapse = CollapseConstantTracks;
		float[]? firstTime = null;
		var shared = new SharedClip
		{
			Length = decoded.Length,
			Rotations = new Keys[tracks],
			Positions = new Keys[tracks],
			LastTaken = System.Environment.TickCount64,
		};
		for (int i = 0; i < tracks; ++i)
		{
			float[] times = decoded.Times[i];
			bool animated = times.Length > 1;
			if (animated)
			{
				isStatic = false;
			}

			Quaternion[] rotations = decoded.Rotations[i];
			Vector3[] positions = decoded.Positions[i];
			if (collapse && animated && Constant(rotations))
			{
				shared.Rotations[i] = new Keys
				{
					Times = firstTime ??= new[] { times[0] }, Rotations = new[] { rotations[0] }, Animated = true,
				};
			}
			else
			{
				shared.Rotations[i] = new Keys { Times = times, Rotations = rotations, Animated = animated };
			}

			if (collapse && animated && Constant(positions))
			{
				shared.Positions[i] = new Keys
				{
					Times = firstTime ??= new[] { times[0] }, Positions = new[] { positions[0] }, Animated = true,
				};
			}
			else
			{
				shared.Positions[i] = new Keys { Times = times, Positions = positions, Animated = animated };
			}
		}

		if (decoded.Scales is not null)
		{
			var scaleKeys = new Keys[tracks];
			bool anyNonIdentityScale = false;
			for (int i = 0; i < tracks; ++i)
			{
				Vector3[] scales = decoded.Scales[i];
				if (scales.Length == 0)
				{
					continue;
				}
				float[] times = decoded.Times[i];
				bool animated = times.Length > 1;
				bool allOne = true;
				for (int k = 0; k < scales.Length; ++k)
				{
					if ((scales[k] - Vector3.One).LengthSquared() > 1e-10f)
					{
						allOne = false;
						break;
					}
				}
				if (allOne)
				{
					continue;
				}
				anyNonIdentityScale = true;
				if (collapse && animated && Constant(scales))
				{
					scaleKeys[i] = new Keys
					{
						Times = firstTime ??= new[] { times[0] }, Scales = new[] { scales[0] }, Animated = true,
					};
				}
				else
				{
					scaleKeys[i] = new Keys { Times = times, Scales = scales, Animated = animated };
				}
			}
			if (anyNonIdentityScale)
			{
				shared.Scales = scaleKeys;
			}
		}

		shared.IsStatic = isStatic;
		return shared;
	}

	/// <summary>
	/// Decides whether an uncached clip decode should be deferred onto a background worker.
	/// During live play, allows the first clip on a frame (<paramref name="decodeBudgetTicks"/> == 0)
	/// to decode synchronously so first transitions do not pop to guest pose, while deferring
	/// subsequent large clips once any decode budget has been spent.
	/// </summary>
	internal static bool ShouldDeferClipDecode(
		long decodeBudgetTicks,
		bool loadCoverActive,
		int trackCount,
		uint tocFrameCount) =>
		decodeBudgetTicks >= MaxSyncDecodeTicksPerFrame ||
		(!loadCoverActive &&
			decodeBudgetTicks > 0 &&
			(trackCount > 24 || tocFrameCount > 15u));

	private static SharedClip? SharedFor(AnimClip clip, uint key, out bool pending)
	{
		pending = false;
		var id = new SharedKey(Engine_AnimCatalog.ActiveDecoder, key);
		lock (SharedClips)
		{
			if (SharedClips.TryGetValue(id, out SharedClip? shared))
			{
				if (shared is not null)
				{
					shared.LastTaken = System.Environment.TickCount64;
				}

				return shared;
			}

			if (SharedPending.Contains(id))
			{
				pending = true;
				return null;
			}

			long frame = Refii.Entities.Engine_DrawnFrame.Frames;
			if (frame != _decodeBudgetFrame)
			{
				_decodeBudgetFrame = frame;
				_decodeBudgetTicks = 0;
			}

			if (ShouldDeferClipDecode(
				_decodeBudgetTicks,
				Refii.Core.Engine_ServerSyncs.LoadCoverActive,
				clip.TrackMap?.Count ?? 0,
				clip.TocFrameCount))
			{
				SharedPending.Add(id);
				pending = true;
				Refii.Core.Engine_SpikeNotes.Note(Refii.Core.Engine_SpikeNotes.Kind.ClipDecodeQueued);
				_ = System.Threading.Tasks.Task.Run(() =>
				{
					SharedClip? asyncShared = null;
					bool decoded = false;
					try
					{
						asyncShared = DecodeToSharedClip(clip, id.Decoder);
						decoded = true;
					}
					finally
					{
						lock (SharedClips)
						{
							if (decoded)
							{
								if (SharedClips.Count >= SharedClipCap)
								{
									TrimSharedClips();
								}

								SharedClips[id] = asyncShared;
							}
							SharedPending.Remove(id);
						}
					}
				});
				return null;
			}
		}

		long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
		SharedClip? builtShared = DecodeToSharedClip(clip, id.Decoder);
		long elapsed = System.Diagnostics.Stopwatch.GetTimestamp() - t0;

		Refii.Core.Engine_SpikeNotes.Note(Refii.Core.Engine_SpikeNotes.Kind.ClipDecode, elapsed);
		lock (SharedClips)
		{
			_decodeBudgetTicks += elapsed;
			if (SharedClips.Count >= SharedClipCap)
			{
				TrimSharedClips();
			}

			// A decode failure is the clip's, not the rig's: it is cached too.
			SharedClips[id] = builtShared;
			return builtShared;
		}
	}

	/// <summary>The per-rig resource path, kept for <see cref="ManagedClipSampling"/> = false.</summary>
	private Built BuildFromResource(uint key)
	{
		var built = new Built();
		AnimClip? clip = Engine_AnimCatalog.Find(key);
		Animation? animation = clip is null
			? null
			: Engine_AnimBuilder.Build(clip, Engine_AnimCatalog.ActiveDecoder, _skeleton, _skeletonName);
		if (animation is null)
		{
			built.Failed = true;
			return built;
		}

		int bones = _skeleton.GetBoneCount();
		built.Animation = animation;
		built.Length = (float)animation.Length;
		built.RotationTrack = new int[bones];
		built.PositionTrack = new int[bones];
		for (int b = 0; b < bones; ++b)
		{
			string path = $"{_skeletonName}:{_skeleton.GetBoneName(b)}";
			built.RotationTrack[b] = animation.FindTrack(path, Animation.TrackType.Rotation3D);
			built.PositionTrack[b] = animation.FindTrack(path, Animation.TrackType.Position3D);
		}

		LiftKeys(built);
		return built;
	}

	/// <summary>Drops the least recently taken half; rigs holding a dropped clip keep it.</summary>
	private static void TrimSharedClips()
	{
		var stamps = new List<long>(SharedClips.Count);
		foreach (SharedClip? c in SharedClips.Values)
		{
			stamps.Add(c?.LastTaken ?? 0);
		}

		stamps.Sort();
		long cut = stamps[stamps.Count / 2];
		var drop = new List<SharedKey>();
		foreach ((SharedKey k, SharedClip? c) in SharedClips)
		{
			if ((c?.LastTaken ?? 0) <= cut)
			{
				drop.Add(k);
			}
		}

		foreach (SharedKey k in drop)
		{
			SharedClips.Remove(k);
		}
	}

}
