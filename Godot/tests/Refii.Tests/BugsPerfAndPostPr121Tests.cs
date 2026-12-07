using System;
using System.Collections.Generic;
using GdUnit4;
using Godot;
using Refii.Core;
using Refii.Fx;
using Refii.Game;
using Refii.Gdb;
using Refii.Host;
using Refii.Launcher;
using Refii.Launcher.Core;
using Refii.Level;
using Refii.Lighting;
using Refii.Physics;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// Pure-managed headless unit tests covering:
/// 1) <c>unfocused_max_fps</c> CVar metadata, parsing, and window FPS resolution;
/// 2) <see cref="Engine_RdRetire.RetireBuffer"/> no-op safety on invalid RIDs;
/// 3) <see cref="Engine_ClothBody"/> unauthored distance fallback;
/// 4) <see cref="GameFx"/> &amp; <see cref="Engine_FxSystem"/> flourish double-trail helpers;
/// 5) Balanced preset &amp; GPU scaling helpers;
/// 6) <see cref="Engine_VisibilityOracle"/> dirty-slice bounds copy &amp; batch sun-shadow evaluation.
/// </summary>
[TestSuite]
public sealed class BugsPerfAndPostPr121Tests
{
    private static Plane[] MakeUnitBoxFrustum() =>
        new[]
        {
            new Plane(new Vector3(0f, 0f, 1f), 1f),
            new Plane(new Vector3(0f, 0f, -1f), 100f),
            new Plane(new Vector3(-1f, 0f, 0f), 20f),
            new Plane(new Vector3(1f, 0f, 0f), 20f),
            new Plane(new Vector3(0f, -1f, 0f), 20f),
            new Plane(new Vector3(0f, 1f, 0f), 20f),
        };

    [TestCase]
    public void UnfocusedMaxFps_MetadataParsingAndResolutionWork()
    {
        AssertThat(RuntimeCVarSet.TryGet("unfocused_max_fps", out RuntimeCVarDefinition? def)).IsTrue();
        AssertThat(def).IsNotNull();
        AssertThat(def!.DefaultValue).IsEqual("0");
        AssertThat(def.Capabilities.HasFlag(SettingCapabilities.DesktopWindow)).IsTrue();

        SettingPresentation presentation = SettingMetadata.Classify(def);
        AssertThat(presentation.Tab).IsEqual(SettingsTab.Display);
        AssertThat(SettingMetadata.Label("unfocused_max_fps")).IsEqual("Background frame limit");

        GameWindowSettings defaults = GameWindowSettings.FromValues(new Dictionary<string, string>(), "test.toml");
        AssertThat(defaults.UnfocusedMaxFps).IsEqual(0);

        GameWindowSettings capped30 = GameWindowSettings.FromValues(
            new Dictionary<string, string> { ["unfocused_max_fps"] = "30" }, "test.toml");
        AssertThat(capped30.UnfocusedMaxFps).IsEqual(30);

        GameWindowSettings clampedNeg = GameWindowSettings.FromValues(
            new Dictionary<string, string> { ["unfocused_max_fps"] = "-10" }, "test.toml");
        AssertThat(clampedNeg.UnfocusedMaxFps).IsEqual(0);

        GameWindowSettings clampedHigh = GameWindowSettings.FromValues(
            new Dictionary<string, string> { ["unfocused_max_fps"] = "999" }, "test.toml");
        AssertThat(clampedHigh.UnfocusedMaxFps).IsEqual(500);

        AssertThat(GameWindow.ResolveEffectiveMaxFps(0, focused: false, loadCoverHeld: false, idleMenuCapped: false, unfocusedMaxFps: 0))
            .IsEqual(0);
        AssertThat(GameWindow.ResolveEffectiveMaxFps(144, focused: true, loadCoverHeld: false, idleMenuCapped: false, unfocusedMaxFps: 30))
            .IsEqual(144);
        AssertThat(GameWindow.ResolveEffectiveMaxFps(144, focused: false, loadCoverHeld: false, idleMenuCapped: false, unfocusedMaxFps: 30))
            .IsEqual(30);
    }

    [TestCase]
    public void RdRetireBuffer_ClothDefaultDistance_AndDoubleTrailHelpers_Work()
    {
        // Invalid default RID is a safe no-op without needing RenderingDevice.
        Engine_RdRetire.RetireBuffer(default);

        AssertThat(Engine_ClothBody.DefaultMaxClothDistance).IsEqual(20.0f);
        AssertThat(Engine_ClothBody.EffectiveMaxDistance(20.0f, 1.0f)).IsEqual(20.0f);
        AssertThat(Engine_ClothBody.EffectiveMaxDistance(0.0f, 1.0f)).IsEqual(0.0f);
        AssertThat(Engine_ClothBody.EffectiveMaxDistance(float.NaN, 1.0f)).IsEqual(0.0f);
        AssertThat(Engine_ClothBody.EffectiveMaxDistance(20.0f, 25.0f)).IsEqual(200.0f);

        AssertThat(GameFx.ComputeDoubleTrailTipAlpha(10.0, 9.0, 10.0)).IsEqual(1.0f);
        AssertThat(GameFx.ComputeDoubleTrailTipAlpha(9.0, 9.0, 10.0)).IsEqual(0.0f);
        AssertThat(GameFx.ComputeDoubleTrailTipAlpha(double.NaN, 9.0, 10.0)).IsEqual(1.0f);

        Vector3 prevA = new(0f, 0f, 0f);
        Vector3 prevB = new(1f, 0f, 0f);
        Vector3 currA = new(0f, 1f, 0f);
        Vector3 currB = new(0f, 1f, 1f);
        Engine_FxSystem.InterpolateDoubleTrailSpan(prevA, prevB, currA, currB, 0.5f, out Vector3 midA, out Vector3 midB);
        AssertThat(midA.DistanceTo(midB)).IsGreater(0.95f);
    }

    [TestCase]
    public void BalancedRenderingHelpersAndPresetValues_MatchExpectedScaling()
    {
        var aoLow = Engine_ScreenSpaceAoEffect.ResolveQualityTier(new Vector2I(1920, 1080), 2048);
        AssertThat(aoLow).IsEqual((new Vector2I(960, 540), new Vector2I(1920, 1080), 2, 3));

        var aoBalanced = Engine_ScreenSpaceAoEffect.ResolveQualityTier(new Vector2I(1920, 1080), 4096);
        AssertThat(aoBalanced).IsEqual((new Vector2I(960, 540), new Vector2I(1920, 1080), 3, 3));

        var aoHigh = Engine_ScreenSpaceAoEffect.ResolveQualityTier(new Vector2I(1920, 1080), 8192);
        AssertThat(aoHigh).IsEqual((new Vector2I(1920, 1080), new Vector2I(1920, 1080), 4, 5));

        AssertThat(Engine_LevelLighting.ResolveBlendSplits(null, 4, 2048)).IsFalse();
        AssertThat(Engine_LevelLighting.ResolveBlendSplits(null, 4, 4096)).IsTrue();
        AssertThat(Engine_LevelLighting.ResolveBlendSplits(null, 2, 4096)).IsFalse();
        AssertThat(Engine_LevelLighting.ResolveBlendSplits(true, 4, 2048)).IsTrue();
        AssertThat(Engine_LevelLighting.ResolveBlendSplits(false, 4, 4096)).IsFalse();

        AssertThat(Engine_PostFxEffect.ResolveShaftDiv(new Vector2I(1920, 1080), 2048)).IsEqual(4);
        AssertThat(Engine_PostFxEffect.ResolveShaftDiv(new Vector2I(2560, 1440), 4096)).IsEqual(4);
        AssertThat(Engine_PostFxEffect.ResolveShaftDiv(new Vector2I(1920, 1080), 4096)).IsEqual(2);

        int prevMaxShafts = Engine_VolumetricLightShafts.MaxActiveShaftLights;
        try
        {
            Engine_VolumetricLightShafts.MaxActiveShaftLights = 16;
            AssertThat(Engine_VolumetricLightShafts.EffectiveMaxActiveShaftLights(2048)).IsEqual(8);
            AssertThat(Engine_VolumetricLightShafts.EffectiveMaxActiveShaftLights(4096)).IsEqual(16);
        }
        finally
        {
            Engine_VolumetricLightShafts.MaxActiveShaftLights = prevMaxShafts;
        }

        IReadOnlyDictionary<string, string> balanced =
            GraphicsPresets.Values(GraphicsPresets.Balanced, SettingMetadata.DesktopForwardPlus)!;
        AssertThat(balanced["sun_shadow_splits"]).IsEqual("4");
        AssertThat(balanced["sun_shadow_filter"]).IsEqual("2");
        AssertThat(balanced["sun_shadow_distance"]).IsEqual("120");
        AssertThat(balanced["anisotropic_filtering"]).IsEqual("4");
    }

    [TestCase]
    public void VisibilityOracle_DirtyDeltaCopyAndBatchEvaluation_MatchScalar()
    {
        Engine_VisibilityOracle.Clear();
        try
        {
            Engine_VisibilityOracle.SetTestView(0, true, Vector3.Zero, Vector3.Forward, MakeUnitBoxFrustum());

            int slot0 = Engine_VisibilityOracle.Register(
                Engine_VisibilityOracle.VisibilityCategory.Prop,
                new Vector3(0f, 0f, -10f),
                new Vector3(1f, 1f, 1f),
                nearGuardMetres: 2f,
                farDistanceMetres: 80f);
            int slot1 = Engine_VisibilityOracle.Register(
                Engine_VisibilityOracle.VisibilityCategory.Prop,
                new Vector3(0f, 0f, -20f),
                new Vector3(1.5f, 1.5f, 1.5f),
                nearGuardMetres: 2f,
                farDistanceMetres: 80f);

            AssertThat(slot0).IsEqual(0);
            AssertThat(slot1).IsEqual(1);

            var dest = new Engine_VisibilityOracle.GpuQueryBounds[8];
            uint seenGen = 0u;
            uint seenClear = 0u;
            int prevHigh = 0;

            // 1) Initial upload captures [0..1]
            int count1 = Engine_VisibilityOracle.CopyQueryBufferDelta(
                dest, ref seenGen, ref seenClear, ref prevHigh, out int min1, out int max1);
            AssertThat(count1).IsEqual(2);
            AssertThat(min1).IsEqual(0);
            AssertThat(max1).IsEqual(1);
            AssertThat(dest[0].CenterZ).IsEqual(-10f);
            AssertThat(dest[1].CenterZ).IsEqual(-20f);

            // 2) Clean frame skips copying
            int count2 = Engine_VisibilityOracle.CopyQueryBufferDelta(
                dest, ref seenGen, ref seenClear, ref prevHigh, out int min2, out int max2);
            AssertThat(count2).IsEqual(2);
            AssertThat(max2 < min2).IsTrue();

            // 3) Moving only slot1 (> 0.25m threshold) marks only [1..1] dirty
            Engine_VisibilityOracle.UpdateBounds(slot1, new Vector3(0f, 0f, -25f), new Vector3(1.5f, 1.5f, 1.5f));
            int count3 = Engine_VisibilityOracle.CopyQueryBufferDelta(
                dest, ref seenGen, ref seenClear, ref prevHigh, out int min3, out int max3);
            AssertThat(count3).IsEqual(2);
            AssertThat(min3).IsEqual(1);
            AssertThat(max3).IsEqual(1);
            AssertThat(dest[1].CenterZ).IsEqual(-25f);

            // 4) Batch evaluation matches scalar Query + EvaluateSunShadowVisibility
            var inputs = new Engine_VisibilityOracle.BatchQueryInput[]
            {
                new(slot0, 2.0f, IsInterior: false),
                new(slot1, 3.0f, IsInterior: true),
                new(-1, 1.0f, IsInterior: false),
            };
            var tiers = new Engine_VisibilityOracle.VisibilityTier[inputs.Length];
            var shadows = new bool[inputs.Length];
            Vector3 sunDir = new Vector3(0f, -1f, -0.25f).Normalized();

            Engine_VisibilityOracle.EvaluateVisibilityAndSunShadowsBatch(
                inputs, tiers, shadows, sunDir, 120f, 1.0f, outdoorsInSunlight: true);

            AssertThat(tiers[0]).IsEqual(Engine_VisibilityOracle.Query(slot0));
            AssertThat(tiers[1]).IsEqual(Engine_VisibilityOracle.Query(slot1));
            AssertThat(tiers[2]).IsEqual(Engine_VisibilityOracle.VisibilityTier.VisibleNear);

            bool scalarSun0 = Engine_VisibilityOracle.EvaluateSunShadowVisibility(
                slot0, sunDir, 120f, 1.0f, 2.0f, casterIndoors: false, outdoorsInSunlight: true, tiers[0]);
            AssertThat(shadows[0]).IsEqual(scalarSun0);
            AssertThat(shadows[1]).IsFalse(); // Interior item never casts exterior sun shadow in batch.
            AssertThat(shadows[2]).IsFalse(); // Out-of-range slot never casts sun shadow.
        }
        finally
        {
            Engine_VisibilityOracle.Clear();
        }
    }

    [TestCase]
    public void HostBridgeCacheKey_RefreshesEveryHostFrameOutOfGameAndCoalescesInGame()
    {
        try
        {
            // Out-of-game (boot, videos, front end): SampleGuestFrame rebases Frame to 0u every frame.
            Engine_GuestFrame.Publish(0u);
            long outKey1 = HostBridge.CacheFrameKey();
            long outKey1Again = HostBridge.CacheFrameKey();
            AssertThat(outKey1).IsLessEqual(-2L);
            AssertThat(outKey1Again).IsEqual(outKey1);

            // Advancing host frame refreshes the out-of-game key so Stated()/HeroEntityAddress() never freeze.
            Engine_FramePhases.AdvanceFrameIndexForTest();
            long outKey2 = HostBridge.CacheFrameKey();
            AssertThat(outKey2).IsLessEqual(-2L);
            AssertThat(outKey2).IsNotEqual(outKey1);

            // In-game (Frame > 0): coalesces across host frames until guest frame advances.
            Engine_GuestFrame.Publish(42u);
            AssertThat(HostBridge.CacheFrameKey()).IsEqual(42L);
            Engine_FramePhases.AdvanceFrameIndexForTest();
            AssertThat(HostBridge.CacheFrameKey()).IsEqual(42L);
            Engine_GuestFrame.Publish(43u);
            AssertThat(HostBridge.CacheFrameKey()).IsEqual(43L);

            // Quit to Title (Frame returns to 0u): fresh negative key, never collides with 0, -1, or earlier frames.
            Engine_GuestFrame.Publish(0u);
            long outKey3 = HostBridge.CacheFrameKey();
            AssertThat(outKey3).IsLessEqual(-2L);
            AssertThat(outKey3).IsNotEqual(outKey1);
            AssertThat(outKey3).IsNotEqual(outKey2);

            // Safe without native library in test host.
            AssertThat(HostBridge.Stated(HostBridge.StatedValue.FrontEnd)).IsEqual(0u);
            AssertThat(HostBridge.HeroEntityAddress()).IsEqual(0u);
        }
        finally
        {
            Engine_GuestFrame.Publish(0u);
        }

        // Source contract: GameVideo._Process must never early-return on Engine_GuestFrame before AdvanceVideo(delta).
        string? root = AppContext.BaseDirectory;
        for (int i = 0; i < 12 && root is not null && !System.IO.File.Exists(System.IO.Path.Combine(root, "Godot", "src", "game", "GameVideo.cs")); i++)
        {
            root = System.IO.Path.GetDirectoryName(root);
        }
        if (root is not null)
        {
            string videoSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(root, "Godot", "src", "game", "GameVideo.cs"));
            int pollIdx = videoSrc.IndexOf("Engine_GuestFrame.Frame", StringComparison.Ordinal);
            int advanceIdx = videoSrc.IndexOf("AdvanceVideo(delta);", StringComparison.Ordinal);
            AssertThat(pollIdx).IsGreater(0);
            AssertThat(advanceIdx).IsGreater(pollIdx);
            string between = videoSrc[pollIdx..advanceIdx];
            AssertThat(between.Contains("return;", StringComparison.Ordinal)).IsFalse();
        }
    }

    [TestCase]
    public void SunShadowMaskAndSweptPrism_ExcludeIndoorsAndClampBoxHeight()
    {
        uint outdoorOnly = Engine_LevelLighting.ResolveSunShadowCasterMask(lightZonesActive: true, hasSky: true);
        uint fallbackMask = Engine_LevelLighting.ResolveSunShadowCasterMask(lightZonesActive: false, hasSky: true);
        AssertThat(outdoorOnly & Engine_LightZones.IndoorMask).IsEqual(0u);
        AssertThat(fallbackMask & Engine_LightZones.IndoorMask).IsNotEqual(0u);

        // Tall coarse AABB (halfY = 5m, fullHeight = 10m) vs compact itemLongestExtent (2m) at shallow sun elevation:
        // With boxHeight clamped by itemLongestExtent, castLen is capped so a small object behind/above the frustum
        // cannot stretch a 50m shadow prism across the camera frustum.
        Plane[] frustum = MakeUnitBoxFrustum();
        Vector3 lightDir = new Vector3(0f, -0.25f, -0.9682458f).Normalized(); // dir.Z < 0 points into frustum (-Z)
        Vector3 center = new(0f, 0f, 15f); // 14m behind near plane (z=1 is near plane, z > 1 is behind camera)
        Vector3 half = new(0.5f, 5.0f, 0.5f);

        bool unclamped = Engine_VisibilityOracle.IsSunSweptPrismInFrustum(
            frustum, center, half, lightDir, 80f, itemLongestExtent: 0f);
        bool clamped = Engine_VisibilityOracle.IsSunSweptPrismInFrustum(
            frustum, center, half, lightDir, 80f, itemLongestExtent: 2.0f);

        AssertThat(unclamped).IsTrue();
        AssertThat(clamped).IsFalse();
    }

    [TestCase]
    public void WaterReflectionStaleInputs_RespectFovChangeAndRelaxedSunCosine()
    {
        Transform3D eye = Transform3D.Identity;
        Vector3 sun = new Vector3(0.1f, -0.9f, 0.2f).Normalized();
        // Rotate sun by ~0.5 degrees (cos ~ 0.99996 > 0.99985f threshold) -> should NOT re-render mirror!
        Vector3 subDegreeSun = (sun.Rotated(Vector3.Right, Mathf.DegToRad(0.5f))).Normalized();

        AssertThat(Engine_WaterReflection.IsMirrorStaleInputs(eye, eye, 60.0f, 60.05f, sun, subDegreeSun)).IsFalse();
        // FOV change > 0.1 degrees -> MUST re-render mirror!
        AssertThat(Engine_WaterReflection.IsMirrorStaleInputs(eye, eye, 60.0f, 60.25f, sun, sun)).IsTrue();

        // Cloth static banner pacing: 30 Hz within 20m (<400 m^2) and 15 Hz at/beyond 20m (>=400 m^2).
        AssertThat(Engine_ClothBody.StaticBannerStepIntervalSeconds(100.0f)).IsEqualApprox(1f / 30f, 1e-4f);
        AssertThat(Engine_ClothBody.StaticBannerStepIntervalSeconds(400.0f)).IsEqualApprox(1f / 15f, 1e-4f);
    }

    [TestCase]
    public void HostOwnedMagicCircleProfile_WorksWithoutSplineAndPreservesAlpha()
    {
        var profile = new Engine_RemasterMagicCircle.CircleProfile();
        var center = new Vector3(12f, 3f, -8f);
        AssertThat(Engine_RemasterMagicCircle.TryBuildHostProfile(center, 1f, center, profile)).IsTrue();
        float tier1Radius = profile.Radius;
        AssertThat(Engine_RemasterMagicCircle.TryBuildHostProfile(center, 5f, center, profile)).IsTrue();
        float tier5Radius = profile.Radius;

        AssertThat(tier1Radius).IsGreater(1.5f);
        AssertThat(tier5Radius).IsGreater(tier1Radius + 5.0f);
        AssertThat(Engine_RemasterMagicCircle.NormalizeCircleStrength(
            Engine_RemasterMagicCircle.AuthoredMaxIntensity, 1.0f, 1.0f)).IsEqualApprox(1.0f, 1e-4f);
    }

    [TestCase]
    public void PaintedDaySets_RequiresMajorityOfTotalCellsAndSnapsOnFirstHeroSample()
    {
        // 100 cells total, only 4 painted (e.g. cave/interior patch in an outdoor region).
        var sparse = new Engine_PaintedDaySets();
        var cells = new uint[100];
        Array.Fill(cells, Engine_PaintedDaySets.None);
        cells[0] = 0x40FF4518u;
        cells[1] = 0x40FF4518u;
        cells[2] = 0x40FF4518u;
        cells[3] = 0x538F6575u;
        sparse.Add(new Engine_PaintedDaySets.Grid
        {
            OriginX = 0f,
            OriginZ = 0f,
            SpanX = 40,
            SpanZ = 40,
            Cell = 4f,
            Width = 10,
            Height = 10,
            Cells = cells,
        });

        // Old PaintedCells bug would have seeded 0x40FF4518 (3/4 = 75% >= 50%); TotalCells requires >= 50/100.
        sparse.SeedDominantLayer();
        AssertThat(sparse.TotalCells).IsEqual(100);
        AssertThat(sparse.Layers.Count).IsEqual(0);

        // First hero sample in a painted cell snaps immediately to weight 1.0 (no 5s sweep).
        float snapMoved = sparse.Tick(new Vector3(1f, 0f, 1f), 0.016f);
        AssertThat(snapMoved).IsGreaterEqual(1.0f);
        AssertThat(sparse.Layers.Count).IsEqual(1);
        AssertThat(sparse.Layers[0].Hash).IsEqual(0x40FF4518u);
        AssertThat(sparse.Layers[0].Weight).IsEqualApprox(1.0f, 1e-4f);

        // If editor-seeded first and first in-game hero stands in unpainted terrain, clears immediately.
        var seededUnpainted = new Engine_PaintedDaySets();
        var mostlyUnpainted = new uint[100];
        Array.Fill(mostlyUnpainted, Engine_PaintedDaySets.None);
        for (int i = 0; i < 60; i++)
        {
            mostlyUnpainted[i] = 0x40FF4518u;
        }
        seededUnpainted.Add(new Engine_PaintedDaySets.Grid
        {
            OriginX = 0f,
            OriginZ = 0f,
            SpanX = 40,
            SpanZ = 40,
            Cell = 4f,
            Width = 10,
            Height = 10,
            Cells = mostlyUnpainted,
        });
        seededUnpainted.SeedDominantLayer();
        AssertThat(seededUnpainted.Layers.Count).IsEqual(1);
        seededUnpainted.Tick(new Vector3(38f, 0f, 38f), 0.016f);
        AssertThat(seededUnpainted.Layers.Count).IsEqual(0);
    }

    [TestCase]
    public void WaterCloudsWeatherOverridesOnly_IgnoreInheritedEnvThemeGlobalTemplateFields()
    {
        static uint FloatBits(float v) => unchecked((uint)BitConverter.SingleToInt32Bits(v));
        const uint normalScaleHash = 0xA027B7EEu;
        const uint disableVistaWaterHash = 0xE5E4C38Bu;

        var db = new GdbPatchDatabase();
        const uint waterBaseTemplateHash = 0x61000001u;
        var waterBase = new GdbPatchEntry(waterBaseTemplateHash, 0x01);
        waterBase.Properties.Add(new GdbPatchProperty(normalScaleHash, GdbFieldType.Float, FloatBits(1.0f)));
        waterBase.Properties.Add(new GdbPatchProperty(disableVistaWaterHash, GdbFieldType.Float, FloatBits(1.0f)));
        db.Entries.Add(waterBase);

        const uint globalWaterHash = 0x61000002u;
        var globalWater = new GdbPatchEntry(globalWaterHash, 0x01);
        globalWater.Properties.Add(new GdbPatchProperty(GdbView.HashParent, GdbFieldType.Reference, waterBaseTemplateHash));
        globalWater.Properties.Add(new GdbPatchProperty(normalScaleHash, GdbFieldType.Float, FloatBits(2.5f)));
        db.Entries.Add(globalWater);

        const uint globalWindHash = 0x61000003u;
        var globalWind = new GdbPatchEntry(globalWindHash, 0x01);
        globalWind.Properties.Add(new GdbPatchProperty(EnvHash.WindStrengthMax, GdbFieldType.Float, FloatBits(9.0f)));
        db.Entries.Add(globalWind);

        const uint envGlobalHash = 0x61000004u;
        var envGlobal = new GdbPatchEntry(envGlobalHash, 0x01);
        envGlobal.Properties.Add(new GdbPatchProperty(Engine_WaterTheme.WaterRecord, GdbFieldType.Reference, globalWaterHash));
        envGlobal.Properties.Add(new GdbPatchProperty(EnvHash.Wind, GdbFieldType.Reference, globalWindHash));
        db.Entries.Add(envGlobal);

        // Spell charge push theme inherits EnvThemeGlobal without declaring any Water or Wind override.
        const uint chargingLoHash = 0x61000005u;
        var chargingLo = new GdbPatchEntry(chargingLoHash, 0x01);
        chargingLo.Properties.Add(new GdbPatchProperty(GdbView.HashParent, GdbFieldType.Reference, envGlobalHash));
        db.Entries.Add(chargingLo);

        // Child theme overriding ONLY NormalScale in its own Water child record.
        const uint customWaterHash = 0x61000006u;
        var customWater = new GdbPatchEntry(customWaterHash, 0x01);
        customWater.Properties.Add(new GdbPatchProperty(GdbView.HashParent, GdbFieldType.Reference, globalWaterHash));
        customWater.Properties.Add(new GdbPatchProperty(normalScaleHash, GdbFieldType.Float, FloatBits(4.2f)));
        db.Entries.Add(customWater);

        const uint customThemeHash = 0x61000007u;
        var customTheme = new GdbPatchEntry(customThemeHash, 0x01);
        customTheme.Properties.Add(new GdbPatchProperty(GdbView.HashParent, GdbFieldType.Reference, envGlobalHash));
        customTheme.Properties.Add(new GdbPatchProperty(Engine_WaterTheme.WaterRecord, GdbFieldType.Reference, customWaterHash));
        db.Entries.Add(customTheme);

        byte[] gdb = GdbWriter.Serialize(db);
        bool chargeExtractedWater = Engine_WaterTheme.TryExtractRecord(new[] { gdb }, chargingLoHash, out WaterTheme chargeWater);
        bool chargeExtractedClouds = Engine_EnvironmentTheme.TryExtractCloudsRecord(new[] { gdb }, chargingLoHash, out CloudTheme chargeClouds);
        bool chargeExtractedWeather = Engine_EnvironmentTheme.TryExtractWeatherRecord(new[] { gdb }, chargingLoHash, out WeatherTheme chargeWeather);

        AssertThat(chargeExtractedWater).IsFalse();
        AssertThat(chargeWater.HasAny).IsFalse();
        AssertThat(chargeExtractedClouds).IsFalse();
        AssertThat(chargeClouds.HasAny).IsFalse();
        AssertThat(chargeExtractedWeather).IsFalse();
        AssertThat(chargeWeather.HasAny).IsFalse();

        bool customExtracted = Engine_WaterTheme.TryExtractRecord(new[] { gdb }, customThemeHash, out WaterTheme overriddenWater);
        AssertThat(customExtracted).IsTrue();
        AssertThat(overriddenWater.Stated[WaterThemeParam.NormalScale]).IsTrue();
        AssertThat(overriddenWater[WaterThemeParam.NormalScale]).IsEqualApprox(4.2f, 1e-4f);
        AssertThat(overriddenWater.Stated[WaterThemeParam.DisableVistaWater]).IsFalse();
    }

    [TestCase]
    public void MagicCircleLifecycle_ClearsOnSpellCastAndZeroFrameFade()
    {
        AssertThat(GameFx.IsSpellChargerSlideActive(null, 2, null)).IsTrue();
        AssertThat(GameFx.IsSpellChargerSlideActive(2, null, null)).IsTrue();
        AssertThat(GameFx.IsSpellChargerSlideActive(null, null, 2)).IsTrue();
        AssertThat(GameFx.IsSpellChargerSlideActive(null, 3, null)).IsFalse();
        AssertThat(GameFx.IsSpellChargerSlideActive(null, 1, null)).IsFalse();
        AssertThat(GameFx.IsSpellChargerSlideActive(null, null, null)).IsFalse();

        AssertThat(GameFx.ShouldObserveTrackedMagicCircle(
            wasEmitting: true, fadeDuration: 0f, fade: 1f, effectiveIntensity: 0.05f, hudChargerActive: true)).IsTrue();
        AssertThat(GameFx.ShouldObserveTrackedMagicCircle(
            wasEmitting: false, fadeDuration: 0.5f, fade: 0.5f, effectiveIntensity: 0.05f, hudChargerActive: false)).IsTrue();
        AssertThat(GameFx.ShouldObserveTrackedMagicCircle(
            wasEmitting: false, fadeDuration: 0f, fade: 1f, effectiveIntensity: 0.05f, hudChargerActive: false)).IsFalse();
        AssertThat(GameFx.ShouldObserveTrackedMagicCircle(
            wasEmitting: false, fadeDuration: 0f, fade: 1f, effectiveIntensity: 0.05f, hudChargerActive: true)).IsFalse();
        AssertThat(GameFx.ShouldObserveTrackedMagicCircle(
            wasEmitting: true, fadeDuration: 0f, fade: 1f, effectiveIntensity: 0f, hudChargerActive: false)).IsFalse();
        AssertThat(GameFx.ShouldObserveTrackedMagicCircle(
            wasEmitting: false, fadeDuration: 0.5f, fade: 0.001f, effectiveIntensity: 0.05f, hudChargerActive: false)).IsFalse();

        string? root = AppContext.BaseDirectory;
        for (int i = 0; i < 12 && root is not null && !System.IO.File.Exists(System.IO.Path.Combine(root, "Godot", "src", "game", "GameFx.cs")); i++)
        {
            root = System.IO.Path.GetDirectoryName(root);
        }
        AssertThat(root).IsNotNull();
        string gameFxSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(root!, "Godot", "src", "game", "GameFx.cs"));

        int chargerFnIdx = gameFxSrc.IndexOf("private static bool IsHudSpellChargerActive()", StringComparison.Ordinal);
        int resolveFnIdx = gameFxSrc.IndexOf("private static int ResolveLiveMagicCircleChargeLevel(", StringComparison.Ordinal);
        AssertThat(chargerFnIdx).IsGreater(0);
        AssertThat(resolveFnIdx).IsGreater(chargerFnIdx);
        string chargerBody = gameFxSrc[chargerFnIdx..resolveFnIdx];
        AssertThat(chargerBody.Contains("PlayerSpellChargeHashes", StringComparison.Ordinal)).IsFalse();

        int processIdx = gameFxSrc.IndexOf("public override void _Process(double delta)", StringComparison.Ordinal);
        int beginWalkIdx = gameFxSrc.IndexOf("Engine_RemasterMagicCircle.BeginWalk();", processIdx, StringComparison.Ordinal);
        AssertThat(processIdx).IsGreater(0);
        AssertThat(beginWalkIdx).IsGreater(processIdx);
        string preWalkBody = gameFxSrc[processIdx..beginWalkIdx];
        AssertThat(preWalkBody.Contains("Engine_RemasterMagicCircle.ClearAll();", StringComparison.Ordinal)).IsTrue();
    }

    [TestCase]
    public void HostOwnedLevelFxDedup_SuppressesStaticAttacherDuplicatesAndKeepsDynamicTorches()
    {
        const uint recordHash = 0x11223344u;
        const uint lampFlameHash = 0xB873C3D9u;
        const uint spellImpactHash = 0x12345678u;
        var lampPos = new Vector3(10f, 5f, -20f);
        var nearbyGuestPos = new Vector3(10.2f, 5.1f, -20.1f);
        var farGuestPos = new Vector3(12f, 5f, -20f);

        Engine_LevelFx.ClearLevelFx();
        try
        {
            Engine_LevelFx.RegisterHostOwnedPlacementForTest(recordHash, lampFlameHash, lampPos, initialActive: true);

            // ParticleAttacherComponent duplicate attached to static prop -> suppressed.
            AssertThat(GameFx.ShouldSuppressAsHostOwnedLevelFx(
                lampFlameHash, attachedEntity: 0x42001000u, ownerRecordHash: 0x99999999u,
                hasWorldOrigin: true, nearbyGuestPos, attachedIsDynamic: false, ownerIsDynamic: false)).IsTrue();

            // Carried torch attached to a dynamic entity at the exact same spot -> preserved.
            AssertThat(GameFx.ShouldSuppressAsHostOwnedLevelFx(
                lampFlameHash, attachedEntity: 0x42002000u, ownerRecordHash: 0x99999999u,
                hasWorldOrigin: true, nearbyGuestPos, attachedIsDynamic: true, ownerIsDynamic: false)).IsFalse();

            // Dynamic owner at the exact same spot -> preserved.
            AssertThat(GameFx.ShouldSuppressAsHostOwnedLevelFx(
                lampFlameHash, attachedEntity: 0u, ownerRecordHash: 0x99999999u,
                hasWorldOrigin: true, nearbyGuestPos, attachedIsDynamic: false, ownerIsDynamic: true)).IsFalse();

            // Different effect (e.g. spell impact) at the exact same spot -> preserved.
            AssertThat(GameFx.ShouldSuppressAsHostOwnedLevelFx(
                spellImpactHash, attachedEntity: 0x42001000u, ownerRecordHash: 0x99999999u,
                hasWorldOrigin: true, nearbyGuestPos, attachedIsDynamic: false, ownerIsDynamic: false)).IsFalse();

            // Beyond 0.75m match radius -> preserved.
            AssertThat(GameFx.ShouldSuppressAsHostOwnedLevelFx(
                lampFlameHash, attachedEntity: 0x42001000u, ownerRecordHash: 0x99999999u,
                hasWorldOrigin: true, farGuestPos, attachedIsDynamic: false, ownerIsDynamic: false)).IsFalse();

            // Hidden by static world -> preserved while hidden, suppressed once visible again.
            Engine_LevelFx.SyncRecordVisibility(recordHash, hiddenByStaticWorld: true);
            AssertThat(GameFx.ShouldSuppressAsHostOwnedLevelFx(
                lampFlameHash, attachedEntity: 0x42001000u, ownerRecordHash: 0x99999999u,
                hasWorldOrigin: true, nearbyGuestPos, attachedIsDynamic: false, ownerIsDynamic: false)).IsFalse();
            Engine_LevelFx.SyncRecordVisibility(recordHash, hiddenByStaticWorld: false);
            AssertThat(GameFx.ShouldSuppressAsHostOwnedLevelFx(
                lampFlameHash, attachedEntity: 0x42001000u, ownerRecordHash: 0x99999999u,
                hasWorldOrigin: true, nearbyGuestPos, attachedIsDynamic: false, ownerIsDynamic: false)).IsTrue();

            // Script-deactivated level FX -> preserved if guest activates a separate effect there.
            Engine_LevelFx.SetRecordFxActive(recordHash, false);
            AssertThat(GameFx.ShouldSuppressAsHostOwnedLevelFx(
                lampFlameHash, attachedEntity: 0x42001000u, ownerRecordHash: 0x99999999u,
                hasWorldOrigin: true, nearbyGuestPos, attachedIsDynamic: false, ownerIsDynamic: false)).IsFalse();
        }
        finally
        {
            Engine_LevelFx.ClearLevelFx();
        }
    }

    [TestCase]
    public void StaticBannerWind_DesynchronizesOppositeRoadSidesAndRespectsPause()
    {
        // Two banners placed perpendicular to (0.37, 0.53) on opposite sides of a street and rotated 180 deg.
        var leftBanner = new PhysMat4
        {
            R0 = new PhysVec4(1f, 0f, 0f, 0f),
            R1 = new PhysVec4(0f, 1f, 0f, 0f),
            R2 = new PhysVec4(0f, 0f, 1f, 0f),
            R3 = new PhysVec4(5.3f, 3.0f, -3.7f, 1f),
        };
        var rightBanner = new PhysMat4
        {
            R0 = new PhysVec4(-1f, 0f, 0f, 0f),
            R1 = new PhysVec4(0f, 1f, 0f, 0f),
            R2 = new PhysVec4(0f, 0f, -1f, 0f),
            R3 = new PhysVec4(-5.3f, 3.0f, 3.7f, 1f),
        };

        var baseWind = new Vector3(4.0f, 0.0f, 1.5f);
        Vector3 dir = baseWind.Normalized();

        const int sampleCount = 40;
        var leftStream = new float[sampleCount];
        var rightStream = new float[sampleCount];
        Vector3 leftMean = Vector3.Zero;
        Vector3 rightMean = Vector3.Zero;
        float maxDiff = 0f;

        for (int i = 0; i < sampleCount; i++)
        {
            double t = 0.5 + (i * 0.5);
            Vector3 wl = Engine_ClothBody.ComputeStaticBannerWind(baseWind, leftBanner, t);
            Vector3 wr = Engine_ClothBody.ComputeStaticBannerWind(baseWind, rightBanner, t);
            leftStream[i] = wl.Dot(dir);
            rightStream[i] = wr.Dot(dir);
            leftMean += wl;
            rightMean += wr;
            maxDiff = MathF.Max(maxDiff, (wl - wr).Length());
        }

        leftMean /= sampleCount;
        rightMean /= sampleCount;
        AssertThat(leftMean.Dot(dir)).IsGreater(2.0f);
        AssertThat(rightMean.Dot(dir)).IsGreater(2.0f);
        AssertThat(maxDiff).IsGreater(0.8f);

        // Compute Pearson correlation between streamwise envelopes — must not be tightly locked together.
        float meanL = 0f, meanR = 0f;
        for (int i = 0; i < sampleCount; i++) { meanL += leftStream[i]; meanR += rightStream[i]; }
        meanL /= sampleCount;
        meanR /= sampleCount;
        double cov = 0.0, varL = 0.0, varR = 0.0;
        for (int i = 0; i < sampleCount; i++)
        {
            double dl = leftStream[i] - meanL;
            double dr = rightStream[i] - meanR;
            cov += dl * dr;
            varL += dl * dl;
            varR += dr * dr;
        }
        double corr = cov / Math.Sqrt(Math.Max(varL * varR, 1e-9));
        AssertThat(corr).IsLess(0.65);

        // Pause contract: identical simTimeSec yields identical wind vector.
        Vector3 heldA = Engine_ClothBody.ComputeStaticBannerWind(baseWind, leftBanner, 12.345);
        Vector3 heldB = Engine_ClothBody.ComputeStaticBannerWind(baseWind, leftBanner, 12.345);
        AssertThat(heldA.IsEqualApprox(heldB)).IsTrue();

        // Step accumulator stagger fits within [0, interval) and differs across opposite banners.
        float interval = Engine_ClothBody.StaticBannerStepIntervalSeconds(100.0f);
        float staggerL = Engine_ClothBody.ComputeStaticBannerStepStagger(leftBanner, interval);
        float staggerR = Engine_ClothBody.ComputeStaticBannerStepStagger(rightBanner, interval);
        AssertThat(staggerL).IsGreaterEqual(0.0f);
        AssertThat(staggerL).IsLess(interval);
        AssertThat(staggerR).IsGreaterEqual(0.0f);
        AssertThat(staggerR).IsLess(interval);
        AssertThat(MathF.Abs(staggerL - staggerR)).IsGreater(1e-4f);
    }

    [TestCase]
    public void AlignedBillboardRotation_MatchesGuestFixedAxisConvention()
    {
        var right = new Vector3(1f, 0f, 0f);
        var up = new Vector3(0f, 0f, -1f);

        Engine_FxSystem.RotateAlignedAxes(right, up, 0f, out Vector3 r0, out Vector3 u0);
        AssertThat(r0.IsEqualApprox(right)).IsTrue();
        AssertThat(u0.IsEqualApprox(up)).IsTrue();

        Engine_FxSystem.RotateAlignedAxes(right, up, MathF.PI * 0.5f, out Vector3 r90, out Vector3 u90);
        AssertThat(r90.IsEqualApprox(up)).IsTrue();
        AssertThat(u90.IsEqualApprox(-right)).IsTrue();
        AssertThat(MathF.Abs(r90.Dot(u90))).IsLess(1e-5f);

        Engine_FxSystem.RotateAlignedAxes(right, up, MathF.PI, out Vector3 r180, out Vector3 u180);
        AssertThat(r180.IsEqualApprox(-right)).IsTrue();
        AssertThat(u180.IsEqualApprox(-up)).IsTrue();
        AssertThat(MathF.Abs(r180.Length() - 1f)).IsLess(1e-5f);
        AssertThat(MathF.Abs(u180.Length() - 1f)).IsLess(1e-5f);
    }

    [TestCase]
    public void CameraObserveStamp_Locks15HzPushesToIntegerTicks_AndPreserves30HzDoublePushes()
    {
        // Standard 15 Hz camera cadence on a 30 Hz guest-frame cadence:
        // push on T=10, no-push on T=10 (FrameStamp 10.5), push on T=11.
        double s10 = GameWorld.ResolveCameraObserveStamp(
            isEmpty: true, snap: false, managerChanged: true, pushed: true,
            cameraTick: 10u, lastObservedGameTick: 0u, frameStamp: 9.5, newestTick: 0.0);
        AssertThat(s10).IsEqual(10.0);

        // Next genuine push arrives at integer game tick 11 -> stamped at 11.0 (not 10.5).
        double s11 = GameWorld.ResolveCameraObserveStamp(
            isEmpty: false, snap: false, managerChanged: false, pushed: true,
            cameraTick: 11u, lastObservedGameTick: 10u, frameStamp: 10.5, newestTick: 10.0);
        AssertThat(s11).IsEqual(11.0);

        // Genuine 30 Hz double-push within same integer game tick uses sub-tick FrameStamp.
        double s11b = GameWorld.ResolveCameraObserveStamp(
            isEmpty: false, snap: false, managerChanged: false, pushed: true,
            cameraTick: 11u, lastObservedGameTick: 11u, frameStamp: 11.5, newestTick: 11.0);
        AssertThat(s11b).IsEqual(11.5);

        // Verify constant velocity across 15 Hz integer tick timeline produces smooth motion with 0 snaps.
        long snapsBefore = Engine_TickTimeline.Snaps;
        var timeline = new Engine_TickTimeline();
        timeline.Reset(10.0, new Transform3D(Basis.Identity, new Vector3(0f, 0f, 0f)), 50f);
        timeline.Advance(1_000_000UL, 10.0);
        timeline.Observe(11.0, new Transform3D(Basis.Identity, new Vector3(0.5f, 0f, 0f)), 50f);
        timeline.Advance(1_066_667UL, 10.5);
        timeline.Observe(12.0, new Transform3D(Basis.Identity, new Vector3(1.0f, 0f, 0f)), 50f);
        Vector3 mid = timeline.Advance(1_133_333UL, 11.5).Origin;
        AssertThat(mid.X).IsGreater(0.45f);
        AssertThat(mid.X).IsLess(1.05f);
        AssertThat(Engine_TickTimeline.Snaps).IsEqual(snapsBefore);
    }

    [TestCase]
    public void MeshlessDynamicEntity_InterpolatesOnDemandWithoutNode()
    {
        var rec = new DynamicEntityRecord
        {
            Address = 0x55550001u,
            ModelHash = 0u,
            Node = null,
            HasUsablePlacement = true,
            PreviousPosition = new Vector3(0f, 1f, 0f),
            Position = new Vector3(1.5f, 1f, 0f),
            PreviousRotation = Quaternion.Identity,
            Rotation = Quaternion.Identity,
            LastDeltaSeq = 1u,
        };

        var stated1 = new Transform3D(Basis.Identity, new Vector3(-1.5f, 1f, 0f));
        Transform3D drawn1 = GameEntities.StepMeshlessRecord(rec, in stated1, guestTick: 20u, frame: 100UL, nowUsec: 1_000_000UL, drawTick: 19.5);
        AssertThat(rec.HasDrawn).IsTrue();
        AssertThat(drawn1.Origin.IsFinite()).IsTrue();

        // Advance next guest tick for flying projectile.
        rec.PreviousPosition = rec.Position;
        rec.Position = new Vector3(3.0f, 1f, 0f);
        rec.LastDeltaSeq = 2u;
        var stated2 = new Transform3D(Basis.Identity, new Vector3(-3.0f, 1f, 0f));
        Transform3D drawn2 = GameEntities.StepMeshlessRecord(rec, in stated2, guestTick: 21u, frame: 101UL, nowUsec: 1_016_667UL, drawTick: 20.5);
        AssertThat(drawn2.Origin.X).IsLess(drawn1.Origin.X);
        AssertThat(drawn2.Origin.X).IsGreater(-3.5f);
    }

    [TestCase]
    public void MultiEmitterBeamSplineRouting_AndMagicCircleReleaseLock_Work()
    {
        // Multi-emitter beam splines route independently by EmitterId and occurrence.
        var entries = new List<GameFx.BeamSplineEntry>();
        int count = 0;
        var eA = GameFx.ResolveBeamSplineSlot(entries, ref count, 0x1001u);
        var eB = GameFx.ResolveBeamSplineSlot(entries, ref count, 0x1002u);
        var eA2 = GameFx.ResolveBeamSplineSlot(entries, ref count, 0x1001u);
        AssertThat(count).IsEqual(2);
        AssertThat(ReferenceEquals(eA, eA2)).IsTrue();
        AssertThat(ReferenceEquals(eA, eB)).IsFalse();
        AssertThat(GameFx.ResolveBeamSplineOccurrence(entries, 0)).IsEqual(0);
        AssertThat(GameFx.ResolveBeamSplineOccurrence(entries, 1)).IsEqual(0);

        // Modern magic circle suppresses original vanilla circle effects.
        AssertThat(Engine_RemasterMagicCircle.ShouldSuppressOriginalEffect(
            Engine_RemasterMagicCircle.MagicCircleEffectHash, remasterActive: true)).IsTrue();
        AssertThat(Engine_RemasterMagicCircle.ShouldSuppressOriginalEffect(
            Engine_RemasterMagicCircle.MagicCircleWaveEffectHash, remasterActive: true)).IsTrue();
        AssertThat(Engine_RemasterMagicCircle.ShouldSuppressOriginalEffect(
            Engine_RemasterMagicCircle.MagicCircleEffectHash, remasterActive: false)).IsFalse();

        // Releasing a Level 4 spell must keep Tier 4 and Tier 4 spell colour locked (no Level 1 snap-back).
        bool hasLatched = false;
        int chargeLevel = 1;
        int[] slots = { -1, -1, -1, -1, -1 };
        int[] liveSpells = { 1, 0, 3, 2, 4 };
        Engine_RemasterMagicCircle.ResolveLatchedChargeState(
            lockChargeState: false, incomingCharge: 4, liveSpells,
            ref hasLatched, ref chargeLevel, slots);
        AssertThat(hasLatched).IsTrue();
        AssertThat(chargeLevel).IsEqual(4);
        AssertThat(slots[3]).IsEqual(2);

        // Spell release arrives with lockChargeState=true and HUD dropping to 1 / 0: must hold Tier 4!
        int[] emptySpells = { 7, 7, 7, 7, 7 };
        int held = Engine_RemasterMagicCircle.ResolveLatchedChargeState(
            lockChargeState: true, incomingCharge: 1, emptySpells,
            ref hasLatched, ref chargeLevel, slots);
        AssertThat(held).IsEqual(4);
        AssertThat(chargeLevel).IsEqual(4);
        AssertThat(slots[3]).IsEqual(2);
    }
}
