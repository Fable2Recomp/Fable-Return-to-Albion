using System;
using System.Collections.Generic;
using System.Linq;
using GdUnit4;
using Godot;
using Refii.Launcher.Core;
using Refii.Lighting;
using static GdUnit4.Assertions;
using CoupledStepResult = Refii.Lighting.Engine_LightShadowBudget.CoupledLightStepResult;

namespace Refii.Tests.Lighting;

[TestSuite]
public sealed class CoupledLightAndShadowBudgetTests
{
    private static void AddQuad(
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
    public void EvaluateCoupledBudgetStep_EnforcesOneToOneParity_EnergyConservation_DecoupledShadowRange_AndFlicker()
    {
        const float baseEnergy = 6.0f;
        const float flickerRatio = 0.6f;
        const float expectedTotal = baseEnergy * flickerRatio;

        // 1. Dynamic selection (1:1 light + shadow parity after 0.75 s perceptual crossfade completes)
        CoupledStepResult midPromote = Engine_LightShadowBudget.EvaluateCoupledBudgetStep(
            currentDynamicProgress: 0.0f,
            selectedDynamic: true,
            isBakedLight: true,
            guestActive: true,
            bakedVisible: true,
            baseEnergy: baseEnergy,
            flickerRatio: flickerRatio,
            eyeDist: 10.0f,
            lightRange: 14.0f,
            maxBakedLightRange: 150.0f,
            maxBakedShadowRange: 60.0f,
            rawAtlasScale: 1.0f,
            deltaSeconds: 0.25f);
        AssertThat(midPromote.NextDynamicProgress).IsLess(1.0f);
        AssertThat(midPromote.NextDynamicShare).IsLess(1.0f);
        AssertThat(midPromote.GodotShadowOpacity).IsEqual(1.0f);
        AssertThat(midPromote.GodotEnergy + midPromote.BakedEnergy).IsEqualApprox(expectedTotal, 1e-4f);

        CoupledStepResult promoted = Engine_LightShadowBudget.EvaluateCoupledBudgetStep(
            currentDynamicProgress: 0.0f,
            selectedDynamic: true,
            isBakedLight: true,
            guestActive: true,
            bakedVisible: true,
            baseEnergy: baseEnergy,
            flickerRatio: flickerRatio,
            eyeDist: 10.0f,
            lightRange: 14.0f,
            maxBakedLightRange: 150.0f,
            maxBakedShadowRange: 60.0f,
            rawAtlasScale: 1.0f,
            deltaSeconds: Engine_LightShadowBudget.CoupledFadeInSeconds);
        AssertThat(promoted.NextDynamicProgress).IsEqualApprox(1.0f, 1e-4f);
        AssertThat(promoted.NextDynamicShare).IsEqualApprox(1.0f, 1e-4f);
        AssertThat(promoted.GodotVisible).IsTrue();
        AssertThat(promoted.GodotShadowEnabled).IsTrue();
        AssertThat(promoted.GodotShadowOpacity).IsEqual(1.0f);
        AssertThat(promoted.GodotEnergy).IsEqualApprox(expectedTotal, 1e-4f);
        AssertThat(promoted.BakedEnergy).IsEqualApprox(0.0f, 1e-4f);

        // 2. Energy conservation across intermediate 0.75 s in / 0.45 s out crossfade steps (both promoting and demoting)
        float[] stepsUp = [0.15f, 0.25f, 0.35f];
        float progUp = 0.0f;
        foreach (float dt in stepsUp)
        {
            CoupledStepResult r = Engine_LightShadowBudget.EvaluateCoupledBudgetStep(
                currentDynamicProgress: progUp,
                selectedDynamic: true,
                isBakedLight: true,
                guestActive: true,
                bakedVisible: true,
                baseEnergy: baseEnergy,
                flickerRatio: flickerRatio,
                eyeDist: 12.0f,
                lightRange: 14.0f,
                maxBakedLightRange: 150.0f,
                maxBakedShadowRange: 60.0f,
                rawAtlasScale: 1.0f,
                deltaSeconds: dt);
            progUp = r.NextDynamicProgress;
            AssertThat(r.GodotEnergy + r.BakedEnergy).IsEqualApprox(expectedTotal, 1e-4f);
            AssertThat(r.GodotVisible).IsEqual(r.GodotShadowEnabled);
            AssertThat(r.GodotShadowOpacity).IsEqual(r.GodotShadowEnabled ? 1.0f : 0.0f);
        }
        AssertThat(progUp).IsEqualApprox(1.0f, 1e-4f);

        float[] stepsDown = [0.10f, 0.15f, 0.20f];
        float progDown = 1.0f;
        foreach (float dt in stepsDown)
        {
            CoupledStepResult r = Engine_LightShadowBudget.EvaluateCoupledBudgetStep(
                currentDynamicProgress: progDown,
                selectedDynamic: false,
                isBakedLight: true,
                guestActive: true,
                bakedVisible: true,
                baseEnergy: baseEnergy,
                flickerRatio: flickerRatio,
                eyeDist: 12.0f,
                lightRange: 14.0f,
                maxBakedLightRange: 150.0f,
                maxBakedShadowRange: 60.0f,
                rawAtlasScale: 1.0f,
                deltaSeconds: dt);
            progDown = r.NextDynamicProgress;
            AssertThat(r.GodotEnergy + r.BakedEnergy).IsEqualApprox(expectedTotal, 1e-4f);
            if (progDown <= 0.001f)
            {
                AssertThat(r.GodotVisible).IsFalse();
                AssertThat(r.GodotShadowEnabled).IsFalse();
                AssertThat(r.BakedEnergy).IsEqualApprox(expectedTotal, 1e-4f);
            }
        }
        AssertThat(progDown).IsEqualApprox(0.0f, 1e-4f);

        // 3. Decoupled baked_shadow_range (60m) vs baked_light_range (150m): between 60m and 150m -> lit, shadow skipped (-1.0)
        CoupledStepResult midFar = Engine_LightShadowBudget.EvaluateCoupledBudgetStep(
            currentDynamicProgress: 0.0f,
            selectedDynamic: false,
            isBakedLight: true,
            guestActive: true,
            bakedVisible: true,
            baseEnergy: baseEnergy,
            flickerRatio: flickerRatio,
            eyeDist: 90.0f,
            lightRange: 14.0f,
            maxBakedLightRange: 150.0f,
            maxBakedShadowRange: 60.0f,
            rawAtlasScale: 1.0f,
            deltaSeconds: 0.016f);
        AssertThat(midFar.BakedEnergy).IsGreater(0.0f);
        AssertThat(midFar.BakedAtlasScale).IsEqual(-1.0f);

        // Beyond maxBakedLightRange -> fully culled
        CoupledStepResult tooFar = Engine_LightShadowBudget.EvaluateCoupledBudgetStep(
            currentDynamicProgress: 0.0f,
            selectedDynamic: false,
            isBakedLight: true,
            guestActive: true,
            bakedVisible: true,
            baseEnergy: baseEnergy,
            flickerRatio: flickerRatio,
            eyeDist: 180.0f,
            lightRange: 14.0f,
            maxBakedLightRange: 150.0f,
            maxBakedShadowRange: 60.0f,
            rawAtlasScale: 1.0f,
            deltaSeconds: 0.016f);
        AssertThat(tooFar.BakedEnergy).IsEqual(0.0f);
    }

    [TestCase]
    public void BakedLightTable_WriteSlotData_PreservesUnboundedHdrAndAtlasSkipSentinel_AndZeroSlotClears()
    {
        float[] data = new float[Engine_BakedLightTable.Capacity * Engine_BakedLightTable.Rows * 4];
        Vector3 linearColor = new(4.5f, 2.2f, 0.4f);
        const float bakedEnergy = 3.0f;

        bool wrote = Engine_BakedLightTable.WriteSlotData(
            data,
            slot: 7,
            worldPosition: new Vector3(12.5f, 3.25f, -40.0f),
            nodeRange: 18.0f,
            linearColor: linearColor,
            bakedEnergy: bakedEnergy,
            statedRange: 16.0f,
            atlasRect: new Vector4(0.25f, 0.5f, -1.0f, 1.0f),
            isSpot: true,
            spotForward: new Vector3(0.0f, -1.0f, 0.0f),
            spotCosLimit: 0.65f,
            softCoreRadius: 2.0f,
            zoneMaskFloat: 3.0f,
            shadowFade: 0.85f);
        AssertThat(wrote).IsTrue();

        int rowStride = Engine_BakedLightTable.Capacity * 4;
        int col = 7 * 4;
        // Row 1 stores unbounded linear HDR color * energy without clamping to [0, 1]
        AssertThat(data[1 * rowStride + col + 0]).IsEqualApprox(13.5f, 1e-4f);
        AssertThat(data[1 * rowStride + col + 1]).IsEqualApprox(6.6f, 1e-4f);
        AssertThat(data[1 * rowStride + col + 2]).IsEqualApprox(1.2f, 1e-4f);
        // Row 2 stores atlasRect.z == -1.0f sentinel
        AssertThat(data[2 * rowStride + col + 2]).IsEqual(-1.0f);

        AssertThat(Engine_BakedLightTable.ZeroSlotData(data, 7)).IsTrue();
        for (int c = 0; c < 4; c++)
        {
            AssertThat(data[1 * rowStride + col + c]).IsEqual(0.0f);
        }
    }

    [TestCase]
    public void BuildVolumetricMeta_DistinguishesOpenAirLightsFromBoxSealedLights()
    {
        uint flags = Engine_LevelShadowMaps.BvhTriangle.DefaultFlags | Engine_LevelShadowMaps.BvhTriangle.FlagShadowCaster;
        var tris = new List<Engine_LevelShadowMaps.BvhTriangle>();

        // Open-air floor far below open light at (0, 5, 0)
        AddQuad(tris, new Vector3(-20f, 0f, -20f), new Vector3(-20f, 0f, 20f), new Vector3(20f, 0f, 20f), new Vector3(20f, 0f, -20f), flags);

        // Closed small 2x2x2 box around sealed light at (50, 5, 0)
        float bx0 = 49f, bx1 = 51f, by0 = 4f, by1 = 6f, bz0 = -1f, bz1 = 1f;
        AddQuad(tris, new Vector3(bx0, by0, bz0), new Vector3(bx1, by0, bz0), new Vector3(bx1, by0, bz1), new Vector3(bx0, by0, bz1), flags);
        AddQuad(tris, new Vector3(bx0, by1, bz1), new Vector3(bx1, by1, bz1), new Vector3(bx1, by1, bz0), new Vector3(bx0, by1, bz0), flags);
        AddQuad(tris, new Vector3(bx0, by0, bz0), new Vector3(bx0, by0, bz1), new Vector3(bx0, by1, bz1), new Vector3(bx0, by1, bz0), flags);
        AddQuad(tris, new Vector3(bx1, by0, bz1), new Vector3(bx1, by0, bz0), new Vector3(bx1, by1, bz0), new Vector3(bx1, by1, bz1), flags);
        AddQuad(tris, new Vector3(bx0, by0, bz1), new Vector3(bx1, by0, bz1), new Vector3(bx1, by1, bz1), new Vector3(bx0, by1, bz1), flags);
        AddQuad(tris, new Vector3(bx1, by0, bz0), new Vector3(bx0, by0, bz0), new Vector3(bx0, by1, bz0), new Vector3(bx1, by1, bz0), flags);

        var bvh = new Engine_LevelShadowMaps.BvhTree(tris);
        var openLight = new BakeGiLightSpec(
            Key: 101UL, WorldOrigin: new Vector3(0f, 5f, 0f), MaxRange: 14f, LinearColor: Vector3.One, EffectiveEnergy: 4f,
            IsSpot: false, SpotForward: Vector3.Forward, SpotCosLimit: -1f, IsIndoor: false, Role: Engine_LevelLights.LightBakeRole.StaticBaked);
        var sealedLight = openLight with { Key = 202UL, WorldOrigin = new Vector3(50f, 5f, 0f) };

        BakedLightVolumetricMeta[] meta = Engine_LevelStaticLighting.BuildVolumetricMeta(
            new[] { openLight, sealedLight }, shadowContainer: null, bvh);
        AssertThat(meta.Length).IsEqual(2);
        AssertThat(meta[0].LightKey).IsEqual(101UL);
        AssertThat(meta[0].OpenAirFraction).IsGreaterEqual(Engine_VolumetricLightShafts.MinOpenAirFraction);
        AssertThat(meta[1].LightKey).IsEqual(202UL);
        AssertThat(meta[1].OpenAirFraction).IsLess(Engine_VolumetricLightShafts.MinOpenAirFraction);
    }

    [TestCase]
    public void CVarsAndPresets_EnforceAlwaysOnBakedLightingCoupledCapsAndRanges()
    {
        AssertThat(RuntimeCVarSet.All.FirstOrDefault(d => d.Name == "baked_light_range")).IsNotNull();
        AssertThat(RuntimeCVarSet.All.FirstOrDefault(d => d.Name == "baked_shadow_range")).IsNotNull();
        AssertThat(RuntimeCVarSet.All.FirstOrDefault(d => d.Name == "volumetric_far_shaft_limit")).IsNotNull();
        AssertThat(RuntimeCVarSet.All.FirstOrDefault(d => d.Name == "baked_gi_dynamic_lights_entities_only")).IsNull();

        RuntimeCVarDefinition qualityDef = RuntimeCVarSet.All.First(d => d.Name == "baked_lighting_quality");
        AssertThat(qualityDef.AllowedValues).IsNotNull();
        AssertThat(qualityDef.AllowedValues!.Contains("off|Off", StringComparison.OrdinalIgnoreCase)).IsFalse();

        string[] tiers = [GraphicsPresets.UltraLow, GraphicsPresets.Low, GraphicsPresets.Balanced, GraphicsPresets.High, GraphicsPresets.Ultra];
        string[] desktopCaps = ["0", "1", "2", "3", "4"];
        string[] desktopLightRanges = ["90.0", "110.0", "150.0", "200.0", "260.0"];
        string[] desktopShadowRanges = ["30.0", "45.0", "60.0", "80.0", "110.0"];
        string[] desktopFarShafts = ["0", "48", "48", "48", "64"];

        for (int i = 0; i < tiers.Length; i++)
        {
            IReadOnlyDictionary<string, string> d = GraphicsPresets.Values(tiers[i], SettingMetadata.DesktopForwardPlus)!;
            AssertThat(d["placed_shadow_limit"]).IsEqual(desktopCaps[i]);
            AssertThat(d["placed_light_limit"]).IsEqual(desktopCaps[i]);
            AssertThat(d["baked_light_range"]).IsEqual(desktopLightRanges[i]);
            AssertThat(d["baked_shadow_range"]).IsEqual(desktopShadowRanges[i]);
            AssertThat(d["volumetric_far_shaft_limit"]).IsEqual(desktopFarShafts[i]);
        }

        string[] mobileCaps = ["0", "0", "1", "1", "2"];
        string[] mobileLightRanges = ["65.0", "80.0", "100.0", "130.0", "160.0"];
        string[] mobileShadowRanges = ["0.0", "25.0", "40.0", "55.0", "70.0"];

        for (int i = 0; i < tiers.Length; i++)
        {
            IReadOnlyDictionary<string, string> m = GraphicsPresets.Values(tiers[i], SettingMetadata.MobilePhone)!;
            AssertThat(m["placed_shadow_limit"]).IsEqual(mobileCaps[i]);
            AssertThat(m["placed_light_limit"]).IsEqual(mobileCaps[i]);
            AssertThat(m["baked_light_range"]).IsEqual(mobileLightRanges[i]);
            AssertThat(m["baked_shadow_range"]).IsEqual(mobileShadowRanges[i]);
            AssertThat(m.ContainsKey("volumetric_far_shaft_limit")).IsFalse();
        }
    }
}
