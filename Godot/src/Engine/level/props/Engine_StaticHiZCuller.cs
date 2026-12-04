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
    public const float PropAabbPadMetres = 0.40f;
    public const float TerrainAabbPadMetres = 1.00f;
    public const float PropNearGuardMetres = 8.0f;
    public const float PrimaryTerrainNearGuardMetres = 100.0f;
    public const float AdjacentTerrainNearGuardMetres = 60.0f;
    public const float MinCullableExtentMetres = 0.50f;
    public const float StaticFarDistanceMetres = 10_000.0f;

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
        public bool LastHiZHidden;
    }

    private static readonly object Sync = new();
    private static readonly List<Entry> Entries = new(1024);
    private static readonly HashSet<ulong> RegisteredInstanceIds = new();

    private static int _trackedProps;
    private static int _trackedBatches;
    private static int _trackedTerrain;
    private static int _hiddenCount;

    /// <summary>
    /// Returns true when a static node must stay exempt from Hi-Z hiding so it remains in the depth
    /// pre-pass as an occluder (preventing depth-buffer feedback oscillation) or uses another culler.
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

        string lower = (modelPath ?? string.Empty).Replace('\\', '/').ToLowerInvariant();
        if (lower.Length == 0)
        {
            return false;
        }

        // Interior shells live behind outer walls and should be culled when standing outdoors.
        if (Engine_PropStreamer.IsInteriorMeshPath(lower))
        {
            return false;
        }

        // Primary building exteriors stay in the depth buffer to occlude everything behind them.
        if (Engine_PropStreamer.IsBuildingPath(lower, maxExtent))
        {
            return true;
        }

        return false;
    }

    /// <summary>Registers a streamed static prop single or MultiMesh batch with GPU Hi-Z.</summary>
    public static void RegisterProp(
        GeometryInstance3D node,
        string? modelPath,
        Aabb worldAabb,
        bool isBatch,
        uint recordHash = 0,
        bool isIndirectFoliage = false)
    {
        if (Engine_AppRoot.IsTestHost || !GodotObject.IsInstanceValid(node))
        {
            return;
        }

        bool isShadowsOnly = node.CastShadow == GeometryInstance3D.ShadowCastingSetting.ShadowsOnly;
        if (ShouldExemptFromStaticHiZ(modelPath, worldAabb.Size, isShadowsOnly, isIndirectFoliage, isTerrain: false))
        {
            return;
        }

        RegisterCore(
            node,
            worldAabb,
            PropAabbPadMetres,
            PropNearGuardMetres,
            recordHash,
            isBatch: isBatch,
            isTerrain: false);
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
        RegisterCore(
            chunk,
            worldAabb,
            TerrainAabbPadMetres,
            nearGuard,
            recordHash: 0u,
            isBatch: false,
            isTerrain: true);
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
        bool isBatch,
        bool isTerrain)
    {
        ulong id = node.GetInstanceId();
        lock (Sync)
        {
            if (RegisteredInstanceIds.Contains(id))
            {
                return;
            }

            Vector3 halfExtents = (worldAabb.Size * 0.5f) + new Vector3(padMetres, padMetres, padMetres);
            int slot = Engine_VisibilityOracle.Register(
                Engine_VisibilityOracle.VisibilityCategory.Prop,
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
        }
    }

    /// <summary>
    /// Applies conservative Hi-Z occlusion results to tracked static nodes via dirty-only <see cref="Node3D.Visible"/> writes.
    /// Pauses automatically during Freeze Culling View and never unhides P4A guest-hidden records.
    /// </summary>
    public static void Tick()
    {
        if (Engine_AppRoot.IsTestHost || Engine_CullingAudit.FreezeFreeCamActive)
        {
            return;
        }

        lock (Sync)
        {
            if (Entries.Count == 0)
            {
                _hiddenCount = 0;
                return;
            }

            bool bypass = !Enabled || Engine_VisibilityOracle.DebugDisableHiZ || Engine_VisibilityOracle.IsHiZBypassed;
            int hidden = 0;
            int i = 0;
            while (i < Entries.Count)
            {
                Entry e = Entries[i];
                if (!GodotObject.IsInstanceValid(e.Node))
                {
                    Engine_VisibilityOracle.Unregister(e.OracleSlot);
                    RegisteredInstanceIds.Remove(e.InstanceId);
                    DecrementCategoryCount(in e);
                    int last = Entries.Count - 1;
                    Entries[i] = Entries[last];
                    Entries.RemoveAt(last);
                    continue;
                }

                // Never interfere with P4A guest-hidden or dynamic-promoted static records.
                if (e.StaticRecordHash != 0u && Engine_StaticWorldRegistry.IsRecordHidden(e.StaticRecordHash))
                {
                    if (e.LastHiZHidden)
                    {
                        e.LastHiZHidden = false;
                        Entries[i] = e;
                    }

                    i++;
                    continue;
                }

                bool shouldHide;
                if (bypass)
                {
                    shouldHide = false;
                }
                else
                {
                    Engine_VisibilityOracle.VisibilityTier tier = Engine_VisibilityOracle.Query(e.OracleSlot);
                    shouldHide = tier == Engine_VisibilityOracle.VisibilityTier.Occluded;
                }

                if (shouldHide != e.LastHiZHidden)
                {
                    e.Node.Visible = !shouldHide;
                    e.LastHiZHidden = shouldHide;
                    Entries[i] = e;
                }

                if (shouldHide)
                {
                    hidden++;
                }

                i++;
            }

            _hiddenCount = hidden;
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
            for (int i = 0; i < Entries.Count; i++)
            {
                Entry e = Entries[i];
                if (e.LastHiZHidden && GodotObject.IsInstanceValid(e.Node))
                {
                    if (e.StaticRecordHash == 0u || !Engine_StaticWorldRegistry.IsRecordHidden(e.StaticRecordHash))
                    {
                        e.Node.Visible = true;
                    }
                }

                Engine_VisibilityOracle.Unregister(e.OracleSlot);
            }

            Entries.Clear();
            RegisteredInstanceIds.Clear();
            _trackedProps = 0;
            _trackedBatches = 0;
            _trackedTerrain = 0;
            _hiddenCount = 0;
        }
    }
}
