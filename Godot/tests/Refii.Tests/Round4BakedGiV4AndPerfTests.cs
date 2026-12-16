using System;
using System.Collections.Generic;
using GdUnit4;
using Godot;
using Refii.Level;
using Refii.Lighting;
using Refii.Models;
using static GdUnit4.Assertions;

namespace Refii.Tests;

[TestSuite]
public sealed class Round4BakedGiV4AndPerfTests
{
    private static void AddBoxQuad(
        List<Engine_LevelShadowMaps.BvhTriangle> tris,
        Vector3 p0,
        Vector3 p1,
        Vector3 p2,
        Vector3 p3,
        uint flags)
    {
        tris.Add(new Engine_LevelShadowMaps.BvhTriangle(p0, p1, p2, flags));
        tris.Add(new Engine_LevelShadowMaps.BvhTriangle(p0, p2, p3, flags));
    }

    [TestCase]
    public void VistaExclusion_IsVistaPropPathAndBvhPropBounds_ExcludeVistaTriangles()
    {
        AssertThat(Engine_LevelShadowMaps.IsVistaPropPath(@"Art\Models\Levels\Bowerstone\Vista_Castle_01.mdl")).IsTrue();
        AssertThat(Engine_LevelShadowMaps.IsVistaPropPath(@"Art\Models\Levels\Vistas\Shared_Mountains.mdl")).IsTrue();
        AssertThat(Engine_LevelShadowMaps.IsVistaPropPath(@"Art/Models/Levels/Vista/Horizon_Ridge.mdl")).IsTrue();
        AssertThat(Engine_LevelShadowMaps.IsVistaPropPath(@"Art\Models\Levels\Bowerstone\BWS_Pub_Exterior.mdl")).IsFalse();
        AssertThat(Engine_LevelShadowMaps.IsVistaPropPath(null)).IsFalse();

        var tris = new List<Engine_LevelShadowMaps.BvhTriangle>();
        AddBoxQuad(
            tris,
            new Vector3(-10f, 0f, -10f),
            new Vector3(10f, 0f, -10f),
            new Vector3(10f, 0f, 10f),
            new Vector3(-10f, 0f, 10f),
            Engine_LevelShadowMaps.BvhTriangle.DefaultFlags);
        AddBoxQuad(
            tris,
            new Vector3(1400f, -20f, 1400f),
            new Vector3(1600f, -20f, 1400f),
            new Vector3(1600f, 200f, 1600f),
            new Vector3(1400f, 200f, 1600f),
            Engine_LevelShadowMaps.BvhTriangle.DefaultFlags | Engine_LevelShadowMaps.BvhTriangle.FlagVista);

        var bvh = new Engine_LevelShadowMaps.BvhTree(tris);
        AssertThat(bvh.HasPropBounds).IsTrue();
        AssertThat(bvh.PropMax.X).IsLess(20f);
        AssertThat(bvh.PropMax.Z).IsLess(20f);
        AssertThat(bvh.RootMax.X).IsGreater(1000f);
    }

    [TestCase]
    public void BakedGiV4_PresetSettingsAndSparseBricks_CropTightlyToPlayableLitBounds()
    {
        AssertThat(Engine_LevelStaticLighting.Version).IsEqual(4u);

        (float lowCell, _, _, _, int lowMax) = Engine_LevelStaticLighting.GetPresetSettings(BakeQualityTier.Low);
        (float medCell, _, _, _, int medMax) = Engine_LevelStaticLighting.GetPresetSettings(BakeQualityTier.Medium);
        (float highCell, _, _, _, int highMax) = Engine_LevelStaticLighting.GetPresetSettings(BakeQualityTier.High);
        (float ultraCell, _, _, _, int ultraMax) = Engine_LevelStaticLighting.GetPresetSettings(BakeQualityTier.Ultra);

        AssertThat(lowCell).IsEqualApprox(1.8f, 1e-4f);
        AssertThat(lowMax).IsEqual(8192);
        AssertThat(medCell).IsEqualApprox(1.25f, 1e-4f);
        AssertThat(medMax).IsEqual(16384);
        AssertThat(highCell).IsEqualApprox(0.95f, 1e-4f);
        AssertThat(highMax).IsEqual(24576);
        AssertThat(ultraCell).IsEqualApprox(0.75f, 1e-4f);
        AssertThat(ultraMax).IsEqual(32768);

        var tris = new List<Engine_LevelShadowMaps.BvhTriangle>();
        AddBoxQuad(
            tris,
            new Vector3(-30f, 0f, -30f),
            new Vector3(30f, 0f, -30f),
            new Vector3(30f, 0f, 30f),
            new Vector3(-30f, 0f, 30f),
            Engine_LevelShadowMaps.BvhTriangle.DefaultFlags);
        AddBoxQuad(
            tris,
            new Vector3(1450f, 0f, 1450f),
            new Vector3(1550f, 0f, 1450f),
            new Vector3(1550f, 100f, 1550f),
            new Vector3(1450f, 100f, 1550f),
            Engine_LevelShadowMaps.BvhTriangle.DefaultFlags | Engine_LevelShadowMaps.BvhTriangle.FlagVista);

        var bvh = new Engine_LevelShadowMaps.BvhTree(tris);
        var lights = new[]
        {
            new BakeGiLightSpec(
                Key: 1ul,
                WorldOrigin: new Vector3(0f, 4f, 0f),
                MaxRange: 14f,
                LinearColor: new Vector3(1f, 0.8f, 0.5f),
                EffectiveEnergy: 8f,
                IsSpot: false,
                SpotForward: Vector3.Forward,
                SpotCosLimit: -1f,
                IsIndoor: false,
                Role: Engine_LevelLights.LightBakeRole.StationaryHero),
        };

        Engine_LevelStaticLighting.SparseBrickLayout layout =
            Engine_LevelStaticLighting.AllocateSparseBricks(bvh, BakeQualityTier.Medium, lights);

        AssertThat(layout.CellSize).IsLess(12.0f);
        AssertThat(layout.BrickCount).IsLessEqual(medMax);
        AssertThat(layout.BrickCount).IsGreater(0);
        AssertThat((layout.BoundsMin + layout.BoundsSize).X).IsLess(200.0f);
    }

    [TestCase]
    public void AlwaysOnFlameClassification_RoutesFlamesToAlwaysOnAndStreetlampsToNight()
    {
        AssertThat(Engine_LevelLights.IsAlwaysOnFlameFixture("Brazier_Market_01")).IsTrue();
        AssertThat(Engine_LevelLights.IsAlwaysOnFlameFixture("Torch_Wall_Sconce")).IsTrue();
        AssertThat(Engine_LevelLights.IsAlwaysOnFlameFixture("Campfire_02")).IsTrue();
        AssertThat(Engine_LevelLights.IsAlwaysOnFlameFixture("StreetLamp_Bowerstone_01")).IsFalse();
        AssertThat(Engine_LevelLights.IsAlwaysOnFlameFixture("HangingLantern_03")).IsFalse();

        // Outdoor streetlamps (even with bulb flicker) belong in the Night channel, not Always-On.
        AssertThat(Engine_LevelLights.IsBakedAlwaysOnChannel(
            isIndoorLight: false, isSyntheticFlame: false, isFlameFixture: false, initialActive: true)).IsFalse();
        AssertThat(Engine_LevelLights.IsBakedAlwaysOnChannel(
            isIndoorLight: false, isSyntheticFlame: false, isFlameFixture: true, initialActive: true)).IsTrue();
    }

    [TestCase]
    public void BakeProbesCpu_BulbClearance_IgnoresCloseFixtureHousingButOccludesDistantWall()
    {
        var tris = new List<Engine_LevelShadowMaps.BvhTriangle>();
        // Bracket 0.25 m below a bulb at (0, 2, 0): probe at (0, 0, 0) is 2.0 m away, so 0.25 m bracket
        // falls within bulbClearance (0.35 m) and must NOT self-occlude the bulb.
        AddBoxQuad(
            tris,
            new Vector3(-1f, 1.75f, -1f),
            new Vector3(1f, 1.75f, -1f),
            new Vector3(1f, 1.75f, 1f),
            new Vector3(-1f, 1.75f, 1f),
            Engine_LevelShadowMaps.BvhTriangle.DefaultFlags);
        // Solid wall 1.0 m to the right of a second bulb at (10, 2, 0), blocking probe at (12, 2, 0).
        AddBoxQuad(
            tris,
            new Vector3(11f, -1f, -2f),
            new Vector3(11f, -1f, 2f),
            new Vector3(11f, 5f, 2f),
            new Vector3(11f, 5f, -2f),
            Engine_LevelShadowMaps.BvhTriangle.DefaultFlags);

        var bvh = new Engine_LevelShadowMaps.BvhTree(tris);
        var lights = new[]
        {
            new BakeGiLightSpec(
                Key: 1ul,
                WorldOrigin: new Vector3(0f, 2f, 0f),
                MaxRange: 10f,
                LinearColor: new Vector3(1f, 1f, 1f),
                EffectiveEnergy: 8f,
                IsSpot: false,
                SpotForward: Vector3.Forward,
                SpotCosLimit: -1f,
                IsIndoor: true,
                Role: Engine_LevelLights.LightBakeRole.StaticBaked),
            new BakeGiLightSpec(
                Key: 2ul,
                WorldOrigin: new Vector3(10f, 2f, 0f),
                MaxRange: 10f,
                LinearColor: new Vector3(1f, 1f, 1f),
                EffectiveEnergy: 8f,
                IsSpot: false,
                SpotForward: Vector3.Forward,
                SpotCosLimit: -1f,
                IsIndoor: true,
                Role: Engine_LevelLights.LightBakeRole.StaticBaked),
        };

        var probes = new[] { new Vector3(0f, 0f, 0f), new Vector3(12f, 2f, 0f) };
        float[] results = new float[probes.Length * 16];
        Engine_LevelStaticLighting.BakeProbesCpu(
            bvh, lights, probes, rayCount: 8, bounces: 0, hasSky: false, isCancelled: null, results);

        // Probe 0: unoccluded past the 0.25 m bracket -> bright indoor direct light.
        AssertThat(results[0]).IsGreater(1.0f);
        // Probe 1: blocked by wall 1.0 m from bulb (beyond 0.35 m clearance) -> dark indoor channel.
        AssertThat(results[16]).IsLess(0.05f);
    }

    [TestCase]
    public void DeadTreePropPath_IdentifiesDeadTreesOnly()
    {
        AssertThat(Engine_LevelProps.IsDeadTreePropPath(@"Art\Models\Levels\Wraithmarsh\WM_Tree_Dead_V1.mdl")).IsTrue();
        AssertThat(Engine_LevelProps.IsDeadTreePropPath(@"Art\Models\Foliage\DeadTree_Spooky.mdl")).IsTrue();
        AssertThat(Engine_LevelProps.IsDeadTreePropPath(@"Art\Models\Levels\BowerLake\BL_OakTree_01.mdl")).IsFalse();
        AssertThat(Engine_LevelProps.IsDeadTreePropPath(null)).IsFalse();
    }

    [TestCase]
    public void ThemeTimeline_BlendToneMapIntoAndBlendCloudsInto_MatchAllocatingBlendsAndOverwriteCleanly()
    {
        var toneA = new ToneMapTheme { HasAny = true };
        toneA.V[0] = 1.0f;
        toneA.Present[0] = true;
        toneA.V[1] = 2.0f;
        toneA.Present[1] = true;

        var toneB = new ToneMapTheme { HasAny = true };
        toneB.V[0] = 3.0f;
        toneB.Present[0] = true;

        var toneReused = new ToneMapTheme { HasAny = true };
        toneReused.V[2] = 99.0f;
        toneReused.Present[2] = true;

        ToneMapTheme toneExpected = Engine_ThemeTimeline.BlendToneMap(toneA, toneB, 0.25f);
        Engine_ThemeTimeline.BlendToneMapInto(toneA, toneB, 0.25f, toneReused);
        AssertThat(toneReused.HasAny).IsEqual(toneExpected.HasAny);
        for (int i = 0; i < ToneMapTheme.ParamCount; i++)
        {
            AssertThat(toneReused.V[i]).IsEqualApprox(toneExpected.V[i], 1e-5f);
            AssertThat(toneReused.Present[i]).IsEqual(toneExpected.Present[i]);
        }

        var cloudA = new CloudTheme { HasAny = true };
        cloudA.Layers[0].Enabled = true;
        cloudA.Layers[0].HasBrightness = true;
        cloudA.Layers[0].Transparency = 0.8f;
        cloudA.Layers[0].Brightness = 1.2f;
        cloudA.Layers[0].Height = 400f;

        var cloudB = new CloudTheme { HasAny = true };
        cloudB.Layers[0].Enabled = true;
        cloudB.Layers[0].HasBrightness = true;
        cloudB.Layers[0].Transparency = 0.2f;
        cloudB.Layers[0].Brightness = 2.4f;
        cloudB.Layers[0].Height = 800f;

        var cloudReused = new CloudTheme { HasAny = true };
        cloudReused.Layers[2].Enabled = true;
        cloudReused.Layers[2].Transparency = 0.99f;

        CloudTheme cloudExpected = Engine_ThemeTimeline.BlendClouds(cloudA, cloudB, 0.5f);
        Engine_ThemeTimeline.BlendCloudsInto(cloudA, cloudB, 0.5f, cloudReused);
        AssertThat(cloudReused.HasAny).IsEqual(cloudExpected.HasAny);
        AssertThat(cloudReused.LayerCount).IsEqual(cloudExpected.LayerCount);
        for (int i = 0; i < 4; i++)
        {
            AssertThat(cloudReused.Layers[i].Enabled).IsEqual(cloudExpected.Layers[i].Enabled);
            AssertThat(cloudReused.Layers[i].Transparency).IsEqualApprox(cloudExpected.Layers[i].Transparency, 1e-5f);
            AssertThat(cloudReused.Layers[i].Brightness).IsEqualApprox(cloudExpected.Layers[i].Brightness, 1e-5f);
            AssertThat(cloudReused.Layers[i].Height).IsEqualApprox(cloudExpected.Layers[i].Height, 1e-4f);
        }
    }
}
