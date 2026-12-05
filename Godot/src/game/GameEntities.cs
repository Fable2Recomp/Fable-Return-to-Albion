using System.Collections.Generic;
using Godot;
using Refii.Core;
using Refii.Host;

namespace Refii.Game;

/// <summary>
/// Draws the guest's LIVE entities — the plan's phase 1, on screen.
///
/// The world Godot builds from the banks is static: it is where the buildings are, and it
/// never changes. Everything that moves — the hero, NPCs, creatures, doors, anything a quest
/// touches — exists only inside the guest, which owns the simulation and tells us where each
/// thing is. This node is the join: read the transforms each frame, keep one node per entity,
/// and let Godot draw them.
///
/// IT IS A SIBLING OF THE REGION, not a child, so it carries the whole guest-to-Godot map
/// itself rather than inheriting the level root's mirror. See <see cref="GameWorld.ToGodot"/>
/// — the same reasoning, and the same trap: matching only the per-placement half puts
/// everything in the region's internal space, which is the level reflected through X.
///
/// Entities the bridge could not place are NOT drawn. It reports their placement vtables
/// instead, because an entity at a plausible wrong position is worse than a missing one — it
/// looks like a physics bug rather than a gap in a table.
/// </summary>
public partial class GameEntities : Node3D
{
    /// <summary>
    /// The entities that hang off another entity's bone. Placed in a second pass, after every
    /// parent has been given its placement and its pose this frame — a child drawn from last
    /// frame's parent is the lag this exists to remove.
    /// </summary>
    private readonly Refii.Entities.Engine_EntityAttachments _attachments = new();

    /// <summary>Consolidated per-entity runtime state keyed by guest entity address (<c>P4.4</c>).</summary>
    private readonly Dictionary<uint, DynamicEntityRecord> _entities = new();

    // O(1) swap-remove hot iteration lists (backed by slot indices on DynamicEntityRecord).
    private readonly List<DynamicEntityRecord> _movers = new();
    private readonly List<DynamicEntityRecord> _rigged = new();
    private readonly List<DynamicEntityRecord> _animating = new();
    private readonly List<DynamicEntityRecord> _reblending = new();
    private readonly List<DynamicEntityRecord> _attached = new();
    private readonly List<DynamicEntityRecord> _disarticulatedList = new();
    private readonly List<DynamicEntityRecord> _nonSkeletonVisList = new();
    private readonly List<DynamicEntityRecord> _awaitingRigList = new();
    private readonly List<DynamicEntityRecord> _followers = new();
    private readonly List<DynamicEntityRecord> _arrivedRecords = new();
    private readonly List<DynamicEntityRecord> _staleVisRecords = new();
    private readonly List<DynamicEntityRecord> _unfollowedRecords = new();

    private readonly HostBridge.EntityDelta[] _deltaScratch = new HostBridge.EntityDelta[1024];
    private readonly HostBridge.AppearanceDirtyEvent[] _appearanceDirtyScratch = new HostBridge.AppearanceDirtyEvent[512];
    private readonly Dictionary<uint, uint> _collectedKeysScratch = new();
    private readonly List<HostBridge.GuestEntity> _snapshotScratch = new();

    public static int LastDeltaCount { get; private set; }
    public static int ActiveDynamicCount { get; private set; }
    public static int DeltaResyncCount { get; private set; }
    public static double LastDeltaMs { get; private set; }
    public static bool HasDrainedInitialDeltas { get; private set; }
    public static int OracleShadowCulledCount { get; private set; }
    public static int OracleMeshCulledCount { get; private set; }
    private uint _deltaWalkSeq;

    /// <summary>Snapshots active dynamic entities into a reusable list for debug/trace tooling.</summary>
    public List<HostBridge.GuestEntity> SnapshotGuestEntities()
    {
        _snapshotScratch.Clear();
        foreach (DynamicEntityRecord rec in _entities.Values)
        {
            _snapshotScratch.Add(rec.ToGuestEntity());
        }
        return _snapshotScratch;
    }

    /// <summary>The live feed node, for the debug channel's levers; retired when that owner leaves the tree.</summary>
    public static GameEntities? Current;

    /// <summary>When true (set via <c>dx12_skip_3d=hero</c>), keeps the principal hero hidden for D3D12 bisection.</summary>
    public static bool SkipHeroRendering { get; set; }

    private bool _heroTraceLogged;

    /// <summary>
    /// Whether the feed re-walks the guest every drawn frame. Off: it walks once per guest
    /// frame (<c>Engine_GuestFrame.Changed</c>, 30 Hz) and redraws the pairs in between.
    /// </summary>
    public static bool FeedEveryFrame = false;

    public static int FeedFramesSkipped;
    private uint _feedTickApplied = uint.MaxValue;

    /// <summary>
    /// The node built for one live entity, by guest address, or null. For a consumer that draws
    /// an entity somewhere OTHER than where the feed placed it — the co-op screen's mannequin
    /// stands in an empty front-end world and belongs in a panel. Read its mesh; do not re-parent
    /// the node, the feed still drives it.
    /// </summary>
    public MeshInstance3D? NodeFor(uint address) =>
        _entities.TryGetValue(address, out DynamicEntityRecord? rec) &&
        rec.Node is { } node && GodotObject.IsInstanceValid(node)
            ? node
            : null;

    /// <summary>
    /// Zero-alloc lookup matching a guest twin origin against live entity nodes within
    /// <paramref name="maxDistSq"/> (used to parent owned Modern decals directly onto entity nodes).
    /// </summary>
    public bool TryFindEntityNodeNear(Vector3 worldPos, float maxDistSq, out Node3D? matched)
    {
        matched = null;
        float bestSq = maxDistSq;
        foreach (DynamicEntityRecord rec in _entities.Values)
        {
            if (rec.Node is not { } candidate || !GodotObject.IsInstanceValid(candidate) || !candidate.IsInsideTree())
            {
                continue;
            }
            float distSq = candidate.GlobalPosition.DistanceSquaredTo(worldPos);
            if (distSq <= bestSq)
            {
                bestSq = distSq;
                matched = candidate;
            }
        }
        return matched is not null;
    }

    public bool TryDecorationGeometry(uint address, out Mesh mesh, out Transform3D transform, out uint layers)
    {
        mesh = null!; transform = default; layers = 0;
        if (NodeFor(address) is not { Mesh: { } body } node || !node.IsInsideTree() || !node.IsVisibleInTree()) return false;
        mesh = body; transform = node.GlobalTransform; layers = node.Layers;
        return true;
    }

    public bool TryDecorationInterior(uint address, out Mesh mesh, out Transform3D transform)
    {
        mesh = null!; transform = default;
        if (!_entities.TryGetValue(address, out DynamicEntityRecord? rec) ||
            rec.Node is not { } node || !GodotObject.IsInstanceValid(node) || !node.IsInsideTree())
        {
            return false;
        }
        if (rec.MultiMesh is { InteriorPending: { } interior }) mesh = interior;
        else if (rec.MultiMesh is { HasSplit: true, ExteriorParts.Length: 0, InteriorParts.Length: > 0 } &&
            node.Mesh is { } body) mesh = body;
        else return false;
        transform = node.GlobalTransform;
        return true;
    }

    /// <summary>
    /// How far an entity is DRAWN from where the guest last stated it — the playhead's blend,
    /// as a world offset. Anything the guest anchors on an entity at its tick (a heart over a
    /// walking villager) adds this to ride the body that is on screen.
    /// </summary>
    public Vector3 DrawnLead(uint address) =>
        _entities.TryGetValue(address, out DynamicEntityRecord? rec)
            ? rec.HasDrawn
                ? rec.DrawnTransform.Origin - StatedOf(address, rec.DrawnTransform).Origin
                : rec.Node is { } node && GodotObject.IsInstanceValid(node)
                    ? node.Transform.Origin - StatedOf(address, node.Transform).Origin
                    : Vector3.Zero
            : Vector3.Zero;

    /// <summary>
    /// Resolves both the display-rate drawn world origin and the newest/previous stated world
    /// origins for <paramref name="address"/>, even when off-screen for partner markers.
    /// </summary>
    public static bool TryEntityAnchorBasis(
        uint address, out Vector3 drawnWorld, out Vector3 statedWorld, out Vector3 prevStatedWorld)
    {
        if (Current is { } current)
        {
            return current.TryEntityAnchorBasisCore(address, out drawnWorld, out statedWorld, out prevStatedWorld);
        }

        drawnWorld = Vector3.Zero;
        statedWorld = Vector3.Zero;
        prevStatedWorld = Vector3.Zero;
        return false;
    }

    private bool TryEntityAnchorBasisCore(
        uint address, out Vector3 drawnWorld, out Vector3 statedWorld, out Vector3 prevStatedWorld)
    {
        Transform3D toWorld = IsInsideTree() ? GlobalTransform : Transform;

        if (_entities.TryGetValue(address, out DynamicEntityRecord? rec))
        {
            if (rec.Follower is null && rec.Timeline is { Empty: false } body)
            {
                Transform3D drawnLocal = body.DrawnTransform;
                drawnWorld = toWorld * drawnLocal.Origin;
                statedWorld = toWorld * body.Newest.Origin;
                prevStatedWorld = toWorld * body.Previous.Origin;
                return true;
            }

            if (rec.HasDrawn)
            {
                drawnWorld = toWorld * rec.DrawnTransform.Origin;
                Transform3D statedLocal = StatedOf(address, rec.DrawnTransform);
                statedWorld = toWorld * statedLocal.Origin;
                prevStatedWorld = statedWorld;
                return true;
            }

            if (rec.Node is { } node && GodotObject.IsInstanceValid(node) && node.IsInsideTree())
            {
                drawnWorld = node.GlobalTransform.Origin;
                Transform3D parentToWorld = node.GetParent() is Node3D parent ? parent.GlobalTransform : toWorld;
                Transform3D statedLocal = StatedOf(address, node.Transform);
                statedWorld = parentToWorld * statedLocal.Origin;
                prevStatedWorld = statedWorld;
                return true;
            }
        }

        if (TryGuestPosition(address, out Vector3 guestPos))
        {
            Vector3 godotPos = GameWorld.GuestToGodot(guestPos);
            drawnWorld = godotPos;
            statedWorld = godotPos;
            prevStatedWorld = godotPos;
            return true;
        }

        drawnWorld = Vector3.Zero;
        statedWorld = Vector3.Zero;
        prevStatedWorld = Vector3.Zero;
        return false;
    }

    /// <summary>
    /// Computes the interpolated world anchor for a HUD marker or title over an entity in world
    /// space without applying entity scale or body rotation to world-up HUD offsets.
    /// </summary>
    public Vector3 WorldAnchorFor(uint address, Vector3 guestAnchor)
    {
        Vector3 godotAnchor = GameWorld.GuestToGodot(guestAnchor);
        if (TryEntityAnchorBasisCore(address, out Vector3 drawnWorld, out Vector3 statedWorld, out Vector3 prevStatedWorld))
        {
            if (TryGuestPosition(address, out Vector3 guestPos))
            {
                return drawnWorld + (godotAnchor - GameWorld.GuestToGodot(guestPos));
            }

            Vector3 matched = Refii.Ui.Engine_HudAnchorTracker.ResolveSkewMatchedOrigin(
                godotAnchor, statedWorld, prevStatedWorld);
            return drawnWorld + (godotAnchor - matched);
        }

        return godotAnchor;
    }

    /// <summary>
    /// A helper point of the entity's drawn model, by its gmd name
    /// (<see cref="Refii.Entities.Engine_EntityAttachments.TryResolveHelper"/>): the skeleton the
    /// bone belongs to when the helper hangs on a live bone (<paramref name="skeleton"/>,
    /// <paramref name="bone"/>), else null and -1; <paramref name="mount"/> the helper relative to
    /// that bone or, with none, in the node's own space; <paramref name="rest"/> its rest transform
    /// in the node's space either way. False with no drawn node, or a name no part gmd has.
    /// </summary>
    public bool TryHelper(uint address, string helper, out Skeleton3D? skeleton, out int bone,
        out Transform3D mount, out Transform3D rest)
    {
        skeleton = null;
        bone = -1;
        mount = Transform3D.Identity;
        rest = Transform3D.Identity;
        if (!_entities.TryGetValue(address, out DynamicEntityRecord? rec) ||
            rec.Node is not { } node || !GodotObject.IsInstanceValid(node))
        {
            return false;
        }

        Refii.Entities.Engine_EntitySkeleton? rig = rec.Skeleton;
        if (!Refii.Entities.Engine_EntityAttachments.TryResolveHelper(helper, rig, PartPaths(node), out bone, out mount, out rest))
        {
            return false;
        }

        if (bone >= 0 && rig is not null && GodotObject.IsInstanceValid(rig.Node) && rig.Node.IsInsideTree())
        {
            skeleton = rig.Node;
        }
        else
        {
            bone = -1;
        }

        return true;
    }

    /// <summary>
    /// How tall the entity is drawn, in metres, for a mark hung over it: the drawn mesh's bounds
    /// at the node's scale (a rigged body's bind bounds). 1.8 for an entity with no drawn node.
    /// </summary>
    public float DrawnHeight(uint address)
    {
        if (NodeFor(address) is not { } node || node.Mesh is null)
        {
            return 1.8f;
        }

        Aabb box = node.GetAabb();
        float top = box.End.Y * node.Scale.Y;
        return float.IsFinite(top) ? Mathf.Clamp(top, 0.3f, 6f) : 1.8f;
    }

    private Refii.Entities.Engine_EntitySkeleton? _headPositionRig;
    private int _headPositionBone = -1;

    public bool TryHeroHeadPosition(out Vector3 position)
    {
        position = default;
        if (!_entities.TryGetValue(_principals.Hero, out DynamicEntityRecord? rec) ||
            rec.Skeleton is not { } rig ||
            rec.Node is not { } node || !GodotObject.IsInstanceValid(node) || !GodotObject.IsInstanceValid(rig.Node)) return false;
        if (_headPositionRig != rig)
        {
            _headPositionRig = rig;
            rig.TryBone(Refii.Animations.Engine_TitleRig.RigRole.Head, out _headPositionBone);
        }
        if (_headPositionBone < 0) return false;
        position = (node.GlobalTransform * rig.Node.GetBoneGlobalPose(_headPositionBone)).Origin;
        return position.IsFinite();
    }

    /// <summary>Meshes by model hash. Resolving and loading is the expensive half.</summary>
    private readonly Dictionary<uint, Mesh?> _meshes = new();

    private readonly Dictionary<string, (Vector3 Pos, Quaternion Rot)> _capturedBonesScratch =
        new(System.StringComparer.OrdinalIgnoreCase);
    private readonly Vector3[] _guestBonesScratch = new Vector3[HostBridge.MaxBones];
    private Transform3D[] _restGlobalsScratch = new Transform3D[HostBridge.MaxBones];
    private float _lastFrameDelta = 1f / 60f;
    private double _guestWalkElapsed;
    private bool _shuttingDown;
    private readonly Refii.Entities.Engine_CorpseManager _corpses = new();

    private int _ticks;

    private int _reports;

    /// <summary>The set of unplaceable placement classes as last reported.</summary>
    private string _unknownSignature = string.Empty;

    /// <summary>
    /// Meshes are built OFF THIS THREAD, and land in the caches above a frame or two later.
    /// </summary>
    /// <remarks>
    /// THE ENTITY LOOP USED TO BUILD SYNCHRONOUSLY, and a cache miss is the whole asset chain:
    /// mesh decode, material create, then an ORM whose height channel is a 24-pass least-squares
    /// solve over the entire texture (<see cref="Refii.Textures.Engine_TexHeight"/>, Passes = 24).
    /// One batch of new NPCs was therefore one frame's work. Measured on the 2026-08-19 freeze:
    /// the Godot main thread sat at 98% of a core in userspace for over four minutes with RSS
    /// flat to the byte, `godot.log` silent, while the guest stayed healthy and the last frame
    /// stayed on screen. The same mechanism at a smaller batch size is the stutter.
    ///
    /// The seam is that <see cref="Refii.Models.Engine_MdlComposite.Build"/> takes nothing but a
    /// list of PATHS. Reading which parts an entity wears is a live guest read and stays here;
    /// turning those paths into a mesh is pure asset work and does not.
    ///
    /// LEGAL FOR THE SAME REASON THE REGION BUILD IS: this creates RESOURCES, never nodes, and
    /// touches no scene tree. The caches it reaches through — the bank reader, the material
    /// texture cache, the model index — were already locked when Engine_LevelScene.Build moved
    /// to a worker, and a level change already puts two builders in them at once.
    /// </remarks>
    private readonly System.Collections.Concurrent.ConcurrentQueue<System.Action> _completions =
        new();

    /// <summary>Composite keys currently being built, so a miss queues once and not per frame.</summary>
    private readonly HashSet<string> _compositeJobs = new(System.StringComparer.Ordinal);

    /// <summary>Model hashes currently being built, for the same reason.</summary>
    private readonly HashSet<uint> _meshJobs = new();

    /// <summary>
    /// Builds allowed in flight at once.
    /// </summary>
    /// <remarks>
    /// Small on purpose. These threads meet in the bank reader, whose file position and read are
    /// one locked operation, so past a handful they queue on that lock instead of working — and
    /// every one of them is competing with the guest, which is the simulation.
    /// </remarks>
    private const int MaxInFlightBuilds = 3;

    private static int EffectiveMaxInFlightLoadBuilds =>
        System.Math.Clamp(System.Environment.ProcessorCount - 2, 4, 12);

    /// <summary>Under the loading screen the builds are all that is left to wait for.</summary>
    private int InFlightLimit => LoadHold ? EffectiveMaxInFlightLoadBuilds : MaxInFlightBuilds;

    /// <summary>The walk begins.</summary>
    private void BeginLoadWalk() => Refii.Entities.Engine_LoadEntityBuilds.Collecting = LoadHold;

    /// <summary>The hold ended: this load's builds, once, on one line.</summary>
    public void ReportLoadBuilds()
    {
        Refii.Entities.Engine_LoadEntityBuilds.Collecting = false;
        GD.Print($"[load] entity builds: {Refii.Entities.Engine_LoadEntityBuilds.Take()}");
    }

    private int _inFlight;
    private int _postLoadScreenWalks;
    private readonly HostBridge.StaticWorldEvent[] _staticEventScratch = new HostBridge.StaticWorldEvent[256];

    /// <summary>Tracks producers independently of this departing node and closes its completion channel on exit.</summary>
    private readonly Refii.Core.Engine_RegionWorkers _retirementWorkers = new();

    /// <summary>Releases the static owner without invalidating meshes borrowed by another consumer.</summary>
    /// <remarks>Region teardown detaches this node before queuing its deletion. Leaving the
    /// managed instance in Current would root its mesh/composite dictionaries through the next
    /// build, or indefinitely at the title screen. A departing older feed must not clear a newer
    /// one. In-flight workers may retain this instance until their asset work completes; they do
    /// not publish Current. Closing and draining this owner's completion channel ensures workers
    /// remain tracked through their final publication attempt without disposing shared results.</remarks>
    public override void _ExitTree()
    {
        _shuttingDown = true;
        foreach (Mesh? mesh in _meshes.Values)
        {
            if (mesh is not null && GodotObject.IsInstanceValid(mesh))
            {
                Refii.Models.Engine_MdlSurfaceArrays.Forget(mesh);
            }
        }
        _meshes.Clear();
        foreach (DynamicEntityRecord rec in _entities.Values)
        {
            if (rec.OracleSlot >= 0)
            {
                Refii.Core.Engine_VisibilityOracle.Unregister(rec.OracleSlot);
                rec.OracleSlot = -1;
            }
            if (rec.MultiMesh is { InteriorOracleSlot: >= 0 } mm)
            {
                Refii.Core.Engine_VisibilityOracle.Unregister(mm.InteriorOracleSlot);
                mm.InteriorOracleSlot = -1;
            }
            Refii.Entities.Engine_HiddenClusters.Forget(rec.Address);
            HostBridge.ForgetEntityTextureLayers(rec.Address);
            rec.ClearDirtyAppearance();
        }
        _entities.Clear();
        _movers.Clear();
        _rigged.Clear();
        _animating.Clear();
        _reblending.Clear();
        _attached.Clear();
        _disarticulatedList.Clear();
        _nonSkeletonVisList.Clear();
        _awaitingRigList.Clear();
        _followers.Clear();
        _watched.Clear();
        _collectedKeysScratch.Clear();
        _snapshotScratch.Clear();
        HasDrainedInitialDeltas = false;
        ActiveDynamicCount = 0;
        LastDeltaCount = 0;
        LastDeltaMs = 0.0;
        OracleMeshCulledCount = 0;
        OracleShadowCulledCount = 0;
        ClearCorpseState();
        GameCurrentOwner.Retire(ref Current, this);
        _retirementWorkers.Retire(() => { while (_completions.TryDequeue(out _)) { } });
    }

    /// <summary>The walk's refii.toml levers follow a live `cvar-set` from the first feed on.</summary>
    public override void _EnterTree()
    {
        // The bodies' and the camera's timeline rule is read with the walk's levers.
        Refii.Core.Engine_TickTimeline.Configure(Refii.Core.Engine_RefiiConfig.Read(out _));
        if (!_walkConfigHooked)
        {
            _walkConfigHooked = true;
            Refii.Core.Engine_RefiiConfig.OnConfigChanged += (name, _) => ReloadWalkConfig(name);
        }
    }

    private static bool _walkConfigHooked;

    /// <summary>Re-reads one of the walk's own refii.toml levers after a live change to it.</summary>
    private static void ReloadWalkConfig(string name)
    {
        switch (name)
        {
            case Refii.Core.Engine_TickTimeline.ArrivalFitKey:
                Refii.Core.Engine_TickTimeline.Configure(Refii.Core.Engine_RefiiConfig.Read(out _));
                break;
            case "far_rig_pose_hz":
                FarRigPoseHz = Refii.Entities.Engine_FarRigPoseRate.Clamp(Refii.Core.Engine_RefiiConfig.Float(
                    Refii.Core.Engine_RefiiConfig.Read(out _), name, 0f));
                break;
            case "entity_create_budget_ms":
                EntityCreateBudgetMs = ReadEntityCreateBudgetMs();
                break;
            case "far_rig_pose_spread":
                FarRigPoseSpread = Refii.Core.Engine_RefiiConfig.Bool(
                    Refii.Core.Engine_RefiiConfig.Read(out _), name, true);
                break;
        }
    }

    /// <summary>Feeds entities and publishes successful clip work summed across this frame.</summary>
    public override void _Process(double delta)
	{
		_lastFrameDelta = (float)delta;
		_guestWalkElapsed += delta;
		using var clipFrame = Refii.Animations.Engine_ClipAnimator.FrameWork.BeginFrame();
		// One read of the engine's frame counter for the walk: every rig stamps and compares it.
		using var processFrame = Refii.Core.Engine_ProcessFrame.Begin();
		using (Refii.Core.Engine_FramePhases.Measure("entities_process"))
		{
			RefreshCollectedKeys(delta);
			entities_processBody(delta);
			if (_shuttingDown || (HostBridge.IsInGame && !HostBridge.WorldIsActive()))
			{
				ClearCorpseState();
			}
			else if (_corpses.Count > 0)
			{
				_corpses.Step((float)delta, CurrentEyePosition(), SampleActiveGround);
			}
		}
	}

	/// <summary>What the last entity walk's loop cost, in milliseconds.</summary>
	private double LastLoopMs;

	/// <summary>Feeds since the last cost report; the report is every 120th.</summary>
	private int _costReports;

	/// <summary>The walks whose sections are timed: one in this many; divides the report's 120.</summary>
	private const int SectionWalks = 8;

	private bool _timeSections;

	/// <summary>The clock of the walk's per-entity sections: 0 on a walk that does not time them.</summary>
	private long SectionClock() => _timeSections ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;

	// THE ROWS PAST THE SKIP INDEX, BY KIND (debug timers). On a timed walk each such row is timed
	// from its prologue to the next row's start and summed into its kind: a character's rig, a
	// rigged prop (a door, a sign: a skeleton and no character rig), any other entity whose
	// statement changed, and the unchanged rest (a still entity on its reconcile walk, or one the
	// index does not hold). The skip-index rows and the off-screen deferrals are not timed: they
	// land in "ent.rest". Recorded as "ent.rows.*"; their counts go to the metrics' entityWalk.
	private const int RowCharacter = 0;
	private const int RowRigProp = 1;
	private const int RowChanged = 2;
	private const int RowStill = 3;
	private static readonly string[] RowPhaseNames = { "ent.rows.character", "ent.rows.rigprop", "ent.rows.changed", "ent.rows.still" };
	private readonly long[] _rowTicks = new long[4];
	private readonly int[] _rowCounts = new int[4];
	private int _rowOpen = -1;
	private long _rowOpenFrom;

	/// <summary>The last timed walk's rows past the skip index, by kind (character, rigged prop, changed, still).</summary>
	public static readonly int[] TimedRowCounts = new int[4];

	/// <summary>The last walk's entities, rows posed, rigs written and rows past the prologue.</summary>
	public static int LastWalkEntities, LastWalkPosed, LastWalkPosedWritten, LastWalkPastPrologue;

	/// <summary>Movers, rigs, nodes and attached children held after the last walk.</summary>
	public static int LastWalkMovers, LastWalkRigs, LastWalkNodes, LastWalkAttached;

	private void BeginRowTiming()
	{
		System.Array.Clear(_rowTicks);
		System.Array.Clear(_rowCounts);
		System.Array.Clear(_stillRows);
		_rowOpen = -1;
	}

	/// <summary>Starts timing a row past the skip index, on a timed walk only.</summary>
	private void OpenRow(DynamicEntityRecord rec, in HostBridge.GuestEntity entity, long from)
	{
		if (!_timeSections)
		{
			return;
		}

		int kind;
		if (rec.Skeleton is not null)
		{
			kind = rec.Animator is { } animator && !animator.IsCharacterRig
				? RowRigProp : RowCharacter;
		}
		else
		{
			kind = entity.Changed ? RowChanged : RowStill;
			if (kind == RowStill)
			{
				int still = Due(entity.Address, ReconcileTicks) ? 0
					: rec.Node is null ? 1
					: entity.ModelHash == 0u && _reports < 10 ? 2
					: 3;
				++_stillRows[still];
				OpenDueRow(still == 0, from);
			}
		}

		_rowOpen = kind;
		_rowOpenFrom = from;
		++_rowCounts[kind];
	}

	/// <summary>Ends the open row's timing, if a row is open.</summary>
	private void CloseRow()
	{
		if (_rowOpen < 0)
		{
			return;
		}

		CloseDueRow();
		_rowTicks[_rowOpen] += System.Diagnostics.Stopwatch.GetTimestamp() - _rowOpenFrom;
		_rowOpen = -1;
	}

	/// <summary>A timed walk's sections as frame phases, beside "ent.pose" and "ent.place".</summary>
	private void RecordSections(long prologueTicks, long skipTicks, long clipTicks, long drawnTicks, double restMs, double toMs)
	{
		Refii.Core.Engine_FramePhases.Record("ent.prologue", prologueTicks * toMs, plot: false);
		Refii.Core.Engine_FramePhases.Record("ent.skip", skipTicks * toMs, plot: false);
		Refii.Core.Engine_FramePhases.Record("ent.clip", clipTicks * toMs, plot: false);
		Refii.Core.Engine_FramePhases.Record("ent.drawn", drawnTicks * toMs, plot: false);
		Refii.Core.Engine_FramePhases.Record("ent.rest", System.Math.Max(0.0, restMs), plot: false);
		for (int kind = 0; kind < RowPhaseNames.Length; ++kind)
		{
			Refii.Core.Engine_FramePhases.Record(RowPhaseNames[kind], _rowTicks[kind] * toMs, plot: false);
			TimedRowCounts[kind] = _rowCounts[kind];
		}

		System.Array.Copy(_stillRows, TimedStillRows, _stillRows.Length);
		RecordDuePhases(toMs);
	}

	/// <summary>The last walk's counts, for the metrics' entityWalk.</summary>
	private void PublishRowCounts(int entities, int posed, int posedWritten, int pastPrologue)
	{
		LastWalkEntities = entities;
		LastWalkPosed = posed;
		LastWalkPosedWritten = posedWritten;
		LastWalkPastPrologue = pastPrologue;
		LastWalkMovers = _movers.Count;
		LastWalkRigs = _rigged.Count;
		int nodeCount = 0;
		foreach (DynamicEntityRecord item in _entities.Values)
		{
			if (item.Node is not null) ++nodeCount;
		}
		LastWalkNodes = nodeCount;
		LastWalkAttached = _attached.Count;
	}

	private static readonly string[] DuePhaseNames =
	{
		"ent.due.resolve", "ent.due.drawn", "ent.due.sync", "ent.due.hidden",
		"ent.due.look", "ent.due.zone", "ent.due.relight", "ent.due.tail",
	};

	private const int DueResolve = 0, DueDrawn = 1, DueSync = 2, DueHidden = 3, DueLook = 4,
		DueZone = 5, DueRelight = 6, DueTail = 7;

	private readonly long[] _dueTicks = new long[DuePhaseNames.Length];
	private bool _dueRow;
	private long _dueAt;

	private void OpenDueRow(bool due, long from)
	{
		_dueRow = due;
		_dueAt = from;
	}

	private void DueLap(int phase)
	{
		if (!_dueRow)
		{
			return;
		}

		long now = System.Diagnostics.Stopwatch.GetTimestamp();
		_dueTicks[phase] += now - _dueAt;
		_dueAt = now;
	}

	private void CloseDueRow()
	{
		DueLap(DueTail);
		_dueRow = false;
	}

	private void RecordDuePhases(double toMs)
	{
		for (int phase = 0; phase < DuePhaseNames.Length; ++phase)
		{
			Refii.Core.Engine_FramePhases.Record(DuePhaseNames[phase], _dueTicks[phase] * toMs, plot: false);
		}

		System.Array.Clear(_dueTicks);
	}

	/// <summary>
	/// The last timed walk's still rows (<see cref="TimedRowCounts"/>[3]).
	/// </summary>
	public static readonly int[] TimedStillRows = new int[4];

	private readonly int[] _stillRows = new int[4];

    private bool ApplyEntityDeltaStream(
        out HostBridge.EntityFrameHeader latestHeader,
        out bool anyPacket,
        bool worldActiveNow)
    {
        latestHeader = default;
        anyPacket = false;
        long deltaStart = System.Diagnostics.Stopwatch.GetTimestamp();
        uint totalDrained = 0u;
        ++_deltaWalkSeq;
        if (_deltaWalkSeq == 0u)
        {
            _deltaWalkSeq = 1u;
        }

        while (true)
        {
            uint drained = HostBridge.DrainEntityDeltas(out HostBridge.EntityFrameHeader hdr, _deltaScratch);
            latestHeader = hdr;
            if (drained == 0u)
            {
                break;
            }

            anyPacket = true;
            totalDrained += drained;
            for (int i = 0; i < (int)drained; ++i)
            {
                ref readonly HostBridge.EntityDelta d = ref _deltaScratch[i];
                var kind = (HostBridge.EntityDeltaKind)d.Kind;
                switch (kind)
                {
                    case HostBridge.EntityDeltaKind.ResyncBegin:
                        ++DeltaResyncCount;
                        foreach (DynamicEntityRecord existing in _entities.Values)
                        {
                            existing.SetFlag(EntityStateFlags.StaleDuringResync, true);
                        }
                        break;

                    case HostBridge.EntityDeltaKind.ResyncDone:
                        _gone.Clear();
                        foreach (DynamicEntityRecord existing in _entities.Values)
                        {
                            if (existing.HasFlag(EntityStateFlags.StaleDuringResync))
                            {
                                _gone.Add(existing.Address);
                            }
                        }
                        for (int g = 0; g < _gone.Count; ++g)
                        {
                            RetireAddress(_gone[g]);
                        }
                        break;

                    case HostBridge.EntityDeltaKind.Despawn:
                        if (_entities.ContainsKey(d.EntityAddr))
                        {
                            RetireAddress(d.EntityAddr);
                        }
                        break;

                    case HostBridge.EntityDeltaKind.Spawn:
                    case HostBridge.EntityDeltaKind.Update:
                        if (_entities.TryGetValue(d.EntityAddr, out DynamicEntityRecord? rec) &&
                            rec.UniqueId != d.UniqueId)
                        {
                            if (_recycledReports < 20)
                            {
                                ++_recycledReports;
                                GD.Print($"[game-entities] 0x{d.EntityAddr:X8} recycled: unique id " +
                                    $"{rec.UniqueId:X16} -> {d.UniqueId:X16} (record {d.RecordHash:X8}) — " +
                                    "its node is retired and the new entity built");
                            }
                            ++RecycledAddresses;
                            RetireAddress(d.EntityAddr);
                            rec = null;
                        }

                        bool isNew = rec is null;
                        if (isNew)
                        {
                            rec = new DynamicEntityRecord
                            {
                                Address = d.EntityAddr,
                                UniqueId = d.UniqueId,
                                DirtyMask = HostBridge.AppearanceDirtyMask.All,
                            };
                            _entities[d.EntityAddr] = rec;
                        }

                        rec!.SetFlag(EntityStateFlags.StaleDuringResync, false);
                        rec.RecordHash = d.RecordHash;
                        bool modelChanged = isNew || rec.ModelHash != d.ModelHash;
                        rec.ModelHash = d.ModelHash;
                        rec.HighlightRgba = d.HighlightRgba;
                        rec.CasterFlags = d.CasterFlags;
                        rec.LightZone = d.LightZone != 0u ? d.LightZone : 1u;
                        rec.OwnLightZone = d.OwnLightZone != 0u ? d.OwnLightZone : rec.LightZone;

                        var pos = new Vector3(d.PosX, d.PosY, d.PosZ);
                        var rot = new Quaternion(d.OriX, d.OriY, d.OriZ, d.OriW);
                        rec.Position = pos;
                        rec.Rotation = rot;
                        rec.PreviousPosition = new Vector3(d.PrevPosX, d.PrevPosY, d.PrevPosZ);
                        rec.PreviousRotation = new Quaternion(d.PrevOriX, d.PrevOriY, d.PrevOriZ, d.PrevOriW);
                        rec.HasUsablePlacement = IsUsablePlacement(pos);

                        rec.Appearance = new HostBridge.EntityAppearance(
                            d.Alpha,
                            d.CameraAlpha,
                            d.Scale,
                            new Vector4(d.TintX, d.TintY, d.TintZ, d.TintW),
                            d.AppearanceFlags);
                        rec.DrawDistance = d.DrawDistance;
                        rec.DrawFadeFactor = d.DrawFadeFactor;

                        rec.SetFlag(EntityStateFlags.Drawable, rec.Appearance.Drawable);
                        rec.SetFlag(EntityStateFlags.DeadCreature, rec.Appearance.IsDeadCreature);
                        rec.SetFlag(EntityStateFlags.Highlighted, (d.HighlightRgba & 0xFFu) != 0u);
                        rec.SetFlag(EntityStateFlags.Interpolate, (d.Flags & (byte)HostBridge.EntityStateFlags.Interpolate) != 0);
                        rec.SetFlag(EntityStateFlags.Principal, (d.Flags & (byte)HostBridge.EntityStateFlags.IsPrincipal) != 0);
                        rec.SetFlag(EntityStateFlags.MultiMesh, (d.Flags & (byte)HostBridge.EntityStateFlags.IsMultiMesh) != 0);
                        rec.SetFlag(EntityStateFlags.HasInteriorMesh, (d.Flags & (byte)HostBridge.EntityStateFlags.HasInteriorMesh) != 0);
                        rec.SetFlag(EntityStateFlags.HasDrawRange, (d.Flags & (byte)HostBridge.EntityStateFlags.HasDrawRange) != 0);

                        if (isNew || (d.ChangeMask & (byte)HostBridge.EntityChangeMask.Range) != 0)
                        {
                            rec.DrawRange = !rec.HasFlag(EntityStateFlags.Principal) &&
                                rec.HasFlag(EntityStateFlags.HasDrawRange)
                                ? Refii.Level.Engine_PropDrawRange.EntityRange(rec.DrawDistance, rec.DrawFadeFactor)
                                : null;
                        }

                        if (modelChanged || (d.ChangeMask & (byte)HostBridge.EntityChangeMask.Model) != 0)
                        {
                            rec.DirtyMask |= HostBridge.AppearanceDirtyMask.All;
                            rec.SetFlag(EntityStateFlags.NothingToDraw, false);
                        }

                        rec.LastDeltaChanged = isNew || d.Kind == (byte)HostBridge.EntityDeltaKind.Spawn || d.ChangeMask != 0;
                        rec.LastDeltaSeq = _deltaWalkSeq;
                        break;
                }
            }
        }

        LastDeltaCount = (int)totalDrained;
        ActiveDynamicCount = latestHeader.ActiveDynamicCount;
        LastDeltaMs = (System.Diagnostics.Stopwatch.GetTimestamp() - deltaStart) *
            (1000.0 / System.Diagnostics.Stopwatch.Frequency);

        if (anyPacket || latestHeader.SimTick != 0u || _entities.Count > 0)
        {
            HasDrainedInitialDeltas = true;
            if (worldActiveNow)
            {
                _walkedWhileWorldActive = true;
            }
        }

        return anyPacket;
    }

    private void ApplyAppearanceDirtyStream()
    {
        while (true)
        {
            uint dirty = HostBridge.DrainAppearanceDirty(_appearanceDirtyScratch);
            if (dirty == 0u)
            {
                break;
            }
            for (int i = 0; i < (int)dirty; ++i)
            {
                ref readonly HostBridge.AppearanceDirtyEvent ev = ref _appearanceDirtyScratch[i];
                if (_entities.TryGetValue(ev.EntityAddr, out DynamicEntityRecord? rec))
                {
                    rec.DirtyMask |= (HostBridge.AppearanceDirtyMask)ev.DirtyMask;
                    rec.SetFlag(EntityStateFlags.NothingToDraw, false);
                }
            }
        }
    }

	private void entities_processBody(double delta)
	{
        Current = this;
        long lap = System.Diagnostics.Stopwatch.GetTimestamp();
        if (HostBridge.TryGetAbiVersion() is null || !Visible)
        {
            return;
        }

        // BEFORE the early-out, because the clocks beat whether or not this frame had anything
        // to draw, and a sampler that only runs on populated frames measures the population.
        SampleSimClock();

        // BEFORE the early-out on an empty entity list, and before anything that can return.
        // A finished build releases its in-flight slot here; draining only on populated frames
        // would leave the slots held through a level change and stall every later build.
        // Draining is a dictionary store apiece, so it needs no budget — the cost this used to
        // have is now on the worker.
        while (_completions.TryDequeue(out System.Action? apply))
        {
            apply();
        }

        Refii.Core.Engine_FramePhases.Lap("ent.pre", ref lap);

        // ONCE PER GUEST TICK. The guest steps at 30 Hz or less and the display can draw
        // faster; between two ticks every placement and pose reads identically, so the walk
        // and the loop are skipped and the scene keeps what the last tick placed.
        // Once per guest frame (30 Hz, Engine_GuestFrame), not per 15 Hz game tick: the guest
        // writes two poses per tick. Between guest frames its memory reads identically, so the
        // walk and the loop are skipped and the pairs are redrawn.
        uint feedTick = Refii.Core.Engine_TickClock.GuestGameTick;
        bool guestFrameChanged = Refii.Core.Engine_GuestFrame.Changed;
        bool loadHoldPump = LoadHold && !ReadyForRelease;
        if (!guestFrameChanged && !FeedEveryFrame && !loadHoldPump)
        {
            ++FeedFramesSkipped;
            ApplyDrawn();
            return;
        }

        float walkDelta = (float)System.Math.Min(_guestWalkElapsed, 0.25);
        _guestWalkElapsed = 0.0;

        _tickCompletedThisWalk = feedTick != _feedTickApplied;
        _feedTickApplied = feedTick;

        _farRigHz = FarRigPoseHz;
        if (_tickCompletedThisWalk)
        {
            _farRigFromSeconds = _farRigToSeconds;
            _farRigToSeconds = Time.GetTicksUsec() * 1e-6;
        }

        // P4A/P4.1: drain sparse static-world events emitted by C++ StaticWorldState before processing dynamic entities.
        if (Refii.Entities.Engine_StaticWorldRegistry.Mode == Refii.Entities.Engine_StaticWorldRegistry.RegionOwnershipMode.HostVfsOwned)
        {
            int drained;
            while ((drained = HostBridge.DrainStaticWorldEvents(_staticEventScratch)) > 0)
            {
                Refii.Entities.Engine_StaticWorldRegistry.ApplyEvents(
                    new System.ReadOnlySpan<HostBridge.StaticWorldEvent>(_staticEventScratch, 0, drained));
            }
            Refii.Entities.Engine_StaticWorldRegistry.MarkInitialEventsDrained();
        }

        bool worldActiveNow = !HostBridge.IsInGame || HostBridge.WorldIsActive();
        _walkTornThisFrame = false;
        ApplyEntityDeltaStream(out HostBridge.EntityFrameHeader frameHeader, out _, worldActiveNow);
        ApplyAppearanceDirtyStream();

        if (guestFrameChanged && _entities.Count > 0)
        {
            ++_postLoadScreenWalks;
        }

        Refii.Core.Engine_FramePhases.Lap("ent.walk", ref lap);

        // "ent.setup": from here to the loop's first row, on its own clock so "ent.loop" keeps
        // measuring what it always has.
        long setupFrom = lap;

        // Entities a mod's FX recipe dresses (the Blades' swords): placed from this frame's
        // live dynamic records, dropped when they leave.
        if (Refii.Fx.Engine_FxRecipes.HasActiveEntityRecipes)
        {
            Refii.Fx.Engine_FxRecipes.ApplyEntities(
                SnapshotGuestEntities(),
                _entityRecipeTransform ??= e => ToGodot(e.Position, e.Rotation),
                (Node3D?)GameFx.Current ?? this);
        }

        if (_entities.Count == 0)
        {
            return;
        }

        _timeSections = Refii.Core.Engine_FramePhases.Plot is not null ||
            (_costReports + 1) % SectionWalks == 0;
        long poseTicks = 0;
        long placeTicks = 0;
        long clipTicks = 0;
        int posedWritten = 0;
        int posedHalfRate = 0;
        int farHeld = 0;
        long prologueTicks = 0;
        long skipTicks = 0;
        int pastPrologue = 0;
        Refii.Entities.Engine_EntitySkeleton.ReadMs = 0.0;
        Refii.Entities.Engine_EntitySkeleton.WriteMs = 0.0;
        Refii.Entities.Engine_EntitySkeleton.WritesSkipped = 0;
        for (int i = 0; i < _reblending.Count; ++i) _reblending[i].ReblendingIndex = -1;
        _reblending.Clear();
        for (int i = 0; i < _animating.Count; ++i) _animating[i].AnimatingIndex = -1;
        _animating.Clear();
        int posed = 0;

        bool haveEye = ReadPoseViews() > 0;
        ulong nowMs = Time.GetTicksMsec();

        _drawnPlaces.Clear();
        _drawnKeys.Clear();

        for (int i = 0; i < _attached.Count; ++i) _attached[i].AttachedIndex = -1;
        _attached.Clear();
        Refii.Entities.Engine_EntityHighlight.BeginWalk();
        Refii.Entities.Engine_EntityAppearance.BeginWalk();
        Refii.Entities.Engine_EntityHighlightLayer.Ensure(this);

        _withModel = 0;
        _noMesh = 0;
        _prologueSkipped = 0;
        BeginLoadWalk();
        _awaitingBuild = 0;
        _awaitingStub = 0;
        _awaitingCreate = 0;

        _composites = 0;
        _multiMesh = 0;
        _multiMeshParts = 0;
        _builtParts = 0;
        _compositePartsUnresolved = 0;
        Refii.Entities.Engine_EntitySkeleton.BeginFrame();

        Transform3D toWorld = GlobalTransform;
        if (guestFrameChanged)
        {
            PrepareGuestFrameAnimBatches(in toWorld);
        }

        uint heroAddress = frameHeader.HeroP1Addr != 0u ? frameHeader.HeroP1Addr : HostBridge.HeroEntityAddress();
        Engine_TitleGame title = Engine_TitleGame.Active;
        if (_morphPreviewGeneration != title.HeroMorphPreviewGeneration)
        {
            _morphPreviewGeneration = title.HeroMorphPreviewGeneration;
            _morphPreviewUntilTick = _ticks + ReconcileTicks * 2;
        }
        (uint playerOne, uint playerTwo) = HostBridge.CoopPlayerEntities();
        if (frameHeader.HeroP1Addr != 0u && playerOne == 0u) playerOne = frameHeader.HeroP1Addr;
        if (frameHeader.HeroP2Addr != 0u) playerTwo = frameHeader.HeroP2Addr;
        _morphPreviewHero = !title.HeroMorphPreviewHeld && _ticks >= _morphPreviewUntilTick ? 0u
            : title.HeroMorphPreviewPlayer switch { 1 => playerOne, 2 => playerTwo, _ => heroAddress };
        uint dogAddress = Engine_TitleGame.Active.CompanionEntityAddress;
        _principals = (heroAddress, playerOne, playerTwo, dogAddress);

        if (heroAddress == 0u)
        {
            _heroZone = Refii.Models.Engine_ClassicZones.Outdoors;
            _lastHeroZoneAddress = 0u;
        }
        else if (frameHeader.HeroP1Zone != 0u)
        {
            _heroZone = frameHeader.HeroP1Zone;
            Refii.Lighting.Engine_LightZones.HeroZone = _heroZone;
            _lastHeroZoneAddress = heroAddress;
            if (HeroPosition is { } curHp) _lastHeroZonePos = curHp;
        }
        else if (_entities.TryGetValue(heroAddress, out DynamicEntityRecord? heroZoneRec) && heroZoneRec.LightZone != 0u)
        {
            _heroZone = heroZoneRec.LightZone;
            Refii.Lighting.Engine_LightZones.HeroZone = _heroZone;
            _lastHeroZoneAddress = heroAddress;
        }
        uint heroZone = _heroZone != 0u ? _heroZone : Refii.Models.Engine_ClassicZones.Outdoors;

        if (!Refii.Core.Engine_Views.Split || playerTwo == 0u)
        {
            _secondViewZone = heroZone;
            _lastSecondViewZoneAddress = 0u;
        }
        else if (frameHeader.HeroP2Zone != 0u)
        {
            _secondViewZone = frameHeader.HeroP2Zone;
            _lastSecondViewZoneAddress = playerTwo;
            if (PlayerTwoPosition is { } curP2p) _lastSecondViewZonePos = curP2p;
        }
        else if (_entities.TryGetValue(playerTwo, out DynamicEntityRecord? p2ZoneRec) && p2ZoneRec.LightZone != 0u)
        {
            _secondViewZone = p2ZoneRec.LightZone;
            _lastSecondViewZoneAddress = playerTwo;
        }
        SecondViewZone = _secondViewZone;
        Refii.Lighting.Engine_LightZones.SecondViewZone = _secondViewZone;
        if (playerTwo == 0u)
        {
            PlayerTwoPosition = null;
        }

        _createdThisFrame = 0;
        _createTicksThisFrame = 0;
        _dynamicCasterPositions.Clear();
        _dynamicCasterAddresses.Clear();
        _createFrom = System.Diagnostics.Stopwatch.GetTimestamp();

        bool restated = title.RestatesEntities;
        BeginRowTiming();
        Refii.Core.Engine_FramePhases.Lap("ent.setup", ref setupFrom);
        foreach (DynamicEntityRecord rec in _entities.Values)
        {
            CloseRow();
            bool rowChangedThisWalk = rec.LastDeltaSeq == _deltaWalkSeq && rec.LastDeltaChanged;
            HostBridge.GuestEntity rawEntity = rec.ToGuestEntity(changedOverride: rowChangedThisWalk);
            HostBridge.GuestEntity entity = restated ? title.Appearance(rawEntity) : rawEntity;

            if (title.ObserveEntity(entity)) continue;
            if (entity.Address == heroAddress && heroAddress != 0u && rec.HasUsablePlacement)
            {
                HeroPosition = ToGodot(entity.Position, entity.Rotation).Origin;
                HeroGuestPosition = entity.Position;
                HeroGuestRotation = entity.Rotation;
                title.ObserveHero(entity, Refii.Core.Engine_GuestFrame.Frame);
            }
            else if (entity.Address == playerTwo && playerTwo != 0u && rec.HasUsablePlacement)
            {
                PlayerTwoPosition = ToGodot(entity.Position, entity.Rotation).Origin;
            }

            ObserveCorpseLiveness(rec, in entity, walkDelta);

            long prologueFrom = SectionClock();
            OpenRow(rec, in entity, prologueFrom);

            if (entity.ModelHash == 0 &&
                rec.HasFlag(EntityStateFlags.NothingToDraw) &&
                rec.DirtyMask == HostBridge.AppearanceDirtyMask.None &&
                !((entity.Changed || IsPrincipal(entity.Address)) && Due(entity.Address, ReconcileTicks)) &&
                !Due(entity.Address, ReconcileTicks * 8))
            {
                ++_prologueSkipped;
                skipTicks += SectionClock() - prologueFrom;
                continue;
            }

            Mesh mesh = null!;
            MeshInstance3D node = null!;
            bool created = false;
            bool holdingForPendingCrumbleBuild = false;
            if (entity.Address != _morphPreviewHero &&
                !entity.Changed &&
                rec.DirtyMask == HostBridge.AppearanceDirtyMask.None &&
                !Due(entity.Address, ReconcileTicks) &&
                entity.Appearance.IsConstructed &&
                !entity.Highlighted &&
                rec.Disarticulated is null &&
                rec.PendingCrumble is null &&
                rec.Node is { } fastNode && GodotObject.IsInstanceValid(fastNode) &&
                rec.NodeMesh is { } fastMesh &&
                rec.LastLook.IsConstructed)
            {
                node = fastNode;
                mesh = fastMesh;

                if (ModelKeyFor(entity.ModelHash) is { } fastKey)
                {
                    _drawnKeys.Add((entity.Address, fastKey));
                }

                ++_withModel;
                if (!rec.HasFlag(EntityStateFlags.JustDetached) &&
                    rec.Skeleton is null &&
                    rec.MoverIndex < 0 &&
                    _attachments.ParentOf(entity.Address) == 0u)
                {
                    if (rec.OracleSlot < 0)
                    {
                        TryRegisterNonSkeletonVisibility(rec, node, in toWorld);
                    }
                    ++_unchangedSkipped;
                    ++_prologueSkipped;
                    skipTicks += SectionClock() - prologueFrom;
                    continue;
                }

                skipTicks += SectionClock() - prologueFrom;
            }
            else
            {
            Mesh? resolvedMesh;
            if (entity.RecordHash != 0)
            {
                Refii.Models.Engine_ClassicZones.NoteEntity(entity.RecordHash, entity.Address);
            }

            uint prevModelHashForMesh = entity.ModelHash;
            bool holdingForReassembly = false;
            if (rec.HasFlag(EntityStateFlags.Drawable) || rec.LastModelHash != 0u || rec.Node is not null)
            {
                if (rec.LastModelHash != entity.ModelHash)
                {
                    prevModelHashForMesh = rec.LastModelHash;
                    if (rec.Composite is { } staleComp)
                    {
                        staleComp.Parts = null;
                        staleComp.DisplacedMask = 0ul;
                        staleComp.Eyes = null;
                        staleComp.EyesUid = 0ul;
                        staleComp.BodyAndEyesModel = 0u;
                        staleComp.BodyAndEyesEyes = null;
                        staleComp.BodyAndEyes = null;
                    }
                    if (entity.ModelHash != 0u &&
                        rec.Disarticulated is null &&
                        rec.Skeleton is { } liveRig &&
                        rec.Node is { } liveNode && GodotObject.IsInstanceValid(liveNode))
                    {
                        Transform3D entityWorld = toWorld * ToGodot(entity.Position, entity.Rotation);
                        Transform3D captureWorld = liveNode.IsInsideTree() ? liveNode.GlobalTransform : entityWorld;
                        TryCapturePendingCrumble(
                            rec,
                            entity.UniqueId,
                            prevModelHashForMesh,
                            entity.ModelHash,
                            captureWorld,
                            liveRig,
                            ComputeInheritedVelocity(in entity));
                    }
                    else if (rec.Disarticulated is { } activeShatter)
                    {
                        rec.PendingCrumble = null;
                        if (!entity.Appearance.IsDeadCreature && !activeShatter.ReassemblyFinished)
                        {
                            activeShatter.BeginReassembly();
                        }
                        else
                        {
                            ReleaseDisarticulated(rec);
                        }
                    }
                    else if (entity.ModelHash == 0u)
                    {
                        rec.PendingCrumble = null;
                    }
                }
            }
            rec.LastModelHash = entity.ModelHash;

            if (rec.Disarticulated is { } existingShatter)
            {
                if (entity.Appearance.IsDeadCreature && existingShatter.IsReassembling)
                {
                    ReleaseDisarticulated(rec);
                }
                else if (existingShatter.IsReassembling && !existingShatter.ReassemblyFinished)
                {
                    holdingForReassembly = true;
                }
                else if (existingShatter.ReassemblyFinished)
                {
                    ReleaseDisarticulated(rec);
                }
            }

            if (entity.ModelHash == 0)
            {
                if (ResolveComposite(rec, out bool hasCompositeParts) is { } composite)
                {
                    resolvedMesh = composite;
                    ++_withModel;
                    ++_composites;
                    rec.SetFlag(EntityStateFlags.NothingToDraw, false);
                }
                else if (ResolveMultiMesh(rec, out bool hasMultiParts) is { } multiple)
                {
                    resolvedMesh = multiple;
                    ++_withModel;
                    ++_multiMesh;
                    rec.SetFlag(EntityStateFlags.NothingToDraw, false);
                }
                else if (holdingForReassembly && rec.NodeMesh is { } reassemblyHeldMesh)
                {
                    resolvedMesh = reassemblyHeldMesh;
                    ++_withModel;
                    rec.SetFlag(EntityStateFlags.NothingToDraw, false);
                }
                else
                {
                    rec.SetFlag(EntityStateFlags.NothingToDraw, !hasCompositeParts && !hasMultiParts);
                    prologueTicks += SectionClock() - prologueFrom;
                    continue;
                }
            }
            else if (EyesOf(rec) is { Length: > 0 } eyes)
            {
                ++_withModel;
                resolvedMesh = ComposeParts(BodyAndEyes(rec, entity.ModelHash, eyes));
                if (resolvedMesh is null)
                {
                    if (holdingForReassembly && rec.NodeMesh is { } heldEyeMesh)
                    {
                        resolvedMesh = heldEyeMesh;
                    }
                    else
                    {
                        prologueTicks += SectionClock() - prologueFrom;
                        continue;
                    }
                }

                ++_composites;
            }
            else
            {
                ++_withModel;

                if (!_meshes.TryGetValue(entity.ModelHash, out Mesh? builtMesh))
                {
                    if (_stubReturns.TryGetValue(entity.ModelHash, out int stubs) && stubs >= StubGiveUp)
                    {
                        ++_awaitingStub;
                        if (_ticks % StubRetryTicks == 0)
                        {
                            Resolve(entity.ModelHash);
                        }

                        prologueTicks += SectionClock() - prologueFrom;
                        continue;
                    }

                    ++_awaitingBuild;
                    Resolve(entity.ModelHash);
                    if (rec.PendingCrumble is { } waitingCrumble &&
                        waitingCrumble.TargetModelHash == entity.ModelHash &&
                        rec.NodeMesh is { } heldPreCrumbleMesh)
                    {
                        resolvedMesh = heldPreCrumbleMesh;
                        holdingForPendingCrumbleBuild = true;
                    }
                    else if (holdingForReassembly && rec.NodeMesh is { } heldSingleMesh)
                    {
                        resolvedMesh = heldSingleMesh;
                    }
                    else
                    {
                        prologueTicks += SectionClock() - prologueFrom;
                        continue;
                    }
                }
                else
                {
                    resolvedMesh = builtMesh;
                }
            }

            if (holdingForReassembly && rec.NodeMesh is { } activeBoneMesh)
            {
                resolvedMesh = activeBoneMesh;
            }

            if (resolvedMesh is null)
            {
                ++_noMesh;
                prologueTicks += SectionClock() - prologueFrom;
                continue;
            }
            mesh = resolvedMesh;
            DueLap(DueResolve);

            created = false;
            MeshInstance3D? existingNode = rec.Node;
            bool hasExistingNode = existingNode is not null && GodotObject.IsInstanceValid(existingNode);
            if (!hasExistingNode)
            {
                int maxCreations = LoadHold ? MaxCreationsPerLoadFrame : MaxCreationsPerFrame;
                double createMs = LoadHold ? CreateMillisecondsPerLoadFrame : CreateMillisecondsPerFrame;
                long spentTicks = LoadHold
                    ? _createTicksThisFrame
                    : System.Diagnostics.Stopwatch.GetTimestamp() - _createFrom;
                double budgetMs = EntityCreateBudgetMs;
                bool defer = !LoadHold && budgetMs > 0.0
                    ? Refii.Entities.Engine_EntityCreateBudget.Defer(_createdThisFrame, maxCreations,
                        _createTicksThisFrame * 1000.0 / System.Diagnostics.Stopwatch.Frequency, budgetMs)
                    : _createdThisFrame >= MinCreationsPerFrame &&
                        (_createdThisFrame >= maxCreations ||
                            spentTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency >= createMs);
                if (defer)
                {
                    ++_creationsDeferred;
                    ++_awaitingCreate;
                    prologueTicks += SectionClock() - prologueFrom;
                    continue;
                }
            }

            if (ModelKeyFor(entity.ModelHash) is { } modelKey)
            {
                _drawnKeys.Add((entity.Address, modelKey));
            }
            else if (entity.ModelHash == 0u && rec.MultiMesh?.MeshParts is { } partHashes)
            {
                for (int p = 0; p < partHashes.Length; p++)
                {
                    if (ModelKeyFor(partHashes[p]) is { } partKey)
                    {
                        _drawnKeys.Add((entity.Address, partKey));
                    }
                }
            }

            bool meshSwapped = false;
            if (!hasExistingNode)
            {
                ++_createdThisFrame;
                created = true;
                long createFrom = System.Diagnostics.Stopwatch.GetTimestamp();
                if (entity.Address == heroAddress && heroAddress != 0u)
                {
                    GD.Print($"[game-entities] hero {heroAddress:X8} node created on tick {_ticks}" +
                        (LoadHold ? " (under the load hold)" : " (AFTER the load hold)"));
                }
                rec.NodeMesh = mesh;
                rec.HasCachedLocalAabb = false;
                rec.HasCachedScaledAabb = false;
                uint layers = EntityLayers(rec, in entity);
                rec.EntityLayers = layers;
                node = new MeshInstance3D
                {
                    Name = $"Entity_{entity.Address:X8}",
                    Mesh = mesh,
                    Layers = layers,
                    GIMode = GeometryInstance3D.GIModeEnum.Dynamic,
                };
                node.SetMeta(MetaEntityAddress, entity.Address);
                node.SetMeta(MetaEntityUniqueId, entity.UniqueId);
                rec.UidOnNode = entity.UniqueId;
                node.SetMeta(MetaEntityRecord, entity.RecordHash);
                node.SetMeta(MetaEntityModel, entity.ModelHash);

                Refii.Entities.Engine_StaticWorldRegistry.NotifyEntityBecameDynamic(entity.RecordHash);
                _dirtyPlaceHides = true;
                if (IsUsablePlacement(entity.Position) && _attachments.ParentOf(entity.Address) == 0u)
                {
                    Transform3D initialTransform = Refii.Entities.Engine_EntityAppearance.Scaled(
                        ToGodot(entity.Position, entity.Rotation), entity.Appearance);
                    node.Transform = initialTransform;
                    rec.DrawnTransform = initialTransform;
                    rec.HasDrawn = true;
                }
                AddChild(node);
                rec.Node = node;
                if (entity.ModelHash == 0u)
                {
                    Refii.Level.Engine_ClassicRoofs.Track(entity.Address, node);
                }

                LightEntity(node);

                bool ranged = StateDrawRange(rec, node);
                if (!TryRig(rec, node, mesh, syncProxy: false))
                {
                    rec.SetFlag(EntityStateFlags.Unrigged, true);
                    SetAwaitingRig(rec, Refii.Models.Engine_MdlRig.TryFrom(mesh) is not null);
                    Refii.Entities.Engine_EntityPropLevers.ApplyVisibilityRange(node, mesh);
                    Refii.Lighting.Engine_ShadowReach.Adopt(node);
                }
                else
                {
                    rec.SetFlag(EntityStateFlags.Unrigged, false);
                    SetAwaitingRig(rec, false);
                    if (ranged)
                    {
                        Refii.Level.Engine_PropDrawRange.Apply(node);
                    }
                    TryStartPendingCrumble(rec, node, mesh, toWorld, entity.ModelHash, entity.UniqueId);
                }

                if (Refii.Physics.Engine_ClothBody.Attach(node, mesh, PartPathsOf(mesh)) is { } cloth)
                {
                    LightEntity(cloth);
                }

                AttachDisplacementParts(rec, node, mesh);
                Refii.Entities.Engine_HiddenClusters.Apply(node, entity.Address);
                rec.DirtyMask &= ~HostBridge.AppearanceDirtyMask.PartHides;
                if (Refii.Models.Engine_ClassicMaterial.Active)
                {
                    Refii.Models.Engine_ClassicDisplacement.AdoptRecord(entity.RecordHash, node, mesh);
                }
                else
                {
                    Refii.Fx.Engine_DisplacementMeshes.Adopt(entity.RecordHash, node, mesh);
                }
                Refii.Entities.Engine_ShadowProxy.Sync(node);
                SyncInteriorMesh(rec, in entity, node);
                long createTicks = System.Diagnostics.Stopwatch.GetTimestamp() - createFrom;
                _createTicksThisFrame += createTicks;
                Refii.Core.Engine_LoadTimeline.Add(Refii.Core.Engine_LoadTimeline.Category.EntityCreate,
                    createTicks);
                Refii.Core.Engine_SpikeNotes.Since(Refii.Core.Engine_SpikeNotes.Kind.EntityCreate, createFrom);
            }
            else
            {
                node = existingNode!;
                DueLap(DueDrawn);
                SyncInteriorMesh(rec, in entity, node);
                DueLap(DueSync);
                Mesh? drawnMesh = rec.NodeMesh;
                if (drawnMesh is null || !ReferenceEquals(drawnMesh, mesh))
                {
                    meshSwapped = true;
                    _dirtyPlaceHides = true;
                    rec.ExtentHeldStreak = 0;
                    node.Mesh = mesh;
                    node.CustomAabb = new Aabb();
                    rec.NodeMesh = mesh;
                    rec.HasCachedLocalAabb = false;
                    rec.HasCachedScaledAabb = false;
                    if (rec.OracleSlot >= 0 && rec.Skeleton is null)
                    {
                        Transform3D propWorld = node.IsInsideTree() ? node.GlobalTransform : (toWorld * node.Transform);
                        Aabb wb = propWorld * mesh.GetAabb();
                        rec.CachedScaledAabb = wb;
                        rec.HasCachedScaledAabb = true;
                        Refii.Core.Engine_VisibilityOracle.UpdateBounds(
                            rec.OracleSlot, wb.GetCenter(), wb.Size * 0.5f, nearGuardMetres: 0.20f);
                    }

                    Refii.Models.Engine_MdlRig? nextMdlRig = Refii.Models.Engine_MdlRig.TryFrom(mesh);
                    bool sameBinding = Refii.Models.Engine_MdlRig.TryFrom(drawnMesh) is { } previousRig &&
                        nextMdlRig is { } nextRig && previousRig.HasSameBinding(nextRig);
                    if (!sameBinding && rec.Skeleton is { } stale)
                    {
                        Refii.Models.Engine_MdlDisarticulation.DisarticulatedMeshProfile nextProfile =
                            Refii.Models.Engine_MdlDisarticulation.GetProfile(mesh);
                        uint sourceHash = rec.PendingCrumble is { } captured
                            ? captured.SourceModelHash
                            : prevModelHashForMesh;
                        bool enteringCrumble = entity.ModelHash != 0u &&
                            nextMdlRig is { } crumbleRig &&
                            Refii.Core.Engine_TitleGame.Active.Rig.IsDisarticulatedCrumble(
                                sourceHash,
                                entity.ModelHash,
                                Refii.Level.Engine_PropModelIndex.Resolve(entity.ModelHash, System.Array.Empty<string>()),
                                crumbleRig.Parents,
                                nextProfile.IsRigidPieceMesh);

                        Transform3D entityWorld = toWorld * ToGodot(entity.Position, entity.Rotation);
                        if (enteringCrumble && rec.PendingCrumble is null)
                        {
                            Transform3D captureWorld = node.IsInsideTree() ? node.GlobalTransform : entityWorld;
                            TryCapturePendingCrumble(
                                rec,
                                entity.UniqueId,
                                prevModelHashForMesh,
                                entity.ModelHash,
                                captureWorld,
                                stale,
                                ComputeInheritedVelocity(in entity));
                        }

                        node.Skeleton = new NodePath();
                        node.Skin = null;
                        Refii.Entities.Engine_ShadowProxy.Sync(node);
                        Refii.Entities.Engine_EntityHighlight.Sync(node);
                        if (GodotObject.IsInstanceValid(stale.Node))
                        {
                            stale.Node.GetParent()?.RemoveChild(stale.Node);
                            stale.Node.QueueFree();
                        }

                        SetSkeleton(rec, null);
                        rec.Animator = null;
                        rec.BoneWriteAskedMs = 0ul;
                        ReleaseDisarticulated(rec);
                        _attachments.Forget(entity.Address);
                        node.VisibilityRangeEnd = 0f;
                        if (!TryRig(rec, node, mesh))
                        {
                            rec.SetFlag(EntityStateFlags.Unrigged, true);
                            SetAwaitingRig(rec, nextMdlRig is not null);
                            Refii.Entities.Engine_EntityPropLevers.ApplyVisibilityRange(node, mesh);
                            Refii.Lighting.Engine_ShadowReach.Adopt(node);
                        }
                        else
                        {
                            SetAwaitingRig(rec, false);
                            rec.SetFlag(EntityStateFlags.Unrigged, false);
                            ReleaseNonSkeletonVisibilitySlot(rec, node);
                            Refii.Level.Engine_PropDrawRange.Apply(node);
                            TryStartPendingCrumble(rec, node, mesh, toWorld, entity.ModelHash, entity.UniqueId);
                        }

                        GD.Print($"[rig] entity 0x{entity.Address:X8} changed mesh — re-rigged " +
                            $"({(rec.Skeleton is not null ? "new skeleton" : "no rig yet, retrying")})");
                    }
                    else if (rec.Skeleton is { } keptRig)
                    {
                        keptRig.IsRigidPieceMesh = Refii.Models.Engine_MdlDisarticulation.GetProfile(mesh).IsRigidPieceMesh;
                        if (rec.PendingCrumble is not null)
                        {
                            TryStartPendingCrumble(rec, node, mesh, toWorld, entity.ModelHash, entity.UniqueId);
                        }
                    }

                    Refii.Physics.Engine_ClothBody.Attach(node, mesh, PartPathsOf(mesh));
                    LightEntity(node);
                    AttachDisplacementParts(rec, node, mesh);
                    Refii.Entities.Engine_HiddenClusters.Apply(node, entity.Address);
                    rec.DirtyMask &= ~HostBridge.AppearanceDirtyMask.PartHides;
                    if (rec.HasFlag(EntityStateFlags.Unrigged))
                    {
                        node.VisibilityRangeEnd = 0f;
                        Refii.Entities.Engine_EntityPropLevers.ApplyVisibilityRange(node, mesh);
                        Refii.Lighting.Engine_ShadowReach.Release(node);
                        Refii.Lighting.Engine_ShadowReach.Adopt(node);
                        SetAwaitingRig(rec, nextMdlRig is not null);
                    }

                    if (rec.OracleSlot >= 0 && !rec.HasFlag(EntityStateFlags.Principal) && _attachments.ParentOf(entity.Address) == 0u)
                    {
                        Transform3D propWorld = node.IsInsideTree() ? node.GlobalTransform : (toWorld * node.Transform);
                        Aabb wb = propWorld * mesh.GetAabb();
                        rec.CachedScaledAabb = wb;
                        rec.HasCachedScaledAabb = true;
                        Refii.Core.Engine_VisibilityOracle.UpdateBounds(
                            rec.OracleSlot, wb.GetCenter(), wb.Size * 0.5f, 0.20f);
                    }

                    Refii.Entities.Engine_ShadowProxy.Sync(node);
                    Refii.Entities.Engine_EntityHighlight.Sync(node);
                }
                else if ((rec.DirtyMask & HostBridge.AppearanceDirtyMask.PartHides) != 0 ||
                    entity.Address == _morphPreviewHero)
                {
                    Refii.Entities.Engine_HiddenClusters.Apply(node, entity.Address);
                    Refii.Entities.Engine_ShadowProxy.SyncHidden(node);
                    rec.DirtyMask &= ~HostBridge.AppearanceDirtyMask.PartHides;
                }

                DueLap(DueHidden);
            }

            HostBridge.EntityAppearance effectiveAppearance =
                ResolveEffectiveAppearance(rec, in entity, title, out DynamicEntityRecord.CorpseData? corpseTrack);

            bool wasHiddenFrozen = Refii.Core.Engine_CullingAudit.FreezeFreeCamActive &&
                (!node.Visible ||
                 rec.HasFlag(EntityStateFlags.OracleMeshCulled) ||
                 Refii.Core.Engine_CullingAudit.IsNodeFrozenHidden(node.GetInstanceId()));

            Refii.Entities.Engine_EntityAppearance.Apply(node, effectiveAppearance, IsPrincipal(entity.Address));
            if (wasHiddenFrozen && node.Visible)
            {
                node.Visible = false;
            }
            else if (!Refii.Core.Engine_CullingAudit.FreezeFreeCamActive &&
                rec.HasFlag(EntityStateFlags.OracleMeshCulled) &&
                node.Visible)
            {
                node.Visible = false;
            }
            if (SkipHeroRendering && IsHero(entity.Address) && node.Visible)
            {
                node.Visible = false;
                Refii.Entities.Engine_ShadowProxy.SyncHidden(node);
            }
            if (!_heroTraceLogged && entity.Address == _principals.Hero && entity.Address != 0u && node.Mesh is { } heroMesh)
            {
                _heroTraceLogged = true;
                int surfCount = heroMesh.GetSurfaceCount();
                bool hasOverlay = node.MaterialOverlay is not null;
                GD.Print($"[dx12-trace] hero-ready addr=0x{entity.Address:X8} surfaces={surfCount} overlay={hasOverlay} visible={node.Visible}");
            }
            bool scaleChanged = !Mathf.IsEqualApprox(rec.LastLook.Scale, effectiveAppearance.Scale);
            if (scaleChanged)
            {
                rec.HasCachedScaledAabb = false;
            }
            rec.LastLook = effectiveAppearance;

            if (IsHero(entity.Address) && rec.Skeleton is { } heroRig)
            {
                Refii.Entities.Engine_FirstPersonHead.Ensure(heroRig.Node,
                    Refii.Entities.Engine_FirstPersonView.PlayerOf(entity.Address, _principals.One, _principals.Two));
            }

            if (Refii.Entities.Engine_HiddenParts.Count > 0 && rec.Skeleton is { } partsRig)
            {
                Refii.Entities.Engine_HiddenPartModifier.EnsureFor(partsRig.Node, entity.Address);
            }

            Refii.Entities.Engine_EntityHighlight.Apply(
                node, entity.Highlighted, entity.HighlightColour, entity.Highlight);

            DueLap(DueLook);

            prologueTicks += SectionClock() - prologueFrom;

            if (!rec.HasFlag(EntityStateFlags.JustDetached) &&
                !entity.Changed && !created && !meshSwapped && !scaleChanged &&
                rec.DirtyMask == HostBridge.AppearanceDirtyMask.None &&
                !Due(entity.Address, ReconcileTicks) &&
                entity.Appearance.IsConstructed &&
                rec.Skeleton is null &&
                rec.MoverIndex < 0 &&
                _attachments.ParentOf(entity.Address) == 0u)
            {
                if (rec.OracleSlot < 0)
                {
                    TryRegisterNonSkeletonVisibility(rec, node, in toWorld);
                }
                ++_unchangedSkipped;
                continue;
            }
            }

            bool hasSkeleton = rec.Skeleton is not null;
            Refii.Entities.Engine_EntitySkeleton? rig = rec.Skeleton;
            bool isMover = rec.MoverIndex >= 0;
            uint parentAddress = _attachments.ParentOf(entity.Address);

            ++pastPrologue;

            // A NON-FINITE ORIGIN TAKES GODOT'S RENDERER DOWN, not just this entity.
            //
            // The render list is sorted by depth with std::sort, whose final pass in libstdc++
            // is __unguarded_linear_insert — no bounds check, relying on the minimum already
            // sitting in the first partition. EVERY comparison against NaN is false, so one NaN
            // depth destroys that invariant: the insert walks off the FRONT of the array,
            // dereferences whatever lies below it and faults. The fault re-executes the same
            // instruction forever, so the process pins a core, stops drawing, ignores SIGTERM
            // and has to be SIGKILLed.
            //
            // Caught live under gdb (2026-08-19): 437 surfaces, key bytes all 128 so the
            // tie-break float decided every comparison, slots 0..30 correctly ordered
            // 346.3 -> 300.0, and slot 33 carrying depth=nan.
            //
            // The ROTATION above was hardened against exactly this class and the position was
            // left open. The guest publishes both by writing in place with no publish step, so
            // a read landing mid-update is the same fault in a different field.
            //
            // The bound is not decoration. A depth is a squared distance, and 1e20 squared is
            // +inf, which subtracts to NaN a step later with every component still "finite".
            //
            // KEEPS THE LAST GOOD TRANSFORM rather than zeroing: a torn read is one frame's
            // noise and the next read is usually clean, where snapping to the origin would be
            // a visible teleport.
            long placeFrom = SectionClock();
            bool moved = false;
            bool wasJustDetached = false;
            bool? rowDynamic = null;
            if (IsUsablePlacement(entity.Position))
            {
                bool attachedChild = parentAddress != 0u;
                bool justDetached = rec.HasFlag(EntityStateFlags.JustDetached);
                if (justDetached) rec.SetFlag(EntityStateFlags.JustDetached, false);
                wasJustDetached = justDetached;
                moved = entity.Changed || created || justDetached || isMover || !rec.HasDrawn;
                Transform3D stated = default;
                if (moved || attachedChild)
                {
                    stated = ToGodot(entity.Position, entity.Rotation);
                }

                if (!attachedChild && moved)
                {
                    if (created && rec.HasDrawn)
                    {
                        _ = Drawn(rec, entity, stated);
                        Refii.Entities.Engine_ShadowSkeletons.Placed(node!);
                    }
                    else
                    {
                        DynamicEntityRecord.CorpseData? corpseTrack = entity.Appearance.IsDeadCreature &&
                            rec.Corpse is { FadePinned: true } pinnedTrack
                            ? pinnedTrack
                            : null;
                        HostBridge.EntityAppearance placedLook = corpseTrack is not null
                            ? rec.LastLook
                            : entity.Appearance;
                        Transform3D placed = Refii.Entities.Engine_EntityAppearance.Scaled(Drawn(rec, entity, stated), placedLook);
                        if (corpseTrack is not null)
                        {
                            if (!corpseTrack.HasPinnedPos)
                            {
                                corpseTrack.PinnedPos = placed.Origin;
                                corpseTrack.HasPinnedPos = true;
                            }
                            else
                            {
                                float dx = placed.Origin.X - corpseTrack.PinnedPos.X;
                                float dz = placed.Origin.Z - corpseTrack.PinnedPos.Z;
                                if (((dx * dx) + (dz * dz)) < 0.0625f && placed.Origin.Y < corpseTrack.PinnedPos.Y - 0.01f)
                                {
                                    placed.Origin = new Vector3(placed.Origin.X, corpseTrack.PinnedPos.Y, placed.Origin.Z);
                                }
                            }
                        }

                        Place(rec, node!, placed);
                    }
                }

                if (!attachedChild &&
                    !hasSkeleton &&
                    !IsPrincipal(entity.Address) &&
                    node!.Mesh is { } placedPropMesh)
                {
                    if (rec.OracleSlot < 0)
                    {
                        TryRegisterNonSkeletonVisibility(rec, node, in toWorld);
                    }
                    else if (moved && rec.NonSkeletonVisIndex >= 0)
                    {
                        Transform3D propWorld = node.IsInsideTree() ? node.GlobalTransform : (toWorld * node.Transform);
                        Aabb wb = propWorld * placedPropMesh.GetAabb();
                        rec.CachedScaledAabb = wb;
                        rec.HasCachedScaledAabb = true;
                        Refii.Core.Engine_VisibilityOracle.UpdateBounds(
                            rec.OracleSlot, wb.GetCenter(), wb.Size * 0.5f, 0.20f);
                    }
                    if (moved &&
                        rec.MultiMesh is { InteriorOracleSlot: >= 0, InteriorNode: { } intNode, InteriorPending: { } intMesh } &&
                        GodotObject.IsInstanceValid(intNode))
                    {
                        Transform3D intWorld = intNode.IsInsideTree() ? intNode.GlobalTransform : (toWorld * node.Transform);
                        Aabb intWb = intWorld * intMesh.GetAabb();
                        Refii.Core.Engine_VisibilityOracle.UpdateBounds(
                            rec.MultiMesh.InteriorOracleSlot, intWb.GetCenter(), intWb.Size * 0.5f, 0.25f);
                    }
                }

                bool dueReconcile = Due(entity.Address, ReconcileTicks);
                bool zoneChanged = false;
                if (!Refii.Core.Engine_RendererMode.ClassicActive &&
                    (entity.Changed || created || IsPrincipal(entity.Address) ||
                     (attachedChild && IsPrincipal(parentAddress)) || dueReconcile))
                {
                    uint newZone = RefreshEntityLightZone(rec, out uint prevZone);
                    zoneChanged = newZone != prevZone;
                }

                DueLap(DueZone);

                bool newlyLit = !rec.HasFlag(EntityStateFlags.Relit);
                if (zoneChanged || dueReconcile || newlyLit)
                {
                    if (newlyLit) rec.SetFlag(EntityStateFlags.Relit, true);
                    rowDynamic = IsDynamicShadowEntity(rec);
                    uint layers = EntityLayers(rec, in entity, rowDynamic.Value);
                    if (rec.EntityLayers != layers || created)
                    {
                        rec.EntityLayers = layers;
                        node.Layers = layers;
                        Refii.Entities.Engine_ShadowProxy.Sync(node);
                    }

                    Vector3 at = rec.HasDrawn
                        ? toWorld * rec.DrawnTransform.Origin
                        : (node.IsInsideTree() ? toWorld * node.Transform.Origin : Vector3.Zero);
                    long generation = Refii.Lighting.Engine_LevelBakedLighting.LightingGeneration;
                    if (rec.LastLitGen != generation || rec.LastLitAt.DistanceSquaredTo(at) > 0.25f)
                    {
                        rec.LastLitAt = at;
                        rec.LastLitGen = generation;
                        RelightEntity(node);
                    }
                }

                DueLap(DueRelight);

                if (attachedChild)
                {
                    if (rec.Follower is null) rec.GetOrCreateFollower();
                    rec.Follower!.StatedTransform = stated;
                    DynamicEntityRecord.HotAdd(_attached, rec, ref rec.AttachedIndex);
                }
            }
            else
            {
                ++NonFinitePlacements;
            }

            long poseFrom = SectionClock();
            placeTicks += poseFrom - placeFrom;
            bool writeBones = false;
            if (hasSkeleton && rig is not null)
            {
                if (HostAnimation)
                {
                    writeBones = true;
                    DriveLocomotion(entity.Address, node, rig);
                }
                else
                {
                    ++posed;

                    bool wasWritten = rec.HasDrawn;
                    bool measurable = haveEye && (wasWritten || node.IsInsideTree());
                    Transform3D rigWorld = Transform3D.Identity;
                    if (measurable)
                    {
                        rigWorld = toWorld * (wasWritten ? rec.DrawnTransform : node.Transform);
                    }
                    Vector3 rigAt = measurable ? rigWorld.Origin : Vector3.Zero;
                    float eyeDistanceSq = measurable ? NearestEyeDistanceSq(rigAt) : 0f;

                    bool principal = IsPrincipal(entity.Address) || IsPrincipal(parentAddress);
                    if (principal && !node.IgnoreOcclusionCulling)
                    {
                        node.IgnoreOcclusionCulling = true;
                        Refii.Entities.Engine_ShadowProxy.Sync(node);
                    }
                    if (wasJustDetached)
                    {
                        Refii.Entities.Engine_ShadowSkeletons.Placed(node);
                    }
                    if (principal && rec.DrawRange is not null)
                    {
                        rec.DrawRange = null;
                        node.RemoveMeta(Refii.Level.Engine_PropDrawRange.Meta);
                        node.VisibilityRangeEnd = 0f;
                        node.VisibilityRangeEndMargin = 0f;
                        if (Refii.Entities.Engine_ShadowProxy.ProxyOf(node) is { } caster)
                        {
                            caster.VisibilityRangeEnd = 0f;
                            caster.VisibilityRangeEndMargin = 0f;
                        }
                    }

                    int visSlot = rec.OracleSlot;
                    bool justWokeUp = false;
                    bool oracleOccluded = false;
                    bool oracleFrustumCulled = false;
                    bool shadowBleedPose = false;
                    var visTier = Refii.Core.Engine_VisibilityOracle.VisibilityTier.VisibleNear;
                    Vector3 boundsHalf = new(0.55f, 0.95f, 0.55f);
                    if (measurable && !principal)
                    {
                        bool isCharacterRig = rec.Animator is null || rec.Animator.IsCharacterRig;
                        (Vector3 boundsCenter, Vector3 computedHalf) =
                            Refii.Core.Engine_VisibilityOracle.ComputeSkinnedEntityWorldBounds(
                                rigWorld, node.Mesh?.GetAabb(), isCharacterRig);
                        boundsHalf = computedHalf;
                        float nearGuard = isCharacterRig ? 0.35f : 0.25f;
                        Refii.Core.Engine_VisibilityOracle.VisibilityCategory category = isCharacterRig
                            ? Refii.Core.Engine_VisibilityOracle.VisibilityCategory.Character
                            : (Refii.Level.Engine_StaticHiZCuller.IsClothPropPath(ModelKeyFor(entity.ModelHash))
                                ? Refii.Core.Engine_VisibilityOracle.VisibilityCategory.Cloth
                                : Refii.Core.Engine_VisibilityOracle.VisibilityCategory.Prop);
                        if (visSlot < 0)
                        {
                            visSlot = Refii.Core.Engine_VisibilityOracle.Register(
                                category,
                                boundsCenter,
                                boundsHalf,
                                nearGuardMetres: nearGuard,
                                farDistanceMetres: PoseFullRateRadius);
                            if (visSlot >= 0)
                            {
                                rec.OracleSlot = visSlot;
                            }
                        }
                        else
                        {
                            Refii.Core.Engine_VisibilityOracle.UpdateBounds(visSlot, boundsCenter, boundsHalf, nearGuard);
                        }

                        if (visSlot >= 0)
                        {
                            visTier = Refii.Core.Engine_VisibilityOracle.Query(visSlot, out justWokeUp);
                            oracleOccluded = visTier == Refii.Core.Engine_VisibilityOracle.VisibilityTier.Occluded;
                            oracleFrustumCulled = visTier == Refii.Core.Engine_VisibilityOracle.VisibilityTier.FrustumCulled;
                        }
                    }

                    bool oracleCulled = oracleOccluded || oracleFrustumCulled;
                    bool inView = !oracleCulled && ShouldPoseInView(principal, entity.Highlighted, PosedThisTick(rec, measurable, rigWorld));

                    if ((inView || principal) && IsDynamicShadowEntity(rec))
                    {
                        _dynamicCasterPositions.Add(rigAt);
                        _dynamicCasterAddresses.Add(entity.Address);
                    }

                    bool fullRate = !measurable || principal ||
                        eyeDistanceSq <= PoseFullRateRadius * PoseFullRateRadius;
                    bool disarticulated = rec.Disarticulated is not null;
                    bool everyFrame = principal || disarticulated || (rec.MoverIndex >= 0 && fullRate);
                    Refii.Entities.Engine_ShadowSkeletons.SetEveryFrame(
                        rig.Node, everyFrame, isPrincipal: principal);
                    bool isCharRig = (rec.Animator is { } existingCharAnim && existingCharAnim.IsCharacterRig) ||
                        rig.BoneCount >= 20;
                    bool useDedicatedShadowSkel = Refii.Entities.Engine_ShadowSkeletons.ShouldUseDedicatedShadowSkeleton(
                        hasHiddenParts: Refii.Entities.Engine_HiddenPartModifier.HasActiveHiddenParts(rig.Node),
                        everyFrame: everyFrame,
                        isFarRig: !fullRate,
                        placedShadowsEnabled: Refii.Lighting.Engine_LevelLights.PlacedShadowsEnabled,
                        isCharacter: isCharRig);
                    Refii.Entities.Engine_ShadowSkeletons.SyncSkeletonSharing(rig.Node, useDedicatedShadowSkel);
                    bool neverPosed = rec.BoneWriteAskedMs == 0ul;
                    bool settledStaticProp = !principal && !disarticulated && !entity.Changed && !created && !Due(entity.Address, 6) &&
                        rec.MoverIndex < 0 &&
                        rec.AnimatingIndex < 0 &&
                        rec.ReblendingIndex < 0 &&
                        rec.Animator is { } existingAnim &&
                        !existingAnim.IsCharacterRig && existingAnim.IsSettled;
                    bool outdoorsInSunlight = IsAnyViewOutdoorsInSunlight();
                    bool entityIndoors = IsEntityIndoors(rec);
                    float reachScale = Refii.Lighting.Engine_ShadowReach.ReadShadowReachScale();
                    float sunFarDepth = Refii.Lighting.Engine_LevelLighting.SunFarDepth;
                    Vector3 lightTravel = Refii.Lighting.Engine_LevelLighting.ActiveDirectionalLightTravelWorld;
                    float itemExtent = System.MathF.Max(boundsHalf.X, System.MathF.Max(boundsHalf.Y, boundsHalf.Z)) * 2.0f;
                    bool sunShadowVisible = visSlot >= 0 && Refii.Core.Engine_VisibilityOracle.EvaluateSunShadowVisibility(
                        visSlot, lightTravel, sunFarDepth, reachScale, itemExtent, entityIndoors, outdoorsInSunlight, visTier);
                    float shadowBleedRadius = Refii.Core.Engine_VisibilityOracle.ComputeEffectiveShadowBleedRadius(
                        reachScale, sunFarDepth);
                    if (oracleOccluded && !entityIndoors && sunShadowVisible &&
                        !holdingForPendingCrumbleBuild && !disarticulated && !settledStaticProp && visSlot >= 0)
                    {
                        if (Refii.Core.Engine_VisibilityOracle.ShouldUpdateOccludedShadow(
                                visSlot, outdoorsInSunlight, bleedRadiusMetres: shadowBleedRadius))
                        {
                            Refii.Entities.Engine_ShadowSkeletons.RequestShadowBleedWrite(rig.Node);
                            shadowBleedPose = true;
                        }
                    }

                    if (!Refii.Core.Engine_CullingAudit.FreezeFreeCamActive)
                    {
                        bool cullMesh = !principal && oracleOccluded;
                        bool cullShadow = !principal && (
                            ((oracleOccluded || oracleFrustumCulled) && !sunShadowVisible) ||
                            (!entityIndoors && outdoorsInSunlight && !sunShadowVisible));
                        SetOracleCullState(rec, node, cullMesh, cullShadow);
                    }

                    writeBones = !holdingForPendingCrumbleBuild &&
                        (disarticulated || shadowBleedPose ||
                         (!settledStaticProp &&
                          ((inView && (justWokeUp || fullRate || FarRigPosesThisStep(entity.Address, nowMs - rec.BoneWriteAskedMs))) || neverPosed)));
                    if (inView && !writeBones)
                    {
                        ++farHeld;
                    }

                    if (writeBones)
                    {
                        rec.BoneWriteAskedMs = nowMs;
                        ++posedWritten;
                        if (!fullRate && !neverPosed)
                        {
                            ++posedHalfRate;
                        }
                    }

                    if (writeBones)
                    {
                        DynamicEntityRecord.CorpseData? deadPoseTrack = entity.Appearance.IsDeadCreature
                            ? rec.Corpse
                            : null;
                        if (deadPoseTrack is not null)
                        {
                            deadPoseTrack.SawPosedWhileDead = true;
                        }

                        if (disarticulated && rec.Disarticulated is { } shatter)
                        {
                            if (deadPoseTrack is not null)
                            {
                                deadPoseTrack.SawDisarticulatedWhileDead = true;
                            }
                            Transform3D entityWorld = node.IsInsideTree()
                                ? node.GlobalTransform
                                : toWorld * ToGodot(entity.Position, entity.Rotation);
                            int boneCap = System.Math.Min(rig.BoneCount, _guestBonesScratch.Length);
                            bool hasGuest = rig.TrySampleGuestWorldBones(
                                entity.Address,
                                entityWorld,
                                new System.Span<Vector3>(_guestBonesScratch, 0, boneCap),
                                out int validCount);
                            if (shatter.LastSteppedFrame != Refii.Core.Engine_ProcessFrame.Current)
                            {
                                shatter.Step(
                                    _lastFrameDelta,
                                    entityWorld,
                                    SampleActiveGround,
                                    hasGuest ? new System.ReadOnlySpan<Vector3>(_guestBonesScratch, 0, boneCap) : default,
                                    validCount);
                                shatter.LastSteppedFrame = Refii.Core.Engine_ProcessFrame.Current;
                            }

                            rig.ApplyModelSpacePoses(shatter.ModelPoses);
                            Refii.Entities.Engine_CorpseManager.SyncDisarticulatedBounds(node, shatter, entityWorld);
                        }
                        else
                        {
                            long clipFrom = SectionClock();
                            Refii.Animations.Engine_ClipAnimator animator = ClipAnimatorFor(rec, rig);
                            if (!animator.Begin(entity.Address, writeBones: true, out bool fold))
                            {
                                if (rig.IsRigidPieceMesh &&
                                    (entity.Appearance.IsDeadCreature || animator.LastFallback == "ragdoll") &&
                                    TryAutoStartRigidPieceCrumble(rec, in entity, node, mesh, rig, toWorld, out Refii.Physics.Engine_DisarticulatedRig? autoShatter))
                                {
                                    animator.ForgetWrittenPose();
                                    Transform3D entityWorld = node.IsInsideTree()
                                        ? node.GlobalTransform
                                        : toWorld * ToGodot(entity.Position, entity.Rotation);
                                    autoShatter.Step(_lastFrameDelta, entityWorld, SampleActiveGround, default, 0);
                                    autoShatter.LastSteppedFrame = Refii.Core.Engine_ProcessFrame.Current;
                                    rig.ApplyModelSpacePoses(autoShatter.ModelPoses);
                                    Refii.Entities.Engine_CorpseManager.SyncDisarticulatedBounds(node, autoShatter, entityWorld);
                                }
                                else
                                {
                                    if (deadPoseTrack is not null && animator.LastFallback == "ragdoll")
                                    {
                                        deadPoseTrack.SawRagdollWhileDead = true;
                                    }

                                    animator.ForgetWrittenPose();
                                    rig.Follow(entity.Address, true);
                                    if (!rig.IsSettled)
                                    {
                                        DynamicEntityRecord.HotAdd(_reblending, rec, ref rec.ReblendingIndex);
                                    }
                                }
                            }
                            else
                            {
                                rig.ForgetLastPose();
                                if (!animator.IsSettled)
                                {
                                    DynamicEntityRecord.HotAdd(_animating, rec, ref rec.AnimatingIndex);
                                }
                                if (fold)
                                {
                                    _poseBatch.Add(animator);
                                }
                            }

                            clipTicks += SectionClock() - clipFrom;
                        }
                    }
                    else if (!holdingForPendingCrumbleBuild && !disarticulated && !settledStaticProp &&
                        (_ticks & 3) == (int)(entity.Address & 3u) &&
                        rec.Animator is { IsCharacterRig: true } offscreenAnim)
                    {
                        long clipFrom = SectionClock();
                        offscreenAnim.Begin(entity.Address, writeBones: false, out _);
                        clipTicks += SectionClock() - clipFrom;
                    }
                }

                if (_reports < 10)
                {
                    SampleFacing(rec, node, entity.Rotation);
                }
                if (writeBones)
                {
                    _afterPose.Add(rec);
                }
            }
            else if (rowDynamic ?? IsDynamicShadowEntity(rec))
            {
                bool principal = IsPrincipal(entity.Address) || IsPrincipal(parentAddress);
                bool wasWritten = rec.HasDrawn;
                bool measurable = haveEye && (wasWritten || node.IsInsideTree());
                Transform3D rigWorld = measurable
                    ? toWorld * (wasWritten ? rec.DrawnTransform : node.Transform)
                    : Transform3D.Identity;
                bool dynOracleCulled = !principal &&
                    rec.OracleSlot >= 0 &&
                    Refii.Core.Engine_VisibilityOracle.Query(rec.OracleSlot) is
                        Refii.Core.Engine_VisibilityOracle.VisibilityTier.Occluded or
                        Refii.Core.Engine_VisibilityOracle.VisibilityTier.FrustumCulled;
                bool inView = principal || (!dynOracleCulled && PosedThisTick(rec, measurable, rigWorld));
                if (inView && measurable)
                {
                    _dynamicCasterPositions.Add(rigWorld.Origin);
                    _dynamicCasterAddresses.Add(entity.Address);
                }
                Refii.Entities.Engine_ShadowSkeletons.SetFollowerEveryFrame(
                    node, principal || rec.MoverIndex >= 0);
            }

            long afterPoseEntity = SectionClock();
            poseTicks += afterPoseEntity - poseFrom;
        }

        CloseRow();
        ApplyNonSkeletonOracleVisibility();

        long batchFrom = System.Diagnostics.Stopwatch.GetTimestamp();
        _poseBatch.Finish();
        long batchTicks = System.Diagnostics.Stopwatch.GetTimestamp() - batchFrom;
        clipTicks += batchTicks;
        long afterPoseFrom = System.Diagnostics.Stopwatch.GetTimestamp();
        foreach (DynamicEntityRecord posedRec in _afterPose)
        {
            MeshInstance3D posedNode = posedRec.Node!;
            Refii.Entities.Engine_EntitySkeleton posedRig = posedRec.Skeleton!;
            StateVisibleExtent(posedRec, posedNode, posedRig);

            if (posedRec.Corpse is { } deadTrack &&
                !deadTrack.SawCollapsedPoseWhileDead &&
                !deadTrack.SawDisarticulatedWhileDead &&
                ((deadTrack.DeathMode == Refii.Entities.Engine_CorpsePolicy.CorpseDeathMode.PhysicalRagdoll && !deadTrack.SawRagdollWhileDead) ||
                 (deadTrack.DeathMode == Refii.Entities.Engine_CorpsePolicy.CorpseDeathMode.CrumbleSplode && deadTrack.SawRagdollWhileDead)) &&
                posedRig.IsPoseCollapsed())
            {
                deadTrack.SawCollapsedPoseWhileDead = true;
            }

            if (_reports < 10)
            {
                float poseYaw = posedRig.PoseYawDegrees();
                if (!float.IsNaN(poseYaw))
                {
                    ++_poseYawSamples;
                    _poseYawSum += Mathf.Abs(poseYaw);
                    _poseYawWorst = Mathf.Max(_poseYawWorst, Mathf.Abs(poseYaw));
                }
            }
        }

        _afterPose.Clear();
        long afterPoseTicks = System.Diagnostics.Stopwatch.GetTimestamp() - afterPoseFrom;
        poseTicks += batchTicks + afterPoseTicks;

        long drawnFrom = System.Diagnostics.Stopwatch.GetTimestamp();
        ApplyDrawn(fromWalk: true);
        long flushFrom = System.Diagnostics.Stopwatch.GetTimestamp();
        long drawnTicks = flushFrom - drawnFrom;
        Refii.Level.Engine_PropShadow.FlushDeferred();
        Refii.Core.Engine_FramePhases.Lap("ent.flush", ref flushFrom);

        double toMs = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        double poseMs = poseTicks * toMs;
        double placeMs = placeTicks * toMs;
        LastLoopMs = (System.Diagnostics.Stopwatch.GetTimestamp() - lap) * toMs;
        if (_timeSections)
        {
            Refii.Core.Engine_FramePhases.Record("ent.pose", poseMs, plot: true);
            Refii.Core.Engine_FramePhases.Record("ent.place", placeMs, plot: true);
            RecordSections(prologueTicks, skipTicks, clipTicks - batchTicks, drawnTicks,
                LastLoopMs - poseMs - placeMs - (prologueTicks + skipTicks + drawnTicks) * toMs, toMs);
        }

        Refii.Core.Engine_FramePhases.Record("ent.batch", batchTicks * toMs, plot: false);
        Refii.Core.Engine_FramePhases.Record("ent.afterpose", afterPoseTicks * toMs, plot: false);
        PublishRowCounts(_entities.Count, posed, posedWritten, pastPrologue);

        Refii.Core.Engine_FramePhases.Lap("ent.loop", ref lap);
        _unchangedSkippedTotal += _unchangedSkipped;
        _unchangedSkipped = 0;

        if (++_costReports % 120 == 0)
        {
            double loopMs = poseMs + placeMs + (prologueTicks + skipTicks + drawnTicks) * toMs;
            GD.Print($"[entities] {_entities.Count} entity(s), {posed} posed ({posedWritten} written, {posedHalfRate} of them at the " +
                (_farRigHz > 0f ? $"far rate of {_farRigHz:0.#} Hz{(FarRigPoseSpread ? ", spread" : string.Empty)}" : "guest's half rate") +
                $", {farHeld} far in view held): " +
                $"pose {poseMs:0.00}ms (read {Refii.Entities.Engine_EntitySkeleton.ReadMs:0.00}, " +
                $"write {Refii.Entities.Engine_EntitySkeleton.WriteMs:0.00}, " +
                $"{Refii.Entities.Engine_EntitySkeleton.WritesSkipped} settled), " +
                $"place {placeMs:0.00}ms, rest {System.Math.Max(0.0, LastLoopMs - loopMs):0.00}ms " +
                $"— of {LastLoopMs:0.00}ms in the loop | " +
                $"clip {clipTicks * toMs:0.00} | " +
                $"prologue {prologueTicks * toMs:0.00} ({_entities.Count - _prologueSkipped} walked) + {skipTicks * toMs:0.00} ({_prologueSkipped} skipped) " +
                $"{pastPrologue} past it | drawn {drawnTicks * toMs:0.00}");
        }
        FarRigsWritten = posedHalfRate;
        FarRigsHeld = farHeld;
        Refii.Core.Engine_FramePhases.Lap("ent.retire", ref lap);
        RetryRigs();

        ++_ticks;
        _tickNow = Refii.Core.Engine_TickClock.GuestGameTick;
        _attachments.Refresh();

        if (_entities.Count != _lastCount)
        {
            _lastCount = _entities.Count;
            _settledFor = 0;
        }
        else
        {
            ++_settledFor;
        }

        _everSettled |= _settledFor >= SettleTicks || _ticks >= SettleFallbackTicks;

        if (_ticks > 1 && (_dirtyPlaceHides || !_everSettled) &&
            (_ticks % ReconcileTicks == 0 || _settledFor == SettleTicks))
        {
            _dirtyPlaceHides = false;
            FillDrawnPlaces();
            Refii.Entities.Engine_StaticWorldRegistry.HideAtPlaces(_drawnPlaces);
        }

        Refii.Core.Engine_FramePhases.Lap("ent.tail", ref lap);

        bool settled = _settledFor == SettleTicks ||
            (_everSettled && _ticks % 600 == 0);
        if (!settled)
        {
            return;
        }

        bool hasUnknownVtables = (frameHeader.Flags & (ushort)HostBridge.EntityFrameFlags.UnknownVtables) != 0;
        string signature = hasUnknownVtables ? "unknown-vtable" : string.Empty;
        bool changed = signature != _unknownSignature;
        _unknownSignature = signature;
        if (_reports >= 10 && !changed)
        {
            return;
        }

        ++_reports;
        int drawnNodes = 0;
        int unriggedCount = 0;
        foreach (DynamicEntityRecord item in _entities.Values)
        {
            if (item.Node is not null) ++drawnNodes;
            if (item.HasFlag(EntityStateFlags.Unrigged)) ++unriggedCount;
        }

        GD.Print($"[game-entities] settled after {_ticks} frames: drawing {drawnNodes} of " +
            $"{_entities.Count} live entities, {_rigged.Count} of them rigged" +
            (hasUnknownVtables ? " (guest reported unplaceable vtables)" : string.Empty));

        // Path resolution and mesh loading are DIFFERENT NUMBERS: a hash that resolves to a
        // path still has to find a mesh, so "resolved 1030/1030" is not "1030 drawable".
        GD.Print($"[game-entities] {_awaitingBuild} entity(s) waiting on an off-thread build; " +
            $"of {_withModel} with a model hash, {_noMesh} loaded NO MESH " +
            "(header-only stub or not in a mounted bank)" +
            // SPLIT BY WHY, from the loader that actually knows. A stub is a body in an unmounted
            // bank and should drain as streaming banks come up; an undecodable model never will.
            // Both used to return an empty mesh in silence and be counted as a success here.
            $" — the loader turned back {Refii.Models.Engine_BnkMeshLoader.EmptyStubs} stub(s) " +
            $"and {Refii.Models.Engine_BnkMeshLoader.EmptyUndecodable} undecodable model(s) " +
            "in this region");

        // THE COMPOSITE CHARACTERS — the ones with no model hash of their own.
        //
        // `built` is the cross-check: the guest fills its 24-byte part records in the DRAW
        // virtual, and this guest never draws, so it should be zero and the source list at
        // comp17+0x28 should be the only one populated. Non-zero means the draw path runs here.
        //
        // THIS FRAME for the entity counts, TOTALS for the cache, because they answer different
        // questions. `_composites` is how many composite characters were drawn on this tick;
        // `_compositePartsDrawn` is how much geometry the shared cache has assembled over the
        // run, which is per distinct body and not per character.
        GD.Print($"[game-entities] composite characters: {_composites} drawn this frame from " +
            $"{_composed.Count} distinct body(s); the cache assembled {_compositePartsDrawn} " +
            $"part(s) ({_compositePartsMissing} would not load, {_compositePartsUnresolved} " +
            $"hash(es) not in the index this frame); guest built-part records this frame = " +
            $"{_builtParts} — non-zero means the guest's DRAW path runs here and comp17+0x38 " +
            "is populated, which was NOT the assumption");

        GD.Print($"[game-entities] morphs: {_compositesMorphed} composite(s) built with morph " +
            $"targets (run total); the guest stated {HostBridge.PartMorphStatements} part(s) " +
            $"with target records, {HostBridge.PartMorphsMorphed} of them morphed, and " +
            $"{HostBridge.TextureLayerStatements} texture composite(s), " +
            $"{Refii.Hero.Engine_HeroTextureMorph.CompositesBuilt} built here " +
            $"(saved {Refii.Hero.Engine_HeroTextureMorph.SavedWork}: joined, past the limit, from disk, decodes joined, sources decoded; " +
            $"{Refii.Textures.Engine_CompositeCache.SourcesHashed} sources read to name one)");

        GD.Print($"[game-entities] multi-mesh appearances: {_multiMesh} entity(s) drawn this " +
            $"frame from component 5, {_multiMeshParts} mesh record(s) stated — these used to " +
            "read as \"names no model\" and were drawn only by the region's static copy");

        // DO THE PARTS AGREE ON THE SKELETON THEY SHARE?
        //
        // The union keeps the first part's rest for a bone two parts both carry, which is only
        // lossless if they quote the same one. Across the shipped models they often do not —
        // `Shadow_L_Shin` is 0.26 apart between a male coat and the male body — but most of
        // that spread is child-versus-adult rigs that never appear on one character. Only the
        // guest's own part lists settle it, and they are only known here.
        //
        // A non-zero disagreement count means the losing part's geometry is displaced by up to
        // the distance shown, which reads as a garment hanging off a body rather than on it.
        int shared = Refii.Models.Engine_MdlComposite.SharedBonesAgreeing +
            Refii.Models.Engine_MdlComposite.SharedBonesDisagreeing;
        if (shared != 0)
        {
            GD.Print($"[game-entities] composite rigs: {shared} shared bone(s) across the " +
                $"parts, {Refii.Models.Engine_MdlComposite.SharedBonesDisagreeing} of them " +
                $"quoting a DIFFERENT rest" +
                (Refii.Models.Engine_MdlComposite.SharedBonesDisagreeing == 0
                    ? " — the parts agree, first-wins is lossless"
                    : $", worst '{Refii.Models.Engine_MdlComposite.WorstRestBone}' at " +
                      $"{Refii.Models.Engine_MdlComposite.WorstRestDisagreement:0.####} apart " +
                      "— that part's vertices are displaced by exactly that"));
        }

        // A part that could not be remapped was binding through ANOTHER part's numbering.
        if (Refii.Models.Engine_MdlComposite.UnremappableSurfaces != 0)
        {
            GD.Print($"[game-entities] composite rigs: " +
                $"{Refii.Models.Engine_MdlComposite.UnremappableSurfaces} skinned surface(s) " +
                $"({Refii.Models.Engine_MdlComposite.UnremappableVertices} vertices) shipped no " +
                "usable bone table, so their indices addressed the UNIONED table raw — they " +
                "were binding to whatever bone sat at that index. Collapsed to the root");
        }

        // THE FACING, CHECKED AGAINST WALKING — the one reference the conversion chain cannot
        // manufacture. See SampleFacing: the offset's VALUE names the fix.
        if (_facingSamples != 0)
        {
            // A MAJORITY, NOT MERELY THE LARGEST BUCKET. The first version called 234 of 464 a
            // pass because 0° was the biggest pile, and reported the facing RIGHT while half
            // the samples disagreed with it. A verdict that cannot fail is not a verdict.
            int onTarget = _facingBuckets[0];
            int total = onTarget + _facingBuckets[1] + _facingBuckets[2] + _facingBuckets[3];
            int worst = 1;
            for (int i = 2; i < 4; ++i)
            {
                if (_facingBuckets[i] > _facingBuckets[worst])
                {
                    worst = i;
                }
            }

            GD.Print($"[game-entities] facing vs travel: {_facingSamples} walking sample(s), " +
                $"mean {_facingSum / _facingSamples:0.#}° off; {Quadrants(_facingBuckets)}" +
                (onTarget >= (int)(0.9f * total)
                    ? " — characters walk the way they face, the facing is RIGHT"
                    : $" — NOT clean; the largest error pile is {worst * 90}°") +
                $"\n    composite (morph) characters: {Quadrants(_facingBucketsComposite)}" +
                $"\n    single-model characters:      {Quadrants(_facingBucketsNamed)}" +
                (_poseYawSamples == 0
                    ? "\n    pose yaw: no hip bone to measure"
                    : $"\n    pose yaw: the POSE turns the body {_poseYawSum / _poseYawSamples:0.#}° " +
                      $"from the model's own forward on average (worst {_poseYawWorst:0.#}°) — " +
                      (_poseYawSum / _poseYawSamples < 15f
                          ? "small, so the heading is NOT in the pose and any facing error is the entity rotation"
                          : "LARGE, so the pose carries the heading and composing the entity rotation on top double-counts it")) +
                $"\n    culling box: stated on {_extentStated} rig(s) ({_extentHeld} held), {_extentOverflow} of " +
                "those had a live pose reaching OUTSIDE the mesh's own box" +
                (_extentOverflow == 0
                    ? " — the bind box already covered them, so culling was not the vanishing"
                    : " — those are the ones the renderer could drop while they were on screen") +
                $"\n    position coherence: {_positionJumps} of {_positionSamples} frame(s) " +
                $"moved an entity more than {TeleportThreshold} in one frame " +
                $"(worst {_worstJump:0.#})" +
                (_positionJumps == 0
                    ? " — reads are coherent, so jitter is the two clocks beating, not tearing"
                    : " — that is either a scripted teleport or a TORN READ, and tearing would " +
                      "explain both the jitter and the vanishing") +
                SimClockReport() +
                $"\n    poses refused as TORN: {Refii.Entities.Engine_EntitySkeleton.TornPoses}" +
                (Refii.Entities.Engine_EntitySkeleton.TornPoses == 0
                    ? " — every rig read came back coherent"
                    : " — those rigs held last frame's pose instead of a half-written one; " +
                      "each would otherwise have been a character exploding for one frame") +
                $"\n    bone JUMPS over 1.5 m between accepted poses: {Refii.Entities.Engine_EntitySkeleton.PoseJumps}" +
                $"\n    most active rigs (changed/applied): {MostActiveRigs()}" +
                $"\n    pose samples that CHANGED: {Refii.Entities.Engine_EntitySkeleton.PoseChanges} of {Refii.Entities.Engine_EntitySkeleton.PoseApplies} applied ({(Refii.Entities.Engine_EntitySkeleton.PoseApplies > 0 ? 100.0 * Refii.Entities.Engine_EntitySkeleton.PoseChanges / Refii.Entities.Engine_EntitySkeleton.PoseApplies : 0):0}%) — 100% means the animation moves every drawn frame, ~50% at 30 fps means it moves at the 15 Hz tick" +
                $"\n    poses HELD while still local (space 1): {Refii.Entities.Engine_EntitySkeleton.LocalPosesHeld}, rigs stuck local 300+ frames: {Refii.Entities.Engine_EntitySkeleton.LocalStuckRigs}, flag-local-but-data-model applied: {Refii.Entities.Engine_EntitySkeleton.FlagLocalDataModel}" +
                $"\n    poses refused as IMPLAUSIBLE: {Refii.Entities.Engine_EntitySkeleton.ImplausiblePoses}" +
                (Refii.Entities.Engine_EntitySkeleton.ImplausiblePoses == 0
                    ? " — every accepted rig read lay within twice the rig's rest reach"
                    : " — half-converted arrays that read identically twice; held last frame's pose") +
                // WHO IS DRIVING EACH RIG. The clip animator hands a rig back to the pose feed
                // on four conditions, and only one of them is expected: flag 8, the guest's
                // physics-written pose. Folding clips over a Havok pose is what sent an
                // electrocuted body flying apart, so RAGDOLL reading zero while a corpse bursts
                // says the gate never fired — a different fault from the gate firing and the
                // feed then mishandling the array. Until now these were reachable only through
                // the debug channel, which needs a live handshake.
                $"\n    clip-driven frames: {Refii.Animations.Engine_ClipAnimator.ClipDrivenFrames}, " +
                $"handed back — ragdoll: {Refii.Animations.Engine_ClipAnimator.FallbackRagdoll}, " +
                $"procedural: {Refii.Animations.Engine_ClipAnimator.FallbackProcedural}, " +
                $"unknown clip: {Refii.Animations.Engine_ClipAnimator.FallbackUnknownClip}, " +
                $"no leaves: {Refii.Animations.Engine_ClipAnimator.FallbackNoLeaves}" +
                $"\n    rotations refused as NOT UNIT: {NonUnitRotations}" +
                (NonUnitRotations == 0
                    ? " — every entity handed us a real rotation"
                    : " — that many transforms fell back to identity because what the bridge " +
                      "returned was not a rotation") +

                // EVERY REFUSAL IN ONE LINE, and reported from here because this is the only
                // periodic report that runs the whole time the world is up. They were being
                // counted and never printed, which made them useless as the thing they exist
                // for: saying WHICH source produced a non-finite value. A guard nobody can read
                // the result of is just a silent drop.
                //
                // All zero is the answer we want. Any one of them moving names the culprit —
                // and `surfaces` in particular means a DECODE bug, not bad data, because the
                // .mdl bytes are read natively from the bank and should never yield a NaN.
                $"\n    refused as NOT FINITE — placements: {NonFinitePlacements}, " +
                $"camera: {Refii.Game.GameWorld.NonFiniteCameras}, " +
                $"fx: {Refii.Game.GameFx.NonFiniteFx}, " +
                $"prop instances: {Refii.Level.Engine_LevelProps.NonFiniteInstances}, " +
                $"mesh surfaces: {Refii.Models.Engine_MdlMesh.NonFiniteSurfaces}" +

                // Reported beside them but NOT as one of them: an out-of-reach effect carries a
                // real number and is a range judgement of ours, not evidence of a torn read.
                $"; fx out of reach: {Refii.Game.GameFx.OutOfReachFx}");
        }

        // THE GHOST COUNT, and the proof that the two sides are keyed on the same thing.
        //
        // `claimed` and `unmatched` together validate the join. Both halves are built from this
        // level's `.save` map, so a live entity's record should almost always name something
        // the region also drew; `claimed` near zero with `unmatched` near the entity count
        // would mean the guest's `entity+0x1C` is NOT the GDB record hash and the match is
        // void. That failure removes nothing — an unmatched record retires nothing — so the
        // symptom would be the ghosts coming back, never a hole in the street.
        {
            Refii.Entities.Engine_StaticWorldRegistry.Stats staticWorldStats = Refii.Entities.Engine_StaticWorldRegistry.GetStats();
            GD.Print($"[game-entities] static world ({staticWorldStats.Mode}): {staticWorldStats.TrackedRecords} record(s) — " +
                $"{staticWorldStats.DynamicPromotions} promoted dynamic, {staticWorldStats.HiddenByLayer} hidden by layer, " +
                $"{staticWorldStats.HiddenByGuest} destroyed, {staticWorldStats.HiddenByAppearance} hidden by appearance, " +
                $"{staticWorldStats.HiddenByPlace} place-deduped ({staticWorldStats.EventsApplied} event(s))");
        }

        // WHERE THE MISSING RIGS WENT. The guest reports 138 characters and we build 109
        // skeletons, and until this line the 29 had nowhere to be counted — they could equally
        // have been characters whose mesh never loaded (so no node, so no rig was ever
        // attempted) or characters with a node whose rest pose the bridge would not give up.
        // Those need opposite fixes, so the report separates them: an entity that is still in
        // the retry set AND has a live pose is a character we hold and cannot rig.
        int stubbornCharacters = 0;
        for (int i = 0; i < _awaitingRigList.Count; ++i)
        {
            if (HostBridge.GetEntityPose(_awaitingRigList[i].Address) is not null)
            {
                ++stubbornCharacters;
            }
        }

        GD.Print($"[game-entities] {unriggedCount} drawn entities still have no skeleton, " +
            $"{stubbornCharacters} of which the guest IS posing — those are characters with a " +
            "node whose rest pose the bridge will not return, not characters we never saw");

        foreach (DynamicEntityRecord riggedRec in _rigged)
        {
            if (_rigReports >= RigReportLimit)
            {
                break;
            }

            if (riggedRec.Node is { } owner && GodotObject.IsInstanceValid(owner) &&
                riggedRec.Skeleton is { } skel &&
                Refii.Entities.Engine_BodyVariants.SourceMesh(owner) is { } rigMesh)
            {
                ReportRig(rigMesh, skel);
            }
        }

        (uint one, uint two) = Refii.Host.HostBridge.CoopPlayerEntities();
        if (two != 0u && two != _playerTwoReported &&
            _entities.TryGetValue(two, out DynamicEntityRecord? twoRec) &&
            twoRec.Skeleton is { } twoRig &&
            twoRec.Node is { } twoNode && GodotObject.IsInstanceValid(twoNode) &&
            Refii.Entities.Engine_BodyVariants.SourceMesh(twoNode) is ArrayMesh twoMesh)
        {
            _playerTwoReported = two;
            int surfaces = twoMesh.GetSurfaceCount();
            GD.Print($"[rig] PLAYER TWO 0x{two:X8} (player one 0x{one:X8}): '{twoMesh.ResourceName}' " +
                $"{surfaces} surface(s), skeleton bones={twoRig.BoneCount} (guest rig {twoRig.GuestBoneCount}, " +
                $"{twoRig.Mapped} mapped by name), node scale {twoNode.Scale}, " +
                $"aabb {twoMesh.GetAabb().Size}");
        }
    }

    /// <summary>
    /// Gives one entity a skeleton, if the guest has a rig for it. False means "not yet or not
    /// ever" — the two are indistinguishable from here, which is why <see cref="RetryRigs"/>
    /// exists.
    /// </summary>
    /// <summary>
    /// Whether Godot plays CLIPS for characters instead of copying the guest's bones.
    ///
    /// Opt-in, and off by default, because it replaces a working feed rather than adding to
    /// one. `REFII_HOST_ANIM=1` turns it on.
    /// </summary>
    private static readonly bool HostAnimation =
        System.Environment.GetEnvironmentVariable("REFII_HOST_ANIM") == "1";

    /// <summary>How many characters currently have a host-side locomotion animator.</summary>
    private int _locomotionDriven;

    private Refii.Animations.Engine_ClipAnimator ClipAnimatorFor(
        DynamicEntityRecord rec, Refii.Entities.Engine_EntitySkeleton rig)
    {
        if (rec.Animator is not { } animator || !animator.Drives(rig.Node))
        {
            animator = new Refii.Animations.Engine_ClipAnimator(rig.Node, rig.Node.Name, rig.ModelToGuest);
            rec.Animator = animator;
        }

        animator.Rig = rig;
        animator.Address = rec.Address;
        if (rec.Address == _morphPreviewHero) animator.InvalidateMorph();
        return animator;
    }

    /// <summary>
    /// Gives one character a locomotion animator over the skeleton it is ALREADY skinned to.
    ///
    /// The skeleton is passed in rather than built, because the mesh's bind matrices were
    /// derived from this exact one. A second skeleton would animate correctly and move nothing
    /// anyone can see.
    /// </summary>
    private void DriveLocomotion(
        uint address, MeshInstance3D node, Refii.Entities.Engine_EntitySkeleton rig)
    {
        var animator =
            node.GetNodeOrNull<Refii.Animations.Engine_LocomotionAnimator>(
                Refii.Animations.Engine_LocomotionAnimator.NodeName);

        if (animator is null)
        {
            animator = new Refii.Animations.Engine_LocomotionAnimator
            {
                Name = Refii.Animations.Engine_LocomotionAnimator.NodeName,
                EntityAddress = address,
            };

            node.AddChild(animator);

            uint[] hashes = Refii.Entities.Engine_BodyVariants.SourceMesh(node) is Refii.Entities.Engine_EntityResource resource
                ? System.Linq.Enumerable.ToArray(resource.ModelHashes)
                : System.Array.Empty<uint>();

            animator.Drive(rig.Node, rig.Node.Name, hashes);
            _locomotionDriven++;
        }
    }

    /// <summary>
    /// Puts every attached child on its parent's bone, after the parents have been placed and
    /// posed this frame. A child whose parent is not drawn — off in an unloaded part of the
    /// world, or without a rig — keeps the guest's own placement, which is what it had before.
    /// </summary>
    /// <summary>Attached children placed on the guest's own statement because no host bone could take them.</summary>
    public static long AttachedOnStated;

    private void PlaceAttached()
    {
        for (int i = 0; i < _attached.Count; ++i)
        {
            DynamicEntityRecord childRec = _attached[i];
            if (childRec.Node is not { } node || !GodotObject.IsInstanceValid(node))
            {
                continue;
            }

            uint child = childRec.Address;
            Transform3D stated = childRec.Follower?.StatedTransform ?? node.Transform;
            uint parent = _attachments.ParentOf(child);
            Transform3D placed = stated;
            (string? childModel, bool isFurniture) = ChildFactsOf(childRec, node);
            DynamicEntityRecord? parentRec = parent != 0u && _entities.TryGetValue(parent, out DynamicEntityRecord? pr) ? pr : null;
            bool onBone = !isFurniture &&
                parentRec is { Node: { } parentNode, Skeleton: { } rig } &&
                GodotObject.IsInstanceValid(parentNode) &&
                PlaceOnParent(child, stated, parent, parentNode, rig, isFurniture, childModel, out placed);
            if (!onBone)
            {
                ++AttachedOnStated;
            }

            bool principalHolder = IsPrincipal(parent);
            bool syncProxy = Refii.Entities.Engine_ShadowProxy.MarkFollower(node, true, principalHolder);
            if (parentRec is not null)
            {
                uint parentLayers = parentRec.EntityLayers;
                bool parentIndoor = (parentLayers & Refii.Lighting.Engine_LightZones.IndoorMask) != 0u;
                bool childIndoor = (node.Layers & Refii.Lighting.Engine_LightZones.IndoorMask) != 0u;
                bool stripStaticDecal = (node.Layers & Refii.Fx.Engine_ModernDecals.StaticDecalReceiverLayerMask) != 0u;
                if ((parentIndoor != childIndoor || stripStaticDecal) && !Refii.Models.Engine_ClassicMaterial.Active && !Refii.Lighting.Engine_LightingFrame.CurrentInterior)
                {
                    uint cleanedLayers = node.Layers & ~Refii.Fx.Engine_ModernDecals.StaticDecalReceiverLayerMask;
                    uint updatedLayers = parentIndoor != childIndoor
                        ? (parentIndoor
                            ? ((cleanedLayers & ~(1u | Refii.Lighting.Engine_LevelLights.EntityCasterLayerMask)) |
                               Refii.Lighting.Engine_LightZones.IndoorMask | Refii.Lighting.Engine_LevelLights.IndoorEntityCasterMask)
                            : ((cleanedLayers & ~(Refii.Lighting.Engine_LightZones.IndoorMask | Refii.Lighting.Engine_LevelLights.IndoorEntityCasterMask)) |
                               1u | Refii.Lighting.Engine_LevelLights.EntityCasterLayerMask))
                        : cleanedLayers;
                    childRec.EntityLayers = updatedLayers;
                    node.Layers = updatedLayers;
                    syncProxy = true;
                }
            }
            if (syncProxy)
            {
                Refii.Entities.Engine_ShadowProxy.Sync(node);
            }

            if (childRec.Skeleton is { } childRig)
            {
                Refii.Entities.Engine_ShadowSkeletons.SetEveryFrame(childRig.Node, principalHolder);
            }
            Refii.Entities.Engine_ShadowSkeletons.SetFollowerEveryFrame(node, principalHolder);

            if (!childRec.HasFlag(EntityStateFlags.Follower))
            {
                childRec.SetFlag(EntityStateFlags.Follower, true);
                _followers.Add(childRec);
            }
            childRec.GetOrCreateFollower().StatedTransform = stated;
            Place(childRec, node, placed);
            childRec.Timeline = null;

            if (!Refii.Core.Engine_CullingAudit.FreezeFreeCamActive)
            {
                bool parentCulled = !principalHolder && !IsPrincipal(child) &&
                    parentRec is { } pRec && pRec.HasFlag(EntityStateFlags.OracleMeshCulled);
                if (parentCulled && node.Mesh is { } attachedMesh)
                {
                    Transform3D worldXform = node.IsInsideTree() ? node.GlobalTransform : placed;
                    Aabb childWb = worldXform * attachedMesh.GetAabb();
                    Vector3 childCenter = childWb.GetCenter();
                    Vector3 childHalf = childWb.Size * 0.5f;
                    int viewCount = Refii.Core.Engine_VisibilityOracle.ViewCount;
                    for (int v = 0; v < viewCount; ++v)
                    {
                        if (Refii.Core.Engine_VisibilityOracle.TryGetViewEye(v, out Vector3 camEye) &&
                            Refii.Core.Engine_VisibilityOracle.AabbSurfaceDistanceSquared(
                                camEye, childCenter, childHalf) <= 2.25f)
                        {
                            parentCulled = false;
                            break;
                        }
                    }
                }
                SetOracleCullState(childRec, node, cullMesh: parentCulled, cullShadow: parentCulled);
            }
        }

        _unfollowedRecords.Clear();
        for (int i = _followers.Count - 1; i >= 0; --i)
        {
            DynamicEntityRecord followerRec = _followers[i];
            if (followerRec.Node is not { } node || !GodotObject.IsInstanceValid(node))
            {
                followerRec.SetFlag(EntityStateFlags.Follower, false);
                followerRec.Follower = null;
                _followers.RemoveAt(i);
                continue;
            }

            if (_attachments.ParentOf(followerRec.Address) == 0u)
            {
                _unfollowedRecords.Add(followerRec);
                if (Refii.Entities.Engine_ShadowProxy.MarkFollower(node, false, false))
                {
                    Refii.Entities.Engine_ShadowProxy.Sync(node);
                }
                followerRec.SetFlag(EntityStateFlags.Follower, false);
                followerRec.Follower = null;
                _followers.RemoveAt(i);
            }
        }

        for (int i = 0; i < _unfollowedRecords.Count; ++i)
        {
            DynamicEntityRecord detachedRec = _unfollowedRecords[i];
            detachedRec.HasDrawn = false;
            detachedRec.SetFlag(EntityStateFlags.JustDetached, true);
        }
        _unfollowedRecords.Clear();
    }

    public bool TryPlaceAttachedEntity(uint child, Transform3D childStated, out Transform3D placed)
    {
        placed = childStated;
        if (child == 0u)
        {
            return false;
        }

        uint parent = _attachments.ParentOf(child);
        if (parent == 0u ||
            !_entities.TryGetValue(parent, out DynamicEntityRecord? parentRec) ||
            parentRec.Node is not { } parentNode ||
            !GodotObject.IsInstanceValid(parentNode))
        {
            return false;
        }

        return _attachments.TryPlace(
            child,
            childStated,
            StatedOf(parent, parentNode.Transform),
            parentNode.Transform,
            parentRec.Skeleton,
            PartPaths(parentNode),
            out placed,
            isFurniture: false,
            childModelPath: null);
    }

    public bool TryGetStatedAndDrawnTransform(uint address, out Transform3D stated, out Transform3D drawn)
    {
        if (address != 0u &&
            _entities.TryGetValue(address, out DynamicEntityRecord? rec) &&
            rec.Node is { } node &&
            GodotObject.IsInstanceValid(node))
        {
            drawn = rec.HasDrawn ? rec.DrawnTransform : node.Transform;
            stated = StatedOf(address, drawn);
            return true;
        }

        stated = Transform3D.Identity;
        drawn = Transform3D.Identity;
        return false;
    }

    private uint _lastHeroZoneAddress;

    private Vector3 _lastHeroZonePos = new(float.NaN, float.NaN, float.NaN);

    private uint _lastSecondViewZoneAddress;

    private Vector3 _lastSecondViewZonePos = new(float.NaN, float.NaN, float.NaN);

    /// <summary>
    /// Maps an attached effect's stated placement (<paramref name="effectStated"/>) from its
    /// target entity's stated transform (<paramref name="targetStated"/>) onto the target's live
    /// drawn transform (<paramref name="targetDrawn"/>), preserving local offsets (e.g. feet,
    /// water level, or weapon attachments).
    /// </summary>
    public static Transform3D MapAttachedTargetTransform(
        Transform3D targetStated, Transform3D targetDrawn, Transform3D effectStated)
    {
        float det = targetStated.Basis.Determinant();
        if (!float.IsFinite(det) || Mathf.Abs(det) <= 1e-6f)
        {
            return effectStated;
        }

        Transform3D mapped = targetDrawn * (targetStated.AffineInverse() * effectStated);
        return mapped.Origin.IsFinite() ? mapped : effectStated;
    }

    /// <summary>
    /// Attempts to place an effect that is attached either to an entity directly (as a
    /// <c>CECObjectAttachment</c> child via <paramref name="owner"/>) or to a target entity
    /// (<paramref name="attachedTarget"/>, such as a character or weapon). Maps the effect from
    /// the target's stated placement to its live drawn placement while preserving its local offset.
    /// </summary>
    public bool TryPlaceAttachedEffect(uint owner, uint attachedTarget, Transform3D effectStated, out Transform3D placed)
    {
        if (owner != 0u && TryPlaceAttachedEntity(owner, effectStated, out placed))
        {
            return true;
        }

        if (attachedTarget != 0u)
        {
            // Map the effect's offset relative to `attachedTarget`'s stated placement onto its
            // live drawn placement (e.g. weapon sparkles on a Weapon entity, or foot/water FX
            // offset relative to the Hero).
            if (TryGetStatedAndDrawnTransform(attachedTarget, out Transform3D targetStated, out Transform3D targetDrawn))
            {
                placed = MapAttachedTargetTransform(targetStated, targetDrawn, effectStated);
                return true;
            }
        }

        placed = effectStated;
        return false;
    }

    private readonly List<uint> _weaponChildrenScratch = new();

    /// <summary>
    /// Resolves a weapon's live drawn blade endpoints (<c>Weapon.Weapon.Hold</c> to
    /// <c>Weapon.Weapon.Top</c>) in Godot world space for host-driven double-trail FX.
    /// </summary>
    public bool TryGetWeaponTrailSpan(uint owner, uint attachedTarget, out Vector3 worldEdgeA, out Vector3 worldEdgeB)
    {
        if (attachedTarget != 0u && TryGetEntityWeaponSpan(attachedTarget, allowAabbFallback: true, out worldEdgeA, out worldEdgeB))
        {
            return true;
        }

        if (owner != 0u && TryGetEntityWeaponSpan(owner, allowAabbFallback: _attachments.ParentOf(owner) != 0u, out worldEdgeA, out worldEdgeB))
        {
            return true;
        }

        if (owner != 0u)
        {
            _attachments.ChildrenOfParent(owner, _weaponChildrenScratch);
            for (int i = 0; i < _weaponChildrenScratch.Count; i++)
            {
                uint child = _weaponChildrenScratch[i];
                if (_attachments.TryGetDummyName(child, out string dummy) &&
                    dummy.Contains("Sheath", System.StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (TryGetEntityWeaponSpan(child, allowAabbFallback: false, out worldEdgeA, out worldEdgeB))
                {
                    return true;
                }
            }
        }

        worldEdgeA = Vector3.Zero;
        worldEdgeB = Vector3.Zero;
        return false;
    }

    private bool TryResolveWeaponLocalSpan(MeshInstance3D node, out Vector3 holdLocal, out Vector3 topLocal)
    {
        foreach (string part in PartPaths(node))
        {
            if (Refii.Entities.Engine_EntityAttachments.TryResolveWeaponBladeSpan(part, out holdLocal, out topLocal))
            {
                return true;
            }
        }

        holdLocal = Vector3.Zero;
        topLocal = Vector3.Zero;
        return false;
    }

    /// <summary>
    /// Evaluates whether a guest-stated blade/spline span (<paramref name="trailEdgeA"/>,
    /// <paramref name="trailEdgeB"/>) matches a drawn melee weapon's stated Hold/Top span
    /// (<paramref name="weaponHold"/>, <paramref name="weaponTop"/>), tolerating the 15/30 Hz phase
    /// offset of fast 360-degree flourish spins while rejecting unrelated weapons and ground effects.
    /// </summary>
    public static bool IsCompatibleWeaponTrailMatch(
        Vector3 weaponHold,
        Vector3 weaponTop,
        Vector3 trailEdgeA,
        Vector3 trailEdgeB,
        out bool swapped,
        out float score)
    {
        const float MaxHiltDistSq = 1.15f * 1.15f;
        const float MaxTipDistSq = 1.85f * 1.85f;
        const float MinAlignmentDot = -0.25f;

        swapped = false;
        score = float.PositiveInfinity;

        Vector3 weaponVec = weaponTop - weaponHold;
        Vector3 trailVec = trailEdgeB - trailEdgeA;
        float weaponLen = weaponVec.Length();
        float trailLen = trailVec.Length();
        if (!float.IsFinite(weaponLen) || !float.IsFinite(trailLen) ||
            weaponLen < 0.15f || trailLen < 0.15f || trailLen > 3.5f ||
            trailLen < weaponLen * 0.65f || trailLen > weaponLen * 1.45f)
        {
            return false;
        }

        Vector3 weaponDir = weaponVec / weaponLen;
        Vector3 trailDir = trailVec / trailLen;
        float dot = weaponDir.Dot(trailDir);

        float directHiltSq = weaponHold.DistanceSquaredTo(trailEdgeA);
        float directTipSq = weaponTop.DistanceSquaredTo(trailEdgeB);
        if (directHiltSq <= MaxHiltDistSq && directTipSq <= MaxTipDistSq && dot >= MinAlignmentDot)
        {
            score = (directHiltSq * 2f) + directTipSq;
            swapped = false;
        }

        float swapHiltSq = weaponHold.DistanceSquaredTo(trailEdgeB);
        float swapTipSq = weaponTop.DistanceSquaredTo(trailEdgeA);
        if (swapHiltSq <= MaxHiltDistSq && swapTipSq <= MaxTipDistSq && -dot >= MinAlignmentDot)
        {
            float swapScore = (swapHiltSq * 2f) + swapTipSq;
            if (swapScore < score)
            {
                score = swapScore;
                swapped = true;
            }
        }

        return float.IsFinite(score);
    }

    /// <summary>
    /// Matches a guest-stated <c>Mode == 3</c> double-trail endpoint pair (<paramref name="statedWorldA"/>,
    /// <paramref name="statedWorldB"/>) against all currently drawn non-sheath melee weapons so unowned
    /// sword trails still lock to Godot's 60/120 FPS animated weapon pose. Returns false for non-weapon
    /// trails such as spell circles.
    /// </summary>
    public bool TryMatchDrawnWeaponTrailSpan(
        Vector3 statedWorldA,
        Vector3 statedWorldB,
        out uint matchedEntity,
        out bool swapped,
        out Vector3 drawnWorldA,
        out Vector3 drawnWorldB)
    {
        matchedEntity = 0u;
        swapped = false;
        drawnWorldA = Vector3.Zero;
        drawnWorldB = Vector3.Zero;
        float bestErr = float.PositiveInfinity;

        foreach (uint child in _attachments.Children)
        {
            if (_attachments.TryGetDummyName(child, out string dummy) &&
                dummy.Contains("Sheath", System.StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!_entities.TryGetValue(child, out DynamicEntityRecord? childRec) ||
                childRec.Node is not { } node ||
                !GodotObject.IsInstanceValid(node) ||
                !TryGetStatedAndDrawnTransform(child, out Transform3D stated, out Transform3D drawn) ||
                !TryResolveWeaponLocalSpan(node, out Vector3 holdLocal, out Vector3 topLocal))
            {
                continue;
            }

            Vector3 statedHold = stated * holdLocal;
            Vector3 statedTop = stated * topLocal;
            if (!IsCompatibleWeaponTrailMatch(
                    statedHold, statedTop, statedWorldA, statedWorldB, out bool candidateSwapped, out float err) ||
                err >= bestErr)
            {
                continue;
            }

            Vector3 dHold = drawn * holdLocal;
            Vector3 dTop = drawn * topLocal;
            if (!dHold.IsFinite() || !dTop.IsFinite())
            {
                continue;
            }

            bestErr = err;
            matchedEntity = child;
            swapped = candidateSwapped;
            drawnWorldA = candidateSwapped ? dTop : dHold;
            drawnWorldB = candidateSwapped ? dHold : dTop;
        }

        return matchedEntity != 0u;
    }

    /// <summary>
    /// Matches an unowned 2..3 point Type 5 weapon spline override (<c>FX_64D9750B</c> when the guest
    /// reports <c>attached == 0</c>) against the best drawn non-sheath melee weapon and latches its
    /// local-space control points.
    /// </summary>
    public bool TryMatchWeaponEntityForSpline(
        System.ReadOnlySpan<Vector3> statedWorldSpline,
        out uint weaponEntity,
        out Vector3[] localPts)
    {
        weaponEntity = 0u;
        localPts = System.Array.Empty<Vector3>();
        if (statedWorldSpline.Length is < 2 or > 3)
        {
            return false;
        }

        Vector3 first = statedWorldSpline[0];
        Vector3 last = statedWorldSpline[statedWorldSpline.Length - 1];
        float bestErr = float.PositiveInfinity;

        foreach (uint child in _attachments.Children)
        {
            if (_attachments.TryGetDummyName(child, out string dummy) &&
                dummy.Contains("Sheath", System.StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!_entities.TryGetValue(child, out DynamicEntityRecord? childRec) ||
                childRec.Node is not { } node ||
                !GodotObject.IsInstanceValid(node) ||
                !TryGetStatedAndDrawnTransform(child, out Transform3D stated, out _) ||
                !TryResolveWeaponLocalSpan(node, out Vector3 holdLocal, out Vector3 topLocal))
            {
                continue;
            }

            if (!IsCompatibleWeaponTrailMatch(
                    stated * holdLocal, stated * topLocal, first, last, out _, out float err) ||
                err >= bestErr ||
                !GameFx.TryLatchLocalSpline(stated, statedWorldSpline, out Vector3[] candidateLocal))
            {
                continue;
            }

            bestErr = err;
            weaponEntity = child;
            localPts = candidateLocal;
        }

        return weaponEntity != 0u;
    }

    /// <summary>
    /// Reads the live drawn blade endpoints for a previously matched non-sheath weapon entity on
    /// intermediate display frames without rescanning all attachments.
    /// </summary>
    public bool TryGetDrawnWeaponTrailSpanForEntity(
        uint weaponEntity,
        bool swapped,
        out Vector3 drawnWorldA,
        out Vector3 drawnWorldB)
    {
        drawnWorldA = Vector3.Zero;
        drawnWorldB = Vector3.Zero;
        if (weaponEntity == 0u ||
            (_attachments.TryGetDummyName(weaponEntity, out string dummy) &&
             dummy.Contains("Sheath", System.StringComparison.OrdinalIgnoreCase)) ||
            !_entities.TryGetValue(weaponEntity, out DynamicEntityRecord? weaponRec) ||
            weaponRec.Node is not { } node ||
            !GodotObject.IsInstanceValid(node) ||
            !TryGetStatedAndDrawnTransform(weaponEntity, out _, out Transform3D drawn) ||
            !TryResolveWeaponLocalSpan(node, out Vector3 holdLocal, out Vector3 topLocal))
        {
            return false;
        }

        Vector3 dHold = drawn * holdLocal;
        Vector3 dTop = drawn * topLocal;
        if (!dHold.IsFinite() || !dTop.IsFinite())
        {
            return false;
        }

        drawnWorldA = swapped ? dTop : dHold;
        drawnWorldB = swapped ? dHold : dTop;
        return true;
    }

    private bool TryGetEntityWeaponSpan(uint entityAddress, bool allowAabbFallback, out Vector3 worldEdgeA, out Vector3 worldEdgeB)
    {
        worldEdgeA = Vector3.Zero;
        worldEdgeB = Vector3.Zero;
        if (entityAddress == 0u ||
            !_entities.TryGetValue(entityAddress, out DynamicEntityRecord? entityRec) ||
            entityRec.Node is not { } node ||
            !GodotObject.IsInstanceValid(node) ||
            !TryGetStatedAndDrawnTransform(entityAddress, out _, out Transform3D drawn))
        {
            return false;
        }

        if (TryResolveWeaponLocalSpan(node, out Vector3 holdLocal, out Vector3 topLocal))
        {
            worldEdgeA = drawn * holdLocal;
            worldEdgeB = drawn * topLocal;
            return worldEdgeA.IsFinite() && worldEdgeB.IsFinite();
        }

        if (allowAabbFallback && node.Mesh is { } mesh)
        {
            Aabb aabb = mesh.GetAabb();
            Vector3 size = aabb.Size;
            int axis = size.X >= size.Y && size.X >= size.Z ? 0 : (size.Y >= size.Z ? 1 : 2);
            float extent = size[axis];
            if (extent is >= 0.25f and <= 3.0f)
            {
                Vector3 center = aabb.Position + (size * 0.5f);
                Vector3 localA = center;
                Vector3 localB = center;
                localA[axis] = aabb.Position[axis];
                localB[axis] = aabb.Position[axis] + extent;
                worldEdgeA = drawn * localA;
                worldEdgeB = drawn * localB;
                return worldEdgeA.IsFinite() && worldEdgeB.IsFinite();
            }
        }

        return false;
    }

    /// <summary>
    /// A child's model path and furniture verdict, as <see cref="ChildModelPathOf"/> and
    /// <see cref="IsFurnitureEntity"/> answer them, kept while the node, the mesh it shows and the
    /// model index are the ones they were read from.
    /// </summary>
    /// <remarks>
    /// Both answers are made of the node's entity metadata (written once, at creation), the model
    /// index and the mesh, and <see cref="PlaceAttached"/> asked them on every drawn frame for
    /// every attached child: four metadata crossings and two index lookups a child a frame, to
    /// read the same two values. The shown mesh is read to validate (one crossing); a different
    /// mesh, node or index version asks again.
    /// </remarks>
    private (string? Model, bool Furniture) ChildFactsOf(DynamicEntityRecord rec, MeshInstance3D node)
    {
        Mesh? shown = node.Mesh;
        int version = Refii.Level.Engine_PropModelIndex.Version;
        DynamicEntityRecord.FollowerData follower = rec.GetOrCreateFollower();
        if (follower.FactsResolved &&
            ReferenceEquals(follower.FactsNode, node) && ReferenceEquals(follower.FactsShown, shown) &&
            follower.FactsIndexVersion == version)
        {
            return (follower.ChildModel, follower.IsFurniture);
        }

        string? model = ChildModelPathOf(node);
        bool furniture = IsFurnitureEntity(node);
        follower.FactsNode = node;
        follower.FactsShown = shown;
        follower.FactsIndexVersion = version;
        follower.ChildModel = model;
        follower.IsFurniture = furniture;
        follower.FactsResolved = true;
        return (model, furniture);
    }

    /// <summary>The child on its parent's bone; the parent's transform read once (a crossing).</summary>
    private bool PlaceOnParent(uint child, Transform3D stated, uint parent, MeshInstance3D parentNode,
        Refii.Entities.Engine_EntitySkeleton rig, bool isFurniture, string? childModel, out Transform3D placed)
    {
        Transform3D parentPlacement = parentNode.Transform;
        return _attachments.TryPlace(child, stated, StatedOf(parent, parentPlacement),
            parentPlacement, rig, PartPaths(parentNode), out placed, isFurniture, childModel);
    }

    /// <summary>
    /// The newest placement the guest STATED for an entity, as opposed to the blended one it is
    /// being drawn at. Falls back to the drawn transform for an entity with no history yet.
    /// </summary>
    private Transform3D StatedOf(uint address, Transform3D drawn)
    {
        if (_entities.TryGetValue(address, out DynamicEntityRecord? rec))
        {
            if (rec.Follower is { } follower) return follower.StatedTransform;
            if (rec.Timeline is { } body) return body.Newest;
        }
        return drawn;
    }

    /// <summary><see cref="PartPaths"/> per mesh, computed once.</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Mesh, string[]> _partPathsByMesh = new();

    /// <summary>Cached single-element path arrays keyed by <see cref="MetaEntityModel"/> hash when a mesh carries neither <c>part_paths</c> nor <c>ResourcePath</c>.</summary>
    private static readonly System.Collections.Generic.Dictionary<uint, string[]> _partPathsByModelHash = new();

    /// <summary>
    /// The model paths behind a node's mesh — every part of a composite, or the one model. The
    /// dummy an attachment names is a record in one of their `.mdl.gmd` sidecars.
    /// </summary>
    private static string[] PartPaths(MeshInstance3D node)
    {
        if (Refii.Entities.Engine_BodyVariants.SourceMesh(node) is { } mesh)
        {
            if (!_partPathsByMesh.TryGetValue(mesh, out string[]? known))
            {
                known = PartPathsOf(mesh);
                _partPathsByMesh.AddOrUpdate(mesh, known);
            }

            if (known.Length != 0)
            {
                return known;
            }
        }

        if (node.HasMeta(MetaEntityModel))
        {
            uint modelHash = (uint)node.GetMeta(MetaEntityModel).AsInt64();
            if (modelHash != 0u)
            {
                lock (_partPathsByModelHash)
                {
                    if (_partPathsByModelHash.TryGetValue(modelHash, out string[]? byHash))
                    {
                        return byHash;
                    }
                }

                string? resolved = Refii.Level.Engine_PropModelIndex.Resolve(modelHash, System.Array.Empty<string>());
                string[] byModel = !string.IsNullOrEmpty(resolved) ? new[] { resolved } : System.Array.Empty<string>();
                if (byModel.Length != 0)
                {
                    lock (_partPathsByModelHash)
                    {
                        _partPathsByModelHash[modelHash] = byModel;
                    }
                }
                return byModel;
            }
        }

        return System.Array.Empty<string>();
    }

    private static string[] PartPathsOf(Mesh mesh) =>
        Refii.Models.Engine_MdlComposite.ModelPathsOf(mesh);

    private static string? ChildModelPathOf(MeshInstance3D node)
    {
        if (node.HasMeta(MetaEntityModel))
        {
            uint modelHash = (uint)node.GetMeta(MetaEntityModel).AsInt64();
            string? path = Refii.Level.Engine_PropModelIndex.Resolve(modelHash, System.Array.Empty<string>());
            if (!string.IsNullOrEmpty(path))
            {
                return path;
            }
        }

        string[] parts = PartPaths(node);
        if (parts.Length > 0 && !string.IsNullOrEmpty(parts[0]))
        {
            return parts[0];
        }

        if (node.Mesh is not null)
        {
            if (!string.IsNullOrEmpty(node.Mesh.ResourcePath))
            {
                return node.Mesh.ResourcePath;
            }
            if (!string.IsNullOrEmpty(node.Mesh.ResourceName))
            {
                return node.Mesh.ResourceName;
            }
        }

        return null;
    }

    private static bool IsFurnitureEntity(MeshInstance3D node)
    {
        if (node.HasMeta(MetaEntityRecord))
        {
            uint recordHash = (uint)node.GetMeta(MetaEntityRecord).AsInt64();
            if (recordHash == Refii.Equipment.Engine_RecordNameCatalog.FurnitureBaseHash)
            {
                return true;
            }
        }

        string? path = ChildModelPathOf(node);
        return path is not null && IsFurnitureModelPath(path);
    }

    public static bool IsFurnitureModelPath(string path) =>
        Refii.Entities.Engine_EntityAttachments.IsFurnitureModelPath(path);

    /// <summary>
    /// A composite's displacement-only parts (GDB DisplacementMeshes, piggybacked on
    /// <see cref="HostBridge.GetEntityMorphParts"/>): the guest draws them only into the
    /// displacement target (flag 0x800, `sub_8220DE88`), so their surfaces leave the body
    /// (<see cref="Refii.Entities.Engine_HiddenClusters.SetDisplacedSurfaces"/>) and draw on the same
    /// skeleton into the displacement layer with their own diffuse: under classic a child on the
    /// classic layer, under modern an instance in the modern layer's world.
    /// </summary>
    private void AttachDisplacementParts(DynamicEntityRecord rec, MeshInstance3D node, Mesh mesh)
    {
        bool classic = Refii.Models.Engine_ClassicMaterial.Active;
        if (classic)
        {
            if (node.GetNodeOrNull<Node>("DisplacementParts") is { } staleChild)
            {
                node.RemoveChild(staleChild);
                staleChild.QueueFree();
            }
        }
        else
        {
            Refii.Fx.Engine_DisplacementMeshes.DetachParts(node);
        }
        Refii.Entities.Engine_HiddenClusters.SetDisplacedSurfaces(node, System.UInt128.Zero);

        if (mesh is not ArrayMesh source ||
            node.Skin is null || node.GetNodeOrNull(node.Skeleton) is not Node skeleton ||
            !source.HasMeta(Refii.Models.Engine_MdlComposite.SurfacePartsMetaName) ||
            !source.HasMeta(Refii.Models.Engine_MdlComposite.PartHashesMetaName))
        {
            return;
        }
        ulong displacedMask = rec.Composite?.DisplacedMask ?? 0ul;
        uint[]? compositeParts = rec.Composite?.Parts;
        if (displacedMask == 0ul || compositeParts is null || compositeParts.Length == 0)
        {
            return;
        }
        int[] surfaceParts = source.GetMeta(Refii.Models.Engine_MdlComposite.SurfacePartsMetaName).AsInt32Array();
        uint[] partHashes = System.Array.ConvertAll(
            source.GetMeta(Refii.Models.Engine_MdlComposite.PartHashesMetaName).AsInt64Array(), v => unchecked((uint)v));
        var subset = new ArrayMesh();
        System.UInt128 mask = System.UInt128.Zero;
        for (int s = 0; s < source.GetSurfaceCount() && s < 128 && s < surfaceParts.Length; s++)
        {
            int part = surfaceParts[s];
            if (part < 0 || part >= partHashes.Length ||
                !IsDisplacedPartHash(compositeParts, displacedMask, partHashes[part]))
            {
                continue;
            }
            mask |= System.UInt128.One << s;
            Godot.Collections.Array arrays = Refii.Models.Engine_MdlSurfaceArrays.Of(source, s);
            if (!classic)
            {
                // The modern layer's stage scales by the vertex colour; a body's is its bake, not an offset.
                arrays[(int)Mesh.ArrayType.Color] = default;
            }
            int added = Refii.Models.Engine_MdlSurfaceArrays.Add(subset, Mesh.PrimitiveType.Triangles, arrays, null);
            subset.SurfaceSetMaterial(added, classic
                ? Refii.Models.Engine_ClassicDisplacement.MeshMaterial(source.SurfaceGetMaterial(s))
                : Refii.Fx.Engine_DisplacementMeshes.PartMaterial(source.SurfaceGetMaterial(s)));
        }
        if (mask == System.UInt128.Zero)
        {
            return;
        }
        if (!classic)
        {
            Refii.Fx.Engine_DisplacementMeshes.AdoptParts(node, subset);
            Refii.Entities.Engine_HiddenClusters.SetDisplacedSurfaces(node, mask);
            return;
        }
        var child = new MeshInstance3D
        {
            Name = "DisplacementParts",
            Mesh = subset,
            Skin = node.Skin,
            Layers = Refii.Models.Engine_ClassicDisplacement.Layer,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        node.AddChild(child);
        child.Skeleton = child.GetPathTo(skeleton);
        Refii.Models.Engine_ClassicDisplacement.Track(child);
        Refii.Entities.Engine_HiddenClusters.SetDisplacedSurfaces(node, mask);
    }

    private static bool IsDisplacedPartHash(uint[] parts, ulong displacedMask, uint hash)
    {
        ulong bits = displacedMask;
        while (bits != 0ul)
        {
            int bit = System.Numerics.BitOperations.TrailingZeroCount(bits);
            bits &= bits - 1ul;
            if ((uint)bit < (uint)parts.Length && parts[bit] == hash)
            {
                return true;
            }
        }
        return false;
    }

    private void SetSkeleton(DynamicEntityRecord rec, Refii.Entities.Engine_EntitySkeleton? skeleton)
    {
        rec.Skeleton = skeleton;
        if (skeleton is not null)
        {
            rec.SetFlag(EntityStateFlags.Rigged, true);
            DynamicEntityRecord.HotAdd(_rigged, rec, ref rec.RiggedIndex);
        }
        else
        {
            rec.SetFlag(EntityStateFlags.Rigged, false);
            DynamicEntityRecord.RemoveRigged(_rigged, rec);
        }
    }

    private void SetAwaitingRig(DynamicEntityRecord rec, bool awaiting)
    {
        if (awaiting)
        {
            if (!rec.HasFlag(EntityStateFlags.AwaitingRig))
            {
                rec.SetFlag(EntityStateFlags.AwaitingRig, true);
                rec.AwaitingRigAttempts = 0;
                _awaitingRigList.Add(rec);
            }
        }
        else if (rec.HasFlag(EntityStateFlags.AwaitingRig))
        {
            rec.SetFlag(EntityStateFlags.AwaitingRig, false);
            rec.AwaitingRigAttempts = 0;
            _awaitingRigList.Remove(rec);
        }
    }

    private void SetDisarticulated(DynamicEntityRecord rec, Refii.Physics.Engine_DisarticulatedRig shatter)
    {
        rec.Disarticulated = shatter;
        rec.SetFlag(EntityStateFlags.Disarticulated, true);
        DynamicEntityRecord.HotAdd(_disarticulatedList, rec, ref rec.DisarticulatedIndex);
    }

    private void ReleaseDisarticulated(DynamicEntityRecord rec)
    {
        rec.Disarticulated = null;
        rec.SetFlag(EntityStateFlags.Disarticulated, false);
        DynamicEntityRecord.RemoveDisarticulated(_disarticulatedList, rec);
        if (rec.Skeleton is { } skel)
        {
            skel.IsDisarticulated = false;
        }
    }

    private bool TryRig(DynamicEntityRecord rec, MeshInstance3D node, Mesh mesh, bool syncProxy = true)
    {
        if (Refii.Entities.Engine_EntitySkeleton.TryBuild(
                rec.Address, Refii.Models.Engine_MdlRig.TryFrom(mesh)) is not { } skeleton)
        {
            return false;
        }

        skeleton.IsRigidPieceMesh = Refii.Models.Engine_MdlDisarticulation.GetProfile(mesh).IsRigidPieceMesh;
        node.AddChild(skeleton.Node);

        node.Skeleton = node.GetPathTo(skeleton.Node);
        node.Skin = skeleton.Skin;
        Refii.Entities.Engine_CharacterLevers.Rigged(node);
        SetSkeleton(rec, skeleton);

        if (syncProxy)
        {
            Refii.Entities.Engine_ShadowProxy.Sync(node);
            Refii.Entities.Engine_EntityHighlight.Sync(node);
        }

        if (_alignReports < RigReportLimit)
        {
            ++_alignReports;
            GD.Print($"[rig] '{(mesh as ArrayMesh)?.ResourceName}' " +
                $"model={skeleton.BoneCount} guest={skeleton.GuestBoneCount} " +
                $"mapped={skeleton.Mapped} " +
                $"({skeleton.BoneCount - skeleton.Mapped} model bones unposed, " +
                $"{skeleton.GuestOnly} guest bones unused)" +
                (skeleton.Mapped == 0
                    ? " — no name matches the guest skeleton; the guest's own map leaves it at rest too"
                    : ""));
        }

        _dirtyPlaceHides = true;
        return true;
    }

    private void RetryRigs()
    {
        if (_awaitingRigList.Count == 0 || _ticks % RigRetryTicks != 0)
        {
            return;
        }

        for (int i = _awaitingRigList.Count - 1; i >= 0; --i)
        {
            DynamicEntityRecord rec = _awaitingRigList[i];
            if (rec.Node is not { } node || !GodotObject.IsInstanceValid(node) ||
                Refii.Entities.Engine_BodyVariants.SourceMesh(node) is not { } mesh)
            {
                rec.SetFlag(EntityStateFlags.AwaitingRig, false);
                rec.SetFlag(EntityStateFlags.Unrigged, false);
                rec.AwaitingRigAttempts = 0;
                _awaitingRigList.RemoveAt(i);
                continue;
            }

            if (TryRig(rec, node, mesh))
            {
                node.VisibilityRangeEnd = 0f;
                Refii.Level.Engine_PropDrawRange.Apply(node);
                Refii.Lighting.Engine_ShadowReach.Release(node);
                ReleaseNonSkeletonVisibilitySlot(rec, node);
                Refii.Physics.Engine_ClothBody.Of(node)?.RefreshSkeleton(node);

                Refii.Entities.Engine_ShadowProxy.Sync(node);
                Refii.Entities.Engine_EntityHighlight.Sync(node);
                TryStartPendingCrumble(rec, node, mesh, GlobalTransform, rec.LastModelHash, rec.UidOnNode);
                rec.SetFlag(EntityStateFlags.AwaitingRig, false);
                rec.SetFlag(EntityStateFlags.Unrigged, false);
                rec.AwaitingRigAttempts = 0;
                _awaitingRigList.RemoveAt(i);
                continue;
            }

            if (++rec.AwaitingRigAttempts >= MaxRigRetries)
            {
                rec.SetFlag(EntityStateFlags.AwaitingRig, false);
                rec.AwaitingRigAttempts = 0;
                _awaitingRigList.RemoveAt(i);
            }
        }
    }

    private void ReleaseNonSkeletonVisibilitySlot(DynamicEntityRecord rec, MeshInstance3D? node)
    {
        if (rec.NonSkeletonVisIndex < 0)
        {
            return;
        }

        DynamicEntityRecord.RemoveNonSkeletonVis(_nonSkeletonVisList, rec);
        rec.SetFlag(EntityStateFlags.NonSkeletonVis, false);

        if (rec.OracleSlot >= 0)
        {
            Refii.Core.Engine_VisibilityOracle.Unregister(rec.OracleSlot);
            rec.OracleSlot = -1;
        }

        if (node is not null && GodotObject.IsInstanceValid(node))
        {
            SetOracleCullState(rec, node, cullMesh: false, cullShadow: false);
        }
        else
        {
            if (rec.HasFlag(EntityStateFlags.OracleMeshCulled))
            {
                rec.SetFlag(EntityStateFlags.OracleMeshCulled, false);
                if (OracleMeshCulledCount > 0) --OracleMeshCulledCount;
            }
            if (rec.HasFlag(EntityStateFlags.OracleShadowCulled))
            {
                rec.SetFlag(EntityStateFlags.OracleShadowCulled, false);
                if (OracleShadowCulledCount > 0) --OracleShadowCulledCount;
            }
        }
    }

    private const int MaxRigRetries = 12;

    private bool StateDrawRange(DynamicEntityRecord rec, GeometryInstance3D node)
    {
        if (IsPrincipal(rec.Address) || rec.DrawRange is not { } stated)
        {
            return false;
        }

        Refii.Level.Engine_PropDrawRange.StampEntity(node, stated);
        if (Refii.Models.Engine_ClassicMaterial.Active)
        {
            Refii.Models.Engine_ClassicCasters.Mark(node, CastingOf(rec, node),
                Refii.Level.Engine_PropDrawRange.Reach(stated));
            Refii.Models.Engine_ClassicCasters.Register(node, dynamic: true);
        }
        return true;
    }

    private static byte CastingOf(DynamicEntityRecord rec, GeometryInstance3D node)
    {
        if (rec.CasterFlags == 0xFFFFFFFFu)
        {
            return Refii.Models.Engine_ClassicShadows.CastsDefault;
        }
        byte casting = Refii.Models.Engine_ClassicShadows.CastingOf(rec.CasterFlags);
        if (node is MeshInstance3D { Skin: not null })
        {
            casting &= unchecked((byte)~Refii.Models.Engine_ClassicShadows.CastsTwoSided);
        }
        return casting;
    }

    private const float ReachSlackMetres = 3f;

    /// <summary>How far from the eye this entity is drawn at all; infinity when it states no range.</summary>
    private float DrawnReach(uint address) =>
        _entities.TryGetValue(address, out DynamicEntityRecord? rec) && rec.DrawRange is { } stated
            ? Refii.Level.Engine_PropDrawRange.Reach(stated)
            : float.PositiveInfinity;

    /// <summary>Four ticks (~0.13 s) between rig retries so late-rigged combat creatures bind promptly.</summary>
    private const int RigRetryTicks = 4;

    /// <summary>
    /// How long the live entity count must hold steady before anything is reported.
    ///
    /// Two seconds at 60fps. The world streams in for far longer than that overall, but the
    /// entity list is what these reports describe, and it stops changing well before the last
    /// texture lands.
    /// </summary>
    private const int SettleTicks = 120;

    /// <summary>Ticks after which the pass counts as settled whether or not the count held still.</summary>
    private const int SettleFallbackTicks = 600;

    private int _lastCount = -1;

    private int _settledFor;

    /// <summary>The entity list has filled at least once. Never cleared — see the reconcile.</summary>
    private bool _everSettled;

    /// <summary>Whether the twins have been reconciled at least once for this region.</summary>
    private bool _reconciledOnce;

    /// <summary>Whether at least one entity walk executed after the guest's world became active.</summary>
    private bool _walkedWhileWorldActive;
    private bool _dirtyPlaceHides = true;

    public bool ReadyForRelease =>
        _ticks > 1 &&
        HasDrainedInitialDeltas &&
        (!HostBridge.IsInGame || _walkedWhileWorldActive) &&
        _awaitingBuild == 0 &&
        _awaitingCreate == 0 &&
        Refii.Entities.Engine_StaticWorldRegistry.HasDrainedInitialEvents;

    /// <summary>
    /// True once the entity feed has captured at least two guest frames after the guest's own
    /// loading screen came down (so all initial skeletons have been posed at least once).
    /// </summary>
    public bool HasInitialWalk => _postLoadScreenWalks >= 2 && _entities.Count > 0;

    /// <summary>The hero as the feed has it, for the release line: does it have a node, and is it shown.</summary>
    public string DescribeHero()
    {
        uint hero = HostBridge.HeroEntityAddress();
        if (hero == 0u)
        {
            return "hero: the guest names none";
        }

        return _entities.TryGetValue(hero, out DynamicEntityRecord? rec) &&
            rec.Node is { } node && GodotObject.IsInstanceValid(node)
            ? $"hero {hero:X8}: node built, {(node.IsVisibleInTree() ? "visible" : "HIDDEN")}"
            : $"hero {hero:X8}: NO NODE yet";
    }

    /// <summary>What <see cref="ReadyForRelease"/> is still waiting on, for the hold's log line.</summary>
    public string ReleaseWait =>
        _ticks <= 1 ? "the first entity pass"
        : !HasDrainedInitialDeltas ? "the initial entity delta stream"
        : (HostBridge.IsInGame && !_walkedWhileWorldActive) ? "guest world activation walk"
        : _awaitingBuild != 0 ? $"{_awaitingBuild} entity mesh build(s) ({_awaitingStub} stub(s) not counted)"
        : _awaitingCreate != 0 ? $"{_awaitingCreate} entity node(s) not yet created"
        : !Refii.Entities.Engine_StaticWorldRegistry.HasDrainedInitialEvents ? "the initial static-world delta drain"
        : "nothing";

    /// <summary>Half a second at 60fps between reconciles.</summary>
    private const int ReconcileTicks = 30;

    /// <summary>
    /// A per-entity cadence: true on one walk in <paramref name="period"/>, at a phase fixed by the
    /// address. Every entity still reconciles once a period, but not all on the SAME walk, so the
    /// part reads, relights and full passes are spread across the period.
    /// </summary>
    private bool Due(uint address, int period) =>
        (_watched.Count != 0 && _watched.Contains(address)) ||
        (uint)(_ticks + (int)((address * 2654435761u) >> 20)) % (uint)period == 0u;

    /// <summary>Entities re-read on every walk, whatever their cadence — see <see cref="Watch"/>.</summary>
    private readonly HashSet<uint> _watched = new();

    /// <summary>
    /// Re-reads these entities — their part lists, garments and dyes — on every walk instead of
    /// on the reconcile cadence, for a consumer that shows them close up and changes them on a
    /// press: the co-op screen's two figures, redressed the moment a player picks their own hero
    /// or a henchman. An empty set returns every entity to its cadence.
    /// </summary>
    public void Watch(uint first, uint second)
    {
        _watched.Clear();
        if (first != 0u)
        {
            _watched.Add(first);
        }

        if (second != 0u)
        {
            _watched.Add(second);
        }
    }

    /// <summary>The model and place of every entity we drew this pass — see Engine_StaticWorldRegistry.HideAtPlaces.</summary>
    private readonly List<(string ModelKey, Vector3 Origin)> _drawnPlaces = new();

    /// <summary>
    /// THE PLACE OF EVERY DRAWN ENTITY, read from the node AFTER attachment placement: a door is a
    /// child attached to its building, and its stated position describes the parent-relative
    /// body nobody draws; the node's world origin is where the mesh is. Read when the reconcile
    /// (or a readout) asks, not on every walk: it is a node read per drawn entity.
    /// </summary>
    private void FillDrawnPlaces()
    {
        _drawnPlaces.Clear();
        foreach ((uint address, string modelKey) in _drawnKeys)
        {
            if (_entities.TryGetValue(address, out DynamicEntityRecord? rec) &&
                rec.Node is { } placed && IsInstanceValid(placed) && placed.IsInsideTree())
            {
                _drawnPlaces.Add((modelKey, placed.GlobalTransform.Origin));
            }
        }
    }
    private readonly List<(uint Address, string ModelKey)> _drawnKeys = new();

    public Dictionary<string, object?> DescribeTwins(string needle, bool apply = false)
    {
        string want = needle.ToLowerInvariant();
        int applied = -1;
        if (apply)
        {
            FillDrawnPlaces();
            applied = Refii.Entities.Engine_StaticWorldRegistry.HideAtPlaces(_drawnPlaces);
        }
        var live = new List<Dictionary<string, object?>>();
        foreach (DynamicEntityRecord rec in _entities.Values)
        {
            if (rec.Node is not { } node || !GodotObject.IsInstanceValid(node))
            {
                continue;
            }
            string? key = rec.ModelHash == 0u ? null : ModelKeyFor(rec.ModelHash);
            if (key is null || !key.Contains(want, System.StringComparison.Ordinal))
            {
                continue;
            }

            Vector3 at = node.GlobalTransform.Origin;
            live.Add(new Dictionary<string, object?>
            {
                ["address"] = $"{rec.Address:X8}",
                ["model"] = key,
                ["modelHash"] = $"{rec.ModelHash:X8}",
                ["record"] = $"{rec.RecordHash:X8}",
                ["at"] = $"{at.X:F2},{at.Y:F2},{at.Z:F2}",
                ["visible"] = node.Visible,
                ["rigged"] = rec.Skeleton is not null,
                ["adopted"] = false,
                ["seen"] = true,
            });
        }

        int drawnKeys = 0;
        FillDrawnPlaces();
        foreach ((string key, Vector3 _) in _drawnPlaces)
        {
            if (key.Contains(want, System.StringComparison.Ordinal))
            {
                ++drawnKeys;
            }
        }

        return new Dictionary<string, object?>
        {
            ["live"] = live,
            ["drawnPlaces"] = drawnKeys,
            ["drawnTotal"] = _drawnPlaces.Count,
            ["applied"] = applied,
            ["ticks"] = _ticks,
            ["everSettled"] = _everSettled,
            ["twins"] = Refii.Entities.Engine_StaticWorldRegistry.DescribeByModel(want, _drawnPlaces),
        };
    }

    public Dictionary<string, object?> DescribeDoubles(float radius)
    {
        var pairs = new List<Dictionary<string, object?>>();
        var unresolved = new List<Dictionary<string, object?>>();

        var grid = new Dictionary<(int, int, int), List<int>>();
        List<(string Model, Vector3 At, uint Record, bool Adopted, string Node)> drawn =
            Refii.Entities.Engine_StaticWorldRegistry.DrawnStaticNodes();
        for (int i = 0; i < drawn.Count; i++)
        {
            (int, int, int) cell = Cell(drawn[i].At);
            if (!grid.TryGetValue(cell, out List<int>? list))
            {
                list = new List<int>();
                grid[cell] = list;
            }

            list.Add(i);
        }

        float limit = radius * radius;
        int drawnEntityCount = 0;
        var ownNodes = new List<Dictionary<string, object?>>();
        foreach (DynamicEntityRecord rec in _entities.Values)
        {
            if (rec.Node is not { } node || !GodotObject.IsInstanceValid(node))
            {
                continue;
            }
            ++drawnEntityCount;
            if (!node.Visible)
            {
                continue;
            }

            string? key = rec.ModelHash == 0u ? null : ModelKeyFor(rec.ModelHash);
            if (node.IsInsideTree())
            {
                Vector3 at = node.GlobalTransform.Origin;
                if (key is null)
                {
                    unresolved.Add(new Dictionary<string, object?>
                    {
                        ["address"] = $"{rec.Address:X8}",
                        ["modelHash"] = $"{rec.ModelHash:X8}",
                        ["record"] = $"{rec.RecordHash:X8}",
                        ["at"] = $"{at.X:F2},{at.Y:F2},{at.Z:F2}",
                    });
                }

                (int cx, int cy, int cz) = Cell(at);
                for (int dx = -1; dx <= 1; dx++)
                {
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        for (int dz = -1; dz <= 1; dz++)
                        {
                            if (!grid.TryGetValue((cx + dx, cy + dy, cz + dz), out List<int>? list))
                            {
                                continue;
                            }

                            foreach (int i in list)
                            {
                                float d2 = drawn[i].At.DistanceSquaredTo(at);
                                if (d2 > limit)
                                {
                                    continue;
                                }

                                pairs.Add(new Dictionary<string, object?>
                                {
                                    ["address"] = $"{rec.Address:X8}",
                                    ["entityModel"] = key,
                                    ["entityRecord"] = $"{rec.RecordHash:X8}",
                                    ["rigged"] = rec.Skeleton is not null,
                                    ["adopted"] = false,
                                    ["twinModel"] = drawn[i].Model,
                                    ["twinNode"] = drawn[i].Node,
                                    ["twinRecord"] = drawn[i].Record == 0u ? null : $"{drawn[i].Record:X8}",
                                    ["twinAdopted"] = drawn[i].Adopted,
                                    ["distance"] = $"{Mathf.Sqrt(d2):F3}",
                                    ["at"] = $"{at.X:F2},{at.Y:F2},{at.Z:F2}",
                                });
                            }
                        }
                    }
                }
            }

            if (rec.RecordHash != 0u && Refii.Entities.Engine_StaticWorldRegistry.HasRecord(rec.RecordHash))
            {
                Vector3 at = node.GlobalTransform.Origin;
                ownNodes.Add(new Dictionary<string, object?>
                {
                    ["address"] = $"{rec.Address:X8}",
                    ["record"] = $"{rec.RecordHash:X8}",
                    ["entityModel"] = key,
                    ["twinModels"] = Refii.Entities.Engine_StaticWorldRegistry.ModelsOfRecord(rec.RecordHash),
                    ["rigged"] = rec.Skeleton is not null,
                    ["at"] = $"{at.X:F2},{at.Y:F2},{at.Z:F2}",
                });
            }
        }

        return new Dictionary<string, object?>
        {
            ["ticks"] = _ticks,
            ["drawnEntities"] = drawnEntityCount,
            ["drawnTwins"] = drawn.Count,
            ["pairs"] = pairs,
            ["unresolvedModel"] = unresolved,
            ["ownNodesWithRecordTwin"] = ownNodes,
        };
    }

    private static (int, int, int) Cell(Vector3 at) =>
        (Mathf.FloorToInt(at.X), Mathf.FloorToInt(at.Y), Mathf.FloorToInt(at.Z));

    private readonly Dictionary<uint, string?> _modelKeys = new();

    private string? ModelKeyFor(uint modelHash)
    {
        if (_modelKeys.TryGetValue(modelHash, out string? cached))
        {
            return cached;
        }

        string? path = Refii.Level.Engine_PropModelIndex.Resolve(modelHash, System.Array.Empty<string>());
        string? key = path is null ? null : Refii.Entities.Engine_StaticWorldRegistry.ModelKey(path);
        _modelKeys[modelHash] = key;
        return key;
    }

    /// <summary>
    /// Checks that the MESH's bone indices and the GUEST's skeleton are the same numbering.
    ///
    /// They may well not be, and that is the leading explanation for characters rendering as
    /// a collapsed fan of triangles. The guest does not hand vertex bone indices straight to
    /// the skeleton: `sub_8222E2B8` builds a per-LOD bone PALETTE and remaps through it
    /// (`v23 = *(v19 + *(v11 + 20))`, a per-LOD table) before concatenating matrices. If the
    /// mesh indices address that palette rather than the skeleton, then binding them to a
    /// Skeleton3D built in skeleton order attaches every vertex to the wrong bone — which
    /// looks exactly like broken weights or a broken rig, and is neither.
    ///
    /// Reported rather than worked around, because the fix depends on which it is: equal
    /// counts and an in-range maximum means the numbering agrees and the fault is elsewhere;
    /// a maximum at or above the skeleton's bone count proves a remap is missing.
    /// </summary>
    /// <summary>
    /// How much geometry is weighted to a bone the guest never drives — ACROSS EVERY SURFACE.
    ///
    /// With the bone bounds now matching the bind pose, the skeleton is right and whatever is
    /// left is about which vertices attach where. A bone the guest does not name keeps its bind
    /// transform for ever while its parent moves, so any vertex weighted to it is anchored in
    /// place while the rest of the body walks away — which on screen is a flat sheet of
    /// triangles fanning between the character and where that bone used to be. That is the
    /// shape actually on screen, and it is a different fault from a rig that explodes.
    ///
    /// EVERY SURFACE, not surface 0. A composite character is a body plus a head plus garments,
    /// concatenated as separate surfaces, and the body is usually first — so a garment left
    /// behind is invisible to a probe that only ever looks at surface 0. The pale sheets hang
    /// off forearms and chests, which is where garments are.
    ///
    /// Weight-bearing only: an index with a zero weight influences nothing and is common
    /// padding, so counting it would report tearing on meshes that are perfectly fine.
    /// </summary>
    private static void ReportUndrivenWeights(
        ArrayMesh array, Refii.Entities.Engine_EntitySkeleton skeleton)
    {
        var byBone = new Dictionary<int, int>();
        int affected = 0;
        int total = 0;

        for (int s = 0; s < array.GetSurfaceCount(); ++s)
        {
            if (!Refii.Models.Engine_MdlSurfaceArrays.TryGetRecorded(array, s, out Godot.Collections.Array arrays))
            {
                return;
            }
            if (arrays.Count <= (int)Mesh.ArrayType.Weights ||
                arrays[(int)Mesh.ArrayType.Bones].VariantType == Variant.Type.Nil ||
                arrays[(int)Mesh.ArrayType.Weights].VariantType == Variant.Type.Nil)
            {
                continue;
            }

            int[] bones = arrays[(int)Mesh.ArrayType.Bones].AsInt32Array();
            float[] weights = arrays[(int)Mesh.ArrayType.Weights].AsFloat32Array();

            for (int v = 0; v + 3 < bones.Length && v + 3 < weights.Length; v += 4)
            {
                ++total;
                bool torn = false;
                for (int k = 0; k < 4; ++k)
                {
                    if (weights[v + k] <= 0.0001f || skeleton.IsPosed(bones[v + k]))
                    {
                        continue;
                    }

                    torn = true;
                    byBone.TryGetValue(bones[v + k], out int count);
                    byBone[bones[v + k]] = count + 1;
                }

                if (torn)
                {
                    ++affected;
                }
            }
        }

        if (affected == 0)
        {
            GD.Print($"    every weighted vertex of {total} attaches to a bone the guest " +
                "drives — nothing is anchored in bind");
            return;
        }

        var worst = new List<KeyValuePair<int, int>>(byBone);
        worst.Sort((a, b) => b.Value.CompareTo(a.Value));

        var named = new List<string>();
        for (int i = 0; i < worst.Count && i < 5; ++i)
        {
            named.Add($"'{skeleton.BoneName(worst[i].Key)}'[{worst[i].Key}] x{worst[i].Value}");
        }

        GD.Print($"    ANCHORED IN BIND: {affected} of {total} vertices carry weight on a bone " +
            $"the guest never drives, across {byBone.Count} such bone(s) — " +
            string.Join(", ", named) +
            " — those vertices stay put while their parents move, which is the sheet of " +
            "triangles on screen");
    }

    private uint _playerTwoReported;

    private void ReportRig(Mesh mesh, Refii.Entities.Engine_EntitySkeleton skeleton)
    {
        if (_rigReports >= RigReportLimit || mesh is not ArrayMesh array || array.GetSurfaceCount() == 0 ||
            !Refii.Models.Engine_MdlSurfaceArrays.TryGetRecorded(array, 0, out Godot.Collections.Array surface))
        {
            return;
        }
        if (surface.Count <= (int)Mesh.ArrayType.Bones ||
            surface[(int)Mesh.ArrayType.Bones].VariantType == Variant.Type.Nil)
        {
            ++_rigReports;
            GD.Print($"[rig] '{array.ResourceName}' has NO bone array — it is rigged in the " +
                "guest but our mesh reader produced no weights, so it can only draw in bind pose");
            return;
        }

        // ONLY REPORT THINGS THAT ARE ACTUALLY SKINNED, and spend the report budget on them.
        //
        // The first run of this burned all three reports on a lamp post and a cemetery gate —
        // props that carry a skeleton but weight every vertex to bone 0, so they exercise none
        // of the skinning and answer none of the question. The characters, which are the whole
        // reason this exists, never got a line. A cap that fires before the interesting case is
        // not a diagnostic; it is a way of not looking.
        int[] probe = surface[(int)Mesh.ArrayType.Bones].AsInt32Array();
        int probeHighest = 0;
        foreach (int id in probe)
        {
            if (id > probeHighest)
            {
                probeHighest = id;
            }
        }

        if (probeHighest == 0)
        {
            return;  // single-bone prop, not a rig
        }

        ++_rigReports;

        int[] bones = surface[(int)Mesh.ArrayType.Bones].AsInt32Array();
        float[] weights = surface[(int)Mesh.ArrayType.Weights].AsFloat32Array();

        int highest = -1;
        foreach (int bone in bones)
        {
            if (bone > highest)
            {
                highest = bone;
            }
        }

        // Weight sums, because Godot expects them normalised and a mesh whose weights sum to
        // something else collapses toward the origin in its own right.
        int unnormalised = 0;
        for (int v = 0; v + 3 < weights.Length; v += 4)
        {
            float sum = weights[v] + weights[v + 1] + weights[v + 2] + weights[v + 3];
            if (Mathf.Abs(sum - 1f) > 0.01f)
            {
                ++unnormalised;
            }
        }

        // Now that the skeleton IS the model's table this should never be out of range, and
        // that is exactly why it is still checked: it is the assertion that the numbering the
        // skin binds through and the numbering the vertices index are the same one.
        GD.Print($"[rig] '{array.ResourceName}': mesh highest bone index={highest}, " +
            $"skeleton bones={skeleton.BoneCount} (guest rig {skeleton.GuestBoneCount}, " +
            $"{skeleton.Mapped} mapped by name), " +
            $"{unnormalised} of {weights.Length / 4} vertices have weights that do not sum to 1" +
            (highest >= skeleton.BoneCount
                ? " — OUT OF RANGE, the skeleton is not the model's table"
                : " — in range"));

        // The bind is the MODEL's, because that is the space the vertices are authored in. This
        // line is how far the GUEST's own bind sits from it — informative, deliberately unused.
        // The child hero is the reason: its guest bind is the adult rig, 1.85 against a 1.38
        // mesh, so "same rig as the pose" is the wrong rule and this number is the proof.
        GD.Print($"    bind: from the MODEL" +
            (skeleton.BindGap > 0.0005f
                ? $"; the guest's own bind differs by up to {skeleton.BindGap:0.####} at " +
                  $"'{skeleton.BindGapBone}' — measured, not used"
                : "; the guest's bind agrees with it"));

        ReportUndrivenWeights(array, skeleton);

        // The decisive comparison, and the one that needs no camera. If the bind bounds do not
        // resemble the mesh the rig is wrong before the guest's pose is even applied; if they
        // do and the live bounds do not, the pose feed is what breaks it. Screenshots could not
        // separate those — four runs in a row put no character in frame at all.
        Aabb mesh3d = array.GetAabb();
        Aabb bind = skeleton.Bounds(rest: true);
        Aabb live = skeleton.Bounds(rest: false);

        GD.Print($"    mesh aabb pos={mesh3d.Position} size={mesh3d.Size}");
        GD.Print($"    bind bones pos={bind.Position} size={bind.Size}");
        GD.Print($"    live bones pos={live.Position} size={live.Size}");

        // WHICH bone, when the live bounds do not resemble the mesh. A rig whose live extent is
        // several times its bind extent has one chain flying off, and the name plus the parent's
        // position says whether the composition is at fault or that single bone's transform is.
        if (live.Size.Length() > bind.Size.Length() * 2f)
        {
            GD.Print($"    EXPLODED — live extent is {live.Size.Length() / bind.Size.Length():0.#}x " +
                $"the bind extent{skeleton.DescribeOutlier()}");
        }
    }

    private int _rigReports;

    /// <summary>
    /// Rig reports per run.
    ///
    /// Eight rather than three because a region holds more interesting cases than that — the
    /// chickens, the child hero and the composite characters are each worth a line, and a cap
    /// that fires before the case being chased reports nothing useful.
    /// </summary>
    private const int RigReportLimit = 8;

    /// <summary>Bone-alignment reports emitted, capped so a busy region does not flood.</summary>
    private int _alignReports;

    /// <summary>
    /// Frees the node at <paramref name="address"/> and forgets everything kept for the entity
    /// that held it: it left the walk, or the guest made another entity there.
    /// </summary>
    private void RetireAddress(uint address)
    {
        if (!_entities.Remove(address, out DynamicEntityRecord? rec))
        {
            Refii.Entities.Engine_HiddenClusters.Forget(address);
            HostBridge.ForgetEntityTextureLayers(address);
            _attachments.Forget(address);
            return;
        }

        bool adoptedCorpse = TryAdoptRetiredCorpse(rec);
        if (!adoptedCorpse && rec.Node is { } node && GodotObject.IsInstanceValid(node))
        {
            Refii.Entities.Engine_EntityAppearance.Forget(node);
            node.QueueFree();
        }

        if (rec.MultiMesh is { } mm)
        {
            if (mm.InteriorNode is { } intNode && GodotObject.IsInstanceValid(intNode))
            {
                Refii.Lighting.Engine_ShadowReach.Release(intNode);
                if (adoptedCorpse)
                {
                    intNode.QueueFree();
                }
            }
            if (mm.InteriorOracleSlot >= 0)
            {
                Refii.Core.Engine_VisibilityOracle.Unregister(mm.InteriorOracleSlot);
                mm.InteriorOracleSlot = -1;
            }
        }

        if (rec.OracleSlot >= 0)
        {
            Refii.Core.Engine_VisibilityOracle.Unregister(rec.OracleSlot);
            rec.OracleSlot = -1;
        }

        if (rec.HasFlag(EntityStateFlags.OracleMeshCulled))
        {
            rec.SetFlag(EntityStateFlags.OracleMeshCulled, false);
            if (OracleMeshCulledCount > 0) --OracleMeshCulledCount;
        }
        if (rec.HasFlag(EntityStateFlags.OracleShadowCulled))
        {
            rec.SetFlag(EntityStateFlags.OracleShadowCulled, false);
            if (OracleShadowCulledCount > 0) --OracleShadowCulledCount;
        }

        DynamicEntityRecord.RemoveMover(_movers, rec);
        DynamicEntityRecord.RemoveRigged(_rigged, rec);
        DynamicEntityRecord.RemoveAnimating(_animating, rec);
        DynamicEntityRecord.RemoveReblending(_reblending, rec);
        DynamicEntityRecord.RemoveAttached(_attached, rec);
        DynamicEntityRecord.RemoveDisarticulated(_disarticulatedList, rec);
        DynamicEntityRecord.RemoveNonSkeletonVis(_nonSkeletonVisList, rec);
        if (rec.HasFlag(EntityStateFlags.AwaitingRig))
        {
            rec.SetFlag(EntityStateFlags.AwaitingRig, false);
            _awaitingRigList.Remove(rec);
        }
        if (rec.HasFlag(EntityStateFlags.Follower))
        {
            rec.SetFlag(EntityStateFlags.Follower, false);
            _followers.Remove(rec);
        }

        Refii.Entities.Engine_HiddenClusters.Forget(address);
        HostBridge.ForgetEntityTextureLayers(address);
        _attachments.Forget(address);
        rec.ClearDirtyAppearance();
    }

    private void ClearCorpseState()
    {
        _corpses.Clear();
        foreach (DynamicEntityRecord rec in _entities.Values)
        {
            rec.Corpse = null;
            rec.PendingCrumble = null;
            rec.SetFlag(EntityStateFlags.SawEtherealAlive, false);
        }
    }

    private Vector3 CurrentEyePosition() =>
        _poseViewCount > 0 ? _poseViews[0].Eye : (HeroPosition ?? Vector3.Zero);

    private void ObserveCorpseLiveness(DynamicEntityRecord rec, in HostBridge.GuestEntity entity, float walkDelta)
    {
        if (!entity.Appearance.IsDeadCreature)
        {
            if (Refii.Entities.Engine_CorpsePolicy.IsEtherealAppearance(entity.Appearance))
            {
                rec.SetFlag(EntityStateFlags.SawEtherealAlive, true);
            }
            else if (Refii.Entities.Engine_CorpsePolicy.IsSolidLivingAppearance(entity.Appearance))
            {
                rec.SetFlag(EntityStateFlags.SawEtherealAlive, false);
            }
            rec.Corpse = null;
            return;
        }

        DynamicEntityRecord.CorpseData track = rec.Corpse ??= new DynamicEntityRecord.CorpseData
        {
            RecordHash = entity.RecordHash,
        };
        if (track.RecordHash != entity.RecordHash)
        {
            track.RecordHash = entity.RecordHash;
            track.ModelPath = null;
            track.RecordClassified = false;
            track.ClassifiedFromGdb = false;
        }

        track.DeathAge += walkDelta;

        if (!track.RecordClassified || (!track.ClassifiedFromGdb && track.ModelPath is null))
        {
            if (track.ModelPath is null)
            {
                string? resolved = entity.ModelHash != 0u
                    ? Refii.Level.Engine_PropModelIndex.Resolve(entity.ModelHash, System.Array.Empty<string>())
                    : null;
                if (string.IsNullOrEmpty(resolved) && rec.NodeMesh is { } existingMesh)
                {
                    resolved = FirstExcludedCompositeModelPath(existingMesh);
                }

                if (!string.IsNullOrEmpty(resolved))
                {
                    track.ModelPath = resolved;
                }
            }

            track.DeathMode = Refii.Entities.Engine_CorpsePolicy.ClassifyRecord(
                entity.RecordHash,
                track.ModelPath,
                out bool fromGdb);
            track.ClassifiedFromGdb = fromGdb;
            track.RecordClassified = true;
        }

        if (entity.Appearance.Drawn(false) && entity.Appearance.Scale > 0.05f)
        {
            track.SawVisibleWhileDead = true;
            track.LastDeadLook = entity.Appearance.VisualOnly;
        }
    }

    private static string? FirstExcludedCompositeModelPath(Mesh? mesh)
    {
        if (mesh is null)
        {
            return null;
        }

        foreach (string path in Refii.Models.Engine_MdlComposite.ModelPathsOf(mesh))
        {
            if (Refii.Entities.Engine_CorpsePolicy.HasExcludedName(path))
            {
                return path;
            }
        }

        return null;
    }

    private HostBridge.EntityAppearance ResolveEffectiveAppearance(
        DynamicEntityRecord rec,
        in HostBridge.GuestEntity entity,
        Refii.Core.Engine_TitleGame title,
        out DynamicEntityRecord.CorpseData? corpseTrack)
    {
        corpseTrack = null;
        if (!Refii.Entities.Engine_CorpsePolicy.Enabled ||
            !entity.Appearance.IsDeadCreature ||
            IsPrincipal(entity.Address) ||
            entity.Address == title.CompanionEntityAddress ||
            rec.HasFlag(EntityStateFlags.SawEtherealAlive) ||
            (rec.Skeleton is null && !rec.HasFlag(EntityStateFlags.AwaitingRig)) ||
            rec.Corpse is not { } track ||
            !track.SawVisibleWhileDead ||
            track.DeathMode == Refii.Entities.Engine_CorpsePolicy.CorpseDeathMode.Excluded ||
            (!track.ClassifiedFromGdb && Refii.Entities.Engine_CorpsePolicy.HasExcludedName(track.ModelPath)) ||
            !Refii.Entities.Engine_CorpsePolicy.HasValidDeathPose(
                track.DeathMode,
                track.SawPosedWhileDead,
                track.SawRagdollWhileDead,
                track.SawDisarticulatedWhileDead || rec.Disarticulated is not null,
                track.SawCollapsedPoseWhileDead))
        {
            return entity.Appearance;
        }

        if (!track.FadePinned && entity.Appearance.Alpha >= 0.98f && entity.Appearance.Drawable)
        {
            return entity.Appearance;
        }

        track.FadePinned = true;
        corpseTrack = track;
        HostBridge.EntityAppearance clean = track.LastDeadLook.VisualOnly;
        Vector4 tint = clean.TintLanes;
        if (!tint.IsFinite() || (tint.X == 0f && tint.Y == 0f && tint.Z == 0f && tint.W == 0f))
        {
            tint = Vector4.One;
        }

        float scale = float.IsFinite(clean.Scale) && clean.Scale > 0.05f ? clean.Scale : 1f;
        return clean with
        {
            Alpha = 1f,
            CameraAlpha = 1f,
            Scale = scale,
            TintLanes = tint,
            Flags = clean.Flags | HostBridge.EntityAppearance.DrawableFlag,
        };
    }

    private static Vector3 ComputeInheritedVelocity(in HostBridge.GuestEntity entity)
    {
        if (!IsUsablePlacement(entity.PreviousPosition))
        {
            return Vector3.Zero;
        }

        Vector3 delta = ToGodot(entity.Position) - ToGodot(entity.PreviousPosition);
        if (!delta.IsFinite() || delta.LengthSquared() > 16f)
        {
            return Vector3.Zero;
        }

        return delta * 15f;
    }

    private void TryCapturePendingCrumble(
        DynamicEntityRecord rec,
        ulong uniqueId,
        uint sourceModelHash,
        uint targetModelHash,
        Transform3D captureWorld,
        Refii.Entities.Engine_EntitySkeleton liveRig,
        Vector3 inheritedVelocity)
    {
        liveRig.CaptureWorldBones(captureWorld, _capturedBonesScratch);
        var pending = new DynamicEntityRecord.PendingCrumbleState
        {
            UniqueId = uniqueId,
            SourceModelHash = sourceModelHash,
            TargetModelHash = targetModelHash,
            EntityWorld = captureWorld,
            InheritedVelocity = inheritedVelocity,
        };
        foreach ((string boneName, (Vector3 Pos, Quaternion Rot) xform) in _capturedBonesScratch)
        {
            pending.Bones[boneName] = xform;
        }

        rec.PendingCrumble = pending;
    }

    private void TryStartPendingCrumble(
        DynamicEntityRecord rec,
        MeshInstance3D node,
        Mesh mesh,
        Transform3D toWorld,
        uint modelHash,
        ulong uniqueId)
    {
        if (rec.PendingCrumble is not { } pending)
        {
            return;
        }

        rec.PendingCrumble = null;
        if (pending.UniqueId != 0ul && uniqueId != 0ul && pending.UniqueId != uniqueId)
        {
            return;
        }

        Refii.Models.Engine_MdlDisarticulation.DisarticulatedMeshProfile profile =
            Refii.Models.Engine_MdlDisarticulation.GetProfile(mesh);
        if (modelHash == 0u ||
            Refii.Models.Engine_MdlRig.TryFrom(mesh) is not { } crumbleRig ||
            !Refii.Core.Engine_TitleGame.Active.Rig.IsDisarticulatedCrumble(
                pending.SourceModelHash,
                modelHash,
                Refii.Level.Engine_PropModelIndex.Resolve(modelHash, System.Array.Empty<string>()),
                crumbleRig.Parents,
                profile.IsRigidPieceMesh) ||
            rec.Skeleton is not { } crumbledRig)
        {
            return;
        }

        crumbledRig.IsDisarticulated = true;
        Refii.Entities.Engine_ShadowSkeletons.SetEveryFrame(crumbledRig.Node, true);
        if (_restGlobalsScratch.Length < crumbledRig.BoneCount)
        {
            _restGlobalsScratch = new Transform3D[crumbledRig.BoneCount];
        }

        crumbledRig.CopyRestGlobals(_restGlobalsScratch);
        Transform3D entityWorld = node.IsInsideTree() ? node.GlobalTransform : pending.EntityWorld;
        var shatter = new Refii.Physics.Engine_DisarticulatedRig();
        shatter.Initialize(
            entityWorld,
            crumbledRig.BoneNames,
            new System.ReadOnlySpan<Transform3D>(_restGlobalsScratch, 0, crumbledRig.BoneCount),
            crumbledRig.Parents,
            pending.Bones,
            pending.InheritedVelocity,
            rec.Address ^ (uint)uniqueId,
            profile.Pieces);
        crumbledRig.ApplyModelSpacePoses(shatter.ModelPoses);
        rec.ExtentHeldStreak = 0;
        Refii.Entities.Engine_CorpseManager.SyncDisarticulatedBounds(node, shatter, entityWorld, force: true);
        SetDisarticulated(rec, shatter);
        if (rec.Corpse is { } deadTrack)
        {
            deadTrack.SawDisarticulatedWhileDead = true;
            deadTrack.SawPosedWhileDead = true;
        }
    }

    private bool TryAutoStartRigidPieceCrumble(
        DynamicEntityRecord rec,
        in HostBridge.GuestEntity entity,
        MeshInstance3D node,
        Mesh mesh,
        Refii.Entities.Engine_EntitySkeleton crumbledRig,
        Transform3D toWorld,
        out Refii.Physics.Engine_DisarticulatedRig shatter)
    {
        Refii.Models.Engine_MdlDisarticulation.DisarticulatedMeshProfile profile =
            Refii.Models.Engine_MdlDisarticulation.GetProfile(mesh);
        if (!profile.IsRigidPieceMesh)
        {
            shatter = null!;
            return false;
        }

        crumbledRig.IsDisarticulated = true;
        Refii.Entities.Engine_ShadowSkeletons.SetEveryFrame(crumbledRig.Node, true);
        if (_restGlobalsScratch.Length < crumbledRig.BoneCount)
        {
            _restGlobalsScratch = new Transform3D[crumbledRig.BoneCount];
        }

        crumbledRig.CopyRestGlobals(_restGlobalsScratch);
        Transform3D entityWorld = node.IsInsideTree()
            ? node.GlobalTransform
            : toWorld * ToGodot(entity.Position, entity.Rotation);
        crumbledRig.CaptureWorldBones(entityWorld, _capturedBonesScratch);

        shatter = new Refii.Physics.Engine_DisarticulatedRig();
        shatter.Initialize(
            entityWorld,
            crumbledRig.BoneNames,
            new System.ReadOnlySpan<Transform3D>(_restGlobalsScratch, 0, crumbledRig.BoneCount),
            crumbledRig.Parents,
            _capturedBonesScratch,
            ComputeInheritedVelocity(in entity),
            entity.Address ^ (uint)entity.UniqueId,
            profile.Pieces);
        rec.ExtentHeldStreak = 0;
        Refii.Entities.Engine_CorpseManager.SyncDisarticulatedBounds(node, shatter, entityWorld, force: true);
        SetDisarticulated(rec, shatter);
        if (rec.Corpse is { } deadTrack)
        {
            deadTrack.SawDisarticulatedWhileDead = true;
            deadTrack.SawPosedWhileDead = true;
        }
        return true;
    }

    private bool TryAdoptRetiredCorpse(DynamicEntityRecord rec)
    {
        if (_shuttingDown ||
            !Refii.Entities.Engine_CorpsePolicy.Enabled ||
            (HostBridge.IsInGame && !HostBridge.WorldIsActive()) ||
            rec.Corpse is not { } track ||
            rec.Node is not { } node ||
            !GodotObject.IsInstanceValid(node))
        {
            return false;
        }

        bool hasSkeleton = rec.Skeleton is { } rig &&
            GodotObject.IsInstanceValid(rig.Node);
        Refii.Physics.Engine_DisarticulatedRig? shatter = rec.Disarticulated;

        var candidate = new Refii.Entities.Engine_CorpsePolicy.CorpseCandidate(
            IsDeadCreature: true,
            HasSkeleton: hasSkeleton,
            SawVisibleWhileDead: track.SawVisibleWhileDead,
            SawEtherealWhileAlive: rec.HasFlag(EntityStateFlags.SawEtherealAlive),
            IsPrincipal: IsPrincipal(rec.Address),
            IsCompanion: rec.Address == Refii.Core.Engine_TitleGame.Active.CompanionEntityAddress,
            RecordHash: track.RecordHash,
            ModelPath: track.ModelPath,
            DeathMode: track.DeathMode,
            ClassifiedFromGdb: track.ClassifiedFromGdb,
            SawPosedWhileDead: track.SawPosedWhileDead,
            SawRagdollWhileDead: track.SawRagdollWhileDead,
            SawDisarticulatedWhileDead: track.SawDisarticulatedWhileDead || shatter is not null,
            SawCollapsedPoseWhileDead: track.SawCollapsedPoseWhileDead);

        if (!Refii.Entities.Engine_CorpsePolicy.IsEligibleCorpse(in candidate))
        {
            return false;
        }

        _corpses.Adopt(node, rec.Skeleton, shatter, track.LastDeadLook, track.DeathAge);
        return true;
    }

    /// <summary>Addresses the guest recycled under a drawn node, run total.</summary>
    public static long RecycledAddresses;

    private int _recycledReports;

    private const string InteriorChildName = "Interior";

    /// <summary>Scratch for <see cref="EntityDeltaKind.ResyncDone"/> cleanup.</summary>
    private readonly List<uint> _gone = new();

    private int _withModel;

    private int _noMesh;

    /// <summary>Entities waiting on a build that is running off this thread. Not a fault.</summary>
    private int _awaitingBuild;

    /// <summary>Entities whose model keeps coming back as a stub; not pending for the release.</summary>
    private int _awaitingStub;

    /// <summary>Entities with a built mesh still waiting for their node because the frame's creation budget was spent.</summary>
    private int _awaitingCreate;

    /// <summary>How many times each model's build has returned an empty stub.</summary>
    private readonly Dictionary<uint, int> _stubReturns = new();

    private const int StubGiveUp = 3;

    private const int StubRetryTicks = 300;

    /// <summary>
    /// Applies the region's current lighting to one live entity.
    ///
    /// Re-applied whenever the mesh changes, and re-applied for every entity when the region's
    /// time of day moves — the environment node's own refresh walks the region and these are
    /// not in it.
    /// </summary>
    private static void LightEntity(GeometryInstance3D node)
    {
        Refii.Lighting.Engine_LevelBakedLighting.ApplyInstanceLighting(
            node, Refii.Level.Engine_SkyEnvironmentNode.Current?.Lighting);

        // The cloth draws beside its body and is lit as its body is.
        if (Refii.Physics.Engine_ClothBody.Of(node) is { } cloth)
        {
            Refii.Lighting.Engine_LevelBakedLighting.ApplyInstanceLighting(
                cloth, Refii.Level.Engine_SkyEnvironmentNode.Current?.Lighting);
        }

        if (node.GetNodeOrNull<GeometryInstance3D>(InteriorChildName) is { } interior)
        {
            Refii.Lighting.Engine_LevelBakedLighting.ApplyInstanceLighting(
                interior, Refii.Level.Engine_SkyEnvironmentNode.Current?.Lighting);
        }
    }

    /// <summary>Probe-lit at the entity's current place: the region root is the sky node's
    /// parent, and the probe field is indexed in the region's own frame.</summary>
    private static void RelightEntity(Node3D node)
    {
        Refii.Level.Engine_SkyEnvironmentNode? sky = Refii.Level.Engine_SkyEnvironmentNode.Current;
        if (sky is null || sky.GetParent() is not Node3D root || node is not GeometryInstance3D geometry)
        {
            return;
        }

        Vector3 local = root.GlobalTransform.AffineInverse() * node.GlobalPosition;
        Refii.Lighting.Engine_LevelBakedLighting.LightEntityAt(geometry, local, sky.Lighting);
        if (Refii.Physics.Engine_ClothBody.Of(node) is { } cloth)
        {
            Refii.Lighting.Engine_LevelBakedLighting.LightEntityAt(cloth, local, sky.Lighting);
        }
        if (node.GetNodeOrNull<GeometryInstance3D>(InteriorChildName) is { } interior)
        {
            Refii.Lighting.Engine_LevelBakedLighting.LightEntityAt(interior, local, sky.Lighting);
        }
    }

    /// <summary>
    /// The mesh for a model hash, or null when it does not resolve or will not decode.
    ///
    /// Cached including the failures — a hash that resolves to nothing resolves to nothing
    /// every frame, and 1049 entities re-attempting a bank lookup per frame is not free.
    /// </summary>
    /// <summary>
    /// The assembled mesh for a composite character, or null when the entity is not one.
    ///
    /// Cached by the PART LIST, not by the entity, because a crowd is built from a small pool
    /// of heads and torsos — two villagers wearing the same three models share one mesh, and
    /// re-assembling per entity would rebuild the same surfaces dozens of times.
    ///
    /// The guest's SOURCE list is what the bridge returns. The component's other, built list is
    /// populated in its draw virtual, and this guest never draws; the count comes back only so
    /// the report can say whether that assumption held.
    /// </summary>
    /// <summary>
    /// Component 7's eye models for a SINGLE-MODEL entity, or empty. The bridge answers the
    /// eyes alone when there are no morph parts. Re-read on the reconcile cadence when the
    /// entity actually carries eyes; a static prop with no eye component keeps its empty array
    /// for the life of its unique id.
    /// </summary>
    private uint[] EyesOf(DynamicEntityRecord rec)
    {
        DynamicEntityRecord.CompositeData comp = rec.GetOrCreateComposite();
        if (comp.Eyes is not null &&
            comp.EyesUid == rec.UniqueId &&
            (rec.DirtyMask & HostBridge.AppearanceDirtyMask.MorphParts) == 0 &&
            rec.MorphPartsGen != HostBridge.StatedUnchangedSentinel &&
            (comp.Eyes.Length == 0 || !Due(rec.Address, ReconcileTicks)))
        {
            return comp.Eyes;
        }

        if (HostBridge.TryGetEntityMorphPartsIfChanged(
                rec.Address, rec.MorphPartsGen, out uint newGen, out uint[] eyes, out _, out _))
        {
            comp.Eyes = eyes;
            comp.EyesUid = rec.UniqueId;
            rec.MorphPartsGen = newGen;
        }

        rec.DirtyMask &= ~HostBridge.AppearanceDirtyMask.MorphParts;
        return comp.Eyes ?? System.Array.Empty<uint>();
    }

    private static uint[] BodyAndEyes(DynamicEntityRecord rec, uint modelHash, uint[] eyes)
    {
        DynamicEntityRecord.CompositeData comp = rec.GetOrCreateComposite();
        if (comp.BodyAndEyes is not null &&
            comp.BodyAndEyesModel == modelHash &&
            ReferenceEquals(comp.BodyAndEyesEyes, eyes))
        {
            return comp.BodyAndEyes;
        }

        var parts = new uint[eyes.Length + 1];
        parts[0] = modelHash;
        eyes.CopyTo(parts, 1);
        comp.BodyAndEyesModel = modelHash;
        comp.BodyAndEyesEyes = eyes;
        comp.BodyAndEyes = parts;
        return parts;
    }

    private Mesh? ResolveComposite(DynamicEntityRecord rec, out bool hasParts)
    {
        DynamicEntityRecord.CompositeData comp = rec.GetOrCreateComposite();
        int built = 0;
        bool force = rec.Address == _morphPreviewHero;
        if (comp.Parts is null ||
            force ||
            (rec.DirtyMask & HostBridge.AppearanceDirtyMask.MorphParts) != 0)
        {
            uint knownGen = force ? HostBridge.StatedUnchangedSentinel : rec.MorphPartsGen;
            if (HostBridge.TryGetEntityMorphPartsIfChanged(
                    rec.Address, knownGen, out uint newGen, out uint[] parts, out built, out ulong displacedMask))
            {
                comp.Parts = parts;
                comp.DisplacedMask = displacedMask;
                rec.MorphPartsGen = newGen;
            }
            rec.DirtyMask &= ~HostBridge.AppearanceDirtyMask.MorphParts;
        }

        uint[] resolvedParts = comp.Parts ?? System.Array.Empty<uint>();
        if (resolvedParts.Length == 0)
        {
            hasParts = false;
            return null;
        }

        rec.SetFlag(EntityStateFlags.Composite, true);
        hasParts = true;
        _builtParts += built;
        return ComposeParts(resolvedParts, TextureLayersOf(rec), PartMorphsOf(rec),
            rec.Address == _principals.One ? Engine_TitleGame.Active.ManualTan(1) :
            rec.Address == _principals.Two ? Engine_TitleGame.Active.ManualTan(2) : 0.5f) ??
            rec.NodeMesh;
    }

    private HostBridge.GuestPartMorph[] PartMorphsOf(DynamicEntityRecord rec)
    {
        DynamicEntityRecord.CompositeData comp = rec.GetOrCreateComposite();
        bool force = rec.Address == _morphPreviewHero;
        if (!force &&
            (rec.DirtyMask & HostBridge.AppearanceDirtyMask.PartMorphs) == 0 &&
            rec.PartMorphsGen != HostBridge.StatedUnchangedSentinel)
        {
            return comp.PartMorphs;
        }

        uint? knownGen = !force && rec.PartMorphsGen != HostBridge.StatedUnchangedSentinel ? rec.PartMorphsGen : null;
        HostBridge.GuestPartMorph[] parts = HostBridge.GetEntityPartMorphs(
            rec.Address, out uint generation, knownGen, comp.PartMorphs);
        if (rec.PartMorphsGen != generation || comp.PartMorphs.Length != parts.Length)
        {
            rec.PartMorphsGen = generation;
            comp.PartMorphs = parts;
        }
        rec.DirtyMask &= ~HostBridge.AppearanceDirtyMask.PartMorphs;
        return comp.PartMorphs;
    }

    private uint _morphPreviewHero;
    private int _morphPreviewGeneration;
    private int _morphPreviewUntilTick;

    private HostBridge.GuestTextureComposite[] TextureLayersOf(DynamicEntityRecord rec)
    {
        DynamicEntityRecord.CompositeData comp = rec.GetOrCreateComposite();
        bool force = rec.Address == _morphPreviewHero;
        if (!force &&
            (rec.DirtyMask & HostBridge.AppearanceDirtyMask.TextureLayers) == 0 &&
            rec.TextureLayersGen != HostBridge.StatedUnchangedSentinel)
        {
            return comp.TextureLayers;
        }

        HostBridge.GuestTextureComposite[] composites =
            HostBridge.GetEntityTextureLayers(rec.Address, out uint generation);
        if (rec.TextureLayersGen != generation || comp.TextureLayers.Length != composites.Length)
        {
            rec.TextureLayersGen = generation;
            comp.TextureLayers = composites;
        }
        rec.DirtyMask &= ~HostBridge.AppearanceDirtyMask.TextureLayers;
        return comp.TextureLayers;
    }

    /// <summary>Composites built with at least one morphed part; run total.</summary>
    private int _compositesMorphed;

    private Mesh? ResolveMultiMesh(DynamicEntityRecord rec, out bool hasParts)
    {
        DynamicEntityRecord.MultiMeshData mm = rec.GetOrCreateMultiMesh();
        uint[] extParts;
        uint[] intParts;
        int total = 0;
        if (mm.HasSplit && !Due(rec.Address, ReconcileTicks))
        {
            extParts = mm.ExteriorParts;
            intParts = mm.InteriorParts;
            total = extParts.Length + intParts.Length;
        }
        else
        {
            uint[] parts = HostBridge.GetEntityMeshParts(rec.Address, out total);
            uint[] interiors = parts.Length > 0 ? HostBridge.GetEntityInteriorMeshes(rec.Address) : System.Array.Empty<uint>();
            if (interiors.Length == 0)
            {
                extParts = parts;
                intParts = System.Array.Empty<uint>();
            }
            else
            {
                var extList = new List<uint>(parts.Length);
                var intList = new List<uint>(interiors.Length);
                for (int i = 0; i < parts.Length; i++)
                {
                    uint p = parts[i];
                    if (System.Array.IndexOf(interiors, p) >= 0)
                    {
                        intList.Add(p);
                    }
                    else
                    {
                        extList.Add(p);
                    }
                }
                extParts = extList.ToArray();
                intParts = intList.ToArray();
            }
            mm.MeshParts = parts;
            mm.ExteriorParts = extParts;
            mm.InteriorParts = intParts;
            mm.HasSplit = true;
        }

        if (extParts.Length == 0 && intParts.Length == 0)
        {
            mm.InteriorPending = null;
            hasParts = false;
            return null;
        }

        hasParts = true;
        _multiMeshParts += total;

        if (extParts.Length == 0)
        {
            mm.InteriorPending = null;
            return ComposeParts(intParts);
        }

        Mesh? extMesh = ComposeParts(extParts);
        if (intParts.Length == 0)
        {
            mm.InteriorPending = null;
            return extMesh;
        }

        Mesh? intMesh = ComposeParts(intParts);
        if (extMesh is null || intMesh is null)
        {
            return null;
        }

        mm.InteriorPending = intMesh;
        return extMesh;
    }

    private void SyncInteriorMesh(DynamicEntityRecord rec, in HostBridge.GuestEntity entity, MeshInstance3D node)
    {
        DynamicEntityRecord.MultiMeshData? mm = rec.MultiMesh;
        Mesh? intMesh = mm?.InteriorPending;
        if (mm is null || intMesh is null)
        {
            if (mm is not null)
            {
                if (mm.InteriorOracleSlot >= 0)
                {
                    Refii.Core.Engine_VisibilityOracle.Unregister(mm.InteriorOracleSlot);
                    mm.InteriorOracleSlot = -1;
                }
                if (mm.InteriorNode is { } stale && GodotObject.IsInstanceValid(stale))
                {
                    Refii.Lighting.Engine_ShadowReach.Release(stale);
                    stale.QueueFree();
                }
                mm.InteriorNode = null;
            }
            return;
        }

        uint intLayers = InteriorEntityLayers(rec, in entity);
        if (mm.InteriorNode is not { } intNode || !GodotObject.IsInstanceValid(intNode))
        {
            intNode = new MeshInstance3D
            {
                Name = InteriorChildName,
                Mesh = intMesh,
                Layers = intLayers,
                GIMode = GeometryInstance3D.GIModeEnum.Dynamic,
            };
            node.AddChild(intNode);
            mm.InteriorNode = intNode;
            LightEntity(intNode);
            Refii.Level.Engine_PropStreamer.ApplyVisibilityRange(intNode, intMesh);
            Refii.Lighting.Engine_ShadowReach.Adopt(intNode);
            Refii.Entities.Engine_HiddenClusters.Apply(intNode, entity.Address);
            Refii.Entities.Engine_ShadowProxy.Sync(intNode);

            if (mm.InteriorOracleSlot < 0 && !IsPrincipal(entity.Address))
            {
                Transform3D worldXform = node.IsInsideTree() ? node.GlobalTransform : node.Transform;
                Aabb wb = worldXform * intMesh.GetAabb();
                float maxExt = System.MathF.Max(wb.Size.X, System.MathF.Max(wb.Size.Y, wb.Size.Z));
                if (float.IsFinite(maxExt) && maxExt >= Refii.Level.Engine_StaticHiZCuller.MinCullableExtentMetres)
                {
                    mm.InteriorOracleSlot = Refii.Core.Engine_VisibilityOracle.Register(
                        Refii.Core.Engine_VisibilityOracle.VisibilityCategory.Prop,
                        wb.GetCenter(),
                        wb.Size * 0.5f,
                        nearGuardMetres: 0.25f,
                        farDistanceMetres: 10_000.0f);
                }
            }
            return;
        }

        if (intNode.Layers != intLayers)
        {
            intNode.Layers = intLayers;
            Refii.Entities.Engine_ShadowProxy.Sync(intNode);
        }

        if (!ReferenceEquals(intNode.Mesh, intMesh))
        {
            intNode.Mesh = intMesh;
            LightEntity(intNode);
            intNode.VisibilityRangeEnd = 0f;
            Refii.Level.Engine_PropStreamer.ApplyVisibilityRange(intNode, intMesh);
            Refii.Lighting.Engine_ShadowReach.Release(intNode);
            Refii.Lighting.Engine_ShadowReach.Adopt(intNode);
            Refii.Entities.Engine_HiddenClusters.Apply(intNode, entity.Address);
            Refii.Entities.Engine_ShadowProxy.Sync(intNode);
            if (mm.InteriorOracleSlot >= 0)
            {
                Transform3D worldXform = intNode.IsInsideTree() ? intNode.GlobalTransform : node.Transform;
                Aabb wb = worldXform * intMesh.GetAabb();
                Refii.Core.Engine_VisibilityOracle.UpdateBounds(
                    mm.InteriorOracleSlot, wb.GetCenter(), wb.Size * 0.5f, 0.25f);
            }
        }
        else if ((rec.DirtyMask & HostBridge.AppearanceDirtyMask.PartHides) != 0)
        {
            Refii.Entities.Engine_HiddenClusters.Apply(intNode, entity.Address);
            Refii.Entities.Engine_ShadowProxy.SyncHidden(intNode);
        }
    }

    private int _prologueSkipped;

    private System.Func<HostBridge.GuestEntity, Transform3D>? _entityRecipeTransform;

    /// <summary>Entities the loop left alone because their statement had not moved; run total.</summary>
    public static long UnchangedSkipped => _unchangedSkippedTotal;

    private int _unchangedSkipped;
    private static long _unchangedSkippedTotal;

    /// <summary>Never fewer than this many a frame, however slow they turn out to be.</summary>
    private const int MinCreationsPerFrame = 8;

    /// <summary>And never more, however cheap: a crowd arriving together is still a crowd.</summary>
    private const int MaxCreationsPerFrame = 128;

    /// <summary>How long a frame may spend building new entity nodes.</summary>
    private const double CreateMillisecondsPerFrame = 2.0;

    /// <summary>The same two limits while the world holds the guest behind its loading screen.</summary>
    private const int MaxCreationsPerLoadFrame = 2048;

    /// <remarks>Creation time only (see the budget check); the prop streamer takes 100 ms a held frame.</remarks>
    private const double CreateMillisecondsPerLoadFrame = 40.0;

    /// <summary>Set by the world while it holds the guest for the region build.</summary>
    public bool LoadHold { get; set; }

    /// <summary>Re-evaluates visibility ranges across unrigged dressing entity nodes.</summary>
    public void UpdateAllVisibilityRanges()
    {
        foreach (DynamicEntityRecord rec in _entities.Values)
        {
            if (rec.HasFlag(EntityStateFlags.Unrigged) &&
                rec.Node is { } node && GodotObject.IsInstanceValid(node) && node.Mesh is not null)
            {
                Refii.Entities.Engine_EntityPropLevers.ApplyVisibilityRange(node, node.Mesh);
            }
        }
    }

    /// <summary>
    /// The players' heroes as the guest states them: the hero the vitals resolve, and keys 1 and 2
    /// of its player map. A PRINCIPAL is never given less for being far from the eye — full pose
    /// rate, re-posed every drawn frame, posed when off screen — and both players are principals
    /// alike: the co-op partner is as much the centre of attention as the local hero.
    /// </summary>
    private (uint Hero, uint One, uint Two, uint Dog) _principals;

    private bool IsHero(uint address) =>
        address != 0u && (address == _principals.Hero || address == _principals.One || address == _principals.Two);

    private bool IsPrincipal(uint address) =>
        address != 0u && (address == _principals.Hero || address == _principals.One || address == _principals.Two || address == _principals.Dog);

    private int _createdThisFrame;

    private long _createFrom;

    /// <summary>Ticks this frame's walk spent creating nodes, what the load budget counts.</summary>
    private long _createTicksThisFrame;
    private static long _creationsDeferred;

    /// <summary>Entities that waited a frame for their node because the frame's creations were spent; run total.</summary>
    public static long CreationsDeferred => _creationsDeferred;

    private static readonly StringName MetaEntityAddress = "entity_address";
    private static readonly StringName MetaEntityUniqueId = "entity_unique_id";
    private static readonly StringName MetaEntityRecord = "entity_record";
    private static readonly StringName MetaEntityModel = "entity_model";

    /// <summary>Built meshes by the part list's FNV-1a hash, so the path resolve and join run once per list.</summary>
    private readonly Dictionary<ulong, Mesh?> _composedBySignature = new();
    private readonly Dictionary<ulong, string> _composedKeyBySignature = new();

    /// <summary>Resolves part hashes to paths and returns the cached assembly, queueing it once.</summary>
    private Mesh? ComposeParts(
        uint[] parts, HostBridge.GuestTextureComposite[]? layers = null,
        HostBridge.GuestPartMorph[]? stated = null, float tan = 0.5f)
    {
        ulong signature = 14695981039346656037UL;
        foreach (uint part in parts)
        {
            signature = (signature ^ part) * 1099511628211UL;
        }

        ulong statedHash = 14695981039346656037UL;
        if (stated is not null)
        {
            foreach (HostBridge.GuestPartMorph morph in stated)
            {
                statedHash = (statedHash ^ morph.BaseModel) * 1099511628211UL;
                foreach ((uint model, float weight) in morph.Targets)
                {
                    statedHash = (statedHash ^ model) * 1099511628211UL;
                    statedHash = (statedHash ^ System.BitConverter.SingleToUInt32Bits(weight)) * 1099511628211UL;
                }
            }

            signature = (signature ^ statedHash) * 1099511628211UL;
        }

        ulong layerHash = 14695981039346656037UL;
        if (layers is not null)
        {
            foreach (HostBridge.GuestTextureComposite composite in layers)
            {
                layerHash = (layerHash ^ composite.Original ^ (composite.Overlay ? 1u : 0u) ^ (composite.Wildcard ? 2u : 0u)) * 1099511628211UL;
                foreach (HostBridge.GuestTextureLayer layer in composite.Layers)
                {
                    layerHash = (layerHash ^ layer.Texture) * 1099511628211UL;
                    layerHash = (layerHash ^ (uint)layer.Mode) * 1099511628211UL;
                    layerHash = (layerHash ^ System.BitConverter.SingleToUInt32Bits(layer.Weight)) * 1099511628211UL;
                    layerHash = (layerHash ^ (layer.HasTint ? layer.Tint : 0u)) * 1099511628211UL;
                    layerHash = (layerHash ^ System.BitConverter.SingleToUInt32Bits(layer.Brightness)) * 1099511628211UL;
                    layerHash = (layerHash ^ layer.Bump) * 1099511628211UL;
                    layerHash = (layerHash ^ layer.Spec) * 1099511628211UL;
                }
            }

            signature = (signature ^ layerHash) * 1099511628211UL;
        }

        if (tan != 0.5f)
            signature = (signature ^ System.BitConverter.SingleToUInt32Bits(tan)) * 1099511628211UL;

        if (_composedBySignature.TryGetValue(signature, out Mesh? known))
        {
            return known;
        }

        if (_composedKeyBySignature.TryGetValue(signature, out string? existingKey))
        {
            if (_composed.TryGetValue(existingKey, out Mesh? finished))
            {
                _composedBySignature[signature] = finished;
                return finished;
            }
            if (_compositeJobs.Contains(existingKey))
            {
                ++_awaitingBuild;
                return null;
            }
        }

        var paths = new List<string>(parts.Length);
        var hashes = new List<long>(parts.Length);
        foreach (uint part in parts)
        {
            if (Refii.Level.Engine_PropModelIndex.Resolve(
                    part, System.Array.Empty<string>()) is string path)
            {
                paths.Add(path);
                hashes.Add(part);
            }
            else
            {
                ++_compositePartsUnresolved;
            }
        }

        if (paths.Count == 0)
        {
            return null;
        }

        var key = new System.Text.StringBuilder(string.Join('|', paths));
        if (tan != 0.5f) key.Append("|tan").Append(System.BitConverter.SingleToUInt32Bits(tan).ToString("x8"));
        if (layers is not null && layers.Length != 0)
        {
            key.Append("|t").Append(layerHash.ToString("x16"));
        }

        Dictionary<uint, List<(string Path, float Weight)>>? targets = null;
        if (stated is not null && stated.Length != 0)
        {
            key.Append("|s").Append(statedHash.ToString("x16"));
            targets = new Dictionary<uint, List<(string Path, float Weight)>>();
            foreach (HostBridge.GuestPartMorph morph in stated)
            {
                var listed = new List<(string Path, float Weight)>(morph.Targets.Length);
                foreach ((uint model, float weight) in morph.Targets)
                {
                    if (Refii.Level.Engine_PropModelIndex.Resolve(
                            model, System.Array.Empty<string>()) is string target)
                    {
                        listed.Add((target, weight));
                    }
                    else
                    {
                        ++_compositePartsUnresolved;
                    }
                }

                targets[morph.BaseModel] = listed;
            }
        }

        string composedKey = key.ToString();
        _composedKeyBySignature[signature] = composedKey;
        if (_composed.TryGetValue(composedKey, out Mesh? cached))
        {
            _composedBySignature[signature] = cached;
            return cached;
        }

        // Not built yet. Queue it and draw nothing this frame; the completion stores it and the
        // next frame is a cache hit.
        ++_awaitingBuild;
        QueueCompositeBuild(composedKey, paths, hashes, layers, targets, tan);
        return null;
    }

    /// <summary>
    /// Resolves a model directly through <see cref="Refii.Level.Engine_PropStreamer.Resolve(string, out bool)"/>
    /// first so background entity workers share decoded meshes with the prop streamer and never hold
    /// Godot's internal <c>ResourceLoader</c> mutex while waiting on main-thread GPU uploads, falling
    /// back to <see cref="WorkerMeshLoads"/> when the bank loader must be queried directly.
    /// </summary>
    private static Mesh? LoadMesh(string path)
    {
        ArrayMesh? mesh = Refii.Level.Engine_PropStreamer.Resolve(path, out bool present);
        if (mesh is not null)
        {
            string fullPath = Refii.Models.Engine_BnkMeshLoader.PathPrefix + path;
            if (mesh.ResourcePath.Length == 0 && !ResourceLoader.HasCached(fullPath))
            {
                mesh.ResourcePath = fullPath;
            }
            return mesh;
        }

        if (present && Refii.Level.Engine_PropStreamer.IsHeaderOnly(path))
        {
            // Do NOT assign `ResourcePath` to transient empty stub meshes: multiple background entity
            // workers resolving the same header-only path (e.g. ESA_Rug_Worn_Large_V2.mdl) would
            // collide in Godot's global ResourceCache::set_path and log false cyclic-inclusion errors.
            return new ArrayMesh
            {
                ResourceName = path[(path.LastIndexOf('/') + 1)..],
            };
        }

        return null;
    }
    /// <summary>
    /// One part, blended with the targets the guest listed for it (<c>sub_82A48B90</c>).
    /// </summary>
    private static Mesh? LoadPart(string path, List<(string Path, float Weight)>? stated)
    {
        Mesh? part = LoadMesh(path);

        if (stated is null || part is not ArrayMesh own)
        {
            return part;
        }

        var listed = new List<(ArrayMesh Target, float Weight)>(stated.Count);
        foreach ((string target, float weight) in stated)
        {
            if (LoadMesh(target) is ArrayMesh mesh)
            {
                listed.Add((mesh, weight));
            }
        }

        return Refii.Hero.Engine_HeroMorph.Blend(own, listed);
    }

    /// <summary>One part loaded ahead of its assembly: the mesh, or what loading it threw.</summary>
    private readonly record struct PreloadedPart(
        Mesh? Mesh, System.Runtime.ExceptionServices.ExceptionDispatchInfo? Error);

    /// <summary>
    /// Every distinct part of one composite through <see cref="LoadPart"/>, side by side. The
    /// loads are independent (per-path locks in <see cref="LoadMesh"/>, the resource cache, a pure
    /// blend), so each result is the one the assembly's own serial ask would get; the assembly
    /// still consumes them in its own order. A throw is kept and rethrown where that ask was.
    /// </summary>
    private static Dictionary<string, PreloadedPart> PreloadParts(
        List<string> paths, System.Func<string, List<(string Path, float Weight)>?> stated)
    {
        var distinct = new List<string>(paths.Count);
        var seen = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (string path in paths)
        {
            if (path.Length != 0 && seen.Add(path))
            {
                distinct.Add(path);
            }
        }

        var loaded = new PreloadedPart[distinct.Count];
        System.Threading.Tasks.Parallel.For(0, distinct.Count, i =>
        {
            try
            {
                loaded[i] = new PreloadedPart(LoadPart(distinct[i], stated(distinct[i])), null);
            }
            catch (System.Exception e)
            {
                loaded[i] = new PreloadedPart(null, System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e));
            }
        });

        var byPath = new Dictionary<string, PreloadedPart>(distinct.Count, System.StringComparer.Ordinal);
        for (int i = 0; i < distinct.Count; i++)
        {
            byPath[distinct[i]] = loaded[i];
        }

        return byPath;
    }

    /// <summary>Builds one composite off this thread, once.</summary>
    private void QueueCompositeBuild(
        string key, List<string> paths, List<long> hashes,
        HostBridge.GuestTextureComposite[]? layers,
        Dictionary<uint, List<(string Path, float Weight)>>? targets, float tan)
    {
        // Already building, or the pipe is full and this retries next frame. NOT added to the
        // job set in the full case: leaving it out is what makes the retry possible.
        if (Refii.Core.Engine_RdHealth.IsDeviceLost || _retirementWorkers.Retired || _compositeJobs.Contains(key) || _inFlight >= InFlightLimit)
        {
            return;
        }

        _compositeJobs.Add(key);
        ++_inFlight;

        _retirementWorkers.TryQueue(() =>
        {
            ArrayMesh? assembled = null;
            int resolved = 0;
            int missing = 0;
            string? error = null;

            try
            {
                long assembleFrom = System.Diagnostics.Stopwatch.GetTimestamp();
                List<(string Path, float Weight)>? Stated(string path)
                {
                    int at = paths.IndexOf(path);
                    List<(string Path, float Weight)>? stated = null;
                    if (targets is not null && at >= 0)
                    {
                        targets.TryGetValue((uint)hashes[at], out stated);
                    }

                    return stated;
                }

                Dictionary<string, PreloadedPart> preloaded = PreloadParts(paths, Stated);
                assembled = Refii.Models.Engine_MdlComposite.Build(
                    paths,
                    path =>
                    {
                        // A path's first ask takes its preload; any later ask of the same path
                        // loads again, as every ask did before.
                        if (preloaded.Remove(path, out PreloadedPart part))
                        {
                            part.Error?.Throw();
                            return part.Mesh;
                        }

                        return LoadPart(path, Stated(path));
                    },
                    out resolved,
                    out missing);
                long textureFrom = System.Diagnostics.Stopwatch.GetTimestamp();

                if (assembled is not null && (tan != 0.5f || layers is { Length: > 0 }))
                {
                    Refii.Hero.Engine_HeroTextureMorph.ApplyTo(assembled,
                        layers ?? System.Array.Empty<HostBridge.GuestTextureComposite>(), tan);
                }

                Refii.Entities.Engine_LoadEntityBuilds.NoteComposite(
                    System.IO.Path.GetFileNameWithoutExtension(paths[0]) + "+" + (paths.Count - 1),
                    textureFrom - assembleFrom, System.Diagnostics.Stopwatch.GetTimestamp() - textureFrom);
            }
            catch (System.Exception e)
            {
                // CARRIED BACK, never left to the Task. An exception here does not stop the game:
                // it is stored in the Task and discarded unobserved, so the character would simply
                // never appear with nothing in the log to say why.
                // With where it was thrown: the message alone has named a fault and not its site.
                string[] trace = (e.StackTrace ?? string.Empty).Split('\n', System.StringSplitOptions.RemoveEmptyEntries);
                error = $"{e.GetType().Name}: {e.Message}" +
                    (trace.Length != 0 ? $" {trace[0].Trim()}" : string.Empty);
            }

            _retirementWorkers.TryPublish(() => _completions.Enqueue(() =>
            {
                _compositeJobs.Remove(key);
                --_inFlight;

                if (error is not null)
                {
                    GD.PushWarning($"[game-entities] composite build failed ({error}): {key}");

                    // A THROWN build is not an answer about the part list — the one seen was two
                    // workers racing on a shared table — so it is asked again, a bounded number of
                    // times; only then is the null cached like a list that does not assemble.
                    int failures = _compositeFailures.GetValueOrDefault(key) + 1;
                    _compositeFailures[key] = failures;
                    if (failures < CompositeBuildRetries)
                    {
                        return;
                    }
                }

                // Cached even when null, exactly as the synchronous path did: a part list whose
                // models do not assemble will not assemble on the next frame either.
                // The part hashes, aligned with the paths the assembly walked, so a surface's
                // part index resolves to the guest's built record (Engine_HiddenClusters).
                assembled?.SetMeta(Refii.Models.Engine_MdlComposite.PartHashesMeta, hashes.ToArray());
                _composed[key] = assembled;
                if (targets is not null)
                {
                    ++_compositesMorphed;
                }

                _compositePartsDrawn += resolved;
                _compositePartsMissing += missing;
            }));
        });
    }

    /// <summary>Thrown composite builds per part list, and how many are asked again before the null is cached.</summary>
    private readonly Dictionary<string, int> _compositeFailures = new();

    private const int CompositeBuildRetries = 3;

    /// <summary>Assembled composite meshes, keyed by their part list — a crowd shares parts.</summary>
    private readonly Dictionary<string, Mesh?> _composed = new();

    private int _composites;

    /// <summary>Entities drawn this tick from a multi-mesh appearance component (id 5).</summary>
    private int _multiMesh;

    /// <summary>Mesh records those components stated this tick.</summary>
    private int _multiMeshParts;

    private int _builtParts;

    private int _compositePartsDrawn;

    private int _compositePartsMissing;

    private int _compositePartsUnresolved;

    private Mesh? Resolve(uint modelHash)
    {
        if (_meshes.TryGetValue(modelHash, out Mesh? cached))
        {
            return cached;
        }

        // The index lookup stays here: it is a dictionary hit, and a hash that names no path is
        // an answer, not work. Cached as null so it is asked once.
        if (Refii.Level.Engine_PropModelIndex.Resolve(
                modelHash, System.Array.Empty<string>()) is not string path)
        {
            _meshes[modelHash] = null;
            return null;
        }

        // Fast-path: if the region's prop streamer already built and cached this model off-thread,
        // adopt the immutable ArrayMesh immediately on the main walk without spawning another job.
        if (Refii.Level.Engine_PropStreamer.TryPeek(path, out ArrayMesh? readyProp, out bool knownPropFailure) &&
            !knownPropFailure &&
            readyProp is not null &&
            readyProp.GetSurfaceCount() > 0 &&
            Refii.Models.Engine_ClassicMaterial.MeshSettled(readyProp))
        {
            string fullPath = Refii.Models.Engine_BnkMeshLoader.PathPrefix + path;
            if (readyProp.ResourcePath.Length == 0 && !ResourceLoader.HasCached(fullPath))
            {
                readyProp.ResourcePath = fullPath;
            }
            _meshes[modelHash] = readyProp;
            return readyProp;
        }

        QueueMeshBuild(modelHash, path);
        return null;
    }

    /// <summary>Loads one model off this thread, once.</summary>
    private void QueueMeshBuild(uint modelHash, string path)
    {
        if (Refii.Core.Engine_RdHealth.IsDeviceLost || _retirementWorkers.Retired || _meshJobs.Contains(modelHash) || _inFlight >= InFlightLimit)
        {
            return;
        }

        _meshJobs.Add(modelHash);
        ++_inFlight;

        _retirementWorkers.TryQueue(() =>
        {
            Mesh? mesh = null;
            string? error = null;

            try
            {
                long loadFrom = System.Diagnostics.Stopwatch.GetTimestamp();
                mesh = LoadMesh(path);
                Refii.Entities.Engine_LoadEntityBuilds.NoteMesh(
                    System.IO.Path.GetFileNameWithoutExtension(path), System.Diagnostics.Stopwatch.GetTimestamp() - loadFrom);
            }
            catch (System.Exception e)
            {
                error = $"{e.GetType().Name}: {e.Message}";
            }

            _retirementWorkers.TryPublish(() => _completions.Enqueue(() =>
            {
                _meshJobs.Remove(modelHash);
                --_inFlight;

                if (Refii.Core.Engine_RdHealth.IsDeviceLost)
                {
                    return;
                }

                if (error is not null)
                {
                    GD.PushWarning($"[game-entities] mesh load failed ({error}): {path}");
                    // A failed load is an answer: recorded so the entity is not re-queued every
                    // tick for the rest of the region, and so the release gate sees it settled.
                    _meshes[modelHash] = null;
                    return;
                }

                // A MESH WITH NO SURFACES IS NOT A MESH, and it is not null either.
                //
                // `Engine_BnkMeshLoader` hands back an empty `ArrayMesh` when a model is a stub —
                // a header whose body is in no mounted bank — because a loader that returns an
                // error makes Godot log a resource failure for something that is expected mid
                // level-change. The cost was paid here: the null check at the call site passed, a
                // node was created, and `Twins.Claim` hid the region's own copy for an entity
                // that draws nothing.
                //
                // NOT CACHED as a failure, and so not marked done either: the body pages in from
                // a streaming bank, so a later frame's ask can legitimately succeed. Only a
                // resolved, surfaced mesh is kept.
                if (mesh is not null && mesh.GetSurfaceCount() == 0)
                {
                    // Counted, so a stub that keeps coming back stops holding the level's
                    // release and re-asks on a slow cadence instead of every tick.
                    _stubReturns[modelHash] = _stubReturns.TryGetValue(modelHash, out int seen) ? seen + 1 : 1;
                    return;
                }

                _meshes[modelHash] = mesh;
            }));
        });
    }

    /// <summary>
    /// TELLS THE RENDERER HOW BIG THE CHARACTER ACTUALLY IS, so it stops culling live ones.
    ///
    /// A skinned <see cref="MeshInstance3D"/> is culled against its MESH's bounding box, and
    /// that box is the BIND pose — the extent of the character standing still in the shape the
    /// artist authored. Bones driven from outside, as these are, move the skin without the mesh
    /// resource ever hearing about it, so a character whose arm leaves the bind box has geometry
    /// outside the volume the renderer is testing. When the whole box leaves the frustum the
    /// character is dropped even though it is plainly on screen: it VANISHES.
    ///
    /// Nothing in our own bookkeeping can see that happen — the entity is still live, still
    /// drawn, still rigged, still posed, and every counter says so. That is why the vanishing
    /// showed up in the run and in none of the numbers.
    ///
    /// So state the extent rather than let it be inferred. The union of the mesh's own box and
    /// the live bone cloud is a real measurement of where this character is, not a guess, and it
    /// is only ever larger than what Godot would have assumed — a custom box that was too small
    /// would cull MORE, so the margin matters.
    /// </summary>
    private void StateVisibleExtent(DynamicEntityRecord rec, MeshInstance3D node, Refii.Entities.Engine_EntitySkeleton rig)
    {
        if (rec.Disarticulated is not null)
        {
            return;
        }

        int streak = rec.ExtentHeldStreak;
        int cadence = VisibleExtentCadence(streak, Refii.Entities.Engine_EntityHighlight.IsLit(node));
        if (!Due(rec.Address, cadence) || Refii.Entities.Engine_BodyVariants.SourceMesh(node) is not { } mesh)
        {
            return;
        }

        Aabb live = rig.Bounds(false);
        Aabb box = mesh.GetAabb().Merge(live).Grow(BoneSkinMargin);

        if (!box.Position.IsFinite() || !box.Size.IsFinite() || box.Size.Length() < 1e-3f)
        {
            return;
        }

        if (!mesh.GetAabb().Encloses(live))
        {
            ++_extentOverflow;
        }

        Aabb held = node.CustomAabb;
        if (held.Size.Length() > 1e-3f && held.Encloses(box) && box.Volume >= held.Volume * ExtentShrinkAt)
        {
            ++_extentHeld;
            rec.ExtentHeldStreak = streak + 1;
            return;
        }

        rec.ExtentHeldStreak = 0;
        Aabb stated = box.Grow(ExtentHysteresis);
        ++_extentStated;
        Refii.Core.Engine_InstanceUpdates.Note(Refii.Core.Engine_InstanceUpdates.Source.EntityExtent);
        node.CustomAabb = stated;

        if (Refii.Entities.Engine_ShadowProxy.ProxyOf(node) is { } proxy)
        {
            Refii.Core.Engine_InstanceUpdates.Note(Refii.Core.Engine_InstanceUpdates.Source.EntityExtent);
            proxy.CustomAabb = stated;
        }
        Refii.Entities.Engine_EntityHighlight.SyncBounds(node, stated);
    }

    private const int ExtentSettledRestateTicks = 300;

    /// <summary>Restates answered by the box already stated; see StateVisibleExtent.</summary>
    private int _extentHeld;

    /// <summary>Metres the stated box is grown past the pose, so a walk cycle stays inside it.</summary>
    private const float ExtentHysteresis = 0.15f;

    /// <summary>A pose box under this share of the stated box's volume restates it smaller.</summary>
    private const float ExtentShrinkAt = 0.5f;

    /// <summary>
    /// How far the skin can hang off the bones. A bone is a point; the flesh around it is not,
    /// and the bone cloud alone would still cut a shoulder off at the joint.
    /// </summary>
    private const float BoneSkinMargin = 0.35f;

    /// <summary>Half a second at 60fps. The box bounds the pose; it need not track it.</summary>
    private const int ExtentRestateTicks = 30;

    /// <summary>Fast restate cadence for actively highlighted entities during lunges/swings.</summary>
    public const int ExtentHighlightedRestateTicks = 4;

    /// <summary>Whether a rig should be treated as in-view for bone posing this tick.</summary>
    public static bool ShouldPoseInView(bool principal, bool highlighted, bool viewVisible) =>
        principal || highlighted || viewVisible;

    /// <summary>Restate cadence for visible extent bounds; lit entities refresh quickly during leaps/swings.</summary>
    public static int VisibleExtentCadence(int heldStreak, bool highlighted) =>
        highlighted ? ExtentHighlightedRestateTicks : (heldStreak >= 2 ? ExtentSettledRestateTicks : ExtentRestateTicks);

    private int _extentStated;

    private int _extentOverflow;

    /// <summary>
    /// DOES A CHARACTER FACE THE WAY IT WALKS?
    ///
    /// The conversion chain cannot answer whether the facing is RIGHT, only whether it is
    /// applied consistently — and it is: the rendered forward works out to
    /// <c>N·R·M⁻¹ · M(0,1,0) = N(guest forward)</c> algebraically, so the maths will always
    /// agree with itself no matter how wrong the input is. Settling it needs a reference the
    /// pipeline does not produce.
    ///
    /// Walking is that reference. People walk forwards, so over any distance the direction of
    /// travel IS the facing, and it is measured from positions alone — no rotation, no basis,
    /// no convention. If the two agree the facing is right and the fault is elsewhere; if they
    /// sit at a constant offset, that offset is the bug and its VALUE names the fix: 180° is a
    /// forward/back flip, ±90° is an axis convention, and a uniform spread is the facing not
    /// tracking at all.
    ///
    /// The model's own forward is +Y, measured from the `.mdl` rather than assumed:
    /// `Carry_SheathWeaponFront_DummyObject` sits at y=+0.1116 and `...Back...` at y=-0.1023 on
    /// the same spine bone. In mesh space that is <c>M(0,1,0) = (0, 0, -1)</c>.
    /// </summary>
    private void SampleFacing(DynamicEntityRecord rec, MeshInstance3D node, Quaternion rotation)
    {
        Vector3 here = node.Transform.Origin;
        if (!rec.HasLastObservedPosition)
        {
            rec.LastObservedPosition = here;
            rec.HasLastObservedPosition = true;
            return;
        }

        Vector3 last = rec.LastObservedPosition;
        rec.LastObservedPosition = here;

        // DID THIS ENTITY TELEPORT? The measurement that separates a torn read from a rate.
        //
        // We sample guest memory from Godot's thread while the guest simulates on its own,
        // unlocked, so a read can splice bytes from either side of a write. A torn float is
        // usually enormous, which puts the character out of the frustum for one frame and reads
        // as it VANISHING — the same symptom the culling box also produces, from a completely
        // different cause, which is why guessing between them was never going to work.
        //
        // A walking character covers ~0.025 per frame. Anything past this is a teleport: either
        // a genuine one (a door, a cutscene — rare, and they exist) or a torn read. If the count
        // is zero the reads are coherent and the jitter is purely the two clocks beating against
        // each other, which needs interpolation and NOT locking. If it is large, the reads
        // themselves are the fault and interpolating them would only smear the garbage.
        float jump = (here - last).Length();
        if (jump > TeleportThreshold)
        {
            ++_positionJumps;
            if (jump > _worstJump)
            {
                _worstJump = jump;
            }
        }

        ++_positionSamples;

        // ONLY A CHARACTER THAT IS ACTUALLY WALKING CAN TESTIFY, and the threshold decides
        // whether that is true. The first version used 0.004 per frame; a person walking at
        // ~1.4 m/s at 60fps covers 0.023, so that admitted samples six times smaller than a
        // stride — standing jitter, turning on the spot, physics settling — and every one of
        // those has a travel direction that means nothing. Half the first run's samples landed
        // off-axis and it was impossible to say whether that was a real defect or the noise
        // floor. A walker moves at least this far.
        Vector3 travel = here - last;
        travel.Y = 0f;
        if (travel.Length() < 0.015f)
        {
            return;
        }

        // KEPT RAW as well as flattened. Zeroing Y before printing would hide the one case the
        // numbers most need to distinguish — a basis that sends the model's forward somewhere
        // VERTICAL, whose horizontal remainder is then whatever noise is left over.
        Vector3 rawForward = node.Transform.Basis * new Vector3(0f, 0f, -1f);
        Vector3 forward = rawForward;
        forward.Y = 0f;
        if (forward.Length() < 1e-4f)
        {
            return;
        }

        float degrees = Mathf.RadToDeg(
            travel.Normalized().SignedAngleTo(forward.Normalized(), Vector3.Up));

        ++_facingSamples;
        _facingSum += degrees;

        // Bucketed as well as averaged, because a mean of zero is produced BOTH by a facing
        // that is correct and by one that is uniformly wrong in both directions. The buckets
        // tell those apart.
        int bucket = (int)Mathf.Round(Mathf.PosMod(degrees, 360f) / 90f) % 4;
        ++_facingBuckets[bucket];

        // SPLIT BY KIND, because the guest has more than one orientation source and a mixture
        // averages into nonsense. `sub_82211110` tries the Havok phantom first, then the
        // component's own cache at +0xE0, then the delegate chain — and a previous defect in
        // exactly this area had chickens turning correctly while every human faced one way. If
        // one kind is clean and the other is not, that names the source; if both look the same,
        // the fault is common to all of them and the source is not the question.
        //
        // Composite characters are the ones assembled from morph parts and carry no mesh
        // resource name, which is the cheapest discriminator available here and happens to
        // separate the humans from the animals and props almost exactly.
        bool composite = Refii.Entities.Engine_BodyVariants.SourceMesh(node) is not ArrayMesh named || named.ResourceName.Length == 0;
        int[] buckets = composite ? _facingBucketsComposite : _facingBucketsNamed;
        ++buckets[bucket];

        // THE RAW PAIRS, because a histogram cannot name a RELATIONSHIP.
        //
        // 21% on target with 43% at 180° and 28% at 90° is not a fixed convention error — a
        // constant offset would pile into one bucket. A spread like that is what an
        // input-DEPENDENT error looks like, and the candidates are distinguishable only by
        // seeing the two angles side by side:
        //
        //   facing ==  travel          -> right
        //   facing == -travel          -> the rotation is INVERTED (a transposed basis)
        //   facing ==  travel + k*90   -> an axis convention, and k names it
        //   facing ==  2*travel        -> the rotation is applied twice
        //   no relation at all         -> we are reading something that is not the facing
        //
        // A dozen pairs settle which. Capped, because this is a work-list and not telemetry.
        if (_facingPairs < FacingPairLimit)
        {
            ++_facingPairs;
            float travelYaw = Mathf.RadToDeg(
                Vector3.Forward.SignedAngleTo(travel.Normalized(), Vector3.Up));
            float facingYaw = Mathf.RadToDeg(
                Vector3.Forward.SignedAngleTo(forward.Normalized(), Vector3.Up));
            // THE INPUT AS WELL AS THE OUTPUT. `facing` came back as exactly 0.0° on every
            // sample, which no real rotation can produce through this basis — even identity
            // renders 180° — so either the quaternion is degenerate or my reading of the basis
            // is wrong. Printing the quaternion, its length and the forward vector settles
            // which without another round of algebra: a zero/near-zero |q| is the degenerate
            // branch, a unit |q| with a constant forward means the basis is at fault.
            float length = Mathf.Sqrt((rotation.X * rotation.X) + (rotation.Y * rotation.Y) +
                (rotation.Z * rotation.Z) + (rotation.W * rotation.W));

            GD.Print($"    [facing] 0x{rec.Address:X8} travel={travelYaw,7:0.#}°  " +
                $"facing={facingYaw,7:0.#}°  diff={degrees,7:0.#}°  " +
                $"q=({rotation.X:0.###},{rotation.Y:0.###},{rotation.Z:0.###},{rotation.W:0.###}) " +
                $"|q|={length:0.###}  " +
                $"fwd=({rawForward.X:0.##},{rawForward.Y:0.##},{rawForward.Z:0.##})  " +
                $"{(composite ? "composite" : "single")}");
        }
    }

    /// <summary>
    /// Samples the guest's own simulation clock against the frame we are about to draw.
    ///
    /// THE JITTER QUESTION, MEASURED RATHER THAN ARGUED. The guest advances on a clock we do
    /// not drive — `sub_82276D10` schedules a fixed 30 Hz step against the wall clock, with a
    /// game tick every second one — and Godot presents on vsync. Two unlocked clocks means a
    /// state is shown for a VARYING number of frames even when every individual sample is
    /// perfectly correct, and that unevenness is what a character walking in a straight line
    /// looks like when it stutters.
    ///
    /// WHAT THIS COUNTS, PRECISELY, BECAUSE IT IS NOT THE POSE RATE. `dword_83319650` is
    /// bumped only by `sub_821D4628` and `sub_823D9898`, and `sub_82275F68` under them divides
    /// its delta by 15.0 — so this is the 15 Hz GAME tick. Bone poses are driven from the
    /// other world-advance path, `sub_822AF5D8` -> `sub_82278C20` -> `sub_8220D1B8` ->
    /// `sub_82204FF0`, which runs at 30 Hz and never touches this counter. So the histogram
    /// below describes the game tick against the display, NOT animation judder, and reading it
    /// as the latter would be the same mistake as comparing a raw count to a deduplicated one.
    ///
    /// It is still worth having: it is the only direct statement of whether the guest is
    /// keeping its intended schedule at all, and a guest that has fallen off 15 Hz is a
    /// different problem from one whose clock merely disagrees with ours.
    ///
    /// Deliberately a run total: the beat is a property of the two rates and takes seconds of
    /// frames to show up, so a per-frame reset would report noise.
    /// </summary>



    private bool Place(DynamicEntityRecord rec, MeshInstance3D node, Transform3D drawn)
    {
        if (rec.HasDrawn && ReferenceEquals(rec.Node, node) && rec.DrawnTransform.IsEqualApprox(drawn))
        {
            return false;
        }

        Refii.Core.Engine_InstanceUpdates.Note(Refii.Core.Engine_InstanceUpdates.Source.EntityTransform);
        node.Transform = drawn;
        rec.DrawnTransform = drawn;
        rec.HasDrawn = true;
        Refii.Entities.Engine_ShadowSkeletons.Placed(node);
        return true;
    }

    /// <summary>The hero's newest stated position in Godot space; null before the first walk.</summary>
    public static Vector3? HeroPosition { get; private set; }

    /// <summary>
    /// Player two's newest stated position in Godot space (the co-op partner, local or online);
    /// null without one. The other principal's counterpart of <see cref="HeroPosition"/>.
    /// </summary>
    public static Vector3? PlayerTwoPosition { get; private set; }

    /// <summary>
    /// The light zone player two's view stands in: player two's own on split screen, else the
    /// hero's (one view). Read once a guest frame.
    /// </summary>
    public static uint SecondViewZone { get; private set; } = Refii.Models.Engine_ClassicZones.Outdoors;

    /// <summary>The same position in the GUEST's own space, for readers that reproduce the guest's
    /// arithmetic on it — the world map's minimap among them.</summary>
    public static Vector3? HeroGuestPosition { get; private set; }

    /// <summary>The hero's stated rotation in the guest's space, beside the position.</summary>
    public static Quaternion? HeroGuestRotation { get; private set; }

    /// <summary>Active dynamic character positions from the last walk that can cast dynamic shadows.</summary>
    private static readonly List<Vector3> _dynamicCasterPositions = new();

    /// <summary>Active dynamic character guest addresses from the last walk for display-rate volumetric capsule snapshots.</summary>
    private static readonly List<uint> _dynamicCasterAddresses = new();

    /// <summary>Cached local AABBs by Mesh instance ID so display-rate capsule snapshots avoid repeated C++ GetAabb() calls.</summary>
    private readonly Dictionary<ulong, Aabb> _meshAabbCache = new();

    /// <summary>
    /// Emits up to <paramref name="dst"/>.Length world-space soft volumetric shadow capsules for
    /// visible dynamic characters within <paramref name="maxDistance"/> of <paramref name="eye"/>,
    /// reading display-rate interpolated transforms from <c>_written</c> with zero per-entity C++ interop.
    /// </summary>
    public static int SnapshotVolumetricCasters(
        Vector3 eye,
        float maxDistance,
        System.Span<Refii.Lighting.Engine_VolumetricLightShafts.VolumetricCapsule> dst)
    {
        if (dst.IsEmpty || maxDistance <= 0f)
        {
            return 0;
        }

        GameEntities? self = Current;
        if (self is null || !GodotObject.IsInstanceValid(self) || !self.Visible)
        {
            if (HeroPosition.HasValue && HeroPosition.Value.DistanceSquaredTo(eye) <= maxDistance * maxDistance)
            {
                Vector3 h = HeroPosition.Value;
                dst[0] = new Refii.Lighting.Engine_VolumetricLightShafts.VolumetricCapsule(
                    SegA: h + new Vector3(0f, 0.30f, 0f),
                    Radius: 0.28f,
                    SegB: h + new Vector3(0f, 1.65f, 0f),
                    Feather: 0.14f);
                return 1;
            }

            return 0;
        }

        return self.SnapshotVolumetricCastersCore(eye, maxDistance, dst);
    }

    private int SnapshotVolumetricCastersCore(
        Vector3 eye,
        float maxDistance,
        System.Span<Refii.Lighting.Engine_VolumetricLightShafts.VolumetricCapsule> dst)
    {
        Transform3D toWorld = IsInsideTree() ? GlobalTransform : Transform;
        float maxDistSq = maxDistance * maxDistance;
        int outCount = 0;

        // Pass 0: Principals first (Hero, PlayerTwo, Dog) so they always claim capsule slots.
        // Pass 1: Remaining visible NPCs/creatures from _dynamicCasterAddresses.
        for (int pass = 0; pass < 2 && outCount < dst.Length; pass++)
        {
            for (int i = 0; i < _dynamicCasterAddresses.Count && outCount < dst.Length; i++)
            {
                uint addr = _dynamicCasterAddresses[i];
                bool isHeroOrP2 = addr != 0u && (addr == _principals.Hero || addr == _principals.One || addr == _principals.Two);
                bool isDog = addr != 0u && addr == _principals.Dog;
                bool isPrincipal = isHeroOrP2 || isDog;
                if ((pass == 0) != isPrincipal)
                {
                    continue;
                }

                if (!isPrincipal &&
                    _entities.TryGetValue(addr, out DynamicEntityRecord? visRec) &&
                    visRec.OracleSlot >= 0 &&
                    Refii.Core.Engine_VisibilityOracle.Query(visRec.OracleSlot) == Refii.Core.Engine_VisibilityOracle.VisibilityTier.Occluded)
                {
                    continue;
                }

                if (!_entities.TryGetValue(addr, out DynamicEntityRecord? rec) ||
                    !rec.HasDrawn ||
                    rec.Node is not { } drawnNode)
                {
                    continue;
                }

                Transform3D world = toWorld * rec.DrawnTransform;
                Vector3 origin = world.Origin;
                if (!origin.IsFinite() || origin.DistanceSquaredTo(eye) > maxDistSq)
                {
                    continue;
                }

                Vector3 scale = rec.DrawnTransform.Basis.Scale.Abs();
                Aabb localBox;
                if (rec.HasCachedLocalAabb)
                {
                    localBox = rec.CachedLocalAabb;
                }
                else
                {
                    localBox = new Aabb(new Vector3(-0.3f, 0f, -0.3f), new Vector3(0.6f, 1.8f, 0.6f));
                    if (GodotObject.IsInstanceValid(drawnNode) && drawnNode.Mesh is { } mesh)
                    {
                        ulong meshId = mesh.GetInstanceId();
                        if (!_meshAabbCache.TryGetValue(meshId, out localBox))
                        {
                            localBox = mesh.GetAabb();
                            if (!localBox.Position.IsFinite() || !localBox.Size.IsFinite() || localBox.Size.LengthSquared() < 1e-4f)
                            {
                                localBox = new Aabb(new Vector3(-0.3f, 0f, -0.3f), new Vector3(0.6f, 1.8f, 0.6f));
                            }

                            _meshAabbCache[meshId] = localBox;
                        }
                    }

                    rec.CachedLocalAabb = localBox;
                    rec.HasCachedLocalAabb = true;
                }

                Vector3 size = (localBox.Size * scale).Abs();
                float height = System.Math.Clamp(localBox.End.Y * scale.Y, 0.35f, 5.5f);
                Vector3 up = world.Basis.Y.Normalized();
                Vector3 right = world.Basis.X.Normalized();
                Vector3 forward = world.Basis.Z.Normalized();

                if (isHeroOrP2)
                {
                    // Articulated torso+head capsule plus lower-body stride volume.
                    float rTorso = System.Math.Clamp(System.MathF.Min(size.X, size.Z) * 0.28f, 0.22f, 0.38f);
                    dst[outCount++] = new Refii.Lighting.Engine_VolumetricLightShafts.VolumetricCapsule(
                        SegA: origin + (up * (height * 0.36f)),
                        Radius: rTorso,
                        SegB: origin + (up * System.MathF.Max(height - 0.14f, 0.75f)),
                        Feather: rTorso * 0.48f);

                    if (outCount + 1 < dst.Length)
                    {
                        float rLeg = rTorso * 0.58f;
                        Vector3 hipOffset = right * (rTorso * 0.42f);
                        dst[outCount++] = new Refii.Lighting.Engine_VolumetricLightShafts.VolumetricCapsule(
                            SegA: origin + hipOffset + (up * 0.12f),
                            Radius: rLeg,
                            SegB: origin + hipOffset + (up * (height * 0.48f)),
                            Feather: rLeg * 0.50f);
                        dst[outCount++] = new Refii.Lighting.Engine_VolumetricLightShafts.VolumetricCapsule(
                            SegA: origin - hipOffset + (up * 0.12f),
                            Radius: rLeg,
                            SegB: origin - hipOffset + (up * (height * 0.48f)),
                            Feather: rLeg * 0.50f);
                    }
                }
                else if (isDog || size.Z > size.Y * 1.18f)
                {
                    // Quadruped horizontal spine capsule.
                    float bodyRadius = System.Math.Clamp(height * 0.32f, 0.16f, 0.48f);
                    float halfLen = System.Math.Clamp(size.Z * 0.34f, 0.20f, 1.20f);
                    Vector3 center = origin + (up * (height * 0.55f));
                    dst[outCount++] = new Refii.Lighting.Engine_VolumetricLightShafts.VolumetricCapsule(
                        SegA: center - (forward * halfLen),
                        Radius: bodyRadius,
                        SegB: center + (forward * halfLen),
                        Feather: bodyRadius * 0.50f);
                }
                else
                {
                    // Biped NPC / creature vertical body capsule.
                    float rBody = System.Math.Clamp(System.MathF.Min(size.X, size.Z) * 0.30f, 0.20f, 0.65f);
                    dst[outCount++] = new Refii.Lighting.Engine_VolumetricLightShafts.VolumetricCapsule(
                        SegA: origin + (up * (rBody * 0.85f)),
                        Radius: rBody,
                        SegB: origin + (up * System.MathF.Max(height - (rBody * 0.50f), rBody + 0.20f)),
                        Feather: rBody * 0.48f);
                }
            }
        }

        if (outCount == 0 && HeroPosition.HasValue && HeroPosition.Value.DistanceSquaredTo(eye) <= maxDistSq)
        {
            Vector3 h = HeroPosition.Value;
            dst[outCount++] = new Refii.Lighting.Engine_VolumetricLightShafts.VolumetricCapsule(
                SegA: h + new Vector3(0f, 0.30f, 0f),
                Radius: 0.28f,
                SegB: h + new Vector3(0f, 1.65f, 0f),
                Feather: 0.14f);
        }

        return outCount;
    }

    /// <summary>
    /// Whether any dynamic character caster (hero, companion dog, moving/visible NPC) is within
    /// reach (<paramref name="radius"/> + 1.5m) of the given position. Used by the shadow budget to avoid
    /// allocating dynamic shadow passes for lights illuminating empty areas.
    /// </summary>
    public static bool HasDynamicCasterNear(Vector3 position, float radius)
    {
        float reach = radius + 1.5f;
        float reachSq = reach * reach;
        if (HeroPosition.HasValue && position.DistanceSquaredTo(HeroPosition.Value) <= reachSq)
        {
            return true;
        }

        // Fallback if no entities walked yet (e.g. headless tests)
        if (_dynamicCasterPositions.Count == 0 && !HeroPosition.HasValue)
        {
            return true;
        }

        for (int i = 0; i < _dynamicCasterPositions.Count; i++)
        {
            if (position.DistanceSquaredTo(_dynamicCasterPositions[i]) <= reachSq)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Copies up to <paramref name="dst"/>.Length world-space character samples (stable guest entity ID,
    /// world position, and drawn horizontal forward vector) within <paramref name="maxDistance"/> of
    /// <paramref name="eye"/> for interactive water wakes with zero heap allocations or C++ interop.
    /// </summary>
    public static int CopyNearbyWaders(Vector3 eye, float maxDistance, System.Span<Refii.Level.WaderSample> dst)
    {
        if (dst.IsEmpty || maxDistance <= 0f)
        {
            return 0;
        }

        float maxSq = maxDistance * maxDistance;
        int count = 0;

        static void TryAdd(
            Refii.Level.WaderSample candidate,
            Vector3 eyePos,
            float maxDistSq,
            System.Span<Refii.Level.WaderSample> outSpan,
            ref int outCount,
            float minXzSepSq)
        {
            Vector3 pos = candidate.Position;
            if (outCount >= outSpan.Length || !pos.IsFinite() || pos.DistanceSquaredTo(eyePos) > maxDistSq)
            {
                return;
            }

            for (int k = 0; k < outCount; k++)
            {
                if (candidate.Id != 0u && outSpan[k].Id == candidate.Id)
                {
                    return;
                }

                float dx = outSpan[k].Position.X - pos.X;
                float dz = outSpan[k].Position.Z - pos.Z;
                if (((dx * dx) + (dz * dz)) < minXzSepSq)
                {
                    return;
                }
            }

            outSpan[outCount++] = candidate;
        }

        GameEntities? self = Current;
        if (self is not null && GodotObject.IsInstanceValid(self) && self.Visible && self._entities.Count > 0)
        {
            Transform3D toWorld = self.IsInsideTree() ? self.GlobalTransform : self.Transform;

            static void TryAddWritten(
                uint addr,
                GameEntities entities,
                in Transform3D worldXform,
                Vector3 eyePos,
                float maxDistSq,
                System.Span<Refii.Level.WaderSample> outSpan,
                ref int outCount)
            {
                if (addr != 0u &&
                    entities._entities.TryGetValue(addr, out DynamicEntityRecord? rec) &&
                    rec.HasDrawn)
                {
                    Transform3D world = worldXform * rec.DrawnTransform;
                    Vector3 fwd3 = -world.Basis.Column2;
                    var fwdXz = new Vector2(fwd3.X, fwd3.Z);
                    if (!fwdXz.IsFinite() || fwdXz.LengthSquared() < 1e-6f)
                    {
                        fwdXz = Vector2.Zero;
                    }
                    else
                    {
                        fwdXz = fwdXz.Normalized();
                    }

                    TryAdd(new Refii.Level.WaderSample(addr, world.Origin, fwdXz), eyePos, maxDistSq, outSpan, ref outCount, 0.09f);
                }
            }

            TryAddWritten(self._principals.Hero, self, toWorld, eye, maxSq, dst, ref count);
            TryAddWritten(self._principals.One, self, toWorld, eye, maxSq, dst, ref count);
            TryAddWritten(self._principals.Two, self, toWorld, eye, maxSq, dst, ref count);
            TryAddWritten(self._principals.Dog, self, toWorld, eye, maxSq, dst, ref count);

            for (int i = 0; i < _dynamicCasterAddresses.Count && count < dst.Length; i++)
            {
                TryAddWritten(_dynamicCasterAddresses[i], self, toWorld, eye, maxSq, dst, ref count);
            }
        }

        if (HeroPosition is { } hero)
        {
            Vector2 heroFwd = Vector2.Zero;
            if (HeroGuestRotation is { } q)
            {
                Vector3 fwd3 = -ToGodot(Vector3.Zero, q).Basis.Column2;
                var rawXz = new Vector2(fwd3.X, fwd3.Z);
                if (rawXz.IsFinite() && rawXz.LengthSquared() > 1e-6f)
                {
                    heroFwd = rawXz.Normalized();
                }
            }

            uint heroId = self?._principals.Hero ?? 1u;
            TryAdd(new Refii.Level.WaderSample(heroId, hero, heroFwd), eye, maxSq, dst, ref count, 0.36f);
        }

        if (PlayerTwoPosition is { } p2)
        {
            uint p2Id = self?._principals.Two ?? 2u;
            TryAdd(new Refii.Level.WaderSample(p2Id, p2, Vector2.Zero), eye, maxSq, dst, ref count, 0.36f);
        }

        return count;
    }

    /// <summary>
    /// Copies up to <paramref name="dst"/>.Length world-space character origins within
    /// <paramref name="maxDistance"/> of <paramref name="eye"/> (hero, player two, dog, and active NPCs)
    /// for interactive water wake ripples with zero heap allocations or C++ interop.
    /// </summary>
    public static int CopyNearbyWaderPositions(Vector3 eye, float maxDistance, System.Span<Vector3> dst)
    {
        if (dst.IsEmpty || maxDistance <= 0f)
        {
            return 0;
        }

        float maxSq = maxDistance * maxDistance;
        int count = 0;

        static void TryAdd(Vector3 candidate, Vector3 eyePos, float maxDistSq, System.Span<Vector3> outSpan, ref int outCount, float minSepSq)
        {
            if (outCount >= outSpan.Length || !candidate.IsFinite() || candidate.DistanceSquaredTo(eyePos) > maxDistSq)
            {
                return;
            }

            for (int k = 0; k < outCount; k++)
            {
                if (outSpan[k].DistanceSquaredTo(candidate) < minSepSq)
                {
                    return;
                }
            }

            outSpan[outCount++] = candidate;
        }

        GameEntities? self = Current;
        if (self is not null && GodotObject.IsInstanceValid(self) && self.Visible && self._entities.Count > 0)
        {
            Transform3D toWorld = self.IsInsideTree() ? self.GlobalTransform : self.Transform;

            static void TryAddWritten(
                uint addr,
                GameEntities entities,
                in Transform3D worldXform,
                Vector3 eyePos,
                float maxDistSq,
                System.Span<Vector3> outSpan,
                ref int outCount)
            {
                if (addr != 0u &&
                    entities._entities.TryGetValue(addr, out DynamicEntityRecord? rec) &&
                    rec.HasDrawn)
                {
                    Vector3 worldPos = (worldXform * rec.DrawnTransform).Origin;
                    TryAdd(worldPos, eyePos, maxDistSq, outSpan, ref outCount, 0.09f);
                }
            }

            TryAddWritten(self._principals.Hero, self, toWorld, eye, maxSq, dst, ref count);
            TryAddWritten(self._principals.One, self, toWorld, eye, maxSq, dst, ref count);
            TryAddWritten(self._principals.Two, self, toWorld, eye, maxSq, dst, ref count);
            TryAddWritten(self._principals.Dog, self, toWorld, eye, maxSq, dst, ref count);

            for (int i = 0; i < _dynamicCasterAddresses.Count && count < dst.Length; i++)
            {
                TryAddWritten(_dynamicCasterAddresses[i], self, toWorld, eye, maxSq, dst, ref count);
            }
        }

        if (HeroPosition is { } hero)
        {
            TryAdd(hero, eye, maxSq, dst, ref count, 0.25f);
        }

        if (PlayerTwoPosition is { } p2)
        {
            TryAdd(p2, eye, maxSq, dst, ref count, 0.25f);
        }

        for (int i = 0; i < _dynamicCasterPositions.Count && count < dst.Length; i++)
        {
            TryAdd(_dynamicCasterPositions[i], eye, maxSq, dst, ref count, 0.25f);
        }

        return count;
    }

    /// <summary>Every walked entity's stated position in the guest's space, by address, from the
    /// last walk — for the readers that plot an entity the guest names (the minimap's dog and
    /// quest markers).</summary>
    public static bool TryGuestPosition(uint address, out Vector3 position)
    {
        if (Current is { } current &&
            current._entities.TryGetValue(address, out DynamicEntityRecord? rec) &&
            rec.HasUsablePlacement)
        {
            position = rec.Position;
            return true;
        }
        position = default;
        return false;
    }

    public static bool TryGuestRotation(uint address, out Quaternion rotation)
    {
        if (Current is { } current &&
            current._entities.TryGetValue(address, out DynamicEntityRecord? rec) &&
            rec.HasUsablePlacement)
        {
            rotation = rec.Rotation;
            return true;
        }
        rotation = Quaternion.Identity;
        return false;
    }

    /// <summary>The guest's sim tick as of this frame's walk, read once.</summary>
    private uint _tickNow;

    private void ResampleAnimation()
    {
        ReadPoseViews();
        Transform3D toWorld = GlobalTransform;

        _arrivedRecords.Clear();
        for (int i = 0; i < _reblending.Count; ++i)
        {
            DynamicEntityRecord rec = _reblending[i];
            if (rec.Skeleton is not { } rig ||
                rig.IsSettled ||
                rec.Disarticulated is not null ||
                rec.PendingCrumble is not null)
            {
                _arrivedRecords.Add(rec);
                continue;
            }

            if (InViewForRepose(rec, toWorld))
            {
                rig.Reblend();
                if (rig.IsSettled)
                {
                    _arrivedRecords.Add(rec);
                }
            }
        }

        for (int i = 0; i < _arrivedRecords.Count; ++i)
        {
            DynamicEntityRecord.RemoveReblending(_reblending, _arrivedRecords[i]);
        }

        _arrivedRecords.Clear();
        for (int i = 0; i < _animating.Count; ++i)
        {
            DynamicEntityRecord rec = _animating[i];
            if (rec.Skeleton is not { } rig ||
                !InViewForRepose(rec, toWorld))
            {
                continue;
            }

            Refii.Animations.Engine_ClipAnimator animator = ClipAnimatorFor(rec, rig);
            if (animator.WroteThisFrame)
            {
                continue;
            }

            if (animator.Begin(rec.Address, writeBones: true, out bool fold))
            {
                if (animator.IsSettled)
                {
                    _arrivedRecords.Add(rec);
                }
                else if (fold)
                {
                    _poseBatch.Add(animator);
                }
            }
        }

        for (int i = 0; i < _arrivedRecords.Count; ++i)
        {
            DynamicEntityRecord.RemoveAnimating(_animating, _arrivedRecords[i]);
        }

        _poseBatch.Finish();

        if (_disarticulatedList.Count > 0)
        {
            _arrivedRecords.Clear();
            ulong currentFrame = Refii.Core.Engine_ProcessFrame.Current;
            for (int i = 0; i < _disarticulatedList.Count; ++i)
            {
                DynamicEntityRecord rec = _disarticulatedList[i];
                if (rec.Disarticulated is not { } shatter ||
                    rec.Node is not { } node ||
                    rec.Skeleton is not { } rig ||
                    !GodotObject.IsInstanceValid(node))
                {
                    _arrivedRecords.Add(rec);
                    continue;
                }

                if (shatter.ReassemblyFinished)
                {
                    continue;
                }

                if (shatter.LastSteppedFrame != currentFrame)
                {
                    Transform3D entityWorld = node.IsInsideTree() ? node.GlobalTransform : toWorld * node.Transform;
                    shatter.Step(_lastFrameDelta, entityWorld, SampleActiveGround, default, 0);
                    shatter.LastSteppedFrame = currentFrame;
                    rig.ApplyModelSpacePoses(shatter.ModelPoses);
                    Refii.Entities.Engine_CorpseManager.SyncDisarticulatedBounds(node, shatter, entityWorld);
                }
            }

            for (int i = 0; i < _arrivedRecords.Count; ++i)
            {
                ReleaseDisarticulated(_arrivedRecords[i]);
            }
        }
    }

    private static bool SampleActiveGround(Vector3 worldPos, out Vector3 contactPos, out Vector3 contactNormal)
    {
        Refii.Level.Engine_SkyEnvironmentNode? sky = Refii.Level.Engine_SkyEnvironmentNode.Current;
        if (sky?.InteractionGround is not { } ground || sky.GetParent() is not Node3D regionRoot)
        {
            contactPos = default;
            contactNormal = Vector3.Up;
            return false;
        }

        Transform3D worldFromGround = regionRoot.GlobalTransform;
        Vector3 local = worldFromGround.AffineInverse() * worldPos;
        if (!ground.TryHeight(local.X, local.Z, out float h))
        {
            contactPos = default;
            contactNormal = Vector3.Up;
            return false;
        }

        contactPos = worldFromGround * new Vector3(local.X, h, local.Z);
        const float eps = 0.25f;
        if (ground.TryHeight(local.X - eps, local.Z, out float hx0) &&
            ground.TryHeight(local.X + eps, local.Z, out float hx1) &&
            ground.TryHeight(local.X, local.Z - eps, out float hz0) &&
            ground.TryHeight(local.X, local.Z + eps, out float hz1))
        {
            var localNormal = new Vector3(hx0 - hx1, 2f * eps, hz0 - hz1);
            Vector3 worldNormal = worldFromGround.Basis * localNormal;
            contactNormal = worldNormal.IsFinite() && worldNormal.LengthSquared() > 1e-6f
                ? worldNormal.Normalized()
                : Vector3.Up;
        }
        else
        {
            contactNormal = Vector3.Up;
        }

        return true;
    }

    /// <summary>Rigs whose pose is due this frame (Engine_ClipAnimator.PoseBatch).</summary>
    private readonly Refii.Animations.Engine_ClipAnimator.PoseBatch _poseBatch = new();

    /// <summary>The walk's posed rigs, for the readers that need their finished pose.</summary>
    private readonly List<DynamicEntityRecord> _afterPose = new();

    /// <summary>The hero's light zone as of the latest walk, for building-boundary occlusion.</summary>
    private uint _heroZone = Refii.Models.Engine_ClassicZones.Outdoors;

    /// <summary>
    /// The light zone of the player looking through the second view as of the latest walk: player
    /// two's on split screen, else the hero's.
    /// </summary>
    private uint _secondViewZone = Refii.Models.Engine_ClassicZones.Outdoors;

    private bool IsAnyViewOutdoorsInSunlight() =>
        Refii.Lighting.Engine_LevelLighting.SunFarDepth > 0f &&
        !Refii.Lighting.Engine_LightingFrame.CurrentInterior &&
        (!Refii.Lighting.Engine_LightZones.IsIndoors(_heroZone) ||
         (Refii.Core.Engine_Views.Split && !Refii.Lighting.Engine_LightZones.IsIndoors(_secondViewZone)));

    private uint EntityLightZoneOf(DynamicEntityRecord rec, bool refresh = false)
    {
        uint root = rec.Address;
        DynamicEntityRecord rootRec = rec;
        for (int hops = 0; hops < 4; hops++)
        {
            uint parent = _attachments.ParentOf(root);
            if (parent == 0u || parent == root)
            {
                break;
            }

            root = parent;
            if (_entities.TryGetValue(parent, out DynamicEntityRecord? parentRec))
            {
                rootRec = parentRec;
            }
        }

        if (!refresh && rootRec.LightZone != 0u)
        {
            return rootRec.LightZone;
        }

        return rootRec.LightZone != 0u ? rootRec.LightZone : rec.OwnLightZone;
    }

    private uint RefreshEntityLightZone(DynamicEntityRecord rec, out uint previous)
    {
        previous = rec.LightZone;
        uint zone = EntityLightZoneOf(rec, refresh: true);
        rec.LightZone = zone;
        return zone;
    }

    private bool IsBuildingOccluded(DynamicEntityRecord rec, float eyeDistanceSq, uint viewerZone)
    {
        uint entityZone = EntityLightZoneOf(rec);
        bool indoors = entityZone != 0u && entityZone != Refii.Models.Engine_ClassicZones.Outdoors;
        bool heroIndoors = viewerZone != 0u && viewerZone != Refii.Models.Engine_ClassicZones.Outdoors;
        if (!heroIndoors && indoors && eyeDistanceSq > 3025f)
        {
            return true;
        }
        if (heroIndoors && indoors && entityZone != viewerZone)
        {
            return true;
        }
        if (heroIndoors && !indoors && eyeDistanceSq > 4225f)
        {
            return true;
        }
        return false;
    }

    private bool IsEntityIndoors(DynamicEntityRecord rec)
    {
        uint zone = EntityLightZoneOf(rec);
        return zone != 0u && zone != Refii.Models.Engine_ClassicZones.Outdoors;
    }

    private bool InViewForRepose(DynamicEntityRecord rec, Transform3D toWorld)
    {
        if (!IsPrincipal(rec.Address) && rec.OracleSlot >= 0)
        {
            Refii.Core.Engine_VisibilityOracle.VisibilityTier tier =
                Refii.Core.Engine_VisibilityOracle.Query(rec.OracleSlot);
            if (tier is Refii.Core.Engine_VisibilityOracle.VisibilityTier.Occluded
                or Refii.Core.Engine_VisibilityOracle.VisibilityTier.FrustumCulled)
            {
                return false;
            }
        }

        if (_poseViewCount == 0 || IsPrincipal(rec.Address) || !rec.HasDrawn)
        {
            return true;
        }

        Transform3D rigWorld = toWorld * rec.DrawnTransform;
        Vector3 rigAt = rigWorld.Origin;
        if (NearestEyeDistanceSq(rigAt) > PoseFullRateRadius * PoseFullRateRadius)
        {
            return false;
        }

        return PosedThisTick(rec, true, rigWorld);
    }

    private bool PosedThisTick(DynamicEntityRecord rec, bool measurable, Transform3D rigWorld)
    {
        if (rec.CachedPoseGate == 0) return false;
        if (rec.CachedPoseGate == 1) return true;
        if (rec.CachedPoseGate == 2 && HostBridge.GetEntityPoseGate(rec.Address) is bool stated)
        {
            return stated;
        }

        if (!measurable || _poseViewCount == 0)
        {
            return true;
        }

        Vector3 rigAt = rigWorld.Origin;
        float reach = DrawnReach(rec.Address) + ReachSlackMetres;
        return ViewsReaching(rec, rigAt, reach) != 0;
    }

    private int ViewsReaching(DynamicEntityRecord rec, Vector3 rigAt, float reach)
    {
        int reaching = 0;
        for (int i = 0; i < _poseViewCount; ++i)
        {
            float eyeDistanceSq = _poseViews[i].Eye.DistanceSquaredTo(rigAt);
            bool withinReach = float.IsPositiveInfinity(reach) || eyeDistanceSq <= reach * reach;
            bool occluded = IsBuildingOccluded(rec, eyeDistanceSq, i == 0 ? _heroZone : _secondViewZone);
            if (withinReach && !occluded)
            {
                reaching |= 1 << i;
            }
        }

        return reaching;
    }

    /// <summary>The squared distance from <paramref name="at"/> to the nearest view's eye.</summary>
    private float NearestEyeDistanceSq(Vector3 at)
    {
        float nearest = float.MaxValue;
        for (int i = 0; i < _poseViewCount; ++i)
        {
            float d = _poseViews[i].Eye.DistanceSquaredTo(at);
            if (d < nearest)
            {
                nearest = d;
            }
        }

        return nearest;
    }

    /// <summary>
    /// Whether a rig outside <see cref="PoseFullRateRadius"/> writes its bones this step;
    /// <paramref name="sinceWriteMs"/> since it last did.
    /// </summary>
    /// <remarks>
    /// The guest's divider (0x8220D67C) skips the step whenever the animation LOD is not 3 and the
    /// sub-step does not complete a tick, so a far rig lands on 15 Hz against a near rig's 30 —
    /// and EVERY far rig on the same sub-step, the one that completes the tick.
    ///
    /// The phase is the guest's as well as the rate, never spread by address: a shadow map
    /// re-renders when any caster in its pool is written, and halves interleaved by address give
    /// every lamp's pool a write on every guest frame. On the guest's phase a pool of far rigs is
    /// written on alternate guest frames and its map re-renders at 15 Hz.
    ///
    /// Under 30 fps every walk completes a tick, so that divider divides nothing. With
    /// <see cref="FarRigPoseHz"/> set, a far rig writes at that rate in real time instead, still
    /// only on tick steps (<see cref="Refii.Entities.Engine_FarRigPoseRate"/>); spread across the
    /// far rigs by address unless <see cref="FarRigPoseSpread"/> is off, which keeps the guest's one
    /// phase for the shadow pools above.
    /// </remarks>
    private bool FarRigPosesThisStep(uint address, ulong sinceWriteMs) =>
        _farRigHz <= 0f
            ? _tickCompletedThisWalk
            : Refii.Entities.Engine_FarRigPoseRate.Due(_tickCompletedThisWalk, _farRigFromSeconds,
                _farRigToSeconds, _farRigHz, FarRigPoseSpread, address, sinceWriteMs);

    /// <summary>
    /// `entity_create_budget_ms`: in play, the milliseconds of creation a frame may spend, at
    /// least one creation a frame (<see cref="Refii.Entities.Engine_EntityCreateBudget"/>); 0 (the
    /// default) keeps the minimum of 8 and the 2 ms from the walk's start. Live through `cvar-set`.
    /// </summary>
    public static double EntityCreateBudgetMs = ReadEntityCreateBudgetMs();

    private static double ReadEntityCreateBudgetMs() =>
        Refii.Entities.Engine_EntityCreateBudget.Clamp(Refii.Core.Engine_RefiiConfig.Float(
            Refii.Core.Engine_RefiiConfig.Read(out _), "entity_create_budget_ms", 0f));

    /// <summary>
    /// `far_rig_pose_hz`: the far rigs' write rate in real time; 0 (the default) leaves them on the
    /// guest's tick step. Clamped to 4-30 Hz (<see cref="Refii.Entities.Engine_FarRigPoseRate.Clamp"/>).
    /// Live through the debug channel's `render farRigPoseHz=`.
    /// </summary>
    public static float FarRigPoseHz = Refii.Entities.Engine_FarRigPoseRate.Clamp(Refii.Core.Engine_RefiiConfig.Float(
        Refii.Core.Engine_RefiiConfig.Read(out _), "far_rig_pose_hz", 0f));

    /// <summary>
    /// `far_rig_pose_spread`: with a far rate set, each far rig on its own phase (the default), so
    /// the cost is the same on every walk; off, all on one, so a lamp's shadow pool of far rigs
    /// re-renders at the rate. `render farRigPoseSpread=`.
    /// </summary>
    public static bool FarRigPoseSpread = Refii.Core.Engine_RefiiConfig.Bool(
        Refii.Core.Engine_RefiiConfig.Read(out _), "far_rig_pose_spread", true);

    /// <summary>The last walk's far rigs written, and those in view that held their pose.</summary>
    public static int FarRigsWritten;

    public static int FarRigsHeld;

    /// <summary>This walk's far rate, and the seconds at the previous tick step's walk and this one's.</summary>
    private float _farRigHz;

    private double _farRigFromSeconds;

    private double _farRigToSeconds;

    /// <summary>Whether this walk's guest frame completed a game tick; see FarRigPosesThisStep.</summary>
    private bool _tickCompletedThisWalk = true;

    /// <summary>
    /// An entity's render layers: the fixture rule (Engine_LevelLights.EntityLayersOf), in its
    /// light zone under the modern renderer (Engine_LightZones: an interior trades the world bit).
    /// Under the modern renderer where static world shadows are baked, only characters, attached
    /// items, and active movers carry EntityCasterLayerMask so static props do not flood dynamic shadow passes.
    /// </summary>
    private uint EntityLayers(DynamicEntityRecord rec, in HostBridge.GuestEntity entity) =>
        EntityLayers(rec, entity, IsDynamicShadowEntity(rec));

    private uint EntityLayers(DynamicEntityRecord rec, in HostBridge.GuestEntity entity, bool isDynamic)
    {
        uint layers = ZonedEntityLayers(rec, entity, isDynamic);
        return rec.CollectedKeyMask != 0u ? CollectedLayers(layers, rec.CollectedKeyMask) : layers;
    }

    private bool IsDynamicShadowEntity(DynamicEntityRecord rec) =>
        IsPrincipal(rec.Address) ||
        rec.MoverIndex >= 0 ||
        rec.AnimatingIndex >= 0 ||
        rec.ReblendingIndex >= 0 ||
        rec.HasFlag(EntityStateFlags.AwaitingRig) ||
        _attachments.ParentOf(rec.Address) != 0u ||
        rec.Composite?.Parts is not null ||
        (rec.Animator is { IsCharacterRig: true }) ||
        (rec.Skeleton is { Mapped: > 8 }) ||
        (rec.NodeMesh is { } m && Refii.Models.Engine_MdlRig.TryFrom(m) is { } mdlRig && mdlRig.BoneCount > 8);

    private uint ZonedEntityLayers(DynamicEntityRecord rec, in HostBridge.GuestEntity entity, bool isDynamic)
    {
        uint layers = Refii.Lighting.Engine_LevelLights.EntityLayersOf(
            entity.RecordHash,
            includeDynamicCaster: isDynamic || Refii.Models.Engine_ClassicMaterial.Active);
        if (!Refii.Lighting.Engine_LightZones.Active || Refii.Lighting.Engine_LightingFrame.CurrentInterior)
        {
            return layers;
        }

        uint zone = EntityLightZoneOf(rec);
        if (zone == (entity.RecordHash & 0x7FFFFFFFu))
        {
            if (rec.MultiMesh is not { HasSplit: true } split ||
                split.ExteriorParts.Length > 0 || split.InteriorParts.Length == 0)
            {
                zone = Refii.Models.Engine_ClassicZones.Outdoors;
            }
        }

        return Refii.Lighting.Engine_LightZones.Zoned(layers, zone);
    }

    private uint InteriorEntityLayers(DynamicEntityRecord rec, in HostBridge.GuestEntity entity)
    {
        uint layers = Refii.Lighting.Engine_LevelLights.EntityLayersOf(
            entity.RecordHash,
            includeDynamicCaster: Refii.Models.Engine_ClassicMaterial.Active);
        if (!Refii.Lighting.Engine_LightZones.Active)
        {
            return layers;
        }

        uint zone = EntityLightZoneOf(rec);
        if (zone == 0u || zone == Refii.Models.Engine_ClassicZones.Outdoors)
        {
            zone = entity.RecordHash & 0x7FFFFFFFu;
        }

        return Refii.Lighting.Engine_LightZones.Zoned(layers, zone);
    }

    private double _collectedKeysAge = double.MaxValue;

    private void RefreshCollectedKeys(double delta)
    {
        _collectedKeysAge += delta;
        if (_collectedKeysAge >= 1.0)
        {
            _collectedKeysAge = 0.0;
            _collectedKeysScratch.Clear();
            HostBridge.CollectedKeys(_collectedKeysScratch);
            foreach (DynamicEntityRecord rec in _entities.Values)
            {
                rec.CollectedKeyMask = _collectedKeysScratch.TryGetValue(rec.Address, out uint mask) ? mask : 0u;
            }
        }
    }

    /// <summary>
    /// A ONE-TIME COLLECTABLE IS SHOWN ONLY TO WHOEVER STILL NEEDS IT (Fable 3's ghosting): on split
    /// screen the key a player has taken is drawn in the other player's view alone; online each
    /// machine hides what its own player has; a shared screen hides it only once both have it
    /// (Fable 3's DoNotGhostInCouchUnlessBothCollected).
    /// </summary>
    private static uint CollectedLayers(uint layers, uint taken)
    {
        if (Refii.Core.Engine_Views.Split)
        {
            return taken switch
            {
                1u => Refii.Models.Engine_ClassicViews.SecondViewOnlyLayer,
                2u => Refii.Models.Engine_ClassicViews.FirstViewOnlyLayer,
                _ => 0u,
            };
        }

        bool hidden = Engine_TitleGame.Active.LocalCoop
            ? taken == 3u
            : (taken & (Engine_TitleGame.Active.OnlineClient ? 2u : 1u)) != 0u;
        return hidden ? 0u : layers;
    }

    /// <summary>
    /// Reads active shared primary view eye positions from <see cref="Refii.Core.Engine_VisibilityOracle"/>
    /// into <see cref="_poseViews"/> without bypassing <see cref="Refii.Core.Engine_Views.Primary"/>.
    /// </summary>
    private int ReadPoseViews()
    {
        if (Refii.Core.Engine_VisibilityOracle.ViewCount == 0)
        {
            Refii.Core.Engine_VisibilityOracle.BeginFrame(
                0, Refii.Core.Engine_Views.Primary(GetViewport()?.GetCamera3D()));
        }

        int count = 0;
        for (int i = 0; i < _poseViews.Length; ++i)
        {
            if (!Refii.Core.Engine_VisibilityOracle.TryGetViewEye(i, out Vector3 eye))
            {
                continue;
            }

            _poseViews[count++].Eye = eye;
        }

        _poseViewCount = count;
        return count;
    }

    /// <summary>One view as the pose gates read it: its eye position.</summary>
    private sealed class PoseView
    {
        public Vector3 Eye;
    }

    private readonly List<uint> _batchAnimEntities = new();
    private readonly List<uint> _batchAnimReqFlags = new();
    private readonly List<Refii.Animations.Engine_ClipAnimator?> _batchAnimators = new();
    private readonly List<DynamicEntityRecord> _batchAnimRecords = new();
    private HostBridge.AnimBatchHeader[] _batchAnimHeaders = new HostBridge.AnimBatchHeader[128];
    private uint[] _batchLeafWords = new uint[128 * 48];
    private uint[] _batchPostOpWords = new uint[128 * 64];

    private readonly List<HostBridge.PoseDeltaRequest> _poseDeltaRequests = new();
    private readonly List<Refii.Animations.Engine_ClipAnimator> _poseDeltaAnimators = new();
    private readonly List<bool> _poseDeltaWithinFaceDist = new();
    private HostBridge.PoseDeltaHeader[] _poseDeltaHeaders = new HostBridge.PoseDeltaHeader[128];
    private HostBridge.SparseScale[] _poseDeltaScales = new HostBridge.SparseScale[256];
    private HostBridge.FacialQuat[] _poseDeltaFacial = new HostBridge.FacialQuat[1024];

    private void PrepareGuestFrameAnimBatches(in Transform3D toWorld)
    {
        if (_rigged.Count == 0)
        {
            return;
        }

        Refii.Animations.Engine_TitleRig activeRig = Refii.Core.Engine_TitleGame.Active.Rig;
        bool wantPostOpsCap = activeRig.StatesPostOps;
        bool titleHasFacialRig = activeRig.Face is not null;
        _batchAnimEntities.Clear();
        _batchAnimReqFlags.Clear();
        _batchAnimators.Clear();
        _batchAnimRecords.Clear();

        for (int i = 0; i < _rigged.Count; ++i)
        {
            DynamicEntityRecord rec = _rigged[i];
            rec.CachedPoseGate = 2;
            uint addr = rec.Address;
            if (addr == 0u || rec.Disarticulated is not null)
            {
                continue;
            }

            Refii.Animations.Engine_ClipAnimator? animator = rec.Animator;
            bool wantPostOps = wantPostOpsCap && (animator is null || animator.IsCharacterRig);
            uint reqFlags = (wantPostOps ? HostBridge.AnimBatchHeader.RequestWantPostOps : 0u) |
                ((animator is null || animator.NeedsBatchAnimRefresh(addr))
                    ? HostBridge.AnimBatchHeader.RequestForceRefresh
                    : 0u);
            _batchAnimEntities.Add(addr);
            _batchAnimReqFlags.Add(reqFlags);
            _batchAnimators.Add(animator);
            _batchAnimRecords.Add(rec);
        }

        int count = _batchAnimEntities.Count;
        if (count == 0)
        {
            return;
        }

        float facialDist = Refii.Animations.Engine_ClipAnimator.ReadFacialDistance();

        _poseDeltaRequests.Clear();
        _poseDeltaAnimators.Clear();
        _poseDeltaWithinFaceDist.Clear();

        if (_batchAnimHeaders.Length < count)
        {
            _batchAnimHeaders = new HostBridge.AnimBatchHeader[System.Math.Max(count, _batchAnimHeaders.Length * 2)];
        }

        int remaining = count;
        for (int attempt = 0; attempt < 5 && remaining > 0; ++attempt)
        {
            System.Span<uint> entitiesSpan =
                System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_batchAnimEntities).Slice(0, remaining);
            System.Span<uint> reqSpan =
                System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_batchAnimReqFlags).Slice(0, remaining);
            System.Span<HostBridge.AnimBatchHeader> headersSpan =
                new System.Span<HostBridge.AnimBatchHeader>(_batchAnimHeaders, 0, remaining);

            uint polled = HostBridge.GetDirtyAnimStates(entitiesSpan, reqSpan, headersSpan, _batchLeafWords, _batchPostOpWords);
            if (polled == 0u)
            {
                break;
            }

            bool anyLeavesTrunc = false;
            bool anyPostsTrunc = false;
            int nextRemaining = 0;

            for (int i = 0; i < (int)polled; ++i)
            {
                ref readonly HostBridge.AnimBatchHeader hdr = ref headersSpan[i];
                byte st = hdr.Status;
                bool lTrunc = (st & HostBridge.AnimBatchHeader.StatusLeavesTruncated) != 0;
                bool pTrunc = (st & HostBridge.AnimBatchHeader.StatusPostOpsTruncated) != 0;
                if (lTrunc || pTrunc)
                {
                    anyLeavesTrunc |= lTrunc;
                    anyPostsTrunc |= pTrunc;
                    _batchAnimEntities[nextRemaining] = _batchAnimEntities[i];
                    _batchAnimReqFlags[nextRemaining] = _batchAnimReqFlags[i] | HostBridge.AnimBatchHeader.RequestForceRefresh;
                    _batchAnimators[nextRemaining] = _batchAnimators[i];
                    _batchAnimRecords[nextRemaining] = _batchAnimRecords[i];
                    ++nextRemaining;
                    continue;
                }

                uint entity = _batchAnimEntities[i];
                DynamicEntityRecord rec = _batchAnimRecords[i];
                rec.CachedPoseGate = hdr.PoseGate;

                Refii.Animations.Engine_ClipAnimator? animator = _batchAnimators[i];
                if (animator is null)
                {
                    continue;
                }

                int leafWords = (int)hdr.LeafCount * 12;
                System.ReadOnlySpan<uint> leafSlice = leafWords > 0 && (int)hdr.LeafOffset + leafWords <= _batchLeafWords.Length
                    ? new System.ReadOnlySpan<uint>(_batchLeafWords, (int)hdr.LeafOffset, leafWords)
                    : System.ReadOnlySpan<uint>.Empty;
                int postSliceLen = ((hdr.Status & HostBridge.AnimBatchHeader.StatusHasPostOpHeader) != 0 &&
                    (hdr.Status & HostBridge.AnimBatchHeader.StatusPostOpsUnchanged) == 0 &&
                    (int)hdr.PostOpOffset < _batchPostOpWords.Length)
                    ? _batchPostOpWords.Length - (int)hdr.PostOpOffset
                    : 0;
                System.ReadOnlySpan<uint> postSlice = postSliceLen > 0
                    ? new System.ReadOnlySpan<uint>(_batchPostOpWords, (int)hdr.PostOpOffset, postSliceLen)
                    : System.ReadOnlySpan<uint>.Empty;
                animator.ApplyBatchAnimState(entity, in hdr, leafSlice, postSlice);

                if ((hdr.AnimFlags & 8u) != 0u)
                {
                    continue;
                }

                bool withinFacialDist = false;
                if (titleHasFacialRig && animator.HasFacialRig)
                {
                    float distSq = rec.HasDrawn
                        ? NearestEyeDistanceSq((toWorld * rec.DrawnTransform).Origin)
                        : 0f;
                    withinFacialDist = Refii.Animations.Engine_ClipAnimator.ShouldStreamFacialQuats(true, distSq, facialDist);
                }

                uint deltaReq = HostBridge.PoseDeltaRequest.RequestSparseScales |
                    (withinFacialDist ? HostBridge.PoseDeltaRequest.RequestFacialQuats : 0u) |
                    (animator.NeedsPoseDeltaRefresh(entity) ? HostBridge.PoseDeltaRequest.RequestForceRefresh : 0u);
                _poseDeltaRequests.Add(new HostBridge.PoseDeltaRequest { Entity = entity, RequestFlags = deltaReq });
                _poseDeltaAnimators.Add(animator);
                _poseDeltaWithinFaceDist.Add(withinFacialDist);
            }

            if (anyLeavesTrunc)
            {
                _batchLeafWords = new uint[_batchLeafWords.Length * 2];
            }
            if (anyPostsTrunc)
            {
                _batchPostOpWords = new uint[_batchPostOpWords.Length * 2];
            }
            remaining = nextRemaining;
        }

        int deltaCount = _poseDeltaRequests.Count;
        if (deltaCount == 0)
        {
            return;
        }

        if (_poseDeltaHeaders.Length < deltaCount)
        {
            _poseDeltaHeaders = new HostBridge.PoseDeltaHeader[System.Math.Max(deltaCount, _poseDeltaHeaders.Length * 2)];
        }

        int deltaRemaining = deltaCount;
        for (int attempt = 0; attempt < 5 && deltaRemaining > 0; ++attempt)
        {
            System.Span<HostBridge.PoseDeltaRequest> deltaReqSpan =
                System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_poseDeltaRequests).Slice(0, deltaRemaining);
            System.Span<HostBridge.PoseDeltaHeader> deltaHdrSpan =
                new System.Span<HostBridge.PoseDeltaHeader>(_poseDeltaHeaders, 0, deltaRemaining);

            uint polled = HostBridge.GetPoseDeltas(deltaReqSpan, deltaHdrSpan, _poseDeltaScales, _poseDeltaFacial);
            if (polled == 0u)
            {
                break;
            }

            bool scalesTrunc = false;
            bool facialTrunc = false;
            int nextDeltaRemaining = 0;

            for (int i = 0; i < (int)polled; ++i)
            {
                ref readonly HostBridge.PoseDeltaHeader dh = ref deltaHdrSpan[i];
                byte st = dh.Status;
                bool sT = (st & HostBridge.PoseDeltaHeader.StatusScalesTruncated) != 0;
                bool fT = (st & HostBridge.PoseDeltaHeader.StatusFacialTruncated) != 0;
                if (sT || fT)
                {
                    scalesTrunc |= sT;
                    facialTrunc |= fT;
                    HostBridge.PoseDeltaRequest retryReq = deltaReqSpan[i];
                    retryReq.RequestFlags |= HostBridge.PoseDeltaRequest.RequestForceRefresh;
                    deltaReqSpan[nextDeltaRemaining] = retryReq;
                    _poseDeltaAnimators[nextDeltaRemaining] = _poseDeltaAnimators[i];
                    _poseDeltaWithinFaceDist[nextDeltaRemaining] = _poseDeltaWithinFaceDist[i];
                    ++nextDeltaRemaining;
                    continue;
                }

                System.ReadOnlySpan<HostBridge.SparseScale> scaleSlice =
                    dh.ScaleCount > 0 && (int)dh.ScaleOffset + dh.ScaleCount <= _poseDeltaScales.Length
                        ? new System.ReadOnlySpan<HostBridge.SparseScale>(_poseDeltaScales, (int)dh.ScaleOffset, dh.ScaleCount)
                        : System.ReadOnlySpan<HostBridge.SparseScale>.Empty;
                System.ReadOnlySpan<HostBridge.FacialQuat> faceSlice =
                    dh.FacialCount > 0 && (int)dh.FacialOffset + dh.FacialCount <= _poseDeltaFacial.Length
                        ? new System.ReadOnlySpan<HostBridge.FacialQuat>(_poseDeltaFacial, (int)dh.FacialOffset, dh.FacialCount)
                        : System.ReadOnlySpan<HostBridge.FacialQuat>.Empty;

                _poseDeltaAnimators[i].ApplyBatchPoseDelta(
                    dh.Entity, in dh, scaleSlice, faceSlice, _poseDeltaWithinFaceDist[i]);
            }

            if (scalesTrunc)
            {
                _poseDeltaScales = new HostBridge.SparseScale[_poseDeltaScales.Length * 2];
            }
            if (facialTrunc)
            {
                _poseDeltaFacial = new HostBridge.FacialQuat[_poseDeltaFacial.Length * 2];
            }
            deltaRemaining = nextDeltaRemaining;
        }
    }

    private void SetOracleCullState(DynamicEntityRecord rec, MeshInstance3D node, bool cullMesh, bool cullShadow)
    {
        if (cullMesh)
        {
            if (!rec.HasFlag(EntityStateFlags.OracleMeshCulled))
            {
                rec.SetFlag(EntityStateFlags.OracleMeshCulled, true);
                ++OracleMeshCulledCount;
                if (node.Visible)
                {
                    node.Visible = false;
                }
            }
        }
        else if (rec.HasFlag(EntityStateFlags.OracleMeshCulled))
        {
            rec.SetFlag(EntityStateFlags.OracleMeshCulled, false);
            if (OracleMeshCulledCount > 0) --OracleMeshCulledCount;
            bool guestDrawn = rec.LastLook.VisualOnly.Drawn(IsPrincipal(rec.Address));
            bool heroHidden = SkipHeroRendering && IsHero(rec.Address);
            bool wantVisible = guestDrawn && !heroHidden;
            if (node.Visible != wantVisible)
            {
                node.Visible = wantVisible;
            }
        }

        Refii.Entities.Engine_ShadowSkeletons.SetOracleCullVisibility(node, cullShadow, cullMesh);

        bool noShadowFlag = rec.CasterFlags != 0xFFFFFFFFu && (rec.CasterFlags & 0x40u) != 0u;
        if (cullShadow)
        {
            if (!rec.HasFlag(EntityStateFlags.OracleShadowCulled))
            {
                rec.SetFlag(EntityStateFlags.OracleShadowCulled, true);
                ++OracleShadowCulledCount;
                if (Refii.Entities.Engine_ShadowProxy.ProxyOf(node) is { } proxy)
                {
                    proxy.Visible = false;
                }
                else if (node.CastShadow == GeometryInstance3D.ShadowCastingSetting.On)
                {
                    node.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
                }
            }
        }
        else
        {
            bool removedShadowCull = rec.HasFlag(EntityStateFlags.OracleShadowCulled);
            if (removedShadowCull)
            {
                rec.SetFlag(EntityStateFlags.OracleShadowCulled, false);
                if (OracleShadowCulledCount > 0) --OracleShadowCulledCount;
            }
            if (Refii.Entities.Engine_ShadowProxy.ProxyOf(node) is { } proxy)
            {
                proxy.Visible = Refii.Entities.Engine_ShadowSkeletons.IsProxyVisible(node);
            }
            else if (removedShadowCull && node.Visible && !noShadowFlag &&
                !Refii.Entities.Engine_ShadowProxy.IsProxied(node.GetInstanceId()))
            {
                node.CastShadow = GeometryInstance3D.ShadowCastingSetting.On;
            }
        }
    }

    private void TryRegisterNonSkeletonVisibility(
        DynamicEntityRecord rec,
        MeshInstance3D node,
        in Transform3D toWorld)
    {
        if (rec.Skeleton is not null ||
            _attachments.ParentOf(rec.Address) != 0u ||
            IsPrincipal(rec.Address) ||
            rec.OracleSlot >= 0 ||
            node.Mesh is not { } staticPropMesh ||
            node.CastShadow == GeometryInstance3D.ShadowCastingSetting.ShadowsOnly)
        {
            return;
        }

        Transform3D propWorld = node.IsInsideTree() ? node.GlobalTransform : (toWorld * node.Transform);
        Aabb wb = propWorld * staticPropMesh.GetAabb();
        rec.CachedScaledAabb = wb;
        rec.HasCachedScaledAabb = true;
        float maxExt = System.MathF.Max(wb.Size.X, System.MathF.Max(wb.Size.Y, wb.Size.Z));
        if (!float.IsFinite(maxExt) || maxExt < Refii.Level.Engine_StaticHiZCuller.MinCullableExtentMetres)
        {
            return;
        }

        Refii.Core.Engine_VisibilityOracle.VisibilityCategory category =
            Refii.Level.Engine_StaticHiZCuller.IsClothPropPath(ModelKeyFor(rec.ModelHash))
                ? Refii.Core.Engine_VisibilityOracle.VisibilityCategory.Cloth
                : Refii.Core.Engine_VisibilityOracle.VisibilityCategory.Prop;

        int dynSlot = Refii.Core.Engine_VisibilityOracle.Register(
            category,
            wb.GetCenter(),
            wb.Size * 0.5f,
            nearGuardMetres: 0.20f,
            farDistanceMetres: 10_000.0f);
        if (dynSlot >= 0)
        {
            rec.OracleSlot = dynSlot;
            rec.SetFlag(EntityStateFlags.NonSkeletonVis, true);
            DynamicEntityRecord.HotAdd(_nonSkeletonVisList, rec, ref rec.NonSkeletonVisIndex);
        }
    }

    private void ApplyNonSkeletonOracleVisibility()
    {
        if (Refii.Core.Engine_CullingAudit.FreezeFreeCamActive || _nonSkeletonVisList.Count == 0)
        {
            return;
        }

        bool outdoorsInSunlight = IsAnyViewOutdoorsInSunlight();
        float reachScale = Refii.Lighting.Engine_ShadowReach.ReadShadowReachScale();
        Vector3 lightTravel = Refii.Lighting.Engine_LevelLighting.ActiveDirectionalLightTravelWorld;
        float sunFarDepth = Refii.Lighting.Engine_LevelLighting.SunFarDepth;

        _staleVisRecords.Clear();
        for (int i = 0; i < _nonSkeletonVisList.Count; ++i)
        {
            DynamicEntityRecord rec = _nonSkeletonVisList[i];
            int slot = rec.OracleSlot;
            if (slot < 0 || rec.Node is not { } node || !GodotObject.IsInstanceValid(node))
            {
                _staleVisRecords.Add(rec);
                continue;
            }

            if (IsPrincipal(rec.Address) || _attachments.ParentOf(rec.Address) != 0u || rec.Skeleton is not null)
            {
                continue;
            }

            Refii.Core.Engine_VisibilityOracle.VisibilityTier tier = Refii.Core.Engine_VisibilityOracle.Query(slot);
            bool hideMesh = tier == Refii.Core.Engine_VisibilityOracle.VisibilityTier.Occluded;
            bool propIndoors = IsEntityIndoors(rec);
            Vector3 meshSize = rec.HasCachedScaledAabb
                ? rec.CachedScaledAabb.Size
                : (node.Mesh is { } propMesh ? propMesh.GetAabb().Size : Vector3.One);
            float itemExtent = System.MathF.Max(meshSize.X, System.MathF.Max(meshSize.Y, meshSize.Z));
            bool sunShadowVisible = Refii.Core.Engine_VisibilityOracle.EvaluateSunShadowVisibility(
                slot, lightTravel, sunFarDepth, reachScale, itemExtent, propIndoors, outdoorsInSunlight, tier);
            bool hideShadow = ((tier is Refii.Core.Engine_VisibilityOracle.VisibilityTier.Occluded
                or Refii.Core.Engine_VisibilityOracle.VisibilityTier.FrustumCulled) && !sunShadowVisible) ||
                (!propIndoors && outdoorsInSunlight && !sunShadowVisible);
            SetOracleCullState(rec, node, hideMesh, hideShadow);

            if (rec.MultiMesh is { InteriorOracleSlot: >= 0, InteriorNode: { } intNode } mm &&
                GodotObject.IsInstanceValid(intNode))
            {
                Refii.Core.Engine_VisibilityOracle.VisibilityTier intTier =
                    Refii.Core.Engine_VisibilityOracle.Query(mm.InteriorOracleSlot);
                bool intOccluded = intTier == Refii.Core.Engine_VisibilityOracle.VisibilityTier.Occluded;
                bool intWantVisible = !intOccluded;
                if (intNode.Visible != intWantVisible)
                {
                    intNode.Visible = intWantVisible;
                }
            }
        }

        for (int i = 0; i < _staleVisRecords.Count; i++)
        {
            DynamicEntityRecord dead = _staleVisRecords[i];
            DynamicEntityRecord.RemoveNonSkeletonVis(_nonSkeletonVisList, dead);
            dead.SetFlag(EntityStateFlags.NonSkeletonVis, false);
            if (dead.OracleSlot >= 0)
            {
                Refii.Core.Engine_VisibilityOracle.Unregister(dead.OracleSlot);
                dead.OracleSlot = -1;
            }
            if (dead.HasFlag(EntityStateFlags.OracleMeshCulled))
            {
                dead.SetFlag(EntityStateFlags.OracleMeshCulled, false);
                if (OracleMeshCulledCount > 0) --OracleMeshCulledCount;
            }
            if (dead.HasFlag(EntityStateFlags.OracleShadowCulled))
            {
                dead.SetFlag(EntityStateFlags.OracleShadowCulled, false);
                if (OracleShadowCulledCount > 0) --OracleShadowCulledCount;
            }
        }
    }

    public static int TryGetVisibilitySlot(uint address) =>
        Current is { } current && current._entities.TryGetValue(address, out DynamicEntityRecord? rec)
            ? rec.OracleSlot
            : -1;

    private readonly PoseView[] _poseViews = { new(), new() };
    private int _poseViewCount;

    private const int EveryView = ~0;

    private void ApplyDrawn(bool fromWalk = false)
    {
        ++Refii.Entities.Engine_DrawnFrame.Frames;
        long lap = System.Diagnostics.Stopwatch.GetTimestamp();
        if (!fromWalk)
        {
            ResampleMovers();
            Refii.Core.Engine_FramePhases.Lap("ent.drawn.movers", ref lap);
            ResampleAnimation();
            Refii.Core.Engine_FramePhases.Lap("ent.drawn.animation", ref lap);
        }
        PlaceAttached();
        Refii.Core.Engine_FramePhases.Lap("ent.drawn.attached", ref lap);
        Refii.Entities.Engine_ShadowSkeletons.EndWalk();
        Refii.Core.Engine_FramePhases.Lap("ent.drawn.shadows", ref lap);

        if (_traceRemaining > 0 &&
            _entities.TryGetValue(_traceAddress, out DynamicEntityRecord? traceRec) &&
            traceRec.Node is { } traced &&
            IsInstanceValid(traced))
        {
            SampleTrace(_traceAddress, traced, StatedOf(_traceAddress, traced.Transform), traceRec.Skeleton);
        }
    }

    private void ResampleMovers()
    {
        if (_movers.Count == 0)
        {
            return;
        }

        ReadPoseViews();
        Transform3D toWorld = GlobalTransform;

        _arrivedRecords.Clear();
        double drawTick = Refii.Entities.Engine_DrawnFrame.DrawTick;
        for (int i = 0; i < _movers.Count; ++i)
        {
            DynamicEntityRecord rec = _movers[i];
            if (rec.Timeline is not { } body ||
                rec.Node is not { } node ||
                !IsInstanceValid(node) ||
                body.Settled)
            {
                _arrivedRecords.Add(rec);
                continue;
            }

            Transform3D advanced = body.Advance(Refii.Entities.Engine_DrawnFrame.NowUsec, drawTick);
            if (InViewForRepose(rec, toWorld))
            {
                advanced = Refii.Entities.Engine_EntityAppearance.Scaled(advanced, rec.LastLook);
                Place(rec, node, advanced);
            }
            if (body.Settled)
            {
                _arrivedRecords.Add(rec);
            }
        }

        for (int i = 0; i < _arrivedRecords.Count; ++i)
        {
            DynamicEntityRecord.RemoveMover(_movers, _arrivedRecords[i]);
        }
    }

    /// <summary>
    /// Inside this (metres), a rig poses every step; outside it, every other step. The guest's
    /// <c>BoneLODDistance</c> (AM+220), whose constructor default is 10.0 and which
    /// <c>sub_8257CB20</c> clamps UP to a floor of 8.0 (<c>flt_8209B478</c>).
    /// </summary>
    /// <remarks>
    /// A rate, never a cutoff: the guest never stops posing a visible rig at any distance, and a
    /// rig that is never written stays in its bind pose (<c>sub_8257CB20</c> seeds the palette
    /// with the model-space rest pose). Live-settable through the debug channel's
    /// `render poseFullRate=`: a very large value puts every rig on 30 Hz, 0 puts every rig on
    /// 15 Hz.
    /// </remarks>
    public static float PoseFullRateRadius = 55f;

    /// <summary>Runtime config key controlling <see cref="PoseFullRateRadius"/>; 0 keeps the default 55 m.</summary>
    public const string PoseFullRateRadiusKey = "android_pose_full_rate_m";

    /// <summary>Default full-rate skeleton pose radius in metres.</summary>
    public const float DefaultPoseFullRateRadius = 55f;

    private static int _poseFullRateHooked;

    /// <summary>Converts a configured distance into the effective pose full-rate radius.</summary>
    public static float ResolvePoseFullRateRadius(float metres) =>
        metres > 0f && float.IsFinite(metres) ? metres : DefaultPoseFullRateRadius;

    /// <summary>Reads <see cref="PoseFullRateRadiusKey"/> from runtime config and tracks live changes.</summary>
    public static void ApplyPoseFullRateRadius()
    {
        float metres = 0f;
        if (!Refii.Core.Engine_AppRoot.IsTestHost)
        {
            try
            {
                metres = Refii.Core.Engine_RefiiConfig.Float(
                    Refii.Core.Engine_RefiiConfig.Read(out _), PoseFullRateRadiusKey, 0f);
            }
            catch (System.Exception)
            {
                metres = 0f;
            }
        }

        PoseFullRateRadius = ResolvePoseFullRateRadius(metres);
        if (System.Threading.Interlocked.CompareExchange(ref _poseFullRateHooked, 1, 0) == 0)
        {
            Refii.Core.Engine_RefiiConfig.OnConfigChanged += (name, _) =>
            {
                if (string.Equals(name, PoseFullRateRadiusKey, System.StringComparison.OrdinalIgnoreCase))
                {
                    ApplyPoseFullRateRadius();
                }
            };
        }
    }

    /// <summary>Entities drawn blended between consecutive stated transforms, and those taken live.</summary>
    public static long BlendedEntities;

    public static long LiveOnlyEntities;

    /// <summary>
    /// The transform to draw: a blend of the previous and current stated transforms, following
    /// the guest's own interpolation contract.
    /// </summary>
    /// <remarks>
    /// The guest's tick first latches every renderable's transform (`sub_8222B2E0`: position to
    /// `obj+0xA0`, quaternion to `obj+0xB0`), the tick moves it, and `sub_822112D8` draws
    /// `prev*(1-alpha) + live*alpha` with a real slerp for the rotation.
    ///
    /// `Interpolate` is `obj+0xC9` and it is an ENABLE — non-zero blends, zero takes the live
    /// transform. It is cleared only by the Havok rigid-body component's init, so a physics-owned
    /// body is drawn where physics put it.
    /// </remarks>
    /// <summary>
    /// Resolves the game-tick stamp for an observed entity placement so a moved placement read
    /// slightly ahead of <paramref name="frameTick"/> advances the body's stamp by one tick
    /// (<c>[frameTick, frameTick + 1]</c>) instead of overwriting the current tick in place and
    /// doubling velocity, matching <see cref="Refii.Animations.Engine_ClipPlayhead.Observe"/>.
    /// </summary>
    /// <param name="frameTick">The game tick latched at frame start.</param>
    /// <param name="newestTick">The timeline's newest observed stamp.</param>
    /// <param name="bodyEmpty">True when the timeline has not yet been seeded.</param>
    /// <param name="moved">True when the placement changed relative to the timeline's newest sample.</param>
    /// <returns>The resolved monotonic tick stamp within <c>[frameTick, frameTick + 1]</c>.</returns>
    /// <summary>True when an async entity walk straddled a guest tick boundary (<c>afterTick &gt; beforeTick</c>).</summary>
    public static bool IsTornEntityWalk(uint beforeTick, uint afterTick) =>
        beforeTick != 0u && afterTick > beforeTick;

    private bool _walkTornThisFrame;

    public static double ResolvePlacementStamp(uint frameTick, double newestTick, bool bodyEmpty, bool moved)
    {
        if (!bodyEmpty && moved && frameTick <= newestTick)
        {
            return System.Math.Clamp(newestTick + 1.0, frameTick, frameTick + 1.0);
        }

        return frameTick;
    }

    private Transform3D Drawn(DynamicEntityRecord rec, HostBridge.GuestEntity entity, Transform3D stated)
    {
        bool canInterpolate = entity.Interpolate || rec.Skeleton is not null;
        if (!canInterpolate)
        {
            rec.Timeline = null;
            DynamicEntityRecord.RemoveMover(_movers, rec);
            ++LiveOnlyEntities;
            return stated;
        }

        uint tick = Refii.Core.Engine_TickClock.GuestGameTick;
        if (rec.Timeline is not { } body)
        {
            body = new Refii.Core.Engine_TickTimeline();
            body.Reset(tick, stated);
            rec.Timeline = body;
            ++LiveOnlyEntities;
            return stated;
        }

        if (_walkTornThisFrame && !body.Empty)
        {
            Transform3D carried = body.Advance(Refii.Entities.Engine_DrawnFrame.NowUsec,
                Refii.Entities.Engine_DrawnFrame.DrawTick);
            if (body.Settled)
            {
                DynamicEntityRecord.RemoveMover(_movers, rec);
                ++LiveOnlyEntities;
                return stated;
            }

            DynamicEntityRecord.HotAdd(_movers, rec, ref rec.MoverIndex);
            ++BlendedEntities;
            return carried;
        }

        bool moved = !stated.Origin.IsEqualApprox(body.Newest.Origin) ||
            !stated.Basis.IsEqualApprox(body.Newest.Basis);

        if (moved && body.Newest.Origin.DistanceSquaredTo(stated.Origin) >
            Refii.Core.Engine_TickTimeline.TeleportMetres * Refii.Core.Engine_TickTimeline.TeleportMetres)
        {
            body.Reset(tick, stated);
            DynamicEntityRecord.RemoveMover(_movers, rec);
            ++LiveOnlyEntities;
            return stated;
        }

        if (moved || (_tickCompletedThisWalk && tick - body.NewestTick >= 4.0))
        {
            double stamp = ResolvePlacementStamp(tick, body.NewestTick, body.Empty, moved);
            body.Observe(stamp, stated);
        }
        if (moved)
        {
            DynamicEntityRecord.HotAdd(_movers, rec, ref rec.MoverIndex);
            Refii.Entities.Engine_DrawnFrame.NoteRestated();
        }

        Transform3D drawn = body.Advance(Refii.Entities.Engine_DrawnFrame.NowUsec,
            Refii.Entities.Engine_DrawnFrame.DrawTick);
        if (body.Settled)
        {
            DynamicEntityRecord.RemoveMover(_movers, rec);
            ++LiveOnlyEntities;
            return stated;
        }

        DynamicEntityRecord.HotAdd(_movers, rec, ref rec.MoverIndex);
        ++BlendedEntities;
        return drawn;
    }

    private uint _traceAddress;
    private int _traceRemaining;
    private readonly List<(ulong Usec, uint Tick, Vector3 Drawn, Vector3 Stated, Vector3 Hip, double Newest, double DrawTick)> _trace = new();

    /// <summary>
    /// Starts recording one entity's drawn origin, stated origin and hip bone per frame — the
    /// series that says whether a body moves in even steps or in the jerks a viewer calls
    /// stutter. Read back with <see cref="TraceReport"/>.
    /// </summary>
    public void BeginTrace(uint address, int frames)
    {
        _traceAddress = address;
        _traceRemaining = frames;
        _trace.Clear();
    }

    public List<Dictionary<string, object?>> TraceReport()
    {
        var rows = new List<Dictionary<string, object?>>();
        foreach ((ulong usec, uint tick, Vector3 drawn, Vector3 stated, Vector3 hip, double newest, double drawTick) in _trace)
        {
            rows.Add(new Dictionary<string, object?>
            {
                ["usec"] = usec,
                ["tick"] = tick,
                ["drawn"] = new[] { drawn.X, drawn.Y, drawn.Z },
                ["stated"] = new[] { stated.X, stated.Y, stated.Z },
                ["hip"] = new[] { hip.X, hip.Y, hip.Z },
                // The body's newest statement's stamp beside the frame's draw point: how far behind
                // its own history the body was drawn.
                ["newest"] = double.IsFinite(newest) ? newest : null,
                ["drawTick"] = drawTick,
            });
        }

        return rows;
    }

    private void SampleTrace(uint address, MeshInstance3D node, Transform3D stated,
        Refii.Entities.Engine_EntitySkeleton? rig)
    {
        if (address != _traceAddress || _traceRemaining <= 0)
        {
            return;
        }

        --_traceRemaining;
        Vector3 hip = Vector3.Zero;
        if (rig is not null &&
            rig.TryBone(Refii.Animations.Engine_TitleRig.RigRole.Hip, out int bone))
        {
            hip = (node.Transform * rig.Node.GetBoneGlobalPose(bone)).Origin;
        }

        double newest = _entities.TryGetValue(address, out DynamicEntityRecord? traceRec) &&
            traceRec.Timeline is { } body
            ? body.NewestTick
            : double.NaN;
        _trace.Add((Godot.Time.GetTicksUsec(), Refii.Host.HostBridge.SimTick,
            node.Transform.Origin, stated.Origin, hip, newest, Refii.Entities.Engine_DrawnFrame.DrawTick));
    }

    private SubViewport? _closeup;
    private Camera3D? _closeupCamera;

    /// <summary>
    /// Frames one entity's head (or its whole body) in a private viewport that shares the
    /// world, so the debug channel can look at a face without moving the player's camera. One
    /// render is queued; the image is ready on the following frame.
    /// </summary>
    public bool ArmCloseup(uint address, string bone, float distance, int size)
    {
        if (!_entities.TryGetValue(address, out DynamicEntityRecord? rec) ||
            rec.Node is not { } node || !GodotObject.IsInstanceValid(node))
        {
            return false;
        }

        if (_closeup is null)
        {
            _closeup = new SubViewport
            {
                Size = new Vector2I(size, size),
                RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
                RenderTargetClearMode = SubViewport.ClearMode.Always,
                World3D = GetViewport().World3D,
                Msaa3D = Viewport.Msaa.Msaa4X,
            };
            _closeupCamera = new Camera3D { Current = true, Near = 0.02f, Far = 50f, Fov = 30f };
            _closeup.AddChild(_closeupCamera);
            AddChild(_closeup);
        }

        _closeup.Size = new Vector2I(size, size);
        Vector3 target = node.GlobalTransform.Origin + Vector3.Up;
        Vector3 forward = -node.GlobalTransform.Basis.Z;
        if (rec.Skeleton is { } rig &&
            bone.Length != 0 && rig.TryBone(bone, out int index))
        {
            Transform3D boneGlobal = node.GlobalTransform * rig.Node.GetBoneGlobalPose(index);
            target = boneGlobal.Origin;
        }

        // In front of the face: the character's forward is its -Z the way the placement
        // conversion builds it, and a camera looks down its own -Z.
        Vector3 eye = target + forward.Normalized() * distance;
        _closeupCamera!.GlobalTransform = new Transform3D(Basis.Identity, eye).LookingAt(target, Vector3.Up);
        _closeup.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
        return true;
    }

    public Image? CloseupImage() => _closeup?.GetTexture().GetImage();

    /// <summary>Every clip-driven rig, for the debug channel: address, driven frames, fallback.</summary>
    public List<Dictionary<string, object?>> DescribeAnimators()
    {
        var rows = new List<Dictionary<string, object?>>();
        ulong nowMs = Time.GetTicksMsec();
        for (int i = 0; i < _rigged.Count; ++i)
        {
            DynamicEntityRecord rec = _rigged[i];
            if (rec.Animator is not { } animator || !animator.Alive)
            {
                continue;
            }

            rows.Add(new Dictionary<string, object?>
            {
                ["address"] = $"{rec.Address:X8}",
                ["seenMsAgo"] = rec.OracleSlot >= 0 &&
                    Refii.Core.Engine_VisibilityOracle.Query(rec.OracleSlot) is
                        Refii.Core.Engine_VisibilityOracle.VisibilityTier.VisibleNear or
                        Refii.Core.Engine_VisibilityOracle.VisibilityTier.VisibleFar
                    ? 0L
                    : -1L,
                ["writeAskedMsAgo"] = rec.BoneWriteAskedMs != 0ul
                    ? (long)(nowMs - rec.BoneWriteAskedMs)
                    : -1L,
                ["driven"] = animator.Driven,
                ["lastFallback"] = animator.LastFallback,
                ["bones"] = animator.BoneCount,
                ["restBones"] = animator.LastRestBones,
                ["mostlyRestFrames"] = animator.MostlyRestFrames,
                ["topClip"] = $"{animator.LastTopKey:X8}",
                ["topShare"] = animator.LastTopShare,
                ["postOps"] = animator.PostOpsApplied,
                ["channels"] = animator.LastChannels,
                ["overlays"] = animator.LastOverlays,
                ["clips"] = animator.DescribeClips(),
            });
        }

        return rows;
    }

    public List<Dictionary<string, object?>>? DescribeLeaves(uint address) =>
        _entities.TryGetValue(address, out DynamicEntityRecord? rec) && rec.Animator is { } animator
            ? animator.Describe(address)
            : null;

    public List<string>? DescribeLocalSources(uint address, string filter) =>
        _entities.TryGetValue(address, out DynamicEntityRecord? rec) && rec.Skeleton is { } skeleton
            ? skeleton.DescribeLocalSources(address, filter)
            : null;

    public Dictionary<string, object?>? DescribeSkinning(uint address, string anchor)
    {
        if (!_entities.TryGetValue(address, out DynamicEntityRecord? rec) ||
            rec.Node is not { } node || !GodotObject.IsInstanceValid(node) ||
            rec.Skeleton is not { } rig)
        {
            return null;
        }

        Skeleton3D sk = rig.Node;
        int bones = sk.GetBoneCount();
        var result = new Dictionary<string, object?>
        {
            ["node"] = node.GetPath().ToString(),
            ["skeletonPath"] = node.Skeleton.ToString(),
            ["bones"] = bones,
            ["skinIsRigs"] = ReferenceEquals(node.Skin, rig.Skin),
        };

        var tree = new List<string>();
        void Walk(Node at, int depth)
        {
            if (tree.Count >= 64)
            {
                return;
            }

            string shown = at is Node3D spatial ? $" visible={spatial.Visible}" : string.Empty;
            string mesh = at is MeshInstance3D instance
                ? $" mesh={instance.Mesh?.GetSurfaceCount() ?? 0} surfaces skin={(instance.Skin is null ? "none" : instance.Skin.GetBindCount().ToString())} layers={instance.Layers:X}"
                : string.Empty;
            tree.Add($"{new string(' ', depth * 2)}{at.Name} [{at.GetType().Name}]{shown}{mesh}");
            foreach (Node child in at.GetChildren())
            {
                Walk(child, depth + 1);
            }
        }

        Walk(node, 0);
        result["tree"] = tree;

        Skin? skin = node.Skin;
        if (skin is null || node.Mesh is not ArrayMesh mesh)
        {
            result["error"] = "no skin or not an ArrayMesh";
            return result;
        }

        int binds = skin.GetBindCount();
        var palette = new Transform3D[binds];
        var badBinds = new List<string>();
        for (int i = 0; i < binds; ++i)
        {
            int bone = skin.GetBindBone(i);
            string named = skin.GetBindName(i).ToString();
            if (bone < 0 && named.Length != 0)
            {
                bone = sk.FindBone(named);
            }

            if (bone < 0 || bone >= bones)
            {
                badBinds.Add($"bind {i}: no bone (bone={bone} name='{named}')");
                palette[i] = Transform3D.Identity;
                continue;
            }

            Transform3D bind = skin.GetBindPose(i);
            Transform3D atRest = sk.GetBoneGlobalRest(bone) * bind;
            float offOrigin = atRest.Origin.Length();
            Vector3 scale = atRest.Basis.Scale;
            float offBasis = (atRest.Basis.X - Vector3.Right).Length() + (atRest.Basis.Y - Vector3.Up).Length() +
                (atRest.Basis.Z - Vector3.Back).Length();
            if (bone != i || offOrigin > 1e-3f || offBasis > 1e-3f)
            {
                badBinds.Add($"bind {i} -> bone {bone} '{sk.GetBoneName(bone)}': rest*bind origin={offOrigin:0.0000} basisOff={offBasis:0.0000} scale=({scale.X:0.000},{scale.Y:0.000},{scale.Z:0.000})");
            }

            palette[i] = sk.GetBoneGlobalPose(bone) * bind;
        }

        result["binds"] = binds;
        result["bindsNotInverseRest"] = badBinds;

        var scaled = new List<string>();
        for (int b = 0; b < bones; ++b)
        {
            Vector3 poseScale = sk.GetBonePoseScale(b);
            Vector3 globalScale = sk.GetBoneGlobalPose(b).Basis.Scale;
            if ((poseScale - Vector3.One).Length() > 1e-3f || (globalScale - Vector3.One).Length() > 1e-3f)
            {
                scaled.Add($"{b} '{sk.GetBoneName(b)}' pose=({poseScale.X:0.000},{poseScale.Y:0.000},{poseScale.Z:0.000}) global=({globalScale.X:0.000},{globalScale.Y:0.000},{globalScale.Z:0.000})");
            }
        }

        result["scaledBones"] = scaled;

        int anchorBone = sk.FindBone(anchor);
        result["anchor"] = anchorBone < 0 ? "none: displacement is from the bind position" : sk.GetBoneName(anchorBone);
        Transform3D rigid = anchorBone >= 0 && anchorBone < binds ? palette[anchorBone] : Transform3D.Identity;

        var surfaces = new List<object?>();
        for (int surface = 0; surface < mesh.GetSurfaceCount(); ++surface)
        {
            Godot.Collections.Array arrays = Refii.Models.Engine_MdlSurfaceArrays.Of(mesh, surface);
            Vector3[] positions = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            int[] ids = arrays[(int)Mesh.ArrayType.Bones].AsInt32Array();
            float[] weights = arrays[(int)Mesh.ArrayType.Weights].AsFloat32Array();
            int per = positions.Length == 0 ? 0 : ids.Length / positions.Length;
            var worst = new List<(float Distance, int Vertex)>();
            int outOfRange = 0;
            int badSum = 0;
            for (int v = 0; v < positions.Length && per > 0; ++v)
            {
                Vector3 skinned = Vector3.Zero;
                float sum = 0f;
                for (int k = 0; k < per; ++k)
                {
                    float w = weights[(v * per) + k];
                    int id = ids[(v * per) + k];
                    if (w <= 0f)
                    {
                        continue;
                    }

                    if (id < 0 || id >= binds)
                    {
                        ++outOfRange;
                        continue;
                    }

                    skinned += (palette[id] * positions[v]) * w;
                    sum += w;
                }

                if (Mathf.Abs(sum - 1f) > 0.02f)
                {
                    ++badSum;
                }

                float distance = sum > 0f ? ((skinned / sum) - (rigid * positions[v])).Length() : 0f;
                worst.Add((distance, v));
            }

            worst.Sort((a, b) => b.Distance.CompareTo(a.Distance));
            var top = new List<string>();
            for (int i = 0; i < System.Math.Min(12, worst.Count); ++i)
            {
                int v = worst[i].Vertex;
                var influences = new List<string>();
                for (int k = 0; k < per; ++k)
                {
                    float w = weights[(v * per) + k];
                    int id = ids[(v * per) + k];
                    if (w > 0f)
                    {
                        influences.Add($"{(id >= 0 && id < bones ? sk.GetBoneName(id) : "?" + id)}@{w:0.00}");
                    }
                }

                top.Add($"v{v} moved {worst[i].Distance:0.000} at ({positions[v].X:0.00},{positions[v].Y:0.00},{positions[v].Z:0.00}) {string.Join(' ', influences)}");
            }

            int over = 0;
            foreach ((float distance, int _) in worst)
            {
                if (distance > 0.5f)
                {
                    ++over;
                }
            }

            surfaces.Add(new Dictionary<string, object?>
            {
                ["surface"] = surface,
                ["vertices"] = positions.Length,
                ["influencesPerVertex"] = per,
                ["idsOutOfRange"] = outOfRange,
                ["weightSumsOff"] = badSum,
                ["movedOverHalfUnit"] = over,
                ["furthest"] = top,
            });
        }

        result["surfaces"] = surfaces;
        return result;
    }

    public Dictionary<string, object?>? DescribeBones(uint address)
    {
        if (!_entities.TryGetValue(address, out DynamicEntityRecord? rec) ||
            rec.Node is not { } node || !GodotObject.IsInstanceValid(node))
        {
            return null;
        }

        var result = new Dictionary<string, object?>
        {
            ["visible"] = node.Visible && node.IsVisibleInTree(),
            ["surfaces"] = node.Mesh?.GetSurfaceCount() ?? 0,
            ["skinned"] = node.Skin is not null && !node.Skeleton.IsEmpty,
            ["twinHidden"] = Refii.Entities.Engine_StaticWorldRegistry.IsRecordHidden(node.GetMeta("entity_record", 0u).AsUInt32()),
            ["position"] = $"({node.GlobalPosition.X:0.00},{node.GlobalPosition.Y:0.00},{node.GlobalPosition.Z:0.00})",
        };

        if (rec.Skeleton is { } skeleton)
        {
            Skeleton3D sk = skeleton.Node;
            var bones = new List<string>();
            for (int b = 0; b < sk.GetBoneCount(); b++)
            {
                Transform3D pose = sk.GetBonePose(b);
                Vector3 e = pose.Basis.GetEuler() * (180f / Mathf.Pi);
                Vector3 g = (sk.GlobalTransform * sk.GetBoneGlobalPose(b)).Origin;
                Vector3 sc = sk.GetBonePoseScale(b);
                string scale = (sc - Vector3.One).LengthSquared() > 1e-6f ? $" scale=({sc.X:0.000},{sc.Y:0.000},{sc.Z:0.000})" : string.Empty;
                bones.Add($"{b} '{sk.GetBoneName(b)}' parent={sk.GetBoneParent(b)} rot=({e.X:0.0},{e.Y:0.0},{e.Z:0.0}) " +
                    $"local=({pose.Origin.X:0.00},{pose.Origin.Y:0.00},{pose.Origin.Z:0.00}) global=({g.X:0.00},{g.Y:0.00},{g.Z:0.00}){scale}");
            }

            result["bones"] = bones;
        }

        // THE GUEST'S OWN MORPH RECORD for this entity, as exported: what the rig applies.
        var morph = new List<string>();
        foreach (HostBridge.GuestBoneMorph m in HostBridge.GetBoneMorph(address))
        {
            morph.Add($"bone {m.Bone} off=({m.Offset.X:0.000},{m.Offset.Y:0.000},{m.Offset.Z:0.000}) sc=({m.Scale.X:0.000},{m.Scale.Y:0.000},{m.Scale.Z:0.000})");
        }

        result["morph"] = morph;

        // What the guest stated to its composite submit for this entity.
        var partMorphs = new List<string>();
        HostBridge.GuestPartMorph[] statedParts = HostBridge.GetEntityPartMorphs(address, out uint partGeneration);
        foreach (HostBridge.GuestPartMorph part in statedParts)
        {
            var targets = new List<string>();
            foreach ((uint model, float weight) in part.Targets)
            {
                targets.Add($"{model:X8}@{weight:0.000}");
            }

            partMorphs.Add($"{part.BaseModel:X8} <- {string.Join(' ', targets)}");
        }

        result["partMorphs"] = partMorphs;
        result["partMorphGeneration"] = partGeneration;
        result["partMorphStatements"] = HostBridge.PartMorphStatements;
        result["partMorphsMorphed"] = HostBridge.PartMorphsMorphed;

        var textureLayers = new List<string>();
        foreach (HostBridge.GuestTextureComposite composite in HostBridge.GetEntityTextureLayers(address, out _))
        {
            var layers = new List<string>();
            foreach (HostBridge.GuestTextureLayer layer in composite.Layers)
            {
                layers.Add($"{layer.Texture:X8} mode={layer.Mode} w={layer.Weight:0.000}" +
                    (layer.HasTint ? $" tint={layer.Tint:X8} b={layer.Brightness:0.00}" : string.Empty) +
                    $" '{Refii.Textures.Engine_TexPathIndex.Resolve(layer.Texture) ?? "?"}'");
            }

            textureLayers.Add($"{(composite.Overlay ? "OVERLAY " : string.Empty)}{composite.Original:X8} '{Refii.Textures.Engine_TexPathIndex.Resolve(composite.Original) ?? "?"}': {string.Join(" | ", layers)}");
        }

        result["textureLayers"] = textureLayers;
        List<HostBridge.GuestWornItem> worn = HostBridge.GetEntityWornItems(address);
        var wornLines = new List<string>();
        foreach (HostBridge.GuestWornItem item in worn)
        {
            string name = Refii.Gdb.Engine_GdbCatalog.All?.NameOf(item.Hash) ?? "?";
            Refii.Equipment.ItemDetail? detail = Refii.Entities.Engine_HiddenClusters.DetailFor(item.Hash);
            wornLines.Add($"{item.Hash:X8} '{name}'{(item.Female ? " female" : "")}{(item.Open ? " open" : "")} clusters=[{(detail is null ? "-" : string.Join(",", detail.ClustersCovered))}]");
        }

        result["worn"] = wornLines;
        var partLines = new List<string>();
        List<HostBridge.GuestPartHides> builtParts = HostBridge.GetEntityPartHides(address);
        Dictionary<uint, HashSet<string>> hiddenPerPart = Refii.Entities.Engine_HiddenClusters.HiddenPerPart(builtParts);
        foreach (HostBridge.GuestPartHides part in builtParts)
        {
            string hides = hiddenPerPart.TryGetValue(part.Hash, out HashSet<string>? set) ? string.Join(";", set) : "";
            partLines.Add($"{part.Hash:X8} layer {part.Layer}{(part.Body ? " body" : "")} covers=[{string.Join(";", part.Covers)}] hidden=[{hides}]");
        }

        result["parts"] = partLines;
        if (HostBridge.GetAnimPostOps(address) is { } post)
        {
            var opLines = new List<string>();
            foreach (HostBridge.GuestPostOp op in post.Ops)
            {
                opLines.Add($"{(op.Kind == 0 ? "aim" : "look")} uid {op.RecordUid:X8} mode {op.Mode} w {op.Weight:0.000} rw {op.RecordWeight:0.000} q0=({op.Targets[0].X:0.00},{op.Targets[0].Y:0.00},{op.Targets[0].Z:0.00},{op.Targets[0].W:0.00})");
            }

            result["postOps"] = new Dictionary<string, object?>
            {
                ["aimOn"] = post.AimOn,
                ["lookOn"] = post.LookOn,
                ["aimBones"] = post.AimBones,
                ["lookBones"] = post.LookBones,
                ["ops"] = opLines,
            };
        }
        if (rec.Node is { } owner && GodotObject.IsInstanceValid(owner) &&
            Refii.Entities.Engine_BodyVariants.SourceMesh(owner) is ArrayMesh ownerMesh)
        {
            string[] regions = Refii.Models.Engine_MdlMesh.SurfaceRegions(ownerMesh);
            var surfaceRegions = new List<string>();
            for (int s = 0; s < ownerMesh.GetSurfaceCount(); s++)
            {
                string region = s < regions.Length ? regions[s] : string.Empty;
                bool hidden = (Refii.Entities.Engine_HiddenClusters.CollapsedMask(owner) & (System.UInt128.One << s)) != System.UInt128.Zero;
                surfaceRegions.Add($"{s} '{ownerMesh.SurfaceGetName(s)}' region='{region}'{(hidden ? " HIDDEN" : "")}");
            }

            result["surfaceRegions"] = surfaceRegions;
        }

        return result;
    }

    /// <summary>
    /// What lights one entity, as numbers: the instance terms the shader was handed (probe SH,
    /// lightmap factor and bake mode, flat ambient) and every placed light whose range reaches
    /// it. An address of 0 is the hero.
    /// </summary>
    /// <summary>
    /// Bones whose global pose has a NEGATIVE determinant. Godot takes a skinned instance's facing
    /// from the NODE transform alone, so triangles skinned to a mirrored bone rasterise as back
    /// faces, and the material negates a back face's normal: that body region lights inside out.
    /// </summary>
    private static List<string> MirroredBones(MeshInstance3D node)
    {
        var found = new List<string>();
        if (node.Skeleton.IsEmpty || node.GetNodeOrNull<Skeleton3D>(node.Skeleton) is not Skeleton3D skeleton)
        {
            found.Add("(no skeleton)");
            return found;
        }

        int bones = skeleton.GetBoneCount();
        for (int bone = 0; bone < bones; bone++)
        {
            float determinant = skeleton.GetBoneGlobalPose(bone).Basis.Determinant();
            if (determinant < 0f)
            {
                found.Add($"{skeleton.GetBoneName(bone)} det={determinant:0.###}");
            }
        }

        found.Insert(0, $"{found.Count} of {bones} bones mirrored");
        return found;
    }

    public List<string> DescribeLooks(Vector3 eye, int take)
    {
        var rows = new List<(float Distance, uint Address, MeshInstance3D Node)>();
        foreach (DynamicEntityRecord rec in _entities.Values)
        {
            if (rec.Node is { } node && GodotObject.IsInstanceValid(node) && node.IsInsideTree() && node.IsVisibleInTree())
            {
                rows.Add((eye.DistanceTo(node.GlobalPosition), rec.Address, node));
            }
        }
        rows.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        var described = new List<string>();
        foreach ((float distance, uint address, MeshInstance3D node) in rows.GetRange(0, System.Math.Min(take, rows.Count)))
        {
            string look = _entities.TryGetValue(address, out DynamicEntityRecord? rec)
                ? $"alpha={rec.LastLook.Alpha:0.00} cam={rec.LastLook.CameraAlpha:0.00} scale={rec.LastLook.Scale:0.00} tint=({rec.LastLook.TintLanes.X:0.00},{rec.LastLook.TintLanes.Y:0.00},{rec.LastLook.TintLanes.Z:0.00},{rec.LastLook.TintLanes.W:0.00}) flags=0x{rec.LastLook.Flags:X}"
                : "look=?";
            var composites = new List<string>();
            foreach (HostBridge.GuestTextureComposite c in HostBridge.GetEntityTextureLayers(address, out _))
            {
                var modes = string.Join("", System.Array.ConvertAll(c.Layers, l =>
                    $"{l.Mode}{(l.HasTint ? $"t{l.Tint:X8}" : "")}{(l.Brightness != 1f ? $"b{l.Brightness:0.00}" : "")}"));
                composites.Add($"0x{c.Original:X8}{(c.Wildcard ? "W" : "")}{(c.Overlay ? "O" : "")}[{modes}]");
            }
            string model = node.HasMeta(MetaEntityModel) ? $"0x{(uint)node.GetMeta(MetaEntityModel).AsInt64():X8}" : "?";
            described.Add($"{address:X8} d={distance:0.0} model={model} mesh='{node.Mesh?.ResourceName}' {look} " +
                $"transparency={node.Transparency:0.00} layers=0x{node.Layers:X} composites={composites.Count} {string.Join(" ", composites)}");
        }
        return described;
    }

    public Dictionary<string, object?>? DescribeLighting(uint address)
    {
        if (address == 0u)
        {
            address = HostBridge.HeroEntityAddress();
        }

        if (!_entities.TryGetValue(address, out DynamicEntityRecord? rec) ||
            rec.Node is not { } node || !GodotObject.IsInstanceValid(node) || !node.IsInsideTree())
        {
            return null;
        }

        Vector3 at = node.GlobalPosition;
        var result = new Dictionary<string, object?>
        {
            ["address"] = $"{address:X8}",
            ["at"] = $"({at.X:0.0},{at.Y:0.0},{at.Z:0.0})",
            ["layers"] = $"0x{node.Layers:X}",
            ["nodeDeterminant"] = node.GlobalTransform.Basis.Determinant(),
            ["mirroredBones"] = MirroredBones(node),
            ["castShadow"] = node.CastShadow.ToString(),
        };

        foreach (string parameter in new[]
            { "probe_r", "probe_g", "probe_b", "lightmap_colour", "ambient_colour", "darkening_colour" })
        {
            Variant value = node.GetInstanceShaderParameter(parameter);
            result[parameter] = value.VariantType == Variant.Type.Nil ? "unset" : value.ToString();
        }

        var lights = new List<Light3D>();
        Refii.Lighting.Engine_LevelLights.SnapshotLights(lights);
        var reaching = new List<(float Distance, string Row)>();
        foreach (Light3D light in lights)
        {
            if (!light.IsInsideTree() || !light.Visible)
            {
                continue;
            }

            float range = light is OmniLight3D omni ? omni.OmniRange
                : light is SpotLight3D spot ? spot.SpotRange : 0f;
            float distance = at.DistanceTo(light.GlobalPosition);
            if (distance > range)
            {
                continue;
            }

            Color c = Refii.Lighting.Engine_LightColour.Linear(light);
            reaching.Add((distance,
                $"{light.Name} {light.GetType().Name} d={distance:0.0} range={range:0.0} " +
                $"energy={light.LightEnergy:0.00} colour=({c.R:0.00},{c.G:0.00},{c.B:0.00}) " +
                $"shadow={light.ShadowEnabled} casters=0x{light.ShadowCasterMask:X}"));
        }

        reaching.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        result["reaching"] = reaching.ConvertAll(row => row.Row);
        return result;
    }

    public List<Dictionary<string, object?>>? DescribeSurfaces(uint address)
    {
        if (!_entities.TryGetValue(address, out DynamicEntityRecord? rec) ||
            rec.Node is not { } node || !GodotObject.IsInstanceValid(node) ||
            Refii.Entities.Engine_BodyVariants.SourceMesh(node) is not { } mesh)
        {
            return null;
        }

        var rows = new List<Dictionary<string, object?>>();
        for (int surface = 0; surface < mesh.GetSurfaceCount(); ++surface)
        {
            var row = new Dictionary<string, object?>
            {
                ["surface"] = surface,
                ["name"] = mesh is ArrayMesh named ? named.SurfaceGetName(surface) : string.Empty,
            };

            if (mesh.SurfaceGetMaterial(surface) is ShaderMaterial material)
            {
                row["shader"] = Refii.Models.Engine_ShaderSpecialisation.PathOf(material.Shader);
                foreach (string parameter in new[]
                    { "albedo_tex", "normal_tex", "specular_tex", "emission_tex", "orm_tex" })
                {
                    if (material.GetShaderParameter(parameter).As<Texture2D>() is { } texture)
                    {
                        row[parameter] = texture.ResourcePath.Length != 0
                            ? texture.ResourcePath
                            : texture.ResourceName;
                    }
                }

                row["scissor"] = material.GetShaderParameter("alpha_scissor_on").AsBool();
            }
            else
            {
                row["material"] = mesh.SurfaceGetMaterial(surface)?.GetType().Name ?? "none";
            }

            rows.Add(row);
        }

        return rows;
    }

    /// <summary>The attachments hanging on one drawn entity, for the debug channel.</summary>
    public List<Dictionary<string, object?>> DescribeAttachments(uint address) =>
        _attachments.Describe(address, _entities.TryGetValue(address, out DynamicEntityRecord? rec) ? rec.Skeleton : null);

    public Dictionary<string, object?>? DescribeRig(uint address)
    {
        if (!_entities.TryGetValue(address, out DynamicEntityRecord? rec) || rec.Skeleton is not { } rig)
        {
            return null;
        }

        (int changes, int applies) = rig.ChangeCounts;
        Refii.Animations.Engine_ClipAnimator? fold = rec.Animator;
        return new Dictionary<string, object?>
        {
            ["bones"] = rig.BoneCount,
            ["guestBones"] = rig.GuestBoneCount,
            ["mapped"] = rig.Mapped,
            ["guestOnly"] = rig.GuestOnly,
            ["changed"] = changes,
            ["applied"] = applies,
            ["localReads"] = rig.LocalReads,
            ["channels"] = fold is not null ? fold.LastChannels : -1,
            ["runnerFlips"] = fold?.RigRunnerFlips ?? -1,
            ["topUid"] = fold?.LastTopUid ?? 0u,
            ["runnerUid"] = fold?.LastRunnerUid ?? 0u,
            ["topShare"] = fold?.LastTopShare ?? -1f,
            ["topKey"] = fold?.LastTopKey ?? 0u,
            ["shareSteps"] = fold?.RigShareSteps ?? -1,
        };
    }

    public string MostActiveRigs()
    {
        var rows = new List<(int Changes, int Applies, uint Address)>();
        for (int i = 0; i < _rigged.Count; ++i)
        {
            DynamicEntityRecord rec = _rigged[i];
            if (rec.Skeleton is not { } rig) continue;
            (int changes, int applies) = rig.ChangeCounts;
            if (applies > 0)
            {
                rows.Add((changes, applies, rec.Address));
            }
        }

        rows.Sort((a, b) => b.Changes.CompareTo(a.Changes));
        var line = new System.Text.StringBuilder();
        for (int i = 0; i < rows.Count && i < 3; ++i)
        {
            line.Append($" 0x{rows[i].Address:X8} {rows[i].Changes}/{rows[i].Applies} ({100.0 * rows[i].Changes / rows[i].Applies:0}%)");
        }

        return line.Length == 0 ? "none" : line.ToString();
    }

    private void SampleSimClock()
    {
        uint tick = HostBridge.SimTick;
        ++_renderFrames;

        if (_simClockStartMsec == 0)
        {
            _simClockStartMsec = Godot.Time.GetTicksMsec();
            _simTickLast = tick;
            return;
        }

        // INEQUALITY, not subtraction. The counter's reset behaviour across a level load is
        // not settled, so a difference is not a trustworthy count of ticks — but "it changed"
        // is trustworthy whatever the counter did.
        if (tick == _simTickLast)
        {
            ++_framesOnThisState;
            return;
        }

        // SKIPPED STATES, counted separately and defensively. A difference is only meaningful
        // while the counter is monotonic, and whether a level load resets it is unproven — so
        // an implausible step is DISCARDED rather than reported as a thousand lost frames. What
        // survives is the case that matters: the guest ticking faster than we draw, where we
        // never see some of the states it produced.
        uint delta = tick - _simTickLast;
        if (delta > 1u && delta < 1000u)
        {
            _simStatesSkipped += (int)(delta - 1u);
        }

        _simTickLast = tick;
        ++_simAdvances;

        // Bucket how long the state we just finished was on screen for. Index 0 is one frame.
        int shown = _framesOnThisState + 1;
        _framesOnThisState = 0;
        _stateRepeats[Mathf.Min(shown - 1, _stateRepeats.Length - 1)]++;
    }

    /// <summary>
    /// Renders the two clocks and the beat between them.
    ///
    /// Reports both rates because either one alone is unfalsifiable: a sim rate with no render
    /// rate beside it cannot say whether the mismatch is the guest running slow or Godot
    /// running fast, and those call for opposite responses.
    /// </summary>
    private string SimClockReport()
    {
        if (_simClockStartMsec == 0 || _simAdvances == 0)
        {
            return "\n    game tick: the guest has not advanced a tick yet";
        }

        float seconds = (Godot.Time.GetTicksMsec() - _simClockStartMsec) / 1000f;
        if (seconds < 1f)
        {
            return "\n    game tick: too little wall time to state a rate";
        }

        int settled = _stateRepeats[0] + _stateRepeats[1] + _stateRepeats[2] + _stateRepeats[3];
        int dominant = 0;
        for (int i = 1; i < _stateRepeats.Length; ++i)
        {
            if (_stateRepeats[i] > _stateRepeats[dominant])
            {
                dominant = i;
            }
        }

        bool locked = settled != 0 && _stateRepeats[dominant] >= (int)(0.95f * settled);

        return $"\n    game tick: the guest advanced {_simAdvances / seconds:0.#} time(s)/s, " +
            $"Godot drew {_renderFrames / seconds:0.#} frame(s)/s over {seconds:0.#}s" +
            $"\n    each game tick was shown for: " +
            $"1 frame x{_stateRepeats[0]}, 2 x{_stateRepeats[1]}, 3 x{_stateRepeats[2]}, " +
            $"4+ x{_stateRepeats[3]}" +
            (locked
                ? $" — {dominant + 1} frame(s) every time, so these two clocks are IN STEP"
                : " — an UNEVEN spread, which is two clocks beating; that shows as stutter " +
                  "however correct each sample is, and the answer to it is interpolation, " +
                  "never locking") +
            (_simStatesSkipped == 0
                ? ""
                : $"\n    game ticks we never sampled: {_simStatesSkipped} — the guest is " +
                  "ticking faster than we look at it");
    }

    private uint _simTickLast;

    private ulong _simClockStartMsec;

    private int _simStatesSkipped;

    private int _renderFrames;

    private int _simAdvances;

    private int _framesOnThisState;

    /// <summary>How many frames each sim state stayed on screen: 1, 2, 3, 4 or more.</summary>
    private readonly int[] _stateRepeats = new int[4];

    /// <summary>
    /// Eighty times a walking stride in one frame. Below this is movement; above it is either a
    /// scripted teleport or a read that straddled a write.
    /// </summary>
    private const float TeleportThreshold = 2.0f;

    private int _positionJumps;

    private int _positionSamples;

    private float _worstJump;

    private int _facingPairs;

    /// <summary>Enough pairs to see the relationship, few enough to read in one screen.</summary>
    private const int FacingPairLimit = 14;

    /// <summary>Quadrant counts for composite (morph-assembled) characters.</summary>
    private readonly int[] _facingBucketsComposite = new int[4];

    /// <summary>Quadrant counts for characters drawn from a single named model.</summary>
    private readonly int[] _facingBucketsNamed = new int[4];

    /// <summary>Renders one quadrant histogram, with the share that landed on target.</summary>
    private static string Quadrants(int[] buckets)
    {
        int total = buckets[0] + buckets[1] + buckets[2] + buckets[3];
        return total == 0
            ? "no moving samples"
            : $"0°={buckets[0]} 90°={buckets[1]} 180°={buckets[2]} 270°={buckets[3]} " +
              $"({100f * buckets[0] / total:0}% on target of {total})";
    }

    private int _facingSamples;

    private float _facingSum;

    /// <summary>Counts of samples nearest 0°, 90°, 180° and 270° off the direction of travel.</summary>
    private readonly int[] _facingBuckets = new int[4];

    private int _poseYawSamples;

    private float _poseYawSum;

    private float _poseYawWorst;

    /// <summary>
    /// A guest entity's transform, in Godot world space.
    ///
    /// Three conversions have to agree here and it is worth naming all three, because using
    /// any one alone is wrong:
    ///
    /// 1. N, the guest-to-Godot map this node lives in: <c>(x, y, z) -> (-x, z, y)</c>. That
    ///    is the level root's mirror composed with the per-placement swizzle, and it is what
    ///    <see cref="GameWorld"/>'s camera uses for the same reason — both are siblings of the
    ///    region rather than children of it.
    /// 2. R, the guest's rotation, taken from the quaternion with the guest's own formula
    ///    (sub_8220C8F0, <c>s = 2/|q|^2</c>) in ROW-vector form, so its rows are the local axes.
    /// 3. M, the map already baked into the mesh by Engine_MdlGeometry.ConvertZUpToYUp:
    ///    <c>(x, y, z) -> (x, z, -y)</c>.
    ///
    /// The basis is <c>N * R * M^-1</c>, and M^-1 sends e0, e1, e2 to localX, localZ and
    /// -localY — which is why the columns below are not localX/Y/Z in order.
    /// </summary>
    internal static Transform3D ToGodot(Vector3 position, Quaternion rotation)
    {
        float lengthSquared = (rotation.X * rotation.X) + (rotation.Y * rotation.Y) +
            (rotation.Z * rotation.Z) + (rotation.W * rotation.W);

        // A ROTATION QUATERNION IS UNIT. Anything else is not a rotation we can use, and the
        // old guard — finite and not near zero — let a great deal through: measured live,
        // character rotations arrived as `(0, 0, -8.98e34, 0)` and `(0, 0, 19169.12, -0)`.
        //
        // The second of those is the dangerous shape. The `s = 2/|q|²` form self-normalises, so
        // a wildly non-unit quaternion does not blow up — it quietly becomes a PERFECTLY VALID
        // rotation that has nothing to do with the character, and every downstream check passes.
        // Rejecting it makes the failure visible as "everyone faces one way" instead of
        // "everyone faces a plausible wrong way", and the counter below says how often.
        if (!float.IsFinite(lengthSquared) || lengthSquared < 0.98f || lengthSquared > 1.02f)
        {
            ++NonUnitRotations;
            return new Transform3D(Basis.Identity, ToGodot(position));
        }

        float s = 2f / lengthSquared;
        float x = rotation.X, y = rotation.Y, z = rotation.Z, w = rotation.W;

        var localX = new Vector3(
            1f - (s * ((y * y) + (z * z))),
            s * ((x * y) + (z * w)),
            s * ((x * z) - (y * w)));
        var localY = new Vector3(
            s * ((x * y) - (z * w)),
            1f - (s * ((x * x) + (z * z))),
            s * ((y * z) + (x * w)));
        var localZ = new Vector3(
            s * ((x * z) + (y * w)),
            s * ((y * z) - (x * w)),
            1f - (s * ((x * x) + (y * y))));

        return new Transform3D(
            new Basis(ToGodot(localX), ToGodot(localZ), -ToGodot(localY)),
            ToGodot(position));
    }

    /// <summary>Guest world space to Godot world space, outside the region root.</summary>
    private static Vector3 ToGodot(Vector3 guest) => new(-guest.X, guest.Z, guest.Y);

    /// <summary>
    /// Entity transforms whose quaternion was not unit and was refused. Run total.
    ///
    /// The number that says whether the bridge is handing us rotations at all. Non-zero means
    /// some entity's orientation source is still returning something that is not a rotation.
    /// </summary>
    public static int NonUnitRotations;

    /// <summary>
    /// Entity placements whose ORIGIN was not usable and was refused. Run total.
    ///
    /// Non-zero is not automatically a fault — a torn read of a position the guest is midway
    /// through writing is expected at some rate. A rate that CLIMBS is the fault, and one that
    /// reaches the renderer is a hang rather than a wrong pixel.
    /// </summary>
    public static int NonFinitePlacements;

    /// <summary>Squares to 1e18, three orders inside float's range, so a depth cannot overflow.</summary>
    private const float MaxPlacementCoordinate = 1e9f;

    private static bool IsUsablePlacement(Vector3 position) =>
        position.IsFinite() &&
        System.Math.Abs(position.X) < MaxPlacementCoordinate &&
        System.Math.Abs(position.Y) < MaxPlacementCoordinate &&
        System.Math.Abs(position.Z) < MaxPlacementCoordinate;
}
