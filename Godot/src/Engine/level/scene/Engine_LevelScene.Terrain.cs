using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Godot;
using Refii.Lighting;

namespace Refii.Level;

public static partial class Engine_LevelScene
{

    /// <summary>
    /// Builds a level and hands back the live node. THE CALLER OWNS IT.
    ///
    /// This is the whole construction — terrain, water, props, entities, lighting, sky, weather
    /// — and it is the one implementation the editor and the game share. The editor packs and
    /// saves what comes back; the game adds it to the tree.
    ///
    /// THE GAME USED TO GO THROUGH THE DISK: build, `ResourceSaver.Save` to `res://levels/...`,
    /// then `ResourceLoader.Load` and instantiate. That only ever worked because we run from
    /// the editor — `res://` is inside a read-only pack in an exported build, so the save fails
    /// and the game gets no world. Nothing about streaming a region needs a `.tscn` to exist;
    /// the banks are read in place and the props page in over frames either way.
    ///
    /// Children still get their <c>Owner</c> set, because that is what makes them survive the
    /// editor's pack and it costs the game nothing.
    /// </summary>
    /// <summary>
    /// The level's painted day-set grid, or null when it paints nothing. The grid is the
    /// heightfield's sibling with the .genv extension (the market: bwsmainheightfield_id_….genv
    /// beside ….ghf), spans the heightfield from its origin, and the guest loads every .genv the
    /// manifest lists — a region has one per heightfield that carries paint.
    /// </summary>
    private static Refii.Lighting.Engine_PaintedDaySets? LoadPaintedDaySets(
        LevelEntry level, StatedWorld stated, Func<string, byte[]?> source, IReadOnlyList<byte[]> gdbs)
    {
        var painted = new Refii.Lighting.Engine_PaintedDaySets();
        var sets = new Dictionary<uint, int>();
        foreach (StatedLandscape landscape in stated.Landscapes)
        {
            if (landscape.Ghf.Length == 0)
            {
                continue;
            }

            string genvPath = Engine_LevelGdb.SiblingWithExtension(landscape.Ghf, ".genv");
            if (source(genvPath) is not { } bytes)
            {
                continue;
            }

            if (!Refii.Lighting.Engine_PaintedDaySets.TryParse(
                    bytes, out Refii.Lighting.Engine_PaintedDaySets.Grid grid, out string error))
            {
                GD.Print($"[painted] {level.Name}: {genvPath}: {error}");
                continue;
            }

            int before = painted.PaintedCells;
            painted.Add(grid);
            foreach (uint cell in grid.Cells)
            {
                if (cell != Refii.Lighting.Engine_PaintedDaySets.None)
                {
                    sets[cell] = sets.TryGetValue(cell, out int n) ? n + 1 : 1;
                }
            }

            GD.Print($"[painted] {level.Name}: {genvPath}: {grid.Width}x{grid.Height} cells at {grid.Cell} m from " +
                $"({grid.OriginX:0.#}, {grid.OriginZ:0.#}), {painted.PaintedCells - before} painted");
        }

        if (painted.PaintedCells == 0)
        {
            return null;
        }

        Engine_LightingTheme.ReadPaintedBlendTimes(gdbs, out painted.BlendInSeconds, out painted.BlendOutSeconds);
        if (Engine.IsEditorHint())
        {
            painted.SeedDominantLayer();
        }
        var parts = new List<string>();
        foreach ((uint hash, int count) in sets)
        {
            parts.Add($"0x{hash:X8}x{count}");
        }

        GD.Print($"[painted] {level.Name}: {painted.PaintedCells} painted: {string.Join(" ", parts)}; " +
            $"blend in/out {painted.BlendInSeconds:0.#}/{painted.BlendOutSeconds:0.#} s");
        return painted;
    }

    /// <summary>
    /// What a level's stated landscapes and water come to, without building it: per landscape
    /// whether its grid decodes and what material it takes (and so whether it is drawn); per
    /// water file how many bodies are entirely under the ground; the ocean's height and how much
    /// of the mapped ground lies below it. One line per finding.
    /// </summary>
    /// <summary>The .ehf of every stated landscape with no stated grid — the vistas.</summary>
    public static List<string> VistaEhfPaths(LevelEntry level, Func<string, byte[]?> source)
    {
        var paths = new List<string>();
        if (Engine_LevelManifest.TryResolve(level, source, out ScenarioManifest manifest, out _, out _))
        {
            string heightfield = StatedHeightfield(level, manifest, source, level.HeightfieldPath);
            foreach (StatedLandscape landscape in ReadStatedWorld(level, manifest, source, heightfield).Landscapes)
            {
                if (landscape.Ghf.Length == 0 && landscape.Ehf.Length != 0)
                {
                    paths.Add(landscape.Ehf);
                }
            }
        }

        return paths;
    }

    /// <summary>
    /// Gives the terrain the bake its own heightfield names, and says so for any it does not.
    /// </summary>
    /// <remarks>
    /// The heightfields are matched by PATH because that is what the type-4 record carries — a
    /// backslashed asset path and the eight bytes of its lightmap id. A level that ships bakes
    /// for heightfields we do not draw is a normal state, not an error: the sea vista is merged
    /// into one distant mesh with no splat material of its own, so its bake has nowhere to go
    /// yet. That is reported rather than dropped in silence, which is how the wrong bake went
    /// unnoticed on the ground in the first place.
    /// </remarks>
    /// <summary>
    /// A Fable 3 heightfield bake, composed (<see cref="Engine_LevelBakedLighting.ComposeFable3Bake"/>)
    /// at one texel per cell. The title spans the bake across the whole heightfield whatever its
    /// size — g_LandscapeLightmapUVFactor = 0.99609375 / ((samples - 1) * spacing), sub_82CAF990 —
    /// and the splat samples one texel per cell, so resampled to (samples - 1) per axis the shared
    /// mapping lands where the title's does, short of the factor's 1/256 inset.
    /// </summary>
    private static ImageTexture? ComposeFable3TerrainBake(string ehfPath, TerrainLightmap bake, Func<string, byte[]?> source)
    {
        byte[]? ehf = source(ehfPath) ?? source("data/" + ehfPath);
        if (ehf is null || Refii.Core.Engine_GameGzip.MaybeGunzip(ehf) is not { } plain ||
            !Engine_EhfHeights.TryReadSize(plain, out int samplesX, out int samplesY) ||
            samplesX < 2 || samplesY < 2)
        {
            return null;
        }

        return Engine_LevelBakedLighting.ComposeFable3Bake(bake.IntensityBlob, bake.Blob, samplesX - 1, samplesY - 1)
            is { } composed ? Refii.Textures.Engine_TextureUpload.CreateTexture(composed) : null;
    }

    internal static bool TryRecordMissingLightmapKey(HashSet<ulong> seen, ulong key) => seen.Add(key);

    private static void BindTerrainLightmaps(
        LevelEntry level,
        List<(string Path, MeshInstance3D Node)> surfaces,
        LightmapContainer lightmaps,
        string gdbPath,
        Func<string, byte[]?> source)
    {
        string enginePath = Engine_LevelGdb.EngineLevelPath(level, source, gdbPath);
        byte[]? bytes = source(enginePath) ?? source("data/" + enginePath);
        if (bytes is null)
        {
            GD.Print($"[baked] {level}: no .engine_level at {enginePath}, terrain unlit");
            return;
        }

        EngineLevelFile engineLevel = Engine_EngineLevelFile.Parse(bytes);
        var bound = new HashSet<ulong>();
        // A heightfield can contribute several surfaces with the same bake. Keep one upload
        // per stated ID for this build; the bound materials retain their own native references.
        // Failed decodes are remembered too, and a later build gets a fresh cache for changed assets.
        var textures = new Dictionary<ulong, ImageTexture?>();
        var reported = new HashSet<ulong>();
        var missingLightmapKeys = new HashSet<ulong>();

        foreach ((string surfacePath, MeshInstance3D node) in surfaces)
        {
            // The splat override, or — for a page-built vista — every surface's own page material.
            var targets = new List<ShaderMaterial>();
            if (node.MaterialOverride is ShaderMaterial overridden)
            {
                targets.Add(overridden);
            }
            else if (node.Mesh is { } surfacesMesh)
            {
                for (int i = 0; i < surfacesMesh.GetSurfaceCount(); i++)
                {
                    if (surfacesMesh.SurfaceGetMaterial(i) is ShaderMaterial own)
                    {
                        targets.Add(own);
                    }
                }
            }

            if (targets.Count == 0)
            {
                GD.Print(
                    $"[baked] {level}: {surfacePath} carries " +
                    (node.MaterialOverride is null ? "no material" : node.MaterialOverride.GetClass()) +
                    ", not the splat — its bake has nowhere to go");
                continue;
            }

            ShaderMaterial splat = targets[0];

            foreach (EngineLevelHeightfield heightfield in engineLevel.Heightfields)
            {
                if (!SameAsset(heightfield.Path, surfacePath))
                {
                    continue;
                }

                if (!Engine_LevelBakedLighting.TryGetTerrainLightmap(
                        lightmaps, heightfield.LightmapKey, out TerrainLightmap bake))
                {
                    if (TryRecordMissingLightmapKey(missingLightmapKeys, heightfield.LightmapKey))
                    {
                        GD.Print(
                            $"[baked] {level}: heightfield states lightmap " +
                            $"0x{heightfield.LightmapKey:X16} but the .lmp has no such entry");
                    }
                    break;
                }

                // One texture per key for the build (GetTerrainLightmapTexture): Fable 3's shared-key
                // table composes its page from the bake, Fable 2's decodes the blob.
                ImageTexture? texture = lightmaps.SharedKeyTable
                    ? GetTerrainLightmapTexture(textures, heightfield.LightmapKey, bake.Blob,
                        _ => ComposeFable3TerrainBake(heightfield.Path, bake, source))
                    : GetTerrainLightmapTexture(
                        textures, heightfield.LightmapKey, bake.Blob, Engine_LevelBakedLighting.DecodeTexture);
                if (texture is null)
                {
                    GD.Print($"[baked] {level}: lightmap 0x{heightfield.LightmapKey:X16} did not decode");
                    break;
                }

                foreach (ShaderMaterial target in targets)
                {
                    target.SetShaderParameter("lightmap", texture);
                    target.SetShaderParameter("has_lightmap", true);
                }
                // A classic vista page takes the background's lightmapped variant, the bake on
                // sampler 3 (`sub_822AA878`) at (position - origin) * (1 / (W s), 1 / (H s)).
                if (node.MaterialOverride is null && node.Mesh is { } vistaMesh)
                {
                    for (int i = 0; i < vistaMesh.GetSurfaceCount(); i++)
                    {
                        if (vistaMesh.SurfaceGetMaterial(i) is ShaderMaterial page &&
                            page.HasMeta(Engine_ClassicVista.VistaMeta) && page.HasMeta(Engine_ClassicVista.GridMeta))
                        {
                            Vector3 grid = page.GetMeta(Engine_ClassicVista.GridMeta).AsVector3();
                            if (Engine_ClassicVista.Lightmapped(page, texture, new Vector2(grid.X, grid.Y),
                                    new Vector2(1f / (texture.GetWidth() * grid.Z), 1f / (texture.GetHeight() * grid.Z))) is { } litPage)
                            {
                                vistaMesh.SurfaceSetMaterial(i, litPage);
                            }
                        }
                    }
                }
                // The title's patches take the lightmapped (AMB1) pair with the map on sampler 3,
                // for EVERY layer: each layer pass carries its weighted share of the ambient,
                // which on the title's terrain is the bake.
                if (node.MaterialOverride is null && node.Mesh is { } patchMesh)
                {
                    for (int i = 0; i < patchMesh.GetSurfaceCount(); i++)
                    {
                        if (patchMesh.SurfaceGetMaterial(i) is not ShaderMaterial own ||
                            !own.HasMeta(Refii.Models.Engine_ClassicMaterial.ClassicMeta))
                        {
                            continue;
                        }
                        ShaderMaterial? head = null, tail = null;
                        for (Material? pass = own; pass is ShaderMaterial layer; pass = layer.NextPass)
                        {
                            ShaderMaterial lit = Refii.Models.Engine_ClassicMaterial.WithAmbient(layer, 1, texture, wait: true) ?? layer;
                            if (ReferenceEquals(lit, layer))
                            {
                                lit = Refii.Models.Engine_MaterialCopy.Shallow(layer);
                            }
                            // g_LandscapeLightmapUVFactor (VS c14), per landscape (`sub_82A8EA50`):
                            // (1 / (W * s), 1 / (H * s), 1, 1), the bake's texel size over the
                            // heightfield's metres per cell.
                            float cell = layer.HasMeta(Engine_ClassicTerrain.CellSizeMeta)
                                ? layer.GetMeta(Engine_ClassicTerrain.CellSizeMeta).AsSingle()
                                : Engine_GhfTerrain.CellSize;
                            lit.SetShaderParameter("vs_g_LandscapeLightmapUVFactor", new Vector4(
                                1f / (texture.GetWidth() * cell), 1f / (texture.GetHeight() * cell), 1f, 1f));
                            lit.NextPass = null;
                            if (head is null)
                            {
                                head = lit;
                            }
                            else
                            {
                                tail!.NextPass = lit;
                            }
                            tail = lit;
                        }
                        if (head is not null)
                        {
                            patchMesh.SurfaceSetMaterial(i, head);
                        }
                    }
                }

                bound.Add(heightfield.LightmapKey);

                // One texel per CELL is what makes the plain normalised heightfield coordinate
                // the right UV, so say it out loud when it is not — a bake built for a
                // different lattice is a real failure mode and it looks like bad lighting
                // rather than like a mismatch.
                bool cellAligned = lightmaps.SharedKeyTable ||
                    (texture.GetWidth() == bake.SamplesX - 1 &&
                     texture.GetHeight() == bake.SamplesY - 1);

                if (!reported.Add(heightfield.LightmapKey))
                {
                    break;
                }
                GD.Print(
                    $"[baked] {level}: terrain lightmap 0x{heightfield.LightmapKey:X16} " +
                    $"({texture.GetWidth()}x{texture.GetHeight()} over " +
                    $"{bake.SamplesX}x{bake.SamplesY} samples" +
                    (cellAligned ? "" : ", NOT CELL-ALIGNED") +
                    $") applied from {heightfield.Path}");
                break;
            }
        }

        foreach (EngineLevelHeightfield heightfield in engineLevel.Heightfields)
        {
            if (!bound.Contains(heightfield.LightmapKey) &&
                lightmaps.TerrainLightmapBlobs.ContainsKey(heightfield.LightmapKey))
            {
                GD.Print(
                    $"[baked] {level}: lightmap 0x{heightfield.LightmapKey:X16} for " +
                    $"{heightfield.Path} is shipped but nothing draws that heightfield");
            }
        }
    }

    /// <summary>
    /// A landscape's material: its splat, else its pre-baked colour pages. A VISTA takes the pages
    /// first. The guest draws a patch past 64 m through the background path (`sub_82236508`), which
    /// samples those pages, not the material palette — and a vista is always that far, so its
    /// palette is an editor default nobody sees (`art\editor\invalid_texture.tex` on a market
    /// vista, painted magenta wherever no layer covers).
    /// </summary>
    private static Material? LoadTerrainMaterial(
        string ehfPath,
        Func<string, byte[]?>? source = null,
        Func<string, string?>? findByName = null,
        bool vista = false)
    {
        if (vista && LoadPageMaterial(ehfPath) is { } pages)
        {
            return pages;
        }

        if (source?.Invoke(ehfPath) is { } ehfBytes &&
            Engine_TerrainSplatMaterial.TryBuild(
                ehfBytes,
                p => source(p),
                findByName is null ? null : n => findByName(n),
                out ShaderMaterial builtSplat,
                out _))
        {
            builtSplat.ResourceName = ehfPath[(ehfPath.LastIndexOf('/') + 1)..];
            return builtSplat;
        }

        string materialPath =
            Engine_BnkTerrainMaterialLoader.PathPrefix + ehfPath +
            Engine_BnkTerrainMaterialLoader.PathSuffix;

        var splat = ResourceLoader.Load<ShaderMaterial>(materialPath, "ShaderMaterial");
        if (splat is not null)
        {
            return splat;
        }

        if (LoadPageMaterial(ehfPath) is { } fallbackPage)
        {
            return fallbackPage;
        }

        if (GD.Load<Shader>(Engine_TerrainSplatMaterial.ShaderPath) is { } shader)
        {
            return new ShaderMaterial { Shader = shader };
        }

        return new StandardMaterial3D
        {
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            Roughness = 0.9f,
            Metallic = 0f,
            SpecularMode = BaseMaterial3D.SpecularModeEnum.Disabled,
        };
    }

    /// <summary>What the scenario's .engine_level states, as VFS paths.</summary>
    private sealed class StatedWorld
    {
        /// <summary>The scenario's own heightfield first.</summary>
        public List<StatedLandscape> Landscapes { get; } = new();

        public List<string> Water { get; } = new();

        public List<string> Mist { get; } = new();

        /// <summary>The .ghf of the landscape whose stem a sibling file shares, or empty.</summary>
        public string GridFor(string sibling)
        {
            string stem = StemOf(sibling);
            foreach (StatedLandscape landscape in Landscapes)
            {
                if (landscape.Ghf.Length != 0 &&
                    StemOf(landscape.Ghf).Equals(stem, StringComparison.OrdinalIgnoreCase))
                {
                    return landscape.Ghf;
                }
            }

            return string.Empty;
        }
    }

    /// <summary>
    /// The landscapes, water and mist the .engine_level the scenario .list names states.
    /// </summary>
    /// <remarks>
    /// `sub_82ABAEF0` walks the file's records: type 4 (0x82abb1ec) is a landscape .ehf by full
    /// path, made a landscape entity for every record alike; type 5 (0x82abb358) a .water,
    /// type 32 (0x82abb384) a .mist. Each scenario's file names its own scenario folder, so the
    /// paths are taken literally — matching vista files by leaf name across every .engine_level
    /// in the banks drew Bowerstone's chapter-3 vistas in the default scenario. A landscape's
    /// grid is the .ghf of the same stem the scenario .list names (Level_LoadHeightfieldGhfEntry
    /// 0x8250ECE0 loads every one listed). Without a stated .engine_level this falls back to the
    /// discovered heightfield and its siblings.
    /// </remarks>
    private static StatedWorld ReadStatedWorld(
        LevelEntry level, ScenarioManifest? manifest, Func<string, byte[]?>? read, string heightfieldPath)
    {
        var world = new StatedWorld();
        EngineLevelFile? engineLevel = null;
        if (manifest is not null && read is not null)
        {
            foreach (string line in manifest.EngineLevel)
            {
                if (Engine_LevelManifest.TryResolvePath(line, read, out string path) &&
                    read(path) is { } bytes &&
                    Engine_EngineLevelFile.Parse(bytes) is { Heightfields.Count: > 0 } parsed)
                {
                    engineLevel = parsed;
                    break;
                }
            }
        }

        if (engineLevel is null || manifest is null || read is null)
        {
            world.Landscapes.Add(new StatedLandscape(level.MainEhfPath, heightfieldPath));
            foreach (string adjacent in level.AdjacentEhfPaths)
            {
                world.Landscapes.Add(new StatedLandscape(adjacent, string.Empty));
            }

            foreach ((string extension, List<string> into) in
                     new[] { (".water", world.Water), (".mist", world.Mist) })
            {
                foreach (string owner in new[] { level.MainEhfPath, heightfieldPath })
                {
                    string candidate = owner.Length != 0 ? ReplaceExtension(owner, extension) : string.Empty;
                    if (candidate.Length != 0 && (read is null || read(candidate) is not null))
                    {
                        into.Add(candidate);
                        break;
                    }
                }
            }

            return world;
        }

        var grids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in manifest.Ghf)
        {
            if (Engine_LevelManifest.TryResolvePath(line, read, out string ghf))
            {
                grids[StemOf(ghf)] = ghf;
            }
        }

        if (heightfieldPath.Length != 0)
        {
            grids.TryAdd(StemOf(heightfieldPath), heightfieldPath);
        }

        bool mainStated = false;
        foreach (EngineLevelHeightfield heightfield in engineLevel.Heightfields)
        {
            string ehf = Engine_LevelManifest.VirtualPath(heightfield.Path);
            string ghf = grids.TryGetValue(StemOf(ehf), out string? stated) ? stated : string.Empty;
            var landscape = new StatedLandscape(ehf, ghf);
            if (!mainStated && ghf.Length != 0 &&
                ghf.Equals(heightfieldPath, StringComparison.OrdinalIgnoreCase))
            {
                world.Landscapes.Insert(0, landscape);
                mainStated = true;
            }
            else
            {
                world.Landscapes.Add(landscape);
            }
        }

        if (!mainStated && heightfieldPath.Length != 0)
        {
            world.Landscapes.Insert(0, new StatedLandscape(level.MainEhfPath, heightfieldPath));
        }

        foreach (string water in engineLevel.WaterPaths)
        {
            world.Water.Add(Engine_LevelManifest.VirtualPath(water));
        }

        foreach (string mist in engineLevel.MistPaths)
        {
            world.Mist.Add(Engine_LevelManifest.VirtualPath(mist));
        }

        int gridCount = world.Landscapes.FindAll(l => l.Ghf.Length != 0).Count;
        GD.Print(
            $"[level] {level}: .engine_level states {world.Landscapes.Count} landscape(s) " +
            $"({gridCount} with a stated grid), {world.Water.Count} water, {world.Mist.Count} mist");
        return world;
    }

    /// <summary>
    /// A landscape with no stated grid, from the .ehf's own patches: one mesh per file, so it
    /// takes its own splat material and its own type-4 bake.
    /// </summary>
    private static TerrainMesh? BuildPatches(LevelEntry level, string ehfPath, Func<string, byte[]?> source)
    {
        if (source(ehfPath) is not { } bytes)
        {
            GD.Print($"[level] {level}: landscape {ehfPath} is not in any bank");
            return null;
        }

        if (!Engine_EhfPatches.TryBuild(bytes, out List<EhfVistaPatch> patches, out string why))
        {
            GD.Print($"[level] {level}: landscape {ehfPath} skipped ({why})");
            return null;
        }

        var meshes = new List<TerrainMesh>();
        foreach (EhfVistaPatch patch in patches)
        {
            if (patch.Mesh.TriangleCount != 0)
            {
                meshes.Add(patch.Mesh);
            }
        }

        // The PATCHES of one heightfield do fuse — they share its material and its bake.
        return meshes.Count != 0 ? Concatenate(meshes) : null;
    }

    private static TerrainMesh Concatenate(List<TerrainMesh> meshes)
    {
        int vertices = 0;
        int indices = 0;
        foreach (TerrainMesh mesh in meshes)
        {
            vertices += mesh.VertexCount;
            indices += mesh.Indices.Length;
        }

        var positions = new float[vertices * 3];
        var normals = new float[vertices * 3];
        var uvs = new float[vertices * 2];
        var merged = new int[indices];

        int vertexBase = 0;
        int indexCursor = 0;
        float lowest = float.PositiveInfinity;
        float highest = float.NegativeInfinity;

        foreach (TerrainMesh mesh in meshes)
        {
            int count = mesh.VertexCount;
            Array.Copy(mesh.Positions, 0, positions, vertexBase * 3, count * 3);
            Array.Copy(mesh.Normals, 0, normals, vertexBase * 3, count * 3);
            Array.Copy(mesh.Uvs, 0, uvs, vertexBase * 2, count * 2);

            foreach (int index in mesh.Indices)
            {
                merged[indexCursor++] = index + vertexBase;
            }

            vertexBase += count;
            lowest = MathF.Min(lowest, mesh.MinHeight);
            highest = MathF.Max(highest, mesh.MaxHeight);
        }

        return new TerrainMesh
        {
            Width = 0,
            Height = 0,
            Positions = positions,
            Normals = normals,
            Uvs = uvs,
            Indices = merged,
            MinHeight = float.IsFinite(lowest) ? lowest : 0f,
            MaxHeight = float.IsFinite(highest) ? highest : 0f,
        };
    }

}
