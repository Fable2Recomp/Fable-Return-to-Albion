using GdUnit4;
using Godot;
using Refii.Entities;
using Refii.Game;
using Refii.Host;
using Refii.Models;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// Headless unit tests covering:
/// 1. Attachment record capacity matching C++ <c>kMaxAttachments</c> (4096).
/// 2. <see cref="GameFx.TryCaptureOwnerBoneFallbackOffset"/> avoiding stale spawn-time offset latching.
/// 3. <see cref="Engine_EntitySkeleton.BuildClipRestPose"/> matching Xbox 360 <c>sub_822351B0</c> rest
///    pose for unkeyed clip bones while guarding root, unmapped, parent-mismatched, and non-finite inputs.
/// </summary>
[TestSuite]
public sealed class AttachmentAndClipRestPoseTests
{
    private static void WriteRestBone(float[] rest, int index, Quaternion q, Vector3 t, Vector3 s)
    {
        int at = index * Engine_MdlMesh.BoneRestStride;
        rest[at + 0] = q.X;
        rest[at + 1] = q.Y;
        rest[at + 2] = q.Z;
        rest[at + 3] = q.W;
        rest[at + 4] = t.X;
        rest[at + 5] = t.Y;
        rest[at + 6] = t.Z;
        rest[at + 7] = s.X;
        rest[at + 8] = s.Y;
        rest[at + 9] = s.Z;
    }

    private static void WriteGuestBone(float[] transforms, int index, Quaternion q, Vector3 t, Vector3 s)
    {
        int at = index * 12;
        transforms[at + 0] = q.X;
        transforms[at + 1] = q.Y;
        transforms[at + 2] = q.Z;
        transforms[at + 3] = q.W;
        transforms[at + 4] = t.X;
        transforms[at + 5] = t.Y;
        transforms[at + 6] = t.Z;
        transforms[at + 8] = s.X;
        transforms[at + 9] = s.Y;
        transforms[at + 10] = s.Z;
    }

    [TestCase]
    public void AttachmentCapacity_MatchesNativeWalkCap()
    {
        AssertThat(Engine_EntityAttachments.MaxStatedRecords).IsGreaterEqual(4096);
    }

    [TestCase]
    public void OwnerBoneFallbackOffset_TracksMovedTargetWithoutStaleSpawnLatch()
    {
        var targetSpawn = new Transform3D(Basis.Identity, new Vector3(10f, 0f, 10f));
        var attachedBoneAtSpawn = new Transform3D(Basis.Identity, new Vector3(10f, 1.5f, 10.2f));

        bool captured = GameFx.TryCaptureOwnerBoneFallbackOffset(
            in targetSpawn, in attachedBoneAtSpawn, out Transform3D ownerLocalOffset);
        AssertThat(captured).IsTrue();

        // Target walks 50m away and rotates +90 degrees around Y.
        var targetMoved = new Transform3D(
            new Basis(Vector3.Up, Mathf.Pi * 0.5f),
            new Vector3(60f, 2f, 10f));

        Transform3D fallbackPlaced = GameFx.ComputeLatchedAttachedTransform(in targetMoved, in ownerLocalOffset);
        Vector3 expected = targetMoved * new Vector3(0f, 1.5f, 0.2f);
        AssertThat(fallbackPlaced.Origin.DistanceTo(expected)).IsLess(1e-4f);
        AssertThat(fallbackPlaced.Origin.DistanceTo(attachedBoneAtSpawn.Origin)).IsGreater(45f);
    }

    [TestCase]
    public void BuildClipRestPose_UsesGuestRestForParentAlignedChildBone()
    {
        // Child Hero .mdl bind carries Carry_SheathWeaponBack_DummyObject shifted lower and forward vs skel+0x90.
        string[] modelNames = ["CH_HeroChild", "Shadow_Chest", "Carry_SheathWeaponBack_DummyObject"];
        int[] modelParents = [-1, 0, 1];
        var modelRest = new float[modelNames.Length * Engine_MdlMesh.BoneRestStride];
        WriteRestBone(modelRest, 0, Quaternion.Identity, new Vector3(0f, 0f, 0.5f), Vector3.One);
        WriteRestBone(modelRest, 1, Quaternion.Identity, new Vector3(0f, 0f, 0.9f), Vector3.One);
        WriteRestBone(modelRest, 2, Quaternion.Identity, new Vector3(0.0664f, -0.1023f, 0.0610f), Vector3.One);
        var rig = new Engine_MdlRig(modelNames, modelParents, modelRest);

        int[] guestParents = [-1, 0, 1];
        var guestTransforms = new float[3 * 12];
        // Root gets stamped identity; Shadow_Chest at (0,0,1.2); Back sheath from skel+0x90 -> Y-up (+0.0616, +0.1454, +0.1441)
        WriteGuestBone(guestTransforms, 0, Quaternion.Identity, new Vector3(0f, 0f, 1f), Vector3.One);
        WriteGuestBone(guestTransforms, 1, Quaternion.Identity, new Vector3(0f, 0f, 1.2f), Vector3.One);
        WriteGuestBone(guestTransforms, 2, Quaternion.Identity, new Vector3(0.0616f, -0.1441f, 0.1454f), Vector3.One);
        var guestRest = new HostBridge.BonePose(3, 1u, false, guestTransforms, guestParents);

        int[] modelToGuest = [0, 1, 2];
        (Quaternion[] rot, Vector3[] pos) = Engine_EntitySkeleton.BuildClipRestPose(
            rig, modelToGuest, guestParents, guestRest);

        AssertThat(pos.Length).IsEqual(3);
        AssertThat(rot.Length).IsEqual(3);
        AssertThat(pos[0].DistanceTo(Vector3.Zero)).IsLess(1e-5f);
        AssertThat(rot[0].AngleTo(Quaternion.Identity)).IsLess(1e-5f);
        // Shadow_Chest took guest (0, 0, 1.2) -> Y-up (0, 1.2, 0)
        AssertThat(pos[1].DistanceTo(new Vector3(0f, 1.2f, 0f))).IsLess(1e-5f);
        // Back sheath took guest skel+0x90 (0.0616, -0.1441, 0.1454) -> Y-up (0.0616, 0.1454, 0.1441)
        AssertThat(pos[2].DistanceTo(new Vector3(0.0616f, 0.1454f, 0.1441f))).IsLess(1e-5f);
    }

    [TestCase]
    public void BuildClipRestPose_PreservesModelLocalForUnmappedParentMismatchedAndNonFinite()
    {
        string[] modelNames = ["Root", "ArmL", "UnmappedChild", "FlatMatchedChild", "NaNChild"];
        int[] modelParents = [-1, 0, 1, 1, 1];
        var modelRest = new float[modelNames.Length * Engine_MdlMesh.BoneRestStride];
        WriteRestBone(modelRest, 0, Quaternion.Identity, Vector3.Zero, Vector3.One);
        WriteRestBone(modelRest, 1, Quaternion.Identity, new Vector3(0.2f, 0f, 1.0f), Vector3.One);
        WriteRestBone(modelRest, 2, Quaternion.Identity, new Vector3(0.11f, -0.22f, 0.33f), Vector3.One);
        WriteRestBone(modelRest, 3, Quaternion.Identity, new Vector3(0.44f, -0.55f, 0.66f), Vector3.One);
        WriteRestBone(modelRest, 4, Quaternion.Identity, new Vector3(0.77f, -0.88f, 0.99f), Vector3.One);
        var rig = new Engine_MdlRig(modelNames, modelParents, modelRest);

        // Guest puts bone 3 under bone 2 (not bone 1 = ArmL), and bone 4 has NaN translation.
        int[] guestParents = [-1, 0, 0, 2, 1];
        var guestTransforms = new float[5 * 12];
        WriteGuestBone(guestTransforms, 0, Quaternion.Identity, Vector3.Zero, Vector3.One);
        WriteGuestBone(guestTransforms, 1, Quaternion.Identity, new Vector3(0.3f, 0f, 1.1f), Vector3.One);
        WriteGuestBone(guestTransforms, 2, Quaternion.Identity, new Vector3(-0.3f, 0f, 1.1f), Vector3.One);
        WriteGuestBone(guestTransforms, 3, Quaternion.Identity, new Vector3(9f, 9f, 9f), Vector3.One);
        WriteGuestBone(guestTransforms, 4, Quaternion.Identity, new Vector3(float.NaN, 0f, 0f), Vector3.One);
        var guestRest = new HostBridge.BonePose(5, 1u, false, guestTransforms, guestParents);

        int[] modelToGuest = [0, 1, -1, 3, 4];
        (_, Vector3[] pos) = Engine_EntitySkeleton.BuildClipRestPose(
            rig, modelToGuest, guestParents, guestRest);

        // Bone 1 (parent aligned under Root) took guest rest -> (0.3, 1.1, 0)
        AssertThat(pos[1].DistanceTo(new Vector3(0.3f, 1.1f, 0f))).IsLess(1e-5f);
        // Bone 2 (unmapped) kept model local -> Swizzle((0.11, -0.22, 0.33)) = (0.11, 0.33, 0.22)
        AssertThat(pos[2].DistanceTo(new Vector3(0.11f, 0.33f, 0.22f))).IsLess(1e-5f);
        // Bone 3 (parent mismatch: guestParent=2 != mappedParent=1) kept model local -> (0.44, 0.66, 0.55)
        AssertThat(pos[3].DistanceTo(new Vector3(0.44f, 0.66f, 0.55f))).IsLess(1e-5f);
        // Bone 4 (NaN guest translation) fell back cleanly to model local -> (0.77, 0.99, 0.88)
        AssertThat(pos[4].DistanceTo(new Vector3(0.77f, 0.99f, 0.88f))).IsLess(1e-5f);
    }
}
