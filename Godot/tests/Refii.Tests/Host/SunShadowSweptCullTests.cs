using System;
using GdUnit4;
using Godot;
using Refii.Core;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>Verifies exact finite caster-length sun-shadow swept-AABB culling behind the camera.</summary>
[TestSuite]
public sealed class SunShadowSweptCullTests
{
    private static Plane[] ForwardViewFrustum()
    {
        var projection = Projection.CreatePerspective(70f, 16f / 9f, 0.25f, 120f, flipFov: false);
        var view = Transform3D.Identity.LookingAt(new Vector3(0f, 0f, -1f), Vector3.Up);
        var clip = projection * new Projection(view.AffineInverse());
        return
        [
            clip.GetProjectionPlane(Projection.Planes.Near),
            clip.GetProjectionPlane(Projection.Planes.Far),
            clip.GetProjectionPlane(Projection.Planes.Left),
            clip.GetProjectionPlane(Projection.Planes.Top),
            clip.GetProjectionPlane(Projection.Planes.Right),
            clip.GetProjectionPlane(Projection.Planes.Bottom),
        ];
    }

    [TestCase]
    public void ShortBehindCameraCasterOutsideItsOwnShadowReachIsRejected()
    {
        Plane[] frustum = ForwardViewFrustum();
        // Sun shining forward (-Z) and downward (-Y) toward the camera view: a 2m villager
        // casts a ~4m shadow forward, which stops ~16m behind z=0 when placed at z=+20m.
        Vector3 lightTravel = new Vector3(0f, -0.5f, -0.866f).Normalized();

        bool visible = Engine_VisibilityOracle.EvaluateSunShadowVisibilityForBounds(
            frustum,
            eye: Vector3.Zero,
            center: new Vector3(0f, 1f, 20f),
            halfExtents: new Vector3(0.45f, 0.9f, 0.45f),
            lightTravelWorld: lightTravel,
            sunFarDepth: 120f,
            reachScale: 1.0f,
            itemLongestExtent: 1.8f,
            casterIndoors: false,
            outdoorsInSunlight: true,
            tier: Engine_VisibilityOracle.VisibilityTier.FrustumCulled);

        AssertThat(visible).IsFalse();
    }

    [TestCase]
    public void NearBehindCameraCasterWhoseShadowEntersFrustumRemainsVisible()
    {
        Plane[] frustum = ForwardViewFrustum();
        Vector3 lightTravel = new Vector3(0f, -0.4f, -0.9165f).Normalized();

        // Standing 2m behind the camera: a 1.8m villager's ~4.5m shadow crosses z=0 into the frustum.
        bool visible = Engine_VisibilityOracle.EvaluateSunShadowVisibilityForBounds(
            frustum,
            eye: Vector3.Zero,
            center: new Vector3(0f, 1f, 2f),
            halfExtents: new Vector3(0.45f, 0.9f, 0.45f),
            lightTravelWorld: lightTravel,
            sunFarDepth: 120f,
            reachScale: 1.0f,
            itemLongestExtent: 1.8f,
            casterIndoors: false,
            outdoorsInSunlight: true,
            tier: Engine_VisibilityOracle.VisibilityTier.FrustumCulled);

        AssertThat(visible).IsTrue();
    }

    [TestCase]
    public void TallBehindCameraTowerWhoseLongShadowReachesFrustumRemainsVisible()
    {
        Plane[] frustum = ForwardViewFrustum();
        // Low sun (~14 deg): a 20m tall tower casts ~80m forward, reaching from z=+25m well into the view.
        Vector3 lightTravel = new Vector3(0f, -0.25f, -0.968f).Normalized();

        bool visible = Engine_VisibilityOracle.EvaluateSunShadowVisibilityForBounds(
            frustum,
            eye: Vector3.Zero,
            center: new Vector3(0f, 10f, 25f),
            halfExtents: new Vector3(4f, 10f, 4f),
            lightTravelWorld: lightTravel,
            sunFarDepth: 120f,
            reachScale: 1.0f,
            itemLongestExtent: 20f,
            casterIndoors: false,
            outdoorsInSunlight: true,
            tier: Engine_VisibilityOracle.VisibilityTier.FrustumCulled);

        AssertThat(visible).IsTrue();
    }
}
