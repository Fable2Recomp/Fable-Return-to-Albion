namespace Refii.Tests;

using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Gdb;

[TestSuite]
public class GdbPlacementModelResolutionTests
{
    private const uint HashParent = GdbView.HashParent;
    private const uint HashStaticMeshComponent = GdbHash.StaticMeshComponent; // 0x29CF50D1
    private const uint HashModelFile = GdbHash.ModelFile; // 0x0C17DB4E
    private const uint HashRemoveComponent = 0x9B41D00A;

    private const uint QuestItemsBaseId = 0x1A75622B;
    private const uint WineBottleArchetypeId = 0xA2BE8411;
    private const uint WineBottleInstanceId = 0x531CA99D;

    private const uint BaseCompId = 0xC9397216;
    private const uint WineCompId = 0xAAFE166D;

    private const uint Model1Hash = 0x8BD9C5B9;
    private const uint WineBottleModelHash = 0xA3FAFF94;

    [TestCase]
    public void TestChildOverridesParentStaticMeshComponent_AncestorNotCollected()
    {
        var db = new GdbPatchDatabase();

        // 1. Ancestor Component C_base with ModelFile = Model1
        var compBase = new GdbPatchEntry(BaseCompId, 0x01);
        compBase.Properties.Add(new GdbPatchProperty(HashModelFile, GdbFieldType.String, Model1Hash));
        db.Entries.Add(compBase);

        // 2. Ancestor record (QuestItemsBaseId) with StaticMeshComponent = BaseCompId
        var questBase = new GdbPatchEntry(QuestItemsBaseId, 0x01);
        questBase.Properties.Add(new GdbPatchProperty(HashStaticMeshComponent, GdbFieldType.Reference, BaseCompId));
        db.Entries.Add(questBase);

        // 3. Child Component C_wine with ModelFile = WineBottleModel
        var compWine = new GdbPatchEntry(WineCompId, 0x01);
        compWine.Properties.Add(new GdbPatchProperty(HashModelFile, GdbFieldType.String, WineBottleModelHash));
        db.Entries.Add(compWine);

        // 4. Wine bottle archetype with parent = QuestItemsBaseId and StaticMeshComponent = WineCompId
        var wineArch = new GdbPatchEntry(WineBottleArchetypeId, 0x01);
        wineArch.Properties.Add(new GdbPatchProperty(HashParent, GdbFieldType.Reference, QuestItemsBaseId));
        wineArch.Properties.Add(new GdbPatchProperty(HashStaticMeshComponent, GdbFieldType.Reference, WineCompId));
        db.Entries.Add(wineArch);

        // 5. Wine bottle instance with parent = WineBottleArchetypeId and no direct components
        var wineInst = new GdbPatchEntry(WineBottleInstanceId, 0x01);
        wineInst.Properties.Add(new GdbPatchProperty(HashParent, GdbFieldType.Reference, WineBottleArchetypeId));
        db.Entries.Add(wineInst);

        byte[] bytes = GdbWriter.Serialize(db);
        AssertThat(GdbView.TryParse(bytes, out GdbView view, out string error)).IsTrue();

        AssertThat(view.TryLookup(WineBottleInstanceId, out int instIdx)).IsTrue();
        List<uint> models = Engine_GdbPlacements.CollectModelPathHashes(view, instIdx);

        // Must collect ONLY the overriding wine bottle model, NOT the ancestor's model1!
        AssertThat(models.Count).IsEqual(1);
        AssertThat(models[0]).IsEqual(WineBottleModelHash);
        AssertThat(models.Contains(Model1Hash)).IsFalse();
    }

    [TestCase]
    public void TestChildInheritsParentStaticMeshComponent_WhenNoOverride()
    {
        var db = new GdbPatchDatabase();

        // 1. Component with ModelFile
        var comp = new GdbPatchEntry(WineCompId, 0x01);
        comp.Properties.Add(new GdbPatchProperty(HashModelFile, GdbFieldType.String, WineBottleModelHash));
        db.Entries.Add(comp);

        // 2. Parent with StaticMeshComponent
        var parent = new GdbPatchEntry(WineBottleArchetypeId, 0x01);
        parent.Properties.Add(new GdbPatchProperty(HashStaticMeshComponent, GdbFieldType.Reference, WineCompId));
        db.Entries.Add(parent);

        // 3. Child with parent set, no direct appearance
        var child = new GdbPatchEntry(WineBottleInstanceId, 0x01);
        child.Properties.Add(new GdbPatchProperty(HashParent, GdbFieldType.Reference, WineBottleArchetypeId));
        db.Entries.Add(child);

        byte[] bytes = GdbWriter.Serialize(db);
        AssertThat(GdbView.TryParse(bytes, out GdbView view, out string error)).IsTrue();

        AssertThat(view.TryLookup(WineBottleInstanceId, out int childIdx)).IsTrue();
        List<uint> models = Engine_GdbPlacements.CollectModelPathHashes(view, childIdx);

        AssertThat(models.Count).IsEqual(1);
        AssertThat(models[0]).IsEqual(WineBottleModelHash);
    }

    [TestCase]
    public void TestRemoveComponent_StripsInheritedAppearance()
    {
        var db = new GdbPatchDatabase();

        // 1. Component with ModelFile
        var comp = new GdbPatchEntry(WineCompId, 0x01);
        comp.Properties.Add(new GdbPatchProperty(HashModelFile, GdbFieldType.String, WineBottleModelHash));
        db.Entries.Add(comp);

        // 2. Parent with StaticMeshComponent
        var parent = new GdbPatchEntry(WineBottleArchetypeId, 0x01);
        parent.Properties.Add(new GdbPatchProperty(HashStaticMeshComponent, GdbFieldType.Reference, WineCompId));
        db.Entries.Add(parent);

        // 3. Child with RemoveComponent = StaticMeshComponent
        var child = new GdbPatchEntry(WineBottleInstanceId, 0x01);
        child.Properties.Add(new GdbPatchProperty(HashParent, GdbFieldType.Reference, WineBottleArchetypeId));
        child.Properties.Add(new GdbPatchProperty(HashRemoveComponent, GdbFieldType.String, HashStaticMeshComponent));
        db.Entries.Add(child);

        byte[] bytes = GdbWriter.Serialize(db);
        AssertThat(GdbView.TryParse(bytes, out GdbView view, out string error)).IsTrue();

        AssertThat(view.TryLookup(WineBottleInstanceId, out int childIdx)).IsTrue();
        List<uint> models = Engine_GdbPlacements.CollectModelPathHashes(view, childIdx);

        AssertThat(models.Count).IsEqual(0);
    }

    [TestCase]
    public void TestGlobalsGdb_WineBottles_DoNotLeakModel1()
    {
        string path = @"F:\Documents\programming\refii\Godot\build\x86_64\assets\game\data\Globals\globals.gdb";
        if (!File.Exists(path))
        {
            return;
        }

        byte[] bytes = File.ReadAllBytes(path);
        AssertThat(GdbView.TryParse(bytes, out GdbView view, out string error)).IsTrue();

        // 1. Check 0xA2BE8411 (parent of QC055_BottleNoNote 0x531CA99D)
        AssertThat(view.TryLookup(WineBottleArchetypeId, out int bottle1Idx)).IsTrue();
        List<uint> bottle1Models = Engine_GdbPlacements.CollectModelPathHashes(view, bottle1Idx);
        AssertThat(bottle1Models.Count).IsEqual(1);
        AssertThat(bottle1Models[0]).IsEqual(WineBottleModelHash);
        AssertThat(bottle1Models.Contains(Model1Hash)).IsFalse();

        // 2. Check 0x7CF24F3B (parent of QC055_Bottle 0x5E5A29C4)
        uint bottle2ArchetypeId = 0x7CF24F3B;
        uint bottle2ModelHash = 0x7D892008;
        AssertThat(view.TryLookup(bottle2ArchetypeId, out int bottle2Idx)).IsTrue();
        List<uint> bottle2Models = Engine_GdbPlacements.CollectModelPathHashes(view, bottle2Idx);
        AssertThat(bottle2Models.Count).IsEqual(1);
        AssertThat(bottle2Models[0]).IsEqual(bottle2ModelHash);
        AssertThat(bottle2Models.Contains(Model1Hash)).IsFalse();
        AssertThat(bottle2Models.Contains(WineBottleModelHash)).IsFalse();

        // 3. Check 0x1A75622B (Quest & Story Items Base itself still retains its own direct model)
        AssertThat(view.TryLookup(QuestItemsBaseId, out int questBaseIdx)).IsTrue();
        List<uint> questBaseModels = Engine_GdbPlacements.CollectModelPathHashes(view, questBaseIdx);
        AssertThat(questBaseModels.Count).IsEqual(1);
        AssertThat(questBaseModels[0]).IsEqual(Model1Hash);
    }

    [TestCase]
    public void TestPhysicsSimpleScaledAndPortalComponentExtraction()
    {
        var db = new GdbPatchDatabase();

        const uint parentCompId = 0x51000001u;
        const uint childCompId = 0x51000002u;
        const uint posVecId = 0x51000003u;
        const uint rotVecId = 0x51000004u;
        const uint scaleVecId = 0x51000005u;
        const uint meshCompId = 0x51000006u;
        const uint portalCompId = 0x51000007u;
        const uint entityId = 0x51000008u;
        const uint portalOnlyEntityId = 0x51000009u;
        const uint staticModelHash = 0x61000001u;
        const uint portalModelHash = 0x61000002u;

        // World position (149, 102, 126) & unit quaternion rotation (0, 0, 0, 1)
        var posVec = new GdbPatchEntry(posVecId, 0x01);
        posVec.Properties.Add(new GdbPatchProperty(GdbView.HashVecX, GdbFieldType.Float, BitConverter.SingleToUInt32Bits(149f)));
        posVec.Properties.Add(new GdbPatchProperty(GdbView.HashVecY, GdbFieldType.Float, BitConverter.SingleToUInt32Bits(102f)));
        posVec.Properties.Add(new GdbPatchProperty(GdbView.HashVecZ, GdbFieldType.Float, BitConverter.SingleToUInt32Bits(126f)));
        db.Entries.Add(posVec);

        var rotVec = new GdbPatchEntry(rotVecId, 0x01);
        rotVec.Properties.Add(new GdbPatchProperty(GdbView.HashVecW, GdbFieldType.Float, BitConverter.SingleToUInt32Bits(1f)));
        db.Entries.Add(rotVec);

        // Vec3 Scale = (0.005, 0.005, 0.005) inherited from parent PhysicsSimpleScaledComponent
        var scaleVec = new GdbPatchEntry(scaleVecId, 0x01);
        uint scaleBits = BitConverter.SingleToUInt32Bits(0.005f);
        scaleVec.Properties.Add(new GdbPatchProperty(GdbView.HashVecX, GdbFieldType.Float, scaleBits));
        scaleVec.Properties.Add(new GdbPatchProperty(GdbView.HashVecY, GdbFieldType.Float, scaleBits));
        scaleVec.Properties.Add(new GdbPatchProperty(GdbView.HashVecZ, GdbFieldType.Float, scaleBits));
        db.Entries.Add(scaleVec);

        var parentScaleComp = new GdbPatchEntry(parentCompId, 0x01);
        parentScaleComp.Properties.Add(new GdbPatchProperty(GdbHash.Scale, GdbFieldType.Reference, scaleVecId));
        db.Entries.Add(parentScaleComp);

        var childScaleComp = new GdbPatchEntry(childCompId, 0x01);
        childScaleComp.Properties.Add(new GdbPatchProperty(HashParent, GdbFieldType.Reference, parentCompId));
        childScaleComp.Properties.Add(new GdbPatchProperty(GdbHash.Position, GdbFieldType.Reference, posVecId));
        childScaleComp.Properties.Add(new GdbPatchProperty(GdbHash.Rotation, GdbFieldType.Reference, rotVecId));
        db.Entries.Add(childScaleComp);

        var meshComp = new GdbPatchEntry(meshCompId, 0x01);
        meshComp.Properties.Add(new GdbPatchProperty(HashModelFile, GdbFieldType.String, staticModelHash));
        db.Entries.Add(meshComp);

        var portalComp = new GdbPatchEntry(portalCompId, 0x01);
        portalComp.Properties.Add(new GdbPatchProperty(HashModelFile, GdbFieldType.String, portalModelHash));
        db.Entries.Add(portalComp);

        var entity = new GdbPatchEntry(entityId, 0x01);
        entity.Properties.Add(new GdbPatchProperty(GdbHash.PhysicsSimpleScaledComponent, GdbFieldType.Reference, childCompId));
        entity.Properties.Add(new GdbPatchProperty(HashStaticMeshComponent, GdbFieldType.Reference, meshCompId));
        entity.Properties.Add(new GdbPatchProperty(GdbHash.GraphicAppearancePortalComponent, GdbFieldType.Reference, portalCompId));
        db.Entries.Add(entity);

        var portalOnly = new GdbPatchEntry(portalOnlyEntityId, 0x01);
        portalOnly.Properties.Add(new GdbPatchProperty(GdbHash.TransformComponent, GdbFieldType.Reference, childCompId));
        portalOnly.Properties.Add(new GdbPatchProperty(GdbHash.GraphicAppearancePortalComponent, GdbFieldType.Reference, portalCompId));
        db.Entries.Add(portalOnly);

        byte[] bytes = GdbWriter.Serialize(db);
        AssertThat(GdbView.TryParse(bytes, out GdbView view, out _)).IsTrue();

        AssertThat(Engine_GdbPlacements.TryLookupPlacement(view, entityId, "ScaledWithPortal", lenient: true, out GdbPlacement p))
            .IsTrue();
        AssertThat(p.Scale).IsEqualApprox(0.005f, 1e-6f);
        AssertThat(p.ModelPathHashes.Count).IsEqual(1);
        AssertThat(p.ModelPathHashes.Contains(staticModelHash)).IsTrue();
        AssertThat(p.ModelPathHashes.Contains(portalModelHash)).IsFalse();

        AssertThat(Engine_GdbPlacements.TryLookupPlacement(view, portalOnlyEntityId, "PortalOnly", lenient: true, out GdbPlacement pOnly))
            .IsTrue();
        AssertThat(pOnly.ModelPathHashes.Count).IsEqual(0);
        AssertThat(pOnly.StatesAppearance).IsFalse();
        AssertThat(view.TryLookup(portalOnlyEntityId, out int portalOnlyRec)).IsTrue();
        AssertThat(Engine_GdbPlacements.StatesAppearanceComponent(view, portalOnlyRec)).IsFalse();

        AssertThat(Engine_GdbPlacements.TryLookupModelPathHashes(
            new[] { view }, portalOnlyEntityId, out List<uint> multiPortalOnly, out _)).IsFalse();
        AssertThat(multiPortalOnly.Count).IsEqual(0);
    }

    [TestCase]
    public void TestLocalPortalComponentDoesNotBlockParentStaticMeshInheritance()
    {
        const uint parentMeshCompId = 0x52000001u;
        const uint childPortalCompId = 0x52000002u;
        const uint transformCompId = 0x52000003u;
        const uint posVecId = 0x52000004u;
        const uint rotVecId = 0x52000005u;
        const uint parentEntityId = 0x52000006u;
        const uint childEntityId = 0x52000007u;
        const uint staticModelHash = 0x62000001u;
        const uint portalModelHash = 0x62000002u;

        // Single-view inheritance: child defines local GraphicAppearancePortalComponent and inherits StaticMeshComponent.
        var combinedDb = new GdbPatchDatabase();

        var posVec = new GdbPatchEntry(posVecId, 0x01);
        posVec.Properties.Add(new GdbPatchProperty(GdbView.HashVecX, GdbFieldType.Float, BitConverter.SingleToUInt32Bits(10f)));
        posVec.Properties.Add(new GdbPatchProperty(GdbView.HashVecY, GdbFieldType.Float, BitConverter.SingleToUInt32Bits(20f)));
        posVec.Properties.Add(new GdbPatchProperty(GdbView.HashVecZ, GdbFieldType.Float, BitConverter.SingleToUInt32Bits(30f)));
        combinedDb.Entries.Add(posVec);

        var rotVec = new GdbPatchEntry(rotVecId, 0x01);
        rotVec.Properties.Add(new GdbPatchProperty(GdbView.HashVecW, GdbFieldType.Float, BitConverter.SingleToUInt32Bits(1f)));
        combinedDb.Entries.Add(rotVec);

        var transformComp = new GdbPatchEntry(transformCompId, 0x01);
        transformComp.Properties.Add(new GdbPatchProperty(GdbHash.Position, GdbFieldType.Reference, posVecId));
        transformComp.Properties.Add(new GdbPatchProperty(GdbHash.Rotation, GdbFieldType.Reference, rotVecId));
        combinedDb.Entries.Add(transformComp);

        var parentMeshComp = new GdbPatchEntry(parentMeshCompId, 0x01);
        parentMeshComp.Properties.Add(new GdbPatchProperty(HashModelFile, GdbFieldType.String, staticModelHash));
        combinedDb.Entries.Add(parentMeshComp);

        var childPortalComp = new GdbPatchEntry(childPortalCompId, 0x01);
        childPortalComp.Properties.Add(new GdbPatchProperty(HashModelFile, GdbFieldType.String, portalModelHash));
        combinedDb.Entries.Add(childPortalComp);

        var parentEntity = new GdbPatchEntry(parentEntityId, 0x01);
        parentEntity.Properties.Add(new GdbPatchProperty(HashStaticMeshComponent, GdbFieldType.Reference, parentMeshCompId));
        combinedDb.Entries.Add(parentEntity);

        var childEntity = new GdbPatchEntry(childEntityId, 0x01);
        childEntity.Properties.Add(new GdbPatchProperty(HashParent, GdbFieldType.Reference, parentEntityId));
        childEntity.Properties.Add(new GdbPatchProperty(GdbHash.TransformComponent, GdbFieldType.Reference, transformCompId));
        childEntity.Properties.Add(new GdbPatchProperty(GdbHash.GraphicAppearancePortalComponent, GdbFieldType.Reference, childPortalCompId));
        combinedDb.Entries.Add(childEntity);

        byte[] combinedBytes = GdbWriter.Serialize(combinedDb);
        AssertThat(GdbView.TryParse(combinedBytes, out GdbView combinedView, out _)).IsTrue();

        AssertThat(Engine_GdbPlacements.TryLookupPlacement(
            combinedView, childEntityId, "ChildWithLocalPortal", lenient: true, out GdbPlacement childPlacement)).IsTrue();
        AssertThat(childPlacement.ModelPathHashes.Count).IsEqual(1);
        AssertThat(childPlacement.ModelPathHashes[0]).IsEqual(staticModelHash);
        AssertThat(childPlacement.ModelPathHashes.Contains(portalModelHash)).IsFalse();

        // Multi-view inheritance: child in level view, parent in supplemental view.
        var parentDb = new GdbPatchDatabase();
        parentDb.Entries.Add(parentMeshComp);
        parentDb.Entries.Add(parentEntity);
        AssertThat(GdbView.TryParse(GdbWriter.Serialize(parentDb), out GdbView parentView, out _)).IsTrue();

        var childDb = new GdbPatchDatabase();
        childDb.Entries.Add(childPortalComp);
        childDb.Entries.Add(childEntity);
        AssertThat(GdbView.TryParse(GdbWriter.Serialize(childDb), out GdbView childView, out _)).IsTrue();

        AssertThat(Engine_GdbPlacements.TryLookupModelPathHashes(
            new[] { childView, parentView }, childEntityId, out List<uint> multiHashes, out _)).IsTrue();
        AssertThat(multiHashes.Count).IsEqual(1);
        AssertThat(multiHashes[0]).IsEqual(staticModelHash);
        AssertThat(multiHashes.Contains(portalModelHash)).IsFalse();
    }
}
