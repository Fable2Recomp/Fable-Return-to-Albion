using System;
using System.Collections.Generic;
using Godot;
using Refii.Host;

namespace Refii.Animations;

public sealed partial class Engine_ClipAnimator
{

	/// <summary>The guest's ready flag for hip compensation (see <see cref="HipCompensation"/>); false compensates nothing.</summary>
	private readonly bool _hipCompensates;

	/// <summary>
	/// The hip compensation the guest's skeleton states, resolved once per rig.
	/// </summary>
	/// <remarks>
	/// Fable 2 `sub_8229CD30` / Fable 3 `sub_82272918`, identical: resolve the hip and the spine
	/// control by name; if EITHER is missing the ready flag (+105 / +117) is cleared and the
	/// overlay blend (`sub_8220CB18` 0x8220CC14, `sub_82206348` 0x822067A8) compensates nothing —
	/// not even the hip's own translation. Otherwise the six slots are filled with -1 and the
	/// skeleton's parent table is walked in bone order (0x8229CE10 / 0x822729F8), taking each bone
	/// whose parent is the hip and that is not the spine control, stopping at the sixth
	/// (`cmpwi r7, 6; beq` 0x8229CE3C / 0x82272A24). The blend's loop rewrites the slots up to the
	/// first -1, at most six (0x8220CDC4..0x8220CE24, 0x8220697C..0x82206B1C).
	///
	/// "Bone order" is the GUEST's skeleton: children are ordered by <paramref name="modelToGuest"/>,
	/// and a bone the guest's skeleton lacks is neither a hip, a spine control, nor a slot.
	/// </remarks>
	/// <returns>The ready flag; <paramref name="children"/> is empty when it is false.</returns>
	public static bool HipCompensation(
		int hip, int spineControl, IReadOnlyList<int> parents, IReadOnlyList<int> modelToGuest, out int[] children)
	{
		children = System.Array.Empty<int>();
		static int Guest(IReadOnlyList<int> map, int bone) => bone >= 0 && bone < map.Count ? map[bone] : -1;
		if (Guest(modelToGuest, hip) < 0 || Guest(modelToGuest, spineControl) < 0)
		{
			return false;
		}

		var found = new List<(int Guest, int Bone)>();
		for (int b = 0; b < parents.Count; ++b)
		{
			int g = Guest(modelToGuest, b);
			if (parents[b] == hip && b != spineControl && g >= 0)
			{
				found.Add((g, b));
			}
		}

		found.Sort((x, y) => x.Guest.CompareTo(y.Guest));
		int count = Math.Min(found.Count, HipChildSlots);
		children = new int[count];
		for (int i = 0; i < count; ++i)
		{
			children[i] = found[i].Bone;
		}

		return true;
	}

	/// <summary>One rig's drawn motion, frame by frame, oldest first; for the debug channel.</summary>
	public static List<Dictionary<string, object?>> WatchTrace()
	{
		var rows = new List<Dictionary<string, object?>>();
		int at = _watchAt;
		for (int back = 255; back >= 0; --back)
		{
			(ulong usec, float moved, float alpha, float share, int channels, int bones) =
				Watch[(at - back) & 255];
			if (usec == 0UL)
			{
				continue;
			}

			rows.Add(new Dictionary<string, object?>
			{
				["usec"] = usec,
				["moved"] = moved,
				["alpha"] = alpha,
				["topShare"] = share,
				["channels"] = channels,
				["bones"] = bones,
			});
		}

		return rows;
	}

	/// <summary>One clip's contribution at one weight into an accumulation buffer.</summary>
	private void Sample(Built built, float time, float weight, bool additive,
		Quaternion[] rotation, float[] rotationWeight, Vector3[] position, float[] positionWeight, int bones,
		Vector3[]? scale = null, float[]? scaleWeight = null)
	{
		bool hasScale = !additive && scale is not null && scaleWeight is not null && built.ScaleKeys.Length > 0;
		for (int b = 0; b < bones; ++b)
		{
			// BONE 0 IS IDENTITY IN THE GUEST'S POSE — rotation, translation AND scale. After
			// sampling, `sub_82208040` (0x82208140..78) overwrites bone 0 with (0,0,0,1) / zero /
			// one unconditionally, and `sub_821F57D0` does it again before composing model
			// space; the root's own sampled transform is parked at comp19+48 / comp6+64 and read
			// by nothing (whole-binary search, 2026-09-05). Every other bone keeps its sampled
			// LOCAL transform. Keeping the root's rotation here, as this once did, turned or
			// tilted a whole rig by a track the guest never applies.
			bool isRoot = _parents![b] < 0;
			int rt = built.RotationTrack[b];
			if (rt >= 0 && !isRoot)
			{
				Quaternion q = SampleRotation(built, b, rt, time);
				if (additive)
				{
					Quaternion first = SampleRotation(built, b, rt, 0f);
					Quaternion delta = q * first.Inverse();
					rotation[b] = rotationWeight[b] > 0f
						? (Quaternion.Identity.Slerp(delta, weight) * rotation[b]).Normalized()
						: rotation[b];
				}
				else
				{
					Accumulate(ref rotation[b], ref rotationWeight[b], q, weight);
				}
			}

			// NO ROOT TRANSLATION EITHER — the same rule; sampled here too it walked the body
			// away from its placement each loop and snapped it back at the wrap.
			int pt = built.PositionTrack[b];
			if (pt >= 0 && !additive && !isRoot)
			{
				Vector3 p = SamplePosition(built, b, pt, time);
				position[b] = positionWeight[b] > 0f ? position[b] + p * weight : p * weight;
				positionWeight[b] += weight;
			}

			if (hasScale && !isRoot && built.ScaleTrack[b] >= 0)
			{
				Vector3 s = SampleScale(built, b, time);
				scale![b] = scaleWeight![b] > 0f ? scale[b] + s * weight : s * weight;
				scaleWeight[b] += weight;
			}
		}
	}

	/// <summary>
	/// The per-bone bytes of an overlay's mask node, by guest bone index; empty for a whole-body
	/// overlay. Cached by record uid AND node address: the node lives as long as the record, and
	/// a recycled address under a new uid is a different mask.
	/// </summary>
	private byte[] Mask(uint uid, uint maskNode)
	{
		if (maskNode == 0)
		{
			return System.Array.Empty<byte>();
		}

		ulong key = ((ulong)uid << 32) | maskNode;
		if (!_masks.TryGetValue(key, out byte[]? bytes))
		{
			bytes = HostBridge.GetAnimMask(maskNode, out _);
			_masks[key] = bytes;
			if (_masks.Count > 64)
			{
				_masks.Clear();
				_masks[key] = bytes;
			}
		}

		return bytes;
	}

	/// <summary>
	/// Drops the written-pose cache, so the next pose writes every bone. Must be called
	/// whenever something else writes this skeleton — the pose feed takes over whenever
	/// <see cref="Apply"/> answers false — or the cache would claim bones the feed has since
	/// overwritten are still ours, and the rig would keep the feed's pose in those bones.
	/// </summary>
	public void ForgetWrittenPose()
	{
		// Only mark the shadow skeleton stale if this animator actually wrote to the live skeleton;
		// rigs with zero clip leaves (which immediately fall back to the raw bone feed) never wrote
		// here and should not force a full shadow catch-up.
		if (_hasWritten)
		{
			_shadowNeedsFullSync = true;
		}
		_hasWritten = false;
		_handover.Reset();
		_writtenChannelCount = -1;
		IsSettled = false;
	}

	/// <summary>
	/// Whether a bone's rotation and translation are the ones its written pose was built from,
	/// compared with <c>==</c>: equal values build an equal pose, and NaN never matches, as
	/// IsEqualApprox never matches it.
	/// </summary>
	public static bool SameRawPose(Quaternion rotation, Vector3 position, Quaternion writtenRotation, Vector3 writtenPosition) =>
		rotation.X == writtenRotation.X && rotation.Y == writtenRotation.Y &&
		rotation.Z == writtenRotation.Z && rotation.W == writtenRotation.W &&
		position.X == writtenPosition.X && position.Y == writtenPosition.Y && position.Z == writtenPosition.Z;

	/// <summary>
	/// Hands the stated pair to the channel's playhead. The clip time advances
	/// by `worldScale × entityScale / 15` per game tick through the clip's warp table
	/// (`sub_82200F60`, which shifts the current time into the leaf's previous slot), so the pair
	/// states both the position and the rate. Its twin `sub_822B4970` writes both slots the same
	/// value: a hard cut. A network replica's pair is the sender's packet extrapolated, so equal
	/// halves there are a stall, not a cut.
	/// </summary>
	/// <summary>
	/// Computes the initial `(RecordPrevious, SharePrevious)` pair for a newly created channel
	/// on its first observed tick. When <paramref name="recordAlreadyActive"/> is true (a new
	/// footstep or variation leaf was inserted into an already-playing record Uid), the record's
	/// previous weight is already at `recordCurrent` and the new leaf's share ramps smoothly from
	/// `0 -> leafShare` across the tick instead of jumping to `leafShare` at `pairAt = 0`.
	/// </summary>
	public static (float RecordPrevious, float SharePrevious) InitialChannelPair(
		bool recordAlreadyActive, float leafRecordPrevious, float leafRecordCurrent, float leafShare)
	{
		float recPrev = recordAlreadyActive ? leafRecordCurrent : leafRecordPrevious;
		float sharePrev = (recordAlreadyActive && leafShare < 0.999f) ? 0f : leafShare;
		return (recPrev, sharePrev);
	}

	/// <summary>
	/// Returns true when an unseen channel (`!c.Seen`) should be dropped immediately rather than
	/// ramping out via `BlendOut`: if its parent record Uid is still active in the current guest
	/// snapshot (<paramref name="recordStillSeen"/>), no clip in the snapshot was skipped due to
	/// async background decoding (<paramref name="hadPendingClip"/>), and its Host-smoothed
	/// intra-record share (<paramref name="smoothedShare"/>) has reached `0`.
	/// </summary>
	public static bool ShouldDropUnseenChannelInActiveRecord(
		bool recordStillSeen,
		bool hadPendingClip,
		float interpolatedWeight = 0f,
		float smoothedShare = 0f) =>
		recordStillSeen && !hadPendingClip &&
		interpolatedWeight <= 1e-4f &&
		smoothedShare <= 1e-4f;

	/// <summary>
	/// Returns true when an unseen channel in `_channels` (`!cand.Seen`) is a valid continuation
	/// of <paramref name="leafTime"/> / <paramref name="leafPreviousTime"/> rather than a dying
	/// channel from an earlier stride (e.g. an outgoing `WalkFootstep` at `0.522s` when a new
	/// `WalkFootstep` spawns at `0.207s` with `PreviousTime = 0.0s`).
	/// </summary>
	public static bool CanReuseUnseenChannel(
		float statedTime, float leafPreviousTime, float leafTime,
		float clipLength, bool loop, bool isStatic)
	{
		if (isStatic || clipLength <= 0.05f || leafPreviousTime == leafTime)
		{
			return true;
		}
		float diffPrev = Mathf.Abs(statedTime - leafPreviousTime);
		float diffCur = Mathf.Abs(statedTime - leafTime);
		if (loop && clipLength > 0f)
		{
			diffPrev = Mathf.Min(diffPrev, Mathf.Abs(diffPrev - clipLength));
			diffCur = Mathf.Min(diffCur, Mathf.Abs(diffCur - clipLength));
		}
		float limit = (float)Engine_ClipPlayhead.RestartSeconds;
		return diffPrev < limit || diffCur < 1e-3f;
	}

	private static void ObservePlayhead(Channel c, HostBridge.GuestAnimLeaf leaf, uint tick, double drawTick, bool isPropRig = false)
	{
		// Every read goes to the playhead, which tells a new tick from the same pair read again.
		c.PlayheadTick = tick;
		c.StatedTime = leaf.Time;
		if (isPropRig && !leaf.Network)
		{
			c.Playhead.ObserveProp(leaf.PreviousTime, leaf.Time, tick, c.Built.Length, leaf.Loop, drawTick);
			return;
		}
		bool cut = !leaf.Network && leaf.PreviousTime == leaf.Time;
		c.Playhead.Observe(leaf.PreviousTime, leaf.Time, tick, c.Built.Length, leaf.Loop, cut, drawTick, leaf.Network);
	}

	/// <summary>Leaf sets of a replica rig, newest last, with the frame instant each was read.</summary>
	private readonly List<(ulong Usec, List<HostBridge.GuestAnimLeaf> Leaves)> _networkHistory = new();

	/// <summary>
	/// ONE TIMELINE FOR A REPLICA'S BODY AND ITS LIMBS. The guest times the two streams from their
	/// own arrivals and neither carries a sender time: the animation tree (messages 174/175) plays
	/// from its receipt (`sub_825657C8` stores the arrival at comp19+164, `sub_82563B78` samples
	/// from it), the transform (messages 5/6) from arrival + 0.1 s (`sub_8239E9E0`). So the limbs
	/// ran a tenth of a second ahead of the body: measured 2026-10-08, the idle clip began while
	/// player two's replica glided on for 0.45 s — feet sliding. A modern client plays both from
	/// one buffered timeline; here the replica's leaf sets are held back by the same 0.1 s, so the
	/// clip changes land when the body does. Only a rig whose leaves are network-sampled is
	/// delayed; everything the guest animates locally is drawn as read.
	/// </summary>
	private int DelayNetworkLeaves(int count)
	{
		bool network = false;
		foreach (HostBridge.GuestAnimLeaf leaf in _leaves)
		{
			if (leaf.Network)
			{
				network = true;
				break;
			}
		}

		if (!network)
		{
			foreach ((ulong _, List<HostBridge.GuestAnimLeaf> spare) in _networkHistory)
			{
				_spareLeafLists.Push(spare);
			}

			_networkHistory.Clear();
			return count;
		}

		ulong now = Refii.Entities.Engine_DrawnFrame.NowUsec;
		List<HostBridge.GuestAnimLeaf> copy = _spareLeafLists.Count > 0 ? _spareLeafLists.Pop() : new();
		copy.Clear();
		copy.AddRange(_leaves);
		_networkHistory.Add((now, copy));

		// The newest set read at least the delay ago; until one exists, the oldest held.
		double due = now - NetworkPlaybackDelayUsec;
		int pick = 0;
		for (int i = _networkHistory.Count - 1; i >= 0; --i)
		{
			if (_networkHistory[i].Usec <= due)
			{
				pick = i;
				break;
			}
		}

		// Everything older than the pick is spent.
		for (int i = 0; i < pick; ++i)
		{
			_spareLeafLists.Push(_networkHistory[i].Leaves);
		}

		_networkHistory.RemoveRange(0, pick);
		_leaves.Clear();
		_leaves.AddRange(_networkHistory[0].Leaves);
		return _leaves.Count;
	}

	/// <summary>
	/// The record's weight at the draw point, as the guest draws it — `lerp(prev, cur, alpha)`
	/// (0x82211B08..0x82211B24) — with <paramref name="pairAt"/> 0 at the tick before the pair's
	/// and 1 at its own. Below 0 the draw point is still in the previous tick's pair; past 1 it
	/// holds, since a weight carried past its pair over-weights its channel.
	/// </summary>
	private static float RecordWeightAt(Channel c, double pairAt) =>
		pairAt < 0.0 && c.HasOlder
			? Mathf.Lerp(c.OlderPrevious, c.OlderCurrent, (float)System.Math.Clamp(pairAt + 1.0, 0.0, 1.0))
			: Mathf.Lerp(c.RecordPrevious, c.RecordCurrent, (float)System.Math.Clamp(pairAt, 0.0, 1.0));

	/// <summary>
	/// Whether a channel should freewheel on the host clock instead of steering toward the guest's
	/// stated time pair: unseen channels ramping out, autonomous prop rigs, and fading runner-up
	/// primaries whose guest `(prev, cur)` pair is frozen while their weight drops.
	/// </summary>
	public static bool ShouldFreewheelChannel(
		bool seen, bool isPropRig, bool isRunner, bool isWinner, float recordPrevious, float recordCurrent) =>
		!seen || isPropRig || (isRunner && !isWinner && recordCurrent < recordPrevious - 1e-4f);

	/// <summary>The clip time to sample now: the playhead moved by this frame's real time, wrapped
	/// for a looping clip and clamped short of the end otherwise.</summary>
	private static void Advance(Channel c, double seconds, double drawTick, bool isPropRig = false)
	{
		float length = c.Built.Length;
		if (length <= 0f)
		{
			c.Time = 0f;
			return;
		}

		// A leaf the guest no longer states has no position left to follow: it runs on at its
		// last rate while it ramps out. Steered toward its last pair, which stops moving, it was
		// held back at the speed limit and then snapped — a pop on every locomotion change.
		// Non-character prop rigs (doors, chests, clocks, shop signs) also advance autonomously
		// via Freewheel on the Host clock once triggered. Fading runner-up primaries keep their
		// guest time pair frozen while weight ramps out, so freewheel them to prevent backwards snaps.
		bool freewheel = ShouldFreewheelChannel(
			c.Seen, isPropRig, c.Leaf.IsRunner, c.Leaf.IsWinner, c.RecordPrevious, c.RecordCurrent);
		double t = freewheel ? c.Playhead.Freewheel(seconds, drawTick) : c.Playhead.Advance(seconds, drawTick);
		if (c.Leaf.Loop)
		{
			t %= length;
			if (t < 0.0)
			{
				t += length;
			}

			c.Time = (float)t;
			return;
		}

		c.Time = Mathf.Clamp((float)t, 0f, length - EndMargin);
	}

}
