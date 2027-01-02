using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Godot;
using Refii.Lighting;

namespace Refii.Level;

public static class Engine_LevelMesh
{
    /// <summary>
    /// Cells per side of a terrain chunk: 64 cells = 32 m. Godot culls per instance, so as one
    /// mesh the whole heightfield is drawn by every pass whose frustum touches its box — the
    /// pre-pass, the opaque pass, each sun cascade and each mirror; as chunks each pass draws
    /// the chunks it sees. The chunks share the grid's border vertices and the one splat material.
    /// </summary>
    public const int ChunkCells = 64;

    public static ArrayMesh ToArrayMesh(TerrainMesh terrain, string surfaceName, bool recordOccluder = true)
    {
        int count = terrain.VertexCount;
        var vertexIds = new int[count];
        for (int v = 0; v < count; v++)
        {
            vertexIds[v] = v;
        }

        var mesh = new ArrayMesh();
        AddSurface(mesh, terrain, vertexIds, terrain.Indices, surfaceName, recordOccluder);
        return mesh;
    }

    /// <summary>
    /// The grid as <see cref="ChunkCells"/>-cell chunks, row-major, each a mesh of its own with
    /// the surface named after the chunk. A grid smaller than one chunk is one chunk.
    /// </summary>
    public static List<ArrayMesh> ToChunkMeshes(TerrainMesh terrain, string name)
    {
        int w = terrain.Width;
        int h = terrain.Height;
        if (w < 2 || h < 2)
        {
            return new List<ArrayMesh>();
        }

        int columns = Math.Max(1, (w - 1 + ChunkCells - 1) / ChunkCells);
        int rows = Math.Max(1, (h - 1 + ChunkCells - 1) / ChunkCells);

        // SIDE BY SIDE: generating a chunk's levels is most of this, and it was the longest serial
        // stretch of the terrain task. A chunk touches only its own mesh; the list keeps grid order.
        // Headless (the tests) runs on the dummy renderer, whose mesh storage is not thread-safe.
        var meshes = new ArrayMesh[rows * columns];
        var options = new System.Threading.Tasks.ParallelOptions
        {
            MaxDegreeOfParallelism = DisplayServer.GetName() == "headless"
                ? 1
                : Math.Max(1, System.Environment.ProcessorCount - 2),
        };
        System.Threading.Tasks.Parallel.For(0, meshes.Length, options, at =>
        {
            int cy = at / columns;
            int cx = at % columns;
            int y0 = cy * ChunkCells;
            int y1 = Math.Min(h - 1, y0 + ChunkCells);
            int x0 = cx * ChunkCells;
            int x1 = Math.Min(w - 1, x0 + ChunkCells);
            int chunkW = x1 - x0 + 1;
            int chunkH = y1 - y0 + 1;
            var vertexIds = new int[chunkW * chunkH];
            int n = 0;
            for (int y = y0; y <= y1; y++)
            {
                for (int x = x0; x <= x1; x++)
                {
                    vertexIds[n++] = (y * w) + x;
                }
            }

            var indices = new int[(chunkW - 1) * (chunkH - 1) * 6];
            int k = 0;
            for (int y = 0; y < chunkH - 1; y++)
            {
                for (int x = 0; x < chunkW - 1; x++)
                {
                    // The grid's winding (Engine_GhfTerrain.BuildMesh): clockwise from above
                    // under the region's mirrored root.
                    int i00 = (y * chunkW) + x;
                    int i10 = i00 + 1;
                    int i01 = i00 + chunkW;
                    int i11 = i01 + 1;
                    indices[k++] = i00;
                    indices[k++] = i01;
                    indices[k++] = i10;
                    indices[k++] = i10;
                    indices[k++] = i01;
                    indices[k++] = i11;
                }
            }

            var mesh = new ArrayMesh();
            AddSurface(mesh, terrain, vertexIds, indices, $"{name}[{cx},{cy}]");
            meshes[at] = mesh;
        });

        return new List<ArrayMesh>(meshes);
    }

    /// <summary>
    /// One surface from the grid vertices <paramref name="vertexIds"/> name, indexed by
    /// <paramref name="indices"/> into that list.
    /// </summary>
    private static void AddSurface(
        ArrayMesh mesh, TerrainMesh terrain, int[] vertexIds, int[] indices, string surfaceName, bool recordOccluder = true)
    {
        int count = vertexIds.Length;
        var vertices = new Vector3[count];
        var normals = new Vector3[count];
        var uvs = new Vector2[count];
        var tangents = new float[count * 4];

        // THE TANGENT FRAME, WITHOUT WHICH THE NORMAL MAPS DO NOTHING. The splat shader writes
        // NORMAL_MAP, and Godot applies that through TANGENT and BINORMAL — with no tangent
        // array the frame degenerates and the perturbed normal collapses back to the geometric
        // one, so every layer normal map was decoded, blended and then thrown away before
        // light() ran. The frame is analytic because the projection is: u runs along local +X
        // and v along local -Z (terrain_splat's ground_uv), so the tangent is +X everywhere,
        // and w = +1 makes Godot's `cross(NORMAL, TANGENT) * w` come out -Z to match v.
        //
        // THE GUEST'S OWN FRAME (landscape VS, blob 0173): T = Gram-Schmidt(+X), B = T x n =
        // guest -Y, and its ground V negated (v = -worldY). Our local Z is guest Y, so this is
        // that frame exactly; v and B disagreeing is the broken combination.
        for (int n = 0; n < count; n++)
        {
            int v = vertexIds[n];
            vertices[n] = new Vector3(
                terrain.Positions[(v * 3) + 0],
                terrain.Positions[(v * 3) + 1],
                terrain.Positions[(v * 3) + 2]);

            var normal = new Vector3(
                terrain.Normals[(v * 3) + 0],
                terrain.Normals[(v * 3) + 1],
                terrain.Normals[(v * 3) + 2]);
            normals[n] = normal;
            uvs[n] = new Vector2(terrain.Uvs[(v * 2) + 0], terrain.Uvs[(v * 2) + 1]);

            // GRAM-SCHMIDT PER VERTEX, exactly the guest's own construction (blob 0173 builds
            // T = Gram-Schmidt(+X) against the vertex normal). A constant (1, 0, 0) is NOT
            // orthogonal to a sloped normal, and Godot's compressed vertex format encodes the
            // normal+tangent PAIR on the assumption that it is — a non-orthogonal tangent
            // corrupts the shared encoding, which surfaced as garbage view-space normals on
            // every mirrored terrain instance (the level root's Scale(-1,1,1)) and killed the
            // ground's NdotL for every light in the game.
            Vector3 tangent = new Vector3(1f, 0f, 0f) - (normal * normal.X);
            tangent = tangent.LengthSquared() > 1e-8f ? tangent.Normalized() : new Vector3(1f, 0f, 0f);
            tangents[(n * 4) + 0] = tangent.X;
            tangents[(n * 4) + 1] = tangent.Y;
            tangents[(n * 4) + 2] = tangent.Z;
            tangents[(n * 4) + 3] = 1f;
        }

        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = vertices;
        arrays[(int)Mesh.ArrayType.Normal] = normals;
        arrays[(int)Mesh.ArrayType.Tangent] = tangents;
        arrays[(int)Mesh.ArrayType.TexUV] = uvs;
        arrays[(int)Mesh.ArrayType.Index] = indices;
        // Generated levels (`terrain_lod`) and the lite splat's steepest normal: Engine_TerrainLod.
        Godot.Collections.Dictionary? lods = Engine_TerrainLod.For(mesh, arrays, vertices, normals, indices);
        Refii.Core.Engine_ArrayMeshes.AddSurface(mesh, Mesh.PrimitiveType.Triangles, arrays, null, lods);
        mesh.SurfaceSetName(mesh.GetSurfaceCount() - 1, surfaceName);
        // The level table alone (a few floats), so the lodcensus sees the ground's levels.
        Refii.Models.Engine_MdlSurfaceArrays.RecordLevels(mesh, mesh.GetSurfaceCount() - 1, lods);
    }

    /// <summary>Terrain surfaces given generated levels since start-up (Engine_TerrainLod).</summary>
    public static int SurfacesWithLods => Engine_TerrainLod.SurfacesWithLods;
}

/// <summary>Builds detached region presentation nodes from the game's stated landscape and scenario assets.</summary>
public static partial class Engine_LevelScene
{

	private static readonly ConditionalWeakTable<Node3D, Refii.Gdb.GdbView> LevelGdbViews = new();

	/// <summary>Returns the parsed level <see cref="Refii.Gdb.GdbView"/> attached to a built region root, if any.</summary>
	public static bool TryGetLevelGdbView(Node3D? region, out Refii.Gdb.GdbView? view)
	{
		if (region is not null && LevelGdbViews.TryGetValue(region, out Refii.Gdb.GdbView? found))
		{
			view = found;
			return true;
		}

		view = null;
		return false;
	}

	/// <summary>Meta on every level root: the world it belongs to.</summary>
	public const string WorldMeta = "refii_level_world";

	/// <summary>Meta on every level root: its level path.</summary>
	public const string PathMeta = "refii_level_path";

    public const string TerrainNodeName = "Terrain";

    public const string AdjacentNodeName = "AdjacentTerrain";

    /// <summary>The chunk instances of the region's terrain, in grid order; empty without one.</summary>
    public static List<MeshInstance3D> TerrainChunksOf(Node region)
    {
        var chunks = new List<MeshInstance3D>();
        if (region.GetNodeOrNull<Node3D>(TerrainNodeName) is not { } container)
        {
            return chunks;
        }

        foreach (Node child in container.GetChildren())
        {
            if (child is MeshInstance3D { Mesh: not null } chunk)
            {
                chunks.Add(chunk);
            }
        }

        return chunks;
    }

    public const string WaterNodeName = "Water";

    /// <summary>The water node's path held once; a string makes a finalizable NodePath per lookup.</summary>
    public static readonly NodePath WaterNodePath = WaterNodeName;

    /// <summary>Allows testing the Editor-specific build pipeline in headless CLI runs.</summary>
    public static bool ForceEditorMode { get; set; }

    public static bool TryBuild(
        LevelEntry level, Func<string, byte[]?>? source, out string scenePath, out string error) =>
        TryBuild(level, source, null, out scenePath, out error);

    /// <summary>
    /// Builds a level and SAVES it as a scene — the editor's path.
    ///
    /// Saving is an editor capability, not a game one: <c>res://</c> is read-only inside an
    /// exported pack, so this only works while running from the project. The GAME calls
    /// <see cref="Build"/> and mounts the node directly, which is the same construction and one
    /// less round trip through the disk.
    /// </summary>
    public static bool TryBuild(
        LevelEntry level,
        Func<string, byte[]?>? source,
        Func<string, string?>? findByName,
        out string scenePath,
        out string error)
    {
        scenePath = level.ScenePath;

        Refii.Models.Engine_MdlMaterial.WarmShaders();
        Refii.Entities.Engine_ShadowProxy.WarmShader();
        Engine_TerrainSplatMaterial.WarmShaders();

        if (!EnsureDirectory(level, out error))
        {
            return false;
        }

        if (Build(level, source, findByName, out error) is not { } root)
        {
            return false;
        }

        var clock = System.Diagnostics.Stopwatch.StartNew();

        var packed = new PackedScene();
        Error packedResult = packed.Pack(root);
        if (packedResult != Error.Ok)
        {
            root.QueueFree();
            error = $"could not pack scene: {packedResult}";
            return false;
        }

        long packMs = clock.ElapsedMilliseconds;
        clock.Restart();

        Error saved = ResourceSaver.Save(packed, level.ScenePath);
        root.QueueFree();

        if (saved != Error.Ok)
        {
            error = $"could not save scene to {level.ScenePath}: {saved}";
            return false;
        }

        long size = 0;
        string globalized = ProjectSettings.GlobalizePath(level.ScenePath);
        if (System.IO.File.Exists(globalized))
        {
            size = new System.IO.FileInfo(globalized).Length;
        }

        GD.Print(
            $"[level-save] {level}: pack {packMs} ms, save {clock.ElapsedMilliseconds} ms, " +
            $"{size / (1024.0 * 1024.0):0.0} MB at {level.ScenePath}");

        return true;
    }

    /// <summary>The scenario's own heightfield: the discovered one when the .list names it, else its first .ghf.</summary>
    private static string StatedHeightfield(
        LevelEntry level, ScenarioManifest manifest, Func<string, byte[]?> read, string discovered)
    {
        if (manifest.Ghf.Count == 0 ||
            manifest.Ghf.Exists(line => Engine_LevelManifest.VirtualPath(line).Equals(
                discovered, StringComparison.OrdinalIgnoreCase)) ||
            !Engine_LevelManifest.TryResolvePath(manifest.Ghf[0], read, out string stated))
        {
            return discovered;
        }

        GD.Print(
            $"[level] {level}: manifest states heightfield {stated}" +
            (discovered.Length != 0 ? $" (discovery had {discovered})" : string.Empty));
        return stated;
    }

    /// <summary>
    /// The end of a build, built or not: the read cache's counters logged, and the decoded splat
    /// sources dropped.
    /// </summary>
    /// <remarks>
    /// The splat sources are RGBA arrays of the enhanced palette textures, 4-16 MB each and all on
    /// the large object heap, shared so the landscapes of one build decode each texture once.
    /// Nothing after the build reads them: the ground's texture arrays are uploaded, and the
    /// next build is a region change, which drops them anyway (`Engine_LevelCaches`). Kept, they
    /// held up to their 384 MB budget for as long as the player stayed in the region.
    /// </remarks>
    private static void Finished(LevelEntry level, LevelReads? reads, string outcome)
    {
        if (reads is not null)
        {
            GD.Print($"[level-reads] {level}: {outcome} {reads.Complete()}");
        }

        Engine_TerrainSplatMaterial.ClearSharedCache();
    }

    /// <summary>
    /// Resolves a terrain bake once within one binding call, including an unsuccessful decode.
    /// </summary>
    /// <param name="textures">Build-local references shared by that build's material borrowers.</param>
    /// <param name="key">The complete 64-bit lightmap ID stated by the heightfield.</param>
    /// <param name="blob">The selected container's original texture data.</param>
    /// <param name="decode">The ordinary texture decoder, or a native-free test substitute.</param>
    /// <returns>The shared result, or null when decoding failed.</returns>
    /// <remarks>
    /// The cache never disposes its results: materials can keep using a texture after this
    /// dictionary leaves scope. It is deliberately not global or part of the container, so
    /// subsequent region builds and changed asset overlays resolve their own texture data.
    /// </remarks>
    internal static T? GetTerrainLightmapTexture<T>(
        Dictionary<ulong, T?> textures, ulong key, byte[] blob, Func<byte[], T?> decode)
        where T : class
    {
        if (!textures.TryGetValue(key, out T? texture))
        {
            texture = decode(blob);
            textures.Add(key, texture);
        }

        return texture;
    }

    /// <summary>
    /// Whether a type-4 record's asset path and one of ours name the same file.
    /// </summary>
    /// <remarks>
    /// The .engine_level writes Windows paths — <c>worlds\albion\...\x.ehf</c> — while ours are
    /// the VFS's forward-slashed ones, and either may carry a directory prefix the other does
    /// not. Comparing the file name alone is enough to be unambiguous inside one level and is
    /// the only part both spellings agree on.
    /// </remarks>
    private static bool SameAsset(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0)
        {
            return false;
        }

        return string.Equals(LeafName(a), LeafName(b), StringComparison.OrdinalIgnoreCase);
    }

    private static string LeafName(string path)
    {
        int cut = path.LastIndexOfAny(new[] { '/', '\\' });
        return cut < 0 ? path : path[(cut + 1)..];
    }

    /// <summary>The landscape's pre-baked colour pages as one albedo.</summary>
    private static Material? LoadPageMaterial(string ehfPath)
    {
        string albedoPath = Engine_BnkTerrainAlbedoLoader.PathPrefix + ehfPath;
        var albedo = ResourceLoader.Load<Texture2D>(albedoPath, "Texture2D");
        if (albedo is null)
        {
            return null;
        }

        return new StandardMaterial3D
        {
            AlbedoTexture = albedo,
            Metallic = 0f,
            Roughness = 0.9f,

            // No built-in highlight: a placed light's specular scalar is its light-table slot
            // (Engine_LightTable), not a strength.
            SpecularMode = BaseMaterial3D.SpecularModeEnum.Disabled,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
        };
    }

    /// <summary>Warms scenario assets and reports bounded aggregate cache work without per-file traffic logs.</summary>
    /// <param name="level">The region named in the summary.</param>
    /// <param name="manifest">The guest's scenario preload buckets.</param>
    /// <param name="reads">The build-scoped reader and its platform retention policy.</param>
    private static void Preload(LevelEntry level, ScenarioManifest manifest, LevelReads reads)
    {
        var wanted = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void Add(string path)
        {
            if (path.Length != 0 && seen.Add(path))
            {
                wanted.Add(path);
            }
        }

        void AddBucket(List<string> bucket)
        {
            foreach (string line in bucket)
            {
                Add(Engine_LevelManifest.VirtualPath(line));
            }
        }

        AddBucket(manifest.Gdb);
        AddBucket(manifest.EngineTheme);
        AddBucket(manifest.Ghf);
        AddBucket(manifest.AudioMaps);
        AddBucket(manifest.Hdb);
        AddBucket(manifest.Genv);
        AddBucket(manifest.EngineLevel);
        AddBucket(manifest.AiConfig);
        AddBucket(manifest.Save);
        AddBucket(manifest.HavokScenario);
        AddBucket(manifest.Unrecognized);

        if (manifest.Gdb.Count != 0)
        {
            string stem = Engine_LevelManifest.VirtualPath(manifest.Gdb[0]);
            foreach (string extension in new[] { ".lmp", ".gdb", ".save", ".engine_level" })
            {
                Add(Engine_LevelGdb.SiblingWithExtension(stem, extension));
            }
        }

        foreach (string candidate in Engine_LevelVfsConfig.CandidatePaths(level))
        {
            Add(candidate);
        }

        var clock = System.Diagnostics.Stopwatch.StartNew();
        (int fetched, List<string> missing) = reads.Prefetch(wanted);

        string summary =
            $"[level-preload] {level}: {fetched}/{wanted.Count} manifest file(s) in " +
            $"{clock.ElapsedMilliseconds} ms";

        if (missing.Count != 0)
        {
            missing.Sort(StringComparer.Ordinal);
            var shown = new List<string>();
            for (int i = 0; i < missing.Count && shown.Count < 8; i++)
            {
                shown.Add(LeafName(missing[i]));
            }

            summary += $" — {missing.Count} unresolved: {string.Join(", ", shown)}" +
                       (missing.Count > shown.Count ? ", ..." : string.Empty);
        }

        GD.Print(summary + $"; cache snapshot: {reads.Snapshot()}");
    }

    private static void ReadGameOrderResources(
        LevelEntry level, ScenarioManifest manifest, Func<string, byte[]?> source)
    {
        var order = new (string Label, List<string> Bucket)[]
        {
            (".ghf  (terrain grid)", manifest.Ghf),
            ("audio map layer", manifest.AudioMaps),
            (".hdb  (height database)", manifest.Hdb),
            (".genv (env grid)", manifest.Genv),
        };

        foreach ((string label, List<string> bucket) in order)
        {
            foreach (string line in bucket)
            {
                string path = Engine_LevelManifest.VirtualPath(line);
                byte[]? bytes = source(path);
                GD.Print(bytes is not null
                    ? $"[level] {label} loaded ({bytes.Length} bytes)  {path}"
                    : $"[level] {label} load FAILED: {path}");
            }
        }
    }

    private static void SetOwnerRecursive(Node node, Node root)
    {
        node.Owner = root;
        foreach (Node child in node.GetChildren())
        {
            SetOwnerRecursive(child, root);
        }
    }

    private static void AttachWaterContainer(Node3D root, Node3D? container)
    {
        if (container is null)
        {
            return;
        }

        root.AddChild(container);
        container.Owner = root;
        foreach (Node child in container.GetChildren())
        {
            child.Owner = root;
        }
    }

    /// <summary>Whether the level's vista draws an open ocean horizon: the title's rule; none without one.</summary>
    public static bool AllowsVistaOcean(LevelEntry level) =>
        Refii.Core.Engine_TitleGame.Active.AllowsVistaOcean(level) ?? false;

    /// <summary>Whether the level's shorelines receive breaking coastal beach surf (defaults to <see cref="AllowsVistaOcean"/> when unset).</summary>
    public static bool AllowsCoastalSurf(LevelEntry level) =>
        Refii.Core.Engine_TitleGame.Active.AllowsCoastalSurf(level) ?? AllowsVistaOcean(level);

    private static Engine_LandscapeGround GroundOf(List<(StatedLandscape Landscape, GhfHeights? Grid)> grids)
    {
        var ground = new Engine_LandscapeGround();
        foreach ((_, GhfHeights? grid) in grids)
        {
            if (grid is not null)
            {
                ground.Add(grid);
            }
        }

        return ground;
    }

    public const string VistaOceanNodeName = "VistaOcean";

    public const string VistaWaterBodyMeta = "water_vista_body";

    public const string VistaOceanBaseHeightMeta = "vista_ocean_base_height";

    /// <summary>Half the ocean's side: extends past Camera.Far so elevated horizon views never uncover sky.</summary>
    private const float VistaOceanHalfExtent = 8000f;

    /// <summary>
    /// The ocean draws before every water body: neither writes depth, and by distance alone the sheet
    /// would cover the lakes that lie above it.
    /// </summary>
    private const int VistaOceanRenderPriority = -3;

    /// <summary>
    /// Computes the node-local Y offset for <c>VistaOcean</c> (whose mesh vertices are baked at
    /// <c>baseHeight - 0.1</c>) from <see cref="WaterThemeParam.OceanWaterHeightOffset"/> and
    /// Fable 3's elevation-based anti-z-fight drop (<c>sub_821A9F30</c>:
    /// <c>clamp(-|oceanY - camY| / 30, -3.0, -0.1)</c>).
    /// </summary>
    public static float ComputeVistaOceanLocalY(float baseHeight, float heightOffset, float? cameraWorldY)
    {
        float offset = float.IsFinite(heightOffset) ? heightOffset : 0f;
        if (!float.IsFinite(baseHeight) || cameraWorldY is not { } camY || !float.IsFinite(camY))
        {
            return offset;
        }

        float oceanWorldY = baseHeight + offset;
        float drop = Math.Clamp(-MathF.Abs(oceanWorldY - camY) / 30f, -3.0f, -0.1f);
        // Mesh vertices already sit at (baseHeight - 0.1f), so convert drop to delta from -0.1f.
        return offset + (drop + 0.1f);
    }

    /// <summary>The theme's DisableVistaWater: the ocean shows only while it reads exactly 0, with
    /// <see cref="WaterThemeParam.OceanWaterHeightOffset"/> and elevation anti-z-fight drop applied.</summary>
    public static void ApplyVistaOceanGate(Node3D water, WaterTheme theme, Camera3D? camera = null)
    {
        if (water.GetNodeOrNull<MeshInstance3D>(VistaOceanNodeName) is { } ocean)
        {
            // Classic follows the guest's live block (param 102, `sub_821D5068` theme+1648).
            float disabled = Refii.Models.Engine_ClassicMaterial.Active && Refii.Models.Engine_ClassicTheme.Live
                ? Refii.Models.Engine_ClassicTheme.Param(102)
                : theme[WaterThemeParam.DisableVistaWater];
            bool visible = disabled == 0f;
            if (ocean.Visible != visible)
            {
                ocean.Visible = visible;
            }

            float heightOffset = theme[WaterThemeParam.OceanWaterHeightOffset];
            float baseHeight = float.NaN;
            if (ocean.HasMeta(VistaOceanBaseHeightMeta))
            {
                baseHeight = ocean.GetMeta(VistaOceanBaseHeightMeta).AsSingle();
            }
            else if (ocean.Mesh is { } mesh)
            {
                baseHeight = mesh.GetAabb().Position.Y + 0.1f;
            }

            float? camWorldY = null;
            if (camera is not null && GodotObject.IsInstanceValid(camera) && camera.IsInsideTree())
            {
                float waterOriginY = water.IsInsideTree() ? water.GlobalPosition.Y : 0f;
                camWorldY = camera.GlobalPosition.Y - waterOriginY;
            }

            float targetY = ComputeVistaOceanLocalY(baseHeight, heightOffset, camWorldY);
            if (float.IsFinite(targetY) && MathF.Abs(ocean.Position.Y - targetY) > 1e-3f)
            {
                Vector3 pos = ocean.Position;
                ocean.Position = new Vector3(pos.X, targetY, pos.Z);
            }
        }
    }

    /// <summary>The level's .mist volumes as baked at load; Engine_ModernMist hides them while the guest states its own.</summary>
    public static Node3D? BakedMist { get; private set; }

    private static string ReplaceExtension(string path, string extension)
    {
        int dot = path.LastIndexOf('.');
        return dot < 0 ? path + extension : path[..dot] + extension;
    }

    private sealed record StatedLandscape(string Ehf, string Ghf);

    private sealed record BuiltLandscape(
        StatedLandscape Landscape, string Name, bool Grid, List<ArrayMesh> Chunks, Material? Material,
        bool Paged = false);

    private static string StemOf(string path)
    {
        int cut = path.LastIndexOfAny(new[] { '/', '\\' });
        string leaf = cut < 0 ? path : path[(cut + 1)..];
        int dot = leaf.LastIndexOf('.');
        return dot < 0 ? leaf : leaf[..dot];
    }

    private static bool EnsureDirectory(LevelEntry level, out string error)
    {
        error = string.Empty;

        string scene = level.ScenePath;
        string directory = scene[..scene.LastIndexOf('/')];

        Error made = DirAccess.MakeDirRecursiveAbsolute(directory);
        if (made is Error.Ok or Error.AlreadyExists)
        {
            return true;
        }

        error = $"could not create {directory}: {made}";
        return false;
    }

}
