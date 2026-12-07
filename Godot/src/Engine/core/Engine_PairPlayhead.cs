namespace Refii.Core;

/// <summary>
/// Where a frame falls between the two values the guest last stated, as a fraction — the one
/// piece of arithmetic every interpolating feed in the engine needs, written once.
/// </summary>
/// <remarks>
/// The fraction is anchored to the swap, not taken as `frac` of a free-running host position,
/// which drifts against the guest's counter and swaps at an arbitrary alpha. The guest's ticks
/// are unevenly spaced, so a carrying playhead lets alpha run past 1 (and below 0) rather than
/// holding. The anchor advances by whole periods and restarts only on a real discontinuity:
/// subtracting exactly one period subtracts exactly 1 from alpha, so the value drawn either
/// side of a swap is the same value, whether the next pair is early or late.
/// </remarks>
public sealed class Engine_PairPlayhead
{
	/// <summary>
	/// How far past the stated pair the draw point may run before it holds: half an interval,
	/// never a whole interval ahead of anything stated. Past this the guest has stopped.
	/// </summary>
	public const double Ceiling = 1.5;

	/// <summary>
	/// How far before the pair the draw point may sit. The anchor advances by exactly one
	/// period, so a swap at alpha `a` leaves alpha at `a - 1` — below 0 when the guest swaps
	/// early — and that value draws the same position as before: on the new pair `(B, C)`,
	/// `B - (1-a)*d` is `A + a*d`. Continuity for any `a` in [0, 1) needs the floor at -1.
	/// </summary>
	public const double Floor = -1.0;

	/// <summary>Weight given to each new interval measurement. A hiccup must not rewrite it.</summary>
	private const double PeriodTrust = 0.10;

	/// <summary>How fast the anchor re-centres when the guest's real rate differs from the estimate.</summary>
	private const double AnchorTrust = 0.10;

	/// <summary>Faster convergence when arrivals land significantly early (e.g., 2-step catch-ups).</summary>
	private const double EarlyAnchorTrust = 0.25;

	/// <summary>Threshold in intervals beyond which an early arrival uses <see cref="EarlyAnchorTrust"/>.</summary>
	private const double MildEarlyThreshold = 0.35;

	/// <summary>Maximum future lead permitted on the anchor after a swap, preventing deep negative-alpha freezing.</summary>
	private const double MaxEarlyLead = 0.35;

	private const double MinPeriodSampleRatio = 0.5;
	private const double MaxPeriodSampleRatio = 1.8;
	private const double MinOwnedPeriodRatio = 0.85;
	private const double MaxOwnedPeriodRatio = 1.50;

	/// <summary>
	/// The guest's tick period, measured once for the world.
	///
	/// The period is a property of the guest's clock, the same for every subject; per-subject
	/// estimates drift apart in rate. The anchor is a property of each subject's data — an
	/// entity latches only when its transform changes — so it is never shared. An instance
	/// built with `sharedPeriod` reads this and never writes it; the world's own playhead
	/// (`periodOwner`) measures it.
	/// </summary>
	public static double SharedPeriodUsec { get; private set; }

	private readonly double _nominalUsec;
	private readonly bool _sharedPeriod;
	private readonly bool _periodOwner;
	private double _anchorUsec;
	private double _observedUsec;
	private double _ownPeriodUsec;

	/// <remarks>
	/// Exactly one instance (the period owner) writes the shared period. Clip-channel and pose
	/// playheads are neither readers nor the owner: their intervals (a clip span, a half-tick
	/// pose interval) are not the game tick and stay private.
	/// </remarks>
	private double _periodUsec
	{
		get => _sharedPeriod ? (SharedPeriodUsec > 0.0 ? SharedPeriodUsec : _nominalUsec) : _ownPeriodUsec;
		set
		{
			if (_sharedPeriod)
			{
				return;
			}

			_ownPeriodUsec = value;
			if (_periodOwner)
			{
				SharedPeriodUsec = value;
			}
		}
	}

	private readonly double _ceiling;
	private readonly double _floor;
	private readonly bool _carry;

	/// <param name="carry">
	/// Whether the draw point may run outside the stated pair when the next one is late or early.
	/// True only for a transform: a position or orientation extrapolates plausibly, and carrying
	/// stops the world freezing on a late pair. Never for a blend weight (past 1 over-weights its
	/// channel) or a bone pose (extrapolation invents limb positions).
	/// </param>
	/// <param name="sharedPeriod">
	/// Take the interval from <see cref="SharedPeriodUsec"/> rather than measuring one. True for
	/// every per-subject playhead: each holds its own anchor on the world's period.
	/// </param>
	/// <param name="periodOwner">
	/// This instance measures the world's tick period for every reader. True for exactly one:
	/// the world playhead, which sees every guest tick. A playhead that is neither this nor a
	/// reader keeps its interval entirely to itself.
	/// </param>
	public Engine_PairPlayhead(double nominalUsec, bool carry = false, bool sharedPeriod = false,
		bool periodOwner = false)
	{
		_nominalUsec = nominalUsec;
		_sharedPeriod = sharedPeriod;
		_periodOwner = periodOwner;
		_ownPeriodUsec = nominalUsec;
		_carry = carry;
		_ceiling = carry ? Ceiling : 1.0;
		_floor = carry ? Floor : 0.0;
	}

	/// <summary>
	/// The largest alpha this instance can return — 1 without carry, the ceiling with it. The
	/// value a caller must compare against to ask "has the blend stopped moving?"; comparing
	/// against the constant instead leaves a clamped playhead permanently unsettled.
	/// </summary>
	public double TopAlpha => _ceiling;

	/// <summary>The interval between swaps as currently measured, in the nominal's units.</summary>
	public double PeriodRatio => _periodUsec / _nominalUsec;

	/// <summary>Whether a pair has ever been stated; before that there is nothing to blend.</summary>
	public bool Ready => _anchorUsec > 0.0;

	/// <summary>Draw points taken past the stated pair, and those that hit the ceiling and held.</summary>
	public long Extrapolated { get; private set; }

	public long Held { get; private set; }

	/// <summary>
	/// Swaps that took the discontinuity path and restarted the anchor at the arrival instead of
	/// advancing it by whole periods. Each snaps alpha to 0, so the drawn value jumps by
	/// `(1 - alpha) * |pair|`.
	/// </summary>
	public long Restarts { get; private set; }

	/// <summary>
	/// The alpha each swap happened at, on either swap path. At 1.0 a swap is exactly on time;
	/// above it the pair was late and the draw point had carried past it, below it early.
	/// </summary>
	public double LastSwapAlpha { get; private set; }

	/// <summary>Swaps taken through <see cref="SwapStated"/>. Run total.</summary>
	public long StatedSwaps { get; private set; }

	/// <summary>The furthest a stated swap has landed from alpha 1, in either direction. Run worst.</summary>
	public double WorstSwapError { get; private set; }

	/// <summary>
	/// Draw points clamped at the floor — the swap landed the anchor further ahead than the time
	/// that had passed, so the draw point holds until the clock catches up. The mirror image of
	/// <see cref="Held"/>.
	/// </summary>
	public long Floored { get; private set; }

	/// <summary>The furthest below the pair a draw point has been asked to sit, before clamping.</summary>
	public double WorstEarly { get; private set; }

	/// <summary>
	/// How far behind the anchored alpha the draw point sits, in intervals: the lateness the
	/// arrivals have been measured to have, so a late pair is absorbed by latency rather than by
	/// running past the newest value and catching up when it lands.
	/// </summary>
	/// <remarks>
	/// MEASURED, AND SLEWED UNDER THE PLAYBACK-RATE RULE. The target is a high percentile of the
	/// last <see cref="LatenessWindow"/> swaps' lateness (`alpha - 1` at the swap, floored at 0) —
	/// a percentile, not the peak: one hitch must not set the operating point for seconds. The
	/// margin moves toward it as a fraction of elapsed real time (<see cref="MarginRiseTolerance"/>
	/// rising, <see cref="MarginFallTolerance"/> falling), never per frame or per swap, because
	/// its rate of change is a speed error applied to everything drawn from the draw point.
	/// </remarks>
	public double MarginTicks { get; private set; }

	/// <summary>Swaps the lateness percentile is taken over — about two seconds of game ticks.</summary>
	private const int LatenessWindow = 32;

	private const double LatenessPercentile = 0.90;

	/// <summary>Lateness past this is a hitch (a load, a pause), not normal low-FPS arrival jitter, and is not evidence.</summary>
	private const double LatenessHitch = 0.85;

	/// <summary>Upper bound on <see cref="MarginTicks"/> so recovery after transient slowdowns never starves DrawAlpha.</summary>
	public const double MaxMarginTicks = 0.40;

	/// <summary>The most the margin may add per unit of elapsed real time: 2% transient slow motion at worst.</summary>
	private const double MarginRiseTolerance = 0.02;

	/// <summary>Removing margin buys responsiveness without perceptible speed-up (~2 s drain from cap).</summary>
	private const double MarginFallTolerance = 0.015;

	private const int PeriodWindow = 16;

	private readonly double[] _lateness = new double[LatenessWindow];
	private readonly double[] _latenessSorted = new double[LatenessWindow];
	private int _latenessCount;
	private int _latenessAt;
	private double _marginFrameUsec;
	private double _lastCountedNowUsec = double.NaN;
	private double _lastCountedAnchorUsec = double.NaN;

	private readonly double[] _swapDeltaUsec = new double[PeriodWindow];
	private readonly int[] _swapSteps = new int[PeriodWindow];
	private int _periodCount;
	private int _periodAt;
	private double _sumDeltaUsec;
	private int _sumSteps;
	private bool _paused;
	private double _pauseStartUsec;

	/// <summary>The lateness the margin is steered toward, in intervals; 0 until swaps have been seen.</summary>
	public double LatenessTicks
	{
		get
		{
			if (_latenessCount == 0)
			{
				return 0.0;
			}

			System.Array.Copy(_lateness, _latenessSorted, _latenessCount);
			System.Array.Sort(_latenessSorted, 0, _latenessCount);
			return _latenessSorted[(int)(LatenessPercentile * (_latenessCount - 1))];
		}
	}

	private void RecordLateness(double swapAlpha)
	{
		double late = swapAlpha - 1.0;
		if (double.IsNaN(late) || late > LatenessHitch)
		{
			return;
		}

		_lateness[_latenessAt] = late < 0.0 ? 0.0 : late;
		_latenessAt = (_latenessAt + 1) % LatenessWindow;
		if (_latenessCount < LatenessWindow)
		{
			++_latenessCount;
		}
	}

	/// <summary>
	/// Once per frame, before anything draws: slews <see cref="MarginTicks"/> toward the measured
	/// lateness, bounded as a fraction of the time elapsed since the last frame. While
	/// <paramref name="paused"/> is true (stated pause or loading cover), margin and phase freeze
	/// rather than accumulating phantom extrapolation or held frames.
	/// </summary>
	public void BeginFrame(double nowUsec, bool paused = false)
	{
		if (paused)
		{
			if (!_paused)
			{
				_paused = true;
				_pauseStartUsec = nowUsec;
			}

			_marginFrameUsec = nowUsec;
			return;
		}

		if (_paused)
		{
			_paused = false;
			if (_pauseStartUsec > 0.0 && nowUsec > _pauseStartUsec)
			{
				double pauseGap = nowUsec - _pauseStartUsec;
				if (_anchorUsec > 0.0)
				{
					_anchorUsec += pauseGap;
				}

				if (_observedUsec > 0.0)
				{
					_observedUsec += pauseGap;
				}
			}

			_pauseStartUsec = 0.0;
			_marginFrameUsec = nowUsec;
			return;
		}

		double last = _marginFrameUsec;
		_marginFrameUsec = nowUsec;
		double target = Ready ? System.Math.Min(LatenessTicks, MaxMarginTicks) : 0.0;
		if (last <= 0.0 || nowUsec <= last || _nominalUsec <= 0.0)
		{
			return;
		}

		// Elapsed REAL time in nominal intervals: the bound is a playback-rate error, a property
		// of real time, not of the period estimate.
		double elapsed = (nowUsec - last) / _nominalUsec;
		double wanted = target - MarginTicks;
		double budget = elapsed * (wanted > 0.0 ? MarginRiseTolerance : MarginFallTolerance);
		MarginTicks += System.Math.Clamp(wanted, -budget, budget);
	}

	/// <summary>
	/// The draw point's alpha: raw elapsed phase minus <see cref="MarginTicks"/> BEFORE clamping
	/// to <c>[_floor, _ceiling]</c>, so rising lateness margin never pulls a ceiling-clamped
	/// playhead backwards.
	/// </summary>
	public double DrawAlpha(double nowUsec) => EvaluateClamped(nowUsec, MarginTicks);

	/// <summary>
	/// The guest has stated a new value and how much time the pair spans. Use this wherever the
	/// width is known rather than inferred.
	/// </summary>
	/// <remarks>
	/// A smoothed estimate cannot represent a bimodal interval: poses publish every HF step but
	/// are noticed on the walk, so a pair spans half a tick or a whole tick, alternating. The
	/// stamps carry the width; stating it is exact and needs no warm-up.
	/// </remarks>
	public void SwapStated(double nowUsec, double intervalUsec)
	{
		// The width of the pair that just ENDED: the new pair starts where that one reached
		// alpha 1, so the anchor advances by it, and the new width applies from there on.
		double endedUsec = _periodUsec;
		bool anchored = _anchorUsec > 0.0 && endedUsec > 0.0;
		if (anchored)
		{
			LastSwapAlpha = (nowUsec - _anchorUsec) / endedUsec;
			RecordLateness(LastSwapAlpha);
			double error = System.Math.Abs(LastSwapAlpha - 1.0);
			if (error > WorstSwapError)
			{
				WorstSwapError = error;
			}
		}

		++StatedSwaps;
		if (intervalUsec > _nominalUsec * 0.25 && intervalUsec < _nominalUsec * 8.0)
		{
			_periodUsec = intervalUsec;
		}

		_observedUsec = nowUsec;

		// CLAMPED: restarted at the arrival. At alpha 1 it draws `newest`, which after the swap
		// is `previous` at alpha 0, so a late swap is exactly continuous.
		if (!_carry)
		{
			_anchorUsec = nowUsec;
			return;
		}

		// CARRYING: the draw point may be past the pair (late) or short of it (early) when the
		// next one lands, so restarting at the arrival would jump it by `(alpha - 1) * |pair|`.
		// The anchor advances by the ended pair's width instead — time is continuous across the
		// swap — and re-centres on the arrivals at `AnchorTrust`, as in <see cref="Swap"/>.
		double advanced = _anchorUsec + endedUsec;
		double drift = nowUsec - advanced;
		if (!anchored || drift < -endedUsec)
		{
			if (_anchorUsec > 0.0)
			{
				++Restarts;
			}

			_anchorUsec = nowUsec;
			return;
		}

		if (drift > endedUsec * 2.0)
		{
			++Restarts;
			double prevDrawAlpha = System.Math.Clamp(
				((nowUsec - _anchorUsec) / endedUsec) - MarginTicks, _floor, _ceiling);
			double resumeAlpha = System.Math.Clamp(prevDrawAlpha - 1.0, 0.0, 0.5);
			_anchorUsec = nowUsec - ((resumeAlpha + MarginTicks) * _periodUsec);
			return;
		}

		_anchorUsec = advanced + (drift * AnchorTrust);
	}

	/// <summary>
	/// The guest has stated a new value. <paramref name="steps"/> is how many intervals it
	/// covers — more than one when the host did not observe every one of them; advancing the
	/// anchor by one period there would leave it permanently behind.
	/// </summary>
	public void Swap(double nowUsec, int steps = 1)
	{
		if (steps < 1)
		{
			steps = 1;
		}

		// Measured from a window ratio of total elapsed arrival time over total ticks (`sum(dt)/sum(steps)`),
		// filtering transient GC/load hitches (`0.5x..1.8x` nominal) so a single hitch never inflates
		// the shared period or induces early-arrival negative-alpha sawtoothing.
		if (_observedUsec > 0.0 && nowUsec > _observedUsec)
		{
			double deltaUsec = nowUsec - _observedUsec;
			double perStep = deltaUsec / steps;
			if (perStep >= _nominalUsec * MinPeriodSampleRatio && perStep <= _nominalUsec * MaxPeriodSampleRatio)
			{
				if (_periodCount == PeriodWindow)
				{
					_sumDeltaUsec -= _swapDeltaUsec[_periodAt];
					_sumSteps -= _swapSteps[_periodAt];
				}
				else
				{
					++_periodCount;
				}

				_swapDeltaUsec[_periodAt] = deltaUsec;
				_swapSteps[_periodAt] = steps;
				_sumDeltaUsec += deltaUsec;
				_sumSteps += steps;
				_periodAt = (_periodAt + 1) % PeriodWindow;

				if (_sumSteps > 0)
				{
					double meanPeriod = _sumDeltaUsec / _sumSteps;
					double nextPeriod = _periodUsec + ((meanPeriod - _periodUsec) * PeriodTrust);
					if (_periodOwner && _nominalUsec > 0.0)
					{
						nextPeriod = System.Math.Clamp(
							nextPeriod, _nominalUsec * MinOwnedPeriodRatio, _nominalUsec * MaxOwnedPeriodRatio);
					}
					_periodUsec = nextPeriod;
				}
			}
		}

		_observedUsec = nowUsec;

		if (_anchorUsec > 0.0 && _periodUsec > 0.0)
		{
			LastSwapAlpha = (nowUsec - _anchorUsec) / _periodUsec;
			RecordLateness(LastSwapAlpha - (steps - 1));
		}

		double anchored = _anchorUsec + (_periodUsec * steps);
		double drift = nowUsec - anchored;
		if (_anchorUsec <= 0.0 || drift < -_periodUsec)
		{
			if (_anchorUsec > 0.0)
			{
				++Restarts;
			}

			// First pair or backwards/early discontinuity: restart cleanly at arrival.
			_anchorUsec = nowUsec;
			return;
		}

		if (drift > _periodUsec * 2.0)
		{
			++Restarts;
			// Late arrival after holding at Ceiling: preserve DrawTick continuity across the swap
			// instead of snapping rawAlpha to 0 (which sits -MarginTicks behind and freezes DrawTick
			// for 8-12 frames under Engine_DrawnFrame's monotonic guard).
			double prevDrawAlpha = System.Math.Clamp(
				((nowUsec - _anchorUsec) / _periodUsec) - MarginTicks, _floor, _ceiling);
			double resumeAlpha = System.Math.Clamp(prevDrawAlpha - steps, 0.0, 0.5);
			_anchorUsec = nowUsec - ((resumeAlpha + MarginTicks) * _periodUsec);
			return;
		}

		double trust = _periodUsec > 0.0 && drift < -(_periodUsec * MildEarlyThreshold)
			? EarlyAnchorTrust
			: AnchorTrust;
		double nextAnchor = anchored + (drift * trust);
		if (_periodUsec > 0.0)
		{
			double maxAnchor = nowUsec + (_periodUsec * MaxEarlyLead);
			if (nextAnchor > maxAnchor)
			{
				nextAnchor = maxAnchor;
			}
		}

		_anchorUsec = nextAnchor;
	}

	/// <summary>Nothing has been stated for a long time: the next pair starts clean.</summary>
	public void Reset()
	{
		_anchorUsec = 0.0;
		_observedUsec = 0.0;
		_periodUsec = _nominalUsec;
		_latenessCount = 0;
		_latenessAt = 0;
		_periodCount = 0;
		_periodAt = 0;
		_sumDeltaUsec = 0.0;
		_sumSteps = 0;
		MarginTicks = 0.0;
		_marginFrameUsec = 0.0;
		_paused = false;
		_pauseStartUsec = 0.0;
		_lastCountedNowUsec = double.NaN;
		_lastCountedAnchorUsec = double.NaN;
	}

	/// <summary>Resets all state and diagnostic counters cleanly for automated tests.</summary>
	public void ResetForTests()
	{
		Reset();
		Extrapolated = 0;
		Held = 0;
		Restarts = 0;
		LastSwapAlpha = 0.0;
		StatedSwaps = 0;
		WorstSwapError = 0.0;
		Floored = 0;
		WorstEarly = 0.0;
	}

	/// <summary>How far through the current pair this frame falls; 0 to <see cref="Ceiling"/>.</summary>
	public double Alpha(double nowUsec) => EvaluateClamped(nowUsec, 0.0);

	private double EvaluateClamped(double nowUsec, double marginTicks)
	{
		if (_anchorUsec <= 0.0 || _periodUsec <= 0.0)
		{
			return 1.0;  // nothing stated yet: the live value stands on its own
		}

		double evalNow = _paused && _pauseStartUsec > 0.0 ? _pauseStartUsec : nowUsec;
		double alpha = ((evalNow - _anchorUsec) / _periodUsec) - marginTicks;
		if (_paused)
		{
			return System.Math.Clamp(alpha, _floor, _ceiling);
		}

		bool countOnce = evalNow != _lastCountedNowUsec || _anchorUsec != _lastCountedAnchorUsec;
		if (countOnce)
		{
			_lastCountedNowUsec = evalNow;
			_lastCountedAnchorUsec = _anchorUsec;
		}

		if (alpha <= 1.0)
		{
			if (countOnce && alpha < 0.0 && alpha < WorstEarly)
			{
				WorstEarly = alpha;
			}

			if (alpha < _floor)
			{
				if (countOnce)
				{
					++Floored;
				}
				return _floor;
			}

			return alpha;
		}

		if (countOnce)
		{
			++Extrapolated;
		}
		if (alpha >= _ceiling)
		{
			if (countOnce)
			{
				++Held;
			}
			return _ceiling;
		}

		return alpha;
	}
}
