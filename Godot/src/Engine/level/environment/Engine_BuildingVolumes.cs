using System;
using System.Collections.Generic;
using Godot;

namespace Refii.Level;

/// <summary>
/// VFS/GDB-derived interior building volumes for the active region, keyed by the guest's exact
/// <c>CECBuilding</c> zone ID (<c>placementHash &amp; 0x7FFFFFFFu</c>).
///
/// Replaces per-0.1s guest memory peeks (<c>Fable2Bridge.HeroBuilding</c> / <c>PlayerTwoBuilding</c>)
/// and supplies Fable 3 (whose <c>PlayerBuilding</c> returned null) as well as P4A <c>HostVfsOwned</c>
/// sessions with unified shelter volumes matching <c>Engine_WeatherShelter.TryBox</c>.
/// </summary>
public static class Engine_BuildingVolumes
{
    public readonly record struct Entry(
        uint ZoneId,
        Aabb WorldAabb,
        Transform3D ToUnitBox,
        float Volume);

    private static readonly object Gate = new();
    private static readonly List<Entry> AllEntries = new();
    private static readonly Dictionary<uint, List<int>> IndicesByZone = new();
    private static readonly Dictionary<uint, Transform3D> MergedBoxByZone = new();

    /// <summary>Total registered interior volumes in the active region.</summary>
    public static int Count
    {
        get
        {
            lock (Gate)
            {
                return AllEntries.Count;
            }
        }
    }

    /// <summary>Monotonically incremented whenever volumes are cleared or registered.</summary>
    public static int Version { get; private set; }

    /// <summary>Captures registered interior volumes so a parked region can restore them on remount.</summary>
    public static Entry[] Snapshot()
    {
        lock (Gate)
        {
            return AllEntries.Count == 0 ? Array.Empty<Entry>() : AllEntries.ToArray();
        }
    }

    /// <summary>Restores previously snapshotted interior volumes when a parked region remounts.</summary>
    public static void Restore(Entry[]? entries)
    {
        lock (Gate)
        {
            AllEntries.Clear();
            IndicesByZone.Clear();
            MergedBoxByZone.Clear();

            if (entries is { Length: > 0 })
            {
                for (int i = 0; i < entries.Length; i++)
                {
                    Entry e = entries[i];
                    AllEntries.Add(e);
                    if (!IndicesByZone.TryGetValue(e.ZoneId, out List<int>? list))
                    {
                        list = new List<int>(2);
                        IndicesByZone[e.ZoneId] = list;
                    }
                    list.Add(i);
                }
            }

            ++Version;
        }
    }

    /// <summary>Clears all static building volumes on region build or teardown.</summary>
    public static void Clear()
    {
        lock (Gate)
        {
            if (AllEntries.Count == 0 && IndicesByZone.Count == 0)
            {
                return;
            }
            AllEntries.Clear();
            IndicesByZone.Clear();
            MergedBoxByZone.Clear();
            ++Version;
        }
    }

    /// <summary>
    /// Registers an interior model box (in `.mdl` file coordinates) placed at
    /// <paramref name="worldTransformGodot"/> (global Godot space, including region X-mirror).
    /// </summary>
    public static void Register(
        uint placementHash,
        Transform3D worldTransformGodot,
        Vector3 fileMin,
        Vector3 fileMax)
    {
        uint zoneId = placementHash & 0x7FFFFFFFu;
        if (zoneId == 0u)
        {
            return;
        }

        Vector3 fMin = new(
            MathF.Min(fileMin.X, fileMax.X),
            MathF.Min(fileMin.Y, fileMax.Y),
            MathF.Min(fileMin.Z, fileMax.Z));
        Vector3 fMax = new(
            MathF.Max(fileMin.X, fileMax.X),
            MathF.Max(fileMin.Y, fileMax.Y),
            MathF.Max(fileMin.Z, fileMax.Z));

        // FileToModel(file) = (file.X, file.Z, -file.Y), matching Engine_ClassicRoofs.
        Vector3 localCenter = FileToModel((fMin + fMax) * 0.5f);
        Vector3 localHalf = new(
            (fMax.X - fMin.X) * 0.5f,
            (fMax.Z - fMin.Z) * 0.5f,
            (fMax.Y - fMin.Y) * 0.5f);

        if (!IsFinite(localCenter) || !IsFinite(localHalf) ||
            localHalf.X <= 1e-3f || localHalf.Y <= 1e-3f || localHalf.Z <= 1e-3f)
        {
            return;
        }

        var localBox = new Transform3D(Basis.FromScale(localHalf), localCenter);
        Transform3D unitToWorld = worldTransformGodot * localBox;
        float det = unitToWorld.Basis.Determinant();
        if (!float.IsFinite(det) || MathF.Abs(det) <= 1e-7f)
        {
            return;
        }
        Transform3D toUnitBox = unitToWorld.AffineInverse();

        Vector3 wMin = new(float.MaxValue, float.MaxValue, float.MaxValue);
        Vector3 wMax = new(float.MinValue, float.MinValue, float.MinValue);
        for (int k = 0; k < 8; k++)
        {
            Vector3 unitCorner = new(
                (k & 1) != 0 ? 1f : -1f,
                (k & 2) != 0 ? 1f : -1f,
                (k & 4) != 0 ? 1f : -1f);
            Vector3 w = unitToWorld * unitCorner;
            wMin = wMin.Min(w);
            wMax = wMax.Max(w);
        }

        Aabb worldAabb = new(wMin, wMax - wMin);
        float volume = localHalf.X * localHalf.Y * localHalf.Z * 8f;

        lock (Gate)
        {
            int idx = AllEntries.Count;
            AllEntries.Add(new Entry(zoneId, worldAabb, toUnitBox, volume));
            if (!IndicesByZone.TryGetValue(zoneId, out List<int>? list))
            {
                list = new List<int>(2);
                IndicesByZone[zoneId] = list;
            }
            list.Add(idx);
            MergedBoxByZone.Remove(zoneId);
            ++Version;
        }
    }

    /// <summary>
    /// Finds the tightest interior volume containing <paramref name="worldPosGodot"/> (Godot world space).
    /// </summary>
    public static bool TryFindContaining(Vector3 worldPosGodot, out uint zoneId, out Transform3D toUnitBox)
    {
        zoneId = 0u;
        toUnitBox = Transform3D.Identity;
        if (!IsFinite(worldPosGodot))
        {
            return false;
        }

        lock (Gate)
        {
            float bestVolume = float.MaxValue;
            bool found = false;
            for (int i = 0; i < AllEntries.Count; i++)
            {
                Entry entry = AllEntries[i];
                if (!entry.WorldAabb.HasPoint(worldPosGodot))
                {
                    continue;
                }

                Vector3 u = entry.ToUnitBox * worldPosGodot;
                if (MathF.Abs(u.X) <= 1f && MathF.Abs(u.Y) <= 1f && MathF.Abs(u.Z) <= 1f &&
                    entry.Volume < bestVolume)
                {
                    bestVolume = entry.Volume;
                    zoneId = entry.ZoneId;
                    toUnitBox = entry.ToUnitBox;
                    found = true;
                }
            }

            return found;
        }
    }

    /// <summary>
    /// Returns the unit-box shelter transform for <paramref name="zoneId"/> (merged AABB unit box when
    /// a building has multiple interior boxes).
    /// </summary>
    public static bool TryGetBox(uint zoneId, out Transform3D toUnitBox)
    {
        toUnitBox = Transform3D.Identity;
        if (zoneId == 0u)
        {
            return false;
        }

        lock (Gate)
        {
            if (MergedBoxByZone.TryGetValue(zoneId, out Transform3D cached))
            {
                toUnitBox = cached;
                return true;
            }

            if (!IndicesByZone.TryGetValue(zoneId, out List<int>? list) || list.Count == 0)
            {
                return false;
            }

            if (list.Count == 1)
            {
                toUnitBox = AllEntries[list[0]].ToUnitBox;
                MergedBoxByZone[zoneId] = toUnitBox;
                return true;
            }

            Aabb merged = AllEntries[list[0]].WorldAabb;
            for (int i = 1; i < list.Count; i++)
            {
                merged = merged.Merge(AllEntries[list[i]].WorldAabb);
            }

            Vector3 half = merged.Size * 0.5f;
            if (half.X <= 1e-3f || half.Y <= 1e-3f || half.Z <= 1e-3f)
            {
                toUnitBox = AllEntries[list[0]].ToUnitBox;
                MergedBoxByZone[zoneId] = toUnitBox;
                return true;
            }

            var box = new Transform3D(Basis.FromScale(half), merged.GetCenter());
            toUnitBox = box.AffineInverse();
            MergedBoxByZone[zoneId] = toUnitBox;
            return true;
        }
    }

    private static Vector3 FileToModel(Vector3 file) => new(file.X, file.Z, -file.Y);

    private static bool IsFinite(Vector3 v) =>
        float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}
