using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using GdUnit4;
using Refii.AndroidRuntime;
using Refii.Launcher.Core;
using Refii.Lighting;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>`android_lean_modern` (<see cref="Engine_LeanModern"/>): the game-fed particle fade, and the lamps' reach and fade.</summary>
[TestSuite]
public sealed class AndroidLeanModernTests
{
    private static string FileText(string repoPath, [CallerFilePath] string source = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "../../..", repoPath))).Replace("\r\n", "\n");

    /// <summary>Only the modern model's own shaders drop the fade, and not under the lean setting.</summary>
    [TestCase]
    public void LeanModernKeepsTheParticleFade()
    {
        AssertThat(Engine_LeanModern.ParticleFadeOff(classicActive: false, modernModel: true, leanFx: false)).IsTrue();
        AssertThat(Engine_LeanModern.ParticleFadeOff(classicActive: false, modernModel: true, leanFx: true)).IsFalse();
        AssertThat(Engine_LeanModern.ParticleFadeOff(classicActive: false, modernModel: false, leanFx: false)).IsFalse();
        AssertThat(Engine_LeanModern.ParticleFadeOff(classicActive: true, modernModel: true, leanFx: false)).IsFalse();
    }

    /// <summary>With lean modern off in test host, the hook preserves !classic &amp;&amp; modern.</summary>
    [TestCase]
    public void TheDesktopKeepsItsFade()
    {
        AssertThat(Engine_LeanModern.Fx).IsFalse();
        foreach (bool classic in new[] { false, true })
        {
            foreach (bool modern in new[] { false, true })
            {
                AssertThat(Engine_LeanModern.ParticleFadeOff(classic, modern)).IsEqual(!classic && modern);
            }
        }
    }

    /// <summary>Under lean modern the lamps' reach multiplier is the setting; anywhere else the modern model's own.</summary>
    [TestCase]
    public void TheLeanReachReplacesTheModernReach()
    {
        float modern = Engine_LevelLights.ModernBaseReachScale;
        AssertThat(Engine_LeanModern.LampReach(lean: true, setting: 1.0f, modernReach: modern)).IsEqual(1.0f);
        AssertThat(Engine_LeanModern.LampReach(lean: true, setting: 1.25f, modernReach: modern)).IsEqual(1.25f);
        AssertThat(Engine_LeanModern.LampReach(lean: false, setting: 1.0f, modernReach: modern)).IsEqual(modern);
        AssertThat(Engine_LeanModern.DefaultLampReach).IsEqual(1.0f);
        AssertThat(Engine_LeanModern.MaxLampReach).IsEqual(modern);
    }

    /// <summary>
    /// The default is what tests got from <c>placed_light_reach_scale = 0.667</c> under the
    /// modern model, for the reach and for a lamp's stated fade, without touching the fable model.
    /// </summary>
    [TestCase]
    public void TheDefaultIsThePhoneTestsCounter()
    {
        const float testsGlobal = 0.667f;
        float modern = Engine_LevelLights.ModernBaseReachScale;
        float lean = Engine_LeanModern.DefaultLampReach;
        AssertThat(Engine_LeanModern.LampReach(true, lean, modern)).IsEqualApprox(modern * testsGlobal, 1e-3f);

        // ApplyDistanceFade's modern cutoff for a stated fade at the presets' 45 m.
        const float raw = 12f;
        const float rangePresetScale = 45f / 60f;
        float countered = raw * 2f * testsGlobal * rangePresetScale;
        float leanCutoff = Engine_LeanModern.LampFadeCutoff(true, lean, modern, raw * 2f * 1f * rangePresetScale, authored: true);
        AssertThat(leanCutoff).IsEqualApprox(countered, 0.01f);

        // A lamp with no stated fade fades at the view distance, which is not the lamp's own.
        AssertThat(Engine_LeanModern.LampFadeCutoff(true, lean, modern, 45f, authored: false)).IsEqual(45f);
        AssertThat(Engine_LeanModern.LampFadeCutoff(false, lean, modern, 18f, authored: true)).IsEqual(18f);
    }

    /// <summary>The fade share sets the ramp when above 0; 0 keeps the modern model's.</summary>
    [TestCase]
    public void TheFadeShareSetsTheRamp()
    {
        AssertThat(Engine_LeanModern.LampFadeRamp(lean: true, share: 0f, cutoff: 45f, ramp: 30f)).IsEqual(30f);
        AssertThat(Engine_LeanModern.LampFadeRamp(lean: true, share: 0.33f, cutoff: 45f, ramp: 30f)).IsEqualApprox(14.85f, 1e-4f);
        AssertThat(Engine_LeanModern.LampFadeRamp(lean: false, share: 0.33f, cutoff: 45f, ramp: 30f)).IsEqual(30f);
        AssertThat(Engine_LeanModern.LampFadeRamp(lean: true, share: 0.05f, cutoff: 0f, ramp: 30f)).IsGreater(0f);
    }

    /// <summary>A shadow bake always covers the modern model's own reach, so raising the setting later never clips a lamp at an old bake.</summary>
    [TestCase]
    public void TheBakeCoversTheModernReach()
    {
        float modern = Engine_LevelLights.ModernBaseReachScale;
        foreach (float setting in new[] { 0.5f, 1.0f, 1.25f, 1.5f })
        {
            float reach = Engine_LeanModern.LampReach(true, setting, modern);
            AssertThat(reach * Engine_LeanModern.BakeReachLift(true, setting, modern)).IsEqualApprox(modern, 1e-5f);
        }

        AssertThat(Engine_LeanModern.BakeReachLift(false, 1.0f, modern)).IsEqual(1f);
    }

    /// <summary>The settings clamp to valid bounds.</summary>
    [TestCase]
    public void TheSettingsClamp()
    {
        AssertThat(Engine_LeanModern.ClampReach(0.1f)).IsEqual(Engine_LeanModern.MinLampReach);
        AssertThat(Engine_LeanModern.ClampReach(3f)).IsEqual(Engine_LeanModern.MaxLampReach);
        AssertThat(Engine_LeanModern.ClampReach(float.NaN)).IsEqual(Engine_LeanModern.DefaultLampReach);
        AssertThat(Engine_LeanModern.ClampReach(1.2f)).IsEqual(1.2f);
        AssertThat(Engine_LeanModern.ClampFade(-1f)).IsEqual(0f);
        AssertThat(Engine_LeanModern.ClampFade(0f)).IsEqual(0f);
        AssertThat(Engine_LeanModern.ClampFade(0.01f)).IsEqual(0.05f);
        AssertThat(Engine_LeanModern.ClampFade(2f)).IsEqual(1f);
    }

    /// <summary>When Fx is false every lamp hook returns what it was given and never reads the lamp settings.</summary>
    [TestCase]
    public void TheDesktopLampsAreUntouched()
    {
        AssertThat(Engine_LeanModern.LampsLean).IsFalse();
        AssertThat(Engine_LeanModern.LampReach(Engine_LevelLights.ModernBaseReachScale)).IsEqual(Engine_LevelLights.ModernBaseReachScale);
        AssertThat(Engine_LeanModern.BakeReachLift(true, Engine_LevelLights.ModernBaseReachScale)).IsEqual(1f);
        AssertThat(Engine_LeanModern.LampFadeCutoff(36f, authored: true)).IsEqual(36f);
        AssertThat(Engine_LeanModern.LampFadeRamp(36f, 18f)).IsEqual(18f);
        AssertThat(typeof(Engine_LeanModern).GetField("_lampSettings", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)).IsNull();
        AssertThat(FileText("Godot/src/Engine/Lighting/Engine_LeanModern.cs")).NotContains("IsAndroid");
    }

    /// <summary>The hooks stand where the modern model scales a lamp's and an effect light's reach and fade.</summary>
    [TestCase]
    public void TheHooksAreWired()
    {
        string lights = FileText("Godot/src/Engine/Lighting/Engine_LevelLights.cs");
        AssertThat(lights).Contains("Engine_LightingFrame.ModernModel ? Engine_LeanModern.LampReach(ModernBaseReachScale) : 1.0f");
        AssertThat(lights).Contains("authoredReach *= Engine_LeanModern.BakeReachLift(Engine_LightingFrame.ModernModel, ModernBaseReachScale);");
        AssertThat(lights).Contains("cutoff = Engine_LeanModern.LampFadeCutoff(cutoff, authored);");
        AssertThat(lights).Contains("ramp = Engine_LeanModern.LampFadeRamp(cutoff, ramp);");
        // The cutoff is shortened before the modern ramp is taken from it, and the share is applied after.
        int cut = lights.IndexOf("LampFadeCutoff(cutoff, authored)", StringComparison.Ordinal);
        int modernRamp = lights.IndexOf("ramp = MathF.Max(ramp * 2.0f, cutoff * 0.5f);", StringComparison.Ordinal);
        int share = lights.IndexOf("LampFadeRamp(cutoff, ramp)", StringComparison.Ordinal);
        AssertThat(cut < modernRamp && modernRamp < share).IsTrue();
        AssertThat(FileText("Godot/src/Engine/fx/FableFx.cs"))
            .Contains("? Refii.Lighting.Engine_LeanModern.LampReach(Refii.Lighting.Engine_LevelLights.ModernBaseReachScale)");
    }

    /// <summary>The keys are Tuning rows at the code's defaults, with player names.</summary>
    [TestCase]
    public void TheKeysAreRegistered()
    {
        foreach ((string key, string value) in new[]
                 {
                     (Engine_LeanModern.Key, "true"),
                     (Engine_LeanModern.LampReachKey, "1"),
                     (Engine_LeanModern.LampFadeKey, "0"),
                 })
        {
            RuntimeCVarDefinition? row = RuntimeCVarSet.All.SingleOrDefault(d => d.Name == key);
            AssertThat(row).OverrideFailureMessage(key + " is not a registered setting").IsNotNull();
            AssertThat(row!.DefaultValue).IsEqual(value);
            AssertThat(SettingMetadata.HasExplicit(key)).OverrideFailureMessage(key + " has no player's name").IsTrue();
        }

        AssertThat(float.Parse("1", System.Globalization.CultureInfo.InvariantCulture)).IsEqual(Engine_LeanModern.DefaultLampReach);
    }
}
