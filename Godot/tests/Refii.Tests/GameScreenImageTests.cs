using GdUnit4;
using Godot;
using Refii.Game;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary><see cref="GameScreenImage.Encode"/> writes what the screen shows, whatever the viewport reads back as.</summary>
[TestSuite]
public sealed class GameScreenImageTests
{
    private static Image Filled(Image.Format format, Color colour)
    {
        Image image = Image.CreateEmpty(2, 2, false, format);
        image.Fill(colour);
        return image;
    }

    private static byte[] Encoded(Image.Format format, Color colour, bool hdr2D)
    {
        using Image image = Filled(format, colour);
        GameScreenImage.Encode(image, hdr2D);
        AssertThat(image.GetFormat() is Image.Format.Rgb8 or Image.Format.Rgba8).IsTrue();
        image.Convert(Image.Format.Rgba8);
        return image.GetData()[..4];
    }

    [TestCase]
    [RequireGodotRuntime]
    public void AFloatPictureIsEncoded()
    {
        var linear = new Color(0.0314f, 0.2159f, 0.6038f, 1f);
        byte[] screen = [50, 128, 204, 255];

        // An opaque viewport reads back without alpha.
        foreach (Image.Format format in new[] { Image.Format.Rgbh, Image.Format.Rgbah, Image.Format.Rgbf, Image.Format.Rgbaf })
        {
            AssertArray(Encoded(format, linear, true)).ContainsExactly(screen);
        }
    }

    [TestCase]
    [RequireGodotRuntime]
    public void DarkShadesStayApart()
    {
        byte[] darker = Encoded(Image.Format.Rgbh, new Color(0.0020f, 0.0020f, 0.0020f), true);
        byte[] lighter = Encoded(Image.Format.Rgbh, new Color(0.0027f, 0.0027f, 0.0027f), true);

        AssertThat(darker[0]).IsEqual((byte)7);
        AssertThat(lighter[0]).IsEqual((byte)9);
    }

    [TestCase]
    [RequireGodotRuntime]
    public void LightPastWhiteIsWhite()
    {
        AssertArray(Encoded(Image.Format.Rgbah, new Color(4f, -1f, 1f), true)).ContainsExactly(new byte[] { 255, 0, 255, 255 });
    }

    [TestCase]
    [RequireGodotRuntime]
    public void AnEightBitPictureIsEncodedOnlyWhenItHoldsLinearLight()
    {
        var eightBit = new Color(8f / 255f, 8f / 255f, 8f / 255f);

        AssertThat(Encoded(Image.Format.Rgba8, eightBit, true)[0]).IsEqual((byte)49);
        AssertThat(Encoded(Image.Format.Rgba8, eightBit, false)[0]).IsEqual((byte)8);
    }
}
