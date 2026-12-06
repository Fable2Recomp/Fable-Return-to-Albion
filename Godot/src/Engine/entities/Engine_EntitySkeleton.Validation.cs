using System;
using System.Collections.Generic;
using Godot;
using Refii.Core;
using Refii.Host;
using Refii.Models;

namespace Refii.Entities;

public sealed partial class Engine_EntitySkeleton
{

	/// <summary>
	/// Asks the DATA what space it is in, by comparing each bone's raw translation length
	/// against the two rest lengths it could plausibly be.
	///
	/// Length is invariant under the basis map, so no swizzle is needed and the comparison is
	/// exact. The two candidates are sixty times apart for a deep bone of a STANDING body. A
	/// body folded onto its own origin — a dog digging or lying down — brings them together, so
	/// this is a counter for the rig line and gates nothing; <see cref="LocalVotes"/> decides,
	/// on bone length.
	/// </summary>
	private void Classify(in HostBridge.BonePose pose)
	{
		for (int m = 0; m < _modelToGuest.Length; ++m)
		{
			int g = _modelToGuest[m];
			if (g < 0)
			{
				continue;
			}

			float raw = pose.Translation(g).Length();
			float local = _rig.Translation(m).Length();
			float global = _skeleton.GetBoneGlobalRest(m).Origin.Length();

			// Only bones where the two answers actually differ can testify. Near the root they
			// coincide, and counting those would dilute the result toward whichever is nearer
			// by luck.
			if (Mathf.Abs(global - local) < 0.05f)
			{
				continue;
			}

			if (Mathf.Abs(raw - local) <= Mathf.Abs(raw - global))
			{
				++BonesLookingLocal;
			}
			else
			{
				++BonesLookingModel;
			}
		}
	}

	/// <summary>
	/// Validates a single bone transform against corruption/overflow faults without enforcing an
	/// arbitrary 4 m rest-reach cap so crumbled and ragdolled skeletons scatter freely.
	/// </summary>
	public static bool IsPlausibleBone(
		Vector3 translation, Quaternion rotation, Vector3 scale, out string? reason)
	{
		if (!translation.IsFinite() || !rotation.IsFinite() || !scale.IsFinite())
		{
			reason = "not finite";
			return false;
		}

		if (translation.Length() > MaxBoneCoordinate)
		{
			reason = "beyond world ceiling";
			return false;
		}

		if (rotation.LengthSquared() is < 0.5f or > 2f)
		{
			reason = "rotation not unit";
			return false;
		}

		reason = null;
		return true;
	}

	/// <summary>Poses held because the array still read local (see LocalVotes).</summary>
	public static int LocalPosesHeld;

	/// <summary>
	/// Checks whether one non-root bone translation on a smooth-skinned rig sits within the
	/// coherent spread bound around its posed hip/root anchor.
	/// </summary>
	public static bool IsSmoothBoneSpreadPlausible(
		Vector3 boneTranslation,
		Vector3 anchorTranslation,
		float restReach,
		out float spread)
	{
		float limit = SmoothBoneSpreadLimit(restReach);
		float distSq = boneTranslation.DistanceSquaredTo(anchorTranslation);
		if (distSq <= limit * limit)
		{
			spread = 0f;
			return true;
		}

		spread = Mathf.Sqrt(distSq);
		return false;
	}

	/// <summary>
	/// Pure-C# coherence check for a smooth-skinned pose: verifies every non-root bone lies within
	/// <see cref="SmoothBoneSpreadLimit"/> of the posed anchor bone while permitting arbitrary
	/// root-motion offsets away from the model origin.
	/// </summary>
	public static bool IsSmoothPoseCoherent(
		ReadOnlySpan<Vector3> boneTranslations,
		ReadOnlySpan<int> parents,
		int anchorIndex,
		float restReach,
		out int offendingBone,
		out float offendingSpread)
	{
		offendingBone = -1;
		offendingSpread = 0f;
		if ((uint)anchorIndex >= (uint)boneTranslations.Length)
		{
			return true;
		}

		Vector3 anchor = boneTranslations[anchorIndex];
		if (!anchor.IsFinite())
		{
			offendingBone = anchorIndex;
			offendingSpread = float.PositiveInfinity;
			return false;
		}

		for (int i = 0; i < boneTranslations.Length; ++i)
		{
			if (i == anchorIndex || (i < parents.Length && parents[i] < 0))
			{
				continue;
			}

			Vector3 t = boneTranslations[i];
			if (!t.IsFinite())
			{
				offendingBone = i;
				offendingSpread = float.PositiveInfinity;
				return false;
			}

			if (!IsSmoothBoneSpreadPlausible(t, anchor, restReach, out float spread))
			{
				offendingBone = i;
				offendingSpread = spread;
				return false;
			}
		}

		return true;
	}

	private int ResolveSpreadAnchorGuest()
	{
		if (_spreadAnchorGuest != -2)
		{
			return _spreadAnchorGuest;
		}

		int anchor = -1;
		for (int m = 0; m < _modelToGuest.Length; ++m)
		{
			int g = _modelToGuest[m];
			if (g >= 0 && _rig.Parents[m] >= 0 && _rig.Names[m].Contains("Hip", StringComparison.OrdinalIgnoreCase))
			{
				anchor = g;
				break;
			}
		}

		if (anchor < 0 && TryBone(Refii.Animations.Engine_TitleRig.RigRole.Hip, out int hip) &&
			hip < _modelToGuest.Length && _modelToGuest[hip] >= 0 && _rig.Parents[hip] >= 0)
		{
			anchor = _modelToGuest[hip];
		}

		if (anchor < 0)
		{
			for (int m = 0; m < _modelToGuest.Length; ++m)
			{
				if (_modelToGuest[m] >= 0 && _rig.Parents[m] >= 0)
				{
					anchor = _modelToGuest[m];
					break;
				}
			}
		}

		_spreadAnchorGuest = anchor;
		return anchor;
	}

	/// <summary>
	/// Whether a pose could be this rig's. The double-read tear detector in the bridge catches
	/// a write that lands BETWEEN its two copies; garbage that reads identically twice is what
	/// this catches: a non-finite lane, a non-unit rotation, overflow coordinates beyond
	/// <see cref="MaxBoneCoordinate"/>, or (on smooth-skinned rigs) bones scattered far past the
	/// rig's coherent rest reach.
	/// </summary>
	private bool Plausible(in HostBridge.BonePose pose)
	{
		bool enforceSmoothSpread = !IsDisarticulated && !IsRigidPieceMesh;
		int anchorGuest = enforceSmoothSpread ? ResolveSpreadAnchorGuest() : -1;
		bool hasAnchor = anchorGuest >= 0 && anchorGuest < pose.BoneCount;
		Vector3 anchorPos = hasAnchor ? pose.Translation(anchorGuest) : Vector3.Zero;
		if (hasAnchor && !anchorPos.IsFinite())
		{
			hasAnchor = false;
		}

		float effectiveReach = _reachIncludesGuestRest
			? Mathf.Max(_restReach, GuestRestReach)
			: _restReach;

		for (int m = 0; m < _modelToGuest.Length; ++m)
		{
			int g = _modelToGuest[m];
			if (g < 0)
			{
				continue;
			}

			Vector3 t = pose.Translation(g);
			Quaternion q = pose.Rotation(g);
			Vector3 sc = pose.Scale(g);
			if (!IsPlausibleBone(t, q, sc, out string? why))
			{
				if (_refusalsLogged < 12)
				{
					++_refusalsLogged;
					GD.Print($"[rig-refuse] '{_skeleton.Name}' bone {g} '{BoneName(m)}': {why} |t|={t.Length():0.000} |q|²={q.LengthSquared():0.000} scale={sc}");
				}

				return false;
			}

			if (hasAnchor && g != anchorGuest && _rig.Parents[m] >= 0 &&
				!IsSmoothBoneSpreadPlausible(t, anchorPos, effectiveReach, out float spread))
			{
				if (_refusalsLogged < 12)
				{
					++_refusalsLogged;
					GD.Print($"[rig-refuse] '{_skeleton.Name}' bone {g} '{BoneName(m)}': smooth spread {spread:0.00}m > {SmoothBoneSpreadLimit(effectiveReach):0.00}m (reach {effectiveReach:0.00}m)");
				}

				return false;
			}
		}

		return true;
	}

	/// <summary>
	/// Per-bone votes on whether the array is LOCAL (the array before the guest's in-place
	/// conversion) or MODEL, and whether the votes SPLIT in guest bone order — a converted head
	/// and a local tail is a converter preempted part-way. The flag at comp+0x14 is wrong both
	/// ways; the data is not. Never compose a local array with this reader: its element layout
	/// differs (translation first), which is the door's axis swap in the jump log.
	/// </summary>
	/// <remarks>
	/// THE VOTE IS ON BONE LENGTH, WHICH NO POSE CHANGES. A rigid bone is its rest local length
	/// from its PARENT in a model-space array, and that long from ZERO in a local one. The vote
	/// used to weigh each bone's distance from the model ORIGIN against its rest global distance,
	/// which is only true of a body standing the way it was bound: a dog with its head down
	/// digging, or lying down, carries every bone to within a local offset's length of its own
	/// origin, the vote tipped (the husky: local 46, model 40, on an array flagged and measured
	/// model), and the pose was held for as long as the dog stayed down.
	/// </remarks>
	private (int Local, int Model, bool Split) LocalVotes(in HostBridge.BonePose pose)
	{
		// A fraction of the rig, not a fixed length: what separates the two readings scales with
		// the creature, and five centimetres is wider than a beetle.
		int local = 0;
		int model = 0;
		int lastModelGuest = -1;
		int firstLocalGuest = int.MaxValue;
		float separation = Mathf.Max(_restReach * 0.02f, 1e-4f);
		_voteParents ??= VoteParents();
		for (int m = 0; m < _modelToGuest.Length; ++m)
		{
			int g = _modelToGuest[m];
			int parent = _voteParents[m];
			if (g < 0 || parent < 0)
			{
				continue;
			}

			Vector3 at = pose.Translation(g);
			float length = _rig.Translation(m).Length();
			float asLocal = Mathf.Abs(at.Length() - length);
			float asModel = Mathf.Abs((at - pose.Translation(parent)).Length() - length);
			if (Mathf.Abs(asLocal - asModel) < separation)
			{
				continue;  // says nothing either way — a child of a bone standing at the origin
			}

			if (asLocal < asModel)
			{
				++local;
				firstLocalGuest = Mathf.Min(firstLocalGuest, g);
			}
			else
			{
				++model;
				lastModelGuest = Mathf.Max(lastModelGuest, g);
			}
		}

		bool split = local >= 2 && model >= 2 && firstLocalGuest > lastModelGuest;
		return (local, model, split);
	}

	/// <summary>
	/// Names an exploded rig once: any bone more than 4 m from the skeleton's origin after a
	/// write. A body drawn as a scarecrow is a bone-mapping fault, and which bones fly says
	/// which side mapped them — checked every 64th follow, reported once per skeleton.
	/// </summary>
	private void ProbeBonesOut(uint entity)
	{
		if (IsDisarticulated || _bonesOutReported || (++_bonesOutTicks & 63) != 0)
		{
			return;
		}

		var names = new System.Collections.Generic.List<string>();
		float worst = 0f;
		for (int i = 0; i < _skeleton.GetBoneCount(); ++i)
		{
			float d = _skeleton.GetBoneGlobalPose(i).Origin.Length();
			if (d > 4f)
			{
				worst = Mathf.Max(worst, d);
				if (names.Count < 8)
				{
					names.Add($"{_skeleton.GetBoneName(i)}@{d:0.0}m");
				}
			}
		}

		if (names.Count == 0)
		{
			return;
		}

		_bonesOutReported = true;
		GD.Print($"[rig] BONES OUT on entity 0x{entity:X8} ('{_skeleton.Name}', " +
			$"{_skeleton.GetBoneCount()} bone(s)): worst {worst:0.0}m — {string.Join(" ", names)}");
	}

	/// <summary>
	/// How far the POSE turns the body away from the entity's own forward, in degrees.
	///
	/// A character's rendered facing is the entity rotation and the bone pose COMPOSED, and the
	/// walking test cannot tell which of the two is wrong — a body turned 90° inside a correctly
	/// oriented entity looks identical to a correctly posed body in a 90° entity. This separates
	/// them: it ignores the node entirely and asks only what the hip does relative to the mesh's
	/// own forward.
	///
	/// Near zero means the pose keeps the body pointing where the model was authored, so any
	/// facing error belongs to the entity rotation. A large steady value means the guest's pose
	/// carries the heading itself, and composing the entity rotation on top double-counts it.
	///
	/// NaN when there is no hip to ask.
	/// </summary>
	public float PoseYawDegrees()
	{
		if (_hipBone == -2)
		{
			_hipBone = -1;
			for (int m = 0; m < _rig.BoneCount; ++m)
			{
				// The hip is the first real bone of every Fable rig and the one the body's
				// heading hangs off; the `*_Rig_Asset` wrapper above it is never posed.
				if (_rig.Names[m].Contains("Hip") && _modelToGuest[m] >= 0)
				{
					_hipBone = m;
					break;
				}
			}

			// A rig named by hash has no "Hip" in any name: the title's hip.
			if (_hipBone < 0 && TryBone(Refii.Animations.Engine_TitleRig.RigRole.Hip, out int hip) &&
				hip < _modelToGuest.Length && _modelToGuest[hip] >= 0)
			{
				_hipBone = hip;
			}
		}

		if (_hipBone < 0)
		{
			return float.NaN;
		}

		// MESH-space forward is M(0, 1, 0) = (0, 0, -1) — the model's own +Y, measured from
		// the sheath dummies in the `.mdl`, mapped through the mesh's basis.
		var forward = new Vector3(0f, 0f, -1f);
		Vector3 posed = _skeleton.GetBoneGlobalPose(_hipBone).Basis * forward;
		posed.Y = 0f;
		return posed.Length() < 1e-4f
			? float.NaN
			: Mathf.RadToDeg(forward.SignedAngleTo(posed.Normalized(), Vector3.Up));
	}

	/// <summary>
	/// The axis-aligned bounds of the bones, in the space the mesh is drawn in.
	///
	/// This is the deterministic version of "does the rig look right", and it exists because
	/// the screenshot version was not usable: whether a character is in frame depends on where
	/// the guest happens to have pointed its camera, and four consecutive runs produced sky,
	/// cutscene and rooftops. Bounds need no camera.
	///
	/// Compared against the mesh's own AABB it answers the question directly. A rig that
	/// roughly fills the mesh is bound correctly whatever it looks like on screen; one whose
	/// bones collapse into a point, or sprawl orders of magnitude wider than the mesh, is not
	/// — and those two failures need opposite fixes.
	/// </summary>
	/// <param name="rest">
	/// True for the bind pose Godot composed from what we set, false for the live pose.
	/// </param>
	public Aabb Bounds(bool rest)
	{
		var bounds = new Aabb();
		for (int i = 0; i < _rig.BoneCount; ++i)
		{
			Vector3 origin = rest
				? _skeleton.GetBoneGlobalRest(i).Origin
				: _skeleton.GetBoneGlobalPose(i).Origin;

			bounds = i == 0 ? new Aabb(origin, Vector3.Zero) : bounds.Expand(origin);
		}

		return bounds;
	}

	/// <summary>
	/// Names the bone furthest from the mesh, and the chain that put it there.
	///
	/// "live bones size=(0.77, 1.75, 2.12)" against a mesh 0.43 across says a rig is exploding
	/// and says nothing about WHY, and the two candidate causes need opposite fixes. If the
	/// outlier's PARENT is also far out, the fault is upstream and the chain is being composed
	/// wrongly — a bad parent index, or a local pose composed as if it were model space. If the
	/// parent is where it should be and only the child has flown, the fault is that one bone's
	/// own transform, which is a read problem rather than a composition one.
	///
	/// Reported per rig rather than aggregated: one chicken of three explodes, deterministically
	/// and with the same numbers every run, so the interesting object is a specific one.
	/// </summary>
	public string DescribeOutlier()
	{
		if (_rig.BoneCount == 0)
		{
			return string.Empty;
		}

		Vector3 root = _skeleton.GetBoneGlobalPose(0).Origin;
		int worst = -1;
		float worstDistance = 0f;

		for (int i = 0; i < _rig.BoneCount; ++i)
		{
			float distance = _skeleton.GetBoneGlobalPose(i).Origin.DistanceTo(root);
			if (distance > worstDistance)
			{
				worstDistance = distance;
				worst = i;
			}
		}

		if (worst < 0)
		{
			return " — every bone sits on the root";
		}

		int parent = _rig.Parents[worst];
		string parentText = parent >= 0 && parent < _rig.BoneCount
			? $"'{_rig.Names[parent]}'[{parent}] at " +
			  $"{_skeleton.GetBoneGlobalPose(parent).Origin} " +
			  $"({_skeleton.GetBoneGlobalPose(parent).Origin.DistanceTo(root):0.###} out)"
			: "<root>";

		int guest = _modelToGuest[worst];
		int testified = BonesLookingLocal + BonesLookingModel;
		return $"\n    worst bone scale this frame {WorstScale} " +
			$"({WorstScaleDeviation:0.####} off unity)" +
			$"\n    raw pose translations look " +
			(testified == 0
				? "— no bone could tell the two apart"
				: $"{(BonesLookingModel > BonesLookingLocal ? "MODEL SPACE" : "LOCAL")}: " +
				  $"{BonesLookingModel} of {testified} bones match their distance from the root " +
				  $"rather than their local offset ({RigsModelBranch} rig(s) taken as model, " +
				  $"{RigsLocalBranch} composed)") +
			$"\n    furthest bone '{_rig.Names[worst]}'[{worst}] is {worstDistance:0.###} " +
			$"from the root at {_skeleton.GetBoneGlobalPose(worst).Origin}, " +
			$"rest {_skeleton.GetBoneGlobalRest(worst).Origin}; " +
			$"parent {parentText}; " +
			$"guest bone {(guest < 0 ? "NONE — holding rest" : guest.ToString())}";
	}

}
