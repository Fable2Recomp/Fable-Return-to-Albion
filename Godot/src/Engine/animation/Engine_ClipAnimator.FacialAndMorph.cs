using System;
using System.Collections.Generic;
using Godot;
using Refii.Host;

namespace Refii.Animations;

public sealed partial class Engine_ClipAnimator
{

	public const string FacialDistanceKey = "anim_facial_distance";

	public const float DefaultFacialDistance = 15.0f;

	internal static float? FacialDistanceOverride;

	private static float _cachedFacialDistance = DefaultFacialDistance;

	/// <summary>Distance cutoff (metres) for streaming F2 facial bone quaternions.</summary>
	public static float ReadFacialDistance()
	{
		if (FacialDistanceOverride is { } forced)
		{
			return Math.Clamp(forced, 0f, 60f);
		}

		int gen = Refii.Core.Engine_Switches.Generation;
		if (gen == _facialDistGen)
		{
			return _cachedFacialDistance;
		}

		float dist = DefaultFacialDistance;
		try
		{
			dist = Math.Clamp(
				Refii.Core.Engine_RefiiConfig.Float(
					Refii.Core.Engine_RefiiConfig.Read(out _), FacialDistanceKey, DefaultFacialDistance),
				0f, 60f);
		}
		catch (Exception)
		{
			dist = DefaultFacialDistance;
		}

		_cachedFacialDistance = dist;
		System.Threading.Volatile.Write(ref _facialDistGen, gen);
		return dist;
	}

	/// <summary>Pure distance cutoff predicate against <see cref="Refii.Core.Engine_Views.Primary"/> eye.</summary>
	public static bool ShouldStreamFacialQuats(bool hasFacialRig, float distanceSqToPrimaryEye, float facialDistance) =>
		hasFacialRig &&
		facialDistance > 0f &&
		float.IsFinite(distanceSqToPrimaryEye) &&
		distanceSqToPrimaryEye <= facialDistance * facialDistance;

	public bool HasFacialRig => _hasFacialRig;

	private readonly bool _hasFacialRig;

	private readonly bool[] _isFacialBone;

	/// <summary>
	/// The facial bones of a rig, as <paramref name="rig"/>'s face names them
	/// (<see cref="Engine_TitleRig.FaceRig"/>): every bone under the face root, else the head, that
	/// carries the face's prefix and hangs off no non-facial branch. All false, every bone -1, when
	/// the title has no face.
	/// </summary>
	public static bool[] ComputeFacialBoneMask(
		Engine_TitleRig rig,
		ReadOnlySpan<string> boneNames,
		ReadOnlySpan<int> boneParents,
		out int headBone,
		out int faceRootBone,
		out int jawBone,
		out int leftEyeBone,
		out int rightEyeBone)
	{
		int bones = boneNames.Length;
		var mask = new bool[bones];
		headBone = -1;
		faceRootBone = -1;
		jawBone = -1;
		leftEyeBone = -1;
		rightEyeBone = -1;
		if (rig.Face is not { } face)
		{
			return mask;
		}

		for (int b = 0; b < bones; ++b)
		{
			string name = boneNames[b];
			if (rig.Is(name, Engine_TitleRig.RigRole.Head))
			{
				headBone = b;
			}
			else if (rig.Is(name, Engine_TitleRig.RigRole.FaceRoot))
			{
				faceRootBone = b;
			}
			else if (rig.Is(name, Engine_TitleRig.RigRole.Jaw))
			{
				jawBone = b;
			}
			else if (rig.Is(name, Engine_TitleRig.RigRole.LeftEye))
			{
				leftEyeBone = b;
			}
			else if (rig.Is(name, Engine_TitleRig.RigRole.RightEye))
			{
				rightEyeBone = b;
			}
		}

		int facialAnchor = faceRootBone >= 0 ? faceRootBone : headBone;
		if (facialAnchor < 0)
		{
			return mask;
		}

		for (int b = 0; b < bones; ++b)
		{
			if (b == headBone)
			{
				continue;
			}

			string boneName = boneNames[b];
			if (!boneName.StartsWith(face.BonePrefix, StringComparison.OrdinalIgnoreCase) &&
				b != faceRootBone)
			{
				continue;
			}

			bool underAnchor = false;
			bool nonFacialBranch = false;
			int p = b;
			while (p >= 0 && p < boneParents.Length)
			{
				if (p == facialAnchor)
				{
					underAnchor = true;
					break;
				}

				string pName = boneNames[p];
				foreach (string branch in face.NonFacialBranches)
				{
					if (pName.Contains(branch, StringComparison.OrdinalIgnoreCase))
					{
						nonFacialBranch = true;
						break;
					}
				}

				if (nonFacialBranch)
				{
					break;
				}

				p = boneParents[p];
			}

			if (underAnchor && !nonFacialBranch)
			{
				mask[b] = true;
			}
		}

		return mask;
	}

	public Engine_ClipAnimator(
		Skeleton3D skeleton,
		string skeletonName,
		int[] modelToGuest,
		Quaternion[]? clipRestRotation = null,
		Vector3[]? clipRestPosition = null)
	{
		_skeleton = skeleton;
		_skeletonName = skeletonName;
		_modelToGuest = modelToGuest;
		_titleRig = Refii.Core.Engine_TitleGame.Active.Rig;
		int bones = skeleton.GetBoneCount();
		_finalPosition = new Vector3[bones];
		_finalRotation = new Quaternion[bones];
		_finalScale = new Vector3[bones];
		System.Array.Fill(_finalScale, Vector3.One);
		int guestCount = 0;
		foreach (int g in modelToGuest)
		{
			guestCount = Math.Max(guestCount, g + 1);
		}

		_guestToModel = new int[guestCount];
		System.Array.Fill(_guestToModel, -1);
		for (int b = 0; b < modelToGuest.Length; ++b)
		{
			if (modelToGuest[b] >= 0)
			{
				_guestToModel[modelToGuest[b]] = b;
			}
		}

		_rotation = new Quaternion[bones];
		_position = new Vector3[bones];
		_rotationWeight = new float[bones];
		_positionWeight = new float[bones];
		_layerRotation = new Quaternion[bones];
		_layerPosition = new Vector3[bones];
		_layerRotationWeight = new float[bones];
		_layerPositionWeight = new float[bones];
		_scale = new Vector3[bones];
		_scaleWeight = new float[bones];
		_layerScale = new Vector3[bones];
		_layerScaleWeight = new float[bones];
		_clipScale = new Vector3[bones];
		System.Array.Fill(_clipScale, Vector3.One);
		_boneEverClipScaled = new bool[bones];
		_handover = new Engine_CrossfadeHandover(bones);
		_restRotation = new Quaternion[bones];
		_restPosition = new Vector3[bones];
		_parents = new int[bones];
		var boneNames = new string[bones];
		bool useClipRest = clipRestRotation is not null && clipRestPosition is not null &&
			clipRestRotation.Length == bones && clipRestPosition.Length == bones;
		for (int b = 0; b < bones; ++b)
		{
			if (useClipRest)
			{
				_restRotation[b] = clipRestRotation![b];
				_restPosition[b] = clipRestPosition![b];
			}
			else
			{
				Transform3D rest = skeleton.GetBoneRest(b);
				_restRotation[b] = rest.Basis.GetRotationQuaternion();
				_restPosition[b] = rest.Origin;
			}
			_parents[b] = skeleton.GetBoneParent(b);
			string boneName = skeleton.GetBoneName(b);
			boneNames[b] = boneName;
		}

		_isFacialBone = ComputeFacialBoneMask(
			_titleRig,
			boneNames,
			_parents,
			out _headBone,
			out _faceRootBone,
			out _jawBone,
			out _leftEyeBone,
			out _rightEyeBone);
		_hasFacialRig = _jawBone >= 0 && (_leftEyeBone >= 0 || _rightEyeBone >= 0);
		_isCharacterRig = IsCharacterRigShape(_hasFacialRig, bones);

		_hipBone = _titleRig.Bone(boneNames, Engine_TitleRig.RigRole.Hip);
		_hipCompensates = HipCompensation(
			_hipBone, _titleRig.Bone(boneNames, Engine_TitleRig.RigRole.SpineControl), _parents, modelToGuest,
			out _hipChildren);

		_boneCandidates = Engine_AnimBuilder.BoneCandidates(skeleton);
	}

	private void RegisterFacialBonesIfNeeded(Refii.Entities.Engine_EntitySkeleton? rig)
	{
		if (!_hasFacialRig || rig is null || rig.SkeletonKey == 0ul ||
			rig.GuestParents is not { } gp ||
			!Refii.Entities.Engine_EntitySkeleton.TryMarkFacialSkeletonRegistered(rig.SkeletonKey))
		{
			return;
		}

		int bones = _parents?.Length ?? _skeleton.GetBoneCount();
		Span<HostBridge.FacialBonePair> pairs = stackalloc HostBridge.FacialBonePair[64];
		int pairCount = 0;
		for (int b = 0; b < bones && pairCount < pairs.Length; ++b)
		{
			if (!_isFacialBone[b])
			{
				continue;
			}
			int gb = b < _modelToGuest.Length ? _modelToGuest[b] : -1;
			if (gb <= 0 || gb >= gp.Length)
			{
				continue;
			}
			int p = gp[gb];
			if (p < 0 || p >= gp.Length)
			{
				continue;
			}
			pairs[pairCount++] = new HostBridge.FacialBonePair
			{
				GuestBone = (ushort)gb,
				ParentGuestBone = (short)p,
			};
		}

		if (pairCount > 0)
		{
			HostBridge.RegisterFacialBones(rig.SkeletonKey, pairs[..pairCount]);
		}
	}

	/// <summary><see cref="Apply"/>'s last part, on the main thread: the folded pose onto the skeleton.</summary>
	public void Write()
	{
		// Fold may run off the main thread, and FrameWork is main-thread owned: only the write is timed.
		long workAt = System.Diagnostics.Stopwatch.GetTimestamp();
		int bones = _foldBones;
		float alpha = _foldAlpha;
		float topShare = _foldTopShare;
		int restBones = _foldRestBones;
		if (_foldShareStep > LargestShareStep)
		{
			LargestShareStep = _foldShareStep;
		}

		// One crossing per bone, and only for bones that moved. The pose is handed over whole
		// (Godot decomposes it back; `ScaledLocal` is its rotation-then-scale composition). A
		// write is a marshalled call that also dirties the skeleton for the render thread, so
		// an unchanged bone is skipped.
		if (_written.Length != bones)
		{
			_written = new Transform3D[bones];
			_writtenRotation = new Quaternion[bones];
			_writtenPosition = new Vector3[bones];
			_hasWritten = false;
		}

		int movedBones = 0;
		float moved = 0f;
		bool watched = Address != 0u && Address == WatchAddress;

		// THE SHADOW SKELETON TAKES THE SAME BONES, ON GUEST FRAMES (every frame for a principal).
		// Between guest frames the body takes interpolated writes the shadow skips, so a per-bone
		// dirty bitset tracks which bones actually diverged since the last shadow mirror.
		bool shadowNow = Refii.Entities.Engine_ShadowSkeletons.WriteNow(_skeleton, out Skeleton3D? shadow);
		if (shadowNow)
		{
			ulong shadowId = shadow!.GetInstanceId();
			if (shadowId != _lastShadowId)
			{
				_lastShadowId = shadowId;
				_shadowNeedsFullSync = true;
			}
		}
		bool shadowAll = shadowNow && _shadowNeedsFullSync;
		EnsureBitCapacity(ref _shadowDirty, bones);
		// The skeleton takes rotation and translation; the scale binds through the skin (see
		// ApplyMorph), and only when the record was re-read. See SkinScale for which of the
		// morph factor (`_finalScale`) and the guest's stated lane (Engine_EntitySkeleton.GuestScale)
		// a bone binds with.
		if (Rig is { } rig && (_scaleDirty || rig.FoldedCaptures != _laneCapturesSeen))
		{
			_skinScale ??= new Vector3[bones];
			if (_skinScale.Length != bones)
			{
				_skinScale = new Vector3[bones];
			}

			// The record each lane was folded with is the rig's, paired when the lane was taken;
			// no lane yet binds the record alone.
			_laneCapturesSeen = rig.FoldedCaptures;
			for (int b = 0; b < bones; ++b)
			{
				_skinScale[b] = ResolveSkinScale(
					_boneEverClipScaled[b],
					_laneCapturesSeen,
					rig.FoldedLane(b),
					rig.FoldedRecord(b),
					_finalScale[b]);
			}

			rig.SetBoneScales(_skinScale);
			_scaleDirty = false;
		}

		for (int b = 0; b < bones; ++b)
		{
			bool dirtyShadowBone = shadowNow && (shadowAll || HasBit(_shadowDirty, b));
			// The same rotation and translation the written pose was built from build the same
			// pose, which IsEqualApprox would find unchanged: skipped without building it.
			if (_hasWritten && SameRawPose(_finalRotation[b], _finalPosition[b], _writtenRotation[b], _writtenPosition[b]))
			{
				if (dirtyShadowBone)
				{
					shadow!.SetBonePose(b, _written[b]);
				}
				else
				{
					++SkippedBoneWrites;
				}
				continue;
			}

			var pose = new Transform3D(new Basis(_finalRotation[b]), _finalPosition[b]);
			bool unchanged = _hasWritten && pose.IsEqualApprox(_written[b]);
			if (unchanged && !dirtyShadowBone)
			{
				++SkippedBoneWrites;
				continue;
			}

			if (!unchanged)
			{
				if (watched && _hasWritten)
				{
					moved += _written[b].Origin.DistanceTo(pose.Origin);
				}

				_written[b] = pose;
				_writtenRotation[b] = _finalRotation[b];
				_writtenPosition[b] = _finalPosition[b];
				++movedBones;
				_skeleton.SetBonePose(b, pose);
				if (!shadowNow)
				{
					SetBit(_shadowDirty, b);
				}
			}

			if (shadowNow)
			{
				shadow!.SetBonePose(b, pose);
			}
		}

		if (shadowNow)
		{
			Array.Clear(_shadowDirty);
			_shadowNeedsFullSync = false;
		}

		if (watched && _hasWritten)
		{
			NoteWatch(moved, alpha, topShare, _channels.Count, movedBones);
		}

		FrameWork.Lap(3, ref workAt);
		_hasWritten = true;
		_writtenChannelCount = _channels.Count;
		foreach (Channel c in _channels.Values)
		{
			c.WrittenTime = c.Time;
			c.WrittenWeight = c.Weight;
			c.WrittenOrder = c.Order;
			c.HasWritten = true;
		}

		LastMovedBones = movedBones;
		_wroteFrame = Refii.Core.Engine_ProcessFrame.Current;
		BoneWrites += movedBones;
		if (movedBones != 0)
		{
			SkeletonsWritten++;
		}

		// The readout that says whether a rig is in bind pose BY CONSTRUCTION: bones no live
		// channel covered are written as rest, so a frame with most bones here is a T pose.
		LastRestBones = restBones;
		LastTopKey = _foldTopKey;
		LastTopShare = topShare;
		LastChannels = _channels.Count;
		if (restBones * 2 > bones)
		{
			++MostlyRestFrames;
			ulong nowMs = Godot.Time.GetTicksMsec();
			if (RestLogs < 24 && nowMs - _lastRestLogMs > 3000)
			{
				++RestLogs;
				_lastRestLogMs = nowMs;
				var table = new System.Text.StringBuilder();
				foreach (Channel c in _channels.Values)
				{
					table.Append($" [{c.Leaf.Key:X8} uid {c.Leaf.Uid} pri {c.Leaf.Priority} trk {c.Leaf.Track}" +
						$" w {c.Weight:0.00}->{c.TargetWeight:0.00} {(c.Leaf.Overlay ? "OVL" : "PRI")}" +
						$"{(c.Leaf.Additive ? " add" : "")} mask {c.Leaf.Mask:X8} pm {c.Leaf.PriorityMask:X}" +
						$" seen {c.Seen} tracks {c.Built.Animation?.GetTrackCount() ?? c.Built.RotationTrack.Length}]");
				}

				GD.Print($"[rig-rest] '{_skeleton.Name}' {restBones}/{bones} rest, top {LastTopKey:X8} share {topShare:0.00} overlays {_overlays.Count}:{table}");
			}
		}

		++ClipDrivenFrames;
		++Driven;
		LastFallback = string.Empty;
	}

	private void TakeStatedPose(float dt, int bones)
	{
		if (!_hasFacialRig)
		{
			_faceStated = false;
			return;
		}

		if (!_faceStated || dt <= 0f || _faceEntity != _entity)
		{
			return;
		}

		int count = Math.Min(bones, _faceRotation.Length);
		float blend = Mathf.Clamp(1f - Mathf.Exp(-18f * dt), 0f, 1f);
		for (int b = 0; b < count; ++b)
		{
			if (_faceHas[b])
			{
				_faceRotation[b] = _faceRotation[b].Slerp(_faceTarget[b], blend).Normalized();
			}
		}
	}

	private uint _zeroMorphRetryBudget = 3u;
	private ulong _lastZeroMorphRetryGuestFrame = ulong.MaxValue;

	/// <summary>The morph record, re-read on first bind or when invalidated by appearance dirty / morph preview.</summary>
	private void RefreshMorph(int bones)
	{
		// Host-ownership contract: avoid 1 Hz idle polling of GetEntityMorphState across every
		// active NPC; only re-read when invalidated (first bind, appearance dirty, or hero preview),
		// allowing up to 3 guest-frame settle retries if initial bind read 0 before CommitSkeletalMorphs ran.
		bool retryUncommitted = !_morphDirty && _lastMorphState == 0ul && _zeroMorphRetryBudget > 0u;
		if (retryUncommitted)
		{
			ulong guestFrame = Refii.Core.Engine_GuestFrame.Frame;
			if (guestFrame == _lastZeroMorphRetryGuestFrame)
			{
				retryUncommitted = false;
			}
			else
			{
				_lastZeroMorphRetryGuestFrame = guestFrame;
				--_zeroMorphRetryBudget;
			}
		}

		if (!_morphDirty && !retryUncommitted && _morphOffset.Length == bones)
		{
			return;
		}

		_morphDirty = false;
		_morphReadAt = Time.GetTicksMsec() / 1000.0;
		ulong morphState = HostBridge.GetEntityMorphState(_entity, out float morphHeight);
		if (morphState != 0ul)
		{
			_zeroMorphRetryBudget = 0u;
		}
		if (morphState == _lastMorphState && _morphOffset.Length == bones)
		{
			return;
		}

		_lastMorphState = morphState;
		if (_morphOffset.Length != bones)
		{
			_morphOffset = new Vector3[bones];
			_morphScale = new Vector3[bones];
		}

		System.Array.Fill(_morphOffset, Vector3.Zero);
		System.Array.Fill(_morphScale, Vector3.One);
		_hasMorph = false;
		_scaleDirty = true;
		_morphHeightBone = -1;
		if (morphState == 0ul)
		{
			_morphHeight = 0f;
			return;
		}

		_morphHeight = morphHeight;
		foreach (HostBridge.GuestBoneMorph m in HostBridge.GetBoneMorph(_entity))
		{
			int model = m.Bone >= 0 && m.Bone < _guestToModel.Length ? _guestToModel[m.Bone] : -1;
			if (model < 0 || model >= bones)
			{
				continue;
			}

			if (m.Bone == 1 && _morphHeight > 0f)
			{
				_morphHeightBone = model;
				_hasMorph = true;
			}

			_morphOffset[model] = Engine_AnimSkeleton.ToYUp(m.Offset);
			_morphScale[model] = Engine_AnimSkeleton.ToYUp(m.Scale).Abs();
			if (m.Offset.LengthSquared() > 1e-10f || (m.Scale - Vector3.One).LengthSquared() > 1e-10f)
			{
				_hasMorph = true;
			}
		}
	}

	/// <summary>
	/// Guest <c>sub_821E5AC0</c> (called unconditionally from <c>sub_82208040</c> @ <c>0x822081A8</c>
	/// before <c>sub_821F58D8</c> composes R+T): multiplies each child bone's local translation
	/// component-wise by its parent bone's local scale.
	/// </summary>
	internal static void ApplyParentScaleToPositions(
		ReadOnlySpan<int> parents,
		ReadOnlySpan<Vector3> parentScales,
		Span<Vector3> positions)
	{
		int count = Math.Min(parents.Length, positions.Length);
		for (int b = 0; b < count; ++b)
		{
			int parent = parents[b];
			if ((uint)parent < (uint)parentScales.Length)
			{
				positions[b] *= parentScales[parent];
			}
		}
	}

	private void ApplyMorph(int bones)
	{
		if (!_hasMorph)
		{
			if (_hasClipScale || _lastHadClipScale)
			{
				if (_hasClipScale)
				{
					ApplyParentScaleToPositions(
						_parents!.AsSpan(0, bones),
						_clipScale.AsSpan(0, bones),
						_finalPosition.AsSpan(0, bones));
				}

				for (int b = 0; b < bones; ++b)
				{
					Vector3 nextScale = _clipScale[b];
					if (_finalScale[b] != nextScale)
					{
						_finalScale[b] = nextScale;
						_scaleDirty = true;
					}
				}
				_lastHadClipScale = _hasClipScale;
			}
			else if (_morphWasApplied)
			{
				System.Array.Fill(_finalScale, Vector3.One);
				_scaleDirty = true;
			}

			_morphWasApplied = false;
			return;
		}

		// THE GUEST'S ORDER (`sub_821F2C78`): the record first — `t += off / parent.s` and
		// `s *= sc` per entry (`sub_822BF9B8`) — then the pre-pass that multiplies every
		// child's LOCAL translation by its parent's own scale, lane-wise (`sub_821E5AC0`), and
		// only then the compose, which carries rotation and translation and never a scale
		// (`sub_821F58D8`). Net translation `t * s_parent + off`; the bone's scale is its OWN
		// and reaches the skin matrix alone (`sub_8222E1C0`), so it goes to the skin bind
		// through the rig (`Engine_EntitySkeleton.SetBoneScales`), never into the skeleton,
		// whose parent chain would inherit it. Model order is parent-before-child, so a
		// parent's scale is final before its children read it.
		for (int b = 0; b < bones; ++b)
		{
			int parent = _parents![b];
			Vector3 parentScale = parent >= 0
				? (_hasClipScale ? _morphScale[parent] * _clipScale[parent] : _morphScale[parent])
				: Vector3.One;
			Vector3 offset = _morphOffset[b];
			Vector3 t = _finalPosition[b];
			if (b == _morphHeightBone)
			{
				// Guest (t.x*h, t.y*h, t.z + off.z), no parent divide; its z is up, Y here.
				t = new Vector3(t.X * _morphHeight, t.Y + offset.Y, t.Z * _morphHeight);
				_finalPosition[b] = t * parentScale;
			}
			else if (parent >= 0)
			{
				_finalPosition[b] = (t * parentScale) + offset;
			}

			Vector3 combined = _hasClipScale ? _morphScale[b] * _clipScale[b] : _morphScale[b];
			if (_finalScale[b] != combined)
			{
				_finalScale[b] = combined;
				_scaleDirty = true;
			}
		}

		_lastHadClipScale = _hasClipScale;
		_morphWasApplied = true;
	}

	/// <summary>
	/// The rig this animator poses, when it has one: the bone scales go to its skin. Null
	/// when the animator drives a bare skeleton (the editor), where the scale has nowhere to go.
	/// </summary>
	public Refii.Entities.Engine_EntitySkeleton? Rig
	{
		get => _rig;
		set
		{
			if (!ReferenceEquals(_rig, value) &&
				value?.ClipRestRotation is { } clipRestRotation &&
				value.ClipRestPosition is { } clipRestPosition &&
				clipRestRotation.Length == _restRotation.Length &&
				clipRestPosition.Length == _restPosition.Length)
			{
				System.Array.Copy(clipRestRotation, _restRotation, _restRotation.Length);
				System.Array.Copy(clipRestPosition, _restPosition, _restPosition.Length);
			}
			_rig = value;
			RegisterFacialBonesIfNeeded(value);
		}
	}

}
