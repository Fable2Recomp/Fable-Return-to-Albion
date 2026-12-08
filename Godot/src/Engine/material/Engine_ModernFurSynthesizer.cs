using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using Godot;
using Refii.Core;

namespace Refii.Models;

/// <summary>
/// Per-breed coat parameters used by <see cref="Engine_ModernFurSynthesizer"/> for Fable II
/// companion dog models that ship without an authored <c>MdlFurBlock</c> (Husky, Bloodhound,
/// Dalmatian). Applies strictly in Modern mode; Classic mode stays untouched.
/// </summary>
public readonly record struct DogBreedFurProfile(
    string Key,
    string ModelToken,
    float Length,
    float Occlusion,
    float Falloff,
    float RuffBoost,
    float EarCap);

/// <summary>
/// Synthesizes Modern fur shell meshes for furless <i>See the Future</i> DLC companion dog breeds
/// (<c>DLC_Husky_Dog.mdl</c>, <c>DLC_BloodHound.mdl</c>, <c>DLC_Dalmation.mdl</c>) by transferring
/// <c>NeutralDog.mdl</c>'s authored coat-length distribution (<c>COLOR.a</c>) per matching
/// <c>Shadow_*</c> bone bucket, selecting strictly the coat body surface (excluding eyeballs,
/// collars, and mouth interiors), and computing physical-density <c>CUSTOM0</c> fur UVs and comb
/// drift from <see cref="Engine_MdlSurfaceArrays"/> without GPU readbacks.
/// </summary>
public static class Engine_ModernFurSynthesizer
{
    private const string NeutralDogModelPath = "Art/Creatures/Pet/dotXSI/NeutralDog/NeutralDog.mdl";
    private const float TargetFurTilesPerMetre = 15.0f;
    private const float FallbackFurTilesPerMetre = 14.0f;
    private const int KNearest = 3;

    private const string AlbedoParamName = "albedo_tex";

    private static readonly DogBreedFurProfile[] BreedProfiles =
    {
        new(
            Key: "husky",
            ModelToken: "dlc_husky_dog.mdl",
            Length: 0.017f,
            Occlusion: 0.85f,
            Falloff: 0.78f,
            RuffBoost: 1.10f,
            EarCap: 0.20f),
        new(
            Key: "bloodhound",
            ModelToken: "dlc_bloodhound.mdl",
            Length: 0.012f,
            Occlusion: 0.72f,
            Falloff: 0.85f,
            RuffBoost: 1.00f,
            EarCap: 0.14f),
        new(
            Key: "dalmatian",
            ModelToken: "dlc_dalmation.mdl",
            Length: 0.011f,
            Occlusion: 0.70f,
            Falloff: 0.85f,
            RuffBoost: 1.00f,
            EarCap: 0.14f),
    };

    private sealed class SynthesizedFurResult
    {
        public required ArrayMesh ShellMesh;
        public required float Length;
        public required float Occlusion;
        public required float Falloff;
    }

    private readonly record struct TemplateSample(Vector3 Position, float Share, Vector2 Drift);

    private sealed class NeutralCoatTemplate
    {
        public readonly Dictionary<string, List<TemplateSample>> ByBone = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<TemplateSample> AllSamples = new();
    }

    private static readonly object CacheGate = new();
    private static readonly Dictionary<ulong, SynthesizedFurResult?> Cache = new();

    private static readonly object TemplateGate = new();
    private static bool _templateAttempted;
    private static NeutralCoatTemplate? _template;

    /// <summary>Registered DLC breed profiles.</summary>
    public static IReadOnlyList<DogBreedFurProfile> Profiles => BreedProfiles;

    /// <summary>Drops all synthesized shell meshes on region unload.</summary>
    public static void Clear()
    {
        lock (CacheGate)
        {
            Cache.Clear();
        }
    }

    /// <summary>
    /// Fast eligibility check: returns true when <paramref name="source"/> carries a supported
    /// DLC dog breed part path (excluding collars/potions/props).
    /// </summary>
    public static bool IsEligible(ArrayMesh? source)
    {
        if (source is null)
        {
            return false;
        }

        return TryMatchProfile(Engine_MdlComposite.ModelPathsOf(source), out _, out _);
    }

    /// <summary>
    /// Matches a DLC dog breed profile from <paramref name="modelPaths"/> and outputs the
    /// owning part index (so collars and accessories in a composite are ignored). Pure managed.
    /// </summary>
    public static bool TryMatchProfile(
        IEnumerable<string> modelPaths,
        out DogBreedFurProfile profile,
        out int matchedPartIndex)
    {
        int partIdx = 0;
        foreach (string rawPath in modelPaths)
        {
            if (!string.IsNullOrEmpty(rawPath))
            {
                string lower = rawPath.Replace('\\', '/').ToLowerInvariant();
                if (!lower.Contains("collar", StringComparison.Ordinal) &&
                    !lower.Contains("potion", StringComparison.Ordinal) &&
                    !lower.Contains("biscuit", StringComparison.Ordinal) &&
                    !lower.Contains("icon", StringComparison.Ordinal))
                {
                    for (int i = 0; i < BreedProfiles.Length; i++)
                    {
                        if (lower.Contains(BreedProfiles[i].ModelToken, StringComparison.Ordinal))
                        {
                            profile = BreedProfiles[i];
                            matchedPartIndex = partIdx;
                            return true;
                        }
                    }
                }
            }

            partIdx++;
        }

        profile = default;
        matchedPartIndex = -1;
        return false;
    }

    /// <summary>
    /// Selects the single coat-bearing body surface index for a matched dog part, strictly
    /// ignoring other composite parts (collars), eyeball meshes, and empty-diffuse mouth interiors.
    /// Returns -1 if no eligible surface exists. Pure managed.
    /// </summary>
    public static int SelectCoatSurface(
        int surfaceCount,
        ReadOnlySpan<int> partIndices,
        int matchedPartIndex,
        ReadOnlySpan<int> vertexCounts,
        ReadOnlySpan<bool> skinnedFlags,
        IReadOnlyList<string> surfaceNames,
        ReadOnlySpan<bool> hasDiffuseFlags)
    {
        int bestWithDiffuse = -1;
        int bestWithDiffuseVerts = -1;
        int bestFallback = -1;
        int bestFallbackVerts = -1;

        for (int s = 0; s < surfaceCount; s++)
        {
            int partIdx = s < partIndices.Length ? partIndices[s] : 0;
            if (partIdx != matchedPartIndex)
            {
                continue;
            }

            int verts = s < vertexCounts.Length ? vertexCounts[s] : 0;
            bool skinned = s < skinnedFlags.Length && skinnedFlags[s];
            if (!skinned || verts <= 0)
            {
                continue;
            }

            string name = s < surfaceNames.Count ? surfaceNames[s] ?? string.Empty : string.Empty;
            if (name.Contains("eye", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("scene_material", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            bool hasDiffuse = s >= hasDiffuseFlags.Length || hasDiffuseFlags[s];
            if (hasDiffuse)
            {
                if (verts > bestWithDiffuseVerts)
                {
                    bestWithDiffuseVerts = verts;
                    bestWithDiffuse = s;
                }
            }
            else if (verts > bestFallbackVerts)
            {
                bestFallbackVerts = verts;
                bestFallback = s;
            }
        }

        return bestWithDiffuse >= 0 ? bestWithDiffuse : bestFallback;
    }

    /// <summary>
    /// Returns the synthesized shell mesh and breed coat parameters for <paramref name="source"/>,
    /// building and caching them once per mesh instance.
    /// </summary>
    public static bool TryGetOrBuild(
        ArrayMesh source,
        out ArrayMesh shellMesh,
        out float length,
        out float occlusion,
        out float falloff)
    {
        ulong id = source.GetInstanceId();
        lock (CacheGate)
        {
            if (Cache.TryGetValue(id, out SynthesizedFurResult? cached))
            {
                if (cached is not null)
                {
                    shellMesh = cached.ShellMesh;
                    length = cached.Length;
                    occlusion = cached.Occlusion;
                    falloff = cached.Falloff;
                    return true;
                }

                shellMesh = null!;
                length = 0f;
                occlusion = 0f;
                falloff = 0f;
                return false;
            }
        }

        SynthesizedFurResult? built = BuildInternal(source);
        lock (CacheGate)
        {
            Cache[id] = built;
        }

        if (built is not null)
        {
            shellMesh = built.ShellMesh;
            length = built.Length;
            occlusion = built.Occlusion;
            falloff = built.Falloff;
            return true;
        }

        shellMesh = null!;
        length = 0f;
        occlusion = 0f;
        falloff = 0f;
        return false;
    }

    /// <summary>
    /// Deterministic bone-name fallback coat weight when <c>NeutralDog.mdl</c> is unavailable
    /// (for example in headless unit tests). Pure managed.
    /// </summary>
    public static float EvaluateFallbackBoneShare(string boneName, in DogBreedFurProfile profile)
    {
        if (string.IsNullOrEmpty(boneName))
        {
            return 0.35f;
        }

        string lower = boneName.ToLowerInvariant();
        if (IsBareZoneBone(lower))
        {
            return 0f;
        }
        if (lower.Contains("nose", StringComparison.Ordinal))
        {
            return 0.02f;
        }
        if (lower.Contains("mouth", StringComparison.Ordinal) ||
            lower.Contains("_f_front", StringComparison.Ordinal))
        {
            return 0.08f;
        }
        if (lower.Contains("heel", StringComparison.Ordinal))
        {
            return 0.14f;
        }
        if (lower.Contains("ear", StringComparison.Ordinal))
        {
            return Math.Min(0.14f, profile.EarCap);
        }
        if (lower.Contains("head", StringComparison.Ordinal) ||
            lower.Contains("jaw", StringComparison.Ordinal) ||
            lower.Contains("brow", StringComparison.Ordinal) ||
            lower.Contains("snarl", StringComparison.Ordinal) ||
            lower.Contains("metarsal", StringComparison.Ordinal) ||
            lower.Contains("metacarpal", StringComparison.Ordinal))
        {
            return 0.22f;
        }
        if (lower.Contains("shin", StringComparison.Ordinal) ||
            lower.Contains("tibia", StringComparison.Ordinal))
        {
            return 0.36f;
        }
        if (lower.Contains("tummy", StringComparison.Ordinal) ||
            lower.Contains("femur", StringComparison.Ordinal) ||
            lower.Contains("thigh", StringComparison.Ordinal))
        {
            return 0.52f;
        }
        if (IsRuffOrBodyCoreBone(lower))
        {
            return Math.Clamp(0.72f * profile.RuffBoost, 0f, 1f);
        }

        return 0.40f;
    }

    /// <summary>
    /// Applies hard anatomical bare-zone caps/zeroes (eyes, tongue, mouth, paws, ears) and
    /// breed-specific torso/neck/tail ruff boosting to a raw transferred share. Pure managed.
    /// </summary>
    public static float ApplyBoneGuardsAndProfile(
        float rawShare,
        string boneName,
        in DogBreedFurProfile profile)
    {
        float share = Math.Clamp(rawShare, 0f, 1f);
        if (string.IsNullOrEmpty(boneName))
        {
            return share;
        }

        string lower = boneName.ToLowerInvariant();
        if (IsBareZoneBone(lower))
        {
            return 0f;
        }
        if (lower.Contains("nose", StringComparison.Ordinal))
        {
            return Math.Min(share, 0.02f);
        }
        if (lower.Contains("mouth_up", StringComparison.Ordinal) ||
            lower.Contains("mouth_low", StringComparison.Ordinal) ||
            lower.Contains("mouth_corner", StringComparison.Ordinal))
        {
            return Math.Min(share, 0.12f);
        }
        if (lower.Contains("earbone", StringComparison.Ordinal))
        {
            return Math.Min(share, profile.EarCap);
        }
        if (IsRuffOrBodyCoreBone(lower))
        {
            return Math.Clamp(share * profile.RuffBoost, 0f, 1f);
        }

        return share;
    }

    private static bool IsBareZoneBone(string lowerBone) =>
        lowerBone.Contains("tongue", StringComparison.Ordinal) ||
        lowerBone.Contains("pupil", StringComparison.Ordinal) ||
        lowerBone.Contains("eyelid", StringComparison.Ordinal) ||
        lowerBone.Contains("eye", StringComparison.Ordinal) ||
        lowerBone.Contains("fronttip", StringComparison.Ordinal) ||
        lowerBone.Contains("reartip", StringComparison.Ordinal) ||
        lowerBone.Contains("paw", StringComparison.Ordinal);

    private static bool IsRuffOrBodyCoreBone(string lowerBone) =>
        lowerBone.Contains("neck", StringComparison.Ordinal) ||
        lowerBone.Contains("chest", StringComparison.Ordinal) ||
        lowerBone.Contains("shoulder", StringComparison.Ordinal) ||
        lowerBone.Contains("tailbone", StringComparison.Ordinal) ||
        lowerBone.Contains("hip", StringComparison.Ordinal) ||
        lowerBone.Contains("spine", StringComparison.Ordinal);

    private static SynthesizedFurResult? BuildInternal(ArrayMesh source)
    {
        if (!TryMatchProfile(Engine_MdlComposite.ModelPathsOf(source), out DogBreedFurProfile profile, out int partIndex))
        {
            return null;
        }

        int surfaceCount = source.GetSurfaceCount();
        if (surfaceCount <= 0)
        {
            return null;
        }

        int[] partIndices = source.HasMeta(Engine_MdlComposite.SurfacePartsMeta)
            ? source.GetMeta(Engine_MdlComposite.SurfacePartsMeta).AsInt32Array()
            : Array.Empty<int>();
        var vertexCounts = new int[surfaceCount];
        var skinnedFlags = new bool[surfaceCount];
        var surfaceNames = new string[surfaceCount];
        var hasDiffuseFlags = new bool[surfaceCount];

        using var albedoParam = new StringName(AlbedoParamName);
        for (int s = 0; s < surfaceCount; s++)
        {
            vertexCounts[s] = Engine_MdlSurfaceArrays.VertexCount(source, s);
            skinnedFlags[s] = Engine_MdlSurfaceArrays.Skinned(source, s);
            surfaceNames[s] = source.SurfaceGetName(s) ?? string.Empty;
            Material? mat = source.SurfaceGetMaterial(s);
            hasDiffuseFlags[s] = mat is not ShaderMaterial sm ||
                sm.GetShaderParameter(albedoParam).VariantType != Variant.Type.Nil;
        }

        int bodySurface = SelectCoatSurface(
            surfaceCount,
            partIndices,
            partIndex,
            vertexCounts,
            skinnedFlags,
            surfaceNames,
            hasDiffuseFlags);
        if (bodySurface < 0)
        {
            return null;
        }

        Godot.Collections.Array arrays = Engine_MdlSurfaceArrays.Of(source, bodySurface);
        Vector3[] vertices = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
        Vector3[] normals = arrays[(int)Mesh.ArrayType.Normal].VariantType == Variant.Type.PackedVector3Array
            ? arrays[(int)Mesh.ArrayType.Normal].AsVector3Array()
            : Array.Empty<Vector3>();
        float[] tangents = arrays[(int)Mesh.ArrayType.Tangent].VariantType == Variant.Type.PackedFloat32Array
            ? arrays[(int)Mesh.ArrayType.Tangent].AsFloat32Array()
            : Array.Empty<float>();
        Vector2[] uvs = arrays[(int)Mesh.ArrayType.TexUV].VariantType == Variant.Type.PackedVector2Array
            ? arrays[(int)Mesh.ArrayType.TexUV].AsVector2Array()
            : Array.Empty<Vector2>();
        int[] bones = arrays[(int)Mesh.ArrayType.Bones].VariantType == Variant.Type.PackedInt32Array
            ? arrays[(int)Mesh.ArrayType.Bones].AsInt32Array()
            : Array.Empty<int>();
        float[] weights = arrays[(int)Mesh.ArrayType.Weights].VariantType == Variant.Type.PackedFloat32Array
            ? arrays[(int)Mesh.ArrayType.Weights].AsFloat32Array()
            : Array.Empty<float>();
        int[] indices = arrays[(int)Mesh.ArrayType.Index].VariantType == Variant.Type.PackedInt32Array
            ? arrays[(int)Mesh.ArrayType.Index].AsInt32Array()
            : Array.Empty<int>();

        int vertexCount = vertices.Length;
        if (vertexCount == 0 || indices.Length < 3)
        {
            return null;
        }

        string[] boneNames = source.HasMeta(Engine_MdlMesh.BoneNamesMeta)
            ? source.GetMeta(Engine_MdlMesh.BoneNamesMeta).AsStringArray()
            : Array.Empty<string>();
        int influences = bones.Length == vertexCount * 8 ? 8 : 4;
        bool hasTangents = tangents.Length == vertexCount * 4;
        float uvScale = ComputeFurUvScale(vertices, uvs, indices);

        NeutralCoatTemplate? template = GetOrLoadTemplate();
        var outColours = new Color[vertexCount];
        var outLanes = new float[vertexCount * 4];
        var sweepDir = new Vector3(0f, -0.55f, 0.84f).Normalized();

        for (int v = 0; v < vertexCount; v++)
        {
            string boneName = ResolvePrimaryBoneName(v, influences, bones, weights, boneNames);
            float share = template is not null
                ? ApplyBoneGuardsAndProfile(
                    TransferShare(template, boneName, vertices[v]),
                    boneName,
                    profile)
                : EvaluateFallbackBoneShare(boneName, profile);

            outColours[v] = new Color(1f, 1f, 1f, share);

            Vector2 baseUv = v < uvs.Length ? uvs[v] : Vector2.Zero;
            outLanes[v * 4 + 0] = baseUv.X * uvScale;
            outLanes[v * 4 + 1] = baseUv.Y * uvScale;

            Vector2 drift = ComputeCombDrift(v, normals, tangents, hasTangents, sweepDir);
            outLanes[v * 4 + 2] = drift.X;
            outLanes[v * 4 + 3] = drift.Y;
        }

        var shellArrays = new Godot.Collections.Array();
        shellArrays.Resize((int)Mesh.ArrayType.Max);
        shellArrays[(int)Mesh.ArrayType.Vertex] = vertices;
        shellArrays[(int)Mesh.ArrayType.Normal] = normals.Length == vertexCount ? normals : BuildDefaultNormals(vertexCount);
        if (hasTangents)
        {
            shellArrays[(int)Mesh.ArrayType.Tangent] = tangents;
        }
        shellArrays[(int)Mesh.ArrayType.TexUV] = uvs.Length == vertexCount ? uvs : new Vector2[vertexCount];
        shellArrays[(int)Mesh.ArrayType.Color] = outColours;
        shellArrays[(int)Mesh.ArrayType.Custom0] = outLanes;
        shellArrays[(int)Mesh.ArrayType.Index] = indices;

        Mesh.ArrayFormat format = Mesh.ArrayFormat.FormatCustom0 |
            (Mesh.ArrayFormat)((int)Mesh.ArrayCustomFormat.RgbaFloat << (int)Mesh.ArrayFormat.FormatCustom0Shift);
        if (bones.Length == vertexCount * influences && weights.Length == vertexCount * influences)
        {
            shellArrays[(int)Mesh.ArrayType.Bones] = bones;
            shellArrays[(int)Mesh.ArrayType.Weights] = weights;
            if (influences == 8)
            {
                format |= Mesh.ArrayFormat.FlagUse8BoneWeights;
            }
        }

        Godot.Collections.Dictionary? lods = Engine_FurShellLods.On
            ? Engine_MdlMesh.SurfaceLods(source, bodySurface)
            : null;
        var shellMesh = new ArrayMesh();
        Engine_ArrayMeshes.AddSurface(shellMesh, Mesh.PrimitiveType.Triangles, shellArrays, null, lods, format);
        shellArrays.Dispose();

        if (shellMesh.GetSurfaceCount() == 0)
        {
            return null;
        }

        shellMesh.SetMeta(Engine_ClassicFur.SourceSurfacesMeta, new[] { bodySurface });
        return new SynthesizedFurResult
        {
            ShellMesh = shellMesh,
            Length = profile.Length,
            Occlusion = profile.Occlusion,
            Falloff = profile.Falloff,
        };
    }

    private static string ResolvePrimaryBoneName(
        int vertexIndex,
        int influences,
        int[] bones,
        float[] weights,
        string[] boneNames)
    {
        if (bones.Length == 0 || weights.Length == 0 || boneNames.Length == 0)
        {
            return string.Empty;
        }

        int baseIdx = vertexIndex * influences;
        if (baseIdx + influences > bones.Length || baseIdx + influences > weights.Length)
        {
            return string.Empty;
        }

        int bestBone = bones[baseIdx];
        float bestWeight = weights[baseIdx];
        for (int k = 1; k < influences; k++)
        {
            float w = weights[baseIdx + k];
            if (w > bestWeight)
            {
                bestWeight = w;
                bestBone = bones[baseIdx + k];
            }
        }

        return (uint)bestBone < (uint)boneNames.Length ? boneNames[bestBone] : string.Empty;
    }

    private static float ComputeFurUvScale(Vector3[] vertices, Vector2[] uvs, int[] indices)
    {
        if (uvs.Length != vertices.Length || indices.Length < 3)
        {
            return FallbackFurTilesPerMetre;
        }

        double sumDensity = 0.0;
        int samples = 0;
        for (int i = 0; i + 2 < indices.Length; i += 3)
        {
            int ia = indices[i];
            int ib = indices[i + 1];
            if ((uint)ia >= (uint)vertices.Length || (uint)ib >= (uint)vertices.Length)
            {
                continue;
            }

            float dPos = vertices[ia].DistanceTo(vertices[ib]);
            if (dPos <= 0.005f)
            {
                continue;
            }

            float dUv = uvs[ia].DistanceTo(uvs[ib]);
            if (dUv > 0.0005f && dUv < 0.5f)
            {
                sumDensity += dUv / dPos;
                samples++;
            }
        }

        if (samples == 0)
        {
            return FallbackFurTilesPerMetre;
        }

        float avgUvPerMetre = (float)(sumDensity / samples);
        return avgUvPerMetre > 1e-4f
            ? Math.Clamp(TargetFurTilesPerMetre / avgUvPerMetre, 8.0f, 32.0f)
            : FallbackFurTilesPerMetre;
    }

    private static Vector2 ComputeCombDrift(
        int vertexIndex,
        Vector3[] normals,
        float[] tangents,
        bool hasTangents,
        Vector3 sweepDir)
    {
        if (!hasTangents || vertexIndex >= normals.Length)
        {
            return new Vector2(0f, 0.14f);
        }

        Vector3 n = normals[vertexIndex];
        float nLenSq = n.LengthSquared();
        n = nLenSq > 1e-6f ? n / MathF.Sqrt(nLenSq) : Vector3.Up;

        int tBase = vertexIndex * 4;
        var t = new Vector3(tangents[tBase], tangents[tBase + 1], tangents[tBase + 2]);
        float tLenSq = t.LengthSquared();
        if (tLenSq <= 1e-6f)
        {
            return new Vector2(0f, 0.14f);
        }

        t /= MathF.Sqrt(tLenSq);
        Vector3 b = n.Cross(t);
        Vector3 proj = sweepDir - n * sweepDir.Dot(n);
        float pLenSq = proj.LengthSquared();
        if (pLenSq <= 1e-6f)
        {
            return new Vector2(0f, 0.14f);
        }

        proj /= MathF.Sqrt(pLenSq);
        // Negated so `comb_raw = -CUSTOM0.zw * 8.0` tilts strands along `sweepDir`.
        return new Vector2(-proj.Dot(t) * 0.10f, -proj.Dot(b) * 0.10f);
    }

    private static Vector3[] BuildDefaultNormals(int count)
    {
        var normals = new Vector3[count];
        Array.Fill(normals, Vector3.Up);
        return normals;
    }

    private static float TransferShare(NeutralCoatTemplate template, string boneName, Vector3 position)
    {
        List<TemplateSample>? bucket = null;
        if (!string.IsNullOrEmpty(boneName))
        {
            template.ByBone.TryGetValue(boneName, out bucket);
        }

        List<TemplateSample> pool = bucket is { Count: > 0 } ? bucket : template.AllSamples;
        if (pool.Count == 0)
        {
            return 0.35f;
        }

        Span<float> bestDistSq = stackalloc float[KNearest];
        Span<float> bestShare = stackalloc float[KNearest];
        int k = Math.Min(KNearest, pool.Count);
        for (int i = 0; i < k; i++)
        {
            bestDistSq[i] = float.MaxValue;
            bestShare[i] = 0f;
        }

        for (int i = 0; i < pool.Count; i++)
        {
            TemplateSample sample = pool[i];
            float d2 = position.DistanceSquaredTo(sample.Position);
            if (d2 >= bestDistSq[k - 1])
            {
                continue;
            }

            int insert = k - 1;
            while (insert > 0 && d2 < bestDistSq[insert - 1])
            {
                bestDistSq[insert] = bestDistSq[insert - 1];
                bestShare[insert] = bestShare[insert - 1];
                insert--;
            }

            bestDistSq[insert] = d2;
            bestShare[insert] = sample.Share;
        }

        float weightedSum = 0f;
        float weightTotal = 0f;
        for (int i = 0; i < k; i++)
        {
            if (bestDistSq[i] == float.MaxValue)
            {
                continue;
            }

            float w = 1f / (bestDistSq[i] + 1e-6f);
            weightedSum += bestShare[i] * w;
            weightTotal += w;
        }

        return weightTotal > 0f ? weightedSum / weightTotal : 0.35f;
    }

    private static NeutralCoatTemplate? GetOrLoadTemplate()
    {
        lock (TemplateGate)
        {
            if (_templateAttempted)
            {
                return _template;
            }

            _templateAttempted = true;
            _template = TryLoadNeutralTemplate();
            return _template;
        }
    }

    private static NeutralCoatTemplate? TryLoadNeutralTemplate()
    {
        byte[]? bytes = Engine_BnkMeshLoader.ReadBytes(NeutralDogModelPath);
        if (bytes is null || bytes.Length == 0)
        {
            return null;
        }

        if (!Engine_MdlData.TryParseInfo(bytes, NeutralDogModelPath, out MdlInfo info, out _) ||
            info.FurBlocks.Count == 0 ||
            info.Bones.Count == 0 ||
            !Engine_MdlGeometry.TryBuild(bytes, info, out List<MdlGeometry> geos) ||
            geos.Count == 0)
        {
            return null;
        }

        MdlFurBlock fb = info.FurBlocks[0];
        byte[] furData = info.Body ?? bytes;
        if (fb.Count == 0 || fb.DataOffset < 0 || fb.DataOffset + fb.Count * 20L > furData.Length)
        {
            return null;
        }

        int bufferBase = 0;
        for (int b = 0; b < fb.RecordIndex && b < info.MeshBuffers.Count; b++)
        {
            bufferBase += (int)info.MeshBuffers[b].VertexCount;
        }

        ReadOnlySpan<byte> furSpan = furData;
        var shares = new float[fb.Count];
        var drifts = new Vector2[fb.Count];
        for (int v = 0; v < fb.Count; v++)
        {
            int at = fb.DataOffset + v * 20;
            uint argb = BinaryPrimitives.ReadUInt32BigEndian(furSpan.Slice(at, 4));
            shares[v] = ((argb >> 24) & 0xFFu) / 255f;
            float du = BinaryPrimitives.ReadSingleBigEndian(furSpan.Slice(at + 12, 4));
            float dv = BinaryPrimitives.ReadSingleBigEndian(furSpan.Slice(at + 16, 4));
            drifts[v] = new Vector2(du, dv);
        }

        MdlGeometry bodyGeo = geos[0];
        int vertCount = bodyGeo.VertexCount;
        if (bodyGeo.Positions.Length < vertCount * 3 ||
            bodyGeo.SourceVertices.Length != vertCount ||
            bodyGeo.BoneIds.Length < vertCount * 4 ||
            bodyGeo.BoneWeights.Length < vertCount * 4)
        {
            return null;
        }

        var template = new NeutralCoatTemplate();
        for (int v = 0; v < vertCount; v++)
        {
            int local = bodyGeo.SourceVertices[v] - bufferBase;
            if ((uint)local >= (uint)shares.Length)
            {
                continue;
            }

            int bestBone = bodyGeo.BoneIds[v * 4];
            float bestWeight = bodyGeo.BoneWeights[v * 4];
            for (int k = 1; k < 4; k++)
            {
                float w = bodyGeo.BoneWeights[v * 4 + k];
                if (w > bestWeight)
                {
                    bestWeight = w;
                    bestBone = bodyGeo.BoneIds[v * 4 + k];
                }
            }

            if ((uint)bestBone >= (uint)info.Bones.Count)
            {
                continue;
            }

            string boneName = info.Bones[bestBone].Name;
            if (string.IsNullOrEmpty(boneName))
            {
                continue;
            }

            var pos = new Vector3(
                bodyGeo.Positions[v * 3],
                bodyGeo.Positions[v * 3 + 1],
                bodyGeo.Positions[v * 3 + 2]);
            var sample = new TemplateSample(pos, shares[local], drifts[local]);
            template.AllSamples.Add(sample);

            if (!template.ByBone.TryGetValue(boneName, out List<TemplateSample>? list))
            {
                list = new List<TemplateSample>(64);
                template.ByBone[boneName] = list;
            }
            list.Add(sample);
        }

        return template.AllSamples.Count > 0 ? template : null;
    }
}
