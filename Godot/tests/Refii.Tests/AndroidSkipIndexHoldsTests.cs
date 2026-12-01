using System.Collections.Generic;
using System.Linq;
using GdUnit4;
using Refii.AndroidRuntime;
using Refii.Game;
using Refii.Launcher.Core;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// `android_skip_index_rig_props` and `android_skip_index_buildings` (<see cref="GameEntities"/>,
/// GameEntities.SkipHolds.cs) and the skip index's re-parks and phase timers in the walk.
/// </summary>
[TestSuite]
public sealed class AndroidSkipIndexHoldsTests
{
    private static string FileText(string repoPath, [System.Runtime.CompilerServices.CallerFilePath] string source = "") =>
        System.IO.File.ReadAllText(System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(source)!, "../../..", repoPath))).Replace("\r\n", "\n");

    /// <summary>On unless the setting reads false.</summary>
    [TestCase]
    public void TheHoldsAreOnUnlessSetOff()
    {
        var none = new Dictionary<string, string>();
        AssertThat(GameEntities.HoldsSkipIndex(none, GameEntities.RigPropsHoldKey)).IsTrue();
        var off = new Dictionary<string, string> { [GameEntities.RigPropsHoldKey] = "false" };
        AssertThat(GameEntities.HoldsSkipIndex(off, GameEntities.RigPropsHoldKey)).IsFalse();
        AssertThat(GameEntities.HoldsSkipIndex(off, GameEntities.BuildingsHoldKey)).IsTrue();
    }

    /// <summary>Both keys are Tuning rows defaulting to on, with a player's name.</summary>
    [TestCase]
    public void TheKeysAreRegisteredWithTheirDefaultsAndPlayersNames()
    {
        foreach (string key in new[] { GameEntities.RigPropsHoldKey, GameEntities.BuildingsHoldKey })
        {
            RuntimeCVarDefinition? row = RuntimeCVarSet.All.SingleOrDefault(d => d.Name == key);
            AssertThat(row).OverrideFailureMessage(key).IsNotNull();
            AssertThat(row!.DefaultValue).IsEqual("true");
            AssertThat(row.Type).IsEqual(RuntimeCVarType.Bool);
            AssertThat(SettingMetadata.HasExplicit(key)).OverrideFailureMessage(key).IsTrue();
        }
    }

    /// <summary>
    /// All platforms default both holds to on, both hosts apply config overrides, and
    /// the walk's hooks are in place: a held kind is asked on its own cadence, a rigged prop's pose
    /// gate is still asked, and a full-path row parks what its next walk would.
    /// </summary>
    [TestCase]
    public void TheDesktopHoldsNeitherAndTheHooksAreInPlace()
    {
        string partial = FileText("Godot/src/game/GameEntities.SkipHolds.cs");
        AssertThat(partial).Contains("public static bool HoldRigProps = true;");
        AssertThat(partial).Contains("public static bool HoldBuildings = true;");
        AssertThat(partial).Contains("bool inView = _heldGate >= 0 ? _heldGate != 0 : PosedThisTick(address, measurable, rigWorld, nowMs);");
        AssertThat(FileText("Godot/src/game/GameWindow.cs")).Contains("GameEntities.ApplySkipIndexHolds();");

        AssertThat(partial).Contains("_ => Refii.Entities.Engine_EntitySkipIndex.RecheckTicks(kind, ReconcileTicks, StillReconcileScale),");
        AssertThat(partial).Contains("Refii.Entities.Engine_EntitySkipIndex.Kind.RigProp => RigPropRecheckTicks(tag),");
        AssertThat(partial).Contains("Refii.Entities.Engine_EntitySkipIndex.Kind.RigProp => HoldsRigProp(address, tag),");

        string feed = FileText("Godot/src/game/GameEntities.cs");
        AssertThat(feed).Contains("HeldThisWalk(entity.Address, verdict, verdictTag))");
        AssertThat(feed).Contains("Due(address, RecheckFor(kind, tag)) ? HeldDue(kind) : HoldsKind(address, kind, tag);");
        AssertThat(feed).Contains("CountHeldRigProp(entity.Address, verdictTag, haveEye, toWorld, nowMs, ref posed, ref farHeld);");
        AssertThat(feed).Contains("ParkRigProp(entity, parkable, fastRow, writeBones);");
        AssertThat(feed).Contains("ParkAsNextWalk(entity, node!, multiRoute);");
        AssertThat(feed).Contains("BeginRigPropHolds(haveEye, toWorld, nowMs);");

        string server = FileText("Godot/src/game/GameDebugServer.cs");
        AssertThat(server).Contains("[\"rigPropsHeld\"] = GameEntities.LastWalkRigPropsHeld,");
        AssertThat(server).Contains("[\"reparked\"] = GameEntities.LastWalkReparked,");
        AssertThat(server).Contains("[\"rigPropMiss\"] = GameEntities.RigPropMissCounts(),");
    }

    /// <summary>
    /// A settled prop's verdict lasts to its settled-prop check, an unsettled one's (held only out of
    /// view) to the reconcile; both divide the reconcile, so no rigged prop is held across it.
    /// </summary>
    [TestCase]
    public void ARiggedPropIsReaskedOnItsOwnCheck()
    {
        AssertThat(GameEntities.RigPropRecheckTicks(unsettled: false, 30))
            .IsEqual(Refii.Entities.Engine_EntitySkipIndex.RigPropRecheckTicks);
        AssertThat(GameEntities.RigPropRecheckTicks(unsettled: true, 30)).IsEqual(30);
        AssertThat(30 % GameEntities.RigPropRecheckTicks(unsettled: false, 30)).IsEqual(0);
    }

    /// <summary>
    /// An unsettled prop's verdict answers only a walk its pose gate says it is out of view, the gate
    /// asked once (handed to the replay); it is parked only from a row that wrote no bones out of view.
    /// </summary>
    [TestCase]
    public void AnUnsettledPropIsHeldOnlyOutOfView()
    {
        string partial = FileText("Godot/src/game/GameEntities.SkipHolds.cs");
        AssertThat(partial).Contains("if (PosedThisTick(address, _holdEye, rigWorld, _holdNowMs))");
        AssertThat(partial).Contains("_heldGate = 0;");
        AssertThat(partial).Contains(": writeBones ? MissWrote");
        AssertThat(partial).Contains("_holdNowMs - seenMs <= RigHoldMs ? MissInView");
        // Never for a married or batched prop: its own skip answers its next walk.
        AssertThat(partial).Contains("_adoptions.ContainsKey(address) || (_batches?.Contains(address) ?? false) ? MissTwin");
    }

    /// <summary>The walk's debug timers: the setup and tail laps, the sections and the row kinds.</summary>
    [TestCase]
    public void TheWalksTimersAreRecorded()
    {
        string feed = FileText("Godot/src/game/GameEntities.cs");
        foreach (string phase in new[]
                 {
                     "\"ent.setup\"", "\"ent.tail\"", "\"ent.prologue\"", "\"ent.skip\"", "\"ent.clip\"", "\"ent.drawn\"",
                     "\"ent.rest\"", "\"ent.batch\"", "\"ent.afterpose\"", "\"ent.rows.character\"", "\"ent.rows.rigprop\"",
                     "\"ent.rows.changed\"", "\"ent.rows.still\"",
                 })
        {
            AssertThat(feed).OverrideFailureMessage(phase).Contains(phase);
        }

        // "ent.loop" keeps its span (the perf overlay and the dev tab read it): the setup lap has its own clock.
        AssertThat(feed).Contains("long setupFrom = lap;");
        AssertThat(feed).Contains("Refii.Core.Engine_FramePhases.Lap(\"ent.setup\", ref setupFrom);");
    }
}
