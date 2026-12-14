using System;
using System.Collections.Generic;
using System.Diagnostics;
using Godot;
using Refii.Models;

namespace Refii.Level;

public partial class Engine_PropStreamer
{

    public override void _Process(double delta)
    {
    	using var _framePhase = Refii.Core.Engine_FramePhases.Measure("propstreamer");
        if (!Enabled)
        {
            return;
        }

        Engine_PropFade.Tick();
        Engine_PropFarShading.Tick(Refii.Core.Engine_Views.Primary(GetViewport()?.GetCamera3D()));

        long drainFrom = System.Diagnostics.Stopwatch.GetTimestamp();
        DrainVertexBakes();
        Refii.Core.Engine_FramePhases.Record("props.drain",
            (System.Diagnostics.Stopwatch.GetTimestamp() - drainFrom) * 1000.0 / System.Diagnostics.Stopwatch.Frequency, plot: false);
        _watch.Restart();

        double budget = (Engine.IsEditorHint() || Engine_LevelScene.ForceEditorMode) ? 16.0 : MillisecondsPerFrame;
        int maxStepsPerTick = Refii.Core.Engine_ServerSyncs.LoadCoverActive
            ? 1024
            : (budget > DefaultMsPerFrame ? 140 : 48);
        int stepsThisTick = 0;
        bool poolDone = _prefetch is null || _prefetch.IsComplete;
        int untouched = 0;
        while (_remaining.Count != 0 && untouched < _remaining.Count)
        {
            if (_scan >= _remaining.Count)
            {
                _scan = 0;
            }

            GeometryInstance3D instance = _remaining[_scan];

            // Hidden props are streamed too: a placed prop is load work, done before control is
            // handed over, not deferred until a layer activates or a twin is shown mid-play.
            // Only what the guest creates later (a spawn, a quest object) arrives on demand,
            // through `EnsureStreamed`.
            bool settled = !GodotObject.IsInstanceValid(instance);
            if (!settled)
            {
                string path = _remainingPaths[_scan];
                bool peeked = TryPeek(path, out ArrayMesh? ready, out bool knownFailure);
                if (peeked && !knownFailure && !Refii.Models.Engine_ClassicMaterial.MeshSettled(ready))
                {
                    // Loaded, its classic shaders still compiling on the pool: it waits its
                    // turn rather than stall this frame on the compile (Engine_ClassicMaterial.MeshSettled).
                }
                else if (peeked)
                {
                    long stepFrom = System.Diagnostics.Stopwatch.GetTimestamp();
                    TimeSpan stepPause = GC.GetTotalPauseDuration();
                    Step(instance, ready, knownFailure);
                    stepsThisTick++;
                    long stepTicks = System.Diagnostics.Stopwatch.GetTimestamp() - stepFrom;
                    Refii.Core.Engine_LoadTimeline.Add(Refii.Core.Engine_LoadTimeline.Category.PropStep, stepTicks);
                    double stepMs = stepTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                    Refii.Core.Engine_FramePhases.Record("props.step", stepMs, plot: false);
                    if (stepMs > 8.0 && _slowStepsLogged++ < 48)
                    {
                        GD.Print($"[props] one step took {stepMs:0.0} ms on the main thread " +
                            $"(gc pause {(GC.GetTotalPauseDuration() - stepPause).TotalMilliseconds:0.0}) " +
                            $"(resolve {_stepResolveMs:0.0}, multimesh {_stepMultiMs:0.0}, bounds {_stepBoundsMs:0.0}, assign {_stepAssignMs:0.0}, bake {_stepBakeMs:0.0}, range {_stepRangeMs:0.0}, " +
                            $"sway {_stepSwayMs:0.0} [merge wait {_stepMergeWaitMs:0.0}, build {_stepMergeBuildMs:0.0}], light {_stepLightMs:0.0} [{Refii.Lighting.Engine_LevelBakedLighting.LastLightSplit}]): {path}");
                    }

                    settled = true;
                }
                else if (poolDone && _requeueRounds < RequeueRounds)
                {
                    // NOT INLINE. The fallback decoded the prop on the main thread — a single
                    // Step measured 172 ms in the market, the hitch a player feels as stutter.
                    // Everything the pool missed goes back to it once; only what it still
                    // cannot deliver is decoded here.
                    ++_requeueRounds;
                    var again = new List<string>(_remaining.Count);
                    var hiddenAgain = new List<string>();
                    for (int i = 0; i < _remaining.Count; ++i)
                    {
                        GeometryInstance3D pending = _remaining[i];
                        if (!GodotObject.IsInstanceValid(pending))
                        {
                            continue;
                        }

                        if (pending.Visible)
                        {
                            again.Add(_remainingPaths[i]);
                        }
                        else
                        {
                            hiddenAgain.Add(_remainingPaths[i]);
                        }
                    }

                    if (hiddenAgain.Count != 0)
                    {
                        again.AddRange(hiddenAgain);
                    }

                    _prefetch = PrefetchModels(again, () => _prefetchStop);
                    PublishProgress();
                    return;
                }
                else if (poolDone)
                {
                    // Last resort: load on the main thread, after RequeueRounds prefetch rounds,
                    // and log slow loads by path.
                    long from = System.Diagnostics.Stopwatch.GetTimestamp();
                    Step(instance, null, false);
                    stepsThisTick++;
                    long syncLoadTicks = System.Diagnostics.Stopwatch.GetTimestamp() - from;
                    Refii.Core.Engine_LoadTimeline.Add(Refii.Core.Engine_LoadTimeline.Category.PropSyncLoad, syncLoadTicks);
                    double ms = syncLoadTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                    Refii.Core.Engine_FramePhases.Record("props.sync_load", ms, plot: true);
                    if (ms > 4.0 && _syncLoadsLogged++ < 24)
                    {
                        GD.Print($"[props] loaded on the main thread in {ms:0.0} ms after {RequeueRounds} prefetch rounds: {path}");
                    }

                    settled = true;
                }
            }

            if (settled)
            {
                string settledPath = _remainingPaths[_scan];
                _remaining.RemoveAt(_scan);
                _remainingPaths.RemoveAt(_scan);
                ReleaseModelRef(settledPath, null);
                _done++;
                untouched = 0;
            }
            else
            {
                _scan++;
                untouched++;
            }

            if (stepsThisTick >= maxStepsPerTick || _watch.Elapsed.TotalMilliseconds >= budget)
            {
                PublishProgress();
                return;
            }
        }

        if (_remaining.Count != 0)
        {
            PublishProgress();
            return;
        }

        PublishProgress();

        // Keep processing until every bake has drained, every ambient variant is bound,
        // and the last arrival has dithered in.
        if (_bakesInFlight != 0 || _ambientRetries.Count != 0 || Engine_PropFade.Fading)
        {
            return;
        }

        SetProcess(false);

        if (!_reported)
        {
            _reported = true;
            GD.Print($"[props] bakes applied={_bakeApplied} (texture={_bakeTextured}) misfit={_bakeMisfit} keyless={_bakeKeyless}" +
                (Refii.Lighting.Engine_LevelBakedLighting.VertexBakeSamples > 0
                    ? $" vertexBake mean={Refii.Lighting.Engine_LevelBakedLighting.VertexBakeSum / Refii.Lighting.Engine_LevelBakedLighting.VertexBakeSamples:0.000} max={Refii.Lighting.Engine_LevelBakedLighting.VertexBakeMax:0.000} over {Refii.Lighting.Engine_LevelBakedLighting.VertexBakeSamples} vertices"
                    : ""));

            if (_keylessByModel.Count != 0)
            {
                var worst = new List<KeyValuePair<string, int>>(_keylessByModel);
                worst.Sort((a, b) => b.Value.CompareTo(a.Value));
                var line = new System.Text.StringBuilder("[props] keyless by model:");
                for (int i = 0; i < worst.Count && i < 16; i++)
                {
                    line.Append($" {worst[i].Key}x{worst[i].Value}");
                }

                if (worst.Count > 16)
                {
                    line.Append($" (+{worst.Count - 16} more models)");
                }

                GD.Print(line.ToString());
            }
            GD.Print($"[props] streamed {_loaded} model(s)" +
                (_failed == 0
                    ? string.Empty
                    : $", {_failed} failed ({_absent} absent from every bank, " +
                      $"{_undecodable} present but would not decode, {_headerOnly} header-only" +
                      " — no body in any bank, so the guest's composite bank drops the name and" +
                      " the retail game draws nothing for them either)"));
        }
    }

    /// <summary>
    /// Swaps in a per-placement copy of the mesh carrying the level's AUTHORED per-vertex bake,
    /// when this placement has one and it fits.
    ///
    /// This is the guest's highest-priority lighting mode and it is real shipped data: 586 of
    /// them for this region, every one resolvable to a placement. It outranks the probe field,
    /// so the mode flag is raised to 3 and the probe sample the node is also carrying goes
    /// unused — matching the guest, which picks one mode per instance rather than blending.
    /// </summary>
    private void ApplyVertexBake(MeshInstance3D node, ArrayMesh mesh)
    {
        // HasMeta first — a nil default makes `GetMeta` take its ERR_FAIL path rather than return
        // the fallback, and most nodes reaching here carry no bake key at all.
        if (!node.HasMeta(Refii.Lighting.Engine_LevelBakedLighting.BakeKeyMeta))
        {
            // No bake key at all. If the probe sample also failed this node renders at mode 0 —
            // flat global ambient, the blue-grey slab in every dawn screenshot. Aggregated by
            // model rather than naming the first eight: the summary needs the SHAPE of the
            // population (which models, how many of each) to say which appender is dropping
            // keys, and eight arbitrary names could not.
            _bakeKeyless++;
            string keylessModel = node.GetMeta(ModelPathMeta, string.Empty).AsString();
            int slash = keylessModel.LastIndexOf('/');
            string leaf = slash >= 0 ? keylessModel[(slash + 1)..] : keylessModel;
            _keylessByModel.TryGetValue(leaf, out int seen);
            _keylessByModel[leaf] = seen + 1;

            return;
        }

        Variant stored = node.GetMeta(Refii.Lighting.Engine_LevelBakedLighting.BakeKeyMeta);
        ulong key = 0;
        if (stored.VariantType == Variant.Type.String)
        {
            string s = stored.AsString();
            if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                s = s[2..];
            }
            ulong.TryParse(s, System.Globalization.NumberStyles.HexNumber, null, out key);
        }
        else if (stored.VariantType == Variant.Type.Int)
        {
            key = (ulong)stored.AsInt64();
        }

        if (key == 0)
        {
            return;
        }

        string gdbPath = GetMeta(
            Refii.Lighting.Engine_LevelBakedLighting.LevelGdbMeta, string.Empty).AsString();

        // Built on a worker: the bake's per-vertex colours in the shared mesh's order. The
        // node shows the shared mesh unbaked until they land; the fallbacks and the accounting
        // run in the completion on the main thread.
        ulong nodeId = node.GetInstanceId();
        string bakePath = node.GetMeta(ModelPathMeta, string.Empty).AsString();
        ++_bakesInFlight;
        IncrementModelRef(bakePath);
        _retirementWorkers.TryQueue(() =>
        {
            Color[][]? built = null;
            Refii.Lighting.LightmapContainer? container = null;
            try
            {
                // On the worker: resolving the container parses the level's .lmp on first call.
                container = Refii.Lighting.Engine_LevelBakedLighting.ContainerFor(gdbPath);
                built = Refii.Lighting.Engine_LevelBakedLighting.TryBuildVertexColours(container, key, mesh);
            }
            catch (Exception e)
            {
                GD.PushWarning($"[props] vertex bake failed: {e.GetType().Name}: {e.Message}");
            }

            _retirementWorkers.TryPublish(() => _bakeCompletions.Enqueue((nodeId, container, key, mesh, built, bakePath)));
        });
    }

    private void DrainVertexBakes()
    {
        long drainStart = System.Diagnostics.Stopwatch.GetTimestamp();
        double drainLimit = DrainMilliseconds(MillisecondsPerFrame) * System.Diagnostics.Stopwatch.Frequency / 1000.0;

        // Ambient variants that waited for their shader's compile: asked again, each once a frame.
        for (int pending = _ambientRetries.Count; pending > 0; pending--)
        {
            (ulong id, int ambient, Texture2D? lightmap, int[]? bakeStarts) = _ambientRetries.Dequeue();
            if (GodotObject.InstanceFromId(id) is MeshInstance3D retry && GodotObject.IsInstanceValid(retry) &&
                !ApplyClassicAmbient(retry, ambient, lightmap, bakeStarts))
            {
                _ambientRetries.Enqueue((id, ambient, lightmap, bakeStarts));
            }
        }

        int held = 0, queued = _bakeCompletions.Count;
        while (held < queued && _bakeCompletions.TryDequeue(out (ulong NodeId, Refii.Lighting.LightmapContainer? Container, ulong Key, ArrayMesh Mesh, Color[][]? Baked, string Path) done))
        {
            if (!Refii.Models.Engine_ClassicMaterial.MeshSettled(done.Mesh))
            {
                // Its shaders are still compiling: the completion waits a frame (see MeshSettled).
                _bakeCompletions.Enqueue(done);
                ++held;
                continue;
            }
            --_bakesInFlight;
            if (GodotObject.InstanceFromId(done.NodeId) is not MeshInstance3D node ||
                !GodotObject.IsInstanceValid(node))
            {
                ReleaseModelRef(done.Path, done.Mesh);
                continue;
            }

            long itemFrom = System.Diagnostics.Stopwatch.GetTimestamp();
            TimeSpan itemPause = GC.GetTotalPauseDuration();
            _finishSwapMs = _finishAmbientMs = 0;
            FinishVertexBake(node, done.Container, done.Key, done.Mesh, done.Baked);
            ReleaseModelRef(done.Path, done.Mesh);
            double finishMs = Ms(itemFrom);

            // The bake mode the shader reads rides the instance parameters, which were set
            // when the shared mesh went up: set again now the mode is known.
            long lightFrom = System.Diagnostics.Stopwatch.GetTimestamp();
            Refii.Lighting.Engine_LevelBakedLighting.ApplyInstanceLighting(
                node, RegionLighting(), staticProp: true);
            double lightMs = Ms(lightFrom);
            Refii.Lighting.Engine_GiRefresh.StaticGeometryArrived(node);
            Refii.Core.Engine_LoadTimeline.Add(Refii.Core.Engine_LoadTimeline.Category.PropBake,
                System.Diagnostics.Stopwatch.GetTimestamp() - itemFrom);

            // The budget below can only stop the next item, so a single slow apply is logged
            // with its mesh/light split.
            if (finishMs + lightMs > 8.0 && _slowDrainsLogged++ < 48)
            {
                GD.Print($"[props] one bake applied in {finishMs + lightMs:0.0} ms " +
                    $"(gc pause {(GC.GetTotalPauseDuration() - itemPause).TotalMilliseconds:0.0}) " +
                    $"(mesh {finishMs:0.0} = swap {_finishSwapMs:0.0} + classic ambient {_finishAmbientMs:0.0} [{_ambientSplit}], light {lightMs:0.0} [{Refii.Lighting.Engine_LevelBakedLighting.LastLightSplit}]): " +
                    node.GetMeta(ModelPathMeta, string.Empty).AsString());
            }

            // The rest wait a frame. A prop shows its shared mesh until its own bake lands,
            // which is what it was already doing while the bake was being built.
            if (System.Diagnostics.Stopwatch.GetTimestamp() - drainStart >= drainLimit)
            {
                return;
            }
        }
    }

    private void FinishVertexBake(MeshInstance3D node, Refii.Lighting.LightmapContainer? container, ulong key, ArrayMesh mesh, Color[][]? baked)
    {

        if (baked is not null)
        {
            long swapFrom = System.Diagnostics.Stopwatch.GetTimestamp();
            // The colours into the shared texture; each surface's start inside the block is its material's.
            int bakeBase = Refii.Models.Engine_ClassicVertexBakes.Add(baked);
            var bakeStarts = new int[baked.Length];
            for (int s = 1; s < baked.Length; s++)
            {
                bakeStarts[s] = bakeStarts[s - 1] + baked[s - 1].Length;
            }
            node.SetMeta(BakeBaseMeta, bakeBase);
            node.SetMeta(Refii.Lighting.Engine_LevelBakedLighting.BakeModeMeta, 3);
            ++_bakeApplied;
            _finishSwapMs = Ms(swapFrom);
            // The title's shader for a vertex-baked instance is the AMB1 pair, reading the bake
            // as its vertex colour: here from the placement's block of the shared texture.
            if (Refii.Core.Engine_RendererMode.ClassicActive)
            {
                long ambientFrom = System.Diagnostics.Stopwatch.GetTimestamp();
                long f0 = Refii.Models.Engine_ClassicMaterial.AmbientFindTicks, c0 = Refii.Models.Engine_ClassicMaterial.AmbientComposeTicks,
                    d0 = Refii.Models.Engine_ClassicMaterial.AmbientDuplicateTicks, b0 = Refii.Models.Engine_ClassicMaterial.AmbientBindTicks;
                if (!ApplyClassicAmbient(node, 1, null, bakeStarts))
                {
                    _ambientRetries.Enqueue((node.GetInstanceId(), 1, null, bakeStarts));
                }
                _finishAmbientMs = Ms(ambientFrom);
                double k = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                _ambientSplit = $"find {(Refii.Models.Engine_ClassicMaterial.AmbientFindTicks - f0) * k:0.0}, compose {(Refii.Models.Engine_ClassicMaterial.AmbientComposeTicks - c0) * k:0.0}, " +
                    $"duplicate {(Refii.Models.Engine_ClassicMaterial.AmbientDuplicateTicks - d0) * k:0.0}, bind {(Refii.Models.Engine_ClassicMaterial.AmbientBindTicks - b0) * k:0.0}";
            }
            return;
        }

        // THE TEXTURE BAKE — the amb3 path, building interiors. One 64x64 per object in the
        // .lmp, served from the region atlas with a per-instance rect; the UVs are the mesh's
        // own TexUV2 channel. Vertex bake outranks it, matching the guest's packet ctor
        // (`sub_82219978`: mode 1, else 3, else 2) — for this key the maps are disjoint anyway.
        if (Refii.Lighting.Engine_LevelBakedLighting.TryGetObjectLightmapRect(
                container, key, out Godot.Rect2 rect))
        {
            node.SetInstanceShaderParameter("lightmap_rect",
                new Godot.Vector4(rect.Position.X, rect.Position.Y, rect.Size.X, rect.Size.Y));
            node.SetMeta(Refii.Lighting.Engine_LevelBakedLighting.BakeModeMeta, 4);
            ++_bakeApplied;
            ++_bakeTextured;
            // The AMB3 pair with this object's own lightmap bound, as the title binds it
            // (`sub_82225100`, sampler 3) — one texture per drawable, no atlas.
            Texture2D? objectLightmap = Refii.Lighting.Engine_LevelBakedLighting.ObjectLightmapTexture(container, key);
            if (!ApplyClassicAmbient(node, 3, objectLightmap, null))
            {
                _ambientRetries.Enqueue((node.GetInstanceId(), 3, objectLightmap, null));
            }
            return;
        }

        // NO THIRD RUNG. The .lmp's 48-byte blocks are a precomputed PROBE RESULT the title
        // reads for skinned models only (`sub_82219178` 0x8221920c, `*(model+100) == 1`); a
        // static with neither stream nor texture is Amb 0, flat ambient (`sub_82219978`), and
        // one with PRT data takes the probe field at its position — the sample the build stored.

        if (_bakeMisfit++ < 8)
        {
            // THE TWO COUNTS, because "misfit" alone cannot distinguish a bake authored for a
            // DIFFERENT model (counts a world apart) from a splitting detail (counts a few
            // vertices apart) — the facade eight have sat unexplained for exactly this lack.
            int bakeLength = container is not null &&
                container.VertexBakes.TryGetValue(key, out uint[]? colours)
                ? colours.Length
                : -1;
            int meshTotal = mesh.GetMeta(
                Refii.Models.Engine_MdlMesh.SourceVertexTotalMeta, default) is
                { VariantType: Godot.Variant.Type.Int } totalMeta
                ? totalMeta.AsInt32()
                : -1;
            GD.Print($"[props] BAKE MISFIT: key=0x{key:X16} bake={bakeLength} " +
                $"model_verts={meshTotal} '{node.Name}' model=" +
                $"'{node.GetMeta(ModelPathMeta, string.Empty).AsString()}'");
        }
    }

    /// <summary>
    /// Under the classic renderer, re-keys this instance's surfaces to the ambient source the
    /// title would pick for it, as per-surface overrides over the shared material; with
    /// <paramref name="bakeStarts"/> the vertex bake's pair (Engine_ClassicMaterial.WithVertexBake)
    /// and the placement's block named on the node. False when a pair's shader is still
    /// compiling: nothing is applied, the caller asks again.
    /// </summary>
    private static bool ApplyClassicAmbient(MeshInstance3D node, int ambient, Texture2D? lightmap, int[]? bakeStarts)
    {
        if (!Refii.Models.Engine_ClassicMaterial.Active || node.Mesh is null)
        {
            return true;
        }
        int surfaces = node.Mesh.GetSurfaceCount();
        Refii.Models.Engine_ClassicMaterial.AmbientPending = false;
        var variants = new ShaderMaterial?[surfaces];
        for (int i = 0; i < surfaces; i++)
        {
            if (node.Mesh.SurfaceGetMaterial(i) is not ShaderMaterial shared ||
                !shared.HasMeta(Refii.Models.Engine_ClassicMaterial.ClassicMeta) ||
                shared.GetMeta(Refii.Models.Engine_ClassicMaterial.FamilyMetaName, string.Empty).AsString() == "TREEMATERIAL")
            {
                // A tree keeps its AMB2 pair whatever the placement baked (`sub_822092B0`).
                continue;
            }
            variants[i] = bakeStarts is not null && i < bakeStarts.Length
                ? Refii.Models.Engine_ClassicMaterial.WithVertexBake(shared, bakeStarts[i])
                : Refii.Models.Engine_ClassicMaterial.WithAmbient(shared, ambient, lightmap);
        }
        // A variant whose shader is still compiling: nothing is applied, the caller asks again.
        if (Refii.Models.Engine_ClassicMaterial.AmbientPending)
        {
            Refii.Models.Engine_ClassicMaterial.AmbientPending = false;
            return false;
        }
        for (int i = 0; i < surfaces; i++)
        {
            if (variants[i] is { } variant)
            {
                node.SetSurfaceOverrideMaterial(i, variant);
            }
        }
        // After the overrides: an instance parameter needs a material that declares it.
        if (bakeStarts is not null && node.HasMeta(BakeBaseMeta))
        {
            node.SetInstanceShaderParameter(Refii.Models.Engine_ClassicVertexBakes.BaseUniform,
                node.GetMeta(BakeBaseMeta).AsInt32());
        }
        return true;
    }

    private void Step(GeometryInstance3D instance, ArrayMesh? ready, bool knownFailure)
    {
        string path = string.Empty;

        try
        {
            if (!GodotObject.IsInstanceValid(instance))
            {
                return;
            }

            path = instance.GetMeta(ModelPathMeta).AsString();

            bool present;
            string why;
            ArrayMesh? mesh = ready;
            _stepResolveMs = 0.0;
            _stepMultiMs = 0.0;
            _stepBoundsMs = 0.0;
            if (mesh is null && !knownFailure)
            {
                long tr = System.Diagnostics.Stopwatch.GetTimestamp();
                mesh = Resolve(path, out present, out why);
                _stepResolveMs = Ms(tr);
            }
            else
            {
                (present, why) = FailureOf(path);
            }

            if (mesh is null)
            {
                _failed++;

                // WHICH failure, not just that there was one. "Absent" means the path we
                // asked for is in no bank — an index that synthesised a name by convention
                // rather than reading one, which is a different defect from a model that is
                // there and will not decode. The two were indistinguishable and the counts
                // got attributed to the parser.
                bool headerOnly = IsHeaderOnly(path);
                if (headerOnly)
                {
                    _headerOnly++;
                }
                else if (present)
                {
                    _undecodable++;
                }
                else
                {
                    _absent++;
                }

                if (_failed <= 32)
                {
                    GD.Print(headerOnly
                        ? $"[props] header only, the retail game draws nothing for it either ({why}): {path}"
                        : $"[props] stream failed ({(present ? why : "absent from every bank")}): {path}");
                }

                return;
            }

            if (instance is MultiMeshInstance3D multi && multi.Multimesh is not null)
            {
                long tm = System.Diagnostics.Stopwatch.GetTimestamp();
                multi.Multimesh.Mesh = mesh;
                _stepMultiMs = Ms(tm);
                tm = System.Diagnostics.Stopwatch.GetTimestamp();

                // The provisional bounds give way to the union of every instance's transformed
                // mesh box. ONE buffer read, not a transform read per instance: each is a
                // round trip to the rendering server. A collapsed (hidden) instance measures
                // as a point; `Engine_LevelProps.CoverInstance` widens for it when it is shown.
                int count = multi.Multimesh.InstanceCount;
                if (Engine_PropShadow.StatedTransforms(multi.Multimesh) is { } stated)
                {
                    // From the build's own record: no buffer read, no render-thread sync.
                    Aabb local = mesh.GetAabb();
                    Aabb bounds = default;
                    bool hasValid = false;
                    for (int i = 0; i < count; i++)
                    {
                        if (stated[i].Basis.X.LengthSquared() <= 1e-12f)
                        {
                            continue;
                        }

                        Aabb box = stated[i] * local;
                        bounds = !hasValid ? box : bounds.Merge(box);
                        hasValid = true;
                    }

                    if (!hasValid && count > 0)
                    {
                        bounds = new Aabb(stated[0].Origin, Vector3.Zero);
                    }

                    Refii.Core.Engine_InstanceUpdates.Note(Refii.Core.Engine_InstanceUpdates.Source.PropBounds);
                    multi.Multimesh.CustomAabb = ComputeTightBatchBounds(bounds, SwaysInWind(mesh));
                    multi.SetMeta(ExactBoundsMeta, true);
                    count = 0;
                }

                if (count > 0 && _readbacksLogged++ < 8)
                {
                    GD.Print($"[props] batch bounds read back from the render thread ({count} instance(s), " +
                        $"{(Engine_PropShadow.HasRecord(multi.Multimesh) ? "record length differs" : "no record")}): {path}");
                }
                float[] buffer = count > 0 ? Refii.Core.Engine_ServerSyncs.Buffer(multi.Multimesh) : Array.Empty<float>();
                int stride = count > 0 ? buffer.Length / count : 0;
                if (stride >= 12)
                {
                    Aabb local = mesh.GetAabb();
                    Aabb bounds = default;
                    bool hasValid = false;
                    for (int i = 0; i < count; i++)
                    {
                        int o = i * stride;
                        var placed = new Transform3D(
                            new Vector3(buffer[o], buffer[o + 4], buffer[o + 8]),
                            new Vector3(buffer[o + 1], buffer[o + 5], buffer[o + 9]),
                            new Vector3(buffer[o + 2], buffer[o + 6], buffer[o + 10]),
                            new Vector3(buffer[o + 3], buffer[o + 7], buffer[o + 11]));
                        if (placed.Basis.X.LengthSquared() <= 1e-12f)
                        {
                            continue;
                        }

                        Aabb box = placed * local;
                        bounds = !hasValid ? box : bounds.Merge(box);
                        hasValid = true;
                    }

                    if (!hasValid && count > 0 && stride >= 12)
                    {
                        bounds = new Aabb(new Vector3(buffer[3], buffer[7], buffer[11]), Vector3.Zero);
                    }

                    Refii.Core.Engine_InstanceUpdates.Note(Refii.Core.Engine_InstanceUpdates.Source.PropBounds);
                    multi.Multimesh.CustomAabb = ComputeTightBatchBounds(bounds, SwaysInWind(mesh));
                    multi.SetMeta(ExactBoundsMeta, true);
                }
                Refii.Entities.Engine_StaticWorldRegistry.OnMultiMeshLoaded(multi);
                _stepBoundsMs = Ms(tm);
            }
            else if (instance is MeshInstance3D single)
            {
                long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                single.Mesh = mesh;
                _stepAssignMs = Ms(t0);
                long t1 = System.Diagnostics.Stopwatch.GetTimestamp();

                // A VERTEX BAKE IS A PRIVATE COPY OF THE MESH, and only the fable model reads it: under
                // the unified model the shader multiplies the bake by `1 - fable_unified` = 0
                // (`fable_ambient`). Built anyway, it gave every baked prop a mesh of its own, and
                // Godot merges neighbouring draws into one instanced draw only when they share
                // mesh and material (`_fill_render_list`, equal sort keys) — so no two copies of a
                // model ever merged. The lighting model is fixed for the run.
                // In Editor mode, skip private mesh clones to keep RAM lean and UI responsive.
                if (!Engine.IsEditorHint() && !Engine_LevelScene.ForceEditorMode && !Refii.Lighting.Engine_LightingFrame.ModernModel)
                {
                    ApplyVertexBake(single, mesh);
                }

                _stepBakeMs = Ms(t1);
            }

            bool attachedCloth = false;
            if (instance is MeshInstance3D clothSingle &&
                !Engine.IsEditorHint() &&
                !Engine_LevelScene.ForceEditorMode &&
                Refii.Physics.Engine_PhysicsIndex.HasCloth(path))
            {
                attachedCloth = Refii.Physics.Engine_ClothBody.Attach(clothSingle, clothSingle.Mesh, new[] { path }) is not null;
            }

            long t2 = System.Diagnostics.Stopwatch.GetTimestamp();
            ApplyVisibilityRange(instance, mesh, 1f, out float perPlantDrawDist);
            bool upgradedToIndirect = false;
            if (instance is MultiMeshInstance3D indirectCandidate &&
                indirectCandidate.HasMeta(Engine_LevelProps.IndirectFoliageEligibleMeta) &&
                Engine_PropShadow.StatedTransforms(indirectCandidate.Multimesh) is { } statedLocal)
            {
                float[]? stagedSlots = Engine_GpuIndirectFoliage.ConsumeStagedBuffer(indirectCandidate.Multimesh);
                upgradedToIndirect = Engine_GpuIndirectFoliage.TryUpgradeBatch(
                        indirectCandidate, mesh, statedLocal, stagedSlots, perPlantDrawDist,
                        indirectCandidate.Name.ToString());
                if (!upgradedToIndirect)
                {
                    GD.PushWarning($"[indirect-foliage] upgrade failed for {indirectCandidate.Name} ({statedLocal.Length} instances); falling back to static MultiMesh.");
                }
            }
            RegisterStaticHiZProp(instance, mesh, path, upgradedToIndirect);
            Refii.Models.Engine_ClassicBillboards.Register(instance, mesh);
            Engine_TreeCards.Register(instance, mesh);
            Engine_PropFarShading.Register(instance, mesh);
            if (instance is MeshInstance3D displaced && displaced.HasMeta(RecordMeta))
            {
                uint displacedRecord = (uint)displaced.GetMeta(RecordMeta).AsInt64();
                if (!Refii.Models.Engine_ClassicDisplacement.AdoptRecord(displacedRecord, displaced, mesh))
                {
                    Refii.Fx.Engine_DisplacementMeshes.Adopt(displacedRecord, displaced, mesh);
                }
            }
            _stepRangeMs = Ms(t2);

            // A SWAYING PLANT CASTS NO SUN SHADOW. Its leaf cards are alpha-tested slivers
            // under a wind bend, sub-texel in the shadow cascades — what they cast is not a
            // shadow but temporal noise that FLASHES across themselves and the ground as the
            // bend moves. The guest never had this: its foliage cast nothing (the sun shadow
            // is the remaster's). Trees are unaffected — they do not sway (mode 2 holds still
            // until treematerial exists) and their canopy shadows are stable and worth having.
            long t3 = System.Diagnostics.Stopwatch.GetTimestamp();
            Refii.Entities.Engine_ShadowProxy.TakeMergeTimes();
            if (Refii.Models.Engine_ClassicMaterial.Active)
            {
                // Under classic Godot's lights cast nothing; the guest's casters go into the
                // cascades' own scene, as the node was marked when it was built.
                Refii.Models.Engine_ClassicCasters.Register(instance);
            }
            else if (instance.CastShadow == GeometryInstance3D.ShadowCastingSetting.ShadowsOnly)
            {
                // Already cast-only — a tree's `_shadow` model. Every hand-off below turns the
                // node's own casting Off so something else can cast for it, and Off on a
                // shadows-only node would make it drawn and not casting.
            }
            else if (SwaysInWind(mesh) || Refii.Models.Engine_ClassicCasters.NeverCasts(instance))
            {
                // A swaying plant, or a prop the guest states casts nothing.
                Refii.Lighting.Engine_ShadowReach.Exclude(instance);
                if (SwaysInWind(mesh))
                {
                    instance.Layers &= ~Refii.Level.Engine_ReflectionLayer.Mask;
                }
            }
            else if (instance is MultiMeshInstance3D castingBatch)
            {
                // After the visibility range above, which the twin copies.
                Engine_PropShadow.Attach(castingBatch, mesh);
            }
            else if (!attachedCloth &&
                instance is MeshInstance3D castingProp &&
                castingProp.CastShadow != GeometryInstance3D.ShadowCastingSetting.Off)
            {
                // Built from the shared mesh: a vertex bake later swaps in a per-instance copy of
                // the same shape, which would merge once per prop instead of once per model.
                // In Editor mode, skip attaching ShadowProxy child nodes to keep the scene hierarchy clean.
                if (!Engine.IsEditorHint() && !Engine_LevelScene.ForceEditorMode)
                {
                    Refii.Entities.Engine_ShadowProxy.Sync(castingProp);
                }
            }

            if (Refii.Lighting.Engine_LightZones.Active &&
                Refii.Models.Engine_GlassQuality.IsWindowPortalPath(path))
            {
                uint portalLayers = Refii.Lighting.Engine_LightZones.ZonedWindowPortal(instance.Layers);
                if (instance.Layers != portalLayers)
                {
                    instance.Layers = portalLayers;
                    if (instance is MeshInstance3D portalMesh)
                    {
                        Refii.Entities.Engine_ShadowProxy.Sync(portalMesh);
                    }
                }
            }

            // Modern: the prop's light zone, once the walk has joined its record to an entity.
            if (Refii.Lighting.Engine_LightZones.Active && instance.HasMeta(RecordMeta))
            {
                Refii.Lighting.Engine_LightZones.AddProp(instance, (uint)instance.GetMeta(RecordMeta).AsInt64());
            }

            _stepSwayMs = Ms(t3);  // "sway": the shadow-caster hand-off above, named for its first branch
            (_stepMergeWaitMs, _stepMergeBuildMs) = Refii.Entities.Engine_ShadowProxy.TakeMergeTimes();


            // LIGHT IT NOW, not at build time. Until this line the node had no material, and
            // Godot will not carry an instance shader parameter on a node whose material it
            // cannot see — so the lighting written while the scene was being built never
            // reached the saved file and never reached the screen. The probe sample rode along
            // as metadata instead; this is where it becomes shader state.
            long t4 = System.Diagnostics.Stopwatch.GetTimestamp();
            Refii.Lighting.Engine_LevelBakedLighting.ApplyInstanceLighting(
                instance, RegionLighting(), staticProp: true);
            if (instance is MeshInstance3D splitCandidate &&
                !attachedCloth &&
                !Engine.IsEditorHint() &&
                !Engine_LevelScene.ForceEditorMode &&
                !Refii.Models.Engine_ClassicMaterial.Active &&
                splitCandidate.Mesh is ArrayMesh splitSource)
            {
                Engine_TranslucentSurfaceSplit.TryApply(
                    path,
                    splitCandidate,
                    splitSource,
                    child => Refii.Lighting.Engine_LevelBakedLighting.ApplyInstanceLighting(
                        child, RegionLighting(), staticProp: true));
            }
            _stepLightMs = Ms(t4);
            Refii.Lighting.Engine_GiRefresh.StaticGeometryArrived(instance);

            // It stood this frame, wherever the eye is: a copy delivered inside its radius has no
            // edge to cross, so it dithers in from now. After the hand-off, so its caster goes too.
            Engine_PropFade.BeginArrival(instance);

            _loaded++;
        }
        catch (Exception exception)
        {
            _failed++;
            if (_failed <= 8)
            {
                GD.Print($"[props] stream error on '{path}': {exception.Message}");
            }
        }
    }

    /// <summary>
    /// Registers a streamed prop single or MultiMesh batch with unified GPU Hi-Z culling
    /// (<see cref="Engine_StaticHiZCuller"/>).
    /// </summary>
    private static void RegisterStaticHiZProp(
        GeometryInstance3D instance,
        Mesh mesh,
        string path,
        bool upgradedToIndirect)
    {
        if (upgradedToIndirect || !Engine_StaticHiZCuller.Enabled)
        {
            return;
        }

        Transform3D worldXform = instance.IsInsideTree() ? instance.GlobalTransform : instance.Transform;
        bool isBatch = instance is MultiMeshInstance3D;
        Aabb localAabb;
        if (instance is MultiMeshInstance3D multi && multi.Multimesh is { } mm)
        {
            localAabb = mm.CustomAabb.Size.LengthSquared() > 1e-4f
                ? mm.CustomAabb
                : mesh.GetAabb();
        }
        else
        {
            localAabb = mesh.GetAabb();
        }

        if (localAabb.Size.LengthSquared() <= 1e-6f)
        {
            return;
        }

        uint recordHash = 0u;
        if (instance is MeshInstance3D && instance.HasMeta(RecordMeta))
        {
            recordHash = (uint)instance.GetMeta(RecordMeta).AsInt64();
        }

        Vector3 itemSize = localAabb.Size * worldXform.Basis.Scale.Abs();
        float itemLongestExtent = MathF.Max(itemSize.X, MathF.Max(itemSize.Y, itemSize.Z));
        if (instance is MultiMeshInstance3D)
        {
            Vector3 singleItemSize = mesh.GetAabb().Size * worldXform.Basis.Scale.Abs();
            itemLongestExtent = MathF.Max(singleItemSize.X, MathF.Max(singleItemSize.Y, singleItemSize.Z));
        }

        Aabb worldAabb = worldXform * localAabb;
        Engine_StaticHiZCuller.RegisterProp(
            instance, path, worldAabb, isBatch, recordHash, upgradedToIndirect, itemLongestExtent);
    }

}
