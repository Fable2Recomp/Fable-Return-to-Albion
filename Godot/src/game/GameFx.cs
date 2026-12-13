using System;
using System.Collections.Generic;
using Godot;
using Refii.Fx;
using Refii.Host;

namespace Refii.Game;

/// <summary>
/// Mirrors the runtime effects the guest is playing (spells, impacts, auras) via the unified
/// push-driven FX event bus (<see cref="HostBridge.DrainFxEvents"/>) across both Fable 2 and
/// Fable 3. Ambient level effects are host-owned via <see cref="Refii.Level.Engine_LevelFx"/> in
/// Modern mode. Must be a sibling of the region, not a child.
/// </summary>
public partial class GameFx : Node3D
{
    /// <summary><c>refii.toml</c> key for drawing the effects the guest plays (<see cref="Engine_LiveFx"/>).</summary>
    public const string DrawSettingKey = Engine_LiveFx.DrawSettingKey;

    /// <summary>Whether to log the census. Off by default.</summary>
    public const string ReportSettingKey = "fx_live_report";

    /// <summary>Invoked when a guest <c>ENTITY_FX_ACTIVE</c> toggle event arrives (Step P3.5 / <c>Engine_LevelFx</c>).</summary>
    public static event Action<uint, uint, bool>? LevelEntityFxActiveChanged;

    internal sealed class BeamSplineEntry
    {
        public uint EntityId;
        public int Count;
        public readonly Vector3[] Points = new Vector3[512];
    }

    internal static BeamSplineEntry ResolveBeamSplineSlot(
        List<BeamSplineEntry> entries, ref int activeCount, uint emitterId)
    {
        BeamSplineEntry? entry = null;
        for (int s = 0; s < activeCount; s++)
        {
            BeamSplineEntry candidate = entries[s];
            if (candidate.EntityId == emitterId || (emitterId == 0u && s == 0 && candidate.EntityId == 0u))
            {
                entry = candidate;
                break;
            }
        }
        if (entry is null)
        {
            if (activeCount < entries.Count)
            {
                entry = entries[activeCount++];
            }
            else if (activeCount < 16)
            {
                entry = new BeamSplineEntry();
                entries.Add(entry);
                activeCount++;
            }
            else
            {
                entry = entries[activeCount - 1];
            }
        }
        entry.EntityId = emitterId;
        return entry;
    }

    internal static int ResolveBeamSplineOccurrence(IReadOnlyList<BeamSplineEntry> entries, int index)
    {
        uint emitterId = entries[index].EntityId;
        int occurrence = 0;
        for (int prev = 0; prev < index; prev++)
        {
            if (entries[prev].EntityId == emitterId)
            {
                occurrence++;
            }
        }
        return occurrence;
    }

    /// <summary>
    /// Persisted state record per live guest effect handle, keyed by monotonic 64-bit <c>uid</c>
    /// from the native event bus so recycled guest handle addresses never alias.
    /// </summary>
    private sealed class TrackedEffect
    {
        public ulong Uid;
        public uint Handle;
        public FableFx? Node;
        public ulong InstanceId;
        public bool? CachedVisible;
        public uint EffectHash;
        public uint Scene;
        public uint Owner;
        public uint Attached;
        public uint HostRecordHash;
        public int OwnershipGeneration = -1;
        public bool DirtyOwnership = true;
        public bool SuppressedByHost;
        public bool HasRoot;
        public bool HasPendingOrient;
        public bool HasAttachedLocalOffset;
        public uint AttachedLocalOffsetTarget;
        public Transform3D AttachedLocalOffset = Transform3D.Identity;
        public bool HasOwnerBoneLocalOffset;
        public uint OwnerBoneLocalOffsetTarget;
        public Transform3D OwnerBoneLocalOffset = Transform3D.Identity;
        public bool WasEmitting = true;
        public bool SawGuestEmitting = true;
        public float Scale = 1f;
        public float Fade = 1f;
        public float FadeDuration;
        public double FadeStartTick;
        public float Intensity = 1f;
        public Color StatedColour = Colors.White;
        public uint StatedFlushes;
        public bool SaturationMask;
        public Vector3 StatedGuestPos;
        public Transform3D LastRootTransform = Transform3D.Identity;
        public bool LastRootIdentity;
        public bool HasPreviousPlacedOrigin;
        public Vector3 PreviousPlacedOrigin;
        public Refii.Core.Engine_TickTimeline? Timeline;
        public Vector3[]? LastStatedSpline;
        public int LastStatedSplineCount;
        public uint WeaponSplineTarget;
        public bool WeaponSplineUnowned;
        public Vector3[]? WeaponSplineLocal;
        public Vector3[]? DrawnSplinePool;
        public bool HasSplineOverride;
        public readonly List<BeamSplineEntry> BeamSplines = new();
        public int BeamSplineCount;
        public bool HasBeamSplines;
        public uint DoubleTrailWeaponTarget;
        public bool IsDoubleTrailHostLatched;
        public bool HasDoubleTrailSpan;
        public bool WasSuppressedOriginal;
        public bool DirtyAppearance = true;
        public bool DirtyPlacement = true;
    }

    /// <summary>
    /// Live guest effects do not use <see cref="FableFx"/>'s synthetic 1.5s preview replay loop:
    /// continuous guest effects loop via their authored emitter lifetimes, while one-shot effects
    /// (footsteps, splashes) play once and stop.
    /// </summary>
    public const bool LiveFxDefaultLoop = false;

    /// <summary>
    /// Grace window in guest ticks (<see cref="Refii.Core.Engine_TickClock.GuestGameTick"/>, ~15 Hz)
    /// allowing retiring nodes' already-spawned particles to decay naturally (~1.5s at 15 Hz).
    /// </summary>
    public const double RetireGraceTicks = 22.5;

    public static bool ShouldDrainOnRetire(bool wasEmitting, bool hasDetachedParticles, int debugAlive) =>
        debugAlive > 0 && (!wasEmitting || hasDetachedParticles);

    public const float HostOwnedLevelFxMatchRadiusMetres = 0.75f;

    public static bool IsSpellChargerSlideActive(int? reg2Slide, int? reg3Slide, int? reg9Slide) =>
        reg2Slide == 2 || reg3Slide == 2 || reg9Slide == 2;

    public static bool ShouldObserveTrackedMagicCircle(
        bool wasEmitting,
        float fadeDuration,
        float fade,
        float effectiveIntensity,
        bool hudChargerActive)
    {
        if (!wasEmitting && fadeDuration <= 0f)
        {
            return false;
        }

        if (!hudChargerActive && effectiveIntensity <= 0.001f)
        {
            return false;
        }

        return float.IsFinite(fade) && fade > 0.004f &&
            float.IsFinite(effectiveIntensity) && effectiveIntensity > 0.001f;
    }

    public static bool ShouldSuppressAsHostOwnedLevelFx(
        uint effectHash,
        uint attachedEntity,
        uint ownerRecordHash,
        bool hasWorldOrigin,
        Vector3 worldOrigin,
        bool attachedIsDynamic,
        bool ownerIsDynamic)
    {
        // CECParticleAttacher particles have a synthetic nodeless Particle `owner` entity that
        // sits in GameEntities as a dynamic wrapper even when `attachedEntity` is a static prop.
        // Only treat an effect as dynamically owned if its attachment target (when attached) or
        // its standalone emitter owner (when unattached) is dynamic.
        bool targetIsDynamic = attachedEntity != 0u ? attachedIsDynamic : ownerIsDynamic;
        return Refii.Level.Engine_LevelFx.ResolveOwnership(
            ownerRecordHash,
            effectHash,
            hasWorldOrigin,
            worldOrigin,
            HostOwnedLevelFxMatchRadiusMetres,
            targetIsDynamic) == Refii.Level.Engine_LevelFx.LevelFxOwnership.HostOwned;
    }

    public static uint ResolveAttachedTarget(uint currentAttached, uint owner, uint incomingAttached) =>
        incomingAttached != 0u
            ? incomingAttached
            : (owner != 0u ? 0u : currentAttached);

    public static void TrackAttachedTarget(
        Dictionary<uint, uint> attachedByKey, uint rootKey, uint owner, uint attached)
    {
        uint current = attachedByKey.TryGetValue(rootKey, out uint existing) ? existing : 0u;
        uint next = ResolveAttachedTarget(current, owner, attached);
        if (next != 0u)
        {
            attachedByKey[rootKey] = next;
        }
        else
        {
            attachedByKey.Remove(rootKey);
        }
    }

    public static float ComputeDoubleTrailTipAlpha(double drawTick, double prevStamp, double currStamp)
    {
        double spanTicks = currStamp - prevStamp;
        if (double.IsNaN(drawTick) || !double.IsFinite(spanTicks) || spanTicks <= 1e-4)
        {
            return 1f;
        }

        double clampedSpan = Math.Clamp(spanTicks, 1.0, 4.0);
        double startTick = currStamp - 1.0;
        return (float)Math.Clamp((drawTick - startTick) / clampedSpan, 0.0, 1.0);
    }

    public static bool ResolveNodeEmitting(
        bool incomingAnyEmitting, bool sawGuestEmitting, int debugSpawned) =>
        incomingAnyEmitting || (!sawGuestEmitting && debugSpawned == 0);

    public static bool ShouldClearWeaponSpline(uint currentAttached, uint weaponSplineTarget) =>
        weaponSplineTarget != 0u && currentAttached != weaponSplineTarget;

    public static bool TryLatchLocalSpline(
        Transform3D targetStated, ReadOnlySpan<Vector3> worldPoints, out Vector3[] localPoints)
    {
        localPoints = Array.Empty<Vector3>();
        if (worldPoints.Length < 2)
        {
            return false;
        }

        float det = targetStated.Basis.Determinant();
        if (!float.IsFinite(det) || Mathf.Abs(det) <= 1e-6f)
        {
            return false;
        }

        Transform3D toTargetLocal = targetStated.AffineInverse();
        var result = new Vector3[worldPoints.Length];
        for (int i = 0; i < worldPoints.Length; i++)
        {
            Vector3 local = toTargetLocal * worldPoints[i];
            if (!local.IsFinite())
            {
                return false;
            }
            result[i] = local;
        }

        localPoints = result;
        return true;
    }

    /// <summary>
    /// Latches the immutable local offset (<c>targetStated^-1 * effectStated</c>) once on the host
    /// for non-bone attached effects so they follow the live target on Godot without per-tick guest transforms.
    /// </summary>
    public static bool TryLatchAttachedLocalOffset(
        in Transform3D targetStated, in Transform3D effectStated, out Transform3D localOffset)
    {
        float det = targetStated.Basis.Determinant();
        if (!targetStated.Origin.IsFinite() ||
            !effectStated.Origin.IsFinite() ||
            !float.IsFinite(det) ||
            Mathf.Abs(det) <= 1e-6f)
        {
            localOffset = Transform3D.Identity;
            return false;
        }

        Transform3D latched = targetStated.AffineInverse() * effectStated;
        if (!latched.Origin.IsFinite() || !float.IsFinite(latched.Basis.Determinant()))
        {
            localOffset = Transform3D.Identity;
            return false;
        }

        localOffset = latched;
        return true;
    }

    /// <summary>Computes the live display-rate placement from a target's drawn transform and a latched host-local offset.</summary>
    public static Transform3D ComputeLatchedAttachedTransform(in Transform3D targetDrawn, in Transform3D localOffset) =>
        targetDrawn * localOffset;

    /// <summary>
    /// Captures <c>targetDrawn^-1 * attachedBoneRoot</c> when owner-bone attachment succeeds so a
    /// transient owner-attachment miss falls back to the last valid bone offset relative to the
    /// target's live drawn transform rather than latching against stale spawn-time <c>LastRootTransform</c>.
    /// </summary>
    public static bool TryCaptureOwnerBoneFallbackOffset(
        in Transform3D targetDrawn, in Transform3D attachedBoneRoot, out Transform3D localOffset) =>
        TryLatchAttachedLocalOffset(in targetDrawn, in attachedBoneRoot, out localOffset);

    /// <summary>Immutable snapshot for pure split transform merges (<see cref="MergeEventTransform"/>).</summary>
    public readonly record struct EventTransformState(
        bool HasRoot,
        bool HasPendingOrient,
        Vector3 StatedGuestPos,
        Transform3D LastRootTransform,
        bool LastRootIdentity);

    /// <summary>
    /// Merges sparse <see cref="HostBridge.FxEvent"/> transform flags, preserving the existing origin when
    /// only orientation arrives (<c>HasOrient</c>) and preserving the existing basis when only position arrives (<c>HasPos</c>).
    /// </summary>
    public static bool MergeEventTransform(
        in EventTransformState current,
        bool hasPos,
        Vector3 guestPos,
        bool hasOrient,
        float orientX,
        float orientY,
        float orientZ,
        float orientW,
        bool identityRotFlag,
        out EventTransformState next,
        out bool nonFinite,
        out bool outOfReach)
    {
        nonFinite = false;
        outOfReach = false;
        if (!hasPos && !hasOrient)
        {
            next = current;
            return false;
        }

        Vector3 nextGuestPos = current.StatedGuestPos;
        Vector3 nextOrigin = current.LastRootTransform.Origin;
        bool hasRoot = current.HasRoot;
        if (hasPos)
        {
            if (!guestPos.IsFinite())
            {
                nonFinite = true;
                next = current;
                return false;
            }
            if (guestPos.Length() >= MaxFxReach)
            {
                outOfReach = true;
                next = current;
                return false;
            }
            nextGuestPos = guestPos;
            nextOrigin = ToGodot(guestPos);
            hasRoot = true;
        }

        Basis nextBasis = (current.HasRoot || current.HasPendingOrient)
            ? current.LastRootTransform.Basis
            : GuestIdentity;
        bool nextIdentity = (current.HasRoot || current.HasPendingOrient) ? current.LastRootIdentity : true;
        bool hasPendingOrient = current.HasPendingOrient;
        if (hasOrient)
        {
            nextIdentity = identityRotFlag;
            Transform3D rotTf = ToGodotFromQuaternion(
                Vector3.Zero, orientX, orientY, orientZ, orientW, !identityRotFlag);
            nextBasis = rotTf.Basis;
            if (!hasRoot)
            {
                hasPendingOrient = true;
            }
        }
        if (hasRoot)
        {
            hasPendingOrient = false;
        }

        next = new EventTransformState(
            hasRoot,
            hasPendingOrient,
            nextGuestPos,
            new Transform3D(nextBasis, nextOrigin),
            nextIdentity);
        return true;
    }

    public static GameFx? Current { get; private set; }

    private const int EventBufferCapacity = 2048;
    private const int PointBufferCapacity = 32768;

    private readonly Dictionary<ulong, TrackedEffect> _trackedByUid = new();
    private readonly Dictionary<uint, ulong> _uidByHandle = new();
    private readonly Dictionary<uint, (Transform3D StatedEntityRoot, Transform3D BoneEntityRoot, bool Unrotated)> _boneRoots = new();
    private readonly Dictionary<uint, Vector3[]> _drawnSplineByKey = new();
    private readonly List<(FableFx Node, double RetireTime)> _retiringNodes = new();
    private readonly List<ulong> _sceneKillScratch = new();
    private readonly HostBridge.FxEvent[] _eventBuffer = new HostBridge.FxEvent[EventBufferCapacity];
    private readonly float[] _pointBuffer = new float[PointBufferCapacity];
    private readonly Vector3[] _localSplineScratch = new Vector3[512];
    private readonly int[] _spellSlotsScratch = { -1, -1, -1, -1, -1 };

    private static readonly uint PlayerSpellChargerHash = Refii.Core.Engine_GameHash.Fnv1("PlayerSpellCharger");
    private static readonly uint[] PlayerSpellChargeHashes =
    {
        Refii.Core.Engine_GameHash.Fnv1("PlayerSpellcharge1"),
        Refii.Core.Engine_GameHash.Fnv1("PlayerSpellcharge2"),
        Refii.Core.Engine_GameHash.Fnv1("PlayerSpellcharge3"),
        Refii.Core.Engine_GameHash.Fnv1("PlayerSpellcharge4"),
        Refii.Core.Engine_GameHash.Fnv1("PlayerSpellcharge5"),
    };

    private readonly Dictionary<uint, int> _census = new();
    private readonly HashSet<uint> _unresolved = new();
    private bool _draw;
    private bool _report;
    private bool _everSawAny;
    private int _ticks;
    private int _peakLive;
    private int _lastReportedDistinct = -1;
    private double _tickNow;

    public int NodesRead { get; private set; }
    public int DrawnCount => _activeDrawnCount;
    public int MutedByHostCount => _mutedByHostCount;

    private int _activeDrawnCount;
    private int _mutedByHostCount;

    public static long StatedPlacements;
    public static long WalkedPlacements;
    public static int NonFiniteFx;
    public static int OutOfReachFx;
    public static int UnrootedFx;

    private const float MaxFxReach = 1_000_000f;
    private const float AttachedTeleportMetres = 4f;
    private const float UnattachedTeleportMetres = 1.5f;
    private static readonly Basis GuestIdentity = new(new Vector3(-1f, 0f, 0f), Vector3.Up, Vector3.Back);

    public override void _EnterTree()
    {
        Current = this;
    }

    public override void _ExitTree()
    {
        if (Current == this)
        {
            Current = null;
        }

        ClearTrackedImmediate();
        foreach (var (rNode, _) in _retiringNodes)
        {
            if (IsInstanceValid(rNode))
            {
                rNode.QueueFree();
            }
        }
        _retiringNodes.Clear();
    }

    private void ClearTrackedImmediate()
    {
        foreach (TrackedEffect tracked in _trackedByUid.Values)
        {
            if (tracked.Node is { } node && IsInstanceValid(node))
            {
                node.QueueFree();
            }
        }
        _trackedByUid.Clear();
        _uidByHandle.Clear();
        _boneRoots.Clear();
        _drawnSplineByKey.Clear();
        _activeDrawnCount = 0;
        _mutedByHostCount = 0;
        Engine_RemasterMagicCircle.ClearAll();
    }

    public override void _Ready()
    {
        if (Refii.Core.Engine_RendererMode.ClassicActive)
        {
            _draw = false;
            GD.Print("[game-fx] disabled in classic renderer mode (Engine_ClassicParticles owns FX)");
            return;
        }

        IReadOnlyDictionary<string, string> config = Refii.Core.Engine_RefiiConfig.Read(out string path);
        _draw = Engine_LiveFx.Draws(config);
        _report = Refii.Core.Engine_RefiiConfig.Bool(config, ReportSettingKey, false);
        Engine_FxFastPaths.Configure(config);
        Engine_RemasterMagicCircle.Configure(config);

        string sourceLabel = path.Length != 0 ? path : "refii.toml";
        GD.Print($"[game-fx] push-driven FX event bus up; drawing is {(_draw ? "ON" : "OFF")} ({DrawSettingKey} in {sourceLabel})");

        AddChild(new Engine_FxDriver { Name = "FxDriver" });

        if (_draw)
        {
            FableFx.PrefetchTextures();
        }
    }

    public List<string> Describe(Vector3 eye, int take)
    {
        FxBank? bank = FableFx.SharedBank();
        var rows = new List<(float Distance, uint Key, TrackedEffect Tracked)>(_trackedByUid.Count);
        foreach (TrackedEffect tracked in _trackedByUid.Values)
        {
            if (!tracked.SuppressedByHost &&
                tracked.Node is { } node &&
                IsInstanceValid(node) &&
                node.IsInsideTree())
            {
                rows.Add((eye.DistanceTo(node.GlobalPosition), tracked.Handle, tracked));
            }
        }

        rows.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        var described = new List<string>();
        foreach ((float distance, uint key, TrackedEffect tracked) in rows.GetRange(0, Math.Min(take, rows.Count)))
        {
            FableFx node = tracked.Node!;
            Vector3 p = node.GlobalPosition;
            uint effect = tracked.EffectHash;
            Vector3 g = tracked.StatedGuestPos;
            string stated = g != Vector3.Zero
                ? $" guest=({g.X:0.0},{g.Y:0.0},{g.Z:0.0})"
                : " guest=none";
            string name = bank?.FindByHash(effect)?.Name ?? string.Empty;
            described.Add(
                $"{key:X8} FX_{effect:X8}{(name.Length != 0 ? " " + name : string.Empty)} d={distance:0.0} " +
                $"at=({p.X:0.0},{p.Y:0.0},{p.Z:0.0}) intensity={node.Intensity:0.000} scale={node.SizeScale:0.00} " +
                $"colour=({node.StatedColour.R:0.00},{node.StatedColour.G:0.00},{node.StatedColour.B:0.00},{node.StatedColour.A:0.00}) " +
                $"alive={node.DebugAlive} spawned={node.DebugSpawned} surfaces={node.DebugSurfaces}/{node.DebugAddSurfaces}/{node.DebugDispSurfaces} " +
                $"built={node.DebugBuilt} em/vis/trail/parts={node.DebugCensus.Emitters}/{node.DebugCensus.Visuals}/" +
                $"{node.DebugCensus.TrailVisuals}/{node.DebugCensus.Particles}{stated}");
        }

        return described;
    }

    public (int Doubles, int LevelNodes, List<string> Rows) DescribeLevelDoubles(float radius, int take)
    {
        var mine = new HashSet<FableFx>(_trackedByUid.Count);
        foreach (TrackedEffect tracked in _trackedByUid.Values)
        {
            if (tracked.Node is { } activeNode)
            {
                mine.Add(activeNode);
            }
        }

        var level = new List<FableFx>();
        var pending = new Stack<Node>();
        pending.Push(GetTree().Root);
        while (pending.Count != 0)
        {
            Node walk = pending.Pop();
            if (walk is FableFx candidate && !mine.Contains(candidate) && candidate.IsInsideTree() && candidate.IsVisibleInTree())
            {
                level.Add(candidate);
            }

            foreach (Node child in walk.GetChildren())
            {
                pending.Push(child);
            }
        }

        int doubles = 0;
        var rows = new List<string>();
        foreach (TrackedEffect tracked in _trackedByUid.Values)
        {
            if (tracked.SuppressedByHost ||
                tracked.Node is not { } node ||
                !IsInstanceValid(node) ||
                !node.IsInsideTree())
            {
                continue;
            }

            Vector3 at = node.GlobalPosition;
            foreach (FableFx other in level)
            {
                if (other.EffectName == node.EffectName && other.GlobalPosition.DistanceTo(at) <= radius)
                {
                    ++doubles;
                    if (rows.Count < take)
                    {
                        rows.Add($"{tracked.Handle:X8} {node.EffectName} at=({at.X:0.0},{at.Y:0.0},{at.Z:0.0}) level={other.Name} d={other.GlobalPosition.DistanceTo(at):0.00}");
                    }
                    break;
                }
            }
        }

        return (doubles, level.Count, rows);
    }

    public List<string> DescribeLights(Vector3 eye, int take)
    {
        var rows = new List<(float Distance, string Row)>();
        foreach (TrackedEffect tracked in _trackedByUid.Values)
        {
            if (tracked.SuppressedByHost ||
                tracked.Node is not { } node ||
                !IsInstanceValid(node) ||
                !node.IsInsideTree())
            {
                continue;
            }

            foreach (string row in node.DescribeLights(eye))
            {
                rows.Add((eye.DistanceTo(node.GlobalPosition), row));
            }
        }

        rows.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        return rows.GetRange(0, Math.Min(take, rows.Count)).ConvertAll(r => r.Row);
    }

    public float[]? DescribePlacement(uint instance)
    {
        if (!_uidByHandle.TryGetValue(instance, out ulong uid) ||
            !_trackedByUid.TryGetValue(uid, out TrackedEffect? tracked) ||
            tracked.SuppressedByHost ||
            tracked.Node is not { } node ||
            !IsInstanceValid(node))
        {
            return null;
        }

        Vector3 at = node.GlobalPosition;
        return new[] { at.X, at.Y, at.Z };
    }

    public override void _Process(double delta)
    {
        if (Refii.Core.Engine_RendererMode.ClassicActive)
        {
            return;
        }
        using var _framePhase = Refii.Core.Engine_FramePhases.Measure("gamefx");
        if (HostBridge.TryGetAbiVersion() is null)
        {
            return;
        }

        _ticks++;
        _tickNow = Refii.Core.Engine_TickClock.GuestGameTick;

        for (int i = _retiringNodes.Count - 1; i >= 0; i--)
        {
            var (rNode, rTime) = _retiringNodes[i];
            if (!IsInstanceValid(rNode) || rNode.DebugAlive == 0 || _tickNow < rTime || (_tickNow - rTime) > RetireGraceTicks)
            {
                if (IsInstanceValid(rNode))
                {
                    rNode.QueueFree();
                }
                _retiringNodes.RemoveAt(i);
            }
        }

        int eventCount = HostBridge.DrainFxEvents(_eventBuffer, _pointBuffer, out int pointCount);
        NodesRead = eventCount;
        bool refreshed = eventCount > 0 || Refii.Core.Engine_GuestFrame.Changed;
        if (!refreshed)
        {
            StepIntermediateDisplayFrame();
            Report();
            return;
        }

        FxBank? bank = (_draw || _report) ? FableFx.SharedBank() : null;
        if (eventCount > 0)
        {
            ApplyDrainedEvents(eventCount, pointCount, bank);
        }

        if (_trackedByUid.Count > _peakLive)
        {
            _peakLive = _trackedByUid.Count;
        }

        bool hudChargerActive = IsHudSpellChargerActive();
        if (Refii.Core.Engine_CullingAudit.FreezeFreeCamActive)
        {
            Report();
            return;
        }
        if (!_draw || (_trackedByUid.Count == 0 && !hudChargerActive))
        {
            _activeDrawnCount = 0;
            _mutedByHostCount = 0;
            Engine_RemasterMagicCircle.ClearAll();
            Report();
            return;
        }

        GameEntities? entities = GameEntities.Current;
        int ownershipGen = Refii.Level.Engine_LevelFx.OwnershipGeneration;
        int activeDrawn = 0;
        int mutedByHost = 0;
        foreach (TrackedEffect tracked in _trackedByUid.Values)
        {
            bool attachedDyn = entities?.IsDynamicEntity(tracked.Attached) == true;
            bool ownerDyn = entities?.IsDynamicEntity(tracked.Owner) == true;
            bool targetIsDynamic = tracked.Attached != 0u ? attachedDyn : ownerDyn;
            bool needsEvaluation = tracked.DirtyOwnership ||
                tracked.OwnershipGeneration != ownershipGen ||
                (tracked.HostRecordHash == 0u && !tracked.HasRoot) ||
                (tracked.SuppressedByHost && targetIsDynamic && !Refii.Level.Engine_LevelFx.OwnsRecord(tracked.HostRecordHash));
            if (needsEvaluation)
            {
                Refii.Level.Engine_LevelFx.LevelFxOwnership ownership =
                    Refii.Level.Engine_LevelFx.ResolveOwnership(
                        tracked.HostRecordHash,
                        tracked.EffectHash,
                        tracked.HasRoot,
                        tracked.LastRootTransform.Origin,
                        HostOwnedLevelFxMatchRadiusMetres,
                        targetIsDynamic);

                tracked.OwnershipGeneration = ownershipGen;
                tracked.DirtyOwnership = false;
                if (ownership == Refii.Level.Engine_LevelFx.LevelFxOwnership.HostOwned)
                {
                    tracked.SuppressedByHost = true;
                    ReleaseMutedNode(tracked);
                }
                else
                {
                    tracked.SuppressedByHost = false;
                    EnsureNode(tracked);
                }
            }

            if (tracked.SuppressedByHost)
            {
                mutedByHost++;
            }
            else
            {
                activeDrawn++;
            }
        }
        _activeDrawnCount = activeDrawn;
        _mutedByHostCount = mutedByHost;

        if (activeDrawn == 0 && !hudChargerActive)
        {
            Engine_RemasterMagicCircle.ClearAll();
            Report();
            return;
        }

        Engine_FxRecipes.Begin();
        Engine_RemasterMagicCircle.BeginWalk();
        _drawnSplineByKey.Clear();
        _boneRoots.Clear();

        float maxMagicWaveIntensity = 0f;
        foreach (TrackedEffect tracked in _trackedByUid.Values)
        {
            if (!tracked.SuppressedByHost &&
                tracked.EffectHash == Engine_RemasterMagicCircle.MagicCircleWaveEffectHash &&
                float.IsFinite(tracked.Intensity) &&
                tracked.Intensity > maxMagicWaveIntensity)
            {
                maxMagicWaveIntensity = tracked.Intensity;
            }
        }
        bool observedMagicCircle = false;

        foreach (TrackedEffect tracked in _trackedByUid.Values)
        {
            if (tracked.SuppressedByHost || tracked.Node is not { } node || !IsInstanceValid(node))
            {
                continue;
            }

            UpdateFadeOut(tracked);

            bool hasAttachment = tracked.Owner != 0u || tracked.Attached != 0u;
            bool hasWeaponSpline = tracked.WeaponSplineLocal is { Length: >= 2 } || tracked.LastStatedSplineCount >= 2;
            bool hasTimeline = tracked.Timeline is { Settled: false };
            bool hasDoubleTrail = tracked.IsDoubleTrailHostLatched || (node.IsWeaponDoubleTrail && (hasAttachment || tracked.DoubleTrailWeaponTarget != 0u));
            bool refreshedPlacement = tracked.DirtyPlacement || hasAttachment || hasWeaponSpline || hasTimeline || hasDoubleTrail;

            if (refreshedPlacement)
            {
                ReadOnlySpan<Vector3> statedSpline = tracked.LastStatedSpline is not null && tracked.LastStatedSplineCount >= 2
                    ? tracked.LastStatedSpline.AsSpan(0, tracked.LastStatedSplineCount)
                    : ReadOnlySpan<Vector3>.Empty;

                ReadOnlySpan<Vector3> drawnSpline = ReadOnlySpan<Vector3>.Empty;
                if (entities is not null)
                {
                    if (statedSpline.Length >= 2 &&
                        (tracked.WeaponSplineLocal is null ||
                         tracked.WeaponSplineTarget != tracked.Attached ||
                         tracked.WeaponSplineLocal.Length != tracked.LastStatedSplineCount))
                    {
                        if (tracked.Attached != 0u &&
                            entities.TryGetStatedAndDrawnTransform(tracked.Attached, out Transform3D targetStated, out _) &&
                            TryLatchLocalSpline(targetStated, statedSpline, out Vector3[] localPts))
                        {
                            tracked.WeaponSplineTarget = tracked.Attached;
                            tracked.WeaponSplineUnowned = false;
                            tracked.WeaponSplineLocal = localPts;
                        }
                        else if (tracked.Attached == 0u &&
                            entities.TryMatchWeaponEntityForSpline(statedSpline, out uint matchedWeapon, out Vector3[] matchedLocal))
                        {
                            tracked.WeaponSplineTarget = matchedWeapon;
                            tracked.WeaponSplineUnowned = true;
                            tracked.WeaponSplineLocal = matchedLocal;
                        }
                    }

                    if (ResolveDrawnWeaponSpline(tracked, entities, tracked.Handle, out Vector3[]? dSpline) &&
                        dSpline is { Length: >= 2 })
                    {
                        drawnSpline = dSpline;
                    }
                }

                bool hasBone = false;
                var bonePlacement = default((Transform3D StatedEntityRoot, Transform3D BoneEntityRoot, bool Unrotated));
                if (drawnSpline.Length < 2 && hasAttachment && entities is not null &&
                    (tracked.HasRoot || tracked.Attached != 0u))
                {
                    hasBone = ResolveBoneRoot(
                        entities,
                        tracked,
                        out bonePlacement);
                }

                if (tracked.HasRoot || hasBone || drawnSpline.Length >= 2)
                {
                    ApplyNodePlacement(
                        tracked,
                        statedSpline,
                        drawnSpline,
                        hasBone,
                        bonePlacement,
                        tracked.LastRootTransform,
                        refreshed: tracked.DirtyPlacement);
                    ++StatedPlacements;
                }
                else
                {
                    ++UnrootedFx;
                }

                tracked.DirtyPlacement = false;
            }

            bool suppressOriginalCircle = Engine_RemasterMagicCircle.ShouldSuppressOriginalEffect(tracked.EffectHash);
            if (tracked.WasSuppressedOriginal != suppressOriginalCircle)
            {
                tracked.WasSuppressedOriginal = suppressOriginalCircle;
                tracked.DirtyAppearance = true;
            }
            bool frozenHidden = Refii.Core.Engine_CullingAudit.FreezeFreeCamActive &&
                Refii.Core.Engine_CullingAudit.IsNodeFrozenHidden(node.GetInstanceId());
            if (suppressOriginalCircle)
            {
                if (tracked.CachedVisible != false || node.Visible)
                {
                    node.Visible = false;
                    tracked.CachedVisible = false;
                }
                if (node.Emitting)
                {
                    node.Emitting = false;
                }
                if (!node.SuppressLights)
                {
                    node.SuppressLights = true;
                }
            }
            else if (!frozenHidden)
            {
                bool targetVisible = tracked.HasRoot || tracked.Owner != 0u || tracked.Attached != 0u;
                if (tracked.CachedVisible != targetVisible || node.Visible != targetVisible)
                {
                    node.Visible = targetVisible;
                    tracked.CachedVisible = targetVisible;
                }
            }

            if (tracked.DirtyAppearance)
            {
                node.Emitting = !suppressOriginalCircle &&
                    ResolveNodeEmitting(tracked.WasEmitting, tracked.SawGuestEmitting, node.DebugSpawned);
                node.SuppressLights = suppressOriginalCircle;
                node.Intensity = tracked.Intensity * tracked.Fade;
                node.LightFade = tracked.Fade;
                node.SizeScale = tracked.Scale / AuthoredScale(tracked.EffectHash);
                node.StatedColour = tracked.StatedColour;
                node.StatedFlushes = tracked.StatedFlushes;
                node.StatedSaturationMask = tracked.SaturationMask;
                tracked.DirtyAppearance = false;
            }

            Engine_FxRecipes.Apply(node, tracked.EffectHash, tracked.Owner, tracked.Attached, tracked.Handle);

            if (tracked.EffectHash == Engine_RemasterMagicCircle.MagicCircleEffectHash)
            {
                ReadOnlySpan<Vector3> splinePts = ReadOnlySpan<Vector3>.Empty;
                int bestSplineCount = 0;
                for (int s = 0; s < tracked.BeamSplineCount; s++)
                {
                    BeamSplineEntry entry = tracked.BeamSplines[s];
                    if (entry.Count >= 8 && entry.Count > bestSplineCount)
                    {
                        bestSplineCount = entry.Count;
                        splinePts = entry.Points.AsSpan(0, entry.Count);
                    }
                }
                bool isFadingOrReleased = !hudChargerActive || tracked.FadeDuration > 0f || !tracked.WasEmitting;
                bool isAimed = false;
                if (splinePts.Length >= 8 && GameEntities.HeroPosition is { } heroAt)
                {
                    Vector3 p0 = splinePts[0];
                    Vector3 pHalf = splinePts[splinePts.Length / 2];
                    if (p0.IsFinite() && pHalf.IsFinite())
                    {
                        float cx = 0.5f * (p0.X + pHalf.X);
                        float cz = 0.5f * (p0.Z + pHalf.Z);
                        float dx = cx - heroAt.X;
                        float dz = cz - heroAt.Z;
                        isAimed = ((dx * dx) + (dz * dz)) > (1.75f * 1.75f);
                    }
                }
                int chargeLevel = ResolveLiveMagicCircleChargeLevel(splinePts, hudChargerActive, isAimed);
                ReadOnlySpan<int> spellSlots = ReadAssignedSpellSlots();
                float effectiveIntensity = tracked.Intensity;
                if (maxMagicWaveIntensity > 0.001f)
                {
                    effectiveIntensity = MathF.Max(effectiveIntensity, maxMagicWaveIntensity * 1.5f);
                }
                if (effectiveIntensity <= 0.001f && hudChargerActive && tracked.Fade > 0.01f)
                {
                    effectiveIntensity = Engine_RemasterMagicCircle.AuthoredMaxIntensity;
                }

                if (ShouldObserveTrackedMagicCircle(
                        tracked.WasEmitting,
                        tracked.FadeDuration,
                        tracked.Fade,
                        effectiveIntensity,
                        hudChargerActive))
                {
                    if (splinePts.Length >= 8)
                    {
                        Engine_RemasterMagicCircle.Observe(
                            this,
                            tracked.Handle,
                            tracked.EffectHash,
                            splinePts,
                            effectiveIntensity,
                            tracked.Fade,
                            tracked.StatedColour,
                            node.Tint,
                            chargeLevel,
                            spellSlots,
                            GameEntities.HeroPosition,
                            lockChargeState: isFadingOrReleased);
                        observedMagicCircle = true;
                    }
                    else
                    {
                        Vector3? hostCenter = (tracked.HasRoot || tracked.Owner != 0u || tracked.Attached != 0u) &&
                            node.Placed.Origin.IsFinite() &&
                            node.Placed.Origin.LengthSquared() > 1e-4f
                            ? node.Placed.Origin
                            : GameEntities.HeroPosition;
                        if (hostCenter is { } center)
                        {
                            Engine_RemasterMagicCircle.ObserveHostDriven(
                                this,
                                tracked.Handle,
                                center,
                                effectiveIntensity,
                                tracked.Fade,
                                tracked.StatedColour,
                                node.Tint,
                                chargeLevel,
                                spellSlots,
                                GameEntities.HeroPosition,
                                lockChargeState: isFadingOrReleased);
                            observedMagicCircle = true;
                        }
                    }
                }
            }
        }

        if (!observedMagicCircle && hudChargerActive && GameEntities.HeroPosition is { } heroPos)
        {
            const uint HostFallbackMagicCircleKey = 0xDADA0001u;
            int chargeLevel = ResolveLiveMagicCircleChargeLevel(ReadOnlySpan<Vector3>.Empty, hudChargerActive);
            ReadOnlySpan<int> spellSlots = ReadAssignedSpellSlots();
            float effectiveIntensity = maxMagicWaveIntensity > 0.001f
                ? MathF.Max(Engine_RemasterMagicCircle.AuthoredMaxIntensity, maxMagicWaveIntensity * 1.5f)
                : Engine_RemasterMagicCircle.AuthoredMaxIntensity;
            Engine_RemasterMagicCircle.ObserveHostDriven(
                this,
                HostFallbackMagicCircleKey,
                heroPos,
                effectiveIntensity,
                1.0f,
                Colors.White,
                Colors.White,
                chargeLevel,
                spellSlots,
                heroPos);
        }

        Engine_RemasterMagicCircle.EndWalk();
        Report();
    }

    private void ApplyDrainedEvents(int count, int pointCount, FxBank? bank)
    {
        for (int i = 0; i < count; i++)
        {
            HostBridge.FxEvent ev = _eventBuffer[i];
            switch (ev.Kind)
            {
                case HostBridge.FxEventKind.ResyncBegin:
                    ClearTrackedImmediate();
                    break;

                case HostBridge.FxEventKind.ResyncDone:
                    break;

                case HostBridge.FxEventKind.EntityFxActive:
                {
                    bool active = (ev.Flags & HostBridge.FxEventFlags.EntityActive) != 0;
                    Refii.Level.Engine_LevelFx.SetRecordFxActive(ev.NameHash, active);
                    LevelEntityFxActiveChanged?.Invoke(
                        ev.NameHash,
                        ev.OwnerEntity,
                        active);
                    break;
                }

                case HostBridge.FxEventKind.SceneKill:
                    _sceneKillScratch.Clear();
                    foreach (KeyValuePair<ulong, TrackedEffect> kv in _trackedByUid)
                    {
                        if (kv.Value.Scene == ev.Scene)
                        {
                            _sceneKillScratch.Add(kv.Key);
                        }
                    }
                    for (int k = 0; k < _sceneKillScratch.Count; k++)
                    {
                        RetireTrackedByUid(_sceneKillScratch[k]);
                    }
                    break;

                case HostBridge.FxEventKind.Kill:
                    RetireTrackedByUid(ev.Uid);
                    break;

                case HostBridge.FxEventKind.Create:
                    HandleCreate(in ev, bank);
                    break;

                case HostBridge.FxEventKind.Transform:
                    if (_trackedByUid.TryGetValue(ev.Uid, out TrackedEffect? tfTracked))
                    {
                        ApplyEventTransform(tfTracked, in ev);
                    }
                    break;

                case HostBridge.FxEventKind.Attach:
                    if (_trackedByUid.TryGetValue(ev.Uid, out TrackedEffect? atTracked))
                    {
                        uint nextAttached = ResolveAttachedTarget(atTracked.Attached, ev.OwnerEntity, ev.AttachedEntity);
                        bool ownershipChanged = false;
                        if (ev.Reserved != 0u && atTracked.HostRecordHash != ev.Reserved)
                        {
                            atTracked.HostRecordHash = ev.Reserved;
                            ownershipChanged = true;
                        }
                        if (atTracked.Attached != nextAttached)
                        {
                            atTracked.HasAttachedLocalOffset = false;
                            atTracked.AttachedLocalOffsetTarget = 0u;
                            ownershipChanged = true;
                        }
                        if (atTracked.Owner != ev.OwnerEntity)
                        {
                            ownershipChanged = true;
                        }
                        if (ownershipChanged)
                        {
                            atTracked.DirtyOwnership = true;
                        }
                        atTracked.Owner = ev.OwnerEntity;
                        atTracked.Attached = nextAttached;
                        if (!atTracked.WeaponSplineUnowned &&
                            ShouldClearWeaponSpline(atTracked.Attached, atTracked.WeaponSplineTarget))
                        {
                            atTracked.WeaponSplineTarget = 0u;
                            atTracked.WeaponSplineLocal = null;
                        }
                        atTracked.DirtyPlacement = true;
                    }
                    break;

                case HostBridge.FxEventKind.Color:
                    if (_trackedByUid.TryGetValue(ev.Uid, out TrackedEffect? cTracked))
                    {
                        cTracked.StatedColour = new Color(ev.ColorR, ev.ColorG, ev.ColorB, cTracked.StatedColour.A);
                        cTracked.DirtyAppearance = true;
                    }
                    break;

                case HostBridge.FxEventKind.Alpha:
                    if (_trackedByUid.TryGetValue(ev.Uid, out TrackedEffect? aTracked))
                    {
                        float alpha = float.IsFinite(ev.Scalar) ? Math.Clamp(ev.Scalar, 0f, 16f) : 1f;
                        aTracked.Intensity = alpha;
                        aTracked.DirtyAppearance = true;
                    }
                    break;

                case HostBridge.FxEventKind.Scale:
                    if (_trackedByUid.TryGetValue(ev.Uid, out TrackedEffect? sTracked))
                    {
                        if (float.IsFinite(ev.Scalar) && ev.Scalar > 0f && ev.Scalar < 1000f)
                        {
                            sTracked.Scale = ev.Scalar;
                            sTracked.DirtyAppearance = true;
                        }
                    }
                    break;

                case HostBridge.FxEventKind.Spline:
                    if (_trackedByUid.TryGetValue(ev.Uid, out TrackedEffect? spTracked))
                    {
                        ApplyEventSpline(spTracked, in ev, pointCount);
                    }
                    break;

                case HostBridge.FxEventKind.Fade:
                    if (_trackedByUid.TryGetValue(ev.Uid, out TrackedEffect? fTracked))
                    {
                        fTracked.WasEmitting = false;
                        fTracked.SawGuestEmitting = false;
                        if (fTracked.Node is { } fadeNode && IsInstanceValid(fadeNode))
                        {
                            fadeNode.Emitting = false;
                        }
                        fTracked.FadeDuration = MathF.Max(0f, ev.Scalar);
                        fTracked.FadeStartTick = _tickNow;
                        // Keep Fade = 1 on zero-frame kill fades so live flourish ribbon particles
                        // naturally age out and dissolve rather than snapping ClearSurfaces() on frame 0.
                        fTracked.DirtyAppearance = true;
                    }
                    break;

                case HostBridge.FxEventKind.Flush:
                    if (_trackedByUid.TryGetValue(ev.Uid, out TrackedEffect? flTracked))
                    {
                        ++flTracked.StatedFlushes;
                        flTracked.DirtyAppearance = true;
                    }
                    break;

                case HostBridge.FxEventKind.SaturationMask:
                    if (_trackedByUid.TryGetValue(ev.Uid, out TrackedEffect? smTracked))
                    {
                        smTracked.SaturationMask = true;
                        smTracked.DirtyAppearance = true;
                    }
                    break;
            }
        }
    }

    private void HandleCreate(in HostBridge.FxEvent ev, FxBank? bank)
    {
        if (ev.NameHash == 0u)
        {
            return;
        }

        if (!_everSawAny)
        {
            _everSawAny = true;
            GD.Print("[game-fx] first contact: push-driven FX event bus active");
        }

        if (_report)
        {
            _census[ev.NameHash] = _census.TryGetValue(ev.NameHash, out int prevCount) ? prevCount + 1 : 1;
            if (bank is not null && bank.FindByHash(ev.NameHash) is null)
            {
                _unresolved.Add(ev.NameHash);
            }
        }

        if (_trackedByUid.TryGetValue(ev.Uid, out TrackedEffect? existing))
        {
            bool ownershipChanged = existing.EffectHash != ev.NameHash;
            existing.EffectHash = ev.NameHash;
            if (ev.OwnerEntity != 0u && existing.Owner != ev.OwnerEntity)
            {
                existing.Owner = ev.OwnerEntity;
                ownershipChanged = true;
            }
            if (ev.AttachedEntity != 0u && existing.Attached != ev.AttachedEntity)
            {
                existing.Attached = ev.AttachedEntity;
                ownershipChanged = true;
            }
            if (ev.Reserved != 0u && existing.HostRecordHash != ev.Reserved)
            {
                existing.HostRecordHash = ev.Reserved;
                ownershipChanged = true;
            }
            if (ownershipChanged)
            {
                existing.DirtyOwnership = true;
            }
            existing.Scene = ev.Scene;
            existing.DirtyAppearance = true;
            existing.DirtyPlacement = true;
            return;
        }

        if (!_draw)
        {
            return;
        }

        var tracked = new TrackedEffect
        {
            Uid = ev.Uid,
            Handle = ev.Handle,
            EffectHash = ev.NameHash,
            Scene = ev.Scene,
            Owner = ev.OwnerEntity,
            Attached = ev.AttachedEntity,
            HostRecordHash = ev.Reserved,
            DirtyOwnership = true,
            StatedColour = new Color(ev.ColorR, ev.ColorG, ev.ColorB, ev.ColorA > 0f ? ev.ColorA : 1f),
            Scale = ev.Scalar > 0f ? ev.Scalar : 1f,
            Intensity = ev.ColorA > 0f ? ev.ColorA : 1f,
        };
        _trackedByUid[ev.Uid] = tracked;
        _uidByHandle[ev.Handle] = ev.Uid;

        if ((ev.Flags & (HostBridge.FxEventFlags.HasPos | HostBridge.FxEventFlags.HasOrient)) != 0)
        {
            ApplyEventTransform(tracked, in ev);
        }
    }

    private FableFx EnsureNode(TrackedEffect tracked)
    {
        if (tracked.Node is { } existing && IsInstanceValid(existing))
        {
            return existing;
        }

        long madeFrom = System.Diagnostics.Stopwatch.GetTimestamp();
        bool suppressOriginal = Engine_RemasterMagicCircle.ShouldSuppressOriginalEffect(tracked.EffectHash);
        var newNode = new FableFx
        {
            EffectName = $"FX_{tracked.EffectHash:X8}",
            Loop = LiveFxDefaultLoop,
            Emitting = !suppressOriginal && tracked.WasEmitting,
            SuppressLights = suppressOriginal,
            RequireDoubleTrailSpan = true,
            RequireBeamSpline = true,
            Visible = false,
        };
        AddChild(newNode);
        Refii.Core.Engine_SpikeNotes.Since(Refii.Core.Engine_SpikeNotes.Kind.FxNode, madeFrom);

        tracked.Node = newNode;
        tracked.InstanceId = newNode.GetInstanceId();
        tracked.CachedVisible = false;
        tracked.WasSuppressedOriginal = suppressOriginal;
        tracked.DirtyPlacement = true;
        tracked.DirtyAppearance = true;
        tracked.HasSplineOverride = false;
        tracked.HasBeamSplines = false;
        tracked.HasDoubleTrailSpan = false;
        return newNode;
    }

    private void ReleaseMutedNode(TrackedEffect tracked)
    {
        if (tracked.Node is { } node)
        {
            if (IsInstanceValid(node))
            {
                node.QueueFree();
            }
            tracked.Node = null;
            tracked.InstanceId = 0;
            tracked.CachedVisible = null;
            tracked.HasSplineOverride = false;
            tracked.HasBeamSplines = false;
            tracked.HasDoubleTrailSpan = false;
            Engine_RemasterMagicCircle.Remove(tracked.Handle);
        }
    }

    private static void ApplyEventTransform(TrackedEffect tracked, in HostBridge.FxEvent ev)
    {
        bool hasPos = (ev.Flags & HostBridge.FxEventFlags.HasPos) != 0;
        bool hasOrient = (ev.Flags & HostBridge.FxEventFlags.HasOrient) != 0;
        bool identityRot = (ev.Flags & HostBridge.FxEventFlags.IdentityRot) != 0;
        var current = new EventTransformState(
            tracked.HasRoot,
            tracked.HasPendingOrient,
            tracked.StatedGuestPos,
            tracked.LastRootTransform,
            tracked.LastRootIdentity);

        if (!MergeEventTransform(
                in current,
                hasPos,
                new Vector3(ev.PosX, ev.PosY, ev.PosZ),
                hasOrient,
                ev.OrientX,
                ev.OrientY,
                ev.OrientZ,
                ev.OrientW,
                identityRot,
                out EventTransformState next,
                out bool nonFinite,
                out bool outOfReach))
        {
            if (nonFinite) ++NonFiniteFx;
            else if (outOfReach) ++OutOfReachFx;
            return;
        }

        if (!tracked.HasRoot && next.HasRoot)
        {
            tracked.DirtyOwnership = true;
        }
        tracked.HasRoot = next.HasRoot;
        tracked.HasPendingOrient = next.HasPendingOrient;
        tracked.StatedGuestPos = next.StatedGuestPos;
        tracked.LastRootTransform = next.LastRootTransform;
        tracked.LastRootIdentity = next.LastRootIdentity;
        if (next.HasRoot)
        {
            tracked.DirtyPlacement = true;
        }
    }

    private void ApplyEventSpline(TrackedEffect tracked, in HostBridge.FxEvent ev, int pointCount)
    {
        uint ptOffset = ev.PointOffset;
        uint ptCount = ev.PointCount;
        if (ptCount < 2u || ptOffset + ptCount * 3u > (uint)pointCount)
        {
            return;
        }

        if ((ev.Flags & HostBridge.FxEventFlags.SplineBeam) != 0)
        {
            int n = Math.Min((int)ptCount, 512);
            BeamSplineEntry entry = ResolveBeamSplineSlot(tracked.BeamSplines, ref tracked.BeamSplineCount, ev.SplineEmitterId);
            int valid = 0;
            for (int i = 0; i < n; i++)
            {
                int idx = (int)ptOffset + i * 3;
                var raw = new Vector3(_pointBuffer[idx], _pointBuffer[idx + 1], _pointBuffer[idx + 2]);
                if (!raw.IsFinite() || raw.Length() >= MaxFxReach)
                {
                    return;
                }
                entry.Points[valid++] = ToGodot(raw);
            }
            entry.Count = valid;
            tracked.DirtyPlacement = true;
            return;
        }

        int spCount = Math.Min((int)ptCount, 512);
        if (tracked.LastStatedSpline is null || tracked.LastStatedSpline.Length < spCount)
        {
            tracked.LastStatedSpline = new Vector3[spCount];
        }
        for (int i = 0; i < spCount; i++)
        {
            int idx = (int)ptOffset + i * 3;
            var raw = new Vector3(_pointBuffer[idx], _pointBuffer[idx + 1], _pointBuffer[idx + 2]);
            if (!raw.IsFinite() || raw.Length() >= MaxFxReach)
            {
                return;
            }
            tracked.LastStatedSpline[i] = ToGodot(raw);
        }
        tracked.LastStatedSplineCount = spCount;
        tracked.DirtyPlacement = true;
    }

    private void UpdateFadeOut(TrackedEffect tracked)
    {
        if (tracked.FadeDuration <= 0f)
        {
            return;
        }

        double elapsedSec = Math.Max(0.0, (_tickNow - tracked.FadeStartTick) / 30.0);
        float nextFade = Math.Clamp(1f - (float)(elapsedSec / tracked.FadeDuration), 0f, 1f);
        if (MathF.Abs(nextFade - tracked.Fade) > 1e-3f)
        {
            tracked.Fade = nextFade;
            tracked.DirtyAppearance = true;
        }
    }

    private void RetireTrackedByUid(ulong uid)
    {
        if (!_trackedByUid.Remove(uid, out TrackedEffect? tracked))
        {
            return;
        }
        if (_uidByHandle.TryGetValue(tracked.Handle, out ulong mappedUid) && mappedUid == uid)
        {
            _uidByHandle.Remove(tracked.Handle);
        }
        Engine_RemasterMagicCircle.Remove(tracked.Handle);
        RetireTrackedNode(tracked);
    }

    private void RetireTrackedNode(TrackedEffect tracked)
    {
        FableFx? node = tracked.Node;
        tracked.Node = null;
        if (node is null || !IsInstanceValid(node))
        {
            return;
        }

        node.Emitting = false;
        node.Loop = false;
        node.SuppressLights = true;
        if (ShouldDrainOnRetire(tracked.WasEmitting, node.HasDetachedParticles, node.DebugAlive))
        {
            _retiringNodes.Add((node, _tickNow));
        }
        else
        {
            node.QueueFree();
        }
    }

    private void StepIntermediateDisplayFrame()
    {
        if (!_draw || _trackedByUid.Count == 0)
        {
            return;
        }

        GameEntities? entities = GameEntities.Current;
        _drawnSplineByKey.Clear();

        foreach (TrackedEffect tracked in _trackedByUid.Values)
        {
            if (tracked.SuppressedByHost || tracked.Node is not { } node || !IsInstanceValid(node))
            {
                continue;
            }

            bool hasWeaponSpline = tracked.WeaponSplineLocal is { Length: >= 2 };
            bool hasAttachment = tracked.Owner != 0u || tracked.Attached != 0u;
            bool hasTimeline = tracked.Timeline is { Settled: false };
            bool hasDoubleTrail = tracked.IsDoubleTrailHostLatched ||
                (node.IsWeaponDoubleTrail && (hasAttachment || tracked.DoubleTrailWeaponTarget != 0u));
            if (!hasWeaponSpline && !hasAttachment && !hasTimeline && !hasDoubleTrail)
            {
                continue;
            }

            ReadOnlySpan<Vector3> drawnSpline = entities is not null &&
                ResolveDrawnWeaponSpline(tracked, entities, tracked.Handle, out Vector3[]? dSpline) &&
                dSpline is { Length: >= 2 }
                ? dSpline
                : ReadOnlySpan<Vector3>.Empty;

            bool hasBone = false;
            var bonePlacement = default((Transform3D StatedEntityRoot, Transform3D BoneEntityRoot, bool Unrotated));
            if (drawnSpline.Length < 2 && hasAttachment && entities is not null &&
                (tracked.HasRoot || tracked.Attached != 0u))
            {
                hasBone = ResolveBoneRoot(
                    entities,
                    tracked,
                    out bonePlacement);
            }

            ReadOnlySpan<Vector3> statedSpline = tracked.LastStatedSpline is not null && tracked.LastStatedSplineCount >= 2
                ? tracked.LastStatedSpline.AsSpan(0, tracked.LastStatedSplineCount)
                : ReadOnlySpan<Vector3>.Empty;

            ApplyNodePlacement(
                tracked,
                statedSpline,
                drawnSpline,
                hasBone,
                bonePlacement,
                tracked.LastRootTransform,
                refreshed: false);
        }
    }

    private bool ResolveDrawnWeaponSpline(
        TrackedEffect tracked, GameEntities entities, uint rootKey, out Vector3[]? drawnPts)
    {
        drawnPts = null;
        if (!tracked.WeaponSplineUnowned && ShouldClearWeaponSpline(tracked.Attached, tracked.WeaponSplineTarget))
        {
            tracked.WeaponSplineTarget = 0u;
            tracked.WeaponSplineLocal = null;
            return false;
        }

        if (tracked.WeaponSplineLocal is not { Length: >= 2 } localSpline ||
            !entities.TryGetStatedAndDrawnTransform(tracked.WeaponSplineTarget, out _, out Transform3D currentTargetDrawn))
        {
            if (tracked.WeaponSplineUnowned)
            {
                tracked.WeaponSplineTarget = 0u;
                tracked.WeaponSplineUnowned = false;
                tracked.WeaponSplineLocal = null;
            }
            return false;
        }

        if (tracked.DrawnSplinePool is null || tracked.DrawnSplinePool.Length != localSpline.Length)
        {
            tracked.DrawnSplinePool = new Vector3[localSpline.Length];
        }

        for (int i = 0; i < localSpline.Length; i++)
        {
            tracked.DrawnSplinePool[i] = currentTargetDrawn * localSpline[i];
        }

        drawnPts = tracked.DrawnSplinePool;
        _drawnSplineByKey[rootKey] = drawnPts;
        return true;
    }

    private bool ResolveBoneRoot(
        GameEntities entities,
        TrackedEffect tracked,
        out (Transform3D StatedEntityRoot, Transform3D BoneEntityRoot, bool Unrotated) bonePlacement)
    {
        Transform3D statedEntityRoot = Engine_FxSystem.FxToEntityMeshTransform(tracked.LastRootTransform);

        // 1. Bone/dummy-attached effects (e.g. Hero Halo on Character.Focal.Mouth): resolved directly on
        // the host skeleton via Engine_EntityAttachments, requiring zero per-tick guest transforms.
        if (tracked.Owner != 0u &&
            entities.TryPlaceAttachedEntity(tracked.Owner, statedEntityRoot, out Transform3D attachedBoneRoot))
        {
            tracked.HasAttachedLocalOffset = false;
            tracked.AttachedLocalOffsetTarget = 0u;
            if (tracked.Attached != 0u &&
                entities.TryGetStatedAndDrawnTransform(tracked.Attached, out _, out Transform3D ownerTargetDrawn) &&
                TryCaptureOwnerBoneFallbackOffset(in ownerTargetDrawn, in attachedBoneRoot, out Transform3D ownerLocalOffset))
            {
                tracked.OwnerBoneLocalOffset = ownerLocalOffset;
                tracked.OwnerBoneLocalOffsetTarget = tracked.Attached;
                tracked.HasOwnerBoneLocalOffset = true;
            }
            bonePlacement = (statedEntityRoot, attachedBoneRoot, tracked.LastRootIdentity);
            _boneRoots[tracked.Handle] = bonePlacement;
            return true;
        }

        // 2. Owner-attached FX transient fallback or non-bone attached effects: never latch an
        // owner-attached effect against stale spawn-time statedEntityRoot when we already have
        // its last valid targetDrawn-relative bone offset.
        if (tracked.Attached != 0u &&
            entities.TryGetStatedAndDrawnTransform(tracked.Attached, out Transform3D targetStated, out Transform3D targetDrawn))
        {
            if (tracked.Owner != 0u &&
                tracked.HasOwnerBoneLocalOffset &&
                tracked.OwnerBoneLocalOffsetTarget == tracked.Attached)
            {
                Transform3D ownerFallbackPlaced = ComputeLatchedAttachedTransform(in targetDrawn, in tracked.OwnerBoneLocalOffset);
                bonePlacement = (statedEntityRoot, ownerFallbackPlaced, tracked.LastRootIdentity);
                _boneRoots[tracked.Handle] = bonePlacement;
                return true;
            }

            if (!tracked.HasAttachedLocalOffset || tracked.AttachedLocalOffsetTarget != tracked.Attached)
            {
                if (tracked.HasRoot &&
                    TryLatchAttachedLocalOffset(in targetStated, in statedEntityRoot, out Transform3D localOffset))
                {
                    tracked.AttachedLocalOffset = localOffset;
                    tracked.AttachedLocalOffsetTarget = tracked.Attached;
                    tracked.HasAttachedLocalOffset = true;
                }
                else if (!tracked.HasRoot)
                {
                    tracked.AttachedLocalOffset = Transform3D.Identity;
                    tracked.AttachedLocalOffsetTarget = tracked.Attached;
                    tracked.HasAttachedLocalOffset = true;
                }
            }

            if (tracked.HasAttachedLocalOffset)
            {
                Transform3D latchedPlaced = ComputeLatchedAttachedTransform(in targetDrawn, in tracked.AttachedLocalOffset);
                bonePlacement = (statedEntityRoot, latchedPlaced, tracked.LastRootIdentity);
                _boneRoots[tracked.Handle] = bonePlacement;
                return true;
            }

            Transform3D fallbackPlaced = GameEntities.MapAttachedTargetTransform(targetStated, targetDrawn, statedEntityRoot);
            bonePlacement = (statedEntityRoot, fallbackPlaced, tracked.LastRootIdentity);
            _boneRoots[tracked.Handle] = bonePlacement;
            return true;
        }

        _boneRoots.Remove(tracked.Handle);
        bonePlacement = default;
        return false;
    }

    private void ApplyNodePlacement(
        TrackedEffect tracked,
        ReadOnlySpan<Vector3> statedWorldSpline,
        ReadOnlySpan<Vector3> drawnWorldSpline,
        bool hasBonePlacement,
        (Transform3D StatedEntityRoot, Transform3D BoneEntityRoot, bool Unrotated) bonePlacement,
        Transform3D placed,
        bool refreshed)
    {
        Transform3D smoothed;
        ReadOnlySpan<Vector3> activeWorldSpline;
        if (drawnWorldSpline.Length >= 2)
        {
            tracked.Timeline = null;
            smoothed = new Transform3D(placed.Basis, drawnWorldSpline[0]);
            activeWorldSpline = drawnWorldSpline;
        }
        else if (hasBonePlacement)
        {
            tracked.Timeline = null;
            smoothed = bonePlacement.Unrotated
                ? new Transform3D(GuestIdentity, bonePlacement.BoneEntityRoot.Origin)
                : Engine_FxSystem.EntityMeshToFxTransform(bonePlacement.BoneEntityRoot);
            activeWorldSpline = statedWorldSpline;
        }
        else if (tracked.BeamSplineCount > 0 || statedWorldSpline.Length >= 2)
        {
            tracked.Timeline = null;
            if (tracked.HasPreviousPlacedOrigin &&
                tracked.PreviousPlacedOrigin.DistanceTo(placed.Origin) > AttachedTeleportMetres &&
                tracked.Node is { } resetTrailNode &&
                IsInstanceValid(resetTrailNode))
            {
                resetTrailNode.ResetTrails();
            }
            smoothed = placed;
            activeWorldSpline = statedWorldSpline;
        }
        else
        {
            smoothed = Smoothed(tracked, placed, refreshed);
            activeWorldSpline = statedWorldSpline;
        }

        tracked.PreviousPlacedOrigin = smoothed.Origin;
        tracked.HasPreviousPlacedOrigin = true;

        if (tracked.Node is not { } node || !IsInstanceValid(node))
        {
            return;
        }
        if (!node.Placed.IsEqualApprox(smoothed))
        {
            Refii.Core.Engine_InstanceUpdates.Note(Refii.Core.Engine_InstanceUpdates.Source.Fx);
            node.Placed = smoothed;
        }

        ApplyWorldSplineOverride(node, tracked, smoothed, activeWorldSpline);
        ApplyBeamSplines(node, tracked, smoothed, refreshed);
        ApplyDoubleTrailSpan(node, tracked, smoothed);
    }

    private void ApplyBeamSplines(FableFx node, TrackedEffect tracked, Transform3D nodePlaced, bool refreshed)
    {
        if (tracked.BeamSplineCount > 0)
        {
            if (!refreshed && tracked.HasBeamSplines && node.Placed.IsEqualApprox(nodePlaced))
            {
                return;
            }

            float det = nodePlaced.Basis.Determinant();
            if (!float.IsFinite(det) || Mathf.Abs(det) <= 1e-6f)
            {
                return;
            }

            Transform3D toNodeLocal = nodePlaced.AffineInverse();
            if (node.BeamEmitterCount > 0)
            {
                for (int s = 0; s < tracked.BeamSplineCount; s++)
                {
                    BeamSplineEntry entry = tracked.BeamSplines[s];
                    int count = Math.Min(entry.Count, _localSplineScratch.Length);
                    if (count < 2)
                    {
                        continue;
                    }
                    bool allFinite = true;
                    for (int i = 0; i < count; i++)
                    {
                        Vector3 local = toNodeLocal * entry.Points[i];
                        if (!local.IsFinite())
                        {
                            allFinite = false;
                            break;
                        }
                        _localSplineScratch[i] = local;
                    }
                    if (!allFinite)
                    {
                        continue;
                    }

                    if (entry.EntityId != 0u)
                    {
                        int occurrence = ResolveBeamSplineOccurrence(tracked.BeamSplines, s);
                        node.SetBeamSplineForType(entry.EntityId, occurrence, _localSplineScratch.AsSpan(0, count));
                    }
                    else
                    {
                        node.SetBeamSpline(s, _localSplineScratch.AsSpan(0, count));
                    }
                }
            }
            tracked.HasBeamSplines = true;
        }
        else if (tracked.HasBeamSplines)
        {
            node.ClearBeamSplines();
            tracked.HasBeamSplines = false;
        }
    }

    private void ApplyDoubleTrailSpan(FableFx node, TrackedEffect tracked, Transform3D nodePlaced)
    {
        if (!node.IsWeaponDoubleTrail)
        {
            if (tracked.HasDoubleTrailSpan)
            {
                node.ClearDoubleTrailSpan();
                tracked.HasDoubleTrailSpan = false;
            }
            tracked.DoubleTrailWeaponTarget = 0u;
            tracked.IsDoubleTrailHostLatched = false;
            return;
        }

        GameEntities? entities = GameEntities.Current;
        bool haveWorldSpan = false;
        Vector3 worldA = Vector3.Zero;
        Vector3 worldB = Vector3.Zero;

        if (entities is not null &&
            (tracked.Owner != 0u || tracked.Attached != 0u) &&
            entities.TryGetWeaponTrailSpan(tracked.Owner, tracked.Attached, out worldA, out worldB))
        {
            haveWorldSpan = true;
        }
        else if (entities is not null &&
            tracked.DoubleTrailWeaponTarget != 0u &&
            entities.TryGetDrawnWeaponTrailSpanForEntity(
                tracked.DoubleTrailWeaponTarget, false, out worldA, out worldB))
        {
            haveWorldSpan = true;
        }
        else if (entities is not null &&
            tracked.Owner == 0u &&
            tracked.Attached == 0u &&
            tracked.DoubleTrailWeaponTarget == 0u &&
            entities.TryMatchDrawnWeaponByPoint(nodePlaced.Origin, out uint matchedWeapon, out worldA, out worldB))
        {
            tracked.DoubleTrailWeaponTarget = matchedWeapon;
            haveWorldSpan = true;
        }

        tracked.IsDoubleTrailHostLatched = haveWorldSpan;
        if (haveWorldSpan)
        {
            float det = nodePlaced.Basis.Determinant();
            if (!float.IsFinite(det) || Mathf.Abs(det) <= 1e-6f)
            {
                return;
            }
            Transform3D toNodeLocal = nodePlaced.AffineInverse();
            Vector3 localA = toNodeLocal * worldA;
            Vector3 localB = toNodeLocal * worldB;
            if (localA.IsFinite() && localB.IsFinite())
            {
                node.SetDoubleTrailSpan(localA, localB, hasGuestCursor: false);
                tracked.HasDoubleTrailSpan = true;
                return;
            }
        }

        if (tracked.HasDoubleTrailSpan)
        {
            node.ClearDoubleTrailSpan();
            tracked.HasDoubleTrailSpan = false;
        }
    }

    private void ApplyWorldSplineOverride(
        FableFx node, TrackedEffect tracked, Transform3D nodePlaced, ReadOnlySpan<Vector3> worldSpline)
    {
        if (worldSpline.Length >= 2)
        {
            float det = nodePlaced.Basis.Determinant();
            if (!float.IsFinite(det) || Mathf.Abs(det) <= 1e-6f)
            {
                return;
            }

            Transform3D toNodeLocal = nodePlaced.AffineInverse();
            int count = Math.Min(worldSpline.Length, _localSplineScratch.Length);
            for (int i = 0; i < count; i++)
            {
                Vector3 local = toNodeLocal * worldSpline[i];
                if (!local.IsFinite())
                {
                    return;
                }
                _localSplineScratch[i] = local;
            }

            node.SetSplineOverride(_localSplineScratch.AsSpan(0, count));
            tracked.HasSplineOverride = true;
        }
        else if (tracked.HasSplineOverride)
        {
            node.SetSplineOverride(ReadOnlySpan<Vector3>.Empty);
            tracked.HasSplineOverride = false;
        }
    }

    private ReadOnlySpan<int> ReadAssignedSpellSlots()
    {
        HostBridge.TryGetSpellAssign(_spellSlotsScratch);
        return _spellSlotsScratch;
    }

    private static bool IsHudSpellChargerActive()
    {
        Refii.Ui.Engine_HudView? hudView = Refii.Ui.Engine_HudView.Current;
        if (hudView is null || hudView.Suppressed || hudView.Values is not { } hudValues)
        {
            return false;
        }

        return IsSpellChargerSlideActive(
            hudValues.RegistrySlide(2, PlayerSpellChargerHash),
            hudValues.RegistrySlide(3, PlayerSpellChargerHash),
            hudValues.RegistrySlide(9, PlayerSpellChargerHash));
    }

    private static int ResolveLiveMagicCircleChargeLevel(
        ReadOnlySpan<Vector3> worldPoints, bool hudChargerActive = true, bool isAimed = false)
    {
        if (!hudChargerActive)
        {
            return 0;
        }

        Refii.Ui.Engine_HudValues? hudValues = Refii.Ui.Engine_HudView.Current?.Values;
        if (hudValues is not null)
        {
            int highestActiveTier = 0;
            for (int i = 0; i < PlayerSpellChargeHashes.Length; i++)
            {
                if (hudValues.RegistrySlide(10, PlayerSpellChargeHashes[i]) == 4)
                {
                    highestActiveTier = i + 1;
                }
            }

            if (highestActiveTier >= 1)
            {
                return highestActiveTier;
            }
        }

        if (!isAimed && worldPoints.Length >= 8)
        {
            int half = worldPoints.Length / 2;
            Vector3 p0 = worldPoints[0];
            Vector3 p1 = worldPoints[half];
            if (p0.IsFinite() && p1.IsFinite())
            {
                float dx = p0.X - p1.X;
                float dz = p0.Z - p1.Z;
                float r = 0.5f * MathF.Sqrt((dx * dx) + (dz * dz));
                if (r >= 9.2f) return 5;
                if (r >= 6.8f) return 4;
                if (r >= 4.6f) return 3;
                if (r >= 2.7f) return 2;
            }
        }

        return 0;
    }

    private static float AuthoredScale(uint effect) =>
        FableFx.SharedBank()?.FindByHash(effect) is { Scale: > 0.0001f } e ? e.Scale : 1f;

    private Transform3D Smoothed(TrackedEffect tracked, Transform3D stated, bool refreshed)
    {
        Transform3D entityStated = Engine_FxSystem.FxToEntityMeshTransform(stated);
        if (tracked.Timeline is not { } timeline)
        {
            timeline = new Refii.Core.Engine_TickTimeline(stillWhenUnchanged: false);
            timeline.Reset(_tickNow, entityStated);
            tracked.Timeline = timeline;
            return stated;
        }

        float teleportMetres = (tracked.Owner == 0u && tracked.Attached == 0u)
            ? UnattachedTeleportMetres
            : AttachedTeleportMetres;
        if (timeline.Newest.Origin.DistanceTo(entityStated.Origin) > teleportMetres ||
            (_tickNow > timeline.NewestTick && _tickNow - timeline.NewestTick > 8))
        {
            timeline.Reset(_tickNow, entityStated);
            if (tracked.Node is { } resetNode && IsInstanceValid(resetNode))
            {
                resetNode.ResetTrails();
            }
            return stated;
        }

        if (refreshed)
        {
            timeline.Observe(_tickNow, entityStated);
        }

        if (timeline.Settled)
        {
            return stated;
        }

        Transform3D entityDrawn = timeline.Advance(
            Refii.Entities.Engine_DrawnFrame.NowUsec,
            Refii.Entities.Engine_DrawnFrame.DrawTick);
        return Engine_FxSystem.EntityMeshToFxTransform(entityDrawn);
    }

    private void Report()
    {
        if (!_report || _ticks % 300 != 0 || _census.Count == _lastReportedDistinct)
        {
            return;
        }

        _lastReportedDistinct = _census.Count;
        GD.Print(
            $"[game-fx] guest effects: {_census.Count} distinct resolved in the bank, " +
            $"{_unresolved.Count} distinct hashes with no bank entry, " +
            $"{_trackedByUid.Count} drawn, peak {_peakLive} live node(s)");
    }

    private static Transform3D ToGodotFromQuaternion(
        Vector3 guestPos, float qx, float qy, float qz, float qw, bool stated)
    {
        float normSq = (qx * qx) + (qy * qy) + (qz * qz) + (qw * qw);
        if (!stated || !float.IsFinite(normSq) || normSq < 1e-6f)
        {
            return new Transform3D(GuestIdentity, ToGodot(guestPos));
        }

        float s = 2f / normSq;
        var r0 = new Vector3(1f - s * (qy * qy + qz * qz), s * (qx * qy + qw * qz), s * (qx * qz - qw * qy));
        var r1 = new Vector3(s * (qx * qy - qw * qz), 1f - s * (qx * qx + qz * qz), s * (qy * qz + qw * qx));
        var r2 = new Vector3(s * (qx * qz + qw * qy), s * (qy * qz - qw * qx), 1f - s * (qx * qx + qy * qy));
        var basis = new Basis(ToGodot(r0), ToGodot(r2), ToGodot(r1));
        float determinant = basis.Determinant();
        if (!float.IsFinite(determinant) || determinant is < 0.01f and > -0.01f)
        {
            return new Transform3D(GuestIdentity, ToGodot(guestPos));
        }
        return new Transform3D(basis, ToGodot(guestPos));
    }

    public static Transform3D UnrotatedAt(Vector3 guestPosition) => new(GuestIdentity, ToGodot(guestPosition));
    public static Vector3 GuestToGodot(Vector3 guest) => ToGodot(guest);
    private static Vector3 ToGodot(Vector3 guest) => Refii.Core.Engine_GuestCoords.GuestToGodot(guest);
}
