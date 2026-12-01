using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using GdUnit4;
using Refii.AndroidRuntime;
using Refii.Launcher.Core;
using Refii.Renderer.Mobile;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>`android_near_fog` (<see cref="MobileNearFog"/>): no near-fog cancel where no volumetric fog draws.</summary>
[TestSuite]
public sealed class AndroidNearFogTests
{
    private static string FileText(string repoPath, [CallerFilePath] string source = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "../../..", repoPath))).Replace("\r\n", "\n");

    /// <summary>The cancel is published only where Godot draws the volumetric fog it makes room for.</summary>
    [TestCase]
    public void TheCancelNeedsAVolumetricRenderer()
    {
        const float density = 0.0031f;
        AssertThat(MobileNearFog.Published(density, keepNearFog: true, rendererDrawsVolumetricFog: false)).IsEqual(0f);
        AssertThat(MobileNearFog.Published(density, keepNearFog: true, rendererDrawsVolumetricFog: true)).IsEqual(density);
        AssertThat(MobileNearFog.Published(density, keepNearFog: false, rendererDrawsVolumetricFog: false)).IsEqual(density);
    }

    /// <summary>Forward+ alone draws volumetric fog; Mobile (every phone) and Compatibility do not.</summary>
    [TestCase]
    public void OnlyForwardPlusDrawsIt()
    {
        AssertThat(MobileNearFog.DrawsVolumetricFog("forward_plus")).IsTrue();
        AssertThat(MobileNearFog.DrawsVolumetricFog("mobile")).IsFalse();
        AssertThat(MobileNearFog.DrawsVolumetricFog("gl_compatibility")).IsFalse();
    }

    /// <summary>Forward+ keeps the volumetric cancel; test host defaults to Forward+ while non-volumetric renderers zero it.</summary>
    [TestCase]
    public void SharedPathFollowsRendererCapabilityRatherThanPlatform()
    {
        AssertThat(MobileNearFog.Published(0.0031f)).IsEqual(0.0031f);
        AssertThat(MobileNearFog.Published(0f)).IsEqual(0f);
        AssertThat(FileText("Godot/src/Engine/renderer/mobile/MobileNearFog.cs").Contains("IsAndroid")).IsFalse();
    }

    /// <summary>The hook wraps the one publish, and the shaders still read that global.</summary>
    [TestCase]
    public void TheHookWrapsThePublish()
    {
        string lighting = FileText("Godot/src/Engine/Lighting/Engine_LevelLighting.cs");
        AssertThat(lighting).Contains(
            "LastVolumetricFogEnd.Set(FableVolumetricFogEndName, Refii.Renderer.Mobile.MobileNearFog.Published(volBaseDensity));");
        AssertThat(lighting.Split("(FableVolumetricFogEndName").Length - 1).IsEqual(1);
        AssertThat(FileText("Godot/src/Engine/level/environment/fable_atmosphere.gdshaderinc"))
            .Contains("global uniform float fable_volumetric_fog_end");
    }

    /// <summary>A phone Tuning row, on by default, with a player's name.</summary>
    [TestCase]
    public void TheKeyIsRegisteredOn()
    {
        RuntimeCVarDefinition? row = RuntimeCVarSet.All.SingleOrDefault(d => d.Name == MobileNearFog.Key);
        AssertThat(row).IsNotNull();
        AssertThat(row!.DefaultValue).IsEqual("true");
        AssertThat(SettingMetadata.HasExplicit(MobileNearFog.Key)).IsTrue();
    }
}
