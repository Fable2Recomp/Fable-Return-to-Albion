namespace Refii.Tests.Lighting;

using System;
using System.Linq;
using GdUnit4;
using static GdUnit4.Assertions;
using Godot;
using Refii.Launcher.Core;
using Refii.Lighting;

[TestSuite]
public class ShadowReachTests
{
    [TestCase]
    public void TestSunShadowReachScaleCVarIsRegistered()
    {
        var def = RuntimeCVarsGodot.Definitions.FirstOrDefault(d => d.Name == "sun_shadow_reach_scale");
        AssertThat(def).IsNotNull();
        AssertThat(def!.Category).IsEqual(RuntimeCVarsGodot.LightingCategory);
        AssertThat(def.DefaultValue).IsEqual("1");
    }

    [TestCase]
    public void TestTieredShadowReachCalculation()
    {
        // Default scale = 1.0
        // Clutter (< 0.6m) -> 18m
        AssertThat(Engine_ShadowReach.CalculateShadowReach(0.2f, 1.0f)).IsEqual(18.0f);
        AssertThat(Engine_ShadowReach.CalculateShadowReach(0.59f, 1.0f)).IsEqual(18.0f);

        // Small props (< 1.5m) -> 30m
        AssertThat(Engine_ShadowReach.CalculateShadowReach(0.6f, 1.0f)).IsEqual(30.0f);
        AssertThat(Engine_ShadowReach.CalculateShadowReach(1.0f, 1.0f)).IsEqual(30.0f);
        AssertThat(Engine_ShadowReach.CalculateShadowReach(1.49f, 1.0f)).IsEqual(30.0f);

        // Medium dressing (< 3.5m) -> 55m
        AssertThat(Engine_ShadowReach.CalculateShadowReach(1.5f, 1.0f)).IsEqual(55.0f);
        AssertThat(Engine_ShadowReach.CalculateShadowReach(2.5f, 1.0f)).IsEqual(55.0f);
        AssertThat(Engine_ShadowReach.CalculateShadowReach(3.49f, 1.0f)).IsEqual(55.0f);

        // Architecture (< 8.0m) -> 95m
        AssertThat(Engine_ShadowReach.CalculateShadowReach(3.5f, 1.0f)).IsEqual(95.0f);
        AssertThat(Engine_ShadowReach.CalculateShadowReach(6.0f, 1.0f)).IsEqual(95.0f);
        AssertThat(Engine_ShadowReach.CalculateShadowReach(7.99f, 1.0f)).IsEqual(95.0f);

        // Landscape, cliffs, terrain, large trees, clocktower (>= 8.0m) -> PositiveInfinity
        AssertThat(float.IsPositiveInfinity(Engine_ShadowReach.CalculateShadowReach(8.0f, 1.0f))).IsTrue();
        AssertThat(float.IsPositiveInfinity(Engine_ShadowReach.CalculateShadowReach(20.0f, 1.0f))).IsTrue();
        AssertThat(float.IsPositiveInfinity(Engine_ShadowReach.CalculateShadowReach(100.0f, 1.0f))).IsTrue();
    }

    [TestCase]
    public void TestShadowReachCalculationDynamicScaling()
    {
        // Scale = 1.5
        AssertThat(Engine_ShadowReach.CalculateShadowReach(0.3f, 1.5f)).IsEqual(27.0f);
        AssertThat(Engine_ShadowReach.CalculateShadowReach(1.0f, 1.5f)).IsEqual(45.0f);
        AssertThat(Engine_ShadowReach.CalculateShadowReach(2.0f, 1.5f)).IsEqual(82.5f);
        AssertThat(Engine_ShadowReach.CalculateShadowReach(5.0f, 1.5f)).IsEqual(142.5f);
        AssertThat(float.IsPositiveInfinity(Engine_ShadowReach.CalculateShadowReach(12.0f, 1.5f))).IsTrue();

        // Scale = 0.5
        AssertThat(Engine_ShadowReach.CalculateShadowReach(0.3f, 0.5f)).IsEqual(9.0f);
        AssertThat(Engine_ShadowReach.CalculateShadowReach(1.0f, 0.5f)).IsEqual(15.0f);
        AssertThat(Engine_ShadowReach.CalculateShadowReach(2.0f, 0.5f)).IsEqual(27.5f);
        AssertThat(Engine_ShadowReach.CalculateShadowReach(5.0f, 0.5f)).IsEqual(47.5f);
        AssertThat(float.IsPositiveInfinity(Engine_ShadowReach.CalculateShadowReach(12.0f, 0.5f))).IsTrue();

        // Scale <= 0 disables reach limits (all objects cast to cascade max)
        AssertThat(float.IsPositiveInfinity(Engine_ShadowReach.CalculateShadowReach(0.3f, 0.0f))).IsTrue();
        AssertThat(float.IsPositiveInfinity(Engine_ShadowReach.CalculateShadowReach(1.0f, -1.0f))).IsTrue();
    }

    [TestCase]
    public void TestResolveReachApplicationPreservesShadowsOnlyAndTogglesVisibility()
    {
        var suppressedProxy = Engine_ShadowReach.ResolveReachApplication(
            GeometryInstance3D.ShadowCastingSetting.ShadowsOnly, withinReach: false);
        AssertThat(suppressedProxy.CastShadow).IsEqual(GeometryInstance3D.ShadowCastingSetting.ShadowsOnly);
        AssertThat(suppressedProxy.Visible.HasValue && !suppressedProxy.Visible.Value).IsTrue();

        var activeProxy = Engine_ShadowReach.ResolveReachApplication(
            GeometryInstance3D.ShadowCastingSetting.ShadowsOnly, withinReach: true);
        AssertThat(activeProxy.CastShadow).IsEqual(GeometryInstance3D.ShadowCastingSetting.ShadowsOnly);
        AssertThat(activeProxy.Visible.HasValue && activeProxy.Visible.Value).IsTrue();

        var suppressedMesh = Engine_ShadowReach.ResolveReachApplication(
            GeometryInstance3D.ShadowCastingSetting.On, withinReach: false);
        AssertThat(suppressedMesh.CastShadow).IsEqual(GeometryInstance3D.ShadowCastingSetting.Off);
        AssertThat(suppressedMesh.Visible.HasValue).IsFalse();

        var activeMesh = Engine_ShadowReach.ResolveReachApplication(
            GeometryInstance3D.ShadowCastingSetting.On, withinReach: true);
        AssertThat(activeMesh.CastShadow).IsEqual(GeometryInstance3D.ShadowCastingSetting.On);
        AssertThat(activeMesh.Visible.HasValue).IsFalse();
    }

    [TestCase]
    public void TestSwapRemoveAtRemovesMiddleAndTailInConstantTime()
    {
        var list = new System.Collections.Generic.List<int> { 10, 20, 30, 40 };
        Engine_ShadowReach.SwapRemoveAt(list, 1);
        AssertThat(list.Count).IsEqual(3);
        AssertThat(list[0]).IsEqual(10);
        AssertThat(list[1]).IsEqual(40);
        AssertThat(list[2]).IsEqual(30);

        Engine_ShadowReach.SwapRemoveAt(list, 2);
        AssertThat(list.Count).IsEqual(2);
        AssertThat(list[0]).IsEqual(10);
        AssertThat(list[1]).IsEqual(40);
    }

    [TestCase]
    public void TestCvarScaledSkinnedRangeAndFrustumShadowCulling()
    {
        // Skinned range scales with sun_shadow_reach_scale and caps at sunFarDepth
        AssertThat(Engine_ShadowReach.ComputeSkinnedShadowRange(1.0f, 200f)).IsEqual(55.0f);
        AssertThat(Engine_ShadowReach.ComputeSkinnedShadowRange(0.5f, 200f)).IsEqual(27.5f);
        AssertThat(Engine_ShadowReach.ComputeSkinnedShadowRange(2.0f, 100f)).IsEqual(100.0f);

        // Tall monsters/bosses (> 2.5m) extend skinned shadow reach up to 2x while humanoids keep 1x
        AssertThat(Engine_ShadowReach.ComputeSkinnedShadowRange(1.0f, 200f, entityHeight: 1.8f)).IsEqual(55.0f);
        AssertThat(Engine_ShadowReach.ComputeSkinnedShadowRange(1.0f, 200f, entityHeight: 6.0f)).IsEqual(110.0f);

        // Body draw range never overrides a tighter skinned shadow range cap
        AssertThat(Engine_ShadowReach.ResolveSkinnedShadowRangeEnd(150f, 55f)).IsEqual(55f);
        AssertThat(Engine_ShadowReach.ResolveSkinnedShadowRangeEnd(40f, 55f)).IsEqual(40f);
        AssertThat(Engine_ShadowReach.ResolveSkinnedShadowRangeEnd(0f, 55f)).IsEqual(55f);

        // ShadowsOnly proxies use coarser LODs on Low/Balanced/High while Ultra keeps 1.0
        AssertThat(Engine_ShadowReach.ComputeShadowLodBias(1.0f)).IsEqual(0.55f);
        AssertThat(Engine_ShadowReach.ComputeShadowLodBias(1.2f)).IsEqual(0.75f);
        AssertThat(Engine_ShadowReach.ComputeShadowLodBias(1.5f)).IsEqual(1.0f);

        // Large buildings (>= 8m) keep 360-degree shadow casting behind camera within reach
        AssertThat(Engine_ShadowReach.ShouldCastShadowWithFrustum(
            itemExtent: 12f, distanceToEye: 60f, reachThreshold: 120f, inExpandedFrustum: false, bleedRadius: 18f)).IsTrue();

        // Small/medium props (< 8m) behind camera beyond bleed radius are culled from shadows
        AssertThat(Engine_ShadowReach.ShouldCastShadowWithFrustum(
            itemExtent: 2f, distanceToEye: 30f, reachThreshold: 55f, inExpandedFrustum: false, bleedRadius: 18f)).IsFalse();

        // Small/medium props (< 8m) within bleed radius or expanded frustum stay active
        AssertThat(Engine_ShadowReach.ShouldCastShadowWithFrustum(
            itemExtent: 2f, distanceToEye: 15f, reachThreshold: 55f, inExpandedFrustum: false, bleedRadius: 18f)).IsTrue();
        AssertThat(Engine_ShadowReach.ShouldCastShadowWithFrustum(
            itemExtent: 2f, distanceToEye: 35f, reachThreshold: 55f, inExpandedFrustum: true, bleedRadius: 18f)).IsTrue();
    }
}
