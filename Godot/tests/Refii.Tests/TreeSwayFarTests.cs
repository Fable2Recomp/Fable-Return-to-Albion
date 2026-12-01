using System.Linq;
using GdUnit4;
using Refii.Launcher.Core;
using Refii.Level;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>Covers <c>prop_sway_far_metres</c> parsing, clamping, and shader global hook.</summary>
[TestSuite]
public sealed class TreeSwayFarTests
{
    [TestCase]
    public void ReachClampsZeroNegativeAndNonFiniteToOff()
    {
        AssertThat(Engine_TreeSwayFar.Reach(0f)).IsEqual(0f);
        AssertThat(Engine_TreeSwayFar.Reach(-10f)).IsEqual(0f);
        AssertThat(Engine_TreeSwayFar.Reach(float.NaN)).IsEqual(0f);
        AssertThat(Engine_TreeSwayFar.Reach(float.PositiveInfinity)).IsEqual(0f);
        AssertThat(Engine_TreeSwayFar.Reach(float.NegativeInfinity)).IsEqual(0f);
        AssertThat(Engine_TreeSwayFar.Reach(150f)).IsEqual(150f);
    }

    [TestCase]
    public void CVarIsRegisteredCrossPlatformOffByDefault()
    {
        RuntimeCVarDefinition? def = RuntimeCVarSet.All.FirstOrDefault(d => d.Name == Engine_TreeSwayFar.Key);
        AssertThat(def).IsNotNull();
        AssertThat(def!.DefaultValue).IsEqual("0");
        AssertThat(def.IsSupportedBy(SettingMetadata.DesktopForwardPlus)).IsTrue();
        AssertThat(def.IsSupportedBy(SettingMetadata.MobilePhone)).IsTrue();
    }

    [TestCase]
    public void ShaderAndApplyHookReadGlobalParameter()
    {
        string source = RepoSourceHelper.ReadGodotFile("src/Engine/material/Engine_TreeSwayFar.cs");
        AssertThat(source).Contains("RenderingServer.GlobalShaderParameterSet(Global, Reach(metres))");
        AssertThat(source).Contains("OnConfigChanged");
    }
}
