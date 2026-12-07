using Godot;

namespace Refii.Core;

/// <summary>
/// A transform the guest states on its game tick — a body, the camera, a live effect — drawn on
/// Godot's clock: moved every frame by the motion the guest states, at the guest's own pace
/// (Engine_DrawAdvance), and steered toward the guest's own position at the world's draw point by
/// a bounded correction. The same rule
/// <see cref="Refii.Animations.Engine_ClipPlayhead"/> applies to clip time, so a body, the legs
/// walking it and the camera following it are one motion.
/// </summary>
/// <remarks>
/// THE GUEST'S POSITION IS A REFERENCE, NOT A SAMPLE. The guest draws `blend(prev, live, alpha)`
/// (`sub_822112D8`, a real slerp for the rotation); evaluated at
/// <see cref="Refii.Entities.Engine_DrawnFrame.DrawTick"/> that is where the thing should be.
/// Drawn directly, every read defect reached the screen: a read that took the next step under
/// this frame's stamp, a tick the walk missed. Drawn on a per-subject playhead anchored to when
/// the walk noticed a change, each body ran on its own approximation of the clock, a frame either
/// side of its limbs: feet skating on a walk. Measured in res://debug/anim_timing_lab.
///
/// Only a jump past <see cref="SnapMetres"/> or <see cref="SnapRadians"/> snaps; a teleport is
/// the caller's <see cref="Reset"/>.
/// </remarks>
public sealed partial class Engine_TickTimeline
{
	/// <summary>Game ticks per second (`dbl_83319660`).</summary>
	private const double TicksPerSecond = Engine_TickClock.GameTicksPerSecond;

	/// <summary>
	/// The step, in metres, past which a sample is a teleport rather than a movement — the
	/// timeline restarts on it instead of gliding across.
	/// </summary>
	/// <remarks>
	/// ONE THRESHOLD, BECAUSE THINGS THAT MOVE TOGETHER MUST RESTART TOGETHER. A body used 4 m
	/// and the camera following it used 8. A hero moved 5 m in a tick — a door, a cut, a
	/// scripted placement — and the two rules disagreed about what had just happened: the body
	/// restarted and was drawn at its new position at once, while the camera treated the same
	/// jump as travel and glided across it over the next tick and a half. For that tenth of a
	/// second the hero was somewhere the camera had not reached, which is the camera letting go
	/// of the player. 4 m in a 15 Hz tick is already 60 m/s and nothing runs there.
	/// </remarks>
	public const float TeleportMetres = 4f;

	/// <summary>How far past its newest stamp the reference runs on before it holds, in ticks.</summary>
	public const double Lead = Engine_PairPlayhead.Ceiling - 1.0;

	/// <summary>How fast an error is closed: the fraction left after one second is e^-Gain.</summary>
	private const double Gain = 14.0;

	/// <summary>The most the drawn motion may differ from the stated one while closing an error, as a fraction of it.</summary>
	private const double MaxCorrection = 1.0;

	/// <summary>Floors under that fraction, so something standing still still settles on its place.</summary>
	private const double MinSpeed = 1.5;

	private const double MinTurn = 1.5;

	private const double MinScalarRate = 1.0;

	/// <summary>Errors this large are a re-placement, taken at once.</summary>
	public const float SnapMetres = 1f;

	public const float SnapRadians = 0.7f;

	private const float SnapScalar = 10f;

	private bool _started;
	private readonly bool _stillWhenUnchanged;

	/// <param name="stillWhenUnchanged">
	/// True for a placement the guest writes on every tick it moves — a body, the camera: a read
	/// that finds it unchanged is the thing standing still. False for one written only on some
	/// ticks — a live effect, whose positioners (`sub_8322E4D0`, `sub_83230880`, the setter
	/// `sub_832325A8`) need not run each tick: there an unchanged read is no statement at all,
	/// the motion is taken between the last two changes, and the thing stops only once its next
	/// change is overdue. Read as "still", an effect riding a running hero stopped on every
	/// unwritten tick and fell behind him.
	/// </param>
	public Engine_TickTimeline(bool stillWhenUnchanged = true)
	{
		_stillWhenUnchanged = stillWhenUnchanged;
	}
	private const int HistoryCapacity = 6;

	private struct Sample
	{
		public double Stamp;
		public Transform3D Transform;
		public Quaternion Rotation;
		public float Scalar;
	}

	private readonly Sample[] _history = new Sample[HistoryCapacity];
	private int _historyCount;
	private bool _afterIdleGap;
	private Transform3D _previous;
	private double _previousStamp;
	private double _stamp;
	private Quaternion _newestRotation = Quaternion.Identity;
	private Vector3 _spinAxis = Vector3.Up;
	private float _spinAngle;
	private Vector3 _velocity;
	private double _spinRate;
	private double _scalarRate;
	private Vector3 _position;
	private Quaternion _rotation = Quaternion.Identity;
	private float _drawnScalar;
	private ulong _lastUsec;

	/// <summary>The newest stated transform.</summary>
	public Transform3D Newest { get; private set; }

	/// <summary>The previous stated transform before <see cref="Newest"/>.</summary>
	public Transform3D Previous => _previous;

	/// <summary>The newest stated companion value (the camera's field of view).</summary>
	public float NewestScalar { get; private set; }

	/// <summary>The companion value as last drawn.</summary>
	public float DrawnScalar => _drawnScalar;

	/// <summary>The transform most recently drawn without mutating timeline state or advancing clocks.</summary>
	public Transform3D DrawnTransform =>
		_started ? new Transform3D(new Basis(_rotation) * Basis.FromScale(Newest.Basis.Scale), _position) : Newest;

	public bool Empty => !_started;

	public double NewestTick => _started ? _stamp : 0.0;

	/// <summary>Re-placements taken past the snap bounds; run total, for the debug channel.</summary>
	public static long Snaps;

	/// <summary>Frames on which a correction ran at its bound; run total.</summary>
	public static long Saturated;

	/// <summary>
	/// Where <paramref name="drawTick"/> falls between the last two stated samples: 0 at the
	/// previous, 1 at the newest and past it; 1 with nothing stated or no draw point.
	/// </summary>
	public double Phase(double drawTick)
	{
		if (!_started || double.IsNaN(drawTick))
		{
			return 1.0;
		}

		double span = _stamp - _previousStamp;
		return span > 0.0 ? System.Math.Clamp((drawTick - _previousStamp) / span, 0.0, 1.0) : 1.0;
	}

	/// <summary>Starts over on a sample — a teleport, a load, a stated snap, the first sight of a thing.</summary>
	public void Reset(double tick, Transform3D sample, float scalar = 0f)
	{
		_started = true;
		_afterIdleGap = false;
		Quaternion rot = sample.Basis.GetRotationQuaternion();
		_historyCount = 1;
		_history[0] = new Sample { Stamp = tick, Transform = sample, Rotation = rot, Scalar = scalar };
		_previous = sample;
		_previousStamp = tick - 1.0;
		_stamp = tick;
		Newest = sample;
		NewestScalar = scalar;
		_newestRotation = rot;
		_spinAxis = Vector3.Up;
		_spinAngle = 0f;
		_velocity = Vector3.Zero;
		_spinRate = 0.0;
		_scalarRate = 0.0;
		_position = sample.Origin;
		_rotation = rot;
		_drawnScalar = scalar;
		_lastUsec = 0UL;
		ReleaseArrivals();
	}

	/// <summary>Resets this timeline to the empty state so reused timelines drop stale history.</summary>
	public void Clear()
	{
		_started = false;
		_historyCount = 0;
		_afterIdleGap = false;
		_lastUsec = 0UL;
		ReleaseArrivals();
	}

	/// <summary>
	/// Restates the whole history — both stated samples, the drawn transform and its motion — as
	/// turned rightward by <paramref name="rightDegrees"/> about the vertical through
	/// <paramref name="pivot"/>. See <see cref="TurnAbout(Vector3, Basis)"/>.
	/// </summary>
	public void TurnAbout(Vector3 pivot, double rightDegrees)
	{
		if (rightDegrees == 0.0 || !double.IsFinite(rightDegrees))
		{
			return;
		}

		TurnAbout(pivot, new Basis(Vector3.Up, -Mathf.DegToRad((float)rightDegrees)));
	}

	/// <summary>
	/// Restates the whole history — both stated samples, the drawn transform and its motion — as
	/// turned by <paramref name="turn"/> about <paramref name="pivot"/>. For a turn the newest
	/// statement carries that the history was drawn with by other means
	/// (<see cref="Engine_MouseLook"/>): the timeline then blends only the motion the source states
	/// of its own. The spin is held in the previous sample's own frame, so it is unchanged by a turn
	/// of the whole.
	/// </summary>
	public void TurnAbout(Vector3 pivot, Basis turn)
	{
		if (!_started || !pivot.IsFinite() || turn.IsEqualApprox(Basis.Identity) ||
			!turn.X.IsFinite() || !turn.Y.IsFinite() || !turn.Z.IsFinite())
		{
			return;
		}

		Quaternion rotation = turn.GetRotationQuaternion().Normalized();
		Transform3D Turned(Transform3D t) => new(turn * t.Basis, pivot + (turn * (t.Origin - pivot)));

		for (int i = 0; i < _historyCount; i++)
		{
			_history[i].Transform = Turned(_history[i].Transform);
			_history[i].Rotation = (rotation * _history[i].Rotation).Normalized();
		}

		_previous = _historyCount >= 2 ? _history[_historyCount - 2].Transform : Turned(_previous);
		Newest = Turned(Newest);
		_newestRotation = (rotation * _newestRotation).Normalized();
		_position = pivot + (turn * (_position - pivot));
		_rotation = (rotation * _rotation).Normalized();
		_velocity = turn * _velocity;
		_arrivals?.TurnAbout(pivot, turn, rotation);
	}

	private static void ComputeSegmentMotion(
		in Sample from,
		in Sample to,
		out Vector3 velocity,
		out Vector3 spinAxis,
		out float spinAngle,
		out double spinRate,
		out double scalarRate)
	{
		double span = to.Stamp - from.Stamp;
		if (span <= 0.0)
		{
			velocity = Vector3.Zero;
			spinAxis = Vector3.Up;
			spinAngle = 0f;
			spinRate = 0.0;
			scalarRate = 0.0;
			return;
		}

		Quaternion delta = (from.Rotation.Inverse() * to.Rotation).Normalized();
		if (delta.W < 0f)
		{
			delta = -delta;
		}

		double seconds = span / TicksPerSecond;
		spinAngle = delta.GetAngle();
		spinAxis = spinAngle > 1e-6f && !delta.GetAxis().IsZeroApprox()
			? delta.GetAxis().Normalized()
			: Vector3.Up;
		velocity = (to.Transform.Origin - from.Transform.Origin) / (float)seconds;
		spinRate = spinAngle / seconds;
		scalarRate = (to.Scalar - from.Scalar) / seconds;
	}

	/// <summary>
	/// What the guest states on <paramref name="tick"/>, changed or not: an unchanged value is a
	/// thing standing still. The same tick again replaces the newest; an earlier one is a new world.
	/// </summary>
	public void Observe(double tick, Transform3D sample, float scalar = 0f)
	{
		if (!_started || tick < _stamp)
		{
			Reset(tick, sample, scalar);
			return;
		}

		if (tick == _stamp && sample.IsEqualApprox(Newest) && Mathf.IsEqualApprox(scalar, NewestScalar))
		{
			return;
		}

		if (!_stillWhenUnchanged && tick > _stamp && sample.IsEqualApprox(Newest) && scalar == NewestScalar)
		{
			return;  // not rewritten this tick: no statement
		}

		if (ArrivalFit && _stillWhenUnchanged) ObserveArrival(sample, scalar);  // Engine_TickTimeline.ArrivalFit.cs

		var newSample = new Sample
		{
			Stamp = tick,
			Transform = sample,
			Rotation = sample.Basis.GetRotationQuaternion(),
			Scalar = scalar,
		};

		if (tick > _stamp)
		{
			// A move after ticks nobody read starts at the tick before it: the thing was where it
			// last was until then (the guest latches a placement only when it changes, and the
			// walk skips what it found unchanged). For a source written only on some ticks, the
			// gap is judged against its own last interval.
			double gapLimit = _stillWhenUnchanged ? 4.0 : (2.0 * System.Math.Max(_stamp - _previousStamp, 1.0)) + 1.0;
			if (tick - _stamp > gapLimit)
			{
				_afterIdleGap = true;
				_history[0] = new Sample
				{
					Stamp = tick - 1.0,
					Transform = Newest,
					Rotation = _newestRotation,
					Scalar = NewestScalar,
				};
				_history[1] = newSample;
				_historyCount = 2;
			}
			else
			{
				_afterIdleGap = false;
				if (_historyCount == HistoryCapacity)
				{
					for (int i = 1; i < HistoryCapacity; i++)
					{
						_history[i - 1] = _history[i];
					}
					_history[HistoryCapacity - 1] = newSample;
				}
				else
				{
					_history[_historyCount++] = newSample;
				}
			}

			_stamp = tick;
		}
		else if (_historyCount > 0)
		{
			_history[_historyCount - 1] = newSample;
		}
		else
		{
			_history[0] = newSample;
			_historyCount = 1;
		}

		Newest = sample;
		NewestScalar = scalar;
		_newestRotation = newSample.Rotation;
		if (_historyCount >= 2)
		{
			ref readonly Sample prev = ref _history[_historyCount - 2];
			_previous = prev.Transform;
			_previousStamp = prev.Stamp;
			ComputeSegmentMotion(
				in prev, in newSample,
				out _velocity, out _spinAxis, out _spinAngle, out _spinRate, out _scalarRate);
		}
		else
		{
			_previous = sample;
			_previousStamp = tick - 1.0;
			_velocity = Vector3.Zero;
			_spinAxis = Vector3.Up;
			_spinAngle = 0f;
			_spinRate = 0.0;
			_scalarRate = 0.0;
		}
	}

	/// <summary>Constructs an angle-axis quaternion safely without throwing when unnormalized or near-zero.</summary>
	private static Quaternion SafeAngleAxis(Vector3 axis, float angle)
	{
		if (Mathf.Abs(angle) < 1e-6f || axis.IsZeroApprox())
		{
			return Quaternion.Identity;
		}

		return new Quaternion(axis.Normalized(), angle);
	}

	/// <summary>Whether the drawn transform has come to rest on the newest stated one.</summary>
	public bool Settled =>
		_velocity == Vector3.Zero && _spinAngle <= 1e-6f && _scalarRate == 0.0 &&
		_position == Newest.Origin && _rotation.AngleTo(_newestRotation) < 1e-3f &&
		_drawnScalar == NewestScalar;

	/// <summary>Moves the drawn transform to this frame and answers it.</summary>
	public Transform3D Advance(ulong nowUsec, double drawTick)
	{
		if (!_started)
		{
			return Newest;
		}

		if (_lastUsec != 0UL && nowUsec == _lastUsec)
		{
			return new Transform3D(new Basis(_rotation) * Basis.FromScale(Newest.Basis.Scale), _position);
		}

		if (TryAdvanceArrival(nowUsec, out Transform3D fitted)) return fitted;  // Engine_TickTimeline.ArrivalFit.cs

		double seconds = _lastUsec == 0UL || nowUsec <= _lastUsec
			? 0.0
			: System.Math.Min((nowUsec - _lastUsec) * 1e-6, 0.25);
		_lastUsec = nowUsec;

		// Moved by the frame's time at the guest's own pace — slower than real time under load —
		// and the stated motion (Engine_DrawAdvance).
		double span = _stamp - _previousStamp;
		double maxSpan = System.Math.Max(span, 1.0);

		// A source written only on some ticks has stopped once its next change is overdue: past
		// half its own interval beyond where that change was due, plus the draw latency's tick.
		bool overdue = !double.IsNaN(drawTick) &&
			drawTick - _stamp > (_stillWhenUnchanged ? maxSpan + Lead : (1.5 * maxSpan) + 1.0);
		if (overdue)
		{
			_afterIdleGap = false;
			if (_historyCount > 0)
			{
				_history[0] = _history[_historyCount - 1];
				_historyCount = 1;
			}
			_previous = Newest;
			_velocity = Vector3.Zero;
			_spinAngle = 0f;
			_spinRate = 0.0;
			_scalarRate = 0.0;
		}
		else if (!double.IsNaN(drawTick) && _afterIdleGap && _historyCount == 2 && drawTick < _history[0].Stamp)
		{
			// First step out of idle while MarginTicks places drawTick slightly behind _previousStamp:
			// start the idle-exit segment at drawTick (clamped within 1.5 ticks) so motion begins
			// immediately without stalling at alpha 0.0.
			_history[0].Stamp = System.Math.Max(_history[1].Stamp - 1.5, drawTick);
			_previousStamp = _history[0].Stamp;
			span = _stamp - _previousStamp;
			ComputeSegmentMotion(
				in _history[0], in _history[1],
				out _velocity, out _spinAxis, out _spinAngle, out _spinRate, out _scalarRate);
		}

		// The reference: blend the exact bracketing pair in the multi-sample history ring when
		// DrawTick sits behind _previousStamp (including 30 Hz half-tick cameras under MarginTicks),
		// keeping feed-forward velocity collinear with the active bracket.
		double maxAlpha = (_stillWhenUnchanged && !_afterIdleGap) ? 1.0 + Lead : 1.0;
		double rawAlpha = double.IsNaN(drawTick) || overdue || span <= 0.0
			? 1.0
			: (drawTick - _previousStamp) / span;
		Vector3 stepVelocity = _velocity;
		Vector3 stepSpinAxis = _spinAxis;
		double stepSpinRate = _spinRate;
		double stepScalarRate = _scalarRate;
		Vector3 target;
		Quaternion turn;
		float scalarTarget;
		if (!overdue && !double.IsNaN(drawTick) && rawAlpha < 0.0 && _historyCount >= 3)
		{
			int k = _historyCount - 3;
			while (k > 0 && drawTick < _history[k].Stamp)
			{
				--k;
			}

			ref readonly Sample s0 = ref _history[k];
			ref readonly Sample s1 = ref _history[k + 1];
			double segSpan = s1.Stamp - s0.Stamp;
			double segAlpha = segSpan > 0.0
				? System.Math.Clamp((drawTick - s0.Stamp) / segSpan, 0.0, 1.0)
				: 1.0;
			ComputeSegmentMotion(
				in s0, in s1,
				out stepVelocity, out stepSpinAxis, out float segSpinAngle, out stepSpinRate, out stepScalarRate);
			target = s0.Transform.Origin.Lerp(s1.Transform.Origin, (float)segAlpha);
			turn = segSpinAngle > 1e-6f
				? s0.Rotation * SafeAngleAxis(stepSpinAxis, (float)(segSpinAngle * segAlpha))
				: s1.Rotation;
			scalarTarget = Mathf.Lerp(s0.Scalar, s1.Scalar, (float)segAlpha);
		}
		else if (_historyCount >= 2 && !overdue)
		{
			ref readonly Sample s0 = ref _history[_historyCount - 2];
			ref readonly Sample s1 = ref _history[_historyCount - 1];
			double alpha = System.Math.Clamp(rawAlpha, 0.0, maxAlpha);
			target = s0.Transform.Origin.Lerp(s1.Transform.Origin, (float)alpha);
			turn = _spinAngle > 1e-6f
				? s0.Rotation * SafeAngleAxis(_spinAxis, (float)(_spinAngle * alpha))
				: _newestRotation;
			scalarTarget = Mathf.Lerp(s0.Scalar, s1.Scalar, (float)alpha);
		}
		else
		{
			target = Newest.Origin;
			turn = _newestRotation;
			scalarTarget = NewestScalar;
		}

		double stated = overdue ? 0.0 : Engine_DrawAdvance.Ticks(seconds, nowUsec, drawTick) / TicksPerSecond;
		if (stated > 0.0 && stepVelocity.LengthSquared() > 1e-8f)
		{
			Vector3 feed = stepVelocity * (float)stated;
			if (_afterIdleGap && rawAlpha >= maxAlpha)
			{
				Vector3 velDir = stepVelocity.Normalized();
				float room = (target - _position).Dot(velDir);
				float feedLen = feed.Length();
				feed = room > 0f ? velDir * System.Math.Min(room, feedLen) : Vector3.Zero;
			}

			_position += feed;
		}
		if (stepSpinRate > 0.0)
		{
			_rotation = (_rotation * SafeAngleAxis(stepSpinAxis, (float)(stepSpinRate * stated))).Normalized();
		}

		_drawnScalar += (float)(stepScalarRate * stated);

		double pull = 1.0 - System.Math.Exp(-Gain * seconds);
		Vector3 error = target - _position;
		if (error.Length() > SnapMetres)
		{
			++Snaps;
			_position = target;
		}
		else
		{
			Vector3 step = error * (float)pull;
			float limit = (float)(MaxCorrection * System.Math.Max(stepVelocity.Length(), MinSpeed) * seconds);
			if (step.Length() > limit)
			{
				step = step.Normalized() * limit;
				++Saturated;
			}

			_position += step;
		}

		float off = _rotation.AngleTo(turn);
		if (off > SnapRadians)
		{
			++Snaps;
			_rotation = turn;
		}
		else if (off > 1e-6f)
		{
			double limit = MaxCorrection * System.Math.Max(stepSpinRate, MinTurn) * seconds;
			double t = off * pull > limit ? limit / off : pull;
			_rotation = _rotation.Slerp(turn, (float)t).Normalized();
		}

		float scalarError = scalarTarget - _drawnScalar;
		if (Mathf.Abs(scalarError) > SnapScalar)
		{
			_drawnScalar = scalarTarget;
		}
		else
		{
			float step = scalarError * (float)pull;
			float limit = (float)(MaxCorrection * System.Math.Max(System.Math.Abs(stepScalarRate), MinScalarRate) * seconds);
			_drawnScalar += Mathf.Clamp(step, -limit, limit);
		}

		// Settle exactly on a thing that stopped: no motion stated, and within a hair of its place.
		// The corrections approach their target and never reach it, so without this a body that
		// once moved would be re-placed every frame for ever.
		if (_velocity == Vector3.Zero && (Newest.Origin - _position).LengthSquared() < 1e-6f)
		{
			_position = Newest.Origin;
		}

		if (_spinAngle <= 1e-6f && _rotation.AngleTo(_newestRotation) < 1e-3f)
		{
			_rotation = _newestRotation;
		}

		if (_scalarRate == 0.0 && Mathf.Abs(scalarTarget - _drawnScalar) < 1e-4f)
		{
			_drawnScalar = scalarTarget;
		}

		return new Transform3D(new Basis(_rotation) * Basis.FromScale(Newest.Basis.Scale), _position);
	}
}
