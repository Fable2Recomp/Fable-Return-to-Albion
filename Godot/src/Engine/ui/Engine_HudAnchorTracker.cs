using System;
using System.Collections.Generic;
using Godot;
using Refii.Core;

namespace Refii.Ui;

/// <summary>
/// Shared display-rate anchor and value smoothing helper for floating world HUD elements
/// (sprites, pooled prompts, signs, income text, and off-screen markers).
/// Eliminates 15 Hz guest-tick sawtooth jitter by interpolating both free-floating world points
/// and entity-relative vertical/stacking offsets via pooled <see cref="Engine_TickTimeline"/>s
/// while rejecting ±1-tick cross-thread skew between entity walks and sprite reads.
/// </summary>
public sealed class Engine_HudAnchorTracker
{
	/// <summary>Resolves (found, drawnWorld, statedWorld, prevStatedWorld) for a guest entity address.</summary>
	public delegate bool EntityBasisResolver(
		uint entity, out Vector3 drawnWorld, out Vector3 statedWorld, out Vector3 prevStatedWorld);

	private sealed class Entry
	{
		public readonly Engine_TickTimeline Timeline = new(stillWhenUnchanged: false);
		public uint Entity;
		public Vector3 LastGuestAnchor;
		public Vector3 LastMatchedStatedWorld;
		public bool HasSample;
		public ulong LastVisitedFrame;

		public void ResetState()
		{
			Timeline.Clear();
			Entity = 0u;
			LastGuestAnchor = Vector3.Zero;
			LastMatchedStatedWorld = Vector3.Zero;
			HasSample = false;
			LastVisitedFrame = 0UL;
		}
	}

	private readonly Dictionary<uint, Entry> _entries = new();
	private readonly Stack<Entry> _pool = new();
	private readonly List<uint> _pruneScratch = new();

	/// <summary>Number of currently active tracked anchors.</summary>
	public int ActiveCount => _entries.Count;

	/// <summary>Converts a Fable guest world coordinate to Godot world space.</summary>
	public static Vector3 GuestToGodotWorld(Vector3 guestAnchor) =>
		Refii.Core.Engine_GuestCoords.GuestToGodot(guestAnchor);

	/// <summary>
	/// Picks whichever of <paramref name="statedWorld"/> or <paramref name="prevStatedWorld"/>
	/// minimizes horizontal XZ distance to <paramref name="godotAnchor"/> when the entity moved
	/// since the previous tick, rejecting ±1-tick cross-thread skew between entity and sprite walks.
	/// </summary>
	public static Vector3 ResolveSkewMatchedOrigin(
		Vector3 godotAnchor, Vector3 statedWorld, Vector3 prevStatedWorld)
	{
		if (statedWorld.DistanceSquaredTo(prevStatedWorld) <= 1e-4f)
		{
			return statedWorld;
		}

		float dxNew = godotAnchor.X - statedWorld.X;
		float dzNew = godotAnchor.Z - statedWorld.Z;
		float xzNewSq = (dxNew * dxNew) + (dzNew * dzNew);

		float dxPrev = godotAnchor.X - prevStatedWorld.X;
		float dzPrev = godotAnchor.Z - prevStatedWorld.Z;
		float xzPrevSq = (dxPrev * dxPrev) + (dzPrev * dzPrev);

		return xzPrevSq + 1e-6f < xzNewSq ? prevStatedWorld : statedWorld;
	}

	/// <summary>
	/// Frame-rate independent exponential smoothing toward <paramref name="target"/>.
	/// Snaps when <paramref name="current"/> is non-finite or within epsilon.
	/// </summary>
	public static float SmoothTowards(float current, float target, float delta, float rate)
	{
		if (!float.IsFinite(current))
		{
			return target;
		}

		if (Mathf.Abs(target - current) <= 1e-5f)
		{
			return target;
		}

		if (delta <= 0f || !float.IsFinite(delta))
		{
			return current;
		}

		if (rate <= 0f || !float.IsFinite(rate))
		{
			return target;
		}

		float alpha = 1f - Mathf.Exp(-rate * delta);
		return Mathf.Lerp(current, target, Mathf.Clamp(alpha, 0f, 1f));
	}

	private static double ResolveSampleStamp(uint guestTick, double newestTick, bool empty, bool moved)
	{
		if (!empty && moved && guestTick <= newestTick)
		{
			return Math.Clamp(newestTick + 1.0, guestTick, guestTick + 1.0);
		}

		return guestTick;
	}

	private Entry Acquire(uint key)
	{
		if (!_entries.TryGetValue(key, out Entry? entry))
		{
			entry = _pool.Count > 0 ? _pool.Pop() : new Entry();
			entry.ResetState();
			_entries[key] = entry;
		}

		return entry;
	}

	/// <summary>
	/// Resolves the interpolated Godot world position for icon <paramref name="key"/> this display frame.
	/// </summary>
	/// <param name="useStatedAnchor">Project a world point already laid out for this camera directly.</param>
	public Vector3 ResolveWorldPosition(
		uint key,
		Vector3 guestAnchor,
		uint entity,
		uint guestTick,
		ulong nowUsec,
		double drawTick,
		ulong frameId,
		EntityBasisResolver? resolveBasis = null,
		bool useStatedAnchor = false)
	{
		Vector3 godotAnchor = GuestToGodotWorld(guestAnchor);
		if (useStatedAnchor)
		{
			return godotAnchor;
		}

		Entry entry = Acquire(key);
		entry.LastVisitedFrame = frameId;

		Vector3 drawnWorld = Vector3.Zero;
		Vector3 statedWorld = Vector3.Zero;
		Vector3 prevStatedWorld = Vector3.Zero;
		bool hasEntityBasis = entity != 0u && (resolveBasis is not null
			? resolveBasis(entity, out drawnWorld, out statedWorld, out prevStatedWorld)
			: Refii.Game.GameEntities.TryEntityAnchorBasis(entity, out drawnWorld, out statedWorld, out prevStatedWorld));

		float teleportSq = Engine_TickTimeline.TeleportMetres * Engine_TickTimeline.TeleportMetres;

		if (!hasEntityBasis)
		{
			bool reset = !entry.HasSample ||
				entry.Entity != 0u ||
				entry.Timeline.Empty ||
				entry.Timeline.Newest.Origin.DistanceSquaredTo(godotAnchor) > teleportSq;

			if (reset)
			{
				entry.Timeline.Reset(guestTick, new Transform3D(Basis.Identity, godotAnchor));
			}
			else if (!guestAnchor.IsEqualApprox(entry.LastGuestAnchor) &&
				!godotAnchor.IsEqualApprox(entry.Timeline.Newest.Origin))
			{
				double stamp = ResolveSampleStamp(guestTick, entry.Timeline.NewestTick, entry.Timeline.Empty, moved: true);
				entry.Timeline.Observe(stamp, new Transform3D(Basis.Identity, godotAnchor));
			}

			entry.Entity = 0u;
			entry.LastGuestAnchor = guestAnchor;
			entry.LastMatchedStatedWorld = Vector3.Zero;
			entry.HasSample = true;
			return entry.Timeline.Advance(nowUsec, drawTick).Origin;
		}

		Vector3 matched = ResolveSkewMatchedOrigin(godotAnchor, statedWorld, prevStatedWorld);
		Vector3 relativeOffset = godotAnchor - matched;

		bool entitySwitched = entry.Entity != entity;
		bool offsetReset = !entry.HasSample ||
			entitySwitched ||
			entry.Timeline.Empty ||
			entry.Timeline.Newest.Origin.DistanceSquaredTo(relativeOffset) > teleportSq;

		if (offsetReset)
		{
			entry.Timeline.Reset(guestTick, new Transform3D(Basis.Identity, relativeOffset));
		}
		else if ((!guestAnchor.IsEqualApprox(entry.LastGuestAnchor) || !matched.IsEqualApprox(entry.LastMatchedStatedWorld)) &&
			!relativeOffset.IsEqualApprox(entry.Timeline.Newest.Origin))
		{
			double stamp = ResolveSampleStamp(guestTick, entry.Timeline.NewestTick, entry.Timeline.Empty, moved: true);
			entry.Timeline.Observe(stamp, new Transform3D(Basis.Identity, relativeOffset));
		}

		entry.Entity = entity;
		entry.LastGuestAnchor = guestAnchor;
		entry.LastMatchedStatedWorld = matched;
		entry.HasSample = true;
		return drawnWorld + entry.Timeline.Advance(nowUsec, drawTick).Origin;
	}

	/// <summary>Retires any tracked entries not visited on <paramref name="frameId"/>, returning them to the pool.</summary>
	public void PruneStale(ulong frameId)
	{
		if (_entries.Count == 0)
		{
			return;
		}

		_pruneScratch.Clear();
		foreach ((uint key, Entry entry) in _entries)
		{
			if (entry.LastVisitedFrame != frameId)
			{
				_pruneScratch.Add(key);
			}
		}

		foreach (uint key in _pruneScratch)
		{
			if (_entries.Remove(key, out Entry? entry))
			{
				entry.ResetState();
				_pool.Push(entry);
			}
		}
	}

	/// <summary>Drops all active entries and returns them to the internal pool.</summary>
	public void Clear()
	{
		foreach (Entry entry in _entries.Values)
		{
			entry.ResetState();
			_pool.Push(entry);
		}
		_entries.Clear();
	}
}
