using System;
using System.Linq;
using GdUnit4;
using Refii.Entities;
using Refii.Launcher.Core;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>Mobile targeting highlight (<see cref="Engine_MobileHighlight"/>): composite pass gating and depth-test quad routing.</summary>
[TestSuite]
public sealed class MobileHighlightTests
{
    /// <summary>Composites only with the setting on and the post chain not compositing it.</summary>
    [TestCase]
    public void CompositesOnlyWhenOnAndNeeded()
    {
        AssertThat(Engine_MobileHighlight.CompositesWhen(enabled: true, postChainComposites: false)).IsTrue();
        AssertThat(Engine_MobileHighlight.CompositesWhen(enabled: false, postChainComposites: false)).IsFalse();
        AssertThat(Engine_MobileHighlight.CompositesWhen(enabled: true, postChainComposites: true)).IsFalse();
    }

    /// <summary>The gate is the composite's own, which the highlight layer's activity reads.</summary>
    [TestCase]
    public void TheHookIsTheCompositeGate()
    {
        string mobile = RepoSourceHelper.ReadGodotFile("src/Engine/entities/Engine_MobileHighlight.cs");
        AssertThat(mobile).Contains("public static bool Composites => CompositesWhen(");
        string layer = RepoSourceHelper.ReadGodotFile("src/Engine/entities/Engine_EntityHighlightLayer.cs");
        AssertThat(layer).Contains("Engine_MobileHighlight.Composites");
    }

    /// <summary>Tuning row, on by default, with a player's name.</summary>
    [TestCase]
    public void TheKeyIsRegisteredOn()
    {
        RuntimeCVarDefinition? row = RuntimeCVarSet.All.SingleOrDefault(d => d.Name == Engine_MobileHighlight.Key);
        AssertThat(row).IsNotNull();
        AssertThat(row!.DefaultValue).IsEqual("true");
        AssertThat(SettingMetadata.HasExplicit(Engine_MobileHighlight.Key)).IsTrue();
    }

    /// <summary>A quad's distance stays inside the clip range: a camera inside its target puts it just past near.</summary>
    [TestCase]
    public void QuadDistanceStaysInsideTheClipRange()
    {
        AssertThat(Engine_MobileHighlight.QuadDistance(0f, 0.1f, 4000f) > 0.1f).IsTrue();
        AssertThat(Engine_MobileHighlight.QuadDistance(0f, 0.1f, 4000f) < 0.101f).IsTrue();
        AssertThat(Engine_MobileHighlight.QuadDistance(12.5f, 0.1f, 4000f)).IsEqual(12.5f);
        AssertThat(Engine_MobileHighlight.QuadDistance(9000f, 0.1f, 4000f) < 4000f).IsTrue();
    }

    /// <summary>
    /// n quads each blending the glow once (ONE / INVSRCALPHA) leave what the composite's single
    /// quad writes for n objects: rgb * (1 - (1 - a)^n) / a over the scene * (1 - a)^n.
    /// </summary>
    [TestCase]
    public void OneBlendPerObjectIsTheCompositesNBlends()
    {
        var random = new Random(7);
        for (int trial = 0; trial < 200; ++trial)
        {
            float g = (float)random.NextDouble();
            float a = trial == 0 ? 0f : (float)random.NextDouble();
            float scene = (float)random.NextDouble() * 4f;
            int n = 1 + random.Next(8);

            float sequential = scene;
            for (int k = 0; k < n; ++k)
            {
                sequential = g + sequential * (1f - a);
            }

            float keep = MathF.Pow(1f - a, n);
            float sum = a > 1e-4f ? (1f - keep) / a : n;
            float composite = g * sum + scene * keep;
            AssertThat(MathF.Abs(sequential - composite) < 1e-3f).IsTrue();
        }
    }

    /// <summary>The tested quad declares no depth or screen texture and keeps the depth test; the composite's discards stay.</summary>
    [TestCase]
    public void TheTestedShaderReadsNoDepth()
    {
        string shader = RepoSourceHelper.ReadGodotFile("src/Engine/entities/mobile_highlight_composite_tested.gdshader");
        AssertThat(shader).NotContains("hint_depth_texture");
        AssertThat(shader).NotContains("hint_screen_texture");
        AssertThat(shader).NotContains("depth_test_disabled");
        AssertThat(shader).Contains("blend_premul_alpha");
        AssertThat(shader).Contains("depth_draw_never");
        AssertThat(shader).Contains("PROJECTION_MATRIX * vec4(0.0, 0.0, -test, 1.0)");
        AssertThat(shader).Contains("textureLod(layer_tex, uv, 0.0).g > 0.5");
        string composite = RepoSourceHelper.ReadGodotFile("src/Engine/entities/mobile_highlight_composite.gdshader");
        AssertThat(composite).Contains("textureLod(layer_tex, uv, 0.0).g > 0.5");
        AssertThat(composite).Contains("tests[k] <= scene");
    }

    /// <summary>The highlight hides its depth-reading quad while the tested ones draw.</summary>
    [TestCase]
    public void TheHighlightSwitchesQuads()
    {
        string mobile = RepoSourceHelper.ReadGodotFile("src/Engine/entities/Engine_MobileHighlight.cs");
        AssertThat(mobile).Contains("DepthTestEnabled");
        AssertThat(mobile).Contains("_quad.Visible = count > 0 && !tested;");
        AssertThat(mobile).Contains("QuadDistance(_tests[k], camera.Near, camera.Far)");
    }

    /// <summary>A Tuning row, off by default, with a player's name.</summary>
    [TestCase]
    public void DepthTestKeyIsRegisteredOff()
    {
        RuntimeCVarDefinition? row = RuntimeCVarSet.All.SingleOrDefault(d => d.Name == Engine_MobileHighlight.DepthTestKey);
        AssertThat(row).IsNotNull();
        AssertThat(row!.DefaultValue).IsEqual("false");
        AssertThat(SettingMetadata.HasExplicit(Engine_MobileHighlight.DepthTestKey)).IsTrue();
    }
}
