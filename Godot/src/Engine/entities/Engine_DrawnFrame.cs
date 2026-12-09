using Godot;

namespace Refii.Entities;

/// <summary>
/// The one place a drawn transform is produced: one playhead, one blend, applied once a frame.
/// </summary>
/// <remarks>
/// Every drawn subject (camera, entity placements, the between-walk resample, bone-attached
/// weapons, static twins bound to a body, the FX timeline, the pose blend) blends "previous
/// toward current by an alpha" through this type, from one shared playhead read once per frame.
/// The walk's only job is to update pairs; drawing happens here every frame, unconditionally.
/// </remarks>
public static class Engine_DrawnFrame
{
	/// <summary>
	/// The playhead for everything the guest states on its game tick, shared by the camera and
	/// every entity so they are drawn at the same instant.
	/// </summary>
	/// <remarks>
	/// Owned by Engine_TickClock (which owns the guest's tick numbering); this is the same object.
	/// Do not create a parallel instance.
	/// </remarks>
	public static Refii.Core.Engine_PairPlayhead Playhead => Refii.Core.Engine_TickClock.Pair;

	/// <summary>
	/// Where this frame falls between the two values the guest last stated, computed from the
	/// frame's one instant (<see cref="NowUsec"/>). Not cached: <see cref="NoteRestated"/> can swap
	/// the playhead part-way through a frame, and everything drawn after the swap belongs to the
	/// new pair.
	/// </summary>
	public static float Alpha => (float)Playhead.DrawAlpha(NowUsec);

	/// <summary>
	/// The point on the guest's game-tick timeline this frame is drawn at: the shared pair runs
	/// from its stated tick − 1 (alpha 0) to the stated tick (alpha 1), carrying past either end
	/// as the playhead does, less the measured arrival lateness
	/// (<see cref="Refii.Core.Engine_PairPlayhead.MarginTicks"/>) so a late tick is absorbed by
	/// latency rather than by extrapolating past the newest value. NaN before anything has been
	/// stated.
	/// </summary>
	/// <remarks>
	/// Everything stamped with a game tick is sampled HERE — clip times, clip weights, bone
	/// poses — so limbs and the camera share one instant and one rate. A per-series anchor set
	/// when the walk noticed a value restarts at each arrival: a value noticed early jumps the
	/// part of the segment not yet drawn, one noticed late holds. That was the limb stepping.
	/// </remarks>
	public static double DrawTick
	{
		get
		{
			if (_statedTick == 0u || !Playhead.Ready)
			{
				return double.NaN;
			}

			double candidate = _statedTick - 1.0 + Playhead.DrawAlpha(NowUsec);
			if (!double.IsNaN(_lastDrawTick) && _statedTick >= _lastStatedTick && candidate < _lastDrawTick)
			{
				if (NowUsec != _lastFrozenUsec)
				{
					_lastFrozenUsec = NowUsec;
					++FrozenDrawTicks;
				}
				candidate = _lastDrawTick;
			}
			else
			{
				_lastDrawTick = candidate;
				_lastStatedTick = _statedTick;
			}

			return candidate;
		}
	}

	/// <summary>Frames where the monotonic guard clamped DrawTick from stepping backwards.</summary>
	public static long FrozenDrawTicks { get; private set; }

	/// <summary>The tick the shared pair was last swapped on; 0 before anything has been stated.</summary>
	public static uint StatedTick => _statedTick;

	/// <summary>
	/// The instant this frame is drawn for, latched once per frame. Every draw point (camera,
	/// entity transforms, pose blends, clip times) reads it so one displayed image shows one moment
	/// of the guest's world; sampling the wall clock per subject would spread them across the
	/// frame's duration. Falls back to the live clock before the first stamp.
	/// </summary>
	public static ulong NowUsec => _now != 0UL
		? _now
		: (ulong)((System.Diagnostics.Stopwatch.GetTimestamp() * 1_000_000.0) / System.Diagnostics.Stopwatch.Frequency);

	private static ulong _now;
	private static ulong _prevWallRawUsec;

	/// <summary>
	/// Monotonic wall clock in microseconds that freezes cleanly while the guest states a pause
	/// or a loading cover is active, preventing bogus gaps or false stops on resume.
	/// </summary>
	public static ulong WorldWallUsec { get; private set; }

	private static void AdvanceWorldWallClock(ulong nowUsec, bool paused)
	{
		if (_prevWallRawUsec == 0UL)
		{
			_prevWallRawUsec = nowUsec;
			WorldWallUsec = nowUsec;
			return;
		}

		if (!paused && nowUsec > _prevWallRawUsec)
		{
			WorldWallUsec += System.Math.Min(nowUsec - _prevWallRawUsec, 250_000UL);
		}

		_prevWallRawUsec = nowUsec;
	}

	/// <summary>Stamps the instant this frame is drawn for. Called from `Engine_FrameStartNode`
	/// (`ProcessPriority` = `int.MinValue`), so it runs before any feed that draws. Explicitly
	/// told, not keyed lazily on `Engine.GetProcessFrames()`, which can fail to advance between
	/// two distinct frames.</summary>
	public static void BeginFrame(ulong nowUsec)
	{
		_now = nowUsec;
		bool paused = Refii.Core.Engine_StatedPause.Latched || Refii.Core.Engine_ServerSyncs.LoadCoverActive;
		AdvanceWorldWallClock(nowUsec, paused);
		Playhead.BeginFrame(nowUsec, paused);
	}

	/// <summary>
	/// The guest's own simulation clock in seconds, as read this frame: `game+0x110`, written every
	/// iteration at 0x82276F18. NaN before a world is up.
	/// </summary>
	public static double GuestSeconds { get; private set; } = double.NaN;

	/// <summary>
	/// Stamps the frame instant and the guest's stated clock seconds for this frame.
	/// </summary>
	/// <param name="nowUsec">Frame timestamp in host microseconds.</param>
	/// <param name="guestSeconds">Guest simulation clock seconds from <c>SimClock</c>, or NaN.</param>
	public static void BeginFrame(ulong nowUsec, double guestSeconds)
	{
		_now = nowUsec;
		GuestSeconds = guestSeconds;
		bool paused = Refii.Core.Engine_StatedPause.Latched || Refii.Core.Engine_ServerSyncs.LoadCoverActive;
		AdvanceWorldWallClock(nowUsec, paused);
		Playhead.BeginFrame(nowUsec, paused);
	}

	/// <summary>
	/// Clears playhead, stated-tick debt, monotonic guard, and pace window on a level load,
	/// counter restart, load-cover release, or large tick discontinuity.
	/// </summary>
	public static void ResetForDiscontinuity()
	{
		_statedTick = 0u;
		_heldByPause = false;
		_lastDrawTick = double.NaN;
		_lastStatedTick = 0u;
		Playhead.Reset();
		Refii.Core.Engine_DrawAdvance.Reset();
	}

	/// <summary>Resets drawn-frame state and shared playhead counters cleanly for automated tests.</summary>
	public static void ResetForTests()
	{
		_now = 0UL;
		_prevWallRawUsec = 0UL;
		WorldWallUsec = 0UL;
		GuestSeconds = double.NaN;
		_statedTick = 0u;
		_heldByPause = false;
		_lastDrawTick = double.NaN;
		_lastStatedTick = 0u;
		_lastFrozenUsec = 0UL;
		FrozenDrawTicks = 0L;
		Frames = 0L;
		System.Array.Clear(SwapIntervals);
		Playhead.ResetForTests();
	}

	/// <summary>Frames the drawn pass has run; reported, to prove it runs every frame.</summary>
	public static long Frames;

	/// <summary>Swaps by how many guest ticks they claimed to span; index 1 is the healthy case.</summary>
	public static readonly long[] SwapIntervals = new long[16];

	/// <summary>The guest tick the playhead was last swapped on.</summary>
	private static uint _statedTick;

	private static double _lastDrawTick = double.NaN;
	private static uint _lastStatedTick;
	private static ulong _lastFrozenUsec;

	/// <summary>A swap was withheld under a stated pause; the next swap re-anchors as one interval.</summary>
	private static bool _heldByPause;

	/// <summary>
	/// The guest has restated something on its tick. Dated ONCE per guest tick, however many
	/// callers notice it.
	/// </summary>
	/// <remarks>
	/// Deduped on the guest's tick, not a per-pass flag: the guest restates every renderable and
	/// the camera in one pass, but they are noticed from different `_Process` calls, and the tick
	/// number is independent of who looks first.
	///
	/// The counter can move by more than one between looks; larger jumps restart cleanly rather
	/// than catching up across stale load/pause intervals.
	/// </remarks>
	public static void NoteRestated()
	{
		// The guest states a pause or load cover is active: hold the pair and reset on discontinuity.
		if (Refii.Core.Engine_StatedPause.Latched || Refii.Core.Engine_ServerSyncs.LoadCoverActive)
		{
			_heldByPause = _statedTick != 0u;
			return;
		}

		uint tick = Refii.Core.Engine_TickClock.GuestGameTick;
		if (tick == 0u || tick == _statedTick)
		{
			return;
		}

		if (_statedTick != 0u && (tick < _statedTick || tick - _statedTick > 4u))
		{
			ResetForDiscontinuity();
		}

		int intervals = _statedTick == 0u || _heldByPause
			? 1
			: (int)System.Math.Clamp((long)tick - (long)_statedTick, 1L, 4L);
		_heldByPause = false;
		_statedTick = tick;

		// Histogram of ticks each swap claims to cover. The anchor advances by this many whole
		// periods; read beside `pairFloored` (draw point clamped at the floor) for diagnostics.
		SwapIntervals[intervals & 15] += 1;

		// At the frame's instant, as every entity pair swaps: the world and the bodies then
		// anchor on identical arrivals, and the swap time no longer depends on which feed
		// noticed first or how far into the frame it ran.
		Playhead.Swap(NowUsec, intervals);
	}

	/// <summary>The transform to draw for a stated pair, at this frame's alpha (clamped non-negative when no older sample exists).</summary>
	public static Transform3D Blend(Transform3D previous, Transform3D stated, float alpha)
	{
		float clamped = System.Math.Clamp(alpha, 0.0f, (float)Refii.Core.Engine_PairPlayhead.Ceiling);
		return new(previous.Basis.Slerp(stated.Basis, clamped), previous.Origin.Lerp(stated.Origin, clamped));
	}

	/// <summary>The transform to draw for a 3-sample ring, using <paramref name="older"/> -> <paramref name="previous"/> when <paramref name="alpha"/> is negative.</summary>
	public static Transform3D Blend(Transform3D older, Transform3D previous, Transform3D stated, bool hasOlder, float alpha)
	{
		if (alpha < 0.0f && hasOlder)
		{
			float back = System.Math.Clamp(1.0f + alpha, 0.0f, 1.0f);
			return new(older.Basis.Slerp(previous.Basis, back), older.Origin.Lerp(previous.Origin, back));
		}

		return Blend(previous, stated, alpha);
	}

	/// <summary>The transform to draw for a stated pair, at this frame's alpha.</summary>
	public static Transform3D Blend(Transform3D previous, Transform3D stated) =>
		Blend(previous, stated, Alpha);
}
