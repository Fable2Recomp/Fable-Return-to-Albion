using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Godot;

namespace Refii.Fx;

public sealed partial class Engine_FxSystem
{

    private bool _hasDoubleTrailSpan;

    /// <summary>True when an active <c>Mode == 3</c> double-trail span is driven by a host-animated weapon entity.</summary>
    public bool IsDoubleTrailHostDriven => _hasDoubleTrailSpan && _doubleSpanHostDriven;

    private bool _hasSingleTrailHead;

    /// <summary>
    /// One entry from a live guest <c>Mode == 3</c> double-trail ring in node-local Godot space,
    /// carrying the exact edge pair and the guest's per-slot keyframe cursor (<c>entry + 28</c>).
    /// </summary>
    public readonly record struct DoubleTrailRingPoint(Vector3 EdgeA, Vector3 EdgeB, float KeyTime);

    private const int MaxDoubleTrailRingPoints = 64;

    private readonly Vector3[] _ringPtsA = new Vector3[MaxDoubleTrailRingPoints];

    private readonly Vector3[] _ringPtsB = new Vector3[MaxDoubleTrailRingPoints];

    private readonly float[] _ringKeys = new float[MaxDoubleTrailRingPoints];

    private readonly float[] _trailRot0Scratch = new float[9];
    private readonly float[] _trailPlaceRotScratch = new float[9];
    private readonly float[] _trailRskScratch = new float[3];
    private readonly float[] _trailPlacePosScratch = new float[3];

    /// <summary>True when a direct guest <c>Mode == 3</c> double-trail ring snapshot is active.</summary>
    public bool HasDoubleTrailRing => _ringCount >= 2;

    /// <summary>Number of control points currently held in the direct guest double-trail ring.</summary>
    public int DoubleTrailRingCount => _ringCount;

    /// <summary>
    /// When true, <c>Mode == 3</c> double-trail emitters wait until <see cref="SetDoubleTrailSpan"/>
    /// supplies valid endpoints rather than spawning an emitter-basis fallback quad.
    /// </summary>
    public bool RequireDoubleTrailSpan { get; set; }

    /// <summary>
    /// When true, guest-driven <c>Mode == 2</c> single-trail emitters wait until
    /// <see cref="SetSingleTrailHead"/> supplies a valid head point rather than spawning at the root.
    /// </summary>
    public bool RequireSingleTrailHead { get; set; }

    /// <summary>
    /// When true, live <c>Type 9</c> spline/beam emitters (<c>CParticleSplineEmitterNode</c>) wait
    /// until <see cref="SetBeamSpline"/>, <see cref="SetBeamSplineForType"/>, or
    /// <see cref="SetSplineOverride"/> provides a valid baseline instead of drawing a 3m fallback bar.
    /// </summary>
    public bool RequireBeamSpline { get; set; }

    /// <summary>Number of <c>Type 9</c> beam/spline emitters built in this system.</summary>
    public int BeamEmitterCount { get; private set; }

    /// <summary>True when at least one <c>Type 9</c> beam/spline emitter exists in this system.</summary>
    public bool HasBeam => BeamEmitterCount > 0;

    /// <summary>
    /// Dynamic bounding sphere radius (in node-local metres) covering any distant stated splines,
    /// double-trail spans, single-trail heads, or multi-root chain offsets so off-root effects
    /// (such as a 12..18 m magic circle whose root stays at the Hero's feet) are not frustum-frozen.
    /// </summary>
    public float ActiveBoundRadius
    {
        get
        {
            float maxSq = _chainBoundRadius * _chainBoundRadius;
            if (_ringCount >= 2)
            {
                float rSq = _ringBoundRadius * _ringBoundRadius;
                if (rSq > maxSq) maxSq = rSq;
            }
            if (_hasDoubleTrailSpan)
            {
                float aSq = (_doubleSpanA[0] * _doubleSpanA[0]) + (_doubleSpanA[1] * _doubleSpanA[1]) + (_doubleSpanA[2] * _doubleSpanA[2]);
                float bSq = (_doubleSpanB[0] * _doubleSpanB[0]) + (_doubleSpanB[1] * _doubleSpanB[1]) + (_doubleSpanB[2] * _doubleSpanB[2]);
                if (aSq > maxSq) maxSq = aSq;
                if (bSq > maxSq) maxSq = bSq;
            }
            if (_hasSingleTrailHead)
            {
                float hSq = (_singleTrailHead[0] * _singleTrailHead[0]) + (_singleTrailHead[1] * _singleTrailHead[1]) + (_singleTrailHead[2] * _singleTrailHead[2]);
                if (hSq > maxSq) maxSq = hSq;
            }
            if (_splineOverride is { Length: > 0 })
            {
                float firstSq = (_splineOverride[0][0] * _splineOverride[0][0]) + (_splineOverride[0][1] * _splineOverride[0][1]) + (_splineOverride[0][2] * _splineOverride[0][2]);
                int mid = _splineOverride.Length >> 1;
                float midSq = (_splineOverride[mid][0] * _splineOverride[mid][0]) + (_splineOverride[mid][1] * _splineOverride[mid][1]) + (_splineOverride[mid][2] * _splineOverride[mid][2]);
                int last = _splineOverride.Length - 1;
                float lastSq = (_splineOverride[last][0] * _splineOverride[last][0]) + (_splineOverride[last][1] * _splineOverride[last][1]) + (_splineOverride[last][2] * _splineOverride[last][2]);
                if (firstSq > maxSq) maxSq = firstSq;
                if (midSq > maxSq) maxSq = midSq;
                if (lastSq > maxSq) maxSq = lastSq;
            }
            foreach (InstanceState inst in _instances)
            {
                foreach (EmitterRuntime rt in inst.Emitters)
                {
                    if (rt.HasWorldTrailOverride && rt.Particles.Count > 0)
                    {
                        ParticleState firstPt = rt.Particles[0];
                        float fSq = (firstPt.Pos[0] * firstPt.Pos[0]) + (firstPt.Pos[1] * firstPt.Pos[1]) + (firstPt.Pos[2] * firstPt.Pos[2]);
                        if (fSq > maxSq) maxSq = fSq;
                        ParticleState lastPt = rt.Particles[rt.Particles.Count - 1];
                        float lpSq = (lastPt.Pos[0] * lastPt.Pos[0]) + (lastPt.Pos[1] * lastPt.Pos[1]) + (lastPt.Pos[2] * lastPt.Pos[2]);
                        if (lpSq > maxSq) maxSq = lpSq;
                    }
                    if (rt.BeamSplineOverride is not { Length: > 0 } bp) continue;
                    int step = Math.Max(1, bp.Length / 4);
                    for (int i = 0; i < bp.Length; i += step)
                    {
                        float pSq = (bp[i][0] * bp[i][0]) + (bp[i][1] * bp[i][1]) + (bp[i][2] * bp[i][2]);
                        if (pSq > maxSq) maxSq = pSq;
                    }
                    int last = bp.Length - 1;
                    float lSq = (bp[last][0] * bp[last][0]) + (bp[last][1] * bp[last][1]) + (bp[last][2] * bp[last][2]);
                    if (lSq > maxSq) maxSq = lSq;
                }
            }
            return maxSq > 0f ? MathF.Sqrt(maxSq) + 4f : 0f;
        }
    }

    /// <summary>Returns and clears whether any beam spline or multi-root chain moved since the last emit.</summary>
    public bool ConsumeBeamDirty()
    {
        bool dirty = _beamDirty;
        _beamDirty = false;
        return dirty;
    }

    /// <summary>True when at least one emitter in this system renders as a ribbon (<c>Mode == 2</c> or <c>3</c>).</summary>
    public bool HasRibbon { get; private set; }

    /// <summary>True when at least one <c>Mode == 3</c> double trail is a melee weapon trail.</summary>
    public bool IsWeaponDoubleTrail { get; private set; }

    /// <summary>True when at least one emitter in this system runs in <c>Mode == 3</c> (double trail).</summary>
    public bool HasDoubleTrail
    {
        get
        {
            foreach (InstanceState inst in _instances)
            {
                foreach (EmitterRuntime rt in inst.Emitters)
                {
                    if (rt.Mode == 3)
                    {
                        return true;
                    }
                }
            }

            return false;
        }
    }

    /// <summary>
    /// Sets the two blade/span endpoints in node-local Godot space for host-driven <c>Mode == 3</c>
    /// double-trail spawning (converting to simulation layout <c>(x, z, y)</c>), with optional guest
    /// ring cursor metadata to deduplicate 15 Hz samples and detect ring resets.
    /// </summary>
    public void SetDoubleTrailSpan(
        Vector3 nodeLocalEdgeA,
        Vector3 nodeLocalEdgeB,
        bool hasGuestCursor = false,
        uint guestTail = 0u,
        uint guestCount = 0u)
    {
        float ax = nodeLocalEdgeA.X, ay = nodeLocalEdgeA.Z, az = nodeLocalEdgeA.Y;
        float bx = nodeLocalEdgeB.X, by = nodeLocalEdgeB.Z, bz = nodeLocalEdgeB.Y;

        if (hasGuestCursor)
        {
            if (_doubleSpanHostDriven)
            {
                _hasGuestDoubleCursor = false;
            }
            _doubleSpanHostDriven = false;
            if (_hasGuestDoubleCursor && (guestCount < _lastGuestDoubleCount || guestCount <= 1u))
            {
                ResetTrails(modeFilter: 3);
            }

            float dax = ax - _doubleSpanA[0], day = ay - _doubleSpanA[1], daz = az - _doubleSpanA[2];
            float dbx = bx - _doubleSpanB[0], dby = by - _doubleSpanB[1], dbz = bz - _doubleSpanB[2];
            bool advanced = !_hasGuestDoubleCursor ||
                            guestTail != _lastGuestDoubleTail ||
                            guestCount != _lastGuestDoubleCount ||
                            (dax * dax) + (day * day) + (daz * daz) + (dbx * dbx) + (dby * dby) + (dbz * dbz) > 1e-6f;
            if (advanced)
            {
                ++_doubleSpanSeq;
            }

            _hasGuestDoubleCursor = true;
            _lastGuestDoubleTail = guestTail;
            _lastGuestDoubleCount = guestCount;
        }
        else
        {
            _doubleSpanHostDriven = true;
            float dax = ax - _doubleSpanA[0], day = ay - _doubleSpanA[1], daz = az - _doubleSpanA[2];
            float dbx = bx - _doubleSpanB[0], dby = by - _doubleSpanB[1], dbz = bz - _doubleSpanB[2];
            if (_hasDoubleTrailSpan && IsWeaponDoubleTrail &&
                ((dax * dax) + (day * day) + (daz * daz) + (dbx * dbx) + (dby * dby) + (dbz * dbz)) > 1e-8f)
            {
                _liveWeaponTipDirty = true;
            }

            _hasGuestDoubleCursor = false;
            ++_doubleSpanSeq;
        }

        _doubleSpanA[0] = ax; _doubleSpanA[1] = ay; _doubleSpanA[2] = az;
        _doubleSpanB[0] = bx; _doubleSpanB[1] = by; _doubleSpanB[2] = bz;
        _hasDoubleTrailSpan = true;
        _doubleSpanFresh = true;
    }

    /// <summary>
    /// Replaces the direct guest <c>Mode == 3</c> double-trail ring (oldest to newest, in
    /// node-local Godot coordinates) with exact per-slot <c>KeyTime</c> values from the guest
    /// simulation ring. Used for unlatched guest-driven double trails such as flying Blades swords.
    /// </summary>
    public void SetDoubleTrailRing(ReadOnlySpan<DoubleTrailRingPoint> nodeLocalPoints)
    {
        if (nodeLocalPoints.Length < 2)
        {
            ClearDoubleTrailRing();
            return;
        }

        int count = Math.Min(nodeLocalPoints.Length, MaxDoubleTrailRingPoints);
        bool changed = count != _ringCount;
        float maxSq = 0f;
        for (int i = 0; i < count; i++)
        {
            DoubleTrailRingPoint pt = nodeLocalPoints[i];
            if (!changed &&
                (_ringPtsA[i].DistanceSquaredTo(pt.EdgeA) > 1e-6f ||
                 _ringPtsB[i].DistanceSquaredTo(pt.EdgeB) > 1e-6f ||
                 MathF.Abs(_ringKeys[i] - pt.KeyTime) > 1e-4f))
            {
                changed = true;
            }

            _ringPtsA[i] = pt.EdgeA;
            _ringPtsB[i] = pt.EdgeB;
            _ringKeys[i] = pt.KeyTime;

            float aSq = pt.EdgeA.LengthSquared();
            float bSq = pt.EdgeB.LengthSquared();
            if (aSq > maxSq) maxSq = aSq;
            if (bSq > maxSq) maxSq = bSq;
        }

        _ringCount = count;
        _ringBoundRadius = MathF.Sqrt(maxSq);
        _ringFresh = true;
        _doubleSpanHostDriven = false;
        _detachedParticles = true;
        if (changed)
        {
            _ringDirty = true;
        }
    }

    /// <summary>Clears any direct guest <c>Mode == 3</c> double-trail ring override.</summary>
    public void ClearDoubleTrailRing()
    {
        if (_ringCount > 0)
        {
            _ringCount = 0;
            _ringBoundRadius = 0f;
            _ringFresh = false;
            _ringDirty = true;
        }
    }

    /// <summary>Clears any host-supplied double-trail blade span.</summary>
    public void ClearDoubleTrailSpan()
    {
        _hasDoubleTrailSpan = false;
        _doubleSpanHostDriven = false;
        _hasGuestDoubleCursor = false;
        _doubleSpanFresh = false;
    }

    /// <summary>
    /// Sets the guest-driven <c>Mode == 2</c> single-trail head point in node-local Godot space
    /// (converting to simulation layout <c>(x, z, y)</c>), with optional guest ring cursor metadata.
    /// </summary>
    public void SetSingleTrailHead(
        Vector3 nodeLocalHead,
        bool hasGuestCursor = false,
        uint guestTail = 0u,
        uint guestCount = 0u)
    {
        float hx = nodeLocalHead.X, hy = nodeLocalHead.Z, hz = nodeLocalHead.Y;
        if (hasGuestCursor)
        {
            if (_hasGuestSingleCursor && (guestCount < _lastGuestSingleCount || guestCount <= 1u))
            {
                ResetTrails(modeFilter: 2);
            }

            float dx = hx - _singleTrailHead[0], dy = hy - _singleTrailHead[1], dz = hz - _singleTrailHead[2];
            bool advanced = !_hasGuestSingleCursor ||
                            guestTail != _lastGuestSingleTail ||
                            guestCount != _lastGuestSingleCount ||
                            (dx * dx) + (dy * dy) + (dz * dz) > 1e-6f;
            if (advanced)
            {
                ++_singleHeadSeq;
            }

            _hasGuestSingleCursor = true;
            _lastGuestSingleTail = guestTail;
            _lastGuestSingleCount = guestCount;
        }
        else
        {
            _hasGuestSingleCursor = false;
            ++_singleHeadSeq;
        }

        _singleTrailHead[0] = hx; _singleTrailHead[1] = hy; _singleTrailHead[2] = hz;
        _hasSingleTrailHead = true;
        _singleHeadFresh = true;
    }

    /// <summary>Clears any guest-driven single-trail head state.</summary>
    public void ClearSingleTrailHead()
    {
        _hasSingleTrailHead = false;
        _hasGuestSingleCursor = false;
        _singleHeadFresh = false;
    }

    /// <summary>Flushes active ribbon particles (<c>Mode == 2</c> and/or <c>Mode == 3</c>) on guest trail reset.</summary>
    public void ResetTrails(int modeFilter = 0)
    {
        bool clearedAny = false;
        foreach (InstanceState inst in _instances)
        {
            foreach (EmitterRuntime rt in inst.Emitters)
            {
                bool match = modeFilter == 0 ? rt.Mode is 2 or 3 : rt.Mode == modeFilter;
                if (!match || rt.Particles.Count == 0)
                {
                    continue;
                }

                for (int i = 0; i < rt.Particles.Count; i++)
                {
                    ReturnParticle(rt.Particles[i]);
                }

                rt.Particles.Clear();
                rt.SummaryValid = false;
                clearedAny = true;
            }
        }

        if (modeFilter is 0 or 3)
        {
            _lastSpawnedDoubleSpanSeq = -1;
            if (_ringCount > 0)
            {
                _ringCount = 0;
                _ringBoundRadius = 0f;
                _ringFresh = false;
                clearedAny = true;
            }
        }

        if (modeFilter is 0 or 2)
        {
            _lastSpawnedSingleHeadSeq = -1;
        }

        if (clearedAny)
        {
            LastRebased = true;
        }
    }

    /// <summary>Moves whenever <see cref="_splineOverride"/>'s points change; a beam built from an
    /// older set restates itself (<see cref="BeamTick"/>).</summary>
    private int _splineSerial;

    /// <summary>
    /// Overrides the control points of any Type 5 spline chain node (<c>CParticleSplineNode</c>,
    /// <c>vtable 0x820058C8</c>) with runtime endpoints in this effect node's local Godot space
    /// (corresponding to the guest's <c>sub_8322E858</c> override used by multi-dummy weapon
    /// augmentations such as <c>FX_64D9750B</c> and <c>FX_B0BF62DC</c>). Pass an empty span to
    /// clear the override and revert to the bank's authored spline points.
    /// </summary>
    public void SetSplineOverride(ReadOnlySpan<Vector3> nodeLocalPoints)
    {
        if (nodeLocalPoints.Length < 2)
        {
            _splineOverride = null;
            return;
        }

        bool wasNull = _splineOverride is null;
        bool changed = wasNull || _splineOverride!.Length != nodeLocalPoints.Length;
        if (_splineOverride is null || _splineOverride.Length != nodeLocalPoints.Length)
        {
            _splineOverride = new float[nodeLocalPoints.Length][];
            for (int i = 0; i < _splineOverride.Length; i++)
            {
                _splineOverride[i] = new float[3];
            }
        }

        for (int i = 0; i < nodeLocalPoints.Length; i++)
        {
            Vector3 p = nodeLocalPoints[i];
            // Godot node-local (x, y, z) -> simulation space (x, z, y) so ToGodot(sim) = (x, y, z).
            float[] at = _splineOverride[i];
            changed |= at[0] != p.X || at[1] != p.Z || at[2] != p.Y;
            at[0] = p.X;
            at[1] = p.Z;
            at[2] = p.Y;
        }

        if (changed)
        {
            ++_splineSerial;
            _beamDirty = true;
        }

        if (wasNull)
        {
            foreach (InstanceState inst in _instances)
            {
                if (inst.Frame != 0)
                {
                    continue;
                }

                foreach (EmitterRuntime rt in inst.Emitters)
                {
                    UpdateChain(rt.Chain, inst, rt.PlacePos, rt.PlaceRot, rt.Scale, rt.PosW, rt.RotW);
                    Array.Copy(rt.PosW, rt.PrevPos, 3);
                }
            }
        }
    }

    private void ApplyBeamOverrideToEmitter(EmitterRuntime rt, ReadOnlySpan<Vector3> nodeLocalPoints)
    {
        if (nodeLocalPoints.Length < 2)
        {
            if (rt.BeamSplineOverride is not null)
            {
                rt.BeamSplineOverride = null;
                rt.BeamSplineFresh = false;
                ++rt.BeamSplineSerial;
                _beamDirty = true;
            }
            return;
        }

        bool changed = rt.BeamSplineOverride is null || rt.BeamSplineOverride.Length != nodeLocalPoints.Length;
        if (rt.BeamSplineOverride is null || rt.BeamSplineOverride.Length != nodeLocalPoints.Length)
        {
            rt.BeamSplineOverride = new float[nodeLocalPoints.Length][];
            for (int i = 0; i < rt.BeamSplineOverride.Length; i++)
            {
                rt.BeamSplineOverride[i] = new float[3];
            }
        }

        for (int i = 0; i < nodeLocalPoints.Length; i++)
        {
            Vector3 p = nodeLocalPoints[i];
            float[] at = rt.BeamSplineOverride[i];
            changed |= at[0] != p.X || at[1] != p.Z || at[2] != p.Y;
            at[0] = p.X;
            at[1] = p.Z;
            at[2] = p.Y;
        }

        rt.BeamSplineFresh = true;
        if (changed)
        {
            ++rt.BeamSplineSerial;
            _beamDirty = true;
        }
    }

    /// <summary>
    /// Sets or clears the runtime spline points (in node-local Godot space) for the <paramref name="beamIndex"/>-th
    /// <c>Type 9</c> beam emitter in this system.
    /// </summary>
    public void SetBeamSpline(int beamIndex, ReadOnlySpan<Vector3> nodeLocalPoints)
    {
        foreach (InstanceState inst in _instances)
        {
            foreach (EmitterRuntime rt in inst.Emitters)
            {
                if (rt.Beam && rt.BeamIndex == beamIndex)
                {
                    ApplyBeamOverrideToEmitter(rt, nodeLocalPoints);
                    return;
                }
            }
        }
    }

    /// <summary>
    /// Sets or clears the runtime spline points (in node-local Godot space) for the <paramref name="occurrence"/>-th
    /// <c>Type 9</c> beam emitter matching <paramref name="emitterEntityId"/> (<c>FxEmitter.EntityId</c>),
    /// falling back to <paramref name="occurrence"/> by beam index if no entity ID matches. Returns the
    /// matched <c>BeamIndex</c> (<c>-1</c> if none).
    /// </summary>
    public int SetBeamSplineForType(uint emitterEntityId, int occurrence, ReadOnlySpan<Vector3> nodeLocalPoints)
    {
        if (emitterEntityId != 0u)
        {
            int seen = 0;
            foreach (InstanceState inst in _instances)
            {
                foreach (EmitterRuntime rt in inst.Emitters)
                {
                    if (!rt.Beam || rt.Def?.EntityId != emitterEntityId) continue;
                    if (seen == occurrence)
                    {
                        ApplyBeamOverrideToEmitter(rt, nodeLocalPoints);
                        return rt.BeamIndex;
                    }
                    seen++;
                }
            }
        }

        foreach (InstanceState inst in _instances)
        {
            foreach (EmitterRuntime rt in inst.Emitters)
            {
                if (rt.Beam && rt.BeamIndex == occurrence)
                {
                    ApplyBeamOverrideToEmitter(rt, nodeLocalPoints);
                    return rt.BeamIndex;
                }
            }
        }

        return -1;
    }

    /// <summary>Clears all per-beam spline overrides across this system.</summary>
    public void ClearBeamSplines()
    {
        foreach (InstanceState inst in _instances)
        {
            foreach (EmitterRuntime rt in inst.Emitters)
            {
                if (rt.Beam && rt.BeamSplineOverride is not null)
                {
                    rt.BeamSplineOverride = null;
                    rt.BeamSplineFresh = false;
                    ++rt.BeamSplineSerial;
                    _beamDirty = true;
                }
            }
        }
    }

    /// <summary>
    /// Updates per-chain (<c>part.Vector</c>) placement roots in node-local Godot space so multi-root
    /// directional spell effects (such as <c>FX_AE98BF4D</c>) place each type-vector at its own guest
    /// synthetic root instead of collapsing all sub-emitters onto root 0. Pass an empty span to reset
    /// all chains back to the instance placement.
    /// </summary>
    public void SetChainRoots(ReadOnlySpan<Transform3D> nodeLocalRoots)
    {
        if (nodeLocalRoots.Length == 0)
        {
            if (!_hasChainRoots)
            {
                return;
            }

            _hasChainRoots = false;
            _chainBoundRadius = 0f;
            foreach (InstanceState inst in _instances)
            {
                foreach (EmitterRuntime rt in inst.Emitters)
                {
                    Array.Copy(inst.PlacePos, rt.PlacePos, 3);
                    Array.Copy(inst.PlaceRot, rt.PlaceRot, 9);
                    RefreshAlignedAxes(rt);
                }
                foreach (AttractorRuntime at in inst.Attractors)
                {
                    Array.Copy(inst.PlacePos, at.PlacePos, 3);
                    Array.Copy(inst.PlaceRot, at.PlaceRot, 9);
                }
                foreach (LightRuntime lt in inst.Lights)
                {
                    Array.Copy(inst.PlacePos, lt.PlacePos, 3);
                    Array.Copy(inst.PlaceRot, lt.PlaceRot, 9);
                }
            }
            _beamDirty = true;
            return;
        }

        float maxChainDistSq = 0f;
        bool anyChanged = false;
        Span<float> simPos = stackalloc float[3];
        Span<float> simRot = stackalloc float[9];

        static void GodotLocalToSimPlacement(in Transform3D root, Span<float> outPos, Span<float> outRot)
        {
            outPos[0] = root.Origin.X;
            outPos[1] = root.Origin.Z;
            outPos[2] = root.Origin.Y;

            // Simulation ToGodot swaps indices (1, 2): S * PlaceRot * S = root.Basis.
            Vector3 c0 = root.Basis.Column0;
            Vector3 c1 = root.Basis.Column1;
            Vector3 c2 = root.Basis.Column2;
            outRot[0] = c0.X; outRot[1] = c2.X; outRot[2] = c1.X;
            outRot[3] = c0.Z; outRot[4] = c2.Z; outRot[5] = c1.Z;
            outRot[6] = c0.Y; outRot[7] = c2.Y; outRot[8] = c1.Y;
        }

        for (int r = 0; r < nodeLocalRoots.Length; r++)
        {
            float dSq = nodeLocalRoots[r].Origin.LengthSquared();
            if (dSq > maxChainDistSq) maxChainDistSq = dSq;
        }
        _hasChainRoots = true;
        _chainBoundRadius = MathF.Sqrt(maxChainDistSq);

        foreach (InstanceState inst in _instances)
        {
            foreach (EmitterRuntime rt in inst.Emitters)
            {
                int idx = Math.Clamp(rt.ChainId, 0, nodeLocalRoots.Length - 1);
                GodotLocalToSimPlacement(in nodeLocalRoots[idx], simPos, simRot);
                for (int k = 0; k < 3; k++)
                {
                    if (MathF.Abs(rt.PlacePos[k] - simPos[k]) > 1e-4f)
                    {
                        anyChanged = true;
                        rt.PlacePos[k] = simPos[k];
                    }
                }
                bool rotChanged = false;
                for (int k = 0; k < 9; k++)
                {
                    if (MathF.Abs(rt.PlaceRot[k] - simRot[k]) > 1e-4f)
                    {
                        anyChanged = true;
                        rotChanged = true;
                        rt.PlaceRot[k] = simRot[k];
                    }
                }
                if (rotChanged)
                {
                    RefreshAlignedAxes(rt);
                }
                if (inst.Frame == 0)
                {
                    UpdateChain(rt.Chain, inst, rt.PlacePos, rt.PlaceRot, rt.Scale, rt.PosW, rt.RotW);
                    Array.Copy(rt.PosW, rt.PrevPos, 3);
                }
            }
            foreach (AttractorRuntime at in inst.Attractors)
            {
                int idx = Math.Clamp(at.ChainId, 0, nodeLocalRoots.Length - 1);
                GodotLocalToSimPlacement(in nodeLocalRoots[idx], simPos, simRot);
                for (int k = 0; k < 3; k++) at.PlacePos[k] = simPos[k];
                for (int k = 0; k < 9; k++) at.PlaceRot[k] = simRot[k];
            }
            foreach (LightRuntime lt in inst.Lights)
            {
                int idx = Math.Clamp(lt.ChainId, 0, nodeLocalRoots.Length - 1);
                GodotLocalToSimPlacement(in nodeLocalRoots[idx], simPos, simRot);
                for (int k = 0; k < 3; k++) lt.PlacePos[k] = simPos[k];
                for (int k = 0; k < 9; k++) lt.PlaceRot[k] = simRot[k];
                if (inst.Frame == 0)
                {
                    UpdateChain(lt.Chain, inst, lt.PlacePos, lt.PlaceRot, lt.Scale, lt.WorldPos, _trailRot0Scratch);
                }
            }
        }

        if (anyChanged)
        {
            _beamDirty = true;
        }
    }

    public void Build(FxBank bank, IEnumerable<FxPlacement> placements)
    {
        ReleaseAllParticles();
        _instances.Clear();
        ResolvedCount = 0;
        _detachedParticles = false;
        _previousGlobal = null;
        NeedsSceneLight = false;
        HasRibbon = false;
        IsWeaponDoubleTrail = false;
        _hasDoubleTrailSpan = false;
        _doubleSpanHostDriven = false;
        _hasGuestDoubleCursor = false;
        _lastGuestDoubleTail = 0u;
        _lastGuestDoubleCount = 0u;
        _doubleSpanSeq = 0;
        _lastSpawnedDoubleSpanSeq = -1;
        _liveWeaponTipDirty = false;
        _doubleSpanFresh = false;
        _ringCount = 0;
        _ringFresh = false;
        _ringDirty = false;
        _ringBoundRadius = 0f;
        _hasChainRoots = false;
        _chainBoundRadius = 0f;
        _hasSingleTrailHead = false;
        _hasGuestSingleCursor = false;
        _lastGuestSingleTail = 0u;
        _lastGuestSingleCount = 0u;
        _singleHeadSeq = 0;
        _lastSpawnedSingleHeadSeq = -1;
        _singleHeadFresh = false;

        foreach (FxPlacement p in placements)
        {
            if (p.EffectHash == 0 && p.EffectName.Length != 0) p.EffectHash = FxBank.Fnv1Lower(p.EffectName);
            var inst = new InstanceState { Place = p };
            float sc = p.Scale > 0.0001f ? p.Scale : 1f;
            float cy = MathF.Cos(p.Yaw), sy = MathF.Sin(p.Yaw);
            float[] placeRot = _trailPlaceRotScratch;
            if (p.HasRot) Array.Copy(p.Rot, placeRot, 9);
            else
            {
                placeRot[0] = cy; placeRot[1] = -sy; placeRot[2] = 0;
                placeRot[3] = sy; placeRot[4] = cy; placeRot[5] = 0;
                placeRot[6] = 0; placeRot[7] = 0; placeRot[8] = 1;
            }

            float[] rsk = _trailRskScratch;
            MatVec(placeRot, p.Socket, rsk);
            float[] placePos = _trailPlacePosScratch;
            placePos[0] = p.Pos[0] + (sc * rsk[0]);
            placePos[1] = p.Pos[1] + (sc * rsk[1]);
            placePos[2] = p.Pos[2] + (sc * rsk[2]);
            Array.Copy(placePos, inst.PlacePos, 3);
            inst.Lit[0] = inst.Lit[1] = inst.Lit[2] = 1f;
            Array.Copy(placeRot, inst.PlaceRot, 9);
            inst.Scale = sc;

            FxEffect? eff = bank.FindByHash(p.EffectHash);
            if (eff is null) continue;

            // A mod effect's authored scale and tint stand where the node's EffectScale and Tint
            // do; both are identity for every shipped effect. The socket offset above is the
            // placement's and keeps the placement's scale.
            if (eff.Scale > 0.0001f && eff.Scale != 1f)
            {
                sc *= eff.Scale;
                inst.Scale = sc;
            }

            Array.Copy(eff.Tint, inst.Tint, 3);
            // On Xbox 360, `UpdateFrequency == 0` was a 15 Hz simulation LOD (`dt = 1/15`, advancing
            // 2 authored frames per update) while `UpdateFrequency >= 1` ticked at 30 Hz (`dt = 1/30`,
            // advancing 1 authored frame per update). In Modern mode (`FableFx`), stepping at 15 Hz
            // caused visible 66.7ms keyframe stepping on short-lived particles (e.g. weapon sparkles)
            // and coarse polygonal gravity arcs (e.g. fountains). We step all emitters at full 30 Hz
            // (`Step = 1`, `DtSec = 1/30f`) while recording `AuthoredStep` (`2` for group 0, `1` for
            // group 1) so per-step drag, spawn spread, spin spread, and flipbook speed preserve their
            // exact authored per-second rates.
            // Fable 3 has no 15 Hz group (FxBank.FixedThirtyHertz).
            inst.AuthoredStep = bank.FixedThirtyHertz || eff.UpdateFrequency >= 1 ? 1f : 2f;
            inst.ScaleCarriesMotion = bank.ScaleCarriesMotion;
            inst.Step = 1;
            inst.DtSec = 1f / 30f;

            var chain = new List<ChainNode>();
            int curChain = -1;
            foreach (FxEffectPart part in eff.Parts)
            {
                if (part.Emitter < 0 || part.Emitter >= bank.Emitters.Count) continue;
                FxEmitter em = bank.Emitters[part.Emitter];
                if (part.Vector != curChain) { chain.Clear(); curChain = part.Vector; }

                var node = new ChainNode { Def = em };
                Array.Copy(em.Quat, node.Quat, 4);
                Array.Copy(em.Pos, node.Pos, 3);
                QuatToMat(node.Quat, node.LocalRot);

                if (em.TypeId == 4)
                {
                    var at = new AttractorRuntime { Def = em, Global = em.GlobalAttractor, ChainId = part.Vector };
                    Array.Copy(placePos, at.PlacePos, 3);
                    Array.Copy(placeRot, at.PlaceRot, 9);
                    foreach (ChainNode c in chain) at.Chain.Add(c.Clone());
                    at.Chain.Add(node.Clone());
                    inst.Attractors.Add(at);
                    chain.Add(node);
                    continue;
                }

                if (em.TypeId == 7 || em.TypeId == 8)
                {
                    var lt = new LightRuntime { Def = em, Scale = sc, ChainId = part.Vector };
                    Array.Copy(placePos, lt.PlacePos, 3);
                    Array.Copy(placeRot, lt.PlaceRot, 9);
                    foreach (ChainNode c in chain) lt.Chain.Add(c.Clone());
                    lt.Chain.Add(node.Clone());
                    UpdateChain(lt.Chain, inst, lt.PlacePos, lt.PlaceRot, sc, lt.WorldPos, _trailRot0Scratch);
                    foreach (ChainNode c in lt.Chain) { c.Angle = 0f; c.T = -1f; }
                    inst.Lights.Add(lt);
                    chain.Add(node);
                    continue;
                }

                if (!em.HasMotion) { chain.Add(node); continue; }

                var rt = new EmitterRuntime { Def = em, Beam = em.TypeId == 9, ChainId = part.Vector, Scale = sc };
                foreach (ChainNode c in chain) rt.Chain.Add(c.Clone());
                rt.Chain.Add(node.Clone());
                Array.Copy(placePos, rt.PlacePos, 3);
                Array.Copy(placeRot, rt.PlaceRot, 9);
                rt.Accum = MathF.Max(0f, em.InitialNum);
                rt.PositionalInteractable = em.PositionalInteractable;
                UpdateChain(rt.Chain, inst, placePos, placeRot, sc, rt.PosW, rt.RotW);
                foreach (ChainNode c in rt.Chain) { c.Angle = 0f; c.T = -1f; }
                Array.Copy(rt.PosW, rt.PrevPos, 3);

                if (part.System >= 0 && part.System < bank.Systems.Count && bank.Systems[part.System].Mode is >= 1 and <= 4)
                {
                    FxSystemDef sysd = bank.Systems[part.System];
                    rt.Mode = (int)sysd.Mode;
                    rt.Ribbon = sysd.Mode is 2 or 3;
                    rt.Frozen = false;
                    rt.LoopStart = sysd.LoopStartFrames;
                    rt.LoopEnd = sysd.LoopEndFrames;
                    rt.LoopCount = sysd.LoopCount;
                    // Chaining and drawing are independent: `Engine_FxBank` fills `ChildCount`
                    // from `xs.Children` and `Visuals` from `xs.Segments`, and nothing ties them.
                    // A system with under two children still chains (the transform hierarchy),
                    // and also builds visuals when it has any (e.g. a spell charge: one emitter
                    // with segments and no child hierarchy).
                    bool chained = sysd.ChildCount < 2;
                    if (chained)
                    {
                        ++ChainedNoVisuals;
                        chain.Add(node);
                        if (sysd.Visuals.Count == 0)
                        {
                            continue;
                        }

                        ++ChainedButDrawable;
                    }

                    ++VisualsBuilt;
                    rt.LifeFrames = sysd.LastStartFrames;
                    BuildVisuals(sysd, sc, rt.PlaceRot, rt.Visuals);
                    if (rt.Visuals.Count == 0)
                    {
                        ++BuiltButEmpty;
                    }
                    var slots = new List<string>();
                    foreach (VisualRuntime v in rt.Visuals)
                    {
                        if (v.IsMesh || v.Texture.Length == 0) { v.TexSlot = 0; continue; }
                        int si = slots.IndexOf(v.Texture);
                        if (si < 0)
                        {
                            si = slots.Count;
                            if (si < 4)
                            {
                                slots.Add(v.Texture);
                                rt.SlotFrames[si] = Math.Max(1, v.Cols) * Math.Max(1, v.Rows);
                                rt.SlotRandom[si] = v.RandomFrame;
                            }
                        }

                        v.TexSlot = Math.Min(si, 3);
                    }
                }

                if (em.ReleaseTrail && part.TrailSystem >= 0 && part.TrailSystem < bank.Systems.Count)
                {
                    FxSystemDef tsys = bank.Systems[part.TrailSystem];
                    if (tsys.Mode == 2 && tsys.ChildCount >= 2)
                    {
                        BuildVisuals(tsys, sc, rt.PlaceRot, rt.TrailVisuals);

                        rt.Trail = rt.TrailVisuals.Count != 0;
                        rt.TrailLife = tsys.LastStartFrames;
                    }
                }

                if (rt.Visuals.Count == 0) { chain.Add(node); continue; }
                if (_randomizePhase && !em.UseLife && !rt.Ribbon && !rt.Beam && rt.Mode == 1)
                {
                    rt.Accum = MathF.Max(0f, em.InitialNum) + Frand();
                }
                Array.Copy(em.Fades, rt.Fade, 4);
                if (p.MaxVisibilityDistance > 0f)
                {
                    float band = rt.Fade[3] - rt.Fade[2];
                    rt.Fade[3] = p.MaxVisibilityDistance;
                    rt.Fade[2] -= band;
                    rt.Fade[1] = MathF.Min(rt.Fade[1], rt.Fade[2]);
                    rt.Fade[0] = MathF.Min(rt.Fade[0], rt.Fade[1]);
                }

                rt.ZOrder = eff.ZSortEmitters ? part.Vector + 1 : 0;
                if (!em.AttachToRoot || rt.Ribbon || rt.Beam) _detachedParticles = true;
                if (rt.Beam) BeamInit(rt);
                inst.Emitters.Add(rt);
                chain.Add(node);
            }

            bool instNeedsSceneLight = false;
            for (int ei = 0; ei < inst.Emitters.Count; ei++)
            {
                EmitterRuntime rt = inst.Emitters[ei];
                if (!instNeedsSceneLight)
                {
                    foreach (VisualRuntime v in rt.Visuals)
                    {
                        if (v.SelfIllum < 0.999f) { instNeedsSceneLight = true; break; }
                    }
                    if (!instNeedsSceneLight)
                    {
                        foreach (VisualRuntime v in rt.TrailVisuals)
                        {
                            if (v.SelfIllum < 0.999f) { instNeedsSceneLight = true; break; }
                        }
                    }
                }
                for (int ai = 0; ai < inst.Attractors.Count; ai++)
                {
                    AttractorRuntime at = inst.Attractors[ai];
                    if (at.Global || rt.PositionalInteractable) rt.Attractors.Add(ai);
                }
            }

            if (instNeedsSceneLight)
            {
                NeedsSceneLight = true;
                AmbientProvider?.Invoke(placePos, inst.Lit);
            }

            if (inst.Emitters.Count != 0 || inst.Lights.Count != 0)
            {
                inst.Place.Resolved = true;
                p.Resolved = true;
                ResolvedCount++;
                _instances.Add(inst);
            }
        }

        bool hasRibbon = false;
        bool isWeaponDoubleTrail = false;
        int beamCount = 0;
        foreach (InstanceState builtInst in _instances)
        {
            foreach (EmitterRuntime rt in builtInst.Emitters)
            {
                if (rt.Beam)
                {
                    rt.BeamIndex = beamCount++;
                }
                if (!rt.Ribbon) continue;
                hasRibbon = true;
                if (rt.Mode == 3)
                {
                    string fxName = builtInst.Place.EffectName;
                    if (fxName.Contains("weapon", StringComparison.OrdinalIgnoreCase) ||
                        fxName.Contains("flourish", StringComparison.OrdinalIgnoreCase))
                    {
                        isWeaponDoubleTrail = true;
                    }
                    else
                    {
                        foreach (VisualRuntime vis in rt.Visuals)
                        {
                            if (vis.Texture.Contains("weapon", StringComparison.OrdinalIgnoreCase) ||
                                vis.Texture.Contains("flourish", StringComparison.OrdinalIgnoreCase))
                            {
                                isWeaponDoubleTrail = true;
                                break;
                            }
                        }
                    }
                }
            }
        }

        HasRibbon = hasRibbon;
        IsWeaponDoubleTrail = isWeaponDoubleTrail;
        BeamEmitterCount = beamCount;
        if (_randomizePhase && _baseSteps == 0 && _baseAccum == 0f)
        {
            _baseAccum = Frand() * FrameDt;
        }
    }

    private void InitParticleVisual(EmitterRuntime rt, ParticleState pt, float step, float authoredStep = 1f)
    {
        float spreadScale = authoredStep > 0f ? step / authoredStep : 1f;
        pt.Seg = 0;
        pt.LoopIter = 0;
        pt.HasBase = false;
        pt.Rot = 0f;
        pt.Spin = 0f;
        pt.SpinNext = 0f;
        pt.FlickX = 1f;
        pt.FlickY = 1f;
        for (int j = 0; j < 4; j++) pt.TexFrame[j] = 0f;
        pt.Seed = Frand();
        if (_colorVariation && !rt.Ribbon && !rt.Beam)
        {
            pt.HueShift = Math.Clamp(_instanceHueBias + (Srand2() * 0.65f), -1f, 1f);
            float intUnit = Math.Clamp(_instanceIntensityBias + (Srand2() * 0.65f), -1f, 1f);
            pt.IntensityScale = Refii.Core.Engine_ColorVariation.ComputeIntensityScale(intUnit, _maxIntensityVariation);
        }
        else
        {
            pt.HueShift = 0f;
            pt.IntensityScale = 1f;
        }
        VisualRuntime? v0 = rt.Visuals.Count == 0 ? null : rt.Visuals[0];
        if (v0 is null) return;
        if (v0.IsMesh)
        {
            pt.Rot = v0.OrRandAngle ? Frand() * TwoPi : 0f;
            // The guest's contract (FxVisual.MeshAlign): the axis is stated in the frame the
            // particles are stored in — the root's — and the visual's own frame alike; the
            // particle is born turned by the emitter's rotation, then the align.
            float[] raw = pt.AxisBody;
            if (v0.OrRandAxis)
            {
                float ax, ay, az, l2;
                do { ax = Srand2(); ay = Srand2(); az = Srand2(); l2 = (ax * ax) + (ay * ay) + (az * az); } while (l2 > 1f || l2 < 1e-8f);
                float il = 1f / MathF.Sqrt(l2);
                raw[0] = ax * il; raw[1] = ay * il; raw[2] = az * il;
            }
            else
            {
                raw[0] = v0.OrAxis[0]; raw[1] = v0.OrAxis[1]; raw[2] = v0.OrAxis[2];
                if (!VNorm(raw, 1e-4f)) { raw[0] = 0; raw[1] = 0; raw[2] = 1; }
            }

            MatVec(rt.PlaceRot, raw, pt.Axis);
            pt.Base ??= new float[9];
            MatMul(rt.RotW, v0.MeshAlign!, pt.Base);
            pt.Rot0 = pt.Rot;
            pt.HasBase = true;

            pt.FlickX = v0.HasRandScale ? v0.RsMin + (Frand() * v0.RsRange) : 1f;
            pt.PrevFlickX = pt.FlickX;
            pt.PrevRot = pt.Rot;
            pt.FlickY = pt.FlickX;
            float w = (step * v0.OrSpeed) + (Frand() * v0.OrSpread * spreadScale);
            pt.Spin = w;
            pt.SpinNext = w;
            return;
        }

        float r = Frand();
        for (int j = 0; j < 4; j++) pt.TexFrame[j] = rt.SlotRandom[j] ? rt.SlotFrames[j] * r : 0f;
        pt.Rot = v0.RotInitialRandom ? Frand() * TwoPi : 0f;
        if (v0.HasFlicker) RollSize(v0, pt);
        float rr = Frand();
        float sp = (step * v0.RotSpeed) + (((rr * v0.RotSpread) - (v0.RotSpread * 0.5f)) * spreadScale);
        pt.Spin = sp;
        pt.SpinNext = sp;
    }

    private void SpawnOne(InstanceState inst, EmitterRuntime rt, float frac)
    {
        FxEmitter d = rt.Def!;
        ParticleState pt = RentParticle();
        float[] off = _spawnOff;
        float[] dirw = _spawnDir;
        Array.Clear(off);
        Array.Clear(dirw);
        bool dirFromShape = false;
        if (d.SubType == 1 && d.SpawnRadius > 0f)
        {
            float z = (Frand() * 2f) - 1f;
            float phi = Frand() * TwoPi;
            float s = MathF.Sqrt(MathF.Max(0f, 1f - (z * z)));
            float[] o = _spawnO;
            o[0] = MathF.Cos(phi) * s; o[1] = MathF.Sin(phi) * s; o[2] = z;
            float r = d.ShapeFlagA ? d.SpawnRadius : Frand() * d.SpawnRadius;
            o[0] *= r; o[1] *= r; o[2] *= r;
            MatVec(rt.RotW, o, off);
            if (d.ShapeFlagB) { float[] od = _spawnOd; od[0] = off[0]; od[1] = off[1]; od[2] = off[2]; if (VNorm(od, 1e-4f)) { dirw[0] = od[0]; dirw[1] = od[1]; dirw[2] = od[2]; dirFromShape = true; } }
        }
        else if (d.SubType == 2 && d.SpawnRadius > 0f)
        {
            float phi = Frand() * TwoPi;
            float[] o = _spawnO;
            o[0] = MathF.Cos(phi); o[1] = MathF.Sin(phi); o[2] = 0f;
            float r = d.ShapeFlagA ? d.SpawnRadius : Frand() * d.SpawnRadius;
            o[0] *= r; o[1] *= r;
            MatVec(rt.RotW, o, off);
            if (d.ShapeFlagB) { float[] od = _spawnOd; od[0] = off[0]; od[1] = off[1]; od[2] = off[2]; if (VNorm(od, 1e-4f)) { dirw[0] = od[0]; dirw[1] = od[1]; dirw[2] = od[2]; dirFromShape = true; } }
        }

        if (!dirFromShape) ComputeDir(rt, dirw);

        // The shape offset takes the element's SetScale too: `sub_82A03D58` 0x82a03ec8
        // `vmaddfp v0, v7, v6, v8` = offset × splat(node+0x19C) + the lerped position.
        for (int k = 0; k < 3; k++) pt.Pos[k] = (off[k] * rt.Scale * _sizeScale) + ((rt.PosW[k] - rt.PrevPos[k]) * frac) + rt.PrevPos[k];
        // Record the birth position into PrevPos before the initial StepParticle advance so newly
        // spawned particles interpolate smoothly from their spawn point across their very first step.
        pt.PrevPos[0] = pt.Pos[0]; pt.PrevPos[1] = pt.Pos[1]; pt.PrevPos[2] = pt.Pos[2];
        pt.HasPrev = true;

        int f = (int)rt.Age;
        float dts = inst.DtSec;
        float speed = d.Generic[4].EvalFrame(f) + (Frand() * d.Generic[5].EvalFrame(f));
        if (inst.ScaleCarriesMotion) speed *= _sizeScale;
        pt.Vel[0] = dirw[0] * speed * dts;
        pt.Vel[1] = dirw[1] * speed * dts;
        pt.Vel[2] = dirw[2] * speed * dts;

        bool hasAttr = rt.Attractors.Count != 0;
        bool hasP14 = !d.Generic[14].IsEmpty;
        bool hasVec0 = !d.Vec0.IsEmpty;
        StepParticle(inst, rt, pt, hasAttr, hasP14, hasVec0);
        pt.Life = ComputeParticleLife(d.UseLife, d.LifetimeFrames, rt.LoopCount, rt.LifeFrames);

        InitParticleVisual(rt, pt, inst.Step, inst.AuthoredStep);
        if (rt.Mode == 3)
        {
            if (!_doubleSpanHostDriven && _ringCount >= 2)
            {
                ReturnParticle(pt);
                return;
            }
            if (_hasDoubleTrailSpan)
            {
                if (_hasGuestDoubleCursor && _doubleSpanSeq == _lastSpawnedDoubleSpanSeq)
                {
                    ReturnParticle(pt);
                    return;
                }

                ParticleState? prev = rt.Particles.Count > 0 ? rt.Particles[rt.Particles.Count - 1] : null;
                if (prev is not null)
                {
                    float newMidX = 0.5f * (_doubleSpanA[0] + _doubleSpanB[0]);
                    float newMidY = 0.5f * (_doubleSpanA[1] + _doubleSpanB[1]);
                    float newMidZ = 0.5f * (_doubleSpanA[2] + _doubleSpanB[2]);
                    float prevMidX = 0.5f * (prev.Pos[0] + (prev.HasDoubleEdge ? prev.EdgeB[0] : prev.Pos[0]));
                    float prevMidY = 0.5f * (prev.Pos[1] + (prev.HasDoubleEdge ? prev.EdgeB[1] : prev.Pos[1]));
                    float prevMidZ = 0.5f * (prev.Pos[2] + (prev.HasDoubleEdge ? prev.EdgeB[2] : prev.Pos[2]));
                    float spanW = MathF.Sqrt(
                        ((_doubleSpanA[0] - _doubleSpanB[0]) * (_doubleSpanA[0] - _doubleSpanB[0])) +
                        ((_doubleSpanA[1] - _doubleSpanB[1]) * (_doubleSpanA[1] - _doubleSpanB[1])) +
                        ((_doubleSpanA[2] - _doubleSpanB[2]) * (_doubleSpanA[2] - _doubleSpanB[2])));
                    float maxJump = _hasGuestDoubleCursor
                        ? MathF.Max(7.5f, spanW * 6.0f)
                        : MathF.Max(3.5f, spanW * 4.5f);
                    float jdx = newMidX - prevMidX, jdy = newMidY - prevMidY, jdz = newMidZ - prevMidZ;
                    if ((jdx * jdx) + (jdy * jdy) + (jdz * jdz) > maxJump * maxJump)
                    {
                        for (int i = 0; i < rt.Particles.Count; i++)
                        {
                            ReturnParticle(rt.Particles[i]);
                        }
                        rt.Particles.Clear();
                        prev = null;
                    }
                }

                bool staticBreadcrumb = _doubleSpanHostDriven && IsWeaponDoubleTrail;
                for (int k = 0; k < 3; k++)
                {
                    pt.Pos[k] = _doubleSpanA[k];
                    pt.EdgeB[k] = _doubleSpanB[k];
                    pt.PrevPos[k] = (!staticBreadcrumb && prev is not null) ? prev.Pos[k] : _doubleSpanA[k];
                    pt.PrevEdgeB[k] = (!staticBreadcrumb && prev is not null) ? (prev.HasDoubleEdge ? prev.EdgeB[k] : prev.Pos[k]) : _doubleSpanB[k];
                    pt.Vel[k] = 0f;
                }
                pt.HasPrev = true;
                rt.HasWorldTrailOverride = true;
                _detachedParticles = true;
                _lastSpawnedDoubleSpanSeq = _doubleSpanSeq;
            }
            else if (RequireDoubleTrailSpan && IsWeaponDoubleTrail)
            {
                ReturnParticle(pt);
                return;
            }
            else
            {
                float hw = (rt.Visuals.Count > 0 ? rt.Visuals[0].TrailWidth : 1f) * 0.5f * _sizeScale;
                float sx = rt.RotW[2] * hw;
                float sy = rt.RotW[5] * hw;
                float sz = rt.RotW[8] * hw;
                if ((sx * sx) + (sy * sy) + (sz * sz) < 1e-8f)
                {
                    sz = hw;
                }

                pt.EdgeB[0] = pt.Pos[0] - sx;
                pt.EdgeB[1] = pt.Pos[1] - sy;
                pt.EdgeB[2] = pt.Pos[2] - sz;
                pt.Pos[0] += sx; pt.Pos[1] += sy; pt.Pos[2] += sz;
                pt.PrevPos[0] = pt.Pos[0]; pt.PrevPos[1] = pt.Pos[1]; pt.PrevPos[2] = pt.Pos[2];
                pt.PrevEdgeB[0] = pt.EdgeB[0]; pt.PrevEdgeB[1] = pt.EdgeB[1]; pt.PrevEdgeB[2] = pt.EdgeB[2];
            }

            pt.HasDoubleEdge = true;
        }
        else if (rt.Mode == 2 && !rt.Beam)
        {
            if (_hasSingleTrailHead)
            {
                if (_hasGuestSingleCursor && _singleHeadSeq == _lastSpawnedSingleHeadSeq)
                {
                    ReturnParticle(pt);
                    return;
                }

                ParticleState? prev = rt.Particles.Count > 0 ? rt.Particles[rt.Particles.Count - 1] : null;
                if (prev is not null)
                {
                    float jdx = _singleTrailHead[0] - prev.Pos[0];
                    float jdy = _singleTrailHead[1] - prev.Pos[1];
                    float jdz = _singleTrailHead[2] - prev.Pos[2];
                    float maxSingleJump = _hasGuestSingleCursor ? 7.5f : 3.5f;
                    if ((jdx * jdx) + (jdy * jdy) + (jdz * jdz) > maxSingleJump * maxSingleJump)
                    {
                        for (int i = 0; i < rt.Particles.Count; i++)
                        {
                            ReturnParticle(rt.Particles[i]);
                        }
                        rt.Particles.Clear();
                        prev = null;
                    }
                }

                for (int k = 0; k < 3; k++)
                {
                    pt.Pos[k] = _singleTrailHead[k];
                    pt.PrevPos[k] = prev is not null ? prev.Pos[k] : _singleTrailHead[k];
                    pt.Vel[k] = 0f;
                }
                pt.HasPrev = true;
                rt.HasWorldTrailOverride = true;
                _detachedParticles = true;
                _lastSpawnedSingleHeadSeq = _singleHeadSeq;
            }
            else if (RequireSingleTrailHead)
            {
                ReturnParticle(pt);
                return;
            }
        }
        pt.HistCount = 0;
        if (rt.Trail)
        {
            pt.Hist ??= new float[TrailHistory][];
            float[] head = pt.Hist[0] ??= new float[3];
            head[0] = pt.Pos[0]; head[1] = pt.Pos[1]; head[2] = pt.Pos[2];
            pt.HistCount = 1;
        }

        rt.Particles.Add(pt);
        TotalSpawned++;
    }

    /// <summary>Beam scratch: a segment's offset and its base-to-current delta, reused per
    /// segment per tick.</summary>
    private readonly float[] _beamOff = new float[3];

    private void BeamRandomOffset(EmitterRuntime rt, float[] o)
    {
        FxEmitter d = rt.Def!;
        float[] dir = _beamDir;
        do { dir[0] = Srand2(); dir[1] = Srand2(); dir[2] = Srand2(); } while (!VNorm(dir, 1e-4f));
        float sc = rt.BeamSegLen * d.RandomiseAnimMagnitude;
        if (d.RandomiseAnimMagnitudeFlag) sc = Frand() * sc * sc;
        o[0] = dir[0] * sc; o[1] = dir[1] * sc; o[2] = dir[2] * sc;
    }

    private static float ComputeBeamSegLen(List<float[]> basePts)
    {
        int segs = basePts.Count - 1;
        if (segs <= 0)
        {
            return 0f;
        }

        float total = 0f;
        for (int i = 0; i < segs; i++)
        {
            float dx = basePts[i + 1][0] - basePts[i][0];
            float dy = basePts[i + 1][1] - basePts[i][1];
            float dz = basePts[i + 1][2] - basePts[i][2];
            total += MathF.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
        }

        return total / segs;
    }

    private int ActiveBeamSerial(EmitterRuntime rt) =>
        rt.BeamSplineOverride is not null ? rt.BeamSplineSerial : (_splineOverride is not null ? _splineSerial : -1);

    private static void SetBeamPoint(List<float[]> into, ref int written, float x, float y, float z)
    {
        if (written < into.Count)
        {
            float[] dst = into[written];
            dst[0] = x;
            dst[1] = y;
            dst[2] = z;
        }
        else
        {
            into.Add(new[] { x, y, z });
        }

        written++;
    }

    /// <summary>
    /// A beam's undisplaced points into <paramref name="into"/>: a stated point list as given, two
    /// stated ends spread evenly over the authored segment count (sub_831B20E8), or the authored
    /// line from the emitter (unless <see cref="RequireBeamSpline"/> suppresses the unstated fallback).
    /// Returns the segment count.
    /// </summary>
    private int BeamBaseline(EmitterRuntime rt, List<float[]> into)
    {
        FxEmitter d = rt.Def!;
        float[][]? stated = rt.BeamSplineOverride ?? _splineOverride;
        if (stated is null && RequireBeamSpline)
        {
            into.Clear();
            return 0;
        }

        int written = 0;
        if (stated is { Length: > 2 })
        {
            foreach (float[] p in stated)
            {
                SetBeamPoint(into, ref written, p[0], p[1], p[2]);
            }

            if (into.Count > written)
            {
                into.RemoveRange(written, into.Count - written);
            }

            return stated.Length - 1;
        }

        int nseg = Math.Max(1, d.NumSplineSegments);
        float p0x, p0y, p0z, p1x, p1y, p1z;
        if (stated is { Length: 2 })
        {
            float[] s0 = stated[0];
            float[] s1 = stated[1];
            p0x = s0[0]; p0y = s0[1]; p0z = s0[2];
            p1x = s1[0]; p1y = s1[1]; p1z = s1[2];
        }
        else
        {
            MatVec(rt.RotW, s_beamLocalAxis, _beamEndW);
            p0x = rt.PosW[0]; p0y = rt.PosW[1]; p0z = rt.PosW[2];
            p1x = p0x + (_beamEndW[0] * rt.Scale);
            p1y = p0y + (_beamEndW[1] * rt.Scale);
            p1z = p0z + (_beamEndW[2] * rt.Scale);
        }

        float invSegs = 1f / nseg;
        float stepX = (p1x - p0x) * invSegs;
        float stepY = (p1y - p0y) * invSegs;
        float stepZ = (p1z - p0z) * invSegs;
        for (int i = 0; i <= nseg; i++)
        {
            SetBeamPoint(into, ref written, p0x + (i * stepX), p0y + (i * stepY), p0z + (i * stepZ));
        }

        if (into.Count > written)
        {
            into.RemoveRange(written, into.Count - written);
        }

        return nseg;
    }

    /// <summary>
    /// New stated points for a built beam: the same count moves each point with its own base,
    /// keeping its displacement (sub_831B1DD8 updates in place); another count builds it again.
    /// </summary>
    private void BeamRestate(EmitterRuntime rt)
    {
        int nseg = BeamBaseline(rt, _beamRestated);
        if (nseg <= 0 || _beamRestated.Count != rt.BeamBase.Count || rt.BeamPts.Count != rt.BeamBase.Count)
        {
            BeamInit(rt);
            return;
        }

        for (int i = 0; i < _beamRestated.Count; i++)
        {
            for (int c = 0; c < 3; c++)
            {
                rt.BeamPts[i][c] += _beamRestated[i][c] - rt.BeamBase[i][c];
                rt.BeamBase[i][c] = _beamRestated[i][c];
            }
        }

        rt.BeamSegLen = ComputeBeamSegLen(rt.BeamBase);
        rt.BeamSerial = ActiveBeamSerial(rt);
    }

    private void BeamInit(EmitterRuntime rt)
    {
        FxEmitter d = rt.Def!;
        rt.BeamSerial = ActiveBeamSerial(rt);
        int nseg = BeamBaseline(rt, rt.BeamBase);
        rt.BeamPts.Clear();
        rt.BeamWander.Clear();
        if (nseg <= 0 || rt.BeamBase.Count < 2)
        {
            rt.BeamSegLen = 0f;
            rt.BeamJerkTimer = 0f;
            return;
        }

        rt.BeamSegLen = ComputeBeamSegLen(rt.BeamBase);
        for (int i = 0; i < rt.BeamBase.Count; i++)
        {
            float[] b = rt.BeamBase[i];
            rt.BeamPts.Add(new[] { b[0], b[1], b[2] });
        }
        for (int i = 1; i < nseg; i++)
        {
            BeamRandomOffset(rt, _beamOff);
            for (int c = 0; c < 3; c++) rt.BeamPts[i][c] += _beamOff[c];
        }

        if (d.AnimationMode == 2)
        {
            for (int i = 0; i < nseg - 1; i++)
            {
                var v = new float[3];
                do { v[0] = Srand2(); v[1] = Srand2(); v[2] = Srand2(); } while (!VNorm(v, 1e-4f));
                rt.BeamWander.Add(v);
            }
        }

        rt.BeamJerkTimer = 0f;
    }

    private void BeamTick(InstanceState inst, EmitterRuntime rt)
    {
        FxEmitter d = rt.Def!;
        int activeSerial = ActiveBeamSerial(rt);
        if (rt.BeamSerial != activeSerial || (rt.BeamPts.Count < 2 && (!RequireBeamSpline || activeSerial >= 0)))
        {
            BeamRestate(rt);
        }

        if (RequireBeamSpline && activeSerial < 0)
        {
            for (int i = 0; i < rt.Particles.Count; i++)
            {
                ReturnParticle(rt.Particles[i]);
            }
            rt.Particles.Clear();
            return;
        }

        int n = rt.BeamPts.Count;
        if (n < 2) return;
        if (rt.BeamJerkTimer > 0f) rt.BeamJerkTimer -= inst.DtSec;
        switch (d.AnimationMode)
        {
            case 1:
                if (rt.BeamJerkTimer <= 0f)
                {
                    float[] off = _beamOff;
                    for (int i = 1; i <= n - 2; i++)
                    {
                        BeamRandomOffset(rt, off);
                        for (int c = 0; c < 3; c++) rt.BeamPts[i][c] = rt.BeamBase[i][c] + off[c];
                    }
                }

                break;
            case 2:
            {
                float thresh = d.RandomiseAnimMagnitude * rt.BeamSegLen;
                float speed = d.SmoothAnimationSpeed;
                for (int i = 1; i <= n - 2 && i - 1 < rt.BeamWander.Count; i++)
                {
                    float[] dv = _beamDelta;
                    dv[0] = rt.BeamBase[i][0] - rt.BeamPts[i][0];
                    dv[1] = rt.BeamBase[i][1] - rt.BeamPts[i][1];
                    dv[2] = rt.BeamBase[i][2] - rt.BeamPts[i][2];
                    float dist = VLen(dv);
                    float[] w = rt.BeamWander[i - 1];
                    float k = speed;
                    if (dist > thresh) { w[0] = -w[0]; w[1] = -w[1]; w[2] = -w[2]; k = 2f * speed; }
                    for (int c = 0; c < 3; c++) rt.BeamPts[i][c] += w[c] * k * rt.BeamSegLen;
                }

                break;
            }

            default: break;
        }

        if (rt.BeamJerkTimer <= 0f)
        {
            float j = d.JerkyAnimationRate;
            if (d.RandomiseAnimationRates) j = Frand() * j;
            rt.BeamJerkTimer = j;
        }

        while (rt.Particles.Count > n)
        {
            ReturnParticle(rt.Particles[rt.Particles.Count - 1]);
            rt.Particles.RemoveAt(rt.Particles.Count - 1);
        }
        while (rt.Particles.Count < n)
        {
            ParticleState pt = RentParticle();
            pt.Life = ComputeParticleLife(d.UseLife, d.LifetimeFrames, rt.LoopCount, rt.LifeFrames);
            InitParticleVisual(rt, pt, inst.Step);
            rt.Particles.Add(pt);
            TotalSpawned++;
        }

        if (d.AnimationMode <= 2)
        {
            for (int i = 0; i < n; i++)
            {
                ParticleState pt = rt.Particles[i];
                pt.Pos[0] = rt.BeamPts[i][0];
                pt.Pos[1] = rt.BeamPts[i][1];
                pt.Pos[2] = rt.BeamPts[i][2];
                if (!pt.HasPrev)
                {
                    pt.PrevPos[0] = pt.Pos[0];
                    pt.PrevPos[1] = pt.Pos[1];
                    pt.PrevPos[2] = pt.Pos[2];
                    pt.HasPrev = true;
                }
            }
        }
    }

    private void Tick(InstanceState inst, bool lightsOnly = false)
    {
        int istep = inst.Step;
        float step = istep;
        float dts = inst.DtSec;
        inst.Frame += istep;

        if (lightsOnly)
        {
            foreach (EmitterRuntime held in inst.Emitters)
            {
                for (int i = 0; i < held.Particles.Count; i++)
                {
                    ReturnParticle(held.Particles[i]);
                }

                held.Particles.Clear();
                held.SummaryValid = false;
            }
        }

        if (inst.SharedRand < 0f) inst.SharedRand = Frand();

        float[] rotTmp = _tickRot;
        if (!lightsOnly)
        {
            foreach (AttractorRuntime at in inst.Attractors)
            {
                at.Age += step;
                UpdateChain(at.Chain, inst, at.PlacePos, at.PlaceRot, inst.Scale, at.WorldPos, rotTmp);
            }
        }

        foreach (LightRuntime lt in inst.Lights)
        {
            lt.PrevWorldPos[0] = lt.WorldPos[0]; lt.PrevWorldPos[1] = lt.WorldPos[1]; lt.PrevWorldPos[2] = lt.WorldPos[2];
            lt.PrevAge = lt.Age;
            lt.PrevPhase = lt.Phase;
            lt.HasPrev = true;
            lt.Age += step;
            UpdateChain(lt.Chain, inst, lt.PlacePos, lt.PlaceRot, lt.Scale, lt.WorldPos, rotTmp);

            // The same flicker walk as a placed fixture: one light class, one update
            // (`sub_821F0A50`, vtable slot 25): draw uniformly from [0, 2), step the phase by
            // ((rand − 1) − phase) × rate × dt·30, clamp to [−1, 1]. Params 19/20/21 are the
            // radius range, the brightness range and the rate (`sub_82A49D08` stores them at
            // cmd+0x34/+0x30/+0x38 → light+0xE4/+0xE0/+0xE8), defaults 0.05/0.05/0.1 — so
            // every effect light breathes a little unless its data says otherwise.
            if (lt.Def is { } ld)
            {
                int lf = (int)lt.Age;
                float rate = ld.Generic[21].EvalFrame(lf);
                if (rate > 0f)
                {
                    float target = (Frand() * 2f) - 1f;
                    lt.Phase = Math.Clamp(lt.Phase + ((target - lt.Phase) * rate * step), -1f, 1f);
                }
            }
        }

        if (lightsOnly)
        {
            return;
        }

        float spreadScale = inst.AuthoredStep > 0f ? step / inst.AuthoredStep : 1f;
        float[] v0l = _tickV0L;
        float[] v0w = _tickV0W;
        bool summarize = Engine_FxFastPaths.Enabled;
        foreach (EmitterRuntime rt in inst.Emitters)
        {
            FxEmitter d = rt.Def!;
            int fOld = (int)rt.Age;
            rt.SummaryValid = false;

            Array.Copy(rt.PosW, rt.PrevPos, 3);
            UpdateChain(rt.Chain, inst, rt.PlacePos, rt.PlaceRot, rt.Scale, rt.PosW, rt.RotW);
            if (rt.FirstFrame) Array.Copy(rt.PosW, rt.PrevPos, 3);

            (float v1x, float v1y, float v1z) = d.Vec1.EvalFrame(fOld);
            float m12 = d.Generic[12].EvalFrame(fOld);
            float m13 = d.Generic[13].EvalFrame(fOld);
            float vm0 = m13 * v1x * m12;
            float vm1 = m13 * v1y * m12;
            float vm2 = m13 * v1z * m12;
            if (d.Generic[14].IsEmpty && inst.AuthoredStep > 1f && step == 1f)
            {
                vm0 = MathF.CopySign(MathF.Sqrt(MathF.Abs(vm0)), vm0);
                vm1 = MathF.CopySign(MathF.Sqrt(MathF.Abs(vm1)), vm1);
                vm2 = MathF.CopySign(MathF.Sqrt(MathF.Abs(vm2)), vm2);
            }
            rt.VelMul[0] = vm0; rt.VelMul[1] = vm1; rt.VelMul[2] = vm2;

            (v0l[0], v0l[1], v0l[2]) = d.Vec0.EvalFrame(fOld);
            MatVec(rt.RotW, v0l, v0w);
            float g6 = d.Generic[6].EvalFrame(fOld);
            float g7 = d.Generic[7].EvalFrame(fOld);
            float[] acc = _tickAcc;
            acc[0] = (v0w[0] * g6) + (_down[0] * Gravity * g7);
            acc[1] = (v0w[1] * g6) + (_down[1] * Gravity * g7);
            acc[2] = (v0w[2] * g6) + (_down[2] * Gravity * g7);
            // × node+412 as well (`sub_8322D988` 0x8322dc38 `lvlx v18, r31, 0x19C` into the
            // displacement product).
            for (int k = 0; k < 3; k++) rt.WindDisp[k] = acc[k] * rt.Scale * _sizeScale * dts * dts;

            rt.Age += step;
            int f = (int)rt.Age;

            bool sustainedBeam = rt.Beam && rt.BeamSplineOverride is not null;
            bool windowOpen = _emitting && (!d.UseLife || rt.Age <= d.LifetimeFrames || sustainedBeam || (rt.FirstFrame && d.InitialNum > 0f));
            bool useLife = d.UseLife && !sustainedBeam;
            float lifeFrames = d.LifetimeFrames;
            int nvis = rt.Visuals.Count;
            int kept = 0;
            Span<ParticleState> particles = CollectionsMarshal.AsSpan(rt.Particles);
            for (int i = 0; i < particles.Length; i++)
            {
                ParticleState p = particles[i];
                bool dead = !(sustainedBeam && _emitting) && ShouldParticleExpire(
                    _emitting, rt.LoopCount, useLife, lifeFrames, p.Age, p.Life, rt.LoopEnd, p.LoopIter);
                if (dead)
                {
                    ReturnParticle(p);
                    continue;
                }

                // The step's starting point, for the draw between steps. Here rather than in a
                // pass of its own: nothing before this reads a particle, and each pass over the
                // particles is a cache miss per particle.
                float[] from = p.Pos, prev = p.PrevPos;
                prev[0] = from[0]; prev[1] = from[1]; prev[2] = from[2];
                p.PrevRot = p.Rot;
                p.PrevFlickX = p.FlickX;
                if (p.HasDoubleEdge)
                {
                    p.PrevEdgeB[0] = p.EdgeB[0]; p.PrevEdgeB[1] = p.EdgeB[1]; p.PrevEdgeB[2] = p.EdgeB[2];
                }
                p.HasPrev = true;
                particles[kept++] = p;
            }

            rt.Particles.RemoveRange(kept, particles.Length - kept);
            if (rt.Beam)
            {
                if (windowOpen)
                {
                    BeamTick(inst, rt);
                    rt.FirstFrame = false;
                    foreach (ParticleState pt in rt.Particles)
                    {
                        if (rt.LoopCount != 0 && rt.LoopEnd > 0f && rt.LoopEnd <= pt.Age)
                        {
                            if ((rt.LoopCount < 0 && _emitting) || (rt.LoopCount > 0 && pt.LoopIter < rt.LoopCount))
                            {
                                pt.Age = rt.LoopStart;
                                pt.Seg = 1;
                                pt.LoopIter++;
                            }
                            else
                            {
                                pt.LoopIter = 0;
                            }
                        }
                        else if (sustainedBeam && rt.LoopCount == 0 && pt.Life > 0f && pt.Age >= pt.Life)
                        {
                            pt.Age = 0f;
                            pt.Seg = 1;
                        }

                        while (pt.Seg < nvis && pt.Age >= rt.Visuals[pt.Seg].DelayFrames) pt.Seg++;
                        pt.KeyAge = pt.Age;
                        pt.Age += step;
                    }
                }
                else
                {
                    for (int i = 0; i < rt.Particles.Count; i++)
                    {
                        ReturnParticle(rt.Particles[i]);
                    }
                    rt.Particles.Clear();
                    rt.FirstFrame = false;
                }

                continue;
            }

            bool canSpawn = windowOpen && (rt.Ribbon || d.UseLife || _intensity > 0f);
            if (canSpawn)
            {
                float spread = d.Generic[3].EvalFrame(f) * (rt.Mode != 3 ? inst.AuthoredStep : step);
                float r = Frand() * spread;
                float rate = d.Generic[2].EvalFrame(f);
                if (rt.Mode != 3) { r *= step; rate *= step; }
                rt.Accum += rate + r;
                int count = rt.Particles.Count;
                int n = (int)rt.Accum;
                int maxActive = (int)d.MaxActive;
                if (maxActive >= 0 && count + n > maxActive) rt.Accum -= count + n - maxActive;
                if (rt.Accum >= 1f)
                {
                    float inv = 1f / rt.Accum;
                    float frac = 1f;
                    int guard = 4096;
                    while (rt.Accum >= 1f && guard-- > 0)
                    {
                        rt.Accum -= 1f;
                        SpawnOne(inst, rt, frac);
                        frac -= inv;
                    }
                }
            }
            else
            {
                // Keep InitialNum ready when a continuous emitter is merely dark (_intensity <= 0f)
                // so turning intensity back on spawns immediately without a burst backlog.
                rt.Accum = windowOpen && !d.UseLife && !rt.Ribbon
                    ? MathF.Max(0f, d.InitialNum) + (_randomizePhase && rt.Mode == 1 ? Frand() : 0f)
                    : 0f;
            }

            rt.FirstFrame = false;

            bool hasAttr = rt.Attractors.Count != 0;
            bool hasP14 = !d.Generic[14].IsEmpty;
            bool hasVec0 = !d.Vec0.IsEmpty;
            VisualRuntime? v0 = nvis > 0 ? rt.Visuals[0] : null;
            Span<VisualRuntime> visuals = CollectionsMarshal.AsSpan(rt.Visuals);
            int[] slotFrames = rt.SlotFrames;
            int rollFrames = v0 is null ? 0 : v0.IsMesh ? v0.RsFrames : v0.FlickerFrames;
            bool rolls = v0 is not null && (v0.IsMesh ? v0.HasRandScale : v0.HasFlicker) && rollFrames > 0;
            ParticleSummary summary = ParticleSummary.Begin();
            foreach (ParticleState pt in CollectionsMarshal.AsSpan(rt.Particles))
            {
                if (rt.LoopCount != 0 && rt.LoopEnd <= pt.Age)
                {
                    if ((rt.LoopCount < 0 && _emitting) || (rt.LoopCount > 0 && pt.LoopIter < rt.LoopCount))
                    {
                        pt.Age = rt.LoopStart;
                        pt.Seg = 1;
                        pt.LoopIter++;
                    }
                    else
                    {
                        pt.LoopIter = 0;
                    }
                }

                bool crossed = false;
                while (pt.Seg < nvis && pt.Age >= visuals[pt.Seg].DelayFrames) { pt.Seg++; crossed = true; }
                int kb = nvis <= 1 ? 0 : Math.Clamp(pt.Seg, 1, nvis - 1);
                int ka = Math.Max(kb - 1, 0);
                float t = 0f;
                if (nvis > 1 && kb > ka)
                {
                    t = (pt.Age - visuals[ka].DelayFrames) * visuals[kb].InvSpan;
                    t = Math.Clamp(t, 0f, 1f);
                }

                if (crossed && v0 is not null && nvis > 1)
                {
                    VisualRuntime vp = visuals[ka];
                    VisualRuntime vk = visuals[kb];
                    if (vk.IsMesh)
                    {
                        pt.Spin = pt.SpinNext;
                        pt.SpinNext = (step * vk.OrSpeed) + (Frand() * vk.OrSpread * spreadScale);
                    }
                    else if (vp.RotSpeed != vk.RotSpeed)
                    {
                        pt.Spin = pt.SpinNext;
                        pt.SpinNext = (step * vk.RotSpeed) + (((Frand() * vk.RotSpread) - (vk.RotSpread * 0.5f)) * spreadScale);
                    }
                }

                if (!rt.Frozen) StepParticle(inst, rt, pt, hasAttr, hasP14, hasVec0);
                float ang = pt.Rot + (pt.Spin + ((pt.SpinNext - pt.Spin) * t));
                if (v0 is not null && v0.IsMesh) pt.Rot = ang;
                else pt.Rot = ang - (TwoPi * MathF.Round(ang / TwoPi));

                if (v0 is not null && !v0.IsMesh && nvis > 0)
                {
                    float fcsA = visuals[ka].FrameSpeed;
                    float fcsB = visuals[kb].FrameSpeed;
                    float fade = (fcsA + ((fcsB - fcsA) * t)) * spreadScale;
                    float[] frames = pt.TexFrame;
                    for (int j = 0; j < 4; j++)
                    {
                        float fr = frames[j] + fade;
                        frames[j] = fr < slotFrames[j] ? fr : 0f;
                    }
                }

                if (rt.Trail)
                {
                    int hn = Math.Min(pt.HistCount + 1, TrailHistory);
                    float[][] hist = pt.Hist ??= new float[TrailHistory][];
                    float[]? spare = hist[hn - 1];
                    for (int k = hn - 1; k > 0; k--) hist[k] = hist[k - 1];
                    float[] head = spare ?? new float[3];
                    head[0] = pt.Pos[0]; head[1] = pt.Pos[1]; head[2] = pt.Pos[2];
                    hist[0] = head;
                    pt.HistCount = hn;
                }

                pt.KeyAge = pt.Age;
                pt.Age += step;

                if (rolls)
                {
                    int clk = (int)MathF.Floor(pt.Age + 0.5f);
                    if (clk % rollFrames == 0) RollSize(v0!, pt);
                }

                if (summarize) summary.Add(pt);
            }

            if (summarize) summary.Store(rt);
        }

        if (_loop && _emitting && _intensity > 0f && inst.Time > 1.5f)
        {
            int alive = 0;
            foreach (EmitterRuntime rt in inst.Emitters) alive += rt.Particles.Count;
            if (alive == 0)
            {
                inst.Time = 0f;
                inst.Frame = 0;
                foreach (EmitterRuntime rt in inst.Emitters)
                {
                    rt.Age = 0f;
                    rt.Accum = rt.Def is not null ? MathF.Max(0f, rt.Def.InitialNum) : 0f;
                    rt.FirstFrame = true;
                    foreach (ChainNode n in rt.Chain) { n.Angle = 0f; n.T = -1f; n.Dir = 1f; }
                }

                foreach (AttractorRuntime at in inst.Attractors) { at.Age = 0f; foreach (ChainNode n in at.Chain) { n.Angle = 0f; n.T = -1f; n.Dir = 1f; } }
                foreach (LightRuntime lt in inst.Lights) { lt.Age = 0f; foreach (ChainNode n in lt.Chain) { n.Angle = 0f; n.T = -1f; n.Dir = 1f; } }
            }
        }
    }

    public void Update(float dt, Transform3D? nodeGlobal = null, bool lightsOnly = false)
    {
        LastSteps = 0;
        LastRebased = false;
        if (!lightsOnly && nodeGlobal is { } current)
        {
            // Same as last frame, the usual case: nothing to rebase, and the same up.
            if (_previousGlobal is not { } previous || previous != current)
            {
                if (_previousGlobal is { } moved && _detachedParticles)
                {
                    Transform3D delta = current.AffineInverse() * moved;
                    if (!delta.IsEqualApprox(Transform3D.Identity)) Rebase(delta);
                }

                _previousGlobal = current;

                // Godot world up into node-local, then Godot (x, y, z) back to the sim's guest
                // layout (x, z, y); `Gravity` carries the sign. The DIRECTION only: a placement's
                // scale already scales every other term of the simulation with the node.
                Vector3 up = current.Basis.Inverse() * Vector3.Up;
                if (up.IsFinite() && !up.IsZeroApprox())
                {
                    up = up.Normalized();
                    _down[0] = up.X; _down[1] = up.Z; _down[2] = up.Y;
                }
            }
        }
        _doubleSpanFresh = false;
        _ringFresh = false;
        _singleHeadFresh = false;
        foreach (InstanceState inst in _instances)
        {
            foreach (EmitterRuntime rt in inst.Emitters)
            {
                rt.BeamSplineFresh = false;
            }
        }

        if (dt <= 0f) dt = 1f / 60f;
        dt = MathF.Min(dt, 0.25f);
        // AN AUTHORED FRAME IS 1/30 s FOR EVERY EMITTER, and `UpdateFrequency` is a simulation
        // LOD rather than a speed. The guest keeps two parallel arrays indexed by that field:
        // update rate 15 or 30 Hz, physics dt 1/15 or 1/30, and frames advanced per update 2.0
        // (0x8209B480) or 1.0 (0x82099490). Its advance is a single `fmadds f11, f12, f0, f13`
        // at 0x8322f21c writing the emitter's frame counter at +0xFC, so both columns come out at
        // 15x2 = 30x1 = 30 authored frames a second.
        //
        // ONE ACCUMULATOR FOR THE EFFECT. A full-rate instance steps on every 1/30 s base step, a
        // half-rate one (Step 2) on every second; sharing the phase is what lets the billboard
        // shader draw every particle of the effect between its last two steps from two fractions
        // (StepAlpha, StepAlphaHalf) instead of one per instance.
        foreach (InstanceState inst in _instances)
        {
            inst.Time += dt;
        }

        _baseAccum += dt;
        int steps = 0;
        while (_baseAccum >= FrameDt && steps < 8)
        {
            _baseAccum -= FrameDt;
            ++_baseSteps;
            foreach (InstanceState inst in _instances)
            {
                if (inst.Step <= 1 || _baseSteps % inst.Step == 0)
                {
                    Tick(inst, lightsOnly);
                    ++LastSteps;
                }
            }

            steps++;
        }

        if (steps == 8) _baseAccum = 0f;
    }

    private void Rebase(Transform3D delta)
    {
        bool rebasedAny = false;
        if (_ringCount >= 2 && !_ringFresh)
        {
            float maxSq = 0f;
            for (int i = 0; i < _ringCount; i++)
            {
                Vector3 a = delta * _ringPtsA[i];
                Vector3 b = delta * _ringPtsB[i];
                _ringPtsA[i] = a;
                _ringPtsB[i] = b;
                float aSq = a.LengthSquared();
                float bSq = b.LengthSquared();
                if (aSq > maxSq) maxSq = aSq;
                if (bSq > maxSq) maxSq = bSq;
            }
            _ringBoundRadius = MathF.Sqrt(maxSq);
            rebasedAny = true;
        }
        if (_hasDoubleTrailSpan && !_doubleSpanFresh)
        {
            Vector3 spanA = delta * new Vector3(_doubleSpanA[0], _doubleSpanA[2], _doubleSpanA[1]);
            _doubleSpanA[0] = spanA.X; _doubleSpanA[1] = spanA.Z; _doubleSpanA[2] = spanA.Y;
            Vector3 spanB = delta * new Vector3(_doubleSpanB[0], _doubleSpanB[2], _doubleSpanB[1]);
            _doubleSpanB[0] = spanB.X; _doubleSpanB[1] = spanB.Z; _doubleSpanB[2] = spanB.Y;
        }
        if (_hasSingleTrailHead && !_singleHeadFresh)
        {
            Vector3 head = delta * new Vector3(_singleTrailHead[0], _singleTrailHead[2], _singleTrailHead[1]);
            _singleTrailHead[0] = head.X; _singleTrailHead[1] = head.Z; _singleTrailHead[2] = head.Y;
        }
        foreach (InstanceState inst in _instances)
        {
            foreach (EmitterRuntime rt in inst.Emitters)
            {
                bool worldOverride = rt.HasWorldTrailOverride || (rt.Beam && rt.BeamSplineOverride is not null);
                if (rt.Def is null || (rt.Def.AttachToRoot && !worldOverride)) continue;
                if (rt.Beam && rt.BeamSplineOverride is not null && !rt.BeamSplineFresh)
                {
                    for (int i = 0; i < rt.BeamSplineOverride.Length; i++)
                    {
                        float[] bp = rt.BeamSplineOverride[i];
                        Vector3 movedBp = delta * new Vector3(bp[0], bp[2], bp[1]);
                        bp[0] = movedBp.X; bp[1] = movedBp.Z; bp[2] = movedBp.Y;
                    }
                    for (int i = 0; i < rt.BeamBase.Count; i++)
                    {
                        float[] bb = rt.BeamBase[i];
                        Vector3 movedBb = delta * new Vector3(bb[0], bb[2], bb[1]);
                        bb[0] = movedBb.X; bb[1] = movedBb.Z; bb[2] = movedBb.Y;
                    }
                    for (int i = 0; i < rt.BeamPts.Count; i++)
                    {
                        float[] bpt = rt.BeamPts[i];
                        Vector3 movedBpt = delta * new Vector3(bpt[0], bpt[2], bpt[1]);
                        bpt[0] = movedBpt.X; bpt[1] = movedBpt.Z; bpt[2] = movedBpt.Y;
                    }
                }
                // Transform the emitter's stored world position into the new node-local space so
                // `Array.Copy(rt.PosW, rt.PrevPos, 3)` on the next `Tick` preserves the true
                // previous emitter world position and `SpawnOne` interpolates `frac` smoothly
                // along a moving weapon blade.
                Vector3 emitterPos = delta * new Vector3(rt.PosW[0], rt.PosW[2], rt.PosW[1]);
                rt.PosW[0] = emitterPos.X; rt.PosW[1] = emitterPos.Z; rt.PosW[2] = emitterPos.Y;
                Vector3 emitterPrev = delta * new Vector3(rt.PrevPos[0], rt.PrevPos[2], rt.PrevPos[1]);
                rt.PrevPos[0] = emitterPrev.X; rt.PrevPos[1] = emitterPrev.Z; rt.PrevPos[2] = emitterPrev.Y;
                rt.SummaryValid = false;
                foreach (ParticleState pt in rt.Particles)
                {
                    rebasedAny = true;
                    Vector3 pos = delta * new Vector3(pt.Pos[0], pt.Pos[2], pt.Pos[1]);
                    pt.Pos[0] = pos.X; pt.Pos[1] = pos.Z; pt.Pos[2] = pos.Y;
                    Vector3 prev = delta * new Vector3(pt.PrevPos[0], pt.PrevPos[2], pt.PrevPos[1]);
                    pt.PrevPos[0] = prev.X; pt.PrevPos[1] = prev.Z; pt.PrevPos[2] = prev.Y;
                    if (pt.HasDoubleEdge)
                    {
                        Vector3 edgeB = delta * new Vector3(pt.EdgeB[0], pt.EdgeB[2], pt.EdgeB[1]);
                        pt.EdgeB[0] = edgeB.X; pt.EdgeB[1] = edgeB.Z; pt.EdgeB[2] = edgeB.Y;
                        Vector3 prevEdgeB = delta * new Vector3(pt.PrevEdgeB[0], pt.PrevEdgeB[2], pt.PrevEdgeB[1]);
                        pt.PrevEdgeB[0] = prevEdgeB.X; pt.PrevEdgeB[1] = prevEdgeB.Z; pt.PrevEdgeB[2] = prevEdgeB.Y;
                    }
                    Vector3 vel = delta.Basis * new Vector3(pt.Vel[0], pt.Vel[2], pt.Vel[1]);
                    pt.Vel[0] = vel.X; pt.Vel[1] = vel.Z; pt.Vel[2] = vel.Y;
                    for (int k = 0; k < pt.HistCount; k++)
                    {
                        float[]? h = pt.Hist![k];
                        if (h is null) continue;
                        Vector3 hp = delta * new Vector3(h[0], h[2], h[1]);
                        h[0] = hp.X; h[1] = hp.Z; h[2] = hp.Y;
                    }
                }
            }
        }

        if (rebasedAny)
        {
            LastRebased = true;
        }
    }

    public void Clear()
    {
        ReleaseAllParticles();
        _instances.Clear();
        _pendingMissGen.Clear();
        ResolvedCount = 0;
        _previousGlobal = null;
        _detachedParticles = false;
        NeedsSceneLight = false;
        HasRibbon = false;
        IsWeaponDoubleTrail = false;
        _hasDoubleTrailSpan = false;
        _doubleSpanHostDriven = false;
        _hasGuestDoubleCursor = false;
        _lastGuestDoubleTail = 0u;
        _lastGuestDoubleCount = 0u;
        _doubleSpanSeq = 0;
        _lastSpawnedDoubleSpanSeq = -1;
        _liveWeaponTipDirty = false;
        _doubleSpanFresh = false;
        _ringCount = 0;
        _ringFresh = false;
        _ringDirty = false;
        _ringBoundRadius = 0f;
        _hasChainRoots = false;
        _chainBoundRadius = 0f;
        _hasSingleTrailHead = false;
        _hasGuestSingleCursor = false;
        _lastGuestSingleTail = 0u;
        _lastGuestSingleCount = 0u;
        _singleHeadSeq = 0;
        _lastSpawnedSingleHeadSeq = -1;
        _singleHeadFresh = false;
    }

    /// <summary>
    /// Every particle of every instance into the pooled batches and the mesh-instance lists,
    /// against the camera's position and axes. Pure arithmetic, no Godot object: what
    /// <see cref="EmitGeometry"/> flushes, and what the tests compare with the fast paths on and off.
    /// </summary>
    /// <param name="fast">
    /// <see cref="Engine_FxFastPaths.Enabled"/> for this emit: a particle's fade and alpha are
    /// tested before its size and colour are computed, and most are rejected there. A particle
    /// that is drawn computes every term as before.
    /// </param>
    internal void Assemble(
        Vector3 cameraPosition,
        Vector3 cameraRight,
        Vector3 cameraUp,
        Dictionary<string, MeshInstanceData> meshOut,
        bool sceneQuads,
        bool fast,
        Engine_FxGroundConform.GroundContext? groundConform = null)
    {
        foreach (MeshInstanceData data in meshOut.Values)
        {
            data.Instances.Clear();
            data.PrevTransforms.Clear();
        }

        // Pooled: the batch lists, the trail scratch and the key order live with the system.
        foreach (List<(Vector3 Pos, Vector2 Uv, Color Col, Vector2 Off, Vector4 Motion)> pooled in _batches.Values) pooled.Clear();
        // The delegate is cached: converting a method to a Func allocates, and this is used once
        // per ribbon inside the particle loop.
        System.Func<VisualRuntime, int, List<(Vector3, Vector2, Color, Vector2, Vector4)>> Sink =
            _sink ??= SinkFor;

        List<Vector3> pts = _pts;
        List<float> ages = _ages;
        List<Vector4> motions = _motions;
        foreach (InstanceState inst in _instances)
        {
            foreach (EmitterRuntime rt in inst.Emitters)
            {
                int nvis = rt.Visuals.Count;
                if (rt.Trail && rt.TrailVisuals.Count != 0)
                {
                    foreach (ParticleState pt in rt.Particles)
                    {
                        pts.Clear(); ages.Clear(); motions.Clear();
                        float rateClass = inst.Step > 1 ? 1f : 0f;
                        int maxK = -1;
                        for (int k = 0; k < pt.HistCount; k++)
                        {
                            float hage = k * inst.Step;
                            if (rt.TrailLife > 0f && hage >= rt.TrailLife) break;
                            if (pt.Hist![k] is null) break;
                            maxK = k;
                        }

                        // Emit oldest-to-newest so V=0 sits at the fading tail and V=1 sits at
                        // the leading particle head, matching Mode 2/3 ribbons and trail textures.
                        for (int k = maxK; k >= 0; k--)
                        {
                            float hage = k * inst.Step;
                            float[] h = pt.Hist![k]!;
                            pts.Add(ToGodot(h)); ages.Add(hage);

                            // The history shifts one slot a step, so between steps every point
                            // flows from the slot behind it to its own: the trail slides.
                            float[]? behind = k + 1 < pt.HistCount ? pt.Hist![k + 1] : null;
                            Vector3 flow = behind is null ? Vector3.Zero : ToGodot(h) - ToGodot(behind);
                            motions.Add(new Vector4(flow.X, flow.Y, flow.Z, rateClass));
                        }

                        EmitRibbon(Sink, rt, rt.TrailVisuals, pts, ages, motions, cameraPosition, false, inst.Lit, inst.Tint, pt.Intensity * _liveAlpha);
                    }
                }

                // The fast emit's early rejections (Engine_FxSystem.FastPaths.cs): a whole emitter
                // here, a particle on its fade term and then on its alpha below.
                bool guestRingActive = rt.Mode == 3 && !_doubleSpanHostDriven && _ringCount >= 2;
                float alphaCeiling = fast ? FastAlphaCeiling(rt) * _liveAlpha : float.PositiveInfinity;
                if (fast && !guestRingActive && FastSkipsEmitter(rt, cameraPosition, alphaCeiling)) continue;

                if (rt.Ribbon)
                {
                    pts.Clear(); ages.Clear(); motions.Clear();
                    float ribbonIntensity = _intensity * _liveAlpha;
                    float chainClass = inst.Step > 1 ? 1f : 0f;
                    if (rt.Mode == 3)
                    {
                        List<Vector3> ptsB = _ptsB;
                        List<Vector4> motionsB = _motionsB;
                        ptsB.Clear(); motionsB.Clear();
                        if (guestRingActive)
                        {
                            // Leading-edge interpolation is driven directly on `Engine_DrawnFrame.DrawTick`
                            // in `GameFx` in lockstep with the 3D projectile mesh; keep `CUSTOM0.xyz == 0`
                            // so `fx_billboard.gdshaderinc` never applies an unsynchronized 30 Hz
                            // `fx_step_alpha` sawtooth pullback.
                            for (int i = 0; i < _ringCount; i++)
                            {
                                pts.Add(_ringPtsA[i]);
                                ptsB.Add(_ringPtsB[i]);
                                ages.Add(GuestKeyTimeToAge(rt.Visuals, _ringKeys[i]));
                                motions.Add(Vector4.Zero);
                                motionsB.Add(Vector4.Zero);
                            }

                            EmitDoubleRibbon(Sink, rt, rt.Visuals, pts, ptsB, ages, motions, motionsB, cameraPosition, inst.Lit, inst.Tint, ribbonIntensity);
                            continue;
                        }
                        foreach (ParticleState pt in rt.Particles)
                        {
                            Vector3 edgeA = ToGodot(pt.Pos);
                            Vector3 edgeB = ToGodot(pt.HasDoubleEdge ? pt.EdgeB : pt.Pos);
                            pts.Add(edgeA);
                            ptsB.Add(edgeB);
                            ages.Add(pt.KeyAge);
                            Vector3 movedA = pt.HasPrev ? edgeA - ToGodot(pt.PrevPos) : Vector3.Zero;
                            Vector3 movedB = pt.HasPrev && pt.HasDoubleEdge ? edgeB - ToGodot(pt.PrevEdgeB) : movedA;
                            motions.Add(new Vector4(movedA.X, movedA.Y, movedA.Z, chainClass));
                            motionsB.Add(new Vector4(movedB.X, movedB.Y, movedB.Z, chainClass));
                        }

                        if (_doubleSpanHostDriven && IsWeaponDoubleTrail && _hasDoubleTrailSpan && rt.Particles.Count >= 1)
                        {
                            Vector3 liveA = ToGodot(_doubleSpanA);
                            Vector3 liveB = ToGodot(_doubleSpanB);
                            int last = pts.Count - 1;
                            Vector3 lastA = pts[last];
                            Vector3 lastB = ptsB[last];
                            float tipMoveSq = lastA.DistanceSquaredTo(liveA) + lastB.DistanceSquaredTo(liveB);
                            if (tipMoveSq <= 1e-6f)
                            {
                                pts[last] = liveA;
                                ptsB[last] = liveB;
                                ages[last] = 0f;
                                motions[last] = new Vector4(0f, 0f, 0f, chainClass);
                                motionsB[last] = new Vector4(0f, 0f, 0f, chainClass);
                            }
                            else if (tipMoveSq < 16.0f)
                            {
                                pts.Add(liveA);
                                ptsB.Add(liveB);
                                ages.Add(0f);
                                motions.Add(new Vector4(0f, 0f, 0f, chainClass));
                                motionsB.Add(new Vector4(0f, 0f, 0f, chainClass));
                            }
                        }

                        EmitDoubleRibbon(Sink, rt, rt.Visuals, pts, ptsB, ages, motions, motionsB, cameraPosition, inst.Lit, inst.Tint, ribbonIntensity);
                        continue;
                    }

                    foreach (ParticleState pt in rt.Particles)
                    {
                        pts.Add(ToGodot(pt.Pos)); ages.Add(pt.KeyAge);
                        Vector3 moved = pt.HasPrev ? ToGodot(pt.Pos) - ToGodot(pt.PrevPos) : Vector3.Zero;
                        motions.Add(new Vector4(moved.X, moved.Y, moved.Z, chainClass));
                    }

                    EmitRibbon(Sink, rt, rt.Visuals, pts, ages, motions, cameraPosition, false, inst.Lit, inst.Tint, ribbonIntensity);
                    continue;
                }

                foreach (ParticleState pt in rt.Particles)
                {
                    if (nvis == 0) continue;
                    Vector3 ppos = ToGodot(pt.Pos);

                    float fadeTerm = 0f;
                    if (fast && FastRejectsFade(rt, ppos, cameraPosition, pt.Intensity * _liveAlpha, alphaCeiling, out fadeTerm)) continue;

                    float tLife = pt.Life > 0f ? Math.Clamp(pt.KeyAge / pt.Life, 0f, 1f) : 0f;
                    int segB = nvis <= 1 ? 0 : Math.Clamp(pt.Seg, 1, nvis - 1);
                    int segA = Math.Max(segB - 1, 0);
                    VisualRuntime va = rt.Visuals[segA];
                    VisualRuntime? vb = nvis > 1 && segB > segA ? rt.Visuals[segB] : null;
                    float w = 0f;
                    if (vb is not null) w = Math.Clamp((pt.KeyAge - va.DelayFrames) * vb.InvSpan, 0f, 1f);
                    float Lerp(float x, float y) => x + ((y - x) * w);

                    float a = 0f;
                    if (fast && FastRejectsAlpha(vb is not null ? Lerp(va.Alpha, vb.Alpha) : va.Alpha, fadeTerm, out a)) continue;

                    float hx = (vb is not null ? Lerp(va.HalfX, vb.HalfX) : va.HalfX) * pt.FlickX * (vb is not null ? Lerp(va.GlobalScaleX, vb.GlobalScaleX) : va.GlobalScaleX) * _sizeScale;
                    float hy = (vb is not null ? Lerp(va.HalfY, vb.HalfY) : va.HalfY) * pt.FlickY * (vb is not null ? Lerp(va.GlobalScaleY, vb.GlobalScaleY) : va.GlobalScaleY) * _sizeScale;
                    if (hx <= 0f || hy <= 0f) { ++SkipZeroSize; continue; }
                    float si = va.BlendMode == "disp" ? 1f : (vb is not null ? Lerp(va.SelfIllum, vb.SelfIllum) : va.SelfIllum);
                    float invBoost = si < 0.999f ? LitBoostCompensation(va.BlendMode) : 1f;
                    float litR = inst.Lit[0] * invBoost;
                    float litG = inst.Lit[1] * invBoost;
                    float litB = inst.Lit[2] * invBoost;
                    // One scratch, not one per particle: both emitters copy it into a Color
                    // before returning, so reuse is safe.
                    float[] col = _emitCol;
                    if (va.IsMesh && va.BlendMode != "disp")
                    {
                        // Non-displacement mesh particles render with standard PBR materials lit by Godot;
                        // bypass the guest's inst.Lit ambient term so scene lighting is not double-applied.
                        col[0] = vb is not null ? Lerp(va.Colour[0], vb.Colour[0]) : va.Colour[0];
                        col[1] = vb is not null ? Lerp(va.Colour[1], vb.Colour[1]) : va.Colour[1];
                        col[2] = vb is not null ? Lerp(va.Colour[2], vb.Colour[2]) : va.Colour[2];
                    }
                    else
                    {
                        col[0] = litR + (((vb is not null ? Lerp(va.Colour[0], vb.Colour[0]) : va.Colour[0]) - litR) * si);
                        col[1] = litG + (((vb is not null ? Lerp(va.Colour[1], vb.Colour[1]) : va.Colour[1]) - litG) * si);
                        col[2] = litB + (((vb is not null ? Lerp(va.Colour[2], vb.Colour[2]) : va.Colour[2]) - litB) * si);
                    }
                    col[0] *= _tint[0] * inst.Tint[0];
                    col[1] *= _tint[1] * inst.Tint[1];
                    col[2] *= _tint[2] * inst.Tint[2];
                    if (_colorVariation && IsColorVariationEligible(va.BlendMode, si))
                    {
                        Refii.Core.Engine_ColorVariation.ApplySubtleChromaShift(
                            col[0], col[1], col[2], pt.HueShift, _maxHueDegrees, _maxNeutralChroma,
                            out col[0], out col[1], out col[2]);
                        float intensityScale = pt.IntensityScale;
                        col[0] *= intensityScale;
                        col[1] *= intensityScale;
                        col[2] *= intensityScale;
                    }
                    if (!fast)
                    {
                        a = vb is not null ? Lerp(va.Alpha, vb.Alpha) : va.Alpha;
                        // The instance intensity is an alpha term: 0038 `r5.w = fade × FadeOut.z`
                        // (binding 321.z = the batch's intensity), `oColor0.w = r5.w × keyframe.a`;
                        // the pixel shader then multiplies rgb by that alpha as well.
                        a *= DistanceFadeFactor(rt, ppos, cameraPosition) * pt.Intensity * _liveAlpha;
                        if (a <= 0.003f) { ++SkipZeroAlpha; continue; }
                    }

                    // The last step's displacement, and whether this emitter steps at half rate:
                    // a particle is drawn at `centre - motion x (1 - alpha)` between steps.
                    Vector4 motion = pt.HasPrev
                        ? new Vector4(pt.Pos[0] - pt.PrevPos[0], pt.Pos[2] - pt.PrevPos[2], pt.Pos[1] - pt.PrevPos[1],
                            inst.Step > 1 ? 1f : 0f)
                        : new Vector4(0f, 0f, 0f, inst.Step > 1 ? 1f : 0f);

                    if (va.IsMesh)
                    {
                        EmitMeshParticle(va, vb, w, pt, a, col, meshOut, motion);
                        continue;
                    }
                    if (!sceneQuads && va.BlendMode != "disp")
                    {
                        continue;
                    }

                    if (groundConform is { } gc && !va.Aligned)
                    {
                        float deltaY = gc.ComputeTerrainDeltaY(ppos);
                        if (pt.HasPrev)
                        {
                            Vector3 prevPos = ToGodot(pt.PrevPos);
                            float prevDeltaY = gc.ComputeTerrainDeltaY(prevPos);
                            motion.Y += deltaY - prevDeltaY;
                        }
                        ppos = new Vector3(ppos.X, ppos.Y + deltaY, ppos.Z);
                    }

                    if (vb is not null && vb.Texture != va.Texture)
                    {
                        EmitBillboard(Sink(va, rt.ZOrder), va, ppos, pt, hx, hy, col, a * (1f - w), tLife, cameraRight, cameraUp, motion, groundConform);
                        EmitBillboard(Sink(vb, rt.ZOrder), vb, ppos, pt, hx, hy, col, a * w, tLife, cameraRight, cameraUp, motion, groundConform);
                    }
                    else
                    {
                        ++EmittedBillboards;
                        EmitBillboard(Sink(va, rt.ZOrder), va, ppos, pt, hx, hy, col, a, tLife, cameraRight, cameraUp, motion, groundConform);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Interpolates a rotating <c>Mode == 3</c> double-trail span <c>(prevA, prevB) → (currA, currB)</c>
    /// by lerping the span midpoint and half-width while spherically rotating (slerping) the half-span
    /// direction. Prevents rapid helical corkscrew spins (such as flying Blades' <c>120°–150°</c> per-step
    /// twist) from collapsing the leading tip width through the centerline at intermediate frames.
    /// </summary>
    public static void InterpolateDoubleTrailSpan(
        Vector3 prevA,
        Vector3 prevB,
        Vector3 currA,
        Vector3 currB,
        float t,
        out Vector3 outA,
        out Vector3 outB)
    {
        float alpha = Math.Clamp(t, 0f, 1f);
        if (alpha <= 1e-5f)
        {
            outA = prevA;
            outB = prevB;
            return;
        }
        if (alpha >= 1f - 1e-5f)
        {
            outA = currA;
            outB = currB;
            return;
        }

        Vector3 prevMid = 0.5f * (prevA + prevB);
        Vector3 currMid = 0.5f * (currA + currB);
        Vector3 mid = prevMid.Lerp(currMid, alpha);

        Vector3 prevHalf = 0.5f * (prevB - prevA);
        Vector3 currHalf = 0.5f * (currB - currA);
        float len0 = prevHalf.Length();
        float len1 = currHalf.Length();
        if (len0 <= 1e-5f || len1 <= 1e-5f)
        {
            outA = prevA.Lerp(currA, alpha);
            outB = prevB.Lerp(currB, alpha);
            return;
        }

        Vector3 half = SlerpHalfSpan(prevHalf, len0, currHalf, len1, alpha);
        outA = mid - half;
        outB = mid + half;
    }

    private static int ResolveAdaptiveRibbonSegments(int authoredTrailLen, List<Vector3> ptsA, List<Vector3>? ptsB)
    {
        int baseSeg = Math.Max(1, authoredTrailLen);
        int n = ptsA.Count;
        if (n < 2 || baseSeg >= 24)
        {
            return baseSeg;
        }

        float maxChordSq = 0f;
        float maxTwistRad = 0f;
        for (int i = 0; i + 1 < n; i++)
        {
            float dSq = ptsA[i].DistanceSquaredTo(ptsA[i + 1]);
            if (ptsB is not null)
            {
                float bSq = ptsB[i].DistanceSquaredTo(ptsB[i + 1]);
                if (bSq > dSq) dSq = bSq;
            }
            if (dSq <= 36.0f && dSq > maxChordSq)
            {
                maxChordSq = dSq;
            }

            if (ptsB is not null && dSq <= 36.0f)
            {
                Vector3 s0 = ptsB[i] - ptsA[i];
                Vector3 s1 = ptsB[i + 1] - ptsA[i + 1];
                float l0Sq = s0.LengthSquared();
                float l1Sq = s1.LengthSquared();
                if (l0Sq > 1e-6f && l1Sq > 1e-6f)
                {
                    float dot = Math.Clamp(s0.Dot(s1) / MathF.Sqrt(l0Sq * l1Sq), -1f, 1f);
                    float ang = MathF.Acos(dot);
                    if (ang > maxTwistRad)
                    {
                        maxTwistRad = ang;
                    }
                }
            }
        }

        int adaptive = baseSeg;
        if (maxChordSq > 0.18f * 0.18f)
        {
            int chordSegs = Math.Clamp((int)MathF.Ceiling(MathF.Sqrt(maxChordSq) / 0.18f), 1, 12);
            if (chordSegs > adaptive)
            {
                adaptive = chordSegs;
            }
        }

        // Helical corkscrew double ribbons (e.g. flying Blades `FX_B2848F7C`, authored at `sub = 30`,
        // twisting 120°-150° per guest step) need angular-aware subdivision to stay smooth.
        if (maxTwistRad > 0.52f)
        {
            int twistSegs = Math.Clamp((int)MathF.Ceiling(maxTwistRad / (MathF.PI / 16f)), 1, 24);
            if (twistSegs > adaptive)
            {
                adaptive = twistSegs;
            }
        }

        return adaptive;
    }

    private void EmitRibbon(
        Func<VisualRuntime, int, List<(Vector3, Vector2, Color, Vector2, Vector4)>> sink, EmitterRuntime rt, List<VisualRuntime> vis,
        List<Vector3> pts, List<float> ages, List<Vector4> motions, Vector3 eye, bool constWidth, float[] lit, float[] instTint, float intensity)
    {
        int n = pts.Count;
        if (n < 2 || vis.Count == 0) return;

        EvaluateRibbonAttributes(rt, vis, pts, null, ages, eye, lit, instTint, intensity, halfWidthScale: true, constWidth,
            out float[] attrW, out float[] attrA, out Vector3[] attrC, out int[] attrTex);

        int nseg = ResolveAdaptiveRibbonSegments(vis[0].TrailLen, pts, null);
        Vector3 pre = pts[0] - (pts[1] - pts[0]);
        Vector3 post = pts[n - 1] + (pts[n - 1] - pts[n - 2]);
        int ribs = ((n - 1) * nseg) + 1;
        Vector3[] rA = RentV(ref _ribEdgeA, ribs);
        Vector3[] rB = RentV(ref _ribEdgeB, ribs);
        Vector3[] rc = RentV(ref _ribC, ribs);
        float[] ra = RentF(ref _ribA, ribs);
        int[] rtex = RentI(ref _ribTex, ribs);
        Vector4[] rm = _ribM.Length >= ribs ? _ribM : (_ribM = new Vector4[ribs]);
        for (int j = 0; j < ribs; j++)
        {
            RibbonSpan(j, ribs, nseg, n, out int span, out float sfrac, out int a1);
            EvalCatmullRom(pts, pre, post, span, sfrac, out Vector3 pos, out Vector3 tan);
            if (tan.LengthSquared() < 1e-12f) tan = pts[span + 1] - pts[span];
            for (int d = 1; tan.LengthSquared() < 1e-12f && (span - d >= 0 || span + 1 + d < n); d++)
            {
                int i0 = Math.Max(0, span - d);
                int i1 = Math.Min(n - 1, span + 1 + d);
                tan = pts[i1] - pts[i0];
            }
            tan = tan.LengthSquared() > 1e-12f ? tan.Normalized() : Vector3.Up;
            Vector3 side = tan.Cross(eye - pos);
            side = side.LengthSquared() > 1e-12f ? side.Normalized() : Vector3.Up;
            float wj = attrW[span] + ((attrW[a1] - attrW[span]) * sfrac);
            Vector3 offset = side * wj;
            rA[j] = pos + offset;
            rB[j] = pos - offset;
            rc[j] = attrC[span] + ((attrC[a1] - attrC[span]) * sfrac);
            ra[j] = attrA[span] + ((attrA[a1] - attrA[span]) * sfrac);
            rtex[j] = attrTex[span];
            rm[j] = motions[span].Lerp(motions[a1], sfrac);
        }

        EmitRibbonQuads(sink, rt, vis, ribs, rA, rB, rc, ra, rtex, rm, rm);
    }

    private void EmitDoubleRibbon(
        Func<VisualRuntime, int, List<(Vector3, Vector2, Color, Vector2, Vector4)>> sink, EmitterRuntime rt, List<VisualRuntime> vis,
        List<Vector3> ptsA, List<Vector3> ptsB, List<float> ages, List<Vector4> motionsA, List<Vector4> motionsB,
        Vector3 eye, float[] lit, float[] instTint, float intensity)
    {
        int n = ptsA.Count;
        if (n < 2 || ptsB.Count != n || vis.Count == 0) return;

        EvaluateRibbonAttributes(rt, vis, ptsA, ptsB, ages, eye, lit, instTint, intensity, halfWidthScale: false, constWidth: false,
            out float[] attrS, out float[] attrA, out Vector3[] attrC, out int[] attrTex);

        int nseg = ResolveAdaptiveRibbonSegments(vis[0].TrailLen, ptsA, ptsB);
        Vector3 preA = ptsA[0] - (ptsA[1] - ptsA[0]);
        Vector3 postA = ptsA[n - 1] + (ptsA[n - 1] - ptsA[n - 2]);
        Vector3 preB = ptsB[0] - (ptsB[1] - ptsB[0]);
        Vector3 postB = ptsB[n - 1] + (ptsB[n - 1] - ptsB[n - 2]);

        int ribs = ((n - 1) * nseg) + 1;
        Vector3[] rA = RentV(ref _ribEdgeA, ribs);
        Vector3[] rB = RentV(ref _ribEdgeB, ribs);
        Vector3[] rc = RentV(ref _ribC, ribs);
        float[] ra = RentF(ref _ribA, ribs);
        int[] rtex = RentI(ref _ribTex, ribs);
        Vector4[] rmA = _ribMA.Length >= ribs ? _ribMA : (_ribMA = new Vector4[ribs]);
        Vector4[] rmB = _ribMB.Length >= ribs ? _ribMB : (_ribMB = new Vector4[ribs]);

        for (int j = 0; j < ribs; j++)
        {
            RibbonSpan(j, ribs, nseg, n, out int span, out float sfrac, out int idx1);
            EvalCatmullRom(ptsA, preA, postA, span, sfrac, out Vector3 ea, out _);
            EvalCatmullRom(ptsB, preB, postB, span, sfrac, out Vector3 eb, out _);
            float sj = attrS[span] + ((attrS[idx1] - attrS[span]) * sfrac);
            Vector3 mid = 0.5f * (ea + eb);
            Vector3 half0 = 0.5f * (ptsB[span] - ptsA[span]);
            Vector3 half1 = 0.5f * (ptsB[idx1] - ptsA[idx1]);
            float len0 = half0.Length();
            float len1 = half1.Length();
            if (len0 > 1e-5f && len1 > 1e-5f && (half0.Dot(half1) / (len0 * len1)) < 0.995f)
            {
                Vector3 half = SlerpHalfSpan(half0, len0, half1, len1, sfrac) * sj;
                rA[j] = mid - half;
                rB[j] = mid + half;
            }
            else
            {
                rA[j] = mid + ((ea - mid) * sj);
                rB[j] = mid + ((eb - mid) * sj);
            }
            rc[j] = attrC[span] + ((attrC[idx1] - attrC[span]) * sfrac);
            ra[j] = attrA[span] + ((attrA[idx1] - attrA[span]) * sfrac);
            rtex[j] = attrTex[span];
            rmA[j] = motionsA[span].Lerp(motionsA[idx1], sfrac);
            rmB[j] = motionsB[span].Lerp(motionsB[idx1], sfrac);
        }

        EmitRibbonQuads(sink, rt, vis, ribs, rA, rB, rc, ra, rtex, rmA, rmB);
    }

    public static float ComputeDoubleRibbonLitAttenuation(
        List<Vector3> ptsA, List<Vector3> ptsB, int k, Vector3 eye, string blendMode)
    {
        int n = ptsA.Count;
        if (n < 2 || ptsB.Count != n)
        {
            return 1f;
        }

        Vector3 spanVec = ptsA[k] - ptsB[k];
        float spanLenSq = spanVec.LengthSquared();
        int iPrev = Math.Max(0, k - 1);
        int iNext = Math.Min(n - 1, k + 1);
        Vector3 midK = 0.5f * (ptsA[k] + ptsB[k]);
        Vector3 midPrev = 0.5f * (ptsA[iPrev] + ptsB[iPrev]);
        Vector3 midNext = 0.5f * (ptsA[iNext] + ptsB[iNext]);
        Vector3 tanVec = midNext - midPrev;
        float tanLenSq = tanVec.LengthSquared();
        if (spanLenSq <= 1e-10f || tanLenSq <= 1e-10f)
        {
            return 1f;
        }

        Vector3 spanUnit = spanVec / MathF.Sqrt(spanLenSq);
        Vector3 tanUnit = tanVec / MathF.Sqrt(tanLenSq);
        // Xbox 360 DOUBLE_TRAILS_VERTEX_SHADER leaves cross(unit(edgeA - edgeB), unit(tangent))
        // un-normalised: 1.0 on broadside melee swings (span ⊥ motion), small on point-first flight.
        float normalMag = Math.Clamp(spanUnit.Cross(tanUnit).Length(), 0f, 1f);

        // Detect fast helical corkscrew twist between adjacent spans (e.g. flying Blades FX_B2848F7C
        // twisting ~120°-150° per step vs < 25° on melee sword arcs).
        float maxTwistRad = 0f;
        if (k > 0)
        {
            Vector3 prevSpan = ptsA[k - 1] - ptsB[k - 1];
            float pLenSq = prevSpan.LengthSquared();
            if (pLenSq > 1e-10f)
            {
                float d = Math.Clamp(spanUnit.Dot(prevSpan / MathF.Sqrt(pLenSq)), -1f, 1f);
                maxTwistRad = MathF.Acos(d);
            }
        }
        if (k + 1 < n)
        {
            Vector3 nextSpan = ptsA[k + 1] - ptsB[k + 1];
            float nLenSq = nextSpan.LengthSquared();
            if (nLenSq > 1e-10f)
            {
                float d = Math.Clamp(spanUnit.Dot(nextSpan / MathF.Sqrt(nLenSq)), -1f, 1f);
                float ang = MathF.Acos(d);
                if (ang > maxTwistRad) maxTwistRad = ang;
            }
        }

        float cylFactor = 1f;
        if (maxTwistRad > 0.55f)
        {
            float twistT = Math.Clamp((maxTwistRad - 0.55f) / 1.85f, 0f, 1f);
            cylFactor = 1f - (0.66f * twistT);
            if (blendMode == "addone")
            {
                // Guest ONE:ONE draws into an A8R8G8B8 UNORM target that saturates end-on corkscrew
                // self-overlap along the view ray, whereas our FP16 layer accumulates linearly.
                Vector3 toEye = eye - midK;
                float toEyeLenSq = toEye.LengthSquared();
                if (toEyeLenSq > 1e-6f)
                {
                    float endOn = MathF.Abs((toEye / MathF.Sqrt(toEyeLenSq)).Dot(tanUnit));
                    cylFactor *= 1f - (0.52f * endOn * endOn * twistT);
                }
            }
        }

        float effectiveMag = normalMag * cylFactor;
        return 0.20f + (0.80f * Math.Clamp(effectiveMag, 0f, 1f));
    }

    private void EvaluateRibbonAttributes(
        EmitterRuntime rt, List<VisualRuntime> vis, List<Vector3> ptsA, List<Vector3>? ptsB, List<float> ages,
        Vector3 eye, float[] lit, float[] instTint, float intensity, bool halfWidthScale, bool constWidth,
        out float[] attrW, out float[] attrA, out Vector3[] attrC, out int[] attrTex)
    {
        int n = ptsA.Count;
        int nvis = vis.Count;
        attrW = RentF(ref _ribAttrW, n);
        attrA = RentF(ref _ribAttrA, n);
        attrC = RentV(ref _ribAttrC, n);
        attrTex = RentI(ref _ribAttrTex, n);
        float tr = _tint[0] * instTint[0], tg = _tint[1] * instTint[1], tb = _tint[2] * instTint[2];
        for (int k = 0; k < n; k++)
        {
            float age = ages[k];
            int seg = 1;
            while (seg < nvis && age >= vis[seg].DelayFrames) seg++;
            int sb = nvis <= 1 ? 0 : Math.Min(seg, nvis - 1);
            int sa = Math.Max(sb - 1, 0);
            VisualRuntime va = vis[sa], vb = vis[sb];
            float w = sb > sa ? Math.Clamp((age - va.DelayFrames) * vb.InvSpan, 0f, 1f) : 0f;
            float width = constWidth ? vis[0].TrailWidth : (va.TrailWidth + ((vb.TrailWidth - va.TrailWidth) * w));
            attrW[k] = halfWidthScale ? width * 0.5f * _sizeScale : width;
            float si = va.SelfIllum + ((vb.SelfIllum - va.SelfIllum) * w);
            float litScale = si < 0.999f ? LitBoostCompensation(va.BlendMode) : 1f;
            if (ptsB is not null && si < 0.999f)
            {
                litScale *= ComputeDoubleRibbonLitAttenuation(ptsA, ptsB, k, eye, va.BlendMode);
            }

            float litR = lit[0] * litScale;
            float litG = lit[1] * litScale;
            float litB = lit[2] * litScale;
            attrC[k] = new Vector3(
                (litR + ((va.Colour[0] + ((vb.Colour[0] - va.Colour[0]) * w) - litR) * si)) * tr,
                (litG + ((va.Colour[1] + ((vb.Colour[1] - va.Colour[1]) * w) - litG) * si)) * tg,
                (litB + ((va.Colour[2] + ((vb.Colour[2] - va.Colour[2]) * w) - litB) * si)) * tb);
            Vector3 fadePos = ptsB is not null ? 0.5f * (ptsA[k] + ptsB[k]) : ptsA[k];
            attrA[k] = (va.Alpha + ((vb.Alpha - va.Alpha) * w)) * DistanceFadeFactor(rt, fadePos, eye) * intensity;
            attrTex[k] = sa;
        }
    }

    private static void RibbonSpan(int rib, int ribs, int nseg, int n, out int span, out float sfrac, out int nextIndex)
    {
        if (rib == ribs - 1)
        {
            span = n - 2;
            sfrac = 1f;
        }
        else
        {
            span = Math.Min(rib / nseg, n - 2);
            sfrac = (float)(rib - (span * nseg)) / nseg;
        }

        nextIndex = Math.Min(span + 1, n - 1);
    }

    private static void EmitRibbonQuads(
        Func<VisualRuntime, int, List<(Vector3, Vector2, Color, Vector2, Vector4)>> sink,
        EmitterRuntime rt, List<VisualRuntime> vis, int ribs,
        Vector3[] rA, Vector3[] rB, Vector3[] rc, float[] ra, int[] rtex, Vector4[] rmA, Vector4[] rmB)
    {
        for (int j = 0; j + 1 < ribs; j++)
        {
            if (ra[j] <= 0.003f && ra[j + 1] <= 0.003f) continue;
            if (rt.Ribbon)
            {
                Vector3 mid0 = 0.5f * (rA[j] + rB[j]);
                Vector3 mid1 = 0.5f * (rA[j + 1] + rB[j + 1]);
                if (mid0.DistanceSquaredTo(mid1) > 16.0f) continue;
            }
            VisualRuntime tv = vis[rtex[j]];
            if (tv.Texture.Length == 0) continue;
            List<(Vector3, Vector2, Color, Vector2, Vector4)> list = sink(tv, rt.ZOrder);
            float v0 = (float)j / (ribs - 1), v1 = (float)(j + 1) / (ribs - 1);
            var c0 = new Color(rc[j].X, rc[j].Y, rc[j].Z, MathF.Max(ra[j], 0f));
            var c1 = new Color(rc[j + 1].X, rc[j + 1].Y, rc[j + 1].Z, MathF.Max(ra[j + 1], 0f));
            list.Add((rA[j], new Vector2(0f, v0), c0, Vector2.Zero, rmA[j]));
            list.Add((rA[j + 1], new Vector2(0f, v1), c1, Vector2.Zero, rmA[j + 1]));
            list.Add((rB[j], new Vector2(1f, v0), c0, Vector2.Zero, rmB[j]));
            list.Add((rB[j], new Vector2(1f, v0), c0, Vector2.Zero, rmB[j]));
            list.Add((rA[j + 1], new Vector2(0f, v1), c1, Vector2.Zero, rmA[j + 1]));
            list.Add((rB[j + 1], new Vector2(1f, v1), c1, Vector2.Zero, rmB[j + 1]));
        }
    }

}
