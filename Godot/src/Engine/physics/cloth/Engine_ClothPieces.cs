using System;
using System.Collections.Generic;
using Godot;
using Refii.Models;

namespace Refii.Physics;

/// <summary>
/// One cloth block joined to the mesh it replaces part of: the source surfaces the guest would
/// have drawn from the record's own buffer (hidden while the cloth draws), the material that
/// surface carried, and which skeleton bone each of the block's bone ids means.
/// </summary>
public sealed class ClothPiece
{
    public ClothAsset Asset { get; init; } = new();

    /// <summary>Source surfaces built from the cloth record's buffer, by index bit.</summary>
    public UInt128 HiddenSurfaces { get; init; }

    /// <summary>The material of the record's largest surface, which the cloth draws with.</summary>
    public Material? Material { get; init; }

    /// <summary>The surface of the piece's own model <see cref="Material"/> was taken from, or -1.</summary>
    public int MaterialSurface { get; init; } = -1;

    /// <summary>
    /// Per cloth bone id, the bone of the mesh's own table — identity for a single model; the
    /// composite's union index for a part, matched by name the way the composite remapped the
    /// part's blend indices. -1 where the id names no bone.
    /// </summary>
    public int[] BoneRemap { get; init; } = Array.Empty<int>();

    public string ModelPath { get; init; } = string.Empty;

    /// <summary>The record the block belongs to, in the model's record order; -1 when unknown.</summary>
    public int Record { get; init; } = -1;

    /// <summary>
    /// The model's rigid record count (its first LOD's): the records after them are the skinned list.
    /// </summary>
    public int RigidRecords { get; init; }
}

/// <summary>
/// Finds the cloth blocks behind a drawn mesh. The guest draws a cloth record from the block's
/// OWN vertex set, index list and UVs, never from the record's buffer — that buffer is only
/// what draws when the cloth is out of range — so the join is not vertex to vertex. It is
/// surface to record: a model's mesh maps each render vertex to the buffer vertex it came
/// from, and the record's buffer range names the surfaces the cloth stands in for. A
/// composite records where each part's surfaces landed, so a part's surfaces are lifted by
/// that table.
/// </summary>
public static class Engine_ClothPieces
{
    private sealed record ParsedClothBlock(ClothAsset Asset, int Record);

    private sealed class CachedClothModel
    {
        public List<ParsedClothBlock> Blocks { get; init; } = new();

        public string[] BoneNames { get; init; } = Array.Empty<string>();

        public bool HasValidRig { get; init; }

        public int RigidRecords { get; init; }
    }

    private static readonly object CacheLock = new();

    private static readonly Dictionary<string, CachedClothModel> ModelCache =
        new(StringComparer.OrdinalIgnoreCase);

    public static void Invalidate()
    {
        lock (CacheLock)
        {
            ModelCache.Clear();
        }
    }

    /// <summary>
    /// Binds a cloth record directly onto <paramref name="surfaceClothRecords"/> (and
    /// <paramref name="targetPartSlot"/> when <c>&gt;= 0</c>), selecting the matching surface with the
    /// largest vertex count for <paramref name="materialSurface"/>. Pure managed helper shared by
    /// single-model and composite meshes across Fable 2 and Fable 3.
    /// </summary>
    public static bool TryBindRecordSurfaces(
        ReadOnlySpan<int> surfaceClothRecords,
        ReadOnlySpan<int> surfaceParts,
        int targetPartSlot,
        int targetClothRecord,
        ReadOnlySpan<int> surfaceVertexCounts,
        out UInt128 hiddenSurfaces,
        out int materialSurface)
    {
        hiddenSurfaces = UInt128.Zero;
        materialSurface = -1;
        int bestVerts = -1;

        int limit = Math.Min(surfaceClothRecords.Length, 128);
        for (int s = 0; s < limit; s++)
        {
            if (targetPartSlot >= 0 && (s >= surfaceParts.Length || surfaceParts[s] != targetPartSlot))
            {
                continue;
            }

            if (surfaceClothRecords[s] != targetClothRecord)
            {
                continue;
            }

            hiddenSurfaces |= UInt128.One << s;
            int verts = s < surfaceVertexCounts.Length ? surfaceVertexCounts[s] : 0;
            if (materialSurface < 0 || verts > bestVerts)
            {
                bestVerts = verts;
                materialSurface = s;
            }
        }

        return hiddenSurfaces != UInt128.Zero;
    }

    public static List<ClothPiece> ForMesh(
        IReadOnlyList<string> modelPaths, ArrayMesh mesh, Func<string, ArrayMesh?> resolvePart)
    {
        var pieces = new List<ClothPiece>();
        int surfaceCount = mesh.GetSurfaceCount();
        int[] surfaceClothRecords = Engine_MdlMesh.SurfaceClothRecords(mesh);
        bool hasProvenance = surfaceClothRecords.Length == surfaceCount && surfaceCount > 0;

        if (mesh.HasMeta(Engine_MdlComposite.PartPathsMeta) &&
            mesh.HasMeta(Engine_MdlComposite.SurfacePartsMeta))
        {
            string[] partPaths = mesh.GetMeta(Engine_MdlComposite.PartPathsMeta).AsStringArray();
            int[] surfaceParts = mesh.GetMeta(Engine_MdlComposite.SurfacePartsMeta).AsInt32Array();
            int[] partSlots = Engine_MdlComposite.PartSlotsOf(mesh);
            Dictionary<string, int>? unionBones = UnionBoneIndex(mesh);

            if (hasProvenance)
            {
                int[] surfaceVertexCounts = SurfaceVertexCounts(mesh, surfaceCount);
                for (int i = 0; i < partPaths.Length; i++)
                {
                    string path = partPaths[i];
                    if (!ContainsPath(modelPaths, path))
                    {
                        continue;
                    }

                    CachedClothModel model = LoadModel(path);
                    if (model.Blocks.Count == 0)
                    {
                        continue;
                    }

                    int slot = Engine_CompositePolicy.ResolvePartSlot(i, partSlots);
                    int[] boneRemap = RemapForBones(model, unionBones);

                    foreach (ParsedClothBlock block in model.Blocks)
                    {
                        if (!TryBindRecordSurfaces(
                                surfaceClothRecords,
                                surfaceParts,
                                slot,
                                block.Record,
                                surfaceVertexCounts,
                                out UInt128 hidden,
                                out int materialSurface))
                        {
                            continue;
                        }

                        pieces.Add(new ClothPiece
                        {
                            Asset = block.Asset,
                            HiddenSurfaces = hidden,
                            Material = materialSurface >= 0 && materialSurface < surfaceCount
                                ? mesh.SurfaceGetMaterial(materialSurface)
                                : null,
                            MaterialSurface = materialSurface,
                            BoneRemap = boneRemap,
                            ModelPath = path,
                            Record = block.Record,
                            RigidRecords = model.RigidRecords,
                        });
                    }
                }

                return pieces;
            }

            for (int i = 0; i < partPaths.Length; i++)
            {
                string path = partPaths[i];
                if (!ContainsPath(modelPaths, path) || resolvePart(path) is not ArrayMesh part)
                {
                    continue;
                }

                int slot = Engine_CompositePolicy.ResolvePartSlot(i, partSlots);
                int[]? remap = RemapForPart(part, unionBones);

                foreach (ClothPiece piece in For(path, part))
                {
                    UInt128 lifted = LiftSurfaces(piece.HiddenSurfaces, slot, surfaceParts);
                    if (lifted == UInt128.Zero)
                    {
                        continue;
                    }

                    pieces.Add(new ClothPiece
                    {
                        Asset = piece.Asset,
                        HiddenSurfaces = lifted,
                        Material = CompositeMaterial(piece, mesh, slot, surfaceParts),
                        MaterialSurface = piece.MaterialSurface,
                        BoneRemap = remap is null ? piece.BoneRemap : Compose(piece.BoneRemap, remap),
                        ModelPath = path,
                        Record = piece.Record,
                        RigidRecords = piece.RigidRecords,
                    });
                }
            }

            return pieces;
        }

        if (hasProvenance)
        {
            int[] surfaceVertexCounts = SurfaceVertexCounts(mesh, surfaceCount);
            int[] identity = IdentityRemap(mesh);

            foreach (string path in modelPaths)
            {
                CachedClothModel model = LoadModel(path);
                if (model.Blocks.Count == 0)
                {
                    continue;
                }

                foreach (ParsedClothBlock block in model.Blocks)
                {
                    if (!TryBindRecordSurfaces(
                            surfaceClothRecords,
                            ReadOnlySpan<int>.Empty,
                            -1,
                            block.Record,
                            surfaceVertexCounts,
                            out UInt128 hidden,
                            out int materialSurface))
                    {
                        continue;
                    }

                    pieces.Add(new ClothPiece
                    {
                        Asset = block.Asset,
                        HiddenSurfaces = hidden,
                        Material = materialSurface >= 0 && materialSurface < surfaceCount
                            ? mesh.SurfaceGetMaterial(materialSurface)
                            : null,
                        MaterialSurface = materialSurface,
                        BoneRemap = identity,
                        ModelPath = path,
                        Record = block.Record,
                        RigidRecords = model.RigidRecords,
                    });
                }
            }

            return pieces;
        }

        if (!mesh.HasMeta(Engine_MdlMesh.SourceVertexMapMeta))
        {
            return pieces;
        }

        foreach (string path in modelPaths)
        {
            foreach (ClothPiece piece in For(path, mesh))
            {
                Material? live = piece.MaterialSurface >= 0 && piece.MaterialSurface < surfaceCount
                    ? mesh.SurfaceGetMaterial(piece.MaterialSurface) ?? piece.Material
                    : piece.Material;
                pieces.Add(ReferenceEquals(live, piece.Material)
                    ? piece
                    : new ClothPiece
                    {
                        Asset = piece.Asset,
                        HiddenSurfaces = piece.HiddenSurfaces,
                        Material = live,
                        MaterialSurface = piece.MaterialSurface,
                        BoneRemap = piece.BoneRemap,
                        ModelPath = piece.ModelPath,
                        Record = piece.Record,
                        RigidRecords = piece.RigidRecords,
                    });
            }
        }

        return pieces;
    }

    private static bool ContainsPath(IReadOnlyList<string> modelPaths, string path)
    {
        foreach (string requested in modelPaths)
        {
            if (string.Equals(requested, path, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static int[] SurfaceVertexCounts(ArrayMesh mesh, int surfaceCount)
    {
        var counts = new int[surfaceCount];
        for (int s = 0; s < surfaceCount; s++)
        {
            counts[s] = Engine_MdlSurfaceArrays.VertexCount(mesh, s);
        }

        return counts;
    }

    private static int[] RemapForBones(CachedClothModel model, Dictionary<string, int>? union)
    {
        if (union is null)
        {
            if (!model.HasValidRig)
            {
                return Array.Empty<int>();
            }

            var id = new int[model.BoneNames.Length];
            for (int b = 0; b < id.Length; b++)
            {
                id[b] = b;
            }

            return id;
        }

        if (!model.HasValidRig || model.BoneNames.Length == 0)
        {
            return new[] { 0 };
        }

        var remap = new int[model.BoneNames.Length];
        for (int b = 0; b < model.BoneNames.Length; b++)
        {
            remap[b] = union.TryGetValue(model.BoneNames[b], out int at) ? at : 0;
        }

        return remap;
    }

    /// <summary>
    /// The material the COMPOSITE wears on the surface the piece took its own from. A
    /// character's composite carries private copies where the guest stated texture layers — a
    /// dye, a morph — and the piece's own is the part's shared, unlayered one.
    /// </summary>
    private static Material? CompositeMaterial(
        ClothPiece piece, ArrayMesh composite, int partIndex, int[] surfaceParts)
    {
        int partSurface = piece.MaterialSurface;
        if (partSurface < 0)
        {
            return piece.Material;
        }

        int seen = 0;
        for (int j = 0; j < surfaceParts.Length && j < composite.GetSurfaceCount(); j++)
        {
            if (surfaceParts[j] != partIndex)
            {
                continue;
            }

            if (seen == partSurface)
            {
                return composite.SurfaceGetMaterial(j) ?? piece.Material;
            }

            seen++;
        }

        return piece.Material;
    }

    /// <summary>
    /// The part's k-th surface is the composite's j-th surface with <c>surfaceParts[j] == part</c>,
    /// counting in order — the composite adds a part's surfaces in the part's order.
    /// </summary>
    private static UInt128 LiftSurfaces(UInt128 partMask, int part, int[] surfaceParts)
    {
        UInt128 lifted = UInt128.Zero;
        int k = 0;
        for (int j = 0; j < surfaceParts.Length && j < 128; j++)
        {
            if (surfaceParts[j] != part)
            {
                continue;
            }

            if (k < 128 && (partMask & (UInt128.One << k)) != UInt128.Zero)
            {
                lifted |= UInt128.One << j;
            }

            k++;
        }

        return lifted;
    }

    /// <summary>The composite's bone name → union index, or null when it carries no rig.</summary>
    private static Dictionary<string, int>? UnionBoneIndex(ArrayMesh composite)
    {
        if (!composite.HasMeta(Engine_MdlMesh.BoneNamesMeta))
        {
            return null;
        }

        string[] names = composite.GetMeta(Engine_MdlMesh.BoneNamesMeta).AsStringArray();
        var index = new Dictionary<string, int>(names.Length);
        for (int b = 0; b < names.Length; b++)
        {
            index.TryAdd(names[b], b);
        }

        return index;
    }

    /// <summary>
    /// The part's bone table → the union, by name, as <c>Engine_MdlComposite.Absorb</c> did for
    /// its blend indices. A part with no rig had its indices collapsed to bone 0 there; the same
    /// here, so the cloth at least rides the root with the geometry.
    /// </summary>
    private static int[]? RemapForPart(ArrayMesh part, Dictionary<string, int>? union)
    {
        if (union is null)
        {
            return null;
        }

        if (Engine_MdlRig.TryFrom(part) is not { } table)
        {
            return new[] { 0 };
        }

        var remap = new int[table.BoneCount];
        for (int b = 0; b < table.BoneCount; b++)
        {
            remap[b] = union.TryGetValue(table.Names[b], out int at) ? at : 0;
        }

        return remap;
    }

    private static int[] Compose(int[] inner, int[] outer)
    {
        var composed = new int[inner.Length];
        for (int b = 0; b < inner.Length; b++)
        {
            int local = inner[b];
            composed[b] = local < 0 ? -1 : local < outer.Length ? outer[local] : 0;
        }

        return composed;
    }

    private static CachedClothModel LoadModel(string modelPath)
    {
        if (modelPath.Length == 0)
        {
            return new CachedClothModel();
        }

        lock (CacheLock)
        {
            if (ModelCache.TryGetValue(modelPath, out CachedClothModel? cached))
            {
                return cached;
            }
        }

        CachedClothModel built = ParseModel(modelPath);

        lock (CacheLock)
        {
            if (ModelCache.TryGetValue(modelPath, out CachedClothModel? existing))
            {
                return existing;
            }

            ModelCache[modelPath] = built;
            return built;
        }
    }

    private static CachedClothModel ParseModel(string modelPath)
    {
        byte[]? bytes = Engine_BnkMeshLoader.ReadBytes(modelPath);
        if (bytes is null ||
            !Engine_MdlData.TryParseInfo(bytes, modelPath, out MdlInfo info, out _) ||
            info.ClothBlocks.Count == 0)
        {
            return new CachedClothModel();
        }

        byte[] payload = info.Body ?? bytes;
        var blocks = new List<ParsedClothBlock>(info.ClothBlocks.Count);
        foreach (MdlClothBlock block in info.ClothBlocks)
        {
            int record = (int)block.RecordIndex;
            if (record < 0 || record >= info.MeshBuffers.Count || info.MeshBuffers[record].VertexCount == 0)
            {
                continue;
            }

            ClothAsset? asset = Engine_ClothBuilder.Build(payload, block, modelPath);
            if (asset is null || !asset.Simulates || asset.Indices.Length < 3)
            {
                continue;
            }

            blocks.Add(new ParsedClothBlock(asset, record));
        }

        bool hasValidRig = info.Bones.Count != 0 &&
            info.HasBoneTransforms &&
            info.BoneTransforms.Count == info.Bones.Count;
        string[] boneNames = Array.Empty<string>();
        if (hasValidRig)
        {
            boneNames = new string[info.Bones.Count];
            for (int b = 0; b < info.Bones.Count; b++)
            {
                boneNames[b] = info.Bones[b].Name;
            }
        }

        return new CachedClothModel
        {
            Blocks = blocks,
            BoneNames = boneNames,
            HasValidRig = hasValidRig,
            RigidRecords = (int)info.RigidCount,
        };
    }

    public static IReadOnlyList<ClothPiece> For(string modelPath, ArrayMesh mesh) =>
        modelPath.Length == 0 ? Array.Empty<ClothPiece>() : Build(modelPath, mesh);

    private static List<ClothPiece> Build(string modelPath, ArrayMesh mesh)
    {
        var pieces = new List<ClothPiece>();
        CachedClothModel model = LoadModel(modelPath);
        if (model.Blocks.Count == 0)
        {
            return pieces;
        }

        byte[]? bytes = Engine_BnkMeshLoader.ReadBytes(modelPath);
        if (bytes is null ||
            !Engine_MdlData.TryParseInfo(bytes, modelPath, out MdlInfo info, out _) ||
            !mesh.HasMeta(Engine_MdlMesh.SourceVertexMapMeta))
        {
            return pieces;
        }

        int[] map = mesh.GetMeta(Engine_MdlMesh.SourceVertexMapMeta).AsInt32Array();
        int surfaceCount = mesh.GetSurfaceCount();
        var surfaceBase = new int[surfaceCount + 1];
        for (int s = 0; s < surfaceCount; s++)
        {
            surfaceBase[s + 1] = surfaceBase[s] + Engine_MdlSurfaceArrays.VertexCount(mesh, s);
        }

        if (map.Length != surfaceBase[surfaceCount])
        {
            return pieces;
        }

        var bases = new List<(uint Count, int Base)>();
        int running = 0;
        foreach (MdlMeshBuffer buffer in info.MeshBuffers)
        {
            bases.Add((buffer.VertexCount, running));
            running += (int)buffer.VertexCount;
        }

        int[] identity = IdentityRemap(mesh);
        var byRecord = new Dictionary<int, ClothAsset>(model.Blocks.Count);
        foreach (ParsedClothBlock block in model.Blocks)
        {
            byRecord.TryAdd(block.Record, block.Asset);
        }

        int skipped = 0;

        foreach (MdlClothBlock block in info.ClothBlocks)
        {
            int record = (int)block.RecordIndex;
            if (record < 0 || record >= bases.Count || bases[record].Count == 0 ||
                !byRecord.TryGetValue(record, out ClothAsset? asset))
            {
                skipped++;
                continue;
            }

            (uint count, int start) = bases[record];

            // The surfaces the record's buffer feeds, and the material of the largest.
            UInt128 hidden = UInt128.Zero;
            Material? material = null;
            int materialSurface = -1;
            int best = 0;
            for (int s = 0; s < surfaceCount && s < 128; s++)
            {
                int hits = 0;
                for (int v = surfaceBase[s]; v < surfaceBase[s + 1]; v++)
                {
                    int local = map[v] - start;
                    if (local >= 0 && local < (int)count)
                    {
                        hits++;
                    }
                }

                if (hits == 0)
                {
                    continue;
                }

                hidden |= UInt128.One << s;
                if (hits > best)
                {
                    best = hits;
                    material = mesh.SurfaceGetMaterial(s);
                    materialSurface = s;
                }
            }

            if (hidden == UInt128.Zero)
            {
                skipped++;
                continue;
            }

            pieces.Add(new ClothPiece
            {
                Asset = asset,
                HiddenSurfaces = hidden,
                Material = material,
                MaterialSurface = materialSurface,
                BoneRemap = identity,
                ModelPath = modelPath,
                Record = record,
                RigidRecords = (int)info.RigidCount,
            });
        }

        if (pieces.Count != 0 || skipped != 0)
        {
            GD.Print($"[cloth] {Leaf(modelPath)}: {pieces.Count} piece(s) standing in for the mesh" +
                (skipped != 0
                    ? $", {skipped} block(s) skipped — no surface of the mesh comes from the record's buffer"
                    : string.Empty));
        }

        return pieces;
    }

    private static int[] IdentityRemap(ArrayMesh mesh)
    {
        int bones = Engine_MdlRig.TryFrom(mesh) is { } rig ? rig.BoneCount : 0;
        var remap = new int[bones];
        for (int b = 0; b < bones; b++)
        {
            remap[b] = b;
        }

        return remap;
    }

    private static string Leaf(string path)
    {
        int slash = path.LastIndexOf('/');
        return slash < 0 ? path : path[(slash + 1)..];
    }
}
