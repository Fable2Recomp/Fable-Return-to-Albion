using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using Godot;
using Refii.Core;

namespace Refii.Models;

/// <summary>
/// Per-breed coat parameters used by <see cref="Engine_ModernFurSynthesizer"/> for Fable II and
/// Fable III dog and wolf models that ship without an authored <c>MdlFurBlock</c>.
/// Applies strictly in Modern mode; Classic mode stays untouched.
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
/// Synthesizes Modern fur shell meshes for dog and wolf models lacking an authored
/// <c>MdlFurBlock</c> (Fable II <i>See the Future</i> DLC dogs, Fable III base + DLC dogs,
/// and Fable III wolves) by transferring <c>NeutralDog.mdl</c>'s coat-length distribution when
/// mounted or using multi-influence blended bone shares + mesh-neighbor smoothing across
/// matching <c>Shadow_*</c> or CRC-32 hashed bone names, selecting strictly the coat body
/// surface, and computing physical-density <c>CUSTOM0</c> fur UVs and comb drift from
/// <see cref="Engine_MdlSurfaceArrays"/> without GPU readbacks.
/// </summary>
public static class Engine_ModernFurSynthesizer
{
    private const string NeutralDogModelPath = "Art/Creatures/Pet/dotXSI/NeutralDog/NeutralDog.mdl";
    private const float TargetFurTilesPerMetre = 15.0f;
    private const float FallbackFurTilesPerMetre = 14.0f;
    private const int KNearest = 3;

    private const string AlbedoParamName = "albedo_tex";
    private const string AlphaScissorParamName = "alpha_scissor_on";

    private static readonly DogBreedFurProfile[] BreedProfiles =
    {
        // Fable II See the Future DLC breeds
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

        // Fable III base + Collector's Edition breeds
        new(
            Key: "f3_collie",
            ModelToken: "fableiii_dog_collie.mdl",
            Length: 0.018f,
            Occlusion: 0.82f,
            Falloff: 0.80f,
            RuffBoost: 1.12f,
            EarCap: 0.30f),
        new(
            Key: "f3_collie_nofur",
            ModelToken: "fableiii_dog_collie_nofur.mdl",
            Length: 0.018f,
            Occlusion: 0.82f,
            Falloff: 0.80f,
            RuffBoost: 1.12f,
            EarCap: 0.30f),
        new(
            Key: "f3_setter",
            ModelToken: "fableiii_dog.mdl",
            Length: 0.017f,
            Occlusion: 0.80f,
            Falloff: 0.82f,
            RuffBoost: 1.10f,
            EarCap: 0.36f),
        new(
            Key: "f3_boxer",
            ModelToken: "fableiii_dog_boxer.mdl",
            Length: 0.010f,
            Occlusion: 0.68f,
            Falloff: 0.86f,
            RuffBoost: 1.00f,
            EarCap: 0.14f),

        // Fable III Dog Breed Set DLC
        new(
            Key: "f3_alsatian",
            ModelToken: "f3_dlc_alsatian.mdl",
            Length: 0.016f,
            Occlusion: 0.82f,
            Falloff: 0.80f,
            RuffBoost: 1.10f,
            EarCap: 0.18f),
        new(
            Key: "f3_doberman",
            ModelToken: "f3_dlc_doberman.mdl",
            Length: 0.010f,
            Occlusion: 0.68f,
            Falloff: 0.86f,
            RuffBoost: 1.00f,
            EarCap: 0.14f),
        new(
            Key: "f3_poodle",
            ModelToken: "f3_dlc_poodle.mdl",
            Length: 0.016f,
            Occlusion: 0.84f,
            Falloff: 0.78f,
            RuffBoost: 1.12f,
            EarCap: 0.40f),

        // Fable III wolves
        new(
            Key: "f3_wolf",
            ModelToken: "wolf/wolf.mdl",
            Length: 0.019f,
            Occlusion: 0.85f,
            Falloff: 0.78f,
            RuffBoost: 1.15f,
            EarCap: 0.26f),
        new(
            Key: "f3_wolf_elite",
            ModelToken: "wolf_elite.mdl",
            Length: 0.020f,
            Occlusion: 0.86f,
            Falloff: 0.76f,
            RuffBoost: 1.18f,
            EarCap: 0.26f),
    };

    private static readonly ConcurrentDictionary<string, string> CanonicalBonesByHash =
        new(StringComparer.OrdinalIgnoreCase);

    private sealed class SynthesizedFurResult
    {
        public required ArrayMesh ShellMesh;
        public ArrayMesh? CardShellMesh;
        public int CardSourceSurface = -1;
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
    private static int _templateMountGen = -1;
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
                    !lower.Contains("icon", StringComparison.Ordinal) &&
                    !lower.Contains("clockwork", StringComparison.Ordinal) &&
                    !lower.Contains("hollowdog", StringComparison.Ordinal) &&
                    !lower.Contains("outfit", StringComparison.Ordinal) &&
                    !lower.Contains("suit", StringComparison.Ordinal) &&
                    !lower.Contains("clothes", StringComparison.Ordinal) &&
                    !lower.Contains("doghat", StringComparison.Ordinal) &&
                    !lower.Contains("gui_", StringComparison.Ordinal) &&
                    !lower.Contains("wheelicon", StringComparison.Ordinal) &&
                    !lower.Contains("_prop", StringComparison.Ordinal))
                {
                    for (int i = 0; i < BreedProfiles.Length; i++)
                    {
                        string token = BreedProfiles[i].ModelToken;
                        if (lower.EndsWith("/" + token, StringComparison.Ordinal) ||
                            lower.Equals(token, StringComparison.Ordinal))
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
    /// ignoring other composite parts (collars), eyeball/teeth/metal meshes, and empty-diffuse
    /// mouth interiors. Returns -1 if no eligible surface exists. Pure managed.
    /// </summary>
    public static int SelectCoatSurface(
        int surfaceCount,
        ReadOnlySpan<int> partIndices,
        int matchedPartIndex,
        ReadOnlySpan<int> vertexCounts,
        ReadOnlySpan<bool> skinnedFlags,
        IReadOnlyList<string> surfaceNames,
        ReadOnlySpan<bool> hasDiffuseFlags) =>
        SelectCoatSurface(
            surfaceCount,
            partIndices,
            matchedPartIndex,
            vertexCounts,
            skinnedFlags,
            surfaceNames,
            hasDiffuseFlags,
            ReadOnlySpan<bool>.Empty,
            null);

    /// <summary>
    /// Selects the single coat-bearing body surface index for a matched dog or wolf part,
    /// filtering out alpha-scissored fur fins, eyeballs, teeth, metal trim, and legacy fur/hair
    /// overlay textures while preserving opaque coat surfaces even when named <c>Fur</c> (Doberman).
    /// Returns -1 if no eligible surface exists. Pure managed.
    /// </summary>
    public static int SelectCoatSurface(
        int surfaceCount,
        ReadOnlySpan<int> partIndices,
        int matchedPartIndex,
        ReadOnlySpan<int> vertexCounts,
        ReadOnlySpan<bool> skinnedFlags,
        IReadOnlyList<string> surfaceNames,
        ReadOnlySpan<bool> hasDiffuseFlags,
        ReadOnlySpan<bool> alphaScissorFlags,
        IReadOnlyList<string>? diffuseTexNames)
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

            if (s < alphaScissorFlags.Length && alphaScissorFlags[s])
            {
                continue;
            }

            string name = s < surfaceNames.Count ? surfaceNames[s] ?? string.Empty : string.Empty;
            if (name.Contains("eye", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("teeth", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("metal", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("scene_material", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (diffuseTexNames is not null && s < diffuseTexNames.Count)
            {
                string tex = (diffuseTexNames[s] ?? string.Empty).Replace('\\', '/');
                if (tex.Contains("_eye", StringComparison.OrdinalIgnoreCase) ||
                    tex.EndsWith("_fur.tex", StringComparison.OrdinalIgnoreCase) ||
                    tex.EndsWith("_fur_elite.tex", StringComparison.OrdinalIgnoreCase) ||
                    tex.EndsWith("hair_polish.tex", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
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

    private static bool IsNonCoatFeatureSurface(string name, string? diffuseTexName)
    {
        if (name.Contains("eye", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("teeth", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("metal", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("scene_material", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("collar", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrEmpty(diffuseTexName))
        {
            string tex = diffuseTexName.Replace('\\', '/');
            if (tex.Contains("_eye", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsSecondaryFurCardTexture(string? diffuseTexName)
    {
        if (string.IsNullOrEmpty(diffuseTexName))
        {
            return false;
        }

        string tex = diffuseTexName.Replace('\\', '/');
        return tex.EndsWith("_fur.tex", StringComparison.OrdinalIgnoreCase) ||
            tex.EndsWith("_fur_elite.tex", StringComparison.OrdinalIgnoreCase) ||
            tex.EndsWith("hair_polish.tex", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Selects an optional secondary alpha fur-card surface index (for example <c>Skin1</c> on Red Setter,
    /// <c>Fur1</c> on Border Collie, or <c>wolf_fur3</c> on Wolves) so it can be upgraded into volumetric
    /// Modern fur shells alongside the primary body coat. Returns -1 when the model has no secondary fur card.
    /// Pure managed.
    /// </summary>
    public static int SelectFurCardSurface(
        int surfaceCount,
        ReadOnlySpan<int> partIndices,
        int matchedPartIndex,
        int bodySurface,
        ReadOnlySpan<int> vertexCounts,
        ReadOnlySpan<bool> skinnedFlags,
        IReadOnlyList<string> surfaceNames,
        ReadOnlySpan<bool> alphaScissorFlags,
        IReadOnlyList<string>? diffuseTexNames)
    {
        int best = -1;
        int bestVerts = -1;

        for (int s = 0; s < surfaceCount; s++)
        {
            if (s == bodySurface)
            {
                continue;
            }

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
            string? tex = diffuseTexNames is not null && s < diffuseTexNames.Count ? diffuseTexNames[s] : null;
            if (IsNonCoatFeatureSurface(name, tex))
            {
                continue;
            }

            bool isCard = (s < alphaScissorFlags.Length && alphaScissorFlags[s]) || IsSecondaryFurCardTexture(tex);
            if (!isCard)
            {
                continue;
            }

            if (verts > bestVerts)
            {
                bestVerts = verts;
                best = s;
            }
        }

        return best;
    }

    /// <summary>
    /// Computes normalized root-to-tip distance weights (<c>[0..1]</c>) for each secondary fur-card
    /// vertex against the primary body mesh vertices so card bases remain anchored at the skin while
    /// hanging tips flex smoothly. Pure managed.
    /// </summary>
    public static float[] ComputeCardTipFactors(
        ReadOnlySpan<Vector3> cardVerts,
        ReadOnlySpan<Vector3> bodyVerts,
        float maxDist = 0.08f)
    {
        var factors = new float[cardVerts.Length];
        if (cardVerts.Length == 0)
        {
            return factors;
        }

        if (bodyVerts.IsEmpty)
        {
            Array.Fill(factors, 0.5f);
            return factors;
        }

        float invMax = 1f / MathF.Max(maxDist, 1e-4f);
        for (int i = 0; i < cardVerts.Length; i++)
        {
            Vector3 p = cardVerts[i];
            float bestDistSq = float.MaxValue;
            for (int j = 0; j < bodyVerts.Length; j++)
            {
                float d2 = p.DistanceSquaredTo(bodyVerts[j]);
                if (d2 < bestDistSq)
                {
                    bestDistSq = d2;
                }
            }

            factors[i] = Math.Clamp(MathF.Sqrt(bestDistSq) * invMax, 0f, 1f);
        }

        return factors;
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
        out float falloff) =>
        TryGetOrBuild(source, out shellMesh, out length, out occlusion, out falloff, out _, out _);

    /// <summary>
    /// Returns the synthesized body shell mesh, breed coat parameters, and optional secondary
    /// fur-card shell mesh for <paramref name="source"/>, building and caching them once per mesh instance.
    /// </summary>
    public static bool TryGetOrBuild(
        ArrayMesh source,
        out ArrayMesh shellMesh,
        out float length,
        out float occlusion,
        out float falloff,
        out ArrayMesh? cardShellMesh,
        out int cardSourceSurface)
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
                    cardShellMesh = cached.CardShellMesh;
                    cardSourceSurface = cached.CardSourceSurface;
                    return true;
                }

                shellMesh = null!;
                length = 0f;
                occlusion = 0f;
                falloff = 0f;
                cardShellMesh = null;
                cardSourceSurface = -1;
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
            cardShellMesh = built.CardShellMesh;
            cardSourceSurface = built.CardSourceSurface;
            return true;
        }

        shellMesh = null!;
        length = 0f;
        occlusion = 0f;
        falloff = 0f;
        cardShellMesh = null;
        cardSourceSurface = -1;
        return false;
    }

    /// <summary>
    /// Registers plaintext skeleton bone names from a title rig so hashed v47 bone tokens
    /// (<c>"0x..."</c>) resolve back to their canonical names for anatomical coat weighting.
    /// Pure managed, thread-safe.
    /// </summary>
    public static void RegisterCanonicalBoneNames(ReadOnlySpan<string> canonicalNames)
    {
        foreach (string name in canonicalNames)
        {
            if (!string.IsNullOrEmpty(name))
            {
                CanonicalBonesByHash[Engine_GmdSkeleton.HashedNodeName(name)] = name;
            }
        }
    }

    /// <summary>
    /// Resolves a Fable III hashed bone token (<c>"0x..."</c>) to its canonical <c>Shadow_*</c>
    /// bone name, or returns the original bone name unchanged if it is already named or unknown.
    /// Pure managed.
    /// </summary>
    public static string ResolveBoneName(string? rawBoneName)
    {
        if (string.IsNullOrEmpty(rawBoneName))
        {
            return string.Empty;
        }

        return CanonicalBonesByHash.TryGetValue(rawBoneName, out string? canonical)
            ? canonical
            : rawBoneName;
    }

    /// <summary>
    /// Resolves an array of skeleton bone names (and optional <c>boneParents</c> indices) into
    /// canonical <c>Shadow_*</c> names, falling back to the nearest resolved ancestor for any
    /// still-hashed child bone. Pure managed.
    /// </summary>
    public static string[] ResolveCanonicalBoneNames(string[] rawBoneNames, int[]? boneParents = null)
    {
        if (rawBoneNames.Length == 0)
        {
            return Array.Empty<string>();
        }

        var resolved = new string[rawBoneNames.Length];
        for (int i = 0; i < rawBoneNames.Length; i++)
        {
            resolved[i] = ResolveBoneName(rawBoneNames[i]);
        }

        if (boneParents is { Length: > 0 })
        {
            int limit = Math.Min(resolved.Length, boneParents.Length);
            for (int i = 0; i < limit; i++)
            {
                if (!IsUnresolvedHash(resolved[i]))
                {
                    continue;
                }

                int current = boneParents[i];
                for (int depth = 0; depth < limit && (uint)current < (uint)limit; depth++)
                {
                    string candidate = resolved[current];
                    if (!string.IsNullOrEmpty(candidate) && !IsUnresolvedHash(candidate))
                    {
                        resolved[i] = candidate;
                        break;
                    }

                    current = boneParents[current];
                }
            }
        }

        return resolved;
    }

    private static bool IsUnresolvedHash(string boneName) =>
        boneName.StartsWith("0x", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Computes the weighted average fallback bone share across all bone influences of a vertex,
    /// keeping hard bare zones (eyes, tongue, teeth, paws) pinned to zero when the primary bone
    /// is bare. Pure managed.
    /// </summary>
    public static float EvaluateBlendedBoneShare(
        int vertexIndex,
        int influences,
        int[] bones,
        float[] weights,
        string[] resolvedBoneNames,
        in DogBreedFurProfile profile)
    {
        if (bones.Length == 0 || weights.Length == 0 || resolvedBoneNames.Length == 0)
        {
            return 0.35f;
        }

        int baseIdx = vertexIndex * influences;
        if (baseIdx + influences > bones.Length || baseIdx + influences > weights.Length)
        {
            return 0.35f;
        }

        int primaryBone = -1;
        float primaryWeight = -1f;
        float bareWeight = 0f;
        float weightedSum = 0f;
        float weightTotal = 0f;

        for (int k = 0; k < influences; k++)
        {
            float w = weights[baseIdx + k];
            if (w <= 0f)
            {
                continue;
            }

            int b = bones[baseIdx + k];
            if ((uint)b >= (uint)resolvedBoneNames.Length)
            {
                continue;
            }

            if (w > primaryWeight)
            {
                primaryWeight = w;
                primaryBone = b;
            }

            string name = resolvedBoneNames[b];
            if (!string.IsNullOrEmpty(name) && IsBareZoneBone(name.ToLowerInvariant()))
            {
                bareWeight += w;
            }

            weightedSum += EvaluateFallbackBoneShare(name, profile) * w;
            weightTotal += w;
        }

        if (bareWeight >= 0.35f)
        {
            return 0f;
        }

        if ((uint)primaryBone < (uint)resolvedBoneNames.Length)
        {
            string primaryName = resolvedBoneNames[primaryBone];
            if (!string.IsNullOrEmpty(primaryName) &&
                IsBareZoneBone(primaryName.ToLowerInvariant()))
            {
                return 0f;
            }
        }

        return weightTotal > 0f ? weightedSum / weightTotal : 0.35f;
    }

    /// <summary>
    /// Runs Laplacian edge-neighbor smoothing passes over synthesized vertex shares while keeping
    /// bare-zone vertices pinned at zero. Uses zero heap lists. Pure managed.
    /// </summary>
    public static void SmoothCoatShares(
        float[] shares,
        int[] indices,
        IReadOnlyList<string> primaryBoneNames,
        int passes = 2)
    {
        if (shares.Length == 0 || indices.Length < 3 || passes <= 0)
        {
            return;
        }

        int vertexCount = shares.Length;
        var accum = new float[vertexCount];
        var counts = new int[vertexCount];
        var next = new float[vertexCount];

        for (int pass = 0; pass < passes; pass++)
        {
            Array.Clear(accum, 0, vertexCount);
            Array.Clear(counts, 0, vertexCount);

            for (int t = 0; t + 2 < indices.Length; t += 3)
            {
                int a = indices[t];
                int b = indices[t + 1];
                int c = indices[t + 2];
                if ((uint)a >= (uint)vertexCount || (uint)b >= (uint)vertexCount || (uint)c >= (uint)vertexCount)
                {
                    continue;
                }

                float sa = shares[a];
                float sb = shares[b];
                float sc = shares[c];

                accum[a] += sb + sc;
                counts[a] += 2;
                accum[b] += sa + sc;
                counts[b] += 2;
                accum[c] += sa + sb;
                counts[c] += 2;
            }

            for (int v = 0; v < vertexCount; v++)
            {
                float current = shares[v];
                if (current <= 0.02f)
                {
                    next[v] = current;
                    continue;
                }

                string primary = v < primaryBoneNames.Count ? primaryBoneNames[v] : string.Empty;
                if (!string.IsNullOrEmpty(primary) && IsBareZoneBone(primary.ToLowerInvariant()))
                {
                    next[v] = 0f;
                    continue;
                }

                int deg = counts[v];
                next[v] = deg > 0
                    ? current * 0.65f + (accum[v] / deg) * 0.35f
                    : current;
            }

            Array.Copy(next, shares, vertexCount);
        }
    }

    /// <summary>
    /// Deterministic bone-name fallback coat weight when <c>NeutralDog.mdl</c> is unavailable
    /// (for example in Fable III or headless unit tests). Pure managed.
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
        if (IsUnresolvedHash(lower))
        {
            return 0.28f;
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
            return Math.Clamp(profile.EarCap, 0f, 1f);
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
            lower.Contains("belly", StringComparison.Ordinal) ||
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
        lowerBone.Contains("teeth", StringComparison.Ordinal) ||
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
        var alphaScissorFlags = new bool[surfaceCount];
        var diffuseTexNames = new string[surfaceCount];

        using var albedoParam = new StringName(AlbedoParamName);
        using var alphaScissorParam = new StringName(AlphaScissorParamName);
        using var texNamesMeta = new StringName(Engine_MdlMaterial.TextureNamesMeta);
        for (int s = 0; s < surfaceCount; s++)
        {
            vertexCounts[s] = Engine_MdlSurfaceArrays.VertexCount(source, s);
            skinnedFlags[s] = Engine_MdlSurfaceArrays.Skinned(source, s);
            surfaceNames[s] = source.SurfaceGetName(s) ?? string.Empty;
            Material? mat = source.SurfaceGetMaterial(s);
            hasDiffuseFlags[s] = mat is not ShaderMaterial sm ||
                sm.GetShaderParameter(albedoParam).VariantType != Variant.Type.Nil;
            if (mat is ShaderMaterial smAlpha)
            {
                Variant alphaVar = smAlpha.GetShaderParameter(alphaScissorParam);
                alphaScissorFlags[s] = alphaVar.VariantType == Variant.Type.Bool && alphaVar.AsBool();
            }
            if (mat is not null && mat.HasMeta(texNamesMeta))
            {
                string[] texNames = mat.GetMeta(texNamesMeta).AsStringArray();
                diffuseTexNames[s] = texNames.Length > 0 ? texNames[0] ?? string.Empty : string.Empty;
            }
            else
            {
                diffuseTexNames[s] = string.Empty;
            }
        }

        int partSlot = Refii.Models.Engine_CompositePolicy.ResolvePartSlot(
            partIndex, Engine_MdlComposite.PartSlotsOf(source));
        int bodySurface = SelectCoatSurface(
            surfaceCount,
            partIndices,
            partSlot,
            vertexCounts,
            skinnedFlags,
            surfaceNames,
            hasDiffuseFlags,
            alphaScissorFlags,
            diffuseTexNames);
        if (bodySurface < 0)
        {
            return null;
        }

        if (!TryReadSurfaceGeometry(
                source, bodySurface,
                out Vector3[] vertices, out Vector3[] normals, out float[] tangents,
                out Vector2[] uvs, out int[] bones, out float[] weights, out int[] indices))
        {
            return null;
        }

        int vertexCount = vertices.Length;
        string[] rawBoneNames = source.HasMeta(Engine_MdlMesh.BoneNamesMeta)
            ? source.GetMeta(Engine_MdlMesh.BoneNamesMeta).AsStringArray()
            : Array.Empty<string>();
        int[] boneParents = source.HasMeta(Engine_MdlMesh.BoneParentsMeta)
            ? source.GetMeta(Engine_MdlMesh.BoneParentsMeta).AsInt32Array()
            : Array.Empty<int>();
        string[] boneNames = ResolveCanonicalBoneNames(rawBoneNames, boneParents);
        int influences = bones.Length == vertexCount * 8 ? 8 : 4;

        NeutralCoatTemplate? template = GetOrLoadTemplate();
        var primaryBones = new string[vertexCount];
        var shares = new float[vertexCount];

        for (int v = 0; v < vertexCount; v++)
        {
            string boneName = ResolvePrimaryBoneName(v, influences, bones, weights, boneNames);
            primaryBones[v] = boneName;
            shares[v] = template is not null
                ? ApplyBoneGuardsAndProfile(
                    TransferShare(template, boneName, vertices[v]),
                    boneName,
                    profile)
                : EvaluateBlendedBoneShare(v, influences, bones, weights, boneNames, profile);
        }

        if (template is null)
        {
            SmoothCoatShares(shares, indices, primaryBones, passes: 2);
        }

        ArrayMesh? shellMesh = BuildShellArrayMesh(
            source, bodySurface, vertices, normals, tangents, uvs, bones, weights, indices, shares);
        if (shellMesh is null)
        {
            return null;
        }

        int cardSurface = SelectFurCardSurface(
            surfaceCount,
            partIndices,
            partSlot,
            bodySurface,
            vertexCounts,
            skinnedFlags,
            surfaceNames,
            alphaScissorFlags,
            diffuseTexNames);
        ArrayMesh? cardShellMesh = cardSurface >= 0
            ? BuildCardShellMesh(source, cardSurface, vertices)
            : null;
        if (cardShellMesh is null)
        {
            cardSurface = -1;
        }

        return new SynthesizedFurResult
        {
            ShellMesh = shellMesh,
            CardShellMesh = cardShellMesh,
            CardSourceSurface = cardSurface,
            Length = profile.Length,
            Occlusion = profile.Occlusion,
            Falloff = profile.Falloff,
        };
    }

    private static bool TryReadSurfaceGeometry(
        ArrayMesh source,
        int surface,
        out Vector3[] vertices,
        out Vector3[] normals,
        out float[] tangents,
        out Vector2[] uvs,
        out int[] bones,
        out float[] weights,
        out int[] indices)
    {
        Godot.Collections.Array arrays = Engine_MdlSurfaceArrays.Of(source, surface);
        vertices = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
        normals = arrays[(int)Mesh.ArrayType.Normal].VariantType == Variant.Type.PackedVector3Array
            ? arrays[(int)Mesh.ArrayType.Normal].AsVector3Array()
            : Array.Empty<Vector3>();
        tangents = arrays[(int)Mesh.ArrayType.Tangent].VariantType == Variant.Type.PackedFloat32Array
            ? arrays[(int)Mesh.ArrayType.Tangent].AsFloat32Array()
            : Array.Empty<float>();
        uvs = arrays[(int)Mesh.ArrayType.TexUV].VariantType == Variant.Type.PackedVector2Array
            ? arrays[(int)Mesh.ArrayType.TexUV].AsVector2Array()
            : Array.Empty<Vector2>();
        bones = arrays[(int)Mesh.ArrayType.Bones].VariantType == Variant.Type.PackedInt32Array
            ? arrays[(int)Mesh.ArrayType.Bones].AsInt32Array()
            : Array.Empty<int>();
        weights = arrays[(int)Mesh.ArrayType.Weights].VariantType == Variant.Type.PackedFloat32Array
            ? arrays[(int)Mesh.ArrayType.Weights].AsFloat32Array()
            : Array.Empty<float>();
        indices = arrays[(int)Mesh.ArrayType.Index].VariantType == Variant.Type.PackedInt32Array
            ? arrays[(int)Mesh.ArrayType.Index].AsInt32Array()
            : Array.Empty<int>();

        return vertices.Length > 0 && indices.Length >= 3;
    }

    private static ArrayMesh? BuildCardShellMesh(ArrayMesh source, int cardSurface, ReadOnlySpan<Vector3> bodyVertices)
    {
        if (!TryReadSurfaceGeometry(
                source, cardSurface,
                out Vector3[] vertices, out Vector3[] normals, out float[] tangents,
                out Vector2[] uvs, out int[] bones, out float[] weights, out int[] indices))
        {
            return null;
        }

        float[] tipFactors = ComputeCardTipFactors(vertices, bodyVertices);
        return BuildShellArrayMesh(
            source, cardSurface, vertices, normals, tangents, uvs, bones, weights, indices, tipFactors);
    }

    private static ArrayMesh? BuildShellArrayMesh(
        ArrayMesh source,
        int sourceSurface,
        Vector3[] vertices,
        Vector3[] normals,
        float[] tangents,
        Vector2[] uvs,
        int[] bones,
        float[] weights,
        int[] indices,
        float[] shares)
    {
        int vertexCount = vertices.Length;
        int influences = bones.Length == vertexCount * 8 ? 8 : 4;
        bool hasTangents = tangents.Length == vertexCount * 4;
        float uvScale = ComputeFurUvScale(vertices, uvs, indices);

        var outColours = new Color[vertexCount];
        var outLanes = new float[vertexCount * 4];
        var sweepDir = new Vector3(0f, -0.55f, 0.84f).Normalized();

        for (int v = 0; v < vertexCount; v++)
        {
            outColours[v] = new Color(1f, 1f, 1f, shares[v]);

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
            ? Engine_MdlMesh.SurfaceLods(source, sourceSurface)
            : null;
        var shellMesh = new ArrayMesh();
        Engine_ArrayMeshes.AddSurface(shellMesh, Mesh.PrimitiveType.Triangles, shellArrays, null, lods, format);
        shellArrays.Dispose();

        if (shellMesh.GetSurfaceCount() == 0)
        {
            return null;
        }

        shellMesh.SetMeta(Engine_ClassicFur.SourceSurfacesMeta, new[] { sourceSurface });
        return shellMesh;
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
        int mountGen = Refii.Assets.Engine_GameAssets.Instance?.MountGeneration ?? 0;
        lock (TemplateGate)
        {
            if (_templateAttempted && _templateMountGen == mountGen)
            {
                return _template;
            }

            _templateAttempted = true;
            _templateMountGen = mountGen;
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
