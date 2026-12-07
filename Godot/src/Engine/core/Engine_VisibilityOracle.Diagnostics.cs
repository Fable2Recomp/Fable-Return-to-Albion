using System;
using System.Runtime.InteropServices;
using Godot;
using Refii.Entities;

namespace Refii.Core;

public static partial class Engine_VisibilityOracle
{

    public readonly record struct CategoryBreakdown(
        VisibilityCategory Category,
        int Total,
        int VisibleNear,
        int VisibleFar,
        int DistanceCulled,
        int FrustumCulled,
        int HiZOccluded);

    public readonly record struct OracleStats(
        int Registered,
        int HighWaterSlot,
        int OccludedRigs,
        int OccludedLights,
        int OccludedFx,
        bool HiZActive,
        int BypassFrames,
        int OccludedProps = 0,
        int OccludedVolumetrics = 0,
        int OccludedWater = 0);

    public static OracleStats GetStats()
    {
        lock (Sync)
        {
            int occludedRigs = 0;
            int occludedLights = 0;
            int occludedFx = 0;
            int occludedProps = 0;
            int occludedVolumetrics = 0;
            int occludedWater = 0;
            bool hasFreshHiZ = (HasReadbackForView[0] || HasReadbackForView[1]) &&
                               (_frameCounter - _lastReadbackFrame) <= 12UL;
            bool checkOcc = !IsHiZBypassed && hasFreshHiZ;

            for (int i = 0; i < _highWater; i++)
            {
                ref readonly SlotEntry s = ref Slots[i];
                if (!s.Active || !checkOcc || s.OccludedFrames < SleepAfterFrames)
                {
                    continue;
                }

                switch (s.Category)
                {
                    case VisibilityCategory.Character:
                        occludedRigs++;
                        break;
                    case VisibilityCategory.Light:
                        occludedLights++;
                        break;
                    case VisibilityCategory.Fx:
                        occludedFx++;
                        break;
                    case VisibilityCategory.Prop:
                        occludedProps++;
                        break;
                    case VisibilityCategory.Volumetric:
                        occludedVolumetrics++;
                        break;
                    case VisibilityCategory.Water:
                        occludedWater++;
                        break;
                }
            }

            return new OracleStats(
                _activeCount,
                _highWater,
                occludedRigs,
                occludedLights,
                occludedFx,
                hasFreshHiZ && !IsHiZBypassed,
                _hiZBypassFrames,
                occludedProps,
                occludedVolumetrics,
                occludedWater);
        }
    }

    /// <summary>
    /// Computes per-category VisibilityOracle breakdowns strictly on demand (for Dev Menu / debug server).
    /// Zero per-frame cost when closed.
    /// </summary>
    public static CategoryBreakdown[] GetCategoryBreakdowns()
    {
        lock (Sync)
        {
            int catCount = 7;
            Span<int> total = stackalloc int[catCount];
            Span<int> visNear = stackalloc int[catCount];
            Span<int> visFar = stackalloc int[catCount];
            Span<int> frustum = stackalloc int[catCount];
            Span<int> hiZ = stackalloc int[catCount];

            for (int i = 0; i < _highWater; i++)
            {
                ref readonly SlotEntry s = ref Slots[i];
                if (!s.Active)
                {
                    continue;
                }

                int ci = (int)s.Category;
                if ((uint)ci >= (uint)catCount)
                {
                    continue;
                }

                total[ci]++;
                switch (s.LastTier)
                {
                    case VisibilityTier.VisibleNear:
                        visNear[ci]++;
                        break;
                    case VisibilityTier.VisibleFar:
                        visFar[ci]++;
                        break;
                    case VisibilityTier.FrustumCulled:
                        frustum[ci]++;
                        break;
                    case VisibilityTier.Occluded:
                        hiZ[ci]++;
                        break;
                }
            }

            var result = new CategoryBreakdown[catCount];
            for (int c = 0; c < catCount; c++)
            {
                var cat = (VisibilityCategory)c;
                bool farIsDistanceCulled = cat is VisibilityCategory.Cloth
                    or VisibilityCategory.Fx
                    or VisibilityCategory.Volumetric;
                result[c] = new CategoryBreakdown(
                    cat,
                    total[c],
                    visNear[c],
                    farIsDistanceCulled ? 0 : visFar[c],
                    farIsDistanceCulled ? visFar[c] : 0,
                    frustum[c],
                    hiZ[c]);
            }

            return result;
        }
    }

    /// <summary>
    /// On-demand copy of categorized world AABBs within <paramref name="maxRangeMetres"/> of
    /// <paramref name="referenceEye"/> for Culling tab box filters (visible vs culled vs lights).
    /// </summary>
    public static void CopySlotBoxes(
        System.Collections.Generic.List<SlotVisualBox> destination,
        Vector3 referenceEye,
        float maxRangeMetres)
    {
        destination.Clear();
        float maxRangeSq = maxRangeMetres > 0f ? maxRangeMetres * maxRangeMetres : float.PositiveInfinity;
        lock (Sync)
        {
            for (int i = 0; i < _highWater; i++)
            {
                ref readonly SlotEntry s = ref Slots[i];
                if (!s.Active)
                {
                    continue;
                }

                if (float.IsFinite(maxRangeSq) && referenceEye.DistanceSquaredTo(s.Center) > maxRangeSq)
                {
                    continue;
                }

                destination.Add(new SlotVisualBox(
                    new Aabb(s.Center - s.HalfExtents, s.HalfExtents * 2f),
                    s.Category,
                    s.LastTier));
            }
        }
    }

}
