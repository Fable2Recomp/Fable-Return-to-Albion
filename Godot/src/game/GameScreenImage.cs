using System;
using System.Runtime.InteropServices;
using Godot;
using Refii.Textures;

namespace Refii.Game;

/// <summary>A viewport's picture as the player sees it, ready to be written to a file.</summary>
public static class GameScreenImage
{
    /// <summary>What <paramref name="viewport"/> last drew, in sRGB.</summary>
    public static Image Capture(Viewport viewport)
    {
        Image image = viewport.GetTexture().GetImage();
        Encode(image, viewport.UseHdr2D);
        return image;
    }

    /// <summary>
    /// Turns what a viewport reads back as into 8-bit sRGB. <paramref name="hdr2D"/> is whether the
    /// viewport held linear light, which is so whatever the display is.
    /// </summary>
    public static void Encode(Image image, bool hdr2D)
    {
        // Image.LinearToSrgb only takes eight bits per channel and leaves a float picture as it is.
        // Going down to eight bits first would leave a dark scene only a few shades, so a float
        // picture is encoded from the values it holds.
        switch (image.GetFormat())
        {
            case Image.Format.Rgbf:
                image.Convert(Image.Format.Rgbh);
                break;
            case Image.Format.Rgbaf:
                image.Convert(Image.Format.Rgbah);
                break;
        }

        switch (image.GetFormat())
        {
            // An opaque viewport reads back without alpha.
            case Image.Format.Rgbh:
                EncodeHalves(image, 3, Image.Format.Rgb8);
                return;
            case Image.Format.Rgbah:
                EncodeHalves(image, 4, Image.Format.Rgba8);
                return;
        }

        if (image.GetFormat() is not Image.Format.Rgba8)
        {
            image.Convert(Image.Format.Rgba8);
        }

        if (hdr2D)
        {
            image.LinearToSrgb();
        }
    }

    private static void EncodeHalves(Image image, int channels, Image.Format format)
    {
        using var source = new Engine_ImageBytes(image);
        ReadOnlySpan<ushort> halves = MemoryMarshal.Cast<byte, ushort>(source.Span);
        byte[] encoded = new byte[halves.Length];
        for (int at = 0; at < halves.Length; ++at)
        {
            encoded[at] = at % channels == 3 ? Alpha[halves[at]] : Srgb[halves[at]];
        }

        image.SetData(image.GetWidth(), image.GetHeight(), image.HasMipmaps(), format, encoded);
    }

    /// <summary>The byte for each of the 65536 half floats.</summary>
    private static readonly byte[] Srgb = Table(value =>
        value <= 0.0031308f ? value * 12.92f : (1.055f * MathF.Pow(value, 1f / 2.4f)) - 0.055f);

    private static readonly byte[] Alpha = Table(value => value);

    private static byte[] Table(Func<float, float> curve)
    {
        byte[] table = new byte[ushort.MaxValue + 1];
        for (int bits = 0; bits < table.Length; ++bits)
        {
            float value = (float)BitConverter.UInt16BitsToHalf((ushort)bits);
            table[bits] = value > 0f ? (byte)MathF.Round(curve(MathF.Min(value, 1f)) * 255f) : (byte)0;
        }

        return table;
    }
}
