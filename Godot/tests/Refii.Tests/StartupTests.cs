namespace Refii.Tests;

using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Game;
using Refii.Host;
using Refii.Launcher.Core;

[TestSuite]
public class StartupTests
{
    private const string Microsoft = "microsoft_logo.bik", Lionhead = "lionhead_logo.bik";

    /// <summary>
    /// Both titles' window shows opaque black where nothing is drawn (the splash-to-loading hand-over, a loading
    /// screen's cover-0 frames): GameWindow sets it for the game's life, so Fable 2's front end and Fable 3's
    /// hand-over stand on the same ground, and the startup screen no longer sets or restores a colour of its own.
    /// </summary>
    [TestCase]
    public void TheWindowsGroundIsOpaqueBlackForBothTitles()
    {
        AssertThat(GameWindow.Ground).IsEqual(new Godot.Color(0f, 0f, 0f, 1f));
        string startup = RepoSourceHelper.ReadGodotFile("src/game/GameStartup.cs");
        AssertThat(startup.Contains("SetDefaultClearColor")).IsFalse();
        string window = RepoSourceHelper.ReadGodotFile("src/game/GameWindow.cs");
        AssertThat(window).Contains("RenderingServer.SetDefaultClearColor(Ground);");
    }

    /// <summary>Skip intro videos is off unless turned on, and is now offered cross-platform on both desktop and touch layouts.</summary>
    [TestCase]
    public void TestSkipIntroVideosIsAnOffByDefaultCrossPlatformOption()
    {
        AssertThat(GameStartup.SkipsVideos(new System.Collections.Generic.Dictionary<string, string>())).IsFalse();
        AssertThat(GameStartup.SkipsVideos(new System.Collections.Generic.Dictionary<string, string> { [GameStartup.SkipVideosKey] = "true" })).IsTrue();
        var def = System.Linq.Enumerable.First(RuntimeCVarSet.All, d => d.Name == GameStartup.SkipVideosKey);
        AssertThat(def.Capabilities).IsEqual(SettingCapabilities.None);
        SettingMetadata.CapabilitiesOverride = SettingMetadata.MobilePhone;
        try
        {
            AssertThat(RuntimeConfig.ShouldShowCVar(def)).IsTrue();
            AssertThat(RuntimeSettingsModel.IsAdvanced(def)).IsFalse();
            SettingMetadata.CapabilitiesOverride = SettingMetadata.DesktopForwardPlus;
            AssertThat(RuntimeConfig.ShouldShowCVar(def)).IsTrue();
            AssertThat(RuntimeSettingsModel.IsAdvanced(def)).IsFalse();
        }
        finally { SettingMetadata.CapabilitiesOverride = null; }
    }

    [TestCase]
    public void TestAFirstStartLearnsTheGuestsOrder()
    {
        AssertThat(GameStartup.Merge(new string[0], new[] { Microsoft, Lionhead })).ContainsExactly(Microsoft, Lionhead);
    }

    [TestCase]
    public void TestAVideoPlayedAheadAndMissedStaysLearned()
    {
        // The guest's request for the first was retired before the player saw it.
        AssertThat(GameStartup.Merge(new[] { Microsoft, Lionhead }, new[] { Lionhead })).ContainsExactly(Microsoft, Lionhead);
        AssertThat(GameStartup.Merge(new[] { Microsoft, Lionhead }, new string[0])).ContainsExactly(Microsoft, Lionhead);
    }

    [TestCase]
    public void TestANewVideoTakesItsPlaceInTheGuestsOrder()
    {
        AssertThat(GameStartup.Merge(new[] { Lionhead }, new[] { Microsoft, Lionhead })).ContainsExactly(Microsoft, Lionhead);
        AssertThat(GameStartup.Merge(new[] { Microsoft, Lionhead }, new[] { "middlewarelogos.bik", Microsoft }))
            .ContainsExactly("middlewarelogos.bik", Microsoft, Lionhead);
    }

    [TestCase]
    public void TestStartupMovieRetirementRespectsDwellGenerationAndHostShown()
    {
        var ahead = new System.Collections.Generic.HashSet<uint> { 4096u };
        bool haveRequest = false, attempted = false;
        uint generation = 0;
        double requestedAt = 0;

        AssertThat(GameSession.ShouldRetireStartupMovie(false, ahead, false, HostBridge.MoviePlayback.Wanted,
            4096u, true, 1u, 10.0, ref haveRequest, ref generation, ref requestedAt, ref attempted)).IsFalse();
        AssertThat(GameSession.ShouldRetireStartupMovie(false, ahead, false, HostBridge.MoviePlayback.Wanted,
            4096u, true, 1u, 10.5, ref haveRequest, ref generation, ref requestedAt, ref attempted)).IsTrue();
        AssertThat(GameSession.ShouldRetireStartupMovie(false, ahead, false, HostBridge.MoviePlayback.Wanted,
            4096u, true, 1u, 12.0, ref haveRequest, ref generation, ref requestedAt, ref attempted)).IsFalse();
        AssertThat(GameSession.ShouldRetireStartupMovie(true, null, true, HostBridge.MoviePlayback.Wanted,
            0u, true, 2u, 20.0, ref haveRequest, ref generation, ref requestedAt, ref attempted)).IsFalse();
        AssertThat(GameSession.ShouldRetireStartupMovie(true, null, false, HostBridge.MoviePlayback.Wanted,
            0u, true, 2u, 20.0, ref haveRequest, ref generation, ref requestedAt, ref attempted)).IsFalse();
        AssertThat(GameSession.ShouldRetireStartupMovie(true, null, false, HostBridge.MoviePlayback.Wanted,
            0u, true, 2u, 20.6, ref haveRequest, ref generation, ref requestedAt, ref attempted)).IsTrue();
    }

    [TestCase]
    public void AheadVideoSizesReplacesImmutableSetSafelyAcrossThreads()
    {
        string startupSource = RepoSourceHelper.ReadGodotFile("src/game/GameStartup.cs");
        AssertThat(startupSource).Contains("var updated = new HashSet<uint>(_aheadSizes);");
        AssertThat(startupSource).Contains("_session.AheadVideoSizes = updated;");
        AssertThat(startupSource).Contains("_session.AheadVideoSizes = null;");
    }

    [TestCase]
    public void UpdateCheckerChecksNativePlatformAndEditorGuards()
    {
        string checkerSource = RepoSourceHelper.ReadGodotFile("src/launcher/updates/UpdateChecker.cs");
        AssertThat(checkerSource).Contains("!Refii.Core.Engine_Platform.IsAndroid && !Godot.Engine.IsEditorHint() && !Godot.OS.HasFeature(\"editor\")");
        AssertThat(Refii.Core.Engine_Platform.IsAndroid).IsFalse();
    }
}
