using System;
using System.Collections.Generic;
using System.Diagnostics;
using Godot;
using Refii.Models;

namespace Refii.Level;

[Tool]
public partial class Engine_PropStreamer : Node3D
{

    public const string ModelPathMeta = "model_path";

    public const string BatchBoundsMeta = "batch_bounds";

    public const string BatchSpreadMeta = "batch_spread";

    /// <summary>
    /// The `.save` record one prop instance was built from, on a node that holds a single one.
    ///
    /// ONLY THE GDB ENTITY-PLACEMENT PASS SETS THIS, and that is the point: foliage, the
    /// engine_level blocks, the GMD children, the companions and the shells are all level
    /// geometry that no `.save` record names, so they carry nothing. The presence of a record
    /// hash is therefore exactly the statement "the guest owns this one too", which is what
    /// <see cref="Refii.Entities.Engine_StaticTwins"/> needs to tell a duplicate from a prop
    /// only we know about.
    /// </summary>
    public const string RecordMeta = "record_hash";

    /// <summary>The `.save` records behind a batched node, parallel to its MultiMesh instances.
    ///
    /// A MultiMesh instance is not a node and cannot carry metadata of its own, so the whole
    /// column rides on the node and is indexed by instance. Zero means the same thing it means
    /// on a single: this instance came from something other than an entity placement.
    /// </summary>
    public const string RecordsMeta = "record_hashes";

    private const string ExactBoundsMeta = "exact_batch_bounds";

    /// <summary>Bounded wind-sway vertex displacement margin (metres) used instead of +64m ModelReach.</summary>
    public const float WindSwayBoundsPadMetres = 1.5f;

    /// <summary>Conservative rigid static MultiMesh AABB padding (metres).</summary>
    public const float RigidBoundsPadMetres = 0.25f;

    /// <summary>Returns exact CustomAabb padding for swaying vs rigid MultiMesh batches.</summary>
    public static float BoundsMarginFor(bool swaysInWind) =>
        swaysInWind ? WindSwayBoundsPadMetres : RigidBoundsPadMetres;

    /// <summary>Computes tight CustomAabb padding from union bounds without inflating by +64m.</summary>
    public static Aabb ComputeTightBatchBounds(Aabb unionBounds, bool swaysInWind) =>
        unionBounds.Grow(BoundsMarginFor(swaysInWind));

    private static readonly Dictionary<string, ArrayMesh> Cache = new();

    private static readonly Dictionary<string, long> CacheAccess = new();

    private static long _cacheAccessClock;

    private static readonly List<Engine_PropStreamer> Live = new();

    static Engine_PropStreamer()
    {
        Refii.Core.Engine_RefiiConfig.OnConfigChanged += (name, _) =>
        {
            if (name.Equals("prop_cull_distance_scale", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("prop_cull_min_pixels", StringComparison.OrdinalIgnoreCase) ||
                Engine_PropDrawRange.RefreshLive(name) ||
                Engine_TreeReach.RefreshLive(name))
            {
                UpdateAllVisibilityRanges();
            }
        };
    }

    private readonly List<GeometryInstance3D> _pending = new();

    private readonly List<GeometryInstance3D> _remaining = new();

    /// <summary>
    /// Each remaining instance's model path, held alongside <see cref="_remaining"/> and kept at
    /// the same indices.
    /// </summary>
    /// <remarks>
    /// The path is fixed for the life of the instance; reading it from metadata on every scan
    /// visit marshals a Variant and allocates a string per prop per frame. Materialised once
    /// when the instance is queued. The two lists are mutated only together.
    /// </remarks>
    private readonly List<string> _remainingPaths = new();

    private readonly Dictionary<string, int> _remainingModelRefs = new(StringComparer.Ordinal);

    private readonly Stopwatch _watch = new();

    private int _scan;

    private int _done;

    private PrefetchJob? _prefetch;

    private int _requeueRounds;

    private int _loaded;

    private int _failed;

    /// <summary>Failures whose path is in no bank — the index invented the name.</summary>
    private int _absent;

    /// <summary>Failures whose bytes are there and would not decode — a reader defect.</summary>
    private int _undecodable;

    /// <summary>
    /// Header-only models: the header bank has the name, no body bank does. Not a defect of
    /// ours or of the data — the guest cannot draw them either (<see cref="HeaderOnly"/>).
    /// </summary>
    private int _headerOnly;

    private bool _reported;

    /// <summary>
    /// How long a frame may spend streaming props.
    ///
    /// THE BUDGET IS A FRAME'S SHARE, NOT A DEADLINE TO FILL. At 25 ms it was most of the
    /// frame: the phase averaged 101 ms in the market with a 104 ms peak, because the budget is
    /// tested AFTER a step and one step can be tens of milliseconds. Streaming then owned the
    /// frame for as long as props kept arriving, which is the hitching a player feels while
    /// walking into a new part of a region. Six leaves the rest of the frame to the game and
    /// costs only more frames to finish, which nothing is waiting on.
    /// </summary>
    public const double DefaultMsPerFrame = 6.0;

    [Export] public double MillisecondsPerFrame { get; set; } = DefaultMsPerFrame;

    [Export] public bool Enabled { get; set; } = true;

    public int Total => _pending.Count;

    public int Done => _done;

    public static event Action<int, int>? ProgressChanged;

    private static int _cacheGeneration;

    public static void ClearCache()
    {
        lock (Cache)
        {
            _cacheGeneration++;
            foreach (ArrayMesh mesh in Cache.Values)
            {
                if (GodotObject.IsInstanceValid(mesh))
                {
                    Refii.Models.Engine_MdlSurfaceArrays.Forget(mesh);
                }
            }
            Cache.Clear();
            CacheAccess.Clear();
            Failed.Clear();
        }
    }

    /// <summary>
    /// Stops all live streamers' background prefetch workers immediately before a region teardown.
    /// </summary>
    public static void StopAll()
    {
        lock (Live)
        {
            for (int i = Live.Count - 1; i >= 0; i--)
            {
                Engine_PropStreamer streamer = Live[i];
                if (GodotObject.IsInstanceValid(streamer))
                {
                    streamer._prefetchStop = true;
                }
            }
        }
    }

    public static void PublishProgress()
    {
        TryGetProgress(out int done, out int total);
        ProgressChanged?.Invoke(done, total);
    }

    public static bool TryGetProgress(out int done, out int total)
    {
        done = 0;
        total = 0;

        for (int i = Live.Count - 1; i >= 0; i--)
        {
            Engine_PropStreamer streamer = Live[i];
            if (!GodotObject.IsInstanceValid(streamer))
            {
                Live.RemoveAt(i);
                continue;
            }

            done += streamer.Done;
            total += streamer.Total;
        }

        return total > 0;
    }

    /// <summary>
    /// Adds up the streamers beneath <paramref name="root"/>, from <see cref="Live"/> rather than a
    /// walk of its tree: the load's hold asks every frame, and a walk of thousands of nodes leaves a
    /// finalizable array per node for the GC to carry.
    /// </summary>
    public static void SumProgress(Node root, ref int done, ref int total, ref int settling)
    {
        foreach (Engine_PropStreamer streamer in Live)
        {
            if (GodotObject.IsInstanceValid(streamer) && root.IsAncestorOf(streamer))
            {
                done += streamer.Done;
                total += streamer.Total;
                settling += streamer.Settling;
            }
        }
    }

    /// <summary>Sets the frame budget of the streamers beneath <paramref name="root"/>.</summary>
    public static void SetBudget(Node root, double milliseconds)
    {
        foreach (Engine_PropStreamer streamer in Live)
        {
            if (GodotObject.IsInstanceValid(streamer) && root.IsAncestorOf(streamer))
            {
                streamer.MillisecondsPerFrame = milliseconds;
            }
        }
    }

    private volatile bool _prefetchStop;

    /// <summary>Counts outgoing vertex-bake producers through completion publication, independently of native node deletion.</summary>
    private readonly Refii.Core.Engine_RegionWorkers _retirementWorkers = new();

    public sealed class PrefetchJob
    {
        private int _remaining;

        internal PrefetchJob(int count) => _remaining = count;

        public bool IsComplete => System.Threading.Volatile.Read(ref _remaining) <= 0;

        internal void MarkOne() => System.Threading.Interlocked.Decrement(ref _remaining);

        internal void MarkRest(int count) => System.Threading.Interlocked.Add(ref _remaining, -count);

        public static readonly PrefetchJob Empty = new(0);
    }

    /// <summary>`prop_cull_min_pixels`: a prop's on-screen height below which it stops drawing; 0 never culls. Live.</summary>
    private static float CullMinPixels => ReadCullMinPixels();

    /// <summary>Pixels per metre at one metre on a 1080-line display with a 75° vertical fov.</summary>
    private const float PixelsPerMetreAtOneMetre = 1080f / (2f * 0.76733f);

    /// <summary>A range past this is left unset: the sun's cascades end at 300 m and nothing beyond is worth a fade.</summary>
    private const float CullFarthestMetres = 600f;

    /// <summary>A batch whose bounds span more than this keeps drawing: the range is measured to the bounds' centre.</summary>
    private const float CompactBatchMetres = 30f;

    private static int _cullMinPixelsGen = -1;
    private static float _cullMinPixels = 4f;

    private static float ReadCullMinPixels()
    {
        int gen = Refii.Core.Engine_Switches.Generation;
        if (_cullMinPixelsGen == gen)
        {
            return _cullMinPixels;
        }

        float resolved = 4f;
        try
        {
            if (Refii.Core.Engine_RefiiConfig.Read(out _).TryGetValue("prop_cull_min_pixels", out string? v) &&
                float.TryParse(v.Trim(), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out float pixels) && float.IsFinite(pixels))
            {
                resolved = MathF.Max(0f, pixels);
            }
        }
        catch (Exception)
        {
            resolved = 4f;
        }

        _cullMinPixels = resolved;
        _cullMinPixelsGen = gen;
        return resolved;
    }

    private static int _cullScaleGen = -1;

    private static float _cullScale = 1f;

    /// <summary>True when <paramref name="modelPath"/> is a building <c>interior.mdl</c> shell.</summary>
    public static bool IsInteriorMeshPath(string? modelPath)
    {
        if (string.IsNullOrEmpty(modelPath))
        {
            return false;
        }

        string p = modelPath.Replace('\\', '/');
        return p.EndsWith("/interior.mdl", StringComparison.OrdinalIgnoreCase) ||
            p.Equals("interior", StringComparison.OrdinalIgnoreCase) ||
            p.Contains("interior", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Computes the tiered distance cull threshold for a non-building prop based on its longest extent.
    /// &lt;0.5m: 15m * scale, &lt;1.0m: 20m * scale, &lt;1.5m: 30m * scale, &lt;2.5m: 40m * scale.
    /// Returns 0 for objects &gt;=2.5m or when scale &lt;= 0 (no size clamp).
    /// </summary>
    public static float CalculateTieredCullDistance(float extent, float cullScale)
    {
        if (cullScale <= 0f)
        {
            return 0f;
        }

        // Three times the tiers the cull shipped with (15/20/30/40 m): the stated range still
        // caps each prop, so this restores the guest's own distance for most foliage and the
        // per-copy dither (Engine_PropFade) takes the edge; the tiers only trim what the guest
        // states far beyond what a prop of that size can show.
        return extent switch
        {
            < 0.5f => 45f * cullScale,
            < 1.0f => 60f * cullScale,
            < 1.5f => 90f * cullScale,
            < 2.5f => 120f * cullScale,
            _ => 0f
        };
    }

    /// <summary>
    /// Resolves background worker concurrency for model prefetching: capped at 2 on constrained
    /// platforms/configs, or scaled up to 6 on multi-core CPUs to overlap CPU parsing with commits.
    /// </summary>
    public static int ResolvePrefetchWorkerCount(int processorCount, bool lowConcurrency, int itemCount)
    {
        if (itemCount <= 0)
        {
            return 0;
        }

        int maxWorkers = lowConcurrency ? 2 : Math.Clamp(processorCount / 2, 2, 6);
        return Math.Min(maxWorkers, itemCount);
    }

    private static void CollectPendingInstances(
        Node container, List<GeometryInstance3D> list, bool recursive)
    {
        foreach (Node child in container.GetChildren())
        {
            if (child is MultiMeshInstance3D multi &&
                multi.Multimesh is not null &&
                multi.Multimesh.Mesh is null &&
                multi.HasMeta(ModelPathMeta))
            {
                list.Add(multi);
            }
            else if (child is MeshInstance3D single &&
                single.Mesh is null &&
                single.HasMeta(ModelPathMeta))
            {
                list.Add(single);
            }

            if (recursive && child.GetChildCount() > 0)
            {
                CollectPendingInstances(child, list, recursive: true);
            }
        }
    }

    /// <summary>Re-enables worker publication when a parked region re-enters the scene tree.</summary>
    public override void _EnterTree()
    {
        if (!IsNodeReady())
        {
            return;
        }

        _prefetchStop = false;
        _retirementWorkers.Reactivate();
        if (!Live.Contains(this))
        {
            Live.Add(this);
        }
        PublishProgress();
    }

    /// <summary>Stops further prefetch and closes bake publication without disposing shared results.</summary>
    public override void _ExitTree()
    {
        _prefetchStop = true;
        _retirementWorkers.Retire(() => { while (_bakeCompletions.TryDequeue(out _)) { } });
        Live.Remove(this);
        PublishProgress();
    }

    /// <summary>
    /// Queues a prop whose geometry is not up yet — the guest revealed something we have not
    /// streamed.
    /// </summary>
    /// <remarks>
    /// Queued, never decoded inline: it is called from `Engine_StaticTwins.ShowTwin`, and an
    /// inline decode is unbounded main-thread work. Inserted at the front of the queue, so the
    /// prop appears a frame or two later. With hidden props streamed during the load, this
    /// should only see objects the guest created afterwards.
    /// </remarks>
    public void EnsureStreamed(MeshInstance3D node)
    {
        if (node.Mesh is not null || !node.HasMeta(ModelPathMeta) || _remaining.Contains(node))
        {
            return;
        }

        string path = node.GetMeta(ModelPathMeta).AsString();
        _remaining.Insert(0, node);
        _remainingPaths.Insert(0, path);
        IncrementModelRef(path);
        _scan = 0;
        SetProcess(true);
    }

    private void IncrementModelRef(string path)
    {
        if (path.Length == 0)
        {
            return;
        }

        _remainingModelRefs.TryGetValue(path, out int count);
        _remainingModelRefs[path] = count + 1;
    }

    private void ReleaseModelRef(string path, ArrayMesh? mesh)
    {
        if (path.Length == 0 || !_remainingModelRefs.TryGetValue(path, out int remaining))
        {
            return;
        }

        if (remaining > 1)
        {
            _remainingModelRefs[path] = remaining - 1;
            return;
        }

        _remainingModelRefs.Remove(path);
        if (!Refii.Core.Engine_MemoryTier.IsLowRam || !Refii.Core.Engine_MemoryTier.Wanted())
        {
            return;
        }

        ArrayMesh? target = mesh;
        if (target is null && TryPeek(path, out ArrayMesh? cached, out bool knownFailure) && !knownFailure)
        {
            target = cached;
        }

        if (target is not null && GodotObject.IsInstanceValid(target))
        {
            Refii.Core.Engine_MemoryHygiene.TryForgetStaticMesh(target);
        }
    }

    /// <summary>Prefetch rounds before a missing model is loaded on the main thread.</summary>
    private const int RequeueRounds = 3;

    private int _syncLoadsLogged;

    private int _slowStepsLogged;

    private int _slowDrainsLogged;

    private int _readbacksLogged;

    private double _stepBoundsMs;

    private double _stepResolveMs, _stepMultiMs, _stepAssignMs, _stepBakeMs, _stepRangeMs, _stepSwayMs, _stepLightMs;

    private double _stepMergeWaitMs, _stepMergeBuildMs;

    private static double Ms(long from) =>
        (System.Diagnostics.Stopwatch.GetTimestamp() - from) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;

    internal static bool TryPeek(string path, out ArrayMesh? mesh, out bool knownFailure)
    {
        mesh = null;
        knownFailure = false;
        lock (Cache)
        {
            if (Cache.TryGetValue(path, out ArrayMesh? cached) && GodotObject.IsInstanceValid(cached))
            {
                CacheAccess[path] = System.Threading.Interlocked.Increment(ref _cacheAccessClock);
                mesh = cached;
                return true;
            }

            if (Failed.ContainsKey(path))
            {
                knownFailure = true;
                return true;
            }
        }

        return false;
    }

    private static int InstanceCount(GeometryInstance3D instance) =>
        instance is MultiMeshInstance3D multi && multi.Multimesh is not null
            ? multi.Multimesh.InstanceCount
            : 1;

    /// <summary>
    /// The region's lighting, from the one node that owns it.
    ///
    /// Resolved per call rather than cached: streaming runs for many frames and the time of day
    /// can move while it does, so a prop that arrives late has to be lit for the moment it
    /// arrives rather than for the moment streaming started.
    /// </summary>
    private static Refii.Lighting.LightingFrame? RegionLighting() =>
        Engine_SkyEnvironmentNode.Current?.Lighting;

    private readonly System.Collections.Concurrent.ConcurrentQueue<(ulong NodeId, Refii.Lighting.LightmapContainer? Container, ulong Key, ArrayMesh Mesh, Color[][]? Baked, string Path)> _bakeCompletions = new();

    private int _bakesInFlight;

    /// <summary>Vertex bakes not yet applied and ambient variants not yet bound (the load hold waits for none).</summary>
    public int Settling => _bakesInFlight + _ambientRetries.Count;

    /// <summary>Bakes built and not yet applied; reported.</summary>
    public int BakesInFlight => _bakesInFlight;

    /// <summary>
    /// How long a frame may spend applying finished bakes. Each apply is a mesh swap plus an
    /// instance-lighting write, so the drain is bounded by time rather than count.
    /// </summary>
    private const double DrainMillisecondsPerFrame = 2.0;

    private double _finishSwapMs, _finishAmbientMs;

    private string _ambientSplit = string.Empty;

    private readonly Queue<(ulong Id, int Ambient, Texture2D? Lightmap, int[]? BakeStarts)> _ambientRetries = new();

    /// <summary>
    /// A frame's share for the drain. Under the load hold nothing is on screen and the release
    /// waits for the last bake, so the drain takes the streamer's held budget, under either renderer.
    /// </summary>
    internal static double DrainMilliseconds(double streamMilliseconds) =>
        streamMilliseconds > DefaultMsPerFrame ? streamMilliseconds : DrainMillisecondsPerFrame;

    /// <summary>A vertex-baked placement's block in the shared bake texture.</summary>
    private const string BakeBaseMeta = "classic_bake_base";

    private int _bakeApplied;

    private int _bakeKeyless;

    private readonly Dictionary<string, int> _keylessByModel = new();

    private int _bakeTextured;

    private int _bakeMisfit;

    /// <summary>Whether a plant sways: only mode-1 plants with an authored amplitude carry the wind
    /// meta (Engine_MdlMaterial.WindMetaName). A swaying plant casts no shadow.</summary>
    private static bool SwaysInWind(ArrayMesh candidate)
    {
        for (int s = 0; s < candidate.GetSurfaceCount(); s++)
        {
            if (candidate.SurfaceGetMaterial(s) is ShaderMaterial shader &&
                shader.HasMeta(Refii.Models.Engine_MdlMaterial.WindMetaName))
            {
                return true;
            }
        }

        return false;
    }

    public static ArrayMesh? Resolve(string virtualPath) => Resolve(virtualPath, out _);

    /// <summary>Why the last <see cref="Resolve(string, out bool)"/> returned null.</summary>
    public static string LastError { get; private set; } = string.Empty;

    /// <summary>
    /// The mesh at a virtual path, or null.
    ///
    /// <paramref name="present"/> separates the two ways null happens: false when the banks
    /// hold no such entry at all, true when they do and it would not decode. Only the second
    /// is a reader defect; the first says whatever produced the path invented it.
    /// </summary>
    public static ArrayMesh? Resolve(string virtualPath, out bool present) =>
        Resolve(virtualPath, out present, out _);

    private static readonly Dictionary<string, (bool Present, string Reason)> Failed = new();

    /// <summary>
    /// The failed paths whose header is in a bank and whose body is in none.
    ///
    /// THE GUEST DRAWS NOTHING FOR THESE TOO. Fable 3 joins the two entries in its VFS, not in
    /// the mesh code: <c>startup.vfsconfig</c> declares a <c>Composite</c> of the header bank
    /// (<c>globals_model_headers</c>, Required) and <c>globals/globals_models.bnk</c> (Required),
    /// and the composite's table keeps a name only when EVERY required part has it
    /// (<c>sub_82D90320</c>, emitted on <c>v24 &amp;&amp; v25 &gt;= a1[10]</c>, <c>v24</c> cleared
    /// at 0x82D90628 when a required part's index is 0). The bare header bank is in a
    /// <c>Group Mountable="false"</c>, reachable by id alone. So the global resolver has no row
    /// for the name, <c>sub_8312EF08</c> returns 0 (0x8312EF94), <c>sub_82C9E428</c> returns 0
    /// (0x82C9E518) without a log line, and the mesh object keeps LOD count 0: every renderer
    /// null-checks it (<c>sub_821FDA80</c> 0x821FDBF8) and draws nothing. 2,147 of the 6,920
    /// shipped headers are like this. Fable 2's are the same kind of hole, with its own count.
    /// </summary>
    private static readonly HashSet<string> HeaderOnly = new();

    /// <summary>Whether a failed path is header-only (see <see cref="HeaderOnly"/>).</summary>
    public static bool IsHeaderOnly(string path)
    {
        lock (Cache)
        {
            return HeaderOnly.Contains(path);
        }
    }

    private static readonly Dictionary<string, object> InFlight = new();

    /// <summary>
    /// Returns true when a cached negative failure should short-circuit <see cref="Resolve"/>.
    /// Header-only streaming stubs are excluded so models retry once streaming banks mount.
    /// </summary>
    internal static bool ShouldReturnCachedFailure(bool hasFailure, bool isHeaderOnly) =>
        hasFailure && !isHeaderOnly;

    private static (bool Present, string Reason) FailureOf(string path)
    {
        lock (Cache)
        {
            return Failed.TryGetValue(path, out (bool Present, string Reason) failure)
                ? failure
                : (false, "absent from every bank");
        }
    }

    public static ArrayMesh? Resolve(string virtualPath, out bool present, out string reason)
    {
        present = false;
        reason = string.Empty;
        if (virtualPath.Length == 0)
        {
            return null;
        }

        // LOCKED, because a level change starts the next region's build while this region's
        // props are still paging in. A `Dictionary` written by two threads does not merely lose
        // an entry — a resize caught mid-flight corrupts its buckets and the next lookup spins
        // forever, so the failure is a hang rather than a wrong mesh.
        //
        // Only the lookup and the store are held. Decoding stays outside: it is the expensive
        // half, and the worst a race there can do is build the same mesh twice and keep the
        // second, which costs one allocation and is otherwise indistinguishable.
        object gate;
        int startGeneration;
        lock (Cache)
        {
            startGeneration = _cacheGeneration;
            if (Cache.TryGetValue(virtualPath, out ArrayMesh? cached) &&
                GodotObject.IsInstanceValid(cached))
            {
                CacheAccess[virtualPath] = System.Threading.Interlocked.Increment(ref _cacheAccessClock);
                present = true;
                return cached;
            }

            if (Failed.TryGetValue(virtualPath, out (bool Present, string Reason) failure) &&
                ShouldReturnCachedFailure(true, HeaderOnly.Contains(virtualPath)))
            {
                present = failure.Present;
                reason = failure.Reason;
                LastError = reason;
                return null;
            }

            if (!InFlight.TryGetValue(virtualPath, out gate!))
            {
                gate = new object();
                InFlight[virtualPath] = gate;
            }
        }

        bool isMainThread = Refii.Core.Engine_ServerSyncs.OnMainThread;
        while (!System.Threading.Monitor.TryEnter(gate, isMainThread ? 1 : System.Threading.Timeout.Infinite))
        {
            Refii.Core.Engine_ServerSyncs.PumpWorkerGpuUploads(2.0);
        }

        try
        {
            lock (Cache)
            {
                if (Cache.TryGetValue(virtualPath, out ArrayMesh? cached) &&
                    GodotObject.IsInstanceValid(cached))
                {
                    CacheAccess[virtualPath] = System.Threading.Interlocked.Increment(ref _cacheAccessClock);
                    present = true;
                    return cached;
                }

                if (Failed.TryGetValue(virtualPath, out (bool Present, string Reason) failure) &&
                    ShouldReturnCachedFailure(true, HeaderOnly.Contains(virtualPath)))
                {
                    present = failure.Present;
                    reason = failure.Reason;
                    LastError = reason;
                    return null;
                }
            }

            ArrayMesh? mesh = null;
            bool headerOnly = false;
            try
            {
                byte[]? bytes = Engine_BnkMeshLoader.ReadBytes(virtualPath);
                if (bytes is null)
                {
                    reason = "absent from every bank";
                    return null;
                }

                present = true;

                // The reader says WHY it gave up; discarding that leaves the fifteen or so models a
                // level fails to load with no reason recorded anywhere.
                mesh = Engine_MdlMesh.TryCreateMesh(bytes, virtualPath, out reason, out headerOnly);
                if (mesh is null)
                {
                    reason = reason.Length != 0 ? reason : "no reason given";
                    LastError = reason;
                    return null;
                }

                mesh.ResourceName = Engine_LevelProps.LeafOf(virtualPath);
                mesh.SetMeta(Refii.Models.Engine_MdlComposite.PartPathsMeta, new[] { virtualPath });
                string fullPath = Engine_BnkMeshLoader.PathPrefix + virtualPath;
                if (!ResourceLoader.HasCached(fullPath))
                {
                    mesh.ResourcePath = fullPath;
                }
                if (!Refii.Models.Engine_ClassicMaterial.Active &&
                    Refii.Entities.Engine_ShadowProxy.AnyShadowsEnabled(
                        Refii.Entities.Engine_ShadowProxy.Enabled,
                        Refii.Lighting.Engine_LevelLights.PlacedShadowsEnabled) &&
                    !SwaysInWind(mesh))
                {
                    Refii.Entities.Engine_ShadowProxy.MergedCaster(mesh, out _, always: IsInteriorMeshPath(virtualPath));
                }

                return mesh;
            }
            finally
            {
                lock (Cache)
                {
                    if (_cacheGeneration == startGeneration)
                    {
                        if (mesh is not null)
                        {
                            Failed.Remove(virtualPath);
                            HeaderOnly.Remove(virtualPath);
                            Cache[virtualPath] = mesh;
                            CacheAccess[virtualPath] = System.Threading.Interlocked.Increment(ref _cacheAccessClock);
                        }
                        else
                        {
                            Failed[virtualPath] = (present, reason);
                            if (headerOnly)
                            {
                                HeaderOnly.Add(virtualPath);
                            }
                        }
                    }

                    InFlight.Remove(virtualPath);
                }
            }
        }
        finally
        {
            System.Threading.Monitor.Exit(gate);
        }
    }

    private static bool PreferLowPrefetchConcurrency =>
        Refii.Core.Engine_MemoryTier.IsLowRam || System.Environment.ProcessorCount <= 4;

}
