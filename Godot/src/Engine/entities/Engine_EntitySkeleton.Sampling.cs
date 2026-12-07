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
	/// The GUEST's own pose for one bone, in this skeleton's space — a one-off read, for
	/// solving something the guest stated against its own pose. Never a per-frame path: the
	/// host plays the animation, and this is here to recover a constant, not to follow.
	///
	/// Refuses a torn or local-space sample rather than composing one: the caller can try again
	/// next frame, and a wrong answer here becomes a permanently wrong offset.
	/// </summary>
	public bool TryGuestBoneGlobal(uint entity, int modelBone, out Transform3D global)
	{
		global = Transform3D.Identity;
		if (modelBone < 0 || modelBone >= _modelToGuest.Length)
		{
			return false;
		}

		int g = _modelToGuest[modelBone];
		if (g < 0 || HostBridge.GetEntityPose(entity) is not { } pose ||
			pose.Torn || !pose.IsModelSpace || g >= pose.BoneCount)
		{
			return false;
		}

		global = ToGodot(pose.Rotation(g), pose.Translation(g), pose.Scale(g));
		return global.Origin.IsFinite();
	}

	/// <summary>
	/// Re-draws the bones at this instant, without reading the guest again.
	/// </summary>
	/// <remarks>
	/// `WriteBlended` takes its blend from WALL TIME against the newest pose, so it is built to
	/// be called every frame: alpha walks 0 toward 1 and the bones move between ticks. Reached
	/// only through <see cref="Follow"/>, it ran once per tick at the instant the pose landed —
	/// when `since` is ~0 and alpha is ~0 — so the rig was drawn from the PREVIOUS pose and
	/// never advanced toward the new one. Stale by a tick, and stepped rather than smooth.
	///
	/// Cheap when there is nothing to do: the settled check inside returns immediately once the
	/// blend has finished.
	/// </remarks>
	public void Reblend()
	{
		// The walk's write this frame already drew this instant.
		if (_blendedFrame != Refii.Core.Engine_ProcessFrame.Current)
		{
			WriteBlended();
		}
	}

	/// <summary>Reads and stamps the guest's pose; writes the skeleton only when asked, so a
	/// far rig keeps its timeline current while writing bones at half the guest's rate.</summary>
	public void Follow(uint entity, bool write)
	{
		long from = System.Diagnostics.Stopwatch.GetTimestamp();
		FollowInner(entity);
		long mid = System.Diagnostics.Stopwatch.GetTimestamp();
		if (write)
		{
			WriteBlended();
		}
		long done = System.Diagnostics.Stopwatch.GetTimestamp();
		ProbeBonesOut(entity);

		double toMs = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
		ReadMs += (mid - from) * toMs;
		WriteMs += (done - mid) * toMs;
	}

	private void FollowInner(uint entity)
	{
		// REFII_RIG_BIND_ONLY=1 freezes every rig in its bind pose.
		//
		// A bisect, not a feature. When a character renders wrongly there are two halves that
		// could be at fault — the skeleton/skin/mesh binding, or the live pose being fed into
		// it — and the counts cannot tell them apart. With the live pose skipped, a character
		// that stands up correctly puts the fault entirely in the feed, and one that is still
		// wrong puts it entirely in the bind.
		if (_bindOnly ??= OS.GetEnvironment("REFII_RIG_BIND_ONLY") == "1")
		{
			return;
		}

		if (HostBridge.GetEntityPose(entity) is not { } pose)
		{
			++NoPose;
			return;
		}

		// A TORN READ IS WORSE THAN A STALE ONE, so hold what we already have.
		//
		// The guest rewrites the pose array in place and converts it from parent-relative to
		// model space BONE BY BONE over the same memory (`sub_821F57D0`). A read that lands
		// mid-conversion returns bones in two different spaces at once, and since we treat the
		// whole array as model space, the half that has not been converted yet is interpreted
		// completely wrongly — that is a character exploding for a single frame, not a bone
		// lagging slightly.
		//
		// Returning here leaves the Skeleton3D holding the previous frame's pose, which is at
		// most 33 ms old and always a real pose. There is nothing to fix up and nothing to
		// interpolate: the correct response to "this sample is not a pose" is to not use it.
		if (pose.Torn)
		{
			++TornPoses;
			return;
		}

		if (pose.BoneCount != _guestBones)
		{
			// A bone count that changed means the entity swapped rigs — a different skeleton,
			// not a pose for this one. Counted, because this is what a T-pose looks like from
			// the inside and silently returning made it indistinguishable from an animation
			// that had not started.
			++CountMismatch;
			LastMismatch = (pose.BoneCount, _guestBones);
			return;
		}

		// THE SPACE FLAG HAS THREE VALUES, NOT TWO. 1 is local, 2 is model, and 0 is neither —
		// the component allocated its pose vector but the animation system has not written it
		// yet. Treating "not 2" as "therefore local" fed an uninitialised array through the
		// parent-composition walk, and composing garbage does not look like garbage: it looks
		// like a character whose head and feet are right and whose middle explodes into spikes.
		if (pose.Space != 1 && pose.Space != 2)
		{
			++NeverPosed;
			return;  // never posed — leave it in bind rather than invent one
		}

		// BY THE DATA, NOT THE FLAG (see LocalVotes). A split array is held; a wholly local
		// array is held until the guest's converter has run; a rig that never converts is a
		// prop holding its reference pose, logged once so it can be identified.
		//
		// NO EVIDENCE IS NOT EVIDENCE OF LOCAL, and it used to be read as such. A rig whose
		// bones cannot tell the two spaces apart returns no votes at all, and the old test
		// then fell back to `comp+0x14 == 1` and held the pose — for ever, on a flag this file
		// proves two screens down is write-only and left behind mid-pipeline. `sub_8257D8B8`
		// calls the local->model converter `sub_821F57D0` with no condition on it and only
		// then stamps 2, so an array a host reads outside the tick has been converted whatever
		// the flag says. With nothing to weigh, the proven default is the one to take.
		if (!IsDisarticulated)
		{
			(int localVotes, int modelVotes, bool split) = LocalVotes(pose);
			if (split)
			{
				++MixedPosesHeld;
				return;
			}

			if (localVotes > modelVotes)
			{
				++LocalPosesHeld;
				if (++_localReads == LocalStuckFrames)
				{
					++LocalStuckRigs;
					if (_stuckLogged.Count < 128 && _stuckLogged.Add(_rig.Names[0]))
					{
						GD.Print($"[rig-stuck] entity 0x{entity:X8} '{_skeleton.Name}' rig '{_rig.Names[0]}' bones {_guestBones} has read LOCAL for {LocalStuckFrames} frames (space={pose.Space}, votes local {localVotes} model {modelVotes}, reach {_restReach:0.000})");
					}
				}

				return;
			}
		}

		_localReads = 0;
		if (pose.Space == 1)
		{
			++FlagLocalDataModel;
		}

		if (!Plausible(pose))
		{
			++ImplausiblePoses;
			return;  // hold last frame's pose, as for a torn read
		}

		Classify(pose);

		// THE POSE ARRAY IS MODEL SPACE, WHATEVER comp+0x14 SAYS.
		//
		// We used to trust that flag and compose anything it called "local" through the parent
		// chain, and it is what made every character explode. Three pieces of evidence, in
		// increasing order of how hard they are to argue with:
		//
		// 1. THE FLAG IS NOT A CONTRACT. `comp+0x14` is WRITE-ONLY in the shipped binary — a
		//    whole-binary scan for a read of it found none. Six writers stamp it at different
		//    points of the tick; nothing consumes it. The guest's own live latch is comp+0x10.
		//    We picked a field the guest itself ignores and treated it as authority, which is
		//    exactly the mistake the architecture rule warns about.
		//
		// 2. THE GUEST ALWAYS CONVERTS. `sub_8257D8B8` calls the local->model converter
		//    `sub_821F57D0` unconditionally — no flag, no dirty bit, no visibility gate — and
		//    only then stamps 2. By the time anything outside the tick can read the array, it
		//    has been converted. A stamp of 1 is a value left behind mid-pipeline.
		//
		// 3. THE NUMBERS. Measured on the child hero: the live step from 'Shadow_tongue2' to
		//    'Shadow_tongue3' is 1.1521 long. That bone's LOCAL rest offset is ~0.019 (the
		//    median across 919 shipped models is 0.0186); its distance from the root is 1.1726.
		//    The step matches the absolute position to within 1.8% and misses the local one by
		//    sixty times. Composing that as if it were parent-relative adds every ancestor a
		//    second time, which is why the worst bone was always the tip of the longest chain.
		//
		// `Classify` re-measures this every frame rather than trusting the reasoning above, and
		// reports it in the rig line. If BonesLookingLocal ever dominates, this is wrong.
		//
		// REFII_RIG_COMPOSE_LOCAL=1 restores the parent walk, so the two can still be compared
		// without a rebuild.
		_composeLocal ??= OS.GetEnvironment("REFII_RIG_COMPOSE_LOCAL") == "1";

		bool modelSpace = _composeLocal != true || pose.IsModelSpace;
		if (modelSpace)
		{
			++RigsModelBranch;
		}
		else
		{
			++RigsLocalBranch;
		}

		if (!modelSpace)
		{
			_composed ??= new Transform3D[HostBridge.MaxBones];
			_rotation ??= new Quaternion[HostBridge.MaxBones];
			_translation ??= new Vector3[HostBridge.MaxBones];
			_scale ??= new Vector3[HostBridge.MaxBones];

			for (int g = 0; g < _guestBones; ++g)
			{
				Quaternion r = GuestRotation(pose.Rotation(g));
				Vector3 t = Swizzle(pose.Translation(g));

				// PERMUTED, NOT SWIZZLED — the same distinction ToGodot documents. A scale is
				// not a position: conjugating diag(s) through M permutes the axes and negates
				// nothing, and swizzling it would put a mirror on every bone.
				Vector3 guestScale = pose.Scale(g);
				var s = new Vector3(guestScale.X, guestScale.Z, guestScale.Y);

				if (!r.IsFinite() || !t.IsFinite() || !s.IsFinite())
				{
					r = Quaternion.Identity;
					t = Vector3.Zero;
					s = Vector3.One;
				}

				// SCALE IS NOT A LINK IN THE CHAIN — it is a property of the bone.
				//
				// Every bone's deviation from unity, so one line can say whether the lane holds
				// anything at all. It is asked because the scale used to be composed down the
				// chain, and if these were all 1 that would have been harmless.
				float deviation = Mathf.Max(Mathf.Abs(s.X - 1f),
					Mathf.Max(Mathf.Abs(s.Y - 1f), Mathf.Abs(s.Z - 1f)));

				if (deviation > WorstScaleDeviation)
				{
					WorstScaleDeviation = deviation;
					WorstScale = s;
				}

				// A bone whose parent comes later is a torn read, not a rig to fix up: the
				// guest's own conversion relies on parent-before-child ordering too.
				int parent = pose.Parents[g];
				if (g == 0)
				{
					// BONE 0 IS STAMPED IDENTITY, and its stored transform is thrown away.
					//
					// Not an optimisation and not a guess — `sub_821F57D0` writes the root's
					// element before it composes anything, and I read the three stores:
					//
					//     821f5858  stvx128 v127, r29, r26   ; pose[0]+0x10 = (0,0,0,0)
					//     821f585c  stvx128 v11,  r29, r5    ; pose[0]+0x20 = (1,1,1,1)
					//     821f5860  stvx128 v10,  r0,  r29   ; pose[0]+0x00 = (0,0,0,1)
					//
					// with r26=0x10, r5=0x20, v127 = vspltisw128 0, v11 = splat(flt_82099490)
					// = 1.0, and v10 = splat(1.0) AND unk_82099160 (0,0,0,0xFFFFFFFF), which is
					// the identity quaternion with w in lane 3. So the guest's "model space" is
					// the ROOT BONE's frame with the root's own animation zeroed out, and a host
					// that keeps it applies one extra transform to every bone in the rig.
					_translation[0] = Vector3.Zero;
					_rotation[0] = Quaternion.Identity;
					_scale[0] = Vector3.One;
				}
				else if (parent >= 0 && parent < g)
				{
					// COMPOSE TRS, NOT MATRICES, AND LEAVE SCALE OUT OF IT ENTIRELY.
					//
					// `sub_821F58D8` is 65 instructions and the only displacements it touches on
					// either element are 0, 8 and 0x10: a Hamilton product into the child's
					// quaternion at +0x00, then `t_parent + rotate(q_parent, t_child)` into the
					// child's translation at +0x10. It never loads or stores +0x20.
					//
					// So scale is neither accumulated down the chain nor applied to a child's
					// translation. It stays exactly as the animation left it, and reaches the
					// GPU one step later, per bone, in `sub_8222E1C0` — which builds
					// `[R * diag(s) | t]`, scaling COLUMN k by s[k] and leaving the translation
					// alone. That is a post-multiply on the bone's own axes.
					//
					// Carrying `_scale[parent] * s` here multiplied a field the guest never
					// reads, once per link, and a chain ten bones deep turns a scale the
					// animation never meant as a factor into a hundredfold one at the tip. That
					// is the fan of shards, and it is why the worst bone was always a tongue, a
					// ponytail or a wattle — the deepest chains in the rig.
					_translation[g] = _translation[parent] + (_rotation[parent] * t);
					_rotation[g] = _rotation[parent] * r;
					_scale[g] = s;
				}
				else
				{
					// Parent -1 on a non-root bone: the guest skips it and leaves the element
					// holding its local transform, so local IS model for this one.
					_translation[g] = t;
					_rotation[g] = r;
					_scale[g] = s;
				}

				// ROTATION AND TRANSLATION ONLY. The scale lane goes to the skin bind
				// (`SetBoneScales`), where `sub_8222E1C0`'s `[R * diag(s) | t]` is reproduced
				// without a scale ever entering the skeleton's parent chain.
				_composed[g] = new Transform3D(new Basis(_rotation[g]), _translation[g]);
			}
		}

		// IN THE MODEL'S ORDER, parents before children — see _modelToGuest. Bones the guest
		// does not have keep their rest, which is right for the wrapper and the attachment
		// dummies: they carry no skinning weight and nothing animates them.
		// POSE JUMPS AND CHANGES, IN DATA. A bone that moves more than 1.5 m between two
		// accepted poses is logged with the guest's values; whether the pose changed at all
		// feeds the per-rig rate the report prints.
		_lastTranslation ??= new Vector3[HostBridge.MaxBones];
		_lastRotation ??= new Quaternion[HostBridge.MaxBones];
		bool changed = false;
		++PoseApplies;
		++_myApplies;
		for (int m = 0; m < _modelToGuest.Length; ++m)
		{
			int g = _modelToGuest[m];
			if (g < 0)
			{
				continue;
			}

			// Rotation counts too: a head turn or a gesture on a leaf bone moves no translation
			// in model space, and a pose that "did not change" is never accepted or blended.
			Vector3 now = pose.Translation(g);
			Quaternion rotation = pose.Rotation(g);
			if (_lastTranslationValid && !changed &&
				HasBonePoseChanged(_lastTranslation[g], now, _lastRotation[g], rotation))
			{
				changed = true;
				++PoseChanges;
				++_myChanges;
			}

			if (_lastTranslationValid && now.DistanceTo(_lastTranslation[g]) > 1.5f)
			{
				++PoseJumps;
				if (_jumpsLogged < 12)
				{
					++_jumpsLogged;
					GD.Print($"[rig-jump] '{_skeleton.Name}' bone {g} '{BoneName(m)}' {_lastTranslation[g]} -> {now} torn={pose.Torn} space={pose.Space} tick={HostBridge.SimTick}");
				}
			}

			_lastTranslation[g] = now;
			_lastRotation[g] = rotation;
		}

		bool first = !_lastTranslationValid;
		_lastTranslationValid = true;

		// A RING OF STAMPED POSES, DRAWN AT THE WORLD'S DRAW POINT. The guest publishes a pose
		// every HF step (30 Hz) and we draw faster, so the drawn pose is interpolated between
		// the two stamped around `Engine_DrawnFrame.DrawTick` — the point the camera and every
		// clip time are drawn at. Looked up by stamp, so when the walk noticed a pose does not
		// enter. Every read is a sample: an unchanged pose is stamped as a hold of the newest
		// buffer (no copy), so a rig that stood still and then moves blends from where it stood
		// at the tick it started, not across the whole silence.
		if (_newestScale.Length != _rig.BoneCount)
		{
			_newestScale = new Vector3[_rig.BoneCount];
			System.Array.Fill(_newestScale, Vector3.One);
		}

		// Stamped with the guest's game tick (Engine_TickClock.GuestGameTick), not arrival time and
		// not `dword_83319650`. A pose is written inside the world update, so it belongs to one game
		// tick as a placement does; but `dword_83319650` skips: `sub_821D4628` branches past its own
		// increment when its object is not the head element (`821d46e8 beq cr6, loc_821D4AC8`,
		// target past the store at `821d4ac4`), which would put two distinct poses on one tick.
		uint sim = Engine_TickClock.GuestGameTick;
		if (sim == 0u)
		{
			return;  // no world yet: nothing to stamp a pose against
		}

		// The frame's stated stamp: which HF step of which tick left this pose in memory
		// (Engine_TickClock.FrameStamp). The same guest frame read again — the feed walking on
		// a frame with no new guest frame — is not a new sample. Only without a stated stamp is
		// the order of arrival used.
		double stamp = Engine_TickClock.FrameStamp;
		if (double.IsNaN(stamp))
		{
			stamp = _poses.NextHalfTick(sim);
		}
		else if (_poses.Count != 0 && stamp <= _poses.NewestStamp)
		{
			return;
		}

		if (!changed && !first && _poses.Count != 0)
		{
			int held = _slotBuffer[_poses.Slot(0)];
			_slotBuffer[_poses.Push(stamp)] = held;
			return;
		}

		int buffer = FreeBuffer();
		Transform3D[] fill = _buffers![buffer] ??= new Transform3D[_rig.BoneCount];
		++_bufferVersion[buffer];
		_slotBuffer[_poses.Push(stamp)] = buffer;
		Engine_TickClock.Observe(sim, Godot.Time.GetTicksUsec());
		for (int m = 0; m < _modelToGuest.Length; ++m)
		{
			int g = _modelToGuest[m];
			if (g < 0)
			{
				continue;
			}

			// The bone's own scale, kept beside the pose for the skin: permuted into the
			// mesh's axes exactly as ToGodot permutes it, never swizzled (see there).
			Vector3 guestScale = modelSpace ? pose.Scale(g) : _scale![g];
			var scale = modelSpace ? new Vector3(guestScale.X, guestScale.Z, guestScale.Y) : guestScale;
			_newestScale[m] = scale.IsFinite() ? scale : Vector3.One;
			fill[m] = modelSpace
				? ToGodot(pose.Rotation(g), pose.Translation(g), Vector3.One)
				: _composed![g];
		}

		TakeFoldedLanes(entity);
	}

	/// <summary>
	/// Takes the scale lanes of a pose the caller has already read, for a rig the clips drive: the
	/// pose feed (<see cref="Follow(uint, bool)"/>) is the only other reader, and it stops once the
	/// animator takes the rig, so the lanes it left would otherwise stand for good. Same lanes,
	/// same permutation and same pairing as the feed's; a torn pose, another rig's bone count or a
	/// vector the guest has not written yet states nothing.
	/// </summary>
	public void TakeStatedLanes(uint entity, HostBridge.BonePose pose)
	{
		if (pose.Torn || pose.BoneCount != _guestBones || (pose.Space != 1 && pose.Space != 2))
		{
			return;
		}

		if (_newestScale.Length != _rig.BoneCount)
		{
			_newestScale = new Vector3[_rig.BoneCount];
			System.Array.Fill(_newestScale, Vector3.One);
		}

		for (int m = 0; m < _modelToGuest.Length && m < _newestScale.Length; ++m)
		{
			int g = _modelToGuest[m];
			if (g < 0 || g >= pose.BoneCount)
			{
				continue;
			}

			// Permuted into the mesh's axes, never swizzled: see ToGodot.
			Vector3 guestScale = pose.Scale(g);
			var scale = new Vector3(guestScale.X, guestScale.Z, guestScale.Y);
			_newestScale[m] = scale.IsFinite() ? scale : Vector3.One;
		}

		TakeFoldedLanes(entity);
	}

	/// <summary>
	/// Sparse P2A equivalent of <see cref="TakeStatedLanes"/> fed by batched
	/// <c>RefiiHostGetPoseDeltas</c>. Fast-paths to zero native morph calls and zero allocations
	/// when all lanes remain unit <c>(1,1,1)</c>.
	/// </summary>
	public void TakeSparseStatedLanes(uint entity, ReadOnlySpan<HostBridge.SparseScale> sparseScales)
	{
		if (sparseScales.IsEmpty && !_hasNonUnitStatedLanes)
		{
			return;
		}

		int bones = _rig.BoneCount;
		if (_newestScale.Length != bones)
		{
			_newestScale = new Vector3[bones];
			System.Array.Fill(_newestScale, Vector3.One);
		}
		if (_recordByGuest.Length != _guestBones)
		{
			_recordByGuest = new Vector3[_guestBones];
		}

		ApplySparseScaleDeltas(
			sparseScales, _modelToGuest, _guestBones, _recordByGuest, _newestScale, ref _hasNonUnitStatedLanes);
		TakeFoldedLanes(entity);
	}

	/// <summary>
	/// Applies sparse non-unit guest bone scales onto <paramref name="newestScale"/> without heap
	/// allocations and reports whether any non-unit lane remains active.
	/// </summary>
	internal static bool ApplySparseScaleDeltas(
		ReadOnlySpan<HostBridge.SparseScale> sparseScales,
		ReadOnlySpan<int> modelToGuest,
		int guestBoneCount,
		Vector3[] guestScratch,
		Vector3[] newestScale,
		ref bool hasNonUnitLanes)
	{
		if (sparseScales.IsEmpty)
		{
			if (!hasNonUnitLanes)
			{
				return false;
			}

			System.Array.Fill(newestScale, Vector3.One);
			hasNonUnitLanes = false;
			return true;
		}

		System.Array.Fill(guestScratch, Vector3.One);
		bool anyNonUnit = false;
		for (int i = 0; i < sparseScales.Length; ++i)
		{
			ref readonly HostBridge.SparseScale s = ref sparseScales[i];
			int gb = s.GuestBone;
			if ((uint)gb >= (uint)guestBoneCount)
			{
				continue;
			}

			// Permuted into mesh axes without sign flip, preserving collapsed F2 (0,0,0) and F3 3e-5f bone scales.
			var scale = new Vector3(s.Sx, s.Sz, s.Sy);
			if (!scale.IsFinite())
			{
				scale = Vector3.One;
			}

			guestScratch[gb] = scale;
			if (Mathf.Abs(scale.X - 1f) > 1e-6f ||
				Mathf.Abs(scale.Y - 1f) > 1e-6f ||
				Mathf.Abs(scale.Z - 1f) > 1e-6f)
			{
				anyNonUnit = true;
			}
		}

		int count = Math.Min(modelToGuest.Length, newestScale.Length);
		for (int m = 0; m < count; ++m)
		{
			int g = modelToGuest[m];
			newestScale[m] = (uint)g < (uint)guestBoneCount ? guestScratch[g] : Vector3.One;
		}

		hasNonUnitLanes = anyNonUnit;
		return true;
	}

	/// <summary>
	/// Pairs the newest lanes with the record the guest folded into them (<see cref="FoldedRecord"/>).
	/// The record is read only while lanes moved or a pairing waits, so a settled rig reads nothing.
	/// </summary>
	private void TakeFoldedLanes(uint entity)
	{
		int bones = _newestScale.Length;
		bool moved = _foldedLane.Length != bones;
		for (int m = 0; !moved && m < bones; ++m)
		{
			moved = _newestScale[m] != _foldedLane[m];
		}

		if (!moved && !_foldPending)
		{
			return;
		}

		if (_recordByGuest.Length != _guestBones)
		{
			_recordByGuest = new Vector3[_guestBones];
		}

		System.Array.Fill(_recordByGuest, Vector3.One);
		foreach (HostBridge.GuestBoneMorph morph in HostBridge.GetBoneMorph(entity))
		{
			if (morph.Bone >= 0 && morph.Bone < _guestBones)
			{
				// Permuted into the lane's axes, as the lane is.
				_recordByGuest[morph.Bone] = new Vector3(Mathf.Abs(morph.Scale.X), Mathf.Abs(morph.Scale.Z), Mathf.Abs(morph.Scale.Y));
			}
		}

		bool stable = _recordRead.Length == bones;
		if (!stable)
		{
			_recordRead = new Vector3[bones];
		}

		for (int m = 0; m < bones; ++m)
		{
			int g = m < _modelToGuest.Length ? _modelToGuest[m] : -1;
			Vector3 record = g >= 0 && g < _guestBones ? _recordByGuest[g] : Vector3.One;
			stable = stable && record == _recordRead[m];
			_recordRead[m] = record;
		}

		_foldPending = !stable;
		if (!stable)
		{
			return;
		}

		if (_foldedLane.Length != bones)
		{
			_foldedLane = new Vector3[bones];
			_foldedRecord = new Vector3[bones];
		}

		System.Array.Copy(_newestScale, _foldedLane, bones);
		System.Array.Copy(_recordRead, _foldedRecord, bones);
		++FoldedCaptures;
	}

	/// <summary>
	/// Writes the drawn pose: the stamped poses around the world's draw point, blended, every
	/// drawn frame — the display owns the clock, the guest's poses are its keyframes.
	/// LOCAL POSES, ONE PARENT INVERSE PER BONE: SetBoneGlobalPose recomputes the chain per
	/// call (quadratic per skeleton, ~25 ms of draw with every rig on screen). Unmapped bones
	/// keep their rest, composed under their parents so the inverses stay right.
	/// </summary>
	private void WriteBlended()
	{
		if (_poses.Count == 0 || _buffers is null)
		{
			return;
		}

		_blendedFrame = Refii.Core.Engine_ProcessFrame.Current;

		// AT THE WORLD'S DRAW POINT, BY STAMP. The guest does not blend a pair: `sub_82A75720`
		// assigns the same block to both `renderObj+0x200` and `+0x204` (`r4 = r29` at
		// `0x82a759f8` and `0x82a75a04`), so `sub_8222E2B8`'s lerp is the identity and it draws the
		// newest published block at the 30 Hz it publishes at. We draw faster, so blending
		// consecutive blocks is ours, and the draw point is the one the camera and the clip
		// times use (`Engine_DrawnFrame.DrawTick`). Never extrapolated: past the newest stamp the
		// newest is held, since a bone carried past its pose invents a limb position.
		//
		// A rig that was not read for many ticks and then moves: the span across that silence is
		// not a segment it animated over (Stale), so the later pose stands.
		double drawTick = Refii.Entities.Engine_DrawnFrame.DrawTick;
		Engine_StampRing.Where where = _poses.Locate(drawTick, StaleSpanTicks, out int earlier, out int later, out double t);
		int from = _slotBuffer[later];
		int to = from;
		float alpha = 1f;
		switch (where)
		{
			case Engine_StampRing.Where.Between:
				from = _slotBuffer[earlier];
				alpha = (float)t;
				++BlendedPoses;
				NoteAlpha(alpha, _poses.Stamp(0) - _poses.Stamp(1));
				break;
			case Engine_StampRing.Where.Stale:
				++HeldPoses;
				break;
			case Engine_StampRing.Where.After when _poses.Count >= 2 && drawTick > _poses.NewestStamp:
				Engine_TickClock.NoteStarved(_poses.NewestStamp);
				break;
		}

		if (_poses.Count >= 2 && !double.IsNaN(drawTick))
		{
			if (alpha <= 0.001f)
			{
				++AlphaAtZero;
			}
			else if (alpha >= 0.999f)
			{
				++AlphaAtOne;
			}
			else
			{
				++AlphaBetween;
			}
		}

		// Blending a buffer with itself (a hold) is the buffer.
		if (from == to || alpha >= 1f)
		{
			from = to;
			alpha = 1f;
		}
		else if (alpha <= 0f)
		{
			to = from;
			alpha = 1f;
		}

		Transform3D[] previous = _buffers[from]!;
		Transform3D[] target = _buffers[to]!;

		// NOTHING TO WRITE WHEN NOTHING WOULD CHANGE. A settled rig — one whose newest pose is
		// the one already on the skeleton, with the interpolation finished — would write the
		// same transform into every bone it wrote last frame. This is NOT the frustum gate that
		// was removed: that skipped rigs the camera could not see and left them in their bind
		// pose, whereas this skips only writes whose result is already there, so a rig off
		// camera still advances and still holds the pose the guest gave it.
		// Settled at the playhead's ceiling, not at 1: the blend carries past 1 while the guest is
		// late, so skipping at 1 would freeze the pose the carry exists to move. It settles once
		// alpha stops moving: at the ceiling or on a held pair.
		bool settled = alpha >= 1f && _wroteSettled &&
			_wroteBuffer == to && _wroteVersion == _bufferVersion[to];

		// THE SHADOW SKELETON TAKES THE SAME BONES, ON GUEST FRAMES (every frame for a principal).
		// A settled rig whose shadow already holds this pose has nothing to write either way; a
		// settled rig whose shadow missed the last write runs the loop for the shadow alone.
		bool wantShadow = Refii.Entities.Engine_ShadowSkeletons.WriteNow(_skeleton, out Skeleton3D? shadow, out bool hasShadow);
		if (settled && !hasShadow)
		{
			_shadowSynced = true;
			++WritesSkipped;
			return;
		}

		bool shadowNow = wantShadow && !(settled && _shadowSynced);
		if (settled && !shadowNow)
		{
			++WritesSkipped;
			return;
		}

		_globals ??= new Transform3D[_rig.BoneCount];
		_inverses ??= new Transform3D[_rig.BoneCount];
		if (_inverted is null)
		{
			_inverted = new bool[_rig.BoneCount];
		}
		else
		{
			System.Array.Clear(_inverted);
		}
		for (int m = 0; m < _modelToGuest.Length; ++m)
		{
			int parent = _rig.Parents[m];
			bool hasParent = parent >= 0 && parent < m;
			Transform3D parentGlobal = hasParent ? _globals[parent] : Transform3D.Identity;
			int g = _modelToGuest[m];
			Transform3D global;
			if (g >= 0)
			{
				global = alpha < 1f
					? previous[m].InterpolateWith(target[m], alpha)
					: target[m];
			}
			else
			{
				global = parentGlobal * ToGodot(_rig.Rotation(m), _rig.Translation(m), _rig.Scale(m));
			}

			_globals[m] = global;
			if (g < 0)
			{
				continue;
			}

			// ONE INVERSE PER PARENT, NOT PER CHILD, and none for a bone nothing asks about.
			// Bones are ordered parent-before-child, so a parent's global is final by the time
			// any child needs it: the first child that needs it pays, the rest read it.
			Transform3D local = global;
			if (hasParent)
			{
				if (!_inverted[parent])
				{
					_inverses[parent] = _globals[parent].AffineInverse();
					_inverted[parent] = true;
				}

				local = _inverses[parent] * global;
			}

			// ONE BINDING CALL, NOT THREE. `SetBonePosePosition`/`Rotation`/`Scale` are three
			// crossings into the engine per bone, and the rotation and scale forms additionally
			// cost a quaternion extraction and a per-axis scale decomposition to build arguments
			// Godot immediately recomposes. `SetBonePose` takes the transform whole.
			if (!settled)
			{
				_skeleton.SetBonePose(m, local);
			}

			if (shadowNow)
			{
				shadow!.SetBonePose(m, local);
			}
		}

		if (!settled)
		{
			// The scale lane is a property of the bone, not of the blend: the newest pose's
			// is the one the skin binds with (a morph record changes between rebuilds, not
			// between frames), and a settled rig has already written it.
			SetBoneScales(_newestScale);
			_wroteBuffer = to;
			_wroteVersion = _bufferVersion[to];
			_wroteSettled = alpha >= 1f;
			// The shadow trails this write unless it took it too.
			_shadowSynced = ResolveShadowSyncedAfterWrite(shadowNow, hasShadow);
		}
		else
		{
			_shadowSynced = true;
		}
	}

	/// <summary>
	/// Samples the guest's current live bone translations into Godot world space aligned by model
	/// bone index <c>m</c> (writing <c>NaN</c> for unmapped slots) for indoor floor tracking and
	/// reassembly detection, with zero heap allocations.
	/// </summary>
	public bool TrySampleGuestWorldBones(
		uint entity, Transform3D entityWorld, System.Span<Vector3> outWorldPositions, out int validCount)
	{
		validCount = 0;
		if (HostBridge.GetEntityPose(entity) is not { } pose ||
			pose.Torn ||
			pose.BoneCount != _guestBones ||
			(pose.Space != 1 && pose.Space != 2))
		{
			return false;
		}

		int limit = System.Math.Min(_modelToGuest.Length, outWorldPositions.Length);
		Vector3 invalid = new(float.NaN, float.NaN, float.NaN);
		for (int m = 0; m < limit; ++m)
		{
			outWorldPositions[m] = invalid;
			int g = _modelToGuest[m];
			if (g < 0)
			{
				continue;
			}

			Vector3 t = pose.Translation(g);
			if (!t.IsFinite() || t.Length() > MaxBoneCoordinate)
			{
				continue;
			}

			Vector3 worldPos = entityWorld * Swizzle(t);
			if (worldPos.IsFinite())
			{
				outWorldPositions[m] = worldPos;
				++validCount;
			}
		}

		return validCount > 0;
	}

	/// <summary>
	/// Writes a host-computed array of model-space bone transforms directly into the skeleton and
	/// its shadow proxy in O(N) parent order.
	/// </summary>
	public void ApplyModelSpacePoses(System.ReadOnlySpan<Transform3D> modelPoses)
	{
		int count = System.Math.Min(_rig.BoneCount, modelPoses.Length);
		if (count <= 0)
		{
			return;
		}

		_blendedFrame = Refii.Core.Engine_ProcessFrame.Current;
		_wroteSettled = false;

		bool shadowNow = Refii.Entities.Engine_ShadowSkeletons.WriteNow(_skeleton, out Skeleton3D? shadow, out bool hasShadow);
		_globals ??= new Transform3D[_rig.BoneCount];
		_inverses ??= new Transform3D[_rig.BoneCount];
		if (_inverted is null)
		{
			_inverted = new bool[_rig.BoneCount];
		}
		else
		{
			System.Array.Clear(_inverted);
		}

		for (int m = 0; m < count; ++m)
		{
			Transform3D global = modelPoses[m];
			if (!global.Origin.IsFinite())
			{
				global = Transform3D.Identity;
			}

			_globals[m] = global;
		}

		for (int m = 0; m < count; ++m)
		{
			int parent = _rig.Parents[m];
			Transform3D local = _globals[m];
			if (parent >= 0 && parent < count && parent != m)
			{
				if (!_inverted[parent])
				{
					_inverses[parent] = _globals[parent].AffineInverse();
					_inverted[parent] = true;
				}

				local = _inverses[parent] * local;
			}

			_skeleton.SetBonePose(m, local);
			if (shadowNow)
			{
				shadow!.SetBonePose(m, local);
			}
		}

		_shadowSynced = ResolveShadowSyncedAfterWrite(shadowNow, hasShadow);
	}

	/// <summary>Each bone's global inverse, cached for its children — see WriteBlended.</summary>
	private Transform3D[]? _inverses;

	/// <summary>
	/// One bone's transform, in THE MESH'S space.
	///
	/// The map here is <c>M: (x, y, z) -&gt; (x, z, -y)</c>, which is
	/// <see cref="Refii.Models.Engine_MdlGeometry"/>'s <c>ConvertZUpToYUp</c> — NOT the
	/// <c>(x, y, z) -&gt; (-x, z, y)</c> that <see cref="Refii.Game.GameEntities"/> and the
	/// camera use.
	///
	/// That distinction is the whole correctness of this class, and getting it wrong does not
	/// look like an axis error. Skinning multiplies each vertex by its bones' matrices, so
	/// vertices and bones have to be in ONE space; the vertices were already baked into M by
	/// the mesh reader. Posing the bones in the node's map instead left the two disagreeing by
	/// a rotation, and the mesh came out crumpled — which reads as a bad rig or bad weights
	/// rather than as a mismatched basis.
	///
	/// The node's map still applies, but one level up: <see cref="Refii.Game.GameEntities"/>
	/// puts it on the entity's own transform, and the skeleton rides that. Applying it here as
	/// well would be applying it twice.
	///
	/// Conjugation rather than component-swizzling, because a quaternion under a change of
	/// basis is <c>M R M^-1</c> — negating components happens to work only for maps that are
	/// their own inverse, and M is not one (applying it twice gives <c>(x, -y, -z)</c>).
	/// </summary>
	private static Transform3D ToGodot(Quaternion rotation, Vector3 guestTranslation,
		Vector3 guestScale)
	{
		float lengthSquared = rotation.LengthSquared();
		Basis basis = float.IsFinite(lengthSquared) && lengthSquared > 1e-8f
			? new Basis(rotation.Normalized())
			: Basis.Identity;

		basis = MeshMap * basis * MeshMapInverse;

		// THE SCALE IS THE ONE PART THAT MUST NOT PICK UP THE MAP'S SIGN, and it did.
		//
		// M sends y to -z, so a POSITION's third component flips — that is what Swizzle is
		// for and it is right for translations. A scale is not a position: conjugating it
		// gives `M diag(s) M^-1 = diag(sx, sz, sy)`, the axes permuted and nothing negated.
		// Swizzling it instead turned a unit scale into (1, 1, -1), which is a mirror, and
		// left EVERY bone with a determinant of -1. Measured after the fix: every one of the
		// 5,619 bones in a region reports a scale of 1, so the swizzle was doing nothing but
		// the damage.
		var scale = new Vector3(guestScale.X, guestScale.Z, guestScale.Y);

		// Finite or nothing. A single NaN or infinity in one bone propagates through the
		// parent chain and takes every descendant with it, which is indistinguishable from a
		// bad offset by eye and trivially distinguishable here.
		Vector3 translation = Swizzle(guestTranslation);
		if (!scale.IsFinite() || !translation.IsFinite())
		{
			return Transform3D.Identity;
		}

		// ScaledLocal, not Scaled. The element is quaternion THEN scale, so the scale belongs
		// inside the rotation — `R * diag(s)`, the bone's own axes. Godot's `Scaled`
		// premultiplies (`diag(s) * R`) and scales along the PARENT's axes instead, which is
		// silently identical for the uniform scales these rigs carry and wrong for the rest.
		basis = basis.ScaledLocal(scale);
		return new Transform3D(basis, translation);
	}

}
