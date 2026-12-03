using System;
using System.Collections.Generic;
using System.Threading;
using Godot;
using Refii.Host;

namespace Refii.Game;

public partial class GameEntities
{
    private static int EffectiveMaxInFlightLoadBuilds =>
        Math.Clamp(System.Environment.ProcessorCount - 2, 4, 12);

    /// <summary>
    /// <c>android_skip_index_rig_props</c>: a rigged prop whose clips have settled
    /// is held by the skip index between its settled-prop checks. Only with <c>entity_skip_index</c>.
    /// </summary>
    public const string RigPropsHoldKey = "android_skip_index_rig_props";

    /// <summary>
    /// <c>android_skip_index_buildings</c>: a still multi-mesh appearance (a
    /// building of several mesh records) is held by the skip index while the walk's first ten reports
    /// keep it off the fast path.
    /// </summary>
    public const string BuildingsHoldKey = "android_skip_index_buildings";

    private static int _skipIndexHoldsHooked;

    /// <summary>Whether rigged props may be held by the skip index (default true).</summary>
    public static bool HoldRigProps = true;

    /// <summary>Whether still multi-mesh buildings may be held during initial reports (default true).</summary>
    public static bool HoldBuildings = true;

    /// <summary>The walks a held rigged prop's verdict lasts at most. Pure.</summary>
    public static int RigPropRecheckTicks(bool unsettled, int reconcileTicks) =>
        unsettled ? reconcileTicks : Refii.Entities.Engine_EntitySkipIndex.RigPropRecheckTicks;

    /// <summary>What a skip-index hold setting means: on unless it reads false. Pure.</summary>
    public static bool HoldsSkipIndex(IReadOnlyDictionary<string, string> values, string key) =>
        Refii.Core.Engine_RefiiConfig.Bool(values, key, true);

    /// <summary>Sets both skip-index hold flags from the config, and follows live changes from then on.</summary>
    public static void ApplySkipIndexHolds()
    {
        HoldRigProps = ReadHoldSetting(RigPropsHoldKey);
        HoldBuildings = ReadHoldSetting(BuildingsHoldKey);
        if (Interlocked.CompareExchange(ref _skipIndexHoldsHooked, 1, 0) == 0)
        {
            Refii.Core.Engine_RefiiConfig.OnConfigChanged += (name, _) =>
            {
                if (string.Equals(name, RigPropsHoldKey, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(name, BuildingsHoldKey, StringComparison.OrdinalIgnoreCase))
                {
                    ApplySkipIndexHolds();
                }
            };
        }
    }

    private static bool ReadHoldSetting(string key)
    {
        try
        {
            return HoldsSkipIndex(Refii.Core.Engine_RefiiConfig.Read(out _), key);
        }
        catch (Exception)
        {
            return true;
        }
    }

    /// <summary>A held rigged prop's verdict tag: its row adds it to the dynamic casters when in view.</summary>
    private const int RigPropDynamic = 1;

    /// <summary>
    /// A held rigged prop's verdict tag: its clips had not settled when it was parked (an idle loop,
    /// a pose-fed rig, or one written only on its first walk and out of view since). Its row writes
    /// bones only in view, so the verdict answers only a walk its pose gate says it is out of view.
    /// </summary>
    private const int RigPropUnsettled = 2;

    /// <summary>A held building's verdict tag: bit 0 always, bit 1 an interior node, mesh records from bit 8.</summary>
    private const int BuildingHeld = 1;

    private const int BuildingInterior = 2;

    private const int BuildingPartsShift = 8;

    /// <summary>The held rigged prop's drawn placement, read by <see cref="HoldsRigProp"/> for its replay.</summary>
    private Transform3D _heldDrawn;

    /// <summary>The pose gate <see cref="HoldsRigProp"/> already asked for the held prop (0 out of view), or -1.</summary>
    private int _heldGate = -1;

    /// <summary>This walk's views and clock, for the pose gate a held unsettled prop is asked before its hit.</summary>
    private bool _holdEye;

    private Transform3D _holdToWorld;

    private ulong _holdNowMs;

    /// <summary>
    /// Why the walk's rigged props (a skeleton, no character rig) were or were not answered by the
    /// skip index (debug, metrics.entityWalk.rigPropMiss). The first group counts each row past the
    /// index once, by what its end parked or why it parked nothing ("lever", "leverUnsettled": it would
    /// have parked, settled or not, but <c>android_skip_index_rig_props</c> or host animation is on);
    /// the second each verdict found, by whether it answered the walk.
    /// </summary>
    private static readonly string[] RigPropMissNames =
    {
        "parkedSettled", "parkedSettledWrite", "parkedUnsettled",
        "changed", "notFast", "twin", "lever", "mover", "animating", "reblending",
        "unplaced", "neverAsked", "noAnimator", "wrote", "inView",
        "heldSettled", "heldUnsettled", "heldDue", "heldRefused", "heldInView", "leverUnsettled",
    };

    private const int MissParkedSettled = 0, MissParkedSettledWrite = 1, MissParkedUnsettled = 2,
        MissChanged = 3, MissNotFast = 4, MissTwin = 5, MissLever = 6, MissMover = 7, MissAnimating = 8,
        MissReblending = 9, MissUnplaced = 10, MissNeverAsked = 11, MissNoAnimator = 12, MissWrote = 13,
        MissInView = 14, HitSettled = 15, HitUnsettled = 16, HitDue = 17, HitRefused = 18, HitInView = 19,
        MissLeverUnsettled = 20;

    private readonly int[] _rigPropMiss = new int[RigPropMissNames.Length];

    /// <summary>The last walk's <see cref="RigPropMissNames"/> counts.</summary>
    public static readonly int[] LastWalkRigPropMiss = new int[RigPropMissNames.Length];

    /// <summary>The last walk's rigged-prop reasons by name, for the metrics' entityWalk.</summary>
    public static Dictionary<string, int> RigPropMissCounts()
    {
        var counts = new Dictionary<string, int>(RigPropMissNames.Length);
        for (int i = 0; i < RigPropMissNames.Length; ++i)
        {
            counts[RigPropMissNames[i]] = LastWalkRigPropMiss[i];
        }

        return counts;
    }

    /// <summary>Starts a walk's rigged-prop holds: its views and clock, and its counts from zero.</summary>
    private void BeginRigPropHolds(bool haveEye, Transform3D toWorld, ulong nowMs)
    {
        _holdEye = haveEye;
        _holdToWorld = toWorld;
        _holdNowMs = nowMs;
        _heldGate = -1;
        Array.Clear(_rigPropMiss);
    }

    /// <summary>The walk's rigged-prop counts, published with its row counts.</summary>
    private void PublishRigPropMiss() => Array.Copy(_rigPropMiss, LastWalkRigPropMiss, _rigPropMiss.Length);

    /// <summary>The cadence a skip-index verdict is re-asked on: its kind's own
    /// (Engine_EntitySkipIndex.RecheckTicks), except the kinds held here. A held building (tagged Still)
    /// re-asks on the unscaled reconcile: before its reports were counted it walked the full prologue,
    /// which reconciles every ReconcileTicks whatever the still scale. A held rigged prop re-asks on its
    /// own check.</summary>
    private static int RecheckFor(Refii.Entities.Engine_EntitySkipIndex.Kind kind, int tag) => kind switch
    {
        Refii.Entities.Engine_EntitySkipIndex.Kind.Still when tag != 0 => ReconcileTicks,
        Refii.Entities.Engine_EntitySkipIndex.Kind.RigProp => RigPropRecheckTicks(tag),
        _ => Refii.Entities.Engine_EntitySkipIndex.RecheckTicks(kind, ReconcileTicks, StillReconcileScale),
    };

    /// <summary>Whether a verdict off its re-check walk still holds: what a held rigged prop's or building's
    /// replay needs; every other kind holds.</summary>
    private bool HoldsKind(uint address, Refii.Entities.Engine_EntitySkipIndex.Kind kind, int tag) => kind switch
    {
        Refii.Entities.Engine_EntitySkipIndex.Kind.RigProp => HoldsRigProp(address, tag),
        Refii.Entities.Engine_EntitySkipIndex.Kind.Still when tag != 0 => HoldsBuilding(),
        _ => true,
    };

    /// <summary>A held rigged prop's row counts: drawn, posed, and held in view; no skip of the prologue.</summary>
    private void CountHeldRigProp(uint address, int tag, bool haveEye, Transform3D toWorld, ulong nowMs, ref int posed, ref int farHeld)
    {
        ++_withModel;
        ++posed;
        if (HeldRigPropInView(address, tag, haveEye, toWorld, nowMs))
        {
            ++farHeld;
        }
    }

    /// <summary>The re-check cadence of a held rigged prop (<see cref="RigPropRecheckTicks(bool, int)"/>).</summary>
    private static int RigPropRecheckTicks(int tag) =>
        RigPropRecheckTicks((tag & RigPropUnsettled) != 0, ReconcileTicks);

    /// <summary>A verdict found is due on its re-check: false, its row decides; counted for a rigged prop.</summary>
    private bool HeldDue(Refii.Entities.Engine_EntitySkipIndex.Kind kind)
    {
        if (kind == Refii.Entities.Engine_EntitySkipIndex.Kind.RigProp)
        {
            ++_rigPropMiss[HitDue];
        }

        return false;
    }

    /// <summary>
    /// A rigged prop's verdict answers this walk: the lever on, its placement drawn, and, for one
    /// whose clips had not settled, its pose gate out of view (asked here, in its row's terms, and
    /// handed to the replay so it is asked once).
    /// </summary>
    private bool HoldsRigProp(uint address, int tag)
    {
        _heldGate = -1;
        if (!HoldRigProps || HostAnimation || !_written.TryGetValue(address, out (MeshInstance3D Node, Transform3D Drawn) written))
        {
            ++_rigPropMiss[HitRefused];
            return false;
        }

        _heldDrawn = written.Drawn;
        if ((tag & RigPropUnsettled) != 0)
        {
            // In view its row may write bones (its rate decides): the row is walked, and asks the gate
            // again with the same inputs and the same answer.
            Transform3D rigWorld = _holdEye ? _holdToWorld * _heldDrawn : Transform3D.Identity;
            if (PosedThisTick(address, _holdEye, rigWorld, _holdNowMs))
            {
                ++_rigPropMiss[HitInView];
                return false;
            }

            _heldGate = 0;
            ++_rigPropMiss[HitUnsettled];
            return true;
        }

        ++_rigPropMiss[HitSettled];
        return true;
    }

    /// <summary>A building's verdict answers this walk: the lever on, and the reports still counting it.</summary>
    private bool HoldsBuilding() => HoldBuildings && _reports < 10;

    /// <summary>
    /// What the row of a held rigged prop does on a walk its verdict answers, in its order: the pose
    /// gate (which stamps when it was last in view), the dynamic caster it adds while in view, the
    /// facing sample of a node that has not moved. True when in view: a pose held in view.
    /// </summary>
    private bool HeldRigPropInView(uint address, int tag, bool haveEye, Transform3D toWorld, ulong nowMs)
    {
        ++_rigPropsHeld;
        bool measurable = haveEye;
        Transform3D rigWorld = measurable ? toWorld * _heldDrawn : Transform3D.Identity;
        bool inView = _heldGate >= 0 ? _heldGate != 0 : PosedThisTick(address, measurable, rigWorld, nowMs);
        _heldGate = -1;
        if (inView && (tag & RigPropDynamic) != 0)
        {
            _dynamicCasterPositions.Add(measurable ? rigWorld.Origin : Vector3.Zero);
            _dynamicCasterAddresses.Add(address);
        }

        if (_reports < 10 && _lastPosition.ContainsKey(address))
        {
            // SampleFacing of a node that stands where it was sampled: one more sample, no jump.
            ++_positionSamples;
        }

        return inView;
    }

    /// <summary>
    /// At the end of a rigged prop's row: the verdict its next walk's row would answer the same way,
    /// with what that row's fast path draws. <paramref name="parkable"/> is the walk's own guard
    /// (unchanged, not created or just let go, no parent, no principal, a usable placement).
    /// </summary>
    private void ParkRigProp(in HostBridge.GuestEntity entity, bool parkable, bool fastRow, bool writeBones)
    {
        if (!HoldRigProps)
        {
            return;
        }

        uint address = entity.Address;
        bool hasAnimator = _clipAnimators.TryGetValue(address, out Refii.Animations.Engine_ClipAnimator? animator);
        if (hasAnimator && animator!.IsCharacterRig)
        {
            return;
        }

        int miss = !parkable ? MissChanged
            : _adoptions.ContainsKey(address) || (_batches?.Contains(address) ?? false) ? MissTwin
            : !fastRow && !NextRowIsFast(entity) ? MissNotFast
            : _movers.Contains(address) ? MissMover
            : _animating.Contains(address) ? MissAnimating
            : _reblending.Contains(address) ? MissReblending
            : !_written.ContainsKey(address) ? MissUnplaced
            : !_boneWriteAskedMs.ContainsKey(address) ? MissNeverAsked
            : !hasAnimator ? MissNoAnimator
            : animator!.IsSettled ? (writeBones ? MissParkedSettledWrite : MissParkedSettled)
            : writeBones ? MissWrote
            : _rigSeenMs.TryGetValue(address, out ulong seenMs) && _holdNowMs - seenMs <= RigHoldMs ? MissInView
            : MissParkedUnsettled;
        bool parks = miss == MissParkedSettled || miss == MissParkedSettledWrite || miss == MissParkedUnsettled;

        // The lever last, so a run with it off still says why the rest would not park.
        if (parks && (!HoldRigProps || HostAnimation))
        {
            miss = miss == MissParkedUnsettled ? MissLeverUnsettled : MissLever;
            parks = false;
        }

        ++_rigPropMiss[miss];
        if (!parks)
        {
            return;
        }

        int tag = (IsDynamicShadowEntity(address) ? RigPropDynamic : 0) |
            (miss == MissParkedUnsettled ? RigPropUnsettled : 0);
        _skipIndex.Park(address, entity.UniqueId, Refii.Entities.Engine_EntitySkipIndex.Kind.RigProp,
            entity.RecordHash, ModelKeyFor(entity.ModelHash), null, tag);
    }

    /// <summary>
    /// Whether an unchanged entity's next walk takes the walk's fast path (`fastRow`), as its row
    /// asks it: constructed, not highlighted, past the reports' multi-mesh hold or with a model of
    /// its own, its node, mesh and constructed look kept. The cadence and the statement are its
    /// verdict's to check.
    /// </summary>
    private bool NextRowIsFast(in HostBridge.GuestEntity entity) =>
        entity.Appearance.IsConstructed && !entity.Highlighted &&
        (_reports >= 10 || entity.ModelHash != 0u) &&
        !_disarticulated.ContainsKey(entity.Address) &&
        !_pendingCrumble.ContainsKey(entity.Address) &&
        _nodes.ContainsKey(entity.Address) &&
        _nodeMesh.TryGetValue(entity.Address, out Mesh? mesh) && mesh is not null &&
        _lastLook.TryGetValue(entity.Address, out HostBridge.EntityAppearance look) && look.IsConstructed;

    // THE STILL ROWS DUE ON THEIR RE-CHECK, BY PHASE (debug timers, "ent.due.*"). On a timed walk a
    // still row due on the still re-check is lapped through its prologue and placement.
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

    /// <summary>A timed row opens; <paramref name="due"/>, a still row due on its re-check, is lapped.</summary>
    private void OpenDueRow(bool due, long from)
    {
        _dueRow = due;
        _dueAt = from;
    }

    /// <summary>Ends the open due row's phase <paramref name="phase"/> here; nothing on any other row.</summary>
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

    /// <summary>The open due row ends: the rest of it is its tail.</summary>
    private void CloseDueRow()
    {
        DueLap(DueTail);
        _dueRow = false;
    }

    /// <summary>The timed walk's due phases, beside its "ent.rows.*", from zero again for the next.</summary>
    private void RecordDuePhases(double toMs)
    {
        for (int phase = 0; phase < DuePhaseNames.Length; ++phase)
        {
            Refii.Core.Engine_FramePhases.Record(DuePhaseNames[phase], _dueTicks[phase] * toMs, plot: false);
        }

        Array.Clear(_dueTicks);
    }

    /// <summary>
    /// A still multi-mesh appearance's verdict, parked at its full prologue's skip: its record and
    /// part keys drawn, and what the prologue repeats on every walk to reach that skip.
    /// </summary>
    private void ParkHeldBuilding(in HostBridge.GuestEntity entity)
    {
        uint address = entity.Address;
        string? key = ModelKeyFor(entity.ModelHash);
        string[]? keys = null;
        if (key is null && _meshParts.TryGetValue(address, out uint[]? parts))
        {
            int count = 0;
            for (int p = 0; p < parts.Length; p++)
            {
                if (ModelKeyFor(parts[p]) is not null)
                {
                    ++count;
                }
            }

            if (count != 0)
            {
                keys = new string[count];
                count = 0;
                for (int p = 0; p < parts.Length; p++)
                {
                    if (ModelKeyFor(parts[p]) is { } partKey)
                    {
                        keys[count++] = partKey;
                    }
                }
            }
        }

        int records = _multiMeshSplit.TryGetValue(address, out (uint[] Exterior, uint[] Interior) split)
            ? split.Exterior.Length + split.Interior.Length
            : 0;
        int tag = BuildingHeld |
            (_interiorMeshesPending.ContainsKey(address) ? BuildingInterior : 0) |
            (records << BuildingPartsShift);
        _skipIndex.Park(address, entity.UniqueId, Refii.Entities.Engine_EntitySkipIndex.Kind.Still,
            entity.RecordHash, key, keys, tag);
    }

    /// <summary>
    /// What a held building's full prologue repeats on a walk its verdict answers: its zone record,
    /// its counts for the reports, and its interior node's layers and mesh (SyncInteriorMesh, which a
    /// light the region adds later can change). The rest reads only caches its own walks fill.
    /// </summary>
    private void ReplayHeldBuilding(in HostBridge.GuestEntity entity, int tag)
    {
        ++_buildingsHeld;
        if (entity.RecordHash != 0)
        {
            Refii.Models.Engine_ClassicZones.NoteEntity(entity.RecordHash, entity.Address);
        }

        ++_multiMesh;
        _multiMeshParts += tag >> BuildingPartsShift;
        if ((tag & BuildingInterior) != 0 && _nodes.TryGetValue(entity.Address, out MeshInstance3D? node))
        {
            SyncInteriorMesh(entity, node, adopted: false);
        }
    }
}
