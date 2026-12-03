namespace Refii.Tests;

using System.Collections.Generic;
using GdUnit4;
using Refii.AndroidRuntime;
using static GdUnit4.Assertions;

[TestSuite]
public class AndroidTextureDefaultsTests
{
    [TestCase(0, "false")]
    [TestCase(7640612, "false")]
    [TestCase(8388608, "false")]
    [TestCase(8388609, "true")]
    [TestCase(12582912, "true")]
    public void DefaultUsesPhysicalMemory(int totalKiB, string expected)
    {
        AssertThat(AndroidPhoneLauncher.TextureUpscalingForMemory(totalKiB)).IsEqual(expected);
    }

    [TestCase("true")]
    [TestCase("false")]
    public void ExplicitChoiceSurvivesStartup(string choice)
    {
        const string key = "texture_upscaling_enabled";
        var values = new Dictionary<string, string>();
        AssertThat(AndroidPhoneLauncher.SeedTextureUpscaling(values)).IsTrue();
        AssertThat(values[key]).IsEqual(AndroidPhoneLauncher.TextureUpscalingDefault);
        values[key] = choice;
        AssertThat(AndroidPhoneLauncher.SeedTextureUpscaling(values)).IsFalse();
        AssertThat(values[key]).IsEqual(choice);
    }
}
