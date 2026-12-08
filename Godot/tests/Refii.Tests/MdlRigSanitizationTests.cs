using System;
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

    [TestCase]
    public void SkinnedModelsSkipBvhSelfAoAndAvoidClosedCavityBlackout()
    {
        AssertThat(Engine_ModelSelfAo.ShouldUseBvhSelfAo(0)).IsTrue();
        AssertThat(Engine_ModelSelfAo.ShouldUseBvhSelfAo(2)).IsFalse();

        // Tongue triangle facing +Y at y=0, covered by a closed-palate roof at y=0.035 facing -Y
        // (> rayOrigin+tMin = 0.022m).
        var cavitySurface = new MdlGeometry
        {
            Name = "tongue_and_palate",
            Positions = new[]
            {
                0.00f, 0.000f,  0.00f,
               -0.08f, 0.000f,  0.08f,
                0.08f, 0.000f,  0.08f,
               -0.80f, 0.035f, -0.80f,
                0.80f, 0.035f, -0.80f,
                0.80f, 0.035f,  0.80f,
               -0.80f, 0.035f,  0.80f,
            },
            Normals = new[]
            {
                0f,  1f, 0f,
                0f,  1f, 0f,
                0f,  1f, 0f,
                0f, -1f, 0f,
                0f, -1f, 0f,
                0f, -1f, 0f,
                0f, -1f, 0f,
            },
            Indices = new uint[]
            {
                0, 1, 2,
                3, 4, 5,
                3, 5, 6,
            },
        };

        var rigidInfo = new MdlInfo { SkinnedCount = 0, MovementMode = 1 };
        float[][] rigidAo = Engine_ModelSelfAo.GetOrComputeSurfaceSelfAo(
            rigidInfo, new[] { cavitySurface }, string.Empty);

        var skinnedInfo = new MdlInfo { SkinnedCount = 2, MovementMode = 1 };
        float[][] skinnedAo = Engine_ModelSelfAo.GetOrComputeSurfaceSelfAo(
            skinnedInfo, new[] { cavitySurface }, string.Empty);

        AssertThat(rigidAo[0][0]).IsLess(0.25f);
        AssertThat(skinnedAo[0][0]).IsGreater(0.50f);
    }

    [TestCase]
    public void DalmatianAndHuskyBackTongueUvsRemapIntoTongueIsland()
    {
        static MdlInfo MakeDogInfo(string rootName)
        {
            var info = new MdlInfo();
            info.Bones.Add(new MdlBone { Name = rootName, ParentId = -1 });
            info.Bones.Add(new MdlBone { Name = "Shadow_F_jawBone", ParentId = 0 });
            info.Bones.Add(new MdlBone { Name = "Shadow_F_tongueBone1", ParentId = 1 });
            return info;
        }

        static MdlGeometry MakeTongueGeo() => new()
        {
            Name = "body",
            Positions = new[]
            {
                 0.000f, 0.0f, -0.570f, // v0: throat vertex
                 0.000f, 0.0f, -0.620f, // v1: front tongue vertex
                -0.008f, 0.0f, -0.586f, // v2: back tongue (throat UV)
                 0.008f, 0.0f, -0.602f, // v3: back tongue (throat UV)
            },
            Uvs = new[]
            {
                0.910f, 0.900f,
                0.810f, 0.090f,
                0.920f, 0.905f,
                0.930f, 0.898f,
            },
            BoneIds = new[]
            {
                1, 0, 0, 0,
                2, 0, 0, 0,
                2, 0, 0, 0,
                2, 0, 0, 0,
            },
            BoneWeights = new[]
            {
                1f, 0f, 0f, 0f,
                1f, 0f, 0f, 0f,
                1f, 0f, 0f, 0f,
                1f, 0f, 0f, 0f,
            },
        };

        var rig = new Fable2Rig();

        MdlGeometry dalGeo = MakeTongueGeo();
        AssertThat(rig.SanitizeAuthoredGeometry(MakeDogInfo("DLC_Dalmation_Rig_Asset"), new[] { dalGeo })).IsTrue();
        AssertThat(dalGeo.Uvs[0]).IsEqual(0.910f);
        AssertThat(dalGeo.Uvs[1]).IsEqual(0.900f);
        AssertThat(dalGeo.Uvs[2]).IsEqual(0.810f);
        AssertThat(dalGeo.Uvs[3]).IsEqual(0.090f);
        AssertThat(dalGeo.Uvs[4]).IsBetween(0.775f, 0.850f);
        AssertThat(dalGeo.Uvs[5]).IsBetween(0.016f, 0.040f);
        AssertThat(dalGeo.Uvs[6]).IsBetween(0.775f, 0.850f);
        AssertThat(dalGeo.Uvs[7]).IsBetween(0.016f, 0.040f);

        MdlGeometry huskyGeo = MakeTongueGeo();
        AssertThat(rig.SanitizeAuthoredGeometry(MakeDogInfo("DLC_Husky_Dog_Rig_Asset"), new[] { huskyGeo })).IsTrue();
        AssertThat(huskyGeo.Uvs[5]).IsBetween(0.016f, 0.040f);

        MdlGeometry neutralGeo = MakeTongueGeo();
        AssertThat(rig.SanitizeAuthoredGeometry(MakeDogInfo("NeutralDog_Rig_Asset"), new[] { neutralGeo })).IsFalse();
        AssertThat(neutralGeo.Uvs[5]).IsEqual(0.905f);
    }

    [TestCase]
    public void DalmatianAndHuskyDarkTongueTextureIsRepairedModSafely()
    {
        var rig = new Fable2Rig();
        const int size = 128;

        static byte[] MakeTexture(byte coatVal, byte tongueR, byte tongueG, byte tongueB)
        {
            var buf = new byte[size * size * 4];
            for (int py = 0; py < size; py++)
            {
                float v = (py + 0.5f) / size;
                for (int px = 0; px < size; px++)
                {
                    float u = (px + 0.5f) / size;
                    bool inBox = u >= 0.746f && u <= 0.874f && v >= 0.004f && v <= 0.135f;
                    int idx = (py * size + px) * 4;
                    buf[idx] = inBox ? tongueR : coatVal;
                    buf[idx + 1] = inBox ? tongueG : coatVal;
                    buf[idx + 2] = inBox ? tongueB : coatVal;
                    buf[idx + 3] = 255;
                }
            }
            return buf;
        }

        AssertThat(rig.NeedsAuthoredTextureSanitization("globals/textures/dlc_dalmation_neutral.tex")).IsTrue();
        AssertThat(rig.NeedsAuthoredTextureSanitization("globals/textures/HUSKEY_DLC_GOOD.TEX")).IsTrue();
        AssertThat(rig.NeedsAuthoredTextureSanitization("globals/textures/bloodhound_DLC.tex")).IsFalse();

        // Crushed black Dalmatian tongue lifts to natural pink without modifying outside pixels.
        byte[] dalDark = MakeTexture(coatVal: 200, tongueR: 5, tongueG: 2, tongueB: 3);
        AssertThat(rig.SanitizeAuthoredTextureRgba("globals/textures/dlc_dalmation_neutral.tex", dalDark, size, size)).IsTrue();

        int tipPx = (int)(0.78f * size);
        int tipPy = (int)(0.12f * size);
        int tipIdx = (tipPy * size + tipPx) * 4;
        AssertThat((int)dalDark[tipIdx]).IsGreaterEqual(150);
        AssertThat((int)dalDark[tipIdx + 1]).IsGreaterEqual(85);
        AssertThat((int)dalDark[tipIdx + 2]).IsGreaterEqual(95);

        int outsideIdx = ((size / 2) * size + (size / 2)) * 4;
        AssertThat((int)dalDark[outsideIdx]).IsEqual(200);
        AssertThat((int)dalDark[outsideIdx + 1]).IsEqual(200);

        // Evil variant uses a slightly deeper plum-rose palette.
        byte[] evilDark = MakeTexture(coatVal: 40, tongueR: 4, tongueG: 2, tongueB: 2);
        AssertThat(rig.SanitizeAuthoredTextureRgba("globals/textures/huskey_dlc_evil.tex", evilDark, size, size)).IsTrue();
        AssertThat((int)evilDark[tipIdx]).IsBetween(125, 160);
        AssertThat((int)evilDark[tipIdx]).IsGreater((int)evilDark[tipIdx + 1]);

        // Mod-safety guard: bright-pink modded tongue is left untouched.
        byte[] modPink = MakeTexture(coatVal: 200, tongueR: 150, tongueG: 95, tongueB: 100);
        AssertThat(rig.SanitizeAuthoredTextureRgba("dlc_dalmation_neutral.tex", modPink, size, size)).IsFalse();
        AssertThat((int)modPink[tipIdx]).IsEqual(150);

        // Non-target texture is untouched.
        byte[] nonTarget = MakeTexture(coatVal: 180, tongueR: 5, tongueG: 2, tongueB: 3);
        AssertThat(rig.SanitizeAuthoredTextureRgba("bloodhound_DLC.tex", nonTarget, size, size)).IsFalse();
        AssertThat((int)nonTarget[tipIdx]).IsEqual(5);
    }
}
