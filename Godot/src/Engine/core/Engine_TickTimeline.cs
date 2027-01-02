using Godot;

namespace Refii.Core;

/// <summary>
/// A transform the guest states — a body, the camera, a live effect — drawn smoothly on Godot's
/// own pause-frozen wall clock (<see cref="Engine_ArrivalFit"/>), completely decoupled from guest
/// tick stamps, <see cref="Refii.Entities.Engine_DrawnFrame.DrawTick"/>, and playhead pace.
/// </summary>
public sealed partial class Engine_TickTimeline
{
	/// <summary>
	/// Step, in metres, past which a sample is treated as a teleport rather than travel, restarting
	/// the smoother immediately instead of gliding across.
	/// </summary>
	public const float TeleportMetres = 4f;

	/// <summary>Retained diagnostic constant for compatibility.</summary>
	public const double Lead = Engine_PairPlayhead.Ceiling - 1.0;

	/// <summary>Errors past these bounds snap at once.</summary>
	public const float SnapMetres = 1f;

	public const float SnapRadians = 0.7f;

	private readonly bool _stillWhenUnchanged;
	private bool _started;
	private Engine_ArrivalFit? _arrivals;
	private Transform3D _older;
	private Transform3D _previous;
	private bool _hasOlder;
	private double _previousStamp;
	private double _stamp;
	private Quaternion _newestRotation = Quaternion.Identity;
	private Vector3 _position;
	private Quaternion _rotation = Quaternion.Identity;
	private float _drawnScalar;
	private ulong _lastUsec;

	/// <summary>The draw tick of the last smoothed draw; NaN while the body rests or is tick-locked.</summary>
	private double _smoothedTick = double.NaN;

	/// <summary>The glide from the last smoothed draw onto the tick-locked path.</summary>
	private Transform3D _takeoverFrom;
	private Transform3D _takeoverTo;
	private double _takeoverStart;
	private double _takeoverEnd = double.NegativeInfinity;

	/// <param name="stillWhenUnchanged">
	/// True for a placement the guest writes on every tick it moves (a body, the camera); false for
	/// sparse emitters (FX/meshless records) that only rewrite on some ticks and clamp rather than coasting.
	/// </param>
	public Engine_TickTimeline(bool stillWhenUnchanged = true)
	{
		_stillWhenUnchanged = stillWhenUnchanged;
	}

	/// <summary>The newest stated transform.</summary>
	public Transform3D Newest { get; private set; }

	/// <summary>The previous stated transform before <see cref="Newest"/>.</summary>
	public Transform3D Previous => _previous;

	/// <summary>The newest stated companion value (e.g. camera field of view).</summary>
	public float NewestScalar { get; private set; }

	/// <summary>The companion value as last drawn.</summary>
	public float DrawnScalar => _drawnScalar;

	/// <summary>The transform most recently drawn without mutating timeline state or advancing clocks.</summary>
	public Transform3D DrawnTransform =>
		_started ? new Transform3D(new Basis(_rotation) * Basis.FromScale(Newest.Basis.Scale), _position) : Newest;

	public bool Empty => !_started;

	public double NewestTick => _started ? _stamp : 0.0;

	/// <summary>Whether an <see cref="Engine_ArrivalFit"/> smoother is actively driving this timeline.</summary>
	public bool FittingArrivals => _arrivals is not null;

	/// <summary>Re-placements taken past the snap bounds; run total, for the debug channel.</summary>
	public static long Snaps;

	/// <summary>Frames on which a correction saturated; retained for telemetry compatibility.</summary>
	public static long Saturated;

	/// <summary>Whether the drawn transform has come to rest on the newest stated one.</summary>
	public bool Settled =>
		!_started ||
		(_arrivals is null &&
		 _position == Newest.Origin &&
		 _rotation.AngleTo(_newestRotation) < 1e-3f &&
		 _drawnScalar == NewestScalar);

	/// <summary>
	/// Normalized bracket fraction between the last two samples, retained for callers/tests inspecting segment phase.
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

	/// <summary>Starts over on a sample — a teleport, a load, a stated snap, or first sight.</summary>
	public void Reset(double tick, Transform3D sample, float scalar = 0f)
	{
		_started = true;
		Quaternion rot = sample.Basis.GetRotationQuaternion();
		_older = sample;
		_previous = sample;
		_hasOlder = false;
		_previousStamp = tick - 1.0;
		_stamp = tick;
		Newest = sample;
		NewestScalar = scalar;
		_newestRotation = rot;
		_position = sample.Origin;
		_rotation = rot;
		_drawnScalar = scalar;
		_lastUsec = 0UL;
		ForgetTakeover();
		ReleaseArrivals();
	}

	/// <summary>Resets this timeline to empty so reused timelines drop stale history.</summary>
	public void Clear()
	{
		_started = false;
		_hasOlder = false;
		_lastUsec = 0UL;
		ForgetTakeover();
		ReleaseArrivals();
	}

	/// <summary>
	/// Restates the ring and drawn transform as turned rightward by <paramref name="rightDegrees"/>
	/// about the vertical axis through <paramref name="pivot"/>.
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
	/// Restates the ring and drawn transform as turned by <paramref name="turn"/> about <paramref name="pivot"/>.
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

		_older = Turned(_older);
		_previous = Turned(_previous);
		Newest = Turned(Newest);
		_takeoverFrom = Turned(_takeoverFrom);
		_takeoverTo = Turned(_takeoverTo);
		_newestRotation = (rotation * _newestRotation).Normalized();
		_position = pivot + (turn * (_position - pivot));
		_rotation = (rotation * _rotation).Normalized();
		_arrivals?.TurnAbout(pivot, turn, rotation);
	}

	/// <summary>
	/// Records a stated transform sample. Movements rent an <see cref="Engine_ArrivalFit"/> smoother
	/// timed strictly on wall clock; stationary entities settle cleanly with zero runtime overhead.
	/// </summary>
	public void Observe(double tick, Transform3D sample, float scalar = 0f)
	{
		if (!_started)
		{
			Reset(tick, sample, scalar);
			return;
		}

		bool unchanged = sample.IsEqualApprox(Newest) && Mathf.IsEqualApprox(scalar, NewestScalar);
		if (unchanged)
		{
			bool laterTick = tick > _stamp;
			if (laterTick)
			{
				ShiftRing(tick);
			}

			if (_arrivals is not null && _stillWhenUnchanged)
			{
				_arrivals.Observe(Newest.Origin, _newestRotation, NewestScalar, still: true, laterTick);
			}

			return;
		}

		_arrivals ??= Engine_ArrivalFit.Rent(
			Newest.Origin, _newestRotation, NewestScalar,
			_position, _rotation, _drawnScalar,
			_stillWhenUnchanged,
			_lastUsec);

		Quaternion rot = sample.Basis.GetRotationQuaternion();
		_arrivals.Observe(sample.Origin, rot, scalar, still: false);

		ShiftRing(tick);
		Newest = sample;
		NewestScalar = scalar;
		_newestRotation = rot;
	}

	/// <summary>Current self-adapted draw delay from <see cref="Engine_ArrivalFit"/> in microseconds, or null when settled.</summary>
	public double? CurrentDelayUsec => _arrivals?.CurrentDelayUsec;

	/// <summary>Advances the drawn transform to this frame using pause-frozen wall time.</summary>
	public Transform3D Advance(ulong nowUsec, double drawTick = double.NaN) =>
		Advance(nowUsec, drawTick, sharedDelayUsec: null);

	/// <summary>Advances the drawn transform using an optional shared <see cref="Engine_ArrivalFit"/> delay override.</summary>
	public Transform3D Advance(ulong nowUsec, double drawTick, double? sharedDelayUsec)
	{
		if (!_started)
		{
			return Newest;
		}

		ulong clockUsec = nowUsec == Refii.Entities.Engine_DrawnFrame.NowUsec &&
			Refii.Entities.Engine_DrawnFrame.WorldWallUsec != 0UL
			? Refii.Entities.Engine_DrawnFrame.WorldWallUsec
			: nowUsec;

		if (_lastUsec != 0UL && clockUsec == _lastUsec)
		{
			return DrawnTransform;
		}

		_lastUsec = clockUsec;
		ForgetTakeover();
		if (_arrivals is null)
		{
			return DrawnTransform;
		}

		_arrivals.Advance(clockUsec, out _position, out _rotation, out _drawnScalar, sharedDelayUsec);
		if (_arrivals.Resting)
		{
			_position = Newest.Origin;
			_rotation = _newestRotation;
			_drawnScalar = NewestScalar;
			ReleaseArrivals();
			return DrawnTransform;
		}

		_smoothedTick = drawTick;
		return DrawnTransform;
	}

	/// <summary>
	/// Advances the drawn transform locked directly to <paramref name="drawTick"/> using the same
	/// tick-phase formula as <see cref="Refii.Animations.Engine_ClipPlayhead"/> (<c>drawTick - (_stamp - 1.0)</c>),
	/// eliminating <see cref="Engine_ArrivalFit"/> lag during scripted cutscenes while keeping
	/// <see cref="_position"/> and <see cref="_rotation"/> continuous for handoff back to free roam.
	/// </summary>
	/// <remarks>
	/// The smoother may have drawn the body ahead of this path. Joining the path where it stands now
	/// would pull the body back, so it glides from where it was drawn to the newest sample instead,
	/// and arrives on that sample's tick, where the two meet.
	/// </remarks>
	public Transform3D AdvanceTickLocked(double drawTick)
	{
		if (!_started)
		{
			return Newest;
		}

		ReleaseArrivals();

		if (double.IsNaN(drawTick))
		{
			_position = Newest.Origin;
			_rotation = _newestRotation;
			_drawnScalar = NewestScalar;
			return DrawnTransform;
		}

		if (!double.IsNaN(_smoothedTick))
		{
			_takeoverFrom = DrawnTransform;
			_takeoverTo = Newest;
			_takeoverStart = System.Math.Max(_smoothedTick, drawTick - 1.0);
			_takeoverEnd = _stamp;
			_smoothedTick = double.NaN;
		}

		if (_takeoverEnd > drawTick)
		{
			float glided = (float)System.Math.Clamp(
				(drawTick - _takeoverStart) / (_takeoverEnd - _takeoverStart), 0.0, 1.0);
			_position = _takeoverFrom.Origin.Lerp(_takeoverTo.Origin, glided);
			_rotation = _takeoverFrom.Basis.GetRotationQuaternion().Slerp(
				_takeoverTo.Basis.GetRotationQuaternion(), glided).Normalized();
			_drawnScalar = NewestScalar;
			return DrawnTransform;
		}

		double alpha = drawTick - (_stamp - 1.0);
		if (alpha >= 1.0)
		{
			_position = Newest.Origin;
			_rotation = _newestRotation;
			_drawnScalar = NewestScalar;
			return DrawnTransform;
		}

		float clampedAlpha = (float)System.Math.Clamp(alpha, _hasOlder ? -1.0 : 0.0, 1.0);
		Transform3D blended = Refii.Entities.Engine_DrawnFrame.Blend(
			_older, _previous, Newest, _hasOlder, clampedAlpha);
		_position = blended.Origin;
		_rotation = blended.Basis.GetRotationQuaternion().Normalized();
		_drawnScalar = NewestScalar;
		return DrawnTransform;
	}

	private void ShiftRing(double tick)
	{
		_older = (tick - _stamp) <= 1.5 ? _previous : Newest;
		_hasOlder = true;
		_previous = Newest;
		_previousStamp = _stamp;
		_stamp = tick;
	}

	private void ForgetTakeover()
	{
		_smoothedTick = double.NaN;
		_takeoverEnd = double.NegativeInfinity;
	}

	private void ReleaseArrivals()
	{
		if (_arrivals is not null)
		{
			Engine_ArrivalFit.Return(_arrivals);
			_arrivals = null;
		}
	}
}
