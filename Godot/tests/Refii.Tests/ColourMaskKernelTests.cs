using System;
using GdUnit4;
using Refii.Hero;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// Verifies Fable 3 two-slot <c>ColourMask</c> (<c>Mode == 4</c>) compositing in
/// <see cref="Engine_HeroTextureKernels.ApplyColourMask"/>: independent R/G channel masks,
/// undyed second slot preservation, dual-slot blend, unmasked pixel invariance, brightness sign,
/// and alpha channel preservation.
/// </summary>
[TestSuite]
public sealed class ColourMaskKernelTests
{
    private const float ToIntR = 0.299457f;
    private const float ToIntG = 0.517737f;
    private const float ToIntB = 0.182806f;

    [TestCase]
    public void PrimaryMaskOnly_TintsSlot1AndPreservesAlbedoShading()
    {
        byte[] output = { 180, 180, 180, 210 };
        byte[] mask = { 255, 0, 0, 255 };

        Engine_HeroTextureKernels.ApplyColourMask(
            output, mask, 1,
            has1: true, r1: 1.0f, g1: 0.0f, b1: 0.0f, bright1: 0.0f,
            has2: false, r2: 0.0f, g2: 0.0f, b2: 0.0f, bright2: 0.0f,
            ToIntR, ToIntG, ToIntB);

        AssertThat(output[0]).IsGreater(140);
        AssertThat(output[1]).IsEqual((byte)0);
        AssertThat(output[2]).IsEqual((byte)0);
        AssertThat(output[3]).IsEqual((byte)210);
    }

    [TestCase]
    public void SecondaryMaskWithUndyedSlot2_LeavesBaseDiffuseUntouched()
    {
        // Regression test for the bug where slot 2 with has2=false painted solid black onto G-masked pixels.
        byte[] output = { 160, 120, 90, 255 };
        byte[] mask = { 0, 255, 0, 255 };

        Engine_HeroTextureKernels.ApplyColourMask(
            output, mask, 1,
            has1: true, r1: 1.0f, g1: 0.0f, b1: 0.0f, bright1: 0.0f,
            has2: false, r2: 0.0f, g2: 0.0f, b2: 0.0f, bright2: 0.0f,
            ToIntR, ToIntG, ToIntB);

        AssertThat(Math.Abs(output[0] - 160)).IsLessEqual(1);
        AssertThat(Math.Abs(output[1] - 120)).IsLessEqual(1);
        AssertThat(Math.Abs(output[2] - 90)).IsLessEqual(1);
        AssertThat(output[3]).IsEqual((byte)255);
    }

    [TestCase]
    public void SecondaryMaskOnly_TintsWithSlot2IndependentlyOfSlot1()
    {
        byte[] output = { 200, 200, 200, 190 };
        byte[] mask = { 0, 255, 0, 255 };

        Engine_HeroTextureKernels.ApplyColourMask(
            output, mask, 1,
            has1: true, r1: 1.0f, g1: 0.0f, b1: 0.0f, bright1: 0.0f,
            has2: true, r2: 0.0f, g2: 0.0f, b2: 1.0f, bright2: 0.0f,
            ToIntR, ToIntG, ToIntB);

        AssertThat(output[0]).IsEqual((byte)0);
        AssertThat(output[1]).IsEqual((byte)0);
        AssertThat(output[2]).IsGreater(160);
        AssertThat(output[3]).IsEqual((byte)190);
    }

    [TestCase]
    public void OverlapMask_BlendsSlot1AndSlot2Smoothly()
    {
        byte[] output = { 255, 255, 255, 255 };
        byte[] mask = { 128, 128, 0, 255 };

        Engine_HeroTextureKernels.ApplyColourMask(
            output, mask, 1,
            has1: true, r1: 1.0f, g1: 0.0f, b1: 0.0f, bright1: 0.0f,
            has2: true, r2: 0.0f, g2: 0.0f, b2: 1.0f, bright2: 0.0f,
            ToIntR, ToIntG, ToIntB);

        AssertThat(output[0]).IsBetween(160, 195);
        AssertThat(output[1]).IsEqual((byte)0);
        AssertThat(output[2]).IsBetween(160, 195);
    }

    [TestCase]
    public void ZeroMask_PreservesBytesAndAlphaIdentically()
    {
        byte[] output = { 73, 141, 219, 42 };
        byte[] mask = { 0, 0, 255, 255 };

        Engine_HeroTextureKernels.ApplyColourMask(
            output, mask, 1,
            has1: true, r1: 0.0f, g1: 1.0f, b1: 0.0f, bright1: 0.5f,
            has2: true, r2: 1.0f, g2: 0.0f, b2: 0.0f, bright2: -0.5f,
            ToIntR, ToIntG, ToIntB);

        AssertThat(output[0]).IsEqual((byte)73);
        AssertThat(output[1]).IsEqual((byte)141);
        AssertThat(output[2]).IsEqual((byte)219);
        AssertThat(output[3]).IsEqual((byte)42);
    }

    [TestCase]
    public void BrightnessSign_RaisesOrDarkensTintedLuminance()
    {
        byte[] bright = { 128, 128, 128, 255 };
        byte[] dark = { 128, 128, 128, 255 };
        byte[] mask = { 255, 0, 0, 255 };

        Engine_HeroTextureKernels.ApplyColourMask(
            bright, mask, 1,
            has1: true, r1: 0.8f, g1: 0.4f, b1: 0.2f, bright1: 0.6f,
            has2: false, r2: 0f, g2: 0f, b2: 0f, bright2: 0f,
            ToIntR, ToIntG, ToIntB);

        Engine_HeroTextureKernels.ApplyColourMask(
            dark, mask, 1,
            has1: true, r1: 0.8f, g1: 0.4f, b1: 0.2f, bright1: -0.6f,
            has2: false, r2: 0f, g2: 0f, b2: 0f, bright2: 0f,
            ToIntR, ToIntG, ToIntB);

        AssertThat(bright[0]).IsGreater(dark[0]);
        AssertThat(bright[1]).IsGreater(dark[1]);
    }
}
