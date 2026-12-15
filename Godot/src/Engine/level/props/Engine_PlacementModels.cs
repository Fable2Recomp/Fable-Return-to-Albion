using System;
using System.Collections.Generic;
using Godot;
using Refii.Gdb;

namespace Refii.Level;

/// <summary>
/// Resolves and queries every model path associated with a <see cref="GdbPlacement"/> entity,
/// independent of static-mesh batching eligibility (skeletal/animated fixtures, zero-draw-distance
/// placements, and multi-model entity clones).
/// </summary>
public static class Engine_PlacementModels
{
    /// <summary>
    /// Maps each placement record hash to all distinct model paths resolved for its placements in
    /// encounter order.
    /// </summary>
    public sealed class PlacementModelMap
    {
        private readonly Dictionary<uint, List<string>> _modelsByHash = new();

        public int Count => _modelsByHash.Count;

        public void Add(uint placementHash, string? modelPath)
        {
            if (string.IsNullOrEmpty(modelPath))
            {
                return;
            }

            if (!_modelsByHash.TryGetValue(placementHash, out List<string>? list))
            {
                list = new List<string>(1);
                _modelsByHash[placementHash] = list;
            }
            else
            {
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i].Equals(modelPath, StringComparison.OrdinalIgnoreCase))
                    {
                        return;
                    }
                }
            }

            list.Add(modelPath);
        }

        public bool TryGetModels(uint placementHash, out IReadOnlyList<string> models)
        {
            if (_modelsByHash.TryGetValue(placementHash, out List<string>? list) && list.Count != 0)
            {
                models = list;
                return true;
            }

            models = Array.Empty<string>();
            return false;
        }

        public bool TryGetPrimary(uint placementHash, out string model)
        {
            if (_modelsByHash.TryGetValue(placementHash, out List<string>? list) && list.Count != 0)
            {
                model = list[0];
                return true;
            }

            model = string.Empty;
            return false;
        }

        public Dictionary<uint, string> ToPrimaryDictionary()
        {
            var dict = new Dictionary<uint, string>(_modelsByHash.Count);
            foreach (KeyValuePair<uint, List<string>> kv in _modelsByHash)
            {
                if (kv.Value.Count != 0)
                {
                    dict[kv.Key] = kv.Value[0];
                }
            }

            return dict;
        }
    }

    /// <summary>
    /// Builds a complete entity-to-model map across <paramref name="placements"/> without
    /// static-prop filtering so lights and FX always resolve dummy points on skeletal/animated
    /// fixtures, zero-draw-distance entities, and multi-model entity clones.
    /// </summary>
    public static PlacementModelMap Build(IReadOnlyList<GdbPlacement> placements)
    {
        var map = new PlacementModelMap();
        for (int i = 0; i < placements.Count; i++)
        {
            GdbPlacement placement = placements[i];
            if (placement.ModelPathHash == 0u)
            {
                continue;
            }

            string? modelPath = Engine_PropModelIndex.Resolve(
                placement.ModelPathHash, Array.Empty<string>());
            if (!string.IsNullOrEmpty(modelPath))
            {
                map.Add(placement.Hash, modelPath);
            }
        }

        return map;
    }

    /// <summary>Wraps a legacy single-model-per-entity dictionary in a <see cref="PlacementModelMap"/>.</summary>
    public static PlacementModelMap FromDictionary(Dictionary<uint, string>? modelPaths)
    {
        var map = new PlacementModelMap();
        if (modelPaths is null || modelPaths.Count == 0)
        {
            return map;
        }

        foreach (KeyValuePair<uint, string> kv in modelPaths)
        {
            map.Add(kv.Key, kv.Value);
        }

        return map;
    }

    /// <summary>
    /// Searches <paramref name="modelPaths"/> and their companion meshes for <paramref name="dummy"/>,
    /// appending every matching occurrence from the first model (or companion) that defines it into
    /// <paramref name="results"/>.
    /// </summary>
    public static int ResolveAllDummies(
        IReadOnlyList<string>? modelPaths, string dummy, List<Transform3D> results)
    {
        if (modelPaths is null || modelPaths.Count == 0 || string.IsNullOrEmpty(dummy))
        {
            return 0;
        }

        HashSet<string>? visited = modelPaths.Count > 1
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : null;

        for (int i = 0; i < modelPaths.Count; i++)
        {
            string modelPath = modelPaths[i];
            if (string.IsNullOrEmpty(modelPath) || (visited is not null && !visited.Add(modelPath)))
            {
                continue;
            }

            int count = Engine_LevelFx.ResolveAllDummyTransforms(modelPath, dummy, results);
            if (count > 0)
            {
                return count;
            }

            string companion = Engine_LevelProps.CompanionPath(modelPath);
            if (companion.Length != 0 &&
                !companion.Equals(modelPath, StringComparison.OrdinalIgnoreCase) &&
                (visited is null || visited.Add(companion)))
            {
                count = Engine_LevelFx.ResolveAllDummyTransforms(companion, dummy, results);
                if (count > 0)
                {
                    return count;
                }
            }
        }

        return 0;
    }

    /// <summary>
    /// Resolves the first matching transform for <paramref name="dummy"/> across
    /// <paramref name="modelPaths"/> and their companion meshes.
    /// </summary>
    public static bool TryResolveFirstDummy(
        IReadOnlyList<string>? modelPaths,
        string dummy,
        out Transform3D transform,
        out string resolvedModel,
        out bool fromCompanion)
    {
        transform = Transform3D.Identity;
        resolvedModel = string.Empty;
        fromCompanion = false;

        if (modelPaths is null || modelPaths.Count == 0 || string.IsNullOrEmpty(dummy))
        {
            return false;
        }

        HashSet<string>? visited = modelPaths.Count > 1
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : null;

        for (int i = 0; i < modelPaths.Count; i++)
        {
            string modelPath = modelPaths[i];
            if (string.IsNullOrEmpty(modelPath) || (visited is not null && !visited.Add(modelPath)))
            {
                continue;
            }

            if (Engine_LevelFx.TryDummyTransform(modelPath, dummy, out transform))
            {
                resolvedModel = modelPath;
                fromCompanion = false;
                return true;
            }

            string companion = Engine_LevelProps.CompanionPath(modelPath);
            if (companion.Length != 0 &&
                !companion.Equals(modelPath, StringComparison.OrdinalIgnoreCase) &&
                (visited is null || visited.Add(companion)) &&
                Engine_LevelFx.TryDummyTransform(companion, dummy, out transform))
            {
                resolvedModel = companion;
                fromCompanion = true;
                return true;
            }
        }

        return false;
    }
}
