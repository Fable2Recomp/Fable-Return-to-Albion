using System.Collections.Generic;
using System.Linq;
using GdUnit4;
using Refii.Launcher.Core;
using Refii.Renderer.Mobile;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>The switches of godot-patches/0014-0016 (MobileEnginePatchSwitches).</summary>
[TestSuite]
public sealed class MobileEnginePatchSwitchesTests
{
    private static IEnumerable<string> Keys =>
        MobileEnginePatchSwitches.Bools.Select(b => b.Key).Append(MobileEnginePatchSwitches.FrontToBackReachKey);

    /// <summary>Lossless skips default on and optional ones stay off; explicit values and reach clamp cleanly.</summary>
    [TestCase]
    public void ReadsTheKeysAndClampsTheReach()
    {
        (bool[] bools, int reach) = MobileEnginePatchSwitches.Wanted(new Dictionary<string, string>());
        for (int i = 0; i < MobileEnginePatchSwitches.Bools.Count; ++i)
        {
            bool expectedDefault = DefaultOnSwitches.Contains(MobileEnginePatchSwitches.Bools[i].Key);
            AssertThat(bools[i]).OverrideFailureMessage(MobileEnginePatchSwitches.Bools[i].Key).IsEqual(expectedDefault);
        }
        AssertThat(reach).IsEqual(0);

        var allOff = MobileEnginePatchSwitches.Bools.ToDictionary(b => b.Key, _ => "false");
        AssertThat(MobileEnginePatchSwitches.Wanted(allOff).Bools.Any(b => b)).IsFalse();

        var values = MobileEnginePatchSwitches.Bools.ToDictionary(b => b.Key, _ => "true");
        values[MobileEnginePatchSwitches.FrontToBackReachKey] = "32";
        (bools, reach) = MobileEnginePatchSwitches.Wanted(values);
        AssertThat(bools.All(b => b)).IsTrue();
        AssertThat(reach).IsEqual(32);

        values[MobileEnginePatchSwitches.FrontToBackReachKey] = "-5";
        AssertThat(MobileEnginePatchSwitches.Wanted(values).Reach).IsEqual(0);
        values[MobileEnginePatchSwitches.FrontToBackReachKey] = "100000";
        AssertThat(MobileEnginePatchSwitches.Wanted(values).Reach).IsEqual(MobileEnginePatchSwitches.MaxReach);
    }

    /// <summary>Each key drives its own engine setting, all under Mobile's renderer settings.</summary>
    [TestCase]
    public void EachKeyHasItsOwnEngineSetting()
    {
        var settings = MobileEnginePatchSwitches.Bools.Select(b => b.Setting)
            .Append(MobileEnginePatchSwitches.FrontToBackReachSetting).ToList();
        AssertThat(settings.Distinct().Count()).IsEqual(settings.Count);
        AssertThat(settings.All(s => s.StartsWith("rendering/renderer/") && s.EndsWith("_mobile"))).IsTrue();
    }

    /// <summary>Lossless Mobile patch switches default on and stay out of presets; optional ones remain off by default.</summary>
    private static readonly string[] DefaultOnSwitches =
    {
        MobileEnginePatchSwitches.SunShadowBeyondFadeKey, MobileEnginePatchSwitches.SunShadowFacingAwayKey,
        MobileEnginePatchSwitches.LampOutOfRangeKey,
    };

    /// <summary>Launcher rows, live and named for a phone; lossless skips default on and none are owned by presets.</summary>
    [TestCase]
    public void RegisteredLiveNamedAndOmittedFromPresets()
    {
        foreach (string key in Keys)
        {
            RuntimeCVarDefinition row = RuntimeCVarSet.All.First(d => d.Name == key);
            string expectedDefault = key == MobileEnginePatchSwitches.FrontToBackReachKey ? "0"
                : DefaultOnSwitches.Contains(key) ? "true" : "false";
            AssertThat(row.DefaultValue).OverrideFailureMessage(key).IsEqual(expectedDefault);
            AssertThat(row.Description).OverrideFailureMessage(key).EndsWith("Takes effect live.");
            AssertThat(row.Capabilities.HasFlag(SettingCapabilities.MobileRenderer)).OverrideFailureMessage(key).IsTrue();
            foreach (SettingCapabilities profile in new[] { SettingMetadata.MobilePhone, SettingMetadata.DesktopForwardPlus })
            {
                foreach (string preset in GraphicsPresets.Order)
                {
                    AssertThat(GraphicsPresets.Values(preset, profile)!.ContainsKey(key))
                        .OverrideFailureMessage(key + " in " + preset).IsFalse();
                }
            }

            SettingMetadata.CapabilitiesOverride = SettingMetadata.MobilePhone;
            try
            {
                AssertThat(SettingMetadata.Label(key)).OverrideFailureMessage(key).IsNotNull();
            }
            finally { SettingMetadata.CapabilitiesOverride = null; }
        }
    }

    /// <summary>
    /// The mod-API rule for the two switches that change what a mod shader's own light() sees: docs/android.md's mod-API
    /// section says what a mod can no longer assume on a phone and names the settings that turn it back, and the settings'
    /// descriptions say it in place (players do not read repo docs).
    /// </summary>
    [TestCase]
    public void TheModApiDocSaysWhatAModLightFunctionLoses()
    {
        string facing = MobileEnginePatchSwitches.SunShadowFacingAwayKey, range = MobileEnginePatchSwitches.LampOutOfRangeKey;
        (bool[] defaults, _) = MobileEnginePatchSwitches.Wanted(new Dictionary<string, string>());
        AssertThat(defaults[MobileEnginePatchSwitches.Bools.ToList().FindIndex(b => b.Key == facing)]).IsTrue();
        AssertThat(defaults[MobileEnginePatchSwitches.Bools.ToList().FindIndex(b => b.Key == range)]).IsTrue();

        string facingRow = RuntimeCVarSet.All.First(d => d.Name == facing).Description;
        AssertThat(facingRow).Contains("light()");
        AssertThat(facingRow).Contains("97 degrees");
        AssertThat(facingRow).NotContains("android.md");
        string rangeRow = RuntimeCVarSet.All.First(d => d.Name == range).Description;
        AssertThat(rangeRow).Contains("light()");
        AssertThat(rangeRow).Contains("not called");
        AssertThat(rangeRow).NotContains("android.md");

        // The phone-only parts of the mod API live in docs/android.md: the shipped guide (Godot/docs) may not mention
        // Android (AndroidSeparationTests).
        if (RepoRoot() is not { } root)
        {
            return;
        }

        string text = System.IO.File.ReadAllText(System.IO.Path.Combine(root, "docs", "android.md"));
        int at = text.IndexOf("\n## A mod's own light() on a phone\n", System.StringComparison.Ordinal);
        AssertThat(at).OverrideFailureMessage("docs/android.md: no section on a mod's own light()").IsGreater(0);
        int end = text.IndexOf("\n## ", at + 1, System.StringComparison.Ordinal);
        string section = end < 0 ? text[at..] : text[at..end];
        foreach (string said in new[] { "97 degrees", "dot(NORMAL, LIGHT) < -0.125", "ATTENUATION", "is not called", facing, range })
        {
            AssertThat(section.Contains(said, System.StringComparison.Ordinal)).OverrideFailureMessage("docs/android.md: " + said).IsTrue();
        }

        // The section names the settings by the names a phone shows them under.
        SettingMetadata.CapabilitiesOverride = SettingMetadata.MobilePhone;
        try
        {
            foreach (string key in new[] { facing, range })
            {
                string name = SettingMetadata.Label(key)!;
                AssertThat(section.Contains("**" + name + "**", System.StringComparison.Ordinal)).OverrideFailureMessage("docs/android.md: " + name).IsTrue();
            }
        }
        finally { SettingMetadata.CapabilitiesOverride = null; }

        // acos(-0.125) is the angle the section states.
        AssertThat(System.Math.Round(System.Math.Acos(-0.125) * 180 / System.Math.PI)).IsEqual(97.0);
    }

    private static string? RepoRoot()
    {
        string? at = System.AppContext.BaseDirectory;
        for (int i = 0; i < 12 && at != null; i++)
        {
            if (System.IO.File.Exists(System.IO.Path.Combine(at, "docs", "android.md")))
            {
                return at;
            }

            at = System.IO.Path.GetDirectoryName(at);
        }

        return null;
    }

    /// <summary>The desktop's official engine has none of the settings: applying the keys must not create them.</summary>
    [TestCase, RequireGodotRuntime]
    public void LeavesAnUnpatchedEngineAlone()
    {
        var settings = MobileEnginePatchSwitches.Bools.Select(b => b.Setting)
            .Append(MobileEnginePatchSwitches.FrontToBackReachSetting).ToList();
        var known = settings.ToDictionary(s => s, s => Godot.ProjectSettings.HasSetting(s));

        var on = MobileEnginePatchSwitches.Bools.ToDictionary(b => b.Key, _ => "true");
        on[MobileEnginePatchSwitches.FrontToBackReachKey] = "32";
        MobileEnginePatchSwitches.Apply(on);
        foreach (string setting in settings)
        {
            AssertThat(Godot.ProjectSettings.HasSetting(setting)).OverrideFailureMessage(setting).IsEqual(known[setting]);
        }

        MobileEnginePatchSwitches.Apply(new Dictionary<string, string>());
    }
}
