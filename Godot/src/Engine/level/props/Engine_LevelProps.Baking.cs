using System;
using System.Collections.Generic;
using Godot;
using Refii.Gdb;
using Refii.Models;

namespace Refii.Level;

public static partial class Engine_LevelProps
{

    /// <summary>
    /// Writes the record → layer map onto the props container.
    ///
    /// IT RIDES ON THE NODE because the consumer is downstream of the build and has nothing but
    /// the region. `Engine_StaticTwins` decides, every half second, whether the region's copy of
    /// a record should be visible; without the layer it was left inferring that from whether the
    /// entity turned up in a walk of guest memory, and absence from a walk is not a statement.
    ///
    /// The whole `.save` set is stored, not just the placements that drew something — a record
    /// with no prop costs two array slots and its absence would read as "no layer known", which
    /// is the ambiguity this exists to remove.
    /// </summary>
    private static void StoreLayerMap(Node3D container, List<SaveEntity> saveEntities)
    {
        var records = new long[saveEntities.Count];
        var keys = new long[saveEntities.Count];
        var alwaysOn = new HashSet<uint>();

        for (int i = 0; i < saveEntities.Count; i++)
        {
            SaveEntity entity = saveEntities[i];
            records[i] = entity.Record;
            keys[i] = entity.LayerHash;
            if (entity.LayerAlwaysOn && entity.LayerHash != 0)
            {
                alwaysOn.Add(entity.LayerHash);
            }
        }

        var alwaysOnKeys = new long[alwaysOn.Count];
        int at = 0;
        foreach (uint key in alwaysOn)
        {
            alwaysOnKeys[at++] = key;
        }

        container.SetMeta(LayerRecordsMeta, records);
        container.SetMeta(LayerKeysMeta, keys);
        container.SetMeta(AlwaysOnLayersMeta, alwaysOnKeys);
    }

}
