using GdUnit4;
using Refii.Core;
using Refii.Launcher.Core;
using System.Collections.Generic;
using System.Linq;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>The native threads' waits (<see cref="Engine_GuestIdleWaits"/>) and the cloth land at FramePreDraw (Engine_ClothLand).</summary>
[TestSuite]
public sealed class GuestIdleWaitsTests
{
    private static Dictionary<string, string> Values(params (string Key, string Value)[] pairs) =>
        pairs.ToDictionary(pair => pair.Key, pair => pair.Value);

    /// <summary>Unset, or set to the defaults, sets no variable: the native defaults stand.</summary>
    [TestCase]
    public void DefaultsSetNothing()
    {
        AssertThat(Engine_GuestIdleWaits.Environment(Values()).Count).IsEqual(0);
        AssertThat(Engine_GuestIdleWaits.Environment(Values(
            (Engine_GuestIdleWaits.ShortSleepsKey, "false"), (Engine_GuestIdleWaits.TickWaitKey, "500"),
            (Engine_GuestIdleWaits.CompletionKey, "1"), (Engine_GuestIdleWaits.RexNetIdleKey, "16"),
            (Engine_GuestIdleWaits.WaitCheckKey, "1"), (Engine_GuestIdleWaits.YieldBackoffKey, "true"))).Count).IsEqual(0);
    }

    /// <summary>Each setting becomes the variable its native reader takes.</summary>
    [TestCase]
    public void EachSettingNamesItsVariable()
    {
        var variables = Engine_GuestIdleWaits.Environment(Values(
            (Engine_GuestIdleWaits.ShortSleepsKey, "true"), (Engine_GuestIdleWaits.TickWaitKey, "2000"),
            (Engine_GuestIdleWaits.CompletionKey, "\"4\""), (Engine_GuestIdleWaits.RexNetIdleKey, "250"),
            (Engine_GuestIdleWaits.WaitCheckKey, "20"), (Engine_GuestIdleWaits.YieldBackoffKey, "false")))
            .ToDictionary(pair => pair.Name, pair => pair.Value);
        AssertThat(variables["REFII_GUEST_SHORT_SLEEPS"]).IsEqual("1");
        AssertThat(variables["REFII_TICK_WAIT_SLEEP_US"]).IsEqual("2000");
        AssertThat(variables["REFII_COMPLETION_PERIOD_MS"]).IsEqual("4");
        AssertThat(variables["REFII_REXNET_IDLE_WAIT_MS"]).IsEqual("250");
        AssertThat(variables["REFII_GUEST_WAIT_CHECK_MS"]).IsEqual("20");
        AssertThat(variables["REFII_YIELD_BACKOFF"]).IsEqual("0");
    }

    /// <summary>Out of range is clamped into the range the native side takes; a bad number is the default.</summary>
    [TestCase]
    public void ValuesAreClampedToTheNativeRanges()
    {
        var high = Engine_GuestIdleWaits.Environment(Values(
            (Engine_GuestIdleWaits.TickWaitKey, "100000"), (Engine_GuestIdleWaits.CompletionKey, "50"),
            (Engine_GuestIdleWaits.RexNetIdleKey, "5000"), (Engine_GuestIdleWaits.WaitCheckKey, "1000")))
            .ToDictionary(pair => pair.Name, pair => pair.Value);
        AssertThat(high["REFII_TICK_WAIT_SLEEP_US"]).IsEqual("8000");
        AssertThat(high["REFII_COMPLETION_PERIOD_MS"]).IsEqual("8");
        AssertThat(high["REFII_REXNET_IDLE_WAIT_MS"]).IsEqual("1000");
        AssertThat(high["REFII_GUEST_WAIT_CHECK_MS"]).IsEqual("100");

        AssertThat(Engine_GuestIdleWaits.Environment(Values(
            (Engine_GuestIdleWaits.TickWaitKey, "10"), (Engine_GuestIdleWaits.CompletionKey, "0"),
            (Engine_GuestIdleWaits.RexNetIdleKey, "fast"), (Engine_GuestIdleWaits.WaitCheckKey, "0"))).Count).IsEqual(0);
        AssertThat(Engine_GuestIdleWaits.Environment(Values((Engine_GuestIdleWaits.WaitCheckKey, "-5"))).Count).IsEqual(0);
    }

    /// <summary>Every setting here is in the Android list with its default, named for a player, and waits for the next start.</summary>
    [TestCase]
    public void SettingsAreListedNamedAndWaitForTheNextStart()
    {
        var defaults = new Dictionary<string, string>
        {
            [Engine_GuestIdleWaits.ShortSleepsKey] = "false",
            [Engine_GuestIdleWaits.TickWaitKey] = Engine_GuestIdleWaits.TickWaitDefault.ToString(),
            [Engine_GuestIdleWaits.CompletionKey] = Engine_GuestIdleWaits.CompletionDefault.ToString(),
            [Engine_GuestIdleWaits.RexNetIdleKey] = Engine_GuestIdleWaits.RexNetIdleDefault.ToString(),
            [Engine_GuestIdleWaits.WaitCheckKey] = Engine_GuestIdleWaits.WaitCheckDefault.ToString(),
            [Engine_GuestIdleWaits.YieldBackoffKey] = "true",
            [Refii.Physics.Engine_ClothLand.Key] = "true",
        };
        foreach ((string key, string value) in defaults)
        {
            RuntimeCVarDefinition definition = RuntimeCVarSet.All.First(candidate => candidate.Name == key);
            AssertThat(definition.DefaultValue).OverrideFailureMessage(key).IsEqual(value);
            AssertThat(definition.Capabilities).OverrideFailureMessage(key).IsEqual(SettingCapabilities.None);
            AssertThat(SettingMetadata.HasExplicit(key)).OverrideFailureMessage(key).IsTrue();
            AssertThat(SettingMetadata.NeedsRestart(key)).OverrideFailureMessage(key).IsTrue();
        }
    }

    /// <summary>No preset sets any of them: each stays at today's behaviour unless chosen.</summary>
    [TestCase]
    public void NoPresetSetsThem()
    {
        foreach (SettingCapabilities profile in new[] { SettingMetadata.MobilePhone, SettingMetadata.DesktopForwardPlus })
        {
            foreach (string preset in GraphicsPresets.Order)
            {
                var values = GraphicsPresets.Values(preset, profile)!;
                foreach (string key in new[] { Engine_GuestIdleWaits.ShortSleepsKey, Engine_GuestIdleWaits.TickWaitKey,
                    Engine_GuestIdleWaits.CompletionKey, Engine_GuestIdleWaits.RexNetIdleKey, Engine_GuestIdleWaits.WaitCheckKey,
                    Refii.Physics.Engine_ClothLand.Key })
                    AssertThat(values.ContainsKey(key)).OverrideFailureMessage(preset + " " + key).IsFalse();
            }
        }
    }

    /// <summary>`android_cloth_land_predraw`: on by default unless refii.toml says false.</summary>
    [TestCase]
    public void TheClothLandMovesByDefaultAndFollowsConfig()
    {
        AssertThat(Refii.Physics.Engine_ClothLand.Configured(Values())).IsTrue();
        AssertThat(Refii.Physics.Engine_ClothLand.Configured(Values((Refii.Physics.Engine_ClothLand.Key, "false")))).IsFalse();
        AssertThat(Refii.Physics.Engine_ClothLand.Configured(Values((Refii.Physics.Engine_ClothLand.Key, "true")))).IsTrue();
    }

    /// <summary>`android_guest_wait_check_ms`: 1 (the old 1 ms polling) sets nothing; 2 is the least blocking value the native reader takes.</summary>
    [TestCase]
    public void TheWaitCheckBlocksOnlyFromTwo()
    {
        AssertThat(Engine_GuestIdleWaits.Environment(Values((Engine_GuestIdleWaits.WaitCheckKey, "1"))).Count).IsEqual(0);
        var two = Engine_GuestIdleWaits.Environment(Values((Engine_GuestIdleWaits.WaitCheckKey, "2")));
        AssertThat(two.Count).IsEqual(1);
        AssertThat(two[0].Name).IsEqual("REFII_GUEST_WAIT_CHECK_MS");
        AssertThat(two[0].Value).IsEqual("2");
    }
}
