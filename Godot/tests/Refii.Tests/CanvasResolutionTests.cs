using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using GdUnit4;
using Refii.Game;
using Refii.Launcher.Core;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>Touch-layout canvas resolution decoupling (<see cref="GameCanvasResolution"/>).</summary>
[TestSuite]
public sealed class CanvasResolutionTests
{
    [TestCase]
    public void StretchIsTheUniformScreenToLayoutRatio()
    {
        float stretch = GameCanvasResolution.Stretch(new Vector2I(2280, 1080), new Vector2(1560f, 738.95f));
        AssertThat(MathF.Abs(stretch - 2280f / 1560f) < 0.002f).IsTrue();
        AssertThat(GameCanvasResolution.Stretch(new Vector2I(0, 1080), new Vector2(1560f, 739f))).IsEqual(1f);
        AssertThat(GameCanvasResolution.Stretch(new Vector2I(2280, 1080), Vector2.Zero)).IsEqual(1f);
    }

    [TestCase]
    public void AppliesOnlyWhenOnAndTheScreenIsLarger()
    {
        AssertThat(GameCanvasResolution.Applies(true, 1.46f)).IsTrue();
        AssertThat(GameCanvasResolution.Applies(false, 1.46f)).IsFalse();
        AssertThat(GameCanvasResolution.Applies(true, 1.02f)).IsFalse();
        AssertThat(GameCanvasResolution.Applies(true, 0.8f)).IsFalse();
    }

    [TestCase]
    public void WorldScaleKeepsTheWorldsPixels()
    {
        float stretch = 2280f / 1560f;
        float scale = GameCanvasResolution.WorldScale(0.4f, stretch, applies: true);
        AssertThat(MathF.Abs(1560f * scale - 912f) < 0.01f).IsTrue();
        AssertThat(GameCanvasResolution.WorldScale(0.8f, stretch, applies: true)).IsEqual(1f);
        AssertThat(GameCanvasResolution.WorldScale(0.4f, stretch, applies: false)).IsEqual(0.4f);
    }

    [TestCase]
    public void RenderedSizeFollowsTheRootsTarget()
    {
        AssertThat(GameCanvasResolution.RenderedSize(new Vector2I(2280, 1080), new Vector2(1560f, 738.9f), true))
            .IsEqual(new Vector2I(1560, 739));
        AssertThat(GameCanvasResolution.RenderedSize(new Vector2I(2280, 1080), new Vector2(1560f, 738.9f), false))
            .IsEqual(new Vector2I(2280, 1080));
    }

    [TestCase]
    public void RenderScalePolicyAppliesTheAdjustedScale()
    {
        var settings = GameWindowSettings.FromValues(
            new Dictionary<string, string> { ["render_scale_percent"] = "40" }, "refii.toml");
        var quality = settings.ResolveRoot3DQuality(new Vector2I(1280, 720), activeWorld: true, isMobileRenderer: true);
        AssertThat(MathF.Abs(quality.ScalingScale - 0.4f) < 1e-6f).IsTrue();
        float stretched = GameCanvasResolution.WorldScale(quality.ScalingScale, 1.5f, true);
        AssertThat(MathF.Abs(stretched - 0.6f) < 1e-6f).IsTrue();
        AssertThat(MathF.Abs(GameCanvasResolution.WorldScale(quality.ScalingScale, 1.5f, false) - 0.4f) < 1e-6f).IsTrue();
    }

    [TestCase]
    public void TheHostHooksIt()
    {
        string window = RepoSourceHelper.ReadGodotFile("src/game/GameWindow.cs");
        int apply = window.IndexOf("GameCanvasResolution.Apply(", StringComparison.Ordinal);
        int scale = window.IndexOf("ApplyRoot3DQuality(view, settings, physicalSize", StringComparison.Ordinal);
        AssertThat(apply > 0 && apply < scale).IsTrue();
        AssertThat(window).Contains("Engine_RefiiConfig.Bool(config, GameCanvasResolution.Key, false)");
        AssertThat(window).Contains("GameCanvasResolution.WorldScale(scaling3D, canvasStretch, canvasLayout)");
        AssertThat(window).Contains("Vector2I physicalSize = canvasLayout ? renderedSize : actualWindowSize;");
    }

    [TestCase]
    public void CanvasLayoutKeyIsRegisteredOff()
    {
        RuntimeCVarDefinition? row = RuntimeCVarSet.All.SingleOrDefault(d => d.Name == GameCanvasResolution.Key);
        AssertThat(row).IsNotNull();
        AssertThat(row!.DefaultValue).IsEqual("false");
        AssertThat(SettingMetadata.HasExplicit(GameCanvasResolution.Key)).IsTrue();
    }
}
