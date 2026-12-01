using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using GdUnit4;
using Godot;
using Refii.AndroidRuntime;
using Refii.Launcher.Core;
using Refii.Level;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// `occlusion_culling = auto` (2026-11-16): the buildings' occluders are built as with true, but the
/// viewport culls only while one is near the camera. Off by default; auto in every preset since revision 24. The
/// occlusion buffer's settings beside it are in no preset.
/// </summary>
[TestSuite]
public sealed class AndroidOcclusionAutoTests
{
    private static string File(string resPath, [CallerFilePath] string source = "") =>
        System.IO.File.ReadAllText(Path.GetFullPath(Path.Combine(
            Path.GetDirectoryName(source)!, "../..", resPath["res://".Length..]))).Replace("\r\n", "\n");

    private static readonly string[] Keys =
    {
        Engine_BuildingOccluders.Key, Engine_BuildingOccluders.MetresKey, Engine_BuildingOccluders.RaysKey, Engine_BuildingOccluders.BuildQualityKey,
    };

    [TestCase]
    public void KeysDefaultToAutoModeAndAreNotOwnedByPresets()
    {
        RuntimeCVarDefinition mode = RuntimeCVarsGodot.Definitions.Single(d => d.Name == Engine_BuildingOccluders.Key);
        AssertThat(mode.Type).IsEqual(RuntimeCVarType.String);
        AssertThat(mode.DefaultValue).IsEqual("auto");
        AssertThat(mode.AllowedValues).IsEqual("false|Off,true|On,auto|Auto");
        AssertThat(RuntimeCVarsGodot.Definitions.Single(d => d.Name == Engine_BuildingOccluders.MetresKey).DefaultValue).IsEqual("50");
        AssertThat(RuntimeCVarsGodot.Definitions.Single(d => d.Name == Engine_BuildingOccluders.RaysKey).DefaultValue)
            .IsEqual(Engine_BuildingOccluders.DefaultRays.ToString());
        AssertThat(RuntimeCVarsGodot.Definitions.Single(d => d.Name == Engine_BuildingOccluders.BuildQualityKey).DefaultValue)
            .IsEqual(Engine_BuildingOccluders.DefaultBuildQuality.ToString());

        foreach (string key in Keys)
        {
            AssertThat(SettingMetadata.HasExplicit(key)).IsTrue();
            foreach (string preset in GraphicsPresets.Order)
            {
                AssertThat(GraphicsPresets.Values(preset, SettingMetadata.MobilePhone)!.ContainsKey(key)).OverrideFailureMessage(key + " in " + preset).IsFalse();
                AssertThat(GraphicsPresets.Values(preset, SettingMetadata.DesktopForwardPlus)!.ContainsKey(key)).OverrideFailureMessage(key + " in " + preset).IsFalse();
            }
        }
    }

    [TestCase]
    public void DesktopAndMobileShareUnifiedOcclusionCvar()
    {
        RuntimeCVarDefinition row = RuntimeCVarsGodot.Definitions.Single(d => d.Name == Engine_BuildingOccluders.Key);
        AssertThat(row.Type).IsEqual(RuntimeCVarType.String);
        AssertThat(row.AllowedValues).IsEqual("false|Off,true|On,auto|Auto");
        AssertThat(row.DefaultValue).IsEqual("auto");
        AssertThat(row.NeedsRestart).IsTrue();
        foreach (string key in Keys)
        {
            AssertThat(RuntimeConfig.ShouldShowCVar(RuntimeCVarSet.All.First(d => d.Name == key)))
                .OverrideFailureMessage(key).IsTrue();
        }

        var auto = new Dictionary<string, string> { [Engine_BuildingOccluders.Key] = "auto" };
        var on = new Dictionary<string, string> { [Engine_BuildingOccluders.Key] = "true" };
        var off = new Dictionary<string, string> { [Engine_BuildingOccluders.Key] = "false" };
        AssertThat(Engine_BuildingOccluders.ModeFor(auto)).IsEqual(Engine_BuildingOccluders.Mode.Auto);
        AssertThat(Engine_BuildingOccluders.ModeFor(on)).IsEqual(Engine_BuildingOccluders.Mode.On);
        AssertThat(Engine_BuildingOccluders.ModeFor(off)).IsEqual(Engine_BuildingOccluders.Mode.Off);
        AssertThat(Engine_BuildingOccluders.ModeFor(new Dictionary<string, string>())).IsEqual(Engine_BuildingOccluders.Mode.Auto);
    }

    [TestCase]
    public void ConfigFormattingQuotesUnifiedOcclusionValuesAndReadsLegacyBools()
    {
        RuntimeCVarDefinition row = RuntimeCVarsGodot.Definitions.Single(d => d.Name == Engine_BuildingOccluders.Key);
        AssertThat(RuntimeConfig.FormatTomlValue(row, "false")).IsEqual("\"false\"");
        AssertThat(RuntimeConfig.FormatTomlValue(row, "true")).IsEqual("\"true\"");
        AssertThat(RuntimeConfig.FormatTomlValue(row, "auto")).IsEqual("\"auto\"");
    }

    [TestCase]
    public void ModeReadsTrueFalseAndAuto()
    {
        AssertThat(Engine_BuildingOccluders.Parse("true")).IsEqual(Engine_BuildingOccluders.Mode.On);
        AssertThat(Engine_BuildingOccluders.Parse("1")).IsEqual(Engine_BuildingOccluders.Mode.On);
        AssertThat(Engine_BuildingOccluders.Parse("\"TRUE\"")).IsEqual(Engine_BuildingOccluders.Mode.On);
        AssertThat(Engine_BuildingOccluders.Parse("auto")).IsEqual(Engine_BuildingOccluders.Mode.Auto);
        AssertThat(Engine_BuildingOccluders.Parse(" Auto ")).IsEqual(Engine_BuildingOccluders.Mode.Auto);
        AssertThat(Engine_BuildingOccluders.Parse("false")).IsEqual(Engine_BuildingOccluders.Mode.Off);
        AssertThat(Engine_BuildingOccluders.Parse("0")).IsEqual(Engine_BuildingOccluders.Mode.Off);
        AssertThat(Engine_BuildingOccluders.Parse("")).IsEqual(Engine_BuildingOccluders.Mode.Off);
        AssertThat(Engine_BuildingOccluders.Parse(null)).IsEqual(Engine_BuildingOccluders.Mode.Off);
        AssertThat(Engine_BuildingOccluders.Parse("maybe")).IsEqual(Engine_BuildingOccluders.Mode.Off);
    }

    [TestCase]
    public void AutoSwitchesOnNearAndOffPastHalfAgainFurther()
    {
        // Off: on at the distance, not beyond it.
        AssertThat(Engine_BuildingOccluders.Decide(false, 50f, 50f)).IsTrue();
        AssertThat(Engine_BuildingOccluders.Decide(false, 60f, 50f)).IsFalse();
        AssertThat(Engine_BuildingOccluders.Decide(false, float.PositiveInfinity, 50f)).IsFalse();
        // On: stays on in the band, off past 1.5 times.
        AssertThat(Engine_BuildingOccluders.Decide(true, 60f, 50f)).IsTrue();
        AssertThat(Engine_BuildingOccluders.Decide(true, 75f, 50f)).IsTrue();
        AssertThat(Engine_BuildingOccluders.Decide(true, 76f, 50f)).IsFalse();
        AssertThat(Engine_BuildingOccluders.Decide(true, float.PositiveInfinity, 50f)).IsFalse();
    }

    [TestCase]
    public void DistanceIsToTheBoxsNearestPoint()
    {
        var box = new Aabb(new Vector3(0, 0, 0), new Vector3(10, 10, 10));
        AssertThat(Engine_BuildingOccluders.Distance(box, new Vector3(5, 5, 5))).IsEqual(0f);
        AssertThat(Mathf.Abs(Engine_BuildingOccluders.Distance(box, new Vector3(13, 5, 5)) - 3f) < 1e-4f).IsTrue();
        AssertThat(Mathf.Abs(Engine_BuildingOccluders.Distance(box, new Vector3(13, 14, 5)) - 5f) < 1e-4f).IsTrue();
    }

    [TestCase]
    public void BufferSettingsDefaultToGodotsAndClamp()
    {
        var none = new Dictionary<string, string>();
        AssertThat(Engine_BuildingOccluders.Metres(none)).IsEqual(Engine_BuildingOccluders.DefaultMetres);
        AssertThat(Engine_BuildingOccluders.Rays(none)).IsEqual(512);
        AssertThat(Engine_BuildingOccluders.BuildQuality(none)).IsEqual(2);

        var set = new Dictionary<string, string>
        {
            [Engine_BuildingOccluders.MetresKey] = "1000",
            [Engine_BuildingOccluders.RaysKey] = "8",
            [Engine_BuildingOccluders.BuildQualityKey] = "7",
        };
        AssertThat(Engine_BuildingOccluders.Metres(set)).IsEqual(500f);
        AssertThat(Engine_BuildingOccluders.Rays(set)).IsEqual(32);
        AssertThat(Engine_BuildingOccluders.BuildQuality(set)).IsEqual(2);

        set[Engine_BuildingOccluders.MetresKey] = "30";
        set[Engine_BuildingOccluders.RaysKey] = "256";
        set[Engine_BuildingOccluders.BuildQualityKey] = "0";
        AssertThat(Engine_BuildingOccluders.Metres(set)).IsEqual(30f);
        AssertThat(Engine_BuildingOccluders.Rays(set)).IsEqual(256);
        AssertThat(Engine_BuildingOccluders.BuildQuality(set)).IsEqual(0);
    }

    [TestCase]
    public void SharedHooksAreInPlace()
    {
        string occluders = File("res://src/Engine/level/props/Engine_BuildingOccluders.cs");
        AssertThat(occluders).Contains("Enabled => _enabled ??= Builds;");
        AssertThat(occluders).Contains("Tick();");
        AssertThat(occluders).Contains("Track(instance, mesh, placements);");
        AssertThat(occluders).Contains("if (!Auto && instance.GetViewport() is { UseOcclusionCulling: false } viewport)");
        AssertThat(occluders).Contains("PlacedBoxes.Clear();");
        AssertThat(occluders.Contains("IsAndroid")).IsFalse();
        AssertThat(File("res://src/Engine/level/props/Engine_PropStreamer.cs")).Contains("Engine_BuildingOccluders.HasPending");
        AssertThat(File("res://src/game/GameWorld.cs")).Contains("Engine_BuildingOccluders.TickAuto();");
        AssertThat(File("res://src/launcher/settings/RuntimeCVars.Performance.cs")).Contains("Engine_BuildingOccluders.Key");
    }

    [TestCase]
    public void ClearResetsActiveStateSoRegionsDoNotStickOn()
    {
        Engine_BuildingOccluders.SetActiveForTests(true);
        AssertThat(Engine_BuildingOccluders.IsActiveForTests).IsTrue();
        Engine_BuildingOccluders.Clear();
        AssertThat(Engine_BuildingOccluders.IsActiveForTests).IsFalse();
    }
}
