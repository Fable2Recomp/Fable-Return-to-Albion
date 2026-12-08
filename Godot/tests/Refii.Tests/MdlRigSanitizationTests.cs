using GdUnit4;
using Refii.Animations;
using Refii.Models;
using Refii.Titles.Fable2;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>Covers authored rig sanitization in <see cref="Fable2Rig"/> and <see cref="Engine_TitleRig"/>.</summary>
[TestSuite]
public sealed class MdlRigSanitizationTests
{
    private const float QuarterTurnHalfSin = 0.70710678f;

    private static MdlInfo CreateEarTestInfo(
        string rootBoneName,
        float leftQy,
        float rightQy,
        bool addChildUnderRightEar = false)
    {
        var info = new MdlInfo { HasBoneTransforms = true };
        info.Bones.Add(new MdlBone { Name = rootBoneName, ParentId = -1 });
        info.BoneTransforms.Add(new[] { 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f, 1f, 1f, 0f });

        info.Bones.Add(new MdlBone { Name = "Shadow_L_earBone2", ParentId = 0 });
        info.BoneTransforms.Add(new[]
        {
            0f, leftQy, 0f, QuarterTurnHalfSin,
            0.0083f, 0f, -0.0561f,
            1f, 1f, 1f, 0f,
        });

        info.Bones.Add(new MdlBone { Name = "Shadow_R_earBone2", ParentId = 0 });
        info.BoneTransforms.Add(new[]
        {
            0f, rightQy, 0f, QuarterTurnHalfSin,
            0.0083f, 0f, -0.0641f,
            1f, 1f, 1f, 0f,
        });

        if (addChildUnderRightEar)
        {
            info.Bones.Add(new MdlBone { Name = "Child_Dummy", ParentId = 2 });
            info.BoneTransforms.Add(new[] { 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f, 1f, 1f, 0f });
        }

        return info;
    }

    [TestCase]
    public void DalmatianFlippedRightEarBone2IsRepaired()
    {
        var rig = new Fable2Rig();
        MdlInfo info = CreateEarTestInfo(
            "DLC_Dalmation_Rig_Asset",
            leftQy: -QuarterTurnHalfSin,
            rightQy: QuarterTurnHalfSin);

        bool repaired = rig.SanitizeAuthoredRig(info);

        AssertThat(repaired).IsTrue();
        float[] ql = info.BoneTransforms[1];
        float[] qr = info.BoneTransforms[2];
        AssertThat(qr[0]).IsEqual(0f);
        AssertThat(qr[1]).IsEqual(-QuarterTurnHalfSin);
        AssertThat(qr[2]).IsEqual(0f);
        AssertThat(qr[3]).IsEqual(QuarterTurnHalfSin);
        AssertThat(qr[4]).IsEqual(0.0083f);
        AssertThat(qr[5]).IsEqual(0f);
        AssertThat(qr[6]).IsEqual(-0.0641f);
        AssertThat(qr[7]).IsEqual(1f);
        AssertThat(qr[8]).IsEqual(1f);
        AssertThat(qr[9]).IsEqual(1f);
        AssertThat(qr[10]).IsEqual(0f);

        AssertThat(ql[1]).IsEqual(-QuarterTurnHalfSin);
        AssertThat(ql[6]).IsEqual(-0.0561f);
    }

    [TestCase]
    public void DalmatianAlreadyFixedRightEarIsUntouched()
    {
        var rig = new Fable2Rig();
        MdlInfo info = CreateEarTestInfo(
            "DLC_Dalmation_Rig_Asset",
            leftQy: -QuarterTurnHalfSin,
            rightQy: -QuarterTurnHalfSin);

        bool repaired = rig.SanitizeAuthoredRig(info);

        AssertThat(repaired).IsFalse();
        AssertThat(info.BoneTransforms[2][1]).IsEqual(-QuarterTurnHalfSin);
    }

    [TestCase]
    public void NonDalmatianDogRigIsUntouched()
    {
        var rig = new Fable2Rig();
        MdlInfo info = CreateEarTestInfo(
            "NeutralDog_Rig_Asset",
            leftQy: -QuarterTurnHalfSin,
            rightQy: QuarterTurnHalfSin);

        bool repaired = rig.SanitizeAuthoredRig(info);

        AssertThat(repaired).IsFalse();
        AssertThat(info.BoneTransforms[2][1]).IsEqual(QuarterTurnHalfSin);
    }

    [TestCase]
    public void NonLeafRightEarBone2IsUntouched()
    {
        var rig = new Fable2Rig();
        MdlInfo info = CreateEarTestInfo(
            "DLC_Dalmation_Rig_Asset",
            leftQy: -QuarterTurnHalfSin,
            rightQy: QuarterTurnHalfSin,
            addChildUnderRightEar: true);

        bool repaired = rig.SanitizeAuthoredRig(info);

        AssertThat(repaired).IsFalse();
        AssertThat(info.BoneTransforms[2][1]).IsEqual(QuarterTurnHalfSin);
    }

    [TestCase]
    public void DefaultTitleRigDoesNotModifyDalmatian()
    {
        MdlInfo info = CreateEarTestInfo(
            "DLC_Dalmation_Rig_Asset",
            leftQy: -QuarterTurnHalfSin,
            rightQy: QuarterTurnHalfSin);

        bool repaired = Engine_TitleRig.None.SanitizeAuthoredRig(info);

        AssertThat(repaired).IsFalse();
        AssertThat(info.BoneTransforms[2][1]).IsEqual(QuarterTurnHalfSin);
    }
}
