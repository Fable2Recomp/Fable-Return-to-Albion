using GdUnit4;
using Godot;
using Refii.Animations;
using Refii.Lighting;
using Refii.Ui;
using static GdUnit4.Assertions;

namespace Refii.Tests;

[TestSuite]
public sealed class Round14PerfAndVisualTests
{
    [TestCase]
    public void ClipPlayhead_LoopingRunCycle_DoesNotSnapOnMicroContinuityDeltaOrWrap()
    {
        var playhead = new Engine_ClipPlayhead();
        const double length = 0.68;
        const double step = 1.0 / 15.0;

        // Tick 10: start looping run cycle
        playhead.Observe(0.10, 0.10 + step, tick: 10u, length: length, loop: true, cut: false, drawTick: 10.5);
        double tBefore = playhead.Time;
        playhead.Advance(1.0 / 60.0, drawTick: 10.75);

        // Tick 11: 2ms continuity jitter on previous (would previously trigger setTimeCut!)
        double prevWithMicroDelta = (0.10 + step) + 0.002;
        playhead.Observe(prevWithMicroDelta, prevWithMicroDelta + step, tick: 11u, length: length, loop: true, cut: false, drawTick: 11.0);
        AssertThat(playhead.Error != 0.0 || System.Math.Abs(playhead.Time - tBefore) < 0.05).IsTrue();

        // Wrap tick where previous == 0.0 and current > 1.5 / 15s (e.g. sprint wrap)
        playhead.Observe(0.0, 0.12, tick: 12u, length: length, loop: true, cut: false, drawTick: 12.25);
        AssertThat(playhead.Rate > 0.5).IsTrue();
    }

    [TestCase]
    public void VolumetricMidTier_PublishesLightsAndDynamicCapsules()
    {
        Engine_VolumetricLightShafts.SetMedium(0.02f, new Color(1f, 1f, 1f), 0.65f, 0.0f);

        var lights = new[]
        {
            new Engine_VolumetricLightShafts.ShaftLightInput(
                Position: new Vector3(1f, 2f, 3f),
                StatedRange: 12f,
                NodeRange: 12f,
                LinearColor: new Vector3(1f, 0.8f, 0.5f),
                Energy: 2.0f,
                FogEnergyScale: 1.0f,
                AtlasRect: new Vector4(0f, 0f, 0.25f, 0f),
                IndoorFromOutside: false,
                SpotDir: Vector3.Down,
                SpotCosHalfAngle: -1f,
                CasterMask: 1u,
                SoftCoreRadius: 0.2f,
                HasPrecomputedMask: true),
        };
        var capsules = new[]
        {
            new Engine_VolumetricLightShafts.VolumetricCapsule(
                SegA: new Vector3(1f, 0f, 2f),
                SegB: new Vector3(1f, 1.8f, 2f),
                Radius: 0.35f,
                Feather: 0.2f),
        };

        Engine_VolumetricLightShafts.UpdateMid(15f, lights, capsules);

        var dstLights = new Engine_VolumetricLightShafts.ShaftLightInput[4];
        var dstCapsules = new Engine_VolumetricLightShafts.VolumetricCapsule[4];
        bool ok = Engine_VolumetricLightShafts.TrySnapshotMid(
            dstLights, out int lCount, dstCapsules, out int cCount,
            out float midMax, out _, out _, out _, out _);

        AssertThat(ok).IsTrue();
        AssertThat(lCount).IsEqual(1);
        AssertThat(cCount).IsEqual(1);
        AssertThat(midMax).IsEqual(15f);
        AssertThat(dstLights[0].CasterMask).IsEqual(1u);

        Engine_VolumetricLightShafts.HideMidVolume();
    }

    [TestCase]
    public void ShaftQuality_BalancedAndUltra_HaveCrispShadowSoftnessAndSteps()
    {
        var balanced = Engine_PostFxEffect.ResolveShaftQuality(new Vector2I(1920, 1080), "balanced");
        var ultra = Engine_PostFxEffect.ResolveShaftQuality(new Vector2I(1920, 1080), "ultra");

        AssertThat(balanced.MidRaySteps >= 6).IsTrue();
        AssertThat(balanced.ShadowSoftness <= 0.016f).IsTrue();
        AssertThat(balanced.StaticTemporalAlpha <= 0.80f).IsTrue();
        AssertThat(ultra.CloseRaySteps >= 16).IsTrue();
        AssertThat(ultra.ShadowSoftness <= 0.010f).IsTrue();
    }

    [TestCase]
    public void UiParticles_LogoScreens_UseFullResolution()
    {
        AssertThat(Engine_UiParticles.ShouldUseFullResolutionGlint("frontendstartupscreen", hasLogoEffect: false)).IsTrue();
        AssertThat(Engine_UiParticles.ShouldUseFullResolutionGlint("frontendmainmenu", hasLogoEffect: false)).IsTrue();
        AssertThat(Engine_UiParticles.ShouldUseFullResolutionGlint("custom", hasLogoEffect: true)).IsTrue();
        AssertThat(Engine_UiParticles.ShouldUseFullResolutionGlint("hud", hasLogoEffect: false)).IsFalse();
    }
}
