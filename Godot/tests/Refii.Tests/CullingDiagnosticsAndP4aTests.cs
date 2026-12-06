using System;
using GdUnit4;
using Godot;
using Refii.Core;
using Refii.Entities;
using Refii.Game;
using Refii.Host;
using Refii.Level;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// Pure-managed unit tests covering Phase C1 (Embree split budgets), Phase C2 (VisibilityOracle
/// category breakdown, Audit query round-trip, Engine_CullingAudit pure classifiers), and Phase C3
/// (P4A multi-handle Engine_StaticWorldRegistry event transitions).
/// </summary>
[TestSuite]
public sealed class CullingDiagnosticsAndP4aTests
{
    private static Plane[] MakeUnitBoxFrustum() =>
        new[]
        {
            new Plane(new Vector3(0f, 0f, 1f), 1f),    // near (+Z <= 1 => z >= -100, etc.)
            new Plane(new Vector3(0f, 0f, -1f), 100f), // far (-Z <= 100)
            new Plane(new Vector3(-1f, 0f, 0f), 20f),
            new Plane(new Vector3(1f, 0f, 0f), 20f),
            new Plane(new Vector3(0f, -1f, 0f), 20f),
            new Plane(new Vector3(0f, 1f, 0f), 20f),
        };

    [TestCase]
    public void VisibilityOracle_UnifiedPoolAnd7CategoriesWorkAcrossPlatforms()
    {
        AssertThat(Engine_VisibilityOracle.MaxSlots).IsEqual(8192);
        AssertThat(Engine_VisibilityOracle.BitWordCount).IsEqual(256);
        AssertThat(Engine_Views.FrozenPrimaryOverride).IsNull();

        // Shadows-only proxies, indirect foliage, and <0.10m tiny specks remain exempt from static Hi-Z hiding.
        AssertThat(Engine_StaticHiZCuller.ShouldExemptFromStaticHiZ("art/buildings/bw/exterior.mdl", new Vector3(10f, 8f, 10f), false, false)).IsFalse();
        AssertThat(Engine_StaticHiZCuller.ShouldExemptFromStaticHiZ("art/props/barrel.mdl", new Vector3(1f, 1f, 1f), isShadowsOnly: true, false)).IsTrue();
        AssertThat(Engine_StaticHiZCuller.ShouldExemptFromStaticHiZ("art/foliage/fern.mdl", new Vector3(1f, 1f, 1f), false, isIndirectFoliage: true)).IsTrue();
        AssertThat(Engine_StaticHiZCuller.ShouldExemptFromStaticHiZ("art/props/cup.mdl", new Vector3(0.2f, 0.2f, 0.2f), false, false)).IsFalse();
        AssertThat(Engine_StaticHiZCuller.ShouldExemptFromStaticHiZ("art/props/pebble.mdl", new Vector3(0.05f, 0.05f, 0.05f), false, false)).IsTrue();

        // Building exteriors (> 15 m guard), building interiors, standard props, and terrain chunks participate in static GPU Hi-Z culling.
        AssertThat(Engine_StaticHiZCuller.ShouldExemptFromStaticHiZ("art/buildings/bw/interior.mdl", new Vector3(8f, 4f, 8f), false, false)).IsFalse();
        AssertThat(Engine_StaticHiZCuller.ShouldExemptFromStaticHiZ("art/props/market_stall.mdl", new Vector3(3f, 2.5f, 2f), false, false)).IsFalse();
        AssertThat(Engine_StaticHiZCuller.ShouldExemptFromStaticHiZ(null, new Vector3(32f, 12f, 32f), false, false, isTerrain: true)).IsFalse();
    }

    [TestCase]
    public void VisibilityOracle_CategoryBreakdownAndAuditQueryRoundTrip()
    {
        Engine_VisibilityOracle.Clear();
        Engine_VisibilityOracle.DeepAuditEnabled = false;
        try
        {
            Plane[] planes = MakeUnitBoxFrustum();
            Engine_VisibilityOracle.SetTestView(0, true, Vector3.Zero, Vector3.Forward, planes);

            int slotChar = Engine_VisibilityOracle.Register(
                Engine_VisibilityOracle.VisibilityCategory.Character,
                new Vector3(0f, 0f, -10f),
                new Vector3(0.5f, 1.0f, 0.5f),
                nearGuardMetres: 2f,
                farDistanceMetres: 40f);
            int slotLight = Engine_VisibilityOracle.Register(
                Engine_VisibilityOracle.VisibilityCategory.Light,
                new Vector3(0f, 0f, -60f),
                new Vector3(1f, 1f, 1f),
                nearGuardMetres: 2f,
                farDistanceMetres: 40f);

            _ = Engine_VisibilityOracle.Query(slotChar);
            _ = Engine_VisibilityOracle.Query(slotLight);

            Engine_VisibilityOracle.CategoryBreakdown[] rows = Engine_VisibilityOracle.GetCategoryBreakdowns();
            AssertThat(rows.Length).IsEqual(7);
            AssertThat(rows[(int)Engine_VisibilityOracle.VisibilityCategory.Character].Total).IsEqual(1);
            AssertThat(rows[(int)Engine_VisibilityOracle.VisibilityCategory.Character].VisibleNear).IsEqual(1);
            AssertThat(rows[(int)Engine_VisibilityOracle.VisibilityCategory.Light].Total).IsEqual(1);
            AssertThat(rows[(int)Engine_VisibilityOracle.VisibilityCategory.Light].VisibleFar).IsEqual(1);
            AssertThat(rows[(int)Engine_VisibilityOracle.VisibilityCategory.Volumetric].Category).IsEqual(Engine_VisibilityOracle.VisibilityCategory.Volumetric);
            AssertThat(rows[(int)Engine_VisibilityOracle.VisibilityCategory.Water].Category).IsEqual(Engine_VisibilityOracle.VisibilityCategory.Water);

            // Audit buffer stays off when DeepAuditEnabled == false
            Span<Engine_VisibilityOracle.GpuQueryBounds> queries = stackalloc Engine_VisibilityOracle.GpuQueryBounds[2];
            queries[0] = new Engine_VisibilityOracle.GpuQueryBounds { CenterX = 1f, HalfX = 0.5f, Radius = 1f };
            queries[1] = new Engine_VisibilityOracle.GpuQueryBounds { CenterX = 5f, HalfX = 0.5f, Radius = 1f };
            Engine_VisibilityOracle.SetAuditQueries(queries);
            AssertThat(Engine_VisibilityOracle.AuditQueryCount).IsEqual(0);

            // Enable DeepAudit -> round-trip query bounds & bitmask readback
            Engine_VisibilityOracle.DeepAuditEnabled = true;
            Engine_VisibilityOracle.SetAuditQueries(queries);
            AssertThat(Engine_VisibilityOracle.AuditQueryCount).IsEqual(2);

            Span<Engine_VisibilityOracle.GpuQueryBounds> copied = stackalloc Engine_VisibilityOracle.GpuQueryBounds[4];
            AssertThat(Engine_VisibilityOracle.CopyAuditQueryBuffer(copied)).IsEqual(2);
            AssertThat(copied[1].CenterX).IsEqual(5f);

            // Slot 0 visible (bit 0 = 1), slot 1 occluded (bit 1 = 0)
            ReadOnlySpan<byte> readback = new byte[] { 0b0000_0001, 0, 0, 0 };
            Engine_VisibilityOracle.SubmitAuditReadback(readback);
            AssertThat(Engine_VisibilityOracle.TryIsAuditSlotOccluded(0, out bool occ0)).IsTrue();
            AssertThat(occ0).IsFalse();
            AssertThat(Engine_VisibilityOracle.TryIsAuditSlotOccluded(1, out bool occ1)).IsTrue();
            AssertThat(occ1).IsTrue();

            Engine_VisibilityOracle.FreezeCamera = true;
            AssertThat(Engine_VisibilityOracle.FreezeCamera).IsTrue();
            Engine_VisibilityOracle.FreezeCamera = false;
        }
        finally
        {
            Engine_VisibilityOracle.DeepAuditEnabled = false;
            Engine_VisibilityOracle.Clear();
        }
    }

    [TestCase]
    public void CullingAudit_ClassifiesDistanceFrustumAndLeakReasons()
    {
        Plane[] planes = MakeUnitBoxFrustum();

        // Distance culled (center at 50m - radius 1m = 49m > range 40 + margin 2)
        int dist = Engine_CullingAudit.ClassifyDistanceAndFrustum(
            new Vector3(0f, 0f, -50f), boundingRadius: 1f, distToEye: 50f,
            visibilityRangeEnd: 40f, visibilityRangeMargin: 2f, frustumPlanes: planes);
        AssertThat(dist).IsEqual(1);

        // Frustum culled (X = +35 outside +-20 plane)
        int frustum = Engine_CullingAudit.ClassifyDistanceAndFrustum(
            new Vector3(35f, 0f, -10f), boundingRadius: 1f, distToEye: 36f,
            visibilityRangeEnd: 0f, visibilityRangeMargin: 0f, frustumPlanes: planes);
        AssertThat(frustum).IsEqual(2);

        // Passed to renderer
        int passed = Engine_CullingAudit.ClassifyDistanceAndFrustum(
            new Vector3(0f, 0f, -10f), boundingRadius: 1f, distToEye: 10f,
            visibilityRangeEnd: 60f, visibilityRangeMargin: 4f, frustumPlanes: planes);
        AssertThat(passed).IsEqual(0);

        AssertThat(Engine_CullingAudit.InferLeakReason(true, false, 2f, true)).IsEqual("Dynamic guest entity");
        AssertThat(Engine_CullingAudit.InferLeakReason(false, true, 42f, true)).IsEqual("Coarse MultiMesh bounds");
        AssertThat(Engine_CullingAudit.InferLeakReason(false, false, 4f, true)).IsEqual("Occluder gap / hole");
        AssertThat(Engine_CullingAudit.InferLeakReason(false, false, 4f, false)).IsEqual("No nearby occluder");
    }

    [TestCase]
    public void StaticWorldRegistry_AppliesAllSparseP4aEventsAndMultiHandleRecords()
    {
        Engine_StaticWorldRegistry.Clear();
        try
        {
            Engine_StaticWorldRegistry.BeginRegion("BWSMarket");

            const uint buildingRec = 0x10010001u;
            const uint alwaysOnRec = 0x10010002u;
            const uint toggleLayer = 0xAA000001u;
            const uint alwaysOnLayer = 0xAA000002u;

            // Register exterior + interior handles under the same building .save record hash
            Engine_StaticWorldRegistry.RegisterAlwaysOnLayer(alwaysOnLayer);
            Engine_StaticWorldRegistry.RegisterStaticSingle(buildingRec, node: null, layerHash: toggleLayer);
            Engine_StaticWorldRegistry.RegisterStaticSingle(buildingRec, node: null, layerHash: toggleLayer);
            Engine_StaticWorldRegistry.RegisterStaticSingle(alwaysOnRec, node: null, layerHash: alwaysOnLayer);

            AssertThat(Engine_StaticWorldRegistry.TryGetHandles(buildingRec, out var handles)).IsTrue();
            AssertThat(handles.Count).IsEqual(2);
            AssertThat(Engine_StaticWorldRegistry.IsRecordHidden(buildingRec)).IsFalse();

            int oneBits = BitConverter.SingleToInt32Bits(1.0f);
            int zeroBits = BitConverter.SingleToInt32Bits(0.0f);

            // 1. Deactivate toggleLayer (hides building) & try deactivating alwaysOnLayer (must stay visible!)
            var evs = new[]
            {
                new HostBridge.StaticWorldEvent
                {
                    Kind = (byte)HostBridge.StaticWorldEventKind.LayerStateChanged,
                    Flags = 0,
                    Param0 = toggleLayer,
                },
                new HostBridge.StaticWorldEvent
                {
                    Kind = (byte)HostBridge.StaticWorldEventKind.LayerStateChanged,
                    Flags = 0,
                    Param0 = alwaysOnLayer,
                },
            };
            AssertThat(Engine_StaticWorldRegistry.ApplyEvents(evs)).IsEqual(2);
            AssertThat(Engine_StaticWorldRegistry.IsRecordHidden(buildingRec)).IsTrue();
            AssertThat(Engine_StaticWorldRegistry.IsRecordHidden(alwaysOnRec)).IsFalse();

            // 2. Mark destroyed while layer is hidden; reactivate layer -> still hidden until DeadEntityChanged(restored)
            Engine_StaticWorldRegistry.ApplyEvents(new[]
            {
                new HostBridge.StaticWorldEvent
                {
                    Kind = (byte)HostBridge.StaticWorldEventKind.DeadEntityChanged,
                    Flags = 1,
                    RecordUid = 0x5566778800000001ul,
                    RecordHash = buildingRec,
                },
                new HostBridge.StaticWorldEvent
                {
                    Kind = (byte)HostBridge.StaticWorldEventKind.LayerStateChanged,
                    Flags = 1,
                    Param0 = toggleLayer,
                },
            });
            AssertThat(Engine_StaticWorldRegistry.IsRecordHidden(buildingRec)).IsTrue();

            Engine_StaticWorldRegistry.ApplyEvents(new[]
            {
                new HostBridge.StaticWorldEvent
                {
                    Kind = (byte)HostBridge.StaticWorldEventKind.DeadEntityChanged,
                    Flags = 0,
                    RecordUid = 0x5566778800000001ul,
                    RecordHash = buildingRec,
                },
            });
            AssertThat(Engine_StaticWorldRegistry.IsRecordHidden(buildingRec)).IsFalse();

            // 3. StaticAppearanceChanged: highlight + alpha=0 hides, alpha=1 restores
            Engine_StaticWorldRegistry.ApplyEvents(new[]
            {
                new HostBridge.StaticWorldEvent
                {
                    Kind = (byte)HostBridge.StaticWorldEventKind.StaticAppearanceChanged,
                    Flags = (byte)HostBridge.EntityAppearance.DrawableFlag,
                    RecordHash = buildingRec,
                    Param0 = 0x112233FFu,
                    Param1 = unchecked((uint)oneBits),
                    Param2 = unchecked((uint)oneBits),
                    Param3 = unchecked((uint)oneBits),
                    Param4 = 0xFFFFFFFFu,
                },
            });
            AssertThat(Engine_StaticWorldRegistry.IsRecordHidden(buildingRec)).IsFalse();
            AssertThat(Engine_StaticWorldRegistry.GetActiveHighlight(buildingRec)).IsEqual(0x112233FFu);

            Engine_StaticWorldRegistry.ApplyEvents(new[]
            {
                new HostBridge.StaticWorldEvent
                {
                    Kind = (byte)HostBridge.StaticWorldEventKind.StaticAppearanceChanged,
                    Flags = (byte)HostBridge.EntityAppearance.DrawableFlag,
                    RecordHash = buildingRec,
                    Param0 = 0x000000FFu,
                    Param1 = unchecked((uint)zeroBits),
                    Param2 = unchecked((uint)oneBits),
                    Param3 = unchecked((uint)oneBits),
                    Param4 = 0xFFFFFFFFu,
                },
            });
            AssertThat(Engine_StaticWorldRegistry.IsRecordHidden(buildingRec)).IsTrue();
            AssertThat(Engine_StaticWorldRegistry.GetActiveHighlight(buildingRec)).IsEqual(0x000000FFu);

            // 4. EntityBecameDynamic permanently hides static slot & ends VFS ownership
            Engine_StaticWorldRegistry.ApplyEvents(new[]
            {
                new HostBridge.StaticWorldEvent
                {
                    Kind = (byte)HostBridge.StaticWorldEventKind.EntityBecameDynamic,
                    EntityAddr = 0x42001234u,
                    RecordUid = 0x0000000010010002ul,
                    RecordHash = alwaysOnRec,
                },
            });
            AssertThat(Engine_StaticWorldRegistry.IsOwnedByStaticWorld(alwaysOnRec)).IsFalse();
            AssertThat(Engine_StaticWorldRegistry.IsRecordHidden(alwaysOnRec)).IsTrue();

            Engine_StaticWorldRegistry.Stats stats = Engine_StaticWorldRegistry.GetStats();
            AssertThat(stats.TrackedRecords).IsEqual(2);
            AssertThat(stats.DynamicPromotions).IsEqual(1);
            AssertThat(stats.EventsApplied).IsEqual(8L);
        }
        finally
        {
            Engine_StaticWorldRegistry.Clear();
        }
    }

    [TestCase]
    public void CullingAudit_BoxFiltersDebugNodeExclusionAndInputIsolationWork()
    {
        AssertThat(Engine_CullingAudit.IsDebugOverlayNodeName("DebugFreezeFreeCam")).IsTrue();
        AssertThat(Engine_CullingAudit.IsDebugOverlayNodeName("DebugCullingLeakBoxes")).IsTrue();
        AssertThat(Engine_CullingAudit.IsDebugOverlayNodeName("CullingAuditFreeCamInput")).IsTrue();
        AssertThat(Engine_CullingAudit.IsDebugOverlayNodeName("BowerstoneTownhouse")).IsFalse();

        float prevRange = Engine_CullingAudit.BoxRangeMetres;
        try
        {
            Engine_CullingAudit.BoxRangeMetres = 1f;
            AssertThat(Engine_CullingAudit.BoxRangeMetres).IsEqual(5.0f);
            Engine_CullingAudit.BoxRangeMetres = 20f;
            AssertThat(Engine_CullingAudit.BoxRangeMetres).IsEqual(20.0f);
            Engine_CullingAudit.BoxRangeMetres = 999f;
            AssertThat(Engine_CullingAudit.BoxRangeMetres).IsEqual(300.0f);

            Engine_CullingAudit.DeepAuditEnabled = true;
            Engine_CullingAudit.DeepAuditEnabled = false;
            AssertThat(Engine_CullingAudit.GetReport().Summary.TotalNodes).IsEqual(0);
        }
        finally
        {
            Engine_CullingAudit.BoxRangeMetres = prevRange;
            Engine_CullingAudit.Clear();
        }

        // GameInput blocks hero control when FreezeFreeCamActive is active even when dev menu is pinned
        AssertThat(GameInput.ShouldBlockGuestInput(devMenuBlocks: false, photoModeActive: false, freezeFreeCamActive: true)).IsTrue();
        AssertThat(GameInput.ShouldBlockGuestInput(devMenuBlocks: false, photoModeActive: false, freezeFreeCamActive: false)).IsFalse();
    }

    [TestCase]
    public void PhaseF_SkyRadianceThrottleAndHostEntityWalkNonBlockingDeferral()
    {
        Vector3 sun0 = new Vector3(0.2f, 0.9f, 0.3f).Normalized();
        Vector3 tinyMoveSun = new Basis(Vector3.Right, Mathf.DegToRad(0.05f)) * sun0;
        Vector3 bigMoveSun = new Basis(Vector3.Right, Mathf.DegToRad(0.5f)) * sun0;

        // First publish & horizon change always refresh
        AssertThat(Refii.Level.Engine_SkyGlobals.ShouldRefreshRadiance(
            initialized: false, 100f, 100f, sun0, sun0, 0.0, radianceKnownUnread: false)).IsTrue();
        AssertThat(Refii.Level.Engine_SkyGlobals.ShouldRefreshRadiance(
            initialized: true, 100f, 120f, sun0, sun0, 0.05, radianceKnownUnread: true)).IsTrue();

        // When radianceKnownUnread is true, same horizon skips rebuilds
        AssertThat(Refii.Level.Engine_SkyGlobals.ShouldRefreshRadiance(
            initialized: true, 100f, 100f, sun0, bigMoveSun, 5.0, radianceKnownUnread: true)).IsFalse();

        // When radiance may be read (volumetric_fog=true), tiny sub-0.25 deg tick skips until >= 0.25 deg or >= 1.0 s
        AssertThat(Refii.Level.Engine_SkyGlobals.ShouldRefreshRadiance(
            initialized: true, 100f, 100f, sun0, tinyMoveSun, 0.1, radianceKnownUnread: false)).IsFalse();
        AssertThat(Refii.Level.Engine_SkyGlobals.ShouldRefreshRadiance(
            initialized: true, 100f, 100f, sun0, bigMoveSun, 0.1, radianceKnownUnread: false)).IsTrue();
        AssertThat(Refii.Level.Engine_SkyGlobals.ShouldRefreshRadiance(
            initialized: true, 100f, 100f, sun0, tinyMoveSun, 1.05, radianceKnownUnread: false)).IsTrue();

        // Legacy HostEntityWalk retired in P4.2 in favor of 144-byte seqlocked EntityDelta stream
        AssertThat(System.IO.File.Exists(System.IO.Path.Combine(RepoSourceHelper.RepoRoot, "Godot", "src", "host", "HostEntityWalk.cs"))).IsFalse();
        AssertThat(System.Runtime.InteropServices.Marshal.SizeOf<HostBridge.EntityDelta>()).IsEqual(144);
    }

    [TestCase]
    public void P4a_PreArmDynamicSnapshotDoesNotHideStaticBuildings_UntilEntityBecameDynamic()
    {
        Engine_StaticWorldRegistry.Clear();
        try
        {
            const uint buildingRec = 0xB01D0001u;
            Engine_StaticWorldRegistry.BeginRegion("BowerstoneMarket");
            Engine_StaticWorldRegistry.RegisterStaticSingle(buildingRec, node: null, layerHash: 0u);

            // While owned by static world, dynamic GameEntities creation must defer (not promote)
            AssertThat(Engine_StaticWorldRegistry.IsOwnedByStaticWorld(buildingRec)).IsTrue();
            AssertThat(Engine_StaticWorldRegistry.IsRecordHidden(buildingRec)).IsFalse();
            AssertThat(Engine_StaticWorldRegistry.ShouldDeferDynamicCreation(buildingRec, isPrincipal: false)).IsTrue();
            AssertThat(Engine_StaticWorldRegistry.ShouldDeferDynamicCreation(buildingRec, isPrincipal: true)).IsFalse();

            // Static world stays unpromoted until C++ explicitly emits EntityBecameDynamic
            Engine_StaticWorldRegistry.ApplyEvents(new[]
            {
                new HostBridge.StaticWorldEvent
                {
                    Kind = (byte)HostBridge.StaticWorldEventKind.EntityBecameDynamic,
                    EntityAddr = 0x42009999u,
                    RecordUid = 0x0000000010019999ul,
                    RecordHash = buildingRec,
                },
            });
            AssertThat(Engine_StaticWorldRegistry.IsOwnedByStaticWorld(buildingRec)).IsFalse();
            AssertThat(Engine_StaticWorldRegistry.IsRecordHidden(buildingRec)).IsTrue();
            AssertThat(Engine_StaticWorldRegistry.ShouldDeferDynamicCreation(buildingRec, isPrincipal: false)).IsFalse();
        }
        finally
        {
            Engine_StaticWorldRegistry.Clear();
        }
    }

    [TestCase]
    public void HiZSplitViewSlotToggle_ClearsView1AndRespectsMayClaimViewSlot()
    {
        // Headless unit tests have no split SubViewport/Camera3D built (Engine_Views.Open is false),
        // so SplitDrawn mirrors Open && drawn; verify both the slot-claim truth table and the
        // headless Open-gated SetDrawn safety guard without invoking unmanaged Godot APIs.
        AssertThat(Engine_Views.MayClaimViewSlot(splitCamera: true, splitDrawn: true)).IsTrue();
        AssertThat(Engine_Views.MayClaimViewSlot(splitCamera: false, splitDrawn: true)).IsFalse();
        AssertThat(Engine_Views.MayClaimViewSlot(splitCamera: false, splitDrawn: false)).IsTrue();
        AssertThat(Engine_Views.MayClaimViewSlot(splitCamera: true, splitDrawn: false)).IsFalse();

        bool previousDrawn = Engine_Views.SplitDrawn;
        try
        {
            Engine_Views.SetDrawn(true);
            AssertThat(Engine_Views.SplitDrawn).IsEqual(Engine_Views.Open);

            Engine_Views.SetDrawn(false);
            AssertThat(Engine_Views.SplitDrawn).IsFalse();
        }
        finally
        {
            Engine_Views.SetDrawn(previousDrawn);
        }

        string oracleSrc = RepoSourceHelper.ReadGodotFile("src/Engine/core/Engine_VisibilityOracle.cs");
        AssertThat(oracleSrc.Contains("if (!Views[1].Active)", StringComparison.Ordinal)).IsTrue();
        AssertThat(oracleSrc.Contains("HasReadbackForView[1] = false;", StringComparison.Ordinal)).IsTrue();
        AssertThat(oracleSrc.Contains("HasPendingEvalForView[1] = false;", StringComparison.Ordinal)).IsTrue();

        string hizSrc = RepoSourceHelper.ReadGodotFile("src/Engine/Lighting/Engine_HiZPyramidEffect.cs");
        AssertThat(hizSrc.Contains("Engine_Views.MayClaimViewSlot(SplitCamera, Engine_Views.SplitDrawn)", StringComparison.Ordinal)).IsTrue();
    }
}
