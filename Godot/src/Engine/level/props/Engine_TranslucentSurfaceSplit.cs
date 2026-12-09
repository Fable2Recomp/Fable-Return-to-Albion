using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Godot;
using Refii.Core;
using Refii.Lighting;
using Refii.Models;

namespace Refii.Level;

/// <summary>
/// Splits displaced or facade-wide translucent window surfaces on multi-surface building meshes
/// (such as <c>BS_Market_LargeShop_Facade</c> <c>glass9</c> behind <see href="https://github.com/Fable2Recomp/Fable-Return-to-Albion/issues/65">Issue #65</see>)
/// into local-centered child <see cref="MeshInstance3D"/> nodes so Forward+ <c>RENDER_LIST_ALPHA</c>
/// sorts each shop window at its own physical 3D center instead of the building's center.
/// </summary>
public static class Engine_TranslucentSurfaceSplit
{
    private const float CenterDeviationThresholdMetres = 1.5f;
    private const float WideSpanThresholdMetres = 3.0f;
    private const float ClusterMergeDistanceMetres = 1.5f;

    /// <summary>Metadata flag identifying a translucent window child split by <see cref="TryApply"/>.</summary>
    public static readonly StringName SplitChildMeta = "translucent_split_child";

    public sealed record ClusterPiece(ArrayMesh Mesh, Vector3 LocalCenter, string Name);

    public sealed class TranslucentSplitPlan
    {
        public static readonly TranslucentSplitPlan Empty = new(null, Array.Empty<ClusterPiece>());

        public ArrayMesh? OpaqueMesh { get; }
        public ClusterPiece[] Clusters { get; }

        public bool IsValid => OpaqueMesh is not null && Clusters.Length > 0;

        public TranslucentSplitPlan(ArrayMesh? opaqueMesh, ClusterPiece[] clusters)
        {
            OpaqueMesh = opaqueMesh;
            Clusters = clusters;
        }
    }

    private static readonly ConcurrentDictionary<string, TranslucentSplitPlan> _plans =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly StringName[] LightingMetaKeys =
    [
        Engine_LevelBakedLighting.ProbeMetaName,
        Engine_LevelBakedLighting.BakeModeMetaName,
        Engine_LevelBakedLighting.BakeKeyMeta,
        Engine_LevelBakedLighting.ObjectLightmapLevelMeta,
        Engine_LevelBakedLighting.InstanceBakedAoMetaName,
    ];

    /// <summary>Drops all cached split meshes on region unload.</summary>
    public static void ClearCache() => _plans.Clear();

    /// <summary>
    /// Groups <paramref name="boxes"/> into spatial clusters where any pair within
    /// <paramref name="mergeDistanceMetres"/> (inclusive across all 3 axes) belongs to the same cluster.
    /// Pure-managed and safe to call under headless unit tests.
    /// </summary>
    public static List<List<int>> ClusterSpatialBoxes(ReadOnlySpan<Aabb> boxes, float mergeDistanceMetres)
    {
        var result = new List<List<int>>();
        int n = boxes.Length;
        if (n == 0)
        {
            return result;
        }

        int[] parent = new int[n];
        for (int i = 0; i < n; i++)
        {
            parent[i] = i;
        }

        static int Find(int[] p, int x)
        {
            while (p[x] != x)
            {
                p[x] = p[p[x]];
                x = p[x];
            }

            return x;
        }

        float pad = MathF.Max(mergeDistanceMetres, 0f) * 0.5f;
        for (int i = 0; i < n; i++)
        {
            Vector3 iMin = boxes[i].Position - new Vector3(pad, pad, pad);
            Vector3 iMax = boxes[i].Position + boxes[i].Size + new Vector3(pad, pad, pad);
            for (int j = i + 1; j < n; j++)
            {
                int ri = Find(parent, i);
                int rj = Find(parent, j);
                if (ri == rj)
                {
                    continue;
                }

                Vector3 jMin = boxes[j].Position - new Vector3(pad, pad, pad);
                Vector3 jMax = boxes[j].Position + boxes[j].Size + new Vector3(pad, pad, pad);
                if (iMin.X <= jMax.X && iMax.X >= jMin.X &&
                    iMin.Y <= jMax.Y && iMax.Y >= jMin.Y &&
                    iMin.Z <= jMax.Z && iMax.Z >= jMin.Z)
                {
                    parent[rj] = ri;
                }
            }
        }

        var byRoot = new Dictionary<int, List<int>>();
        for (int i = 0; i < n; i++)
        {
            int root = Find(parent, i);
            if (!byRoot.TryGetValue(root, out List<int>? group))
            {
                group = new List<int>();
                byRoot[root] = group;
                result.Add(group);
            }

            group.Add(i);
        }

        return result;
    }

    /// <summary>
    /// Inspects <paramref name="sourceMesh"/> once per unique model path and splits off any
    /// displaced or facade-spanning translucent window surfaces into local-centered sub-meshes.
    /// Returns <see langword="null"/> immediately for >99.5% of meshes without extracting vertex arrays.
    /// </summary>
    public static TranslucentSplitPlan? GetOrBuildPlan(string modelPath, ArrayMesh sourceMesh)
    {
        if (string.IsNullOrEmpty(modelPath))
        {
            return null;
        }

        if (_plans.TryGetValue(modelPath, out TranslucentSplitPlan? cached))
        {
            return cached.IsValid ? cached : null;
        }

        TranslucentSplitPlan built = BuildPlan(sourceMesh);
        TranslucentSplitPlan settled = _plans.GetOrAdd(modelPath, built);
        return settled.IsValid ? settled : null;
    }

    /// <summary>
    /// Applies a cached split plan to <paramref name="parent"/>, moving displaced translucent window
    /// clusters onto local-centered child <see cref="MeshInstance3D"/> nodes.
    /// </summary>
    public static bool TryApply(
        string modelPath,
        MeshInstance3D parent,
        ArrayMesh sourceMesh,
        Action<MeshInstance3D>? applyLighting = null)
    {
        TranslucentSplitPlan? plan = GetOrBuildPlan(modelPath, sourceMesh);
        if (plan is null || !plan.IsValid || plan.OpaqueMesh is null)
        {
            return false;
        }

        parent.Mesh = plan.OpaqueMesh;

        for (int i = 0; i < plan.Clusters.Length; i++)
        {
            ClusterPiece piece = plan.Clusters[i];
            var child = new MeshInstance3D
            {
                Name = piece.Name,
                Mesh = piece.Mesh,
                Transform = new Transform3D(Basis.Identity, piece.LocalCenter),
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                Layers = Engine_LightZones.ZonedWindowPortal(parent.Layers),
                Transparency = parent.Transparency,
                VisibilityRangeBegin = parent.VisibilityRangeBegin,
                VisibilityRangeBeginMargin = parent.VisibilityRangeBeginMargin,
                VisibilityRangeEnd = parent.VisibilityRangeEnd,
                VisibilityRangeEndMargin = parent.VisibilityRangeEndMargin,
                VisibilityRangeFadeMode = parent.VisibilityRangeFadeMode,
            };
            child.SetMeta(SplitChildMeta, true);

            for (int m = 0; m < LightingMetaKeys.Length; m++)
            {
                StringName metaKey = LightingMetaKeys[m];
                if (parent.HasMeta(metaKey))
                {
                    child.SetMeta(metaKey, parent.GetMeta(metaKey));
                }
            }

            parent.AddChild(child);
            applyLighting?.Invoke(child);
        }

        return true;
    }

    private static TranslucentSplitPlan BuildPlan(ArrayMesh sourceMesh)
    {
        int surfaceCount = sourceMesh.GetSurfaceCount();
        if (surfaceCount < 2)
        {
            return TranslucentSplitPlan.Empty;
        }

        bool[] isTranslucent = new bool[surfaceCount];
        int translucentCount = 0;
        int opaqueCount = 0;
        for (int s = 0; s < surfaceCount; s++)
        {
            if (IsTranslucentMaterial(sourceMesh.SurfaceGetMaterial(s)))
            {
                isTranslucent[s] = true;
                translucentCount++;
            }
            else
            {
                opaqueCount++;
            }
        }

        if (translucentCount == 0 || opaqueCount == 0)
        {
            return TranslucentSplitPlan.Empty;
        }

        Vector3 meshCenter = sourceMesh.GetAabb().GetCenter();
        var splitSurfaceArrays = new Dictionary<int, Godot.Collections.Array>();
        bool[] splitSurface = new bool[surfaceCount];

        for (int s = 0; s < surfaceCount; s++)
        {
            if (!isTranslucent[s] || sourceMesh.SurfaceGetPrimitiveType(s) != Mesh.PrimitiveType.Triangles)
            {
                continue;
            }

            Godot.Collections.Array arrays = Engine_ServerSyncs.SurfaceArrays(sourceMesh, s);
            if (arrays.Count <= (int)Mesh.ArrayType.Vertex ||
                arrays[(int)Mesh.ArrayType.Vertex].VariantType != Variant.Type.PackedVector3Array)
            {
                continue;
            }

            Vector3[] verts = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            if (verts.Length < 3 || !TryComputeVertexAabb(verts, out Aabb surfBox))
            {
                continue;
            }

            float centerDist = surfBox.GetCenter().DistanceTo(meshCenter);
            float maxSpan = MathF.Max(surfBox.Size.X, MathF.Max(surfBox.Size.Y, surfBox.Size.Z));
            if (centerDist > CenterDeviationThresholdMetres || maxSpan > WideSpanThresholdMetres)
            {
                splitSurface[s] = true;
                splitSurfaceArrays[s] = arrays;
            }
        }

        if (splitSurfaceArrays.Count == 0)
        {
            return TranslucentSplitPlan.Empty;
        }

        var clusters = new List<ClusterPiece>();
        for (int s = 0; s < surfaceCount; s++)
        {
            if (!splitSurface[s])
            {
                continue;
            }

            Material? surfMat = sourceMesh.SurfaceGetMaterial(s);
            string surfName = sourceMesh.SurfaceGetName(s);
            if (string.IsNullOrEmpty(surfName))
            {
                surfName = $"glass_{s}";
            }

            SplitSurfaceIntoClusters(splitSurfaceArrays[s], surfMat, surfName, clusters);
        }

        if (clusters.Count == 0)
        {
            return TranslucentSplitPlan.Empty;
        }

        var opaqueMesh = new ArrayMesh();
        for (int s = 0; s < surfaceCount; s++)
        {
            if (splitSurface[s])
            {
                continue;
            }

            Godot.Collections.Array arrays = Engine_ServerSyncs.SurfaceArrays(sourceMesh, s);
            Mesh.ArrayFormat format = Engine_MdlTransfer.FormatOf(arrays);
            int dstIndex = opaqueMesh.GetSurfaceCount();
            Engine_ArrayMeshes.AddSurface(
                opaqueMesh,
                sourceMesh.SurfaceGetPrimitiveType(s),
                arrays,
                blendShapes: null,
                lods: Engine_MdlMesh.SurfaceLods(sourceMesh, s),
                flags: format);
            if (opaqueMesh.GetSurfaceCount() > dstIndex)
            {
                opaqueMesh.SurfaceSetMaterial(dstIndex, sourceMesh.SurfaceGetMaterial(s));
                string name = sourceMesh.SurfaceGetName(s);
                if (!string.IsNullOrEmpty(name))
                {
                    opaqueMesh.SurfaceSetName(dstIndex, name);
                }
            }
        }

        if (opaqueMesh.GetSurfaceCount() == 0)
        {
            return TranslucentSplitPlan.Empty;
        }

        return new TranslucentSplitPlan(opaqueMesh, clusters.ToArray());
    }

    private static void SplitSurfaceIntoClusters(
        Godot.Collections.Array srcArrays,
        Material? material,
        string surfName,
        List<ClusterPiece> output)
    {
        Vector3[] verts = srcArrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
        int[] rawIndices = srcArrays.Count > (int)Mesh.ArrayType.Index &&
            srcArrays[(int)Mesh.ArrayType.Index].VariantType == Variant.Type.PackedInt32Array
                ? srcArrays[(int)Mesh.ArrayType.Index].AsInt32Array()
                : Array.Empty<int>();

        bool hasIndices = rawIndices.Length >= 3;
        int triCount = (hasIndices ? rawIndices.Length : verts.Length) / 3;
        if (triCount == 0)
        {
            return;
        }

        // Union-find vertices into connected topological shells first so abutting panes stay intact.
        int vCount = verts.Length;
        int[] parent = new int[vCount];
        for (int v = 0; v < vCount; v++)
        {
            parent[v] = v;
        }

        static int Find(int[] p, int x)
        {
            while (p[x] != x)
            {
                p[x] = p[p[x]];
                x = p[x];
            }

            return x;
        }

        static void Union(int[] p, int a, int b)
        {
            int ra = Find(p, a);
            int rb = Find(p, b);
            if (ra != rb)
            {
                p[rb] = ra;
            }
        }

        for (int t = 0; t < triCount; t++)
        {
            int i0 = hasIndices ? rawIndices[t * 3] : (t * 3);
            int i1 = hasIndices ? rawIndices[t * 3 + 1] : (t * 3 + 1);
            int i2 = hasIndices ? rawIndices[t * 3 + 2] : (t * 3 + 2);
            if ((uint)i0 >= (uint)vCount || (uint)i1 >= (uint)vCount || (uint)i2 >= (uint)vCount)
            {
                continue;
            }

            Union(parent, i0, i1);
            Union(parent, i1, i2);
        }

        var rootToComp = new Dictionary<int, int>();
        var compBoxes = new List<Aabb>();
        var compTris = new List<List<int>>();

        for (int t = 0; t < triCount; t++)
        {
            int i0 = hasIndices ? rawIndices[t * 3] : (t * 3);
            int i1 = hasIndices ? rawIndices[t * 3 + 1] : (t * 3 + 1);
            int i2 = hasIndices ? rawIndices[t * 3 + 2] : (t * 3 + 2);
            if ((uint)i0 >= (uint)vCount || (uint)i1 >= (uint)vCount || (uint)i2 >= (uint)vCount)
            {
                continue;
            }

            int root = Find(parent, i0);
            var triBox = new Aabb(verts[i0], Vector3.Zero);
            triBox = triBox.Expand(verts[i1]);
            triBox = triBox.Expand(verts[i2]);

            if (!rootToComp.TryGetValue(root, out int compIdx))
            {
                compIdx = compBoxes.Count;
                rootToComp[root] = compIdx;
                compBoxes.Add(triBox);
                compTris.Add(new List<int>());
            }
            else
            {
                compBoxes[compIdx] = compBoxes[compIdx].Merge(triBox);
            }

            compTris[compIdx].Add(t);
        }

        List<List<int>> clustered = ClusterSpatialBoxes(
            CollectionsMarshal.AsSpan(compBoxes), ClusterMergeDistanceMetres);

        for (int c = 0; c < clustered.Count; c++)
        {
            List<int> compGroup = clustered[c];
            Aabb clusterBox = compBoxes[compGroup[0]];
            for (int k = 1; k < compGroup.Count; k++)
            {
                clusterBox = clusterBox.Merge(compBoxes[compGroup[k]]);
            }

            Vector3 localCenter = clusterBox.GetCenter();
            Godot.Collections.Array clusterArrays = BuildClusterArrays(
                srcArrays, verts, rawIndices, hasIndices, compGroup, compTris, localCenter);

            var clusterMesh = new ArrayMesh();
            Mesh.ArrayFormat format = Engine_MdlTransfer.FormatOf(clusterArrays);
            Engine_ArrayMeshes.AddSurface(
                clusterMesh,
                Mesh.PrimitiveType.Triangles,
                clusterArrays,
                blendShapes: null,
                lods: null,
                flags: format);
            if (clusterMesh.GetSurfaceCount() > 0)
            {
                clusterMesh.SurfaceSetMaterial(0, material);
                clusterMesh.SurfaceSetName(0, $"{surfName}_cluster{c}");
                output.Add(new ClusterPiece(clusterMesh, localCenter, $"{surfName}_c{c}"));
            }
        }
    }

    private static Godot.Collections.Array BuildClusterArrays(
        Godot.Collections.Array srcArrays,
        Vector3[] verts,
        int[] rawIndices,
        bool hasIndices,
        List<int> compGroup,
        List<List<int>> compTris,
        Vector3 centerOffset)
    {
        int srcVertCount = verts.Length;
        var remap = new Dictionary<int, int>();
        var usedSrcIndices = new List<int>();
        var dstTris = new List<int>();

        int MapVertex(int srcIdx)
        {
            if (remap.TryGetValue(srcIdx, out int dstIdx))
            {
                return dstIdx;
            }

            dstIdx = usedSrcIndices.Count;
            remap[srcIdx] = dstIdx;
            usedSrcIndices.Add(srcIdx);
            return dstIdx;
        }

        for (int g = 0; g < compGroup.Count; g++)
        {
            List<int> tris = compTris[compGroup[g]];
            for (int ti = 0; ti < tris.Count; ti++)
            {
                int t = tris[ti];
                int i0 = hasIndices ? rawIndices[t * 3] : (t * 3);
                int i1 = hasIndices ? rawIndices[t * 3 + 1] : (t * 3 + 1);
                int i2 = hasIndices ? rawIndices[t * 3 + 2] : (t * 3 + 2);
                dstTris.Add(MapVertex(i0));
                dstTris.Add(MapVertex(i1));
                dstTris.Add(MapVertex(i2));
            }
        }

        int dstVertCount = usedSrcIndices.Count;
        var dstArrays = new Godot.Collections.Array();
        dstArrays.Resize((int)Mesh.ArrayType.Max);

        var outVerts = new Vector3[dstVertCount];
        for (int i = 0; i < dstVertCount; i++)
        {
            outVerts[i] = verts[usedSrcIndices[i]] - centerOffset;
        }
        dstArrays[(int)Mesh.ArrayType.Vertex] = outVerts;
        dstArrays[(int)Mesh.ArrayType.Index] = dstTris.ToArray();

        for (int slot = 0; slot < (int)Mesh.ArrayType.Max; slot++)
        {
            if (slot == (int)Mesh.ArrayType.Vertex || slot == (int)Mesh.ArrayType.Index || slot >= srcArrays.Count)
            {
                continue;
            }

            Variant val = srcArrays[slot];
            switch (val.VariantType)
            {
                case Variant.Type.PackedVector3Array:
                {
                    Vector3[] src = val.AsVector3Array();
                    if (src.Length == srcVertCount)
                    {
                        var dst = new Vector3[dstVertCount];
                        for (int i = 0; i < dstVertCount; i++)
                        {
                            dst[i] = src[usedSrcIndices[i]];
                        }
                        dstArrays[slot] = dst;
                    }
                    break;
                }
                case Variant.Type.PackedVector2Array:
                {
                    Vector2[] src = val.AsVector2Array();
                    if (src.Length == srcVertCount)
                    {
                        var dst = new Vector2[dstVertCount];
                        for (int i = 0; i < dstVertCount; i++)
                        {
                            dst[i] = src[usedSrcIndices[i]];
                        }
                        dstArrays[slot] = dst;
                    }
                    break;
                }
                case Variant.Type.PackedColorArray:
                {
                    Color[] src = val.AsColorArray();
                    if (src.Length == srcVertCount)
                    {
                        var dst = new Color[dstVertCount];
                        for (int i = 0; i < dstVertCount; i++)
                        {
                            dst[i] = src[usedSrcIndices[i]];
                        }
                        dstArrays[slot] = dst;
                    }
                    break;
                }
                case Variant.Type.PackedFloat32Array:
                {
                    float[] src = val.AsFloat32Array();
                    if (src.Length > 0 && src.Length % srcVertCount == 0)
                    {
                        int stride = src.Length / srcVertCount;
                        var dst = new float[dstVertCount * stride];
                        for (int i = 0; i < dstVertCount; i++)
                        {
                            Array.Copy(src, usedSrcIndices[i] * stride, dst, i * stride, stride);
                        }
                        dstArrays[slot] = dst;
                    }
                    break;
                }
                case Variant.Type.PackedInt32Array:
                {
                    int[] src = val.AsInt32Array();
                    if (src.Length > 0 && src.Length % srcVertCount == 0)
                    {
                        int stride = src.Length / srcVertCount;
                        var dst = new int[dstVertCount * stride];
                        for (int i = 0; i < dstVertCount; i++)
                        {
                            Array.Copy(src, usedSrcIndices[i] * stride, dst, i * stride, stride);
                        }
                        dstArrays[slot] = dst;
                    }
                    break;
                }
                case Variant.Type.PackedByteArray:
                {
                    byte[] src = val.AsByteArray();
                    if (src.Length > 0 && src.Length % srcVertCount == 0)
                    {
                        int stride = src.Length / srcVertCount;
                        var dst = new byte[dstVertCount * stride];
                        for (int i = 0; i < dstVertCount; i++)
                        {
                            Array.Copy(src, usedSrcIndices[i] * stride, dst, i * stride, stride);
                        }
                        dstArrays[slot] = dst;
                    }
                    break;
                }
            }
        }

        return dstArrays;
    }

    private static bool TryComputeVertexAabb(Vector3[] verts, out Aabb box)
    {
        bool initialized = false;
        box = default;
        for (int i = 0; i < verts.Length; i++)
        {
            Vector3 v = verts[i];
            if (!v.IsFinite())
            {
                continue;
            }

            if (!initialized)
            {
                box = new Aabb(v, Vector3.Zero);
                initialized = true;
            }
            else
            {
                box = box.Expand(v);
            }
        }

        return initialized;
    }

    private static bool IsTranslucentMaterial(Material? material)
    {
        for (Material? pass = material; pass is ShaderMaterial sm; pass = sm.NextPass)
        {
            if (sm.Shader is { } shader)
            {
                string path = Engine_ShaderSpecialisation.PathOf(shader);
                if (path.Contains("translucent", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
