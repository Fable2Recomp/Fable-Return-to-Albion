using System;
using System.Collections.Generic;
using Godot;

namespace Refii.Models;

/// <summary>
/// Generates and caches the shared <c>256x256</c> seamless multi-scale procedural fur groom texture
/// used by <see cref="Engine_ModernFur"/> (leaving <see cref="Engine_ClassicFur"/>'s 20x128x128
/// slices untouched for Classic mode).
/// </summary>
/// <remarks>
/// Channel packing (<c>RGBA8</c> with coverage-preserving custom mipmap pyramid):
/// <list type="bullet">
///   <item><description><c>R</c>: Tapered multi-tier strand height (<c>0.22..1.00</c>) combining a dense
///   undercoat bed (<c>&gt;= 0.22</c>, blocking glossy base-mesh skin bleed-through), mid-coat fibers,
///   and tall conical guard hairs modulated by Voronoi tuft envelopes.</description></item>
///   <item><description><c>G, B</c>: Seamless toroidal Voronoi tuft pull vectors (<c>[-1..+1]</c> mapped
///   to <c>[0..1]</c>) used to clump fibers into locks toward tips and sculpt 3D tuft micro-normals.</description></item>
///   <item><description><c>A</c>: Per-tuft root cavity and subtle melanin variation (<c>[0.25..0.88]</c>).</description></item>
/// </list>
/// </remarks>
public static class Engine_ModernFurTexture
{
    public const int BaseSize = 256;

    /// <summary>Minimum byte value in channel R at mip 0, guaranteeing solid undercoat occlusion at shell 1.</summary>
    public const byte UndercoatFloorByte = 56;

    private static readonly object CacheGate = new();
    private static ImageTexture? _cached;

    /// <summary>Returns the shared GPU <see cref="ImageTexture"/> with custom coverage-preserving mipmaps.</summary>
    public static ImageTexture Get()
    {
        lock (CacheGate)
        {
            if (_cached is not null && GodotObject.IsInstanceValid(_cached))
            {
                return _cached;
            }
        }

        byte[][] mips = GenerateMipPyramid(BaseSize);
        int totalBytes = 0;
        for (int i = 0; i < mips.Length; i++)
        {
            totalBytes += mips[i].Length;
        }

        byte[] packed = new byte[totalBytes];
        int offset = 0;
        for (int i = 0; i < mips.Length; i++)
        {
            Buffer.BlockCopy(mips[i], 0, packed, offset, mips[i].Length);
            offset += mips[i].Length;
        }

        Image image = Image.CreateFromData(BaseSize, BaseSize, useMipmaps: true, Image.Format.Rgba8, packed);
        ImageTexture created = Refii.Textures.Engine_TextureUpload.CreateFromImageSafe(image);
        Refii.Textures.Engine_TextureUpload.RetireTransientImage(image);

        lock (CacheGate)
        {
            if (_cached is not null && GodotObject.IsInstanceValid(_cached))
            {
                created.Dispose();
                return _cached;
            }

            _cached = created;
            return _cached;
        }
    }

    /// <summary>
    /// Generates the deterministic seamless <c>RGBA8</c> mip pyramid from <paramref name="baseSize"/>
    /// down to <c>1x1</c> in pure managed memory (safe for headless unit tests).
    /// </summary>
    public static byte[][] GenerateMipPyramid(int baseSize = BaseSize)
    {
        if (baseSize <= 0 || (baseSize & (baseSize - 1)) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(baseSize), "Base size must be a positive power of two.");
        }

        const int tuftGrid = 20;
        const int strandGrid = 64;
        const int wispGrid = 96;

        // Precompute seamless jittered cell centers once (avoids per-pixel hash overhead).
        var tuftX = new float[tuftGrid * tuftGrid];
        var tuftY = new float[tuftGrid * tuftGrid];
        var tuftTone = new float[tuftGrid * tuftGrid];
        for (int cy = 0; cy < tuftGrid; cy++)
        {
            for (int cx = 0; cx < tuftGrid; cx++)
            {
                int idx = cy * tuftGrid + cx;
                tuftX[idx] = cx + 0.15f + 0.70f * Hash01(cx, cy, 101u);
                tuftY[idx] = cy + 0.15f + 0.70f * Hash01(cx, cy, 211u);
                tuftTone[idx] = Hash01(cx, cy, 307u);
            }
        }

        var strandX = new float[strandGrid * strandGrid];
        var strandY = new float[strandGrid * strandGrid];
        var strandPeak = new float[strandGrid * strandGrid];
        var strandTone = new float[strandGrid * strandGrid];
        for (int cy = 0; cy < strandGrid; cy++)
        {
            for (int cx = 0; cx < strandGrid; cx++)
            {
                int idx = cy * strandGrid + cx;
                strandX[idx] = cx + 0.14f + 0.72f * Hash01(cx, cy, 409u);
                strandY[idx] = cy + 0.14f + 0.72f * Hash01(cx, cy, 521u);
                float tierRoll = Hash01(cx, cy, 613u);
                float subRoll = Hash01(cx, cy, 701u);
                // Multi-tier distribution: 45% undercoat, 35% mid-coat, 20% guard hairs.
                strandPeak[idx] = tierRoll < 0.45f
                    ? 0.38f + 0.22f * subRoll
                    : tierRoll < 0.80f
                        ? 0.60f + 0.24f * subRoll
                        : 0.83f + 0.17f * (subRoll * subRoll * 0.4f + subRoll * 0.6f);
                strandTone[idx] = Hash01(cx, cy, 809u);
            }
        }

        var wispX = new float[wispGrid * wispGrid];
        var wispY = new float[wispGrid * wispGrid];
        var wispPeak = new float[wispGrid * wispGrid];
        for (int cy = 0; cy < wispGrid; cy++)
        {
            for (int cx = 0; cx < wispGrid; cx++)
            {
                int idx = cy * wispGrid + cx;
                wispX[idx] = cx + 0.18f + 0.64f * Hash01(cx, cy, 907u);
                wispY[idx] = cy + 0.18f + 0.64f * Hash01(cx, cy, 991u);
                float r = Hash01(cx, cy, 1061u);
                wispPeak[idx] = r > 0.72f ? (0.76f + 0.24f * Hash01(cx, cy, 1151u)) : (0.35f + 0.35f * r);
            }
        }

        byte[] level0 = new byte[baseSize * baseSize * 4];
        float invSize = 1f / baseSize;
        const float undercoatFloor = UndercoatFloorByte / 255f;

        for (int py = 0; py < baseSize; py++)
        {
            float v = (py + 0.5f) * invSize;
            float tv = v * tuftGrid;
            int tcy0 = (int)MathF.Floor(tv);

            float sv = v * strandGrid;
            int scy0 = (int)MathF.Floor(sv);

            float wv = v * wispGrid;
            int wcy0 = (int)MathF.Floor(wv);

            for (int px = 0; px < baseSize; px++)
            {
                float u = (px + 0.5f) * invSize;

                // 1. Voronoi tuft field (toroidal 3x3 neighborhood).
                float tu = u * tuftGrid;
                int tcx0 = (int)MathF.Floor(tu);
                float bestDistSq = float.MaxValue;
                float secondDistSq = float.MaxValue;
                float bestDx = 0f;
                float bestDy = 0f;
                float bestTuftTone = 0.5f;

                for (int oy = -1; oy <= 1; oy++)
                {
                    int cy = WrapIndex(tcy0 + oy, tuftGrid);
                    float yWrapShift = (tcy0 + oy - cy);
                    for (int ox = -1; ox <= 1; ox++)
                    {
                        int cx = WrapIndex(tcx0 + ox, tuftGrid);
                        float xWrapShift = (tcx0 + ox - cx);
                        int cIdx = cy * tuftGrid + cx;

                        float dx = (tuftX[cIdx] + xWrapShift) - tu;
                        float dy = (tuftY[cIdx] + yWrapShift) - tv;
                        float d2 = dx * dx + dy * dy;
                        if (d2 < bestDistSq)
                        {
                            secondDistSq = bestDistSq;
                            bestDistSq = d2;
                            bestDx = dx;
                            bestDy = dy;
                            bestTuftTone = tuftTone[cIdx];
                        }
                        else if (d2 < secondDistSq)
                        {
                            secondDistSq = d2;
                        }
                    }
                }

                float tuftDist = MathF.Sqrt(bestDistSq);
                float edgeGap = MathF.Sqrt(MathF.Max(secondDistSq, 0f)) - tuftDist;
                float tuftEnvelope = Math.Clamp(1.06f - tuftDist * 0.28f, 0.72f, 1.06f);
                float tuftCavity = Math.Clamp(0.45f + 0.55f * Math.Clamp(edgeGap * 1.4f, 0f, 1f), 0.35f, 1.0f);

                // 2. Primary conical strands (toroidal 3x3 neighborhood, smooth max envelope).
                float su = u * strandGrid;
                int scx0 = (int)MathF.Floor(su);
                float primaryH = undercoatFloor;
                float primaryTone = 0.5f;

                for (int oy = -1; oy <= 1; oy++)
                {
                    int cy = WrapIndex(scy0 + oy, strandGrid);
                    float yWrapShift = (scy0 + oy - cy);
                    for (int ox = -1; ox <= 1; ox++)
                    {
                        int cx = WrapIndex(scx0 + ox, strandGrid);
                        float xWrapShift = (scx0 + ox - cx);
                        int cIdx = cy * strandGrid + cx;

                        float dx = (strandX[cIdx] + xWrapShift) - su;
                        float dy = (strandY[cIdx] + yWrapShift) - sv;
                        float d2 = dx * dx + dy * dy;
                        if (d2 < 0.85f)
                        {
                            // Smooth conical radial cross-section so each fiber tapers cleanly to a tip.
                            float cone = Math.Clamp(1f - (d2 * 1.18f), 0f, 1f);
                            float h = strandPeak[cIdx] * tuftEnvelope * MathF.Sqrt(cone);
                            if (h > primaryH)
                            {
                                primaryH = h;
                                primaryTone = strandTone[cIdx];
                            }
                        }
                    }
                }

                // 3. Fine guard-hair micro-wisps for close-up crispness.
                float wu = u * wispGrid;
                int wcx0 = (int)MathF.Floor(wu);
                float wispH = undercoatFloor;
                for (int oy = -1; oy <= 1; oy++)
                {
                    int cy = WrapIndex(wcy0 + oy, wispGrid);
                    float yWrapShift = (wcy0 + oy - cy);
                    for (int ox = -1; ox <= 1; ox++)
                    {
                        int cx = WrapIndex(wcx0 + ox, wispGrid);
                        float xWrapShift = (wcx0 + ox - cx);
                        int cIdx = cy * wispGrid + cx;

                        float dx = (wispX[cIdx] + xWrapShift) - wu;
                        float dy = (wispY[cIdx] + yWrapShift) - wv;
                        float d2 = dx * dx + dy * dy;
                        if (d2 < 0.72f)
                        {
                            float cone = Math.Clamp(1f - (d2 * 1.38f), 0f, 1f);
                            float h = wispPeak[cIdx] * tuftEnvelope * MathF.Sqrt(cone);
                            if (h > wispH)
                            {
                                wispH = h;
                            }
                        }
                    }
                }

                float finalH = Math.Clamp(MathF.Max(primaryH, wispH * 0.94f), undercoatFloor, 1f);
                float pullX = Math.Clamp(bestDx * 0.55f + 0.5f, 0f, 1f);
                float pullY = Math.Clamp(bestDy * 0.55f + 0.5f, 0f, 1f);
                float melanin = Math.Clamp(
                    (0.45f * tuftCavity) + (0.30f * bestTuftTone) + (0.25f * primaryTone),
                    0.22f,
                    0.92f);

                int dst = (py * baseSize + px) * 4;
                level0[dst + 0] = (byte)Math.Clamp((int)MathF.Round(finalH * 255f), UndercoatFloorByte, 255);
                level0[dst + 1] = (byte)Math.Clamp((int)MathF.Round(pullX * 255f), 0, 255);
                level0[dst + 2] = (byte)Math.Clamp((int)MathF.Round(pullY * 255f), 0, 255);
                level0[dst + 3] = (byte)Math.Clamp((int)MathF.Round(melanin * 255f), 0, 255);
            }
        }

        // Build custom coverage-preserving mip levels down to 1x1.
        var levels = new List<byte[]>();
        levels.Add(level0);
        int curSize = baseSize;
        byte[] prev = level0;

        while (curSize > 1)
        {
            int nextSize = curSize >> 1;
            byte[] next = new byte[nextSize * nextSize * 4];
            for (int y = 0; y < nextSize; y++)
            {
                int sy0 = y * 2;
                int sy1 = sy0 + 1;
                for (int x = 0; x < nextSize; x++)
                {
                    int sx0 = x * 2;
                    int sx1 = sx0 + 1;

                    int i00 = (sy0 * curSize + sx0) * 4;
                    int i10 = (sy0 * curSize + sx1) * 4;
                    int i01 = (sy1 * curSize + sx0) * 4;
                    int i11 = (sy1 * curSize + sx1) * 4;

                    int r00 = prev[i00], r10 = prev[i10], r01 = prev[i01], r11 = prev[i11];
                    float rMean = (r00 + r10 + r01 + r11) * 0.25f;
                    int rMax = Math.Max(Math.Max(r00, r10), Math.Max(r01, r11));
                    float rCover = 0.48f * rMean + 0.52f * rMax;

                    int gMean = (prev[i00 + 1] + prev[i10 + 1] + prev[i01 + 1] + prev[i11 + 1] + 2) >> 2;
                    int bMean = (prev[i00 + 2] + prev[i10 + 2] + prev[i01 + 2] + prev[i11 + 2] + 2) >> 2;
                    int aMean = (prev[i00 + 3] + prev[i10 + 3] + prev[i01 + 3] + prev[i11 + 3] + 2) >> 2;

                    int dst = (y * nextSize + x) * 4;
                    next[dst + 0] = (byte)Math.Clamp((int)MathF.Round(rCover), UndercoatFloorByte, 255);
                    next[dst + 1] = (byte)gMean;
                    next[dst + 2] = (byte)bMean;
                    next[dst + 3] = (byte)aMean;
                }
            }

            levels.Add(next);
            prev = next;
            curSize = nextSize;
        }

        return levels.ToArray();
    }

    private static int WrapIndex(int v, int period)
    {
        int r = v % period;
        return r < 0 ? r + period : r;
    }

    private static float Hash01(int x, int y, uint seed)
    {
        uint h = (uint)x * 374761393u + (uint)y * 668265263u + seed * 1442695041u;
        h = (h ^ (h >> 13)) * 1274126177u;
        h ^= h >> 16;
        return (h & 0x00FFFFFFu) * (1f / 16777216f);
    }
}
