using System;
using System.Collections.Generic;
using Godot;
using Refii.Core;
using Refii.Host;
using Refii.Level;

namespace Refii.Entities;

/// <summary>
/// P4A static world ownership registry (DRY across Fable 2 and Fable 3): owns stationary
/// VFS-built region placements (<c>.save</c> / <c>.gdb</c>) and applies sparse C++
/// <see cref="HostBridge.StaticWorldEvent"/> deltas directly to VFS single meshes, MultiMesh
/// batch slots, highlights, and Embree occluder layers.
/// </summary>
public static class Engine_StaticWorldRegistry
{
    public enum RegionOwnershipMode : byte
    {
        /// <summary>Legacy fallback where guest still drives static twins.</summary>
        GuestLegacy = 0,

        /// <summary>Both guest and VFS track placements while validating parity.</summary>
        HybridShadowed = 1,

        /// <summary>P4A active: VFS owns stationary static props; entity batches are retired.</summary>
        HostVfsOwned = 2,
    }

    public readonly record struct StaticPropHandle(
        Node3D? Node,
        int MultiMeshSlot,
        uint LayerHash,
        Transform3D Standing,
        bool HiddenByGuest,
        bool BecameDynamic);

    public readonly record struct Stats(
        string LevelName,
        RegionOwnershipMode Mode,
        int TrackedRecords,
        int DynamicPromotions,
        int HiddenByGuest,
        int HiddenByLayer = 0,
        int HiddenByAppearance = 0,
        long EventsApplied = 0);

    private static readonly Dictionary<uint, List<StaticPropHandle>> HandlesByRecord = new();
    private static readonly Dictionary<uint, uint> LayerOfRecord = new();
    private static readonly Dictionary<uint, List<uint>> RecordsByLayer = new();
    private static readonly HashSet<uint> AlwaysOnLayers = new();

    private static readonly HashSet<uint> HiddenByLayerSet = new();
    private static readonly HashSet<uint> HiddenAsDestroyedSet = new();
    private static readonly HashSet<uint> HiddenByAppearanceSet = new();
    private static readonly HashSet<uint> PromotedDynamicSet = new();
    private static readonly HashSet<uint> CurrentlyHiddenSet = new();
    private static readonly Dictionary<uint, uint> ActiveHighlights = new();
    private static readonly Dictionary<uint, float> ActiveScales = new();

    private static string _levelName = string.Empty;
    private static int _dynamicPromotions;
    private static int _hiddenByGuest;
    private static long _eventsApplied;

    /// <summary>Current static ownership mode (P4A active by default).</summary>
    public static RegionOwnershipMode Mode { get; set; } = RegionOwnershipMode.HostVfsOwned;

    /// <summary>True once P4A owns static props on the host, retiring entity batches.</summary>
    public static bool ShouldRetireEntityBatches => Mode == RegionOwnershipMode.HostVfsOwned;

    public static void BeginRegion(string levelName, RegionOwnershipMode? mode = null)
    {
        Clear(clearNativeState: false);
        _levelName = levelName ?? string.Empty;
        if (mode.HasValue)
        {
            Mode = mode.Value;
        }
    }

    /// <summary>
    /// Indexes a mounted region's VFS <c>.save</c> placements (<c>Props</c> container only —
    /// creatures in <c>Engine_LevelEntities</c> remain dynamic) and publishes all owned record
    /// hashes to native <c>StaticWorldState</c>.
    /// </summary>
    public static void MountRegion(string levelName, Node3D region)
    {
        BeginRegion(levelName, RegionOwnershipMode.HostVfsOwned);
        if (region is null || !GodotObject.IsInstanceValid(region))
        {
            return;
        }

        if (region.GetNodeOrNull<Node3D>(Engine_LevelProps.NodeName) is not { } props)
        {
            PublishStaticRecordsToHost();
            return;
        }

        if (props.HasMeta(Engine_LevelProps.LayerRecordsMeta) &&
            props.HasMeta(Engine_LevelProps.LayerKeysMeta))
        {
            long[] records = props.GetMeta(Engine_LevelProps.LayerRecordsMeta).AsInt64Array();
            long[] keys = props.GetMeta(Engine_LevelProps.LayerKeysMeta).AsInt64Array();
            for (int i = 0; i < records.Length && i < keys.Length; i++)
            {
                if (records[i] != 0L && keys[i] != 0L)
                {
                    LayerOfRecord[(uint)records[i]] = (uint)keys[i];
                }
            }
        }

        if (props.HasMeta(Engine_LevelProps.AlwaysOnLayersMeta))
        {
            foreach (long key in props.GetMeta(Engine_LevelProps.AlwaysOnLayersMeta).AsInt64Array())
            {
                if (key != 0L)
                {
                    AlwaysOnLayers.Add((uint)key);
                }
            }
        }

        foreach (Node child in props.GetChildren())
        {
            if (child is MultiMeshInstance3D batched && batched.Multimesh is { } mesh)
            {
                long[]? records = batched.HasMeta(Engine_PropStreamer.RecordsMeta)
                    ? batched.GetMeta(Engine_PropStreamer.RecordsMeta).AsInt64Array()
                    : null;
                if (records is null || records.Length == 0)
                {
                    continue;
                }

                Transform3D[]? stated = Engine_PropShadow.StatedTransforms(mesh);
                RegisterStaticBatch(
                    batched,
                    records,
                    hash => LayerOfRecord.GetValueOrDefault(hash),
                    stated);
                continue;
            }

            if (child is MeshInstance3D single && single.HasMeta(Engine_PropStreamer.RecordMeta))
            {
                long rawRecord = single.GetMeta(Engine_PropStreamer.RecordMeta).AsInt64();
                if (rawRecord > 0L)
                {
                    uint hash = (uint)rawRecord;
                    RegisterStaticSingle(hash, single, LayerOfRecord.GetValueOrDefault(hash), single.Transform);
                }
            }
        }

        PublishStaticRecordsToHost();
        Refii.Level.Engine_LevelFx.MountRegion(region);
    }

    public static void PublishStaticRecordsToHost()
    {
        if (Engine_AppRoot.IsTestHost)
        {
            return;
        }

        if (Mode != RegionOwnershipMode.HostVfsOwned || HandlesByRecord.Count == 0)
        {
            HostBridge.SetStaticOwnedRecords(Array.Empty<uint>());
            return;
        }

        var keys = new uint[HandlesByRecord.Count];
        HandlesByRecord.Keys.CopyTo(keys, 0);
        HostBridge.SetStaticOwnedRecords(keys);
    }

    public static void RegisterAlwaysOnLayer(uint layerHash)
    {
        if (layerHash != 0u)
        {
            AlwaysOnLayers.Add(layerHash);
        }
    }

    public static void RegisterStaticSingle(
        uint recordHash,
        Node3D? node,
        uint layerHash = 0u,
        Transform3D? standing = null)
    {
        if (recordHash == 0u)
        {
            return;
        }

        Transform3D xform = standing ?? (node is not null && GodotObject.IsInstanceValid(node)
            ? node.Transform
            : Transform3D.Identity);
        AddHandle(recordHash, new StaticPropHandle(node, MultiMeshSlot: -1, layerHash, xform, false, false), layerHash);
    }

    public static void RegisterStaticBatch(
        Node3D? batchNode,
        long[]? recordHashes,
        Func<uint, uint>? layerLookup = null,
        Transform3D[]? standingTransforms = null)
    {
        if (recordHashes is null)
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
            uint layer = layerLookup is not null
                ? layerLookup(hash)
                : LayerOfRecord.GetValueOrDefault(hash);
            Transform3D xform = standingTransforms is not null && (uint)i < (uint)standingTransforms.Length
                ? standingTransforms[i]
                : Transform3D.Identity;
            AddHandle(hash, new StaticPropHandle(batchNode, MultiMeshSlot: i, layer, xform, false, false), layer);
        }
    }

    public static bool IsOwnedByStaticWorld(uint recordHash) =>
        recordHash != 0u && HandlesByRecord.ContainsKey(recordHash) && !PromotedDynamicSet.Contains(recordHash);

    public static bool IsRecordHidden(uint recordHash) =>
        recordHash != 0u && CurrentlyHiddenSet.Contains(recordHash);

    public static uint GetActiveHighlight(uint recordHash) =>
        recordHash != 0u && ActiveHighlights.TryGetValue(recordHash, out uint word) ? word : 0x000000FFu;

    public static bool TryGetHandle(uint recordHash, out StaticPropHandle handle)
    {
        if (HandlesByRecord.TryGetValue(recordHash, out List<StaticPropHandle>? list) && list.Count > 0)
        {
            handle = list[0];
            return true;
        }

        handle = default;
        return false;
    }

    public static bool TryGetHandles(uint recordHash, out IReadOnlyList<StaticPropHandle> handles)
    {
        if (HandlesByRecord.TryGetValue(recordHash, out List<StaticPropHandle>? list))
        {
            handles = list;
            return true;
        }

        handles = Array.Empty<StaticPropHandle>();
        return false;
    }

    /// <summary>Applies all queued sparse lifecycle events drained from C++ <c>StaticWorldState</c>.</summary>
    public static int ApplyEvents(ReadOnlySpan<HostBridge.StaticWorldEvent> events)
    {
        int applied = 0;
        for (int i = 0; i < events.Length; i++)
        {
            ref readonly HostBridge.StaticWorldEvent ev = ref events[i];
            switch ((HostBridge.StaticWorldEventKind)ev.Kind)
            {
                case HostBridge.StaticWorldEventKind.LayerStateChanged:
                    NotifyLayerStateChanged(ev.Param0, ev.Flags != 0);
                    applied++;
                    break;

                case HostBridge.StaticWorldEventKind.DeadEntityChanged:
                {
                    uint rec = ResolveRecordHash(ev.RecordHash, ev.RecordUid);
                    if (rec != 0u)
                    {
                        if (ev.Flags != 0)
                        {
                            NotifyDeadEntityAdded(rec);
                        }
                        else
                        {
                            NotifyDeadEntityRestored(rec);
                        }
                        applied++;
                    }
                    break;
                }

                case HostBridge.StaticWorldEventKind.EntityBecameDynamic:
                {
                    uint rec = ResolveRecordHash(ev.RecordHash, ev.RecordUid);
                    if (rec != 0u)
                    {
                        NotifyEntityBecameDynamic(rec);
                        applied++;
                    }
                    break;
                }

                case HostBridge.StaticWorldEventKind.StaticAppearanceChanged:
                {
                    uint rec = ResolveRecordHash(ev.RecordHash, ev.RecordUid);
                    if (rec != 0u)
                    {
                        ApplyStaticAppearance(rec, ev.Flags, ev.Param0, ev.Param1, ev.Param2);
                        applied++;
                    }
                    break;
                }
            }
        }

        _eventsApplied += applied;
        return applied;
    }

    /// <summary>Sparse P4A callback when a quest or combat event destroys/removes a <c>.save</c> record.</summary>
    public static bool NotifyDeadEntityAdded(uint recordHash)
    {
        if (recordHash == 0u || !HandlesByRecord.ContainsKey(recordHash))
        {
            return false;
        }

        if (HiddenAsDestroyedSet.Add(recordHash))
        {
            _hiddenByGuest++;
            UpdateHandleFlags(recordHash, hiddenByGuest: true, becameDynamic: null);
            SyncRecordVisibility(recordHash);
        }

        return true;
    }

    /// <summary>Sparse P4A callback when a layer reset restores a previously destroyed <c>.save</c> record.</summary>
    public static bool NotifyDeadEntityRestored(uint recordHash)
    {
        if (recordHash == 0u || !HandlesByRecord.ContainsKey(recordHash))
        {
            return false;
        }

        if (HiddenAsDestroyedSet.Remove(recordHash))
        {
            if (_hiddenByGuest > 0)
            {
                _hiddenByGuest--;
            }
            UpdateHandleFlags(recordHash, hiddenByGuest: false, becameDynamic: null);
            SyncRecordVisibility(recordHash);
        }

        return true;
    }

    /// <summary>Sparse P4A callback when a stationary prop turns physics/interactive and leaves static VFS ownership.</summary>
    public static bool NotifyEntityBecameDynamic(uint recordHash)
    {
        if (recordHash == 0u || !HandlesByRecord.ContainsKey(recordHash))
        {
            return false;
        }

        if (PromotedDynamicSet.Add(recordHash))
        {
            _dynamicPromotions++;
            UpdateHandleFlags(recordHash, hiddenByGuest: null, becameDynamic: true);
            ApplyHighlightToRecord(recordHash, highlighted: false, 0x000000FFu);
            SyncRecordVisibility(recordHash);
        }

        return true;
    }

    /// <summary>Applies layer activation changes to tracked VFS static props.</summary>
    public static void NotifyLayerStateChanged(uint layerHash, bool active)
    {
        if (layerHash == 0u || AlwaysOnLayers.Contains(layerHash))
        {
            return;
        }

        if (!RecordsByLayer.TryGetValue(layerHash, out List<uint>? recs))
        {
            return;
        }

        for (int i = 0; i < recs.Count; i++)
        {
            uint rec = recs[i];
            if (active)
            {
                HiddenByLayerSet.Remove(rec);
            }
            else
            {
                HiddenByLayerSet.Add(rec);
            }
            SyncRecordVisibility(rec);
        }
    }

    public static Stats GetStats() =>
        new(
            _levelName,
            Mode,
            HandlesByRecord.Count,
            _dynamicPromotions,
            _hiddenByGuest,
            HiddenByLayerSet.Count,
            HiddenByAppearanceSet.Count,
            _eventsApplied);

    public static void Clear() => Clear(clearNativeState: true);

    private static void Clear(bool clearNativeState)
    {
        HandlesByRecord.Clear();
        LayerOfRecord.Clear();
        RecordsByLayer.Clear();
        AlwaysOnLayers.Clear();
        HiddenByLayerSet.Clear();
        HiddenAsDestroyedSet.Clear();
        HiddenByAppearanceSet.Clear();
        PromotedDynamicSet.Clear();
        CurrentlyHiddenSet.Clear();
        ActiveHighlights.Clear();
        ActiveScales.Clear();
        _levelName = string.Empty;
        _dynamicPromotions = 0;
        _hiddenByGuest = 0;
        _eventsApplied = 0;
        if (clearNativeState && !Engine_AppRoot.IsTestHost)
        {
            HostBridge.ClearStaticWorldState();
        }
        Refii.Level.Engine_LevelFx.ClearLevelFx();
    }

    private static uint ResolveRecordHash(uint explicitHash, ulong recordUid) =>
        explicitHash != 0u
            ? explicitHash
            : (recordUid != 0ul && recordUid <= uint.MaxValue ? (uint)recordUid : 0u);

    private static void AddHandle(uint recordHash, StaticPropHandle handle, uint layerHash)
    {
        if (!HandlesByRecord.TryGetValue(recordHash, out List<StaticPropHandle>? list))
        {
            list = new List<StaticPropHandle>(1);
            HandlesByRecord[recordHash] = list;
        }

        list.Add(handle);
        if (layerHash != 0u)
        {
            LayerOfRecord[recordHash] = layerHash;
            if (!RecordsByLayer.TryGetValue(layerHash, out List<uint>? layerList))
            {
                layerList = new List<uint>();
                RecordsByLayer[layerHash] = layerList;
            }
            if (!layerList.Contains(recordHash))
            {
                layerList.Add(recordHash);
            }
        }
    }

    private static void UpdateHandleFlags(uint recordHash, bool? hiddenByGuest, bool? becameDynamic)
    {
        if (!HandlesByRecord.TryGetValue(recordHash, out List<StaticPropHandle>? list))
        {
            return;
        }

        for (int i = 0; i < list.Count; i++)
        {
            StaticPropHandle cur = list[i];
            list[i] = cur with
            {
                HiddenByGuest = hiddenByGuest ?? cur.HiddenByGuest,
                BecameDynamic = becameDynamic ?? cur.BecameDynamic,
            };
        }
    }

    private static void ApplyStaticAppearance(
        uint recordHash, byte appearanceFlags, uint highlightRgba, uint alphaBits, uint scaleBits)
    {
        if (!HandlesByRecord.ContainsKey(recordHash))
        {
            return;
        }

        bool drawable = (appearanceFlags & HostBridge.EntityAppearance.DrawableFlag) != 0u;
        float alpha = BitConverter.Int32BitsToSingle(unchecked((int)alphaBits));
        float scale = BitConverter.Int32BitsToSingle(unchecked((int)scaleBits));
        bool visibleByAppearance = drawable && float.IsFinite(alpha) && alpha > 1e-4f;

        if (visibleByAppearance)
        {
            HiddenByAppearanceSet.Remove(recordHash);
        }
        else
        {
            HiddenByAppearanceSet.Add(recordHash);
        }

        if (float.IsFinite(scale) && scale > 0f && Math.Abs(scale - 1f) > 1e-4f)
        {
            ActiveScales[recordHash] = scale;
        }
        else
        {
            ActiveScales.Remove(recordHash);
        }

        SyncRecordVisibility(recordHash);
        if (!CurrentlyHiddenSet.Contains(recordHash))
        {
            ApplyScaleToRecord(recordHash);
        }

        bool lit = !CurrentlyHiddenSet.Contains(recordHash) && highlightRgba != 0u && highlightRgba != 0x000000FFu;
        ApplyHighlightToRecord(recordHash, lit, highlightRgba);
    }

    private static void ApplyHighlightToRecord(uint recordHash, bool highlighted, uint highlightWord)
    {
        if (highlighted)
        {
            ActiveHighlights[recordHash] = highlightWord;
        }
        else
        {
            ActiveHighlights.Remove(recordHash);
        }

        if (!HandlesByRecord.TryGetValue(recordHash, out List<StaticPropHandle>? list))
        {
            return;
        }

        Color colour = UnpackHighlightColor(highlightWord);
        for (int i = 0; i < list.Count; i++)
        {
            StaticPropHandle h = list[i];
            if (h.MultiMeshSlot >= 0 || h.Node is null || !GodotObject.IsInstanceValid(h.Node))
            {
                continue;
            }

            Engine_EntityHighlight.Apply(h.Node, highlighted, colour, highlightWord);
        }
    }

    private static Color UnpackHighlightColor(uint highlight) =>
        Color.Color8((byte)(highlight >> 8), (byte)(highlight >> 16), (byte)(highlight >> 24), (byte)highlight);

    private static void ApplyScaleToRecord(uint recordHash)
    {
        if (!HandlesByRecord.TryGetValue(recordHash, out List<StaticPropHandle>? list))
        {
            return;
        }

        float scale = ActiveScales.GetValueOrDefault(recordHash, 1f);
        Vector3 scaleVec = new(scale, scale, scale);
        for (int i = 0; i < list.Count; i++)
        {
            StaticPropHandle h = list[i];
            if (h.Node is null || !GodotObject.IsInstanceValid(h.Node))
            {
                continue;
            }

            Transform3D target = Math.Abs(scale - 1f) <= 1e-4f
                ? h.Standing
                : new Transform3D(h.Standing.Basis.Scaled(scaleVec), h.Standing.Origin);
            if (h.MultiMeshSlot < 0)
            {
                if (!h.Node.Transform.IsEqualApprox(target))
                {
                    h.Node.Transform = target;
                }
            }
            else if (h.Node is MultiMeshInstance3D batched && batched.Multimesh is { } mesh &&
                h.MultiMeshSlot < mesh.InstanceCount)
            {
                Engine_InstanceUpdates.Note(Engine_InstanceUpdates.Source.TwinDriven);
                Engine_PropShadow.SetInstanceTransform(mesh, h.MultiMeshSlot, target);
                Engine_LevelProps.CoverInstance(mesh, target);
            }
        }
    }

    private static void SyncRecordVisibility(uint recordHash)
    {
        bool shouldHide = PromotedDynamicSet.Contains(recordHash) ||
            HiddenByLayerSet.Contains(recordHash) ||
            HiddenAsDestroyedSet.Contains(recordHash) ||
            HiddenByAppearanceSet.Contains(recordHash);

        bool changed = shouldHide
            ? CurrentlyHiddenSet.Add(recordHash)
            : CurrentlyHiddenSet.Remove(recordHash);
        if (!changed)
        {
            return;
        }
        Refii.Level.Engine_LevelFx.SyncRecordVisibility(recordHash, shouldHide);
        if (!HandlesByRecord.TryGetValue(recordHash, out List<StaticPropHandle>? list))
        {
            return;
        }

        float scale = ActiveScales.GetValueOrDefault(recordHash, 1f);
        Vector3 scaleVec = new(scale, scale, scale);
        for (int i = 0; i < list.Count; i++)
        {
            StaticPropHandle h = list[i];
            if (h.Node is null || !GodotObject.IsInstanceValid(h.Node))
            {
                continue;
            }

            if (h.MultiMeshSlot < 0)
            {
                ulong id = h.Node.GetInstanceId();
                bool allowShow = !shouldHide &&
                    !Refii.Level.Engine_StaticHiZCuller.IsHiddenByHiZ(id) &&
                    !Refii.Core.Engine_CullingAudit.IsNodeFrozenHidden(id);
                h.Node.Visible = allowShow;
                if (allowShow && h.Node is MeshInstance3D single &&
                    single.GetParent() is Engine_PropStreamer streamer)
                {
                    streamer.EnsureStreamed(single);
                }
                continue;
            }

            if (h.Node is MultiMeshInstance3D batched && batched.Multimesh is { } mesh &&
                h.MultiMeshSlot < mesh.InstanceCount)
            {
                Engine_InstanceUpdates.Note(Engine_InstanceUpdates.Source.TwinDriven);
                if (shouldHide)
                {
                    Engine_PropShadow.SetInstanceTransform(
                        mesh,
                        h.MultiMeshSlot,
                        new Transform3D(new Basis(Vector3.Zero, Vector3.Zero, Vector3.Zero), h.Standing.Origin));
                }
                else
                {
                    Transform3D restored = Math.Abs(scale - 1f) <= 1e-4f
                        ? h.Standing
                        : new Transform3D(h.Standing.Basis.Scaled(scaleVec), h.Standing.Origin);
                    Engine_PropShadow.SetInstanceTransform(mesh, h.MultiMeshSlot, restored);
                    Engine_LevelProps.CoverInstance(mesh, restored);
                }
            }
        }
    }
}
