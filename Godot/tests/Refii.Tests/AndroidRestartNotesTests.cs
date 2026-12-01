namespace Refii.Tests;

using System.Collections.Generic;
using System.Linq;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Launcher.Core;

[TestSuite]
public class AndroidRestartNotesTests
{
    [TestCase]
    public void TestApplyTimingIsDeclaredDirectlyOnDefinitions()
    {
        foreach (string key in new[] { "occlusion_culling", "occlusion_auto_metres", "occlusion_rays_per_thread", "occlusion_bvh_quality" })
        {
            AssertThat(SettingMetadata.NeedsRestart(key)).OverrideFailureMessage(key).IsTrue();
            AssertThat(SettingMetadata.ApplyTimingOf(key)).IsEqual(SettingApplyTiming.NextLaunch);
        }

        AssertThat(SettingMetadata.NeedsRestart("android_modern_lighting")).IsTrue();
        AssertThat(SettingMetadata.NeedsRestart(Refii.Models.Engine_ShaderVariant.NormalMapsKey)).IsTrue();
        AssertThat(SettingMetadata.NeedsRestart("max_fps")).IsFalse();
        AssertThat(SettingMetadata.NeedsRestart("render_scale_percent")).IsFalse();
        AssertThat(SettingMetadata.NeedsRestart("prop_cull_distance_scale")).IsFalse();
        AssertThat(SettingMetadata.NeedsRestart("no_such_setting")).IsFalse();
        AssertThat(SettingMetadata.ApplyTimingOf("foliage_density")).IsEqual(SettingApplyTiming.NextLevelLoad);
    }

    [TestCase]
    public void TestOnlyAChangedValueCounts()
    {
        var current = new Dictionary<string, string> { ["android_modern_lighting"] = "true", ["render_scale_percent"] = "50" };
        AssertThat(SettingMetadata.ChangesNeedRestart(current, new[] { ("android_modern_lighting", "true") })).IsFalse();
        AssertThat(SettingMetadata.ChangesNeedRestart(current, new[] { ("android_modern_lighting", "\"TRUE\"") })).IsFalse();
        AssertThat(SettingMetadata.ChangesNeedRestart(current, new[] { ("android_modern_lighting", "false") })).IsTrue();
        AssertThat(SettingMetadata.ChangesNeedRestart(current, new[] { ("render_scale_percent", "75") })).IsFalse();
        AssertThat(SettingMetadata.ChangesNeedRestart(new Dictionary<string, string>(),
            new[] { ("android_modern_lighting", RuntimeCVarSet.All.First(d => d.Name == "android_modern_lighting").DefaultValue) })).IsFalse();
    }

    [TestCase]
    public void TestUltraLowToHighNeedsARestartAndTheSamePresetDoesNot()
    {
        SettingMetadata.CapabilitiesOverride = SettingMetadata.MobilePhone;
        try
        {
            var ultraLow = new Dictionary<string, string>();
            GraphicsPresets.Apply(GraphicsPresets.UltraLow, ultraLow);
            var high = new Dictionary<string, string>();
            GraphicsPresets.Apply(GraphicsPresets.High, high);
            AssertThat(GraphicsPresets.Values(GraphicsPresets.High)!
                .Any(pair => SettingMetadata.NeedsRestart(pair.Key) && pair.Value != ultraLow.GetValueOrDefault(pair.Key))).IsTrue();
            AssertThat(SettingMetadata.PresetNeedsRestart(ultraLow, GraphicsPresets.High)).IsTrue();
            AssertThat(SettingMetadata.PresetNeedsRestart(high, GraphicsPresets.High)).IsFalse();
            AssertThat(SettingMetadata.PresetNeedsRestart(ultraLow, GraphicsPresets.UltraLow)).IsFalse();
            AssertThat(SettingMetadata.PresetNeedsRestart(ultraLow, GraphicsPresets.Custom)).IsFalse();
        }
        finally
        {
            SettingMetadata.CapabilitiesOverride = null;
        }
    }

    [TestCase]
    public void TestTheNotesAreCalm()
    {
        foreach (string note in new[] { SettingMetadata.RestartSettingNote, SettingMetadata.RestartPresetNote })
        {
            AssertThat(note).Contains("next time you start the game");
            AssertThat(note.Contains('!')).IsFalse();
            AssertThat(note.ToLowerInvariant()).NotContains("warning").NotContains("error").NotContains("restart");
        }
    }
}
