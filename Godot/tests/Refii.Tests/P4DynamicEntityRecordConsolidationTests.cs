using System;
using System.Collections.Generic;
using GdUnit4;
using Godot;
using Refii.Game;
using Refii.Host;
using static GdUnit4.Assertions;

namespace Refii.Tests;

[TestSuite]
public sealed class P4DynamicEntityRecordConsolidationTests
{
    /// <summary>Changing a rig discards its displaced box and schedules a fresh extent sample.</summary>
    [TestCase]
    public void DynamicEntityRecord_InvalidationDiscardsPoseExtent()
    {
        var record = new DynamicEntityRecord
        {
            HasMeasuredPoseExtent = true,
            PoseCullBounds = new Aabb(Vector3.One, new Vector3(8f, 2f, 3f)),
            ExtentHeldStreak = 4,
            BoneWriteAskedMs = 500ul,
        };

        record.InvalidatePoseExtent();

        AssertThat(record.HasMeasuredPoseExtent).IsFalse();
        AssertThat(record.PoseCullBounds.HasValue).IsFalse();
        AssertThat(record.ExtentHeldStreak).IsEqual(0);
        AssertThat(record.BoneWriteAskedMs).IsEqual(0ul);
    }

    [TestCase]
    public void DynamicEntityRecord_FlagsAndDirtyResetWorkHeadlessly()
    {
        var rec = new DynamicEntityRecord { Address = 0x42001000u };
        AssertThat(rec.HasFlag(EntityStateFlags.Drawable)).IsFalse();

        rec.SetFlag(EntityStateFlags.Drawable | EntityStateFlags.Indoors, true);
        AssertThat(rec.HasFlag(EntityStateFlags.Drawable)).IsTrue();
        AssertThat(rec.HasFlag(EntityStateFlags.Indoors)).IsTrue();

        rec.SetFlag(EntityStateFlags.Drawable, false);
        AssertThat(rec.HasFlag(EntityStateFlags.Drawable)).IsFalse();
        AssertThat(rec.HasFlag(EntityStateFlags.Indoors)).IsTrue();

        rec.DirtyMask = HostBridge.AppearanceDirtyMask.None;
        rec.MorphPartsGen = 5u;
        rec.PartHidesGen = 6u;
        rec.PartMorphsGen = 7u;
        rec.TextureLayersGen = 8u;
        rec.ClearDirtyAppearance();

        AssertThat(rec.DirtyMask).IsEqual(HostBridge.AppearanceDirtyMask.All);
        AssertThat(rec.MorphPartsGen).IsEqual(HostBridge.StatedUnchangedSentinel);
        AssertThat(rec.PartHidesGen).IsEqual(HostBridge.StatedUnchangedSentinel);
        AssertThat(rec.PartMorphsGen).IsEqual(HostBridge.StatedUnchangedSentinel);
        AssertThat(rec.TextureLayersGen).IsEqual(HostBridge.StatedUnchangedSentinel);
    }

    [TestCase]
    public void DynamicEntityRecord_SwapRemoveMaintainsO1IndicesAcrossAll7HotLists()
    {
        var a = new DynamicEntityRecord { Address = 1u };
        var b = new DynamicEntityRecord { Address = 2u };
        var list = new List<DynamicEntityRecord>();

        void VerifySwap(Func<DynamicEntityRecord, int> getIndex, Action<DynamicEntityRecord, int> setIndex, Action<List<DynamicEntityRecord>, DynamicEntityRecord> remove)
        {
            list.Clear();
            setIndex(a, -1);
            setIndex(b, -1);

            int idxA = -1;
            DynamicEntityRecord.HotAdd(list, a, ref idxA);
            setIndex(a, idxA);
            int idxB = -1;
            DynamicEntityRecord.HotAdd(list, b, ref idxB);
            setIndex(b, idxB);

            AssertThat(list.Count).IsEqual(2);
            AssertThat(getIndex(a)).IsEqual(0);
            AssertThat(getIndex(b)).IsEqual(1);

            remove(list, a);
            AssertThat(list.Count).IsEqual(1);
            AssertThat(object.ReferenceEquals(list[0], b)).IsTrue();
            AssertThat(getIndex(a)).IsEqual(-1);
            AssertThat(getIndex(b)).IsEqual(0);
        }

        VerifySwap(r => r.MoverIndex, (r, v) => r.MoverIndex = v, DynamicEntityRecord.RemoveMover);
        VerifySwap(r => r.RiggedIndex, (r, v) => r.RiggedIndex = v, DynamicEntityRecord.RemoveRigged);
        VerifySwap(r => r.AnimatingIndex, (r, v) => r.AnimatingIndex = v, DynamicEntityRecord.RemoveAnimating);
        VerifySwap(r => r.ReblendingIndex, (r, v) => r.ReblendingIndex = v, DynamicEntityRecord.RemoveReblending);
        VerifySwap(r => r.AttachedIndex, (r, v) => r.AttachedIndex = v, DynamicEntityRecord.RemoveAttached);
        VerifySwap(r => r.DisarticulatedIndex, (r, v) => r.DisarticulatedIndex = v, DynamicEntityRecord.RemoveDisarticulated);
        VerifySwap(r => r.NonSkeletonVisIndex, (r, v) => r.NonSkeletonVisIndex = v, DynamicEntityRecord.RemoveNonSkeletonVis);
    }

    [TestCase]
    public void GameEntities_ConsolidatedOntoSingleRecordDictionary()
    {
        string gameSrc = RepoSourceHelper.ReadGodotPartials("src/game", "GameEntities");
        AssertThat(gameSrc.Contains("Dictionary<uint, DynamicEntityRecord> _entities", StringComparison.Ordinal)).IsTrue();
        AssertThat(gameSrc.Contains("Engine_HiddenClusters.Forget(address)", StringComparison.Ordinal)).IsTrue();
        AssertThat(gameSrc.Contains("HostBridge.ForgetEntityTextureLayers(address)", StringComparison.Ordinal)).IsTrue();
    }
}
