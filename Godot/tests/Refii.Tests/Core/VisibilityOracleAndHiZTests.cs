using GdUnit4;
using Godot;
using Refii.Core;
using Refii.Fx;
using Refii.Game;
using Refii.Level;
using Refii.Lighting;
using static GdUnit4.Assertions;

namespace Refii.Tests.Core;

[TestSuite]
public class VisibilityOracleAndHiZTests
{
    private static Plane[] FrontViewFrustum() =>
        new[]
        {
            new Plane(new Vector3(0, 0, 1), -0.05f),   // Near
            new Plane(new Vector3(0, 0, -1), 100.0f),  // Far
            new Plane(new Vector3(-1, 0, 0), 30.0f),   // Left
            new Plane(new Vector3(1, 0, 0), 30.0f),    // Right
            new Plane(new Vector3(0, -1, 0), 20.0f),   // Bottom
            new Plane(new Vector3(0, 1, 0), 20.0f),    // Top
        };

    [TestCase]
    public void HiZReversedZMath_ReducesWithMinAndTestsNearestGreaterOrEqualFarthest()
    {
        // Pyramid caps at 512 x 256 (10 mip levels down to 1 x 1) for 1080p render size.
        (Vector2I size, int mips) = Engine_HiZPyramidEffect.ResolvePyramidDimensions(new Vector2I(1920, 1080));
        AssertThat(size).IsEqual(new Vector2I(512, 256));
        AssertThat(mips).IsEqual(10); // 512->256->128->64->32->16->8->4->2->1

        // Reversed-Z: near = 1.0, far = 0.0. Conservative farthest depth in tile is min().
        float tileFarthest = Engine_VisibilityOracle.ConservativeMinDepth(0.85f, 0.72f, 0.60f, 0.90f);
        AssertThat(tileFarthest).IsEqual(0.60f);

        // Object closer than farthest tile occluder (larger Z) is visible.
        AssertThat(Engine_VisibilityOracle.IsReversedZVisible(zNearest: 0.65f, hizFarthest: tileFarthest)).IsTrue();
        // Equal within epsilon is visible.
        AssertThat(Engine_VisibilityOracle.IsReversedZVisible(zNearest: 0.60f, hizFarthest: tileFarthest)).IsTrue();
        // Behind all occluders in tile (smaller Z) is occluded.
        AssertThat(Engine_VisibilityOracle.IsReversedZVisible(zNearest: 0.55f, hizFarthest: tileFarthest)).IsFalse();
    }

    [TestCase]
    public void VisibilityOracle_Enforces5FrameSleep0FrameWakeRapidTurnBypassAndNearGuard()
    {
        Engine_VisibilityOracle.Clear();
        try
        {
            Plane[] frustum = FrontViewFrustum();
            Engine_VisibilityOracle.SetTestView(0, active: true, Vector3.Zero, Vector3.Forward, frustum);

            // Far NPC at z = -20 (outside 5m near guard)
            int farNpc = Engine_VisibilityOracle.Register(
                Engine_VisibilityOracle.VisibilityCategory.Character,
                new Vector3(0f, 1f, -20f),
                new Vector3(0.85f, 1.25f, 0.85f),
                nearGuardMetres: 5.0f,
                farDistanceMetres: 40.0f);

            // Near NPC / light at z = -4 (inside 5m near guard)
            int nearNpc = Engine_VisibilityOracle.Register(
                Engine_VisibilityOracle.VisibilityCategory.Character,
                new Vector3(0f, 1f, -4f),
                new Vector3(0.85f, 1.25f, 0.85f),
                nearGuardMetres: 5.0f,
                farDistanceMetres: 40.0f);

            var allHiddenBits = new uint[Engine_VisibilityOracle.BitWordCount];

            // Frames 1..4 occluded -> STILL visible (hysteresis sleep threshold = 5)
            for (int f = 1; f < Engine_VisibilityOracle.SleepAfterFrames; f++)
            {
                Engine_VisibilityOracle.SetTestView(0, active: true, Vector3.Zero, Vector3.Forward, frustum);
                Engine_VisibilityOracle.PublishGpuReadback(0, allHiddenBits, 1);
                AssertThat(Engine_VisibilityOracle.Query(farNpc, out _))
                    .IsNotEqual(Engine_VisibilityOracle.VisibilityTier.Occluded);
            }

            // Frame 5 occluded -> transitions to Occluded
            Engine_VisibilityOracle.SetTestView(0, active: true, Vector3.Zero, Vector3.Forward, frustum);
            Engine_VisibilityOracle.PublishGpuReadback(0, allHiddenBits, 1);
            AssertThat(Engine_VisibilityOracle.Query(farNpc, out _))
                .IsEqual(Engine_VisibilityOracle.VisibilityTier.Occluded);

            // Near-guard entity was NEVER put to sleep even after 5 hidden GPU frames
            AssertThat(Engine_VisibilityOracle.Query(nearNpc, out _))
                .IsEqual(Engine_VisibilityOracle.VisibilityTier.VisibleNear);

            // Occluded light budget helper reports true when behind wall
            AssertThat(Engine_LightShadowBudget.IsFixtureOccludedByOracle(farNpc)).IsTrue();
            AssertThat(Engine_LightShadowBudget.IsFixtureOccludedByOracle(nearNpc)).IsFalse();

            // 0-frame instant wake-up when GPU bit flips back to visible
            var wakeBits = new uint[Engine_VisibilityOracle.BitWordCount];
            wakeBits[farNpc >> 5] |= 1u << (farNpc & 31);
            Engine_VisibilityOracle.SetTestView(0, active: true, Vector3.Zero, Vector3.Forward, frustum);
            Engine_VisibilityOracle.PublishGpuReadback(0, wakeBits, 1);
            AssertThat(Engine_VisibilityOracle.Query(farNpc, out bool justWokeUp))
                .IsEqual(Engine_VisibilityOracle.VisibilityTier.VisibleNear);
            AssertThat(justWokeUp).IsTrue();

            // Put back to sleep for 5 frames, then test rapid-turn (> 12 deg) immediate bypass
            for (int f = 0; f < Engine_VisibilityOracle.SleepAfterFrames; f++)
            {
                Engine_VisibilityOracle.SetTestView(0, active: true, Vector3.Zero, Vector3.Forward, frustum);
                Engine_VisibilityOracle.PublishGpuReadback(0, allHiddenBits, 1);
            }
            AssertThat(Engine_VisibilityOracle.Query(farNpc, out _))
                .IsEqual(Engine_VisibilityOracle.VisibilityTier.Occluded);

            // Rotate 25 degrees in one frame -> triggers rapid-turn bypass immediately
            Vector3 turnedFwd = new Vector3(Mathf.Sin(Mathf.DegToRad(25f)), 0f, -Mathf.Cos(Mathf.DegToRad(25f))).Normalized();
            Engine_VisibilityOracle.SetTestView(0, active: true, Vector3.Zero, turnedFwd, frustum);
            AssertThat(Engine_VisibilityOracle.IsHiZBypassed).IsTrue();
            AssertThat(Engine_VisibilityOracle.Query(farNpc, out bool wakeOnTurn))
                .IsEqual(Engine_VisibilityOracle.VisibilityTier.VisibleNear);
            AssertThat(wakeOnTurn).IsTrue();
        }
        finally
        {
            Engine_VisibilityOracle.Clear();
        }
    }

    [TestCase]
    public void VisibilityOracle_SplitScreenUnionPreventsFalseOcclusionInPlayerTwoView()
    {
        Engine_VisibilityOracle.Clear();
        try
        {
            Plane[] frustum = FrontViewFrustum();
            Engine_VisibilityOracle.SetTestView(0, active: true, Vector3.Zero, Vector3.Forward, frustum);
            Engine_VisibilityOracle.SetTestView(1, active: true, new Vector3(2f, 0f, 0f), Vector3.Forward, frustum);

            int slot = Engine_VisibilityOracle.Register(
                Engine_VisibilityOracle.VisibilityCategory.Character,
                new Vector3(0f, 1f, -20f),
                new Vector3(0.85f, 1.25f, 0.85f),
                nearGuardMetres: 5.0f,
                farDistanceMetres: 40.0f);

            var p1Hidden = new uint[Engine_VisibilityOracle.BitWordCount];
            var p2Visible = new uint[Engine_VisibilityOracle.BitWordCount];
            p2Visible[slot >> 5] |= 1u << (slot & 31);

            for (int f = 0; f < 6; f++)
            {
                Engine_VisibilityOracle.SetTestView(0, active: true, Vector3.Zero, Vector3.Forward, frustum);
                Engine_VisibilityOracle.SetTestView(1, active: true, new Vector3(2f, 0f, 0f), Vector3.Forward, frustum);
                Engine_VisibilityOracle.PublishGpuReadback(0, p1Hidden, 2);
                Engine_VisibilityOracle.PublishGpuReadback(1, p2Visible, 2);
            }

            // Visible to Player 2 -> never culled globally
            AssertThat(Engine_VisibilityOracle.Query(slot, out _))
                .IsNotEqual(Engine_VisibilityOracle.VisibilityTier.Occluded);
        }
        finally
        {
            Engine_VisibilityOracle.Clear();
        }
    }

    [TestCase]
    public void VisibilityOracle_ShadowBleedUpdatesAt8HzWithin18mOutdoorsOnly()
    {
        Engine_VisibilityOracle.Clear();
        try
        {
            Plane[] frustum = FrontViewFrustum();
            Engine_VisibilityOracle.SetTestView(0, active: true, Vector3.Zero, Vector3.Forward, frustum, timeStepSec: 1.0);

            int nearWallNpc = Engine_VisibilityOracle.Register(
                Engine_VisibilityOracle.VisibilityCategory.Character,
                new Vector3(0f, 1f, -15f),
                new Vector3(0.85f, 1.25f, 0.85f));
            int farAwayNpc = Engine_VisibilityOracle.Register(
                Engine_VisibilityOracle.VisibilityCategory.Character,
                new Vector3(0f, 1f, -25f),
                new Vector3(0.85f, 1.25f, 0.85f));

            // Indoors: shadow-bleed never triggers
            AssertThat(Engine_VisibilityOracle.ShouldUpdateOccludedShadow(nearWallNpc, outdoorsInSunlight: false, nowSec: 10.0)).IsFalse();
            // Beyond 18m outdoors: never triggers
            AssertThat(Engine_VisibilityOracle.ShouldUpdateOccludedShadow(farAwayNpc, outdoorsInSunlight: true, nowSec: 10.0)).IsFalse();

            // Within 18m outdoors: first call succeeds, 50 ms later (< 125 ms) throttled, 130 ms later fires again (~8 Hz)
            AssertThat(Engine_VisibilityOracle.ShouldUpdateOccludedShadow(nearWallNpc, outdoorsInSunlight: true, nowSec: 10.00)).IsTrue();
            AssertThat(Engine_VisibilityOracle.ShouldUpdateOccludedShadow(nearWallNpc, outdoorsInSunlight: true, nowSec: 10.05)).IsFalse();
            AssertThat(Engine_VisibilityOracle.ShouldUpdateOccludedShadow(nearWallNpc, outdoorsInSunlight: true, nowSec: 10.13)).IsTrue();
        }
        finally
        {
            Engine_VisibilityOracle.Clear();
        }
    }

    [TestCase]
    public void VisibilityOracle_CvarScaledBleedRadiusAndBoxRangeCopy()
    {
        AssertThat(Engine_VisibilityOracle.ComputeEffectiveShadowBleedRadius(1.0f, 0f)).IsEqual(0f);
        AssertThat(Engine_VisibilityOracle.ComputeEffectiveShadowBleedRadius(0.5f, 150f)).IsEqual(10f);
        AssertThat(Engine_VisibilityOracle.ComputeEffectiveShadowBleedRadius(1.0f, 150f)).IsEqual(18f);
        AssertThat(Engine_VisibilityOracle.ComputeEffectiveShadowBleedRadius(2.0f, 150f)).IsEqual(36f);
        AssertThat(Engine_VisibilityOracle.ComputeEffectiveShadowBleedRadius(2.0f, 25f)).IsEqual(25f);

        Engine_VisibilityOracle.Clear();
        try
        {
            Plane[] frustum = FrontViewFrustum();
            Engine_VisibilityOracle.SetTestView(0, active: true, Vector3.Zero, Vector3.Forward, frustum);

            int nearNpc = Engine_VisibilityOracle.Register(
                Engine_VisibilityOracle.VisibilityCategory.Character,
                new Vector3(0f, 1f, -15f),
                new Vector3(0.85f, 1.25f, 0.85f));
            int farNpc = Engine_VisibilityOracle.Register(
                Engine_VisibilityOracle.VisibilityCategory.Character,
                new Vector3(0f, 1f, -35f),
                new Vector3(0.85f, 1.25f, 0.85f));
            _ = Engine_VisibilityOracle.Query(nearNpc);
            _ = Engine_VisibilityOracle.Query(farNpc);

            AssertThat(Engine_VisibilityOracle.IsWithinShadowBleedRadius(nearNpc, 20f)).IsTrue();
            AssertThat(Engine_VisibilityOracle.IsWithinShadowBleedRadius(farNpc, 20f)).IsFalse();

            var boxes = new System.Collections.Generic.List<Engine_VisibilityOracle.SlotVisualBox>();
            Engine_VisibilityOracle.CopySlotBoxes(boxes, Vector3.Zero, maxRangeMetres: 20f);
            AssertThat(boxes.Count).IsEqual(1);
            AssertThat(boxes[0].Tier).IsEqual(Engine_VisibilityOracle.VisibilityTier.VisibleNear);
        }
        finally
        {
            Engine_VisibilityOracle.Clear();
        }
    }

    [TestCase]
    public void VisibilityOracle_FreezeCameraLocksOccludedTiersAndAabbRejectsBehindNearSphereFalsePositive()
    {
        Engine_VisibilityOracle.Clear();
        try
        {
            Plane[] frustum = FrontViewFrustum();
            Engine_VisibilityOracle.SetTestView(0, active: true, Vector3.Zero, Vector3.Forward, frustum);

            int slot = Engine_VisibilityOracle.Register(
                Engine_VisibilityOracle.VisibilityCategory.Character,
                new Vector3(0f, 1f, -20f),
                new Vector3(0.85f, 1.25f, 0.85f),
                nearGuardMetres: 5.0f,
                farDistanceMetres: 40.0f);

            var allHiddenBits = new uint[Engine_VisibilityOracle.BitWordCount];
            for (int f = 0; f < Engine_VisibilityOracle.SleepAfterFrames; f++)
            {
                Engine_VisibilityOracle.SetTestView(0, active: true, Vector3.Zero, Vector3.Forward, frustum);
                Engine_VisibilityOracle.PublishGpuReadback(0, allHiddenBits, 1);
            }

            AssertThat(Engine_VisibilityOracle.Query(slot)).IsEqual(Engine_VisibilityOracle.VisibilityTier.Occluded);

            // Freeze Camera locks frozen tier across > 20 BeginFrame/Query ticks with no readbacks.
            Engine_VisibilityOracle.FreezeCamera = true;
            for (int f = 0; f < 25; f++)
            {
                Engine_VisibilityOracle.BeginFrame(1.0 / 60.0);
                AssertThat(Engine_VisibilityOracle.Query(slot, out bool justWokeUp))
                    .IsEqual(Engine_VisibilityOracle.VisibilityTier.Occluded);
                AssertThat(justWokeUp).IsFalse();
            }

            // Elongated wall/building behind the near plane (z = +5..+25, half-X = 20):
            // center is at z = +15 (radius = ~22.36 m, so a bounding sphere crosses z = -0.05),
            // whereas exact 6-plane AABB intersection cleanly rejects it as outside the frustum.
            Vector3 behindCenter = new(0f, 0f, 15f);
            Vector3 behindHalf = new(20f, 10f, 10f);
            AssertThat(Refii.Entities.Engine_ViewSphere.InsideAll(frustum, behindCenter, behindHalf.Length(), 0.25f)).IsTrue();
            AssertThat(Engine_VisibilityOracle.AabbIntersectsFrustum(frustum, behindCenter, behindHalf, 0.15f)).IsFalse();
        }
        finally
        {
            Engine_VisibilityOracle.FreezeCamera = false;
            Engine_VisibilityOracle.Clear();
        }
    }

    [TestCase]
    public void AabbSurfaceNearGuard_ProtectsTouchingLargeBoxesWhileAllowingBehindWallInteriorCulling()
    {
        // Large building center is 10 m away, yet its front wall surface is only 0.5 m from eye.
        float touchingSq = Engine_VisibilityOracle.AabbSurfaceDistanceSquared(
            Vector3.Zero,
            new Vector3(0f, 0f, -10f),
            new Vector3(12f, 8f, 9.5f));
        AssertThat(touchingSq).IsLessEqual(0.26f);

        // Interior chair 3 m behind an exterior wall: surface is 3.0 m away (> 1.0 m prop near-guard).
        float interiorSq = Engine_VisibilityOracle.AabbSurfaceDistanceSquared(
            Vector3.Zero,
            new Vector3(0f, 0f, -4.0f),
            new Vector3(0.5f, 0.5f, 1.0f));
        AssertThat(interiorSq).IsGreater(8.9f);

        AssertThat(Engine_StaticHiZCuller.PropAabbPadMetres).IsLessEqual(0.15f);
        AssertThat(Engine_StaticHiZCuller.PropNearGuardMetres).IsLessEqual(1.5f);
        AssertThat(Engine_StaticHiZCuller.PrimaryTerrainNearGuardMetres).IsLessEqual(10.0f);
    }

    [TestCase]
    public void SunSweptShadowCulling_PreservesShadowsEnteringFrustumAndRejectsOutOfViewCasters()
    {
        Plane[] frustum = FrontViewFrustum();
        Vector3 eye = Vector3.Zero;

        // Building behind near plane at z = +12 m (center), height 10 m; sun shining -Z toward frustum -> shadow enters frustum.
        bool entersView = Engine_VisibilityOracle.IsSunShadowPotentiallyVisibleForFrustum(
            frustum,
            eye,
            center: new Vector3(0f, 5f, 12f),
            halfExtents: new Vector3(4f, 5f, 2f),
            lightTravelWorld: new Vector3(0f, -0.5f, -0.866f),
            sunFarDepth: 120f,
            localBleedMetres: 4f);
        AssertThat(entersView).IsTrue();

        // Same behind-camera prop with sun shining +Z away from frustum -> shadow travels away -> culled!
        bool leavesView = Engine_VisibilityOracle.IsSunShadowPotentiallyVisibleForFrustum(
            frustum,
            eye,
            center: new Vector3(0f, 2f, 15f),
            halfExtents: new Vector3(1.5f, 2f, 1.5f),
            lightTravelWorld: new Vector3(0f, -0.5f, 0.866f),
            sunFarDepth: 120f,
            localBleedMetres: 4f);
        AssertThat(leavesView).IsFalse();

        // Outside sun_shadow_distance CVar -> always culled.
        bool beyondSunDistance = Engine_VisibilityOracle.IsSunShadowPotentiallyVisibleForFrustum(
            frustum,
            eye,
            center: new Vector3(0f, 2f, -150f),
            halfExtents: new Vector3(2f, 2f, 2f),
            lightTravelWorld: new Vector3(0f, -1f, 0f),
            sunFarDepth: 120f,
            localBleedMetres: 4f);
        AssertThat(beyondSunDistance).IsFalse();

        // Disabled sun shadows (sunFarDepth <= 0) -> always culled.
        AssertThat(Engine_VisibilityOracle.IsSunShadowPotentiallyVisibleForFrustum(
            frustum, eye, new Vector3(0f, 0f, -10f), Vector3.One, Vector3.Down, 0f, 10f)).IsFalse();
    }

    [TestCase]
    public void SkinnedEntityWorldBounds_CapturesHangingSignGeometryBelowPivotAndCharacterCapsule()
    {
        Transform3D pivotAt = new(Basis.Identity, new Vector3(10f, 4f, -5f));
        // Swinging hanging sign mesh extends 3.2 m DOWN below its top bracket pivot (y = -3.2 .. -0.2).
        var signLocal = new Aabb(new Vector3(-0.6f, -3.2f, -0.2f), new Vector3(1.2f, 3.0f, 0.4f));

        (Vector3 signCenter, Vector3 signHalf) = Engine_VisibilityOracle.ComputeSkinnedEntityWorldBounds(
            pivotAt, signLocal, isCharacterRig: false);
        // Bottom of sign must reach below y = 0.8 m (tight +0.06 m pad around real geometry).
        AssertThat(signCenter.Y - signHalf.Y).IsLess(0.8f);
        AssertThat(signCenter.Y + signHalf.Y).IsGreater(3.8f);
        AssertThat(signHalf.Z).IsLess(0.30f);

        // Character rig with tiny bind pose AABB stays protected by compact torso clamp (not forced 2.5 m standing box).
        var tinyLocal = new Aabb(new Vector3(-0.1f, 0.0f, -0.1f), new Vector3(0.2f, 0.2f, 0.2f));
        (Vector3 npcCenter, Vector3 npcHalf) = Engine_VisibilityOracle.ComputeSkinnedEntityWorldBounds(
            pivotAt, tinyLocal, isCharacterRig: true);
        AssertThat(npcHalf.X).IsGreaterEqual(0.37f);
        AssertThat(npcHalf.Y).IsGreaterEqual(0.64f);
        AssertThat(npcCenter.Y).IsGreater(4.5f);
    }

    [TestCase]
    public void FableFx_ComputeOracleWorldBounds_Avoids28mCubeInflationOnSmallFx()
    {
        var origin = new Transform3D(Basis.Identity, new Vector3(-119.6f, 40.8f, 310.8f));

        // Before first emit with no chains/splines: compact 0.75 m fallback instead of 14 m half-extent.
        (Vector3 initCenter, Vector3 initHalf) = Engine_FxSystem.ComputeFxOracleWorldBounds(origin, null, null, null, 0f);
        AssertThat(initCenter).IsEqual(origin.Origin);
        AssertThat(initHalf.X).IsEqual(0.75f);
        AssertThat(initHalf.Y).IsEqual(0.75f);
        AssertThat(initHalf.Z).IsEqual(0.75f);

        // Emitted small candle/fireplace/ripple (0.6 x 0.9 x 0.6 m): stays tight (< 0.6 m half-extent, zero wall poking).
        var smallLocal = new Aabb(new Vector3(-0.3f, 0f, -0.3f), new Vector3(0.6f, 0.9f, 0.6f));
        (Vector3 fxCenter, Vector3 fxHalf) = Engine_FxSystem.ComputeFxOracleWorldBounds(origin, null, smallLocal, null, 0f);
        AssertThat(fxCenter.Y).IsEqual(41.25f);
        AssertThat(fxHalf.X).IsLess(0.6f);
        AssertThat(fxHalf.Y).IsLess(0.7f);

        // Large active spline/magic circle expands bounds appropriately via ActiveBoundRadius.
        (_, Vector3 spellHalf) = Engine_FxSystem.ComputeFxOracleWorldBounds(origin, null, smallLocal, null, activeBoundRadius: 10.0f);
        AssertThat(spellHalf.X).IsGreater(10.0f);
    }

    [TestCase]
    public void SunSweptPrism_AndDryShadowEvaluator_RejectObliqueBlindedAndIndoorCasters()
    {
        Plane[] frustum = FrontViewFrustum();
        Vector3 eye = Vector3.Zero;

        // Tall tower behind-right of frustum: AABB diagonal could overshoot, while 16-vertex swept prism
        // travelling further +X away from frustum stays strictly outside (+X = 32..36 -> +36..44).
        bool awayFromFrustum = Engine_VisibilityOracle.IsSunSweptPrismInFrustum(
            frustum,
            center: new Vector3(34f, 4f, -15f),
            halfExtents: new Vector3(1.5f, 4f, 1.5f),
            lightTravelWorld: new Vector3(0.707f, -0.707f, 0f),
            maxShadowLengthMetres: 40f);
        AssertThat(awayFromFrustum).IsFalse();

        // Strictly indoor caster never casts outdoor sun/moon shadows regardless of position or size.
        AssertThat(Engine_VisibilityOracle.EvaluateSunShadowVisibilityForBounds(
            frustum,
            eye,
            center: new Vector3(0f, 1f, -10f),
            halfExtents: new Vector3(1f, 1f, 1f),
            lightTravelWorld: Vector3.Down,
            sunFarDepth: 150f,
            reachScale: 1.0f,
            itemLongestExtent: 2.0f,
            casterIndoors: true,
            outdoorsInSunlight: true,
            Engine_VisibilityOracle.VisibilityTier.FrustumCulled)).IsFalse();

        // Small clutter (< 0.6 m, 18 m reach) at 22 m exceeds size-tiered reach even if in view.
        AssertThat(Engine_VisibilityOracle.EvaluateSunShadowVisibilityForBounds(
            frustum,
            eye,
            center: new Vector3(0f, 1f, -22f),
            halfExtents: new Vector3(0.2f, 0.2f, 0.2f),
            lightTravelWorld: Vector3.Down,
            sunFarDepth: 150f,
            reachScale: 1.0f,
            itemLongestExtent: 0.4f,
            casterIndoors: false,
            outdoorsInSunlight: true,
            Engine_VisibilityOracle.VisibilityTier.VisibleNear)).IsFalse();
    }

    [TestCase]
    public void PhaseH_StaticInteriorVolumetricAndUpdateBoundsContractsHold()
    {
        AssertThat(Engine_PropStreamer.IsInteriorMeshPath("art/buildings/BS_Market_Tavern interior.mdl")).IsTrue();
        AssertThat(Engine_PropStreamer.IsInteriorMeshPath("art/buildings/BS_Market_Tavern/exterior.mdl")).IsFalse();

        AssertThat(Engine_CullingAudit.IsAuditExemptNodeName("SunDisc")).IsTrue();
        AssertThat(Engine_CullingAudit.IsAuditExemptNodeName("SunBeams")).IsTrue();
        AssertThat(Engine_CullingAudit.IsAuditExemptNodeName("prop BS_Market_Tavern interior")).IsFalse();

        (float volHalfSmall, float volGuardSmall) = Engine_LightShadowBudget.ComputeVolumetricHiZProbe(0.2f);
        (float volHalfLarge, _) = Engine_LightShadowBudget.ComputeVolumetricHiZProbe(20.0f);
        AssertThat(volHalfSmall).IsEqual(1.0f);
        AssertThat(volGuardSmall).IsEqual(1.0f);
        AssertThat(volHalfLarge).IsEqual(4.0f);

        Engine_VisibilityOracle.Clear();
        try
        {
            Plane[] frustum = FrontViewFrustum();
            Engine_VisibilityOracle.SetTestView(0, active: true, Vector3.Zero, Vector3.Forward, frustum);
            int slot = Engine_VisibilityOracle.Register(
                Engine_VisibilityOracle.VisibilityCategory.Fx,
                new Vector3(0f, 0f, -30f),
                Vector3.One,
                nearGuardMetres: 0.75f,
                farDistanceMetres: 20f);
            AssertThat(Engine_VisibilityOracle.Query(slot)).IsEqual(Engine_VisibilityOracle.VisibilityTier.VisibleFar);

            Engine_VisibilityOracle.UpdateBounds(slot, new Vector3(0f, 0f, -30f), Vector3.One, nearGuardMetres: 0.75f, farDistanceMetres: 50f);
            AssertThat(Engine_VisibilityOracle.Query(slot)).IsEqual(Engine_VisibilityOracle.VisibilityTier.VisibleNear);
        }
        finally
        {
            Engine_VisibilityOracle.Clear();
        }
    }
}
