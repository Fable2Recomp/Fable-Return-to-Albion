using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using GdUnit4;
using Refii.Core;
using Refii.Launcher.Core;
using Refii.Lighting;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>The launcher's Baked lamp shadows option (<see cref="Engine_BakePolicy"/>): when Play bakes, and who is offered it.</summary>
[TestSuite]
public sealed class BakePolicyTests
{
    private static string FileText(string repoPath, [CallerFilePath] string source = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "../../..", repoPath))).Replace("\r\n", "\n");

    [AfterTest]
    public void BackToThisPlatform() => SettingMetadata.CapabilitiesOverride = null;

    /// <summary>WhilePlaying unless the configuration picks another bake; the earlier on/off switch's true and false keep their meaning.</summary>
    [TestCase]
    public void ChoiceIsOffByDefaultAndReadsTheOldSwitch()
    {
        static Engine_BakePolicy.Mode Read(string value) =>
            Engine_BakePolicy.Chosen(new Dictionary<string, string> { [Engine_BakePolicy.Key] = value });
        AssertThat(Engine_BakePolicy.Chosen(new Dictionary<string, string>())).IsEqual(Engine_BakePolicy.Mode.WhilePlaying);
        AssertThat(Read("true")).IsEqual(Engine_BakePolicy.Mode.BeforePlaying);
        AssertThat(Read("\"true\"")).IsEqual(Engine_BakePolicy.Mode.BeforePlaying);
        AssertThat(Read("1")).IsEqual(Engine_BakePolicy.Mode.BeforePlaying);
        AssertThat(Read("false")).IsEqual(Engine_BakePolicy.Mode.Off);
        AssertThat(Read("\"while_playing\"")).IsEqual(Engine_BakePolicy.Mode.WhilePlaying);
        AssertThat(Read("something else")).IsEqual(Engine_BakePolicy.Mode.Off);
    }

    /// <summary>Only Before playing runs the sweep at Play; While playing and Off go straight to the game.</summary>
    [TestCase]
    public void OnlyBeforePlayingSweepsAtPlay()
    {
        static bool Sweeps(string value) =>
            Engine_BakePolicy.BakesBeforePlaying(new Dictionary<string, string> { [Engine_BakePolicy.Key] = value });
        AssertThat(Sweeps(Engine_BakePolicy.BeforePlayingValue)).IsTrue();
        AssertThat(Sweeps(Engine_BakePolicy.WhilePlayingValue)).IsFalse();
        AssertThat(Sweeps(Engine_BakePolicy.OffValue)).IsFalse();
    }

    /// <summary>The launcher offers the three choices, each stored value reading back as its own mode, while_playing by default.</summary>
    [TestCase]
    public void LauncherOffersTheThreeChoices()
    {
        RuntimeCVarDefinition definition = RuntimeCVarSet.All.First(d => d.Name == Engine_BakePolicy.Key);
        AssertThat(definition.DefaultValue).IsEqual(Engine_BakePolicy.WhilePlayingValue);
        List<RuntimeCVarOption> options = RuntimeSettingsModel.ParseAllowedValues(definition.AllowedValues);
        AssertThat(options.Count).IsEqual(3);
        AssertThat(Engine_BakePolicy.Parse(options[0].Value)).IsEqual(Engine_BakePolicy.Mode.BeforePlaying);
        AssertThat(Engine_BakePolicy.Parse(options[1].Value)).IsEqual(Engine_BakePolicy.Mode.WhilePlaying);
        AssertThat(Engine_BakePolicy.Parse(options[2].Value)).IsEqual(Engine_BakePolicy.Mode.Off);
        AssertThat(options[0].Label).IsEqual("Before playing");
        AssertThat(options[1].Label).IsEqual("While playing");
        AssertThat(options[2].Label).IsEqual("Off");
    }

    /// <summary>Play bakes Fable 2 with the option on, once per launcher session.</summary>
    [TestCase]
    public void PlayBakesOnlyWhenItHasTo()
    {
        AssertThat(Engine_BakePolicy.ShouldBake(true, Engine_Title.Fable2, false)).IsTrue();
        AssertThat(Engine_BakePolicy.ShouldBake(false, Engine_Title.Fable2, false)).IsFalse();
        AssertThat(Engine_BakePolicy.ShouldBake(true, Engine_Title.Fable2, true)).IsFalse();
        AssertThat(Engine_BakePolicy.ShouldBake(true, Engine_Title.Fable3, false)).IsFalse();
    }

    /// <summary>Areas already baked read as a check; only real baking reports a count.</summary>
    [TestCase]
    public void ProgressLineSaysWhatIsHappening()
    {
        AssertThat(Engine_BakePolicy.Line(new Engine_LevelShadowPrebuild.Progress(0, 0, 0, 0, 0, "")))
            .IsEqual("Checking baked lamp shadows...");
        AssertThat(Engine_BakePolicy.Line(new Engine_LevelShadowPrebuild.Progress(40, 143, 0, 40, 0, "")))
            .IsEqual("Checking baked lamp shadows...");
        AssertThat(Engine_BakePolicy.Line(new Engine_LevelShadowPrebuild.Progress(41, 143, 1, 40, 0, "")))
            .StartsWith("Baking lamp shadows: 41 of 143 areas.");
    }

    /// <summary>An unconstrained bake leaves whole AO strips in one job, its own batch of lamps,
    /// and ground AO baked during play.</summary>
    [TestCase]
    public void DesktopBakeIsUnchanged()
    {
        if (Engine_BakePolicy.ConstrainedBake) return;
        AssertThat(Engine_BakePolicy.InGameBakesAo).IsTrue();
        AssertThat(Engine_BakePolicy.AoTraceColumns(4096, 130)).IsEqual(4096);
        AssertThat(Engine_BakePolicy.AoStripRows(4096, 128)).IsEqual(128);
        AssertThat(Engine_BakePolicy.ShadowBatchLights(12)).IsEqual(12L);
    }

    /// <summary>A constrained AO piece is whole 8-wide shader groups of about <see cref="Engine_BakePolicy.ConstrainedAoTraceTexels"/>
    /// texels, at least one group.</summary>
    [TestCase]
    public void ConstrainedPiecesAreWholeGroups()
    {
        static int Columns(int width, int rows) => Engine_BakePolicy.ConstrainedAoTraceColumns(width, rows);
        AssertThat(Columns(4096, 6)).IsEqual(680);
        AssertThat(Columns(4096, 6) % 8).IsEqual(0);
        AssertThat(Columns(4096, 3) * 3).IsLessEqual(Engine_BakePolicy.ConstrainedAoTraceTexels);
        AssertThat(Columns(256, 3)).IsEqual(256);
        AssertThat(Columns(4096, 10000)).IsEqual(8);
    }

    /// <summary>Bake policy is capability-based (zero IsAndroid), reuses scratch buffer in TraceAoInPieces,
    /// and lighting/AO callers no longer hijack KeepsOneBake.</summary>
    [TestCase]
    public void PolicyIsCapabilityDrivenAndDecoupledFromKeepsOneBake()
    {
        string policyText = FileText("Godot/src/Engine/Lighting/Engine_BakePolicy.cs");
        AssertThat(policyText.Contains("IsAndroid")).IsFalse();
        AssertThat(policyText.Contains(".Clone()")).IsFalse();
        AssertThat(FileText("Godot/src/Engine/Lighting/Engine_LevelLighting.cs").Contains("KeepsOneBake")).IsFalse();
        AssertThat(FileText("Godot/src/Engine/Lighting/Engine_LevelAmbientOcclusion.cs").Contains("KeepsOneBake")).IsFalse();
    }

    /// <summary>On a mobile renderer the row says what the chosen bake costs, a different line for each choice; other rows and
    /// Forward+ desktop get none.</summary>
    [TestCase]
    public void PhoneRowExplainsTheChoice()
    {
        SettingMetadata.CapabilitiesOverride = SettingMetadata.MobilePhone;
        string before = SettingMetadata.ValueNote(Engine_BakePolicy.Key, Engine_BakePolicy.BeforePlayingValue)!;
        string during = SettingMetadata.ValueNote(Engine_BakePolicy.Key, "\"while_playing\"")!;
        string off = SettingMetadata.ValueNote(Engine_BakePolicy.Key, Engine_BakePolicy.OffValue)!;
        AssertThat(before).Contains("hours");
        AssertThat(during).Contains("stutter");
        AssertThat(off).Contains("no space");
        AssertThat(SettingMetadata.ValueNote("msaa", "2")).IsNull();
        SettingMetadata.CapabilitiesOverride = SettingMetadata.DesktopForwardPlus;
        AssertThat(SettingMetadata.ValueNote(Engine_BakePolicy.Key, Engine_BakePolicy.WhilePlayingValue)).IsNull();
    }

    /// <summary>The launcher's list leaves the Lighting category to the desktop's dialog, so a row there never appears directly on a touch layout.</summary>
    [TestCase]
    public void NotFiledWhereThePhoneCannotSeeIt() =>
        AssertThat(RuntimeCVarSet.All.First(d => d.Name == Engine_BakePolicy.Key).Category)
            .IsNotEqual(RuntimeCVarsGodot.LightingCategory);

    /// <summary>Shown when MobileRenderer capability is active, essential on touch layouts, hidden on Forward+ desktop.</summary>
    [TestCase]
    public void OfferedOnlyOnAPhone()
    {
        RuntimeCVarDefinition bake = RuntimeCVarSet.All.First(d => d.Name == Engine_BakePolicy.Key);
        RuntimeCVarDefinition msaa = RuntimeCVarSet.All.First(d => d.Name == "msaa");
        SettingMetadata.CapabilitiesOverride = SettingMetadata.MobilePhone;
        AssertThat(RuntimeConfig.ShouldShowCVar(bake)).IsTrue();
        AssertThat(SettingMetadata.IsTouchEssential(Engine_BakePolicy.Key)).IsTrue();
        SettingMetadata.CapabilitiesOverride = SettingMetadata.DesktopForwardPlus;
        AssertThat(RuntimeConfig.ShouldShowCVar(bake)).IsFalse();
        AssertThat(RuntimeConfig.ShouldShowCVar(msaa)).IsTrue();
    }
}
