namespace Refii.Tests;

using System;
using System.IO;
using GdUnit4;
using Godot;
using Refii.Animations;
using Refii.Launcher.Core;
using Refii.Level;
using static GdUnit4.Assertions;

/// <summary>
/// Headless P1B &amp; P2B IDA catch-up unit and conformance tests:
/// removal of Modern <c>GetClassicWeather</c> fallback in <see cref="Engine_SnowPushes"/>,
/// <c>f2_keep_animated_in_view</c> defaulting to <c>false</c>,
/// <c>countSel</c> clip scale decoding + <see cref="Engine_ClipAnimator.SkinScale"/> composition,
/// and Disc + TU hook registration parity across Fable 2 and Fable 3.
/// </summary>
[TestSuite]
public sealed class P1BAndP2BCatchUpTests
{
    [AfterTest]
    public void Cleanup()
    {
        Engine_SnowPushes.ResetForTest();
    }

    [TestCase]
    public void EngineSnowPushes_RemovesGetClassicWeatherFallback_AndTracksClockExpiry()
    {
        string source = RepoSourceHelper.ReadGodotFile("src/Engine/level/environment/Engine_SnowPushes.cs");
        AssertThat(source.Contains("HostBridge.GetClassicWeather", StringComparison.Ordinal)).IsFalse();
        AssertThat(source.Contains("DrainSnowPushEvents", StringComparison.Ordinal)).IsTrue();

        var slots = new float[72];
        slots[3] = 2.5f;
        slots[7] = 6.25f;
        slots[11] = 4.0f;
        float maxEnd = Engine_SnowPushes.ComputeMaxPushEnd(slots);
        AssertThat(maxEnd).IsEqual(6.25f);

        float clock = 5.0f;
        AssertThat(Engine_SnowPushes.AdvanceClockAndCheckExpired(ref clock, maxEnd, 2.0)).IsFalse();
        AssertThat(clock).IsEqual(7.0f);
        AssertThat(Engine_SnowPushes.AdvanceClockAndCheckExpired(ref clock, maxEnd, 10.0)).IsTrue();
    }

    [TestCase]
    public void KeepAnimatedInView_DefaultsFalse()
    {
        AssertThat(RuntimeCVarSet.TryGet("f2_keep_animated_in_view", out RuntimeCVarDefinition? def)).IsTrue();
        AssertThat(def).IsNotNull();
        AssertThat(def!.DefaultValue).IsEqual("false");
    }

    [TestCase]
    public void ClipScaleDecoding_AndSkinScaleComposition_HandleCountSelUniformAndThreeAxis()
    {
        string decoderSrc = RepoSourceHelper.ReadGodotFile("src/Engine/animation/Engine_AnimDecoder.cs");
        AssertThat(decoderSrc.Contains("uint countSel = reader.Read(2);", StringComparison.Ordinal)).IsTrue();
        AssertThat(decoderSrc.Contains("if (countSel == 1u", StringComparison.Ordinal)).IsTrue();
        AssertThat(decoderSrc.Contains("else if (countSel >= 2u", StringComparison.Ordinal)).IsTrue();
        AssertThat(decoderSrc.Contains("public float[] BoneScales", StringComparison.Ordinal)).IsTrue();

        Vector3 scaled = Engine_ClipAnimator.SkinScale(
            new Vector3(0.5f, 0.5f, 0.5f),
            new Vector3(0.1f, 0.1f, 0.1f),
            new Vector3(0.2f, 0.2f, 0.2f));
        AssertThat(MathF.Abs(scaled.X - 1.0f) < 1e-4f).IsTrue();
        AssertThat(MathF.Abs(scaled.Y - 1.0f) < 1e-4f).IsTrue();
        AssertThat(MathF.Abs(scaled.Z - 1.0f) < 1e-4f).IsTrue();
    }

    [TestCase]
    public void Fable2AndFable3Tomls_RegisterP1BAndP2BAndParticleSimHooksWithDiscTuParity()
    {
        string f2Disc = RepoSourceHelper.ReadRepoFile("Fable2/versions/Fable2/refii_config.toml");
        string f2Tu1 = RepoSourceHelper.ReadRepoFile("Fable2/versions/Fable2TU1/refii_config.toml");
        string f3Disc = RepoSourceHelper.ReadRepoFile("Fable3/versions/Fable3/refiii_config.toml");
        string f3Tu3 = RepoSourceHelper.ReadRepoFile("Fable3/versions/Fable3TU3/refiii_config.toml");

        foreach (string hook in new[]
        {
            "rex_CECGraphicAppearanceLight_SetAsActive",
            "rex_CECGraphicAppearanceLight_MarkDirty",
            "rex_Weather_AddSnowPush",
            "rex_lhClothSim_FrameDispatch",
            "rex_CParticleEmitter_SimulateAndWriteVB",
            "rex_CParticleEmitter_StepParticle",
        })
        {
            AssertThat(f2Disc.Contains(hook, StringComparison.Ordinal)).OverrideFailureMessage($"F2 Disc missing {hook}").IsTrue();
            AssertThat(f2Tu1.Contains(hook, StringComparison.Ordinal)).OverrideFailureMessage($"F2 TU1 missing {hook}").IsTrue();
        }

        AssertThat(f3Disc.Contains("rex_CECGraphicAppearanceLight_SyncToRender", StringComparison.Ordinal)).IsTrue();
        AssertThat(f3Disc.Contains("rex_Weather_AddSnowPush", StringComparison.Ordinal)).IsTrue();
        AssertThat(f3Tu3.Contains("rex_CECGraphicAppearanceLight_SyncToRender", StringComparison.Ordinal)).IsTrue();
        AssertThat(f3Tu3.Contains("rex_Weather_AddSnowPush", StringComparison.Ordinal)).IsTrue();
    }
}
