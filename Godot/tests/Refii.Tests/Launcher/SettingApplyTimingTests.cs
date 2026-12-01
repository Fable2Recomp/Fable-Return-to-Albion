namespace Refii.Tests;

using System.Collections.Generic;
using System.Linq;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Launcher.Core;

[TestSuite]
public class SettingApplyTimingTests
{
    [TestCase]
    public void TestApplyTimingIsDeclaredDirectlyOnDefinitions()
    {
        foreach (string key in new[] { "occlusion_culling", "occlusion_auto_metres", "occlusion_rays_per_thread", "occlusion_bvh_quality" })
        {
            AssertThat(SettingMetadata.NeedsRestart(key)).OverrideFailureMessage(key).IsTrue();
            AssertThat(SettingMetadata.ApplyTimingOf(key)).IsEqual(SettingApplyTiming.NextLaunch);
        }

        AssertThat(SettingMetadata.NeedsRestart(Refii.Models.Engine_ShaderVariant.Key)).IsTrue();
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
        var current = new Dictionary<string, string> { [Refii.Models.Engine_ShaderVariant.Key] = "lite", ["render_scale_percent"] = "50" };
        AssertThat(SettingMetadata.ChangesNeedRestart(current, new[] { (Refii.Models.Engine_ShaderVariant.Key, "lite") })).IsFalse();
        AssertThat(SettingMetadata.ChangesNeedRestart(current, new[] { (Refii.Models.Engine_ShaderVariant.Key, "\"LITE\"") })).IsFalse();
        AssertThat(SettingMetadata.ChangesNeedRestart(current, new[] { (Refii.Models.Engine_ShaderVariant.Key, "full") })).IsTrue();
        AssertThat(SettingMetadata.ChangesNeedRestart(current, new[] { ("render_scale_percent", "75") })).IsFalse();
        AssertThat(SettingMetadata.ChangesNeedRestart(new Dictionary<string, string>(),
            new[] { (Refii.Models.Engine_ShaderVariant.Key, RuntimeCVarSet.All.First(d => d.Name == Refii.Models.Engine_ShaderVariant.Key).DefaultValue) })).IsFalse();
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

            // Desktop Forward+ also requires a restart when shader_variant changes (UltraLow <-> Balanced).
            SettingMetadata.CapabilitiesOverride = SettingMetadata.DesktopForwardPlus;
            var desktopUltraLow = GraphicsPresets.Values(GraphicsPresets.UltraLow, SettingMetadata.DesktopForwardPlus)!;
            AssertThat(SettingMetadata.PresetNeedsRestart(desktopUltraLow, GraphicsPresets.Balanced)).IsTrue();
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
