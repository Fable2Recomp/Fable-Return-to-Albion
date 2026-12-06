using System;
using System.IO;
using GdUnit4;
using Refii.Entities;
using static GdUnit4.Assertions;

namespace Refii.Tests;

[TestSuite]
public sealed class P4SafeAppearanceAndPartHidesTests
{
    [TestCase]
    public void DuplicateTitleAppearanceFilesRemoved_AndUnifiedExportsPresent()
    {
        string root = RepoSourceHelper.RepoRoot;
        AssertThat(File.Exists(Path.Combine(root, "Fable2", "src", "vfs", "src", "core", "part_morph_state.cpp"))).IsFalse();
        AssertThat(File.Exists(Path.Combine(root, "Fable2", "src", "vfs", "src", "core", "texture_layer_state.cpp"))).IsFalse();
        AssertThat(File.Exists(Path.Combine(root, "Fable3", "src", "hostbridge", "src", "appearance_feed.cpp"))).IsFalse();

        string statedApp = RepoSourceHelper.ReadRepoFile("src/runtime/src/core/stated_appearance.cpp");
        string exports = RepoSourceHelper.ReadRepoFile("src/hostcore/src/host_exports.cpp");

        AssertThat(statedApp.Contains("REFII_STATED_UNCHANGED_SENTINEL", StringComparison.Ordinal)).IsTrue();
        AssertThat(statedApp.Contains("refii_bridge_appearance_drain_dirty", StringComparison.Ordinal)).IsTrue();
        AssertThat(statedApp.Contains("refii_bridge_part_hides_read", StringComparison.Ordinal)).IsTrue();

        AssertThat(exports.Contains("RefiiHostGetEntityPartHides(", StringComparison.Ordinal)).IsTrue();
        AssertThat(exports.Contains("RefiiHostGetEntityMorphParts(", StringComparison.Ordinal)).IsTrue();
        AssertThat(exports.Contains("RefiiHostGetEntityPartMorphs(", StringComparison.Ordinal)).IsTrue();
        AssertThat(exports.Contains("RefiiHostGetEntityTextureLayers(", StringComparison.Ordinal)).IsTrue();
        AssertThat(exports.Contains("RefiiHostDrainAppearanceDirty(", StringComparison.Ordinal)).IsTrue();
    }

    [TestCase]
    public void HiddenClustersClearAndForgetAreSafeHeadlessly_AndScarSpecHashed()
    {
        Engine_HiddenClusters.Clear();

        string clustersSrc = RepoSourceHelper.ReadGodotFile("src/Engine/entities/Engine_HiddenClusters.cs");
        string gameEntitiesSrc = RepoSourceHelper.ReadGodotPartials("src/game", "GameEntities");
        string cachesSrc = RepoSourceHelper.ReadGodotFile("src/Engine/core/Engine_LevelCaches.cs");

        AssertThat(clustersSrc.Contains("public static void Forget(uint entity)", StringComparison.Ordinal)).IsTrue();
        AssertThat(clustersSrc.Contains("public static void Clear()", StringComparison.Ordinal)).IsTrue();
        AssertThat(cachesSrc.Contains("Engine_HiddenClusters.Clear()", StringComparison.Ordinal)).IsTrue();
        AssertThat(gameEntitiesSrc.Contains("DrainAppearanceDirty", StringComparison.Ordinal)).IsTrue();
        AssertThat(gameEntitiesSrc.Contains("layer.Spec", StringComparison.Ordinal)).IsTrue();
    }
}
