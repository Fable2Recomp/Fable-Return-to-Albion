using System;
using System.Collections.Generic;
using Godot;
using Refii.Core;
using Refii.Host;
using Refii.Models;

namespace Refii.Entities;

/// <summary>
/// Builds a Godot <see cref="Skeleton3D"/> for a live character and drives it from the guest.
///
/// THE SKELETON IS THE MODEL'S, AND THE POSE IS MAPPED ONTO IT BY NAME.
///
/// That sentence is the whole class, and the earlier version got it backwards. It built the
/// skeleton from the GUEST's rest pose, which is the natural thing to do — the guest is the
/// simulation and states what exists — but a skinned mesh's BLENDINDICES do not address the
/// guest's rig. They address the bone table shipped inside the `.mdl`, and the two do not
/// agree: the child hero's model declares 143 bones while the guest's runtime rig has 161,
/// and a chicken declares 39 against the guest's 39 with only 11 of the parent links in
/// common. Same rig, different numbering. Binding by index attaches every vertex to the
/// wrong bone, and that does not present as an index problem — it presents as a character
/// exploding into a fan of triangles.
///
/// The only key the two sides share is the bone NAME, so the map is built from names and the
/// skeleton is built in the model's numbering. The mesh then binds correctly by construction,
/// and no cached, shared mesh resource has to be rewritten per entity.
///
/// TWO POSES, IN DIFFERENT SPACES. The model's rest is LOCAL: it is fed in as-is and Godot
/// composes it, which is also what Godot inverts to derive the skin's bind matrices. The
/// guest's live pose is usually already MODEL space, so it goes straight in with no parent
/// walk — except when it is not. The guest writes the array local and converts it in place,
/// and the component STATES which one you are holding. Measured in BWSSlums, only 12 of 138
/// characters read as model space at any instant, so the local branch is the common path and
/// not an edge case.
/// </summary>
public sealed partial class Engine_EntitySkeleton
{

	private readonly Skeleton3D _skeleton;

	/// <summary>The shadow skeleton holds the last pose this writer wrote to the body; false after a write it did not mirror.</summary>
	private bool _shadowSynced;

	/// <summary>The model's bone table — the numbering the skeleton and the mesh both use.</summary>
	private readonly Engine_MdlRig _rig;

	/// <summary>
	/// For each MODEL bone, the guest bone that drives it, or -1 for one the guest does not
	/// have.
	///
	/// This direction and not its inverse, because the pose is applied by walking the model's
	/// bones IN ORDER. <see cref="Skeleton3D.SetBoneGlobalPose"/> derives a bone's local pose
	/// from its parent's current one, so a child written before its parent is computed against
	/// a stale parent and drifts when the parent later moves. The model's table is ordered
	/// parent-before-child; the guest's is too, but the map between them is a permutation, so
	/// walking the guest's order would write the model's bones out of order.
	/// </summary>
	private readonly int[] _modelToGuest;

	/// <summary>How many of the guest's bones found a bone of the same name in the model.</summary>
	public int Mapped { get; }

	/// <summary>Bones the guest has that the model does not. Expected to be non-zero.</summary>
	public int GuestOnly { get; }

	/// <summary>
	/// Unmapped-bone findings already reported, so a model shared by a hundred placements
	/// states its miss once. A run total on purpose — clearing it per frame would restore
	/// exactly the flood it exists to stop.
	/// </summary>
	private static readonly System.Collections.Generic.HashSet<string> _reportedUnmapped = new();

	/// <summary>Rigs left in bind this frame because the guest offered no pose at all.</summary>
	public static int NoPose;

	/// <summary>
	/// Poses refused because the read could not be made coherent — the guest was rewriting the
	/// array while we copied it.
	///
	/// A RUN TOTAL, deliberately, and unlike its neighbours it is NOT reset per frame. Tearing
	/// is a rare event by nature: a per-frame count of it would read zero almost always and
	/// say nothing about whether the run had a problem. It sits with the other run totals in
	/// the facing report rather than among the per-frame counts.
	/// </summary>
	public static int TornPoses;

	/// <summary>
	/// Rigs left in bind because the live pose's bone count differs from the guest skeleton's.
	///
	/// If it is non-zero the rig is fine and the FEED is being refused, which is what a T-pose
	/// looks like from the inside.
	/// </summary>
	public static int CountMismatch;

	/// <summary>The last (live, expected) pair that disagreed, so the shape of the gap shows.</summary>
	public static (int Live, int Expected) LastMismatch;

	/// <summary>Rigs whose pose vector the animation system has not written yet.</summary>
	public static int NeverPosed;

	/// <summary>
	/// The largest departure from a unit scale any bone reported this frame, and the scale that
	/// produced it.
	///
	/// This exists to close a specific question rather than to watch a number. The composition
	/// used to carry <c>_scale[parent] * s</c> down the chain, which is only destructive if the
	/// lane is not 1 — and a previous pass measured every bone in a region at exactly 1, which
	/// would have made the bug invisible and the fix a coincidence. One line settles which of
	/// those it was, and a deviation near zero would mean the explosion is still unexplained.
	/// </summary>
	public static float WorstScaleDeviation;

	/// <summary>The scale behind <see cref="WorstScaleDeviation"/>, so its shape shows.</summary>
	public static Vector3 WorstScale = Vector3.One;

	/// <summary>
	/// Bones whose raw translation matches the model's LOCAL rest length — genuinely local data.
	/// </summary>
	public static int BonesLookingLocal;

	/// <summary>
	/// Bones whose raw translation matches the model's GLOBAL rest distance instead — data that
	/// is ALREADY MODEL SPACE while the component's flag claims otherwise.
	///
	/// This is the measurement that decides the whole local branch, and it exists because the
	/// arithmetic already points one way and pointing is not proving. A tongue segment's local
	/// offset is ~0.019 (measured across 919 models); its distance from the root is ~1.17. Those
	/// differ by sixty times, so a single comparison per bone separates them with no ambiguity
	/// and no threshold worth arguing about.
	///
	/// If this dominates, the flag at comp+0x14 is not telling us what we assumed — and it is
	/// the field the guest itself never reads.
	/// </summary>
	public static int BonesLookingModel;

	/// <summary>Rigs that took the local-composition branch this frame.</summary>
	public static int RigsLocalBranch;

	/// <summary>Rigs whose pose the component already declared model space.</summary>
	public static int RigsModelBranch;

	/// <summary>
	/// Zeroes the per-frame refusal counters. Called once per tick by whoever drives the rigs.
	///
	/// Without this they are run totals read as frame counts: after five thousand frames
	/// "countMismatch=545000" means a hundred and nine rigs were refused, not half a million.
	/// A counter with no reset answers a different question than the one its name asks.
	/// </summary>
	public static void BeginFrame()
	{
		NoPose = 0;
		CountMismatch = 0;
		NeverPosed = 0;
		WorstScaleDeviation = 0f;
		WorstScale = Vector3.One;
		BonesLookingLocal = 0;
		BonesLookingModel = 0;
		RigsLocalBranch = 0;
		RigsModelBranch = 0;
	}

	/// <summary>Scratch for composing a local pose, allocated once.</summary>
	private Transform3D[]? _composed;

	/// <summary>How many bones the GUEST's rig has, which is not the skeleton's count.</summary>
	private readonly int _guestBones;

	/// <summary>Read once — the environment does not change mid-run.</summary>
	private static bool? _bindOnly;

	/// <summary>Read once — see REFII_RIG_COMPOSE_LOCAL in <see cref="Follow"/>.</summary>
	private static bool? _composeLocal;

	private Engine_EntitySkeleton(
		Skeleton3D skeleton, Engine_MdlRig rig, int[] modelToGuest, int guestBones, int mapped)
	{
		_skeleton = skeleton;
		_rig = rig;
		_modelToGuest = modelToGuest;
		_hipBone = -2;  // the mapping changed: re-resolve the hip on next use
		_collapseProbeBone = -2;
		_collapseProbeRestY = 0f;
		_guestBones = guestBones;
		Mapped = mapped;
		GuestOnly = guestBones - mapped;

		// The rig's reach at rest: how far any bone sits from the root. A live pose is bounded
		// by it — no animation carries a bone past roughly twice the rig's own extent.
		float reach = 0f;
		for (int m = 0; m < skeleton.GetBoneCount(); ++m)
		{
			reach = Mathf.Max(reach, skeleton.GetBoneGlobalRest(m).Origin.Length());
		}

		_restReach = Mathf.Max(reach, 0.25f);

		// THE SKIN CARRIES THE BONE SCALE; THE SKELETON CARRIES NONE. The guest's skin matrix is
		// `[R * diag(s) | t]` per bone with s the bone's OWN scale (`sub_8222E2B8` ->
		// `sub_8222E1C0`), composed through the parents with rotation and translation only
		// (`sub_821F58D8`). A Godot bone pose inherits its parent's scale, and a pose written
		// as `inverse(parent) * child` to cancel that is decomposed by `SetBonePose` into
		// position, rotation and scale — the shear of `S_p⁻¹ R S_c` is dropped, and across a
		// rotated joint the parent's scale lands on the wrong axes of every descendant
		// (measured on the morphed hero: hands 16 cm and feet 12 cm from the guest's pose).
		// So the skeleton is posed with R and t alone, and the scale goes into the bind:
		// `pose * (diag(s) * bind⁻¹)` is exactly the guest's product.
		int count = skeleton.GetBoneCount();
		_inverseRest = new Transform3D[count];
		_skinScale = new Vector3[count];
		for (int m = 0; m < count; ++m)
		{
			_inverseRest[m] = skeleton.GetBoneGlobalRest(m).AffineInverse();
			_skinScale[m] = Vector3.One;
		}

		Skin = skeleton.CreateSkinFromRestTransforms();
	}

	/// <summary>
	/// The skin every mesh on this rig binds with — the model's inverse rests, each scaled by
	/// the bone's live scale (<see cref="SetBoneScales"/>). One resource, shared by the body,
	/// its shadow proxy and the cloth palette, so a scale lands on all of them at once.
	/// </summary>
	public Skin Skin { get; }

	private readonly Transform3D[] _inverseRest;

	private readonly Vector3[] _skinScale;

	/// <summary>Bind poses rewritten for a changed bone scale; run total.</summary>
	public static long SkinScaleWrites;

	/// <summary>
	/// The guest's own scale lane for model bone <paramref name="model"/> from the newest pose whose
	/// morph record is known (<see cref="FoldedRecord"/>), One before any. It is the clip's scale
	/// with the record already folded in, on both titles: Fable 2 `sub_821F2C78` runs
	/// `sub_822BF9B8` on the pose whenever comp6+152 is set (0x822bfb34 `vmulfp128`, stored to
	/// +0x20 at 0x822bfb3c) and Fable 3 `sub_8222AB68` does the same (0x8222ac80, stored at
	/// 0x8222ac88). A Fable 3 rig also scales bones of its own — 141 of 12,869 live bones, 3e-5
	/// (collapsed) to 4.5 — which only this lane carries.
	/// </summary>
	public Vector3 FoldedLane(int model) =>
		model >= 0 && model < _foldedLane.Length ? _foldedLane[model] : Vector3.One;

	/// <summary>
	/// The record <see cref="FoldedLane"/> was folded with: the guest's record read beside that pose
	/// and unchanged since the read before it, so the guest's fold in between used it. A lane taken
	/// beside a record that had just changed may carry the old one (the fold runs once a tick) and
	/// is not taken; one taken before the guest ever updated the pose carries none (One).
	/// </summary>
	public Vector3 FoldedRecord(int model) =>
		model >= 0 && model < _foldedRecord.Length ? _foldedRecord[model] : Vector3.One;

	/// <summary>Lanes <see cref="FoldedLane"/> took with their record; 0 before the first.</summary>
	public int FoldedCaptures { get; private set; }

	/// <summary>
	/// Validates a bone's scale lane before folding it into the skin's bind pose.
	/// Non-finite values fall back to <see cref="Vector3.One"/>; finite zero or near-zero scales
	/// (e.g. Fable 2's <c>(0,0,0)</c> and Fable 3's <c>3e-5</c> collapsed/hidden bones) are
	/// preserved so the skin matrix matches <c>sub_8222E1C0</c>'s <c>[R * diag(s) | t]</c>.
	/// </summary>
	internal static Vector3 SanitizeBoneScale(Vector3 scale) =>
		scale.IsFinite() ? scale : Vector3.One;

	/// <summary>
	/// Gives each model bone its own scale, in the bone's axes, by folding it into the skin's
	/// bind pose — never into the skeleton, which must stay scale-free (see the constructor).
	/// Indexed by model bone; a shorter span leaves the rest at their last value. Only binds
	/// whose scale moved are rewritten, so a settled rig costs a comparison per bone.
	/// </summary>
	public void SetBoneScales(ReadOnlySpan<Vector3> scales)
	{
		int bones = Math.Min(scales.Length, _inverseRest.Length);
		for (int m = 0; m < bones; ++m)
		{
			Vector3 s = SanitizeBoneScale(scales[m]);

			if (s.IsEqualApprox(_skinScale[m]))
			{
				continue;
			}

			_skinScale[m] = s;
			Skin.SetBindPose(m, new Transform3D(Basis.FromScale(s), Vector3.Zero) * _inverseRest[m]);
			++SkinScaleWrites;
		}
	}

	private readonly float _restReach;

	/// <summary><see cref="Refii.Animations.Engine_TitleRig.ReachIncludesGuestRest"/>, read at construction.</summary>
	private readonly bool _reachIncludesGuestRest = Refii.Core.Engine_TitleGame.Active.Rig.ReachIncludesGuestRest;

	/// <summary>Poses refused because a bone carried non-finite data, non-unit rotation, or overflow coordinates.</summary>
	public static int ImplausiblePoses;

	/// <summary>Safety ceiling on raw bone coordinates matching <c>MaxFxReach</c> (no 4 m bone reach cap).</summary>
	public const float MaxBoneCoordinate = 10_000f;

	/// <summary>True while a host-driven disarticulated/crumble simulation owns this rig's bones.</summary>
	public bool IsDisarticulated { get; set; }

	/// <summary>
	/// True when the bound mesh carries separable single-bone rigid geometry (such as Fable 2's
	/// <c>Skeleton_Base.mdl</c>) rather than smooth multi-bone skinning.
	/// </summary>
	public bool IsRigidPieceMesh { get; set; }

	private int _spreadAnchorGuest = -2;

	private System.Func<int, bool>? _isPosedPredicate;

	/// <summary>Cached predicate matching <see cref="IsPosed"/> for zero-allocation attachment queries.</summary>
	public System.Func<int, bool> IsPosedPredicate => _isPosedPredicate ??= IsPosed;

	/// <summary>Model parent indices for every bone in this rig.</summary>
	public int[] Parents => _rig.Parents;

	/// <summary>
	/// Copies each bone's model-space global rest transform into <paramref name="destination"/>.
	/// </summary>
	public void CopyRestGlobals(System.Span<Transform3D> destination)
	{
		int count = System.Math.Min(_rig.BoneCount, destination.Length);
		for (int m = 0; m < count; ++m)
		{
			destination[m] = _skeleton.GetBoneGlobalRest(m);
		}
	}

	private static int _refusalsLogged;

	/// <summary>
	/// Rig names already reported as stuck. A flat cap on the LINE COUNT was spent entirely by
	/// the cooking pots and cupboards — which are genuinely static and genuinely uninteresting
	/// — while the creature that prompted the search never got a line. One line per rig NAME
	/// reports each distinct offender once and cannot be crowded out by a common prop.
	/// </summary>
	private static readonly HashSet<string> _stuckLogged = new();

	private static int _jumpsLogged;

	private int _localReads;

	/// <summary>Consecutive local reads after which a rig counts as stuck local (reported).</summary>
	private const int LocalStuckFrames = 300;

	/// <summary>Rigs that read local for LocalStuckFrames in a row — props, in practice.</summary>
	public static int LocalStuckRigs;

	/// <summary>Poses whose flag said local while the data was model space — applied.</summary>
	public static int FlagLocalDataModel;

	/// <summary>Poses held because the array was half converted (a split in guest order).</summary>
	public static int MixedPosesHeld;

	/// <summary>Bones that moved more than 1.5 m between two accepted poses.</summary>
	public static int PoseJumps;

	/// <summary>Accepted poses that differed from the rig's previous one, and all applies —
	/// their ratio is how often the guest's animation actually moves per sample.</summary>
	public static int PoseChanges;

	public static int PoseApplies;

	private int _myChanges;

	private int _myApplies;

	private Vector3[]? _lastTranslation;

	private Quaternion[]? _lastRotation;

	private bool _lastTranslationValid;

	/// <summary>This rig's own change ratio, for the per-rig report.</summary>
	public (int Changes, int Applies) ChangeCounts => (_myChanges, _myApplies);

	/// <summary>True once at least one valid guest pose has been accepted into the pose ring.</summary>
	public bool HasAppliedPose => _poses.Count > 0;

	/// <summary>
	/// Returns true when a bone's translation or rotation moved between two pose samples.
	/// Uses hemisphere-aware component difference on the quaternion rather than raw
	/// <c>curRot.Dot(prevRot)</c>, because slightly unnormalized guest quaternions
	/// (<c>|q|² != 1</c>) satisfy <c>|q · q| &lt; 1 - 1e-6</c> even when <c>curRot == prevRot</c>
	/// bit-for-bit, which previously forced stationary props to re-pose on 100% of frames.
	/// </summary>
	public static bool HasBonePoseChanged(Vector3 prevPos, Vector3 curPos, Quaternion prevRot, Quaternion curRot)
	{
		if (curPos.DistanceSquaredTo(prevPos) > 1e-8f)
		{
			return true;
		}

		float dot = prevRot.Dot(curRot);
		float lenSq = prevRot.LengthSquared() * curRot.LengthSquared();
		return lenSq > 1e-12f && (dot * dot) < (1f - 1e-6f) * lenSq;
	}

	/// <summary>Consecutive local reads held right now.</summary>
	public int LocalReads => _localReads;

	/// <summary>Called when a frame skips this rig (off camera): the next accepted pose is a
	/// fresh baseline, not a jump, and the blend restarts from it.</summary>
	public void ForgetLastPose()
	{
		_lastTranslationValid = false;
		_poses.Clear();

		// The skeleton is about to be written by something else — the clip animator — so what
		// this rig last wrote is no longer what the bones hold, nor what the shadow holds.
		_wroteSettled = false;
		_shadowSynced = false;
	}

	/// <summary>
	/// Maximum allowed distance from the posed hip/root anchor to any non-root bone on a
	/// smooth-skinned (non-disarticulated) character rig so detached Havok ragdoll bones can never
	/// stretch a smooth mesh into multi-meter "string cheese".
	/// </summary>
	public static float SmoothBoneSpreadLimit(float restReach) =>
		Mathf.Max(restReach * 2.5f, 3.5f);

	/// <summary>Each model bone's parent as a GUEST index, −1 for a root or an unmapped parent.</summary>
	private int[]? _voteParents;

	private int[] VoteParents()
	{
		var parents = new int[_modelToGuest.Length];
		for (int m = 0; m < parents.Length; ++m)
		{
			int parent = _skeleton.GetBoneParent(m);
			parents[m] = parent >= 0 && parent < _modelToGuest.Length ? _modelToGuest[parent] : -1;
		}

		return parents;
	}

	/// <summary>The node to parent a skinned mesh under.</summary>
	public Skeleton3D Node => _skeleton;

	private bool _bonesOutReported;

	private int _bonesOutTicks;

	/// <summary>How many bones the rig has, in the model's numbering.</summary>
	public int BoneCount => _rig.BoneCount;

	/// <summary>How many bones the guest's own rig has.</summary>
	public int GuestBoneCount => _guestBones;

	/// <summary>
	/// True when the guest drives this MODEL bone. False means it holds its bind transform for
	/// ever while its parent moves, which tears any geometry weighted to it.
	/// </summary>
	public bool IsPosed(int modelBone) =>
		modelBone >= 0 && modelBone < _modelToGuest.Length && _modelToGuest[modelBone] >= 0;

	/// <summary>The guest's bone index for each model bone, -1 where the model bone has none.</summary>
	public int[] ModelToGuest => _modelToGuest;

	/// <summary>This rig's model bone with that name, matched the way the skeleton was built.</summary>
	public bool TryBone(string name, out int bone)
	{
		for (int m = 0; m < _rig.BoneCount; ++m)
		{
			if (string.Equals(_rig.Names[m], name, System.StringComparison.OrdinalIgnoreCase))
			{
				bone = m;
				return true;
			}
		}

		bone = -1;
		return false;
	}

	/// <summary>The rig's bone for a role, as the title names it (<see cref="Refii.Animations.Engine_TitleRig"/>).</summary>
	public bool TryBone(Refii.Animations.Engine_TitleRig.RigRole role, out int bone)
	{
		bone = Refii.Core.Engine_TitleGame.Active.Rig.Bone(_rig.Names, role);
		return bone >= 0;
	}

	/// <summary>The rig's bone names, in model order.</summary>
	public IReadOnlyList<string> BoneNames => _rig.Names;

	/// <summary>The model's name for a bone, for diagnostics that have to be actionable.</summary>
	public string BoneName(int modelBone) =>
		modelBone >= 0 && modelBone < _rig.BoneCount ? _rig.Names[modelBone] : "<out of range>";

	/// <summary>The hip bone's model index: -2 unresolved, -1 this rig has none.</summary>
	/// <remarks>
	/// Resolved once, not per frame; invalidated wherever <see cref="_modelToGuest"/> is rebuilt
	/// (a re-rig on a mesh change).
	/// </remarks>
	private int _hipBone = -2;

	private int _collapseProbeBone = -2;

	private float _collapseProbeRestY;

	/// <summary>
	/// Returns true when the rig's upper-body probe bone (Head, else Chest, else Hip) has dropped
	/// well below its standing rest height, confirming a dead body actually collapsed rather than
	/// freezing upright. Lazily resolved once on first call; never called on living entities.
	/// </summary>
	public bool IsPoseCollapsed()
	{
		if (_collapseProbeBone == -2)
		{
			_collapseProbeBone = -1;
			_collapseProbeRestY = 0f;
			ResolveCollapseProbe(Refii.Animations.Engine_TitleRig.RigRole.Head);
			if (_collapseProbeBone < 0) ResolveCollapseProbe(Refii.Animations.Engine_TitleRig.RigRole.Chest);
			if (_collapseProbeBone < 0) ResolveCollapseProbe(Refii.Animations.Engine_TitleRig.RigRole.Hip);
		}

		if (_collapseProbeBone < 0)
		{
			return false;
		}

		float posedY = _skeleton.GetBoneGlobalPose(_collapseProbeBone).Origin.Y;
		return Engine_CorpsePolicy.IsPoseCollapsed(_collapseProbeRestY, posedY);
	}

	private void ResolveCollapseProbe(Refii.Animations.Engine_TitleRig.RigRole role)
	{
		if (TryBone(role, out int bone) &&
			bone >= 0 &&
			bone < _modelToGuest.Length &&
			_modelToGuest[bone] >= 0)
		{
			float restY = _skeleton.GetBoneGlobalRest(bone).Origin.Y;
			if (float.IsFinite(restY) && restY >= Engine_CorpsePolicy.MinCollapseProbeRestHeight)
			{
				_collapseProbeBone = bone;
				_collapseProbeRestY = restY;
			}
		}
	}

	/// <summary>Stable native skeleton pointer+count key from <see cref="HostBridge.GetEntitySkeletonKey"/>.</summary>
	public ulong SkeletonKey { get; private init; }

	/// <summary>Guest skeleton bone parent indices cached alongside bone names.</summary>
	public int[]? GuestParents { get; private init; }

	/// <summary>
	/// Per-model-bone local reference pose used by <see cref="Refii.Animations.Engine_ClipAnimator"/>
	/// for bones lacking a track in the active clip. Uses the guest runtime skeleton's rest pose
	/// (<c>skel+0x90</c>, matching Xbox 360 <c>sub_822351B0</c>) for parent-aligned mapped bones,
	/// while keeping <see cref="Skeleton3D.SetBoneRest"/> strictly in <c>.mdl</c> bind space for skinning.
	/// </summary>
	public Quaternion[]? ClipRestRotation { get; private init; }

	/// <inheritdoc cref="ClipRestRotation"/>
	public Vector3[]? ClipRestPosition { get; private init; }

	private readonly record struct CachedSkeletonTopology(
		string[] GuestNames, int[]? GuestParents, HostBridge.BonePose? GuestRest);

	private static readonly Dictionary<ulong, CachedSkeletonTopology> TopologyCache = new();

	private static readonly HashSet<ulong> RegisteredFacialSkeletonKeys = new();

	private static readonly HashSet<string> ReportedTreeFallbacks = new();

	private static readonly bool RigDiagnosticsEnabled =
		string.Equals(System.Environment.GetEnvironmentVariable("REFII_RIG_DIAGNOSTICS"), "1", StringComparison.Ordinal);

	internal static int TopologyCacheCount => TopologyCache.Count;

	/// <summary>Drops all cached CSkeleton topologies and facial registrations at region teardown.</summary>
	public static void ClearTopologyCache()
	{
		TopologyCache.Clear();
		RegisteredFacialSkeletonKeys.Clear();
		ReportedTreeFallbacks.Clear();
	}

	/// <summary>Records a unique facial <paramref name="skeletonKey"/> once per region.</summary>
	public static bool TryMarkFacialSkeletonRegistered(ulong skeletonKey) =>
		skeletonKey != 0ul && RegisteredFacialSkeletonKeys.Add(skeletonKey);

	/// <summary>
	/// Runtime rest pose (<c>skel+0x90</c>) is cached once per unique <c>skeletonKey</c> in
	/// <see cref="TopologyCache"/> for both Fable 2 and Fable 3 so <c>Engine_ClipAnimator</c>
	/// matches Xbox 360 <c>sub_822351B0</c> on unkeyed clip bones (e.g. sheath dummies).
	/// </summary>
	internal static bool ShouldReadRestPose(bool reachIncludesGuestRest, bool diagnosticsEnabled) => true;

	/// <summary>
	/// Pushes the guest's current pose into the skeleton. Cheap enough to call every frame —
	/// it is one memory read and one transform per bone.
	/// </summary>
	/// <summary>Guest-pose READ time this frame, in milliseconds; reset by the caller.</summary>
	/// <remarks>
	/// Split from the write because they are different costs with different fixes: the read is
	/// one P/Invoke over a bone array, the write is a binding call per bone into Godot. Which
	/// half dominates decides whether the answer is fewer reads or fewer writes.
	/// </remarks>
	public static double ReadMs;

	/// <summary>Bone WRITE time this frame, in milliseconds; reset by the caller.</summary>
	public static double WriteMs;

	private ulong _blendedFrame = ulong.MaxValue;

	public void Follow(uint entity) => Follow(entity, write: true);

	private bool _hasNonUnitStatedLanes;

	internal bool HasNonUnitStatedLanes => _hasNonUnitStatedLanes;

	private Vector3[] _foldedLane = System.Array.Empty<Vector3>();

	private Vector3[] _foldedRecord = System.Array.Empty<Vector3>();

	/// <summary>The record as last read, per model bone in the lane's axes.</summary>
	private Vector3[] _recordRead = System.Array.Empty<Vector3>();

	private Vector3[] _recordByGuest = System.Array.Empty<Vector3>();

	/// <summary>Lanes moved beside a record that had just changed: read again on the next pose.</summary>
	private bool _foldPending;

	/// <summary>
	/// Stamped poses held: enough that a draw point a tick and a half behind the newest still
	/// finds its pair (two poses a tick, plus the playhead's floor of one tick).
	/// </summary>
	private const int PoseSlots = 6;

	/// <summary>One more buffer than slots, so a new pose never overwrites one still in use.</summary>
	private const int PoseBuffers = PoseSlots + 1;

	private Transform3D[]?[]? _buffers;

	private readonly int[] _bufferVersion = new int[PoseBuffers];

	private readonly Engine_StampRing _poses = new(PoseSlots);

	private readonly int[] _slotBuffer = new int[PoseSlots];

	/// <summary>A buffer no slot that survives the next push refers to.</summary>
	private int FreeBuffer()
	{
		_buffers ??= new Transform3D[]?[PoseBuffers];

		// The oldest slot is evicted by the push when the ring is full, so its buffer is free.
		int surviving = System.Math.Min(_poses.Count, PoseSlots - 1);
		for (int b = 0; b < PoseBuffers; ++b)
		{
			bool used = false;
			for (int back = 0; back < surviving; ++back)
			{
				if (_slotBuffer[_poses.Slot(back)] == b)
				{
					used = true;
					break;
				}
			}

			if (!used)
			{
				return b;
			}
		}

		return 0;
	}

	/// <summary>Each model bone's own scale from the newest pose, in the mesh's axes.</summary>
	private Vector3[] _newestScale = System.Array.Empty<Vector3>();

	private Transform3D[]? _globals;

	/// <summary>Returns whether shadow pose sync is satisfied after a live skeleton write.</summary>
	internal static bool ResolveShadowSyncedAfterWrite(bool wroteShadowNow, bool hasShadowProxy) =>
		wroteShadowNow || !hasShadowProxy;

	/// <summary>
	/// Captures every live bone's current world-space position and orientation keyed by bone name so
	/// a replacement crumbled/disarticulated skeleton can seed cleanly from the live pose.
	/// </summary>
	public void CaptureWorldBones(
		Transform3D entityWorld,
		System.Collections.Generic.Dictionary<string, (Vector3 Pos, Quaternion Rot)> destination)
	{
		destination.Clear();
		for (int m = 0; m < _rig.BoneCount; ++m)
		{
			Transform3D world = entityWorld * _skeleton.GetBoneGlobalPose(m);
			if (world.Origin.IsFinite())
			{
				destination[_rig.Names[m]] = (world.Origin, world.Basis.Orthonormalized().GetRotationQuaternion());
			}
		}
	}

	/// <summary>Where the pose blend's alpha lands: pinned to either end, or genuinely between.</summary>
	/// <remarks>
	/// Split three ways rather than averaged: an alpha alternating between the ends averages to a
	/// healthy-looking mid-range value.
	/// </remarks>
	public static long AlphaAtZero;

	public static long AlphaBetween;

	public static long AlphaAtOne;

	/// <summary>Rigs blended on the guest's sub-step alpha, and rigs holding a stale pair.</summary>
	public static long BlendedPoses;

	public static long HeldPoses;

	/// <summary>
	/// The last alphas any rig blended at, with the interval they were measured over — the
	/// per-frame sequence, not a histogram.
	/// </summary>
	/// <remarks>
	/// The sequence shows what the histogram cannot: smooth motion is a rising ramp that resets
	/// once per pose; a vibration is alpha moving backwards between consecutive frames.
	/// </remarks>
	private static readonly (ulong Usec, float Alpha, double Span)[] AlphaRing = new (ulong, float, double)[256];

	private static int _alphaAt;

	/// <summary>Records at most one sample per millisecond (in effect the first of each frame), so
	/// the 256-entry ring spans many frames rather than many subjects in one.</summary>
	private static void NoteAlpha(float alpha, double span)
	{
		ulong now = Godot.Time.GetTicksUsec();
		if (now - _lastNotedUsec < 1000UL)
		{
			return;
		}

		_lastNotedUsec = now;
		int at = System.Threading.Interlocked.Increment(ref _alphaAt);
		AlphaRing[(at & 255)] = (now, alpha, span);
	}

	private static ulong _lastNotedUsec;

	/// <summary>The alpha sequence as written, oldest first; for the debug channel.</summary>
	public static System.Collections.Generic.List<System.Collections.Generic.Dictionary<string, object?>> AlphaTrace()
	{
		var rows = new System.Collections.Generic.List<System.Collections.Generic.Dictionary<string, object?>>();
		int at = _alphaAt;
		for (int back = 255; back >= 0; --back)
		{
			(ulong usec, float alpha, double span) = AlphaRing[((at - back) & 255)];
			if (usec == 0UL)
			{
				continue;
			}

			rows.Add(new System.Collections.Generic.Dictionary<string, object?>
			{
				["usec"] = usec,
				["alpha"] = alpha,
				["span"] = span,
			});
		}

		return rows;
	}

	/// <summary>Ticks of silence past which two accepted poses are not one segment.</summary>
	private const uint StaleSpanTicks = 4u;

	/// <summary>The pose buffer, and its fill, the skeleton currently holds.</summary>
	private int _wroteBuffer = -1;

	private int _wroteVersion;

	/// <summary>Whether that write was the finished pose rather than a step toward it.</summary>
	private bool _wroteSettled;

	/// <summary>
	/// True when this skeleton's newest raw pose has already been written and mirrored to its
	/// shadow skeleton (or when no valid pose samples exist to blend), so between-walk frames
	/// do not need to re-run <see cref="Reblend"/>.
	/// </summary>
	public bool IsSettled =>
		_poses.Count == 0 ||
		(_wroteSettled && _wroteBuffer == _slotBuffer[_poses.Slot(0)] &&
		 _wroteVersion == _bufferVersion[_wroteBuffer] && _shadowSynced);

	/// <summary>Writes skipped because the skeleton already held the result.</summary>
	public static long WritesSkipped;

	/// <summary>Which of those inverses have been computed this frame.</summary>
	private bool[]? _inverted;

	/// <summary>
	/// How far the guest's own bind sits from the model file's, for the worst bone of THIS rig.
	///
	/// Per instance, not static: a run total answers a different question than the one the name
	/// asks, and the previous version reported one shared figure against every character.
	/// </summary>
	public float BindGap { get; init; }

	/// <summary>Which bone disagreed most, because a number alone is not actionable.</summary>
	public string BindGapBone { get; init; } = string.Empty;

	/// <summary>How far any bone of the GUEST's rest sits from its root, composed as its live pose is.</summary>
	public float GuestRestReach { get; init; }

	/// <summary>The mesh's own map applied to a vector: <c>(x, y, z) -&gt; (x, z, -y)</c>.</summary>
	internal static Vector3 Swizzle(Vector3 guest) => new(guest.X, guest.Z, -guest.Y);

	/// <summary>
	/// One bone's rotation, mapped into the mesh's space.
	///
	/// Same conjugation <see cref="ToGodot"/> performs — a quaternion under a change of basis
	/// is <c>M R M^-1</c>, not a component swizzle — but returned as a quaternion so the
	/// parent walk can compose rotations the way the guest does, with a quaternion PRODUCT,
	/// rather than by multiplying bases that carry scale.
	/// </summary>
	internal static Quaternion GuestRotation(Quaternion rotation)
	{
		float lengthSquared = rotation.LengthSquared();
		Basis basis = float.IsFinite(lengthSquared) && lengthSquared > 1e-8f
			? new Basis(rotation.Normalized())
			: Basis.Identity;

		return (MeshMap * basis * MeshMapInverse).GetRotationQuaternion();
	}

	/// <summary>
	/// For the debug channel: per model bone whose name contains <paramref name="filter"/>, the
	/// local rotation drawn, the `.mdl` rest, the guest's reference pose (skeleton+0x90, the pose
	/// `sub_822351B0` copies at 0x822355C4 for a bone its clip lacks) and the guest's live pose made
	/// local, each as degrees from the drawn rotation.
	/// </summary>
	public List<string> DescribeLocalSources(uint entity, string filter)
	{
		var rows = new List<string>();
		HostBridge.BonePose? reference = HostBridge.GetEntityRestPose(entity);
		Quaternion[]? referenceLocal = null;
		if (reference is { } rest)
		{
			referenceLocal = new Quaternion[rest.BoneCount];
			for (int g = 0; g < rest.BoneCount; ++g)
			{
				referenceLocal[g] = GuestRotation(rest.Rotation(g));
			}
		}

		HostBridge.BonePose? live = HostBridge.GetEntityPose(entity);
		Quaternion[]? liveLocal = null;
		if (live is { Torn: false } pose)
		{
			liveLocal = new Quaternion[pose.BoneCount];
			for (int g = 0; g < pose.BoneCount; ++g)
			{
				Quaternion own = GuestRotation(pose.Rotation(g));
				int parent = pose.Parents[g];
				liveLocal[g] = pose.IsModelSpace && parent >= 0 && parent < pose.BoneCount
					? GuestRotation(pose.Rotation(parent)).Inverse() * own
					: own;
			}
		}

		static string Degrees(Quaternion a, Quaternion b) =>
			$"{Mathf.RadToDeg(a.Normalized().AngleTo(b.Normalized())):0.0}";

		for (int m = 0; m < _skeleton.GetBoneCount(); ++m)
		{
			string name = _skeleton.GetBoneName(m);
			if (filter.Length != 0 && !name.Contains(filter, StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}

			Quaternion drawn = _skeleton.GetBonePoseRotation(m);
			Quaternion mdl = _skeleton.GetBoneRest(m).Basis.GetRotationQuaternion();
			int g = _modelToGuest[m];
			string fromReference = referenceLocal is not null && g >= 0 && g < referenceLocal.Length
				? Degrees(drawn, referenceLocal[g]) : "-";
			string fromLive = liveLocal is not null && g >= 0 && g < liveLocal.Length
				? Degrees(drawn, liveLocal[g]) : "-";
			string referenceToLive = referenceLocal is not null && liveLocal is not null && g >= 0 &&
				g < referenceLocal.Length && g < liveLocal.Length
				? Degrees(referenceLocal[g], liveLocal[g]) : "-";
			string mdlToLive = liveLocal is not null && g >= 0 && g < liveLocal.Length
				? Degrees(mdl, liveLocal[g]) : "-";
			rows.Add($"{m} '{name}' guest={g} drawn~mdl={Degrees(drawn, mdl)} drawn~ref={fromReference} " +
				$"drawn~live={fromLive} ref~live={referenceToLive} mdl~live={mdlToLive}");
		}

		return rows;
	}

	private Quaternion[]? _rotation;

	private Vector3[]? _translation;

	private Vector3[]? _scale;

	/// <summary>
	/// <c>ConvertZUpToYUp</c> as a basis — columns are the images of the guest's axes.
	///
	/// Determinant +1, so it is a rotation and does not flip the winding of a skinned mesh.
	/// </summary>
	private static readonly Basis MeshMap = new(
		new Vector3(1f, 0f, 0f),
		new Vector3(0f, 0f, -1f),
		new Vector3(0f, 1f, 0f));

	/// <summary>
	/// The inverse of <see cref="MeshMap"/>: <c>(x, y, z) -&gt; (x, -z, y)</c>.
	///
	/// Spelled out rather than computed, and spelled out rather than reusing MeshMap — an
	/// earlier version assumed the map was its own inverse, which the world's map is and this
	/// one is not.
	/// </summary>
	private static readonly Basis MeshMapInverse = new(
		new Vector3(1f, 0f, 0f),
		new Vector3(0f, 0f, 1f),
		new Vector3(0f, -1f, 0f));

}
