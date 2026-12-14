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
    private System.Func<uint, float?>? _viewFadeAlphaOf;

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

    /// <summary>O(1) entity address -> live node lookup for parented Modern decals.</summary>
    public bool TryGetEntityNode(uint address, out Node3D? matched)
    {
        if (address != 0u &&
            _entities.TryGetValue(address, out DynamicEntityRecord? rec) &&
            rec.Node is { } candidate &&
            GodotObject.IsInstanceValid(candidate) &&
            candidate.IsInsideTree())
        {
            matched = candidate;
            return true;
        }

        matched = null;
        return false;
    }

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

    /// <summary>
    /// Where the body of one live entity is, for the consumer <see cref="NodeFor"/> answered null:
    /// not walked, walked with nothing stated, stated and building, or built.
    /// </summary>
    public Refii.Entities.Engine_FigureBody.State BodyStateOf(uint address) =>
        _entities.TryGetValue(address, out DynamicEntityRecord? rec)
            ? Refii.Entities.Engine_FigureBody.Of(
                rec.LastModelHash != 0u || rec.Node is not null,
                rec.Composite?.Parts?.Length ?? 0,
                rec.LastModelHash != 0u,
                NodeFor(address) is not null)
            : Refii.Entities.Engine_FigureBody.Of(false, 0, false, false);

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
    /// <summary>Never strip recorded surface arrays on exit when Godot's global ResourceLoader still caches the shared mesh.</summary>
    public static bool ShouldForgetEntityMeshOnExit(string? resourcePath, bool resourceLoaderCached) =>
        string.IsNullOrEmpty(resourcePath) || !resourceLoaderCached;

    public override void _ExitTree()
    {
        _shuttingDown = true;
        foreach (Mesh? mesh in _meshes.Values)
        {
            if (mesh is not null && GodotObject.IsInstanceValid(mesh) &&
                ShouldForgetEntityMeshOnExit(mesh.ResourcePath, !string.IsNullOrEmpty(mesh.ResourcePath) && ResourceLoader.HasCached(mesh.ResourcePath)))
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
        _pendingAppearanceDirty.Clear();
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
        _meshAabbCache.Clear();
        HasDrainedInitialDeltas = false;
        ActiveDynamicCount = 0;
        LastDeltaCount = 0;
        LastDeltaMs = 0.0;
        OracleMeshCulledCount = 0;
        OracleShadowCulledCount = 0;
        ClearCorpseState();
        if (ReferenceEquals(Current, this))
        {
            HeroPosition = null;
            PlayerTwoPosition = null;
        }
        GameCurrentOwner.Retire(ref Current, this);
        _retirementWorkers.Retire(() => { while (_completions.TryDequeue(out _)) { } });
    }

    /// <summary>The walk's refii.toml levers follow a live `cvar-set` from the first feed on.</summary>
    public override void _EnterTree()
    {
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
            case "far_rig_pose_hz":
                FarRigPoseHz = Refii.Entities.Engine_FarRigPoseRate.Clamp(Refii.Core.Engine_RefiiConfig.Float(
                    Refii.Core.Engine_RefiiConfig.Read(out _), name, 0f));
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
			if (_corpses.Count > 0)
			{
				if (_shuttingDown || (HostBridge.IsInGame && !HostBridge.WorldIsActive()))
				{
					ClearCorpseState();
				}
				else
				{
					_corpses.Step((float)delta, CurrentEyePosition(), SampleActiveGround);
				}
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
                            HostBridge.AppearanceDirtyMask pendingDirty =
                                _pendingAppearanceDirty.Remove(d.EntityAddr, out HostBridge.AppearanceDirtyMask buffered)
                                    ? buffered
                                    : HostBridge.AppearanceDirtyMask.None;
                            rec = new DynamicEntityRecord
                            {
                                Address = d.EntityAddr,
                                UniqueId = d.UniqueId,
                                DirtyMask = HostBridge.AppearanceDirtyMask.All | pendingDirty,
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
                        bool prevMultiMesh = rec.HasFlag(EntityStateFlags.MultiMesh);
                        bool prevHasInterior = rec.HasFlag(EntityStateFlags.HasInteriorMesh);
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

                        if (modelChanged ||
                            prevMultiMesh != rec.HasFlag(EntityStateFlags.MultiMesh) ||
                            prevHasInterior != rec.HasFlag(EntityStateFlags.HasInteriorMesh) ||
                            (d.ChangeMask & (byte)(HostBridge.EntityChangeMask.Model | HostBridge.EntityChangeMask.StaticMeta)) != 0)
                        {
                            rec.DirtyMask |= HostBridge.AppearanceDirtyMask.All;
                            rec.SetFlag(EntityStateFlags.NothingToDraw, false);
                            if (rec.MultiMesh is { } staleMm)
                            {
                                staleMm.HasSplit = false;
                            }
                        }

                        rec.LastDeltaChanged = isNew || d.Kind == (byte)HostBridge.EntityDeltaKind.Spawn || d.ChangeMask != 0;
                        rec.LastDeltaSeq = _deltaWalkSeq;
                        if (rec.LastDeltaChanged)
                        {
                            rec.DeferredStaticHiddenGen = -1;
                            rec.EmptyAnimLeafStreak = 0;
                            rec.DormantAnimPollCountdown = 0;
                        }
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

    private readonly Dictionary<uint, HostBridge.AppearanceDirtyMask> _pendingAppearanceDirty = new();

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
                var mask = (HostBridge.AppearanceDirtyMask)ev.DirtyMask;
                if (_entities.TryGetValue(ev.EntityAddr, out DynamicEntityRecord? rec))
                {
                    rec.DirtyMask |= mask;
                    rec.SetFlag(EntityStateFlags.NothingToDraw, false);
                    rec.DeferredStaticHiddenGen = -1;
                    rec.EmptyAnimLeafStreak = 0;
                    rec.DormantAnimPollCountdown = 0;
                    if (rec.Animator is not null)
                    {
                        rec.Animator.InvalidateMorph();
                        rec.DirtyMask &= ~HostBridge.AppearanceDirtyMask.MorphState;
                    }
                }
                else
                {
                    _pendingAppearanceDirty[ev.EntityAddr] = _pendingAppearanceDirty.TryGetValue(ev.EntityAddr, out HostBridge.AppearanceDirtyMask prev)
                        ? (prev | mask)
                        : mask;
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
        if (_reports < 10)
        {
            SampleSimClock();
        }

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
        int drained;
        while ((drained = HostBridge.DrainStaticWorldEvents(_staticEventScratch)) > 0)
        {
            Refii.Entities.Engine_StaticWorldRegistry.ApplyEvents(
                new System.ReadOnlySpan<HostBridge.StaticWorldEvent>(_staticEventScratch, 0, drained));
        }
        Refii.Entities.Engine_StaticWorldRegistry.MarkInitialEventsDrained();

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
        Refii.Entities.Engine_ViewFade.BeginWalk(_viewFadeAlphaOf ??= address =>
            _entities.TryGetValue(address, out DynamicEntityRecord? owner) ? owner.ToGuestEntity().Appearance.Alpha : null);

        // The half-res surface the highlight silhouettes are drawn into. Idempotent; builds
        // nothing until the post chain is up, since the layer reaches the screen only through it.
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
        _attachments.Refresh();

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
        uint playerOne = frameHeader.HeroP1Addr != 0u ? frameHeader.HeroP1Addr : heroAddress;
        uint playerTwo = frameHeader.HeroP2Addr;
        _morphPreviewHero = !title.HeroMorphPreviewHeld && _ticks >= _morphPreviewUntilTick ? 0u
            : title.HeroMorphPreviewPlayer switch { 1 => playerOne, 2 => playerTwo, _ => heroAddress };
        _headerDogs = frameHeader.SimTick != 0u
            ? (true, frameHeader.DogP1Addr, frameHeader.DogP2Addr)
            : (false, 0u, 0u);
        uint dogAddress = _headerDogs.Valid
            ? (_headerDogs.One != 0u ? _headerDogs.One : _headerDogs.Two)
            : title.CompanionEntityAddress;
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

        bool restated = title.RestatesEntities;
        bool cutsceneActive = Refii.Camera.Engine_CutsceneShot.Holds(HostBridge.IsInGame);
        bool outdoorsInSunlightGlobal = IsAnyViewOutdoorsInSunlight();
        float reachScaleGlobal = Refii.Lighting.Engine_ShadowReach.ReadShadowReachScale();
        float sunFarDepthGlobal = Refii.Lighting.Engine_LevelLighting.ActiveSunShadowDistance;
        Vector3 lightTravelGlobal = Refii.Lighting.Engine_LevelLighting.ActiveDirectionalLightTravelWorld;
        float shadowBleedRadiusGlobal = Refii.Core.Engine_VisibilityOracle.ComputeEffectiveShadowBleedRadius(
            reachScaleGlobal, sunFarDepthGlobal);
        bool placedShadowsEnabledGlobal = Refii.Lighting.Engine_LevelLights.PlacedShadowsEnabled;
        int staticHiddenGen = Refii.Entities.Engine_StaticWorldRegistry.HiddenGeneration;
        BeginRowTiming();
        Refii.Core.Engine_FramePhases.Lap("ent.setup", ref setupFrom);
        foreach (DynamicEntityRecord rec in _entities.Values)
        {
            CloseRow();
            bool rowChangedThisWalk = rec.LastDeltaSeq == _deltaWalkSeq && rec.LastDeltaChanged;
            bool recIsPrincipal = rec.Address == heroAddress || rec.Address == playerTwo || IsPrincipal(rec.Address);
            if (ShouldFastSkipSettledNodelessRecord(
                    rowChangedThisWalk,
                    rec.DirtyMask,
                    recIsPrincipal,
                    hasNode: rec.Node is not null,
                    hasAnimator: rec.Animator is not null,
                    hasDisarticulated: rec.Disarticulated is not null,
                    hasPendingCrumble: rec.PendingCrumble is not null,
                    hasCorpse: rec.Corpse is not null,
                    rec.DeferredStaticHiddenGen,
                    staticHiddenGen,
                    nothingToDraw: rec.HasFlag(EntityStateFlags.NothingToDraw),
                    rec.ModelHash,
                    dueForNothingToDrawReconcile: rec.ModelHash == 0u && Due(rec.Address, ReconcileTicks * 8),
                    titleRestatesEntities: restated))
            {
                ++_prologueSkipped;
                continue;
            }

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

            // Host-ownership contract: static `.save` records mounted in Engine_StaticWorldRegistry
            // stay host-owned until C++ emits StaticWorldEventKind.EntityBecameDynamic. Pre-arm
            // snapshots drained during LoadHold must never build duplicate dynamic nodes or hide static props.
            bool isPrincipal = recIsPrincipal;
            if (Refii.Entities.Engine_StaticWorldRegistry.ShouldDeferDynamicCreation(entity.RecordHash, isPrincipal))
            {
                RetireStaticOwnedDuplicateNode(rec);
                if (!isPrincipal &&
                    rec.Node is null && rec.Animator is null && rec.Disarticulated is null &&
                    rec.PendingCrumble is null && rec.Corpse is null)
                {
                    rec.DirtyMask = HostBridge.AppearanceDirtyMask.None;
                    rec.DeferredStaticHiddenGen = staticHiddenGen;
                }
                ++_prologueSkipped;
                skipTicks += SectionClock() - prologueFrom;
                continue;
            }
            rec.DeferredStaticHiddenGen = -1;

            if (IsZeroDrawDistanceHidden(isPrincipal, rec.HasFlag(EntityStateFlags.HasDrawRange), rec.DrawDistance))
            {
                RetireStaticOwnedDuplicateNode(rec);
                ++_prologueSkipped;
                skipTicks += SectionClock() - prologueFrom;
                continue;
            }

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
                !rec.HasFlag(EntityStateFlags.AwaitingComposite) &&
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
            bool hasPreExistingNode = rec.Node is { } preNode && GodotObject.IsInstanceValid(preNode);
            if (!hasPreExistingNode && !LoadHold &&
                Refii.Entities.Engine_EntityCreateBudget.Defer(
                    _createdThisFrame,
                    MaxGameplayCreationsPerFrame,
                    _createTicksThisFrame * 1000.0 / System.Diagnostics.Stopwatch.Frequency,
                    DefaultEntityCreateBudgetMs))
            {
                ++_creationsDeferred;
                ++_awaitingCreate;
                prologueTicks += SectionClock() - prologueFrom;
                continue;
            }

            long resolveFrom = !hasPreExistingNode ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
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
                        staleComp.SinglePart = null;
                    }
                    rec.SetFlag(EntityStateFlags.AwaitingComposite, false);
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
                    rec.SetFlag(EntityStateFlags.AwaitingComposite, false);
                    ++_withModel;
                    ++_composites;
                    rec.SetFlag(EntityStateFlags.NothingToDraw, false);
                }
                else if (ResolveMultiMesh(rec, out bool hasMultiParts) is { } multiple)
                {
                    resolvedMesh = multiple;
                    rec.SetFlag(EntityStateFlags.AwaitingComposite, false);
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
                    bool nothingToDraw = !hasCompositeParts && !hasMultiParts;
                    rec.SetFlag(EntityStateFlags.NothingToDraw, nothingToDraw);
                    if (nothingToDraw)
                    {
                        rec.DirtyMask = HostBridge.AppearanceDirtyMask.None;
                    }
                    prologueTicks += SectionClock() - prologueFrom;
                    continue;
                }
            }
            else if (EyesOf(rec) is { Length: > 0 } eyes)
            {
                ++_withModel;
                HostBridge.GuestTextureComposite[] eyeLayers = TryTextureLayersOf(rec);
                resolvedMesh = ComposeParts(
                    BodyAndEyes(rec, entity.ModelHash, eyes),
                    eyeLayers.Length > 0 ? eyeLayers : null);
                if (resolvedMesh is null)
                {
                    rec.SetFlag(EntityStateFlags.AwaitingComposite, true);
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
                else
                {
                    rec.SetFlag(EntityStateFlags.AwaitingComposite, false);
                }

                ++_composites;
            }
            else
            {
                ++_withModel;

                HostBridge.GuestTextureComposite[] singleLayers = TryTextureLayersOf(rec);
                if (singleLayers.Length > 0)
                {
                    Mesh? layeredMesh = ComposeParts(SinglePartOf(rec, entity.ModelHash), singleLayers);
                    if (layeredMesh is not null)
                    {
                        resolvedMesh = layeredMesh;
                        rec.SetFlag(EntityStateFlags.AwaitingComposite, false);
                        ++_composites;
                    }
                    else
                    {
                        rec.SetFlag(EntityStateFlags.AwaitingComposite, true);
                        if (rec.NodeMesh is { } heldLayeredMesh)
                        {
                            resolvedMesh = heldLayeredMesh;
                        }
                        else if (_meshes.TryGetValue(entity.ModelHash, out Mesh? fallbackBuiltMesh))
                        {
                            resolvedMesh = fallbackBuiltMesh;
                        }
                        else
                        {
                            ++_awaitingBuild;
                            Resolve(entity.ModelHash);
                            prologueTicks += SectionClock() - prologueFrom;
                            continue;
                        }
                    }
                }
                else
                {
                    rec.SetFlag(EntityStateFlags.AwaitingComposite, false);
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
            if (!hasPreExistingNode && resolveFrom != 0L)
            {
                _createTicksThisFrame += System.Diagnostics.Stopwatch.GetTimestamp() - resolveFrom;
            }
            DueLap(DueResolve);

            created = false;
            MeshInstance3D? existingNode = rec.Node;
            bool hasExistingNode = existingNode is not null && GodotObject.IsInstanceValid(existingNode);
            if (!hasExistingNode)
            {
                int maxCreations = LoadHold ? MaxCreationsPerLoadFrame : MaxGameplayCreationsPerFrame;
                double budgetMs = LoadHold ? CreateMillisecondsPerLoadFrame : DefaultEntityCreateBudgetMs;
                double createSpentMs = _createTicksThisFrame * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                if (Refii.Entities.Engine_EntityCreateBudget.Defer(
                        _createdThisFrame, maxCreations, createSpentMs, budgetMs))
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

                // Do NOT promote static ownership from C# here: C++ StaticWorldEventKind.EntityBecameDynamic
                // (drained before ApplyEntityDeltaStream) is the sole authority for handing a static `.save`
                // record to dynamic GameEntities. Calling NotifyEntityBecameDynamic here during pre-arm walks
                // hides static buildings on the host right before C++ stationary-consumption despawns the dynamic copy.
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
                if (entity.ModelHash == 0u && rec.HasFlag(EntityStateFlags.HasInteriorMesh))
                {
                    Refii.Level.Engine_ClassicRoofs.Track(entity.Address, node, rec.MultiMesh?.InteriorParts);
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

                bool deferPostCreate = !LoadHold && !IsPrincipal(entity.Address);
                if (!deferPostCreate)
                {
                    if (Refii.Physics.Engine_ClothBody.Attach(node, mesh, PartPathsOf(mesh)) is { } cloth)
                    {
                        LightEntity(cloth);
                    }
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
                if (deferPostCreate)
                {
                    _postCreateQueue.Enqueue((rec, node, mesh));
                }
                else
                {
                    Refii.Entities.Engine_ShadowProxy.Sync(node);
                }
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
                        Aabb wb = propWorld * GetCachedMeshAabb(mesh);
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
                    Refii.Models.Engine_ModernFur.Refresh(node);
                    Refii.Models.Engine_ClassicFur.Instance?.Refresh(node);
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
                        Aabb wb = propWorld * GetCachedMeshAabb(mesh);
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

            // Each split half at its own camera's fade (player two's camera's book; Engine_ViewFade).
            Refii.Entities.Engine_ViewFade.Sync(node, entity.Address, effectiveAppearance, IsPrincipal(entity.Address));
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
                node, entity.Highlighted, entity.HighlightColour, entity.Highlight, entity.Address);

            DueLap(DueLook);

            if (rec.DirtyMask != HostBridge.AppearanceDirtyMask.None &&
                rec.Skeleton is null &&
                rec.Composite is null &&
                rec.MultiMesh is null &&
                !rec.HasFlag(EntityStateFlags.AwaitingComposite))
            {
                rec.DirtyMask = HostBridge.AppearanceDirtyMask.None;
            }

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
                        Aabb wb = propWorld * GetCachedMeshAabb(placedPropMesh);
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
                        Aabb intWb = intWorld * GetCachedMeshAabb(intMesh);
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
                    Aabb nodeCustomAabb = node.CustomAabb;
                    bool hasLiveExtent = nodeCustomAabb.Size.LengthSquared() > 1e-4f;
                    rec.LastLiveBoundsLocalCenter = hasLiveExtent ? nodeCustomAabb.GetCenter() : Vector3.Zero;
                    rec.HasLiveBoundsCenter = hasLiveExtent;
                    float eyeDistanceSq = 0f;
                    if (measurable)
                    {
                        eyeDistanceSq = NearestEyeDistanceSq(rigAt);
                        if (hasLiveExtent)
                        {
                            float boundsDistanceSq = NearestEyeDistanceSq(ResolveRigBoundsCenter(rec, rigWorld));
                            if (boundsDistanceSq < eyeDistanceSq)
                            {
                                eyeDistanceSq = boundsDistanceSq;
                            }
                        }
                    }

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
                    bool sunShadowVisible = false;
                    bool occludedShadowPoseDue = false;
                    var visTier = Refii.Core.Engine_VisibilityOracle.VisibilityTier.VisibleNear;
                    Vector3 boundsHalf = new(0.55f, 0.95f, 0.55f);
                    bool entityIndoors = !principal && IsEntityIndoors(rec);
                    bool disarticulated = rec.Disarticulated is not null;
                    bool neverPosed = rec.BoneWriteAskedMs == 0ul;
                    bool cutsceneStageRig = IsCutsceneStageRig(cutsceneActive, eyeDistanceSq, measurable);
                    bool settledStaticProp = !principal && !cutsceneStageRig && !disarticulated && !entity.Changed && !created && !Due(entity.Address, 6) &&
                        rec.MoverIndex < 0 &&
                        rec.AnimatingIndex < 0 &&
                        rec.ReblendingIndex < 0 &&
                        rec.Animator is { } existingAnim &&
                        !existingAnim.IsCharacterRig && existingAnim.IsSettled;
                    float bleedRadiusForRig = (!holdingForPendingCrumbleBuild && !disarticulated && !settledStaticProp)
                        ? shadowBleedRadiusGlobal
                        : 0f;
                    if (measurable && !principal)
                    {
                        bool isCharacterRig = rec.Animator is { IsCharacterRig: true } ||
                            (rec.Animator is null && rig.BoneCount >= 40);
                        Aabb? localBounds = hasLiveExtent
                            ? nodeCustomAabb
                            : (node.Mesh is { } m ? GetCachedMeshAabb(m) : (Aabb?)null);
                        (Vector3 boundsCenter, Vector3 computedHalf) =
                            Refii.Core.Engine_VisibilityOracle.ComputeSkinnedEntityWorldBounds(
                                rigWorld, localBounds, isCharacterRig, hasLiveExtent);
                        boundsHalf = computedHalf;
                        float nearGuard = isCharacterRig ? 0.35f : 0.25f;
                        if (visSlot < 0)
                        {
                            Refii.Core.Engine_VisibilityOracle.VisibilityCategory category = isCharacterRig
                                ? Refii.Core.Engine_VisibilityOracle.VisibilityCategory.Character
                                : (Refii.Level.Engine_StaticHiZCuller.IsClothPropPath(ModelKeyFor(entity.ModelHash))
                                    ? Refii.Core.Engine_VisibilityOracle.VisibilityCategory.Cloth
                                    : Refii.Core.Engine_VisibilityOracle.VisibilityCategory.Prop);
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

                        if (visSlot >= 0)
                        {
                            float itemExtent = System.MathF.Max(boundsHalf.X, System.MathF.Max(boundsHalf.Y, boundsHalf.Z)) * 2.0f;
                            bool canCastShadow = rec.CasterFlags == 0xFFFFFFFFu || (rec.CasterFlags & 0x40u) == 0u;
                            float reach = itemExtent >= 8.0f
                                ? 1000.0f
                                : Refii.Lighting.Engine_ShadowReach.CalculateShadowReach(itemExtent, 1.0f);
                            if (rec.Skeleton is not null && itemExtent < 8.0f)
                            {
                                float skinnedCap = Refii.Lighting.Engine_ShadowReach.ComputeSkinnedShadowRange(1.0f, 0f);
                                if (skinnedCap > 0f)
                                {
                                    reach = System.MathF.Min(reach, skinnedCap);
                                }
                            }
                            float baseReach = (!entityIndoors && canCastShadow) ? reach : 0f;
                            Refii.Core.Engine_VisibilityOracle.SetShadowMetadata(visSlot, baseReach, entityIndoors);
                            visTier = Refii.Core.Engine_VisibilityOracle.UpdateAndQueryRig(
                                visSlot,
                                boundsCenter,
                                boundsHalf,
                                nearGuard,
                                PoseFullRateRadius,
                                lightTravelGlobal,
                                sunFarDepthGlobal,
                                reachScaleGlobal,
                                itemExtent,
                                entityIndoors,
                                outdoorsInSunlightGlobal,
                                bleedRadiusForRig,
                                out justWokeUp,
                                out sunShadowVisible,
                                out occludedShadowPoseDue);
                            oracleOccluded = visTier == Refii.Core.Engine_VisibilityOracle.VisibilityTier.Occluded;
                            oracleFrustumCulled = visTier == Refii.Core.Engine_VisibilityOracle.VisibilityTier.FrustumCulled;
                            if (justWokeUp)
                            {
                                rec.SetFlag(EntityStateFlags.NeedsAnimWakeRefresh, true);
                            }
                        }
                    }

                    bool oracleCulled = oracleOccluded || oracleFrustumCulled;
                    bool inView = cutsceneStageRig ||
                        (!oracleCulled && ShouldPoseInView(principal, entity.Highlighted, PosedThisTick(rec, measurable, rigWorld)));

                    if (!Refii.Core.Engine_RendererMode.ClassicActive && (inView || principal) && IsDynamicShadowEntity(rec))
                    {
                        _dynamicCasterPositions.Add(rigAt);
                        _dynamicCasterAddresses.Add(entity.Address);
                    }

                    bool fullRate = !measurable || principal ||
                        eyeDistanceSq <= PoseFullRateRadius * PoseFullRateRadius;
                    bool everyFrame = principal || disarticulated || (rec.MoverIndex >= 0 && fullRate);
                    sbyte everyFrameCode = (sbyte)((everyFrame ? 1 : 0) | (principal ? 2 : 0));
                    if (rec.CachedEveryFrame != everyFrameCode)
                    {
                        rec.CachedEveryFrame = everyFrameCode;
                        Refii.Entities.Engine_ShadowSkeletons.SetEveryFrame(
                            rig.Node, everyFrame, isPrincipal: principal);
                    }
                    bool isCharRig = (rec.Animator is { } existingCharAnim && existingCharAnim.IsCharacterRig) ||
                        rig.BoneCount >= 20;
                    bool useDedicatedShadowSkel = Refii.Entities.Engine_ShadowSkeletons.ShouldUseDedicatedShadowSkeleton(
                        hasHiddenParts: Refii.Entities.Engine_HiddenPartModifier.HasActiveHiddenParts(rig.Node),
                        everyFrame: everyFrame,
                        isFarRig: !fullRate,
                        placedShadowsEnabled: placedShadowsEnabledGlobal,
                        isCharacter: isCharRig);
                    sbyte dedicatedCode = (sbyte)(useDedicatedShadowSkel ? 1 : 0);
                    if (rec.CachedDedicatedShadowSkel != dedicatedCode)
                    {
                        rec.CachedDedicatedShadowSkel = dedicatedCode;
                        Refii.Entities.Engine_ShadowSkeletons.SyncSkeletonSharing(rig.Node, useDedicatedShadowSkel);
                    }
                    if (occludedShadowPoseDue && visSlot >= 0)
                    {
                        Refii.Entities.Engine_ShadowSkeletons.RequestShadowBleedWrite(rig.Node);
                        shadowBleedPose = true;
                    }

                    if (!Refii.Core.Engine_CullingAudit.FreezeFreeCamActive)
                    {
                        bool cullMesh = !principal && !cutsceneStageRig && oracleOccluded;
                        bool cullShadow = !principal && (
                            ((oracleOccluded || oracleFrustumCulled) && !sunShadowVisible) ||
                            (!entityIndoors && outdoorsInSunlightGlobal && !sunShadowVisible));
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
                            // Host-ownership contract: once crumble physics takes over on Godot, run
                            // locally without per-frame GetEntityPose polling; sample guest bones only
                            // while actively reassembling or on sparse staggered recovery checks.
                            bool sampleGuestBones = shatter.IsReassembling ||
                                (guestFrameChanged && Due(entity.Address, 15));
                            int boneCap = System.Math.Min(rig.BoneCount, _guestBonesScratch.Length);
                            int validCount = 0;
                            bool hasGuest = sampleGuestBones && rig.TrySampleGuestWorldBones(
                                entity.Address,
                                entityWorld,
                                new System.Span<Vector3>(_guestBonesScratch, 0, boneCap),
                                out validCount);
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
                if (!Refii.Core.Engine_RendererMode.ClassicActive && inView && measurable)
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
        DrainPostCreateWork();

        long batchFrom = System.Diagnostics.Stopwatch.GetTimestamp();
        _poseBatch.Finish();
        long batchTicks = System.Diagnostics.Stopwatch.GetTimestamp() - batchFrom;
        clipTicks += batchTicks;
        long afterPoseFrom = System.Diagnostics.Stopwatch.GetTimestamp();
        foreach (DynamicEntityRecord posedRec in _afterPose)
        {
            MeshInstance3D posedNode = posedRec.Node!;
            Refii.Entities.Engine_EntitySkeleton posedRig = posedRec.Skeleton!;
            StateVisibleExtent(
                posedRec, posedNode, posedRig, in toWorld,
                forceImmediate: cutsceneActive || posedNode.CustomAabb.Size.LengthSquared() < 1e-4f);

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
            GD.Print($"[game-entities] static world (HostVfsOwned): {staticWorldStats.TrackedRecords} record(s) — " +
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
        GD.Print($"[game-entities] {unriggedCount} drawn entities still have no skeleton ({_awaitingRigList.Count} awaiting retry)");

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

        uint one = _principals.One;
        uint two = _principals.Two;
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
    /// Puts every attached child on its parent's bone, after the parents have been placed and
    /// posed this frame. A child whose parent is not drawn — off in an unloaded part of the
    /// world, or without a rig — keeps the guest's own placement, which is what it had before.
    /// </summary>
    /// <summary>Attached children placed on the guest's own statement because no host bone could take them.</summary>
    public static long AttachedOnStated;

    internal static Transform3D StepMeshlessRecord(
        DynamicEntityRecord rec,
        in Transform3D stated,
        uint guestTick,
        ulong frame,
        ulong nowUsec,
        double drawTick)
    {
        if (rec.MeshlessDrawnFrame != frame)
        {
            rec.Timeline ??= new Refii.Core.Engine_TickTimeline(stillWhenUnchanged: false);
            if (rec.MeshlessObservedSeq == 0u)
            {
                if (IsUsablePlacement(rec.PreviousPosition) &&
                    rec.PreviousPosition.DistanceTo(rec.Position) <= Refii.Core.Engine_TickTimeline.TeleportMetres)
                {
                    rec.Timeline.Reset(
                        guestTick > 0u ? guestTick - 1u : 0u,
                        ToGodot(rec.PreviousPosition, rec.PreviousRotation));
                    rec.Timeline.Observe(guestTick, stated);
                }
                else
                {
                    rec.Timeline.Reset(guestTick, stated);
                }

                rec.MeshlessObservedSeq = rec.LastDeltaSeq != 0u ? rec.LastDeltaSeq : 1u;
            }
            else if (rec.LastDeltaSeq != rec.MeshlessObservedSeq)
            {
                if (rec.Timeline.Newest.Origin.DistanceTo(stated.Origin) >
                    Refii.Core.Engine_TickTimeline.TeleportMetres)
                {
                    rec.Timeline.Reset(guestTick, stated);
                }
                else
                {
                    rec.Timeline.Observe(guestTick, stated);
                }

                rec.MeshlessObservedSeq = rec.LastDeltaSeq;
            }

            rec.DrawnTransform = rec.Timeline.Advance(nowUsec, drawTick);
            rec.HasDrawn = true;
            rec.MeshlessDrawnFrame = frame;
        }

        return rec.DrawnTransform;
    }

    public bool TryGetStatedAndDrawnTransform(uint address, out Transform3D stated, out Transform3D drawn)
    {
        if (address != 0u && _entities.TryGetValue(address, out DynamicEntityRecord? rec))
        {
            if (rec.Node is { } node && GodotObject.IsInstanceValid(node))
            {
                drawn = rec.HasDrawn ? rec.DrawnTransform : node.Transform;
                stated = StatedOf(address, drawn);
                return true;
            }

            if (rec.HasUsablePlacement)
            {
                stated = ToGodot(rec.Position, rec.Rotation);
                drawn = StepMeshlessRecord(
                    rec,
                    in stated,
                    Refii.Core.Engine_TickClock.GuestGameTick,
                    Engine.GetProcessFrames(),
                    Refii.Entities.Engine_DrawnFrame.NowUsec,
                    Refii.Entities.Engine_DrawnFrame.DrawTick);
                return true;
            }
        }

        stated = Transform3D.Identity;
        drawn = Transform3D.Identity;
        return false;
    }

    /// <summary>
    /// Returns true when <paramref name="address"/> resolves to a live dynamic entity (including
    /// meshless dynamic entities such as spell projectiles awaiting or without a mesh) rather than
    /// a static-world-owned prop.
    /// </summary>
    public bool IsDynamicEntity(uint address) =>
        address != 0u &&
        _entities.TryGetValue(address, out DynamicEntityRecord? rec) &&
        ((rec.Node is { } node && GodotObject.IsInstanceValid(node)) ||
         ((rec.ModelHash != 0u || rec.HasUsablePlacement) &&
          !Refii.Entities.Engine_StaticWorldRegistry.IsOwnedByStaticWorld(rec.RecordHash)));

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

    private readonly List<uint> _weaponChildrenScratch = new();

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

    /// <summary>Cached single-element path arrays keyed by <see cref="MetaEntityModel"/> hash when a mesh carries neither <c>part_paths</c> nor <c>ResourcePath</c>.</summary>
    private static readonly System.Collections.Generic.Dictionary<uint, string[]> _partPathsByModelHash = new();

    public static bool IsFurnitureModelPath(string path) =>
        Refii.Entities.Engine_EntityAttachments.IsFurnitureModelPath(path);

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
        rec.CachedEveryFrame = -1;
        rec.CachedDedicatedShadowSkel = -1;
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

    private const int MaxRigRetries = 12;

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
    /// <summary>
    /// Fast-path gate skipping unchanged, nodeless, non-principal <c>StaticDeferred</c> or
    /// <c>NothingToDraw</c> entity records before marshaling <see cref="HostBridge.GuestEntity"/>
    /// or opening per-row timing scopes. Pure.
    /// </summary>
    public static bool ShouldFastSkipSettledNodelessRecord(
        bool rowChangedThisWalk,
        HostBridge.AppearanceDirtyMask dirtyMask,
        bool isPrincipal,
        bool hasNode,
        bool hasAnimator,
        bool hasDisarticulated,
        bool hasPendingCrumble,
        bool hasCorpse,
        int deferredStaticHiddenGen,
        int currentStaticHiddenGen,
        bool nothingToDraw,
        uint modelHash,
        bool dueForNothingToDrawReconcile,
        bool titleRestatesEntities)
    {
        if (rowChangedThisWalk ||
            dirtyMask != HostBridge.AppearanceDirtyMask.None ||
            isPrincipal ||
            hasNode ||
            hasAnimator ||
            hasDisarticulated ||
            hasPendingCrumble ||
            hasCorpse)
        {
            return false;
        }

        if (currentStaticHiddenGen >= 0 && deferredStaticHiddenGen == currentStaticHiddenGen)
        {
            return true;
        }

        return nothingToDraw &&
               modelHash == 0u &&
               !dueForNothingToDrawReconcile &&
               !titleRestatesEntities;
    }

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

    private uint _playerTwoReported;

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
    private static NodePath? _interiorChildPath;
    private static NodePath InteriorChildPath => _interiorChildPath ??= new NodePath(InteriorChildName);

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

        if (node.GetNodeOrNull<GeometryInstance3D>(InteriorChildPath) is { } interior)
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
        if (node.GetNodeOrNull<GeometryInstance3D>(InteriorChildPath) is { } interior)
        {
            Refii.Lighting.Engine_LevelBakedLighting.LightEntityAt(interior, local, sky.Lighting);
        }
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

    private int _morphPreviewGeneration;

    private int _morphPreviewUntilTick;

    /// <summary>Composites built with at least one morphed part; run total.</summary>
    private int _compositesMorphed;

    private int _prologueSkipped;

    private System.Func<HostBridge.GuestEntity, Transform3D>? _entityRecipeTransform;

    /// <summary>Entities the loop left alone because their statement had not moved; run total.</summary>
    public static long UnchangedSkipped => _unchangedSkippedTotal;

    private int _unchangedSkipped;

    private static long _unchangedSkippedTotal;

    /// <summary>Hard ceiling on new entity node builds per gameplay frame so sudden combat waves spread smoothly.</summary>
    private const int MaxGameplayCreationsPerFrame = 6;

    /// <summary>The same limit while the world holds the guest behind its loading screen.</summary>
    private const int MaxCreationsPerLoadFrame = 2048;

    /// <remarks>Creation time only (see the budget check); the prop streamer takes 100 ms a held frame.</remarks>
    private const double CreateMillisecondsPerLoadFrame = 40.0;

    /// <summary>Set by the world while it holds the guest for the region build.</summary>
    public bool LoadHold { get; set; }

    /// <summary>Re-evaluates visibility ranges across unrigged dressing props and rigged characters.</summary>
    public void UpdateAllVisibilityRanges()
    {
        foreach (DynamicEntityRecord rec in _entities.Values)
        {
            if (rec.Node is not { } node || !GodotObject.IsInstanceValid(node) || node.Mesh is null)
            {
                continue;
            }

            if (!rec.HasFlag(EntityStateFlags.Principal) && rec.HasFlag(EntityStateFlags.HasDrawRange))
            {
                rec.DrawRange = Refii.Level.Engine_PropDrawRange.EntityRange(rec.DrawDistance, rec.DrawFadeFactor);
                if (rec.DrawRange is { } range)
                {
                    Refii.Level.Engine_PropDrawRange.StampEntity(node, range);
                }
                else
                {
                    node.RemoveMeta(Refii.Level.Engine_PropDrawRange.Meta);
                }
            }

            if (rec.HasFlag(EntityStateFlags.Unrigged))
            {
                Refii.Entities.Engine_EntityPropLevers.ApplyVisibilityRange(node, node.Mesh);
            }
            else if (rec.DrawRange is not null)
            {
                Refii.Level.Engine_PropDrawRange.Apply(node);
            }
            else if (node.VisibilityRangeEnd != 0f)
            {
                node.VisibilityRangeEnd = 0f;
            }
        }
    }

    private int _createdThisFrame;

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

    /// <summary>One part loaded ahead of its assembly: the mesh, or what loading it threw.</summary>
    private readonly record struct PreloadedPart(
        Mesh? Mesh, System.Runtime.ExceptionServices.ExceptionDispatchInfo? Error);

    /// <summary>Thrown composite builds per part list, and how many are asked again before the null is cached.</summary>
    private readonly Dictionary<string, int> _compositeFailures = new();

    private const int CompositeBuildRetries = 3;

    /// <summary>Assembled composite meshes, keyed by their part list — a crowd shares parts.</summary>
    private readonly Dictionary<string, Mesh?> _composed = new();

    private readonly Dictionary<string, Mesh?> _composedProvisional = new(System.StringComparer.Ordinal);

    private readonly Dictionary<string, int> _compositeStubReturns = new(System.StringComparer.Ordinal);

    private int _compositeIndexVersion = -1;

    private int _composites;

    /// <summary>Entities drawn this tick from a multi-mesh appearance component (id 5).</summary>
    private int _multiMesh;

    /// <summary>Mesh records those components stated this tick.</summary>
    private int _multiMeshParts;

    private int _builtParts;

    private int _compositePartsDrawn;

    private int _compositePartsMissing;

    private int _compositePartsUnresolved;

    private const int ExtentSettledRestateTicks = 300;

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

    /// <summary>
    /// The light zone player two's view stands in: player two's own on split screen, else the
    /// hero's (one view). Read once a guest frame.
    /// </summary>
    public static uint SecondViewZone { get; private set; } = Refii.Models.Engine_ClassicZones.Outdoors;

    /// <summary>Active dynamic character positions from the last walk that can cast dynamic shadows.</summary>
    private static readonly List<Vector3> _dynamicCasterPositions = new();

    /// <summary>Active dynamic character guest addresses from the last walk for display-rate volumetric capsule snapshots.</summary>
    private static readonly List<uint> _dynamicCasterAddresses = new();

    /// <summary>Cached local AABBs by Mesh instance ID so hot-path bounds updates avoid repeated C++ GetAabb() calls.</summary>
    private readonly Dictionary<ulong, Aabb> _meshAabbCache = new();

    private Aabb GetCachedMeshAabb(Mesh mesh)
    {
        ulong meshId = mesh.GetInstanceId();
        if (!_meshAabbCache.TryGetValue(meshId, out Aabb cached))
        {
            cached = mesh.GetAabb();
            _meshAabbCache[meshId] = cached;
        }
        return cached;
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

    private bool IsBuildingOccluded(DynamicEntityRecord rec, float eyeDistanceSq, uint viewerZone)
    {
        uint entityZone = EntityLightZoneOf(rec);
        bool indoors = entityZone != 0u && entityZone != Refii.Models.Engine_ClassicZones.Outdoors;
        bool heroIndoors = viewerZone != 0u && viewerZone != Refii.Models.Engine_ClassicZones.Outdoors;
        float indoorCull = PoseFullRateRadius;
        float outdoorCull = PoseFullRateRadius + 10f;
        if (!heroIndoors && indoors && eyeDistanceSq > indoorCull * indoorCull)
        {
            return true;
        }
        if (heroIndoors && indoors && entityZone != viewerZone)
        {
            return true;
        }
        if (heroIndoors && !indoors && eyeDistanceSq > outdoorCull * outdoorCull)
        {
            return true;
        }
        return false;
    }

    private static Vector3 ResolveRigBoundsCenter(DynamicEntityRecord rec, Transform3D rigWorld) =>
        rec.HasLiveBoundsCenter ? rigWorld * rec.LastLiveBoundsLocalCenter : rigWorld.Origin;

    private static bool IsCutsceneStageRig(bool cutsceneActive, float minEyeDistanceSq, bool measurable) =>
        cutsceneActive && (!measurable || minEyeDistanceSq <= PoseFullRateRadius * PoseFullRateRadius);

    private float MinRigEyeDistanceSq(DynamicEntityRecord rec, Transform3D rigWorld)
    {
        float distSq = NearestEyeDistanceSq(rigWorld.Origin);
        if (rec.HasLiveBoundsCenter)
        {
            float boundsDistSq = NearestEyeDistanceSq(ResolveRigBoundsCenter(rec, rigWorld));
            if (boundsDistSq < distSq)
            {
                distSq = boundsDistSq;
            }
        }
        return distSq;
    }

    private bool InViewForRepose(DynamicEntityRecord rec, Transform3D toWorld)
    {
        bool cutsceneActive = Refii.Camera.Engine_CutsceneShot.Holds(HostBridge.IsInGame);
        if (cutsceneActive && rec.HasDrawn)
        {
            Transform3D cutRigWorld = toWorld * rec.DrawnTransform;
            float cutDistSq = _poseViewCount > 0 ? MinRigEyeDistanceSq(rec, cutRigWorld) : 0f;
            if (IsCutsceneStageRig(true, cutDistSq, _poseViewCount > 0))
            {
                return true;
            }
        }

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
        if (MinRigEyeDistanceSq(rec, rigWorld) > PoseFullRateRadius * PoseFullRateRadius)
        {
            return false;
        }

        return PosedThisTick(rec, true, rigWorld);
    }

    private bool PosedThisTick(DynamicEntityRecord rec, bool measurable, Transform3D rigWorld)
    {
        if (Refii.Core.Engine_RendererMode.ClassicActive)
        {
            if (rec.CachedPoseGate == 0) return false;
            if (rec.CachedPoseGate == 1) return true;
        }

        if (!measurable || _poseViewCount == 0)
        {
            return true;
        }

        Vector3 rigAt = rigWorld.Origin;
        float reach = DrawnReach(rec.Address) + ReachSlackMetres;
        if (ViewsReaching(rec, rigAt, reach) != 0)
        {
            return true;
        }

        return rec.HasLiveBoundsCenter &&
            ViewsReaching(rec, ResolveRigBoundsCenter(rec, rigWorld), reach) != 0;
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

    private const double PostCreateBudgetMs = 2.0;
    private readonly Queue<(DynamicEntityRecord Rec, MeshInstance3D Node, Mesh Mesh)> _postCreateQueue = new();

    private void DrainPostCreateWork()
    {
        if (_postCreateQueue.Count == 0)
        {
            return;
        }

        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        long budgetTicks = (long)(PostCreateBudgetMs * System.Diagnostics.Stopwatch.Frequency / 1000.0);
        int processed = 0;
        while (_postCreateQueue.Count > 0)
        {
            if (!LoadHold && processed > 0 && (System.Diagnostics.Stopwatch.GetTimestamp() - start) >= budgetTicks)
            {
                break;
            }

            (DynamicEntityRecord rec, MeshInstance3D node, Mesh mesh) = _postCreateQueue.Dequeue();
            if (!GodotObject.IsInstanceValid(node) || !_entities.ContainsKey(rec.Address))
            {
                continue;
            }

            Mesh activeMesh = node.Mesh ?? mesh;
            if (Refii.Physics.Engine_ClothBody.Attach(node, activeMesh, PartPathsOf(activeMesh)) is { } cloth)
            {
                LightEntity(cloth);
            }

            Refii.Entities.Engine_ShadowProxy.Sync(node);
            if (!IsPrincipal(rec.Address))
            {
                bool meshCulled = rec.HasFlag(EntityStateFlags.OracleMeshCulled);
                bool shadowCulled = rec.HasFlag(EntityStateFlags.OracleShadowCulled);
                if (meshCulled || shadowCulled)
                {
                    SetOracleCullState(rec, node, meshCulled, shadowCulled);
                }
            }
            ++processed;
        }
    }

    /// <summary>Fixed gameplay entity-creation frame budget in ms (first creation always allowed).</summary>
    public const float DefaultEntityCreateBudgetMs = 2.5f;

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

    private double _collectedKeysAge = double.MaxValue;

    private uint _lastCollectedKeysGuestFrame = uint.MaxValue;

    private bool _hadCollectedKeys;

    private void RefreshCollectedKeys(double delta)
    {
        _collectedKeysAge += delta;
        if (_collectedKeysAge >= 1.0)
        {
            _collectedKeysAge = 0.0;
            uint guestFrame = Refii.Core.Engine_GuestFrame.Frame;
            if (guestFrame == _lastCollectedKeysGuestFrame)
            {
                return;
            }
            _lastCollectedKeysGuestFrame = guestFrame;
            _collectedKeysScratch.Clear();
            HostBridge.CollectedKeys(_collectedKeysScratch);
            if (_collectedKeysScratch.Count == 0 && !_hadCollectedKeys)
            {
                return;
            }
            _hadCollectedKeys = _collectedKeysScratch.Count > 0;
            foreach (DynamicEntityRecord rec in _entities.Values)
            {
                rec.CollectedKeyMask = _collectedKeysScratch.TryGetValue(rec.Address, out uint mask) ? mask : 0u;
            }
        }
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

    public static int TryGetVisibilitySlot(uint address) =>
        Current is { } current && current._entities.TryGetValue(address, out DynamicEntityRecord? rec)
            ? rec.OracleSlot
            : -1;

    private readonly PoseView[] _poseViews = { new(), new() };

    private int _poseViewCount;

    private const int EveryView = ~0;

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
    public const string PoseFullRateRadiusKey = "pose_full_rate_metres";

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

    public Image? CloseupImage() => _closeup?.GetTexture().GetImage();

    public List<Dictionary<string, object?>>? DescribeLeaves(uint address) =>
        _entities.TryGetValue(address, out DynamicEntityRecord? rec) && rec.Animator is { } animator
            ? animator.Describe(address)
            : null;

    public List<string>? DescribeLocalSources(uint address, string filter) =>
        _entities.TryGetValue(address, out DynamicEntityRecord? rec) && rec.Skeleton is { } skeleton
            ? skeleton.DescribeLocalSources(address, filter)
            : null;

    /// <summary>The attachments hanging on one drawn entity, for the debug channel.</summary>
    public List<Dictionary<string, object?>> DescribeAttachments(uint address) =>
        _attachments.Describe(address, _entities.TryGetValue(address, out DynamicEntityRecord? rec) ? rec.Skeleton : null);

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
        if (!float.IsFinite(lengthSquared) || lengthSquared < 0.98f || lengthSquared > 1.02f ||
            !Refii.Gdb.GdbTransformMath.TryQuaternionToGuestAxes(
                rotation.X, rotation.Y, rotation.Z, rotation.W,
                out Vector3 localX, out Vector3 localY, out Vector3 localZ))
        {
            ++NonUnitRotations;
            return new Transform3D(Basis.Identity, ToGodot(position));
        }

        return new Transform3D(
            new Basis(ToGodot(localX), ToGodot(localZ), -ToGodot(localY)),
            ToGodot(position));
    }

    /// <summary>Guest world space to Godot world space, outside the region root.</summary>
    private static Vector3 ToGodot(Vector3 guest) => Refii.Core.Engine_GuestCoords.GuestToGodot(guest);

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

    /// <summary>
    /// Returns <see langword="true"/> when a non-principal guest entity states a finite
    /// <c>MaxDrawDistance &lt;= 0</c>, matching the Xbox 360 gather rule (<c>sub_8221E5F0</c> /
    /// <c>sub_82219AB8</c>) where non-positive draw distance suppresses both mesh and shadow.
    /// </summary>
    public static bool IsZeroDrawDistanceHidden(bool isPrincipal, bool hasDrawRange, float drawDistance) =>
        !isPrincipal && hasDrawRange && float.IsFinite(drawDistance) && drawDistance <= 0f;

    private static bool IsUsablePlacement(Vector3 position) =>
        position.IsFinite() &&
        System.Math.Abs(position.X) < MaxPlacementCoordinate &&
        System.Math.Abs(position.Y) < MaxPlacementCoordinate &&
        System.Math.Abs(position.Z) < MaxPlacementCoordinate;

}
