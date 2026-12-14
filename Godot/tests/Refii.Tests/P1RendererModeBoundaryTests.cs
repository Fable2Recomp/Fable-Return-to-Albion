namespace Refii.Tests;

using System;
using System.Collections.Generic;
using System.Linq;
using GdUnit4;
using Refii.Core;
using Refii.Game;
using Refii.Launcher.Core;
using Refii.Level;
using Refii.Lighting;
using Refii.Models;
using Refii.Textures;
using static GdUnit4.Assertions;

/// <summary>
/// Headless unit tests for P1.0 launch-locked Modern vs Classic renderer boundary,
/// removal of <c>materials_modernized</c>, Classic disabling of <c>Engine_DynamicSky</c>,
/// and cross-pipeline shader warmup isolation.
/// </summary>
[TestSuite]
public sealed class P1RendererModeBoundaryTests
{
    [AfterTest]
    public void RestoreState()
    {
        Engine_RendererMode.ResetForTest();
        Engine_Title.Active = Engine_Title.Fable2;
        Environment.SetEnvironmentVariable("REFII_LIGHTING_MODEL", null);
        Environment.SetEnvironmentVariable("REFII_DYNAMIC_SKY_AND_WEATHER", null);
        Engine_Switches.Invalidate();
    }

    [TestCase]
    public void LaunchLatch_LocksModernAndClassicAndRejectsRuntimeChanges()
    {
        Engine_RendererMode.ForceLatchForTest(modernModel: true, classicActive: false);
        AssertThat(Engine_RendererMode.IsLatched).IsTrue();
        AssertThat(Engine_RendererMode.ModernModel).IsTrue();
        AssertThat(Engine_RendererMode.ClassicActive).IsFalse();
        AssertThat(Engine_ClassicMaterial.Active).IsFalse();
        AssertThat(Engine_TexSettings.Modernized).IsTrue();

        // Changing env/CVar after launch latch cannot mutate the active pipeline in session.
        Environment.SetEnvironmentVariable("REFII_LIGHTING_MODEL", "classic");
        Engine_Switches.Invalidate();
        AssertThat(Engine_RendererMode.ModernModel).IsTrue();
        AssertThat(Engine_RendererMode.ClassicActive).IsFalse();

        // Missing-shader three-state case: classic requested, compiled shaders absent.
        Engine_RendererMode.ForceLatchForTest(modernModel: false, classicActive: false);
        AssertThat(Engine_RendererMode.ModernModel).IsFalse();
        AssertThat(Engine_RendererMode.ClassicActive).IsFalse();
        AssertThat(Engine_ClassicMaterial.Active).IsFalse();
        AssertThat(Engine_TexSettings.Modernized).IsFalse();

        // Reset restores unlatched test-host evaluation.
        Engine_RendererMode.ResetForTest();
        AssertThat(Engine_RendererMode.IsLatched).IsFalse();
    }

    [TestCase]
    public void LightingModelIsNextLaunch_AndMaterialsModernizedRemoved()
    {
        AssertThat(RuntimeCVarSet.TryGet("lighting_model", out RuntimeCVarDefinition? lightingDef)).IsTrue();
        AssertThat(lightingDef).IsNotNull();
        AssertThat(lightingDef!.ApplyTiming).IsEqual(SettingApplyTiming.NextLaunch);
        AssertThat(SettingMetadata.ApplyTimingOf("lighting_model")).IsEqual(SettingApplyTiming.NextLaunch);
        AssertThat(SettingMetadata.NeedsRestart("lighting_model")).IsTrue();

        AssertThat(RuntimeCVarSet.TryGet("materials_modernized", out _)).IsFalse();
        AssertThat(RuntimeCVarSet.All.Any(d => string.Equals(d.Name, "materials_modernized", StringComparison.Ordinal))).IsFalse();
    }

    [TestCase]
    public void DynamicSky_PermanentlyDisabledInClassicMode()
    {
        Environment.SetEnvironmentVariable("REFII_DYNAMIC_SKY_AND_WEATHER", "1");
        Engine_Switches.Invalidate();

        Engine_RendererMode.ForceLatchForTest(modernModel: true, classicActive: false);
        AssertThat(Engine_DynamicSky.Enabled).IsTrue();

        Engine_RendererMode.ForceLatchForTest(modernModel: false, classicActive: true);
        AssertThat(Engine_DynamicSky.Enabled).IsFalse();
    }

    [TestCase]
    public void ShaderWarmup_IsolatesClassicAndModernPipelines()
    {
        const string classicCaster = "res://src/Engine/material/classic_caster_depth.gdshader";
        const string depthMarker = "res://src/Engine/Lighting/depth_prepass_marker.gdshader";
        const string modernStandard = "res://src/Engine/material/standard_material.gdshader";
        const string dynamicSkyShader = "res://src/Engine/level/environment/dynamic/sky.gdshader";

        AssertThat(Engine_ShaderWarmup.ShouldWarmShader(classicCaster, dynamicWeatherEnabled: true, classicActive: false)).IsFalse();
        AssertThat(Engine_ShaderWarmup.ShouldWarmShader(classicCaster, dynamicWeatherEnabled: false, classicActive: true)).IsTrue();
        AssertThat(Engine_ShaderWarmup.ShouldWarmShader(depthMarker, dynamicWeatherEnabled: false, classicActive: false)).IsFalse();
        AssertThat(Engine_ShaderWarmup.ShouldWarmShader(depthMarker, dynamicWeatherEnabled: false, classicActive: true)).IsTrue();

        AssertThat(Engine_ShaderWarmup.ShouldWarmShader(modernStandard, dynamicWeatherEnabled: true, classicActive: false)).IsTrue();
        AssertThat(Engine_ShaderWarmup.ShouldWarmShader(modernStandard, dynamicWeatherEnabled: true, classicActive: true)).IsFalse();

        AssertThat(Engine_ShaderWarmup.ShouldWarmShader(dynamicSkyShader, dynamicWeatherEnabled: false, classicActive: false)).IsFalse();
        AssertThat(Engine_ShaderWarmup.ShouldWarmShader(dynamicSkyShader, dynamicWeatherEnabled: true, classicActive: false)).IsTrue();
        AssertThat(Engine_ShaderWarmup.ShouldWarmShader(dynamicSkyShader, dynamicWeatherEnabled: false, classicActive: true)).IsFalse();
    }

    [TestCase]
    public void Fable3ClassicRequest_FallsBackToModernFable_AndKeepsDepthPrepass()
    {
        AssertThat(Engine_Title.Fable2.SupportsClassicShaders).IsTrue();
        AssertThat(Engine_Title.Fable3.SupportsClassicShaders).IsFalse();

        Engine_RendererMode.ComputeFor(
            Engine_Title.Fable3,
            requestedClassic: true,
            classicShadersAvailable: true,
            out bool f3Modern,
            out bool f3Classic,
            out bool f3Fallback);
        AssertThat(f3Modern).IsTrue();
        AssertThat(f3Classic).IsFalse();
        AssertThat(f3Fallback).IsTrue();

        Engine_RendererMode.ComputeFor(
            Engine_Title.Fable2,
            requestedClassic: true,
            classicShadersAvailable: true,
            out bool f2Modern,
            out bool f2Classic,
            out bool f2Fallback);
        AssertThat(f2Modern).IsFalse();
        AssertThat(f2Classic).IsTrue();
        AssertThat(f2Fallback).IsFalse();

        Engine_Title.Active = Engine_Title.Fable3;
        Environment.SetEnvironmentVariable("REFII_LIGHTING_MODEL", "classic");
        Engine_Switches.Invalidate();
        AssertThat(Engine_RendererMode.ModernModel).IsTrue();
        AssertThat(Engine_RendererMode.ClassicActive).IsFalse();
        AssertThat(Engine_RendererMode.ClassicFallbackToModernFable).IsTrue();
        AssertThat(Engine_PostFxParams.FilmicCurve).IsFalse();
        AssertThat(Engine_PostFxParams.FableStyleTonemap).IsTrue();

        var classicConfig = new Dictionary<string, string> { ["lighting_model"] = "classic" };
        string f3RendererCfg = GameChildProcess.BuildRendererSettingsContent(classicConfig, title: Engine_Title.Fable3);
        string f2RendererCfg = GameChildProcess.BuildRendererSettingsContent(classicConfig, title: Engine_Title.Fable2);
        AssertThat(f3RendererCfg.Contains("driver/depth_prepass/enable=false", StringComparison.Ordinal)).IsFalse();
        AssertThat(f2RendererCfg.Contains("driver/depth_prepass/enable=false", StringComparison.Ordinal)).IsTrue();
    }
}
