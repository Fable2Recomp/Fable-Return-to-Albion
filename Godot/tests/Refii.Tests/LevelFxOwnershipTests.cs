using System;
using GdUnit4;
using Godot;
using Refii.Entities;
using Refii.Game;
using Refii.Host;
using Refii.Level;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// Headless unit tests for single-authority FX ownership between <see cref="Engine_LevelFx"/>
/// and <see cref="GameFx"/>: exact <c>HostRecordHash</c> matching, Bowerstone streetlight
/// static-to-dynamic promotion handoff, Wraithmarsh/Ritual Cave zero-draw suppression,
/// day/night light sync, and dual-flag static-world transitions.
/// </summary>
[TestSuite]
public sealed class LevelFxOwnershipTests
{
    private const uint LampFlameHash = 0xB873C3D9u;
    private const uint CandleFlameHash = 0x6E4BB265u;
    private const uint FireballBurnHash = 0xDEADBEEFu;
    private const uint CarriedTorchTemplateHash = 0x12345678u;

    [TestCase]
    public void ResolveOwnership_EnforcesSingleAuthorityMatrixAndRaceHandoff()
    {
        const uint streetlightRec = 0x4267ACF3u;
        const uint marketStallRec = 0x7A0307A1u;
        var streetPos = new Vector3(-137.84f, 43.30f, 256.12f);
        var stallPos = new Vector3(-134.20f, 41.40f, 251.30f);

        Engine_LevelFx.ClearLevelFx();
        try
        {
            Engine_LevelFx.RegisterHostOwnedPlacementForTest(
                streetlightRec, LampFlameHash, streetPos, initialActive: true, suppressGuestWhenInactive: false);
            Engine_LevelFx.RegisterHostOwnedPlacementForTest(
                marketStallRec, LampFlameHash, stallPos, initialActive: true, suppressGuestWhenInactive: false);

            // 1. Frame-1 static state: host owns it, guest stays non-destructively muted.
            AssertThat(Engine_LevelFx.ResolveOwnership(
                streetlightRec, LampFlameHash, hasWorldOrigin: true, streetPos,
                GameFx.HostOwnedLevelFxMatchRadiusMetres, targetIsDynamic: false))
                .IsEqual(Engine_LevelFx.LevelFxOwnership.HostOwned);

            // 2. Non-authored runtime FX (e.g. Fireball burn) on a static prop -> GuestOwned.
            AssertThat(Engine_LevelFx.ResolveOwnership(
                marketStallRec, FireballBurnHash, hasWorldOrigin: true, stallPos,
                GameFx.HostOwnedLevelFxMatchRadiusMetres, targetIsDynamic: false))
                .IsEqual(Engine_LevelFx.LevelFxOwnership.GuestOwned);

            // 3. Carried torch at 0.0 m from a static lamp -> GuestOwned.
            AssertThat(Engine_LevelFx.ResolveOwnership(
                CarriedTorchTemplateHash, LampFlameHash, hasWorldOrigin: true, stallPos,
                GameFx.HostOwnedLevelFxMatchRadiusMetres, targetIsDynamic: true))
                .IsEqual(Engine_LevelFx.LevelFxOwnership.GuestOwned);

            // 4. Bowerstone race-condition regression: EntityBecameDynamic promotes streetlightRec
            // one tick after Frame 1 -> OwnershipGeneration bumps and ownership flips cleanly to
            // HandedOffToDynamic so GameFx un-mutes its preserved handle.
            int genBeforePromote = Engine_LevelFx.OwnershipGeneration;
            Engine_LevelFx.SyncRecordStaticWorldState(
                streetlightRec, promotedToDynamic: true, hiddenByWorldState: false);
            AssertThat(Engine_LevelFx.OwnershipGeneration > genBeforePromote).IsTrue();
            AssertThat(Engine_LevelFx.ResolveOwnership(
                streetlightRec, LampFlameHash, hasWorldOrigin: true, streetPos,
                GameFx.HostOwnedLevelFxMatchRadiusMetres, targetIsDynamic: false))
                .IsEqual(Engine_LevelFx.LevelFxOwnership.HandedOffToDynamic);

            // Spatial fallback with hostRecordHash=0u also stops claiming the promoted streetlight
            // while still claiming the nearby static market stall.
            AssertThat(Engine_LevelFx.ResolveOwnership(
                0u, LampFlameHash, hasWorldOrigin: true, streetPos,
                GameFx.HostOwnedLevelFxMatchRadiusMetres, targetIsDynamic: false))
                .IsEqual(Engine_LevelFx.LevelFxOwnership.GuestOwned);
            AssertThat(Engine_LevelFx.ResolveOwnership(
                0u, LampFlameHash, hasWorldOrigin: true, stallPos,
                GameFx.HostOwnedLevelFxMatchRadiusMetres, targetIsDynamic: false))
                .IsEqual(Engine_LevelFx.LevelFxOwnership.HostOwned);

            // 5. Destroyed / layer-hidden record overrides promotion so neither host nor guest draws.
            Engine_LevelFx.SyncRecordStaticWorldState(
                streetlightRec, promotedToDynamic: true, hiddenByWorldState: true);
            AssertThat(Engine_LevelFx.ResolveOwnership(
                streetlightRec, LampFlameHash, hasWorldOrigin: true, streetPos,
                GameFx.HostOwnedLevelFxMatchRadiusMetres, targetIsDynamic: true))
                .IsEqual(Engine_LevelFx.LevelFxOwnership.HostOwned);
        }
        finally
        {
            Engine_LevelFx.ClearLevelFx();
        }
    }

    [TestCase]
    public void ZeroDrawSuppressedFixture_IgnoresLightActiveAndPromotionOverrides()
    {
        const uint wraithCandleRec = 0x67227D85u;
        var pos = new Vector3(-371.236f, 42.900f, 270.682f);

        Engine_LevelFx.ClearLevelFx();
        try
        {
            Engine_LevelFx.RegisterHostOwnedPlacementForTest(
                wraithCandleRec, CandleFlameHash, pos, initialActive: false, suppressGuestWhenInactive: true);

            // Moonlight light turning active must NOT re-enable a zero-draw suppressed flame.
            Engine_LevelFx.SetRecordLightActive(wraithCandleRec, true);
            AssertThat(Engine_LevelFx.ComputeLevelFxVisible(
                initialActive: false,
                scriptActiveOverride: null,
                lightActiveOverride: null,
                hiddenByWorldState: false,
                promotedToDynamic: false,
                frozenHidden: false)).IsFalse();

            // Even if promoted dynamic, SuppressGuestWhenInactive keeps it HostOwned (muted & hidden).
            Engine_LevelFx.SyncRecordStaticWorldState(
                wraithCandleRec, promotedToDynamic: true, hiddenByWorldState: false);
            AssertThat(Engine_LevelFx.ResolveOwnership(
                wraithCandleRec, CandleFlameHash, hasWorldOrigin: true, pos,
                GameFx.HostOwnedLevelFxMatchRadiusMetres, targetIsDynamic: true))
                .IsEqual(Engine_LevelFx.LevelFxOwnership.HostOwned);

            // Explicit script activation enables it (or hands off when promoted).
            Engine_LevelFx.SetRecordFxActive(wraithCandleRec, true);
            AssertThat(Engine_LevelFx.ResolveOwnership(
                wraithCandleRec, CandleFlameHash, hasWorldOrigin: true, pos,
                GameFx.HostOwnedLevelFxMatchRadiusMetres, targetIsDynamic: true))
                .IsEqual(Engine_LevelFx.LevelFxOwnership.HandedOffToDynamic);
        }
        finally
        {
            Engine_LevelFx.ClearLevelFx();
        }
    }

    [TestCase]
    public void VisibleStaticLamp_DayNightLightToggleControlsHostFxAndVisibility()
    {
        const uint lampRec = 0x7A0307A1u;
        var pos = new Vector3(-134.2f, 41.4f, 251.3f);

        Engine_LevelFx.ClearLevelFx();
        try
        {
            Engine_LevelFx.RegisterHostOwnedPlacementForTest(
                lampRec, LampFlameHash, pos, initialActive: true, suppressGuestWhenInactive: false);

            int gen0 = Engine_LevelFx.OwnershipGeneration;
            Engine_LevelFx.SetRecordLightActive(lampRec, false);
            AssertThat(Engine_LevelFx.OwnershipGeneration > gen0).IsTrue();

            AssertThat(Engine_LevelFx.ComputeLevelFxVisible(
                initialActive: true,
                scriptActiveOverride: null,
                lightActiveOverride: false,
                hiddenByWorldState: false,
                promotedToDynamic: false,
                frozenHidden: false)).IsFalse();

            // Explicit script override takes precedence over light override.
            AssertThat(Engine_LevelFx.ComputeLevelFxVisible(
                initialActive: true,
                scriptActiveOverride: true,
                lightActiveOverride: false,
                hiddenByWorldState: false,
                promotedToDynamic: false,
                frozenHidden: false)).IsTrue();

            // Dawn -> dusk re-light flips host visibility back on.
            AssertThat(Engine_LevelFx.ComputeLevelFxVisible(
                initialActive: true,
                scriptActiveOverride: null,
                lightActiveOverride: true,
                hiddenByWorldState: false,
                promotedToDynamic: false,
                frozenHidden: false)).IsTrue();
        }
        finally
        {
            Engine_LevelFx.ClearLevelFx();
        }
    }

    [TestCase]
    public void StaticWorldRegistry_DualFlagTransitionPropagatesToLevelFx()
    {
        const uint streetlightRec = 0x4267ACF3u;
        const uint layerHash = 0x11223344u;
        var pos = new Vector3(-137.84f, 43.30f, 256.12f);

        Engine_StaticWorldRegistry.Clear();
        Engine_LevelFx.ClearLevelFx();
        try
        {
            Engine_StaticWorldRegistry.BeginRegion("BWSMarket");
            Engine_StaticWorldRegistry.RegisterStaticSingle(
                streetlightRec, node: null, layerHash: layerHash, standing: Transform3D.Identity);
            Engine_LevelFx.RegisterHostOwnedPlacementForTest(
                streetlightRec, LampFlameHash, pos, initialActive: true, suppressGuestWhenInactive: false);

            // 1. Deactivate layer -> record is hidden by world state (HostOwned, not promoted).
            Engine_StaticWorldRegistry.NotifyLayerStateChanged(layerHash, active: false);
            AssertThat(Engine_StaticWorldRegistry.IsHiddenByWorldState(streetlightRec)).IsTrue();
            AssertThat(Engine_StaticWorldRegistry.IsPromotedDynamic(streetlightRec)).IsFalse();
            AssertThat(Engine_LevelFx.ResolveOwnership(
                streetlightRec, LampFlameHash, hasWorldOrigin: true, pos,
                GameFx.HostOwnedLevelFxMatchRadiusMetres, targetIsDynamic: false))
                .IsEqual(Engine_LevelFx.LevelFxOwnership.HostOwned);

            // 2. While layer is off, EntityBecameDynamic arrives (combined shouldHide stays true).
            Engine_StaticWorldRegistry.ApplyEvents(new HostBridge.StaticWorldEvent[]
            {
                new()
                {
                    Kind = (byte)HostBridge.StaticWorldEventKind.EntityBecameDynamic,
                    RecordHash = streetlightRec,
                },
            });
            AssertThat(Engine_StaticWorldRegistry.IsPromotedDynamic(streetlightRec)).IsTrue();
            AssertThat(Engine_StaticWorldRegistry.IsHiddenByWorldState(streetlightRec)).IsTrue();

            // 3. Re-activate layer -> hiddenByWorldState clears and promotedToDynamic immediately
            // hands FX off to GameFx without being swallowed by stale state.
            Engine_StaticWorldRegistry.NotifyLayerStateChanged(layerHash, active: true);
            AssertThat(Engine_StaticWorldRegistry.IsHiddenByWorldState(streetlightRec)).IsFalse();
            AssertThat(Engine_LevelFx.ResolveOwnership(
                streetlightRec, LampFlameHash, hasWorldOrigin: true, pos,
                GameFx.HostOwnedLevelFxMatchRadiusMetres, targetIsDynamic: true))
                .IsEqual(Engine_LevelFx.LevelFxOwnership.HandedOffToDynamic);
        }
        finally
        {
            Engine_LevelFx.ClearLevelFx();
            Engine_StaticWorldRegistry.Clear();
        }
    }
}
