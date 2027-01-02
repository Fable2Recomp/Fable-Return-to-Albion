using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Godot;
using Refii.Lighting;

namespace Refii.Level;

public static partial class Engine_LevelScene
{

    public static List<string> Audit(LevelEntry level, Func<string, byte[]?> source)
    {
        var lines = new List<string>();
        Engine_LevelVfsConfig.Apply(level, source);
        if (!Engine_LevelManifest.TryResolve(level, source, out ScenarioManifest manifest, out _, out string scenario))
        {
            lines.Add($"{level}: no scenario .list");
            return lines;
        }

        if (level.Scenario.Length == 0)
        {
            level.Scenario = scenario;
        }

        string heightfield = StatedHeightfield(level, manifest, source, level.HeightfieldPath);
        StatedWorld stated = ReadStatedWorld(level, manifest, source, heightfield);
        List<(StatedLandscape Landscape, GhfHeights? Grid)> grids = DecodeGrids(stated, source);
        Engine_LandscapeGround ground = GroundOf(grids);

        // Each landscape's bake, decoded as the binder decodes it, summarised by its mean colour.
        var bakes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        Engine_LevelGdb.TryRead(level, p => source(p), out string gdbPath);
        Engine_LevelBakedLighting.TryLoad(gdbPath, p => source(p), out LightmapContainer? lightmaps, out _);
        string enginePath = Engine_LevelGdb.EngineLevelPath(level, source, gdbPath);
        if (lightmaps is not null && (source(enginePath) ?? source("data/" + enginePath)) is { } engineBytes)
        {
            foreach (EngineLevelHeightfield record in Engine_EngineLevelFile.Parse(engineBytes).Heightfields)
            {
                string bake = "no bake";
                if (Engine_LevelBakedLighting.TryGetTerrainLightmap(lightmaps, record.LightmapKey, out TerrainLightmap lm))
                {
                    ImageTexture? texture = Engine_LevelBakedLighting.DecodeTexture(lm.Blob);
                    if (texture?.GetImage() is { } image)
                    {
                        if (image.IsCompressed())
                        {
                            image.Decompress();
                        }

                        double r = 0, g = 0, b = 0;
                        int n = 0;
                        for (int y = 0; y < image.GetHeight(); y += 2)
                        {
                            for (int x = 0; x < image.GetWidth(); x += 2)
                            {
                                Color c = image.GetPixel(x, y);
                                r += c.R; g += c.G; b += c.B; n++;
                            }
                        }

                        bake = $"bake {image.GetWidth()}x{image.GetHeight()} {image.GetFormat()} mean " +
                            $"({r / n:0.00},{g / n:0.00},{b / n:0.00})";
                    }
                    else
                    {
                        bake = "bake DID NOT DECODE";
                    }
                }

                bakes[StemOf(record.Path)] = bake;
            }
        }

        foreach ((StatedLandscape landscape, GhfHeights? grid) in grids)
        {
            bool isGrid = landscape.Ghf.Length != 0;
            Material? material = landscape.Ehf.Length != 0 && isGrid ? LoadTerrainMaterial(landscape.Ehf, source, null) : null;
            Engine_EhfPages.Built? pagedBuild = null;
            bool pagedOk = !isGrid && grid is not null && landscape.Ehf.Length != 0 &&
                source(landscape.Ehf) is { } pageBytes &&
                Engine_EhfPages.TryBuild(pageBytes, grid, out pagedBuild, out _);
            if (!isGrid && !pagedOk && landscape.Ehf.Length != 0)
            {
                material = LoadTerrainMaterial(landscape.Ehf, source, null, vista: true);
            }

            bool drawn = grid is not null && (isGrid || pagedOk || material is not null);
            string what = isGrid ? "grid" : "vista";
            string size = grid is null ? "NO HEIGHTS" :
                $"{grid.Width}x{grid.Height}@{grid.Spacing} at ({grid.OriginX:0.#},{grid.OriginZ:0.#})..(" +
                $"{grid.OriginX + ((grid.Width - 1) * grid.Spacing):0.#},{grid.OriginZ + ((grid.Height - 1) * grid.Spacing):0.#}) " +
                $"h {grid.MinHeight:0.#}..{grid.MaxHeight:0.#}";
            string palette = string.Empty;
            if (!isGrid && landscape.Ehf.Length != 0 && source(landscape.Ehf) is { } ehfBytes &&
                Engine_EhfBody.TryParse(ehfBytes, out EhfParsedBody body, out _))
            {
                palette = " palette[" + string.Join(", ", body.Lods.ConvertAll(l => System.IO.Path.GetFileName(l.BaseDiffuse))) +
                    $"] pages {body.BackgroundPatches.Count} patch(es)";
            }

            lines.Add($"{level}: {(drawn ? "ok     " : "MISSING")} {what} {StemOf(landscape.Ehf.Length != 0 ? landscape.Ehf : landscape.Ghf)}{palette} " +
                $"{size} {(pagedOk ? $"COLOUR PAGES on {pagedBuild!.Chunks}/{pagedBuild.GridChunks} chunks" : material is null ? "NO MATERIAL" : material.GetClass())} " +
                (bakes.TryGetValue(StemOf(landscape.Ehf), out string? bakeText) ? bakeText : "no record"));
        }

        foreach (string line in manifest.Ghf)
        {
            if (Engine_LevelManifest.TryResolvePath(line, source, out string ghf) &&
                !stated.Landscapes.Exists(l => l.Ghf.Equals(ghf, StringComparison.OrdinalIgnoreCase)))
            {
                // The .list loads every .ghf (gameplay ground); only type-4 records draw, so the
                // guest draws none of these either — another scenario's landscape.
                lines.Add($"{level}: note   .list grid {ghf} is ground only (no .engine_level landscape draws it)");
            }
        }

        float oceanHeight = float.PositiveInfinity;
        foreach (string waterPath in stated.Water)
        {
            if (source(waterPath) is not { Length: > 8 } bytes ||
                !Engine_WaterFile.TryParse(bytes, out WaterScene scene, out _) || scene.Bodies.Count == 0)
            {
                continue;
            }

            int under = 0;
            float lowest = float.PositiveInfinity;
            foreach (WaterBody body in scene.Bodies)
            {
                lowest = MathF.Min(lowest, body.BaseHeight);
                if (ground.GridCount != 0 && ground.OpenCells(body, true, out _) == 0)
                {
                    under++;
                }
            }

            if (!float.IsFinite(oceanHeight))
            {
                oceanHeight = lowest - 0.1f;
            }

            lines.Add($"{level}: water {StemOf(waterPath)}: {scene.Bodies.Count} body(s), {under} entirely under the ground");
        }

        if (float.IsFinite(oceanHeight))
        {
            if (!AllowsVistaOcean(level))
            {
                lines.Add($"{level}: inland level ({level.LevelPath}) — vista ocean not applicable");
            }
            else
            {
                // The theme's switch across the day: the ocean draws only where it reads exactly 0.
                List<byte[]> gdbs = Engine_SkyEnvironment.BuildGdbChain(level, p => source(p));
                var gate = new List<string>();
                foreach (float tod in new[] { 0.0f, 0.25f, 0.5f, 0.75f })
                {
                    gate.Add(gdbs.Count != 0 &&
                        Engine_ThemeTimeline.TryExtractWaterBlended(gdbs, tod, out WaterTheme water)
                        ? (water.Stated[WaterThemeParam.DisableVistaWater]
                            ? water[WaterThemeParam.DisableVistaWater].ToString("0.##")
                            : "unstated")
                        : "no theme");
                }

                lines.Add($"{level}: ocean DisableVistaWater at 0/6/12/18h: {string.Join(" ", gate)}");

                int samples = 0;
                int above = 0;
                foreach ((_, GhfHeights? grid) in grids)
                {
                    if (grid is null)
                    {
                        continue;
                    }

                    foreach (float h in grid.Values)
                    {
                        samples++;
                        if (h < oceanHeight)
                        {
                            above++;
                        }
                    }
                }

                lines.Add($"{level}: ocean at {oceanHeight:0.###}: above the ground on " +
                    $"{(samples == 0 ? 0 : 100.0 * above / samples):0.#}% of mapped samples");
            }
        }

        return lines;
    }

    /// <summary>Constructs one detached region, using a build-scoped decoded-asset cache when banks are available.</summary>
    /// <param name="level">The resolved region and scenario to present.</param>
    /// <param name="source">The committed asset reader, or null for imported editor resources.</param>
    /// <param name="findByName">An optional mounted-path resolver for environment textures.</param>
    /// <param name="error">The reason a required landscape could not be built.</param>
    /// <param name="includeStaticEntities">True to build static entity creatures for editor/viewer tools; runtime skips them.</param>
    /// <returns>The detached region, or null when its required terrain is unavailable.</returns>
    public static Node3D? Build(
        LevelEntry level,
        Func<string, byte[]?>? source,
        Func<string, string?>? findByName,
        out string error,
        bool includeStaticEntities = true)
    {
        error = string.Empty;

        // PER-PHASE TIMING. It is what settled where the cost actually was: 14312 ms total,
        // of which terrain 9357 and props 3634 — so the answer was never "split the small
        // phases across frames", it was to get the whole thing off the main thread.
        //
        // THE GAME NOW CALLS THIS FROM A WORKER (see `GameWorld.StartBuild`); the editor still
        // calls it inline. Nothing here may touch Godot's scene tree: every node this builds is
        // detached until the caller mounts it, and `AddChild`/`Owner` on a detached subtree are
        // plain object writes rather than tree operations. Keep it that way — a `GetTree()`,
        // an autoload lookup or a `MakeCurrent` added here would fault only in the game, only
        // sometimes, and would look like a level-data bug.
        //
        // The phase numbers are still worth keeping. They are now CPU time on the worker rather
        // than stall time on the main loop, which is a different quantity with the same units.
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var phases = new List<(string Name, long Ms)>();
        long phaseStart = 0;
        void Mark(string name)
        {
            long now = clock.ElapsedMilliseconds;
            phases.Add((name, now - phaseStart));
            phaseStart = now;
        }

        bool useGameGdbCache = source is not null && Refii.Gdb.Engine_GameGdb.MatchesActiveResolver(source);
        IReadOnlyList<Refii.Gdb.GdbView>? cachedSupplemental = useGameGdbCache
            ? Refii.Gdb.Engine_GameGdb.GetSupplementalViews()
            : null;

        LevelReads? reads = null;
        if (source is not null)
        {
            reads = new LevelReads(source);
            source = reads.Read;
            Refii.Animations.Engine_AnimCatalog.Prewarm();
        }

        string heightfieldPath = level.HeightfieldPath;
        ScenarioManifest? gameManifest = null;
        if (source is not null)
        {
            Engine_LevelVfsConfig.Apply(level, source);

            if (Engine_LevelManifest.TryResolve(
                    level, source, out ScenarioManifest manifest, out string manifestPath,
                    out string scenarioUsed))
            {
                gameManifest = manifest;
                if (level.Scenario.Length == 0)
                {
                    level.Scenario = scenarioUsed;
                }
                else if (!string.Equals(scenarioUsed, level.Scenario, StringComparison.OrdinalIgnoreCase))
                {
                    GD.Print(
                        $"[manifest] {level}: requested scenario '{level.Scenario}' manifest missing; " +
                        $"fell back to '{scenarioUsed}' ({manifestPath})");
                }

                GD.Print(
                    $"[level] LoadLevel world={level.World} level={level.Name} " +
                    $"scenario={scenarioUsed} " +
                    $"id=0x{Engine_LevelManifest.LevelId(level.Name):X8} — " +
                    $"{manifestPath}: {manifest.Describe()}");
            }
            else
            {
                GD.Print($"[level] {level}: no scenario .list, using discovered heightfield");
            }
        }

        Mark("manifest");

        if (gameManifest is not null && reads is not null)
        {
            Preload(level, gameManifest, reads);
            Mark("preload");

            heightfieldPath = StatedHeightfield(level, gameManifest, reads.Read, heightfieldPath);

            ReadGameOrderResources(level, gameManifest, reads.Read);
            Mark("game-order");
        }

        if (heightfieldPath.Length == 0)
        {
            Finished(level, reads, "build-failed");
            error = "level has no heightfield";
            return null;
        }

        string meshPath = Engine_BnkTerrainLoader.PathPrefix + heightfieldPath;
        StatedWorld stated = ReadStatedWorld(level, gameManifest, source, heightfieldPath);
        Mark("engine-level");

        Func<string, byte[]?>? terrainRead = source;
        var interactionGround = new Engine_LandscapeGround();
        bool mainGridUnreadable = false;
        var decodedGhfCache = new System.Collections.Concurrent.ConcurrentDictionary<string, (GhfHeights? Grid, string Error, bool HasBytes)>(StringComparer.OrdinalIgnoreCase);
        var decodedEhfCache = new System.Collections.Concurrent.ConcurrentDictionary<string, (GhfHeights? Grid, string Error)>(StringComparer.OrdinalIgnoreCase);

        bool TryDecodeCachedGhf(string path, out GhfHeights heights, out string ghfError, out bool hasBytes)
        {
            var entry = decodedGhfCache.GetOrAdd(path, p =>
            {
                if (terrainRead is null)
                {
                    return (null, "no reader", false);
                }
                byte[]? bytes = terrainRead(p);
                if (bytes is null)
                {
                    return (null, "not in any bank", false);
                }
                return Engine_GhfTerrain.TryDecode(bytes, out GhfHeights g, out string err)
                    ? (g, string.Empty, true)
                    : (null, err, true);
            });
            hasBytes = entry.HasBytes;
            ghfError = entry.Error;
            if (entry.Grid is { } grid)
            {
                heights = grid;
                return true;
            }
            heights = default!;
            return false;
        }

        bool TryDecodeCachedEhf(string path, byte[] ehfBytes, out GhfHeights heights, out string ehfError)
        {
            var entry = decodedEhfCache.GetOrAdd(path, _ =>
                Engine_EhfHeights.TryDecode(ehfBytes, out GhfHeights e, out string err)
                    ? (e, string.Empty)
                    : (null, err));
            ehfError = entry.Error;
            if (entry.Grid is { } grid)
            {
                heights = grid;
                return true;
            }
            heights = default!;
            return false;
        }

        long terrainDoneAt = 0;
        List<BuiltLandscape> TerrainWork()
        {
            // Every landscape the .engine_level states is built: the guest gives each type-4
            // record its own landscape entity (sub_82B36478, vtable off_82005870) through one
            // path with no main/vista branch. One whose .ghf the scenario .list names is the
            // full grid the `game://` loader builds, cut into chunks (Engine_LevelMesh.ChunkCells);
            // one without a .ghf is built from the .ehf's own patches.
            var built = new List<BuiltLandscape>();
            int vistas = 0;
            int splatsLeft = stated.Landscapes.FindAll(l => l.Ehf.Length != 0 && l.Ghf.Length != 0).Count;
            foreach (StatedLandscape landscape in stated.Landscapes)
            {
                bool main = built.Count == 0;

                // A vista's material is its fallback only; the colour pages come first.
                Material? material = landscape.Ehf.Length != 0 && landscape.Ghf.Length != 0
                    ? LoadTerrainMaterial(landscape.Ehf, source, findByName)
                    : null;
                if (landscape.Ehf.Length != 0 && landscape.Ghf.Length != 0 && --splatsLeft == 0)
                {
                    Engine_TerrainSplatMaterial.LastSplatBuilt();
                }

                if (landscape.Ghf.Length != 0)
                {
                    var chunks = new List<ArrayMesh>();
                    string name = main ? TerrainNodeName : $"{TerrainNodeName}_{StemOf(landscape.Ghf)}_";
                    if (TryDecodeCachedGhf(landscape.Ghf, out GhfHeights heights, out string ghfError, out bool hasGhfBytes))
                    {
                        interactionGround.Add(heights);
                        // Under the classic renderer the main landscape is the title's own
                        // patches on its own shaders, each patch's layers as its materials.
                        string classicError = "no .ehf";
                        List<ArrayMesh>? patches = null;
                        if (Refii.Models.Engine_ClassicMaterial.Active && landscape.Ehf.Length != 0 &&
                            terrainRead is not null && terrainRead(landscape.Ehf) is { } classicEhf &&
                            !Refii.Level.Engine_ClassicTerrain.TryBuild(classicEhf, heights, name, out patches, out classicError))
                        {
                            patches = null;
                        }
                        if (patches is not null)
                        {
                            chunks = patches;
                            material = null;
                            GD.Print($"[classic] {level}: terrain on the title's landscape shaders, {patches.Count} patch(es)");
                        }
                        else
                        {
                            if (Refii.Models.Engine_ClassicMaterial.Active)
                            {
                                GD.Print($"[classic] {level}: terrain stays on the modern splat ({classicError})");
                            }
                            chunks = Engine_LevelMesh.ToChunkMeshes(Engine_GhfTerrain.BuildMesh(heights, indices: false), name);
                        }
                    }
                    else if (main && terrainRead is null &&
                        ResourceLoader.Load<ArrayMesh>(meshPath, "ArrayMesh") is { } whole)
                    {
                        chunks.Add(whole);
                    }
                    else
                    {
                        GD.Print($"[level] {level}: heightfield {landscape.Ghf} did not decode ({ghfError})");
                        mainGridUnreadable |= main && hasGhfBytes;
                    }

                    if (!main)
                    {
                        GD.Print(
                            $"[level] {level}: landscape {landscape.Ehf} drawn from its grid " +
                            $"{landscape.Ghf} ({chunks.Count} chunks, " +
                            (material is null ? "NO splat material" : "splat material") + ")");
                    }

                    built.Add(new BuiltLandscape(landscape, name, true, chunks, material));
                    continue;
                }

                if (terrainRead?.Invoke(landscape.Ehf) is not { } ehfBytes)
                {
                    GD.Print($"[level] {level}: landscape {landscape.Ehf} is not in any bank");
                    continue;
                }

                string vistaName = $"{AdjacentNodeName}{vistas++}";

                // The vista's own height grid — the texture the guest's vertex shader samples —
                // through the same mesh and chunking as a stated .ghf.
                string pageError = "height grid did not decode";
                bool decodedVistaHeight = TryDecodeCachedEhf(landscape.Ehf, ehfBytes, out GhfHeights vistaHeights, out string heightError);
                if (decodedVistaHeight &&
                    Engine_EhfPages.TryBuild(ehfBytes, vistaHeights, out Engine_EhfPages.Built paged, out pageError))
                {
                    interactionGround.Add(vistaHeights);
                    // The guest's own background draw: chunks textured from the colour pages.
                    GD.Print(
                        $"[vista] {level}: {vistaName} from {landscape.Ehf} " +
                        $"({vistaHeights.Width}x{vistaHeights.Height} at {vistaHeights.Spacing} m, " +
                        $"{paged.Chunks} chunks on {paged.Patches} colour page(s))");
                    built.Add(new BuiltLandscape(
                        landscape, vistaName, false, paged.Meshes, null, Paged: true));
                    continue;
                }

                if (heightError.Length == 0)
                {
                    GD.Print($"[vista] {level}: {vistaName} colour pages not built ({pageError}) — falling back");
                }

                material = LoadTerrainMaterial(landscape.Ehf, source, findByName, vista: true);

                if (decodedVistaHeight)
                {
                    interactionGround.Add(vistaHeights);
                    TerrainMesh gridMesh = Engine_GhfTerrain.BuildMesh(vistaHeights);
                    GD.Print(
                        $"[vista] {level}: {vistaName} from {landscape.Ehf} " +
                        $"({vistaHeights.Width}x{vistaHeights.Height} at {vistaHeights.Spacing} m, " +
                        $"{gridMesh.TriangleCount} tris, " +
                        (material is null ? "NO splat material" : material.GetClass()) + ")");
                    built.Add(new BuiltLandscape(
                        landscape, vistaName, false, Engine_LevelMesh.ToChunkMeshes(gridMesh, vistaName), material));
                    continue;
                }

                if (BuildPatches(level, landscape.Ehf, terrainRead) is not { } patchMesh)
                {
                    continue;
                }

                GD.Print(
                    $"[vista] {level}: {vistaName} from {landscape.Ehf} PATCHES ONLY — height grid " +
                    $"did not decode ({heightError}); {patchMesh.TriangleCount} tris, " +
                    (material is null ? "NO splat material" : material.GetClass()));

                // ONE MESH, never ToChunkMeshes: the fused patches carry no grid (Width/Height 0),
                // and chunking a gridless mesh yields nothing.
                built.Add(new BuiltLandscape(
                    landscape, vistaName, false,
                    new List<ArrayMesh> { Engine_LevelMesh.ToArrayMesh(patchMesh, vistaName, recordOccluder: false) }, material));
            }

            terrainDoneAt = clock.ElapsedMilliseconds;
            return built;
        }

        var terrainTask =
            OS.GetThreadCallerId() == OS.GetMainThreadId()
                ? null
                : System.Threading.Tasks.Task.Run(TerrainWork);

        var root = new Node3D
        {
            Name = level.SceneNodeName,
            Scale = new Vector3(-1f, 1f, 1f),
        };
        root.SetMeta(WorldMeta, level.World);
        root.SetMeta(PathMeta, level.LevelPath);
        if (Refii.Models.Engine_ClassicMaterial.Active)
        {
            // The classic look's editor drive; inert in the game, which pumps the path itself.
            var driver = new Refii.Models.Engine_ClassicEditorDriver { Name = Refii.Models.Engine_ClassicEditorDriver.NodeName };
            root.AddChild(driver);
            driver.Owner = root;
        }

        var cachedGrids = new List<(StatedLandscape Landscape, GhfHeights? Grid)>();
        foreach (StatedLandscape landscape in stated.Landscapes)
        {
            GhfHeights? grid = null;
            if (landscape.Ghf.Length != 0)
            {
                if (TryDecodeCachedGhf(landscape.Ghf, out GhfHeights g, out _, out _))
                {
                    grid = g;
                }
            }
            else if (landscape.Ehf.Length != 0 && source is not null && source(landscape.Ehf) is { } ehf &&
                     TryDecodeCachedEhf(landscape.Ehf, ehf, out GhfHeights e, out _))
            {
                grid = e;
            }

            cachedGrids.Add((landscape, grid));
        }

        System.Threading.Tasks.Task<Node3D?>? waterTask =
            OS.GetThreadCallerId() != OS.GetMainThreadId() && DisplayServer.GetName() != "headless"
                ? System.Threading.Tasks.Task.Run(() => BuildWaterContainer(level, stated, source, findByName, cachedGrids))
                : null;
        if (waterTask is null)
        {
            AttachWaterContainer(root, BuildWaterContainer(level, stated, source, findByName, cachedGrids));
            Mark("water");
        }
        else
        {
            Mark("water-kick");
        }

        bool hasMist = AddMist(level, stated, source, root);
        Mark("mist");

        LightmapContainer? bakedLightmaps = null;
        LightProbeField? probeField = null;
        string bakedGdbPath = string.Empty;
        bool needLightingBake = false;
        if (source is not null)
        {
            byte[]? levelGdbBytes = Engine_LevelGdb.TryRead(level, p => source(p), out bakedGdbPath);
            if (levelGdbBytes is not null &&
                Refii.Gdb.GdbView.TryParseShared(levelGdbBytes, out Refii.Gdb.GdbView levelGdbView, out _))
            {
                LevelGdbViews.AddOrUpdate(root, levelGdbView);
            }
            GD.Print($"[level] {level}: scenario='{level.Scenario}' gdb={bakedGdbPath}");
            Engine_LevelBakedLighting.TryLoad(
                bakedGdbPath, p => source(p), out bakedLightmaps, out probeField);
            Engine_LevelBakedLighting.CurrentProbes = probeField;
            Engine_LevelBakedLighting.PrepareObjectAtlas(bakedLightmaps);

            GD.Print(
                $"[baked] {level}: {Engine_LevelBakedLighting.Describe(bakedLightmaps, probeField)}");
            bool shadowsReady = Engine_LevelShadowMaps.LoadOrClear(level, bakedGdbPath);
            bool aoReady = Engine_LevelAmbientOcclusion.LoadOrClear(level, bakedGdbPath);
            bool giReady = Engine_LevelStaticLighting.LoadOrClear(level, bakedGdbPath);
            needLightingBake = !shadowsReady || !aoReady || !giReady;
            if (!needLightingBake)
            {
                // Up-to-date cache hit: record the active scenario immediately.
                Engine_LevelShadowPrebuild.EnsureScenarioBuiltAsync(level, bakedGdbPath);
            }
            else
            {
                GD.Print($"[level] {level}: static lighting cache miss (shadowsReady={shadowsReady}, aoReady={aoReady}, giReady={giReady}) -> baking asynchronously during load");
            }
        }
        else
        {
            Engine_LevelShadowPrebuild.ClearActiveScenario();
            Engine_LevelShadowMaps.LoadOrClear(level, string.Empty);
            Engine_LevelAmbientOcclusion.LoadOrClear(level, string.Empty);
            Engine_LevelStaticLighting.LoadOrClear(level, string.Empty);
        }

        Mark("baked-lighting");

        LightingFrame? lightingFrame = null;
        SkyTheme? resolvedSkyTheme = null;
        SkyFrame? resolvedSkyFrame = null;
        WaterTheme? pendingWaterTheme = null;
        if (source is not null)
        {
            List<byte[]> lightingGdbs =
                Engine_SkyEnvironment.BuildGdbChain(level, p => source(p));
            if (lightingGdbs.Count != 0 &&
                Engine_EnvironmentTheme.TryExtractSky(lightingGdbs, out SkyTheme lightingSky))
            {
                float lightingTod =
                    lightingSky.SourceTimeOfDay >= 0f ? lightingSky.SourceTimeOfDay : 0.5f;
                if (!Engine.IsEditorHint() &&
                    Refii.Host.HostBridge.IsInGame &&
                    Refii.Host.HostBridge.TimeOfDay() is { } guestLightingClock &&
                    float.IsFinite(guestLightingClock.Fraction))
                {
                    lightingTod = guestLightingClock.Fraction - MathF.Floor(guestLightingClock.Fraction);
                }
                string? forcedLightingTod =
                    System.Environment.GetEnvironmentVariable("REFII_FORCE_TOD");
                if (forcedLightingTod is not null &&
                    float.TryParse(
                        forcedLightingTod, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out float forcedLighting))
                {
                    lightingTod = forcedLighting;
                }

                if (Engine_ThemeTimeline.TryExtractSkyBlended(
                        lightingGdbs, lightingTod, out SkyTheme blendedSky))
                {
                    lightingSky = blendedSky;
                }

                SkyFrame lightingSkyFrame = Engine_SkyFrame.Evaluate(lightingSky, lightingTod);
                resolvedSkyTheme = lightingSky;
                resolvedSkyFrame = lightingSkyFrame;

                if (Engine_ThemeTimeline.TryExtractLightingBlended(
                        lightingGdbs, lightingTod, out LightingTheme lightingTheme))
                {
                    lightingFrame = Engine_LightingFrame.Evaluate(
                        lightingSky, lightingTheme, lightingSkyFrame);
                }

                if (Engine_ThemeTimeline.TryExtractWaterBlended(
                        lightingGdbs, lightingTod, out WaterTheme waterTheme))
                {
                    if (waterTask is not null)
                    {
                        pendingWaterTheme = waterTheme;
                    }
                    else
                    {
                        ApplyWaterTheme(root, waterTheme);
                    }
                }
            }

            // Build sky, weather and wind BEFORE props/entities so PrefetchAhead binds materials
            // with this region's wind vector instead of the outgoing region's.
            WorldEnvironment? sky = Engine_SkyEnvironment.Build(
                level, p => source(p), out _, out WeatherTheme weather);
            if (sky is not null)
            {
                root.AddChild(sky);
                sky.Owner = root;
            }

            float windAzimuth = weather.HasWind
                ? (weather.WindXyRotationMin + weather.WindXyRotationMax) * 0.5f *
                  (MathF.PI / 180f)
                : 0f;
            float windStrength = weather.HasWind
                ? (weather.WindStrengthMin + weather.WindStrengthMax) * 0.5f
                : 0f;

            // THE SAME DIRECTION THE RAIN USES, so vegetation and weather cannot disagree about
            // which way it blows — but the DIRECTION ONLY, as a unit vector. windStrength is not
            // applied: its units were never established, and scaling by it bent every tree flat.
            //
            // Set BEFORE the props are built, because materials take it at construction — pushing
            // it afterwards would leave this level's plants on the previous level's wind.
            Refii.Models.Engine_MdlMaterial.WindDirection = weather.HasWind
                ? new Vector2(MathF.Cos(windAzimuth), MathF.Sin(windAzimuth))
                : Vector2.Zero;

            // The cloth takes the full vector: the guest's is direction × speed in its Z-up
            // world, so the azimuth lies in its XY plane and is turned into ours here.
            Engine_Weather.WindWorld = weather.HasWind
                ? Refii.Models.Engine_GmdSkeleton.ZUpToYUp *
                  (new Vector3(MathF.Cos(windAzimuth), MathF.Sin(windAzimuth), 0f) * windStrength)
                : Vector3.Zero;

            MeshInstance3D? precipitation = Refii.Core.Engine_RendererMode.ClassicActive
                ? null
                : Engine_Weather.Build(weather, windAzimuth, windStrength);
            if (precipitation is not null)
            {
                root.AddChild(precipitation);
                precipitation.Owner = root;
                if (Engine_DynamicSky.Enabled && Engine_DynamicSky.HideGameWeather)
                {
                    precipitation.Visible = false;
                    precipitation.SetProcess(false);
                }
            }

            if (Engine_DynamicSky.Enabled &&
                Engine_DynamicPrecipitation.Build() is { } dynamicPrecipitation)
            {
                root.AddChild(dynamicPrecipitation);
                dynamicPrecipitation.Owner = root;
            }

            if (resolvedSkyTheme is not null && resolvedSkyFrame is not null)
            {
                SkyTheme skyTheme = resolvedSkyTheme;
                SkyFrame frame = resolvedSkyFrame;

                if (lightingFrame is not null)
                {
                    DirectionalLight3D sun = Engine_LevelLighting.BuildSun(lightingFrame);
                    root.AddChild(sun);
                    sun.Owner = root;

                    if (sky is not null)
                    {
                        Engine_LevelLighting.ConfigureEnvironment(sky.Environment, lightingFrame);
                    }

                    if (sky is Engine_SkyEnvironmentNode skyNode)
                    {
                        skyNode.LightingGdbs.AddRange(lightingGdbs);
                        skyNode.Sun = sun;
                        skyNode.Painted = LoadPaintedDaySets(level, stated, source, lightingGdbs);
                        if (skyNode.Painted is { Any: true })
                        {
                            skyNode.Reevaluate();
                        }
                    }

                    // BOTH THE STATED FIELDS AND THE SOLVED CURVE. The two densities are control
                    // points rather than amounts, so the stated numbers on their own say nothing
                    // about how thick the fog will look — the exponent is what decides that, and
                    // it is the value to check first when a region reads as too clear or as
                    // pea soup.
                    AtmosphereInputs fogInputs =
                        Engine_SkyAtmosphere.FromFrame(frame, skyTheme);
                    var fogState = new AtmosphereState();
                    Engine_SkyAtmosphere.SolveFogCurve(fogInputs, fogState);

                    GD.Print(
                        $"[lighting] {level}: tod={frame.TimeOfDay:0.##} " +
                        $"sun=({lightingFrame.SunColour[0]:0.00}," +
                        $"{lightingFrame.SunColour[1]:0.00}," +
                        $"{lightingFrame.SunColour[2]:0.00})x{lightingFrame.SunEnergy:0.00} " +
                        $"shadow={lightingFrame.SunShadow} " +
                        $"ambient={(lightingFrame.HasAmbient ? lightingFrame.AmbientEnergy.ToString("0.00") : "probes")}");

                    GD.Print(
                        $"[fog] {level}: " +
                        (fogState.HasFog
                            ? $"start={fogInputs.FoggingStart:0.#} " +
                              $"near={fogInputs.NearDistance:0.#}@{fogInputs.NearDensity:0.###} " +
                              $"far={fogInputs.FarDistance:0.#}@{fogInputs.FarDensity:0.###} " +
                              $"-> depth={fogState.FogOpticalDepthAtFar:0.###} " +
                              $"range={1f / fogState.FogRecipFarRange:0.#} " +
                              $"k={fogState.FogExponent:0.###} "
                            : "off ") +
                        $"closergb=({skyTheme.FogColour[0]:0.000}," +
                        $"{skyTheme.FogColour[1]:0.000},{skyTheme.FogColour[2]:0.000}) " +
                        $"closemax={skyTheme.CloseFogMaxDistance:0.#}");
                }

                Node3D? celestial = Engine_CelestialElements.Build(
                    skyTheme, frame, p => source(p));

                if (celestial is not null)
                {
                    root.AddChild(celestial);
                    celestial.Owner = root;
                    foreach (Node child in celestial.GetChildren())
                    {
                        child.Owner = root;
                    }

                    if (Engine_DynamicSky.Enabled && Engine_DynamicSky.HideGameCelestial)
                    {
                        celestial.Visible = false;
                    }
                }

                if (Engine_ThemeTimeline.TryExtractCloudsBlended(
                        lightingGdbs, frame.TimeOfDay, out CloudTheme cloudTheme))
                {
                    Node3D? clouds = Engine_Clouds.Build(
                        cloudTheme,
                        lightingGdbs,
                        frame.MainLightDirection,
                        frame.MainLightColour,
                        p => source(p),
                        findByName is null ? null : n => findByName(n));

                    if (clouds is not null)
                    {
                        root.AddChild(clouds);
                        clouds.Owner = root;
                        foreach (Node child in clouds.GetChildren())
                        {
                            child.Owner = root;
                        }

                        if (Engine_DynamicSky.Enabled && Engine_DynamicSky.HideGameClouds)
                        {
                            clouds.Visible = false;
                        }
                    }
                }
            }
        }

        Mark("sky+lighting");

        bool isEditor = Engine.IsEditorHint() || ForceEditorMode;
        Refii.Entities.EntityInspectData? inspect = null;
        if (source is not null)
        {
            inspect = Refii.Entities.Engine_EntityInspect.Build(
                level, p => source(p), fullMetadata: isEditor, preloadedSupplemental: cachedSupplemental);
        }

        Mark("inspect");

        if (source is not null)
        {
            bool captureBakeSnapshot = needLightingBake &&
                !isEditor &&
                !Refii.Models.Engine_ClassicMaterial.Active &&
                !Refii.Lighting.Engine_BakePolicy.LevelsIgnoreBakes;
            Node3D? props = Engine_LevelProps.Build(
                level,
                p => source(p),
                probeField,
                lightingFrame,
                bakedLightmaps,
                inspect,
                cachedSupplemental,
                captureBakeSnapshot,
                out Engine_LevelProps.StaticLightingBakeSnapshot? lightingBakeSnapshot,
                out PropBuildStats propStats);

            if (needLightingBake)
            {
                if (lightingBakeSnapshot is not null)
                {
                    foreach ((StatedLandscape landscape, GhfHeights? grid) in cachedGrids)
                    {
                        if (grid is not null &&
                            landscape.Ghf.Length != 0 &&
                            (string.Equals(landscape.Ghf, heightfieldPath, StringComparison.OrdinalIgnoreCase) ||
                             !Engine_LevelShadowMaps.IsVistaHeightfieldPath(landscape.Ghf)))
                        {
                            lightingBakeSnapshot.TerrainHeights.Add(grid);
                        }
                    }
                }

                Engine_LevelShadowPrebuild.EnsureScenarioBuiltAsync(level, bakedGdbPath, lightingBakeSnapshot);
            }

            if (props is not null)
            {
                root.AddChild(props);
                SetOwnerRecursive(props, root);
            }

            GD.Print($"[props] {level}: {propStats}");
            Mark("props");

            Node3D? entities = null;
            if (includeStaticEntities)
            {
                entities = Refii.Entities.Engine_LevelEntities.Build(
                    level, p => source(p), probeField, lightingFrame, inspect,
                    out Refii.Entities.EntityPlaceStats entityStats);

                if (entities is not null)
                {
                    root.AddChild(entities);
                    SetOwnerRecursive(entities, root);
                }

                GD.Print($"[entities] {level}: {entityStats}");
                Mark("entities");
            }

            if (isEditor && inspect is not null)
            {
                Node3D? markers = Refii.Entities.Engine_EntityInspect.BuildMarkers(inspect);
                if (markers is not null)
                {
                    root.AddChild(markers);
                    markers.Owner = root;
                    foreach (Node child in markers.GetChildren())
                    {
                        child.Owner = root;
                    }

                    GD.Print(
                        $"[inspect] {level}: {markers.GetChildCount()} " +
                        "container marker(s) without a placed prop");
                }
            }

            if (isEditor)
            {
                var spawnedHashes = new HashSet<uint>();
                LevelRecordMetadata.CollectRecordHashes(props, spawnedHashes, includeCulled: true);
                LevelRecordMetadata.CollectRecordHashes(entities, spawnedHashes, includeCulled: true);

                Node3D? levelMarkers = Engine_LevelMarkers.Build(
                    level, p => source(p), spawnedHashes, out MarkerBuildStats markerStats);
                if (levelMarkers is not null)
                {
                    root.AddChild(levelMarkers);
                    SetOwnerRecursive(levelMarkers, root);
                    LevelRecordMetadata.CollectRecordHashes(levelMarkers, spawnedHashes, includeCulled: true);
                    GD.Print($"[markers] {level}: {markerStats}");
                }

                if (!string.IsNullOrEmpty(bakedGdbPath))
                {
                    MeshInstance3D? navGraph = Engine_KynapseGraph.Build(level, p => source(p), bakedGdbPath);
                    if (navGraph is not null)
                    {
                        root.AddChild(navGraph);
                        SetOwnerRecursive(navGraph, root);
                    }

                    root.SetMeta(LevelRecordMetadata.LevelGdbPathMeta, bakedGdbPath);
                    root.SetMeta(
                        LevelRecordMetadata.LevelSavePathMeta,
                        Engine_LevelGdb.SiblingWithExtension(bakedGdbPath, ".save"));
                }

                root.SetMeta(LevelRecordMetadata.LevelNameMeta, level.Name);
                root.SetMeta(LevelRecordMetadata.ScenarioNameMeta, level.Scenario);
                string[] scenarios = level.Scenarios.Length > 0
                    ? level.Scenarios
                    : !string.IsNullOrEmpty(level.Scenario)
                        ? new[] { level.Scenario }
                        : new[] { Engine_LevelManifest.DefaultScenario };
                root.SetMeta(LevelRecordMetadata.AvailableScenariosMeta, scenarios);

                var spawnedArray = new long[spawnedHashes.Count];
                int idx = 0;
                foreach (uint h in spawnedHashes)
                {
                    spawnedArray[idx++] = h;
                }

                root.SetMeta(LevelRecordMetadata.SpawnedRecordHashesMeta, spawnedArray);
                Mark("editor-overlays");
            }
        }

        if (waterTask is not null)
        {
            AttachWaterContainer(root, waterTask.GetAwaiter().GetResult());
            if (pendingWaterTheme is { } deferredWaterTheme)
            {
                ApplyWaterTheme(root, deferredWaterTheme);
            }

            Mark("water-wait");
        }

        List<BuiltLandscape> landscapes =
            terrainTask is not null ? terrainTask.GetAwaiter().GetResult() : TerrainWork();
        Mark("terrain-wait");
        if (root.GetNodeOrNull<Engine_SkyEnvironmentNode>(Engine_SkyEnvironment.NodeName) is { } interactionSky)
            interactionSky.InteractionGround = interactionGround;

        // PRESENT BUT UNREADABLE IS NOT "NOT MOUNTED YET". A heightfield whose bytes are in the
        // banks and do not decode will not decode on a retry either, and failing the level for it
        // left the world loop rebuilding the whole region every few seconds with nothing on screen.
        // The level stands without its ground and the reason is logged above; only a heightfield
        // that is not in any bank yet fails the build, so a later frame retries after mounting.
        if (mainGridUnreadable)
        {
            GD.PrintErr($"[level] {level}: standing WITHOUT terrain — {meshPath} is in the banks but did not decode");
        }
        else if (landscapes.Count == 0 || !landscapes[0].Grid || landscapes[0].Chunks.Count == 0)
        {
            Finished(level, reads, "build-failed");
            root.QueueFree();
            error = $"terrain mesh did not load from {meshPath}";
            return null;
        }

        // Chunk instances, each with its landscape's splat material: the chunks are what the
        // passes cull. Every full-grid landscape lands in the one `Terrain` container
        // (TerrainChunksOf), the scenario's own heightfield first; each patch-built landscape
        // has a container of its own.
        List<MeshInstance3D> AddChunks(Node3D container, string name, List<ArrayMesh> chunks, Material? material, bool addOccluders)
        {
            var nodes = new List<MeshInstance3D>(chunks.Count);
            for (int i = 0; i < chunks.Count; i++)
            {
                var chunk = new MeshInstance3D
                {
                    Layers = Refii.Level.Engine_ReflectionLayer.ReflectedLayers | Refii.Fx.Engine_ModernDecals.StaticDecalReceiverLayerMask,
                    Name = $"{name}{i}",
                    Mesh = chunks[i],
                };
                if (material is not null)
                {
                    // The lite splat's no-cliff copy where the chunk can take no cliff; else as is.
                    Material? drawn = Engine_TerrainSplatMaterial.ForChunk(material, chunks[i]);
                    chunk.MaterialOverride = drawn;
                    if (chunks[i].GetSurfaceCount() > 0)
                    {
                        chunks[i].SurfaceSetMaterial(0, drawn);
                    }
                }

                // Mesh-local AABB precedes the region mirror; it is the shader's unchanged v_local.
                Engine_TerrainSplatMaterial.ApplyWeightSupport(chunk, material);
                Engine_TerrainLodBias.Apply(chunk);
                container.AddChild(chunk);
                chunk.Owner = root;
                nodes.Add(chunk);
            }

            return nodes;
        }

        Node3D Container(string name)
        {
            var container = new Node3D { Name = name };
            root.AddChild(container);
            container.Owner = root;
            return container;
        }

        Node3D terrainContainer = Container(TerrainNodeName);
        var allTerrainNodes = new List<MeshInstance3D>();
        var surfaces = new List<(string Path, MeshInstance3D Node)>();
        foreach (BuiltLandscape built in landscapes)
        {
            if (built.Chunks.Count == 0)
            {
                continue;
            }

            // A vista with no colour pages and no material is not drawn: it would take Godot's
            // default white.
            if (!built.Grid && !built.Paged && built.Material is null)
            {
                GD.Print($"[vista] {level}: {built.Name} ({built.Landscape.Ehf}) NOT DRAWN — no splat and no placeable colour pages");
                continue;
            }

            List<MeshInstance3D> nodes = AddChunks(
                built.Grid ? terrainContainer : Container(built.Name), built.Name, built.Chunks, built.Material, built.Grid);
            allTerrainNodes.AddRange(nodes);
            if (built.Paged)
            {
                // Each patch carries its own page material, so each takes the bake; and a vista,
                // like every guest landscape, is never a sun caster.
                foreach (MeshInstance3D node in nodes)
                {
                    node.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
                    surfaces.Add((built.Landscape.Ehf, node));
                    if (node.Mesh is { } pageMesh && pageMesh.GetSurfaceCount() > 0 &&
                        pageMesh.SurfaceGetMaterial(0) is ShaderMaterial pageMaterial &&
                        pageMaterial.HasMeta(Engine_ClassicVista.VistaMeta))
                    {
                        Engine_ClassicVistaMist.Track(node);
                    }
                }
            }
            else if (nodes[0].MaterialOverride is null)
            {
                // The classic look's patches each carry their own layer chain, so each takes the
                // bake (one lightmap per heightfield, decoded once).
                foreach (MeshInstance3D node in nodes)
                {
                    surfaces.Add((built.Landscape.Ehf, node));
                }
            }
            else
            {
                // One node per distinct material: the lite splat hands flat chunks their own
                // no-cliff copy (Engine_TerrainSplatMaterial.ForChunk), made before the bake is
                // bound, and each copy holds its own `lightmap`.
                var bakeTargets = new HashSet<Material>();
                foreach (MeshInstance3D node in nodes)
                {
                    if (node.MaterialOverride is { } drawn && bakeTargets.Add(drawn))
                    {
                        surfaces.Add((built.Landscape.Ehf, node));
                    }
                }
            }
        }

        if (bakedLightmaps is not null && source is not null)
        {
            // One node per terrain: the lightmap binds to the material every chunk shares.
            BindTerrainLightmaps(level, surfaces, bakedLightmaps, bakedGdbPath, source);
        }

        if (lightingFrame is not null)
        {
            foreach (MeshInstance3D chunk in allTerrainNodes)
            {
                Engine_LevelBakedLighting.ApplyInstanceLighting(chunk, lightingFrame);
            }
        }

        Mark("terrain-join");

        Refii.Core.Engine_TitleGame.Active.DressLevel(root, level);

        GD.Print($"[level-build] {level}: {clock.ElapsedMilliseconds} ms of construction — " +
            string.Join("  ", phases.ConvertAll(p => $"{p.Name} {p.Ms}ms")) + $"  (terrain task done at {terrainDoneAt}ms)");
        Finished(level, reads, "build-complete");

        return root;
    }

    /// <summary>
    /// Every .water the .engine_level states (type 5, `sub_82AB9818` per record), into the one
    /// `Water` container. A body samples the grid of the landscape that shares its file's stem.
    /// </summary>
    private static void AddWater(
        LevelEntry level,
        StatedWorld stated,
        Func<string, byte[]?>? source,
        Func<string, string?>? findByName,
        Node3D root,
        List<(StatedLandscape Landscape, GhfHeights? Grid)>? predecodedGrids = null)
    {
        AttachWaterContainer(root, BuildWaterContainer(level, stated, source, findByName, predecodedGrids));
    }

    private static Node3D? BuildWaterContainer(
        LevelEntry level,
        StatedWorld stated,
        Func<string, byte[]?>? source,
        Func<string, string?>? findByName,
        List<(StatedLandscape Landscape, GhfHeights? Grid)>? predecodedGrids = null)
    {
        if (source is null)
        {
            return null;
        }

        var container = new Node3D { Name = WaterNodeName };
        int emitted = 0;
        int tiles = 0;
        int buried = 0;
        List<(StatedLandscape Landscape, GhfHeights? Grid)> grids = predecodedGrids ?? DecodeGrids(stated, source);
        Engine_LandscapeGround ground = GroundOf(grids);
        WaterBody? oceanBody = null;
        string oceanFile = string.Empty;
        GhfHeights? oceanGrid = null;
        ImageTexture? oceanTerrainTexture = null;
        Vector4 oceanTerrainBounds = Vector4.Zero;
        var authoredBodies = new List<WaterBody>();
        Aabb? waterBounds = null;

        foreach (string waterPath in stated.Water)
        {
            byte[]? bytes = source(waterPath);
            if (bytes is null || bytes.Length <= 8)
            {
                continue;
            }

            if (!Engine_WaterFile.TryParse(bytes, out WaterScene scene, out string why))
            {
                GD.Print($"[water] {level}: {waterPath}: {why}");
                continue;
            }

            string ghfPath = stated.GridFor(waterPath);
            ImageTexture? terrainTexture = null;
            var terrainBounds = Vector4.Zero;
            GhfHeights? owned = ghfPath.Length != 0
                ? grids.Find(g => g.Landscape.Ghf == ghfPath).Grid
                : null;
            if (!Engine_WaterMaterial.GuestMode && owned is { Width: > 1, Height: > 1 } heights)
            {
                var data = new byte[heights.Values.Length * sizeof(float)];
                Buffer.BlockCopy(heights.Values, 0, data, 0, data.Length);
                Image image = Image.CreateFromData(
                    heights.Width, heights.Height, false, Image.Format.Rf, data);
                if (!image.IsEmpty())
                {
                    terrainTexture = Refii.Textures.Engine_TextureUpload.CreateTexture(image);
                }
                terrainBounds = new Vector4(
                    heights.OriginX,
                    heights.OriginZ,
                    1f / ((heights.Width - 1) * heights.Spacing),
                    1f / ((heights.Height - 1) * heights.Spacing));
            }
            if (owned is { Width: > 1, Height: > 1 } oceanGridCandidate &&
                oceanGrid is null)
            {
                oceanGrid = oceanGridCandidate;
            }
            if (terrainTexture is not null && oceanTerrainTexture is null)
            {
                oceanTerrainTexture = terrainTexture;
                oceanTerrainBounds = terrainBounds;
            }

            int fromFile = 0;
            float lowest = float.PositiveInfinity;
            for (int i = 0; i < scene.Bodies.Count; i++)
            {
                WaterBody body = scene.Bodies[i];

                // Pick the strictly lowest body across ALL stated .water files (matching Fable 3
                // 0x82189B08; verified to match every Fable 2 coastal level as well) — buried ones included.
                if (float.IsFinite(body.BaseHeight) &&
                    (oceanBody is null || body.BaseHeight < oceanBody.BaseHeight))
                {
                    oceanBody = body;
                    oceanFile = waterPath;
                    if (owned is { Width: > 1, Height: > 1 } ownedOceanGrid)
                    {
                        oceanGrid = ownedOceanGrid;
                    }
                    if (terrainTexture is not null)
                    {
                        oceanTerrainTexture = terrainTexture;
                        oceanTerrainBounds = terrainBounds;
                    }
                }

                // UNDER THE GROUND OR ICE SHEET: a heightfield is single-valued and opaque, so a
                // body none of whose cells clear the ground under it draws nothing, and a water
                // slab painted flush over a frozen ice heightfield only leaves real open-water pools.
                if (ground.GridCount != 0)
                {
                    WaterBody? pruned = ground.PruneTerrainCoveredWater(
                        body, out int removedCells, out int keptCells);
                    if (pruned is null)
                    {
                        buried++;
                        continue;
                    }

                    if (!ReferenceEquals(pruned, body))
                    {
                        GD.Print($"[water] {level}: body {i} (y={body.BaseHeight:0.00}) pruned " +
                            $"{removedCells} terrain/ice-covered cell(s), keeping {keptCells} open cell(s)");
                        body = pruned;
                    }
                }

                bool classicWater = Refii.Models.Engine_ClassicMaterial.Active;
                TerrainMesh? classicMesh = classicWater ? Engine_WaterMesh.BuildBody(body, fullPatches: true) : null;
                List<TerrainMesh>? modernChunks = !classicWater ? Engine_WaterMesh.BuildBodyChunks(body) : null;
                if ((classicWater && classicMesh is null) || (!classicWater && (modernChunks is null || modernChunks.Count == 0)))
                {
                    continue;
                }

                string name = $"WaterBody{emitted}";
                bool isVistaWater = waterPath.Contains("/vistas/", StringComparison.OrdinalIgnoreCase) ||
                    waterPath.Contains("\\vistas\\", StringComparison.OrdinalIgnoreCase);

                // The classic renderer draws the body with the title's own pair; the mesh's
                // texture coordinates become the body mask's before the mesh is built.
                string classicError = string.Empty;
                ShaderMaterial? classic = classicWater && classicMesh is not null && Engine_ClassicWater.Available
                    ? Engine_ClassicWater.Build(
                        body, classicMesh, p => source(p), findByName is null ? null : n => findByName(n), out classicError)
                    : null;
                if (classicWater && Engine_ClassicWater.Available && classic is null)
                {
                    GD.Print($"[water] {level}: {classicError}; the modern water shader stands in");
                }

                bool coastalSurf = false;
                string materialError = string.Empty;
                ShaderMaterial? material = classic ?? Engine_WaterMaterial.Build(
                    body,
                    p => source(p),
                    findByName is null ? null : n => findByName(n),
                    out materialError,
                    coastalSurf);

                if (material is null)
                {
                    GD.Print($"[water] {level}: {materialError}");
                }

                if (classicWater && classicMesh is not null)
                {
                    var node = new MeshInstance3D
                    {
                        Name = name,
                        Mesh = Engine_LevelMesh.ToArrayMesh(classicMesh, name, recordOccluder: false),
                    };
                    if (isVistaWater)
                    {
                        node.SetMeta(VistaWaterBodyMeta, true);
                    }

                    if (classic is not null)
                    {
                        node.MaterialOverride = classic;
                        Engine_ClassicWater.Attach(classic, node);
                    }
                    else if (material is not null)
                    {
                        if (owned is { Width: > 1, Height: > 1 } ownedOceanGrid)
                    {
                        oceanGrid = ownedOceanGrid;
                    }
                    if (terrainTexture is not null)
                        {
                            material.SetShaderParameter("terrain_height_tex", terrainTexture);
                            material.SetShaderParameter("terrain_bounds", terrainBounds);
                            material.SetShaderParameter("has_terrain_height", true);
                        }

                        Aabb bodyAabb = node.Mesh.GetAabb();
                        material.SetShaderParameter("w_body_bounds", new Vector4(
                            bodyAabb.Position.X,
                            bodyAabb.Position.Z,
                            bodyAabb.Position.X + bodyAabb.Size.X,
                            bodyAabb.Position.Z + bodyAabb.Size.Z));
                        material.SetShaderParameter("has_body_bounds", true);
                        Engine_WaterMaterial.SetBodyBounds(material, bodyAabb);
                        node.MaterialOverride = material;
                    }

                    container.AddChild(node);
                    Aabb nodeBox = node.Mesh.GetAabb();
                    waterBounds = waterBounds is { } so_far ? so_far.Merge(nodeBox) : nodeBox;
                }
                else if (modernChunks is not null)
                {
                    var arrayChunks = new ArrayMesh[modernChunks.Count];
                    Aabb bodyAabb = default;
                    for (int c = 0; c < modernChunks.Count; c++)
                    {
                        string chunkName = modernChunks.Count == 1 ? name : $"{name}_c{c}";
                        ArrayMesh chunkArrayMesh = Engine_LevelMesh.ToArrayMesh(modernChunks[c], chunkName, recordOccluder: false);
                        arrayChunks[c] = chunkArrayMesh;
                        Aabb chunkBox = chunkArrayMesh.GetAabb();
                        bodyAabb = c == 0 ? chunkBox : bodyAabb.Merge(chunkBox);
                    }

                    if (material is not null)
                    {
                        if (owned is { Width: > 1, Height: > 1 } ownedOceanGrid)
                    {
                        oceanGrid = ownedOceanGrid;
                    }
                    if (terrainTexture is not null)
                        {
                            material.SetShaderParameter("terrain_height_tex", terrainTexture);
                            material.SetShaderParameter("terrain_bounds", terrainBounds);
                            material.SetShaderParameter("has_terrain_height", true);
                        }

                        material.SetShaderParameter("w_body_bounds", new Vector4(
                            bodyAabb.Position.X,
                            bodyAabb.Position.Z,
                            bodyAabb.Position.X + bodyAabb.Size.X,
                            bodyAabb.Position.Z + bodyAabb.Size.Z));
                        material.SetShaderParameter("has_body_bounds", true);
                        Engine_WaterMaterial.SetBodyBounds(material, bodyAabb);
                    }

                    for (int c = 0; c < arrayChunks.Length; c++)
                    {
                        var node = new MeshInstance3D
                        {
                            Name = arrayChunks.Length == 1 ? name : $"{name}_c{c}",
                            Mesh = arrayChunks[c],
                        };
                        if (isVistaWater)
                        {
                            node.SetMeta(VistaWaterBodyMeta, true);
                        }
                        if (material is not null)
                        {
                            node.MaterialOverride = material;
                        }
                        container.AddChild(node);
                    }

                    waterBounds = waterBounds is { } so_far ? so_far.Merge(bodyAabb) : bodyAabb;
                }

                authoredBodies.Add(body);
                emitted++;
                fromFile++;
                lowest = MathF.Min(lowest, body.BaseHeight);

            }

            tiles += (int)scene.TileCount;
            GD.Print($"[water] {level}: {waterPath}: {fromFile} body(s), {scene.TileCount} tiles, lowest {lowest:0.###}" +
                (terrainTexture is null ? "" : $", ground from {ghfPath}"));
        }

        if (emitted == 0)
        {
            container.Free();
            return null;
        }

        if (oceanBody is not null && waterBounds is { } bounds && AllowsVistaOcean(level))
        {
            AddVistaOcean(
                level, container, oceanBody, oceanFile, bounds, source, findByName,
                oceanTerrainTexture, oceanTerrainBounds, oceanGrid, authoredBodies);
        }
        else if (oceanBody is not null && !AllowsVistaOcean(level))
        {
            GD.Print($"[water] {level}: inland level ({level.LevelPath}) — vista ocean omitted");
        }

        GD.Print(
            $"[water] {level}: {emitted} body(s), {tiles} tiles from {stated.Water.Count} stated file(s)" +
            (buried != 0 ? $"; {buried} body(s) entirely under the ground not built" : string.Empty));
        return container;
    }

    /// <summary>Each stated landscape with its height grid: the stated .ghf, else the .ehf's own.</summary>
    private static List<(StatedLandscape Landscape, GhfHeights? Grid)> DecodeGrids(
        StatedWorld stated, Func<string, byte[]?> source)
    {
        var grids = new List<(StatedLandscape, GhfHeights?)>();
        foreach (StatedLandscape landscape in stated.Landscapes)
        {
            GhfHeights? grid = null;
            if (landscape.Ghf.Length != 0)
            {
                if (source(landscape.Ghf) is { } ghf && Engine_GhfTerrain.TryDecode(ghf, out GhfHeights g, out _))
                {
                    grid = g;
                }
            }
            else if (landscape.Ehf.Length != 0 && source(landscape.Ehf) is { } ehf &&
                     Engine_EhfHeights.TryDecode(ehf, out GhfHeights e, out _))
            {
                grid = e;
            }

            grids.Add((landscape, grid));
        }

        return grids;
    }

    /// <summary>
    /// The vista ocean — the unmasked sheet that carries a level's water to the horizon.
    /// </summary>
    /// <remarks>
    /// `sub_82A931E0` makes it after a .water file's bodies, from the minimum of their AABBs
    /// (lane 2 = height, 0x82a93370): desc `off_820F7EB4` → `sub_82B2EC08`, primitive 47
    /// (PRIMITIVE_INSTANCE_OCEANWATER), height - 0.1 (0x82b2eccc). Its draw (`sub_821D5068`)
    /// submits only while the theme's DisableVistaWater reads 0 and at most once per frame, so
    /// one is built: the first stated file's. Terrain hides it by depth; it samples no mask.
    /// Shaded with that file's lowest body; centred on the level's water.
    /// </remarks>
    private static void AddVistaOcean(
        LevelEntry level,
        Node3D container,
        WaterBody body,
        string waterPath,
        Aabb bounds,
        Func<string, byte[]?> source,
        Func<string, string?>? findByName,
        ImageTexture? terrainTexture = null,
        Vector4 terrainBounds = default,
        GhfHeights? oceanGrid = null,
        IReadOnlyList<WaterBody>? authoredBodies = null)
    {
        if (Engine_ClassicWater.VistaAvailable)
        {
            float guestHeight = body.BaseHeight - 0.1f;
            Texture2D? normal = Engine_WaterMaterial.LoadTexture(
                body.NormalMapPath, p => source(p), findByName is null ? null : n => findByName(n));
            MeshInstance3D? classic = Engine_ClassicWater.BuildVista(guestHeight, normal, out string classicError);
            if (classic is not null)
            {
                classic.Name = VistaOceanNodeName;
                classic.SetMeta(VistaOceanBaseHeightMeta, body.BaseHeight);
                container.AddChild(classic);
                GD.Print($"[water] {level}: vista ocean on SKY_OCEANWATER at {guestHeight:0.###} from {waterPath}");
                return;
            }
            GD.Print($"[water] {level}: classic vista ocean failed ({classicError}); the modern sheet stands in");
        }

        bool coastalSurf = AllowsCoastalSurf(level);
        ShaderMaterial? material = Engine_WaterMaterial.Build(
            body,
            p => source(p),
            findByName is null ? null : n => findByName(n),
            out string materialError,
            coastalSurf);
        if (material is null)
        {
            GD.Print($"[water] {level}: vista ocean has no material ({materialError})");
            return;
        }

        material.SetShaderParameter("has_water_mask", false);
        material.SetShaderParameter("has_body_bounds", false);
        if (coastalSurf && terrainTexture is not null)
        {
            material.SetShaderParameter("terrain_height_tex", terrainTexture);
            material.SetShaderParameter("terrain_bounds", terrainBounds);
            material.SetShaderParameter("has_terrain_height", true);
        }
        else
        {
            material.SetShaderParameter("has_terrain_height", false);
        }
        material.SetShaderParameter("ocean_mode", true);
        material.RenderPriority = VistaOceanRenderPriority;

        float height = body.BaseHeight - 0.1f;
        Vector3 centre = bounds.GetCenter();
        TerrainMesh oceanMesh = coastalSurf
            ? Engine_WaterMesh.BuildVistaOcean(
                height, centre.X, centre.Z, VistaOceanHalfExtent, oceanGrid, authoredBodies)
            : Engine_GhfTerrain.BuildMesh(new GhfHeights
            {
                Width = 2,
                Height = 2,
                Values = new[] { height, height, height, height },
                MinHeight = height,
                MaxHeight = height,
                OriginX = centre.X - VistaOceanHalfExtent,
                OriginZ = centre.Z - VistaOceanHalfExtent,
                Spacing = VistaOceanHalfExtent * 2f,
            });

        var node = new MeshInstance3D
        {
            Name = VistaOceanNodeName,
            Mesh = Engine_LevelMesh.ToArrayMesh(oceanMesh, VistaOceanNodeName, recordOccluder: false),
            MaterialOverride = material,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        node.SetMeta(VistaOceanBaseHeightMeta, body.BaseHeight);
        container.AddChild(node);
        GD.Print($"[water] {level}: vista ocean at {height:0.###} from {waterPath}, ±{VistaOceanHalfExtent} around ({centre.X:0.#}, {centre.Z:0.#})");
    }

    private static void ApplyWaterTheme(Node3D root, WaterTheme theme)
    {
        Node3D? water = root.GetNodeOrNull<Node3D>(WaterNodePath);
        if (water is null)
        {
            return;
        }

        // By index: GetChildren() is a Godot Array, a finalizable handle per atmosphere tick.
        for (int i = 0, count = water.GetChildCount(); i < count; i++)
        {
            if (water.GetChild(i) is MeshInstance3D mesh &&
                mesh.MaterialOverride is ShaderMaterial material)
            {
                if (material.HasMeta(Engine_ClassicWater.Meta))
                {
                    Engine_ClassicWater.Apply(material, theme);
                }
                else
                {
                    Engine_WaterMaterial.Apply(material, theme);
                }
            }
        }

        ApplyVistaOceanGate(water, theme);
    }

    /// <summary>
    /// Every .mist the .engine_level states (type 32, `sub_82AB99F8` per record), into one
    /// `Mist` container. A file whose count is zero states no volume.
    /// </summary>
    private static bool AddMist(
        LevelEntry level,
        StatedWorld stated,
        Func<string, byte[]?>? source,
        Node3D root)
    {
        if (!Engine.IsEditorHint())
        {
            Engine_ModernMist.SetLevelVolumes(null);
        }

        // Under classic the mist is the title's own (Engine_ClassicMist, the guest's volumes on
        // its shaders), and every title shader is fog_disabled: Godot's volumes would only cost.
        if (source is null || Refii.Core.Engine_RendererMode.ClassicActive)
        {
            return false;
        }

        var runtimeVolumes = new List<MistVolume>();
        Node3D? container = Engine.IsEditorHint() ? new Node3D { Name = "Mist" } : null;
        int emitted = 0;
        int records = 0;

        foreach (string mistPath in stated.Mist)
        {
            byte[]? bytes = source(mistPath);
            if (bytes is null || bytes.Length <= 8)
            {
                continue;
            }

            if (!Engine_MistFile.TryParse(bytes, out MistScene scene, out string why))
            {
                GD.Print($"[mist] {level}: {mistPath}: {why}");
                continue;
            }

            records += scene.Volumes.Count;
            for (int i = 0; i < scene.Volumes.Count; i++)
            {
                MistVolume vol = scene.Volumes[i];

                float sizeX = MathF.Abs(vol.BoxSize[0]);
                float sizeY = MathF.Abs(vol.BoxSize[1]);
                float sizeZ = MathF.Abs(vol.BoxSize[2]);
                if (sizeX < 0.01f && sizeY < 0.01f && sizeZ < 0.01f)
                {
                    continue;
                }

                if (container is not null)
                {
                    float centreX = vol.BoxMin[0] + vol.BoxSize[0] * 0.5f;
                    float centreY = vol.BoxMin[1] + vol.BoxSize[1] * 0.5f;
                    float centreZ = vol.BoxMin[2] + vol.BoxSize[2] * 0.5f;

                    var material = new FogMaterial();
                    material.Density = vol.Density;
                    material.EdgeFade = 0.22f;
                    material.Albedo = Refii.Lighting.Engine_LightColour.ForGodot(
                        new Color(vol.Colour[0], vol.Colour[1], vol.Colour[2]));
                    material.Emission = Refii.Lighting.Engine_LightColour.ForGodot(
                        new Color(vol.Colour[0] * 0.25f, vol.Colour[1] * 0.25f, vol.Colour[2] * 0.25f));
                    if (vol.Falloff > 0f)
                    {
                        material.HeightFalloff = vol.Falloff;
                    }

                    var fog = new FogVolume
                    {
                        Name = $"MistVolume{emitted}",
                        Position = new Vector3(centreX, centreY, centreZ),
                        Size = new Vector3(sizeX, sizeY, sizeZ),
                        Shape = RenderingServer.FogVolumeShape.Box,
                        Material = material,
                    };

                    container.AddChild(fog);
                }
                else
                {
                    runtimeVolumes.Add(vol);
                }
                emitted++;
                GD.Print($"[mist] volume {i}: min=({vol.BoxMin[0]:0.#},{vol.BoxMin[1]:0.#},{vol.BoxMin[2]:0.#}) " +
                    $"size=({vol.BoxSize[0]:0.#},{vol.BoxSize[1]:0.#},{vol.BoxSize[2]:0.#}) density={vol.Density:0.####} " +
                    $"colour=({vol.Colour[0]:0.00},{vol.Colour[1]:0.00},{vol.Colour[2]:0.00}) falloff={vol.Falloff:0.###} recip={vol.Reciprocal:0.###}");
            }
        }

        if (emitted == 0)
        {
            container?.QueueFree();
            return false;
        }

        if (container is not null)
        {
            root.AddChild(container);
            container.Owner = root;
            BakedMist = container;

            foreach (Node child in container.GetChildren())
            {
                child.Owner = root;
            }
        }
        else
        {
            BakedMist = null;
            Engine_ModernMist.SetLevelVolumes(runtimeVolumes);
        }

        GD.Print(
            $"[mist] {level}: {emitted} volume(s) from {records} record(s) in {stated.Mist.Count} stated file(s)");

        return true;
    }

}
