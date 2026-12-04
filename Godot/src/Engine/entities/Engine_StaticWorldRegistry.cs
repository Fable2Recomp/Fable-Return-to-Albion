using System;
using System.Collections.Generic;
using Godot;

namespace Refii.Entities;

/// <summary>
/// P4A static world ownership framework (DRY across Fable 2 and Fable 3): tracks VFS-built static
/// region placements (<c>.save</c> / <c>.gdb</c>) and guest lifecycle transitions so
/// <see cref="Engine_EntityBatches"/> can retire cleanly once Host Bridge P4A transfers static
/// prop ownership out of <c>GameEntities</c>.
/// </summary>
public static class Engine_StaticWorldRegistry
{
    public enum RegionOwnershipMode : byte
    {
        /// <summary>Guest still spawns entities that replace/hide VFS twins via <see cref="Engine_EntityBatches"/>.</summary>
        GuestLegacy = 0,

        /// <summary>Both guest and VFS track placements while validating parity.</summary>
        HybridShadowed = 1,

        /// <summary>P4A active: VFS owns stationary static props; <see cref="Engine_EntityBatches"/> retires.</summary>
        HostVfsOwned = 2,
    }

    public readonly record struct StaticPropHandle(
        Node3D? Node,
        int MultiMeshSlot,
        uint LayerHash,
        bool HiddenByGuest,
        bool BecameDynamic);

    public readonly record struct Stats(
        string LevelName,
        RegionOwnershipMode Mode,
        int TrackedRecords,
        int DynamicPromotions,
        int HiddenByGuest);

    private static readonly Dictionary<uint, StaticPropHandle> Handles = new();
    private static string _levelName = string.Empty;
    private static int _dynamicPromotions;
    private static int _hiddenByGuest;

    /// <summary>
    /// Current static ownership mode. Defaults to <see cref="RegionOwnershipMode.GuestLegacy"/>
    /// until P4A switches static `.save` props over to VFS ownership.
    /// </summary>
    public static RegionOwnershipMode Mode { get; set; } = RegionOwnershipMode.GuestLegacy;

    /// <summary>
    /// True once P4A owns static props on the host, retiring <see cref="Engine_EntityBatches"/>.
    /// </summary>
    public static bool ShouldRetireEntityBatches => Mode == RegionOwnershipMode.HostVfsOwned;

    public static void BeginRegion(string levelName, RegionOwnershipMode? mode = null)
    {
        Clear();
        _levelName = levelName ?? string.Empty;
        if (mode.HasValue)
        {
            Mode = mode.Value;
        }
    }

    public static void RegisterStaticSingle(uint recordHash, Node3D? node, uint layerHash = 0u)
    {
        if (recordHash == 0u)
        {
            return;
        }

        Handles[recordHash] = new StaticPropHandle(node, MultiMeshSlot: -1, layerHash, false, false);
    }

    public static void RegisterStaticBatch(
        Node3D batchNode,
        long[]? recordHashes,
        Func<uint, uint>? layerLookup = null)
    {
        if (batchNode is null || recordHashes is null)
        {
            return;
        }

        for (int i = 0; i < recordHashes.Length; i++)
        {
            long raw = recordHashes[i];
            if (raw <= 0L)
            {
                continue;
            }

            uint hash = (uint)raw;
            uint layer = layerLookup is not null ? layerLookup(hash) : 0u;
            Handles[hash] = new StaticPropHandle(batchNode, MultiMeshSlot: i, layer, false, false);
        }
    }

    public static bool IsOwnedByStaticWorld(uint recordHash) =>
        recordHash != 0u && Handles.TryGetValue(recordHash, out StaticPropHandle handle) && !handle.BecameDynamic;

    public static bool TryGetHandle(uint recordHash, out StaticPropHandle handle) =>
        Handles.TryGetValue(recordHash, out handle);

    /// <summary>Sparse P4A callback when a quest or combat event destroys/removes a `.save` record.</summary>
    public static bool NotifyDeadEntityAdded(uint recordHash)
    {
        if (recordHash == 0u || !Handles.TryGetValue(recordHash, out StaticPropHandle handle))
        {
            return false;
        }

        if (!handle.HiddenByGuest)
        {
            _hiddenByGuest++;
            Handles[recordHash] = handle with { HiddenByGuest = true };
        }

        return true;
    }

    /// <summary>Sparse P4A callback when a stationary prop turns physics/interactive and leaves static VFS ownership.</summary>
    public static bool NotifyEntityBecameDynamic(uint recordHash)
    {
        if (recordHash == 0u || !Handles.TryGetValue(recordHash, out StaticPropHandle handle))
        {
            return false;
        }

        if (!handle.BecameDynamic)
        {
            _dynamicPromotions++;
            Handles[recordHash] = handle with { BecameDynamic = true };
        }

        return true;
    }

    /// <summary>Forwards layer activation changes cleanly to both VFS props and isolated Embree occluder chunks.</summary>
    public static void NotifyLayerStateChanged(uint layerHash, bool active)
    {
        if (layerHash == 0u)
        {
            return;
        }

        Refii.Level.Engine_BuildingOccluders.SetLayerOccluderActive(layerHash, active);
    }

    public static Stats GetStats() =>
        new(_levelName, Mode, Handles.Count, _dynamicPromotions, _hiddenByGuest);

    public static void Clear()
    {
        Handles.Clear();
        _levelName = string.Empty;
        _dynamicPromotions = 0;
        _hiddenByGuest = 0;
    }
}
