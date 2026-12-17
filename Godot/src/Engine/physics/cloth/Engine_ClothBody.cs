using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading;
using Godot;

namespace Refii.Physics;

/// <summary>
/// Lock-free generation-matched work-stealing gate for per-frame cloth solves.
/// Queues the step onto the <see cref="ThreadPool"/> without per-frame <c>Task</c> allocations; if the
/// ThreadPool is saturated when <c>Land()</c> runs at frame end, the main thread atomically claims the
/// generation and executes the ~0.05 ms solve inline instead of stalling on a starved worker queue.
/// </summary>
public sealed class ClothSolveGate : IThreadPoolWorkItem
{
    private readonly Action _solveAction;
    private readonly object _waitGate = new();
    private long _issuedGen;
    private long _claimedGen;
    private long _completedGen;
    private long _uploadedGen;
    private int _waiters;
    private Exception? _error;

    /// <summary>Creates a work-stealing solve gate bound to <paramref name="solveAction"/>.</summary>
    public ClothSolveGate(Action solveAction)
    {
        _solveAction = solveAction ?? throw new ArgumentNullException(nameof(solveAction));
    }

    /// <summary>True while an issued cloth solve step is still running or queued and has not yet completed.</summary>
    public bool HasPendingStep => Volatile.Read(ref _completedGen) < Volatile.Read(ref _issuedGen);

    /// <summary>True while an issued cloth solve step has not yet been uploaded to the mesh surface on the main thread.</summary>
    public bool HasUnuploadedStep => Volatile.Read(ref _uploadedGen) < Volatile.Read(ref _issuedGen);

    /// <summary>True once a worker (or main-thread steal) has claimed the latest issued step.</summary>
    public bool IsLatestClaimed => Volatile.Read(ref _claimedGen) >= Volatile.Read(ref _issuedGen);

    /// <summary>
    /// Atomically marks the latest completed solve generation as uploaded on the main thread.
    /// Returns <c>true</c> when a newly completed step is ready to be uploaded.
    /// </summary>
    public bool TryConsumeUpload()
    {
        long completed = Volatile.Read(ref _completedGen);
        long uploaded = Volatile.Read(ref _uploadedGen);
        if (completed <= uploaded)
        {
            return false;
        }

        return Interlocked.CompareExchange(ref _uploadedGen, completed, uploaded) == uploaded;
    }

    /// <summary>Issues a new generation and schedules this gate on the <see cref="ThreadPool"/>.</summary>
    public long Schedule()
    {
        long gen = Interlocked.Increment(ref _issuedGen);
        ThreadPool.UnsafeQueueUserWorkItem(this, preferLocal: false);
        return gen;
    }

    /// <summary>Issues a new generation without queueing onto the <see cref="ThreadPool"/> (for deterministic work-stealing tests).</summary>
    public long IssueWithoutQueueing() => Interlocked.Increment(ref _issuedGen);

    void IThreadPoolWorkItem.Execute() => TryExecuteWorkerStep();

    /// <summary>Attempts to claim and run the latest unstarted generation on a worker thread.</summary>
    public bool TryExecuteWorkerStep()
    {
        long gen = Volatile.Read(ref _issuedGen);
        if (gen <= 0 || Interlocked.CompareExchange(ref _claimedGen, gen, gen - 1) != gen - 1)
        {
            return false;
        }

        RunClaimedStep(gen);
        return true;
    }

    /// <summary>
    /// Ensures the latest issued step is finished: steals and runs it inline if no worker has claimed it yet,
    /// or waits briefly if a worker is already mid-solve. Returns <c>true</c> when stolen inline.
    /// </summary>
    public bool CompleteOrSteal()
    {
        long gen = Volatile.Read(ref _issuedGen);
        if (gen <= 0 || Volatile.Read(ref _completedGen) >= gen)
        {
            ThrowCapturedIfAny();
            return false;
        }

        if (Interlocked.CompareExchange(ref _claimedGen, gen, gen - 1) == gen - 1)
        {
            RunClaimedStep(gen);
            ThrowCapturedIfAny();
            return true;
        }

        var spin = new SpinWait();
        while (Volatile.Read(ref _completedGen) < gen)
        {
            if (spin.NextSpinWillYield)
            {
                Interlocked.Increment(ref _waiters);
                try
                {
                    lock (_waitGate)
                    {
                        if (Volatile.Read(ref _completedGen) < gen)
                        {
                            Monitor.Wait(_waitGate, 1);
                        }
                    }
                }
                finally
                {
                    Interlocked.Decrement(ref _waiters);
                }
            }
            else
            {
                spin.SpinOnce();
            }
        }

        ThrowCapturedIfAny();
        return false;
    }

    private void RunClaimedStep(long gen)
    {
        try
        {
            _error = null;
            _solveAction();
        }
        catch (Exception ex)
        {
            _error = ex;
        }
        finally
        {
            Volatile.Write(ref _completedGen, gen);
            if (Volatile.Read(ref _waiters) > 0)
            {
                lock (_waitGate)
                {
                    Monitor.PulseAll(_waitGate);
                }
            }
        }
    }

    private void ThrowCapturedIfAny()
    {
        Exception? err = Interlocked.Exchange(ref _error, null);
        if (err is not null)
        {
            ExceptionDispatchInfo.Capture(err).Throw();
        }
    }
}

/// <summary>
/// The cloth of one drawn entity: a child of the entity's mesh node that draws the cloth
/// surfaces itself and steps them the way the guest's cloth proxy does, once per rendered frame.
///
/// The contract, all of it the guest's:
/// - dt is the frame time clamped to 0.2 s and divided by ceil(dt * 20) — ONE step of at most
///   50 ms per frame, never a loop (<c>sub_821E3180</c>; the substep count is computed and
///   never iterated).
/// - dt is the DISPLAY clock, not the sim clock: <c>sub_821E3180</c> differences
///   <c>dbl_83496E18</c>, which <c>sub_821C3858</c> sets from <c>lhRenderer_RenderFrame</c>'s time —
///   the vsync count over the refresh rate (<c>sub_82B6FCE8</c>), capped at the last posted frame
///   request (renderer+0xA0, which <c>lhGameLoop_Tick</c> posts every tick from its wall clock).
///   Nothing on that chain reads a pause, so a stated pause (<see cref="Refii.Core.Engine_StatedPause"/>)
///   does not stop the cloth: owners hold, and the cloth settles under the held wind.
/// - The owner's world matrix is the transform; a jump of more than one unit resets the cloth
///   to the skinned pose (<c>sub_8218D9A0</c>).
/// - The skin palette is the rig's pose times inverse bind, in the model's space, in the
///   cloth block's own bone ids (<c>sub_8222E2B8</c>); colliders pose off the same bones.
/// - Wind is the scene's wind, direction (scene+0xD38) times speed (scene+0xD44), unaltered:
///   <c>sub_821D1FD8</c> (disc <c>sub_821D1C98</c>) adds a gust (f(3t), f(7t), 0) of the clock
///   t = fmod(dbl_83496E18 / 6, 26880) scaled by |wind| times <c>flt_8331AC90</c> (disc
///   <c>flt_8331AB20</c>), which is 0.0 in the image and written by nothing, so the wind the step
///   reads is exactly direction times speed. Gravity is world down.
/// - The distance is the entity's own stated <c>MaxClothDistance</c>
///   (<see cref="Refii.Host.HostBridge.GetEntityClothDistance"/>, twin+0x128). Measured from the
///   owner's origin to the eye, at or beyond it, or out of the camera's view, nothing is simulated
///   and the skinned pose is drawn; inside the last 15% of it the drawn pose is lerped between
///   skinned and simulated (<c>sub_821E34B0</c>).
/// - The cloth normals are rebuilt from the cloth's own triangle list after each step and are
///   what the next step's wind term reads (<c>sub_822BA0B0</c>).
///
/// The guest solved on its own hardware thread while the render thread built the frame; here
/// the solve runs as a task started at the end of one frame's process and collected at the
/// start of the next, so a frame of latency buys the main thread back. What stays on the main
/// thread is the rig read, the frustum test and one in-place vertex write per surface. A prop
/// whose cloth has come to rest sleeps until its transform or the wind changes.
///
/// The parent's copies of the driven surfaces are hidden through <see cref="Refii.Entities.Engine_HiddenClusters"/>,
/// which owns the surface hiding for the body; this node draws them instead.
///
/// A TITLE WHOSE GUEST STATES ITS CLOTH (<see cref="Refii.Host.HostBridge.ClothStated"/>: Fable 3)
/// is never simulated here. Each frame the body takes the pieces the guest's draw published for
/// its entity (Fable3/src/hooks/src/cloth_hooks.cpp), joined by model and record, and draws their
/// vertices blended between the last pose of the previous game tick and the newest at the shared
/// draw tick (<see cref="Engine_ClothStated"/>). A piece the guest did not draw as cloth in its last
/// frame shows the parent's own skinned surfaces, as the guest then draws its skinned submesh.
/// </summary>
[Tool]
[GlobalClass]
public partial class Engine_ClothBody : MeshInstance3D
{
    public const string NodeName = "ClothBody";

    /// <summary>The <c>refii.toml</c> CVar scaling each entity's stated maximum cloth simulation range.</summary>
    public const string DistanceScaleKey = "cloth_distance_scale";

    /// <summary>Optional test/debug override for <see cref="ClothDistanceScale"/>; null reads <c>refii.toml</c>.</summary>
    public static float? DistanceScaleOverride;

    private static long _distanceScaleGeneration = -1;
    private static float _cachedDistanceScale = 1.0f;

    /// <summary>
    /// Live multiplier (<c>cloth_distance_scale</c>) on each entity's stated cloth simulation distance,
    /// cached per <see cref="Refii.Core.Engine_Switches.Generation"/> so per-frame checks cost zero allocations.
    /// </summary>
    public static float ClothDistanceScale
    {
        get
        {
            if (DistanceScaleOverride is { } forced)
            {
                return Math.Clamp(forced, 0.0f, 10.0f);
            }

            long gen = Refii.Core.Engine_Switches.Generation;
            if (gen == Volatile.Read(ref _distanceScaleGeneration))
            {
                return _cachedDistanceScale;
            }

            float scale = 1.0f;
            try
            {
                scale = Math.Clamp(
                    Refii.Core.Engine_RefiiConfig.Float(
                        Refii.Core.Engine_RefiiConfig.Read(out _), DistanceScaleKey, 1.0f),
                    0.0f, 10.0f);
            }
            catch (Exception)
            {
                scale = 1.0f;
            }

            _cachedDistanceScale = scale;
            Volatile.Write(ref _distanceScaleGeneration, gen);
            return scale;
        }
    }

    /// <summary>
    /// Computes the effective cloth simulation cutoff distance in metres from the entity's stated
    /// range and <paramref name="scale"/>. Pure helper safe for headless unit tests.
    /// </summary>
    public static float EffectiveMaxDistance(float statedDistance, float scale)
    {
        if (!float.IsFinite(statedDistance) || statedDistance <= 0.0f ||
            !float.IsFinite(scale) || scale <= 0.0f)
        {
            return 0.0f;
        }

        return statedDistance * Math.Clamp(scale, 0.0f, 10.0f);
    }

    /// <summary>
    /// <c>flt_83317D74</c>: the distance a twin's constructor (<c>sub_82AA2658</c>) gives it before its
    /// renderable states one. Used only for a body whose entity states none.
    /// </summary>
    public const float DefaultMaxClothDistance = 20.0f;

    /// <summary><c>flt_8209D568</c>: the fade begins at this fraction of the distance.</summary>
    public const float FadeStart = 0.85f;

    /// <summary><c>flt_83317E84</c>: the frame dt is clamped here before stepping.</summary>
    public const float FrameDtClamp = 0.2f;

    /// <summary><c>flt_8209F1C8</c>: substeps per second the step is divided by.</summary>
    public const float SubstepRate = 20.0f;

    /// <summary>A root move of more than this, squared, resets the cloth to its skinned pose.</summary>
    public const float TeleportResetDistanceSquared = 1.0f;

    /// <summary>Beyond the distance the skinned pose is refreshed on this cadence, not every frame.</summary>
    public const int FarRefreshFrames = 4;

    /// <summary>A prop whose vertices all moved less than this, squared, for <see cref="SleepAfterSteps"/> steps sleeps.</summary>
    public const float SleepMoveSquared = 1.0e-8f;

    public const int SleepAfterSteps = 60;

    /// <summary>A transform change larger than this wakes a sleeping prop.</summary>
    public const float WakeMoveSquared = 1.0e-8f;

    public static readonly PhysVec4 GravityDown = new(0.0f, -9.8f, 0.0f, 0.0f);

    private static readonly List<WeakReference<Engine_ClothBody>> Registry = new();

    private static long _solveTicks;

    private static long _uploadTicks;

    private static long _mainTicks;

    private static int _stepped;

    private static int _slept;

    private static int _frames;

    private readonly List<ClothInstance> _instances = new();

    private readonly List<ClothPiece> _pieces = new();

    private readonly List<PhysVec4[]> _drawn = new();

    private readonly List<Transform3D[]> _inverseRest = new();

    private readonly List<int[]> _usedBones = new();

    private ClothPatch? _patch;

    private ArrayMesh? _source;

    private Skeleton3D? _skeleton;

    private ClothSolveGate? _solveGate;

    private float _jobDt;

    private bool _jobStepped;

    private int _farFrames;

    private bool _sleeping;

    private PhysMat4 _sleptAt;

    private Vector3 _sleptWind;

    private UInt128 _appliedCollapse;

    private long _lastSolveTicks;

    private long _lastUploadTicks;

    private Aabb _bounds;

    /// <summary>Whether this cloth body casts its own shadow rather than delegating garment shadows to the parent's shadow proxy.</summary>
    private bool _castsOwnShadow;

    /// <summary>The entity a body's parent stands for: GameEntities' meta on the entity node.</summary>
    private static StringName? _entityAddressMeta;
    private static StringName EntityAddressMeta => _entityAddressMeta ??= "entity_address";

    [Export]
    public bool Simulate { get; set; } = true;

    public IReadOnlyList<ClothInstance> Instances => _instances;

    public int PieceCount => _pieces.Count;

    public UInt128 DrivenMask => _patch?.DrivenMask ?? UInt128.Zero;

    /// <summary>Whether the parent's mesh is one this body was bound to.</summary>
    public bool Bound(Mesh? mesh) => _source is not null && ReferenceEquals(_source, mesh);

    private static readonly Dictionary<Node, Engine_ClothBody> ByParent = new();

    /// <summary>The body under <paramref name="node"/>, or null (zero-alloc cached parent lookup).</summary>
    public static Engine_ClothBody? Of(Node node) =>
        ByParent.TryGetValue(node, out Engine_ClothBody? body) && GodotObject.IsInstanceValid(body)
            ? body
            : null;

    /// <summary>
    /// Gives <paramref name="node"/> a cloth body for <paramref name="mesh"/> when any of the
    /// models behind it carries a cloth block that joins to the mesh; replaces one bound to a
    /// different mesh; removes one when nothing joins. Returns the body or null. The parent's
    /// driven surfaces are hidden here, synchronously, so a cluster pass that follows sees them.
    /// </summary>
    public static Engine_ClothBody? Attach(MeshInstance3D node, Mesh? mesh, IReadOnlyList<string> modelPaths)
    {
        Engine_ClothBody? existing = Of(node);
        if (existing is not null && existing.Bound(mesh))
        {
            existing.RefreshSkeleton(node);
            return existing;
        }

        Detach(node);

        if (mesh is not ArrayMesh source)
        {
            return null;
        }

        // A morphed model carries no cloth definition in Fable 2's guest (its record copies drop
        // the pointer), so its garments draw GPU-skinned; the same here, for a title whose guest
        // does that (Engine_TitleGame.MorphedModelsKeepCloth).
        if (!Refii.Core.Engine_TitleGame.Active.MorphedModelsKeepCloth &&
            source.HasMeta(Refii.Hero.Engine_HeroBodyMorph.MorphedMeta))
        {
            return null;
        }

        bool any = false;
        foreach (string path in modelPaths)
        {
            if (Engine_PhysicsIndex.HasCloth(path))
            {
                any = true;
                break;
            }
        }

        if (!any)
        {
            return null;
        }

        List<ClothPiece> pieces = Engine_ClothPieces.ForMesh(
            modelPaths, source, Refii.Core.Engine_MemoryHygiene.ResolveClothPart);
        if (pieces.Count == 0)
        {
            return null;
        }

        // A piece with no buildable surface would shift every later piece onto its neighbour's.
        pieces.RemoveAll(piece => !ClothPatch.Capturable(piece));
        if (pieces.Count == 0)
        {
            return null;
        }

        ClothPatch? patch = ClothPatch.Capture(pieces);
        if (patch is null)
        {
            return null;
        }

        bool rigged = Refii.Models.Engine_MdlRig.TryFrom(source) is not null;
        bool castsOwnShadow = !rigged && node.CastShadow != GeometryInstance3D.ShadowCastingSetting.Off;
        var body = new Engine_ClothBody
        {
            Name = NodeName,
            Visible = node.IsVisibleInTree(),
            Layers = node.Layers,
            CastShadow = rigged ? GeometryInstance3D.ShadowCastingSetting.Off : node.CastShadow,
            _castsOwnShadow = castsOwnShadow,
            GIMode = node.GIMode,
            VisibilityRangeBegin = node.VisibilityRangeBegin,
            VisibilityRangeEnd = node.VisibilityRangeEnd,
            VisibilityRangeBeginMargin = node.VisibilityRangeBeginMargin,
            VisibilityRangeEndMargin = node.VisibilityRangeEndMargin,
            VisibilityRangeFadeMode = node.VisibilityRangeFadeMode,
        };

        body.Bind(source, pieces, patch);
        node.AddChild(body);
        ByParent[node] = body;
        body.Owner = node.Owner ?? node;
        if (!rigged)
        {
            Refii.Lighting.Engine_ShadowReach.Adopt(body);
        }
        // The body's tint and fade as they stand; later changes arrive with the body's look.
        Refii.Entities.Engine_EntityAppearance.MirrorToCloth(node);
        // Under classic the cloth casts into the guest's cascades with the body it is part of.
        Refii.Models.Engine_ClassicCasters.Register(body, dynamic: true);

        Refii.Entities.Engine_HiddenClusters.SetClothSurfaces(node, patch.DrivenMask, castsOwnShadow);
        return body;
    }

    public static void Detach(MeshInstance3D node)
    {
        Engine_ClothBody? body = Of(node);
        if (body is null)
        {
            return;
        }

        Refii.Entities.Engine_HiddenClusters.SetClothSurfaces(node, UInt128.Zero);
        ByParent.Remove(node);
        body.Collect();
        node.RemoveChild(body);
        body.QueueFree();
    }

    private void Bind(ArrayMesh source, List<ClothPiece> pieces, ClothPatch patch)
    {
        _source = source;
        _patch = patch;
        _pieces.Clear();
        _instances.Clear();
        _drawn.Clear();
        _inverseRest.Clear();
        _usedBones.Clear();
        _cachedDistanceParent = null;
        _cachedEntityAddress = 0u;
        _cachedStatedMaxDistance = DefaultMaxClothDistance;
        _lastDistanceMetaCheckFrame = ulong.MaxValue;
        _hasOracleBounds = false;

        foreach (ClothPiece piece in pieces)
        {
            ClothInstance instance = ClothInstance.Create();
            instance.GravityDirWorld = GravityDown;
            instance.Bind(piece.Asset);

            _pieces.Add(piece);
            _instances.Add(instance);
            _drawn.Add(new PhysVec4[piece.Asset.VertexCount]);
            _inverseRest.Add(Array.Empty<Transform3D>());
            _usedBones.Add(UsedBones(piece.Asset));
        }

        Mesh = patch.Built;
        PackAll();
        _patch.Upload();
        ApplyBounds();

        GD.Print($"[physics] {source.ResourceName}: {_instances.Count} cloth piece(s) bound, " +
            $"standing in for {PopCount(patch.DrivenMask)} body surface(s)");
    }

    /// <summary>The distinct bone ids a piece's driver and colliders name, so the palette reads only those.</summary>
    private static int[] UsedBones(ClothAsset asset)
    {
        var used = new HashSet<int>();
        if (asset.Driver is not null)
        {
            foreach (byte id in asset.Driver.BoneIndices)
            {
                used.Add(id);
            }
        }

        foreach (SphereCollider c in asset.Spheres)
        {
            if (c.BoneIndex >= 0) used.Add(c.BoneIndex);
        }

        foreach (PlaneCollider c in asset.Planes)
        {
            if (c.BoneIndex >= 0) used.Add(c.BoneIndex);
        }

        foreach (CapsuleCollider c in asset.Capsules)
        {
            if (c.BoneIndex >= 0) used.Add(c.BoneIndex);
        }

        foreach (BoxCollider c in asset.Boxes)
        {
            if (c.BoneIndex >= 0) used.Add(c.BoneIndex);
        }

        var list = new List<int>(used);
        list.Sort();
        return list.ToArray();
    }

    private static int _liveBodyCount;

    /// <summary>True when one or more live <see cref="Engine_ClothBody"/> instances exist in the scene tree.</summary>
    public static bool HasActiveBodies => System.Threading.Volatile.Read(ref _liveBodyCount) > 0;

    internal static Action<bool>? ActiveBodiesChanged;

    private static void PublishActiveBodiesLocked(int count)
    {
        bool wasActive = System.Threading.Volatile.Read(ref _liveBodyCount) > 0;
        System.Threading.Volatile.Write(ref _liveBodyCount, count);
        bool nowActive = count > 0;
        if (wasActive != nowActive)
        {
            ActiveBodiesChanged?.Invoke(nowActive);
        }
    }

    public override void _Ready()
    {
        // Ticked sequentially by Engine_ClothTickNode at ProcessPriority = 530 (after GameEntities).
        ProcessPriority = 530;
        lock (Registry)
        {
            Registry.Add(new WeakReference<Engine_ClothBody>(this));
            PublishActiveBodiesLocked(Registry.Count);
        }

        SetProcess(false);
    }

    private static readonly List<Engine_ClothBody> _tickScratch = new();

    /// <summary>Ticks all live, in-tree cloth bodies from a single manager node (collapsing N native _Process calls to 1).</summary>
    public static void TickAll(double delta)
    {
        using var _framePhase = Refii.Core.Engine_FramePhases.Measure("cloth_tick");
        _tickScratch.Clear();
        lock (Registry)
        {
            bool removed = false;
            for (int i = Registry.Count - 1; i >= 0; i--)
            {
                if (!Registry[i].TryGetTarget(out Engine_ClothBody? body) || !GodotObject.IsInstanceValid(body))
                {
                    Registry.RemoveAt(i);
                    removed = true;
                    continue;
                }

                if (body.IsInsideTree())
                {
                    _tickScratch.Add(body);
                }
            }
            if (removed)
            {
                PublishActiveBodiesLocked(Registry.Count);
            }
        }

        for (int i = 0; i < _tickScratch.Count; i++)
        {
            _tickScratch[i].Tick(delta);
        }

        _tickScratch.Clear();
    }

    /// <summary>
    /// Collects and uploads all active cloth solves at the end of the main-thread <c>_Process</c>
    /// phase (via <see cref="Refii.Core.Engine_FrameEndNode"/>) before <c>RenderingServer::draw()</c> begins.
    /// </summary>
    public static void LandAll()
    {
        lock (Registry)
        {
            foreach (WeakReference<Engine_ClothBody> reference in Registry)
            {
                if (reference.TryGetTarget(out Engine_ClothBody? body) && GodotObject.IsInstanceValid(body))
                {
                    body.Land();
                }
            }
        }
    }

    private static int _lagged;

    /// <summary>
    /// Writes the solve to the surface before the frame draws so cloth never lags one frame
    /// behind the character's skeleton and world transform. Main thread only.
    /// </summary>
    private void Land()
    {
        if (_solveGate is not { HasUnuploadedStep: true } || _patch is null)
        {
            return;
        }

        if (!_solveGate.IsLatestClaimed)
        {
            System.Threading.Interlocked.Increment(ref _lagged);
        }

        Collect();
        if (!_solveGate.TryConsumeUpload())
        {
            return;
        }

        long uploadFrom = System.Diagnostics.Stopwatch.GetTimestamp();
        _patch.Upload();
        ApplyBounds();
        SyncCollapse();
        _lastUploadTicks = System.Diagnostics.Stopwatch.GetTimestamp() - uploadFrom;
        System.Threading.Interlocked.Add(ref _uploadTicks, _lastUploadTicks);
    }

    public override void _ExitTree()
    {
        if (GetParent() is { } parent &&
            ByParent.TryGetValue(parent, out Engine_ClothBody? current) &&
            ReferenceEquals(current, this))
        {
            ByParent.Remove(parent);
        }
        Collect();
        if (_clothVisibilitySlot >= 0)
        {
            Refii.Core.Engine_VisibilityOracle.Unregister(_clothVisibilitySlot);
            _clothVisibilitySlot = -1;
        }
        _hasOracleBounds = false;
        _cachedDistanceParent = null;
        _lastDistanceMetaCheckFrame = ulong.MaxValue;
        lock (Registry)
        {
            Registry.RemoveAll(r => !r.TryGetTarget(out Engine_ClothBody? b) || ReferenceEquals(b, this));
            PublishActiveBodiesLocked(Registry.Count);
        }
    }

    /// <summary>Completes or steals a pending solve; the body's state is then quiescent.</summary>
    private void Collect()
    {
        if (_solveGate is not { HasPendingStep: true })
        {
            return;
        }

        try
        {
            _solveGate.CompleteOrSteal();
        }
        catch (Exception e)
        {
            GD.PushError($"[physics] cloth solve failed: {e.Message}");
        }
    }

    public static bool ShouldRemainVisible(bool parentVisibleInTree, bool frozenHidden) =>
        !frozenHidden && parentVisibleInTree;

    public override void _Process(double delta) => Tick(delta);

    internal void Tick(double delta)
    {
        long mainFrom = System.Diagnostics.Stopwatch.GetTimestamp();

        if (_patch is null || _instances.Count == 0 || GetParent() is not MeshInstance3D parent)
        {
            Collect();
            return;
        }

        // A solve normally lands in LandAll before the draw; one still pending here (a frame
        // that drew nothing) lands now. One still RUNNING owns this body's arrays: no new step
        // until it is done.
        Land();
        if (_solveGate is { HasPendingStep: true })
        {
            return;
        }

        if (!Bound(Refii.Entities.Engine_BodyVariants.SourceMesh(parent)))
        {
            // The entity changed model; the owner re-attaches on that path. Draw nothing stale.
            if (Visible)
            {
                Visible = false;
            }
            return;
        }

        bool wantVisible = ShouldRemainVisible(
            parent.IsVisibleInTree(),
            Refii.Core.Engine_CullingAudit.IsNodeFrozenHidden(GetInstanceId()));
        if (Visible != wantVisible)
        {
            Visible = wantVisible;
        }
        if (wantVisible)
        {
            float parentRangeEnd = parent.VisibilityRangeEnd;
            if (parentRangeEnd > 0.0f)
            {
                if (!Mathf.IsEqualApprox(VisibilityRangeEnd, parentRangeEnd))
                {
                    VisibilityRangeEnd = parentRangeEnd;
                    VisibilityRangeEndMargin = parent.VisibilityRangeEndMargin;
                }
            }
            else if (_skeleton is null && _hasStaticWorldCache)
            {
                float far = EffectiveMaxDistance(StatedMaxDistance(parent), ClothDistanceScale) + 6.0f;
                if (far > 0.0f && !Mathf.IsEqualApprox(VisibilityRangeEnd, far))
                {
                    VisibilityRangeEnd = far;
                    VisibilityRangeEndMargin = 2.0f;
                }
            }
        }
        if (!wantVisible)
        {
            return;
        }

        EnsureSkeleton(parent);
        if (Refii.Core.Engine_CullingAudit.FreezeFreeCamActive && _wasCulledByOracle)
        {
            System.Threading.Interlocked.Increment(ref _slept);
            return;
        }
        bool inView = true;
        float weight = Simulate ? FadeWeight(parent, out inView) : 0.0f;
        bool step = weight > 0.0f;

        if (!step)
        {
            // Unrigged props (banners, bunting, cobwebs) have no skeleton to follow when out of
            // cloth range or off-screen, and rigged characters behind the camera need no upload.
            if (_skeleton is null || !inView)
            {
                System.Threading.Interlocked.Increment(ref _slept);
                return;
            }

            // The guest draws the GPU-skinned submesh instead; ours refreshes the skinned pose
            // on a cadence so a far character still wears its coat in the right place.
            if (++_farFrames < FarRefreshFrames)
            {
                return;
            }

            _farFrames = 0;
        }

        PhysMat4 world;
        if (_skeleton is null)
        {
            EnsureStaticWorldCache(parent);
            world = _staticPhysWorld;
        }
        else
        {
            world = Engine_PhysicsMatrix.FromTransform3D(parent.GlobalTransform);
        }
        Vector3 wind = Refii.Level.Engine_Weather.WindWorld;
        bool windBlowing = wind.LengthSquared() > 0.01f;
        if (_skeleton is null)
        {
            _staticWindTime += Refii.Core.Engine_DrawAdvance.Seconds(delta);
            if (windBlowing)
            {
                wind = ComputeStaticBannerWind(wind, _staticPhysWorld, _staticBannerTraits, _staticWindTime);
            }
        }

        if (_sleeping)
        {
            if (_skeleton is null && windBlowing)
            {
                _sleeping = false;
            }
            else if (!Woken(world, wind))
            {
                System.Threading.Interlocked.Increment(ref _slept);
                return;
            }

            _sleeping = false;
        }

        float simDelta = (float)delta;
        if (step && _skeleton is null)
        {
            _staticStepAccum += simDelta;
            float interval = StaticBannerStepIntervalSeconds(_lastMinEyeDistanceSq);
            if (_staticHasSteppedOnce && _staticStepAccum < interval)
            {
                System.Threading.Interlocked.Increment(ref _slept);
                return;
            }
            simDelta = _staticHasSteppedOnce ? _staticStepAccum : simDelta;
            _staticStepAccum = _staticHasSteppedOnce ? 0.0f : ComputeStaticBannerStepStagger(_staticBannerTraits, interval);
            _staticHasSteppedOnce = true;
        }

        // dt = min(frame, 0.2) / max(1, ceil(dt * 20)), one step (sub_821E3180).
        float dt = Math.Clamp(simDelta, 0.0f, FrameDtClamp);
        float parts = MathF.Max(1.0f, MathF.Ceiling(dt * SubstepRate));
        float subDt = dt / parts;

        for (int i = 0; i < _instances.Count; i++)
        {
            ClothInstance inst = _instances[i];
            inst.LodWeight = weight;
            inst.WindDirWorld = PhysVec4.FromVector3(wind, 0.0f);
            inst.XformPrev = inst.XformCur;
            inst.XformCur = world;
            FillPalette(i);
        }

        _jobDt = step ? subDt : 0.0f;
        _jobStepped = step;
        (_solveGate ??= new ClothSolveGate(Solve)).Schedule();
        System.Threading.Interlocked.Increment(ref _stepped);
        System.Threading.Interlocked.Add(ref _mainTicks, System.Diagnostics.Stopwatch.GetTimestamp() - mainFrom);
    }

    /// <summary>The whole step for every piece, on a worker: pure C# over this body's own arrays.</summary>
    private void Solve()
    {
        long from = System.Diagnostics.Stopwatch.GetTimestamp();
        long allocFrom = System.GC.GetAllocatedBytesForCurrentThread();
        bool windActiveForBanner = _instances.Count > 0 && _instances[0].WindDirWorld.X * _instances[0].WindDirWorld.X +
            _instances[0].WindDirWorld.Y * _instances[0].WindDirWorld.Y +
            _instances[0].WindDirWorld.Z * _instances[0].WindDirWorld.Z > 0.01f;
        bool still = _jobStepped && _skeleton is null && !windActiveForBanner;

        for (int i = 0; i < _instances.Count; i++)
        {
            ClothInstance inst = _instances[i];

            PhysVec4 moved = PhysVec4.Sub(inst.XformCur.R3, inst.XformPrev.R3);
            bool flipped = PhysVec4.MSum3(inst.XformCur.R0, inst.XformPrev.R0).X < -0.5f ||
                           PhysVec4.MSum3(inst.XformCur.R2, inst.XformPrev.R2).X < -0.5f;
            if (flipped || PhysVec4.MSum3(moved, moved).X > TeleportResetDistanceSquared)
            {
                inst.ResetToSkinned();
            }

            Engine_ClothSolver.TransformCollidersToWorld(inst);
            Engine_ClothSolver.SimulateInstance(inst, _jobDt);
            Engine_ClothSolver.SanitizeAndCheckRunaway(inst);

            int collided = 0;
            foreach (PhysVec4 flag in inst.CollidedFlags)
            {
                if (flag.X != 0.0f)
                {
                    collided++;
                }
            }

            inst.CollidedVertices = collided;

            PhysVec4[] drawn = _drawn[i];
            Engine_ClothSolver.DrawnPositions(inst, drawn);
            Engine_ClothSolver.ComputeNormals(inst, drawn);
            Engine_ClothSolver.ComputeTangents(inst, drawn);
            _patch!.Pack(i, drawn, inst.VertexNormals, inst.Tangents);

            if (inst.LastMoveSquared < SleepMoveSquared)
            {
                inst.StillSteps++;
            }
            else
            {
                inst.StillSteps = 0;
            }

            still &= inst.StillSteps >= SleepAfterSteps;
        }

        if (still)
        {
            _sleeping = true;
            _sleptAt = _instances[0].XformCur;
            _sleptWind = new Vector3(_instances[0].WindDirWorld.X, _instances[0].WindDirWorld.Y, _instances[0].WindDirWorld.Z);
        }

        _lastSolveTicks = System.Diagnostics.Stopwatch.GetTimestamp() - from;
        System.Threading.Interlocked.Add(ref _solveTicks, _lastSolveTicks);
        Refii.Core.Engine_GcFrames.Note(ref Refii.Core.Engine_GcFrames.ClothBytes,
            System.GC.GetAllocatedBytesForCurrentThread() - allocFrom);
    }

    private bool Woken(in PhysMat4 world, Vector3 wind)
    {
        if (wind.DistanceSquaredTo(_sleptWind) > WakeMoveSquared)
        {
            return true;
        }

        for (int row = 0; row < 4; row++)
        {
            PhysVec4 d = PhysVec4.Sub(world[row], _sleptAt[row]);
            if (PhysVec4.MSum4(d, d).X > WakeMoveSquared)
            {
                return true;
            }
        }

        return false;
    }

    private void PackAll()
    {
        for (int i = 0; i < _instances.Count; i++)
        {
            ClothInstance inst = _instances[i];
            PhysVec4[] drawn = _drawn[i];
            Engine_ClothSolver.DrawnPositions(inst, drawn);
            Engine_ClothSolver.ComputeNormals(inst, drawn);
            Engine_ClothSolver.ComputeTangents(inst, drawn);
            _patch!.Pack(i, drawn, inst.VertexNormals, inst.Tangents);
        }
    }

    /// <summary>
    /// An in-place vertex write does not move the mesh's bounds, so the instance's are set
    /// from the solver's own AABB of every piece, in the model's space.
    /// </summary>
    private void ApplyBounds()
    {
        bool any = false;
        var min = Vector3.Zero;
        var max = Vector3.Zero;
        foreach (ClothInstance inst in _instances)
        {
            var lo = new Vector3(inst.BoundsMin.X, inst.BoundsMin.Y, inst.BoundsMin.Z);
            var hi = new Vector3(inst.BoundsMax.X, inst.BoundsMax.Y, inst.BoundsMax.Z);
            if (!lo.IsFinite() || !hi.IsFinite())
            {
                continue;
            }

            if (!any)
            {
                min = lo;
                max = hi;
                any = true;
                continue;
            }

            min = min.Min(lo);
            max = max.Max(hi);
        }

        if (!any)
        {
            return;
        }

        var bounds = new Aabb(min, (max - min).Max(new Vector3(0.01f, 0.01f, 0.01f)));
        if (_bounds.Size != Vector3.Zero && _bounds.Encloses(bounds))
        {
            return;
        }

        _bounds = bounds.Grow(0.25f);
        CustomAabb = _bounds;
    }

    private bool _wasCulledByOracle;
    private int _clothVisibilitySlot = -1;
    private bool _hasOracleBounds;
    private Vector3 _lastOracleCenter;
    private Vector3 _lastOracleHalfExtents;
    private float _lastOracleFar;
    private MeshInstance3D? _cachedDistanceParent;
    private uint _cachedEntityAddress;
    private float _cachedStatedMaxDistance = DefaultMaxClothDistance;
    private ulong _lastDistanceMetaCheckFrame = ulong.MaxValue;
    private bool _hasStaticWorldCache;
    private MeshInstance3D? _staticWorldParent;
    private PhysMat4 _staticPhysWorld;
    private Vector3 _staticWorldCenter;
    private Vector3 _staticWorldHalf;
    private float _staticStepAccum;
    private bool _staticHasSteppedOnce;
    private float _lastMinEyeDistanceSq;
    private StaticBannerWindTraits _staticBannerTraits;
    private double _staticWindTime;

    /// <summary>Cached deterministic per-banner wind turbulence traits derived from world position and orientation.</summary>
    public readonly record struct StaticBannerWindTraits(float U0, float U1, float U2, float U3);

    private static uint AvalancheHash(uint x)
    {
        x ^= x >> 16;
        x *= 0x7FEB352Du;
        x ^= x >> 15;
        x *= 0x846CA68Bu;
        x ^= x >> 16;
        return x;
    }

    /// <summary>
    /// Computes deterministic, orientation- and 3D-position-sensitive turbulence traits for a static banner
    /// so paired/mirrored banners on opposite sides of a road never share aliased phases or identical frequencies.
    /// </summary>
    public static StaticBannerWindTraits ComputeStaticBannerTraits(in PhysMat4 world)
    {
        unchecked
        {
            int qx = (int)MathF.Round(world.R3.X * 2.0f);
            int qy = (int)MathF.Round(world.R3.Y * 2.0f);
            int qz = (int)MathF.Round(world.R3.Z * 2.0f);
            int fx = (int)MathF.Round(world.R2.X * 4.0f);
            int fz = (int)MathF.Round(world.R2.Z * 4.0f);
            int rx = (int)MathF.Round(world.R0.X * 4.0f);
            int rz = (int)MathF.Round(world.R0.Z * 4.0f);

            uint h = 0x9E3779B9u;
            h = AvalancheHash(h ^ (uint)qx);
            h = AvalancheHash(h ^ ((uint)qy * 0x85EBCA6Bu));
            h = AvalancheHash(h ^ ((uint)qz * 0xC2B2AE35u));
            h = AvalancheHash(h ^ ((uint)fx * 0x27D4EB2Fu));
            h = AvalancheHash(h ^ ((uint)fz * 0x165667B1u));
            h = AvalancheHash(h ^ ((uint)rx * 0x9E3779B1u));
            h = AvalancheHash(h ^ ((uint)rz * 0xD3A2646Cu));

            const float Inv24 = 1.0f / 16777216.0f;
            uint h0 = AvalancheHash(h ^ 0xA511E9B3u);
            uint h1 = AvalancheHash(h ^ 0x63D83595u);
            uint h2 = AvalancheHash(h ^ 0xB5297A4Du);
            uint h3 = AvalancheHash(h ^ 0x1B56C4E9u);
            return new StaticBannerWindTraits(
                (h0 & 0x00FFFFFFu) * Inv24,
                (h1 & 0x00FFFFFFu) * Inv24,
                (h2 & 0x00FFFFFFu) * Inv24,
                (h3 & 0x00FFFFFFu) * Inv24);
        }
    }

    /// <summary>Deterministic initial step-accumulator stagger in <c>[0, intervalSec)</c> so nearby banners do not step in lock-step.</summary>
    public static float ComputeStaticBannerStepStagger(in PhysMat4 world, float intervalSec) =>
        ComputeStaticBannerStepStagger(ComputeStaticBannerTraits(world), intervalSec);

    /// <summary>Deterministic initial step-accumulator stagger in <c>[0, intervalSec)</c> from cached traits.</summary>
    public static float ComputeStaticBannerStepStagger(in StaticBannerWindTraits traits, float intervalSec) =>
        intervalSec > 0.0f ? traits.U3 * intervalSec : 0.0f;

    /// <summary>
    /// Computes desynchronized, wind-advected per-banner world wind from <paramref name="baseWind"/>
    /// and pause-aware simulation time <paramref name="simTimeSec"/>.
    /// </summary>
    public static Vector3 ComputeStaticBannerWind(Vector3 baseWind, in PhysMat4 world, double simTimeSec) =>
        ComputeStaticBannerWind(baseWind, world, ComputeStaticBannerTraits(world), simTimeSec);

    /// <summary>
    /// Computes desynchronized, wind-advected per-banner world wind using precomputed <paramref name="traits"/>.
    /// </summary>
    public static Vector3 ComputeStaticBannerWind(
        Vector3 baseWind, in PhysMat4 world, in StaticBannerWindTraits traits, double simTimeSec)
    {
        float horizSq = (baseWind.X * baseWind.X) + (baseWind.Z * baseWind.Z);
        if (horizSq <= 1e-6f && baseWind.LengthSquared() <= 0.01f)
        {
            return baseWind;
        }

        const float TwoPi = MathF.PI * 2.0f;
        float t = (float)simTimeSec;

        float horizLen = MathF.Sqrt(MathF.Max(horizSq, 1e-6f));
        float dirX = horizSq > 1e-6f ? baseWind.X / horizLen : 1.0f;
        float dirZ = horizSq > 1e-6f ? baseWind.Z / horizLen : 0.0f;
        float alongWind = (world.R3.X * dirX) + (world.R3.Z * dirZ);
        float acrossWind = (-world.R3.X * dirZ) + (world.R3.Z * dirX);

        float phi1 = traits.U0 * TwoPi;
        float phi2 = traits.U1 * TwoPi;
        float phi3 = traits.U2 * TwoPi;
        float phiEnv = traits.U3 * TwoPi;

        // Per-banner incommensurate frequencies so paired banners never lock back into phase.
        float w1 = 1.35f + (0.95f * traits.U0);
        float w2 = 2.40f + (1.45f * traits.U1);
        float w3 = 1.70f + (1.25f * traits.U2);
        float wEnv = 0.55f + (0.35f * traits.U3);

        // Advect macro-gust downwind while preserving independent local eddy phases.
        float p1 = (t * w1) - (alongWind * 0.22f) + (acrossWind * 0.17f) + phi1;
        float p2 = (t * w2) - (alongWind * 0.31f) - (acrossWind * 0.23f) + phi2;
        float p3 = (t * w3) + (acrossWind * 0.29f) - (alongWind * 0.14f) + phi3;

        float env = 0.72f + (0.28f * MathF.Sin((t * wEnv) + phiEnv));
        float gust = Math.Clamp(env + (0.38f * MathF.Sin(p1)) + (0.20f * MathF.Cos(p2)), 0.32f, 1.62f);

        float crossTerm = (0.32f * MathF.Sin(p3)) + (0.14f * MathF.Cos((p3 * 1.61f) + phi1));
        float updraft = horizLen * (0.10f * MathF.Sin((p2 * 0.83f) + phi3));

        return new Vector3(
            (baseWind.X * gust) - (baseWind.Z * crossTerm),
            (baseWind.Y * gust) + updraft,
            (baseWind.Z * gust) + (baseWind.X * crossTerm));
    }

    public static float StaticBannerStepIntervalSeconds(float minDistanceSq) =>
        minDistanceSq >= 400.0f ? (1.0f / 15.0f) : (1.0f / 30.0f);

    private void EnsureStaticWorldCache(MeshInstance3D parent)
    {
        if (_hasStaticWorldCache && ReferenceEquals(_staticWorldParent, parent))
        {
            return;
        }

        Transform3D world = parent.GlobalTransform;
        _staticPhysWorld = Engine_PhysicsMatrix.FromTransform3D(world);
        _staticBannerTraits = ComputeStaticBannerTraits(_staticPhysWorld);
        ComputeWorldBounds(parent, out _staticWorldCenter, out _staticWorldHalf, world);
        _staticWorldParent = parent;
        _hasStaticWorldCache = true;
    }

    private void DampVelocitiesOnWake()
    {
        for (int i = 0; i < _instances.Count; i++)
        {
            ClothInstance inst = _instances[i];
            int len = Math.Min(inst.PosCur.Length, inst.PosPrev.Length);
            if (len > 0)
            {
                Array.Copy(inst.PosCur, inst.PosPrev, len);
            }

            inst.XformPrev = inst.XformCur;
        }
    }

    /// <summary>Computes tight world bounds from cloth instances' spheres for Oracle registration.</summary>
    private void ComputeWorldBounds(MeshInstance3D parent, out Vector3 center, out Vector3 halfExtents) =>
        ComputeWorldBounds(parent, out center, out halfExtents, parent.GlobalTransform);

    private void ComputeWorldBounds(MeshInstance3D parent, out Vector3 center, out Vector3 halfExtents, in Transform3D world)
    {
        float scale = world.Basis.Scale.Length() * 0.577350269f;
        Aabb? merged = null;
        for (int i = 0; i < _instances.Count; i++)
        {
            PhysVec4 sphere = _instances[i].BoundsSphere;
            Vector3 c = world * new Vector3(sphere.X, sphere.Y, sphere.Z);
            float r = MathF.Max(sphere.W * scale, 0.35f);
            var box = new Aabb(c - new Vector3(r, r, r), new Vector3(r * 2f, r * 2f, r * 2f));
            merged = merged.HasValue ? merged.Value.Merge(box) : box;
        }

        if (merged is { } wb)
        {
            center = wb.GetCenter();
            halfExtents = (wb.Size * 0.5f).Max(new Vector3(0.35f, 0.35f, 0.35f));
            return;
        }

        center = world.Origin;
        halfExtents = new Vector3(0.5f, 0.5f, 0.5f);
    }

    /// <summary>
    /// <c>sub_821E34B0</c>: d = |twin+0x150 translation − view+0x50 eye|; 0 when d is at or beyond
    /// the twin's distance (<c>lfs f31, 0x128(r30)</c> / <c>fcmpu f30, f31</c> / <c>bge</c>) or the
    /// pieces are occluded/out of frustum via <see cref="Refii.Core.Engine_VisibilityOracle"/>, 1 within 85% of it, a ramp
    /// between. Every view counts: in view is in any view's frustum &amp; unoccluded, d is to the nearest eye.
    /// </summary>
    private float FadeWeight(MeshInstance3D parent, out bool inView)
    {
        float scale = ClothDistanceScale;
        if (scale <= 0.0f)
        {
            inView = false;
            return 0.0f;
        }

        if (Refii.Core.Engine_VisibilityOracle.ViewCount == 0)
        {
            Refii.Core.Engine_VisibilityOracle.BeginFrame(
                0, Refii.Core.Engine_Views.Primary(GetViewport()?.GetCamera3D()));
        }

        float max = EffectiveMaxDistance(StatedMaxDistance(parent), scale);
        if (max <= 0.0f)
        {
            inView = false;
            return 0.0f;
        }

        float outerCutoff = max + 6.0f;
        Vector3 clothCenter;
        Vector3 clothHalf;
        if (_skeleton is null)
        {
            EnsureStaticWorldCache(parent);
            clothCenter = _staticWorldCenter;
            clothHalf = _staticWorldHalf;
        }
        else
        {
            ComputeWorldBounds(parent, out clothCenter, out clothHalf);
        }
        if (_clothVisibilitySlot < 0)
        {
            _clothVisibilitySlot = Refii.Core.Engine_VisibilityOracle.Register(
                Refii.Core.Engine_VisibilityOracle.VisibilityCategory.Cloth,
                clothCenter,
                clothHalf,
                nearGuardMetres: 1.0f,
                farDistanceMetres: outerCutoff);
            _lastOracleCenter = clothCenter;
            _lastOracleHalfExtents = clothHalf;
            _lastOracleFar = outerCutoff;
            _hasOracleBounds = true;
        }
        else if (!_hasOracleBounds ||
            _lastOracleCenter.DistanceSquaredTo(clothCenter) > 1e-8f ||
            _lastOracleHalfExtents.DistanceSquaredTo(clothHalf) > 1e-8f ||
            MathF.Abs(_lastOracleFar - outerCutoff) > 1e-4f)
        {
            Refii.Core.Engine_VisibilityOracle.UpdateBounds(
                _clothVisibilitySlot, clothCenter, clothHalf, nearGuardMetres: 1.0f, farDistanceMetres: outerCutoff);
            _lastOracleCenter = clothCenter;
            _lastOracleHalfExtents = clothHalf;
            _lastOracleFar = outerCutoff;
            _hasOracleBounds = true;
        }

        bool justWokeUp = false;
        if (_clothVisibilitySlot >= 0)
        {
            Refii.Core.Engine_VisibilityOracle.VisibilityTier clothTier =
                Refii.Core.Engine_VisibilityOracle.Query(_clothVisibilitySlot, out justWokeUp);
            if (clothTier is Refii.Core.Engine_VisibilityOracle.VisibilityTier.Occluded
                or Refii.Core.Engine_VisibilityOracle.VisibilityTier.FrustumCulled
                or Refii.Core.Engine_VisibilityOracle.VisibilityTier.VisibleFar)
            {
                _wasCulledByOracle = clothTier != Refii.Core.Engine_VisibilityOracle.VisibilityTier.VisibleFar;
                inView = false;
                return 0.0f;
            }
        }

        uint entity = _cachedEntityAddress;
        int oracleSlot = entity != 0u ? Refii.Game.GameEntities.TryGetVisibilitySlot(entity) : -1;
        if (oracleSlot >= 0)
        {
            Refii.Core.Engine_VisibilityOracle.VisibilityTier tier =
                Refii.Core.Engine_VisibilityOracle.Query(oracleSlot, out bool parentWokeUp);
            justWokeUp |= parentWokeUp;
            if (tier is Refii.Core.Engine_VisibilityOracle.VisibilityTier.Occluded
                or Refii.Core.Engine_VisibilityOracle.VisibilityTier.FrustumCulled)
            {
                _wasCulledByOracle = true;
                inView = false;
                return 0.0f;
            }
        }

        if (justWokeUp || _wasCulledByOracle)
        {
            _wasCulledByOracle = false;
            DampVelocitiesOnWake();
        }

        inView = true;
        int views = Refii.Core.Engine_VisibilityOracle.ViewCount;
        if (views == 0)
        {
            return 1.0f;
        }

        Vector3 origin = _skeleton is null ? clothCenter : parent.GlobalPosition;
        float minDistanceSq = float.MaxValue;
        for (int v = 0; v < 2; v++)
        {
            if (Refii.Core.Engine_VisibilityOracle.TryGetViewEye(v, out Vector3 eye))
            {
                minDistanceSq = MathF.Min(minDistanceSq, origin.DistanceSquaredTo(eye));
            }
        }
        _lastMinEyeDistanceSq = minDistanceSq;

        if (minDistanceSq >= outerCutoff * outerCutoff)
        {
            inView = false;
            return 0.0f;
        }

        float distance = MathF.Sqrt(minDistanceSq);
        if (distance >= max)
        {
            return 0.0f;
        }

        float start = max * FadeStart;
        return distance <= start ? 1.0f : (max - distance) / (max - start);
    }

    /// <summary>
    /// The guest's twin+0x128 for this body's entity (<see cref="Refii.Host.HostBridge.GetEntityClothDistance"/>);
    /// <see cref="DefaultMaxClothDistance"/>, the twin constructor's own, where none is stated.
    /// Cached once per bound parent so display frames never cross Godot meta or P/Invoke repeatedly.
    /// </summary>
    private float StatedMaxDistance(MeshInstance3D parent)
    {
        if (ReferenceEquals(_cachedDistanceParent, parent))
        {
            if (_cachedEntityAddress != 0u)
            {
                return _cachedStatedMaxDistance;
            }
            ulong guestFrame = Refii.Core.Engine_GuestFrame.Frame;
            if (guestFrame == _lastDistanceMetaCheckFrame)
            {
                return _cachedStatedMaxDistance;
            }
            _lastDistanceMetaCheckFrame = guestFrame;
            if (!parent.HasMeta(EntityAddressMeta))
            {
                return _cachedStatedMaxDistance;
            }
        }

        _cachedDistanceParent = parent;
        _lastDistanceMetaCheckFrame = Refii.Core.Engine_GuestFrame.Frame;
        _cachedEntityAddress = parent.HasMeta(EntityAddressMeta)
            ? (uint)parent.GetMeta(EntityAddressMeta).AsInt64()
            : 0u;
        _cachedStatedMaxDistance = _cachedEntityAddress != 0u &&
            Refii.Host.HostBridge.GetEntityClothDistance(_cachedEntityAddress, out float stated) &&
            stated > 0f
            ? stated
            : DefaultMaxClothDistance;
        return _cachedStatedMaxDistance;
    }

    private bool _skeletonChecked;

    /// <summary>
    /// Refreshes the bound <see cref="Skeleton3D"/> and <see cref="Skin"/> immediately after the
    /// parent entity re-rigs or clears its skeleton.
    /// </summary>
    public void RefreshSkeleton(MeshInstance3D parent)
    {
        _skeletonChecked = false;
        _skeleton = null;
        _cachedDistanceParent = null;
        _cachedEntityAddress = 0u;
        _cachedStatedMaxDistance = DefaultMaxClothDistance;
        _lastDistanceMetaCheckFrame = ulong.MaxValue;
        _hasOracleBounds = false;
        EnsureSkeleton(parent);
    }

    private void EnsureSkeleton(MeshInstance3D parent)
    {
        if (_skeleton is not null && IsInstanceValid(_skeleton) && _skeleton.IsInsideTree())
        {
            return;
        }

        if (_skeletonChecked && _skeleton is null && (Refii.Core.Engine_FramePhases.FrameIndex & 31) != 0)
        {
            return;
        }

        _skeletonChecked = true;
        using NodePath skeletonPath = parent.Skeleton;
        Skeleton3D? skeleton = skeletonPath.IsEmpty
            ? null
            : parent.GetNodeOrNull<Skeleton3D>(skeletonPath);

        if (ReferenceEquals(skeleton, _skeleton))
        {
            return;
        }

        _skeleton = skeleton;
        _skin = parent.Skin;
        for (int i = 0; i < _inverseRest.Count; i++)
        {
            _inverseRest[i] = Array.Empty<Transform3D>();
        }
    }

    /// <summary>
    /// The body's skin: its bind poses carry each bone's live scale (the morph), which the
    /// skeleton does not — see Engine_EntitySkeleton.SetBoneScales. Read per frame, because the
    /// binds are rewritten in place when the scale changes.
    /// </summary>
    private Skin? _skin;

    /// <summary>
    /// The guest's palette (<c>sub_8222E2B8</c>): pose × inverse bind per bone, in the cloth's
    /// bone ids. The bind is the skeleton's global rest, which is what the mesh's skin was made
    /// from (<c>CreateSkinFromRestTransforms</c>), so the cloth and the body skin agree. Only
    /// the bones the piece names are read from the rig.
    /// </summary>
    private void FillPalette(int index)
    {
        ClothInstance inst = _instances[index];
        ClothPiece piece = _pieces[index];
        Skeleton3D? skeleton = _skeleton;
        int[] used = _usedBones[index];

        if (skeleton is null || used.Length == 0)
        {
            inst.BoneMatrices = Array.Empty<PhysVec4>();
            inst.BonePoses = Array.Empty<PhysMat4>();
            return;
        }

        int bones = used[^1] + 1;
        if (inst.BonePoses.Length != bones)
        {
            inst.BonePoses = new PhysMat4[bones];
            inst.BoneMatrices = new PhysVec4[bones * 3];
            for (int b = 0; b < bones; b++)
            {
                Engine_PhysicsMatrix.LoadIdentity(ref inst.BonePoses[b]);
                Engine_PhysicsMatrix.SkinRows(
                    inst.BonePoses[b], out inst.BoneMatrices[b * 3], out inst.BoneMatrices[(b * 3) + 1], out inst.BoneMatrices[(b * 3) + 2]);
            }
        }

        Transform3D[] inverseRest = _inverseRest[index];
        if (inverseRest.Length != bones)
        {
            inverseRest = new Transform3D[bones];
            foreach (int b in used)
            {
                int bone = SkeletonBone(piece, b, skeleton);
                inverseRest[b] = bone >= 0
                    ? skeleton.GetBoneGlobalRest(bone).AffineInverse()
                    : Transform3D.Identity;
            }

            _inverseRest[index] = inverseRest;
        }

        // Two matrices per bone, as the guest keeps them: the colliders pose off the bone's own
        // model-space pose (owner+512, `sub_82A94A18`), their file values being bone-local; the
        // skin rows are that pose times the inverse bind (owner+628, `sub_8222E2B8`). Feeding
        // the skin matrix to the colliders put every capsule off its limb by the inverse rest.
        Skin? binds = _skin;
        int bindCount = binds?.GetBindCount() ?? 0;
        foreach (int b in used)
        {
            int bone = SkeletonBone(piece, b, skeleton);
            Transform3D pose = bone >= 0 ? skeleton.GetBoneGlobalPose(bone) : Transform3D.Identity;
            if (bone >= 0 && (!pose.Origin.IsFinite() || !pose.Basis.IsFinite() || pose.Origin.LengthSquared() > 100f))
            {
                pose = skeleton.GetBoneGlobalRest(bone);
            }
            // The body's own bind, scale included, so the cloth skins exactly as the body does.
            Transform3D bind = bone >= 0 && bone < bindCount ? binds!.GetBindPose(bone) : inverseRest[b];
            Transform3D skin = bone >= 0 ? pose * bind : Transform3D.Identity;

            inst.BonePoses[b] = Engine_PhysicsMatrix.FromTransform3D(pose);
            Engine_PhysicsMatrix.SkinRows(
                Engine_PhysicsMatrix.FromTransform3D(skin),
                out inst.BoneMatrices[b * 3], out inst.BoneMatrices[(b * 3) + 1], out inst.BoneMatrices[(b * 3) + 2]);
        }
    }

    private static int SkeletonBone(ClothPiece piece, int clothBone, Skeleton3D skeleton)
    {
        int[] remap = piece.BoneRemap;
        int bone = clothBone < remap.Length ? remap[clothBone] : clothBone;
        return bone >= 0 && bone < skeleton.GetBoneCount() ? bone : -1;
    }

    /// <summary>
    /// A piece whose surfaces a garment hides on the body is hidden here too, and in the stated mode
    /// so is a piece the guest does not draw as cloth now (its surfaces are the parent's again).
    /// </summary>
    private void SyncCollapse()
    {
        if (_patch is null || GetParent() is not MeshInstance3D parent)
        {
            return;
        }

        UInt128 collapsed = Refii.Entities.Engine_HiddenClusters.ClusterMask(parent);
        UInt128 hidden = UInt128.Zero;
        for (int s = 0; s < _patch.SurfaceCount && s < _pieces.Count && s < 128; s++)
        {
            UInt128 mine = _pieces[s].HiddenSurfaces;
            bool hide = mine != UInt128.Zero && (collapsed & mine) == mine;
            if (hide)
            {
                hidden |= UInt128.One << s;
            }
        }

        if (hidden == _appliedCollapse)
        {
            return;
        }

        for (int s = 0; s < _patch.SurfaceCount && s < _pieces.Count && s < 128; s++)
        {
            UInt128 bit = UInt128.One << s;
            if ((hidden & bit) != (_appliedCollapse & bit))
            {
                SetSurfaceOverrideMaterial(s, (hidden & bit) != UInt128.Zero
                    ? Refii.Entities.Engine_HiddenClusters.CollapsedMaterial
                    : null);
            }
        }

        _appliedCollapse = hidden;
    }

    public void ResetToSkinned()
    {
        Collect();
        foreach (ClothInstance instance in _instances)
        {
            instance.ResetToSkinned();
        }

        PackAll();
        _patch?.Upload();
        ApplyBounds();
    }

    /// <summary>
    /// Stops per-frame cloth simulation while retaining the final draped vertex state (e.g. on a
    /// retained corpse whose skeleton is settled and waiting to fade out).
    /// </summary>
    public void Freeze()
    {
        Land();
        _sleeping = true;
        SetProcess(false);
    }

    private static int PopCount(UInt128 mask) =>
        System.Numerics.BitOperations.PopCount((ulong)(mask & ulong.MaxValue)) +
        System.Numerics.BitOperations.PopCount((ulong)(mask >> 64));

    /// <summary>The live bodies and the run's cost totals, for the debug channel.</summary>
    public static Dictionary<string, object?> Describe()
    {
        var bodies = new List<Dictionary<string, object?>>();
        double toMs = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        int sleeping = 0;
        int verts = 0;

        lock (Registry)
        {
            foreach (WeakReference<Engine_ClothBody> reference in Registry)
            {
                if (!reference.TryGetTarget(out Engine_ClothBody? body) || !GodotObject.IsInstanceValid(body))
                {
                    continue;
                }

                int bodyVerts = 0;
                int collided = 0;
                int iterations = 0;
                float residual = 0f;
                float weight = 0f;
                var models = new List<string>();

                for (int i = 0; i < body._instances.Count; i++)
                {
                    ClothInstance inst = body._instances[i];
                    bodyVerts += inst.PosCur.Length;
                    collided += inst.CollidedVertices;
                    iterations = Math.Max(iterations, inst.RelaxIterations);
                    residual = Math.Max(residual, inst.Residual);
                    weight = inst.LodWeight;
                    string leaf = body._pieces[i].ModelPath;
                    int slash = leaf.LastIndexOf('/');
                    models.Add(slash < 0 ? leaf : leaf[(slash + 1)..]);
                }

                verts += bodyVerts;
                if (body._sleeping)
                {
                    sleeping++;
                }

                bodies.Add(new Dictionary<string, object?>
                {
                    ["node"] = body.GetParent()?.Name.ToString() ?? string.Empty,
                    ["models"] = models,
                    ["pieces"] = body._pieces.Count,
                    ["vertices"] = bodyVerts,
                    ["visible"] = body.Visible,
                    ["rigged"] = body._skeleton is not null,
                    ["weight"] = weight,
                    ["iterations"] = iterations,
                    ["residual"] = residual,
                    ["collided"] = collided,
                    ["sleeping"] = body._sleeping,
                    ["solveMs"] = body._lastSolveTicks * toMs,
                    ["uploadMs"] = body._lastUploadTicks * toMs,
                    ["position"] = body.GlobalPosition.ToString(),
                    ["aabb"] = body._bounds.ToString(),
                });
            }
        }

        int frames = Math.Max(1, Engine.GetFramesDrawn() - _frames);
        var totals = new Dictionary<string, object?>
        {
            ["bodies"] = bodies.Count,
            ["sleeping"] = sleeping,
            ["vertices"] = verts,
            ["framesSampled"] = frames,
            ["solveMsPerFrame"] = _solveTicks * toMs / frames,
            ["uploadMsPerFrame"] = _uploadTicks * toMs / frames,
            ["mainPrepMsPerFrame"] = _mainTicks * toMs / frames,
            ["stepsPerFrame"] = (double)_stepped / frames,
            ["sleptPerFrame"] = (double)_slept / frames,
            ["laggedPerFrame"] = (double)_lagged / frames,
            ["distanceScale"] = ClothDistanceScale,
        };

        _solveTicks = 0;
        _uploadTicks = 0;
        _mainTicks = 0;
        _stepped = 0;
        _slept = 0;
        _lagged = 0;
        _frames = Engine.GetFramesDrawn();

        return new Dictionary<string, object?>
        {
            ["totals"] = totals,
            ["bodies"] = bodies,
        };
    }

    public override Godot.Collections.Array<Godot.Collections.Dictionary> _GetPropertyList()
    {
        var list = new Godot.Collections.Array<Godot.Collections.Dictionary>();
        if (_pieces.Count == 0)
        {
            return list;
        }

        list.Add(new Godot.Collections.Dictionary
        {
            { "name", "Cloth" },
            { "type", (int)Variant.Type.Nil },
            { "usage", (int)PropertyUsageFlags.Group },
            { "hint_string", string.Empty },
        });

        for (int i = 0; i < _pieces.Count; i++)
        {
            list.Add(new Godot.Collections.Dictionary
            {
                { "name", "Piece " + (i + 1) },
                { "type", (int)Variant.Type.String },
                { "usage", (int)(PropertyUsageFlags.Editor | PropertyUsageFlags.ReadOnly) },
            });
        }

        return list;
    }

    public override Variant _Get(StringName property)
    {
        string name = property.ToString();
        if (!name.StartsWith("Piece ", StringComparison.Ordinal) ||
            !int.TryParse(name["Piece ".Length..], out int index) ||
            index < 1 || index > _pieces.Count)
        {
            return default;
        }

        ClothAsset asset = _pieces[index - 1].Asset;
        ClothInstance instance = _instances[index - 1];

        return $"{asset.VertexCount} verts, {asset.EdgeCount} edges, sim [{asset.SimBegin}..{asset.SimEnd}), " +
            $"{asset.Spheres.Length}s/{asset.Planes.Length}p/{asset.Capsules.Length}c/{asset.Boxes.Length}b " +
            $"colliders, {asset.WeldCount} welds, {instance.RelaxIterations} iter, " +
            $"residual {instance.Residual:0.####}, fade {instance.LodWeight:0.00}";
    }
}

/// <summary>
/// <c>android_cloth_land_predraw</c>: the frame's cloth solves are collected and uploaded at
/// RenderingServer.FramePreDraw instead of at the end of the frame's processing.
/// </summary>
/// <remarks>
/// The solve runs on a worker from each body's _Process; Engine_FrameEndNode then waits for it
/// (<c>cloth_land</c>). FramePreDraw comes later on the same thread, after the deferred calls (Godot's
/// skeleton updates), the transform flush and RenderingServer.sync(), and before draw() queues the
/// frame, so the upload still lands in this frame's draw and the solve overlaps that work too. A frame
/// that does not draw lands the solve in the body's next _Process, as before. The same picture.
/// </remarks>
public static class Engine_ClothLand
{
    public const string Key = "cloth_land_predraw";

    /// <summary>The phase the wait is measured under when it lands at FramePreDraw.</summary>
    public const string Phase = "cloth_land_predraw";

    /// <summary>Whether the cloth lands at FramePreDraw; Engine_FrameEndNode then leaves it.</summary>
    public static bool AtPreDraw { get; private set; }

    /// <summary>Whether refii.toml asks for it; on when unset.</summary>
    public static bool Configured(IReadOnlyDictionary<string, string> values) =>
        Refii.Core.Engine_RefiiConfig.Bool(values, Key, true);

    /// <summary>Moves the land to FramePreDraw when configured. Main thread, once at start.</summary>
    public static void Apply(IReadOnlyDictionary<string, string> values)
    {
        if (AtPreDraw || !Configured(values))
            return;
        RenderingServer.FramePreDraw += Land;
        AtPreDraw = true;
    }

    private static void Land()
    {
        if (!Engine_ClothBody.HasActiveBodies)
        {
            return;
        }
        using (Refii.Core.Engine_FramePhases.Measure(Phase))
        {
            Engine_ClothBody.LandAll();
        }
    }
}
