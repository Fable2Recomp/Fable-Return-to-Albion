using System;
using GdUnit4;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// Stage P5.1 &amp; P5.3 polling-elimination conformance tests: verifies single-P/Invoke
/// seqlocked camera + mouse look snapshot, frame-cached HostBridge queries, guest-frame gating
/// across weather/split/pubgames/layers, and netplay friends generation caching.
/// </summary>
[TestSuite]
public sealed class P5HostBridgePollingEliminationTests
{
    [TestCase]
    public void StatedCameraStatementsAndCameraFeed_ReplaceLegacyCameraAndMouseLookPoll()
    {
        string worldSrc = RepoSourceHelper.ReadGodotPartials("src/game", "GameWorld");
        string worldBridgeSrc = RepoSourceHelper.ReadGodotFile("src/host/HostBridge.World.cs");
        string exportsSrc = RepoSourceHelper.ReadRepoFile("src/hostcore/src/host_exports.cpp");

        AssertThat(exportsSrc.Contains("RefiiHostStateCamera(", StringComparison.Ordinal)).IsTrue();
        AssertThat(exportsSrc.Contains("RefiiHostGetCameraStatements(", StringComparison.Ordinal)).IsTrue();
        AssertThat(worldBridgeSrc.Contains("public static void StateCamera(", StringComparison.Ordinal)).IsTrue();
        AssertThat(worldBridgeSrc.Contains("public static uint GetCameraStatements(", StringComparison.Ordinal)).IsTrue();
        AssertThat(worldBridgeSrc.Contains("GetCameraAndMouseLook", StringComparison.Ordinal)).IsFalse();
        AssertThat(worldSrc.Contains("Engine_CameraFeed.Pump(", StringComparison.Ordinal)).IsTrue();
    }

    [TestCase]
    public void FrameCachedHostBridgeAndNetFriendsGeneration_EliminateRedundantNativeCrossings()
    {
        string hostBridgeCore = RepoSourceHelper.ReadGodotFile("src/host/HostBridge.cs");
        AssertThat(hostBridgeCore.Contains("_isInGameFrame", StringComparison.Ordinal)).IsTrue();
        AssertThat(hostBridgeCore.Contains("_worldIsActiveFrame", StringComparison.Ordinal)).IsTrue();

        string netBridgeSrc = RepoSourceHelper.ReadGodotFile("src/host/NetBridge.cs");
        string rexNetSrc = RepoSourceHelper.ReadRepoFile("src/hostcore/src/rexnet.cpp");
        AssertThat(rexNetSrc.Contains("RefiiNetFriendsGeneration", StringComparison.Ordinal)).IsTrue();
        AssertThat(netBridgeSrc.Contains("RefiiNetFriendsGeneration", StringComparison.Ordinal)).IsTrue();
    }

    [TestCase]
    public void GuestFrameAndSwitchGenerationGating_ReplaceFixedHzPolling()
    {
        string weatherNodeSrc = RepoSourceHelper.ReadGodotFile("src/Engine/level/environment/Engine_WeatherNode.cs");
        string splitViewSrc = RepoSourceHelper.ReadGodotFile("src/game/GameSplitView.cs");
        string pubGamesSrc = RepoSourceHelper.ReadGodotFile("src/Titles/Fable2/game/GamePubGames.cs");

        AssertThat(weatherNodeSrc.Contains("Engine_GuestFrame", StringComparison.Ordinal)).IsTrue();
        AssertThat(splitViewSrc.Contains("Engine_GuestFrame", StringComparison.Ordinal)).IsTrue();
        AssertThat(pubGamesSrc.Contains("Engine_GuestFrame", StringComparison.Ordinal)).IsTrue();
    }
}
