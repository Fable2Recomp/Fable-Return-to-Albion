using System.Collections.Generic;
using GdUnit4;
using Refii.Launcher.Core;
using Refii.Lighting;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>Checks which live lighting changes invalidate static shadows and ground AO.</summary>
[TestSuite]
public sealed class LightingPresetBakeTests
{
    /// <summary>Switching mobile presets updates live lights without restarting a pending ground bake.</summary>
    [TestCase]
    public void MobilePresetChangesKeepTheCurrentBake()
    {
        const SettingCapabilities mobile = SettingCapabilities.MobileRenderer |
            SettingCapabilities.Touch | SettingCapabilities.AndroidOs;
        var values = new Dictionary<string, string> { [GraphicsPresets.Key] = GraphicsPresets.Balanced };
        foreach (string preset in GraphicsPresets.Order)
        {
            var writes = GraphicsPresets.Writes(preset, values, mobile)!;
            bool refreshedLights = false;
            foreach (string key in writes.Keys)
            {
                refreshedLights |= Engine_LevelLights.ShouldReloadConfig(key, out bool reloadBakes);
                AssertThat(reloadBakes).OverrideFailureMessage($"{preset}: {key}").IsFalse();
            }
            AssertThat(refreshedLights).IsTrue();
            values[GraphicsPresets.Key] = preset;
        }
    }

    /// <summary>Fixture draw distance is a live setting. Fixture reach affects the baked shadow atlas.</summary>
    [TestCase]
    public void OnlyChangesToBakeInputsRecheckStaticLighting()
    {
        AssertThat(Engine_LevelLights.ShouldReloadConfig("placed_light_range", out bool reloadBakes)).IsTrue();
        AssertThat(reloadBakes).IsFalse();
        AssertThat(Engine_LevelLights.ShouldReloadConfig("max_fps", out reloadBakes)).IsFalse();
        AssertThat(reloadBakes).IsFalse();

        foreach (string key in new[]
        {
            "", "graphics_preset", "placed_light_reach_scale", "building_interior_reach_scale",
            "baked_ao_enabled", "terrain_ao_resolution", "STATIC_SHADOW_RESOLUTION", "android_baked_shadows",
        })
        {
            AssertThat(Engine_LevelLights.ShouldReloadConfig(key, out reloadBakes)).OverrideFailureMessage($"Expected a bake check for key '{key}'").IsTrue();
            AssertThat(reloadBakes).OverrideFailureMessage($"Expected a bake check for key '{key}'").IsTrue();
        }
    }
}
