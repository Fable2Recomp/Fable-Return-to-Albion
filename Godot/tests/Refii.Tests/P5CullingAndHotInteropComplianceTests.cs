using System;
using System.IO;
using GdUnit4;
using Refii.Animations;
using Refii.Core;
using Refii.Level;
using Refii.Titles.Fable2;
using Refii.Titles.Fable3;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// Stage P5.4 <c>refii-culling</c>, Freeze View, split-screen View 1, hot interop, and C# F2/F3
/// DRY conformance tests.
/// </summary>
[TestSuite]
public sealed class P5CullingAndHotInteropComplianceTests
{
    [TestCase]
    public void RuntimeCSharpFiles_ContainZeroPerFrameGetFrustumCalls()
    {
        foreach (string relPath in new[]
        {
            "src/Engine/level/environment/Engine_ClassicWeather.cs",
            "src/Engine/material/Engine_ClassicLights.cs",
            "src/Engine/material/Engine_ClassicPlacedLights.cs",
            "src/Engine/core/Engine_Views.cs",
        })
        {
            string src = RepoSourceHelper.ReadGodotPartials(
                Path.GetDirectoryName(relPath)!.Replace('\\', '/'),
                Path.GetFileNameWithoutExtension(relPath));
            AssertThat(src.Contains(".GetFrustum(", StringComparison.Ordinal))
                .OverrideFailureMessage($"{relPath} still calls .GetFrustum()").IsFalse();
        }
    }

    [TestCase]
    public void FreezeFreeCamGuards_AndPrimaryCameraRouting_AreEnforced()
    {
        AssertThat(RepoSourceHelper.ReadGodotPartials("src/Engine/Lighting", "Engine_LightShadowBudget")
            .Contains("Engine_CullingAudit.FreezeFreeCamActive", StringComparison.Ordinal)).IsTrue();
        AssertThat(RepoSourceHelper.ReadGodotFile("src/Engine/fx/Engine_FxMeshTwins.cs")
            .Contains("Engine_CullingAudit.FreezeFreeCamActive", StringComparison.Ordinal)).IsTrue();
        AssertThat(RepoSourceHelper.ReadGodotFile("src/game/GameFx.cs")
            .Contains("Engine_CullingAudit.FreezeFreeCamActive", StringComparison.Ordinal)).IsTrue();

        foreach (string relPath in new[]
        {
            "src/Engine/entities/Engine_CharacterLevers.cs",
            "src/Engine/level/props/Engine_PropFarShading.cs",
            "src/Engine/level/props/Engine_PropStreamer.cs",
            "src/Engine/level/props/Engine_TreeCards.cs",
            "src/Engine/level/environment/celestial/Engine_CelestialElements.cs",
            "src/Titles/Fable3/Fable3WorldIcons.cs",
            "src/Engine/level/environment/dynamic/Engine_DynamicThunder.cs",
        })
        {
            string src = RepoSourceHelper.ReadGodotPartials(
                Path.GetDirectoryName(relPath)!.Replace('\\', '/'),
                Path.GetFileNameWithoutExtension(relPath));
            AssertThat(src.Contains("Engine_Views.Primary(", StringComparison.Ordinal))
                .OverrideFailureMessage($"{relPath} missing Engine_Views.Primary(...)").IsTrue();
        }
    }

    [TestCase]
    public void HotInteropGuards_WaterFarDistance_AndTitleRigInputGameDryContracts_Work()
    {
        string dynamicSkySrc = RepoSourceHelper.ReadGodotFile("src/Engine/level/environment/dynamic/Engine_DynamicSky.cs");
        AssertThat(dynamicSkySrc.Contains("_cachedMotionMultiplier", StringComparison.Ordinal)).IsTrue();
        AssertThat(dynamicSkySrc.Contains("_lastAuroraWritten", StringComparison.Ordinal)).IsTrue();

        string clothSrc = RepoSourceHelper.ReadGodotFile("src/Engine/physics/cloth/Engine_ClothBody.cs");
        AssertThat(clothSrc.Contains("if (Visible != wantVisible)", StringComparison.Ordinal)).IsTrue();

        // Pure helper: scaled/clamped water Hi-Z far distance replaces hardcoded 400f
        float dist = Engine_WaterReflection.ResolveWaterHiZFarDistance();
        AssertThat(dist >= 80.0f && dist <= 1200.0f).IsTrue();

        // Engine_TitleRig DRY: base supplies 14 shared roles, Fable2Rig adds FaceRoot/Feet, None returns null
        AssertThat(Engine_TitleRig.None.RoleName(Engine_TitleRig.RigRole.Hip)).IsNull();
        AssertThat(Engine_TitleRig.None.RoleName(Engine_TitleRig.RigRole.FaceRoot)).IsNull();

        var f2 = new Fable2Rig();
        var f3 = new Fable3Rig();
        AssertThat(f2.RoleName(Engine_TitleRig.RigRole.Hip)).IsEqual("Shadow_Hip");
        AssertThat(f3.RoleName(Engine_TitleRig.RigRole.Hip)).IsEqual("Shadow_Hip");
        AssertThat(f2.RoleName(Engine_TitleRig.RigRole.FaceRoot)).IsEqual("Shadow_FaceRoot");
        AssertThat(f3.RoleName(Engine_TitleRig.RigRole.FaceRoot)).IsNull();

        // Engine_TitleGame owns title facts (Zero Engine_Title.Fable2/3 checks in GameSession/GameWorld)
        AssertThat(Engine_TitleGame.For(Engine_Title.Fable2).HasWeaponAugmentHook).IsTrue();
        AssertThat(Engine_TitleGame.For(Engine_Title.Fable3).HasWeaponAugmentHook).IsFalse();
        AssertThat(Engine_TitleGame.For(Engine_Title.Fable2).TraceModellessRemainder).IsFalse();
        AssertThat(Engine_TitleGame.For(Engine_Title.Fable3).TraceModellessRemainder).IsTrue();
        AssertThat(Engine_TitleGame.For(Engine_Title.Fable2).MorphComponentId).IsEqual((byte)17);
        AssertThat(Engine_TitleGame.For(Engine_Title.Fable3).MorphComponentId).IsEqual((byte)20);
    }
}
