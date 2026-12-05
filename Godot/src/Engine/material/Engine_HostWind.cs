using System;
using Godot;
using Refii.Level;

namespace Refii.Models;

/// <summary>
/// Pure managed host wind solver for Modern mode, replacing <c>GetClassicFrame</c> polling
/// in <see cref="Engine_SceneWind"/>. Advances gust speed and 3D wind vector deterministically from
/// the unified <see cref="WeatherTheme"/> wind parameters on guest simulation time
/// (<see cref="Refii.Core.Engine_DrawAdvance.Seconds"/>).
/// </summary>
public static class Engine_HostWind
{
    private static float _phaseTime;
    private static float _treeClock;
    private static float _treePhase;
    private static float _azimuthDeg;
    private static float _elevationDeg;
    private static float _strength;
    private static float _targetAzimuthDeg;
    private static float _targetElevationDeg;
    private static float _targetStrength;
    private static float _nextChangeTimer;
    private static uint _rngState = 0x51A7F00Du;
    private static bool _initialized;

    /// <summary>Resets wind solver state across level changes and unit tests.</summary>
    public static void Reset()
    {
        _phaseTime = 0f;
        _treeClock = 0f;
        _treePhase = 0f;
        _azimuthDeg = 0f;
        _elevationDeg = 0f;
        _strength = 0f;
        _targetAzimuthDeg = 0f;
        _targetElevationDeg = 0f;
        _targetStrength = 0f;
        _nextChangeTimer = 0f;
        _rngState = 0x51A7F00Du;
        _initialized = false;
    }

    private static float NextUnit()
    {
        // Xorshift32: deterministic, allocation-free pseudo-random float in [0, 1).
        uint x = _rngState;
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
        _rngState = x != 0u ? x : 0x51A7F00Du;
        return (_rngState & 0x00FFFFFFu) / 16777216f;
    }

    private static void PickTargets(WeatherTheme theme)
    {
        float minStr = MathF.Min(theme.WindStrengthMin, theme.WindStrengthMax);
        float maxStr = MathF.Max(theme.WindStrengthMin, theme.WindStrengthMax);
        float minAz = MathF.Min(theme.WindXyRotationMin, theme.WindXyRotationMax);
        float maxAz = MathF.Max(theme.WindXyRotationMin, theme.WindXyRotationMax);
        float minEl = MathF.Min(theme.WindElevationMin, theme.WindElevationMax);
        float maxEl = MathF.Max(theme.WindElevationMin, theme.WindElevationMax);

        _targetStrength = MathF.Max(0f, Mathf.Lerp(minStr, maxStr, NextUnit()));
        _targetAzimuthDeg = Mathf.Lerp(minAz, maxAz, NextUnit());
        _targetElevationDeg = Mathf.Lerp(minEl, maxEl, NextUnit());
    }

    /// <summary>
    /// Advances wind state by <paramref name="worldDelta"/> seconds and outputs guest Z-up direction,
    /// scalar strength, and tree sway clock/phase.
    /// </summary>
    public static void Step(
        float worldDelta,
        WeatherTheme? theme,
        out Vector3 direction,
        out float strength,
        out float treeSpeed,
        out float treeClock,
        out float treePhase)
    {
        float dt = float.IsFinite(worldDelta) && worldDelta > 0f ? MathF.Min(worldDelta, 0.25f) : 0f;
        if (theme is not { HasWind: true })
        {
            direction = new Vector3(1f, 0f, 0f);
            strength = 0f;
            treeSpeed = 0f;
            if (dt > 0f)
            {
                _phaseTime += dt;
            }
            treeClock = _treeClock;
            treePhase = _treePhase;
            return;
        }

        if (!_initialized)
        {
            _initialized = true;
            _azimuthDeg = 0.5f * (theme.WindXyRotationMin + theme.WindXyRotationMax);
            _elevationDeg = 0.5f * (theme.WindElevationMin + theme.WindElevationMax);
            _strength = MathF.Max(0f, 0.5f * (theme.WindStrengthMin + theme.WindStrengthMax));
            PickTargets(theme);
            _nextChangeTimer = MathF.Max(0.25f, theme.WindChangeFrequency);
        }

        if (dt > 0f)
        {
            _phaseTime += dt;
            _nextChangeTimer -= dt;
            if (_nextChangeTimer <= 0f)
            {
                float freq = MathF.Max(0.25f, theme.WindChangeFrequency);
                _nextChangeTimer = freq * (0.75f + 0.5f * NextUnit());
                PickTargets(theme);
            }

            float duration = MathF.Max(0.1f, theme.WindChangeDuration);
            float alpha = Math.Clamp(dt / duration, 0f, 1f);
            _azimuthDeg = Mathf.Lerp(_azimuthDeg, _targetAzimuthDeg, alpha);
            _elevationDeg = Mathf.Lerp(_elevationDeg, _targetElevationDeg, alpha);
            _strength = Mathf.Lerp(_strength, _targetStrength, alpha);
        }

        // Apply high-frequency gust & directional flutter within authored variation bounds.
        float dirVar = theme.WindDirectionVariation;
        float strVar = theme.WindStrengthVariation;
        float gustAz = _azimuthDeg + MathF.Sin(_phaseTime * 1.13f) * dirVar;
        float gustEl = _elevationDeg + MathF.Cos(_phaseTime * 0.87f) * (dirVar * 0.35f);
        float gustSpeed = MathF.Max(0f, _strength + MathF.Sin(_phaseTime * 1.61f) * strVar);

        float minStrClamp = MathF.Max(0f, MathF.Min(theme.WindStrengthMin, theme.WindStrengthMax) - MathF.Abs(strVar));
        float maxStrClamp = MathF.Max(minStrClamp, MathF.Max(theme.WindStrengthMin, theme.WindStrengthMax) + MathF.Abs(strVar));
        gustSpeed = Math.Clamp(gustSpeed, minStrClamp, maxStrClamp);

        float azRad = Mathf.DegToRad(gustAz);
        float elRad = Mathf.DegToRad(Math.Clamp(gustEl, -85f, 85f));
        float cosEl = MathF.Cos(elRad);
        direction = new Vector3(
            MathF.Cos(azRad) * cosEl,
            MathF.Sin(azRad) * cosEl,
            MathF.Sin(elRad));
        float len = direction.Length();
        direction = len > 1e-6f ? direction / len : new Vector3(1f, 0f, 0f);
        strength = gustSpeed;

        treeSpeed = gustSpeed;
        if (dt > 0f)
        {
            _treeClock += dt;
            _treePhase += dt * (1f + gustSpeed * 0.25f);
        }

        treeClock = _treeClock;
        treePhase = _treePhase;
    }
}
