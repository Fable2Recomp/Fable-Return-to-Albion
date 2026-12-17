using System;
using System.Collections.Generic;
using System.IO;
using GdUnit4;
using Godot;
using Refii.Core;
using Refii.Launcher.Core;
using Refii.Lighting;
using Refii.Models;
using Refii.Ui;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// Regression tests for Round 6 AO &amp; debug-view fixes, single-loop baked direct-light
/// shaders, zero-cost visual wins / upward preset scaling, and hitch / memory-hygiene bounds.
/// </summary>
[TestSuite]
public sealed class Round6AoAndPerfTests
{
    private static string ExtractFunction(string source, string signatureStart)
    {
        int start = source.IndexOf(signatureStart, StringComparison.Ordinal);
        AssertThat(start).IsGreaterEqual(0);
        int braceStart = source.IndexOf('{', start);
        AssertThat(braceStart).IsGreaterEqual(0);
        int depth = 0;
        for (int i = braceStart; i < source.Length; i++)
        {
            if (source[i] == '{')
            {
                depth++;
            }
            else if (source[i] == '}' && --depth == 0)
            {
                return source[start..(i + 1)];
            }
        }

        AssertThat(false).OverrideFailureMessage($"Unclosed block for {signatureStart}").IsTrue();
        return string.Empty;
    }

    private static int CountOccurrences(string text, string needle)
    {
        int count = 0;
        int pos = 0;
        while ((pos = text.IndexOf(needle, pos, StringComparison.Ordinal)) >= 0)
        {
            count++;
            pos += needle.Length;
        }

        return count;
    }

    [TestCase]
    public void LevelLightsReloadConfig_IncludesSsaoQualityAndVolumetricFogQuality()
    {
        AssertThat(Engine_LevelLights.ShouldReloadConfig("ssao_quality", out bool ssaoReloadBakes)).IsTrue();
        AssertThat(ssaoReloadBakes).IsFalse();

        AssertThat(Engine_LevelLights.ShouldReloadConfig("volumetric_fog_quality", out bool fogReloadBakes)).IsTrue();
        AssertThat(fogReloadBakes).IsFalse();
    }

    [TestCase]
    public void ComposeModernDirect_NeverFoldsAoDefaultsOnDesktopFullShaders()
    {
        string composed = Engine_ShaderVariant.ComposeModernDirect(
            "shader_type spatial;\n#include \"res://src/Engine/material/standard_material_body.gdshaderinc\"\n");
        AssertThat(composed.Contains("FABLE_MODERN_DIRECT", StringComparison.Ordinal)).IsTrue();
        AssertThat(composed.Contains(Engine_ShaderVariant.FoldAoDefaults, StringComparison.Ordinal)).IsFalse();
    }

    [TestCase]
    public void DebugViews_AreReversibleInSkyEnvironmentAndDebugServer()
    {
        string skyEnvSource = RepoSourceHelper.ReadGodotFile("src/Engine/level/environment/Engine_SkyEnvironmentNode.cs");
        string debugServerSource = RepoSourceHelper.ReadGodotFile("src/game/GameDebugServer.WorldAndCulling.cs");
        string specSource = RepoSourceHelper.ReadGodotFile("src/Engine/material/Engine_ShaderSpecialisation.cs");

        AssertThat(skyEnvSource).Contains("Engine_ShaderSpecialisation.ApplyDebugViewMode(mode);");
        AssertThat(skyEnvSource).NotContains("if (mode != 0 && Refii.Models.Engine_ShaderVariant.Lite)");
        AssertThat(debugServerSource).Contains("Engine_ShaderSpecialisation.ApplyDebugViewMode(_lightDebug);");
        AssertThat(specSource).Contains("public static void SetDebugViews(bool enabled)");

        bool prev = Engine_ShaderSpecialisation.DebugViewsEnabled;
        try
        {
            Engine_ShaderSpecialisation.SetDebugViewsForTests(false);
            AssertThat(Engine_ShaderSpecialisation.DebugViewsEnabled).IsFalse();
            Engine_ShaderSpecialisation.SetDebugViewsForTests(true);
            AssertThat(Engine_ShaderSpecialisation.DebugViewsEnabled).IsTrue();
            Engine_ShaderSpecialisation.SetDebugViewsForTests(false);
            AssertThat(Engine_ShaderSpecialisation.DebugViewsEnabled).IsFalse();
        }
        finally
        {
            Engine_ShaderSpecialisation.SetDebugViewsForTests(prev);
        }
    }

    [TestCase]
    public void BakedDirectLightEvaluators_UseSingleDxilSafeLoopAndSingleTapBilinearPcf()
    {
        string lighting = RepoSourceHelper.ReadGodotFile("src/Engine/material/fable_lighting.gdshaderinc");
        string water = RepoSourceHelper.ReadGodotFile("src/Engine/level/water/water.gdshader");

        string sampleBaked = ExtractFunction(lighting, "void fable_sample_baked_direct_lights(");
        AssertThat(sampleBaked).Contains("for (int i = 0; i < max_count; i++)");
        AssertThat(CountOccurrences(sampleBaked, "fable_eval_one_baked_light(")).IsEqual(1);

        string evalBaked = ExtractFunction(lighting, "void fable_eval_one_baked_light(");
        AssertThat(evalBaked).Contains("fable_sample_static_shadow_fast(");
        AssertThat(evalBaked).NotContains("fable_sample_static_shadow_tiered(");

        string waterBaked = ExtractFunction(water, "void water_add_baked_direct_lights(");
        AssertThat(waterBaked).Contains("for (int i = 0; i < max_count; i++)");
        AssertThat(CountOccurrences(waterBaked, "water_eval_one_baked_light(")).IsEqual(1);

        string waterEval = ExtractFunction(water, "void water_eval_one_baked_light(");
        AssertThat(waterEval).Contains("water_sample_static_shadow_fast(");
        AssertThat(waterEval).NotContains("water_sample_static_shadow(");
    }

    [TestCase]
    public void FarVolumetricLimit_Supports64LightsAcrossHostAndShader()
    {
        AssertThat(Engine_VolumetricLightShafts.MaxFarLights).IsEqual(64);
        AssertThat(Engine_LightShadowBudget.ParseVolumetricFarShaftLimit(
            new Dictionary<string, string> { ["volumetric_far_shaft_limit"] = "64" })).IsEqual(64);
        AssertThat(Engine_LightShadowBudget.ParseVolumetricFarShaftLimit(
            new Dictionary<string, string> { ["volumetric_far_shaft_limit"] = "96" })).IsEqual(64);

        string farGlsl = RepoSourceHelper.ReadGodotFile("src/Engine/Lighting/fable_postfx_volumetric_far.glsl");
        AssertThat(farGlsl).Contains("min(push.light_count, 64)");
    }

    [TestCase]
    public void DesktopPresets_Rev38_KeepPlacedShadowLimitsAndScaleUpVisualWinsMonotonically()
    {
        AssertThat(GraphicsPresets.Revision).IsEqual(42);

        var low = GraphicsPresets.Values(GraphicsPresets.Low, SettingMetadata.DesktopForwardPlus)!;
        var balanced = GraphicsPresets.Values(GraphicsPresets.Balanced, SettingMetadata.DesktopForwardPlus)!;
        var high = GraphicsPresets.Values(GraphicsPresets.High, SettingMetadata.DesktopForwardPlus)!;
        var ultra = GraphicsPresets.Values(GraphicsPresets.Ultra, SettingMetadata.DesktopForwardPlus)!;

        // placed_shadow_limit stays untouched per user instruction.
        AssertThat(low["placed_shadow_limit"]).IsEqual("1");
        AssertThat(balanced["placed_shadow_limit"]).IsEqual("2");
        AssertThat(high["placed_shadow_limit"]).IsEqual("3");
        AssertThat(ultra["placed_shadow_limit"]).IsEqual("4");

        // Zero/near-zero cost visual wins on Balanced with High/Ultra >= Balanced.
        AssertThat(low["ssao_quality"]).IsEqual("low");
        AssertThat(balanced["ssao_quality"]).IsEqual("balanced");
        AssertThat(high["ssao_quality"]).IsEqual("high");
        AssertThat(ultra["ssao_quality"]).IsEqual("ultra");

        AssertThat(balanced["glass_quality"]).IsEqual("balanced");
        AssertThat(high["glass_quality"]).IsEqual("high");
        AssertThat(ultra["glass_quality"]).IsEqual("ultra");

        AssertThat(int.Parse(low["sun_shadow_splits"])).IsEqual(2);
        AssertThat(int.Parse(balanced["sun_shadow_splits"])).IsEqual(4);
        AssertThat(int.Parse(high["sun_shadow_splits"])).IsEqual(4);
        AssertThat(int.Parse(ultra["sun_shadow_splits"])).IsEqual(4);

        AssertThat(int.Parse(low["sun_shadow_distance"])).IsEqual(80);
        AssertThat(int.Parse(balanced["sun_shadow_distance"])).IsEqual(120);
        AssertThat(int.Parse(high["sun_shadow_distance"])).IsEqual(200);
        AssertThat(int.Parse(ultra["sun_shadow_distance"])).IsEqual(280);

        AssertThat(int.Parse(low["volumetric_far_shaft_limit"])).IsEqual(48);
        AssertThat(int.Parse(balanced["volumetric_far_shaft_limit"])).IsEqual(48);
        AssertThat(int.Parse(high["volumetric_far_shaft_limit"])).IsEqual(48);
        AssertThat(int.Parse(ultra["volumetric_far_shaft_limit"])).IsEqual(64);
    }

    [TestCase]
    public void HitchAndMemoryHygieneFixes_EnforceOrbBudgetAndStaticShellRelease()
    {
        string glyphSource = RepoSourceHelper.ReadGodotFile("src/Engine/ui/Engine_UiKeyGlyphs.cs");
        string drainMethod = ExtractFunction(glyphSource, "private static void DrainPendingUpdates(");
        string orbLoop = drainMethod[drainMethod.IndexOf("while (_pendingOrbs.Count > 0)", StringComparison.Ordinal)..drainMethod.IndexOf("while (_pendingProxies.Count > 0)", StringComparison.Ordinal)];
        AssertThat(orbLoop).Contains("ShouldDeferSecondaryGlyphRedraw(");

        string syncSource = RepoSourceHelper.ReadGodotFile("src/Engine/core/Engine_ServerSyncs.cs");
        AssertThat(syncSource).Contains("if (currentBytes >= maxBytes && (drained > 0 || !loadCover))");

        string hygieneSource = RepoSourceHelper.ReadGodotFile("src/Engine/core/Engine_MemoryHygiene.cs");
        AssertThat(hygieneSource).NotContains("interior.mdl");
        AssertThat(hygieneSource).NotContains("IsUniqueEntityShellModel");
    }
}
