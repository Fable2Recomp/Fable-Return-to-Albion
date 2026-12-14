using System;

namespace Refii.Ui;

/// <summary>
/// Host-owned continuous clock for timing meters (jobs and expressions).
/// </summary>
/// <remarks>
/// The guest advances its timing meter in 15 Hz steps using a millisecond GUI clock
/// (<c>sub_822B6F38</c> -&gt; <c>sub_822ACA60</c> -&gt; <c>sub_822ACBF8</c>), so
/// <c>speed</c> arrives in percent per millisecond (<see cref="GuestClockUnit"/> = 0.001 s)
/// and reflects at <c>[0, 100]</c> by negating velocity.
///
/// This clock integrates that trajectory locally at display refresh using the pause-safe host
/// wall clock (<c>Engine_DrawnFrame.WorldWallUsec</c>), reconciles sparse guest lifecycle and
/// bounce updates without backwards sawtooth snaps, and supports instant OS-timestamp press
/// latching so the visual marker freezes on the exact frame of input.
/// </remarks>
public sealed class Engine_TimingMeterClock
{
    /// <summary>Seconds per guest GUI clock unit (milliseconds).</summary>
    public const float GuestClockUnit = 0.001f;

    /// <summary>Maximum time (usec) a visual press freeze waits for guest confirmation.</summary>
    public const ulong PressFreezeTimeoutUsec = 250_000UL;

    private bool _active;
    private float _position;
    private float _speedPerSec;
    private ulong _lastUsec;
    private bool _pressFrozen;
    private float _frozenPosition;
    private ulong _pressFrozenUsec;
    private float _lastGuestPos = float.NaN;
    private float _lastGuestSpeed = float.NaN;

    /// <summary>Whether the host clock is currently tracking an active pip.</summary>
    public bool Active => _active;

    /// <summary>Whether the visual pip is frozen waiting for guest press acknowledgement.</summary>
    public bool IsPressFrozen => _pressFrozen;

    /// <summary>Current pip position along <c>[0, 100]</c>.</summary>
    public float Position => _pressFrozen ? _frozenPosition : _position;

    /// <summary>Current signed pip velocity in percent per second.</summary>
    public float SpeedPerSec => _speedPerSec;

    /// <summary>Clears all tracking and press-freeze state.</summary>
    public void Reset()
    {
        _active = false;
        _position = 0f;
        _speedPerSec = 0f;
        _lastUsec = 0UL;
        _pressFrozen = false;
        _frozenPosition = 0f;
        _pressFrozenUsec = 0UL;
        _lastGuestPos = float.NaN;
        _lastGuestSpeed = float.NaN;
    }

    /// <summary>
    /// Synchronizes host kinematics with a guest timing-meter snapshot.
    /// Repeated identical snapshots are no-ops so display-rate frames integrate purely locally.
    /// </summary>
    public void SyncFromGuest(bool running, float guestPosition, float guestSpeedPerMs, ulong wallUsec)
    {
        if (!running)
        {
            Reset();
            return;
        }

        float clampedGuestPos = Math.Clamp(guestPosition, 0f, 100f);
        float speedPerSec = float.IsFinite(guestSpeedPerMs) ? guestSpeedPerMs / GuestClockUnit : 0f;
        bool sampleChanged = guestPosition != _lastGuestPos || guestSpeedPerMs != _lastGuestSpeed;

        if (!_active)
        {
            _active = true;
            _position = clampedGuestPos;
            _speedPerSec = speedPerSec;
            _lastUsec = wallUsec;
            _pressFrozen = false;
            _lastGuestPos = guestPosition;
            _lastGuestSpeed = guestSpeedPerMs;
            return;
        }

        if (!sampleChanged)
        {
            return;
        }

        _lastGuestPos = guestPosition;
        _lastGuestSpeed = guestSpeedPerMs;

        if (_pressFrozen)
        {
            bool timedOut = wallUsec > _pressFrozenUsec && (wallUsec - _pressFrozenUsec) >= PressFreezeTimeoutUsec;
            bool rearmedElsewhere = MathF.Abs(clampedGuestPos - _frozenPosition) > 25f;
            if (!timedOut && !rearmedElsewhere)
            {
                return;
            }

            _pressFrozen = false;
        }

        AdvanceTo(wallUsec);

        float error = clampedGuestPos - _position;
        if (MathF.Abs(error) > 25f)
        {
            _position = clampedGuestPos;
            _speedPerSec = speedPerSec;
            return;
        }

        bool bounced = (_speedPerSec > 0f && speedPerSec < 0f) || (_speedPerSec < 0f && speedPerSec > 0f);
        _speedPerSec = speedPerSec;

        if (bounced)
        {
            // Guest crossed a [0, 100] wall first or host already reflected: align gently.
            _position = Math.Clamp(_position + (error * 0.35f), 0f, 100f);
            return;
        }

        bool aheadInTravelDir = (_speedPerSec > 0f && error > 0f) || (_speedPerSec < 0f && error < 0f);
        if (aheadInTravelDir || MathF.Abs(error) > 8f)
        {
            // Never snap backwards against travel direction for small sub-frame phase jitter.
            _position = Math.Clamp(_position + (error * 0.25f), 0f, 100f);
        }
    }

    /// <summary>Integrates the host pip to <paramref name="wallUsec"/> and returns its <c>[0, 100]</c> position.</summary>
    public float EvaluateAt(ulong wallUsec)
    {
        if (!_active)
        {
            return 0f;
        }

        if (_pressFrozen)
        {
            if (wallUsec > _pressFrozenUsec && (wallUsec - _pressFrozenUsec) >= PressFreezeTimeoutUsec)
            {
                _pressFrozen = false;
                _lastUsec = wallUsec;
            }
            else
            {
                return _frozenPosition;
            }
        }

        AdvanceTo(wallUsec);
        return _position;
    }

    /// <summary>
    /// Evaluates the exact pip position at <paramref name="pressWallUsec"/> and freezes the visual
    /// pip there until the guest acknowledges the press or re-arms.
    /// </summary>
    public bool LatchPress(ulong pressWallUsec, ulong currentWallUsec, out float latchedPosition)
    {
        if (!_active)
        {
            latchedPosition = 0f;
            return false;
        }

        if (_pressFrozen)
        {
            latchedPosition = _frozenPosition;
            return true;
        }

        ulong clampTarget = currentWallUsec != 0UL ? currentWallUsec : pressWallUsec;
        ulong evalUsec = pressWallUsec != 0UL ? Math.Min(pressWallUsec, clampTarget) : clampTarget;
        float pos = _position;
        float spd = _speedPerSec;

        if (_lastUsec != 0UL && evalUsec > _lastUsec)
        {
            float dt = Math.Clamp((evalUsec - _lastUsec) * 1e-6f, 0f, 0.25f);
            Reflect(ref pos, ref spd, dt);
        }
        else if (_lastUsec != 0UL && evalUsec < _lastUsec)
        {
            float backDt = Math.Min((_lastUsec - evalUsec) * 1e-6f, 0.05f);
            float backSpd = -spd;
            Reflect(ref pos, ref backSpd, backDt);
            spd = -backSpd;
        }

        _pressFrozen = true;
        _frozenPosition = pos;
        _pressFrozenUsec = clampTarget;
        _position = pos;
        _speedPerSec = spd;
        _lastUsec = clampTarget;
        latchedPosition = pos;
        return true;
    }

    private void AdvanceTo(ulong wallUsec)
    {
        if (_lastUsec == 0UL || wallUsec <= _lastUsec)
        {
            if (_lastUsec == 0UL)
            {
                _lastUsec = wallUsec;
            }
            return;
        }

        float dt = Math.Clamp((wallUsec - _lastUsec) * 1e-6f, 0f, 0.25f);
        _lastUsec = wallUsec;
        Reflect(ref _position, ref _speedPerSec, dt);
    }

    /// <summary>Advances <paramref name="pos"/> by <paramref name="speedPerSec"/> * <paramref name="dt"/>, reflecting at [0, 100].</summary>
    internal static void Reflect(ref float pos, ref float speedPerSec, float dt)
    {
        if (dt <= 0f || speedPerSec == 0f || !float.IsFinite(speedPerSec))
        {
            pos = Math.Clamp(pos, 0f, 100f);
            return;
        }

        pos += speedPerSec * dt;
        for (int i = 0; i < 8; ++i)
        {
            if (pos > 100f)
            {
                pos = 200f - pos;
                speedPerSec = -MathF.Abs(speedPerSec);
            }
            else if (pos < 0f)
            {
                pos = -pos;
                speedPerSec = MathF.Abs(speedPerSec);
            }
            else
            {
                break;
            }
        }

        pos = Math.Clamp(pos, 0f, 100f);
    }
}
