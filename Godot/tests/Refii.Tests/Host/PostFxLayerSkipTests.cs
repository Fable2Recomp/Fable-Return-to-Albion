using System;
using GdUnit4;
using Refii.Lighting;
using Refii.Titles.Fable2;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>Verifies PostFX sun-shaft folding/skip predicates and Fable 2 dev-menu level keys.</summary>
[TestSuite]
public sealed class PostFxLayerSkipTests
{
    [TestCase]
    public void ShouldRunRaysPassSkipsIdleModernFramesWithoutBloomOrShafts()
    {
        AssertBool(Engine_PostFxEffect.ShouldRunRaysPass(
            raysEnabled: true,
            ultraLowPost: false,
            classicPost: false,
            bloomOn: false,
            sunShafts: 0.0f)).IsFalse();

        AssertBool(Engine_PostFxEffect.ShouldRunRaysPass(
            raysEnabled: true,
            ultraLowPost: false,
            classicPost: false,
            bloomOn: true,
            sunShafts: 0.0f)).IsTrue();

        AssertBool(Engine_PostFxEffect.ShouldRunRaysPass(
            raysEnabled: true,
            ultraLowPost: false,
            classicPost: false,
            bloomOn: false,
            sunShafts: 0.5f)).IsTrue();

        AssertBool(Engine_PostFxEffect.ShouldRunRaysPass(
            raysEnabled: true,
            ultraLowPost: false,
            classicPost: true,
            bloomOn: false,
            sunShafts: 0.0f)).IsTrue();

        AssertBool(Engine_PostFxEffect.ShouldRunRaysPass(
            raysEnabled: false,
            ultraLowPost: false,
            classicPost: true,
            bloomOn: true,
            sunShafts: 1.0f)).IsFalse();
    }

    [TestCase]
    public void ShouldFoldSunShaftsIntoCompositeRequiresModernNonDofActiveShafts()
    {
        AssertBool(Engine_PostFxEffect.ShouldFoldSunShaftsIntoComposite(
            classicPost: false,
            dofReady: false,
            sunShafts: 1.0f)).IsTrue();

        AssertBool(Engine_PostFxEffect.ShouldFoldSunShaftsIntoComposite(
            classicPost: false,
            dofReady: true,
            sunShafts: 1.0f)).IsFalse();

        AssertBool(Engine_PostFxEffect.ShouldFoldSunShaftsIntoComposite(
            classicPost: true,
            dofReady: false,
            sunShafts: 1.0f)).IsFalse();

        AssertBool(Engine_PostFxEffect.ShouldFoldSunShaftsIntoComposite(
            classicPost: false,
            dofReady: false,
            sunShafts: 0.0f)).IsFalse();
    }

    [TestCase]
    public void Fable2DevMenuLevelsUseExactMountedPaths()
    {
        var levels = Fable2Title.DevMenuLevels;
        bool HasLevel(string key) => Array.Exists(levels, item => item.LevelKey == key);

        AssertBool(HasLevel("BWSMarket")).IsTrue();
        AssertBool(HasLevel("BWSCemetary")).IsTrue();
        AssertBool(HasLevel("FairfaxCastleGardens")).IsTrue();
        AssertBool(HasLevel("Caves\\BowerLake\\ThagsCave")).IsTrue();
        AssertBool(HasLevel("Ravenscar")).IsTrue();
        AssertBool(HasLevel("DunecrestNew")).IsTrue();

        AssertBool(HasLevel("BWSCemetery")).IsFalse();
        AssertBool(HasLevel("FairfaxGardens")).IsFalse();
        AssertBool(HasLevel("BWSCastle")).IsFalse();
        AssertBool(HasLevel("GuildCave")).IsFalse();
        AssertBool(HasLevel("Oakfield")).IsFalse();
        AssertBool(HasLevel("Rookridge")).IsFalse();
    }
}
