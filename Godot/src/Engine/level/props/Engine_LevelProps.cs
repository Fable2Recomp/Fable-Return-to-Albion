using System;
using System.Collections.Generic;
using Godot;
using Refii.Gdb;
using Refii.Models;

namespace Refii.Level;

public sealed class PropBuildStats
{
    public int SaveEntities { get; set; }

    /// <summary>Level-file blocks whose model is a TreeMesh (`.mdl` byte 77 == 2).</summary>
    public int TreeBlocks { get; set; }

    /// <summary>Fine cells with at most SparseCellMembers members folded into coarse cells, and the batches that saved.</summary>
    public int SparseCellsFolded { get; set; }

    public int SparseBatchesSaved { get; set; }

    /// <summary>`.save` placements of TreeMesh models given the definition's L, F and D.</summary>
    public int SaveTreesRanged { get; set; }

    /// <summary>`.save` placements of TreeMesh models whose definition states no appearance.</summary>
    public int SaveTreesUnstated { get; set; }

    /// <summary>Batches beyond one per cell because placements in the cell state different ranges.</summary>
    public int RangeSplitBatches { get; set; }

    public int Placements { get; set; }

    public int Skeletal { get; set; }

    public int Unnamed { get; set; }

    public int NoModelHash { get; set; }

    public int UnresolvedModel { get; set; }

    public int RejectedCharacter { get; set; }

    public int DuplicateRecord { get; set; }

    public int DuplicateTransform { get; set; }

    public int SupplementalHits { get; set; }

    public int SupplementalModelFills { get; set; }

    public int ShellBadPosition { get; set; }

    public int ZeroDrawDistance { get; set; }

    public int Instances { get; set; }

    public int Blocks { get; set; }

    /// <summary>Props standing as their own node, and props folded into a MultiMesh.</summary>
    /// <remarks>
    /// Sizes what further batching could save: each single node costs per-instance render-thread
    /// work in the visible pass, the shadow pass and every reflection viewport. Blocks at or
    /// under <see cref="Engine_LevelProps.SelectableInstanceLimit"/> stay as singles.
    /// </remarks>
    public int SingleInstances { get; set; }

    public int BatchedInstances { get; set; }

    /// <summary>Blocks left unbatched for being at or under the limit, and their instances.</summary>
    public int SmallBlocks { get; set; }

    public int SmallBlockInstances { get; set; }

    /// <summary>Instances pulled out of a batch because something needs them addressable.</summary>
    public int ForcedSingles { get; set; }

    public int EngineLevelBlocks { get; set; }

    public int EngineLevelInstances { get; set; }

    public int EngineLevelUnresolved { get; set; }

    public int EngineLevelType21Blocks { get; set; }

    public int Companions { get; set; }

    public int FoliageBlocks { get; set; }

    public int FoliageInstances { get; set; }

    public int FoliageUnresolved { get; set; }

    public string EngineLevelError { get; set; } = string.Empty;

    /// <summary>
    /// Placements with no model hash that DO declare a mesh component — the work list.
    ///
    /// A subset of <see cref="NoModelHash"/>, and the only part of it that is a defect. The rest
    /// are triggers, markers, sound emitters and region volumes, which state no appearance and
    /// were never going to draw. Reported as one number, 462 of them in Ravenscar said nothing
    /// about how many models were actually lost.
    /// </summary>
    public int NoModelHashWithAppearance { get; set; }

    /// <summary>engine_level instances dropped because another placement already occupies the
    /// same transform with the same model. Silent until now, and it is subtracted from the
    /// instance count the level reports.</summary>
    public int EngineLevelDuplicate { get; set; }

    public override string ToString() =>
        $"save={SaveEntities} placements={Placements} instances={Instances} " +
        $"blocks={Blocks} supplemental={SupplementalHits} " +
        $"modelfills={SupplementalModelFills} " +
        $"skipped(skeletal={Skeletal} unnamed={Unnamed} " +
        $"nomodel={NoModelHash}(of which {NoModelHashWithAppearance} DECLARE A MESH) " +
        $"unresolved={UnresolvedModel} character={RejectedCharacter} " +
        $"shellpos={ShellBadPosition} zerodraw={ZeroDrawDistance}) " +
        $"companions={Companions} (" +
        $"duprecord={DuplicateRecord} duptransform={DuplicateTransform}) " +
        $"engine_level(blocks={EngineLevelBlocks} inst={EngineLevelInstances} " +
        $"unresolved={EngineLevelUnresolved} duptransform={EngineLevelDuplicate} " +
        $"type21={EngineLevelType21Blocks} trees={TreeBlocks} rangesplits={RangeSplitBatches}) " +
        $"placedtrees(ranged={SaveTreesRanged} unstated={SaveTreesUnstated}) " +
        $"sparsecells(folded={SparseCellsFolded} batchessaved={SparseBatchesSaved}) " +
        $"foliage(models={FoliageBlocks} inst={FoliageInstances} " +
        $"unresolved={FoliageUnresolved})" +
        (EngineLevelError.Length == 0 ? string.Empty : $" [{EngineLevelError}]");
}

public static partial class Engine_LevelProps
{

    public const string NodeName = "Props";

    public const float ModelReach = 64.0f;

    /// <summary>Meta marker on non-shadowed dense foliage MultiMeshes eligible for Godot 4.7 GPU Indirect culling.</summary>
    public const string IndirectFoliageEligibleMeta = "gpu_indirect_foliage_eligible";

    /// <summary>Edge of the cube a model's placements are batched by.</summary>
    /// <remarks>
    /// 32 m re-measured 2026-09-22 in the level viewer (Bowerstone Market, one camera): 48 / 64 / 96 m
    /// cut the frame's draws from 2,442 to 2,357 / 2,176 / 1,868, and the viewport's CPU render
    /// time ROSE with each, 2.16 -> 2.57 / 2.82 / 2.87 ms (GPU 3.2 -> 5.6 ms): a larger cell is
    /// culled less often and drawn by more passes. The draws were not the cost.
    /// </remarks>
    public const float BatchCellMetres = 32.0f;

    /// <summary>12 m horizontal batch cell used for rigid urban props when GPU Hi-Z occlusion culling is active.</summary>
    public const float UrbanPropCellMetres = 12.0f;

    /// <summary>5 m vertical cell height used for rigid urban props so river docks and multi-story interiors stay in separate cells.</summary>
    public const float UrbanPropCellHeightMetres = 5.0f;

    /// <summary>Maximum unbatched hero architecture nodes per region before falling back to spatial MultiMesh.</summary>
    public const int ForwardMaxUnbatchedProps = 256;

    /// <summary>Minimum cell instances before batching rigid props on Forward+ (keeps 2+ copies batched into shadow twins).</summary>
    public const int MinBatchInstancesForward = 2;

    /// <summary>Minimum cell instances before batching rigid props on Mobile (no auto-instancing).</summary>
    public const int MinBatchInstancesMobile = 2;

    public enum PropBatchDecision : byte
    {
        Individual = 0,
        SpatialMultiMesh = 1,
        GpuIndirectFoliage = 2,
    }

    /// <summary>Maximum cell instances for which translucent rigid props stay unbatched so Forward+ sorts each bottle/window at its true center.</summary>
    public const int MaxUnbatchedTranslucentCellInstances = 32;

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool>
        _translucentModelCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Clears cached per-model translucent surface checks (call on region release).</summary>
    public static void ClearTranslucentModelCache() => _translucentModelCache.Clear();

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="modelPath"/> is a non-vegetation model
    /// whose header material table names at least one <c>0x80</c> translucent diffuse texture.
    /// Result is cached once per unique model path per region (zero per-frame cost).
    /// </summary>
    public static bool HasTranslucentSurface(string modelPath, Func<string, byte[]?> read)
    {
        if (string.IsNullOrEmpty(modelPath))
        {
            return false;
        }

        if (_translucentModelCache.TryGetValue(modelPath, out bool cached))
        {
            return cached;
        }

        bool result = false;
        try
        {
            byte[]? bytes = read(modelPath);
            if (bytes is not null &&
                Refii.Models.Engine_MdlData.TryParseInfo(bytes, modelPath, out Refii.Models.MdlInfo info, out _) &&
                info.MovementMode == 0 &&
                !info.SwaysInWind &&
                info.MeshKind is not (1 or 4))
            {
                Func<string, byte[]?> texHeaderReader = Refii.Models.Engine_BnkMeshLoader.ReadTextureHeader;
                foreach (Refii.Models.MdlMesh mesh in info.Meshes)
                {
                    foreach (Refii.Models.MdlMaterial mat in mesh.Materials)
                    {
                        if (!string.IsNullOrEmpty(mat.Diffuse) &&
                            Refii.Textures.Engine_TexLibrary.IsTranslucent(mat.Diffuse, texHeaderReader))
                        {
                            result = true;
                            break;
                        }
                    }

                    if (result)
                    {
                        break;
                    }
                }
            }
        }
        catch
        {
            result = false;
        }

        _translucentModelCache[modelPath] = result;
        return result;
    }

    /// <summary>
    /// 3-Tier occlusion-friendly batching policy: keeps large hero buildings and bounded
    /// translucent props (&lt;= <see cref="MaxUnbatchedTranslucentCellInstances"/>) as individual
    /// <c>MeshInstance3D</c>s for accurate alpha depth sorting and tight Hi-Z occlusion, while keeping
    /// repeated opaque props (&gt;= 2 copies) in 24 m zone-split <c>MultiMesh</c> cells.
    /// </summary>
    public static PropBatchDecision ResolveBatchingPolicy(
        string modelPath,
        bool isFoliage,
        bool isTree,
        int cellInstanceCount,
        bool forwardPlus,
        bool occlusionEnabled,
        int unbatchedCountSoFar,
        bool indirectFoliageEligible = false,
        bool hasTranslucent = false)
    {
        if (isFoliage && indirectFoliageEligible)
        {
            return PropBatchDecision.GpuIndirectFoliage;
        }

        if (hasTranslucent && !isFoliage && !isTree && cellInstanceCount <= MaxUnbatchedTranslucentCellInstances)
        {
            return PropBatchDecision.Individual;
        }

        string lower = (modelPath ?? string.Empty).Replace('\\', '/').ToLowerInvariant();
        bool isHeroArchitecture = Engine_PropStreamer.IsBuildingPath(lower, extent: 6.0f) ||
                                  Engine_PropStreamer.IsInteriorMeshPath(lower);
        if (isHeroArchitecture &&
            ((forwardPlus && unbatchedCountSoFar < ForwardMaxUnbatchedProps) || (!forwardPlus && cellInstanceCount <= 4)))
        {
            return PropBatchDecision.Individual;
        }

        int minBatch = forwardPlus ? MinBatchInstancesForward : MinBatchInstancesMobile;
        return cellInstanceCount >= minBatch
            ? PropBatchDecision.SpatialMultiMesh
            : PropBatchDecision.Individual;
    }

    /// <summary>
    /// A cell with this many members or fewer is folded into the <see cref="SparseCellMetres"/>
    /// cell around it. A MultiMesh is one draw in every pass that sees it and never merges
    /// with another draw (`cant_repeat` for MULTIMESH in `_fill_render_list`), so a model
    /// scattered one or two to a cell is a draw per cell in every pass. Dense cells keep the
    /// 32 m grain; only the sparse ones coarsen, and their few copies cost the extra passes little.
    /// </summary>
    public const int SparseCellMembers = 2;

    /// <summary>The coarse cell small sparse props fold into: capped at 32 m to avoid pinning distant LODs.</summary>
    public const float SparseCellMetres = BatchCellMetres;

    /// <summary>Added to a coarse cell's indices; fine cells never reach it (levels span ~1 km).</summary>
    private const int SparseCellKeyOffset = 1 << 20;

    /// <summary>
    /// Widens a batch's bounds to hold one instance that was written after the streamer
    /// measured them. Godot culls the batch by that one box, so a twin driven out of its cell
    /// would otherwise vanish with the cell. A batch with no mesh yet is measured whole when
    /// the mesh arrives.
    /// </summary>
    /// <summary>A reflection in X, its own inverse: what a reflected batch's node carries for its copies.</summary>
    public static readonly Transform3D BatchMirror = new(
        new Basis(new Vector3(-1f, 0f, 0f), new Vector3(0f, 1f, 0f), new Vector3(0f, 0f, 1f)), Vector3.Zero);

    /// <summary>Floats per batched copy: a Transform3D's twelve and the probe colour's four.</summary>
    private const int BatchStride = 16;

    public static void CoverInstance(MultiMesh batch, Transform3D instance)
    {
        if (batch.Mesh is not { } mesh)
        {
            return;
        }

        Aabb needed = instance * mesh.GetAabb();
        Aabb held = batch.CustomAabb;
        if (!held.Encloses(needed))
        {
            // Slack, so a prop in motion does not re-pair the batch on every frame.
            Refii.Core.Engine_InstanceUpdates.Note(Refii.Core.Engine_InstanceUpdates.Source.PropBounds);
            batch.CustomAabb = held.Merge(needed.Grow(4f));
            Engine_PropShadow.CoverBounds(batch);
        }
    }

    /// <summary>
    /// Blocks with this many placements or fewer stay as individual MeshInstance3D nodes instead of
    /// being partitioned into 32m cell MultiMeshInstance3D batches. Set to 1 so any model with 2 or
    /// more instances is partitioned by spatial locality cells and batched.
    /// </summary>
    public const int SelectableInstanceLimit = 1;

    public static readonly string[] SupplementalGdbPaths =
    {
        "globals/globals.gdb",
        "speechaction/speechaction.gdb",
        "interactivecutscenes/interactivecutscenes.gdb",
        "entity/entity.gdb",
        "environmentthemes/environmentthemes.gdb",
    };

    public readonly record struct StaticShadowPropBlock(
        string ModelPath,
        string ShadowModelPath,
        PropModelClass ModelClass,
        bool Foliage,
        IReadOnlyList<Transform3D> Instances,
        IReadOnlyList<uint> InstanceHashes,
        IReadOnlyList<byte> InstanceCasting);

    /// <summary>
    /// Thread-safe snapshot of already-parsed static prop blocks, placed lights, light-bearing fixture
    /// hashes/models, and decoded playable heightfields captured during <see cref="Build(LevelEntry,Func{string,byte[]?},Refii.Lighting.LightProbeField?,Refii.Lighting.LightingFrame?,Refii.Lighting.LightmapContainer?,Refii.Entities.EntityInspectData?,IReadOnlyList{GdbView}?,bool,out StaticLightingBakeSnapshot?,out PropBuildStats)"/>
    /// so during-load GPU shadow and AO baking never has to re-parse GDBs, GMDs, or heightfields from scratch.
    /// </summary>
    public sealed class StaticLightingBakeSnapshot
    {
        /// <summary>Resolved virtual path of the level's primary GDB.</summary>
        public string GdbPath { get; init; } = string.Empty;

        /// <summary>Non-foliage static prop blocks and their world transforms/casting flags.</summary>
        public List<StaticShadowPropBlock> PropBlocks { get; init; } = new();

        /// <summary>Placement record hashes that host placed lights (excluded from self-shadowing).</summary>
        public HashSet<uint> LightHosts { get; init; } = new();

        /// <summary>Model virtual paths of light-hosting fixtures.</summary>
        public HashSet<string> LightHostModels { get; init; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Resolved placed lights spawned for the scenario.</summary>
        public List<Refii.Lighting.Engine_LevelLights.ResolvedLightInstance> ResolvedLights { get; init; } = new();

        /// <summary>Decoded playable terrain heightfields for ground/contact AO and BVH assembly.</summary>
        public List<GhfHeights> TerrainHeights { get; init; } = new();
    }

    public static Node3D? Build(
        LevelEntry level, Func<string, byte[]?> read, out PropBuildStats stats) =>
        Build(level, read, null, null, null, null, out stats);

    public static Node3D? Build(
        LevelEntry level,
        Func<string, byte[]?> read,
        Refii.Lighting.LightProbeField? probes,
        Refii.Lighting.LightingFrame? lighting,
        out PropBuildStats stats) =>
        Build(level, read, probes, lighting, null, null, out stats);

    public static Node3D? Build(
        LevelEntry level,
        Func<string, byte[]?> read,
        Refii.Lighting.LightProbeField? probes,
        Refii.Lighting.LightingFrame? lighting,
        Refii.Lighting.LightmapContainer? bakes,
        Refii.Entities.EntityInspectData? inspect,
        out PropBuildStats stats) =>
        Build(level, read, probes, lighting, bakes, inspect, null, out stats);

    public static Node3D? Build(
        LevelEntry level,
        Func<string, byte[]?> read,
        Refii.Lighting.LightProbeField? probes,
        Refii.Lighting.LightingFrame? lighting,
        Refii.Lighting.LightmapContainer? bakes,
        Refii.Entities.EntityInspectData? inspect,
        IReadOnlyList<GdbView>? preloadedSupplemental,
        out PropBuildStats stats) =>
        Build(level, read, probes, lighting, bakes, inspect, preloadedSupplemental, captureLightingBakeSnapshot: false, out _, out stats);

    /// <summary>Record hashes, parallel to <see cref="LayerKeysMeta"/>.</summary>
    public const string LayerRecordsMeta = "layer_records";

    /// <summary>The layer each record sits in — FNV-1 of the layer `name` attribute.</summary>
    public const string LayerKeysMeta = "layer_keys";

    /// <summary>
    /// The layer keys whose `load` is `AlwaysOn`, as a set.
    ///
    /// Held separately because it is a property of the LAYER, and there are 81 of them against
    /// Ravenscar's 5749 entities. Nothing may ever hide an entity in one of these: the guest's
    /// `AlwaysOn` branch at 0x823664D0 spawns without consulting either runtime list.
    /// </summary>
    public const string AlwaysOnLayersMeta = "layer_alwayson";

    /// <summary>Record hashes skipped from static mesh emission because <c>MaxDrawDistance &lt;= 0</c>.</summary>
    public const string ZeroDrawDistanceRecordsMeta = "zero_draw_distance_records";

    /// <summary>Record hashes skipped from static mesh emission due to duplicate same-layer transforms.</summary>
    public const string DuplicateTransformRecordsMeta = "duplicate_transform_records";

    /// <summary>Guest-space (X, Y, Z) triples parallel to <see cref="DuplicateTransformRecordsMeta"/>.</summary>
    public const string DuplicateTransformPositionsMeta = "duplicate_transform_positions";

    public static string NormalisePath(string path) =>
        path.Replace('\\', '/').ToLowerInvariant();

    public static bool IsUniqueEntityShellModel(string modelPath)
    {
        string p = NormalisePath(modelPath);
        if (!p.Contains("/buildings/", StringComparison.Ordinal) &&
            !p.Contains("/structures/", StringComparison.Ordinal))
        {
            return false;
        }

        return p.Contains("/exterior.mdl", StringComparison.Ordinal) ||
               p.Contains("/interior.mdl", StringComparison.Ordinal) ||
               Refii.Core.Engine_TitleGame.Active.Props.IsUniqueShellModel(p);
    }

    public static bool HasWorldishPosition(GdbPlacement p)
    {
        if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z))
        {
            return false;
        }

        if (p.X < -2048f || p.X > 2048f || p.Y < -2048f || p.Y > 2048f ||
            p.Z < -512f || p.Z > 1024f)
        {
            return false;
        }

        const float pi = 3.14159265358979323846f;
        bool looksLikeRotation =
            MathF.Abs(p.X) < 10f &&
            ((MathF.Abs(p.Y) < 0.02f && MathF.Abs(p.Z) < 0.02f) ||
             (MathF.Abs(p.Y + pi) < 0.02f && MathF.Abs(p.Z + pi) < 0.02f));

        return !looksLikeRotation;
    }

    /// <summary>Prop/foliage instances refused as not finite. Run total.</summary>
    public static int NonFiniteInstances;

    /// <summary>
    /// Guest space to the level scene's INTERNAL space — the half of the conversion that
    /// lives on the placement. <c>Engine_LevelScene</c> gives the level root
    /// <c>Scale = (-1, 1, 1)</c>, and the two compose to a determinant +1 rotation; see
    /// <c>GameWorld.ToGodot</c>, which carries the net map because the camera is a sibling
    /// of the region rather than a child.
    /// </summary>
    private static Vector3 GuestToGodot(Vector3 guest) => new(guest.X, guest.Z, guest.Y);

    public static List<GdbView> LoadSupplementalViews(Func<string, byte[]?> read)
    {
        if (Refii.Gdb.Engine_GameGdb.MatchesActiveResolver(read))
        {
            return Refii.Gdb.Engine_GameGdb.GetSupplementalViews();
        }

        var views = new List<GdbView>();
        foreach (string path in SupplementalGdbPaths)
        {
            byte[]? bytes = read(path) ?? read("data/" + path);
            if (bytes is not null && GdbView.TryParseShared(bytes, out GdbView view, out _))
            {
                views.Add(view);
            }
        }

        return views;
    }

    public static Transform3D BuildTransform(GdbPlacement placement) =>
        GdbTransformMath.BuildTransform(placement);

    public static Basis RotationBasis(float rx, float ry, float rz, float scale) =>
        GdbTransformMath.RotationBasis(rx, ry, rz, scale);

    public static Basis YawBasis(float yaw, float scale) =>
        GdbTransformMath.YawBasis(yaw, scale);

    public static Basis YawScaleBasis(float s, float c, float sx, float sy, float sz) =>
        GdbTransformMath.YawScaleBasis(s, c, sx, sy, sz);

    public static string CompanionPath(string modelPath)
    {
        string path = modelPath.Replace('\\', '/');

        if (path.EndsWith("/exterior.mdl", StringComparison.OrdinalIgnoreCase))
        {
            return string.Concat(path.AsSpan(0, path.Length - 13), "/interior.mdl");
        }

        if (path.EndsWith("/interior.mdl", StringComparison.OrdinalIgnoreCase))
        {
            return string.Concat(path.AsSpan(0, path.Length - 13), "/exterior.mdl");
        }

        return string.Empty;
    }

    public static bool IsCharacterModel(string modelPath)
    {
        string path = modelPath.Replace('\\', '/').ToLowerInvariant();
        return path.StartsWith("art/characters/", StringComparison.Ordinal) ||
               path.Contains("/art/characters/", StringComparison.Ordinal) ||
               path.Contains("/characters/heros/", StringComparison.Ordinal) ||
               path.StartsWith("art/creatures/", StringComparison.Ordinal) ||
               path.Contains("/art/creatures/", StringComparison.Ordinal);
    }

    private static void LogLine(string message)
    {
        if (Refii.Core.Engine_AppRoot.IsTestHost)
        {
            return;
        }

        GD.Print(message);
    }

    private static string GetEnv(string name) =>
        Refii.Core.Engine_AppRoot.IsTestHost
            ? System.Environment.GetEnvironmentVariable(name) ?? string.Empty
            : OS.GetEnvironment(name);

    public static string CompactText(string value)
    {
        var text = new System.Text.StringBuilder(value.Length);
        foreach (char c in value)
        {
            if (char.IsLetterOrDigit(c))
            {
                text.Append(char.ToLowerInvariant(c));
            }
        }

        return text.ToString();
    }

    public static string LeafOf(string path)
    {
        int slash = path.LastIndexOfAny(new[] { '/', '\\' });
        return slash < 0 ? path : path[(slash + 1)..];
    }

    public static string NameOf(string path)
    {
        string leaf = LeafOf(path);
        int dot = leaf.LastIndexOf('.');
        string name = dot <= 0 ? leaf : leaf[..dot];

        if (!name.Equals("exterior", StringComparison.OrdinalIgnoreCase) &&
            !name.Equals("interior", StringComparison.OrdinalIgnoreCase))
        {
            return name;
        }

        string normalised = path.Replace('\\', '/');
        int leafSlash = normalised.LastIndexOf('/');
        if (leafSlash <= 0)
        {
            return name;
        }

        string parent = normalised[..leafSlash];
        int parentSlash = parent.LastIndexOf('/');
        string folder = parentSlash < 0 ? parent : parent[(parentSlash + 1)..];

        return folder.Length == 0 ? name : $"{folder} {name}";
    }

    private static string RecordKey(GdbPlacement placement, string modelPath) =>
        $"{modelPath.ToLowerInvariant()}|{placement.Hash:x}|{placement.ParentHash:x}|" +
        $"{placement.EntityName}|{Quantise(placement.X)},{Quantise(placement.Y)}," +
        $"{Quantise(placement.Z)}";

    private static string TransformKey(Transform3D transform, string modelPath)
    {
        Basis basis = transform.Basis;
        Vector3 origin = transform.Origin;

        return $"{modelPath.ToLowerInvariant()}|" +
               $"{Quantise(origin.X)}|{Quantise(origin.Y)}|{Quantise(origin.Z)}|" +
               $"{Quantise(basis.X.X)}|{Quantise(basis.X.Y)}|{Quantise(basis.X.Z)}|" +
               $"{Quantise(basis.Y.X)}|{Quantise(basis.Y.Y)}|{Quantise(basis.Y.Z)}|" +
               $"{Quantise(basis.Z.X)}|{Quantise(basis.Z.Y)}|{Quantise(basis.Z.Z)}";
    }

    private static long Quantise(float value) =>
        float.IsFinite(value) ? (long)MathF.Round(value * 100f) : 0L;

    // The per-single meta names as StringNames made once: a `const string` passed to SetMeta is
    // a new native StringName (a lookup in the global table under its lock) on every call. Made
    // on first use, not in the static initialiser: the tests touch this type with no engine.
    private static StringName? _modelPathMetaName, _recordMetaName, _bakeKeyMetaName;

    private static StringName ModelPathMetaName =>
        _modelPathMetaName ??= Engine_PropStreamer.ModelPathMeta;

    private static StringName RecordMetaName => _recordMetaName ??= Engine_PropStreamer.RecordMeta;

    private static StringName BakeKeyMetaName =>
        _bakeKeyMetaName ??= Refii.Lighting.Engine_LevelBakedLighting.BakeKeyMeta;

    private static string UniqueName(Node parent, string name)
    {
        if (parent.GetNodeOrNull(name) is null)
        {
            return name;
        }

        for (int i = 2; ; i++)
        {
            string candidate = $"{name} ({i})";
            if (parent.GetNodeOrNull(candidate) is null)
            {
                return candidate;
            }
        }
    }

}
