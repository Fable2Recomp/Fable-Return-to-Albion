using System;
using System.Runtime.InteropServices;
using Godot;
using Refii.Entities;

namespace Refii.Core;

public static partial class Engine_VisibilityOracle
{

    public const float DefaultSunShadowBleedRadiusMetres = 18.0f;

    public const float SunShadowBleedRadiusMetres = DefaultSunShadowBleedRadiusMetres;

    public const double SunShadowBleedIntervalSec = 1.0 / 8.0;

    /// <summary>
    /// Computes the dynamic shadow-bleed radius around the camera from the user's shadow CVars
    /// (<c>sun_shadow_reach_scale</c> and <c>sun_shadow_distance</c>) instead of using a fixed cutoff. Pure.
    /// </summary>
    public static float ComputeEffectiveShadowBleedRadius(float shadowReachScale, float sunFarDepth)
    {
        if (sunFarDepth <= 0f)
        {
            return 0f;
        }

        float scale = Math.Clamp(float.IsFinite(shadowReachScale) ? shadowReachScale : 1f, 0.1f, 5f);
        return MathF.Min(sunFarDepth, Math.Clamp(DefaultSunShadowBleedRadiusMetres * scale, 10f, 90f));
    }

    /// <summary>
    /// Computes the world AABB of an object's cast directional shadow extruded along <paramref name="lightTravelWorld"/>
    /// (normalized direction from sun/moon toward ground; Y &lt; 0 when the light is above the horizon). Pure.
    /// </summary>
    public static Aabb ComputeSunSweptShadowAabb(
        Vector3 center,
        Vector3 halfExtents,
        Vector3 lightTravelWorld,
        float maxShadowLengthMetres)
    {
        Vector3 min = center - halfExtents;
        Vector3 max = center + halfExtents;
        Aabb baseBox = new(min, max - min);
        if (maxShadowLengthMetres <= 0f || lightTravelWorld.LengthSquared() < 1e-6f)
        {
            return baseBox;
        }

        Vector3 dir = lightTravelWorld.Normalized();
        float boxHeight = MathF.Max(halfExtents.Y * 2.0f, 1.0f);
        float sinElev = MathF.Max(-dir.Y, 0.20f);
        float castLen = MathF.Min(maxShadowLengthMetres, MathF.Max(boxHeight / sinElev, boxHeight * 1.5f));
        Vector3 offset = dir * castLen;
        return baseBox.Merge(new Aabb(min + offset, max - min));
    }

    /// <summary>
    /// True when the caster intersects the extruded camera hull AND its sun-swept shadow AABB
    /// intersects the active view frustum. Rejects short casters far behind the camera whose
    /// finite shadow length cannot physically reach the camera frustum. Pure, zero-allocation.
    /// </summary>
    public static bool IsSunShadowCasterInView(
        ReadOnlySpan<Plane> frustumPlanes,
        ReadOnlySpan<Plane> shadowHullPlanes,
        Vector3 center,
        Vector3 halfExtents,
        Vector3 lightTravelWorld,
        float effectiveReach)
    {
        if (!AabbIntersectsFrustum(shadowHullPlanes, center, halfExtents, 0.35f))
        {
            return false;
        }

        Aabb sweptShadow = ComputeSunSweptShadowAabb(center, halfExtents, lightTravelWorld, effectiveReach);
        Vector3 sweptCenter = sweptShadow.Position + (sweptShadow.Size * 0.5f);
        Vector3 sweptHalf = sweptShadow.Size * 0.5f;
        return AabbIntersectsFrustum(frustumPlanes, sweptCenter, sweptHalf, 0.35f);
    }

    /// <summary>
    /// Builds the exact convex Extruded Camera Shadow Hull <c>H</c> by sweeping the active camera
    /// frustum (capped at <paramref name="sunFarDepth"/>) backward toward the sun/moon
    /// (<c>-lightTravelWorld</c>) by <paramref name="maxExtrusionMetres"/>. Any caster outside
    /// <c>H</c> cannot cast a shadow into the visible camera frustum. Pure, zero-allocation.
    /// </summary>
    public static int BuildExtrudedShadowHull(
        ReadOnlySpan<Plane> frustumPlanes,
        Vector3 lightTravelWorld,
        float sunFarDepth,
        Span<Plane> outHullPlanes,
        ReadOnlySpan<Vector3> optionalCorners8 = default,
        float maxExtrusionMetres = float.PositiveInfinity)
    {
        if (frustumPlanes.Length < 6 || outHullPlanes.Length < 12)
        {
            return 0;
        }

        Vector3 toward = lightTravelWorld.LengthSquared() >= 1e-6f
            ? (-lightTravelWorld).Normalized()
            : Vector3.Up;

        Span<Plane> recv = stackalloc Plane[6];
        for (int i = 0; i < 6; i++)
        {
            recv[i] = frustumPlanes[i].Normalized();
        }

        // Cap the receiver Far plane (index 1) to sunFarDepth along camera forward (-Near.Normal).
        if (sunFarDepth > 0f && float.IsFinite(sunFarDepth) && recv[1].Normal.Dot(-recv[0].Normal) > 0.99f)
        {
            float maxFarD = sunFarDepth - recv[0].D;
            if (recv[1].D > maxFarD)
            {
                recv[1] = new Plane(recv[1].Normal, maxFarD);
            }
        }

        Span<Vector3> v = stackalloc Vector3[8];
        Vector3 centroid = Vector3.Zero;
        Span<bool> facesLight = stackalloc bool[6];
        int count = 0;
        bool finiteCap = maxExtrusionMetres > 0f && float.IsFinite(maxExtrusionMetres);

        for (int f = 0; f < 6; f++)
        {
            float dDot = recv[f].Normal.Dot(toward);
            facesLight[f] = dDot > 1e-4f;
            if (!facesLight[f])
            {
                outHullPlanes[count++] = recv[f];
            }
            else if (finiteCap)
            {
                outHullPlanes[count++] = new Plane(recv[f].Normal, recv[f].D + (dDot * maxExtrusionMetres));
            }
        }

        if (optionalCorners8.Length >= 8)
        {
            for (int i = 0; i < 8; i++)
            {
                v[i] = optionalCorners8[i];
                centroid += v[i];
            }
            centroid *= 0.125f;

            // Fast path when corners match ExtractFrustumPlanes order: 0=Near, 1=Far, 2=Left, 3=Top, 4=Right, 5=Bottom.
            ReadOnlySpan<int> edges = stackalloc int[48]
            {
                0, 1, 0, 5,  1, 2, 0, 4,  2, 3, 0, 3,  3, 0, 0, 2,
                4, 5, 1, 5,  5, 6, 1, 4,  6, 7, 1, 3,  7, 4, 1, 2,
                0, 4, 5, 2,  1, 5, 5, 4,  2, 6, 3, 4,  3, 7, 3, 2,
            };

            for (int e = 0; e < 48 && count < outHullPlanes.Length; e += 4)
            {
                int fa = edges[e + 2];
                int fb = edges[e + 3];
                if (facesLight[fa] == facesLight[fb])
                {
                    continue;
                }

                EmitExtrudedEdgePlane(v[edges[e]], v[edges[e + 1]], toward, centroid, outHullPlanes, ref count);
            }

            return count;
        }

        // Order-independent hexahedron corner & edge extraction (handles arbitrary plane ordering in unit tests).
        Span<int> vF0 = stackalloc int[8];
        Span<int> vF1 = stackalloc int[8];
        Span<int> vF2 = stackalloc int[8];
        int vCount = 0;
        for (int i = 0; i < 4 && vCount < 8; i++)
        {
            for (int j = i + 1; j < 5 && vCount < 8; j++)
            {
                for (int k = j + 1; k < 6 && vCount < 8; k++)
                {
                    Vector3? pt = recv[i].Intersect3(recv[j], recv[k]);
                    if (!pt.HasValue || !pt.Value.IsFinite())
                    {
                        continue;
                    }

                    Vector3 p = pt.Value;
                    bool insideAll = true;
                    for (int m = 0; m < 6; m++)
                    {
                        if (m != i && m != j && m != k && recv[m].DistanceTo(p) > 0.05f)
                        {
                            insideAll = false;
                            break;
                        }
                    }

                    if (!insideAll)
                    {
                        continue;
                    }

                    bool dup = false;
                    for (int e = 0; e < vCount; e++)
                    {
                        if (v[e].DistanceSquaredTo(p) < 1e-6f)
                        {
                            dup = true;
                            break;
                        }
                    }

                    if (!dup)
                    {
                        v[vCount] = p;
                        vF0[vCount] = i;
                        vF1[vCount] = j;
                        vF2[vCount] = k;
                        centroid += p;
                        vCount++;
                    }
                }
            }
        }

        if (vCount < 8)
        {
            for (int i = 0; i < 6; i++)
            {
                outHullPlanes[i] = recv[i];
            }
            return 6;
        }

        centroid *= 0.125f;
        for (int a = 0; a < 7 && count < outHullPlanes.Length; a++)
        {
            for (int b = a + 1; b < 8 && count < outHullPlanes.Length; b++)
            {
                int sharedCount = 0;
                int fa = -1;
                int fb = -1;
                for (int sa = 0; sa < 3; sa++)
                {
                    int pa = sa == 0 ? vF0[a] : (sa == 1 ? vF1[a] : vF2[a]);
                    if (pa == vF0[b] || pa == vF1[b] || pa == vF2[b])
                    {
                        if (sharedCount == 0) fa = pa;
                        else if (sharedCount == 1) fb = pa;
                        sharedCount++;
                    }
                }

                if (sharedCount == 2 && facesLight[fa] != facesLight[fb])
                {
                    EmitExtrudedEdgePlane(v[a], v[b], toward, centroid, outHullPlanes, ref count);
                }
            }
        }

        return count;
    }

    private static void EmitExtrudedEdgePlane(
        Vector3 a,
        Vector3 b,
        Vector3 toward,
        Vector3 centroid,
        Span<Plane> outHullPlanes,
        ref int count)
    {
        Vector3 n = (b - a).Cross(toward);
        if (n.LengthSquared() <= 1e-10f)
        {
            return;
        }

        n = n.Normalized();
        float d = n.Dot(a);
        if (n.Dot(centroid) - d > 0f)
        {
            n = -n;
            d = -d;
        }

        outHullPlanes[count++] = new Plane(n, d);
    }

    private static void EnsureShadowHullLocked(int viewIndex, Vector3 lightTravelWorld, float sunFarDepth)
    {
        ref ViewState view = ref Views[viewIndex];
        if (view.ShadowHullCamGen == _cameraViewGeneration &&
            view.ShadowHullPlaneCount > 0 &&
            view.ShadowHullLightTravel.DistanceSquaredTo(lightTravelWorld) < 1e-6f &&
            MathF.Abs(view.ShadowHullSunFarDepth - sunFarDepth) < 0.25f)
        {
            return;
        }

        Span<Vector3> corners8 = stackalloc Vector3[8];
        int cornerCount = 0;
        if (view.CamProjection != default)
        {
            float zNear = MathF.Max(0.05f, view.CamProjection.GetZNear());
            float farCap = sunFarDepth > 0f ? sunFarDepth : 200f;
            float zFar = MathF.Min(MathF.Max(zNear + 1f, view.CamProjection.GetZFar()), farCap);
            float halfFovY = Mathf.DegToRad(Math.Clamp(view.CamProjection.GetFov() * 0.5f, 1f, 89f));
            float aspect = MathF.Max(0.1f, view.CamProjection.GetAspect());
            float tanY = MathF.Tan(halfFovY);
            float nh = zNear * tanY;
            float nw = nh * aspect;
            float fh = zFar * tanY;
            float fw = fh * aspect;

            Transform3D xform = view.CamTransform;
            corners8[0] = xform * new Vector3(-nw, -nh, -zNear);
            corners8[1] = xform * new Vector3(nw, -nh, -zNear);
            corners8[2] = xform * new Vector3(nw, nh, -zNear);
            corners8[3] = xform * new Vector3(-nw, nh, -zNear);
            corners8[4] = xform * new Vector3(-fw, -fh, -zFar);
            corners8[5] = xform * new Vector3(fw, -fh, -zFar);
            corners8[6] = xform * new Vector3(fw, fh, -zFar);
            corners8[7] = xform * new Vector3(-fw, fh, -zFar);
            cornerCount = 8;
        }

        view.ShadowHullPlaneCount = BuildExtrudedShadowHull(
            view.Planes,
            lightTravelWorld,
            sunFarDepth,
            view.ShadowHullPlanes,
            corners8.Slice(0, cornerCount),
            sunFarDepth > 0f ? sunFarDepth : float.PositiveInfinity);
        view.ShadowHullCamGen = _cameraViewGeneration;
        view.ShadowHullLightTravel = lightTravelWorld;
        view.ShadowHullSunFarDepth = sunFarDepth;
    }

    /// <summary>
    /// Tests whether a caster AABB intersects the exact Extruded Camera Shadow Hull along
    /// <paramref name="lightTravelWorld"/> up to <paramref name="maxShadowLengthMetres"/>. Pure.
    /// </summary>
    public static bool IsSunSweptPrismInFrustum(
        ReadOnlySpan<Plane> planes,
        Vector3 center,
        Vector3 halfExtents,
        Vector3 lightTravelWorld,
        float maxShadowLengthMetres,
        float margin = 0.25f,
        float itemLongestExtent = 0f)
    {
        float effectiveExtrude = maxShadowLengthMetres > 0f ? maxShadowLengthMetres : float.PositiveInfinity;
        if (itemLongestExtent > 0f)
        {
            Vector3 dir = lightTravelWorld.LengthSquared() >= 1e-6f ? lightTravelWorld.Normalized() : Vector3.Down;
            float sinElev = MathF.Max(-dir.Y, 0.20f);
            float boxLen = MathF.Max(itemLongestExtent / sinElev, itemLongestExtent * 1.5f);
            effectiveExtrude = MathF.Min(effectiveExtrude, boxLen);
        }

        Span<Plane> hull = stackalloc Plane[12];
        int hullCount = BuildExtrudedShadowHull(
            planes,
            lightTravelWorld,
            maxShadowLengthMetres > 0f ? maxShadowLengthMetres : 200f,
            hull,
            maxExtrusionMetres: effectiveExtrude);
        return AabbIntersectsFrustum(hull.Slice(0, hullCount), center, halfExtents, margin);
    }

    /// <summary>
    /// Pure test of whether a directional shadow cast by an AABB can reach a camera frustum
    /// within <paramref name="sunFarDepth"/>.
    /// </summary>
    public static bool IsSunShadowPotentiallyVisibleForFrustum(
        ReadOnlySpan<Plane> frustumPlanes,
        Vector3 eye,
        Vector3 center,
        Vector3 halfExtents,
        Vector3 lightTravelWorld,
        float sunFarDepth,
        float localBleedMetres)
    {
        if (sunFarDepth <= 0f)
        {
            return false;
        }

        float surfaceDistSq = AabbSurfaceDistanceSquared(eye, center, halfExtents);
        if (surfaceDistSq > sunFarDepth * sunFarDepth)
        {
            return false;
        }

        if (localBleedMetres > 0f && surfaceDistSq <= localBleedMetres * localBleedMetres)
        {
            return true;
        }

        Span<Plane> hull = stackalloc Plane[12];
        int hullCount = BuildExtrudedShadowHull(
            frustumPlanes,
            lightTravelWorld,
            sunFarDepth,
            hull,
            maxExtrusionMetres: sunFarDepth);
        return AabbIntersectsFrustum(hull.Slice(0, hullCount), center, halfExtents, 0.5f);
    }

    /// <summary>
    /// Single-source-of-truth DRY directional sun/moon shadow visibility decision combining
    /// indoor zone filtering, CVar size-tiered reach, and the exact Extruded Camera Shadow Hull. Pure.
    /// </summary>
    public static bool EvaluateSunShadowVisibilityForBounds(
        ReadOnlySpan<Plane> frustumPlanes,
        Vector3 eye,
        Vector3 center,
        Vector3 halfExtents,
        Vector3 lightTravelWorld,
        float sunFarDepth,
        float reachScale,
        float itemLongestExtent,
        bool casterIndoors,
        bool outdoorsInSunlight,
        VisibilityTier tier)
    {
        if (!outdoorsInSunlight || sunFarDepth <= 0f || casterIndoors)
        {
            return false;
        }

        float tieredReach = Refii.Lighting.Engine_ShadowReach.CalculateShadowReach(itemLongestExtent, reachScale);
        float effectiveReach = float.IsFinite(tieredReach) ? MathF.Min(sunFarDepth, tieredReach) : sunFarDepth;
        float surfaceDistSq = AabbSurfaceDistanceSquared(eye, center, halfExtents);
        if (surfaceDistSq > effectiveReach * effectiveReach)
        {
            return false;
        }

        if (tier is VisibilityTier.VisibleNear or VisibilityTier.VisibleFar)
        {
            return true;
        }

        if (tier == VisibilityTier.Occluded && itemLongestExtent < 0.6f)
        {
            return false;
        }

        Span<Plane> hull = stackalloc Plane[12];
        int hullCount = BuildExtrudedShadowHull(
            frustumPlanes,
            lightTravelWorld,
            sunFarDepth,
            hull,
            maxExtrusionMetres: effectiveReach);
        return IsSunShadowCasterInView(
            frustumPlanes,
            hull.Slice(0, hullCount),
            center,
            halfExtents,
            lightTravelWorld,
            effectiveReach);
    }

    /// <summary>
    /// Evaluates <see cref="EvaluateSunShadowVisibilityForBounds(ReadOnlySpan{Plane}, Vector3, Vector3, Vector3, Vector3, float, float, float, bool, bool, VisibilityTier)"/>
    /// across all active camera views (preserving split-screen support).
    /// </summary>
    public static bool EvaluateSunShadowVisibilityForBounds(
        Vector3 center,
        Vector3 halfExtents,
        Vector3 lightTravelWorld,
        float sunFarDepth,
        float reachScale,
        float itemLongestExtent,
        bool casterIndoors,
        bool outdoorsInSunlight,
        VisibilityTier tier)
    {
        if (!outdoorsInSunlight || sunFarDepth <= 0f || casterIndoors)
        {
            return false;
        }

        lock (Sync)
        {
            bool anyView = false;
            for (int v = 0; v < Views.Length; v++)
            {
                if (!Views[v].Active)
                {
                    continue;
                }

                anyView = true;
                if (EvaluateSunShadowVisibilityForBounds(
                        Views[v].Planes,
                        Views[v].Eye,
                        center,
                        halfExtents,
                        lightTravelWorld,
                        sunFarDepth,
                        reachScale,
                        itemLongestExtent,
                        casterIndoors,
                        outdoorsInSunlight,
                        tier))
                {
                    return true;
                }
            }

            return !anyView;
        }
    }

    /// <summary>Input descriptor for batched single-lock visibility and sun-shadow evaluation.</summary>
    public readonly record struct BatchQueryInput(int Slot, float ItemLongestExtent, bool IsInterior);

    /// <summary>
    /// Evaluates visibility tiers and directional sun/moon shadow visibility across all
    /// <paramref name="inputs"/> under a single <c>Sync</c> lock acquisition.
    /// </summary>
    public static void EvaluateVisibilityAndSunShadowsBatch(
        ReadOnlySpan<BatchQueryInput> inputs,
        Span<VisibilityTier> outTiers,
        Span<bool> outSunShadowVisible,
        Vector3 lightTravelWorld,
        float sunFarDepth,
        float reachScale,
        bool outdoorsInSunlight)
    {
        bool evaluateSun = outdoorsInSunlight && sunFarDepth > 0f;
        lock (Sync)
        {
            for (int i = 0; i < inputs.Length; i++)
            {
                BatchQueryInput item = inputs[i];
                int slot = item.Slot;
                if ((uint)slot >= MaxSlots)
                {
                    outTiers[i] = VisibilityTier.VisibleNear;
                    outSunShadowVisible[i] = false;
                    continue;
                }

                VisibilityTier tier = QuerySlotLocked(slot, out _);
                outTiers[i] = tier;
                outSunShadowVisible[i] = evaluateSun && !item.IsInterior && EvaluateSunShadowVisibilityLocked(
                    slot,
                    lightTravelWorld,
                    sunFarDepth,
                    reachScale,
                    item.ItemLongestExtent,
                    casterIndoors: false,
                    outdoorsInSunlight: true,
                    tier);
            }
        }
    }

    private static bool EvaluateSunShadowVisibilityLocked(
        int slot,
        Vector3 lightTravelWorld,
        float sunFarDepth,
        float reachScale,
        float itemLongestExtent,
        bool casterIndoors,
        bool outdoorsInSunlight,
        VisibilityTier tier)
    {
        if (!outdoorsInSunlight || sunFarDepth <= 0f || casterIndoors)
        {
            return false;
        }

        ref SlotEntry s = ref Slots[slot];
        if (!s.Active)
        {
            return false;
        }

        float tieredReach = Refii.Lighting.Engine_ShadowReach.CalculateShadowReach(itemLongestExtent, reachScale);
        float effectiveReach = float.IsFinite(tieredReach) ? MathF.Min(sunFarDepth, tieredReach) : sunFarDepth;
        float effectiveReachSq = effectiveReach * effectiveReach;

        bool anyView = false;
        bool inReachAnyView = false;
        bool inAnyHull = false;
        for (int v = 0; v < Views.Length; v++)
        {
            ref readonly ViewState view = ref Views[v];
            if (!view.Active)
            {
                continue;
            }

            anyView = true;
            float surfaceDistSq = AabbSurfaceDistanceSquared(view.Eye, s.Center, s.HalfExtents);
            if (surfaceDistSq > effectiveReachSq)
            {
                continue;
            }

            inReachAnyView = true;
            if (tier is VisibilityTier.VisibleNear or VisibilityTier.VisibleFar)
            {
                return true;
            }

            EnsureShadowHullLocked(v, lightTravelWorld, sunFarDepth);
            if (IsSunShadowCasterInView(
                    view.Planes,
                    Views[v].ShadowHullPlanes.AsSpan(0, Views[v].ShadowHullPlaneCount),
                    s.Center,
                    s.HalfExtents,
                    lightTravelWorld,
                    effectiveReach))
            {
                inAnyHull = true;
                break;
            }
        }

        if (!anyView)
        {
            return true;
        }

        if (tier is VisibilityTier.VisibleNear or VisibilityTier.VisibleFar)
        {
            return inReachAnyView;
        }

        if (!inReachAnyView || (tier == VisibilityTier.Occluded && itemLongestExtent < 0.6f))
        {
            s.WasOutsideShadowHull = true;
            s.ShadowOccludedFrames = 0;
            return false;
        }

        if (!inAnyHull)
        {
            s.WasOutsideShadowHull = true;
            s.ShadowOccludedFrames = 0;
            return false;
        }

        if (s.WasOutsideShadowHull)
        {
            s.WasOutsideShadowHull = false;
            s.ShadowOccludedFrames = 0;
            s.ShadowHullEnterFrame = _frameCounter;
        }

        bool hasFreshShadowHiZ = (HasShadowReadbackForView[0] || HasShadowReadbackForView[1]) &&
                                 (_frameCounter - _lastReadbackFrame) <= 12UL;
        if (hasFreshShadowHiZ && !IsHiZBypassed && s.ShadowOccludedFrames >= SleepAfterFrames)
        {
            bool nearGuard = IsWithinNearGuard(s.Center, s.HalfExtents, s.NearGuardMetres);
            if (!nearGuard)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Evaluates directional sun/moon shadow visibility for registered Oracle <paramref name="slot"/>
    /// across all active camera views.
    /// </summary>
    public static bool EvaluateSunShadowVisibility(
        int slot,
        Vector3 lightTravelWorld,
        float sunFarDepth,
        float reachScale,
        float itemLongestExtent,
        bool casterIndoors,
        bool outdoorsInSunlight,
        VisibilityTier tier)
    {
        if (!outdoorsInSunlight || sunFarDepth <= 0f || casterIndoors || (uint)slot >= MaxSlots)
        {
            return false;
        }

        lock (Sync)
        {
            return EvaluateSunShadowVisibilityLocked(
                slot,
                lightTravelWorld,
                sunFarDepth,
                reachScale,
                itemLongestExtent,
                casterIndoors,
                outdoorsInSunlight,
                tier);
        }
    }

    /// <summary>
    /// Returns true if the directional shadow cast by <paramref name="slot"/> can possibly reach any
    /// active camera view within CVar <paramref name="sunFarDepth"/>.
    /// </summary>
    public static bool IsSunShadowPotentiallyVisible(
        int slot,
        Vector3 lightTravelWorld,
        float sunFarDepth,
        float localBleedMetres)
    {
        if (sunFarDepth <= 0f || (uint)slot >= MaxSlots)
        {
            return false;
        }

        lock (Sync)
        {
            ref readonly SlotEntry s = ref Slots[slot];
            if (!s.Active)
            {
                return false;
            }

            bool anyView = false;
            for (int v = 0; v < Views.Length; v++)
            {
                if (!Views[v].Active)
                {
                    continue;
                }

                anyView = true;
                if (IsSunShadowPotentiallyVisibleForFrustum(
                        Views[v].Planes,
                        Views[v].Eye,
                        s.Center,
                        s.HalfExtents,
                        lightTravelWorld,
                        sunFarDepth,
                        localBleedMetres))
                {
                    return true;
                }
            }

            return !anyView;
        }
    }

    /// <summary>
    /// AAA shadow-bleed gate: returns true when an occluded NPC standing within
    /// <paramref name="bleedRadiusMetres"/> (scaled from shadow CVars) outdoors in sunlight should update its
    /// <c>ShadowBones</c> at 8 Hz so cast shadows around corners stay coherent without full rig/cloth cost.
    /// </summary>
    public static bool ShouldUpdateOccludedShadow(
        int slot,
        bool outdoorsInSunlight,
        double nowSec = -1.0,
        float bleedRadiusMetres = -1.0f)
    {
        if (!outdoorsInSunlight || (uint)slot >= MaxSlots)
        {
            return false;
        }

        float effectiveRadius = bleedRadiusMetres >= 0f ? bleedRadiusMetres : DefaultSunShadowBleedRadiusMetres;
        if (effectiveRadius <= 0f)
        {
            return false;
        }

        double t = nowSec >= 0.0 ? nowSec : _currentTimeSec;
        lock (Sync)
        {
            ref SlotEntry s = ref Slots[slot];
            if (!s.Active)
            {
                return false;
            }

            float maxDistSq = effectiveRadius * effectiveRadius;
            bool inRadius = false;
            for (int v = 0; v < Views.Length; v++)
            {
                if (Views[v].Active && Views[v].Eye.DistanceSquaredTo(s.Center) <= maxDistSq)
                {
                    inRadius = true;
                    break;
                }
            }

            if (!inRadius)
            {
                return false;
            }

            if (t - s.LastShadowPoseSec < SunShadowBleedIntervalSec)
            {
                return false;
            }

            s.LastShadowPoseSec = t;
            return true;
        }
    }

    /// <summary>
    /// Single-lock entity update: updates bounds, queries visibility tier, evaluates sun-shadow visibility,
    /// and updates the 8 Hz occluded shadow-bleed gate under one <c>Sync</c> lock acquisition.
    /// </summary>
    public static VisibilityTier UpdateAndQueryRig(
        int slot,
        Vector3 center,
        Vector3 halfExtents,
        float nearGuardMetres,
        float farDistanceMetres,
        Vector3 lightTravelWorld,
        float sunFarDepth,
        float reachScale,
        float itemLongestExtent,
        bool casterIndoors,
        bool outdoorsInSunlight,
        float bleedRadiusMetres,
        out bool justWokeUp,
        out bool sunShadowVisible,
        out bool occludedShadowPoseDue)
    {
        if ((uint)slot >= MaxSlots)
        {
            justWokeUp = false;
            sunShadowVisible = false;
            occludedShadowPoseDue = false;
            return VisibilityTier.VisibleNear;
        }

        lock (Sync)
        {
            ref SlotEntry entry = ref Slots[slot];
            if (!entry.Active)
            {
                justWokeUp = false;
                sunShadowVisible = false;
                occludedShadowPoseDue = false;
                return VisibilityTier.VisibleNear;
            }

            if (entry.Center.DistanceSquaredTo(center) > 0.0625f ||
                entry.HalfExtents.DistanceSquaredTo(halfExtents) > 0.0625f)
            {
                Vector3 clampedHalf = new(
                    MathF.Max(0.1f, halfExtents.X),
                    MathF.Max(0.1f, halfExtents.Y),
                    MathF.Max(0.1f, halfExtents.Z));
                entry.Center = center;
                entry.HalfExtents = clampedHalf;
                entry.BoundingRadius = clampedHalf.Length();
                SlotBoundsGen[slot] = ++_boundsGeneration;
            }

            if (nearGuardMetres >= 0f)
            {
                entry.NearGuardMetres = nearGuardMetres;
            }

            if (farDistanceMetres >= 0f)
            {
                entry.FarDistanceSq = farDistanceMetres > 0f
                    ? farDistanceMetres * farDistanceMetres
                    : float.PositiveInfinity;
            }

            VisibilityTier tier = QuerySlotLocked(slot, out justWokeUp);
            sunShadowVisible = outdoorsInSunlight && sunFarDepth > 0f && !casterIndoors &&
                EvaluateSunShadowVisibilityLocked(
                    slot,
                    lightTravelWorld,
                    sunFarDepth,
                    reachScale,
                    itemLongestExtent,
                    casterIndoors: false,
                    outdoorsInSunlight: true,
                    tier);

            occludedShadowPoseDue = false;
            if (tier == VisibilityTier.Occluded && sunShadowVisible && bleedRadiusMetres > 0f)
            {
                float maxDistSq = bleedRadiusMetres * bleedRadiusMetres;
                bool inRadius = false;
                for (int v = 0; v < Views.Length; v++)
                {
                    if (Views[v].Active && Views[v].Eye.DistanceSquaredTo(entry.Center) <= maxDistSq)
                    {
                        inRadius = true;
                        break;
                    }
                }

                if (inRadius && (_currentTimeSec - entry.LastShadowPoseSec) >= SunShadowBleedIntervalSec)
                {
                    entry.LastShadowPoseSec = _currentTimeSec;
                    occludedShadowPoseDue = true;
                }
            }

            return tier;
        }
    }

}
