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

    /// <summary>Level records carrying 0x9B41D00A stripped component hashes must keep templates stripped across globals.gdb.</summary>
    [TestCase]
    public void SupplementalModelsRespectStrippedStaticMeshComponent()
    {
        var levelDb = new GdbPatchDatabase();
        var instance = new GdbPatchEntry(Instance, 1);
        instance.Properties.Add(new(GdbView.HashParent, GdbFieldType.Reference, Template));
        instance.Properties.Add(new(GdbHash.Position, GdbFieldType.Reference, Position));
        instance.Properties.Add(new(0x9B41D00Au, GdbFieldType.Reference, GdbHash.StaticMeshComponent));
        levelDb.Entries.Add(instance);

        var pos = new GdbPatchEntry(Position, 1);
        foreach (uint axis in new[] { GdbView.HashVecX, GdbView.HashVecY, GdbView.HashVecZ })
        {
            pos.Properties.Add(new(axis, GdbFieldType.Float, 0));
        }
        levelDb.Entries.Add(pos);

        AssertThat(GdbView.TryParse(GdbWriter.Serialize(levelDb), out GdbView levelView, out _)).IsTrue();

        var placements = Engine_GdbPlacements.Parse(levelView, new List<KeyValuePair<uint, string>> { new(Instance, "GeneratedEntity32") });
        var supplemental = new List<GdbView> { MakeView(includeTemplate: true, clear: false) };
        Engine_LevelProps.AugmentPlacementModelHashes(placements, supplemental, new PropBuildStats());
        AssertThat(placements.Count).IsEqual(1);
        AssertThat(placements[0].ModelPathHash).IsEqual(0u);

        // Separate non-stripped component on the template still resolves normally.
        var multiPlacements = Engine_GdbPlacements.Parse(levelView, new List<KeyValuePair<uint, string>> { new(Instance, "GeneratedEntityMulti") });
        var multiSupplemental = new List<GdbView> { MakeView(includeTemplate: true, clear: false, multiple: true) };
        Engine_LevelProps.AugmentPlacementModelHashes(multiPlacements, multiSupplemental, new PropBuildStats());
        AssertThat(multiPlacements.Count).IsEqual(1);
        AssertThat(multiPlacements[0].ModelPathHash).IsEqual(0x4004u);
    }

    /// <summary>A child record re-declaring StaticMeshComponent must override an ancestor that stripped it.</summary>
    [TestCase]
    public void ChildStaticMeshOverridesAncestorStrip()
    {
        const uint grandparentId = 0x5001, parentId = 0x5002, childId = 0x5003;
        const uint gpMeshId = 0x5011, childMeshId = 0x5012;
        const uint modelA = 0x6001, modelB = 0x6002;

        var db = new GdbPatchDatabase();
        var pos = new GdbPatchEntry(Position, 1);
        foreach (uint axis in new[] { GdbView.HashVecX, GdbView.HashVecY, GdbView.HashVecZ })
        {
            pos.Properties.Add(new(axis, GdbFieldType.Float, 0));
        }
        db.Entries.Add(pos);

        var gp = new GdbPatchEntry(grandparentId, 1);
        gp.Properties.Add(new(GdbHash.StaticMeshComponent, GdbFieldType.Reference, gpMeshId));
        db.Entries.Add(gp);

        var gpMesh = new GdbPatchEntry(gpMeshId, 1);
        gpMesh.Properties.Add(new(GdbHash.ModelFile, GdbFieldType.String, modelA));
        db.Entries.Add(gpMesh);

        var parent = new GdbPatchEntry(parentId, 1);
        parent.Properties.Add(new(GdbView.HashParent, GdbFieldType.Reference, grandparentId));
        parent.Properties.Add(new(0x9B41D00Au, GdbFieldType.Reference, GdbHash.StaticMeshComponent));
        db.Entries.Add(parent);

        var child = new GdbPatchEntry(childId, 1);
        child.Properties.Add(new(GdbView.HashParent, GdbFieldType.Reference, parentId));
        child.Properties.Add(new(GdbHash.Position, GdbFieldType.Reference, Position));
        child.Properties.Add(new(GdbHash.StaticMeshComponent, GdbFieldType.Reference, childMeshId));
        db.Entries.Add(child);

        var childMesh = new GdbPatchEntry(childMeshId, 1);
        childMesh.Properties.Add(new(GdbHash.ModelFile, GdbFieldType.String, modelB));
        db.Entries.Add(childMesh);

        AssertThat(GdbView.TryParse(GdbWriter.Serialize(db), out GdbView view, out _)).IsTrue();
        var placements = Engine_GdbPlacements.Parse(view, new List<KeyValuePair<uint, string>> { new(childId, "ChildProp") });
        AssertThat(placements.Count).IsEqual(1);
        AssertThat(placements[0].ModelPathHash).IsEqual(modelB);
    }

    /// <summary>Supplemental animated-mesh components must propagate HasAnimatedMeshComponent and SkeletonFileHash.</summary>
    [TestCase]
    public void SupplementalAnimatedMeshSetsHasAnimatedMeshAndSkeleton()
    {
        const uint animCompId = 0x7001, animModelHash = 0x7002, skeletonHash = 0x7003;

        var levelDb = new GdbPatchDatabase();
        var instance = new GdbPatchEntry(Instance, 1);
        instance.Properties.Add(new(GdbView.HashParent, GdbFieldType.Reference, Template));
        instance.Properties.Add(new(GdbHash.Position, GdbFieldType.Reference, Position));
        levelDb.Entries.Add(instance);

        var pos = new GdbPatchEntry(Position, 1);
        foreach (uint axis in new[] { GdbView.HashVecX, GdbView.HashVecY, GdbView.HashVecZ })
        {
            pos.Properties.Add(new(axis, GdbFieldType.Float, 0));
        }
        levelDb.Entries.Add(pos);

        var suppDb = new GdbPatchDatabase();
        var template = new GdbPatchEntry(Template, 1);
        template.Properties.Add(new(GdbHash.GraphicAppearanceAnimatedMeshComponent, GdbFieldType.Reference, animCompId));
        suppDb.Entries.Add(template);

        var animComp = new GdbPatchEntry(animCompId, 1);
        animComp.Properties.Add(new(GdbHash.ModelFile, GdbFieldType.String, animModelHash));
        animComp.Properties.Add(new(GdbHash.SkeletonFile, GdbFieldType.String, skeletonHash));
        suppDb.Entries.Add(animComp);

        AssertThat(GdbView.TryParse(GdbWriter.Serialize(levelDb), out GdbView levelView, out _)).IsTrue();
        AssertThat(GdbView.TryParse(GdbWriter.Serialize(suppDb), out GdbView suppView, out _)).IsTrue();

        var placements = Engine_GdbPlacements.Parse(levelView, new List<KeyValuePair<uint, string>> { new(Instance, "QC010_Curtains1") });
        Engine_LevelProps.AugmentPlacementModelHashes(placements, new List<GdbView> { suppView }, new PropBuildStats());
        AssertThat(placements.Count).IsEqual(1);
        AssertThat(placements[0].ModelPathHash).IsEqual(animModelHash);
        AssertThat(placements[0].HasAnimatedMeshComponent).IsTrue();
        AssertThat(placements[0].SkeletonFileHash).IsEqual(skeletonHash);
    }
}
