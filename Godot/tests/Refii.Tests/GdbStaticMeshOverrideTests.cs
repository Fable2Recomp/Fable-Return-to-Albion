using System.Collections.Generic;
using GdUnit4;
using Refii.Gdb;
using Refii.Level;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>A placement can clear its template's static model while keeping the room record.</summary>
[TestSuite]
public sealed class GdbStaticMeshOverrideTests
{
    private const uint Instance = 0x1001, Template = 0x1002, Position = 0x1003;
    private const uint Mesh = 0x2001, TemplateMesh = 0x2002, Model = 0x3001;

    /// <summary>Make a level instance and optionally put the parent in the same database.</summary>
    private static GdbView MakeView(bool includeTemplate, bool clear, bool multiple = false)
    {
        var db = new GdbPatchDatabase();
        GdbPatchEntry Add(uint id)
        {
            var entry = new GdbPatchEntry(id, 1);
            db.Entries.Add(entry);
            return entry;
        }

        var instance = Add(Instance);
        instance.Properties.Add(new(GdbView.HashParent, GdbFieldType.Reference, Template));
        instance.Properties.Add(new(GdbHash.Position, GdbFieldType.Reference, Position));
        instance.Properties.Add(new(GdbHash.StaticMeshComponent, GdbFieldType.Reference, Mesh));
        var pos = Add(Position);
        foreach (uint axis in new[] { GdbView.HashVecX, GdbView.HashVecY, GdbView.HashVecZ })
        {
            pos.Properties.Add(new(axis, GdbFieldType.Float, 0));
        }

        var mesh = Add(Mesh);
        mesh.Properties.Add(new(GdbView.HashParent, GdbFieldType.Reference, TemplateMesh));
        if (clear)
        {
            mesh.Properties.Add(new(GdbHash.ModelFile, GdbFieldType.String, GdbHash.Null));
        }

        if (includeTemplate)
        {
            var template = Add(Template);
            template.Properties.Add(new(GdbHash.StaticMeshComponent, GdbFieldType.Reference, TemplateMesh));
            if (multiple)
            {
                template.Properties.Add(new(GdbHash.StaticMultipleMeshComponent, GdbFieldType.Reference, 0x4001));
                Add(0x4001).Properties.Add(new(GdbHash.StaticMultipleModelList, GdbFieldType.Reference, 0x4002));
                Add(0x4002).Properties.Add(new(GdbHash.StaticMultipleModelSlotA, GdbFieldType.Reference, 0x4003));
                Add(0x4003).Properties.Add(new(GdbHash.ModelFile, GdbFieldType.String, 0x4004));
            }
            Add(TemplateMesh).Properties.Add(new(GdbHash.ModelFile, GdbFieldType.String, Model));
        }

        AssertThat(GdbView.TryParse(GdbWriter.Serialize(db), out var view, out _)).IsTrue();
        return view;
    }

    /// <summary>Supplemental database lookup must preserve an explicit override from the level.</summary>
    [TestCase]
    public void SupplementalModelsRespectTheLevelOverride()
    {
        var supplemental = new List<GdbView> { MakeView(true, false) };
        foreach (bool clear in new[] { true, false })
        {
            var level = MakeView(false, clear);
            var placements = Engine_GdbPlacements.Parse(level, new List<KeyValuePair<uint, string>> { new(Instance, "Room") });
            AssertThat(placements.Count).IsEqual(1);
            Engine_LevelProps.AugmentPlacementModelHashes(placements, supplemental, new PropBuildStats());
            AssertThat(placements[0].ModelPathHash).IsEqual(clear ? 0u : Model);
        }
    }

    /// <summary>An empty static model must leave a separate multi-mesh building intact.</summary>
    [TestCase]
    public void StaticOverrideDoesNotClearAnotherComponent()
    {
        var level = MakeView(false, true);
        var placements = Engine_GdbPlacements.Parse(level, new List<KeyValuePair<uint, string>> { new(Instance, "Cabin") });
        var other = new List<GdbView> { MakeView(true, false, multiple: true) };
        Engine_LevelProps.AugmentPlacementModelHashes(placements, other, new PropBuildStats());
        AssertThat(placements.Count).IsEqual(1);
        AssertThat(placements[0].ModelPathHash).IsEqual(0x4004u);
    }
}
