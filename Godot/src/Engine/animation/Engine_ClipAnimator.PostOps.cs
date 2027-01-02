using System;
using System.Collections.Generic;
using Godot;
using Refii.Host;

namespace Refii.Animations;

public sealed partial class Engine_ClipAnimator
{

	/// <summary>
	/// <see cref="Apply"/>'s first part, on the main thread: reads the guest's records, steps the
	/// channels and answers exactly as Apply does. <paramref name="fold"/> says a pose is due:
	/// then <see cref="Fold"/> (any thread) and <see cref="Write"/> (main thread) finish it, and
	/// everything the fold reads from the guest has been read here.
	/// </summary>
	public bool Begin(uint entity, bool writeBones, out bool fold)
	{
		fold = false;
		IsSettled = false;
		// Already in this pass's batch (its fold may be running): the same pose is on its way.
		if (_inBatch)
		{
			return true;
		}

		_entity = entity;
		if (!Alive)
		{
			LastFallback = "skeleton freed";
			return false;
		}

		// READ ONCE PER GUEST FRAME. Between two guest frames the guest's records read the same —
		// unless its next step lands part-way through this host frame, and then the weight pair
		// read here belongs to a tick the frame's stamp (Engine_TickClock) has not seen. The read
		// taken on the frame the guest frame changed is the one that matches its stamp.
		uint guestFrame = Refii.Core.Engine_GuestFrame.Frame;
		if (guestFrame == 0u || guestFrame != _readFrame || entity != _readEntity)
		{
			if (entity != _readEntity)
			{
				_transientEmptyTicks = 0;
				_transientEmptyGuestFrame = 0u;
				ResetClipScaleOwnership();
			}

			_readCount = HostBridge.GetEntityAnimState(entity, _read, out _readFlags);
			_readFrame = guestFrame;
			_readEntity = entity;
			_batchAnimPrimed = true;
		}

		_leaves.Clear();
		_leaves.AddRange(_read);
		uint flags = _readFlags;
		int count = DelayNetworkLeaves(_readCount);
		// Only a procedural layer the clips cannot express (dog paw/look IK, component 97)
		// keeps the pose feed; the byte at +576 reads 1 on ordinary rigs and means nothing here.
		if ((flags & 2) != 0)
		{
			_transientEmptyTicks = 0;
			++FallbackProcedural;
			LastFallback = "procedural";
			return false;
		}

		// A RAGDOLL IS THE GUEST'S POSE. Flag 8 is the ragdoll object in mode 3 or 4, the modes
		// `sub_8257DBC0` copies the Havok bodies back over the bones for; the record list is no
		// longer what the body does. The pose feed carries that pose; clips must not fold over it.
		if ((flags & 8) != 0)
		{
			_transientEmptyTicks = 0;
			++FallbackRagdoll;
			LastFallback = "ragdoll";
			return false;
		}

		if (count == 0 || !Engine_AnimCatalog.EnsureLoaded())
		{
			if (count == 0 && Engine_AnimCatalog.EnsureLoaded())
			{
				if (!IsCharacterRig && (_hasWritten || Rig is { HasAppliedPose: true, IsSettled: true }))
				{
					IsSettled = true;
					LastMovedBones = 0;
					LastFallback = string.Empty;
					_wroteFrame = Refii.Core.Engine_ProcessFrame.Current;
					return true;
				}

				if (guestFrame == 0u || guestFrame != _transientEmptyGuestFrame)
				{
					_transientEmptyGuestFrame = guestFrame;
					++_transientEmptyTicks;
				}

				if (ShouldHoldCharacterOnTransientEmpty(
					IsCharacterRig, _hasWritten, _channels.Count, flags, _transientEmptyTicks))
				{
					LastFallback = string.Empty;
					_wroteFrame = Refii.Core.Engine_ProcessFrame.Current;
					++HeldNoPrimaryFrames;
					return true;
				}
			}
			++FallbackNoLeaves;
			LastFallback = count == 0 ? "no leaves" : "catalog not loaded";
			return false;
		}

		_transientEmptyTicks = 0;

		// The frame's instant, not this rig's, so every rig samples at the same time.
		ulong now = Refii.Entities.Engine_DrawnFrame.NowUsec;
		float frameDt = _lastFrameUsec == 0UL || now <= _lastFrameUsec
			? 0f
			: Mathf.Min((now - _lastFrameUsec) * 1e-6f, 0.25f);
		_lastFrameUsec = now;
		// One counter for every stamp: the clip playhead rides the same game tick the poses and
		// placements do. `dword_83319650` skips (`821d46e8` branches past its own increment).
		uint tick = Refii.Core.Engine_TickClock.GuestGameTick;
		int bones = _parents?.Length ?? _skeleton.GetBoneCount();

		// THE PARENT TABLE IS TOPOLOGY, NOT STATE. `GetBoneParent` is a crossing into the engine
		// and it was called once per bone in four separate loops of this method, every apply, for
		// every rig — hundreds of calls per character per frame to read a table that cannot change
		// while the skeleton exists. Read once, held here.
		if (_parents is null || _parents.Length != bones)
		{
			_parents = new int[bones];
			for (int b = 0; b < bones; ++b)
			{
				_parents[b] = _skeleton.GetBoneParent(b);
			}
		}

		// EVENTS IN: every stated leaf finds or starts its channel and sets its target.
		_activeRecordUids.Clear();
		_seenRecordUids.Clear();
		foreach (Channel c in _channels.Values)
		{
			if (c.Weight > 1e-4f || c.Seen)
			{
				_activeRecordUids.Add(c.Leaf.Uid);
			}
			c.Seen = false;
		}

		// The world's draw point, read once: every clip on the rig is steered toward it.
		double drawTick = Refii.Entities.Engine_DrawnFrame.DrawTick;
		bool cutsceneActive = Refii.Camera.Engine_CutsceneShot.Holds(HostBridge.IsInGame);
		int order = -1;
		bool hadPendingClip = false;
		_keyOccurrences.Clear();
		foreach (HostBridge.GuestAnimLeaf leaf in _leaves)
		{
			++order;

			// The pump does not check the guest's floats: a leaf read while its record is torn
			// down can carry NaN weight or time, and MoveToward throws on NaN. Such a leaf is
			// not seen this frame, so its channel ramps out.
			if (!float.IsFinite(leaf.Weight) || !float.IsFinite(leaf.Time))
			{
				++SkippedNonFiniteLeaves;
				continue;
			}
			Built? built = Ensure(leaf.Key, out bool pendingClip);
			if (built is null)
			{
				if (pendingClip)
				{
					hadPendingClip = true;
					continue;
				}
				++FallbackUnknownClip;
				LastFallback = $"unknown clip {leaf.Key:X8}";
				return false;
			}

			_seenRecordUids.Add(leaf.Uid);
			ulong baseKey = PlayheadKey(leaf);
			int occ = _keyOccurrences.TryGetValue(baseKey, out int seen) ? seen : 0;
			_keyOccurrences[baseKey] = occ + 1;
			var key = new ChannelKey(leaf.Uid, leaf.Key, occ);
			if (_channels.TryGetValue(key, out Channel? channel) &&
				(channel.Seen || !CanReuseUnseenChannel(
					channel.StatedTime, leaf.PreviousTime, leaf.Time,
					built.Length, leaf.Loop, built.IsStatic)))
			{
				channel = null;
			}

			if (channel is null)
			{
				float bestDiff = float.MaxValue;
				foreach ((ChannelKey ck, Channel cand) in _channels)
				{
					if (ck.Uid == leaf.Uid && ck.Clip == leaf.Key && !cand.Seen &&
						cand.Leaf.Additive == leaf.Additive && cand.Leaf.Overlay == leaf.Overlay &&
						CanReuseUnseenChannel(
							cand.StatedTime, leaf.PreviousTime, leaf.Time,
							built.Length, leaf.Loop, built.IsStatic))
					{
						float diff = Mathf.Abs(cand.StatedTime - leaf.PreviousTime);
						if (diff < bestDiff)
						{
							bestDiff = diff;
							channel = cand;
						}
					}
				}

				if (channel is null)
				{
					int freeAt = occ;
					while (_channels.ContainsKey(new ChannelKey(leaf.Uid, leaf.Key, freeAt)))
					{
						++freeAt;
					}
					key = new ChannelKey(leaf.Uid, leaf.Key, freeAt);
					channel = new Channel
					{
						Leaf = leaf, Built = built, StatedTime = leaf.Time, Time = leaf.Time,
						Weight = 0f, LastUsec = now,
					};
					_channels[key] = channel;
				}
			}
			else
			{
				// Check if another unseen slot for the same (Uid, Key) is a much closer playhead match
				// (happens when the guest inserts a new self-crossfade leaf at index 0 and shifts the
				// older playing leaf to index 1).
				float curDiff = Mathf.Abs(channel.StatedTime - leaf.PreviousTime);
				if (curDiff > 0.1f)
				{
					foreach ((ChannelKey ck, Channel cand) in _channels)
					{
						if (ck.Uid == leaf.Uid && ck.Clip == leaf.Key && !cand.Seen &&
							cand.Leaf.Additive == leaf.Additive && cand.Leaf.Overlay == leaf.Overlay &&
							CanReuseUnseenChannel(
								cand.StatedTime, leaf.PreviousTime, leaf.Time,
								built.Length, leaf.Loop, built.IsStatic))
						{
							float diff = Mathf.Abs(cand.StatedTime - leaf.PreviousTime);
							if (diff + 0.05f < curDiff)
							{
								curDiff = diff;
								channel = cand;
							}
						}
					}
				}
			}

			// A second statement of the same occurrence cannot happen with the occurrence index
			// in the key; if it does, two playheads of one clip under one record carry weights
			// that sum to the record's, so sum them.
			if (channel.Seen)
			{
				channel.TargetWeight += leaf.Weight;

				// Assigned, not summed: both leaves belong to the same record and carry the same
				// pair. Summing it would double the denominator and halve every share.
				channel.RecordCurrent = leaf.RecordCurrent;
				channel.TargetShare = channel.RecordCurrent > 1e-5f
					? channel.TargetWeight / channel.RecordCurrent
					: 1f;
				if (leaf.Weight > channel.Leaf.Weight)
				{
					channel.Leaf = leaf;
				}

				continue;
			}

			channel.Leaf = leaf;
			channel.Seen = true;
			channel.Order = order;
			channel.TargetWeight = leaf.Weight;
			if (leaf.BlendIn > 0f) channel.BlendIn = leaf.BlendIn;
			if (leaf.BlendOut > 0f) channel.BlendOut = Mathf.Max(leaf.BlendOut, 0.15f);
			float leafShare = leaf.RecordCurrent > 1e-5f ? leaf.Weight / leaf.RecordCurrent : 1f;

			// CONTINUOUS WEIGHT & HOST-DRIVEN INTRA-RECORD SHARE INTERPOLATION (DO NOT REVERT TO RAW leaf.RecordPrevious):
			//
			// 1. Civilian NPC MoodPose*Loop Stale `record+24u` Bug in Guest (`default.xex`):
			//    Every civilian NPC carries a 160-bone `MoodPose*Loop` overlay (`MoodPoseScared1Loop`,
			//    `MoodPoseAngry1Loop`, `MoodPoseHappy1Loop`) on `controller+108u` (Track 3), whereas
			//    Guards and the Hero do not. In the Xbox 360 engine, when a mood overlay's ramp object
			//    (`step = 2/15 = 0.133333`) reaches its steady-state target weight (e.g. `record+28u =
			//    0.387514`), the guest stops stepping the ramp and leaves `record+24u` (`leaf.RecordPrevious`)
			//    permanently parked one step lower (`0.254181`) on every single subsequent game tick.
			//    Joining `channel.RecordPrevious = channel.RecordCurrent` on each new tick enforces C0
			//    continuity across tick boundaries and completely eliminates the 15 Hz sawtooth snap.
			//
			// 2. Host-Driven Intra-Record Locomotion Share (`SmoothedShare -> TargetShare`):
			//    When a character walks or steers, multiple clips inside the same primary record
			//    (`WalkFootstep` + `WalkFootstepMirror` / `WalkFootstepTurn*`, blend node types 1/2/6)
			//    trade `leaf.Weight` while the parent record's weight stays `1.0`. Stepping `SmoothedShare`
			//    toward `TargetShare` directly on the Host clock (`dt`) keeps intra-record footstep
			//    crossfades in phase with the Host-advanced playheads without 2-tick `pairAt` lag.
			if (channel.WeightPairTick == uint.MaxValue)
			{
				channel.WeightPairTick = tick;
				channel.HasOlder = false;
				bool recordAlreadyActive = _activeRecordUids.Contains(leaf.Uid);
				(channel.RecordPrevious, channel.SmoothedShare) = InitialChannelPair(
					recordAlreadyActive, leaf.RecordPrevious, leaf.RecordCurrent, leafShare);
				channel.RecordCurrent = leaf.RecordCurrent;
				channel.TargetShare = leafShare;
				channel.ShareStepRate = ComputeShareStepRate(channel.SmoothedShare, leafShare, channel.BlendIn);
			}
			else if (tick != channel.WeightPairTick)
			{
				channel.HasOlder = tick == channel.WeightPairTick + 1u;
				channel.OlderPrevious = channel.RecordPrevious;
				channel.OlderCurrent = channel.RecordCurrent;
				channel.RecordPrevious = channel.RecordCurrent;
				channel.RecordCurrent = leaf.RecordCurrent;
				channel.TargetShare = leafShare;
				channel.ShareStepRate = ComputeShareStepRate(channel.SmoothedShare, leafShare, channel.BlendIn);
				channel.WeightPairTick = tick;
			}
			else
			{
				channel.RecordCurrent = leaf.RecordCurrent;
				channel.TargetShare = leafShare;
			}

			ObservePlayhead(channel, leaf, tick, drawTick, !IsCharacterRig && !(cutsceneActive || leaf.Priority >= 0x100));
		}

		// On the guest's ticks: a seen channel's weight and playhead are the stated per-tick
		// values drawn at the world's draw point; a vanished channel ramps out on the host clock
		// and drops. Every record's weight pair was read on `tick` — previous at tick − 1,
		// current at tick — so one alpha serves the rig. Clamped: past the pair a weight holds,
		// it never over-weights its channel.
		double pairAt = double.IsNaN(drawTick) ? 1.0 : drawTick - (tick - 1.0);
		float alpha = (float)System.Math.Clamp(pairAt, 0.0, 1.0);
		_dropped.Clear();
		float totalWeight = 0f;
		foreach ((ChannelKey key, Channel c) in _channels)
		{
			float dt = Mathf.Min((now - c.LastUsec) * 1e-6f, 0.25f);
			c.LastUsec = now;
			if (c.Seen)
			{
				float drawn = RecordWeightAt(c, pairAt);
				bool hasSibling = HasSiblingInRecord(c.Leaf.Uid, c);
				c.SmoothedShare = !hasSibling && c.TargetShare >= 0.999f
					? 1f
					: Mathf.MoveToward(c.SmoothedShare, c.TargetShare, c.ShareStepRate * dt);
				c.Weight = c.SmoothedShare * drawn;
			}
			else if (_seenRecordUids.Contains(c.Leaf.Uid) && !hadPendingClip)
			{
				// If this channel's parent record Uid is STILL active in `_seenRecordUids`, the guest
				// pruned this leaf inside the record's internal blend tree (e.g. a `Type-1` footstep
				// lerp reached `t = 1.0`). Step this unseen sibling's target share to `0f` on the Host
				// clock so it finishes ramping out smoothly while its surviving sibling ramps to `1.0`.
				if (tick != c.WeightPairTick)
				{
					c.HasOlder = tick == c.WeightPairTick + 1u;
					c.OlderPrevious = c.RecordPrevious;
					c.OlderCurrent = c.RecordCurrent;
					c.RecordPrevious = c.RecordCurrent;
					c.TargetShare = 0f;
					c.ShareStepRate = ComputeShareStepRate(c.SmoothedShare, 0f, c.BlendOut);
					c.WeightPairTick = tick;
				}
				float drawn = RecordWeightAt(c, pairAt);
				bool hasSibling = HasSiblingInRecord(c.Leaf.Uid, c);
				c.SmoothedShare = hasSibling
					? Mathf.MoveToward(c.SmoothedShare, 0f, c.ShareStepRate * dt)
					: 0f;
				c.Weight = c.SmoothedShare * drawn;
				if (ShouldDropUnseenChannelInActiveRecord(
					recordStillSeen: true, hadPendingClip: false,
					c.Weight, c.SmoothedShare))
				{
					_dropped.Add(key);
					continue;
				}
			}
			else
			{
				if (ShouldDropUnseenChannelInActiveRecord(_seenRecordUids.Contains(c.Leaf.Uid), hadPendingClip))
				{
					_dropped.Add(key);
					continue;
				}
				float rate = 1f / Mathf.Max(c.BlendOut, 0.15f);
				c.Weight = Mathf.MoveToward(c.Weight, 0f, rate * dt);
				if (c.Weight <= 1e-4f)
				{
					_dropped.Add(key);
					continue;
				}
			}

			Advance(c, dt, drawTick, !IsCharacterRig && !(cutsceneActive || c.Leaf.Priority >= 0x100));
			if (!c.Leaf.Additive)
			{
				totalWeight += c.Weight;
			}
		}

		foreach (ChannelKey key in _dropped)
		{
			_channels.Remove(key);
		}

		if (totalWeight <= 1e-5f && hadPendingClip && _hasWritten)
		{
			LastFallback = string.Empty;
			return true;
		}

		// The clips are current now; the pose is the expensive half and the caller may not want
		// it. Answering true keeps the caller on this branch — the rig IS clip-driven — so the
		// pose feed does not write over a skeleton the clips own.
		if (!writeBones)
		{
			return true;
		}

		// THE GUEST'S FOLD, IN TWO PARTS.
		//
		// PRIMARIES (`sub_82211660`, `sub_822013A8`): one record WINS by priority — first in the
		// list on a tie — and is crossfaded against the highest-weighted other primary by the
		// winner's OWN weight, with the guest's short-circuits at 0.0167 and 0.9833. It is not a
		// normalised sum. Every bone the winner's clip lacks is the skeleton rest pose
		// (`sub_822351B0` copies skel+144), which is what a primary is for: the whole body.
		//
		// OVERLAYS (`sub_82232BF8`, `sub_8220CB18`): the second list, sorted by track then
		// priority, each gated by its priority bitmask against the winner's priority, and
		// composited PER BONE: `wb = mask[bone]/255 * weight`, rotation slerp, translation lerp.
		// A zero mask byte leaves the bone as the primaries left it. Folding these as primaries
		// was the T pose: a wave or a speech clip covers the arms or the face, and every other
		// bone went to rest while the placement kept walking.
		// A HARD CUT SNAPS. A primary that appears in the same tick its predecessor vanished
		// has nothing to crossfade from; its channel is born at weight 0 and eases up, and for
		// that first frame no primary carries weight — so no top, no overlays, and every bone
		// written as rest. That was the one-frame T-pose flash on each such cut (`[rig-rest]`
		// logged `w 0.00->1.00 PRI` on every one). The guest's record is at its full weight on
		// that tick, so the host's channel is too.
		bool anyPrimaryWeight = false;
		Channel? loudest = null;
		foreach (Channel c in _channels.Values)
		{
			if (c.Leaf.Additive || c.Leaf.Overlay)
			{
				continue;
			}

			if (c.Weight > 1e-5f)
			{
				anyPrimaryWeight = true;
				break;
			}

			if (c.Seen && (c.TargetWeight > 1e-5f || c.Leaf.IsWinner) &&
				(loudest is null || c.Leaf.Priority > loudest.Leaf.Priority
				 || (c.Leaf.Priority == loudest.Leaf.Priority && c.Leaf.Uid < loudest.Leaf.Uid)))
			{
				loudest = c;
			}
		}

		if (!anyPrimaryWeight && loudest is not null)
		{
			float promoted = loudest.TargetWeight > 1e-5f ? loudest.TargetWeight : 1f;
			loudest.Weight = promoted;
			totalWeight += promoted;
			anyPrimaryWeight = true;
		}

		if (totalWeight <= 1e-5f)
		{
			if (!IsCharacterRig && (_hasWritten || Rig is { HasAppliedPose: true, IsSettled: true }))
			{
				IsSettled = true;
				LastMovedBones = 0;
				LastFallback = string.Empty;
				_wroteFrame = Refii.Core.Engine_ProcessFrame.Current;
				return true;
			}
			if (IsCharacterRig && _hasWritten && _channels.Count > 0)
			{
				++HeldNoPrimaryFrames;
				LastFallback = string.Empty;
				_wroteFrame = Refii.Core.Engine_ProcessFrame.Current;
				return true;
			}
			++FallbackNoLeaves;
			LastFallback = "zero weight";
			return false;
		}

		// NO PRIMARY, NO TREE. With nothing on the first list the guest builds no blend tree
		// (`sub_82211660` needs a top record) and its pose buffer keeps whatever it held; an
		// overlay alone — a mood pose ramping while the idle is between records — is not a
		// pose. Writing rest here was the last of the T-pose flashes. Hold the skeleton as it is.
		if (!anyPrimaryWeight)
		{
			++HeldNoPrimaryFrames;
			LastFallback = string.Empty;
			return true;
		}

		// SETTLED PROP & ONE-SHOT CLIP FAST PATH:
		// In crowded regions like Bowerstone Market, ~55 of the ~69 active animators are stationary
		// 4–8 bone props (doors, chests, shop signs, market stalls) holding either a non-looping
		// `Open`/`Close` clip clamped at its final keyframe or a 1-keyframe static `Idle` clip.
		// Once their pose has been written to both the live skeleton and (when present) its shadow
		// skeleton, and no channel's sampled time, weight, or list order has changed, folding on the
		// ThreadPool and calling Write() at display rate produces zero bone changes.
		if (!IsCharacterRig && !_hasFacialRig && !_handover.Settling && _hasWritten && !_scaleDirty && !_hasMorph && _postKinds == 0 &&
			_channels.Count == _writtenChannelCount && _channels.Count > 0 &&
			!(Refii.Entities.Engine_ShadowSkeletons.WriteNow(_skeleton, out _) && HasPendingShadowSync()))
		{
			bool allSettled = true;
			foreach (Channel c in _channels.Values)
			{
				if (!c.HasWritten || c.WrittenOrder != c.Order ||
					Mathf.Abs(c.Weight - c.WrittenWeight) > 1e-5f ||
					(!c.Built.IsStatic && Mathf.Abs(c.Time - c.WrittenTime) > 1e-5f))
				{
					allSettled = false;
					break;
				}
			}

			if (allSettled)
			{
				IsSettled = true;
				LastMovedBones = 0;
				_wroteFrame = Refii.Core.Engine_ProcessFrame.Current;
				return true;
			}
		}

		// What the fold reads from the guest, read now: the reads share static buffers. The mask
		// cache empties itself past its cap, so it is emptied first when this rig's would not fit.
		if (_masks.Count + _channels.Count > 64)
		{
			_masks.Clear();
		}

		foreach (Channel c in _channels.Values)
		{
			if (c.Leaf.Mask != 0u)
			{
				Mask(c.Leaf.Uid, c.Leaf.Mask);
			}
		}

		if (IsCharacterRig)
		{
			RefreshMorph(bones);
			TakePostOps(frameDt);
		}
		else
		{
			_hasMorph = false;
			_postKinds = 0;
		}

		TakeStatedPose(frameDt, bones);
		_foldBones = bones;
		_foldPairAt = pairAt;
		_foldSeconds = frameDt;
		_foldAlpha = alpha;
		_foldOnMain = false;
		foreach (Channel c in _channels.Values)
		{
			// A clip sampled through its Animation resource crosses into the engine.
			_foldOnMain |= c.Built.Animation is not null;
		}

		fold = true;
		return true;
	}

	/// <summary>
	/// The pose from the channels <see cref="Begin"/> left: the fold, overlays, morph and post-ops
	/// into the final arrays. Touches only this animator, the shared clip keys (read-only; the
	/// span cursor is a hint any value of which gives the same answer) and counters, so rigs
	/// fold in parallel.
	/// </summary>
	public void Fold()
	{
		int bones = _foldBones;
		double pairAt = _foldPairAt;
		Channel? top = null;
		float topShare = 1f;

		if (_channels.Count == 0)
		{
			_foldRestBones = bones;
			return;
		}

		if (_channels.Count == 1 && !_handover.Pending)
		{
			var e = _channels.GetEnumerator();
			if (e.MoveNext())
			{
				Channel only = e.Current.Value;
				if (!only.Leaf.Additive && !only.Leaf.Overlay && only.Weight > 1e-5f)
				{
					top = only;
					topShare = 1f;
					LastTopUid = only.Leaf.Uid;
					LastTopKey = only.Leaf.Key;
					LastTopShare = 1f;
					_lastRunnerUid = 0;
					_foldTopShare = 1f;
					_foldTopKey = only.Leaf.Key;
					_foldShareStep = 0f;
					_lastShare = 1f;
					_haveLastShare = true;
					System.Array.Clear(_rotationWeight, 0, bones);
					System.Array.Clear(_positionWeight, 0, bones);
					System.Array.Clear(_scaleWeight, 0, bones);
					_overlays.Clear();
					Sample(only.Built, only.Time, 1f, false, _rotation, _rotationWeight, _position, _positionWeight, bones, _scale, _scaleWeight);
					PostOpsApplied = ApplyPostOpsForRecord(only.Leaf.Uid, _rotation, _rotationWeight, bones);
					goto FinalizePose;
				}
			}
		}

		_recordWeight.Clear();
		_recordOrder.Clear();
		uint topUid = 0;
		int topOrder = -1;
		int topPriority = int.MinValue;
		bool haveTop = false;
		bool topSeen = false;
		foreach (Channel c in _channels.Values)
		{
			if (c.Leaf.Additive || c.Leaf.Overlay)
			{
				continue;
			}
			if (c.Weight <= 1e-5f && !c.Seen)
			{
				continue;
			}

			_recordWeight[c.Leaf.Uid] = _recordWeight.GetValueOrDefault(c.Leaf.Uid) + c.Weight;
			if (_recordOrder.TryGetValue(c.Leaf.Uid, out int seen))
			{
				_recordOrder[c.Leaf.Uid] = Mathf.Min(seen, c.Order);
			}
			else
			{
				_recordOrder[c.Leaf.Uid] = c.Order;
			}

			// TIES GO TO THE NEWEST RECORD. `sub_822013A8` walks the list back to front with a
			// strict `>` (0x82201434..7c), and records are appended at the tail, so among equal
			// priorities the record nearest the tail — the one created last — wins. The export
			// walks front to back, so "newest" is the highest list position.
			//
			// Prefer live channels seen this tick over unseen channels ramping out on the host.
			bool isBetter = false;
			if (!haveTop)
			{
				isBetter = true;
			}
			else if (c.Leaf.IsWinner != top!.Leaf.IsWinner)
			{
				isBetter = c.Leaf.IsWinner;
			}
			else if (c.Seen != topSeen)
			{
				isBetter = c.Seen;
			}
			else if (c.Leaf.Priority > topPriority || (c.Leaf.Priority == topPriority && c.Order > topOrder))
			{
				isBetter = true;
			}

			if (isBetter)
			{
				haveTop = true;
				topSeen = c.Seen;
				topUid = c.Leaf.Uid;
				topOrder = c.Order;
				topPriority = c.Leaf.Priority;
				top = c;
			}
		}

		int Order(uint uid) => _recordOrder.GetValueOrDefault(uid, int.MaxValue);

		// A TITLE THAT STATES ITS WHOLE PICK (Engine_TitleRig.StatesPartnerSet) names the top, every
		// member of its partner SET, and each one's share of the fold as its weight pair.
		bool statesPartnerSet = _titleRig.StatesPartnerSet;

		// The runner is picked deterministically: if an explicit guest IsRunner leaf exists, elect it;
		// otherwise select by weight and list order.
		//
		// Ties go to the oldest record — the guest's rule, the opposite of the winner's.
		// `sub_82237F90` scans the list head to tail with a strict `>` (0x8223803C), so among
		// equal weights the record nearest the head survives; the winner scan runs backward.
		uint runnerUid = 0;
		float runnerWeight = 0f;
		_extraRunners.Clear();
		foreach (Channel c in _channels.Values)
		{
			if (c.Leaf.Uid == topUid || c.Leaf.Additive || c.Leaf.Overlay)
			{
				continue;
			}
			if (c.Leaf.IsRunner && c.Weight > 1e-4f)
			{
				if (!statesPartnerSet)
				{
					runnerUid = c.Leaf.Uid;
					runnerWeight = _recordWeight.GetValueOrDefault(runnerUid);
					break;
				}

				// THE PARTNER IS A SET: the heaviest member names it, every member samples into it
				// at its share, and its weight is the set's sum.
				if (runnerUid == 0 || _recordWeight.GetValueOrDefault(c.Leaf.Uid) > _recordWeight.GetValueOrDefault(runnerUid))
				{
					if (runnerUid != 0)
					{
						_extraRunners.Add(runnerUid);
					}
					runnerUid = c.Leaf.Uid;
				}
				else if (c.Leaf.Uid != runnerUid)
				{
					_extraRunners.Add(c.Leaf.Uid);
				}
			}
		}

		if (statesPartnerSet && runnerUid != 0)
		{
			runnerWeight = _recordWeight.GetValueOrDefault(runnerUid);
			foreach (uint uid in _extraRunners)
			{
				runnerWeight += _recordWeight.GetValueOrDefault(uid);
			}
		}

		// A title that states its whole pick names every primary it draws; a record it did not
		// name is not drawn, so nothing is elected in its place.
		if (runnerUid == 0 && !statesPartnerSet)
		{
			foreach ((uint uid, float w) in _recordWeight)
			{
				if (uid == topUid)
				{
					continue;
				}

				if (w > runnerWeight || (w == runnerWeight && runnerUid != 0u && Order(uid) < Order(runnerUid)))
				{
					runnerUid = uid;
					runnerWeight = w;
				}
			}
		}

		if (runnerUid != _lastRunnerUid && _lastRunnerUid != 0u && runnerUid != 0u)
		{
			System.Threading.Interlocked.Increment(ref RunnerFlips);
			++RigRunnerFlips;
		}

		_lastRunnerUid = runnerUid;
		LastTopUid = topUid;

		// Primary crossfade ratio between runner (partner) and top (winner).
		// Fable 2's `sub_82211660` blends directly by `topWeight` (short-circuited at 0.98333 /
		// 0.01667), NOT by `topWeight / (topWeight + runnerWeight)` (which belongs to `sub_82232BF8`,
		// the same-group overlay combiner). Fable 3's `sub_821E9728` / `anim_walk.h` similarly
		// weights top by `w` and partners by `(1 - w) * s_i / sum`.
		float topWeight = 0f;
		if (haveTop && top is not null)
		{
			topWeight = RecordWeightAt(top, pairAt);
		}

		topShare = ComputePrimaryTopShare(
			topWeight, runnerWeight, _titleRig.CrossfadeTopAlone, _titleRig.CrossfadePartnerAlone);

		// How far the crossfade ratio moved in one frame; a step moves every bone by that
		// fraction of the distance between two clips. Reported.
		_foldShareStep = 0f;
		if (_haveLastShare)
		{
			float step = Mathf.Abs(topShare - _lastShare);
			_foldShareStep = step;
			if (step > 0.1f)
			{
				System.Threading.Interlocked.Increment(ref ShareSteps);
				++RigShareSteps;
			}
		}

		_lastShare = topShare;
		_haveLastShare = true;

		System.Array.Clear(_rotationWeight, 0, bones);
		System.Array.Clear(_positionWeight, 0, bones);
		System.Array.Clear(_scaleWeight, 0, bones);
		if (runnerUid != 0 && topShare < 1f)
		{
			System.Array.Clear(_layerRotationWeight, 0, bones);
			System.Array.Clear(_layerPositionWeight, 0, bones);
			System.Array.Clear(_layerScaleWeight, 0, bones);
		}
		_overlays.Clear();
		bool partnerSampled = false;
		float topSampledWeight = 0f;
		float partnerSampledWeight = 0f;
		float topRecordWeight = _recordWeight.GetValueOrDefault(topUid);
		float runnerRecordWeight = runnerWeight;

		// Active priorities for primary and runner to drive continuous overlay masking:
		int runnerPriority = int.MinValue;
		if (runnerUid != 0)
		{
			foreach (Channel c in _channels.Values)
			{
				if (c.Leaf.Uid == runnerUid && !c.Leaf.Overlay && !c.Leaf.Additive)
				{
					runnerPriority = c.Leaf.Priority;
					break;
				}
			}
		}

		// SAME-CLIP RE-QUEUE SMOOTHING:
		// If top and runner have the identical clip key (e.g. companion dog idle re-queueing Pose),
		// synchronize their playheads ONLY when the clip is static or near zero length.
		// For animated cyclical loops (such as bar drinking/idle loops), allowing the crossfade
		// to blend loop-end into loop-start is required to prevent visual snapping.
		if (runnerUid != 0 && haveTop && top is not null && (top.Built.IsStatic || top.Built.Length <= 0.05f))
		{
			foreach (Channel c in _channels.Values)
			{
				if (c.Leaf.Uid == runnerUid && !c.Leaf.Overlay && !c.Leaf.Additive)
				{
					if (c.Leaf.Key == top.Leaf.Key)
					{
						top.Time = c.Time;
					}
					break;
				}
			}
		}

		foreach (Channel c in _channels.Values)
		{
			HostBridge.GuestAnimLeaf leaf = c.Leaf;
			if (leaf.Overlay)
			{
				bool matchesTop = haveTop && (leaf.PriorityMask & (uint)topPriority) != 0;
				bool matchesRunner = runnerUid != 0 && runnerPriority != int.MinValue && (leaf.PriorityMask & (uint)runnerPriority) != 0;
				if (c.Weight > 1e-4f && (matchesTop || matchesRunner))
				{
					// Smooth, continuous crossfade for overlays between runner and winner:
					// Persistent overlays (matching both) stay at full weight; incoming overlays fade in with topShare;
					// outgoing overlays fade out with (1 - topShare).
					if (matchesTop && matchesRunner)
					{
						c.OverlayFade = 1f;
					}
					else if (matchesTop)
					{
						c.OverlayFade = topShare;
					}
					else
					{
						c.OverlayFade = 1f - topShare;
					}

					if (c.OverlayFade > 1e-4f)
					{
						_overlays.Add(c);
					}
				}
				continue;
			}
			if (leaf.Additive)
			{
				// A TYPE-3 CHILD THAT IS A CLIP IS A MASKED OVERLAY, NOT A DELTA. A clip leaf's
				// delta flag is always 0 (every loader passes 0 to `sub_82B77C00`; only a type-5
				// difference node sets it), so `sub_8220CB18` takes the masked path: per bone a
				// slerp toward the child by mask × weight, whole-body when no mask node sits
				// above it. That is the overlay path here; the first-frame delta this once
				// applied was an invention.
				if (c.Weight > 1e-4f && haveTop && (leaf.Uid == topUid || leaf.Uid == runnerUid || _extraRunners.Contains(leaf.Uid)))
				{
					c.OverlayFade = 1f;
					_overlays.Add(c);
				}
				continue;
			}
			Built built = c.Built;
			float time = c.Time;
			if (leaf.Uid == topUid)
			{
				float weight = topRecordWeight > 1e-5f ? c.Weight / topRecordWeight : c.SmoothedShare;
				if (weight > 1e-5f)
				{
					Sample(built, time, weight, false, _rotation, _rotationWeight, _position, _positionWeight, bones, _scale, _scaleWeight);
					topSampledWeight += weight;
				}
			}
			else if ((leaf.Uid == runnerUid || _extraRunners.Contains(leaf.Uid)) && topShare < 1f)
			{
				// THE PARTNER, kept apart: the guest's type-1 node SLERPs partner against top by the
				// top's own weight (`sub_82293278`, w > 0.5), which an nlerp of the two into one
				// accumulator only approximates.
				float weight = runnerRecordWeight > 1e-5f ? c.Weight / runnerRecordWeight : c.SmoothedShare;
				if (weight > 1e-5f)
				{
					Sample(built, time, weight, false, _layerRotation, _layerRotationWeight, _layerPosition, _layerPositionWeight, bones, _layerScale, _layerScaleWeight);
					partnerSampledWeight += weight;
					partnerSampled = true;
				}
			}
			// a third primary never reaches the pose in the guest either
		}

		AccumulateOmittedAsRest(topSampledWeight, bones,
			_rotation, _rotationWeight, _restRotation, _position, _positionWeight, _restPosition, _scale, _scaleWeight);
		if (partnerSampled)
		{
			AccumulateOmittedAsRest(partnerSampledWeight, bones,
				_layerRotation, _layerRotationWeight, _restRotation,
				_layerPosition, _layerPositionWeight, _restPosition, _layerScale, _layerScaleWeight);
		}

		// Apply the primary record's aim and look post-ops (`+8` aim, `+12` look) to the inner
		// primary pose BEFORE crossfading with `runnerUid` and BEFORE layering upper-body overlays.
		// In `Engine_Animation_WrapPrimaryRecordWithOverlays` (`0x82229960`), the guest attaches
		// `aimRec` and `lookRec` (`mode = 2: t + w * (q - t)` with `w ~ 2.2`) to the primary walk
		// record's root node and wraps overlays (`MoodPoseScared1Loop`, `MoodPoseAngry1Loop`)
		// around it as outer `Type-3` / `Type-1` nodes; running `lookRec` after overlays multiplied
		// the mood overlay forearm bend by `~2.2x`.
		PostOpsApplied = ApplyPostOpsForRecord(topUid, _rotation, _rotationWeight, bones);

		if (partnerSampled)
		{
			PostOpsApplied += ApplyPostOpsForRecord(runnerUid, _layerRotation, _layerRotationWeight, bones);
			// crossfade(partner = A, top = B, t = topShare): result = slerp(A, B, t).
			for (int b = 0; b < bones; ++b)
			{
				bool hasTop = _rotationWeight[b] > 0f;
				bool hasPartner = _layerRotationWeight[b] > 0f;
				if (!hasTop && !hasPartner)
				{
					continue;
				}

				_rotation[b] = CrossfadePrimaryRotation(
					hasTop, _rotation[b], hasPartner, _layerRotation[b], _restRotation[b], topShare);
				_rotationWeight[b] = 1f;
				if (_parents![b] >= 0)
				{
					_position[b] = CrossfadePrimaryPosition(
						_positionWeight[b], _position[b],
						_layerPositionWeight[b], _layerPosition[b],
						_restPosition[b], topShare);
					_positionWeight[b] = 1f;
					if (_scaleWeight[b] > 1e-5f || _layerScaleWeight[b] > 1e-5f)
					{
						Vector3 topScale = _scaleWeight[b] > 1e-5f ? _scale[b] / _scaleWeight[b] : Vector3.One;
						Vector3 partnerScale = _layerScaleWeight[b] > 1e-5f ? _layerScale[b] / _layerScaleWeight[b] : Vector3.One;
						_scale[b] = partnerScale.Lerp(topScale, topShare);
						_scaleWeight[b] = 1f;
					}
				}
			}
		}

		_handover.Apply(
			topUid, statesPartnerSet ? 0u : runnerUid, topShare, _foldSeconds, _rotation, _rotationWeight, _position, _positionWeight,
			_restRotation, _restPosition);

		if (_overlays.Count > 1)
		{
			_overlays.Sort((a, b) =>
				a.Leaf.Track != b.Leaf.Track ? a.Leaf.Track.CompareTo(b.Leaf.Track)
				: a.Leaf.Priority != b.Leaf.Priority ? a.Leaf.Priority.CompareTo(b.Leaf.Priority)
				: a.Leaf.Uid.CompareTo(b.Leaf.Uid));
		}

		// One overlay RECORD at a time: its leaves fold into a layer pose by their weights,
		// then the layer blends onto the body per bone at mask[bone]/255 times the record's
		// weight. Bones the layer's clips do not cover are its rest pose, as the guest samples
		// them; the mask is what keeps them off the body.
		for (int i = 0; i < _overlays.Count;)
		{
			uint uid = _overlays[i].Leaf.Uid;
			int j = i;
			float layerWeight = 0f;
			float recordCap = 0f;
			uint maskNode = 0;
			while (j < _overlays.Count && _overlays[j].Leaf.Uid == uid)
			{
				Channel ov = _overlays[j];
				layerWeight += ov.Weight * ov.OverlayFade;
				float cap = RecordWeightAt(ov, pairAt) * ov.OverlayFade;
				if (cap > recordCap)
				{
					recordCap = cap;
				}
				if (maskNode == 0)
				{
					maskNode = ov.Leaf.Mask;
				}

				++j;
			}

			System.Array.Clear(_layerRotationWeight, 0, bones);
			System.Array.Clear(_layerPositionWeight, 0, bones);
			System.Array.Clear(_layerScaleWeight, 0, bones);
			float layerSampledWeight = 0f;
			for (int k = i; k < j; ++k)
			{
				Channel c = _overlays[k];
				float weight = (c.Weight * c.OverlayFade) / Mathf.Max(layerWeight, 1e-5f);
				Sample(c.Built, c.Time, weight, false,
					_layerRotation, _layerRotationWeight, _layerPosition, _layerPositionWeight, bones, _layerScale, _layerScaleWeight);
				layerSampledWeight += weight;
			}

			AccumulateOmittedAsRest(layerSampledWeight, bones,
				_layerRotation, _layerRotationWeight, _restRotation,
				_layerPosition, _layerPositionWeight, _restPosition, _layerScale, _layerScaleWeight);

			byte[] mask = MaskTaken(uid, maskNode);
			float effectiveLayerWeight = recordCap > 1e-5f ? Mathf.Min(layerWeight, recordCap) : layerWeight;
			float w = Mathf.Clamp(effectiveLayerWeight, 0f, 1f);

			// THE HIP'S CHILDREN STAY PUT. When an overlay's mask covers the hip the guest
			// (Fable 2 `sub_8220CB18`, 0x8220CC20..; Fable 3 `sub_82206348`, 0x822067A8..)
			// remembers the hip's local transform, applies the blend, keeps the OLD translation on
			// the new hip, and rewrites every hip child but the spine control so its world
			// placement is unchanged — the spine follows the overlay's hip rotation, the legs do
			// not swing with it. Gated on the guest's ready flag and limited to its child slots
			// (see HipCompensation).
			int hip = _hipBone;
			bool compensateHip = _hipCompensates && (mask.Length == 0 || (hip < _modelToGuest.Length &&
				_modelToGuest[hip] >= 0 && _modelToGuest[hip] < mask.Length && mask[_modelToGuest[hip]] != 0));
			Transform3D hipOld = compensateHip ? PoseOf(hip) : Transform3D.Identity;

			for (int b = 0; b < bones; ++b)
			{
				float wb = w;
				if (mask.Length != 0)
				{
					int g = b < _modelToGuest.Length ? _modelToGuest[b] : -1;
					wb = g >= 0 && g < mask.Length ? w * (mask[g] / 255f) : 0f;
				}

				if (wb <= 1e-4f)
				{
					continue;
				}

				Quaternion current = _rotationWeight[b] > 0f ? _rotation[b].Normalized() : _restRotation[b];
				Quaternion layer = _layerRotationWeight[b] > 0f ? _layerRotation[b].Normalized() : _restRotation[b];
				_rotation[b] = current.Slerp(layer, wb);
				_rotationWeight[b] = 1f;

				if (_parents![b] >= 0)
				{
					Vector3 currentPosition = _positionWeight[b] > 1e-5f ? _position[b] / _positionWeight[b] : _restPosition[b];
					Vector3 layerPosition = _layerPositionWeight[b] > 1e-5f ? _layerPosition[b] / _layerPositionWeight[b] : _restPosition[b];
					_position[b] = currentPosition.Lerp(layerPosition, wb);
					_positionWeight[b] = 1f;

					BlendOverlayScale(ref _scale[b], ref _scaleWeight[b], _layerScale[b], _layerScaleWeight[b], wb);
				}
			}

			if (compensateHip)
			{
				Transform3D hipNew = PoseOf(hip);
				hipNew.Origin = hipOld.Origin;
				// child_local' · hipNew == child_local · hipOld  (row vectors, the guest's
				// convention); in Godot's column-major terms: local' = hipNew⁻¹ · hipOld · local.
				Transform3D fix = hipNew.AffineInverse() * hipOld;
				foreach (int child in _hipChildren)
				{
					Transform3D local = fix * PoseOf(child);
					_rotation[child] = local.Basis.GetRotationQuaternion().Normalized();
					_rotationWeight[child] = 1f;
					_position[child] = local.Origin;
					_positionWeight[child] = 1f;
				}

				_rotation[hip] = hipNew.Basis.GetRotationQuaternion().Normalized();
				_position[hip] = hipNew.Origin;
			}
			i = j;
		}

	FinalizePose:
		LastOverlays = _overlays.Count;

		int restBones = 0;
		bool anyClipScale = false;
		for (int b = 0; b < bones; ++b)
		{
			if (_rotationWeight[b] <= 0f)
			{
				++restBones;
			}

			Quaternion rotation = _rotationWeight[b] > 0f ? _rotation[b].Normalized() : _restRotation[b];
			if (_faceStated && _isFacialBone[b] && _faceHas[b])
			{
				rotation = _faceRotation[b];
			}

			Vector3 position = _positionWeight[b] > 1e-5f ? _position[b] / _positionWeight[b] : _restPosition[b];
			_finalRotation[b] = rotation;
			_finalPosition[b] = position;

			Vector3 clipScale = _scaleWeight[b] > 1e-5f ? _scale[b] / _scaleWeight[b] : Vector3.One;
			_clipScale[b] = clipScale;
			if ((clipScale - Vector3.One).LengthSquared() > 1e-10f)
			{
				anyClipScale = true;
				if (!_boneEverClipScaled[b])
				{
					_boneEverClipScaled[b] = true;
					_anyBoneEverClipScaled = true;
					_scaleDirty = true;
				}
			}
		}
		_hasClipScale = anyClipScale;

		ApplyMorph(bones);
		_foldTopShare = topShare;
		_foldTopKey = top?.Leaf.Key ?? 0u;
		_foldRestBones = restBones;
	}

	/// <summary>
	/// Blends an overlay record's scale onto the primary pose only when the overlay itself
	/// authored scale tracks (<paramref name="overlayScaleWeight"/> &gt; 0). Unscaled partial-body
	/// overlays (such as Demon Door <c>Phonemes</c>) must leave the primary clip's bone scale
	/// intact rather than resetting masked bones to <see cref="Vector3.One"/>.
	/// </summary>
	internal static void BlendOverlayScale(
		ref Vector3 primaryScaleAccum,
		ref float primaryScaleWeight,
		Vector3 overlayScaleAccum,
		float overlayScaleWeight,
		float boneBlendWeight)
	{
		if (overlayScaleWeight <= 1e-5f)
		{
			return;
		}

		Vector3 currentScale = primaryScaleWeight > 1e-5f ? primaryScaleAccum / primaryScaleWeight : Vector3.One;
		Vector3 layerScale = overlayScaleAccum / overlayScaleWeight;
		primaryScaleAccum = currentScale.Lerp(layerScale, boneBlendWeight);
		primaryScaleWeight = 1f;
	}

	/// <summary>
	/// THE GUEST'S AIM AND LOOK, after the fold. `sub_822DC980` ends every node's evaluation
	/// by rewriting the skeleton's aim chain (5 bones) and look chain (6 bones) from the
	/// per-bone 4-vectors its IK stated on the node's records (+8 aim, +12 look), through
	/// `sub_822D9738`: with q the bone's folded local rotation and t the stated vector, q is
	/// negated when q·t &lt; 0, then by the record's mode — 1: q + w·t, 2: t + w·(q − t),
	/// 3: q + w·(t − q), 4: q + w·(q⊗t − q), otherwise t — and the result normalised (vmaddfp is A×C+B).
	/// Component-wise, so the Y-up conjugation commutes with it and the host applies the same
	/// arithmetic to its own local pose. Only the strongest record's ops count per chain: the
	/// guest applies each record's inside that record's evaluation, and stacking two here
	/// would double a head turn during a crossfade.
	/// </summary>
	/// <summary>
	/// Copies each active record's aim and look post-ops on the main thread and smoothly filters
	/// target quaternions and weights on the Host clock (<paramref name="dt"/>) so 15 Hz guest
	/// updates to upper-body <c>lookRec</c> (<c>mode = 2</c>, <c>w ~ 2.22</c> on the 6 arm/shoulder
	/// bones) never snap at 15 Hz tick boundaries.
	/// </summary>
	private void TakePostOps(float dt)
	{
		_postKinds = 0;
		for (int i = 0; i < MaxTakenPostOps; i++)
		{
			_postOpSeen[i] = false;
		}

		// READ ONCE PER GUEST FRAME, as the leaves are (Begin): between two guest frames the
		// records read the same. The ramps below still step every frame, on the held copy.
		uint guestFrame = Refii.Core.Engine_GuestFrame.Frame;
		if (guestFrame == 0u || guestFrame != _postOpsFrame || _entity != _postOpsEntity)
		{
			_heldPostOps.Take(HostBridge.GetAnimPostOps(_entity));
			_postOpsFrame = guestFrame;
			_postOpsEntity = _entity;
		}

		HostBridge.GuestPostOps? ops = _heldPostOps.Value;
		if (ops is not { } post || post.Ops.Count == 0)
		{
			for (int i = 0; i < MaxTakenPostOps; i++)
			{
				_postOpActive[i] = false;
			}
			_takenPostOpCount = 0;
			return;
		}

		for (int kind = 0; kind < 2; kind++)
		{
			int[] srcChain = kind == 0 ? post.AimBones : post.LookBones;
			int n = System.Math.Min(srcChain.Length, 6);
			int[] dstChain = _postChain[kind] ??= new int[6];
			System.Array.Copy(srcChain, dstChain, n);
			_postChainLen[kind] = n;
		}

		foreach (HostBridge.GuestPostOp op in post.Ops)
		{
			if (op.Mode == 0 || op.RecordWeight <= 1e-4f || (uint)op.Kind >= 2u)
			{
				continue;
			}

			int slot = -1;
			for (int i = 0; i < MaxTakenPostOps; i++)
			{
				if ((_postOpSeen[i] || _postOpActive[i]) &&
					_postOpUid[i] == op.RecordUid && _postOpKind[i] == op.Kind)
				{
					slot = i;
					break;
				}
			}

			if (slot >= 0)
			{
				if (_postOpSeen[slot] && op.RecordWeight <= _postOpRecordWeight[slot])
				{
					continue;
				}
			}
			else
			{
				for (int i = 0; i < MaxTakenPostOps; i++)
				{
					if (!_postOpSeen[i] && !_postOpActive[i])
					{
						slot = i;
						break;
					}
				}
				if (slot < 0)
				{
					for (int i = 0; i < MaxTakenPostOps; i++)
					{
						if (!_postOpSeen[i])
						{
							slot = i;
							break;
						}
					}
				}
				if (slot < 0)
				{
					continue;
				}
				_postOpActive[slot] = false;
			}

			bool wasActive = _postOpActive[slot] && !_postOpSeen[slot];
			float blend = !wasActive || dt <= 0f
				? 1f
				: Mathf.Clamp(1f - Mathf.Exp(-18f * dt), 0f, 1f);

			int chainLen = _postChainLen[op.Kind];
			int count = System.Math.Min(chainLen, System.Math.Min(op.Targets.Length, 6));
			Quaternion[] dstTarget = _postOpTargets[slot] ??= new Quaternion[6];
			for (int b = 0; b < count; b++)
			{
				Quaternion next = op.Targets[b];
				dstTarget[b] = !wasActive || b >= _postOpTargetCount[slot]
					? next
					: SmoothPostOpTarget(dstTarget[b], next, blend);
			}

			_postOpUid[slot] = op.RecordUid;
			_postOpKind[slot] = op.Kind;
			_postOpMode[slot] = op.Mode;
			_postOpWeight[slot] = wasActive ? Mathf.Lerp(_postOpWeight[slot], op.Weight, blend) : op.Weight;
			_postOpRecordWeight[slot] = op.RecordWeight;
			_postOpTargetCount[slot] = count;
			_postOpSeen[slot] = true;
			_postKinds |= 1 << op.Kind;
		}

		int maxSlot = 0;
		for (int i = 0; i < MaxTakenPostOps; i++)
		{
			_postOpActive[i] = _postOpSeen[i];
			if (_postOpSeen[i])
			{
				maxSlot = i + 1;
			}
		}
		_takenPostOpCount = maxSlot;
	}

	/// <summary>
	/// One read of <see cref="HostBridge.GetAnimPostOps"/>, copied: the bridge refills one set of
	/// shared buffers on every call, for every entity, so a read kept past the call is copied out.
	/// </summary>
	internal sealed class HeldPostOps
	{
		private int[] _aim = System.Array.Empty<int>();
		private int[] _look = System.Array.Empty<int>();
		private readonly List<HostBridge.GuestPostOp> _ops = new();
		private readonly List<Quaternion[]> _targets = new();

		/// <summary>The copy of the last read, or null when that read was null.</summary>
		public HostBridge.GuestPostOps? Value { get; private set; }

		/// <summary>Replaces the held read with a copy of <paramref name="source"/>.</summary>
		public void Take(HostBridge.GuestPostOps? source)
		{
			if (source is not { } post)
			{
				Value = null;
				return;
			}

			_aim = CopyInto(_aim, post.AimBones);
			_look = CopyInto(_look, post.LookBones);
			_ops.Clear();
			for (int i = 0; i < post.Ops.Count; i++)
			{
				HostBridge.GuestPostOp op = post.Ops[i];
				if (_targets.Count <= i)
				{
					_targets.Add(System.Array.Empty<Quaternion>());
				}

				_targets[i] = CopyInto(_targets[i], op.Targets);
				_ops.Add(op with { Targets = _targets[i] });
			}

			Value = new HostBridge.GuestPostOps(post.AimOn, post.LookOn, _aim, _look, _ops);
		}

		private static T[] CopyInto<T>(T[] held, T[] source)
		{
			if (held.Length != source.Length)
			{
				held = new T[source.Length];
			}

			System.Array.Copy(source, held, source.Length);
			return held;
		}
	}

	private readonly HeldPostOps _heldPostOps = new();

	/// <summary>
	/// Evaluates a single bone's post-op rotation according to `sub_822D9738` (`0x822D9738`):
	/// aligns hemisphere (`q · t &lt; 0` negates `q`), applies mode 1..4 component-wise, and
	/// normalizes the result.
	/// </summary>
	public static Quaternion EvaluatePostOpBone(Quaternion currentPose, Quaternion targetPose, int mode, float weight)
	{
		if (!targetPose.IsFinite() || targetPose.LengthSquared() < 1e-8f)
		{
			return currentPose;
		}

		Quaternion q = currentPose;
		if (q.Dot(targetPose) < 0f)
		{
			q = -q;
		}

		// Mode 4's helper (`sub_82233200`) is a quaternion product: the stated vector is a
		// DELTA applied in the bone's own frame, and the pose moves toward q⊗t by w.
		Quaternion r = mode switch
		{
			1 => q + targetPose * weight,
			2 => targetPose + (q - targetPose) * weight,
			3 => q + (targetPose - q) * weight,
			4 => q + (q * targetPose - q) * weight,
			_ => targetPose,
		};
		if (!r.IsFinite() || r.LengthSquared() < 1e-8f)
		{
			return currentPose;
		}

		return r.Normalized();
	}

	/// <summary>
	/// THE GUEST'S AIM AND LOOK, applied per primary record BEFORE overlays (`sub_82229960` /
	/// `sub_822DC980`). `sub_822DC980` ends the primary record's root node evaluation by rewriting
	/// the skeleton's aim chain (5 bones) and look chain (6 bones) from the per-bone 4-vectors its
	/// IK stated on the node's records (+8 aim, +12 look), through `sub_822D9738`, before the outer
	/// overlay `Type-3` / `Type-1` wrappers blend upper-body overlays on top.
	/// </summary>
	private int ApplyPostOpsForRecord(uint recordUid, Quaternion[] rotation, float[] rotationWeight, int bones)
	{
		if (_postKinds == 0 || _takenPostOpCount == 0)
		{
			return 0;
		}

		int applied = 0;
		for (int kind = 0; kind < 2; kind++)
		{
			if ((_postKinds & (1 << kind)) == 0)
			{
				continue;
			}

			int matchSlot = -1;
			for (int s = 0; s < _takenPostOpCount; s++)
			{
				if (_postOpActive[s] && _postOpKind[s] == kind && (_postOpUid[s] == recordUid || _postOpUid[s] == 0u))
				{
					matchSlot = s;
					break;
				}
			}

			if (matchSlot < 0)
			{
				continue;
			}

			int[] chain = _postChain[kind]!;
			Quaternion[] targets = _postOpTargets[matchSlot]!;
			float w = _postOpWeight[matchSlot];
			int mode = _postOpMode[matchSlot];
			int count = _postOpTargetCount[matchSlot];
			for (int i = 0; i < count; i++)
			{
				int guest = chain[i];
				int b = guest >= 0 && guest < _guestToModel.Length ? _guestToModel[guest] : -1;
				if (b < 0 || b >= bones)
				{
					continue;
				}

				Quaternion t = targets[i];
				if (!t.IsFinite() || t.LengthSquared() < 1e-8f)
				{
					continue;
				}

				Quaternion current = rotationWeight[b] > 0f ? rotation[b].Normalized() : _restRotation[b];
				rotation[b] = EvaluatePostOpBone(current, Engine_AnimSkeleton.ToYUp(t), mode, w);
				rotationWeight[b] = 1f;
				applied++;
			}
		}

		return applied;
	}

	/// <summary>
	/// Primary crossfade factor between runner (partner) and top (winner), matching Fable 2's
	/// <c>sub_82211660</c> (raw <c>topWeight</c>, short-circuited at <paramref name="crossfadeTopAlone"/>
	/// and <paramref name="crossfadePartnerAlone"/>) and Fable 3's <c>sub_821E9728</c> (<c>top = w</c>).
	/// </summary>
	internal static float ComputePrimaryTopShare(
		float topWeight, float runnerWeight, float crossfadeTopAlone, float crossfadePartnerAlone)
	{
		if (runnerWeight <= 1e-4f)
		{
			return 1f;
		}

		float share = Mathf.Clamp(topWeight, 0f, 1f);
		if (share >= crossfadeTopAlone)
		{
			return 1f;
		}

		if (share <= crossfadePartnerAlone)
		{
			return 0f;
		}

		return share;
	}

}
