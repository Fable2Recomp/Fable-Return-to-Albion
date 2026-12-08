using System;
using System.Collections.Generic;

namespace Refii.Level;

/// <summary>
/// The ground height under a point, from every landscape grid a level states (the .ghf grids
/// and the vistas' .ehf height textures), in region space before the root's mirror.
/// </summary>
/// <remarks>
/// A heightfield is single-valued and opaque, so anything below it at a point is hidden from
/// every eye above it there. That makes "water under the ground" a static fact rather than a
/// visibility guess. Where grids overlap (a vista's seam with the main grid) they agree to one
/// 16-bit step; the first grid covering a point answers.
/// </remarks>
public sealed class Engine_LandscapeGround
{
    private readonly List<GhfHeights> _grids = new();

    public int GridCount => _grids.Count;

    public void Add(GhfHeights grid)
    {
        if (grid.Width > 1 && grid.Height > 1 && grid.Spacing > 0f)
        {
            _grids.Add(grid);
        }
    }

    /// <summary>Bilinear ground height at (x, z); false where no grid covers the point.</summary>
    public bool TryHeight(float x, float z, out float height)
    {
        foreach (GhfHeights grid in _grids)
        {
            float u = (x - grid.OriginX) / grid.Spacing;
            float v = (z - grid.OriginZ) / grid.Spacing;
            if (u < 0f || v < 0f || u > grid.Width - 1 || v > grid.Height - 1)
            {
                continue;
            }

            int x0 = Math.Min((int)u, grid.Width - 2);
            int z0 = Math.Min((int)v, grid.Height - 2);
            float fx = u - x0;
            float fz = v - z0;
            float[] h = grid.Values;
            int row0 = z0 * grid.Width;
            int row1 = row0 + grid.Width;
            float near = h[row0 + x0] + ((h[row0 + x0 + 1] - h[row0 + x0]) * fx);
            float far = h[row1 + x0] + ((h[row1 + x0 + 1] - h[row1 + x0]) * fx);
            height = near + ((far - near) * fz);
            return true;
        }

        height = 0f;
        return false;
    }

    /// <summary>Terrain within 3 cm of <see cref="WaterBody.BaseHeight"/> is treated as flush/ice-covered.</summary>
    public const float ShallowCoverClearance = 0.03f;

    /// <summary>Fraction of positive-depth cells within <see cref="ShallowCoverClearance"/> classifying a body as terrain/ice-covered.</summary>
    public const float ShallowCoverBodyFraction = 0.50f;

    /// <summary>Minimum water depth required to seed a genuine open-water pool during pruning.</summary>
    public const float OpenPoolSeedDepth = 0.25f;

    /// <summary>Flood-fill edge depth threshold separating open-water banks from flush ice sheets.</summary>
    public const float OpenPoolEdgeDepth = 0.04f;

    /// <summary>Minimum connected cell count required to retain an open-water pool.</summary>
    public const int MinOpenPoolCells = 8;

    /// <summary>
    /// Water cells of a body that are not under ground — the ground at the cell's centre is
    /// below the surface, or no grid covers it. With <paramref name="firstOnly"/> it stops at one.
    /// </summary>
    public int OpenCells(WaterBody body, bool firstOnly, out int waterCells)
    {
        int open = 0;
        waterCells = 0;
        foreach (WaterTile tile in body.Tiles)
        {
            if (tile.CellsX <= 0 || tile.CellsZ <= 0 || tile.Mask.Length < tile.CellsX * tile.CellsZ)
            {
                continue;
            }

            float cellX = tile.ExtentX / tile.CellsX;
            float cellZ = tile.ExtentZ / tile.CellsZ;
            float minX = tile.CentreX - (tile.ExtentX * 0.5f);
            float minZ = tile.CentreZ - (tile.ExtentZ * 0.5f);
            for (int row = 0; row < tile.CellsZ; row++)
            {
                for (int col = 0; col < tile.CellsX; col++)
                {
                    if (tile.Mask[(row * tile.CellsX) + col] == 0)
                    {
                        continue;
                    }

                    waterCells++;
                    float x = minX + ((col + 0.5f) * cellX);
                    float z = minZ + ((row + 0.5f) * cellZ);
                    if (!TryHeight(x, z, out float ground) || ground < body.BaseHeight)
                    {
                        open++;
                        if (firstOnly)
                        {
                            return open;
                        }
                    }
                }
            }
        }

        return open;
    }

    /// <summary>
    /// Drops underground bodies and prunes ice-sheet / terrain-covered water cells before mesh or mask
    /// generation. Normal open bodies are returned untouched with zero allocations.
    /// </summary>
    public WaterBody? PruneTerrainCoveredWater(WaterBody body, out int removedCells, out int keptCells)
    {
        removedCells = 0;
        keptCells = 0;
        if (_grids.Count == 0 || body.Tiles.Count == 0)
        {
            return body;
        }

        const float unmappedOpenDepth = 1.0f;
        int maskedTotal = 0;
        int positiveCells = 0;
        int shallowCoveredCells = 0;
        int deepOpenCells = 0;

        foreach (WaterTile tile in body.Tiles)
        {
            if (!TryGetTileGrid(tile, out float minX, out float minZ, out float cellX, out float cellZ))
            {
                continue;
            }

            for (int row = 0; row < tile.CellsZ; row++)
            {
                float z = minZ + ((row + 0.5f) * cellZ);
                int rowBase = row * tile.CellsX;
                for (int col = 0; col < tile.CellsX; col++)
                {
                    if (tile.Mask[rowBase + col] == 0)
                    {
                        continue;
                    }

                    maskedTotal++;
                    float x = minX + ((col + 0.5f) * cellX);
                    float depth = TryHeight(x, z, out float ground) ? body.BaseHeight - ground : unmappedOpenDepth;
                    if (depth > 0f)
                    {
                        positiveCells++;
                        if (depth <= ShallowCoverClearance)
                        {
                            shallowCoveredCells++;
                        }

                        if (depth > OpenPoolSeedDepth)
                        {
                            deepOpenCells++;
                        }
                    }
                }
            }
        }

        if (positiveCells == 0)
        {
            removedCells = maskedTotal;
            return null;
        }

        if ((float)shallowCoveredCells / positiveCells < ShallowCoverBodyFraction)
        {
            keptCells = maskedTotal;
            return body;
        }

        if (deepOpenCells < MinOpenPoolCells)
        {
            removedCells = maskedTotal;
            return null;
        }

        var pruned = new WaterBody
        {
            ParamA = body.ParamA,
            BaseHeight = body.BaseHeight,
            NormalMapPath = body.NormalMapPath,
            SecondaryMapPath = body.SecondaryMapPath,
        };
        Array.Copy(body.Params, pruned.Params, Math.Min(body.Params.Length, pruned.Params.Length));

        foreach (WaterTile tile in body.Tiles)
        {
            if (TryPruneTile(tile, body.BaseHeight, unmappedOpenDepth, out WaterTile? prunedTile, out int tileKept))
            {
                pruned.Tiles.Add(prunedTile!);
                keptCells += tileKept;
            }
        }

        pruned.DeclaredTileCount = (uint)pruned.Tiles.Count;
        removedCells = Math.Max(0, maskedTotal - keptCells);
        return keptCells == 0 ? null : pruned;
    }

    private bool TryPruneTile(
        WaterTile tile, float baseHeight, float unmappedOpenDepth, out WaterTile? prunedTile, out int keptCells)
    {
        prunedTile = null;
        keptCells = 0;
        if (!TryGetTileGrid(tile, out float minX, out float minZ, out float cellX, out float cellZ))
        {
            return false;
        }

        int cellsX = tile.CellsX;
        int cellsZ = tile.CellsZ;
        int cellCount = cellsX * cellsZ;
        var depths = new float[cellCount];

        for (int row = 0; row < cellsZ; row++)
        {
            float z = minZ + ((row + 0.5f) * cellZ);
            int rowBase = row * cellsX;
            for (int col = 0; col < cellsX; col++)
            {
                int idx = rowBase + col;
                if (tile.Mask[idx] == 0)
                {
                    continue;
                }

                float x = minX + ((col + 0.5f) * cellX);
                depths[idx] = TryHeight(x, z, out float ground) ? baseHeight - ground : unmappedOpenDepth;
            }
        }

        var visited = new bool[cellCount];
        var newMask = new byte[cellCount];
        var queue = new Queue<int>();
        var component = new List<int>();

        for (int idx = 0; idx < cellCount; idx++)
        {
            if (visited[idx] || tile.Mask[idx] == 0 || depths[idx] <= OpenPoolSeedDepth)
            {
                continue;
            }

            visited[idx] = true;
            queue.Clear();
            component.Clear();
            queue.Enqueue(idx);

            while (queue.Count > 0)
            {
                int cur = queue.Dequeue();
                component.Add(cur);
                int r = cur / cellsX;
                int c = cur % cellsX;

                if (r > 0) TryVisitNeighbor(cur - cellsX);
                if (r + 1 < cellsZ) TryVisitNeighbor(cur + cellsX);
                if (c > 0) TryVisitNeighbor(cur - 1);
                if (c + 1 < cellsX) TryVisitNeighbor(cur + 1);
            }

            if (component.Count >= MinOpenPoolCells)
            {
                foreach (int keepIdx in component)
                {
                    newMask[keepIdx] = 1;
                }

                keptCells += component.Count;
            }
        }

        void TryVisitNeighbor(int nIdx)
        {
            if (!visited[nIdx] && tile.Mask[nIdx] != 0 && depths[nIdx] > OpenPoolEdgeDepth)
            {
                visited[nIdx] = true;
                queue.Enqueue(nIdx);
            }
        }

        if (keptCells == 0)
        {
            return false;
        }

        prunedTile = new WaterTile
        {
            CentreX = tile.CentreX,
            CentreZ = tile.CentreZ,
            ExtentX = tile.ExtentX,
            ExtentZ = tile.ExtentZ,
            CellsX = cellsX,
            CellsZ = cellsZ,
            Aux = tile.Aux.Length == 0 ? Array.Empty<uint>() : (uint[])tile.Aux.Clone(),
            Mask = newMask,
        };
        return true;
    }

    private static bool TryGetTileGrid(
        WaterTile tile, out float minX, out float minZ, out float cellX, out float cellZ)
    {
        if (tile.CellsX <= 0 || tile.CellsZ <= 0 || tile.Mask.Length < tile.CellsX * tile.CellsZ)
        {
            minX = minZ = cellX = cellZ = 0f;
            return false;
        }

        cellX = tile.ExtentX / tile.CellsX;
        cellZ = tile.ExtentZ / tile.CellsZ;
        minX = tile.CentreX - (tile.ExtentX * 0.5f);
        minZ = tile.CentreZ - (tile.ExtentZ * 0.5f);
        return true;
    }
}
