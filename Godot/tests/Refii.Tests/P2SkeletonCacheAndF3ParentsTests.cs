namespace Refii.Tests;

using GdUnit4;
using Refii.Entities;
using Refii.Models;
using static GdUnit4.Assertions;

/// <summary>
/// Headless P2A tests for <see cref="Engine_EntitySkeleton.SelectBoneMap"/> on F2 string names and F3
/// hashed parent trees, the &lt;50% <c>MapByTree</c> fallback guard, runtime rest-pose caching across
/// F2 and F3 for unkeyed clip bones, and <see cref="Engine_EntitySkeleton.ClearTopologyCache"/> resets.
/// </summary>
[TestSuite]
public sealed class P2SkeletonCacheAndF3ParentsTests
{
    [AfterTest]
    public void Cleanup()
    {
        Engine_EntitySkeleton.ClearTopologyCache();
    }

    [TestCase]
    public void SelectBoneMap_PrefersTreeOnMatchingF2AndF3Hierarchies()
    {
        // Ambiguous duplicate child bone names resolved correctly via parent hierarchy:
        // Model: 0 Root -> 1 ArmL -> 2Fx, 3 ArmR -> 4Fx
        string[] modelNames = ["0x00000001", "0x00000002", "0xAAAAAAAA", "0x00000003", "0xAAAAAAAA"];
        int[] modelParents = [-1, 0, 1, 0, 3];
        var rig = new Engine_MdlRig(modelNames, modelParents, []);

        // Guest puts ArmR before ArmL so flat byName would map both 0xAAAAAAAA to guest bone 2.
        string[] guestNames = ["GuestRoot", "0x00000003", "0xAAAAAAAA", "0x00000002", "0xAAAAAAAA"];
        int[] guestParents = [-1, 0, 1, 0, 3];

        int[] map = Engine_EntitySkeleton.SelectBoneMap(rig, guestNames, guestParents, out bool fellBack, out int mapped);
        AssertThat(fellBack).IsFalse();
        AssertThat(mapped).IsEqual(4);
        AssertThat(map[1]).IsEqual(3); // ArmL
        AssertThat(map[2]).IsEqual(4); // ArmL child 0xAAAAAAAA -> guest 4 (NOT guest 2!)
        AssertThat(map[3]).IsEqual(1); // ArmR
        AssertThat(map[4]).IsEqual(2); // ArmR child 0xAAAAAAAA -> guest 2
    }

    [TestCase]
    public void SelectBoneMap_FallsBackToByName_WhenWrapperBreaksTreeBelowFiftyPercent()
    {
        // Unmapped intermediate wrapper breaks tree below 50% while flat byName matches 4/5 bones.
        string[] modelNames = ["MdlRoot", "ExtraWrapper", "Spine", "Head", "Jaw"];
        int[] modelParents = [-1, 0, 1, 2, 3];
        var rig = new Engine_MdlRig(modelNames, modelParents, []);

        string[] guestNames = ["GuestRoot", "Spine", "Head", "Jaw"];
        int[] guestParents = [-1, 0, 1, 2];

        int[] map = Engine_EntitySkeleton.SelectBoneMap(rig, guestNames, guestParents, out bool fellBack, out int mapped);
        AssertThat(fellBack).IsTrue();
        AssertThat(mapped).IsEqual(3);
        AssertThat(map[2]).IsEqual(1); // Spine
        AssertThat(map[3]).IsEqual(2); // Head
        AssertThat(map[4]).IsEqual(3); // Jaw
    }

    [TestCase]
    public void ShouldReadRestPose_AndFacialKeyClear_RespectTitleAndTeardown()
    {
        AssertThat(Engine_EntitySkeleton.ShouldReadRestPose(reachIncludesGuestRest: false, diagnosticsEnabled: false)).IsTrue();
        AssertThat(Engine_EntitySkeleton.ShouldReadRestPose(reachIncludesGuestRest: false, diagnosticsEnabled: true)).IsTrue();
        AssertThat(Engine_EntitySkeleton.ShouldReadRestPose(reachIncludesGuestRest: true, diagnosticsEnabled: false)).IsTrue();

        AssertThat(Engine_EntitySkeleton.TryMarkFacialSkeletonRegistered(0x8500100000000064ul)).IsTrue();
        AssertThat(Engine_EntitySkeleton.TryMarkFacialSkeletonRegistered(0x8500100000000064ul)).IsFalse();

        Engine_EntitySkeleton.ClearTopologyCache();
        AssertThat(Engine_EntitySkeleton.TopologyCacheCount).IsEqual(0);
        AssertThat(Engine_EntitySkeleton.TryMarkFacialSkeletonRegistered(0x8500100000000064ul)).IsTrue();
    }
}
