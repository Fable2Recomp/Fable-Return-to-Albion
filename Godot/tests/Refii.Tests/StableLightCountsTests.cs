using System;
using System.Collections.Generic;
using System.Text.Json;
using GdUnit4;
using Refii.Launcher.Core;
using Refii.Renderer.Mobile;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>`stable_light_counts`: the key, the presets and the debug lever.</summary>
[TestSuite]
public sealed class StableLightCountsTests
{
	/// <summary>Reads leave state alone and invalid values are rejected.</summary>
	[TestCase]
	public void TheDebugLeverValidates()
	{
		using var empty = JsonDocument.Parse("{}");
		(bool? enabled, bool? sentinel) = MobileStableLightCounts.ReadRequest(empty.RootElement);
		AssertThat(enabled is null && sentinel is null).IsTrue();

		using var on = JsonDocument.Parse("{\"stableLightCounts\":true,\"stableLightSentinel\":false}");
		(enabled, sentinel) = MobileStableLightCounts.ReadRequest(on.RootElement);
		AssertThat(enabled).IsEqual(true);
		AssertThat(sentinel).IsEqual(false);

		using var invalid = JsonDocument.Parse("{\"stableLightCounts\":1}");
		bool rejected = false;
		try { MobileStableLightCounts.ReadRequest(invalid.RootElement); } catch (ArgumentException) { rejected = true; }
		AssertThat(rejected).IsTrue();
	}

	/// <summary>On by default; not carried in presets.</summary>
	[TestCase]
	public void OnUnlessConfiguredOff()
	{
		bool before = MobileStableLightCounts.Enabled;
		try
		{
			MobileStableLightCounts.Configure(new Dictionary<string, string>());
			AssertThat(MobileStableLightCounts.Enabled).IsTrue();
			MobileStableLightCounts.Configure(new Dictionary<string, string> { [MobileStableLightCounts.Key] = "false" });
			AssertThat(MobileStableLightCounts.Enabled).IsFalse();
		}
		finally
		{
			MobileStableLightCounts.Enabled = before;
		}

		foreach (SettingCapabilities profile in new[] { SettingMetadata.MobilePhone, SettingMetadata.DesktopForwardPlus })
		{
			foreach (string preset in GraphicsPresets.Order)
			{
				AssertThat(GraphicsPresets.Values(preset, profile)!.ContainsKey(MobileStableLightCounts.Key)).IsFalse();
			}
		}
	}
}
