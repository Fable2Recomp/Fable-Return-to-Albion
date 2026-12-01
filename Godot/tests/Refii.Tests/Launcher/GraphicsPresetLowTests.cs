namespace Refii.Tests.Launcher;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.AndroidRuntime;
using Refii.Launcher.Core;

/// <summary>
/// Mobile 5-tier presets (<see cref="GraphicsPresets.UltraLow"/> as the modern-lighting lowest tier
/// replacing legacy <c>android_low</c>/<c>android_low_lean</c>; <see cref="GraphicsPresets.Low"/>,
/// <see cref="GraphicsPresets.Balanced"/>, <see cref="GraphicsPresets.High"/>, <see cref="GraphicsPresets.Ultra"/>).
/// </summary>
[TestSuite]
public class GraphicsPresetLowTests
{
    private const string RetiredLowLean = "android_low_lean";

    private static readonly Dictionary<string, string> FromLowLean = new(StringComparer.Ordinal)
    {
        ["android_modern_lighting"] = "true",
        ["lite_fog"] = "table",
        ["lite_fold_modern_model"] = "true",
        ["lite_prop_fragment_world"] = "true",
        ["lite_pack_lightmap_uv"] = "true",
        ["lite_ground_ao"] = "off",
    };

    private static readonly string[] LeanOnly =
    {
        "android_modern_lighting", "lite_fog", "lite_fold_modern_model",
        "lite_prop_fragment_world", "lite_pack_lightmap_uv", "lite_ground_ao",
    };

    private static readonly string[] OtherMobilePresets =
        { GraphicsPresets.Low, GraphicsPresets.Balanced, GraphicsPresets.High, GraphicsPresets.Ultra };

    [BeforeTest]
    public void StandInForAPhone() => SettingMetadata.CapabilitiesOverride = SettingMetadata.MobilePhone;

    [AfterTest]
    public void BackToThisPlatform() => SettingMetadata.CapabilitiesOverride = null;

    private static string DefaultOf(string key) => RuntimeCVarSet.All.First(d => d.Name == key).DefaultValue;

    private static string Flat(IReadOnlyDictionary<string, string> values) =>
        string.Join("\n", values.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Key + "=" + pair.Value));

    private static string Config(string text)
    {
        string path = Path.Combine(Refii.Tests.TestTemp.Root, "refii-low-" + Guid.NewGuid().ToString("N") + ".toml");
        File.WriteAllText(path, text);
        return path;
    }

    private static Dictionary<string, string> LowLeanPhoneAt18()
    {
        var ultraLowValues = GraphicsPresets.Values(GraphicsPresets.UltraLow)!;
        var phone = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string key, string value) in ultraLowValues.Where(pair => !LeanOnly.Contains(pair.Key)))
        {
            phone[key] = value;
        }

        foreach ((string key, string value) in FromLowLean)
        {
            phone[key] = value;
        }

        phone[Refii.Models.Engine_ShaderVariant.NormalMapsKey] = "fast";
        phone[GraphicsPresets.Key] = RetiredLowLean;
        phone[GraphicsPresets.RevisionKey] = "18";
        return phone;
    }

    [TestCase]
    public void TestUltraLowTakesModernLeanSettingsWithNormalMapsOff()
    {
        IReadOnlyDictionary<string, string> ultraLow = GraphicsPresets.Values(GraphicsPresets.UltraLow)!;
        foreach ((string key, string value) in FromLowLean)
        {
            AssertThat(ultraLow[key]).OverrideFailureMessage(key).IsEqual(value);
        }

        AssertThat(ultraLow[Refii.Models.Engine_ShaderVariant.Key]).IsEqual("ultra_low");
        AssertThat(ultraLow[Refii.Models.Engine_ShaderVariant.NormalMapsKey]).IsEqual("off");
        AssertThat(ultraLow.ContainsKey(Refii.Lighting.Engine_LeanModern.Key)).IsFalse();
        AssertThat(DefaultOf(Refii.Lighting.Engine_LeanModern.Key)).IsEqual("true");
        AssertThat(ultraLow["render_scale_percent"]).IsEqual("40");
        AssertThat(ultraLow["sun_shadow_distance"]).IsEqual("0");
        AssertThat(ultraLow["placed_light_limit"]).IsEqual("4");
        AssertThat(ultraLow["lite_shadowless"]).IsEqual("true");
        AssertThat(ultraLow.ContainsKey("android_low_ram_mode")).IsFalse();
    }

    [TestCase]
    public void TestEveryMobilePresetSetsTheSameSettingsItsLightingModelAmongThem()
    {
        string[] members = GraphicsPresets.Members.OrderBy(k => k, StringComparer.Ordinal).ToArray();
        foreach (string preset in GraphicsPresets.Order)
        {
            AssertThat(GraphicsPresets.Values(preset)!.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray())
                .OverrideFailureMessage(preset).IsEqual(members);
        }

        AssertThat(GraphicsPresets.Values(GraphicsPresets.UltraLow)!["android_modern_lighting"]).IsEqual("true");
        foreach (string preset in OtherMobilePresets)
        {
            AssertThat(GraphicsPresets.Values(preset)!["android_modern_lighting"]).OverrideFailureMessage(preset).IsEqual("false");
            foreach (string key in LeanOnly)
            {
                AssertThat(GraphicsPresets.Values(preset)![key]).OverrideFailureMessage(preset + " " + key).IsEqual(DefaultOf(key));
            }
        }

        foreach (string key in GraphicsPresets.Members)
        {
            AssertThat(RuntimeCVarSet.All.Any(d => d.Name == key)).OverrideFailureMessage(key + " is not a setting").IsTrue();
            AssertThat(SettingMetadata.Label(key)).OverrideFailureMessage(key + " has no phone name").IsNotNull();
        }
    }

    [TestCase]
    public void TestSwitchingFromUltraLowGivesTheOtherPresetExactly()
    {
        IReadOnlyDictionary<string, string> ultraLow = GraphicsPresets.Values(GraphicsPresets.UltraLow)!;
        foreach (string preset in OtherMobilePresets)
        {
            var phone = new Dictionary<string, string>();
            GraphicsPresets.Apply(GraphicsPresets.UltraLow, phone);
            AssertThat(GraphicsPresets.Apply(preset, phone)).IsTrue();
            AssertThat(GraphicsPresets.Current(phone)).OverrideFailureMessage(preset).IsEqual(preset);
            foreach (string key in ultraLow.Keys)
            {
                AssertThat(phone[key]).OverrideFailureMessage(preset + " " + key).IsEqual(GraphicsPresets.Values(preset)![key]);
            }

            var fresh = new Dictionary<string, string>();
            GraphicsPresets.Apply(preset, fresh);
            AssertThat(Flat(phone)).OverrideFailureMessage(preset).IsEqual(Flat(fresh));
        }

        string config = Config("max_fps = 30\n");
        try
        {
            IReadOnlyDictionary<string, string> balanced = GraphicsPresets.Values(GraphicsPresets.Balanced)!;
            AndroidQuickSettings.ApplyPreset(config, GraphicsPresets.UltraLow, (_, _) => { });
            AssertThat(AndroidQuickSettings.Value(config, "android_modern_lighting")).IsEqual("true");
            var live = new Dictionary<string, string>();
            AndroidQuickSettings.ApplyPreset(config, GraphicsPresets.Balanced, (k, v) => live[k] = v);
            AssertThat(AndroidQuickSettings.Preset(config)).IsEqual(GraphicsPresets.Balanced);
            foreach (string key in ultraLow.Keys)
            {
                AssertThat(AndroidQuickSettings.Value(config, key)).OverrideFailureMessage(key).IsEqual(balanced[key]);
                AssertThat(live[key]).OverrideFailureMessage(key).IsEqual(balanced[key]);
            }

            foreach (string key in LeanOnly)
            {
                AssertThat(AndroidQuickSettings.Value(config, key)).OverrideFailureMessage(key).IsEqual(DefaultOf(key));
            }

            AssertThat(AndroidQuickSettings.Value(config, "android_modern_lighting")).IsEqual("false");
            AssertThat(AndroidQuickSettings.FrameCap(config)).IsEqual(30);
        }
        finally
        {
            File.Delete(config);
        }
    }

    [TestCase]
    public void TestApplyingUltraLowWritesItsValuesAndReadsBack()
    {
        var model = new RuntimeSettingsModel();
        model.ApplyGraphicsPreset(GraphicsPresets.UltraLow);
        AssertThat(model.CurrentGraphicsPreset()).IsEqual(GraphicsPresets.UltraLow);
        AssertThat(model.Values[GraphicsPresets.RevisionKey]).IsEqual(GraphicsPresets.Revision.ToString());
        foreach ((string key, string value) in GraphicsPresets.Values(GraphicsPresets.UltraLow)!)
        {
            AssertThat(model.Values[key]).OverrideFailureMessage(key).IsEqual(value);
        }

        string path = Path.Combine(Refii.Tests.TestTemp.Root, "refii-low-" + Guid.NewGuid().ToString("N") + ".toml");
        try
        {
            var values = new Dictionary<string, string>();
            AssertThat(GraphicsPresets.Apply(GraphicsPresets.UltraLow, values)).IsTrue();
            AssertThat(RuntimeConfig.WriteValues(path, values, out string _)).IsTrue();
            SortedDictionary<string, string> read = RuntimeConfig.ReadValues(path);
            AssertThat(GraphicsPresets.Current(read)).IsEqual(GraphicsPresets.UltraLow);
            AssertThat(Refii.Core.Engine_RefiiConfig.Bool(read, "android_modern_lighting", false)).IsTrue();
            AssertThat(Refii.Core.Engine_RefiiConfig.String(read, "lite_fog", "")).IsEqual("table");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestCase]
    public void TestAChangeOnUltraLowReadsAsCustom()
    {
        foreach (string key in new[] { "lite_fog", "android_modern_lighting", "render_scale_percent" })
        {
            var model = new RuntimeSettingsModel();
            model.ApplyGraphicsPreset(GraphicsPresets.UltraLow);
            string original = model.Values[key];
            model.Values[key] = key switch { "lite_fog" => "full", "android_modern_lighting" => "false", _ => "55" };
            AssertThat(model.RefreshGraphicsPreset(key)).OverrideFailureMessage(key).IsTrue();
            AssertThat(model.Values[GraphicsPresets.Key]).OverrideFailureMessage(key).IsEqual(GraphicsPresets.Custom);

            model.Values[key] = original;
            model.RefreshGraphicsPreset(key);
            AssertThat(model.Values[GraphicsPresets.Key]).OverrideFailureMessage(key).IsEqual(GraphicsPresets.UltraLow);
        }
    }

    [TestCase]
    public void TestALowLeanPhoneMovesToUltraLowOnItsNextStart()
    {
        Dictionary<string, string> phone = LowLeanPhoneAt18();
        AssertThat(GraphicsPresets.Upgrade(phone)).IsTrue();
        AssertThat(phone[GraphicsPresets.Key]).IsEqual(GraphicsPresets.UltraLow);
        AssertThat(phone[GraphicsPresets.RevisionKey]).IsEqual(GraphicsPresets.Revision.ToString());
        AssertThat(GraphicsPresets.Current(phone)).IsEqual(GraphicsPresets.UltraLow);
        foreach ((string key, string value) in GraphicsPresets.Values(GraphicsPresets.UltraLow)!)
        {
            AssertThat(phone[key]).OverrideFailureMessage(key).IsEqual(value);
        }

        AssertThat(phone[Refii.Models.Engine_ShaderVariant.NormalMapsKey]).IsEqual("off");
        AssertThat(GraphicsPresets.Upgrade(phone)).IsFalse();

        string path = Path.Combine(Refii.Tests.TestTemp.Root, "refii-low-" + Guid.NewGuid().ToString("N") + ".toml");
        try
        {
            var older = new Dictionary<string, string> { [GraphicsPresets.Key] = RetiredLowLean, [GraphicsPresets.RevisionKey] = "17" };
            AssertThat(RuntimeConfig.WriteValues(path, older, out string _)).IsTrue();
            SortedDictionary<string, string> read = RuntimeConfig.ReadValues(path);
            AssertThat(GraphicsPresets.Upgrade(read)).IsTrue();
            AssertThat(RuntimeConfig.WriteValues(path, read, out string _)).IsTrue();
            SortedDictionary<string, string> after = RuntimeConfig.ReadValues(path);
            AssertThat(after[GraphicsPresets.Key]).IsEqual(GraphicsPresets.UltraLow);
            AssertThat(GraphicsPresets.Current(after)).IsEqual(GraphicsPresets.UltraLow);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestCase]
    public void TestTheRetiredAndLegacyNamesReadAsCanonical()
    {
        AssertThat(GraphicsPresets.Canonical(RetiredLowLean)).IsEqual(GraphicsPresets.UltraLow);
        AssertThat(GraphicsPresets.Canonical("\"Android_Low_Lean\"")).IsEqual(GraphicsPresets.UltraLow);
        AssertThat(GraphicsPresets.Canonical("android_low")).IsEqual(GraphicsPresets.UltraLow);
        AssertThat(GraphicsPresets.Canonical("android_mid")).IsEqual(GraphicsPresets.Low);
        AssertThat(GraphicsPresets.Canonical("android")).IsEqual(GraphicsPresets.Balanced);
        AssertThat(GraphicsPresets.Canonical("android_high")).IsEqual(GraphicsPresets.High);
        AssertThat(GraphicsPresets.Label(RetiredLowLean)).IsEqual("Ultra Low");
        AssertThat(ReferenceEquals(GraphicsPresets.Values(RetiredLowLean), GraphicsPresets.Values(GraphicsPresets.UltraLow))).IsTrue();
        AssertThat(GraphicsPresets.PickWarning(RetiredLowLean)).IsNull();
        AssertThat(AndroidQuickSettings.PresetLabel(RetiredLowLean)).IsEqual("Preset: Ultra Low");
        AssertThat(SettingMetadata.PresetSummary(RetiredLowLean)).IsEqual(SettingMetadata.PresetSummary(GraphicsPresets.UltraLow));

        var values = new Dictionary<string, string>(GraphicsPresets.Values(GraphicsPresets.UltraLow)!) { [GraphicsPresets.Key] = RetiredLowLean };
        AssertThat(GraphicsPresets.Current(values)).IsEqual(GraphicsPresets.UltraLow);
        Dictionary<string, string> at18 = LowLeanPhoneAt18();
        AssertThat(GraphicsPresets.Current(at18)).IsEqual(GraphicsPresets.Custom);

        var applied = new Dictionary<string, string>();
        AssertThat(GraphicsPresets.Apply(RetiredLowLean, applied)).IsTrue();
        AssertThat(applied[GraphicsPresets.Key]).IsEqual(GraphicsPresets.UltraLow);

        RuntimeCVarDefinition definition = RuntimeCVarSet.All.First(d => d.Name == GraphicsPresets.Key);
        AssertThat(RuntimeSettingsModel.OptionsFor(definition, new Dictionary<string, string>())
            .Any(option => option.Value == RetiredLowLean)).IsFalse();
        AssertThat(AndroidQuickSettings.Presets.Contains(RetiredLowLean)).IsFalse();
        foreach (string gpu in new[] { "Adreno (TM) 640", "Adreno (TM) 830", "Mali-G715", "" })
        {
            AssertThat(AndroidPhoneLauncher.FirstPreset(gpu).Preset).IsNotEqual(RetiredLowLean);
        }
    }

    [TestCase]
    public void TestAPhoneOnAnotherPresetTakesTheFableModelOnUpgrade()
    {
        foreach (string preset in OtherMobilePresets)
        {
            var phone = new Dictionary<string, string>();
            GraphicsPresets.Apply(preset, phone);
            phone["android_modern_lighting"] = "true";
            phone["lite_fog"] = "table";
            phone[GraphicsPresets.RevisionKey] = "18";
            AssertThat(GraphicsPresets.Upgrade(phone)).OverrideFailureMessage(preset).IsTrue();
            AssertThat(phone[GraphicsPresets.Key]).OverrideFailureMessage(preset).IsEqual(preset);
            AssertThat(phone["android_modern_lighting"]).OverrideFailureMessage(preset).IsEqual("false");
            AssertThat(phone["lite_fog"]).OverrideFailureMessage(preset).IsEqual(DefaultOf("lite_fog"));
            AssertThat(GraphicsPresets.Current(phone)).OverrideFailureMessage(preset).IsEqual(preset);

            var before = new Dictionary<string, string>(phone);
            AssertThat(GraphicsPresets.Upgrade(phone)).OverrideFailureMessage(preset).IsFalse();
            AssertThat(Flat(phone)).OverrideFailureMessage(preset).IsEqual(Flat(before));
        }

        var low = new Dictionary<string, string> { [GraphicsPresets.Key] = "android_low", [GraphicsPresets.RevisionKey] = "18" };
        AssertThat(GraphicsPresets.Upgrade(low)).IsTrue();
        foreach ((string key, string value) in FromLowLean)
        {
            AssertThat(low[key]).OverrideFailureMessage(key).IsEqual(value);
        }
        AssertThat(GraphicsPresets.Current(low)).IsEqual(GraphicsPresets.UltraLow);
    }
}
