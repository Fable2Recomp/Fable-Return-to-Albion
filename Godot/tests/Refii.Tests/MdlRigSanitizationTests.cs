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
    public void DalmatianAndHuskyDarkTongueTextureIsRepairedModSafely()
    {
        var rig = new Fable2Rig();
        const int size = 256;

        static int PixelIdx(float u, float v)
        {
            int px = Math.Clamp((int)(u * size), 0, size - 1);
            int py = Math.Clamp((int)(v * size), 0, size - 1);
            return (py * size + px) * 4;
        }

        static byte[] MakeTexture(
            byte coatVal,
            byte frontR,
            byte frontG,
            byte frontB,
            byte mouthR = 2,
            byte mouthG = 2,
            byte mouthB = 2,
            bool withBrightOuterLip = false)
        {
            var buf = new byte[size * size * 4];
            for (int py = 0; py < size; py++)
            {
                float v = (py + 0.5f) / size;
                for (int px = 0; px < size; px++)
                {
                    float u = (px + 0.5f) / size;
                    bool inFront = (u >= 0.746f && u <= 0.893f && v >= 0.004f && v <= 0.138f) ||
                        (u >= 0.780f && u <= 0.855f && v > 0.138f && v <= 0.141f);
                    bool inMouth = u >= 0.852f && u <= 0.986f && v >= 0.866f && v <= 0.992f;
                    bool isBrightLip = withBrightOuterLip && inMouth && u < 0.875f && v >= 0.89f && v <= 0.93f;
                    int idx = (py * size + px) * 4;
                    if (isBrightLip)
                    {
                        buf[idx] = 110;
                        buf[idx + 1] = 105;
                        buf[idx + 2] = 102;
                    }
                    else if (inFront)
                    {
                        buf[idx] = frontR;
                        buf[idx + 1] = frontG;
                        buf[idx + 2] = frontB;
                    }
                    else if (inMouth)
                    {
                        buf[idx] = mouthR;
                        buf[idx + 1] = mouthG;
                        buf[idx + 2] = mouthB;
                    }
                    else
                    {
                        buf[idx] = coatVal;
                        buf[idx + 1] = coatVal;
                        buf[idx + 2] = coatVal;
                    }
                    buf[idx + 3] = 255;
                }
            }
            return buf;
        }

        AssertThat(rig.NeedsAuthoredTextureSanitization("globals/textures/dlc_dalmation_neutral.tex")).IsTrue();
        AssertThat(rig.NeedsAuthoredTextureSanitization("globals/textures/HUSKEY_DLC_GOOD.TEX")).IsTrue();
        AssertThat(rig.NeedsAuthoredTextureSanitization("globals/textures/bloodhound_DLC.tex")).IsFalse();

        // Crushed black Dalmatian front tongue & mouth cavity lift cleanly without modifying coat/outside pixels.
        byte[] dalDark = MakeTexture(coatVal: 200, frontR: 5, frontG: 2, frontB: 3);
        AssertThat(rig.SanitizeAuthoredTextureRgba("globals/textures/dlc_dalmation_neutral.tex", dalDark, size, size)).IsTrue();

        int tipIdx = PixelIdx(0.78f, 0.12f);
        AssertThat((int)dalDark[tipIdx]).IsGreaterEqual(150);
        AssertThat((int)dalDark[tipIdx + 1]).IsGreaterEqual(85);
        AssertThat((int)dalDark[tipIdx + 2]).IsGreaterEqual(95);

        // Island 1 extended right border & tip apex coverage.
        int extRightIdx = PixelIdx(0.885f, 0.05f);
        AssertThat((int)dalDark[extRightIdx]).IsGreaterEqual(140);
        AssertThat((int)dalDark[extRightIdx]).IsGreater((int)dalDark[extRightIdx + 1] + 40);
        int extTipIdx = PixelIdx(0.815f, 0.1398f);
        AssertThat((int)dalDark[extTipIdx]).IsGreaterEqual(155);

        // Island 2 rear-tongue seam center matches front-tongue base pink (132, 68, 78).
        int seamIdx = PixelIdx(0.920f, 0.905f);
        AssertThat((int)dalDark[seamIdx]).IsEqual(132);
        AssertThat((int)dalDark[seamIdx + 1]).IsEqual(68);
        AssertThat((int)dalDark[seamIdx + 2]).IsEqual(78);

        // Island 2 inner mouth cavity gets deep fleshy rose-maroon rather than pitch black.
        int cavityIdx = PixelIdx(0.920f, 0.945f);
        AssertThat((int)dalDark[cavityIdx]).IsBetween(30, 75);
        AssertThat((int)dalDark[cavityIdx]).IsGreater((int)dalDark[cavityIdx + 1] + 15);

        // Coat pixels outside both islands remain untouched.
        int outsideIdx = ((size / 2) * size + (size / 2)) * 4;
        AssertThat((int)dalDark[outsideIdx]).IsEqual(200);
        AssertThat((int)dalDark[outsideIdx + 1]).IsEqual(200);

        // Husky with authored bright outer lip rim preserves bright lip pixels untouched.
        byte[] huskyNeutral = MakeTexture(coatVal: 180, frontR: 5, frontG: 2, frontB: 3, withBrightOuterLip: true);
        AssertThat(rig.SanitizeAuthoredTextureRgba("globals/textures/huskey_dlc.tex", huskyNeutral, size, size)).IsTrue();
        int brightLipIdx = PixelIdx(0.868f, 0.910f);
        AssertThat((int)huskyNeutral[brightLipIdx]).IsEqual(110);
        AssertThat((int)huskyNeutral[brightLipIdx + 1]).IsEqual(105);
        AssertThat((int)huskyNeutral[brightLipIdx + 2]).IsEqual(102);

        // Evil variant uses deeper plum-rose palette on both islands.
        byte[] evilDark = MakeTexture(coatVal: 40, frontR: 4, frontG: 2, frontB: 2);
        AssertThat(rig.SanitizeAuthoredTextureRgba("globals/textures/huskey_dlc_evil.tex", evilDark, size, size)).IsTrue();
        AssertThat((int)evilDark[tipIdx]).IsBetween(125, 160);
        AssertThat((int)evilDark[tipIdx]).IsGreater((int)evilDark[tipIdx + 1]);
        AssertThat((int)evilDark[seamIdx]).IsEqual(106);
        AssertThat((int)evilDark[seamIdx + 1]).IsEqual(48);
        AssertThat((int)evilDark[seamIdx + 2]).IsEqual(56);
        AssertThat((int)evilDark[cavityIdx]).IsBetween(20, 55);
        AssertThat((int)evilDark[cavityIdx]).IsGreater((int)evilDark[cavityIdx + 1] + 10);

        // Mod-safety guard: bright-pink modded tongue is left untouched.
        byte[] modPink = MakeTexture(coatVal: 200, frontR: 150, frontG: 95, frontB: 100);
        AssertThat(rig.SanitizeAuthoredTextureRgba("dlc_dalmation_neutral.tex", modPink, size, size)).IsFalse();
        AssertThat((int)modPink[tipIdx]).IsEqual(150);

        // Non-target texture is untouched.
        byte[] nonTarget = MakeTexture(coatVal: 180, frontR: 5, frontG: 2, frontB: 3);
        AssertThat(rig.SanitizeAuthoredTextureRgba("bloodhound_DLC.tex", nonTarget, size, size)).IsFalse();
        AssertThat((int)nonTarget[tipIdx]).IsEqual(5);
    }
}
