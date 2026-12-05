using System;
using GdUnit4;
using Godot;
using Refii.Core;
using Refii.Level;
using Refii.Lighting;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// Headless verification suite for Phase I fixes:
/// - I1: Async EntityWalk completion pickup without stale-hero rubber-banding
/// - I2: Water material deduplication across split chunks (phase, wakes, uniforms)
/// - I3.1: Exact frustum-clipped near-plane AABB Hi-Z query (zero behind-wall / offscreen leaks)
/// - I3.2: Tight non-T-pose humanoid bounds and tightened near-guards
/// - I3.3: 12 m x 5 m urban MultiMesh cell splitting & static Hi-Z visibility race guard
/// - I3.5: Cloth vs Prop vs Character categorization
/// - I4: Zero-alloc Deep Audit structs/name cache and cached Hi-Z async readback Callables
/// </summary>
[TestSuite]
public sealed class PhaseIRegressionsAndCullingTests
{
    private static Projection BuildReversedZeroToOnePerspective(float fovYDeg, float aspect, float near, float far)
    {
        float f = 1f / MathF.Tan(Mathf.DegToRad(fovYDeg) * 0.5f);
        float q = near / (far - near);
        float w = (far * near) / (far - near);
        return new Projection(
            new Vector4(f / aspect, 0f, 0f, 0f),
            new Vector4(0f, f, 0f, 0f),
            new Vector4(0f, 0f, q, -1f),
            new Vector4(0f, 0f, w, 0f));
    }

    [TestCase]
    public void I1_GameEntities_TakesCompletedAsyncWalkWithoutDeferringIntoStaleSnapshot()
    {
        string src = RepoSourceHelper.ReadGodotFile("src/game/GameEntities.cs");

        AssertThat(src.Contains("!guestFrameChanged && !FeedEveryFrame && !loadHoldPump && !HostEntityWalk.HasPending", StringComparison.Ordinal)).IsTrue();
        AssertThat(src.Contains("HostEntityWalk.TryTake(out HostEntityWalk.Walk walk, allowDefer: false)", StringComparison.Ordinal)).IsTrue();
        AssertThat(src.Contains("_deferredWalkFrames", StringComparison.Ordinal)).IsFalse();
        AssertThat(src.Contains("allowDefer: canDefer", StringComparison.Ordinal)).IsFalse();
    }

    [TestCase]
    public void I2_WaterMaterial_DeduplicatesSharedMaterialsAndSkyEnvironmentUsesUniqueSpan()
    {
        string waterMat = RepoSourceHelper.ReadGodotFile("src/Engine/level/water/Engine_WaterMaterial.cs");
        string levelScene = RepoSourceHelper.ReadGodotFile("src/Engine/level/scene/Engine_LevelScene.cs");
        string skyEnv = RepoSourceHelper.ReadGodotFile("src/Engine/level/environment/Engine_SkyEnvironmentNode.cs");

        AssertThat(waterMat.Contains("public static void SetBodyBounds(", StringComparison.Ordinal)).IsTrue();
        AssertThat(waterMat.Contains("internal static ReadOnlySpan<ShaderMaterial> GetUniqueMaterials(", StringComparison.Ordinal)).IsTrue();
        AssertThat(waterMat.Contains("water.GetChildren()", StringComparison.Ordinal)).IsFalse();
        AssertThat(levelScene.Contains("Engine_WaterMaterial.SetBodyBounds(material, bodyAabb);", StringComparison.Ordinal)).IsTrue();
        AssertThat(skyEnv.Contains("ReadOnlySpan<ShaderMaterial> uniqueWaterMats = Engine_WaterMaterial.GetUniqueMaterials(water);", StringComparison.Ordinal)).IsTrue();
    }

    [TestCase]
    public void I3_1_HiZShaderAndClippedProjectionRejectNearPlaneBehindAndOffscreenLeaks()
    {
        string glsl = RepoSourceHelper.ReadGodotFile("src/Engine/Lighting/fable_hiz_query.glsl");
        AssertThat(glsl.Contains("if (clip.w <= 0.05)", StringComparison.Ordinal)).IsFalse();
        AssertThat(glsl.Contains("vec4 near_c0;", StringComparison.Ordinal)).IsTrue();
        AssertThat(glsl.Contains("vec4 ray_d0;", StringComparison.Ordinal)).IsTrue();

        Projection vp = BuildReversedZeroToOnePerspective(60f, 16f / 9f, 0.05f, 500f);

        // (a) Box strictly inside frustum at z = -10 m: projects tightly to center
        bool visInside = Engine_HiZPyramidEffect.TryProjectClippedAabb(
            in vp, new Vector3(0f, 0f, -10f), new Vector3(0.5f, 0.5f, 0.5f),
            out Vector2 ndcMinA, out Vector2 ndcMaxA, out float zNearA, out bool nearHitA);
        AssertThat(visInside).IsTrue();
        AssertThat(nearHitA).IsFalse();
        AssertThat(ndcMinA.X).IsGreater(-0.25f);
        AssertThat(ndcMaxA.X).IsLess(0.25f);
        AssertThat(zNearA).IsBetween(0.001f, 0.02f);

        // (b) Box completely behind near plane / behind camera (z = +2 m): culled
        bool visBehind = Engine_HiZPyramidEffect.TryProjectClippedAabb(
            in vp, new Vector3(0f, 0f, 2f), new Vector3(1f, 1f, 1f),
            out _, out _, out _, out _);
        AssertThat(visBehind).IsFalse();

        // (c) Barber-shop / tavern room straddling z = 0 (z in [-2, +1]) strictly off right side (x in [5, 8]): culled!
        bool visOffRight = Engine_HiZPyramidEffect.TryProjectClippedAabb(
            in vp, new Vector3(6.5f, 0f, -0.5f), new Vector3(1.5f, 2f, 1.5f),
            out _, out _, out _, out _);
        AssertThat(visOffRight).IsFalse();

        // (d) Box starting at z = -1.5 m (NOT touching 0.05 m near plane!) straddling right frustum edge behind a wall:
        // must project cleanly to right edge with true finite zNearest < 0.05 (NOT zNearest == 1.0 escape!).
        // Left face at x = +0.6 m, z = -3.5 m projects to ndcX = (f / aspect) * 0.6 / 3.5 ~= 0.167.
        bool visStraddleSide = Engine_HiZPyramidEffect.TryProjectClippedAabb(
            in vp, new Vector3(1.4f, 0f, -2.5f), new Vector3(0.8f, 1f, 1f),
            out Vector2 ndcMinD, out Vector2 ndcMaxD, out float zNearD, out bool nearHitD);
        AssertThat(visStraddleSide).IsTrue();
        AssertThat(nearHitD).IsFalse();
        AssertThat(ndcMaxD.X).IsEqualApprox(1.0f, 0.01f);
        AssertThat(ndcMinD.X).IsEqualApprox(0.167f, 0.02f);
        AssertThat(zNearD).IsLess(0.05f);

        // (e) Box actually touching the 0.05 m near-plane opening: stays visible via nearHit
        bool visTouchNear = Engine_HiZPyramidEffect.TryProjectClippedAabb(
            in vp, new Vector3(0f, 0f, -0.25f), new Vector3(0.4f, 0.4f, 0.3f),
            out _, out _, out float zNearE, out bool nearHitE);
        AssertThat(visTouchNear).IsTrue();
        AssertThat(nearHitE).IsTrue();
        AssertThat(zNearE).IsEqual(1.0f);

        // (f) Box enclosing camera at origin: hitsNearPlane == true
        bool visEnclose = Engine_HiZPyramidEffect.TryProjectClippedAabb(
            in vp, Vector3.Zero, new Vector3(2f, 2f, 2f),
            out _, out _, out _, out bool nearHitF);
        AssertThat(visEnclose).IsTrue();
        AssertThat(nearHitF).IsTrue();
    }

    [TestCase]
    public void I3_2_SkinnedHumanoidBoundsTrimTPoseArmsAndPreserveNonHumanoidsAndNearGuards()
    {
        // Upright humanoid with wide T-pose bind box (1.9 m wide x 1.8 m tall): XZ clamped to <= 0.48 m half-extent.
        var tPoseHuman = new Aabb(new Vector3(-0.95f, 0f, -0.30f), new Vector3(1.90f, 1.80f, 0.60f));
        (_, Vector3 humanHalf) = Engine_VisibilityOracle.ComputeSkinnedEntityWorldBounds(
            Transform3D.Identity, tPoseHuman, isCharacterRig: true);
        AssertThat(humanHalf.X).IsLessEqual(0.48f);
        AssertThat(humanHalf.Z).IsGreaterEqual(0.38f);
        AssertThat(humanHalf.Y).IsEqualApprox(0.90f, 0.01f);

        // Tall monster/troll (Size.Y > 2.3 m): width preserved
        var troll = new Aabb(new Vector3(-1.5f, 0f, -1.0f), new Vector3(3.0f, 3.2f, 2.0f));
        (_, Vector3 trollHalf) = Engine_VisibilityOracle.ComputeSkinnedEntityWorldBounds(
            Transform3D.Identity, troll, isCharacterRig: true);
        AssertThat(trollHalf.X).IsEqualApprox(1.5f, 0.01f);

        // Low quadruped/dog (Size.Y < 1.1 m): preserved
        var dog = new Aabb(new Vector3(-0.45f, 0f, -0.60f), new Vector3(0.90f, 0.85f, 1.20f));
        (_, Vector3 dogHalf) = Engine_VisibilityOracle.ComputeSkinnedEntityWorldBounds(
            Transform3D.Identity, dog, isCharacterRig: true);
        AssertThat(dogHalf.Z).IsEqualApprox(0.60f, 0.01f);

        // Tightened near-guards on Engine_StaticHiZCuller
        AssertThat(Engine_StaticHiZCuller.PropNearGuardMetres).IsEqual(0.20f);
        AssertThat(Engine_StaticHiZCuller.BuildingNearGuardMetres).IsEqual(0.35f);
    }

    [TestCase]
    public void I3_3_UrbanPropCellSplittingAndStaticVisibilityRaceGuards()
    {
        AssertThat(Engine_LevelProps.UrbanPropCellMetres).IsEqual(12.0f);
        AssertThat(Engine_LevelProps.UrbanPropCellHeightMetres).IsEqual(5.0f);
        AssertThat(Engine_StaticHiZCuller.IsHiddenByHiZ(0ul)).IsFalse();

        string registrySrc = RepoSourceHelper.ReadGodotFile("src/Engine/entities/Engine_StaticWorldRegistry.cs");
        string twinsSrc = RepoSourceHelper.ReadGodotFile("src/Engine/entities/Engine_StaticTwins.cs");
        AssertThat(registrySrc.Contains("IsHiddenByHiZ(", StringComparison.Ordinal)).IsTrue();
        AssertThat(twinsSrc.Contains("IsHiddenByHiZ(", StringComparison.Ordinal)).IsTrue();
    }

    [TestCase]
    public void I3_5_ClothPropPathClassifiesBannersAndFlagsButRejectsFlagstoneAndRigidProps()
    {
        AssertThat(Engine_StaticHiZCuller.IsClothPropPath("art/props/bw_banner_01.mdl")).IsTrue();
        AssertThat(Engine_StaticHiZCuller.IsClothPropPath("art/props/market_bunting_a.mdl")).IsTrue();
        AssertThat(Engine_StaticHiZCuller.IsClothPropPath("art/props/bws_flag_blue.mdl")).IsTrue();
        AssertThat(Engine_StaticHiZCuller.IsClothPropPath("art/props/stall_awning_02.mdl")).IsTrue();
        AssertThat(Engine_StaticHiZCuller.IsClothPropPath("art/props/tavern_curtain.mdl")).IsTrue();
        AssertThat(Engine_StaticHiZCuller.IsClothPropPath("art/props/castle_tapestry.mdl")).IsTrue();
        AssertThat(Engine_StaticHiZCuller.IsClothPropPath("art/props/washing_line.mdl")).IsTrue();
        AssertThat(Engine_StaticHiZCuller.IsClothPropPath("art/props/knight_pennant.mdl")).IsTrue();

        AssertThat(Engine_StaticHiZCuller.IsClothPropPath("art/ground/bws_flagstone_01.mdl")).IsFalse();
        AssertThat(Engine_StaticHiZCuller.IsClothPropPath("art/props/tavern_table.mdl")).IsFalse();
        AssertThat(Engine_StaticHiZCuller.IsClothPropPath("art/props/dock_crate_01.mdl")).IsFalse();
        AssertThat(Engine_StaticHiZCuller.IsClothPropPath("art/props/clothier_sign.mdl")).IsFalse();
        AssertThat(Engine_StaticHiZCuller.IsClothPropPath(null)).IsFalse();
    }

    [TestCase]
    public void I4_DeepAuditUsesValueStructsAndNameCacheAndHiZCachesReadbackCallables()
    {
        string auditSrc = RepoSourceHelper.ReadGodotFile("src/Engine/core/Engine_CullingAudit.cs");
        string hizSrc = RepoSourceHelper.ReadGodotFile("src/Engine/Lighting/Engine_HiZPyramidEffect.cs");

        AssertThat(auditSrc.Contains("private struct AuditCandidate", StringComparison.Ordinal)).IsTrue();
        AssertThat(auditSrc.Contains("_nodeNameCache", StringComparison.Ordinal)).IsTrue();
        AssertThat(auditSrc.Contains("private const int MaxAuditVisualizerBoxes = 512;", StringComparison.Ordinal)).IsTrue();
        AssertThat(auditSrc.Contains("_freezeFreeCam.GlobalPosition", StringComparison.Ordinal)).IsTrue();

        AssertThat(hizSrc.Contains("_viewReadbackCallable", StringComparison.Ordinal)).IsTrue();
        AssertThat(hizSrc.Contains("_auditReadbackCallable", StringComparison.Ordinal)).IsTrue();
        AssertThat(hizSrc.Contains("Callable.From<byte[]>(data => OnAsyncReadback", StringComparison.Ordinal)).IsFalse();
    }
}
