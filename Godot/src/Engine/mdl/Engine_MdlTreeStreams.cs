using System;
using System.Collections.Generic;
using System.Threading;
using Godot;

namespace Refii.Models;

/// <summary>
/// A tree part's wind lanes, per emitted vertex, for the title's tree vertex shaders.
/// </summary>
/// <remarks>
/// The tree declaration (`sub_82A70510`, types from the table at 0x83316CC0) is the rigid layout
/// with three elements appended to the 36-byte stream: POSITION1 FLOAT16_4 (0x001A2360) at +20,
/// COLOR1 and COLOR2 D3DCOLOR (0x00182886) at +28 and +32. The shaders read POSITION1's xyz (the
/// point the vertex sways about, in the file's axes) and both colours whole; a D3DCOLOR is the
/// big-endian ARGB word, fetched as (R, G, B, A) / 255. The mesh builder carries POSITION1 in
/// CUSTOM3.yzw — CUSTOM3.x is an AMB2 vertex's cluster offset — and the colours in CUSTOM1 and
/// CUSTOM2, where the translator maps them for the tree family.
/// </remarks>
public static class Engine_MdlTreeStreams
{
    private const int Stride = 36;

    /// <summary>
    /// The three lanes for the vertices named by <paramref name="sourceVertices"/>, four floats a
    /// vertex each (<paramref name="pivots"/> with x left for the cluster offset). False when any
    /// of them is not in a tree part.
    /// </summary>
    public static bool TryRead(
        byte[] data, MdlInfo info, int[] sourceVertices,
        out float[] pivots, out float[] colour1, out float[] colour2)
    {
        pivots = colour1 = colour2 = Array.Empty<float>();
        data = info.Body ?? data;
        IReadOnlyList<MdlMeshBuffer> buffers = info.MeshBuffers;
        if (sourceVertices.Length == 0 || buffers.Count == 0)
        {
            return false;
        }
        var starts = new int[buffers.Count];
        int running = 0;
        bool anyTree = false;
        for (int b = 0; b < buffers.Count; b++)
        {
            starts[b] = running;
            running += (int)buffers[b].VertexCount;
            anyTree |= IsTreeLayout(buffers[b]);
        }
        if (!anyTree)
        {
            return false;
        }

        int count = sourceVertices.Length;
        var p = new float[count * 4];
        var c1 = new float[count * 4];
        var c2 = new float[count * 4];
        int at = 0;
        for (int v = 0; v < count; v++)
        {
            int source = sourceVertices[v];
            if (source < 0 || source >= running)
            {
                return false;
            }
            while (at + 1 < buffers.Count && source >= starts[at + 1])
            {
                at++;
            }
            while (at > 0 && source < starts[at])
            {
                at--;
            }
            MdlMeshBuffer mb = buffers[at];
            if (!IsTreeLayout(mb))
            {
                return false;
            }
            int vertex = mb.VertexOffset + (source - starts[at]) * Stride;
            if (vertex + Stride > data.Length)
            {
                return false;
            }
            p[v * 4 + 1] = Half(data, vertex + 20);
            p[v * 4 + 2] = Half(data, vertex + 22);
            p[v * 4 + 3] = Half(data, vertex + 24);
            Colour(data, vertex + 28, c1, v * 4);
            Colour(data, vertex + 32, c2, v * 4);
        }
        pivots = p;
        colour1 = c1;
        colour2 = c2;
        return true;
    }

    /// <summary>
    /// The 36-byte tree stream: an engine tree part, or a foliage-path tree part, which ships the
    /// same seven elements at the same offsets (Engine_MdlFoliage reads its position, normal and
    /// UV from them).
    /// </summary>
    public static bool IsTreeLayout(MdlMeshBuffer mb) =>
        mb.IsEngineTree || (mb.IsFoliagePath && mb.FoliageVertexStride == Stride);

    private static float Half(byte[] data, int at) =>
        MdlReader.HalfToFloat((ushort)((data[at] << 8) | data[at + 1]));

    private static void Colour(byte[] data, int at, float[] into, int to)
    {
        into[to] = data[at + 1] / 255f;
        into[to + 1] = data[at + 2] / 255f;
        into[to + 2] = data[at + 3] / 255f;
        into[to + 3] = data[at] / 255f;
    }

    public const string LeanKey = "android_lean_tree_streams";

    private static int _leanState = -1; // -1 unread, 0 false, 1 true
    private static int _leanHooked;

    /// <summary>Whether <see cref="LeanKey"/> is on (default true), cached thread-safely and invalidated on live change.</summary>
    public static bool LeanEnabled
    {
        get
        {
            int state = Volatile.Read(ref _leanState);
            if (state >= 0) return state != 0;
            bool on = true;
            try
            {
                on = Refii.Core.Engine_RefiiConfig.Bool(Refii.Core.Engine_RefiiConfig.Read(out _), LeanKey, true);
            }
            catch (Exception)
            {
                on = true;
            }

            if (Interlocked.CompareExchange(ref _leanHooked, 1, 0) == 0)
            {
                Refii.Core.Engine_RefiiConfig.OnConfigChanged += (name, _) =>
                {
                    if (string.Equals(name, LeanKey, StringComparison.OrdinalIgnoreCase))
                    {
                        Volatile.Write(ref _leanState, -1);
                    }
                };
            }

            Volatile.Write(ref _leanState, on ? 1 : 0);
            return on;
        }
    }

    /// <summary>True when the key is enabled outside the classic renderer (its shaders read all three streams).</summary>
    public static bool LeanWanted(bool keyOn, bool classicActive) => keyOn && !classicActive;

    /// <summary>Whether lean tree streams are active for the current renderer state.</summary>
    public static bool LeanWanted() => LeanWanted(LeanEnabled, Engine_ClassicMaterial.Active);

    /// <summary>Floats in 0..1 as RGBA8_UNORM bytes, rounded to nearest: exact for D3DCOLOR / 255, and clamped otherwise.</summary>
    public static byte[] ToRgba8(ReadOnlySpan<float> values)
    {
        var bytes = new byte[values.Length];
        for (int i = 0; i < bytes.Length; i++)
        {
            float v = values[i];
            bytes[i] = v <= 0f ? (byte)0 : v >= 1f ? (byte)255 : (byte)MathF.Round(v * 255f);
        }

        return bytes;
    }

    /// <summary>A tree surface's arrays by shape: CUSTOM1..3 floats and no CUSTOM0.</summary>
    public static bool IsTreeShape(Godot.Collections.Array arrays) =>
        arrays.Count > (int)Mesh.ArrayType.Custom3 &&
        arrays[(int)Mesh.ArrayType.Custom0].VariantType == Variant.Type.Nil &&
        arrays[(int)Mesh.ArrayType.Custom1].VariantType == Variant.Type.PackedFloat32Array &&
        arrays[(int)Mesh.ArrayType.Custom2].VariantType == Variant.Type.PackedFloat32Array &&
        arrays[(int)Mesh.ArrayType.Custom3].VariantType == Variant.Type.PackedFloat32Array &&
        arrays[(int)Mesh.ArrayType.Custom1].AsFloat32Array().Length ==
            arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array().Length * 4;

    /// <summary>
    /// The arrays to hand Godot: <paramref name="arrays"/> itself unless this is a tree surface
    /// and <see cref="LeanWanted()"/>, then a shallow copy with CUSTOM1 as bytes and CUSTOM2/3 gone.
    /// </summary>
    public static Godot.Collections.Array ForGodot(Godot.Collections.Array arrays)
    {
        if (!LeanWanted() || !IsTreeShape(arrays)) return arrays;
        Godot.Collections.Array lean = arrays.Duplicate(false);
        lean[(int)Mesh.ArrayType.Custom1] = ToRgba8(arrays[(int)Mesh.ArrayType.Custom1].AsFloat32Array());
        lean[(int)Mesh.ArrayType.Custom2] = default(Variant);
        lean[(int)Mesh.ArrayType.Custom3] = default(Variant);
        return lean;
    }
}
