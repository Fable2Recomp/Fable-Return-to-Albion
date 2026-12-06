using System;
using System.Collections.Generic;
using Godot;
using Refii.Core;
using Refii.Entities;

namespace Refii.Level;

/// <summary>
/// Unified GPU Hi-Z visibility culler for static props, MultiMesh prop batches, interior shells,
/// and distant terrain/vista chunks (DRY across Fable 2 and Fable 3). Replaces Intel Embree CPU
/// occlusion culling with the shared Reversed-Z GPU Hi-Z oracle (<see cref="Engine_VisibilityOracle"/>).
/// </summary>
public static class Engine_StaticHiZCuller
{
    public const float PropAabbPadMetres = 0.0f;
    public const float BuildingAabbPadMetres = 0.04f;
    public const float TerrainAabbPadMetres = 0.15f;
    public const float PropNearGuardMetres = 0.20f;
    public const float BuildingNearGuardMetres = 0.35f;
    public const float PrimaryTerrainNearGuardMetres = 8.0f;
    public const float AdjacentTerrainNearGuardMetres = 8.0f;
    public const float MinCullableExtentMetres = 0.10f;
    public const float StaticFarDistanceMetres = 10_000.0f;
    private const int DynamicOracleHeadroomSlots = 1024;

    /// <summary>
    /// Enables or disables GPU Hi-Z hiding of static props/terrain without disabling dynamic entity Hi-Z.
    /// Defaults to <c>true</c>.
    /// </summary>
    public static bool Enabled { get; set; } = true;

    public readonly record struct StaticHiZStats(
        int TrackedTotal,
        int TrackedProps,
        int TrackedBatches,
        int TrackedTerrain,
        int HiddenCount,
        bool Enabled);

    private struct Entry
    {
        public Node3D Node;
        public ulong InstanceId;
        public int OracleSlot;
        public uint StaticRecordHash;
        public bool IsBatch;
        public bool IsTerrain;
        public bool IsInterior;
        public bool IsShadowsOnly;
        public float ItemLongestExtent;
        public bool LastHiZHidden;
        public GeometryInstance3D? ShadowProxyNode;
        public ulong ShadowProxyId;
        public bool ProxyLookedUp;
        public bool HasOriginalCastShadow;
        public GeometryInstance3D.ShadowCastingSetting OriginalCastShadow;
        public bool LastShadowSuppressed;
    }

    private static readonly object Sync = new();
    private static readonly List<Entry> Entries = new(1024);
    private static readonly HashSet<ulong> RegisteredInstanceIds = new();
    private static readonly HashSet<ulong> HiddenInstanceIds = new();
    private static readonly HashSet<ulong> ShadowSuppressedIds = new();

    private static int _trackedProps;
    private static int _trackedBatches;
    private static int _trackedTerrain;
    private static int _hiddenCount;
    private static int _shadowSuppressedCount;
    private static int _entriesStructureVersion;
    private static Engine_VisibilityOracle.BatchQueryInput[] _batchInputs = Array.Empty<Engine_VisibilityOracle.BatchQueryInput>();
    private static Engine_VisibilityOracle.VisibilityTier[] _batchTiers = Array.Empty<Engine_VisibilityOracle.VisibilityTier>();
    private static bool[] _batchSunVisible = Array.Empty<bool>();

    private static bool _hasLastTick;
    private static bool _lastTickBypass;
    private static ulong _lastTickReadback;
    private static bool _lastTickReadbackFresh;
    private static ulong _lastTickCamGen;
    private static int _lastTickEntriesVer;
    private static int _lastTickHiddenGen;
    private static float _lastTickSunFar;
    private static float _lastTickReachScale;
    private static Vector3 _lastTickLightTravel;
    private static bool _lastTickOutdoorsSun;

    /// <summary>Live count of static entries whose shadows are suppressed because their sun-swept volume is outside view or distance.</summary>
    public static int ShadowSuppressedCount => _shadowSuppressedCount;

    /// <summary>True when <paramref name="instanceId"/> is currently hidden by <see cref="Engine_StaticHiZCuller"/>.</summary>
    public static bool IsHiddenByHiZ(ulong instanceId)
    {
        if (instanceId == 0ul)
        {
            return false;
        }

        lock (Sync)
        {
            return HiddenInstanceIds.Contains(instanceId);
        }
    }

    /// <summary>
    /// True when <paramref name="modelPath"/> names a static or skeletal cloth-type prop
    /// (banners, bunting, flags, awnings, curtains, tapestries, washing, pennants, drapes)
    /// routed to <see cref="Engine_VisibilityOracle.VisibilityCategory.Cloth"/>.
    /// </summary>
    public static bool IsClothPropPath(string? modelPath)
    {
        if (string.IsNullOrEmpty(modelPath) ||
            modelPath.Contains("flagstone", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return modelPath.Contains("banner", StringComparison.OrdinalIgnoreCase) ||
            modelPath.Contains("bunting", StringComparison.OrdinalIgnoreCase) ||
            modelPath.Contains("awning", StringComparison.OrdinalIgnoreCase) ||
            modelPath.Contains("curtain", StringComparison.OrdinalIgnoreCase) ||
            modelPath.Contains("tapestry", StringComparison.OrdinalIgnoreCase) ||
            modelPath.Contains("washing", StringComparison.OrdinalIgnoreCase) ||
            modelPath.Contains("pennant", StringComparison.OrdinalIgnoreCase) ||
            modelPath.Contains("drape", StringComparison.OrdinalIgnoreCase) ||
            modelPath.Contains("clothesline", StringComparison.OrdinalIgnoreCase) ||
            modelPath.Contains("_flag", StringComparison.OrdinalIgnoreCase) ||
            modelPath.Contains("/flag", StringComparison.OrdinalIgnoreCase) ||
            modelPath.Contains("\\flag", StringComparison.OrdinalIgnoreCase) ||
            modelPath.Contains("flag_", StringComparison.OrdinalIgnoreCase) ||
            modelPath.Contains("_cloth", StringComparison.OrdinalIgnoreCase) ||
            modelPath.Contains("/cloth_", StringComparison.OrdinalIgnoreCase) ||
            modelPath.Contains("\\cloth_", StringComparison.OrdinalIgnoreCase) ||
            modelPath.Contains("/cloth.", StringComparison.OrdinalIgnoreCase) ||
            modelPath.Contains("\\cloth.", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>True when <paramref name="instanceId"/> currently has its shadow suppressed by <see cref="Engine_StaticHiZCuller"/>.</summary>
    public static bool IsShadowSuppressedByHiZ(ulong instanceId)
    {
        if (instanceId == 0ul)
        {
            return false;
        }

        lock (Sync)
        {
            return ShadowSuppressedIds.Contains(instanceId);
        }
    }

    /// <summary>
    /// Returns true when a static node must stay exempt from Hi-Z hiding (ShadowsOnly proxies,
    /// indirect compute-culled foliage, or tiny clutter below 0.50 m).
    /// </summary>
    public static bool ShouldExemptFromStaticHiZ(
        string? modelPath,
        Vector3 aabbSize,
        bool isShadowsOnly,
        bool isIndirectFoliage,
        bool isTerrain = false)
    {
        if (isShadowsOnly || isIndirectFoliage)
        {
            return true;
        }

        if (isTerrain)
        {
            return false;
        }

        float maxExtent = MathF.Max(aabbSize.X, MathF.Max(aabbSize.Y, aabbSize.Z));
        if (!float.IsFinite(maxExtent) || maxExtent < MinCullableExtentMetres)
        {
            return true;
        }

        _ = modelPath;
        return false;
    }

    /// <summary>Registers a streamed static prop single or MultiMesh batch with GPU Hi-Z.</summary>
    public static void RegisterProp(
        GeometryInstance3D node,
        string? modelPath,
        Aabb worldAabb,
        bool isBatch,
        uint recordHash = 0,
        bool isIndirectFoliage = false,
        float itemLongestExtent = 0f)
    {
        if (Engine_AppRoot.IsTestHost || !GodotObject.IsInstanceValid(node))
        {
            return;
        }

        bool isShadowsOnly = node.CastShadow == GeometryInstance3D.ShadowCastingSetting.ShadowsOnly;
        if (!isShadowsOnly && ShouldExemptFromStaticHiZ(modelPath, worldAabb.Size, false, isIndirectFoliage, isTerrain: false))
        {
            return;
        }
        if (isShadowsOnly && ShouldExemptFromStaticHiZ(modelPath, worldAabb.Size, isShadowsOnly: false, isIndirectFoliage, isTerrain: false))
        {
            return;
        }

        float maxExtent = MathF.Max(worldAabb.Size.X, MathF.Max(worldAabb.Size.Y, worldAabb.Size.Z));
        string lower = (modelPath ?? string.Empty).Replace('\\', '/').ToLowerInvariant();
        bool isInterior = ((node.Layers & Refii.Lighting.Engine_LightZones.IndoorMask) != 0u) ||
            Engine_PropStreamer.IsInteriorMeshPath(lower) ||
            node.Name.ToString().Contains("interior", StringComparison.OrdinalIgnoreCase);
        bool isBuilding = lower.Length > 0 &&
            !isInterior &&
            Engine_PropStreamer.IsBuildingPath(lower, maxExtent);
        float effectiveExtent = itemLongestExtent > 0f ? itemLongestExtent : maxExtent;
        Engine_VisibilityOracle.VisibilityCategory category = IsClothPropPath(lower)
            ? Engine_VisibilityOracle.VisibilityCategory.Cloth
            : Engine_VisibilityOracle.VisibilityCategory.Prop;

        RegisterCore(
            node,
            worldAabb,
            isBuilding ? BuildingAabbPadMetres : PropAabbPadMetres,
            isBuilding ? BuildingNearGuardMetres : PropNearGuardMetres,
            recordHash,
            category,
            isBatch: isBatch,
            isTerrain: false,
            isInterior: isInterior,
            isShadowsOnly: isShadowsOnly,
            itemLongestExtent: effectiveExtent);
    }

    /// <summary>Updates indoor zone classification for an already-registered static prop.</summary>
    public static void MarkInterior(GeometryInstance3D? node, bool isInterior)
    {
        if (Engine_AppRoot.IsTestHost || node is null || !GodotObject.IsInstanceValid(node))
        {
            return;
        }

        ulong id = node.GetInstanceId();
        lock (Sync)
        {
            if (!RegisteredInstanceIds.Contains(id))
            {
                return;
            }

            for (int i = 0; i < Entries.Count; i++)
            {
                if (Entries[i].InstanceId != id)
                {
                    continue;
                }

                Entry e = Entries[i];
                if (e.IsInterior != isInterior)
                {
                    e.IsInterior = isInterior;
                    Entries[i] = e;
                    _entriesStructureVersion++;
                    _hasLastTick = false;
                }
                break;
            }
        }
    }

    /// <summary>Registers a single terrain or adjacent-vista chunk with large near-guard safety.</summary>
    public static void RegisterTerrainChunk(MeshInstance3D chunk, Aabb worldAabb, bool isAdjacentVista)
    {
        if (Engine_AppRoot.IsTestHost || !GodotObject.IsInstanceValid(chunk))
        {
            return;
        }

        if (ShouldExemptFromStaticHiZ(
                modelPath: null,
                worldAabb.Size,
                isShadowsOnly: chunk.CastShadow == GeometryInstance3D.ShadowCastingSetting.ShadowsOnly,
                isIndirectFoliage: false,
                isTerrain: true))
        {
            return;
        }

        float nearGuard = isAdjacentVista ? AdjacentTerrainNearGuardMetres : PrimaryTerrainNearGuardMetres;
        float terrainExtent = MathF.Max(worldAabb.Size.X, MathF.Max(worldAabb.Size.Y, worldAabb.Size.Z));
        RegisterCore(
            chunk,
            worldAabb,
            TerrainAabbPadMetres,
            nearGuard,
            recordHash: 0u,
            Engine_VisibilityOracle.VisibilityCategory.Prop,
            isBatch: false,
            isTerrain: true,
            isInterior: false,
            isShadowsOnly: false,
            itemLongestExtent: terrainExtent);
    }

    /// <summary>Registers all terrain and adjacent vista chunks under a newly mounted level region.</summary>
    public static void RegisterRegionTerrain(Node3D? region)
    {
        if (Engine_AppRoot.IsTestHost || region is null || !GodotObject.IsInstanceValid(region))
        {
            return;
        }

        int childCount = region.GetChildCount();
        for (int i = 0; i < childCount; i++)
        {
            Node child = region.GetChild(i);
            string cname = child.Name.ToString();
            bool isMainTerrainContainer = cname.Equals(Engine_LevelScene.TerrainNodeName, StringComparison.OrdinalIgnoreCase);
            bool isAdjacentContainer =
                cname.StartsWith("AdjacentTerrain", StringComparison.OrdinalIgnoreCase) ||
                cname.Contains("Vista", StringComparison.OrdinalIgnoreCase);
            if (!isMainTerrainContainer && !isAdjacentContainer)
            {
                continue;
            }

            int meshCount = child.GetChildCount();
            for (int j = 0; j < meshCount; j++)
            {
                if (child.GetChild(j) is not MeshInstance3D chunk || !GodotObject.IsInstanceValid(chunk) || chunk.Mesh is null)
                {
                    continue;
                }

                string mname = chunk.Name.ToString();
                bool isAdj = isAdjacentContainer || !mname.StartsWith("Terrain", StringComparison.OrdinalIgnoreCase);
                Transform3D xform = chunk.IsInsideTree() ? chunk.GlobalTransform : chunk.Transform;
                Aabb worldAabb = xform * chunk.Mesh.GetAabb();
                RegisterTerrainChunk(chunk, worldAabb, isAdj);
            }
        }
    }

    private static void RegisterCore(
        Node3D node,
        Aabb worldAabb,
        float padMetres,
        float nearGuardMetres,
        uint recordHash,
        Engine_VisibilityOracle.VisibilityCategory category,
        bool isBatch,
        bool isTerrain,
        bool isInterior,
        bool isShadowsOnly,
        float itemLongestExtent)
    {
        ulong id = node.GetInstanceId();
        lock (Sync)
        {
            if (RegisteredInstanceIds.Contains(id))
            {
                return;
            }

            // Preserve Oracle slots for dynamic actors, lights, cloth, and FX in heavy Classic single-prop scenes.
            if (!isTerrain && !isBatch && Refii.Models.Engine_ClassicMaterial.Active &&
                Engine_VisibilityOracle.ActiveCount >= Engine_VisibilityOracle.MaxSlots - DynamicOracleHeadroomSlots)
            {
                return;
            }

            Vector3 halfExtents = (worldAabb.Size * 0.5f) + new Vector3(padMetres, padMetres, padMetres);
            int slot = Engine_VisibilityOracle.Register(
                category,
                worldAabb.GetCenter(),
                halfExtents,
                nearGuardMetres,
                StaticFarDistanceMetres);
            if (slot < 0)
            {
                return;
            }

            RegisteredInstanceIds.Add(id);
            Entries.Add(new Entry
            {
                Node = node,
                InstanceId = id,
                OracleSlot = slot,
                StaticRecordHash = recordHash,
                IsBatch = isBatch,
                IsTerrain = isTerrain,
                IsInterior = isInterior,
                IsShadowsOnly = isShadowsOnly,
                ItemLongestExtent = itemLongestExtent,
                LastHiZHidden = false,
            });

            if (isTerrain)
            {
                _trackedTerrain++;
            }
            else if (isBatch)
            {
                _trackedBatches++;
            }
            else
            {
                _trackedProps++;
            }

            _entriesStructureVersion++;
        }
    }

    /// <summary>
    /// Applies conservative Hi-Z occlusion results to tracked static nodes via dirty-only <see cref="Node3D.Visible"/>
    /// and physical sun-swept frustum shadow suppression. Pauses automatically during Freeze Culling View.
    /// </summary>
    public static void Tick()
    {
        if (Engine_AppRoot.IsTestHost || Engine_CullingAudit.FreezeFreeCamActive)
        {
            return;
        }

        float sunFarDepth = Refii.Lighting.Engine_LevelLighting.SunFarDepth;
        float reachScale = Refii.Lighting.Engine_ShadowReach.ReadShadowReachScale();
        Vector3 lightTravel = Refii.Lighting.Engine_LevelLighting.ActiveDirectionalLightTravelWorld;
        bool outdoorsInSunlight = sunFarDepth > 0f && !Refii.Lighting.Engine_LightingFrame.CurrentInterior;

        ulong readbackFrame = Engine_VisibilityOracle.LastReadbackFrame;
        bool readbackFresh = Engine_VisibilityOracle.IsReadbackFresh;
        ulong camViewGen = Engine_VisibilityOracle.CameraViewGeneration;
        int hiddenGen = Engine_StaticWorldRegistry.HiddenGeneration;

        lock (Sync)
        {
            if (Entries.Count == 0)
            {
                _hiddenCount = 0;
                _shadowSuppressedCount = 0;
                _hasLastTick = false;
                return;
            }

            bool bypass = !Enabled || Engine_VisibilityOracle.DebugDisableHiZ || Engine_VisibilityOracle.IsHiZBypassed;
            if (_hasLastTick &&
                bypass == _lastTickBypass &&
                readbackFrame == _lastTickReadback &&
                readbackFresh == _lastTickReadbackFresh &&
                camViewGen == _lastTickCamGen &&
                _entriesStructureVersion == _lastTickEntriesVer &&
                hiddenGen == _lastTickHiddenGen &&
                sunFarDepth == _lastTickSunFar &&
                reachScale == _lastTickReachScale &&
                lightTravel == _lastTickLightTravel &&
                outdoorsInSunlight == _lastTickOutdoorsSun)
            {
                return;
            }

            _hasLastTick = true;
            _lastTickBypass = bypass;
            _lastTickReadback = readbackFrame;
            _lastTickReadbackFresh = readbackFresh;
            _lastTickCamGen = camViewGen;
            _lastTickEntriesVer = _entriesStructureVersion;
            _lastTickHiddenGen = hiddenGen;
            _lastTickSunFar = sunFarDepth;
            _lastTickReachScale = reachScale;
            _lastTickLightTravel = lightTravel;
            _lastTickOutdoorsSun = outdoorsInSunlight;

            // 1. Prune invalid nodes first so surviving indices stay 1:1 with the single-lock oracle batch.
            int pruneIdx = 0;
            while (pruneIdx < Entries.Count)
            {
                Entry dead = Entries[pruneIdx];
                if (GodotObject.IsInstanceValid(dead.Node))
                {
                    pruneIdx++;
                    continue;
                }

                Engine_VisibilityOracle.Unregister(dead.OracleSlot);
                RegisteredInstanceIds.Remove(dead.InstanceId);
                HiddenInstanceIds.Remove(dead.InstanceId);
                ShadowSuppressedIds.Remove(dead.InstanceId);
                if (dead.ShadowProxyId != 0ul)
                {
                    ShadowSuppressedIds.Remove(dead.ShadowProxyId);
                }
                DecrementCategoryCount(in dead);
                int last = Entries.Count - 1;
                Entries[pruneIdx] = Entries[last];
                Entries.RemoveAt(last);
                _entriesStructureVersion++;
                _lastTickEntriesVer = _entriesStructureVersion;
            }

            int entryCount = Entries.Count;
            if (entryCount == 0)
            {
                _hiddenCount = 0;
                _shadowSuppressedCount = 0;
                return;
            }

            if (!bypass)
            {
                if (_batchInputs.Length < entryCount)
                {
                    int newLen = Math.Max(entryCount, Math.Max(256, _batchInputs.Length * 2));
                    _batchInputs = new Engine_VisibilityOracle.BatchQueryInput[newLen];
                    _batchTiers = new Engine_VisibilityOracle.VisibilityTier[newLen];
                    _batchSunVisible = new bool[newLen];
                }

                for (int k = 0; k < entryCount; k++)
                {
                    Entry item = Entries[k];
                    _batchInputs[k] = new Engine_VisibilityOracle.BatchQueryInput(
                        item.OracleSlot,
                        item.ItemLongestExtent,
                        item.IsInterior);
                }

                Engine_VisibilityOracle.EvaluateVisibilityAndSunShadowsBatch(
                    _batchInputs.AsSpan(0, entryCount),
                    _batchTiers.AsSpan(0, entryCount),
                    _batchSunVisible.AsSpan(0, entryCount),
                    lightTravel,
                    sunFarDepth,
                    reachScale,
                    outdoorsInSunlight);
            }

            int hidden = 0;
            int shadowSuppressed = 0;
            for (int i = 0; i < entryCount; i++)
            {
                Entry e = Entries[i];

                // Never interfere with P4A/P4.1 guest-hidden, place-deduped, or dynamic-promoted static records.
                if ((e.StaticRecordHash != 0u && Engine_StaticWorldRegistry.IsRecordHidden(e.StaticRecordHash)) ||
                    Engine_StaticWorldRegistry.IsNodeHiddenByPlaceDedup(e.InstanceId))
                {
                    if (e.LastHiZHidden || e.LastShadowSuppressed)
                    {
                        ApplyShadowSuppression(ref e, suppress: false);
                        if (e.Node is GeometryInstance3D hiddenGi)
                        {
                            Refii.Models.Engine_ClassicCasters.SetHiZSuppressed(hiddenGi, false);
                        }
                        HiddenInstanceIds.Remove(e.InstanceId);
                        e.LastHiZHidden = false;
                        e.LastShadowSuppressed = false;
                        Entries[i] = e;
                    }

                    continue;
                }

                bool shouldHide;
                bool shouldSuppressShadow;
                if (bypass)
                {
                    shouldHide = false;
                    shouldSuppressShadow = false;
                }
                else if (e.IsShadowsOnly)
                {
                    bool sunShadowVisible = _batchSunVisible[i];
                    shouldHide = outdoorsInSunlight && !sunShadowVisible;
                    shouldSuppressShadow = false;
                }
                else
                {
                    Engine_VisibilityOracle.VisibilityTier tier = _batchTiers[i];
                    shouldHide = tier == Engine_VisibilityOracle.VisibilityTier.Occluded;
                    bool sunShadowVisible = _batchSunVisible[i];
                    if (e.IsTerrain)
                    {
                        shouldSuppressShadow =
                            (tier is Engine_VisibilityOracle.VisibilityTier.Occluded
                                or Engine_VisibilityOracle.VisibilityTier.FrustumCulled) && !sunShadowVisible;
                    }
                    else
                    {
                        shouldSuppressShadow =
                            ((tier is Engine_VisibilityOracle.VisibilityTier.Occluded
                                or Engine_VisibilityOracle.VisibilityTier.FrustumCulled) && !sunShadowVisible) ||
                            (!e.IsInterior && outdoorsInSunlight && !sunShadowVisible);
                    }
                }

                bool dirty = false;
                if (shouldHide != e.LastHiZHidden)
                {
                    e.Node.Visible = !shouldHide;
                    if (!e.IsShadowsOnly)
                    {
                        if (shouldHide)
                        {
                            HiddenInstanceIds.Add(e.InstanceId);
                        }
                        else
                        {
                            HiddenInstanceIds.Remove(e.InstanceId);
                        }
                    }
                    e.LastHiZHidden = shouldHide;
                    dirty = true;
                }

                if (shouldSuppressShadow != e.LastShadowSuppressed)
                {
                    ApplyShadowSuppression(ref e, shouldSuppressShadow);
                    e.LastShadowSuppressed = shouldSuppressShadow;
                    dirty = true;
                }

                if (dirty)
                {
                    if (e.Node is GeometryInstance3D gi)
                    {
                        Refii.Models.Engine_ClassicCasters.SetHiZSuppressed(gi, shouldHide && !shouldSuppressShadow);
                    }
                    Entries[i] = e;
                }

                if (shouldHide && !e.IsShadowsOnly)
                {
                    hidden++;
                }
                if (shouldSuppressShadow)
                {
                    shadowSuppressed++;
                }
            }

            _hiddenCount = hidden;
            _shadowSuppressedCount = shadowSuppressed;
        }
    }

    private static void ApplyShadowSuppression(ref Entry e, bool suppress)
    {
        if (!e.ProxyLookedUp)
        {
            e.ProxyLookedUp = true;
            if (e.Node is MeshInstance3D mi && Engine_ShadowProxy.ProxyOf(mi) is { } rigidProxy &&
                GodotObject.IsInstanceValid(rigidProxy))
            {
                e.ShadowProxyNode = rigidProxy;
                e.ShadowProxyId = rigidProxy.GetInstanceId();
            }
            else if (e.Node is MultiMeshInstance3D mmi &&
                mmi.GetNodeOrNull<GeometryInstance3D>(Engine_PropShadow.NodeName) is { } batchTwin &&
                GodotObject.IsInstanceValid(batchTwin))
            {
                e.ShadowProxyNode = batchTwin;
                e.ShadowProxyId = batchTwin.GetInstanceId();
            }
        }

        if (e.ShadowProxyNode is { } proxy && GodotObject.IsInstanceValid(proxy))
        {
            if (proxy.Visible == suppress)
            {
                proxy.Visible = !suppress;
            }
            if (suppress)
            {
                ShadowSuppressedIds.Add(e.ShadowProxyId);
            }
            else
            {
                ShadowSuppressedIds.Remove(e.ShadowProxyId);
            }
            return;
        }

        if (e.Node is GeometryInstance3D gi)
        {
            if (suppress)
            {
                if (!e.HasOriginalCastShadow &&
                    gi.CastShadow != GeometryInstance3D.ShadowCastingSetting.Off &&
                    gi.CastShadow != GeometryInstance3D.ShadowCastingSetting.ShadowsOnly)
                {
                    e.OriginalCastShadow = gi.CastShadow;
                    e.HasOriginalCastShadow = true;
                }

                if (e.HasOriginalCastShadow && gi.CastShadow != GeometryInstance3D.ShadowCastingSetting.Off)
                {
                    gi.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
                }
                ShadowSuppressedIds.Add(e.InstanceId);
            }
            else
            {
                if (e.HasOriginalCastShadow && gi.CastShadow != e.OriginalCastShadow)
                {
                    gi.CastShadow = e.OriginalCastShadow;
                }
                ShadowSuppressedIds.Remove(e.InstanceId);
            }
        }
    }

    private static void DecrementCategoryCount(in Entry e)
    {
        if (e.IsTerrain)
        {
            if (_trackedTerrain > 0) _trackedTerrain--;
        }
        else if (e.IsBatch)
        {
            if (_trackedBatches > 0) _trackedBatches--;
        }
        else
        {
            if (_trackedProps > 0) _trackedProps--;
        }
    }

    /// <summary>Removes a static node (for example a prop promoted to dynamic) from GPU Hi-Z tracking.</summary>
    public static void UnregisterNode(Node3D? node)
    {
        if (node is null || !GodotObject.IsInstanceValid(node))
        {
            return;
        }

        ulong id = node.GetInstanceId();
        lock (Sync)
        {
            if (!RegisteredInstanceIds.Remove(id))
            {
                return;
            }

            for (int i = 0; i < Entries.Count; i++)
            {
                if (Entries[i].InstanceId != id)
                {
                    continue;
                }

                Entry e = Entries[i];
                if (e.LastShadowSuppressed)
                {
                    ApplyShadowSuppression(ref e, suppress: false);
                }
                if (e.Node is GeometryInstance3D gi)
                {
                    Refii.Models.Engine_ClassicCasters.SetHiZSuppressed(gi, false);
                }

                Engine_VisibilityOracle.Unregister(e.OracleSlot);
                HiddenInstanceIds.Remove(e.InstanceId);
                ShadowSuppressedIds.Remove(e.InstanceId);
                if (e.ShadowProxyId != 0ul)
                {
                    ShadowSuppressedIds.Remove(e.ShadowProxyId);
                }
                if (e.LastHiZHidden && _hiddenCount > 0) _hiddenCount--;
                if (e.LastShadowSuppressed && _shadowSuppressedCount > 0) _shadowSuppressedCount--;
                DecrementCategoryCount(in e);
                int last = Entries.Count - 1;
                Entries[i] = Entries[last];
                Entries.RemoveAt(last);
                _entriesStructureVersion++;
                break;
            }
        }
    }

    /// <summary>Refreshes a tracked static node's world bounds in <see cref="Engine_VisibilityOracle"/> (for example after static scale).</summary>
    public static void UpdateNodeBounds(Node3D? node, Aabb worldAabb)
    {
        if (node is null || !GodotObject.IsInstanceValid(node))
        {
            return;
        }

        ulong id = node.GetInstanceId();
        lock (Sync)
        {
            if (!RegisteredInstanceIds.Contains(id))
            {
                return;
            }

            for (int i = 0; i < Entries.Count; i++)
            {
                if (Entries[i].InstanceId != id)
                {
                    continue;
                }

                Entry e = Entries[i];
                float pad = e.IsTerrain ? TerrainAabbPadMetres : PropAabbPadMetres;
                Vector3 halfExtents = (worldAabb.Size * 0.5f) + new Vector3(pad, pad, pad);
                Engine_VisibilityOracle.UpdateBounds(e.OracleSlot, worldAabb.GetCenter(), halfExtents);
                _entriesStructureVersion++;
                break;
            }
        }
    }

    /// <summary>Invalidates cached shadow-proxy resolution for <paramref name="node"/> so the next tick re-resolves proxies.</summary>
    public static void InvalidateProxyCache(Node3D? node)
    {
        if (node is null || !GodotObject.IsInstanceValid(node))
        {
            return;
        }

        ulong id = node.GetInstanceId();
        lock (Sync)
        {
            _entriesStructureVersion++;
            _hasLastTick = false;
            for (int i = 0; i < Entries.Count; i++)
            {
                if (Entries[i].InstanceId == id)
                {
                    Entry e = Entries[i];
                    e.ProxyLookedUp = false;
                    e.ShadowProxyNode = null;
                    e.ShadowProxyId = 0ul;
                    Entries[i] = e;
                    break;
                }
            }
        }
    }

    public static StaticHiZStats GetStats()
    {
        lock (Sync)
        {
            return new StaticHiZStats(
                Entries.Count,
                _trackedProps,
                _trackedBatches,
                _trackedTerrain,
                _hiddenCount,
                Enabled);
        }
    }

    public static void Clear()
    {
        lock (Sync)
        {
            _entriesStructureVersion++;
            _hasLastTick = false;
            for (int i = 0; i < Entries.Count; i++)
            {
                Entry e = Entries[i];
                if (e.LastHiZHidden && GodotObject.IsInstanceValid(e.Node))
                {
                    if ((e.StaticRecordHash == 0u || !Engine_StaticWorldRegistry.IsRecordHidden(e.StaticRecordHash)) &&
                        !Engine_StaticWorldRegistry.IsNodeHiddenByPlaceDedup(e.InstanceId))
                    {
                        e.Node.Visible = true;
                    }
                }
                if (e.LastShadowSuppressed && GodotObject.IsInstanceValid(e.Node))
                {
                    ApplyShadowSuppression(ref e, suppress: false);
                }
                if (GodotObject.IsInstanceValid(e.Node) && e.Node is GeometryInstance3D gi)
                {
                    Refii.Models.Engine_ClassicCasters.SetHiZSuppressed(gi, false);
                }

                Engine_VisibilityOracle.Unregister(e.OracleSlot);
            }

            Entries.Clear();
            RegisteredInstanceIds.Clear();
            HiddenInstanceIds.Clear();
            ShadowSuppressedIds.Clear();
            _trackedProps = 0;
            _trackedBatches = 0;
            _trackedTerrain = 0;
            _hiddenCount = 0;
            _shadowSuppressedCount = 0;
        }
    }
}
