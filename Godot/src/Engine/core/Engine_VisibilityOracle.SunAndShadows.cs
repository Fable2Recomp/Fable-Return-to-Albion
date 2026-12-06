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
    /// Exact 16-vertex convex swept-prism frustum test along <paramref name="lightTravelWorld"/>:
    /// projects both the base box and extruded <c>baseBox + dir * castLen</c> directly against
    /// each outward frustum plane, avoiding oblique axis-aligned AABB diagonal bloat. Pure.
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
        Vector3 dir = lightTravelWorld.LengthSquared() >= 1e-6f ? lightTravelWorld.Normalized() : Vector3.Down;
        float fullHeight = MathF.Max(halfExtents.Y * 2.0f, 1.0f);
        float boxHeight = itemLongestExtent > 0f
            ? MathF.Min(fullHeight, MathF.Max(itemLongestExtent, 1.0f))
            : fullHeight;
        float sinElev = MathF.Max(-dir.Y, 0.20f);
        float castLen = maxShadowLengthMetres > 0f
            ? MathF.Min(maxShadowLengthMetres, MathF.Max(boxHeight / sinElev, boxHeight * 1.5f))
            : 0f;
        Vector3 extrudedCenter = center + (dir * castLen);

        for (int i = 0; i < planes.Length; i++)
        {
            Plane plane = planes[i];
            Vector3 n = plane.Normal;
            float r = (MathF.Abs(n.X) * halfExtents.X) +
                      (MathF.Abs(n.Y) * halfExtents.Y) +
                      (MathF.Abs(n.Z) * halfExtents.Z);
            float minDist = MathF.Min(plane.DistanceTo(center), plane.DistanceTo(extrudedCenter));
            if (minDist > r + margin)
            {
                return false;
            }
        }

        return true;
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

        float maxExtent = MathF.Max(halfExtents.X, MathF.Max(halfExtents.Y, halfExtents.Z));
        float maxCast = MathF.Min(sunFarDepth, MathF.Max(20f, maxExtent * 10.0f));
        return IsSunSweptPrismInFrustum(frustumPlanes, center, halfExtents, lightTravelWorld, maxCast, 0.5f);
    }

    /// <summary>
    /// Single-source-of-truth DRY directional sun/moon shadow visibility decision combining
    /// indoor zone filtering, CVar size-tiered reach, compact occluded corner bleed, and the exact
    /// 16-vertex swept-prism frustum test. Pure.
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

        float bleedRadius = ComputeEffectiveShadowBleedRadius(reachScale, sunFarDepth);
        float maxCast = MathF.Min(
            effectiveReach,
            MathF.Max(12f, MathF.Max(halfExtents.X, MathF.Max(halfExtents.Y, halfExtents.Z)) * 8.0f));

        if (tier == VisibilityTier.Occluded)
        {
            if (itemLongestExtent < 0.6f)
            {
                return false;
            }

            float occludedBleed = itemLongestExtent >= 8.0f
                ? MathF.Min(bleedRadius, 16.0f)
                : MathF.Min(bleedRadius * 0.45f, 8.0f);
            if (surfaceDistSq > occludedBleed * occludedBleed)
            {
                return false;
            }

            return IsSunSweptPrismInFrustum(frustumPlanes, center, halfExtents, lightTravelWorld, maxCast, 0.25f, itemLongestExtent);
        }

        return IsSunSweptPrismInFrustum(frustumPlanes, center, halfExtents, lightTravelWorld, maxCast, 0.25f, itemLongestExtent);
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
            if (EvaluateSunShadowVisibilityForBounds(
                    Views[v].Planes,
                    Views[v].Eye,
                    s.Center,
                    s.HalfExtents,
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
