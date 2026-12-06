using System;
using System.Collections.Generic;
using GdUnit4;
using Godot;
using Refii.Core;
using Refii.Fx;
using Refii.Game;
using Refii.Host;
using Refii.Launcher;
using Refii.Launcher.Core;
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
}
