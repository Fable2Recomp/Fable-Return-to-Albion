using System;
using System.Buffers.Binary;

namespace Refii.Gdb;

/// <summary>
/// Parses, validates, and selects monotonic 4-byte versioned GDB magic headers
/// (<c>GDB\0</c>, <c>GDB\xff</c>, <c>GDC\xff</c>, <c>GDD\xff</c>, <c>GDE\xff</c>)
/// matching the guest's <c>if (v28 &gt;= a3)</c> check in Fable 3 TU3 (<c>sub_82D342A8</c>).
/// </summary>
public static class GdbMagic
{
    /// <summary>Default Fable 2 and base Fable 3 magic (<c>GDB\0</c> = <c>0x47444200</c>).</summary>
    public const uint DefaultMagic = 0x47444200u;

    /// <summary>
    /// Returns true when <paramref name="bytes"/> starts with a valid 4-byte GDB magic:
    /// <c>'G'</c>, <c>'D'</c>, <c>'A'..'Z'</c>, and trailing byte <c>0x00</c> or <c>0xFF</c>.
    /// </summary>
    public static bool IsValidHeader(ReadOnlySpan<byte> bytes)
    {
        return bytes.Length >= 4
            && bytes[0] == (byte)'G'
            && bytes[1] == (byte)'D'
            && bytes[2] >= (byte)'A'
            && bytes[2] <= (byte)'Z'
            && (bytes[3] == 0x00 || bytes[3] == 0xFF);
    }

    /// <summary>
    /// Returns true when <paramref name="magic"/> encodes a valid 4-byte big-endian GDB magic.
    /// </summary>
    public static bool IsValidVersionWord(uint magic)
    {
        byte b0 = (byte)(magic >> 24);
        byte b1 = (byte)(magic >> 16);
        byte b2 = (byte)(magic >> 8);
        byte b3 = (byte)magic;
        return b0 == (byte)'G'
            && b1 == (byte)'D'
            && b2 >= (byte)'A'
            && b2 <= (byte)'Z'
            && (b3 == 0x00 || b3 == 0xFF);
    }

    /// <summary>
    /// Reads the big-endian 32-bit GDB version word from the first 4 bytes of <paramref name="bytes"/>.
    /// </summary>
    public static uint ReadVersionWord(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 4)
        {
            throw new ArgumentException("GDB buffer is shorter than 4 bytes.", nameof(bytes));
        }

        return BinaryPrimitives.ReadUInt32BigEndian(bytes);
    }

    /// <summary>
    /// Reads the big-endian 32-bit GDB version word if <paramref name="bytes"/> has a valid magic;
    /// otherwise returns <see cref="DefaultMagic"/>.
    /// </summary>
    public static uint ReadVersionWordOrDefault(ReadOnlySpan<byte> bytes)
    {
        return IsValidHeader(bytes) ? ReadVersionWord(bytes) : DefaultMagic;
    }

    /// <summary>
    /// Enforces monotonic GDB layering (<c>overlayMagic &gt;= baseMagic</c>) so stale TU patches
    /// (e.g. <c>GDC\xff</c>) are never applied over newer DLC databases (e.g. <c>GDE\xff</c>).
    /// </summary>
    public static bool ShouldApplyOverlay(ReadOnlySpan<byte> baseBytes, ReadOnlySpan<byte> overlayBytes)
    {
        return IsValidHeader(baseBytes)
            && IsValidHeader(overlayBytes)
            && ReadVersionWord(overlayBytes) >= ReadVersionWord(baseBytes);
    }

    /// <summary>
    /// Selects the highest valid version word across <paramref name="baseMagic"/>,
    /// <paramref name="overlayMagic"/>, and <see cref="DefaultMagic"/>.
    /// </summary>
    public static uint SelectOutputMagic(uint baseMagic, uint overlayMagic = 0u)
    {
        uint validBase = IsValidVersionWord(baseMagic) ? baseMagic : DefaultMagic;
        uint validOverlay = IsValidVersionWord(overlayMagic) ? overlayMagic : DefaultMagic;
        return Math.Max(DefaultMagic, Math.Max(validBase, validOverlay));
    }
}
