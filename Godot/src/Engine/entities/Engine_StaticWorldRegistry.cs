using System;
using System.Collections.Generic;
using Godot;
using Refii.Core;
using Refii.Host;
using Refii.Level;
using Refii.Lighting;
using Refii.Models;

namespace Refii.Entities;

/// <summary>
/// P4 static world ownership registry (DRY across Fable 2 and Fable 3): sole owner of mounted
/// VFS region placements (<c>.save</c> / <c>.gdb</c>), applying sparse C++
/// <see cref="HostBridge.StaticWorldEvent"/> deltas directly to single meshes, MultiMesh batch
/// slots (with pooled standalone swap for highlights/smooth appearance), Embree/layer visibility,
/// zone resolution, and record-less spatial dedup (<c>HideAtPlaces</c>).
/// </summary>
public static class Engine_StaticWorldRegistry
{
    public readonly record struct StaticPropHandle(
        Node3D? Node,
        int MultiMeshSlot,
        uint LayerHash,
        Transform3D Standing,
        bool HiddenByGuest,
        bool BecameDynamic,
        float StandingScale = 1f,
        bool HasGuestPositionOverride = false);

    private readonly record struct RecordlessPlacement(
        Node3D Node,
        int MultiMeshSlot,
        Transform3D Standing);

    private readonly record struct MultiMeshProxyKey(
        uint RecordHash,
        ulong BatchInstanceId,
        int MultiMeshSlot);

    public readonly record struct Stats(
        string LevelName,
        int TrackedRecords,
        int DynamicPromotions,
        int HiddenByGuest,
        int HiddenByLayer = 0,
        int HiddenByAppearance = 0,
        long EventsApplied = 0,
        int HiddenByPlace = 0);

    private const int MaxPooledStandaloneProxies = 32;

    private static readonly Dictionary<uint, List<StaticPropHandle>> HandlesByRecord = new();
    private static readonly Dictionary<ulong, List<uint>> RecordsByMultiMeshId = new();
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
    private static readonly Dictionary<uint, HostBridge.EntityAppearance> ActiveAppearances = new();

    // MultiMesh pooled standalone swap state (active while highlighted or non-default smooth look).
    private static readonly Dictionary<MultiMeshProxyKey, MeshInstance3D> ActiveStandaloneProxies = new();
    private static readonly Stack<MeshInstance3D> StandaloneProxyPool = new();

    // Lightweight record-less dedup (companion props / engine_level placements with no .save record).
    private static readonly Dictionary<string, List<RecordlessPlacement>> RecordlessByModel = new();
    private static readonly HashSet<(ulong NodeId, int MultiMeshSlot)> RecordlessHiddenSlots = new();
    private static readonly HashSet<ulong> RecordlessHiddenSingleIds = new();

    // Overflow snapshot resync bookkeeping.
    private static readonly HashSet<uint> ResyncOldRecords = new();
    private static readonly HashSet<uint> ResyncTouchedRecords = new();
    private static bool _inResync;

    private static StringName? _modelPathMeta;
    private static StringName ModelPathMeta =>
        _modelPathMeta ??= new StringName(Engine_PropStreamer.ModelPathMeta);

    private static string _levelName = string.Empty;
    private static int _dynamicPromotions;
    private static int _hiddenByGuest;
    private static long _eventsApplied;

    /// <summary>True once initial native P4 static-world events have been drained/applied for this region.</summary>
    public static bool HasDrainedInitialEvents { get; private set; }

    /// <summary>Count of record-less static placements hidden by <see cref="HideAtPlaces"/>.</summary>
    public static int HiddenByPlace => RecordlessHiddenSlots.Count;

    /// <summary>Monotonically incremented whenever static record or recordless single visibility changes.</summary>
    public static int HiddenGeneration { get; private set; }

    /// <summary>Marks initial static-world event draining complete (used when no native bridge or empty level).</summary>
    public static void MarkInitialEventsDrained() => HasDrainedInitialEvents = true;

    public static void BeginRegion(string levelName)
    {
        Clear(clearNativeState: false);
        _levelName = levelName ?? string.Empty;
    }

    /// <summary>
    /// Indexes a mounted region's VFS <c>.save</c> placements (<c>Props</c> container only —
    /// creatures in <c>Engine_LevelEntities</c> remain dynamic) and record-less spatial placements
    /// on the main thread, then publishes all owned record hashes to native <c>StaticWorldState</c>.
    /// </summary>
    public static void MountRegion(string levelName, Node3D region)
    {
        BeginRegion(levelName);
        if (region is null || !GodotObject.IsInstanceValid(region))
        {
            HasDrainedInitialEvents = true;
            return;
        }

        if (region.GetNodeOrNull<Node3D>(Engine_LevelProps.NodeName) is not { } props)
        {
            PublishStaticRecordsToHost();
            HasDrainedInitialEvents = true;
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
                int count = mesh.InstanceCount;
                Transform3D[]? stated = Engine_PropShadow.EnsureStatedTransforms(mesh);
                string batchKey = StatedModelKey(batched);

                if (records is not null && records.Length > 0)
                {
                    RegisterStaticBatch(
                        batched,
                        records,
                        hash => LayerOfRecord.GetValueOrDefault(hash),
                        stated);
                }

                if (batchKey.Length != 0)
                {
                    for (int i = 0; i < count; i++)
                    {
                        bool hasRecord = records is not null && i < records.Length && records[i] != 0L;
                        if (hasRecord)
                        {
                            continue;
                        }

                        Transform3D placed = stated is not null && (uint)i < (uint)stated.Length
                            ? stated[i]
                            : GetBatchInstanceTransformSafe(mesh, i);
                        AddRecordless(batchKey, new RecordlessPlacement(batched, i, placed));
                    }
                }
                continue;
            }

            if (child is MeshInstance3D single)
            {
                long rawRecord = single.HasMeta(Engine_PropStreamer.RecordMeta)
                    ? single.GetMeta(Engine_PropStreamer.RecordMeta).AsInt64()
                    : 0L;
                if (rawRecord > 0L)
                {
                    uint hash = (uint)rawRecord;
                    RegisterStaticSingle(hash, single, LayerOfRecord.GetValueOrDefault(hash), single.Transform);
                }
                else
                {
                    string key = StatedModelKey(single);
                    if (key.Length != 0)
                    {
                        AddRecordless(key, new RecordlessPlacement(single, -1, single.Transform));
                    }
                }
            }
        }

        if (props.HasMeta(Engine_LevelProps.ZeroDrawDistanceRecordsMeta))
        {
            foreach (long rawRecord in props.GetMeta(Engine_LevelProps.ZeroDrawDistanceRecordsMeta).AsInt64Array())
            {
                if (rawRecord <= 0L)
                {
                    continue;
                }

                uint hash = (uint)rawRecord;
                if (!HandlesByRecord.ContainsKey(hash))
                {
                    RegisterStaticSingle(hash, node: null, layerHash: LayerOfRecord.GetValueOrDefault(hash), standing: Transform3D.Identity);
                }
            }
        }

        if (props.HasMeta(Engine_LevelProps.DuplicateTransformRecordsMeta))
        {
            long[] dupRecords = props.GetMeta(Engine_LevelProps.DuplicateTransformRecordsMeta).AsInt64Array();
            float[]? dupPositions = props.HasMeta(Engine_LevelProps.DuplicateTransformPositionsMeta)
                ? props.GetMeta(Engine_LevelProps.DuplicateTransformPositionsMeta).AsFloat32Array()
                : null;
            for (int i = 0; i < dupRecords.Length; i++)
            {
                long rawRecord = dupRecords[i];
                if (rawRecord <= 0L)
                {
                    continue;
                }

                uint hash = (uint)rawRecord;
                if (HandlesByRecord.ContainsKey(hash))
                {
                    continue;
                }

                bool hasPos = dupPositions is not null && (i * 3) + 2 < dupPositions.Length;
                Transform3D standing = hasPos
                    ? new Transform3D(Basis.Identity, new Vector3(dupPositions![(i * 3) + 0], dupPositions[(i * 3) + 1], dupPositions[(i * 3) + 2]))
                    : Transform3D.Identity;
                RegisterStaticSingle(
                    hash,
                    node: null,
                    layerHash: LayerOfRecord.GetValueOrDefault(hash),
                    standing: standing,
                    hasGuestPositionOverride: hasPos);
            }
        }

        PublishStaticRecordsToHost();
        Engine_LevelFx.MountRegion(region);
        if (HandlesByRecord.Count == 0)
        {
            HasDrainedInitialEvents = true;
        }
    }

    internal static bool TryComputeHandleGuestPosition(StaticPropHandle handle, out Vector3 guestPos)
    {
        if (handle.Node is null)
        {
            if (handle.HasGuestPositionOverride && handle.Standing.Origin.IsFinite())
            {
                guestPos = handle.Standing.Origin;
                return true;
            }

            guestPos = default;
            return false;
        }

        if (!GodotObject.IsInstanceValid(handle.Node) || !handle.Node.IsInsideTree())
        {
            guestPos = default;
            return false;
        }

        Vector3 worldOrigin = handle.MultiMeshSlot < 0
            ? handle.Node.GlobalTransform.Origin
            : (handle.Node.GlobalTransform * handle.Standing).Origin;
        guestPos = Engine_GuestCoords.GodotToGuest(worldOrigin);
        return guestPos.IsFinite();
    }

    internal static void PackOwnedRecordsAndPositions(out uint[] keys, out float[] guestPositionsXyz)
    {
        int count = HandlesByRecord.Count;
        keys = new uint[count];
        guestPositionsXyz = new float[count * 3];
        int idx = 0;
        foreach ((uint recordHash, List<StaticPropHandle> list) in HandlesByRecord)
        {
            keys[idx] = recordHash;
            float gx = float.NaN;
            float gy = float.NaN;
            float gz = float.NaN;
            for (int i = 0; i < list.Count; i++)
            {
                if (TryComputeHandleGuestPosition(list[i], out Vector3 pos))
                {
                    gx = pos.X;
                    gy = pos.Y;
                    gz = pos.Z;
                    break;
                }
            }

            int baseOffset = idx * 3;
            guestPositionsXyz[baseOffset + 0] = gx;
            guestPositionsXyz[baseOffset + 1] = gy;
            guestPositionsXyz[baseOffset + 2] = gz;
            idx++;
        }
    }

    public static void PublishStaticRecordsToHost()
    {
        if (Engine_AppRoot.IsTestHost)
        {
            return;
        }

        if (HandlesByRecord.Count == 0)
        {
            HostBridge.SetStaticOwnedRecords(Array.Empty<uint>(), null);
            return;
        }

        PackOwnedRecordsAndPositions(out uint[] keys, out float[] guestPositionsXyz);
        HostBridge.SetStaticOwnedRecords(keys, guestPositionsXyz);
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
        Transform3D? standing = null,
        bool hasGuestPositionOverride = false)
    {
        if (recordHash == 0u)
        {
            return;
        }

        Transform3D xform = standing ?? (node is not null && GodotObject.IsInstanceValid(node)
            ? node.Transform
            : Transform3D.Identity);
        AddHandle(
            recordHash,
            new StaticPropHandle(node, MultiMeshSlot: -1, layerHash, xform, false, false, ExtractStandingScale(xform), hasGuestPositionOverride),
            layerHash);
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

        ulong batchId = batchNode is MultiMeshInstance3D mm && GodotObject.IsInstanceValid(mm)
            ? mm.GetInstanceId()
            : 0ul;
        List<uint>? batchRecords = null;
        if (batchId != 0ul && !RecordsByMultiMeshId.TryGetValue(batchId, out batchRecords))
        {
            batchRecords = new List<uint>();
            RecordsByMultiMeshId[batchId] = batchRecords;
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
            AddHandle(
                hash,
                new StaticPropHandle(batchNode, MultiMeshSlot: i, layer, xform, false, false, ExtractStandingScale(xform)),
                layer);
            batchRecords?.Add(hash);
        }
    }

    private static float ExtractStandingScale(in Transform3D standing)
    {
        float len = standing.Basis.Column0.Length();
        return float.IsFinite(len) && len > 1e-4f ? len : 1f;
    }

    internal static Transform3D ComputeTargetTransform(in StaticPropHandle h, float scale)
    {
        float baseScale = h.StandingScale > 1e-4f ? h.StandingScale : 1f;
        float relScale = scale / baseScale;
        if (!float.IsFinite(relScale) || Math.Abs(relScale - 1f) <= 1e-4f)
        {
            return h.Standing;
        }

        return new Transform3D(
            h.Standing.Basis.Scaled(new Vector3(relScale, relScale, relScale)),
            h.Standing.Origin);
    }

    public static bool IsOwnedByStaticWorld(uint recordHash) =>
        recordHash != 0u && HandlesByRecord.ContainsKey(recordHash) && !PromotedDynamicSet.Contains(recordHash);

    /// <summary>Returns true when the static-world record has been promoted to dynamic <c>GameEntities</c> ownership.</summary>
    public static bool IsPromotedDynamic(uint recordHash) =>
        recordHash != 0u && PromotedDynamicSet.Contains(recordHash);

    /// <summary>Returns true when the static-world record is hidden by deactivated layer, destruction, or appearance flags.</summary>
    public static bool IsHiddenByWorldState(uint recordHash) =>
        recordHash != 0u &&
        (HiddenByLayerSet.Contains(recordHash) ||
         HiddenAsDestroyedSet.Contains(recordHash) ||
         HiddenByAppearanceSet.Contains(recordHash));

    /// <summary>
    /// Returns <see langword="true"/> when a non-principal guest entity record is still owned
    /// by the static world registry and <c>GameEntities</c> must defer dynamic creation instead of
    /// unilaterally calling <see cref="NotifyEntityBecameDynamic"/>.
    /// </summary>
    public static bool ShouldDeferDynamicCreation(uint recordHash, bool isPrincipal) =>
        !isPrincipal && IsOwnedByStaticWorld(recordHash);

    public static bool IsRecordHidden(uint recordHash) =>
        recordHash != 0u && CurrentlyHiddenSet.Contains(recordHash);

    public static bool IsNodeHiddenByPlaceDedup(ulong instanceId) =>
        instanceId != 0ul && RecordlessHiddenSingleIds.Contains(instanceId);

    public static uint GetActiveHighlight(uint recordHash) =>
        recordHash != 0u && ActiveHighlights.TryGetValue(recordHash, out uint word) ? word : 0x000000FFu;

    public static bool HasRecord(uint recordHash) =>
        recordHash != 0u && HandlesByRecord.ContainsKey(recordHash);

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

    /// <summary>Normalizes a model resource path into its lower-case file stem (no extension).</summary>
    public static string ModelKey(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return string.Empty;
        }

        string name = path.Replace('\\', '/');
        int slash = name.LastIndexOf('/');
        if (slash >= 0)
        {
            name = name[(slash + 1)..];
        }

        int dot = name.LastIndexOf('.');
        if (dot > 0)
        {
            name = name[..dot];
        }

        return name.ToLowerInvariant();
    }

    /// <summary>
    /// Hides record-less static placements (companion sub-parts or <c>engine_level</c> placements)
    /// that share a drawn entity's model key and world origin within <paramref name="tolerance"/> metres.
    /// </summary>
    public static int HideAtPlaces(IReadOnlyList<(string ModelKey, Vector3 Origin)> drawn, float tolerance = 0.75f)
    {
        if (drawn.Count == 0 || RecordlessByModel.Count == 0)
        {
            return 0;
        }

        int newlyHidden = 0;
        float limit = tolerance * tolerance;
        for (int d = 0; d < drawn.Count; d++)
        {
            (string key, Vector3 origin) = drawn[d];
            if (!RecordlessByModel.TryGetValue(key, out List<RecordlessPlacement>? placements))
            {
                continue;
            }

            for (int i = 0; i < placements.Count; i++)
            {
                RecordlessPlacement p = placements[i];
                if (!GodotObject.IsInstanceValid(p.Node) || !p.Node.IsInsideTree())
                {
                    continue;
                }

                ulong nodeId = p.Node.GetInstanceId();
                var slotKey = (nodeId, p.MultiMeshSlot);
                if (RecordlessHiddenSlots.Contains(slotKey))
                {
                    continue;
                }

                Vector3 at = p.MultiMeshSlot < 0
                    ? p.Node.GlobalTransform.Origin
                    : (p.Node.GlobalTransform * p.Standing).Origin;
                if (at.DistanceSquaredTo(origin) > limit)
                {
                    continue;
                }

                RecordlessHiddenSlots.Add(slotKey);
                if (p.MultiMeshSlot < 0)
                {
                    if (RecordlessHiddenSingleIds.Add(nodeId))
                    {
                        HiddenGeneration++;
                    }
                    if (!Engine_CullingAudit.FreezeFreeCamActive)
                    {
                        p.Node.Visible = false;
                    }
                }
                else if (!Engine_CullingAudit.FreezeFreeCamActive &&
                         p.Node is MultiMeshInstance3D batched && batched.Multimesh is { } mesh &&
                         p.MultiMeshSlot < mesh.InstanceCount)
                {
                    Engine_InstanceUpdates.Note(Engine_InstanceUpdates.Source.StaticWorld);
                    Engine_PropShadow.SetInstanceTransform(
                        mesh,
                        p.MultiMeshSlot,
                        new Transform3D(new Basis(Vector3.Zero, Vector3.Zero, Vector3.Zero), p.Standing.Origin));
                }

                newlyHidden++;
            }
        }

        return newlyHidden;
    }

    /// <summary>Unpacks C++ <c>RefiiPackTintRgba8</c> + float bit lanes into <see cref="HostBridge.EntityAppearance"/>.</summary>
    public static HostBridge.EntityAppearance UnpackStaticAppearance(
        byte flags, uint alphaBits, uint camAlphaBits, uint scaleBits, uint tintRgba8)
    {
        float alpha = BitConverter.Int32BitsToSingle(unchecked((int)alphaBits));
        float camAlpha = BitConverter.Int32BitsToSingle(unchecked((int)camAlphaBits));
        float scale = BitConverter.Int32BitsToSingle(unchecked((int)scaleBits));
        if (!float.IsFinite(alpha)) alpha = 1f;
        if (!float.IsFinite(camAlpha)) camAlpha = 1f;
        if (!float.IsFinite(scale) || scale <= 0f) scale = 1f;

        var tint = new Vector4(
            (tintRgba8 & 0xFFu) / 255f,
            ((tintRgba8 >> 8) & 0xFFu) / 255f,
            ((tintRgba8 >> 16) & 0xFFu) / 255f,
            ((tintRgba8 >> 24) & 0xFFu) / 255f);
        return new HostBridge.EntityAppearance(alpha, camAlpha, scale, tint, flags);
    }

    /// <summary>Applies all queued sparse lifecycle events drained from C++ <c>StaticWorldState</c>.</summary>
    public static int ApplyEvents(ReadOnlySpan<HostBridge.StaticWorldEvent> events)
    {
        HasDrainedInitialEvents = true;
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
                        if (_inResync) ResyncTouchedRecords.Add(rec);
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
                        if (_inResync) ResyncTouchedRecords.Add(rec);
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
                        if (_inResync) ResyncTouchedRecords.Add(rec);
                        ApplyStaticAppearance(rec, ev.Flags, ev.Param0, ev.Param1, ev.Param2, ev.Param3, ev.Param4);
                        applied++;
                    }
                    break;
                }

                case HostBridge.StaticWorldEventKind.StaticZoneResolved:
                {
                    uint rec = ResolveRecordHash(ev.RecordHash, ev.RecordUid);
                    if (rec != 0u)
                    {
                        ApplyStaticZoneResolved(rec, ev.EntityAddr, ev.Param0, ev.Param1);
                        applied++;
                    }
                    break;
                }

                case HostBridge.StaticWorldEventKind.ResyncBegin:
                    BeginOverflowResync();
                    applied++;
                    break;

                case HostBridge.StaticWorldEventKind.ResyncDone:
                    EndOverflowResync();
                    applied++;
                    break;
            }
        }

        _eventsApplied += applied;
        return applied;
    }

    private static void BeginOverflowResync()
    {
        _inResync = true;
        ResyncOldRecords.Clear();
        ResyncTouchedRecords.Clear();

        foreach (uint r in HiddenByLayerSet) ResyncOldRecords.Add(r);
        foreach (uint r in HiddenAsDestroyedSet) ResyncOldRecords.Add(r);
        foreach (uint r in HiddenByAppearanceSet) ResyncOldRecords.Add(r);
        foreach (uint r in ActiveHighlights.Keys) ResyncOldRecords.Add(r);
        foreach (uint r in ActiveScales.Keys) ResyncOldRecords.Add(r);
        foreach (uint r in ActiveAppearances.Keys) ResyncOldRecords.Add(r);

        HiddenByLayerSet.Clear();
        HiddenAsDestroyedSet.Clear();
        HiddenByAppearanceSet.Clear();
        ActiveHighlights.Clear();
        ActiveScales.Clear();
        ActiveAppearances.Clear();
        _hiddenByGuest = 0;
    }

    private static void EndOverflowResync()
    {
        if (!_inResync)
        {
            return;
        }

        _inResync = false;
        foreach (uint rec in ResyncOldRecords)
        {
            if (ResyncTouchedRecords.Contains(rec))
            {
                continue;
            }

            UpdateHandleFlags(rec, hiddenByGuest: false, becameDynamic: null);
            SyncRecordVisibility(rec);
            SyncRecordAppearanceAndHighlight(rec);
        }

        foreach (uint rec in ResyncTouchedRecords)
        {
            SyncRecordVisibility(rec);
            SyncRecordAppearanceAndHighlight(rec);
        }

        ResyncOldRecords.Clear();
        ResyncTouchedRecords.Clear();
    }

    private static void ApplyStaticZoneResolved(uint recordHash, uint entityAddr, uint lightZone, uint ownLightZone)
    {
        Engine_ClassicZones.NoteStaticZone(recordHash, entityAddr, lightZone, ownLightZone);
        if (!HandlesByRecord.TryGetValue(recordHash, out List<StaticPropHandle>? list))
        {
            return;
        }

        for (int i = 0; i < list.Count; i++)
        {
            StaticPropHandle h = list[i];
            if (h.MultiMeshSlot >= 0 || h.Node is not GeometryInstance3D geom || !GodotObject.IsInstanceValid(geom))
            {
                continue;
            }

            Engine_LightZones.ApplyPropZone(geom, recordHash, entityAddr, lightZone);
        }
    }

    /// <summary>Sparse P4 callback when a quest or combat event destroys/removes a <c>.save</c> record.</summary>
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
            if (!_inResync)
            {
                SyncRecordVisibility(recordHash);
            }
        }

        return true;
    }

    /// <summary>Sparse P4 callback when a layer reset restores a previously destroyed <c>.save</c> record.</summary>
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
            if (!_inResync)
            {
                SyncRecordVisibility(recordHash);
            }
        }

        return true;
    }

    /// <summary>Sparse P4 callback when a stationary prop turns physics/interactive and leaves static VFS ownership.</summary>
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
            ActiveHighlights.Remove(recordHash);
            ActiveAppearances.Remove(recordHash);
            if (HandlesByRecord.TryGetValue(recordHash, out List<StaticPropHandle>? list))
            {
                for (int i = 0; i < list.Count; i++)
                {
                    StaticPropHandle h = list[i];
                    if (h.MultiMeshSlot < 0 && h.Node is not null && GodotObject.IsInstanceValid(h.Node))
                    {
                        Engine_StaticHiZCuller.UnregisterNode(h.Node);
                        if (h.Node is GeometryInstance3D gi)
                        {
                            Engine_ClassicCasters.SetHiZSuppressed(gi, false);
                        }
                    }
                }
            }
            if (!_inResync)
            {
                SyncRecordVisibility(recordHash);
                SyncRecordAppearanceAndHighlight(recordHash);
            }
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
            if (_inResync) ResyncTouchedRecords.Add(rec);
            if (active)
            {
                HiddenByLayerSet.Remove(rec);
            }
            else
            {
                HiddenByLayerSet.Add(rec);
            }
            if (!_inResync)
            {
                SyncRecordVisibility(rec);
            }
        }
    }

    /// <summary>Returns the model keys associated with static handles of <paramref name="record"/>.</summary>
    public static List<string> ModelsOfRecord(uint record)
    {
        var keys = new List<string>();
        if (HandlesByRecord.TryGetValue(record, out List<StaticPropHandle>? list))
        {
            for (int i = 0; i < list.Count; i++)
            {
                StaticPropHandle h = list[i];
                keys.Add(h.Node is not null && GodotObject.IsInstanceValid(h.Node) ? StatedModelKey(h.Node) : "?");
            }
        }
        return keys;
    }

    /// <summary>Diagnostic query replacing <c>Engine_StaticTwins.DescribeByModel</c>.</summary>
    public static List<Dictionary<string, object?>> DescribeByModel(
        string needle, IReadOnlyList<(string ModelKey, Vector3 Origin)>? drawnPlaces = null)
    {
        var rows = new List<Dictionary<string, object?>>();
        string want = needle.ToLowerInvariant();
        foreach ((uint recordHash, List<StaticPropHandle> list) in HandlesByRecord)
        {
            for (int i = 0; i < list.Count; i++)
            {
                StaticPropHandle h = list[i];
                if (h.Node is null || !GodotObject.IsInstanceValid(h.Node))
                {
                    continue;
                }

                string key = StatedModelKey(h.Node);
                if (!key.Contains(want, StringComparison.Ordinal))
                {
                    continue;
                }

                AddDiagnosticRow(rows, key, h.Node, h.MultiMeshSlot, h.Standing, recordHash, drawnPlaces);
            }
        }

        foreach ((string key, List<RecordlessPlacement> placements) in RecordlessByModel)
        {
            if (!key.Contains(want, StringComparison.Ordinal))
            {
                continue;
            }

            for (int i = 0; i < placements.Count; i++)
            {
                RecordlessPlacement p = placements[i];
                if (!GodotObject.IsInstanceValid(p.Node))
                {
                    continue;
                }

                AddDiagnosticRow(rows, key, p.Node, p.MultiMeshSlot, p.Standing, 0u, drawnPlaces);
            }
        }

        return rows;
    }

    /// <summary>Diagnostic census replacing <c>Engine_StaticTwins.DrawnTwins</c>.</summary>
    public static List<(string Model, Vector3 At, uint Record, bool Adopted, string Node)> DrawnStaticNodes()
    {
        var rows = new List<(string, Vector3, uint, bool, string)>();
        foreach ((uint recordHash, List<StaticPropHandle> list) in HandlesByRecord)
        {
            for (int i = 0; i < list.Count; i++)
            {
                StaticPropHandle h = list[i];
                if (h.Node is null || !GodotObject.IsInstanceValid(h.Node) || !h.Node.IsInsideTree())
                {
                    continue;
                }

                if (!IsPlacementDrawn(h.Node, h.MultiMeshSlot))
                {
                    continue;
                }

                Vector3 at = h.MultiMeshSlot < 0
                    ? h.Node.GlobalTransform.Origin
                    : (h.Node.GlobalTransform * h.Standing).Origin;
                rows.Add((StatedModelKey(h.Node), at, recordHash, false, h.Node.Name.ToString()));
            }
        }

        foreach ((string key, List<RecordlessPlacement> placements) in RecordlessByModel)
        {
            for (int i = 0; i < placements.Count; i++)
            {
                RecordlessPlacement p = placements[i];
                if (!GodotObject.IsInstanceValid(p.Node) || !p.Node.IsInsideTree())
                {
                    continue;
                }

                if (!IsPlacementDrawn(p.Node, p.MultiMeshSlot))
                {
                    continue;
                }

                Vector3 at = p.MultiMeshSlot < 0
                    ? p.Node.GlobalTransform.Origin
                    : (p.Node.GlobalTransform * p.Standing).Origin;
                rows.Add((key, at, 0u, false, p.Node.Name.ToString()));
            }
        }

        return rows;
    }

    public static Stats GetStats() =>
        new(
            _levelName,
            HandlesByRecord.Count,
            _dynamicPromotions,
            _hiddenByGuest,
            HiddenByLayerSet.Count,
            HiddenByAppearanceSet.Count,
            _eventsApplied,
            RecordlessHiddenSlots.Count);

    public static void Clear() => Clear(clearNativeState: true);

    private static void Clear(bool clearNativeState)
    {
        ReleaseAllStandaloneProxies();
        HandlesByRecord.Clear();
        RecordsByMultiMeshId.Clear();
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
        ActiveAppearances.Clear();
        RecordlessByModel.Clear();
        RecordlessHiddenSlots.Clear();
        RecordlessHiddenSingleIds.Clear();
        HiddenGeneration++;
        ResyncOldRecords.Clear();
        ResyncTouchedRecords.Clear();
        _inResync = false;
        _levelName = string.Empty;
        _dynamicPromotions = 0;
        _hiddenByGuest = 0;
        _eventsApplied = 0;
        HasDrainedInitialEvents = false;
        if (clearNativeState && !Engine_AppRoot.IsTestHost)
        {
            HostBridge.ClearStaticWorldState();
        }
        Engine_LevelFx.ClearLevelFx();
    }

    private static uint ResolveRecordHash(uint explicitHash, ulong recordUid) =>
        explicitHash != 0u
            ? explicitHash
            : (recordUid != 0ul && recordUid <= uint.MaxValue ? (uint)recordUid : 0u);

    private static string StatedModelKey(Node3D node) =>
        node.HasMeta(ModelPathMeta) ? ModelKey(node.GetMeta(ModelPathMeta).AsString()) : string.Empty;

    private static Transform3D GetBatchInstanceTransformSafe(MultiMesh mesh, int index)
    {
        long from = Engine_ServerSyncs.Begin();
        Transform3D t = mesh.GetInstanceTransform(index);
        Engine_ServerSyncs.End(Engine_ServerSyncs.Site.MultimeshTransform, from);
        return t;
    }

    private static void AddRecordless(string key, RecordlessPlacement placement)
    {
        if (!RecordlessByModel.TryGetValue(key, out List<RecordlessPlacement>? list))
        {
            list = new List<RecordlessPlacement>(1);
            RecordlessByModel[key] = list;
        }
        list.Add(placement);
    }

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
        uint recordHash, byte appearanceFlags, uint highlightRgba, uint alphaBits, uint scaleBits,
        uint camAlphaBits, uint tintRgba8)
    {
        if (!HandlesByRecord.ContainsKey(recordHash))
        {
            return;
        }

        HostBridge.EntityAppearance look = UnpackStaticAppearance(
            appearanceFlags, alphaBits, camAlphaBits, scaleBits, tintRgba8);

        if (look.Drawn(principal: false))
        {
            HiddenByAppearanceSet.Remove(recordHash);
        }
        else
        {
            HiddenByAppearanceSet.Add(recordHash);
        }

        if (look.Scale > 0f && float.IsFinite(look.Scale) &&
            (Math.Abs(look.Scale - 1f) > 1e-4f || ActiveScales.ContainsKey(recordHash)))
        {
            ActiveScales[recordHash] = look.Scale;
        }
        else
        {
            ActiveScales.Remove(recordHash);
        }

        if (look.HasDefaultShaderAppearance)
        {
            ActiveAppearances.Remove(recordHash);
        }
        else
        {
            ActiveAppearances[recordHash] = look;
        }

        bool lit = highlightRgba != 0u && highlightRgba != 0x000000FFu;
        if (lit)
        {
            ActiveHighlights[recordHash] = highlightRgba;
        }
        else
        {
            ActiveHighlights.Remove(recordHash);
        }

        if (!_inResync)
        {
            SyncRecordVisibility(recordHash);
            SyncRecordAppearanceAndHighlight(recordHash);
        }
    }

    private static void SyncRecordAppearanceAndHighlight(uint recordHash)
    {
        if (!HandlesByRecord.TryGetValue(recordHash, out List<StaticPropHandle>? list))
        {
            return;
        }

        bool hidden = CurrentlyHiddenSet.Contains(recordHash);
        HostBridge.EntityAppearance look = ActiveAppearances.GetValueOrDefault(
            recordHash, HostBridge.EntityAppearance.Constructed);
        uint highlightWord = ActiveHighlights.GetValueOrDefault(recordHash, 0x000000FFu);
        bool lit = !hidden && highlightWord != 0u && highlightWord != 0x000000FFu;
        Color colour = UnpackHighlightColor(highlightWord);
        bool hasExplicitScale = ActiveScales.TryGetValue(recordHash, out float explicitScale);

        for (int i = 0; i < list.Count; i++)
        {
            StaticPropHandle h = list[i];
            if (h.Node is null || !GodotObject.IsInstanceValid(h.Node))
            {
                continue;
            }

            Transform3D target = hasExplicitScale
                ? ComputeTargetTransform(h, explicitScale)
                : h.Standing;

            if (h.MultiMeshSlot < 0)
            {
                if (!hidden && !h.Node.Transform.IsEqualApprox(target))
                {
                    h.Node.Transform = target;
                    if (h.Node is MeshInstance3D scaledSingle && scaledSingle.Mesh is { } scaledMesh)
                    {
                        Transform3D worldXform = scaledSingle.IsInsideTree() ? scaledSingle.GlobalTransform : scaledSingle.Transform;
                        Engine_StaticHiZCuller.UpdateNodeBounds(scaledSingle, worldXform * scaledMesh.GetAabb());
                    }
                }

                if (h.Node is MeshInstance3D single)
                {
                    Engine_EntityAppearance.Apply(single, look, principal: false);
                    Engine_EntityHighlight.Apply(single, lit, colour, lit ? highlightWord : 0x000000FFu);
                    if (!Engine_CullingAudit.FreezeFreeCamActive)
                    {
                        EnforceSingleVisibility(single, hidden);
                    }
                }
                continue;
            }

            if (h.Node is MultiMeshInstance3D batched && batched.Multimesh is { } mesh &&
                h.MultiMeshSlot < mesh.InstanceCount)
            {
                var proxyKey = new MultiMeshProxyKey(recordHash, batched.GetInstanceId(), h.MultiMeshSlot);
                bool wantsStandalone = !hidden && (lit || !look.HasDefaultShaderAppearance) && mesh.Mesh is not null;
                if (wantsStandalone)
                {
                    MeshInstance3D? proxy = AcquireOrUpdateStandaloneProxy(
                        proxyKey, batched, target, look, lit, colour, highlightWord);
                    if (proxy is not null && !Engine_CullingAudit.FreezeFreeCamActive)
                    {
                        Engine_InstanceUpdates.Note(Engine_InstanceUpdates.Source.StaticWorld);
                        Engine_PropShadow.SetInstanceTransform(
                            mesh,
                            h.MultiMeshSlot,
                            new Transform3D(new Basis(Vector3.Zero, Vector3.Zero, Vector3.Zero), h.Standing.Origin));
                    }
                }
                else
                {
                    ReleaseStandaloneProxy(proxyKey);
                    if (!Engine_CullingAudit.FreezeFreeCamActive)
                    {
                        Engine_InstanceUpdates.Note(Engine_InstanceUpdates.Source.StaticWorld);
                        if (hidden)
                        {
                            Engine_PropShadow.SetInstanceTransform(
                                mesh,
                                h.MultiMeshSlot,
                                new Transform3D(new Basis(Vector3.Zero, Vector3.Zero, Vector3.Zero), h.Standing.Origin));
                        }
                        else
                        {
                            Engine_PropShadow.SetInstanceTransform(mesh, h.MultiMeshSlot, target);
                            Engine_LevelProps.CoverInstance(mesh, target);
                            if (mesh.CustomAabb.Size.LengthSquared() > 1e-4f)
                            {
                                Transform3D worldXform = batched.IsInsideTree() ? batched.GlobalTransform : batched.Transform;
                                Engine_StaticHiZCuller.UpdateNodeBounds(batched, worldXform * mesh.CustomAabb);
                            }
                        }
                    }
                }
            }
        }
    }

    private static MeshInstance3D? AcquireOrUpdateStandaloneProxy(
        MultiMeshProxyKey key,
        MultiMeshInstance3D batched,
        Transform3D localTarget,
        in HostBridge.EntityAppearance look,
        bool lit,
        Color colour,
        uint highlightWord)
    {
        if (batched.Multimesh?.Mesh is not { } batchMesh)
        {
            return null;
        }

        if (!ActiveStandaloneProxies.TryGetValue(key, out MeshInstance3D? proxy) ||
            !GodotObject.IsInstanceValid(proxy))
        {
            proxy = PopPooledStandaloneProxy();
            proxy.Name = $"StaticSwap_{key.RecordHash:X8}_{key.MultiMeshSlot}";
            Node? parent = batched.GetParent();
            if (parent is not null && GodotObject.IsInstanceValid(parent))
            {
                parent.AddChild(proxy);
            }
            ActiveStandaloneProxies[key] = proxy;
            Engine_StaticHiZCuller.InvalidateProxyCache(batched);
        }

        if (!ReferenceEquals(proxy.Mesh, batchMesh))
        {
            proxy.Mesh = batchMesh;
        }

        proxy.Layers = batched.Layers;
        proxy.CastShadow = Engine_PropShadow.HasShadowTwin(batched.Multimesh)
            ? GeometryInstance3D.ShadowCastingSetting.On
            : batched.CastShadow;
        proxy.MaterialOverride = batched.MaterialOverride;
        proxy.GIMode = batched.GIMode;
        proxy.VisibilityRangeBegin = batched.VisibilityRangeBegin;
        proxy.VisibilityRangeEnd = batched.VisibilityRangeEnd;
        proxy.VisibilityRangeBeginMargin = batched.VisibilityRangeBeginMargin;
        proxy.VisibilityRangeEndMargin = batched.VisibilityRangeEndMargin;
        proxy.VisibilityRangeFadeMode = batched.VisibilityRangeFadeMode;
        Transform3D desiredTransform = batched.Transform * localTarget;
        if (!proxy.Transform.IsEqualApprox(desiredTransform))
        {
            proxy.Transform = desiredTransform;
        }

        if (proxy.IsInsideTree())
        {
            Engine_StaticHiZCuller.UpdateNodeBounds(proxy, proxy.GlobalTransform * batchMesh.GetAabb());
        }

        Engine_LevelBakedLighting.CopyBatchSlotLightingToProxy(batched, key.MultiMeshSlot, proxy);
        Engine_EntityAppearance.Apply(proxy, look, principal: false);
        Engine_EntityHighlight.Apply(proxy, lit, colour, lit ? highlightWord : 0x000000FFu);
        return proxy;
    }

    /// <summary>
    /// Called by <see cref="Engine_PropStreamer"/> right after assigning <c>MultiMesh.Mesh</c> so
    /// static records whose highlight or shader-appearance events arrived before streaming finished
    /// materialize their standalone swap proxies immediately.
    /// </summary>
    public static void OnMultiMeshLoaded(MultiMeshInstance3D batched)
    {
        if (batched is null || !GodotObject.IsInstanceValid(batched))
        {
            return;
        }

        if (!RecordsByMultiMeshId.TryGetValue(batched.GetInstanceId(), out List<uint>? records))
        {
            return;
        }

        for (int i = 0; i < records.Count; i++)
        {
            uint rec = records[i];
            if (ActiveHighlights.ContainsKey(rec) || ActiveAppearances.ContainsKey(rec))
            {
                SyncRecordAppearanceAndHighlight(rec);
            }
        }
    }

    private static MeshInstance3D PopPooledStandaloneProxy()
    {
        while (StandaloneProxyPool.Count > 0)
        {
            MeshInstance3D pooled = StandaloneProxyPool.Pop();
            if (GodotObject.IsInstanceValid(pooled))
            {
                pooled.Visible = true;
                return pooled;
            }
        }

        return new MeshInstance3D();
    }

    private static void ReleaseStandaloneProxy(MultiMeshProxyKey key)
    {
        if (!ActiveStandaloneProxies.Remove(key, out MeshInstance3D? proxy) ||
            !GodotObject.IsInstanceValid(proxy))
        {
            return;
        }

        Engine_EntityHighlight.Apply(proxy, false, default, 0x000000FFu);
        Engine_EntityAppearance.Forget(proxy);
        proxy.Visible = false;
        proxy.Mesh = null;
        proxy.MaterialOverride = null;
        proxy.GetParent()?.RemoveChild(proxy);

        if (StandaloneProxyPool.Count < MaxPooledStandaloneProxies)
        {
            StandaloneProxyPool.Push(proxy);
        }
        else
        {
            proxy.QueueFree();
        }
    }

    /// <summary>
    /// Restores every record/slot hidden during active play back to its standing visibility/transform
    /// and resets native static-world state before parking a region for instant remount.
    /// </summary>
    public static void RestoreAllForPark()
    {
        ReleaseAllStandaloneProxies();

        foreach (uint hiddenRec in CurrentlyHiddenSet)
        {
            if (!HandlesByRecord.TryGetValue(hiddenRec, out List<StaticPropHandle>? list))
            {
                continue;
            }

            for (int i = 0; i < list.Count; i++)
            {
                StaticPropHandle h = list[i];
                if (h.Node is null || !GodotObject.IsInstanceValid(h.Node))
                {
                    continue;
                }

                if (h.MultiMeshSlot < 0)
                {
                    if (!RecordlessHiddenSingleIds.Contains(h.Node.GetInstanceId()))
                    {
                        h.Node.Visible = true;
                    }
                }
                else if (h.Node is MultiMeshInstance3D batched && batched.Multimesh is { } mesh &&
                         h.MultiMeshSlot < mesh.InstanceCount)
                {
                    Engine_PropShadow.SetInstanceTransform(mesh, h.MultiMeshSlot, h.Standing);
                }
            }
        }

        if (RecordlessHiddenSlots.Count > 0)
        {
            foreach (List<RecordlessPlacement> list in RecordlessByModel.Values)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    RecordlessPlacement p = list[i];
                    if (!GodotObject.IsInstanceValid(p.Node) ||
                        !RecordlessHiddenSlots.Contains((p.Node.GetInstanceId(), p.MultiMeshSlot)))
                    {
                        continue;
                    }

                    if (p.MultiMeshSlot < 0)
                    {
                        p.Node.Visible = true;
                    }
                    else if (p.Node is MultiMeshInstance3D batched && batched.Multimesh is { } mesh &&
                             p.MultiMeshSlot < mesh.InstanceCount)
                    {
                        Engine_PropShadow.SetInstanceTransform(mesh, p.MultiMeshSlot, p.Standing);
                    }
                }
            }
        }

        Clear(clearNativeState: true);
    }

    private static void ReleaseAllStandaloneProxies()
    {
        foreach (MeshInstance3D proxy in ActiveStandaloneProxies.Values)
        {
            if (GodotObject.IsInstanceValid(proxy))
            {
                Engine_EntityHighlight.Apply(proxy, false, default, 0x000000FFu);
                Engine_EntityAppearance.Forget(proxy);
                proxy.QueueFree();
            }
        }
        ActiveStandaloneProxies.Clear();

        while (StandaloneProxyPool.Count > 0)
        {
            MeshInstance3D pooled = StandaloneProxyPool.Pop();
            if (GodotObject.IsInstanceValid(pooled))
            {
                pooled.QueueFree();
            }
        }
    }

    private static Color UnpackHighlightColor(uint highlight) =>
        Color.Color8((byte)(highlight >> 8), (byte)(highlight >> 16), (byte)(highlight >> 24), (byte)highlight);

    private static void EnforceSingleVisibility(MeshInstance3D single, bool recordHidden)
    {
        if (recordHidden)
        {
            Engine_ClassicCasters.SetHiZSuppressed(single, false);
        }
        ulong id = single.GetInstanceId();
        bool allowShow = !recordHidden &&
            !Engine_StaticHiZCuller.IsHiddenByHiZ(id) &&
            !Engine_CullingAudit.IsNodeFrozenHidden(id) &&
            !RecordlessHiddenSingleIds.Contains(id);
        if (single.Visible != allowShow)
        {
            single.Visible = allowShow;
        }

        if (allowShow && single.GetParent() is Engine_PropStreamer streamer)
        {
            streamer.EnsureStreamed(single);
        }
    }

    private static void SyncRecordVisibility(uint recordHash)
    {
        bool promotedToDynamic = PromotedDynamicSet.Contains(recordHash);
        bool hiddenByWorldState = HiddenByLayerSet.Contains(recordHash) ||
            HiddenAsDestroyedSet.Contains(recordHash) ||
            HiddenByAppearanceSet.Contains(recordHash);
        bool shouldHide = promotedToDynamic || hiddenByWorldState;

        // Notify Engine_LevelFx before the CurrentlyHiddenSet early-out so transitions between
        // hidden-by-world-state and promoted-dynamic (where shouldHide stays true) still flip FX ownership.
        Engine_LevelFx.SyncRecordStaticWorldState(recordHash, promotedToDynamic, hiddenByWorldState);

        bool changed = shouldHide
            ? CurrentlyHiddenSet.Add(recordHash)
            : CurrentlyHiddenSet.Remove(recordHash);
        if (!changed)
        {
            return;
        }

        HiddenGeneration++;
        if (!HandlesByRecord.TryGetValue(recordHash, out List<StaticPropHandle>? list))
        {
            return;
        }

        bool hasExplicitScale = ActiveScales.TryGetValue(recordHash, out float explicitScale);
        for (int i = 0; i < list.Count; i++)
        {
            StaticPropHandle h = list[i];
            if (h.Node is null || !GodotObject.IsInstanceValid(h.Node))
            {
                continue;
            }

            if (h.MultiMeshSlot < 0)
            {
                if (h.Node is MeshInstance3D single)
                {
                    EnforceSingleVisibility(single, shouldHide);
                }
                else
                {
                    ulong id = h.Node.GetInstanceId();
                    bool allowShow = !shouldHide &&
                        !Engine_StaticHiZCuller.IsHiddenByHiZ(id) &&
                        !Engine_CullingAudit.IsNodeFrozenHidden(id) &&
                        !RecordlessHiddenSingleIds.Contains(id);
                    if (h.Node.Visible != allowShow)
                    {
                        h.Node.Visible = allowShow;
                    }
                }
                continue;
            }

            if (h.Node is MultiMeshInstance3D batched && batched.Multimesh is { } mesh &&
                h.MultiMeshSlot < mesh.InstanceCount)
            {
                var proxyKey = new MultiMeshProxyKey(recordHash, batched.GetInstanceId(), h.MultiMeshSlot);
                if (shouldHide)
                {
                    ReleaseStandaloneProxy(proxyKey);
                    if (!Engine_CullingAudit.FreezeFreeCamActive)
                    {
                        Engine_InstanceUpdates.Note(Engine_InstanceUpdates.Source.StaticWorld);
                        Engine_PropShadow.SetInstanceTransform(
                            mesh,
                            h.MultiMeshSlot,
                            new Transform3D(new Basis(Vector3.Zero, Vector3.Zero, Vector3.Zero), h.Standing.Origin));
                    }
                }
                else if (!ActiveStandaloneProxies.ContainsKey(proxyKey) && !Engine_CullingAudit.FreezeFreeCamActive)
                {
                    Transform3D restored = hasExplicitScale
                        ? ComputeTargetTransform(h, explicitScale)
                        : h.Standing;
                    Engine_InstanceUpdates.Note(Engine_InstanceUpdates.Source.StaticWorld);
                    Engine_PropShadow.SetInstanceTransform(mesh, h.MultiMeshSlot, restored);
                    Engine_LevelProps.CoverInstance(mesh, restored);
                    if (mesh.CustomAabb.Size.LengthSquared() > 1e-4f)
                    {
                        Transform3D worldXform = batched.IsInsideTree() ? batched.GlobalTransform : batched.Transform;
                        Engine_StaticHiZCuller.UpdateNodeBounds(batched, worldXform * mesh.CustomAabb);
                    }
                }
            }
        }
    }

    private static bool IsPlacementDrawn(Node3D node, int multiMeshSlot)
    {
        if (multiMeshSlot < 0)
        {
            return node.Visible;
        }

        if (node is not MultiMeshInstance3D batched || batched.Multimesh is not { } mesh ||
            multiMeshSlot >= mesh.InstanceCount)
        {
            return false;
        }

        Transform3D xform = Engine_PropShadow.StatedTransforms(mesh) is { } stated &&
            (uint)multiMeshSlot < (uint)stated.Length
            ? stated[multiMeshSlot]
            : GetBatchInstanceTransformSafe(mesh, multiMeshSlot);
        return xform.Basis.X.LengthSquared() > 1e-12f;
    }

    private static void AddDiagnosticRow(
        List<Dictionary<string, object?>> rows,
        string modelKey,
        Node3D node,
        int multiMeshSlot,
        Transform3D standing,
        uint recordHash,
        IReadOnlyList<(string ModelKey, Vector3 Origin)>? drawnPlaces)
    {
        bool drawn = IsPlacementDrawn(node, multiMeshSlot);
        Vector3 at = multiMeshSlot < 0
            ? node.GlobalTransform.Origin
            : (node.GlobalTransform * standing).Origin;

        float nearest = float.PositiveInfinity;
        if (drawnPlaces is not null)
        {
            for (int d = 0; d < drawnPlaces.Count; d++)
            {
                if (drawnPlaces[d].ModelKey == modelKey)
                {
                    nearest = Math.Min(nearest, at.DistanceTo(drawnPlaces[d].Origin));
                }
            }
        }

        ulong nodeId = node.GetInstanceId();
        rows.Add(new Dictionary<string, object?>
        {
            ["model"] = modelKey,
            ["node"] = node.Name.ToString(),
            ["insideTree"] = node.IsInsideTree(),
            ["nearestDrawn"] = float.IsInfinity(nearest) ? null : $"{nearest:F3}",
            ["instance"] = multiMeshSlot,
            ["at"] = $"{at.X:F2},{at.Y:F2},{at.Z:F2}",
            ["drawn"] = drawn,
            ["record"] = recordHash == 0u ? null : $"{recordHash:X8}",
            ["hiddenByRecord"] = recordHash != 0u && IsRecordHidden(recordHash),
            ["hiddenByPlace"] = RecordlessHiddenSlots.Contains((nodeId, multiMeshSlot)),
            ["adopted"] = false,
        });
    }
}
