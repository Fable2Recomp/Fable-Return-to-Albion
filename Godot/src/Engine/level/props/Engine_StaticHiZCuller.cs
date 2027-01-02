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

    public enum StaticCullMode : byte
    {
        VisibleWithShadow = 0,
        VisibleNoShadow = 1,
        ShadowOnly = 2,
        FullyCulled = 3,
    }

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
        public Rid NodeRid;
        public ulong InstanceId;
        public int OracleSlot;
        public uint StaticRecordHash;
        public bool IsBatch;
        public bool IsTerrain;
        public bool IsInterior;
        public bool IsShadowsOnly;
        public float ItemLongestExtent;
        public float BaseShadowReach;
        public bool LastHiZHidden;
        public GeometryInstance3D? ShadowProxyNode;
        public ulong ShadowProxyId;
        public bool HasShadowProxy;
        public bool ProxyLookedUp;
        public bool HasOriginalCastShadow;
        public GeometryInstance3D.ShadowCastingSetting OriginalCastShadow;
        public uint OriginalLayers;
        public bool HasOriginalLayers;
        public bool LayerMaskedForReflection;
        public bool NeedsReapply;
        public bool LastShadowSuppressed;
        public StaticCullMode LastCullMode;
        public Aabb WorldAabb;
        public float PadMetres;
        public float NearGuardMetres;
        public Engine_VisibilityOracle.VisibilityCategory Category;
    }

    internal readonly record struct ParkedEntryData(
        Node3D Node,
        Aabb WorldAabb,
        float PadMetres,
        float NearGuardMetres,
        uint StaticRecordHash,
        Engine_VisibilityOracle.VisibilityCategory Category,
        bool IsBatch,
        bool IsTerrain,
        bool IsInterior,
        bool IsShadowsOnly,
        float ItemLongestExtent,
        float BaseShadowReach);

    /// <summary>Opaque handle storing static Hi-Z registrations for a parked region.</summary>
    public sealed class ParkedEntries
    {
        internal readonly List<ParkedEntryData> Items;
        internal ParkedEntries(List<ParkedEntryData> items) => Items = items;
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
    private static int _shadowOnlyCount;
    private static int _shadowSuppressedCount;
    private static int _entriesStructureVersion;
    private static Engine_VisibilityOracle.BatchQueryInput[] _batchInputs = Array.Empty<Engine_VisibilityOracle.BatchQueryInput>();
    private static Engine_VisibilityOracle.VisibilityTier[] _batchTiers = Array.Empty<Engine_VisibilityOracle.VisibilityTier>();
    private static bool[] _batchSunVisible = Array.Empty<bool>();

    private static bool _hasLastTick;
    private static bool _forceReapplyAll;
    private static bool _lastTickDisabled;
    private static bool _lastTickMeshBypass;
    private static ulong _lastTickReadbackContentGen;
    private static bool _lastTickReadbackFresh;
    private static ulong _lastTickCamGen;
    private static int _lastTickEntriesVer;
    private static int _lastTickHiddenGen;
    private static float _lastTickSunFar;
    private static float _lastTickReachScale;
    private static Vector3 _lastTickLightTravel;
    private static bool _lastTickOutdoorsSun;
    private static bool _lastTickFollowGuest;
    private static int _pruneCountdown;

    private const int PruneIntervalTicks = 60;

    /// <summary>Cosine threshold corresponding to ~0.25 degree directional deadband for sun travel jitter.</summary>
    public const float LightTravelCosDeadband = 0.99999f;

    /// <summary>
    /// Returns true when the directional light vector changed meaningfully for static shadow culling:
    /// ignored while not in outdoor sunlight, and gated by a 0.25 degree cosine deadband when sunlit. Pure.
    /// </summary>
    public static bool HasMeaningfulLightTravelChange(
        bool outdoorsInSunlight,
        Vector3 lightTravel,
        Vector3 lastLightTravel)
    {
        if (!outdoorsInSunlight)
        {
            return false;
        }

        if (lastLightTravel.LengthSquared() < 1e-6f || lightTravel.LengthSquared() < 1e-6f)
        {
            return lightTravel != lastLightTravel;
        }

        return lightTravel.Dot(lastLightTravel) < LightTravelCosDeadband;
    }

    /// <summary>Live count of static entries whose shadows are suppressed because their sun-swept volume is outside view or distance.</summary>
    public static int ShadowSuppressedCount => _shadowSuppressedCount;

    /// <summary>Live count of static entries whose visual mesh is culled while keeping shadows active.</summary>
    public static int ShadowOnlyCount => _shadowOnlyCount;

    /// <summary>True when <paramref name="instanceId"/> is registered under <see cref="Engine_StaticHiZCuller"/>.</summary>
    public static bool IsTracked(ulong instanceId)
    {
        if (instanceId == 0ul)
        {
            return false;
        }

        lock (Sync)
        {
            return RegisteredInstanceIds.Contains(instanceId);
        }
    }

    /// <summary>
    /// Pure 4-state static visibility/shadow mode resolver. When <paramref name="hiZMeshBypass"/> is true
    /// (rapid camera turn or teleport), visual mesh Hi-Z hiding is bypassed while shadow culling remains active.
    /// </summary>
    public static StaticCullMode ResolveStaticCullMode(
        Engine_VisibilityOracle.VisibilityTier tier,
        bool sunShadowVisible,
        bool isTerrain,
        bool isInterior,
        bool outdoorsInSunlight,
        bool hiZMeshBypass,
        bool cullerDisabled)
    {
        if (cullerDisabled)
        {
            return StaticCullMode.VisibleWithShadow;
        }

        bool hideMesh = !hiZMeshBypass && tier == Engine_VisibilityOracle.VisibilityTier.Occluded;
        bool suppressShadow = isTerrain
            ? ((tier is Engine_VisibilityOracle.VisibilityTier.Occluded
                or Engine_VisibilityOracle.VisibilityTier.FrustumCulled) && !sunShadowVisible)
            : (((tier is Engine_VisibilityOracle.VisibilityTier.Occluded
                or Engine_VisibilityOracle.VisibilityTier.FrustumCulled) && !sunShadowVisible) ||
               (!isInterior && outdoorsInSunlight && !sunShadowVisible));

        return (hideMesh, suppressShadow) switch
        {
            (false, false) => StaticCullMode.VisibleWithShadow,
            (false, true) => StaticCullMode.VisibleNoShadow,
            (true, false) => StaticCullMode.ShadowOnly,
            (true, true) => StaticCullMode.FullyCulled,
        };
    }

    /// <summary>
    /// Returns <see langword="true"/> when a Hi-Z-culled exterior static entry carries the planar
    /// reflection bit (<see cref="Engine_ReflectionLayer.Mask"/>) and can stay visible to the mirror
    /// camera alone without incurring main-camera or shadow-pass draw calls.
    /// </summary>
    public static bool ShouldPreserveReflectionLayer(
        bool isInterior,
        uint originalLayers,
        bool followGuestContract,
        bool hasShadowProxy,
        StaticCullMode mode) =>
        !isInterior &&
        followGuestContract &&
        (originalLayers & Engine_ReflectionLayer.Mask) != 0u &&
        (mode == StaticCullMode.FullyCulled || (mode == StaticCullMode.ShadowOnly && hasShadowProxy));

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

        Refii.Lighting.Engine_ShadowReach.YieldToStaticHiZ(node);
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
        bool isInterior = ((node.Layers & Refii.Lighting.Engine_LightZones.IndoorMask) != 0u &&
                Refii.Lighting.Engine_LightZones.IsEnclosed(node.Layers)) ||
            Engine_PropStreamer.IsInteriorMeshPath(lower) ||
            node.Name.ToString().Contains("interior", StringComparison.OrdinalIgnoreCase);
        bool isBuilding = lower.Length > 0 &&
            !isInterior &&
            Engine_PropStreamer.IsBuildingPath(lower, maxExtent);
        float effectiveExtent = itemLongestExtent > 0f ? itemLongestExtent : maxExtent;
        bool canCastShadow = isShadowsOnly ||
            node.CastShadow != GeometryInstance3D.ShadowCastingSetting.Off ||
            Engine_ShadowProxy.IsProxied(node.GetInstanceId());
        float baseShadowReach = ComputeBaseShadowReach(effectiveExtent, isInterior, canCastShadow);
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
            itemLongestExtent: effectiveExtent,
            baseShadowReach: baseShadowReach);
    }

    private static float ComputeBaseShadowReach(float effectiveExtent, bool isInterior, bool canCastShadow)
    {
        if (isInterior || !canCastShadow)
        {
            return 0f;
        }

        return effectiveExtent >= 8.0f
            ? 1000.0f
            : Refii.Lighting.Engine_ShadowReach.CalculateShadowReach(effectiveExtent, 1.0f);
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
                    Engine_VisibilityOracle.SetShadowMetadata(
                        e.OracleSlot,
                        isInterior ? 0f : e.BaseShadowReach,
                        isInterior);
                    Entries[i] = e;
                    _entriesStructureVersion++;
                    _hasLastTick = false;
                }
                break;
            }
        }
    }

    /// <summary>
    /// Updates cached layer metadata for an already-registered static prop after an external system
    /// modifies <see cref="VisualInstance3D.Layers"/>, and forces the next tick to re-apply Hi-Z layer masking.
    /// </summary>
    public static void NotifyLayersChanged(GeometryInstance3D? node, uint newLayers)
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
                e.OriginalLayers = newLayers;
                e.HasOriginalLayers = true;
                e.LayerMaskedForReflection = false;
                e.NeedsReapply = true;
                Entries[i] = e;
                _entriesStructureVersion++;
                _hasLastTick = false;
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

        Refii.Lighting.Engine_ShadowReach.YieldToStaticHiZ(chunk);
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
        bool canCastShadow = chunk.CastShadow != GeometryInstance3D.ShadowCastingSetting.Off ||
            Engine_ShadowProxy.IsProxied(chunk.GetInstanceId());
        float baseShadowReach = ComputeBaseShadowReach(terrainExtent, isInterior: false, canCastShadow);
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
            itemLongestExtent: terrainExtent,
            baseShadowReach: baseShadowReach);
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
        float itemLongestExtent,
        float baseShadowReach)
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

            Engine_VisibilityOracle.SetShadowMetadata(slot, baseShadowReach, isInterior);
            Rid nodeRid = node is VisualInstance3D vi ? vi.GetInstance() : default;

            RegisteredInstanceIds.Add(id);
            Entries.Add(new Entry
            {
                Node = node,
                NodeRid = nodeRid,
                InstanceId = id,
                OracleSlot = slot,
                StaticRecordHash = recordHash,
                IsBatch = isBatch,
                IsTerrain = isTerrain,
                IsInterior = isInterior,
                IsShadowsOnly = isShadowsOnly,
                ItemLongestExtent = itemLongestExtent,
                BaseShadowReach = baseShadowReach,
                LastHiZHidden = false,
                LastCullMode = StaticCullMode.VisibleWithShadow,
                WorldAabb = worldAabb,
                PadMetres = padMetres,
                NearGuardMetres = nearGuardMetres,
                Category = category,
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

        float sunFarDepth = Refii.Lighting.Engine_LevelLighting.ActiveSunShadowDistance;
        float reachScale = Refii.Lighting.Engine_ShadowReach.ReadShadowReachScale();
        Vector3 lightTravel = Refii.Lighting.Engine_LevelLighting.ActiveDirectionalLightTravelWorld;
        bool outdoorsInSunlight = sunFarDepth > 0f && !Refii.Lighting.Engine_LightingFrame.CurrentInterior;

        ulong readbackContentGen = Engine_VisibilityOracle.ReadbackContentGeneration;
        bool readbackFresh = Engine_VisibilityOracle.IsReadbackFresh;
        ulong camViewGen = Engine_VisibilityOracle.CameraViewGeneration;
        int hiddenGen = Engine_StaticWorldRegistry.HiddenGeneration;

        lock (Sync)
        {
            if (Entries.Count == 0)
            {
                _hiddenCount = 0;
                _shadowOnlyCount = 0;
                _shadowSuppressedCount = 0;
                _hasLastTick = false;
                return;
            }

            bool cullerDisabled = !Enabled || Engine_VisibilityOracle.DebugDisableHiZ;
            bool hiZMeshBypass = Engine_VisibilityOracle.IsHiZBypassed;
            bool followGuest = Engine_ReflectionLayer.FollowGuest;
            bool lightChanged = HasMeaningfulLightTravelChange(outdoorsInSunlight, lightTravel, _lastTickLightTravel);
            if (_hasLastTick &&
                !_forceReapplyAll &&
                cullerDisabled == _lastTickDisabled &&
                hiZMeshBypass == _lastTickMeshBypass &&
                readbackContentGen == _lastTickReadbackContentGen &&
                readbackFresh == _lastTickReadbackFresh &&
                camViewGen == _lastTickCamGen &&
                _entriesStructureVersion == _lastTickEntriesVer &&
                hiddenGen == _lastTickHiddenGen &&
                sunFarDepth == _lastTickSunFar &&
                reachScale == _lastTickReachScale &&
                !lightChanged &&
                outdoorsInSunlight == _lastTickOutdoorsSun &&
                followGuest == _lastTickFollowGuest)
            {
                return;
            }

            _hasLastTick = true;
            bool forceReapplyAll = _forceReapplyAll;
            _forceReapplyAll = false;
            _lastTickDisabled = cullerDisabled;
            _lastTickMeshBypass = hiZMeshBypass;
            _lastTickReadbackContentGen = readbackContentGen;
            _lastTickReadbackFresh = readbackFresh;
            _lastTickCamGen = camViewGen;
            _lastTickEntriesVer = _entriesStructureVersion;
            _lastTickHiddenGen = hiddenGen;
            _lastTickSunFar = sunFarDepth;
            _lastTickReachScale = reachScale;
            if (lightChanged || !_lastTickOutdoorsSun && outdoorsInSunlight)
            {
                _lastTickLightTravel = lightTravel;
            }
            _lastTickOutdoorsSun = outdoorsInSunlight;
            _lastTickFollowGuest = followGuest;

            // 1. Prune invalid nodes on a 60-tick cadence instead of crossing 3,000+ native wrappers every changed tick.
            if (--_pruneCountdown <= 0)
            {
                _pruneCountdown = PruneIntervalTicks;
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
            }

            int entryCount = Entries.Count;
            if (entryCount == 0)
            {
                _hiddenCount = 0;
                _shadowOnlyCount = 0;
                _shadowSuppressedCount = 0;
                return;
            }

            if (!cullerDisabled)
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
            int shadowOnly = 0;
            int shadowSuppressed = 0;
            for (int i = 0; i < entryCount; i++)
            {
                Entry e = Entries[i];

                // Never interfere with P4A/P4.1 guest-hidden, place-deduped, or dynamic-promoted static records.
                if ((e.StaticRecordHash != 0u && Engine_StaticWorldRegistry.IsRecordHidden(e.StaticRecordHash)) ||
                    Engine_StaticWorldRegistry.IsNodeHiddenByPlaceDedup(e.InstanceId))
                {
                    if (e.LastHiZHidden || e.LastShadowSuppressed || e.LastCullMode != StaticCullMode.VisibleWithShadow || e.LayerMaskedForReflection)
                    {
                        RestoreEntryVisibleState(ref e);
                        if (e.Node is GeometryInstance3D hiddenGi)
                        {
                            Refii.Models.Engine_ClassicCasters.SetHiZSuppressed(hiddenGi, false);
                        }
                        HiddenInstanceIds.Remove(e.InstanceId);
                        e.LastHiZHidden = false;
                        e.LastShadowSuppressed = false;
                        e.LastCullMode = StaticCullMode.VisibleWithShadow;
                        Entries[i] = e;
                    }

                    continue;
                }

                if (e.IsShadowsOnly)
                {
                    bool shouldHideProxy = !cullerDisabled && outdoorsInSunlight && !_batchSunVisible[i];
                    if (shouldHideProxy != e.LastHiZHidden)
                    {
                        if (GodotObject.IsInstanceValid(e.Node) && e.Node.Visible == shouldHideProxy)
                        {
                            e.Node.Visible = !shouldHideProxy;
                        }
                        e.LastHiZHidden = shouldHideProxy;
                        e.LastShadowSuppressed = shouldHideProxy;
                        e.LastCullMode = shouldHideProxy ? StaticCullMode.FullyCulled : StaticCullMode.VisibleWithShadow;
                        if (shouldHideProxy)
                        {
                            ShadowSuppressedIds.Add(e.InstanceId);
                        }
                        else
                        {
                            ShadowSuppressedIds.Remove(e.InstanceId);
                        }
                        Entries[i] = e;
                    }

                    if (shouldHideProxy)
                    {
                        shadowSuppressed++;
                    }
                    continue;
                }

                StaticCullMode mode = cullerDisabled
                    ? StaticCullMode.VisibleWithShadow
                    : ResolveStaticCullMode(
                        _batchTiers[i],
                        _batchSunVisible[i],
                        e.IsTerrain,
                        e.IsInterior,
                        outdoorsInSunlight,
                        hiZMeshBypass,
                        cullerDisabled: false);

                bool shouldHideMesh = mode is StaticCullMode.ShadowOnly or StaticCullMode.FullyCulled;
                bool shouldSuppressShadow = mode is StaticCullMode.VisibleNoShadow or StaticCullMode.FullyCulled;
                bool hasProxy = e.HasShadowProxy;
                bool wantLayerMask = !cullerDisabled &&
                    e.NodeRid.IsValid &&
                    e.HasOriginalLayers &&
                    ShouldPreserveReflectionLayer(e.IsInterior, e.OriginalLayers, followGuest, hasProxy, mode);

                if (ShouldReapplyCullMode(
                        mode, e.LastCullMode, wantLayerMask, e.LayerMaskedForReflection,
                        e.NeedsReapply, forceReapplyAll))
                {
                    if (!GodotObject.IsInstanceValid(e.Node))
                    {
                        _pruneCountdown = 0;
                        continue;
                    }
                    ApplyStaticCullMode(ref e, mode, followGuest);
                    if (shouldHideMesh)
                    {
                        HiddenInstanceIds.Add(e.InstanceId);
                    }
                    else
                    {
                        HiddenInstanceIds.Remove(e.InstanceId);
                    }
                    e.LastHiZHidden = shouldHideMesh;
                    e.LastShadowSuppressed = shouldSuppressShadow;
                    e.LastCullMode = mode;
                    e.NeedsReapply = false;
                    if (e.Node is GeometryInstance3D gi)
                    {
                        Refii.Models.Engine_ClassicCasters.SetHiZSuppressed(gi, mode == StaticCullMode.ShadowOnly);
                    }
                    Entries[i] = e;
                }

                if (shouldHideMesh)
                {
                    hidden++;
                }
                if (mode == StaticCullMode.ShadowOnly)
                {
                    shadowOnly++;
                }
                if (shouldSuppressShadow)
                {
                    shadowSuppressed++;
                }
            }

            _hiddenCount = hidden;
            _shadowOnlyCount = shadowOnly;
            _shadowSuppressedCount = shadowSuppressed;
        }
    }

    private static void EnsureProxyAndOriginalCastShadow(ref Entry e)
    {
        if (!e.ProxyLookedUp)
        {
            e.ProxyLookedUp = true;
            if (e.Node is MeshInstance3D mi && Engine_ShadowProxy.ProxyOf(mi) is { } rigidProxy &&
                GodotObject.IsInstanceValid(rigidProxy))
            {
                e.ShadowProxyNode = rigidProxy;
                e.ShadowProxyId = rigidProxy.GetInstanceId();
                e.HasShadowProxy = true;
            }
            else if (e.Node is MultiMeshInstance3D mmi &&
                mmi.GetNodeOrNull<GeometryInstance3D>(Engine_PropShadow.NodeName) is { } batchTwin &&
                GodotObject.IsInstanceValid(batchTwin))
            {
                e.ShadowProxyNode = batchTwin;
                e.ShadowProxyId = batchTwin.GetInstanceId();
                e.HasShadowProxy = true;
            }
        }

        if (!e.NodeRid.IsValid && e.Node is VisualInstance3D vi)
        {
            e.NodeRid = vi.GetInstance();
        }

        if (!e.LayerMaskedForReflection && e.Node is VisualInstance3D layerVi)
        {
            e.OriginalLayers = layerVi.Layers;
            e.HasOriginalLayers = true;
        }

        if (e.ShadowProxyNode is null && !e.HasOriginalCastShadow && e.Node is GeometryInstance3D gi)
        {
            Refii.Lighting.Engine_ShadowReach.YieldToStaticHiZ(gi);
            if (gi.CastShadow != GeometryInstance3D.ShadowCastingSetting.Off &&
                gi.CastShadow != GeometryInstance3D.ShadowCastingSetting.ShadowsOnly)
            {
                e.OriginalCastShadow = gi.CastShadow;
                e.HasOriginalCastShadow = true;
            }
        }
    }

    private static void ApplyStaticCullMode(ref Entry e, StaticCullMode mode, bool followGuest)
    {
        EnsureProxyAndOriginalCastShadow(ref e);

        GeometryInstance3D? proxy = e.ShadowProxyNode;
        bool hasProxy = proxy is not null && GodotObject.IsInstanceValid(proxy);
        bool preserveReflection = e.NodeRid.IsValid &&
            e.HasOriginalLayers &&
            ShouldPreserveReflectionLayer(e.IsInterior, e.OriginalLayers, followGuest, hasProxy, mode);

        if (preserveReflection)
        {
            if (!e.Node.Visible) e.Node.Visible = true;
            RenderingServer.InstanceSetVisible(e.NodeRid, true);
            if (!e.LayerMaskedForReflection)
            {
                RenderingServer.InstanceSetLayerMask(e.NodeRid, Engine_ReflectionLayer.Mask);
                e.LayerMaskedForReflection = true;
            }

            if (hasProxy)
            {
                bool showProxy = mode == StaticCullMode.ShadowOnly;
                if (proxy!.Visible != showProxy) proxy.Visible = showProxy;
                if (showProxy)
                {
                    ShadowSuppressedIds.Remove(e.ShadowProxyId);
                }
                else
                {
                    ShadowSuppressedIds.Add(e.ShadowProxyId);
                }
            }
            else if (e.Node is GeometryInstance3D gi && e.HasOriginalCastShadow)
            {
                if (gi.CastShadow != GeometryInstance3D.ShadowCastingSetting.Off)
                {
                    gi.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
                }
                ShadowSuppressedIds.Add(e.InstanceId);
            }

            return;
        }

        if (e.LayerMaskedForReflection && e.NodeRid.IsValid && e.HasOriginalLayers)
        {
            RenderingServer.InstanceSetLayerMask(e.NodeRid, e.OriginalLayers);
            e.LayerMaskedForReflection = false;
        }

        if (hasProxy)
        {
            switch (mode)
            {
                case StaticCullMode.VisibleWithShadow:
                    if (!e.Node.Visible) e.Node.Visible = true;
                    if (e.LastCullMode == StaticCullMode.ShadowOnly && e.NodeRid.IsValid)
                    {
                        RenderingServer.InstanceSetVisible(e.NodeRid, true);
                    }
                    if (!proxy!.Visible) proxy.Visible = true;
                    ShadowSuppressedIds.Remove(e.ShadowProxyId);
                    break;

                case StaticCullMode.VisibleNoShadow:
                    if (!e.Node.Visible) e.Node.Visible = true;
                    if (e.LastCullMode == StaticCullMode.ShadowOnly && e.NodeRid.IsValid)
                    {
                        RenderingServer.InstanceSetVisible(e.NodeRid, true);
                    }
                    if (proxy!.Visible) proxy.Visible = false;
                    ShadowSuppressedIds.Add(e.ShadowProxyId);
                    break;

                case StaticCullMode.ShadowOnly:
                    if (!e.Node.Visible) e.Node.Visible = true;
                    if (e.NodeRid.IsValid)
                    {
                        RenderingServer.InstanceSetVisible(e.NodeRid, false);
                    }
                    if (!proxy!.Visible) proxy.Visible = true;
                    ShadowSuppressedIds.Remove(e.ShadowProxyId);
                    break;

                case StaticCullMode.FullyCulled:
                    if (e.Node.Visible) e.Node.Visible = false;
                    if (proxy!.Visible) proxy.Visible = false;
                    ShadowSuppressedIds.Add(e.ShadowProxyId);
                    break;
            }

            return;
        }

        if (e.Node is GeometryInstance3D giNorm && e.HasOriginalCastShadow)
        {
            switch (mode)
            {
                case StaticCullMode.VisibleWithShadow:
                    if (!e.Node.Visible) e.Node.Visible = true;
                    if (giNorm.CastShadow != e.OriginalCastShadow) giNorm.CastShadow = e.OriginalCastShadow;
                    ShadowSuppressedIds.Remove(e.InstanceId);
                    break;

                case StaticCullMode.VisibleNoShadow:
                    if (!e.Node.Visible) e.Node.Visible = true;
                    if (giNorm.CastShadow != GeometryInstance3D.ShadowCastingSetting.Off)
                    {
                        giNorm.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
                    }
                    ShadowSuppressedIds.Add(e.InstanceId);
                    break;

                case StaticCullMode.ShadowOnly:
                    if (!e.Node.Visible) e.Node.Visible = true;
                    if (giNorm.CastShadow != GeometryInstance3D.ShadowCastingSetting.ShadowsOnly)
                    {
                        giNorm.CastShadow = GeometryInstance3D.ShadowCastingSetting.ShadowsOnly;
                    }
                    ShadowSuppressedIds.Remove(e.InstanceId);
                    break;

                case StaticCullMode.FullyCulled:
                    if (e.Node.Visible) e.Node.Visible = false;
                    if (giNorm.CastShadow != GeometryInstance3D.ShadowCastingSetting.Off)
                    {
                        giNorm.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
                    }
                    ShadowSuppressedIds.Add(e.InstanceId);
                    break;
            }

            return;
        }

        bool hideNonCaster = mode is StaticCullMode.ShadowOnly or StaticCullMode.FullyCulled;
        if (e.Node.Visible == hideNonCaster)
        {
            e.Node.Visible = !hideNonCaster;
        }
    }

    private static void RestoreEntryVisibleState(ref Entry e)
    {
        if (!GodotObject.IsInstanceValid(e.Node))
        {
            return;
        }

        if (e.LayerMaskedForReflection && e.NodeRid.IsValid && e.HasOriginalLayers)
        {
            RenderingServer.InstanceSetLayerMask(e.NodeRid, e.OriginalLayers);
            e.LayerMaskedForReflection = false;
        }

        if (e.LastCullMode == StaticCullMode.ShadowOnly && e.NodeRid.IsValid && e.Node.Visible)
        {
            RenderingServer.InstanceSetVisible(e.NodeRid, true);
        }

        if (e.ShadowProxyNode is { } proxy && GodotObject.IsInstanceValid(proxy))
        {
            if (!proxy.Visible)
            {
                proxy.Visible = true;
            }
            ShadowSuppressedIds.Remove(e.ShadowProxyId);
        }
        else if (e.HasOriginalCastShadow && e.Node is GeometryInstance3D gi)
        {
            if (gi.CastShadow != e.OriginalCastShadow)
            {
                gi.CastShadow = e.OriginalCastShadow;
            }
            ShadowSuppressedIds.Remove(e.InstanceId);
        }

        if (e.IsShadowsOnly)
        {
            if (!e.Node.Visible)
            {
                e.Node.Visible = true;
            }
            ShadowSuppressedIds.Remove(e.InstanceId);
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
                if (e.LastHiZHidden && !e.Node.Visible)
                {
                    if ((e.StaticRecordHash == 0u || !Engine_StaticWorldRegistry.IsRecordHidden(e.StaticRecordHash)) &&
                        !Engine_StaticWorldRegistry.IsNodeHiddenByPlaceDedup(e.InstanceId))
                    {
                        e.Node.Visible = true;
                    }
                }
                if (e.LastShadowSuppressed || e.LastCullMode == StaticCullMode.ShadowOnly || e.LayerMaskedForReflection)
                {
                    RestoreEntryVisibleState(ref e);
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
                if (e.LastCullMode == StaticCullMode.ShadowOnly && _shadowOnlyCount > 0) _shadowOnlyCount--;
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

    internal static bool ShouldReapplyCullMode(
        StaticCullMode mode,
        StaticCullMode lastCullMode,
        bool wantLayerMask,
        bool layerMaskedForReflection,
        bool needsReapply,
        bool forceReapplyAll) =>
        forceReapplyAll || needsReapply || mode != lastCullMode || wantLayerMask != layerMaskedForReflection;

    /// <summary>Forces the next Hi-Z tick to re-apply visibility/layer states (used after freeze-cam restore).</summary>
    public static void RefreshVisibilityState()
    {
        lock (Sync)
        {
            _forceReapplyAll = true;
            _hasLastTick = false;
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

    /// <summary>Captures active static Hi-Z registrations and restores node visibility before parking a region.</summary>
    public static ParkedEntries? ParkEntries()
    {
        List<ParkedEntryData>? captured = null;
        lock (Sync)
        {
            if (Entries.Count > 0)
            {
                captured = new List<ParkedEntryData>(Entries.Count);
                for (int i = 0; i < Entries.Count; i++)
                {
                    Entry e = Entries[i];
                    if (GodotObject.IsInstanceValid(e.Node))
                    {
                        captured.Add(new ParkedEntryData(
                            e.Node,
                            e.WorldAabb,
                            e.PadMetres,
                            e.NearGuardMetres,
                            e.StaticRecordHash,
                            e.Category,
                            e.IsBatch,
                            e.IsTerrain,
                            e.IsInterior,
                            e.IsShadowsOnly,
                            e.ItemLongestExtent,
                            e.BaseShadowReach));
                    }
                }
            }
        }

        Clear();
        return captured is { Count: > 0 } ? new ParkedEntries(captured) : null;
    }

    /// <summary>Re-registers previously parked static Hi-Z entries when their region remounts.</summary>
    public static void RestoreParkedEntries(ParkedEntries? parked)
    {
        if (Engine_AppRoot.IsTestHost || parked is null || parked.Items.Count == 0)
        {
            return;
        }

        for (int i = 0; i < parked.Items.Count; i++)
        {
            ParkedEntryData item = parked.Items[i];
            if (!GodotObject.IsInstanceValid(item.Node))
            {
                continue;
            }

            RegisterCore(
                item.Node,
                item.WorldAabb,
                item.PadMetres,
                item.NearGuardMetres,
                item.StaticRecordHash,
                item.Category,
                item.IsBatch,
                item.IsTerrain,
                item.IsInterior,
                item.IsShadowsOnly,
                item.ItemLongestExtent,
                item.BaseShadowReach);
        }

        RefreshVisibilityState();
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
                if (e.LastHiZHidden && GodotObject.IsInstanceValid(e.Node) && !e.Node.Visible)
                {
                    if ((e.StaticRecordHash == 0u || !Engine_StaticWorldRegistry.IsRecordHidden(e.StaticRecordHash)) &&
                        !Engine_StaticWorldRegistry.IsNodeHiddenByPlaceDedup(e.InstanceId))
                    {
                        e.Node.Visible = true;
                    }
                }
                if (GodotObject.IsInstanceValid(e.Node))
                {
                    RestoreEntryVisibleState(ref e);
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
            _shadowOnlyCount = 0;
            _shadowSuppressedCount = 0;
        }
    }
}
