using System;
using System.Collections.Generic;
using Godot;
using Refii.Core;

namespace Refii.Entities;

/// <summary>
/// The levers on RIGID entity props (crates, stall parts, bottles, railings: an entity node with no
/// rig, GameEntities' unrigged set, and the entity batches that stand for the still ones):
/// `android_entity_batches`, `android_entity_batch_cell_metres`, `android_entity_prop_lod_bias` and
/// `android_entity_prop_distance_scale`. Characters are left alone (Engine_CharacterLevers has theirs).
/// </summary>
public static class Engine_EntityPropLevers
{
    public const string BatchesKey = "android_entity_batches";

    public const string CellKey = "android_entity_batch_cell_metres";

    public const string LodBiasKey = "android_entity_prop_lod_bias";

    public const string DistanceKey = "android_entity_prop_distance_scale";

    public const string Auto = "auto";
    public const string Off = "off";
    public const string On = "on";
    public const string Cells = "cells";

    /// <summary>The cell `cells` batches by unless set.</summary>
    public const float DefaultCellMetres = 24f;

    public const float MinCellMetres = 4f;

    /// <summary>Upstream's own cell: past it `cells` is `on`.</summary>
    public const float MaxCellMetres = Refii.Level.Engine_LevelProps.BatchCellMetres * 2f;

    /// <summary>What a stated mode reads as; anything else is <see cref="Auto"/>. Pure.</summary>
    public static string Mode(IReadOnlyDictionary<string, string> values)
    {
        string mode = Engine_RefiiConfig.String(values, BatchesKey, Auto).ToLowerInvariant();
        return mode is Off or On or Cells ? mode : Auto;
    }

    /// <summary>The cell size the configuration asks for, held to <see cref="MinCellMetres"/>..<see cref="MaxCellMetres"/>. Pure.</summary>
    public static float WantedCell(IReadOnlyDictionary<string, string> values)
    {
        float metres = Engine_RefiiConfig.Float(values, CellKey, DefaultCellMetres);
        return float.IsFinite(metres) && metres > 0f ? Math.Clamp(metres, MinCellMetres, MaxCellMetres) : DefaultCellMetres;
    }

    /// <summary>The bias the configuration asks for: 1 unless set, held to 0.1..4. Pure.</summary>
    public static float WantedBias(IReadOnlyDictionary<string, string> values)
    {
        float bias = Engine_RefiiConfig.Float(values, LodBiasKey, 1f);
        return float.IsFinite(bias) && bias > 0f ? Math.Clamp(bias, 0.1f, 4f) : 1f;
    }

    /// <summary>The distance scale the configuration asks for: 1 unless set, held to 0.25..2. Pure.</summary>
    public static float WantedDistance(IReadOnlyDictionary<string, string> values)
    {
        float scale = Engine_RefiiConfig.Float(values, DistanceKey, 1f);
        return float.IsFinite(scale) && scale > 0f ? Math.Clamp(scale, 0.25f, 2f) : 1f;
    }

    /// <summary>
    /// Tight cell edge used in Auto mode when occlusion culling is enabled so runtime entity
    /// batches never span entire streets and defeat occlusion culling.
    /// </summary>
    public const float OcclusionCellMetres = 16f;

    /// <summary>
    /// Whether batches are on and the cell they key by, for a mode and the lean-modern state:
    /// auto is off under lean modern and upstream's otherwise; on is upstream's 64 m. Pure.
    /// </summary>
    public static (bool Enabled, float CellMetres) Batching(string mode, bool leanModern, float cellMetres) => mode switch
    {
        Off => (false, MaxCellMetres),
        On => (true, MaxCellMetres),
        Cells => (true, cellMetres),
        _ => (!leanModern, MaxCellMetres),
    };

    /// <summary>
    /// Renderer- and occlusion-aware batching policy: permanently disabled once P4A retires
    /// <see cref="Engine_EntityBatches"/>; otherwise tightens Auto cells to 16 m when occlusion
    /// culling is active so batches stay occlusion-friendly. Pure.
    /// </summary>
    public static (bool Enabled, float CellMetres, int MinInstances) Batching(
        string mode, bool leanModern, float cellMetres, bool occlusionEnabled, bool forwardPlus, bool retiredByP4A = false)
    {
        if (retiredByP4A)
        {
            return (false, DefaultCellMetres, 1);
        }

        (bool enabled, float cell) = Batching(mode, leanModern, cellMetres);
        if (!enabled)
        {
            return (false, cell, 1);
        }

        if (mode == Auto && occlusionEnabled)
        {
            cell = OcclusionCellMetres;
        }

        int minInstances = forwardPlus && occlusionEnabled ? 4 : 1;
        return (true, cell, minInstances);
    }

    private static float _bias = float.NaN, _distance = float.NaN;
    private static bool _hooked, _rangesOwed, _batchingOwed, _biasNonNeutral;
    private static (bool Enabled, float CellMetres)? _pendingBatching;
    private static ulong _tickedFrame = ulong.MaxValue;

    /// <summary>The rigid props' lod_bias in force (default 1).</summary>
    public static float LodBias
    {
        get
        {
            Load();
            return _bias;
        }
    }

    /// <summary>The rigid props' distance scale in force (default 1).</summary>
    public static float DistanceScale
    {
        get
        {
            Load();
            return _distance;
        }
    }

    private static void Load()
    {
        if (!float.IsNaN(_bias) && !float.IsNaN(_distance))
        {
            return;
        }

        if (Engine_AppRoot.IsTestHost)
        {
            _bias = 1f;
            _distance = 1f;
            Hook();
            return;
        }

        float bias = 1f, distance = 1f;
        try
        {
            IReadOnlyDictionary<string, string> values = Engine_RefiiConfig.Read(out _);
            bias = WantedBias(values);
            distance = WantedDistance(values);
        }
        catch (Exception)
        {
            (bias, distance) = (1f, 1f);
        }

        _bias = bias;
        _distance = distance;
        Hook();
    }

    private static void Hook()
    {
        if (_hooked)
        {
            return;
        }

        _hooked = true;
        Engine_RefiiConfig.OnConfigChanged += (name, _) =>
        {
            if (string.Equals(name, LodBiasKey, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, DistanceKey, StringComparison.OrdinalIgnoreCase))
            {
                _bias = _distance = float.NaN;
                _rangesOwed = true;
            }
            else if (string.Equals(name, BatchesKey, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, CellKey, StringComparison.OrdinalIgnoreCase))
            {
                _batchingOwed = true;
            }
        };
    }

    /// <summary>
    /// The batching the configuration asks for, at start (where lean modern used to turn batches off). Main thread.
    /// </summary>
    public static void ApplyBatching()
    {
        (bool enabled, float cell, int minInstances) = WantedBatching();
        Engine_EntityBatches.Enabled = enabled;
        Engine_EntityBatches.CellMetres = cell;
        Engine_EntityBatches.MinInstancesPerCell = minInstances;
        Hook();
    }

    private static (bool Enabled, float CellMetres, int MinInstances) WantedBatching()
    {
        bool occlusion = Refii.Level.Engine_BuildingOccluders.Enabled;
        bool forwardPlus = !Refii.Core.Engine_Platform.IsMobileRenderer;
        bool retired = Engine_EntityBatches.RetiredByStaticWorldOwnership ||
            Engine_StaticWorldRegistry.ShouldRetireEntityBatches;
        try
        {
            IReadOnlyDictionary<string, string> values = Engine_RefiiConfig.Read(out _);
            return Batching(Mode(values), Refii.Lighting.Engine_LeanModern.Fx, WantedCell(values), occlusion, forwardPlus, retired);
        }
        catch (Exception)
        {
            return Batching(Auto, Refii.Lighting.Engine_LeanModern.Fx, DefaultCellMetres, occlusion, forwardPlus, retired);
        }
    }

    /// <summary>
    /// A rigid prop's (or its batch's) range and level bias: the shared range rule at
    /// <see cref="DistanceScale"/>, then <see cref="LodBias"/> on it and its cast-only twin. Main thread.
    /// </summary>
    public static void ApplyVisibilityRange(GeometryInstance3D node, Mesh mesh)
    {
        Refii.Level.Engine_PropStreamer.ApplyVisibilityRange(node, mesh, DistanceScale);
        float bias = LodBias;
        if (bias != 1f)
        {
            _biasNonNeutral = true;
        }

        if (node.LodBias != bias)
        {
            node.LodBias = bias;
        }

        if ((bias != 1f || _biasNonNeutral) &&
            node.GetNodeOrNull<GeometryInstance3D>(Engine_ShadowProxy.NodeName) is { } twin &&
            twin.LodBias != bias)
        {
            twin.LodBias = bias;
        }
    }

    /// <summary>One frame's catch-up after a live change, from the host's per-frame tick. Main thread.</summary>
    public static void Tick()
    {
        if (!_rangesOwed && !_batchingOwed && _pendingBatching is null)
        {
            return;
        }

        ulong frame = Engine.GetProcessFrames();
        if (frame == _tickedFrame)
        {
            return;
        }

        _tickedFrame = frame;
        if (_rangesOwed)
        {
            _rangesOwed = false;
            Refii.Game.GameEntities.Current?.UpdateAllVisibilityRanges();
        }

        if (_batchingOwed)
        {
            _batchingOwed = false;
            (bool enabled, float cell, int minInstances) = WantedBatching();
            Engine_EntityBatches.MinInstancesPerCell = minInstances;
            if (!enabled || Engine_EntityBatches.Batched == 0 ||
                cell == Engine_EntityBatches.CellMetres)
            {
                // Off (the feed empties the batches at its next walk), or nothing batched at the old size.
                Engine_EntityBatches.Enabled = enabled;
                Engine_EntityBatches.CellMetres = cell;
                _pendingBatching = null;
            }
            else
            {
                // A new size: every prop back to its node first, then batched again at the new size.
                Engine_EntityBatches.Enabled = false;
                _pendingBatching = (enabled, cell);
            }
        }
        else if (_pendingBatching is { } pending && Engine_EntityBatches.Batched == 0)
        {
            Engine_EntityBatches.CellMetres = pending.CellMetres;
            Engine_EntityBatches.Enabled = pending.Enabled;
            _pendingBatching = null;
        }
    }

    /// <summary>For `charcensus`: the rigid levers and the batches standing.</summary>
    public static Dictionary<string, object?> Census()
    {
        string mode = Auto;
        try
        {
            mode = Mode(Engine_RefiiConfig.Read(out _));
        }
        catch (Exception)
        {
        }

        return new Dictionary<string, object?>
        {
            [BatchesKey] = mode,
            ["batchesEnabled"] = Engine_EntityBatches.Enabled,
            [CellKey] = Engine_EntityBatches.CellMetres,
            ["batched"] = Engine_EntityBatches.Batched,
            ["batches"] = Engine_EntityBatches.Batches,
            ["promotions"] = Engine_EntityBatches.Promotions,
            ["demotions"] = Engine_EntityBatches.Demotions,
            [LodBiasKey] = LodBias,
            [DistanceKey] = DistanceScale,
        };
    }
}
