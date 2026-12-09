using System;
using System.Collections.Generic;

namespace Refii.Level;

public static class Engine_WaterMesh
{
    private const long MaxVerticesPerTile = 1200000;

    /// <summary>
    /// Border of inactive cells kept around active water cells in Modern mode so the 3-pass
    /// Gaussian shoreline mask (`Engine_WaterMask`) fades cleanly to zero instead of clipping on grid squares.
    /// </summary>
    public const int ApronCells = 3;

    /// <summary>
    /// Ring of cells kept at full 1x1 cell resolution near shorelines and tile edges so curves,
    /// coastal surf vertex displacement, and vertex shore probes preserve native resolution.
    /// </summary>
    public const int FineShoreCells = 6;

    /// <summary>Maximum world span (metres) and cell count for a greedily merged flat interior quad.</summary>
    public const float MaxMergedSpanMetres = 4.5f;
    public const int MaxMergedCells = 8;

    /// <summary>
    /// One mesh for a body's tiles. <paramref name="fullPatches"/> (the classic renderer) meshes
    /// each tile as the title does (`sub_82B3A960`): its whole rectangle on a grid of
    /// max(2, min(cells, extent * 0.2)) vertices per axis, every quad kept, the shore left to the
    /// mask's fade; otherwise Modern mode keeps a 3-cell shoreline apron, merges flat deep interior
    /// quads greedily, and emits only referenced vertices.
    /// </summary>
    public static TerrainMesh? BuildBody(WaterBody body, bool fullPatches = false)
    {
        var positions = new List<float>();
        var normals = new List<float>();
        var uvs = new List<float>();
        var indices = new List<int>();

        float height = float.IsFinite(body.BaseHeight) ? body.BaseHeight : 0f;

        foreach (WaterTile tile in body.Tiles)
        {
            int cellsX = Math.Max(tile.CellsX, 1);
            int cellsZ = Math.Max(tile.CellsZ, 1);
            if (fullPatches)
            {
                cellsX = Math.Max(2, Math.Min(cellsX, (int)(Math.Abs(tile.ExtentX) * 0.2f))) - 1;
                cellsZ = Math.Max(2, Math.Min(cellsZ, (int)(Math.Abs(tile.ExtentZ) * 0.2f))) - 1;
            }
            long vertexCount = (long)(cellsX + 1) * (cellsZ + 1);
            if (vertexCount > MaxVerticesPerTile)
            {
                continue;
            }

            float halfX = Math.Abs(tile.ExtentX) * 0.5f;
            float halfZ = Math.Abs(tile.ExtentZ) * 0.5f;
            float x0 = tile.CentreX - halfX;
            float x1 = tile.CentreX + halfX;
            float z0 = tile.CentreZ - halfZ;
            float z1 = tile.CentreZ + halfZ;

            if (fullPatches)
            {
                BuildFullPatchesTile(
                    cellsX, cellsZ, height, x0, x1, z0, z1,
                    positions, normals, uvs, indices);
            }
            else
            {
                BuildModernMergedTile(
                    tile, cellsX, cellsZ, height, x0, x1, z0, z1,
                    positions, normals, uvs, indices);
            }
        }

        if (indices.Count == 0)
        {
            return null;
        }

        return new TerrainMesh
        {
            Width = 0,
            Height = 0,
            Positions = positions.ToArray(),
            Normals = normals.ToArray(),
            Uvs = uvs.ToArray(),
            Indices = indices.ToArray(),
            MinHeight = height,
            MaxHeight = height,
        };
    }

    public const float DefaultChunkSizeMetres = 24.0f;

    /// <summary>
    /// Splits a Modern merged water body into spatial XZ chunks (default 24 m × 24 m) so large winding
    /// rivers cull per section in Hi-Z instead of keeping an entire river visible via one monolith AABB.
    /// </summary>
    public static List<TerrainMesh> BuildBodyChunks(WaterBody body, float chunkSizeMetres = DefaultChunkSizeMetres)
    {
        var chunks = new List<TerrainMesh>();
        TerrainMesh? combined = BuildBody(body, fullPatches: false);
        if (combined is null || combined.Indices.Length < 3)
        {
            return chunks;
        }

        if (chunkSizeMetres <= 0f)
        {
            chunks.Add(combined);
            return chunks;
        }

        float invChunk = 1.0f / chunkSizeMetres;
        float[] srcPos = combined.Positions;
        float[] srcNorm = combined.Normals;
        float[] srcUv = combined.Uvs;
        int[] srcIdx = combined.Indices;
        float height = combined.MinHeight;

        var buckets = new Dictionary<(int Bx, int Bz), (
            List<float> Pos,
            List<float> Norm,
            List<float> Uv,
            List<int> Idx,
            Dictionary<int, int> Remap)>();

        for (int i = 0; i + 2 < srcIdx.Length; i += 3)
        {
            int i0 = srcIdx[i];
            int i1 = srcIdx[i + 1];
            int i2 = srcIdx[i + 2];
            int p0 = i0 * 3;
            int p1 = i1 * 3;
            int p2 = i2 * 3;
            float cx = (srcPos[p0] + srcPos[p1] + srcPos[p2]) * (1.0f / 3.0f);
            float cz = (srcPos[p0 + 2] + srcPos[p1 + 2] + srcPos[p2 + 2]) * (1.0f / 3.0f);
            var key = ((int)MathF.Floor(cx * invChunk), (int)MathF.Floor(cz * invChunk));

            if (!buckets.TryGetValue(key, out var bucket))
            {
                bucket = (new List<float>(), new List<float>(), new List<float>(), new List<int>(), new Dictionary<int, int>());
                buckets[key] = bucket;
            }

            static int MapVertex(
                int srcVertex,
                float[] sPos,
                float[] sNorm,
                float[] sUv,
                List<float> dPos,
                List<float> dNorm,
                List<float> dUv,
                Dictionary<int, int> remap)
            {
                if (remap.TryGetValue(srcVertex, out int existing))
                {
                    return existing;
                }

                int next = dPos.Count / 3;
                remap[srcVertex] = next;
                int sp = srcVertex * 3;
                dPos.Add(sPos[sp]);
                dPos.Add(sPos[sp + 1]);
                dPos.Add(sPos[sp + 2]);
                dNorm.Add(sNorm[sp]);
                dNorm.Add(sNorm[sp + 1]);
                dNorm.Add(sNorm[sp + 2]);
                int su = srcVertex * 2;
                dUv.Add(sUv[su]);
                dUv.Add(sUv[su + 1]);
                return next;
            }

            bucket.Idx.Add(MapVertex(i0, srcPos, srcNorm, srcUv, bucket.Pos, bucket.Norm, bucket.Uv, bucket.Remap));
            bucket.Idx.Add(MapVertex(i1, srcPos, srcNorm, srcUv, bucket.Pos, bucket.Norm, bucket.Uv, bucket.Remap));
            bucket.Idx.Add(MapVertex(i2, srcPos, srcNorm, srcUv, bucket.Pos, bucket.Norm, bucket.Uv, bucket.Remap));
        }

        var keys = new List<(int Bx, int Bz)>(buckets.Keys);
        keys.Sort(static (a, b) =>
        {
            int cmp = a.Bx.CompareTo(b.Bx);
            return cmp != 0 ? cmp : a.Bz.CompareTo(b.Bz);
        });

        foreach ((int Bx, int Bz) k in keys)
        {
            var b = buckets[k];
            chunks.Add(new TerrainMesh
            {
                Width = 0,
                Height = 0,
                Positions = b.Pos.ToArray(),
                Normals = b.Norm.ToArray(),
                Uvs = b.Uv.ToArray(),
                Indices = b.Idx.ToArray(),
                MinHeight = height,
                MaxHeight = height,
            });
        }

        return chunks;
    }

    private static void BuildFullPatchesTile(
        int cellsX, int cellsZ, float height,
        float x0, float x1, float z0, float z1,
        List<float> positions, List<float> normals, List<float> uvs, List<int> indices)
    {
        int baseVertex = positions.Count / 3;

        for (int mz = 0; mz <= cellsZ; mz++)
        {
            float vz = (float)mz / cellsZ;
            float pz = z0 + ((z1 - z0) * vz);

            for (int mx = 0; mx <= cellsX; mx++)
            {
                float vx = (float)mx / cellsX;
                float px = x0 + ((x1 - x0) * vx);

                positions.Add(px);
                positions.Add(height);
                positions.Add(pz);

                normals.Add(0f);
                normals.Add(1f);
                normals.Add(0f);

                uvs.Add(px);
                uvs.Add(pz);
            }
        }

        int rowStride = cellsX + 1;
        for (int mz = 0; mz < cellsZ; mz++)
        {
            for (int mx = 0; mx < cellsX; mx++)
            {
                int v00 = baseVertex + (mz * rowStride) + mx;
                int v10 = v00 + 1;
                int v01 = baseVertex + ((mz + 1) * rowStride) + mx;
                int v11 = v01 + 1;

                indices.Add(v00);
                indices.Add(v11);
                indices.Add(v10);

                indices.Add(v00);
                indices.Add(v01);
                indices.Add(v11);
            }
        }
    }

    private static void BuildModernMergedTile(
        WaterTile tile, int cellsX, int cellsZ, float height,
        float x0, float x1, float z0, float z1,
        List<float> positions, List<float> normals, List<float> uvs, List<int> indices)
    {
        int rowW = cellsX + 1;
        var prefix = new int[(cellsZ + 1) * rowW];
        int activeTotal = 0;

        for (int mz = 0; mz < cellsZ; mz++)
        {
            int rowSum = 0;
            int prevRow = mz * rowW;
            int curRow = (mz + 1) * rowW;
            for (int mx = 0; mx < cellsX; mx++)
            {
                if (IsActive(tile, cellsX, mx, mz))
                {
                    rowSum++;
                    activeTotal++;
                }

                prefix[curRow + mx + 1] = prefix[prevRow + mx + 1] + rowSum;
            }
        }

        if (activeTotal == 0)
        {
            return;
        }

        int RectSum(int rx0, int rz0, int rx1, int rz1) =>
            prefix[rz1 * rowW + rx1] - prefix[rz0 * rowW + rx1] -
            prefix[rz1 * rowW + rx0] + prefix[rz0 * rowW + rx0];

        int cellCount = cellsX * cellsZ;
        var emit = new bool[cellCount];
        var mergeable = new bool[cellCount];
        int fineSize = (2 * FineShoreCells) + 1;
        int fineArea = fineSize * fineSize;
        bool anyEmitted = false;

        for (int mz = 0; mz < cellsZ; mz++)
        {
            int az0 = Math.Max(0, mz - ApronCells);
            int az1 = Math.Min(cellsZ, mz + ApronCells + 1);
            int fz0 = mz - FineShoreCells;
            int fz1 = mz + FineShoreCells + 1;
            bool zInside = fz0 >= 0 && fz1 <= cellsZ;
            int rowBase = mz * cellsX;

            for (int mx = 0; mx < cellsX; mx++)
            {
                int ax0 = Math.Max(0, mx - ApronCells);
                int ax1 = Math.Min(cellsX, mx + ApronCells + 1);
                if (RectSum(ax0, az0, ax1, az1) <= 0)
                {
                    continue;
                }

                int idx = rowBase + mx;
                emit[idx] = true;
                anyEmitted = true;

                if (zInside)
                {
                    int fx0 = mx - FineShoreCells;
                    int fx1 = mx + FineShoreCells + 1;
                    if (fx0 >= 0 && fx1 <= cellsX && RectSum(fx0, fz0, fx1, fz1) == fineArea)
                    {
                        mergeable[idx] = true;
                    }
                }
            }
        }

        if (!anyEmitted)
        {
            return;
        }

        float cellSpanX = Math.Abs(x1 - x0) / cellsX;
        float cellSpanZ = Math.Abs(z1 - z0) / cellsZ;
        int maxMergeX = Math.Clamp((int)MathF.Floor(MaxMergedSpanMetres / Math.Max(cellSpanX, 1e-3f)), 1, MaxMergedCells);
        int maxMergeZ = Math.Clamp((int)MathF.Floor(MaxMergedSpanMetres / Math.Max(cellSpanZ, 1e-3f)), 1, MaxMergedCells);

        var consumed = new bool[cellCount];
        var remap = new int[(cellsX + 1) * (cellsZ + 1)];
        Array.Fill(remap, -1);

        int EmitVertex(int vxIdx, int vzIdx)
        {
            int gridIdx = (vzIdx * rowW) + vxIdx;
            int existing = remap[gridIdx];
            if (existing >= 0)
            {
                return existing;
            }

            float px = x0 + ((x1 - x0) * ((float)vxIdx / cellsX));
            float pz = z0 + ((z1 - z0) * ((float)vzIdx / cellsZ));
            int outIdx = positions.Count / 3;
            remap[gridIdx] = outIdx;

            positions.Add(px);
            positions.Add(height);
            positions.Add(pz);

            normals.Add(0f);
            normals.Add(1f);
            normals.Add(0f);

            uvs.Add(px);
            uvs.Add(pz);
            return outIdx;
        }

        for (int mz = 0; mz < cellsZ; mz++)
        {
            int rowBase = mz * cellsX;
            for (int mx = 0; mx < cellsX; mx++)
            {
                int startIdx = rowBase + mx;
                if (consumed[startIdx] || !emit[startIdx])
                {
                    continue;
                }

                int w = 1;
                int h = 1;
                if (mergeable[startIdx])
                {
                    int limitX = Math.Min(cellsX - mx, maxMergeX);
                    while (w < limitX && !consumed[rowBase + mx + w] && mergeable[rowBase + mx + w])
                    {
                        w++;
                    }

                    int limitZ = Math.Min(cellsZ - mz, maxMergeZ);
                    while (h < limitZ)
                    {
                        int nextRowBase = (mz + h) * cellsX;
                        bool rowOk = true;
                        for (int dx = 0; dx < w; dx++)
                        {
                            int cIdx = nextRowBase + mx + dx;
                            if (consumed[cIdx] || !mergeable[cIdx])
                            {
                                rowOk = false;
                                break;
                            }
                        }

                        if (!rowOk)
                        {
                            break;
                        }

                        h++;
                    }
                }

                for (int dz = 0; dz < h; dz++)
                {
                    int markRow = (mz + dz) * cellsX;
                    for (int dx = 0; dx < w; dx++)
                    {
                        consumed[markRow + mx + dx] = true;
                    }
                }

                int v00 = EmitVertex(mx, mz);
                int v10 = EmitVertex(mx + w, mz);
                int v01 = EmitVertex(mx, mz + h);
                int v11 = EmitVertex(mx + w, mz + h);

                indices.Add(v00);
                indices.Add(v11);
                indices.Add(v10);

                indices.Add(v00);
                indices.Add(v01);
                indices.Add(v11);
            }
        }
    }

    private static bool IsActive(WaterTile tile, int cellsX, int mx, int mz)
    {
        if (tile.Mask.Length == 0)
        {
            return true;
        }

        long index = ((long)mz * cellsX) + mx;
        return index < tile.Mask.Length && tile.Mask[index] != 0;
    }

    /// <summary>
    /// Builds a single watertight VistaOcean <see cref="TerrainMesh"/> spanning <c>centre ± halfExtent</c>
    /// with ~1 m shoreline quads where coastal terrain meets sea level, ~4 m near-offshore bay quads,
    /// and an outer horizon skirt. <c>UV.x</c> stores a smooth wave weight (<c>0..1</c>) that fades to
    /// zero at the outer skirt and underneath sea-level authored <see cref="WaterBody"/> surfaces.
    /// </summary>
    public static TerrainMesh BuildVistaOcean(
        float height,
        float centreX,
        float centreZ,
        float halfExtent,
        GhfHeights? terrainGrid = null,
        IReadOnlyList<WaterBody>? authoredBodies = null)
    {
        const int FineSub = 4;

        float outerMinX = centreX - halfExtent;
        float outerMaxX = centreX + halfExtent;
        float outerMinZ = centreZ - halfExtent;
        float outerMaxZ = centreZ + halfExtent;

        float innerMinX;
        float innerMaxX;
        float innerMinZ;
        float innerMaxZ;
        int nx;
        int nz;

        if (terrainGrid is { Width: > 1, Height: > 1 } grid)
        {
            float gridSpanX = (grid.Width - 1) * grid.Spacing;
            float gridSpanZ = (grid.Height - 1) * grid.Spacing;
            float outerMargin = MathF.Min(64f, halfExtent * 0.1f);
            float pad = 140f;

            innerMinX = MathF.Max(outerMinX + outerMargin, grid.OriginX - pad);
            innerMaxX = MathF.Min(outerMaxX - outerMargin, grid.OriginX + gridSpanX + pad);
            innerMinZ = MathF.Max(outerMinZ + outerMargin, grid.OriginZ - pad);
            innerMaxZ = MathF.Min(outerMaxZ - outerMargin, grid.OriginZ + gridSpanZ + pad);

            float spanX = MathF.Max(innerMaxX - innerMinX, 16f);
            float spanZ = MathF.Max(innerMaxZ - innerMinZ, 16f);
            float coarseStep = MathF.Max(4.0f, MathF.Max(spanX / 180f, spanZ / 180f));
            nx = Math.Clamp((int)MathF.Ceiling(spanX / coarseStep), 4, 180);
            nz = Math.Clamp((int)MathF.Ceiling(spanZ / coarseStep), 4, 180);
        }
        else
        {
            float innerHalf = MathF.Min(240f, halfExtent * 0.5f);
            innerMinX = centreX - innerHalf;
            innerMaxX = centreX + innerHalf;
            innerMinZ = centreZ - innerHalf;
            innerMaxZ = centreZ + innerHalf;
            nx = 48;
            nz = 48;
        }

        // Collect authored sea-level WaterBody tiles so VistaOcean waves stay 0 under marshes and harbors.
        var seaLevelTiles = new List<WaterTile>();
        if (authoredBodies is not null)
        {
            for (int b = 0; b < authoredBodies.Count; b++)
            {
                WaterBody body = authoredBodies[b];
                if (!float.IsFinite(body.BaseHeight) ||
                    body.BaseHeight < height - 0.5f ||
                    body.BaseHeight > height + 2.0f)
                {
                    continue;
                }

                foreach (WaterTile tile in body.Tiles)
                {
                    seaLevelTiles.Add(tile);
                }
            }
        }

        float ComputeAuthoredBodyWaveWeight(float px, float pz)
        {
            if (seaLevelTiles.Count == 0)
            {
                return 1.0f;
            }

            float minActiveDistSq = float.PositiveInfinity;
            for (int t = 0; t < seaLevelTiles.Count; t++)
            {
                WaterTile tile = seaLevelTiles[t];
                float halfX = MathF.Abs(tile.ExtentX) * 0.5f;
                float halfZ = MathF.Abs(tile.ExtentZ) * 0.5f;
                float tx0 = tile.CentreX - halfX;
                float tx1 = tile.CentreX + halfX;
                float tz0 = tile.CentreZ - halfZ;
                float tz1 = tile.CentreZ + halfZ;

                if (px < tx0 - 12f || px > tx1 + 12f || pz < tz0 - 12f || pz > tz1 + 12f)
                {
                    continue;
                }

                int cellsX = Math.Max(tile.CellsX, 1);
                int cellsZ = Math.Max(tile.CellsZ, 1);
                float cellW = (tx1 - tx0) / cellsX;
                float cellH = (tz1 - tz0) / cellsZ;

                int cMinX = Math.Clamp((int)MathF.Floor(((px - 12f) - tx0) / MathF.Max(cellW, 1e-4f)), 0, cellsX - 1);
                int cMaxX = Math.Clamp((int)MathF.Floor(((px + 12f) - tx0) / MathF.Max(cellW, 1e-4f)), 0, cellsX - 1);
                int cMinZ = Math.Clamp((int)MathF.Floor(((pz - 12f) - tz0) / MathF.Max(cellH, 1e-4f)), 0, cellsZ - 1);
                int cMaxZ = Math.Clamp((int)MathF.Floor(((pz + 12f) - tz0) / MathF.Max(cellH, 1e-4f)), 0, cellsZ - 1);

                for (int mz = cMinZ; mz <= cMaxZ; mz++)
                {
                    float cz0 = tz0 + (mz * cellH);
                    float cz1 = cz0 + cellH;
                    float dz = pz < cz0 ? (cz0 - pz) : (pz > cz1 ? (pz - cz1) : 0f);
                    for (int mx = cMinX; mx <= cMaxX; mx++)
                    {
                        if (!IsActive(tile, cellsX, mx, mz))
                        {
                            continue;
                        }

                        float cx0 = tx0 + (mx * cellW);
                        float cx1 = cx0 + cellW;
                        float dx = px < cx0 ? (cx0 - px) : (px > cx1 ? (px - cx1) : 0f);
                        float dSq = (dx * dx) + (dz * dz);
                        if (dSq < minActiveDistSq)
                        {
                            minActiveDistSq = dSq;
                            if (minActiveDistSq <= 16f)
                            {
                                return 0.0f;
                            }
                        }
                    }
                }
            }

            if (float.IsPositiveInfinity(minActiveDistSq))
            {
                return 1.0f;
            }

            float dist = MathF.Sqrt(minActiveDistSq);
            float u = Math.Clamp((dist - 4.0f) / 8.0f, 0.0f, 1.0f);
            return u * u * (3.0f - (2.0f * u));
        }

        // Classify coarse cells overlapping coastal shorelines for 4x4 fine (~1 m) subdivision.
        // Keep perimeter ring (0 and nx-1/nz-1) coarse so the outer horizon skirt stitches cleanly.
        var isFine = new bool[nx * nz];
        float innerSpanX = innerMaxX - innerMinX;
        float innerSpanZ = innerMaxZ - innerMinZ;
        if (terrainGrid is { Width: > 1, Height: > 1 } g)
        {
            float invSpacing = 1.0f / MathF.Max(g.Spacing, 1e-4f);
            float gMaxX = g.OriginX + ((g.Width - 1) * g.Spacing);
            float gMaxZ = g.OriginZ + ((g.Height - 1) * g.Spacing);

            for (int cz = 1; cz < nz - 1; cz++)
            {
                float z0 = innerMinZ + (innerSpanZ * ((float)cz / nz));
                float z1 = innerMinZ + (innerSpanZ * ((float)(cz + 1) / nz));
                float zMid = 0.5f * (z0 + z1);
                if (z1 < g.OriginZ - 2f || z0 > gMaxZ + 2f)
                {
                    continue;
                }

                for (int cx = 1; cx < nx - 1; cx++)
                {
                    float x0 = innerMinX + (innerSpanX * ((float)cx / nx));
                    float x1 = innerMinX + (innerSpanX * ((float)(cx + 1) / nx));
                    if (x1 < g.OriginX - 2f || x0 > gMaxX + 2f)
                    {
                        continue;
                    }

                    float xMid = 0.5f * (x0 + x1);
                    if (ComputeAuthoredBodyWaveWeight(xMid, zMid) <= 0.01f)
                    {
                        continue;
                    }

                    float minH = float.PositiveInfinity;
                    float maxH = float.NegativeInfinity;
                    bool anyInBounds = false;
                    for (int sz = 0; sz <= 2; sz++)
                    {
                        float pz = z0 + ((z1 - z0) * (sz * 0.5f));
                        if (pz < g.OriginZ || pz > gMaxZ)
                        {
                            continue;
                        }
                        float fgz = Math.Clamp((pz - g.OriginZ) * invSpacing, 0f, g.Height - 1.0001f);
                        int gz0 = Math.Clamp((int)MathF.Floor(fgz), 0, g.Height - 2);
                        float tz = fgz - gz0;

                        for (int sx = 0; sx <= 2; sx++)
                        {
                            float px = x0 + ((x1 - x0) * (sx * 0.5f));
                            if (px < g.OriginX || px > gMaxX)
                            {
                                continue;
                            }
                            anyInBounds = true;
                            float fgx = Math.Clamp((px - g.OriginX) * invSpacing, 0f, g.Width - 1.0001f);
                            int gx0 = Math.Clamp((int)MathF.Floor(fgx), 0, g.Width - 2);
                            float tx = fgx - gx0;

                            float h00 = g.Values[(gz0 * g.Width) + gx0];
                            float h10 = g.Values[(gz0 * g.Width) + gx0 + 1];
                            float h01 = g.Values[((gz0 + 1) * g.Width) + gx0];
                            float h11 = g.Values[((gz0 + 1) * g.Width) + gx0 + 1];
                            float hx0 = h00 + ((h10 - h00) * tx);
                            float hx1 = h01 + ((h11 - h01) * tx);
                            float hSample = hx0 + ((hx1 - hx0) * tz);

                            if (hSample < minH) minH = hSample;
                            if (hSample > maxH) maxH = hSample;
                        }
                    }

                    if (anyInBounds && minH <= height + 2.5f && maxH >= height - 4.5f)
                    {
                        isFine[(cz * nx) + cx] = true;
                    }
                }
            }
        }

        var positions = new List<float>();
        var normals = new List<float>();
        var uvs = new List<float>();
        var indices = new List<int>();
        var vertexCache = new Dictionary<long, int>();

        int fineW = nx * FineSub;
        int fineH = nz * FineSub;
        float fadeSpan = MathF.Min(32.0f, MathF.Min(innerSpanX, innerSpanZ) * 0.2f);

        int EmitInnerVertex(int fx, int fz)
        {
            long key = ((long)fz * (fineW + 1)) + fx;
            if (vertexCache.TryGetValue(key, out int existing))
            {
                return existing;
            }

            float px = innerMinX + (innerSpanX * ((float)fx / fineW));
            float pz = innerMinZ + (innerSpanZ * ((float)fz / fineH));
            float edgeDist = MathF.Min(
                MathF.Min(px - innerMinX, innerMaxX - px),
                MathF.Min(pz - innerMinZ, innerMaxZ - pz));
            float edgeT = Math.Clamp(edgeDist / MathF.Max(fadeSpan, 1e-4f), 0.0f, 1.0f);
            float edgeWeight = edgeT * edgeT * (3.0f - (2.0f * edgeT));
            float waveWeight = edgeWeight * ComputeAuthoredBodyWaveWeight(px, pz);

            int idx = positions.Count / 3;
            vertexCache[key] = idx;
            positions.Add(px);
            positions.Add(height);
            positions.Add(pz);
            normals.Add(0f);
            normals.Add(1f);
            normals.Add(0f);
            uvs.Add(waveWeight);
            uvs.Add(1.0f);
            return idx;
        }

        bool IsFineCell(int cx, int cz) =>
            cx >= 0 && cx < nx && cz >= 0 && cz < nz && isFine[(cz * nx) + cx];

        for (int cz = 0; cz < nz; cz++)
        {
            int fz0 = cz * FineSub;
            int fz1 = fz0 + FineSub;
            for (int cx = 0; cx < nx; cx++)
            {
                int fx0 = cx * FineSub;
                int fx1 = fx0 + FineSub;

                if (IsFineCell(cx, cz))
                {
                    for (int sz = 0; sz < FineSub; sz++)
                    {
                        for (int sx = 0; sx < FineSub; sx++)
                        {
                            int v00 = EmitInnerVertex(fx0 + sx, fz0 + sz);
                            int v10 = EmitInnerVertex(fx0 + sx + 1, fz0 + sz);
                            int v01 = EmitInnerVertex(fx0 + sx, fz0 + sz + 1);
                            int v11 = EmitInnerVertex(fx0 + sx + 1, fz0 + sz + 1);
                            indices.Add(v00);
                            indices.Add(v11);
                            indices.Add(v10);
                            indices.Add(v00);
                            indices.Add(v01);
                            indices.Add(v11);
                        }
                    }
                    continue;
                }

                bool nbFineN = IsFineCell(cx, cz - 1);
                bool nbFineS = IsFineCell(cx, cz + 1);
                bool nbFineW = IsFineCell(cx - 1, cz);
                bool nbFineE = IsFineCell(cx + 1, cz);

                if (!nbFineN && !nbFineS && !nbFineW && !nbFineE)
                {
                    int v00 = EmitInnerVertex(fx0, fz0);
                    int v10 = EmitInnerVertex(fx1, fz0);
                    int v01 = EmitInnerVertex(fx0, fz1);
                    int v11 = EmitInnerVertex(fx1, fz1);
                    indices.Add(v00);
                    indices.Add(v11);
                    indices.Add(v10);
                    indices.Add(v00);
                    indices.Add(v01);
                    indices.Add(v11);
                }
                else
                {
                    // Center fan eliminates T-junctions on any edge shared with a subdivided coastal cell.
                    int vc = EmitInnerVertex(fx0 + (FineSub / 2), fz0 + (FineSub / 2));

                    int stepN = nbFineN ? 1 : FineSub;
                    for (int fx = fx1; fx > fx0; fx -= stepN)
                    {
                        indices.Add(vc);
                        indices.Add(EmitInnerVertex(fx, fz0));
                        indices.Add(EmitInnerVertex(fx - stepN, fz0));
                    }

                    int stepW = nbFineW ? 1 : FineSub;
                    for (int fz = fz0; fz < fz1; fz += stepW)
                    {
                        indices.Add(vc);
                        indices.Add(EmitInnerVertex(fx0, fz));
                        indices.Add(EmitInnerVertex(fx0, fz + stepW));
                    }

                    int stepS = nbFineS ? 1 : FineSub;
                    for (int fx = fx0; fx < fx1; fx += stepS)
                    {
                        indices.Add(vc);
                        indices.Add(EmitInnerVertex(fx, fz1));
                        indices.Add(EmitInnerVertex(fx + stepS, fz1));
                    }

                    int stepE = nbFineE ? 1 : FineSub;
                    for (int fz = fz1; fz > fz0; fz -= stepE)
                    {
                        indices.Add(vc);
                        indices.Add(EmitInnerVertex(fx1, fz));
                        indices.Add(EmitInnerVertex(fx1, fz - stepE));
                    }
                }
            }
        }

        // Emit the 4 outer horizon corners (UV.x = 0) and stitch seamlessly from the inner coarse perimeter.
        int EmitOuterCorner(float px, float pz)
        {
            int idx = positions.Count / 3;
            positions.Add(px);
            positions.Add(height);
            positions.Add(pz);
            normals.Add(0f);
            normals.Add(1f);
            normals.Add(0f);
            uvs.Add(0.0f);
            uvs.Add(0.0f);
            return idx;
        }

        int c00 = EmitOuterCorner(outerMinX, outerMinZ);
        int c10 = EmitOuterCorner(outerMaxX, outerMinZ);
        int c01 = EmitOuterCorner(outerMinX, outerMaxZ);
        int c11 = EmitOuterCorner(outerMaxX, outerMaxZ);

        // Top skirt (z = innerMinZ -> c00 / c10)
        for (int cx = 0; cx < nx; cx++)
        {
            int i0 = EmitInnerVertex(cx * FineSub, 0);
            int i1 = EmitInnerVertex((cx + 1) * FineSub, 0);
            indices.Add(i0);
            indices.Add(i1);
            indices.Add(c00);
        }
        indices.Add(EmitInnerVertex(fineW, 0));
        indices.Add(c10);
        indices.Add(c00);

        // Bottom skirt (z = innerMaxZ -> c01 / c11)
        for (int cx = 0; cx < nx; cx++)
        {
            int i0 = EmitInnerVertex(cx * FineSub, fineH);
            int i1 = EmitInnerVertex((cx + 1) * FineSub, fineH);
            indices.Add(i0);
            indices.Add(c01);
            indices.Add(i1);
        }
        indices.Add(EmitInnerVertex(fineW, fineH));
        indices.Add(c01);
        indices.Add(c11);

        // Left skirt (x = innerMinX -> c00 / c01)
        for (int cz = 0; cz < nz; cz++)
        {
            int i0 = EmitInnerVertex(0, cz * FineSub);
            int i1 = EmitInnerVertex(0, (cz + 1) * FineSub);
            indices.Add(i0);
            indices.Add(c00);
            indices.Add(i1);
        }
        indices.Add(EmitInnerVertex(0, fineH));
        indices.Add(c00);
        indices.Add(c01);

        // Right skirt (x = innerMaxX -> c10 / c11)
        for (int cz = 0; cz < nz; cz++)
        {
            int i0 = EmitInnerVertex(fineW, cz * FineSub);
            int i1 = EmitInnerVertex(fineW, (cz + 1) * FineSub);
            indices.Add(i0);
            indices.Add(i1);
            indices.Add(c10);
        }
        indices.Add(EmitInnerVertex(fineW, fineH));
        indices.Add(c11);
        indices.Add(c10);

        return new TerrainMesh
        {
            Width = 0,
            Height = 0,
            Positions = positions.ToArray(),
            Normals = normals.ToArray(),
            Uvs = uvs.ToArray(),
            Indices = indices.ToArray(),
            MinHeight = height,
            MaxHeight = height,
        };
    }
}
