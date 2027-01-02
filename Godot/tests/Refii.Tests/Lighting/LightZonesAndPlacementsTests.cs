namespace Refii.Tests.Lighting;

using System;
using System.Collections.Generic;
using GdUnit4;
using static GdUnit4.Assertions;
using Godot;
using Refii.Core;
using Refii.Gdb;
using Refii.Level;
using Refii.Lighting;
using Refii.Models;

/// <summary>
/// Unit and feature tests verifying placed light GDB parsing (`IgnoreZoning`, flame-FX fallback),
/// CECBuilding light/prop zone resolution (market stalls, building exterior vs. interior split),
/// and indoor/outdoor light culling rules (`Engine_LightShadowBudget.ShouldCullForBuildingZone`).
/// </summary>
[TestSuite]
public class LightZonesAndPlacementsTests
{
    private static uint FloatBits(float v) => unchecked((uint)BitConverter.SingleToInt32Bits(v));

    [TestCase]
    public void SphereInView_CorrectlyIdentifiesVisibility()
    {
        // Outward-pointing frustum planes (as returned by Godot 4 Camera3D.GetFrustum):
        // Looking down -Z from origin (0, 0, 0)
        var frustum = new Plane[]
        {
            new Plane(new Vector3(0, 0, 1), -0.05f),   // Near: pointing +Z (backwards)
            new Plane(new Vector3(0, 0, -1), 100.0f),  // Far: pointing -Z (forwards)
            new Plane(new Vector3(-1, 0, 0), 50.0f),   // Left: pointing -X
            new Plane(new Vector3(1, 0, 0), 50.0f),    // Right: pointing +X
            new Plane(new Vector3(0, -1, 0), 50.0f),   // Bottom: pointing -Y
            new Plane(new Vector3(0, 1, 0), 50.0f)     // Top: pointing +Y
        };

        // 1. Inside frustum (in front of camera at Z = -10): distance to all outward planes is negative
        AssertThat(Engine_LightShadowBudget.SphereInView(frustum, new Vector3(0, 0, -10), 1.0f)).IsTrue();

        // 2. Strictly behind camera (at Z = +5, distance to near plane is +5.05 > 1.0f)
        AssertThat(Engine_LightShadowBudget.SphereInView(frustum, new Vector3(0, 0, 5), 1.0f)).IsFalse();

        // 3. Behind camera at Z = 0.2m, but radius is 1.5m (reaches across near plane into view)
        AssertThat(Engine_LightShadowBudget.SphereInView(frustum, new Vector3(0, 0, 0.2f), 1.5f)).IsTrue();

        // 4. Strictly outside right plane (at X = 60, distance is 10 > 2.0f)
        AssertThat(Engine_LightShadowBudget.SphereInView(frustum, new Vector3(60, 0, -10), 2.0f)).IsFalse();

        // 5. Outside right plane at X = 51, but sphere radius 2.0m reaches inside (distance 1.0 <= 2.0f)
        AssertThat(Engine_LightShadowBudget.SphereInView(frustum, new Vector3(51, 0, -10), 2.0f)).IsTrue();
    }

    [TestCase]
    public void TryRead_ReadsIgnoreZoningAndInheritedLightProperties()
    {
        var db = new GdbPatchDatabase();

        const uint colourHash = 0x10000001u;
        var colourRec = new GdbPatchEntry(colourHash, 0x01);
        colourRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Red, GdbFieldType.Int, 255));
        colourRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Green, GdbFieldType.Int, 180));
        colourRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Blue, GdbFieldType.Int, 90));
        db.Entries.Add(colourRec);

        const uint compHash = 0x10000002u;
        var compRec = new GdbPatchEntry(compHash, 0x01);
        compRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.LightType, GdbFieldType.Int, Engine_LevelLights.LightTypePoint));
        compRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Range, GdbFieldType.Float, FloatBits(8.0f)));
        compRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Intensity, GdbFieldType.Float, FloatBits(15.0f)));
        compRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Colour, GdbFieldType.Reference, colourHash));
        compRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.IgnoreZoning, GdbFieldType.Bool, 1u));
        db.Entries.Add(compRec);

        const uint entityHash = 0x10000003u;
        var entityRec = new GdbPatchEntry(entityHash, 0x01);
        entityRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.GraphicAppearanceLightComponent, GdbFieldType.Reference, compHash));
        db.Entries.Add(entityRec);

        byte[] bytes = GdbWriter.Serialize(db);
        AssertThat(GdbView.TryParse(bytes, out GdbView view, out _)).IsTrue();

        var views = new List<GdbView> { view };
        AssertThat(Engine_LevelLights.TryRead(entityHash, views, out Engine_LevelLights.LightPlacement light)).IsTrue();
        AssertThat(light.Active).IsTrue();
        AssertThat(light.IgnoreZoning).IsTrue();
        AssertThat(light.Range).IsEqual(8.0f);
        AssertThat(light.Intensity).IsEqual(15.0f);
        AssertThat(light.Dummy).IsEqual(Engine_LevelLights.LightDummy);
    }

    [TestCase]
    public void LightBearing_IncludesBothAuthoredLightsAndFlameFxFixtures()
    {
        var db = new GdbPatchDatabase();

        // 1. Authored light placement (e.g. ThagsCave_BrazierFloor)
        const uint compHash = 0x20000001u;
        var compRec = new GdbPatchEntry(compHash, 0x01);
        compRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.LightType, GdbFieldType.Int, Engine_LevelLights.LightTypePoint));
        compRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Range, GdbFieldType.Float, FloatBits(8.0f)));
        db.Entries.Add(compRec);

        const uint brazierHash = 0x20000002u;
        var brazierRec = new GdbPatchEntry(brazierHash, 0x01);
        brazierRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.GraphicAppearanceLightComponent, GdbFieldType.Reference, compHash));
        db.Entries.Add(brazierRec);

        // 2. Flame FX fixture without GraphicAppearanceLightComponent (e.g. NewObjectBuildingBSMarketstall_4)
        const string lampDummy = "Prop.FX.Particle.FXENV_Lamp_Flame_01.par";
        uint lampDummyHash = Engine_GameHash.Fnv1(lampDummy);
        db.Names[lampDummyHash] = lampDummy;

        const uint fxItemHash = 0x20000003u;
        var fxItemRec = new GdbPatchEntry(fxItemHash, 0x01);
        fxItemRec.Properties.Add(new GdbPatchProperty(Engine_LevelFx.ParticleEmitter, GdbFieldType.String, 0x4AA5F7DAu));
        fxItemRec.Properties.Add(new GdbPatchProperty(Engine_LevelFx.DummyObject, GdbFieldType.String, lampDummyHash));
        db.Entries.Add(fxItemRec);

        const uint stallHash = 0x20000005u;
        var stallRec = new GdbPatchEntry(stallHash, 0x01);
        stallRec.Properties.Add(new GdbPatchProperty(Engine_LevelFx.ParticleEmitter, GdbFieldType.Reference, fxItemHash));
        db.Entries.Add(stallRec);

        // 3. Non-flame FX fixture (e.g. chimney smoke) should NOT be marked light-bearing
        const string smokeDummy = "Prop.FX.Particle.FX_Chimney_Smoke_01.par";
        uint smokeDummyHash = Engine_GameHash.Fnv1(smokeDummy);
        db.Names[smokeDummyHash] = smokeDummy;

        const uint smokeItemHash = 0x20000006u;
        var smokeItemRec = new GdbPatchEntry(smokeItemHash, 0x01);
        smokeItemRec.Properties.Add(new GdbPatchProperty(Engine_LevelFx.ParticleEmitter, GdbFieldType.String, 0x11111111u));
        smokeItemRec.Properties.Add(new GdbPatchProperty(Engine_LevelFx.DummyObject, GdbFieldType.String, smokeDummyHash));
        db.Entries.Add(smokeItemRec);

        const uint houseHash = 0x20000008u;
        var houseRec = new GdbPatchEntry(houseHash, 0x01);
        houseRec.Properties.Add(new GdbPatchProperty(Engine_LevelFx.ParticleEmitter, GdbFieldType.Reference, smokeItemHash));
        db.Entries.Add(houseRec);

        byte[] bytes = GdbWriter.Serialize(db);
        AssertThat(GdbView.TryParse(bytes, out GdbView view, out _)).IsTrue();

        var placements = new List<GdbPlacement>
        {
            new() { Hash = brazierHash, EntityName = "ThagsCave_BrazierFloor_1" },
            new() { Hash = stallHash, EntityName = "NewObjectBuildingBSMarketstall_4" },
            new() { Hash = houseHash, EntityName = "NewObjectBuildingBWSHouse1" },
        };

        HashSet<uint> bearing = Engine_LevelLights.LightBearing(view, new List<GdbView>(), placements);
        AssertThat(bearing.Contains(brazierHash)).IsTrue();
        AssertThat(bearing.Contains(stallHash)).IsTrue();
        AssertThat(bearing.Contains(houseHash)).IsFalse();
    }

    [TestCase]
    public void ResolveLightZone_HandlesIgnoreZoningAndBuildingHostedStallLights()
    {
        // GiftMarketstall: record = 0x830D537F, CECBuilding rawZone = 0x030D537F (record & 0x7FFFFFFF).
        // In sub_825C2108, CECGraphicAppearanceLight never takes the CECBuilding override; its zone is Outdoors (1).
        const uint giftStallRecord = 0x830D537Fu;
        const uint giftStallRawZone = 0x030D537Fu;
        AssertThat(Engine_LightZones.ResolveLightZone(giftStallRecord, giftStallRawZone, ignoreZoning: false))
            .IsEqual(Engine_ClassicZones.Outdoors);

        // Interior room light placed inside a building: record = 0x99887766, enclosing building zone = 0x12345678.
        const uint roomLightRecord = 0x99887766u;
        const uint buildingZone = 0x12345678u;
        AssertThat(Engine_LightZones.ResolveLightZone(roomLightRecord, buildingZone, ignoreZoning: false))
            .IsEqual(buildingZone);

        // IgnoreZoning = true always forces zone 0 (lights all zones).
        AssertThat(Engine_LightZones.ResolveLightZone(roomLightRecord, buildingZone, ignoreZoning: true))
            .IsEqual(0u);
    }

    [TestCase]
    public void ResolvePropZone_KeepsABuildingsOwnZoneExceptOnItsFacade()
    {
        const uint record = 0x830D537Fu;
        const uint building = 0x030D537Fu;
        const uint caravan = 0x11111111u;
        const uint facade = 0x22222222u;
        const uint room = 0x33333333u;
        uint[] parts = [facade, room];
        uint[] interiors = [room];

        AssertThat(Engine_LightZones.ResolvePropZone(record, building, caravan, [], [])).IsEqual(building);
        AssertThat(Engine_LightZones.ResolvePropZone(record, building, room, parts, interiors)).IsEqual(building);
        AssertThat(Engine_LightZones.ResolvePropZone(record, building, facade, parts, interiors))
            .IsEqual(Engine_ClassicZones.Outdoors);
    }

    [TestCase]
    public void ZonedShell_IsLitByTheSunAndItsOwnLampsButNotByStreetLamps()
    {
        System.Environment.SetEnvironmentVariable("REFII_LIGHTING_MODEL", "modern");
        bool interior = Engine_LightingFrame.CurrentInterior;
        try
        {
            Engine_LightingFrame.CurrentInterior = false;
            const uint building = 0x030D537Fu;
            foreach (uint layers in new[] { Engine_ReflectionLayer.ReflectedLayers, Engine_LevelLights.LampHostLayerMask })
            {
                uint shell = Engine_LightZones.ZonedShell(layers, building);
                AssertThat(shell & Engine_LevelLighting.OutdoorSunCullMask).IsNotEqual(0u);
                AssertThat(shell & Engine_LevelLighting.ResolveSunShadowCasterMask(true, true)).IsNotEqual(0u);
                AssertThat(shell & Engine_LightZones.IndoorCullMask).IsNotEqual(0u);
                AssertThat(shell & Engine_LightZones.OutdoorCullMask).IsEqual(0u);
                AssertThat(shell & Engine_ReflectionLayer.Mask).IsEqual(layers & Engine_ReflectionLayer.Mask);
                AssertThat(Engine_LightZones.IsEnclosed(shell)).IsFalse();

                uint room = Engine_LightZones.Zoned(layers, building);
                AssertThat(room & Engine_LevelLighting.OutdoorSunCullMask).IsEqual(0u);
                AssertThat(Engine_LightZones.IsEnclosed(room)).IsTrue();

                AssertThat(Engine_LightZones.ZonedShell(layers, Engine_ClassicZones.Outdoors)).IsEqual(layers);
            }
        }
        finally
        {
            Engine_LightingFrame.CurrentInterior = interior;
            System.Environment.SetEnvironmentVariable("REFII_LIGHTING_MODEL", null);
        }
    }

    [TestCase]
    public void EvaluateLightingFrame_BlackSkyCaveWithMainLight_ReportsHasSkyFalse()
    {
        System.Environment.SetEnvironmentVariable("REFII_LIGHTING_MODEL", "modern");
        System.Environment.SetEnvironmentVariable("REFII_SUN_SHADOWS", "1");
        System.Environment.SetEnvironmentVariable("REFII_INTERIOR_NEUTRAL", "0");
        System.Environment.SetEnvironmentVariable("REFII_INTERIOR_AMBIENT", "1");
        try
        {
            var skyTheme = new SkyTheme();
            var skyFrame = new SkyFrame();
            skyFrame.MainLightDirection[1] = 0.7f;
            skyFrame.MainLightDirection[2] = 0.7f;
            // Black sky dome (SkyTop = 0, SkyBottom = 0), as in ThagsCave.
            Array.Clear(skyFrame.SkyTop, 0, skyFrame.SkyTop.Length);
            Array.Clear(skyFrame.SkyBottom, 0, skyFrame.SkyBottom.Length);
            var lighting = new LightingTheme
            {
                HasMainLightColour = true,
                HasAmbientColour = true,
            };
            lighting.MainLightColour[0] = 1.0f;
            lighting.MainLightColour[1] = 0.58f;
            lighting.MainLightColour[2] = 0.0f;
            lighting.AmbientColour[0] = 0.05f;
            lighting.AmbientColour[1] = 0.05f;
            lighting.AmbientColour[2] = 0.05f;

            LightingFrame frame = Engine_LightingFrame.Evaluate(skyTheme, lighting, skyFrame);
            AssertThat(frame.HasSky).IsFalse();
            AssertThat(frame.SkylightWeight).IsEqual(0.0f);
        }
        finally
        {
            System.Environment.SetEnvironmentVariable("REFII_LIGHTING_MODEL", null);
            System.Environment.SetEnvironmentVariable("REFII_SUN_SHADOWS", null);
            System.Environment.SetEnvironmentVariable("REFII_INTERIOR_NEUTRAL", null);
            System.Environment.SetEnvironmentVariable("REFII_INTERIOR_AMBIENT", null);
        }
    }

    [TestCase]
    public void ShouldCullForBuildingZone_OnlyCullsOtherBuildingWhenIndoorsAndCasterMaskIncludesIndoors()
    {
        // Every shadow-casting placed light includes StaticCasterMask (1u | IndoorMask) so exterior walls,
        // interior walls/floors/ceilings and static props always cast shadows and block light bleed.
        // Only lights selected for the dynamic entity shadow budget include EntityCasterLayerMask.
        // Neither mask ever includes LampHostLayerMask or IndoorLampHostMask (no self-shadowing).
        uint staticOnlyMask = Engine_LevelLights.CasterMaskOf(includeDynamicEntities: false);
        AssertThat((staticOnlyMask & 1u) != 0u).IsTrue();
        AssertThat((staticOnlyMask & Engine_LightZones.IndoorMask) != 0u).IsTrue();
        AssertThat((staticOnlyMask & Engine_LevelLights.EntityCasterLayerMask) == 0u).IsTrue();
        AssertThat((staticOnlyMask & Engine_LevelLights.LampHostLayerMask) == 0u).IsTrue();
        AssertThat((staticOnlyMask & Engine_LightZones.IndoorLampHostMask) == 0u).IsTrue();

        uint dynamicMask = Engine_LevelLights.CasterMaskOf(includeDynamicEntities: true);
        AssertThat((dynamicMask & 1u) != 0u).IsTrue();
        AssertThat((dynamicMask & Engine_LightZones.IndoorMask) != 0u).IsTrue();
        AssertThat((dynamicMask & Engine_LevelLights.EntityCasterLayerMask) != 0u).IsTrue();
        AssertThat((dynamicMask & Engine_LevelLights.LampHostLayerMask) == 0u).IsTrue();
        AssertThat((dynamicMask & Engine_LightZones.IndoorLampHostMask) == 0u).IsTrue();

        const uint houseA = 0x01111111u;
        const uint houseB = 0x02222222u;

        // 1. Interior/cave level (e.g. ThagsCave): never cull lights for building zones.
        AssertThat(Engine_LightShadowBudget.ShouldCullForBuildingZone(
            viewerIndoors: true,
            isInteriorLevel: true,
            isIndoorLight: false,
            lightZone: Engine_ClassicZones.Outdoors,
            heroZone: Engine_ClassicZones.Outdoors)).IsFalse();

        // 2. Viewer outdoors: never cull indoor lights by building zone (frustum and global range handle culling).
        AssertThat(Engine_LightShadowBudget.ShouldCullForBuildingZone(
            viewerIndoors: false,
            isInteriorLevel: false,
            isIndoorLight: true,
            lightZone: houseA,
            heroZone: Engine_ClassicZones.Outdoors)).IsFalse();

        // 3. Viewer indoors inside House A: outdoor lights remain visible through windows/doors,
        //    and lights in House A remain active, while lights in adjacent House B are culled.
        AssertThat(Engine_LightShadowBudget.ShouldCullForBuildingZone(
            viewerIndoors: true,
            isInteriorLevel: false,
            isIndoorLight: false,
            lightZone: Engine_ClassicZones.Outdoors,
            heroZone: houseA)).IsFalse();

        AssertThat(Engine_LightShadowBudget.ShouldCullForBuildingZone(
            viewerIndoors: true,
            isInteriorLevel: false,
            isIndoorLight: true,
            lightZone: houseA,
            heroZone: houseA)).IsFalse();

        AssertThat(Engine_LightShadowBudget.ShouldCullForBuildingZone(
            viewerIndoors: true,
            isInteriorLevel: false,
            isIndoorLight: true,
            lightZone: houseB,
            heroZone: houseA)).IsTrue();

        (float smallHalf, float smallGuard) = Engine_LightShadowBudget.ComputeLightHiZProbe(1.0f);
        AssertThat(smallHalf).IsEqual(0.65f);
        AssertThat(smallGuard).IsEqual(0.75f);

        (float midHalf, _) = Engine_LightShadowBudget.ComputeLightHiZProbe(5.0f);
        AssertThat(midHalf).IsEqual(1.5f);

        (float largeHalf, float largeGuard) = Engine_LightShadowBudget.ComputeLightHiZProbe(15.0f);
        AssertThat(largeHalf).IsEqual(2.25f);
        AssertThat(largeGuard).IsEqual(0.75f);
    }

    [TestCase]
    public void AlignLightDummyToFlame_LowersElevatedChandelierAndStreetlampDummiesToFlameHeight()
    {
        // 1. BS_Light_Ceiling.mdl: Prop.Layout.Light is at Y = 0.698 (up on the suspension chain),
        //    while the 4 ring lamp flames sit at Y = 0.394 (and Att[0] sits at Y = 0.005).
        var chandelierLight = new Transform3D(Basis.Identity, new Vector3(0.0f, 0.698f, -0.011f));
        var chandelierFlames = new List<Vector3>
        {
            new(0.002f, 0.005f, -0.005f),
            new(0.002f, 0.394f, -0.713f),
            new(-0.706f, 0.394f, -0.005f),
            new(0.002f, 0.394f, 0.704f),
            new(0.711f, 0.394f, -0.005f),
        };
        Transform3D alignedChandelier = Engine_LevelLights.AlignLightDummyToFlame(chandelierLight, chandelierFlames);
        AssertThat(Mathf.IsEqualApprox(alignedChandelier.Origin.Y, 0.394f, 0.001f)).IsTrue();

        // 2. BS_Lights_Town.mdl: Layout_Light_DummyObject is at Y = 3.397 (in the top cap),
        //    while FX_Particle_DummyObject is at Y = 3.214 (inside the glass globe).
        var streetlampLight = new Transform3D(Basis.Identity, new Vector3(0.0f, 3.397f, -0.457f));
        var streetlampFlames = new List<Vector3> { new(0.0f, 3.214f, -0.453f) };
        Transform3D alignedStreetlamp = Engine_LevelLights.AlignLightDummyToFlame(streetlampLight, streetlampFlames);
        AssertThat(Mathf.IsEqualApprox(alignedStreetlamp.Origin.Y, 3.214f, 0.001f)).IsTrue();

        // 3. ESA_Fireplace_Grate_Large.mdl: floor grate flame at Y = 0.305 (<= 0.35f) stays at Y = 0.386.
        var fireplaceLight = new Transform3D(Basis.Identity, new Vector3(0.003f, 0.386f, -0.022f));
        var fireplaceFlames = new List<Vector3> { new(0.0f, 0.305f, 0.0f) };
        Transform3D alignedFireplace = Engine_LevelLights.AlignLightDummyToFlame(fireplaceLight, fireplaceFlames);
        AssertThat(Mathf.IsEqualApprox(alignedFireplace.Origin.Y, 0.386f, 0.001f)).IsTrue();
    }

    [TestCase]
    public void ScoreDynamicEntityShadowLight_PrioritizesSameFloorLightsOverUpperAndLowerStories()
    {
        const uint tavernZone = 0x1E65CC19u;
        var heroDownstairs = new Vector3(-118.4f, 40.38f, 294.3f);

        // Downstairs chandelier (same floor, Y = 43.44, dy = +3.06m) vs. upstairs chandelier directly
        // overhead on the second floor (Y = 49.35, dy = +8.97m).
        var downstairsChandelier = new Vector3(-117.7f, 43.44f, 291.7f);
        var upstairsChandelier = new Vector3(-117.6f, 49.35f, 291.6f);

        float downstairsScore = Engine_LightShadowBudget.ScoreDynamicEntityShadowLight(
            downstairsChandelier,
            heroDownstairs,
            range: 9.0f,
            baseEnergy: 9.0f,
            viewerIndoors: true,
            isInteriorLevel: false,
            isIndoorLight: true,
            lightZone: tavernZone,
            heroZone: tavernZone);

        float upstairsScore = Engine_LightShadowBudget.ScoreDynamicEntityShadowLight(
            upstairsChandelier,
            heroDownstairs,
            range: 9.0f,
            baseEnergy: 9.0f,
            viewerIndoors: true,
            isInteriorLevel: false,
            isIndoorLight: true,
            lightZone: tavernZone,
            heroZone: tavernZone);

        AssertThat(downstairsScore < upstairsScore).IsTrue();
        AssertThat(upstairsScore > downstairsScore * 10.0f).IsTrue();

        // Outdoor streetlight is ineligible to cast a dynamic entity shadow on an indoor player.
        float outdoorScoreWhenIndoors = Engine_LightShadowBudget.ScoreDynamicEntityShadowLight(
            new Vector3(-115.0f, 42.0f, 290.0f),
            heroDownstairs,
            range: 12.0f,
            baseEnergy: 12.0f,
            viewerIndoors: true,
            isInteriorLevel: false,
            isIndoorLight: false,
            lightZone: Engine_ClassicZones.Outdoors,
            heroZone: tavernZone);
        AssertThat(outdoorScoreWhenIndoors).IsEqual(float.MaxValue);
    }

    [TestCase]
    public void BuildingInteriorLightScales_IsolateTownBuildingsFromCaves()
    {
        Engine_LightingFrame.CurrentInterior = false;

        // 1. Indoor light in an outdoor level excludes outdoor Layer 1 and outdoor EntityCasterLayerMask from its
        //    ShadowCasterMask so its 6 cube faces only draw IndoorMask (+ IndoorEntityCasterMask when dynamic).
        uint indoorStaticMask = Engine_LevelLights.CasterMaskOf(includeDynamicEntities: false, isIndoorLight: true);
        AssertThat((indoorStaticMask & 1u) == 0u).IsTrue();
        AssertThat((indoorStaticMask & Engine_LightZones.IndoorMask) != 0u).IsTrue();
        AssertThat((indoorStaticMask & Engine_LevelLights.EntityCasterLayerMask) == 0u).IsTrue();
        AssertThat((indoorStaticMask & Engine_LevelLights.IndoorEntityCasterMask) == 0u).IsTrue();

        uint indoorDynamicMask = Engine_LevelLights.CasterMaskOf(includeDynamicEntities: true, isIndoorLight: true);
        AssertThat((indoorDynamicMask & 1u) == 0u).IsTrue();
        AssertThat((indoorDynamicMask & Engine_LightZones.IndoorMask) != 0u).IsTrue();
        AssertThat((indoorDynamicMask & Engine_LevelLights.IndoorEntityCasterMask) != 0u).IsTrue();
        AssertThat((indoorDynamicMask & Engine_LevelLights.EntityCasterLayerMask) == 0u).IsTrue();

        // 2. Live CVar tuning via Engine_RefiiConfig.TrySetGodotCvar updates building interior scales.
        AssertThat(Engine_RefiiConfig.TrySetGodotCvar("placed_light_scale", "1.5")).IsTrue();
        AssertThat(Engine_RefiiConfig.TrySetGodotCvar("placed_light_reach_scale", "1.5")).IsTrue();
        AssertThat(Engine_RefiiConfig.TrySetGodotCvar("building_interior_light_scale", "0.5")).IsTrue();
        AssertThat(Engine_RefiiConfig.TrySetGodotCvar("building_interior_reach_scale", "1.0")).IsTrue();
        AssertThat(Engine_RefiiConfig.TrySetGodotCvar("building_interior_ambient_scale", "0.25")).IsTrue();

        // 2a. Outdoor fixture uses ModernBaseEnergyScale (3.5) * placed_light_scale (1.5) = 5.25x and ModernBaseReachScale (1.5) * placed_light_reach_scale (1.5) = 2.25x.
        Engine_LevelLights.ComputeEffectiveLightValues(
            rawIntensity: 10.0f,
            rawRange: 8.0f,
            isIndoorLight: false,
            out float outdoorEnergy,
            out float outdoorRange);
        AssertThat(Mathf.IsEqualApprox(outdoorEnergy, 52.5f, 0.001f)).IsTrue();
        AssertThat(Mathf.IsEqualApprox(outdoorRange, 18.0f, 0.001f)).IsTrue();

        // 2b. Town building indoor fixture uses ModernBaseEnergyScale (3.5) * placed_light_scale (1.5) * building_interior_light_scale (0.5) = 2.625x, and ModernBaseReachScale (1.5) * placed_light_reach_scale (1.5) * reach (1.0) = 2.25x.
        Engine_LevelLights.ComputeEffectiveLightValues(
            rawIntensity: 10.0f,
            rawRange: 8.0f,
            isIndoorLight: true,
            out float indoorEnergy,
            out float indoorRange);
        AssertThat(Mathf.IsEqualApprox(indoorEnergy, 26.25f, 0.001f)).IsTrue();
        AssertThat(Mathf.IsEqualApprox(indoorRange, 18.0f, 0.001f)).IsTrue();

        // 2c. A level with no sky (CurrentInterior = true) applies ModernBaseEnergyScale * placed_light_scale and
        //     ModernBaseReachScale * placed_light_reach_scale, while ignoring building_interior_*.
        Engine_LightingFrame.CurrentInterior = true;
        Engine_LevelLights.ComputeEffectiveLightValues(
            rawIntensity: 10.0f,
            rawRange: 8.0f,
            isIndoorLight: true,
            out float caveEnergy,
            out float caveRange);
        AssertThat(Mathf.IsEqualApprox(caveEnergy, 52.5f, 0.001f)).IsTrue();
        AssertThat(Mathf.IsEqualApprox(caveRange, 18.0f, 0.001f)).IsTrue();

        Engine_LightingFrame.CurrentInterior = false;
        Engine_RefiiConfig.TrySetGodotCvar("placed_light_scale", "1.0");
        Engine_RefiiConfig.TrySetGodotCvar("placed_light_reach_scale", "1.0");
        Engine_RefiiConfig.TrySetGodotCvar("building_interior_light_scale", "1.0");

        // Verify vanilla 1.0x baseline defaults:
        AssertThat(Mathf.IsEqualApprox(Engine_LevelLights.PlacedScale, 1.0f, 0.001f)).IsTrue();
        AssertThat(Mathf.IsEqualApprox(Engine_LevelLights.PlacedRange, 1.0f, 0.001f)).IsTrue();
        AssertThat(Mathf.IsEqualApprox(Engine_LevelLights.BuildingInteriorLightScale, 1.0f, 0.001f)).IsTrue();

        // 3. fable_ambient_scale per-instance decoupling check
        Engine_RefiiConfig.TrySetGodotCvar("modern_tone_curve", "fable");
        AssertThat(Mathf.IsEqualApprox(Engine_LevelBakedLighting.BuildingInteriorAmbientScale, 0.25f, 0.001f)).IsTrue();
        Engine_RefiiConfig.TrySetGodotCvar("building_interior_ambient_scale", "1.0");
        AssertThat(Mathf.IsEqualApprox(Engine_LevelBakedLighting.BuildingInteriorAmbientScale, 1.0f, 0.001f)).IsTrue();
        bool outdoorIsIndoor = (1u & (Engine_LightZones.IndoorMask | Engine_LightZones.IndoorLampHostMask)) != 0u;
        AssertThat(outdoorIsIndoor).IsFalse();
        bool indoorIsIndoor = (Engine_LightZones.IndoorMask & (Engine_LightZones.IndoorMask | Engine_LightZones.IndoorLampHostMask)) != 0u;
        AssertThat(indoorIsIndoor).IsTrue();
    }

    [TestCase]
    public void TestPlacedLightBakeMode_IsDynamicToPreventSdfgiScrollAccumulation()
    {
        // Placed level lights must use Light3D.BakeMode.Dynamic (not Static) so Godot 4's SDFGI
        // does not additively re-accumulate static light energy into process_voxels[].light
        // every time a cascade scrolls as the player moves back and forth.
        AssertThat(Engine_LevelLights.PlacedLightBakeMode).IsEqual(Light3D.BakeMode.Dynamic);
        AssertThat(Engine_LevelLights.PlacedLightBakeMode).IsNotEqual(Light3D.BakeMode.Static);
    }

    [TestCase]
    public void SyntheticFlameLights_ClustersMultiFlameFixturesAndCentersAtCentroid_AndKeepsSeparateFixturesDistinct()
    {
        Engine_LevelFx.ClearCaches();

        var db = new GdbPatchDatabase();

        const string flameDummy = "Prop.FX.Particle.FX_Candle_Flame_01.par";
        uint flameDummyHash = Engine_GameHash.Fnv1(flameDummy);
        db.Names[flameDummyHash] = flameDummy;

        const string lanternDummy = "Prop.FX.Particle.FXENV_Lamp_Flame_01.par";
        uint lanternDummyHash = Engine_GameHash.Fnv1(lanternDummy);
        db.Names[lanternDummyHash] = lanternDummy;

        // Model skeleton mock with attachments
        const string candleModel = "Art/Environment/Shared assets/Lights/dotXSI/RS_TOG_Candle_V1.mdl";
        const string lanternModel = "Art/Environment/Shared assets/Lights/dotXSI/RS_Hanging_Lantern.mdl";

        var candleGmd = Engine_GmdSkeleton.CreateForTesting(
            names: Array.Empty<string>(),
            parents: Array.Empty<int>(),
            locals: Array.Empty<Transform3D>(),
            attachments: new[]
            {
                new GmdAttachment(flameDummy, Transform3D.Identity, -1)
            });
        Engine_LevelFx.InjectGmdForTesting(candleModel, candleGmd);

        var lanternGmd = Engine_GmdSkeleton.CreateForTesting(
            names: Array.Empty<string>(),
            parents: Array.Empty<int>(),
            locals: Array.Empty<Transform3D>(),
            attachments: new[]
            {
                new GmdAttachment(lanternDummy, Transform3D.Identity, -1)
            });
        Engine_LevelFx.InjectGmdForTesting(lanternModel, lanternGmd);

        var modelPaths = new Dictionary<uint, string>();
        var placements = new List<GdbPlacement>();

        // 1. Fixture A: 5 candle placements on a stand within 0.25m horizontal radius at Y = 45.0
        Vector3[] candleOffsets =
        {
            new(-0.15f, 0.0f, -0.10f),
            new(0.12f, 0.02f, -0.14f),
            new(0.00f, -0.01f, 0.16f),
            new(-0.11f, 0.01f, 0.12f),
            new(0.14f, -0.02f, 0.08f)
        };
        Vector3 fixtureACenter = new Vector3(348.65f, 45.28f, 166.92f);
        Vector3 expectedFixtureACentroid = Vector3.Zero;

        uint fxItemCandleHash = 0x30000001u;
        var fxItemCandle = new GdbPatchEntry(fxItemCandleHash, 0x01);
        fxItemCandle.Properties.Add(new GdbPatchProperty(Engine_LevelFx.ParticleEmitter, GdbFieldType.String, 0x6E4BB265u));
        fxItemCandle.Properties.Add(new GdbPatchProperty(Engine_LevelFx.DummyObject, GdbFieldType.String, flameDummyHash));
        db.Entries.Add(fxItemCandle);

        for (int i = 0; i < candleOffsets.Length; i++)
        {
            uint candleHash = (uint)(0x31000000 + i);
            var candleRec = new GdbPatchEntry(candleHash, 0x01);
            candleRec.Properties.Add(new GdbPatchProperty(Engine_LevelFx.ParticleEmitter, GdbFieldType.Reference, fxItemCandleHash));
            db.Entries.Add(candleRec);

            Vector3 pos = fixtureACenter + candleOffsets[i];
            expectedFixtureACentroid += pos;

            (float fx, float fy, float fz) = GdbTransformMath.ToFablePosition(pos);
            placements.Add(new GdbPlacement
            {
                Hash = candleHash,
                EntityName = $"Candle_{i}",
                X = fx,
                Y = fy,
                Z = fz
            });
            modelPaths[candleHash] = candleModel;
        }
        expectedFixtureACentroid /= candleOffsets.Length;

        // 2. Fixture B: An adjacent lantern placed 1.5m away horizontally (should NOT cluster with Fixture A)
        uint lanternHash = 0x32000001u;
        uint fxItemLanternHash = 0x30000002u;
        var fxItemLantern = new GdbPatchEntry(fxItemLanternHash, 0x01);
        fxItemLantern.Properties.Add(new GdbPatchProperty(Engine_LevelFx.ParticleEmitter, GdbFieldType.String, 0x48A6D808u));
        fxItemLantern.Properties.Add(new GdbPatchProperty(Engine_LevelFx.DummyObject, GdbFieldType.String, lanternDummyHash));
        db.Entries.Add(fxItemLantern);

        var lanternRec = new GdbPatchEntry(lanternHash, 0x01);
        lanternRec.Properties.Add(new GdbPatchProperty(Engine_LevelFx.ParticleEmitter, GdbFieldType.Reference, fxItemLanternHash));
        db.Entries.Add(lanternRec);

        Vector3 lanternPos = fixtureACenter + new Vector3(1.5f, 0.0f, 0.0f);
        (float lx, float ly, float lz) = GdbTransformMath.ToFablePosition(lanternPos);
        placements.Add(new GdbPlacement
        {
            Hash = lanternHash,
            EntityName = "Adjacent_Lantern",
            X = lx,
            Y = ly,
            Z = lz
        });
        modelPaths[lanternHash] = lanternModel;

        // 3. Fixture C: An elevated ceiling lamp directly above Fixture A by 1.8m (vertical tier check)
        uint highLampHash = 0x33000001u;
        var highLampRec = new GdbPatchEntry(highLampHash, 0x01);
        highLampRec.Properties.Add(new GdbPatchProperty(Engine_LevelFx.ParticleEmitter, GdbFieldType.Reference, fxItemLanternHash));
        db.Entries.Add(highLampRec);

        Vector3 highLampPos = fixtureACenter + new Vector3(0.0f, 1.8f, 0.0f);
        (float hx, float hy, float hz) = GdbTransformMath.ToFablePosition(highLampPos);
        placements.Add(new GdbPlacement
        {
            Hash = highLampHash,
            EntityName = "High_Lamp",
            X = hx,
            Y = hy,
            Z = hz
        });
        modelPaths[highLampHash] = lanternModel;

        byte[] bytes = GdbWriter.Serialize(db);
        AssertThat(GdbView.TryParse(bytes, out GdbView view, out _)).IsTrue();

        var hosts = new HashSet<uint>();
        List<Engine_LevelLights.ResolvedLightInstance> resolved = Engine_LevelLights.ResolvePlacements(
            view,
            new List<GdbView>(),
            placements,
            modelPaths,
            hosts,
            out int dup,
            out int dupElsewhere);

        // Verification:
        // Fixture A (5 candles) merged into 1 light.
        // Fixture B (lantern 1.5m away) emitted 1 light.
        // Fixture C (elevated lamp 1.8m up) emitted 1 light.
        // Total lights resolved should be exactly 3!
        AssertThat(resolved.Count).IsEqual(3);

        // Find the clustered light for Fixture A (member of 0x31000000..0x31000004)
        Engine_LevelLights.ResolvedLightInstance candleLight =
            resolved.Find(r => r.Entity >= 0x31000000u && r.Entity <= 0x31000004u);
        AssertThat(candleLight.Entity).IsNotEqual(0u);

        // Verify the clustered light is placed at the exact centroid
        AssertThat(candleLight.Transform.Origin.DistanceTo(expectedFixtureACentroid))
            .IsLess(0.001f);

        // Verify all 5 candle fixtures, the lantern, and the high lamp are all protected in hosts
        for (int i = 0; i < candleOffsets.Length; i++)
        {
            AssertThat(hosts.Contains((uint)(0x31000000 + i))).IsTrue();
        }
        AssertThat(hosts.Contains(lanternHash)).IsTrue();
        AssertThat(hosts.Contains(highLampHash)).IsTrue();

        Engine_LevelFx.ClearCaches();
    }

    [TestCase]
    public void DynamicColorAndTypeClustering_CollapsesAuthoredCandles_WhilePreservingAdjacentBlueFlame()
    {
        Engine_LevelFx.ClearCaches();

        var db = new GdbPatchDatabase();

        // Warm candle color: RGB (255, 160, 40)
        const uint warmColorHash = 0x40000001u;
        var warmColor = new GdbPatchEntry(warmColorHash, 0x01);
        warmColor.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Red, GdbFieldType.Int, 255));
        warmColor.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Green, GdbFieldType.Int, 160));
        warmColor.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Blue, GdbFieldType.Int, 40));
        db.Entries.Add(warmColor);

        // Blue ritual flame color: RGB (50, 130, 255)
        const uint blueColorHash = 0x40000002u;
        var blueColor = new GdbPatchEntry(blueColorHash, 0x01);
        blueColor.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Red, GdbFieldType.Int, 50));
        blueColor.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Green, GdbFieldType.Int, 130));
        blueColor.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Blue, GdbFieldType.Int, 255));
        db.Entries.Add(blueColor);

        // Authored warm candle light component
        const uint warmCompHash = 0x40000010u;
        var warmComp = new GdbPatchEntry(warmCompHash, 0x01);
        warmComp.Properties.Add(new GdbPatchProperty(Engine_LevelLights.LightType, GdbFieldType.Int, Engine_LevelLights.LightTypePoint));
        warmComp.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Range, GdbFieldType.Float, FloatBits(7.5f)));
        warmComp.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Intensity, GdbFieldType.Float, FloatBits(1.05f)));
        warmComp.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Colour, GdbFieldType.Reference, warmColorHash));
        warmComp.Properties.Add(new GdbPatchProperty(Engine_LevelLights.AttachToEntityPosition, GdbFieldType.Bool, 1u));
        db.Entries.Add(warmComp);

        // Authored blue ritual flame light component
        const uint blueCompHash = 0x40000020u;
        var blueComp = new GdbPatchEntry(blueCompHash, 0x01);
        blueComp.Properties.Add(new GdbPatchProperty(Engine_LevelLights.LightType, GdbFieldType.Int, Engine_LevelLights.LightTypePoint));
        blueComp.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Range, GdbFieldType.Float, FloatBits(7.5f)));
        blueComp.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Intensity, GdbFieldType.Float, FloatBits(1.25f)));
        blueComp.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Colour, GdbFieldType.Reference, blueColorHash));
        blueComp.Properties.Add(new GdbPatchProperty(Engine_LevelLights.AttachToEntityPosition, GdbFieldType.Bool, 1u));
        db.Entries.Add(blueComp);

        var placements = new List<GdbPlacement>();
        Vector3 altarOrigin = new Vector3(-317.0f, 43.3f, 155.9f);
        Vector3[] warmCandleOffsets =
        {
            new(0.0f, 0.0f, 0.0f),
            new(0.85f, 0.05f, 0.20f),
            new(-0.70f, -0.04f, 0.55f),
            new(0.35f, 0.02f, -0.90f),
        };

        for (int i = 0; i < warmCandleOffsets.Length; i++)
        {
            uint entHash = (uint)(0x41000000 + i);
            var rec = new GdbPatchEntry(entHash, 0x01);
            rec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.GraphicAppearanceLightComponent, GdbFieldType.Reference, warmCompHash));
            db.Entries.Add(rec);

            Vector3 pos = altarOrigin + warmCandleOffsets[i];
            (float fx, float fy, float fz) = GdbTransformMath.ToFablePosition(pos);
            placements.Add(new GdbPlacement
            {
                Hash = entHash,
                EntityName = $"HallOfLight_Candle_{i}",
                X = fx,
                Y = fy,
                Z = fz,
            });
        }

        // Place the blue flame right next to the candles (0.4m away horizontally)
        const uint blueEntHash = 0x42000001u;
        var blueRec = new GdbPatchEntry(blueEntHash, 0x01);
        blueRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.GraphicAppearanceLightComponent, GdbFieldType.Reference, blueCompHash));
        db.Entries.Add(blueRec);

        Vector3 bluePos = altarOrigin + new Vector3(0.40f, 0.0f, 0.10f);
        (float bfx, float bfy, float bfz) = GdbTransformMath.ToFablePosition(bluePos);
        placements.Add(new GdbPlacement
        {
            Hash = blueEntHash,
            EntityName = "HallOfLight_BlueFlame",
            X = bfx,
            Y = bfy,
            Z = bfz,
        });

        byte[] bytes = GdbWriter.Serialize(db);
        AssertThat(GdbView.TryParse(bytes, out GdbView view, out _)).IsTrue();

        var hosts = new HashSet<uint>();
        List<Engine_LevelLights.ResolvedLightInstance> resolved = Engine_LevelLights.ResolvePlacements(
            view,
            new List<GdbView>(),
            placements,
            modelPaths: null,
            hosts,
            out _,
            out _);

        // All 4 warm candles collapse into 1 centroid light, while the blue flame remains separate (total = 2).
        AssertThat(resolved.Count).IsEqual(2);
        AssertThat(resolved.Exists(r => r.Entity == blueEntHash)).IsTrue();
        AssertThat(resolved.Exists(r => r.Entity == 0x41000000u)).IsTrue();
    }

    [TestCase]
    public void EvaluateLightingFrame_AtNightInModernMode_AlignsLightDirectionWithMoonAndDefaultBloomIs025()
    {
        System.Environment.SetEnvironmentVariable("REFII_LIGHTING_MODEL", "modern");
        var skyTheme = new SkyTheme();
        var lighting = new LightingTheme
        {
            HasMainLightColour = true,
        };
        lighting.MainLightColour[0] = 0.25f;
        lighting.MainLightColour[1] = 0.30f;
        lighting.MainLightColour[2] = 0.45f;

        var skyFrame = new SkyFrame();
        // Sun is below the horizon at night:
        skyFrame.SunDirection[0] = 0.0f;
        skyFrame.SunDirection[1] = -0.6f;
        skyFrame.SunDirection[2] = 0.8f;

        // MainLightDirection points elsewhere:
        skyFrame.MainLightDirection[0] = 0.5f;
        skyFrame.MainLightDirection[1] = 0.5f;
        skyFrame.MainLightDirection[2] = 0.7071f;

        // Moon is above the horizon at (-0.3, 0.6, 0.7416) in Fable coordinates -> ToGodot = (+0.3, 0.6, 0.7416):
        skyFrame.MoonDirection[0] = -0.3f;
        skyFrame.MoonDirection[1] = 0.6f;
        skyFrame.MoonDirection[2] = 0.7416198f;
        skyFrame.SkyTop[0] = 0.05f;
        skyFrame.SkyTop[1] = 0.08f;
        skyFrame.SkyTop[2] = 0.14f;

        LightingFrame evaluated = Engine_LightingFrame.Evaluate(skyTheme, lighting, skyFrame);
        Vector3 expectedMoon = Engine_SkyFrame.ToGodot(skyFrame.MoonDirection).Normalized();
        AssertThat(Mathf.IsEqualApprox(evaluated.LightDirection[0], expectedMoon.X, 1e-4f)).IsTrue();
        AssertThat(Mathf.IsEqualApprox(evaluated.LightDirection[1], expectedMoon.Y, 1e-4f)).IsTrue();
        AssertThat(Mathf.IsEqualApprox(evaluated.LightDirection[2], expectedMoon.Z, 1e-4f)).IsTrue();

        AssertThat(Mathf.IsEqualApprox(Engine_PostFxParams.BloomGainDefault, 0.25f, 1e-5f)).IsTrue();
        System.Environment.SetEnvironmentVariable("REFII_LIGHTING_MODEL", null);
    }

    [TestCase]
    public void EvaluateLightingFrame_AtNightInModernMode_MoonBelowHorizon_HasZeroSunEnergyAndNoShadow()
    {
        System.Environment.SetEnvironmentVariable("REFII_LIGHTING_MODEL", "modern");
        try
        {
            var skyTheme = new SkyTheme();
            var lighting = new LightingTheme
            {
                HasMainLightColour = true,
            };
            lighting.MainLightColour[0] = 0.8f;
            lighting.MainLightColour[1] = 0.5f;
            lighting.MainLightColour[2] = 0.2f;

            var skyFrame = new SkyFrame();
            // Sun is below horizon:
            skyFrame.SunDirection[0] = 0.0f;
            skyFrame.SunDirection[1] = -0.5f;
            skyFrame.SunDirection[2] = 0.866f;

            // Legacy light rig points high in the sky:
            skyFrame.MainLightDirection[0] = 0.3f;
            skyFrame.MainLightDirection[1] = 0.7f;
            skyFrame.MainLightDirection[2] = 0.6f;

            // Moon is also below horizon:
            skyFrame.MoonDirection[0] = 0.0f;
            skyFrame.MoonDirection[1] = -0.3f;
            skyFrame.MoonDirection[2] = -0.95f;

            LightingFrame evaluated = Engine_LightingFrame.Evaluate(skyTheme, lighting, skyFrame);
            AssertThat(evaluated.SunEnergy).IsEqual(0.0f);
            AssertThat(evaluated.SunShadow).IsFalse();
        }
        finally
        {
            System.Environment.SetEnvironmentVariable("REFII_LIGHTING_MODEL", null);
        }
    }

    [TestCase]
    public void EvaluateLightingFrame_AtNightInModernMode_MoonLowOnHorizon_AlignsWithMoon()
    {
        System.Environment.SetEnvironmentVariable("REFII_LIGHTING_MODEL", "modern");
        try
        {
            var skyTheme = new SkyTheme();
            var lighting = new LightingTheme
            {
                HasMainLightColour = true,
            };
            lighting.MainLightColour[0] = 0.5f;
            lighting.MainLightColour[1] = 0.5f;
            lighting.MainLightColour[2] = 0.8f;

            var skyFrame = new SkyFrame();
            // Sun well below horizon:
            skyFrame.SunDirection[0] = 0.0f;
            skyFrame.SunDirection[1] = -0.5f;
            skyFrame.SunDirection[2] = 0.866f;

            // Legacy rig high in sky:
            skyFrame.MainLightDirection[0] = 0.5f;
            skyFrame.MainLightDirection[1] = 0.7f;
            skyFrame.MainLightDirection[2] = 0.5f;

            // Moon is low above horizon (e.g. elevation 0.04 in Fable coords -> ToGodot elevation 0.04):
            skyFrame.MoonDirection[0] = -0.7f;
            skyFrame.MoonDirection[1] = 0.04f;
            skyFrame.MoonDirection[2] = 0.713f;

            LightingFrame evaluated = Engine_LightingFrame.Evaluate(skyTheme, lighting, skyFrame);
            Vector3 expectedMoon = Engine_SkyFrame.ToGodot(skyFrame.MoonDirection).Normalized();
            AssertThat(Mathf.IsEqualApprox(evaluated.LightDirection[0], expectedMoon.X, 1e-4f)).IsTrue();
            AssertThat(Mathf.IsEqualApprox(evaluated.LightDirection[1], expectedMoon.Y, 1e-4f)).IsTrue();
            AssertThat(Mathf.IsEqualApprox(evaluated.LightDirection[2], expectedMoon.Z, 1e-4f)).IsTrue();
            AssertThat(evaluated.SunEnergy > 0f).IsTrue();
        }
        finally
        {
            System.Environment.SetEnvironmentVariable("REFII_LIGHTING_MODEL", null);
        }
    }

    [TestCase]
    public void EngineSkyFrame_InModernMode_SkipsMainLightDirection()
    {
        System.Environment.SetEnvironmentVariable("REFII_LIGHTING_MODEL", "modern");
        try
        {
            var theme = new SkyTheme();
            SkyFrame frame = Engine_SkyFrame.Evaluate(theme, 0.5f);
            AssertThat(frame.MainLightDirection[0]).IsEqual(0f);
            AssertThat(frame.MainLightDirection[1]).IsEqual(0f);
            AssertThat(frame.MainLightDirection[2]).IsEqual(0f);
        }
        finally
        {
            System.Environment.SetEnvironmentVariable("REFII_LIGHTING_MODEL", null);
        }
    }

    [TestCase]
    public void EvaluateLightingFrame_InClassicMode_UsesMainLightDirectionAtNight()
    {
        System.Environment.SetEnvironmentVariable("REFII_LIGHTING_MODEL", "fable");
        try
        {
            var skyTheme = new SkyTheme();
            var lighting = new LightingTheme
            {
                HasMainLightColour = true,
            };
            lighting.MainLightColour[0] = 0.5f;
            lighting.MainLightColour[1] = 0.5f;
            lighting.MainLightColour[2] = 0.5f;

            var skyFrame = new SkyFrame();
            skyFrame.SunDirection[0] = 0.0f;
            skyFrame.SunDirection[1] = -0.5f;
            skyFrame.SunDirection[2] = 0.866f;

            skyFrame.MainLightDirection[0] = 0.4f;
            skyFrame.MainLightDirection[1] = 0.6f;
            skyFrame.MainLightDirection[2] = 0.69f;

            skyFrame.MoonDirection[0] = -0.3f;
            skyFrame.MoonDirection[1] = 0.2f;
            skyFrame.MoonDirection[2] = 0.9f;

            LightingFrame evaluated = Engine_LightingFrame.Evaluate(skyTheme, lighting, skyFrame);
            AssertThat(Mathf.IsEqualApprox(evaluated.LightDirection[0], skyFrame.MainLightDirection[0], 1e-4f)).IsTrue();
            AssertThat(Mathf.IsEqualApprox(evaluated.LightDirection[1], skyFrame.MainLightDirection[1], 1e-4f)).IsTrue();
            AssertThat(Mathf.IsEqualApprox(evaluated.LightDirection[2], skyFrame.MainLightDirection[2], 1e-4f)).IsTrue();
            AssertThat(evaluated.SunEnergy > 0f).IsTrue();
        }
        finally
        {
            System.Environment.SetEnvironmentVariable("REFII_LIGHTING_MODEL", null);
        }
    }

    [TestCase]
    public void NewLampOnStick_WithoutParticleEmitterInGdb_ReceivesCandleFlameFx()
    {
        Engine_LevelFx.ClearCaches();

        var db = new GdbPatchDatabase();

        // 1. NewLamp_on_stick placement lacking CECParticleEmitter / CECParticleAttacher in GDB
        uint lampHash = 0xE5B4B895u;
        var lampRec = new GdbPatchEntry(lampHash, 0x01);
        db.Entries.Add(lampRec);

        var lampPlacement = new GdbPlacement
        {
            Hash = lampHash,
            EntityName = "NewLamp_on_stick_1",
            ParentHash = Engine_LevelFx.LampOnStickTemplate,
            X = 323.58f,
            Y = 42.57f,
            Z = 154.54f
        };

        // 2. Ordinary prop without FX
        uint benchHash = 0x12345678u;
        var benchRec = new GdbPatchEntry(benchHash, 0x01);
        db.Entries.Add(benchRec);

        var benchPlacement = new GdbPlacement
        {
            Hash = benchHash,
            EntityName = "Bench_Wood_01",
            ParentHash = 0x99999999u,
            X = 320.0f,
            Y = 40.0f,
            Z = 150.0f
        };

        AssertThat(Engine_LevelFx.IsLampOnStickPlacement(lampPlacement)).IsTrue();
        AssertThat(Engine_LevelFx.IsLampOnStickPlacement(benchPlacement)).IsFalse();

        byte[] bytes = GdbWriter.Serialize(db);
        AssertThat(GdbView.TryParse(bytes, out GdbView view, out _)).IsTrue();

        // 1. Lamp without GDB particle emitter resolves to synthetic candle flame at Prop.Layout.Light
        List<Engine_LevelFx.FxAttachment> lampAttachments =
            Engine_LevelFx.ResolvePlacementAttachments(lampPlacement, new List<GdbView> { view });
        AssertThat(lampAttachments.Count).IsEqual(1);
        AssertThat(lampAttachments[0].Effect).IsEqual(Engine_LevelFx.CandleFlame);
        AssertThat(lampAttachments[0].Dummy).IsEqual("Prop.Layout.Light");

        // 2. Ordinary prop without FX resolves to 0 attachments
        List<Engine_LevelFx.FxAttachment> benchAttachments =
            Engine_LevelFx.ResolvePlacementAttachments(benchPlacement, new List<GdbView> { view });
        AssertThat(benchAttachments.Count).IsEqual(0);

        // 3. Regression test: if a lamp already carries an authored GDB particle emitter, it does NOT synthesize duplicates
        const string customDummy = "Prop.FX.Particle.Custom_Flame.par";
        uint customDummyHash = Engine_GameHash.Fnv1(customDummy);
        db.Names[customDummyHash] = customDummy;

        uint fxItemHash = 0x50000001u;
        var fxItem = new GdbPatchEntry(fxItemHash, 0x01);
        fxItem.Properties.Add(new GdbPatchProperty(Engine_LevelFx.ParticleEmitter, GdbFieldType.String, 0x11223344u));
        fxItem.Properties.Add(new GdbPatchProperty(Engine_LevelFx.DummyObject, GdbFieldType.String, customDummyHash));
        db.Entries.Add(fxItem);

        lampRec.Properties.Add(new GdbPatchProperty(Engine_LevelFx.ParticleEmitter, GdbFieldType.Reference, fxItemHash));
        byte[] authoredBytes = GdbWriter.Serialize(db);
        AssertThat(GdbView.TryParse(authoredBytes, out GdbView authoredView, out _)).IsTrue();

        List<Engine_LevelFx.FxAttachment> authoredLampAttachments =
            Engine_LevelFx.ResolvePlacementAttachments(lampPlacement, new List<GdbView> { authoredView });
        AssertThat(authoredLampAttachments.Count).IsEqual(1);
        AssertThat(authoredLampAttachments[0].Effect).IsEqual(0x11223344u);
        AssertThat(authoredLampAttachments[0].Dummy).IsEqual(customDummy);

        Engine_LevelFx.ClearCaches();
    }

    [TestCase]
    public void StaticDecalReceiverLayerIsolatesDynamicEntitiesAndRespectsLightZones()
    {
        uint prevModel = 0;
        string? prevEnv = System.Environment.GetEnvironmentVariable("REFII_LIGHTING_MODEL");
        System.Environment.SetEnvironmentVariable("REFII_LIGHTING_MODEL", "modern");
        bool prevInterior = Engine_LightingFrame.CurrentInterior;
        Engine_LightingFrame.CurrentInterior = false;
        try
        {
            _ = prevModel;
            uint decalLayer = Refii.Fx.Engine_ModernDecals.StaticDecalReceiverLayerMask;
            AssertThat(decalLayer).IsEqual(1u << 9);

            // Must not overlap any reserved render layer bit.
            uint reservedMask =
                1u |
                Refii.Level.Engine_WaterReflection.WaterLayer |
                Engine_LightZones.IndoorMask |
                Engine_LightZones.IndoorLampHostMask |
                Refii.Level.Engine_ReflectionLayer.Mask |
                Engine_LevelLights.EntityCasterLayerMask |
                Engine_LevelLights.IndoorEntityCasterMask |
                Engine_LevelLights.LampHostLayerMask |
                Refii.Entities.Engine_EntityHighlightLayer.LayerMask |
                Refii.Fx.Engine_FxDisplacement.LayerMask |
                Refii.Fx.Engine_FxAdditiveLayer.LayerMask;
            AssertThat(decalLayer & reservedMask).IsEqual(0u);

            const uint dummyRecord = 0x12340001u;
            uint staticLayers = Engine_LevelLights.EntityLayersOf(dummyRecord, includeDynamicCaster: false);
            uint dynamicLayers = Engine_LevelLights.EntityLayersOf(dummyRecord, includeDynamicCaster: true);

            // Static world entities receive unowned decals; dynamic entities do NOT.
            AssertThat(staticLayers & decalLayer).IsNotEqual(0u);
            AssertThat(dynamicLayers & decalLayer).IsEqual(0u);

            // Indoor static entities keep StaticDecalReceiverLayerMask, are lit indoors, and stay isolated from outdoor lights.
            uint indoorStatic = Engine_LightZones.Zoned(staticLayers, 0x00123456u);
            AssertThat(indoorStatic & decalLayer).IsNotEqual(0u);
            AssertThat(indoorStatic & Engine_LightZones.IndoorMask).IsNotEqual(0u);
            AssertThat(indoorStatic & Engine_LightZones.OutdoorCullMask).IsEqual(0u);
            AssertThat(indoorStatic & Engine_LightZones.IndoorCullMask).IsNotEqual(0u);
        }
        finally
        {
            Engine_LightingFrame.CurrentInterior = prevInterior;
            System.Environment.SetEnvironmentVariable("REFII_LIGHTING_MODEL", prevEnv);
        }
    }

    [TestCase]
    public void FloatingAmbientClassification_TargetsPlaceableAndRoomFillLights_WhileExcludingPhysicalFixtures()
    {
        Engine_LevelFx.ClearCaches();
        try
        {
            var db = new GdbPatchDatabase();

            const uint compPointAtOrigin = 0x60000001u;
            var compOriginRec = new GdbPatchEntry(compPointAtOrigin, 0x01);
            compOriginRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.LightType, GdbFieldType.Int, Engine_LevelLights.LightTypePoint));
            compOriginRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Range, GdbFieldType.Float, FloatBits(10.0f)));
            compOriginRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Intensity, GdbFieldType.Float, FloatBits(1.25f)));
            compOriginRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.AttachToEntityPosition, GdbFieldType.Bool, 1u));
            db.Entries.Add(compOriginRec);

            const uint compDummyLight = 0x60000002u;
            var compDummyRec = new GdbPatchEntry(compDummyLight, 0x01);
            compDummyRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.LightType, GdbFieldType.Int, Engine_LevelLights.LightTypePoint));
            compDummyRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Range, GdbFieldType.Float, FloatBits(9.0f)));
            compDummyRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Intensity, GdbFieldType.Float, FloatBits(1.05f)));
            db.Entries.Add(compDummyRec);

            const string lampModel = "Art/Environment/Regions/Wraithmarsh/Lights/WM_Lamp_Post.mdl";
            var lampGmd = Engine_GmdSkeleton.CreateForTesting(
                names: Array.Empty<string>(),
                parents: Array.Empty<int>(),
                locals: Array.Empty<Transform3D>(),
                attachments: new[]
                {
                    new GmdAttachment(Engine_LevelLights.LightDummy, new Transform3D(Basis.Identity, new Vector3(0f, 3.1f, 0f)), -1)
                });
            Engine_LevelFx.InjectGmdForTesting(lampModel, lampGmd);

            const string houseInteriorModel = "Art/Environment/Regions/Bowerstone/Buildings/dotXSI/BS_TownHouse_01/BS_TownHouse_01_interior.mdl";
            var houseGmd = Engine_GmdSkeleton.CreateForTesting(
                names: Array.Empty<string>(),
                parents: Array.Empty<int>(),
                locals: Array.Empty<Transform3D>(),
                attachments: Array.Empty<GmdAttachment>());
            Engine_LevelFx.InjectGmdForTesting(houseInteriorModel, houseGmd);

            const string lanternDummy = "Prop.FX.Particle.FXENV_Lamp_Flame_01.par";
            uint lanternDummyHash = Engine_GameHash.Fnv1(lanternDummy);
            db.Names[lanternDummyHash] = lanternDummy;
            const string lanternModel = "Art/Environment/Shared assets/Lights/dotXSI/RS_Hanging_Lantern.mdl";
            var lanternGmd = Engine_GmdSkeleton.CreateForTesting(
                names: Array.Empty<string>(),
                parents: Array.Empty<int>(),
                locals: Array.Empty<Transform3D>(),
                attachments: new[]
                {
                    new GmdAttachment(lanternDummy, Transform3D.Identity, -1)
                });
            Engine_LevelFx.InjectGmdForTesting(lanternModel, lanternGmd);

            const uint fxItemLanternHash = 0x60000003u;
            var fxItemLantern = new GdbPatchEntry(fxItemLanternHash, 0x01);
            fxItemLantern.Properties.Add(new GdbPatchProperty(Engine_LevelFx.ParticleEmitter, GdbFieldType.String, 0x48A6D808u));
            fxItemLantern.Properties.Add(new GdbPatchProperty(Engine_LevelFx.DummyObject, GdbFieldType.String, lanternDummyHash));
            db.Entries.Add(fxItemLantern);

            const uint placeableHash = 0x92ED42FAu;
            const uint unnamedHash = 0x61000002u;
            const uint roomShellHash = 0x61000003u;
            const uint lampPostHash = 0x61000004u;
            const uint caveTorchHash = 0x61000005u;
            const uint brazierHash = 0x61000006u;
            const uint tombStatueHash = 0x61000007u;
            const uint synthLanternHash = 0x61000008u;

            foreach (uint h in new[] { placeableHash, unnamedHash, caveTorchHash, brazierHash, tombStatueHash })
            {
                var rec = new GdbPatchEntry(h, 0x01);
                rec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.GraphicAppearanceLightComponent, GdbFieldType.Reference, compPointAtOrigin));
                db.Entries.Add(rec);
            }

            foreach (uint h in new[] { roomShellHash, lampPostHash })
            {
                var rec = new GdbPatchEntry(h, 0x01);
                rec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.GraphicAppearanceLightComponent, GdbFieldType.Reference, compDummyLight));
                db.Entries.Add(rec);
            }

            var synthRec = new GdbPatchEntry(synthLanternHash, 0x01);
            synthRec.Properties.Add(new GdbPatchProperty(Engine_LevelFx.ParticleEmitter, GdbFieldType.Reference, fxItemLanternHash));
            db.Entries.Add(synthRec);

            var placements = new List<GdbPlacement>
            {
                new() { Hash = placeableHash, EntityName = "PlaceableLight_5", X = -264.2f, Y = 163.1f, Z = 23.7f },
                new() { Hash = unnamedHash, EntityName = "", X = -240.0f, Y = 150.0f, Z = 22.0f },
                new() { Hash = roomShellHash, EntityName = "TownHouse_InteriorFill", X = -220.0f, Y = 140.0f, Z = 24.0f },
                new() { Hash = lampPostHash, EntityName = "WM_Lamp_Post_01", X = -200.0f, Y = 130.0f, Z = 21.0f },
                new() { Hash = caveTorchHash, EntityName = "Cave_Torch_Floor_01", X = -180.0f, Y = 120.0f, Z = 20.0f },
                new() { Hash = brazierHash, EntityName = "BrazierWall_01", X = -160.0f, Y = 110.0f, Z = 20.0f },
                new() { Hash = tombStatueHash, EntityName = "Tomb_Statue_V2_01", X = -140.0f, Y = 100.0f, Z = 20.0f },
                new() { Hash = synthLanternHash, EntityName = "Market_Lantern_01", X = -120.0f, Y = 90.0f, Z = 20.0f },
            };

            var modelPaths = new Dictionary<uint, string>
            {
                [roomShellHash] = houseInteriorModel,
                [lampPostHash] = lampModel,
                [synthLanternHash] = lanternModel,
            };

            byte[] bytes = GdbWriter.Serialize(db);
            AssertThat(GdbView.TryParse(bytes, out GdbView view, out _)).IsTrue();

            var hosts = new HashSet<uint>();
            List<Engine_LevelLights.ResolvedLightInstance> resolved = Engine_LevelLights.ResolvePlacements(
                view,
                new List<GdbView>(),
                placements,
                modelPaths,
                hosts,
                out _,
                out _);

            AssertThat(resolved.Count).IsEqual(8);

            // Floating ambient placements:
            AssertThat(resolved.Find(r => r.Entity == placeableHash).Light.IsFloatingAmbient).IsTrue();
            AssertThat(resolved.Find(r => r.Entity == unnamedHash).Light.IsFloatingAmbient).IsTrue();
            AssertThat(resolved.Find(r => r.Entity == roomShellHash).Light.IsFloatingAmbient).IsTrue();
            AssertThat(hosts.Contains(roomShellHash)).IsFalse();

            // Physical fixtures & synthetic flames must NEVER be marked floating ambient:
            AssertThat(resolved.Find(r => r.Entity == lampPostHash).Light.IsFloatingAmbient).IsFalse();
            AssertThat(hosts.Contains(lampPostHash)).IsTrue();
            AssertThat(resolved.Find(r => r.Entity == caveTorchHash).Light.IsFloatingAmbient).IsFalse();
            AssertThat(resolved.Find(r => r.Entity == brazierHash).Light.IsFloatingAmbient).IsFalse();
            AssertThat(resolved.Find(r => r.Entity == tombStatueHash).Light.IsFloatingAmbient).IsFalse();
            Engine_LevelLights.ResolvedLightInstance synthResolved = resolved.Find(r => r.Entity == synthLanternHash);
            AssertThat(synthResolved.Light.IsSyntheticFlame).IsTrue();
            AssertThat(synthResolved.Light.IsFloatingAmbient).IsFalse();
            AssertThat(hosts.Contains(synthLanternHash)).IsTrue();
        }
        finally
        {
            Engine_LevelFx.ClearCaches();
        }
    }

    [TestCase]
    public void FloatingAmbientClusteringSoftCoreAndShadowPriority_RespectInvariantsAndCvar()
    {
        string? prevEnv = System.Environment.GetEnvironmentVariable("REFII_LIGHTING_MODEL");
        System.Environment.SetEnvironmentVariable("REFII_LIGHTING_MODEL", "modern");
        try
        {
            var baseLight = new Engine_LevelLights.LightPlacement(
                ColourLinear: new Vector3(1.0f, 0.6f, 0.2f),
                Intensity: 1.25f,
                Range: 8.0f,
                Type: Engine_LevelLights.LightTypePoint,
                HalfAngleRadians: 0.0f,
                FadeDistance: 0.0f,
                FadeRange: 0.0f,
                CastShadows: false,
                Active: true,
                Dummy: string.Empty,
                FlickerRate: 0.0f,
                FlickerBrightnessRange: 0.0f,
                FlickerRadiusRange: 0.0f);
            var floatingLight = baseLight with { IsFloatingAmbient = true };

            // 1. Floating ambient lights never merge into adjacent physical candle clusters.
            AssertThat(Engine_LevelLights.AreLightsClusterCompatible(
                baseLight, "Candle_01", null, baseLight, "Candle_02", null)).IsTrue();
            AssertThat(Engine_LevelLights.AreLightsClusterCompatible(
                floatingLight, "PlaceableLight_1", null, baseLight, "Candle_01", null)).IsFalse();

            // 2. Soft-core radii calculation for physical vs floating omni/spot lights.
            Engine_LevelLights.ComputeSoftCoreRadii(
                effectiveRange: 14.8f,
                isSpot: false,
                isFloatingAmbient: false,
                softnessScale: 1.0f,
                out float fixtureSurf,
                out float fixtureVol);
            AssertThat(fixtureSurf).IsEqual(0.0f);
            AssertThat(fixtureVol).IsEqual(0.0f);

            Engine_LevelLights.ComputeSoftCoreRadii(
                effectiveRange: 14.8f,
                isSpot: false,
                isFloatingAmbient: true,
                softnessScale: 1.0f,
                out float omniSurf,
                out float omniVol);
            AssertThat(Mathf.IsEqualApprox(omniVol, 14.8f * Engine_LevelLights.FloatingVolumetricCoreFraction, 1e-3f)).IsTrue();
            AssertThat(Mathf.IsEqualApprox(omniSurf, 14.8f * Engine_LevelLights.FloatingSurfaceCoreFraction, 1e-3f)).IsTrue();

            Engine_LevelLights.ComputeSoftCoreRadii(
                effectiveRange: 12.0f,
                isSpot: true,
                isFloatingAmbient: true,
                softnessScale: 1.0f,
                out float spotSurf,
                out float spotVol);
            AssertThat(Mathf.IsEqualApprox(spotVol, 12.0f * Engine_LevelLights.FloatingSpotCoreFraction, 1e-3f)).IsTrue();
            AssertThat(spotSurf > 0.0f && spotSurf < spotVol).IsTrue();

            // Upper bound clamp at 80% of effective range even at maximum softnessScale (3.0).
            Engine_LevelLights.ComputeSoftCoreRadii(
                effectiveRange: 10.0f,
                isSpot: false,
                isFloatingAmbient: true,
                softnessScale: 3.0f,
                out float maxSurf,
                out float maxVol);
            AssertThat(maxVol <= 8.0f + 1e-4f).IsTrue();
            AssertThat(maxSurf <= 8.0f + 1e-4f).IsTrue();

            // 3. Live CVar `floating_light_softness` toggles soft-core radii cleanly.
            AssertThat(Engine_RefiiConfig.TrySetGodotCvar("floating_light_softness", "0.0")).IsTrue();
            AssertThat(Mathf.IsEqualApprox(Engine_LevelLights.FloatingLightSoftness, 0.0f, 1e-4f)).IsTrue();
            Engine_LevelLights.ComputeSoftCoreRadii(
                effectiveRange: 14.8f,
                isSpot: false,
                isFloatingAmbient: true,
                softnessScale: Engine_LevelLights.FloatingLightSoftness,
                out float disabledSurf,
                out float disabledVol);
            AssertThat(disabledSurf).IsEqual(0.0f);
            AssertThat(disabledVol).IsEqual(0.0f);

            // 4. Dynamic entity shadow budget excludes floating ambient volumes (preventing characters
            //    from blacking out the room when running through them) while keeping physical fixtures eligible
            //    and leaving static baked shadows (`fable_static_shadow_atlas`) untouched.
            Vector3 heroPos = new(-260.0f, 22.0f, 160.0f);
            Vector3 lightPos = new(-263.0f, 23.8f, 162.0f);
            float physicalScore = Engine_LightShadowBudget.ScoreDynamicEntityShadowLight(
                lightPos,
                heroPos,
                range: 12.0f,
                baseEnergy: 2.5f,
                viewerIndoors: true,
                isInteriorLevel: false,
                isIndoorLight: true,
                lightZone: 0x00207800u,
                heroZone: 0x00207800u,
                alreadyDynamic: false,
                isFloatingAmbient: false);
            float floatingScore = Engine_LightShadowBudget.ScoreDynamicEntityShadowLight(
                lightPos,
                heroPos,
                range: 12.0f,
                baseEnergy: 2.5f,
                viewerIndoors: true,
                isInteriorLevel: false,
                isIndoorLight: true,
                lightZone: 0x00207800u,
                heroZone: 0x00207800u,
                alreadyDynamic: false,
                isFloatingAmbient: true);

            AssertThat(physicalScore < float.MaxValue).IsTrue();
            AssertThat(floatingScore).IsEqual(float.MaxValue);
        }
        finally
        {
            Engine_RefiiConfig.TrySetGodotCvar("floating_light_softness", "1.0");
            System.Environment.SetEnvironmentVariable("REFII_LIGHTING_MODEL", prevEnv);
        }
    }

    [TestCase]
    public void TestFable3LightingParityAndSpotPlacementFixes()
    {
        // 1. Fable 3 Modern title multiplier & minimum fixture intensity floor
        AssertThat(Engine_LevelLights.ComputeTitleModernEnergyMultiplier(isFable3: false)).IsEqualApprox(1.0f, 1e-4f);
        AssertThat(Engine_LevelLights.ComputeTitleModernEnergyMultiplier(isFable3: true))
            .IsEqualApprox(Engine_LevelLights.Fable3ModernEnergyScale, 1e-4f);

        AssertThat(Engine_LevelLights.NormalizeRawIntensityForTitle(0.10f, isFable3: true, modernModel: true))
            .IsEqualApprox(Engine_LevelLights.Fable3MinFixtureIntensity, 1e-4f);
        AssertThat(Engine_LevelLights.NormalizeRawIntensityForTitle(0.10f, isFable3: false, modernModel: true))
            .IsEqualApprox(0.10f, 1e-4f);

        // 2. Spot lights must never be classified as floating ambient bounce volumes
        bool omniClassifiedFloating = Engine_LevelLights.IsFloatingAmbientPlacement(
            hasModel: false,
            isBuildingRoomModel: false,
            hasVisualFx: false,
            matchedRigAttachment: false,
            entityName: "AmbientFill",
            modelPath: null,
            isZeroDrawDistance: true,
            isSpot: false);
        bool spotClassifiedFloating = Engine_LevelLights.IsFloatingAmbientPlacement(
            hasModel: false,
            isBuildingRoomModel: false,
            hasVisualFx: false,
            matchedRigAttachment: false,
            entityName: "AmbientFill",
            modelPath: null,
            isZeroDrawDistance: true,
            isSpot: true);
        AssertThat(omniClassifiedFloating).IsTrue();
        AssertThat(spotClassifiedFloating).IsFalse();

        // 3. Hi-Z light self-culling near-sphere guard prevents culling lights whose sphere reaches the camera
        AssertThat(Engine_LightShadowBudget.ShouldCullLightByHiZ(distance: 2.0f, range: 10.0f, oracleOccluded: true)).IsFalse();
        AssertThat(Engine_LightShadowBudget.ShouldCullLightByHiZ(distance: 9.5f, range: 10.0f, oracleOccluded: true)).IsTrue();
        AssertThat(Engine_LightShadowBudget.ShouldCullLightByHiZ(distance: 9.5f, range: 10.0f, oracleOccluded: false)).IsFalse();

        // 4. Verify Fable 3 GDB field hashes match exact FNV-1 values
        AssertThat(Engine_LevelLights.SpriteOnly).IsEqual(0x3B248FE0u);
        AssertThat(Engine_LevelLights.LightPoint1).IsEqual(0x38535D04u);
        AssertThat(Engine_LevelLights.LightPoint2).IsEqual(0x38535D07u);
    }

    [TestCase]
    public void AnimatedSkeletalLightFixture_ResolvesGmdDummyAndRegistersLampHost()
    {
        const string lampModel = "Art/Environment/Test/BS_Lights_Town_Animated.mdl";
        Engine_LevelFx.ClearCaches();
        Engine_PropModelIndex.SetModelSource(() => new[] { new PropModelAsset(lampModel, "test") });
        try
        {
            var db = new GdbPatchDatabase();

            const uint compHash = 0x71000001u;
            var compRec = new GdbPatchEntry(compHash, 0x01);
            compRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.LightType, GdbFieldType.Int, Engine_LevelLights.LightTypePoint));
            compRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Range, GdbFieldType.Float, FloatBits(8.0f)));
            compRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Intensity, GdbFieldType.Float, FloatBits(2.0f)));
            db.Entries.Add(compRec);

            const string fxDummy = "Prop.FX.Particle.FXENV_Lamp_Flame_01.par";
            uint fxDummyHash = Engine_GameHash.Fnv1(fxDummy);
            db.Names[fxDummyHash] = fxDummy;

            const uint fxItemHash = 0x71000002u;
            var fxItemRec = new GdbPatchEntry(fxItemHash, 0x01);
            fxItemRec.Properties.Add(new GdbPatchProperty(Engine_LevelFx.ParticleEmitter, GdbFieldType.String, 0x4AA5F7DAu));
            fxItemRec.Properties.Add(new GdbPatchProperty(Engine_LevelFx.DummyObject, GdbFieldType.String, fxDummyHash));
            db.Entries.Add(fxItemRec);

            const uint lampEntity = 0x71000010u;
            var entityRec = new GdbPatchEntry(lampEntity, 0x01);
            entityRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.GraphicAppearanceLightComponent, GdbFieldType.Reference, compHash));
            entityRec.Properties.Add(new GdbPatchProperty(Engine_LevelFx.ParticleEmitter, GdbFieldType.Reference, fxItemHash));
            db.Entries.Add(entityRec);

            byte[] bytes = GdbWriter.Serialize(db);
            AssertThat(GdbView.TryParse(bytes, out GdbView view, out _)).IsTrue();

            Engine_LevelFx.InjectGmdForTesting(lampModel, Engine_GmdSkeleton.CreateForTesting(
                new[] { "Root", "Layout_Light_DummyObject", "FX_Particle_DummyObject" },
                new[] { -1, 0, 0 },
                new[]
                {
                    Transform3D.Identity,
                    new Transform3D(Basis.Identity, new Vector3(-0.612f, 3.397f, -0.040f)),
                    new Transform3D(Basis.Identity, new Vector3(-0.612f, 3.214f, -0.040f)),
                },
                new[]
                {
                    new GmdAttachment(fxDummy, new Transform3D(Basis.Identity, new Vector3(-0.612f, 3.214f, -0.040f)), 0),
                }));

            var placement = new GdbPlacement
            {
                Hash = lampEntity,
                EntityName = "Light_E3_Demo_Streetlight_2",
                ModelPathHash = Engine_PropModelIndex.PathHash(lampModel),
                SkeletonFileHash = 0xDEAD0001u,
                HasAnimatedMeshComponent = true,
                X = -109.8f,
                Y = 238.2f,
                Z = 40.3f,
            };
            var placements = new List<GdbPlacement> { placement };

            // Decoupled resolver retains skeletal & animated fixtures.
            Engine_PlacementModels.PlacementModelMap placementModels = Engine_PlacementModels.Build(placements);
            AssertThat(placementModels.TryGetPrimary(lampEntity, out string resolvedModelPath)).IsTrue();
            AssertThat(resolvedModelPath).IsEqual(lampModel);

            var hosts = new HashSet<uint>();
            List<Engine_LevelLights.ResolvedLightInstance> resolved = Engine_LevelLights.ResolvePlacements(
                view,
                new List<GdbView>(),
                placements,
                placementModels,
                hosts,
                out _,
                out _);

            AssertThat(resolved.Count).IsEqual(1);
            AssertThat(hosts.Contains(lampEntity)).IsTrue();
            AssertThat(resolved[0].Light.IsFloatingAmbient).IsFalse();
            AssertThat(Mathf.IsEqualApprox(resolved[0].Transform.Origin.Y, 40.3f + 3.214f, 0.01f)).IsTrue();
        }
        finally
        {
            Engine_PropModelIndex.SetModelSource(null);
            Engine_LevelFx.ClearCaches();
        }
    }

    [TestCase]
    public void MultiModelPlacement_ResolvesDummyFromAnySubModel()
    {
        const string shellModel = "Art/Environment/Test/MultiModel_Shell.mdl";
        const string lightSubModel = "Art/Environment/Test/MultiModel_LampSub.mdl";
        Engine_LevelFx.ClearCaches();
        try
        {
            var db = new GdbPatchDatabase();

            const uint compHash = 0x72000001u;
            var compRec = new GdbPatchEntry(compHash, 0x01);
            compRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.LightType, GdbFieldType.Int, Engine_LevelLights.LightTypePoint));
            compRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Range, GdbFieldType.Float, FloatBits(7.0f)));
            compRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Intensity, GdbFieldType.Float, FloatBits(1.5f)));
            db.Entries.Add(compRec);

            const uint entityHash = 0x72000010u;
            var entityRec = new GdbPatchEntry(entityHash, 0x01);
            entityRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.GraphicAppearanceLightComponent, GdbFieldType.Reference, compHash));
            db.Entries.Add(entityRec);

            byte[] bytes = GdbWriter.Serialize(db);
            AssertThat(GdbView.TryParse(bytes, out GdbView view, out _)).IsTrue();

            Engine_LevelFx.InjectGmdForTesting(shellModel, Engine_GmdSkeleton.CreateForTesting(
                new[] { "Root" },
                new[] { -1 },
                new[] { Transform3D.Identity },
                Array.Empty<GmdAttachment>()));

            Engine_LevelFx.InjectGmdForTesting(lightSubModel, Engine_GmdSkeleton.CreateForTesting(
                new[] { "Root" },
                new[] { -1 },
                new[] { Transform3D.Identity },
                new[] { new GmdAttachment("Prop.Layout.Light", new Transform3D(Basis.Identity, new Vector3(0.0f, 2.5f, 0.0f)), 0) }));

            var placementModels = new Engine_PlacementModels.PlacementModelMap();
            placementModels.Add(entityHash, shellModel);
            placementModels.Add(entityHash, lightSubModel);

            var placements = new List<GdbPlacement>
            {
                new() { Hash = entityHash, EntityName = "TwinClone_Fixture", X = 12.0f, Y = 34.0f, Z = 5.0f },
                new() { Hash = entityHash, EntityName = "TwinClone_Fixture", X = 12.0f, Y = 34.0f, Z = 5.0f },
            };

            var hosts = new HashSet<uint>();
            List<Engine_LevelLights.ResolvedLightInstance> resolved = Engine_LevelLights.ResolvePlacements(
                view,
                new List<GdbView>(),
                placements,
                placementModels,
                hosts,
                out int dup,
                out int dupElsewhere);

            AssertThat(resolved.Count).IsEqual(1);
            AssertThat(dup).IsEqual(0);
            AssertThat(dupElsewhere).IsEqual(0);
            AssertThat(Mathf.IsEqualApprox(resolved[0].Transform.Origin.Y, 5.0f + 2.5f, 0.01f)).IsTrue();
        }
        finally
        {
            Engine_LevelFx.ClearCaches();
        }
    }

    [TestCase]
    public void MultiOccurrenceGmdLightDummy_EmitsAllLampHeadsWithoutClustering()
    {
        const string twinLampModel = "Art/Environment/Test/bo_lamp_post_twin.mdl";
        Engine_LevelFx.ClearCaches();
        try
        {
            var db = new GdbPatchDatabase();

            const uint compHash = 0x73000001u;
            var compRec = new GdbPatchEntry(compHash, 0x01);
            compRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.LightType, GdbFieldType.Int, Engine_LevelLights.LightTypePoint));
            compRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Range, GdbFieldType.Float, FloatBits(10.0f)));
            compRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Intensity, GdbFieldType.Float, FloatBits(3.0f)));
            db.Entries.Add(compRec);

            const string fxDummy = "Prop.FX.Particle.FX_Gas_Lamp_01.par";
            uint fxDummyHash = Engine_GameHash.Fnv1(fxDummy);
            db.Names[fxDummyHash] = fxDummy;

            const uint fxItemHash = 0x73000002u;
            var fxItemRec = new GdbPatchEntry(fxItemHash, 0x01);
            fxItemRec.Properties.Add(new GdbPatchProperty(Engine_LevelFx.ParticleEmitter, GdbFieldType.String, 0x4AA5F7DAu));
            fxItemRec.Properties.Add(new GdbPatchProperty(Engine_LevelFx.DummyObject, GdbFieldType.String, fxDummyHash));
            db.Entries.Add(fxItemRec);

            const uint postEntity = 0x73000010u;
            var entityRec = new GdbPatchEntry(postEntity, 0x01);
            entityRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.GraphicAppearanceLightComponent, GdbFieldType.Reference, compHash));
            entityRec.Properties.Add(new GdbPatchProperty(Engine_LevelFx.ParticleEmitter, GdbFieldType.Reference, fxItemHash));
            db.Entries.Add(entityRec);

            byte[] bytes = GdbWriter.Serialize(db);
            AssertThat(GdbView.TryParse(bytes, out GdbView view, out _)).IsTrue();

            var head1 = new Vector3(-0.46f, 2.61f, 0.07f);
            var head2 = new Vector3(0.29f, 2.68f, 0.08f);
            Engine_LevelFx.InjectGmdForTesting(twinLampModel, Engine_GmdSkeleton.CreateForTesting(
                new[] { "Root" },
                new[] { -1 },
                new[] { Transform3D.Identity },
                new[]
                {
                    new GmdAttachment("Prop.Layout.Light", new Transform3D(Basis.Identity, head1), 0),
                    new GmdAttachment("Prop.Layout.Light", new Transform3D(Basis.Identity, head2), 0),
                    new GmdAttachment(fxDummy, new Transform3D(Basis.Identity, head1), 0),
                    new GmdAttachment(fxDummy, new Transform3D(Basis.Identity, head2), 0),
                }));

            var placementModels = new Engine_PlacementModels.PlacementModelMap();
            placementModels.Add(postEntity, twinLampModel);

            var placements = new List<GdbPlacement>
            {
                new() { Hash = postEntity, EntityName = "BO_Lamp_Post_01", X = 20.0f, Y = 10.0f, Z = 2.0f },
            };

            var hosts = new HashSet<uint>();
            List<Engine_LevelLights.ResolvedLightInstance> resolved = Engine_LevelLights.ResolvePlacements(
                view,
                new List<GdbView>(),
                placements,
                placementModels,
                hosts,
                out _,
                out _);

            AssertThat(resolved.Count).IsEqual(2);
            AssertThat(resolved[0].Index).IsEqual(0);
            AssertThat(resolved[1].Index).IsEqual(1);
            AssertThat(resolved[0].LightKey).IsNotEqual(resolved[1].LightKey);
            AssertThat(Mathf.IsEqualApprox(resolved[0].Transform.Origin.Y, 2.0f + 2.61f, 0.005f)).IsTrue();
            AssertThat(Mathf.IsEqualApprox(resolved[1].Transform.Origin.Y, 2.0f + 2.68f, 0.005f)).IsTrue();

            // Coaxial check guarantees an asymmetric lower arm cannot pull the upper arm down even if heights differ more.
            Transform3D alignedUpper = Engine_LevelLights.AlignLightDummyToFlame(
                new Transform3D(Basis.Identity, head2 with { Y = 2.80f }),
                new List<Vector3> { head1, head2 with { Y = 2.80f } });
            AssertThat(Mathf.IsEqualApprox(alignedUpper.Origin.Y, 2.80f, 0.001f)).IsTrue();
        }
        finally
        {
            Engine_LevelFx.ClearCaches();
        }
    }

    [TestCase]
    public void MultiFlameFallback_ClustersAllCandleFlamesToCentroid()
    {
        const string candelabraModel = "Art/Environment/Test/esa_candles_5.mdl";
        Engine_LevelFx.ClearCaches();
        try
        {
            var db = new GdbPatchDatabase();

            const uint compHash = 0x74000001u;
            var compRec = new GdbPatchEntry(compHash, 0x01);
            compRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.LightType, GdbFieldType.Int, Engine_LevelLights.LightTypePoint));
            compRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Range, GdbFieldType.Float, FloatBits(5.0f)));
            compRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Intensity, GdbFieldType.Float, FloatBits(1.2f)));
            db.Entries.Add(compRec);

            const string fxDummy = "Prop.FX.Particle.Effect_1.FX_Candle_Flame_01.par";
            uint fxDummyHash = Engine_GameHash.Fnv1(fxDummy);
            db.Names[fxDummyHash] = fxDummy;

            const uint fxItemHash = 0x74000002u;
            var fxItemRec = new GdbPatchEntry(fxItemHash, 0x01);
            fxItemRec.Properties.Add(new GdbPatchProperty(Engine_LevelFx.ParticleEmitter, GdbFieldType.String, 0x4AA5F7DAu));
            fxItemRec.Properties.Add(new GdbPatchProperty(Engine_LevelFx.DummyObject, GdbFieldType.String, fxDummyHash));
            db.Entries.Add(fxItemRec);

            const uint candleEntity = 0x74000010u;
            var entityRec = new GdbPatchEntry(candleEntity, 0x01);
            entityRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.GraphicAppearanceLightComponent, GdbFieldType.Reference, compHash));
            entityRec.Properties.Add(new GdbPatchProperty(Engine_LevelFx.ParticleEmitter, GdbFieldType.Reference, fxItemHash));
            db.Entries.Add(entityRec);

            byte[] bytes = GdbWriter.Serialize(db);
            AssertThat(GdbView.TryParse(bytes, out GdbView view, out _)).IsTrue();

            var flameLocals = new[]
            {
                new Vector3(0.00f, 0.54f, 0.00f),
                new Vector3(0.20f, 0.24f, 0.00f),
                new Vector3(-0.20f, 0.24f, 0.00f),
                new Vector3(0.00f, 0.30f, 0.20f),
                new Vector3(0.00f, 0.18f, -0.20f),
            };
            var atts = new GmdAttachment[flameLocals.Length];
            Vector3 expectedLocalCentroid = Vector3.Zero;
            for (int i = 0; i < flameLocals.Length; i++)
            {
                atts[i] = new GmdAttachment(fxDummy, new Transform3D(Basis.Identity, flameLocals[i]), 0);
                expectedLocalCentroid += flameLocals[i];
            }
            expectedLocalCentroid /= flameLocals.Length; // Y = 0.30f

            Engine_LevelFx.InjectGmdForTesting(candelabraModel, Engine_GmdSkeleton.CreateForTesting(
                new[] { "Root" },
                new[] { -1 },
                new[] { Transform3D.Identity },
                atts));

            var placementModels = new Engine_PlacementModels.PlacementModelMap();
            placementModels.Add(candleEntity, candelabraModel);

            var placement = new GdbPlacement
            {
                Hash = candleEntity,
                EntityName = "ESA_Candles_5_01",
                X = 5.0f,
                Y = 6.0f,
                Z = 1.0f,
            };
            Transform3D placed = Engine_LevelProps.BuildTransform(placement);
            Vector3 expectedWorldCentroid = (placed * new Transform3D(Basis.Identity, expectedLocalCentroid)).Origin;

            var hosts = new HashSet<uint>();
            List<Engine_LevelLights.ResolvedLightInstance> resolved = Engine_LevelLights.ResolvePlacements(
                view,
                new List<GdbView>(),
                new List<GdbPlacement> { placement },
                placementModels,
                hosts,
                out _,
                out _);

            AssertThat(resolved.Count).IsEqual(1);
            AssertThat(resolved[0].Transform.Origin.DistanceTo(expectedWorldCentroid) < 0.002f).IsTrue();
        }
        finally
        {
            Engine_LevelFx.ClearCaches();
        }
    }

    [TestCase]
    public void LanternAndLampFixtures_DoNotMergeAcrossSeparateEntities()
    {
        var db = new GdbPatchDatabase();

        const uint colourHash = 0x75000001u;
        var colourRec = new GdbPatchEntry(colourHash, 0x01);
        colourRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Red, GdbFieldType.Int, 255));
        colourRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Green, GdbFieldType.Int, 180));
        colourRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Blue, GdbFieldType.Int, 70));
        db.Entries.Add(colourRec);

        const uint compHash = 0x75000002u;
        var compRec = new GdbPatchEntry(compHash, 0x01);
        compRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.LightType, GdbFieldType.Int, Engine_LevelLights.LightTypePoint));
        compRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Range, GdbFieldType.Float, FloatBits(8.0f)));
        compRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Intensity, GdbFieldType.Float, FloatBits(2.0f)));
        compRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Colour, GdbFieldType.Reference, colourHash));
        compRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.AttachToEntityPosition, GdbFieldType.Bool, 1u));
        db.Entries.Add(compRec);

        const uint lampA = 0x75000010u;
        const uint lampB = 0x75000011u;
        const uint candleA = 0x75000020u;
        const uint candleB = 0x75000021u;
        foreach (uint h in new[] { lampA, lampB, candleA, candleB })
        {
            var rec = new GdbPatchEntry(h, 0x01);
            rec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.GraphicAppearanceLightComponent, GdbFieldType.Reference, compHash));
            db.Entries.Add(rec);
        }

        byte[] bytes = GdbWriter.Serialize(db);
        AssertThat(GdbView.TryParse(bytes, out GdbView view, out _)).IsTrue();

        var placements = new List<GdbPlacement>
        {
            new() { Hash = lampA, EntityName = "NewBWSLamp_Single_01", X = 0.0f, Y = 0.0f, Z = 2.0f },
            new() { Hash = lampB, EntityName = "NewBWSLamp_Single_02", X = 1.1f, Y = 0.0f, Z = 2.0f },
            new() { Hash = candleA, EntityName = "Cave_Candle_01", X = 50.0f, Y = 0.0f, Z = 1.0f },
            new() { Hash = candleB, EntityName = "Cave_Candle_02", X = 51.1f, Y = 0.0f, Z = 1.0f },
        };

        var hosts = new HashSet<uint>();
        List<Engine_LevelLights.ResolvedLightInstance> resolved = Engine_LevelLights.ResolvePlacements(
            view,
            new List<GdbView>(),
            placements,
            modelPaths: null,
            hosts,
            out _,
            out _);

        AssertThat(resolved.Exists(r => r.Entity == lampA)).IsTrue();
        AssertThat(resolved.Exists(r => r.Entity == lampB)).IsTrue();
        AssertThat(resolved.FindAll(r => r.Entity == candleA || r.Entity == candleB).Count).IsEqual(1);
    }

    [TestCase]
    public void FxOffsetMeshSpaceConversion_AppliesCorrectGuestYSign()
    {
        Vector3 meshOffset = Engine_LevelFx.SimOffsetToMeshSpace(new Vector3(0.1f, 0.2f, 0.5f));
        AssertThat(meshOffset).IsEqual(new Vector3(0.1f, 0.2f, -0.5f));

        const string torchModel = "Art/Environment/Test/Torch_With_Offset.mdl";
        Engine_LevelFx.ClearCaches();
        try
        {
            var db = new GdbPatchDatabase();

            const uint offsetVecHash = 0x76000001u;
            var offsetRec = new GdbPatchEntry(offsetVecHash, 0x01);
            // Game-space OffsetFromDummy: VecY = +0.5 -> ReadOffsetVector produces Godot/sim (0, 0, +0.5),
            // which converts to mesh space (0, 0, -0.5), and negating moves +0.5 along Godot Z.
            offsetRec.Properties.Add(new GdbPatchProperty(GdbView.HashVecY, GdbFieldType.Float, FloatBits(0.5f)));
            db.Entries.Add(offsetRec);

            const string fxDummy = "Prop.FX.Particle.FX_Torch_Fire_01.par";
            uint fxDummyHash = Engine_GameHash.Fnv1(fxDummy);
            db.Names[fxDummyHash] = fxDummy;

            const uint fxItemHash = 0x76000002u;
            var fxItemRec = new GdbPatchEntry(fxItemHash, 0x01);
            fxItemRec.Properties.Add(new GdbPatchProperty(Engine_LevelFx.ParticleEmitter, GdbFieldType.String, 0x4AA5F7DAu));
            fxItemRec.Properties.Add(new GdbPatchProperty(Engine_LevelFx.DummyObject, GdbFieldType.String, fxDummyHash));
            fxItemRec.Properties.Add(new GdbPatchProperty(Engine_LevelFx.OffsetFromDummy, GdbFieldType.Reference, offsetVecHash));
            db.Entries.Add(fxItemRec);

            const uint compHash = 0x76000003u;
            var compRec = new GdbPatchEntry(compHash, 0x01);
            compRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.LightType, GdbFieldType.Int, Engine_LevelLights.LightTypePoint));
            compRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Range, GdbFieldType.Float, FloatBits(7.0f)));
            compRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Intensity, GdbFieldType.Float, FloatBits(1.0f)));
            db.Entries.Add(compRec);

            const uint torchEntity = 0x76000010u;
            var entityRec = new GdbPatchEntry(torchEntity, 0x01);
            entityRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.GraphicAppearanceLightComponent, GdbFieldType.Reference, compHash));
            entityRec.Properties.Add(new GdbPatchProperty(Engine_LevelFx.ParticleEmitter, GdbFieldType.Reference, fxItemHash));
            db.Entries.Add(entityRec);

            byte[] bytes = GdbWriter.Serialize(db);
            AssertThat(GdbView.TryParse(bytes, out GdbView view, out _)).IsTrue();

            Engine_LevelFx.InjectGmdForTesting(torchModel, Engine_GmdSkeleton.CreateForTesting(
                new[] { "Root" },
                new[] { -1 },
                new[] { Transform3D.Identity },
                new[] { new GmdAttachment(fxDummy, new Transform3D(Basis.Identity, new Vector3(0.0f, 1.0f, 0.0f)), 0) }));

            var placementModels = new Engine_PlacementModels.PlacementModelMap();
            placementModels.Add(torchEntity, torchModel);

            var placement = new GdbPlacement
            {
                Hash = torchEntity,
                EntityName = "Offset_Torch_01",
                X = 10.0f,
                Y = 20.0f,
                Z = 3.0f,
            };
            Transform3D placed = Engine_LevelProps.BuildTransform(placement);

            var hosts = new HashSet<uint>();
            List<Engine_LevelLights.ResolvedLightInstance> resolved = Engine_LevelLights.ResolvePlacements(
                view,
                new List<GdbView>(),
                new List<GdbPlacement> { placement },
                placementModels,
                hosts,
                out _,
                out _);

            AssertThat(resolved.Count).IsEqual(1);
            // ReadOffsetVector maps guest +VecY to Godot/sim +Z (0, 0, +0.5); SimOffsetToMeshSpace flips
            // that to mesh (0, 0, -0.5), and subtracting it under placed.Basis = diag(1, 1, -1) shifts
            // region-space origin by (0, 0, -0.5), matching Engine_LevelFx.Spawn.
            Vector3 expectedOrigin = placed.Origin + new Vector3(0.0f, 1.0f, -0.5f);
            AssertThat(resolved[0].Transform.Origin.DistanceTo(expectedOrigin) < 0.002f).IsTrue();
        }
        finally
        {
            Engine_LevelFx.ClearCaches();
        }
    }

    [TestCase]
    [RequireGodotRuntime]
    public void Pump_ZonesEveryLampOfARegionEnteredLongAfterTheGameStarted()
    {
        const uint building = 0x00ABCDEFu;
        uint[] records = { 0x91000001u, 0x91000002u, 0x91000003u };
        var lamps = new List<OmniLight3D>();
        try
        {
            Engine_LightZones.Clear();
            Engine_ClassicZones.Clear();
            Engine_GuestFrame.Publish(0u);
            for (int i = 0; i < 2000; i++)
            {
                Engine_LightZones.Pump();
            }

            foreach (uint record in records)
            {
                var lamp = new OmniLight3D();
                lamps.Add(lamp);
                Engine_LightZones.AddLight(lamp, record);
                Engine_ClassicZones.NoteStaticZone(record, 0u, building, building);
            }

            for (int i = 0; i < 240; i++)
            {
                Engine_LightZones.Pump();
            }

            foreach (OmniLight3D lamp in lamps)
            {
                AssertThat(lamp.LightCullMask).IsEqual(Engine_LightZones.IndoorCullMask);
            }
        }
        finally
        {
            Engine_LightZones.Clear();
            Engine_ClassicZones.Clear();
            foreach (OmniLight3D lamp in lamps)
            {
                lamp.Free();
            }
        }
    }
}
