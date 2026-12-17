namespace Refii.Tests.Level;

using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Level;

[TestSuite]
public class VistaOceanGatingTests
{
    [TestCase("albion/bwsmarket", "bwsmarket", false)]
    [TestCase("albion/bwsslums", "bwsslums", false)]
    [TestCase("albion/bwscemetary", "bwscemetary", false)]
    [TestCase("albion/fairfaxcastlegardens", "fairfaxcastlegardens", false)]
    [TestCase("albion/brightwood", "brightwood", false)]
    [TestCase("albion/bowerlake", "bowerlake", false)]
    [TestCase("albion/crucible", "crucible", false)]
    [TestCase("albion/dreamworld", "dreamworld", false)]
    [TestCase("albion/chamberofseasons", "chamberofseasons", false)]
    [TestCase("albion/wintershrine", "wintershrine", false)]
    [TestCase("albion/dlc2/dlc2_colosseum", "dlc2_colosseum", false)]
    [TestCase("albion/caves/bowerlake/thagscave", "thagscave", false)]
    [TestCase("albion/tombs/wraithmarsh/autumnshrine", "autumnshrine", false)]
    [TestCase("albion/demondoors/brightwooddd", "brightwooddd", false)]
    [TestCase("albion/caves/dunecrest/waterfallcave", "waterfallcave", false)]
    public void TestInlandAndUndergroundLevelsDoNotAllowVistaOcean(string levelPath, string name, bool expected)
    {
        var entry = new LevelEntry
        {
            World = "albion",
            LevelPath = levelPath,
            Name = name,
            Group = name,
        };

        bool allowed = Engine_LevelScene.AllowsVistaOcean(entry);
        AssertThat(allowed).IsEqual(expected);
    }

    [TestCase("albion/bloodstone", "bloodstone", true)]
    [TestCase("albion/reaver beach (bloodtsone)", "reaver beach", true)]
    [TestCase("albion/ravenscar", "ravenscar", true)]
    [TestCase("albion/tatteredspire", "tatteredspire", true)]
    [TestCase("albion/mysteryisland", "mysteryisland", true)]
    [TestCase("albion/dunecrestnew", "dunecrestnew", true)]
    [TestCase("albion/westcliff", "westcliff", true)]
    [TestCase("albion/caves/westcliff/westcliffexterior", "westcliffexterior", true)]
    [TestCase("albion/caves/bloodstone/bloodstone_assault", "bloodstone_assault", true)]
    [TestCase("albion/wraithmarsh", "wraithmarsh", true)]
    public void TestCoastalMaritimeLevelsAllowVistaOcean(string levelPath, string name, bool expected)
    {
        var entry = new LevelEntry
        {
            World = "albion",
            LevelPath = levelPath,
            Name = name,
            Group = name,
        };

        bool allowed = Engine_LevelScene.AllowsVistaOcean(entry);
        AssertThat(allowed).IsEqual(expected);
    }

    [TestCase("albion/wraithmarsh", "wraithmarsh", true, true)]
    [TestCase("albion/bloodstone", "bloodstone", true, true)]
    [TestCase("albion/westcliff", "westcliff", true, true)]
    [TestCase("albion/mysteryisland", "mysteryisland", true, true)]
    [TestCase("albion/bowerlake", "bowerlake", false, false)]
    [TestCase("albion/bwsmarket", "bwsmarket", false, false)]
    public void TestCoastalSurfMatchesVistaOceanForOceanSheet(
        string levelPath, string name, bool expectedVistaOcean, bool expectedCoastalSurf)
    {
        var entry = new LevelEntry
        {
            World = "albion",
            LevelPath = levelPath,
            Name = name,
            Group = name,
        };

        AssertThat(Engine_LevelScene.AllowsVistaOcean(entry)).IsEqual(expectedVistaOcean);
        AssertThat(Engine_LevelScene.AllowsCoastalSurf(entry)).IsEqual(expectedCoastalSurf);
    }

    [TestCase("albion/bowerstonecastle", "albion", true)]
    [TestCase("albion/bowerstoneindustrial", "albion", true)]
    [TestCase("albion/brightwallvillage", "albion", true)]
    [TestCase("optional/driftwood", "optional", true)]
    [TestCase("maps/bowerstonecastlemap", "maps", false)]
    [TestCase("maps/worldmap", "maps", false)]
    public void TestFable3AllowsVistaOceanAndDisablesCoastalSurf(string levelPath, string world, bool expectedVista)
    {
        Refii.Core.Engine_Title prev = Refii.Core.Engine_Title.Active;
        Refii.Core.Engine_Title.Active = Refii.Core.Engine_Title.Fable3;
        try
        {
            var entry = new LevelEntry
            {
                World = world,
                LevelPath = levelPath,
                Name = levelPath,
                Group = world,
            };

            AssertThat(Engine_LevelScene.AllowsVistaOcean(entry)).IsEqual(expectedVista);
            AssertThat(Engine_LevelScene.AllowsCoastalSurf(entry)).IsFalse();
        }
        finally
        {
            Refii.Core.Engine_Title.Active = prev;
        }
    }

    [TestCase]
    public void TestComputeVistaOceanLocalYAppliesOffsetAndElevationDrop()
    {
        // Near water (|76.21 - 77.0| = 0.79 -> drop clamped at -0.1, delta from baked -0.1 = 0).
        AssertThat(Engine_LevelScene.ComputeVistaOceanLocalY(76.21f, 0f, 77f)).IsEqualApprox(0f, 1e-4f);

        // Positive OceanWaterHeightOffset near water (e.g. Bowerstone Industrial +2.6).
        AssertThat(Engine_LevelScene.ComputeVistaOceanLocalY(53.50f, 2.60f, 56f)).IsEqualApprox(2.60f, 1e-4f);

        // Elevated view (e.g. Bowerstone Castle hero floor 126.57 vs ocean 76.21 -> dY = 50.36 -> drop = -50.36/30).
        float expectedElevated = (-50.36f / 30f) + 0.1f;
        AssertThat(Engine_LevelScene.ComputeVistaOceanLocalY(76.21f, 0f, 126.57f)).IsEqualApprox(expectedElevated, 1e-3f);

        // Extreme elevation clamps drop to -3.0 (-2.9 relative to baked -0.1).
        AssertThat(Engine_LevelScene.ComputeVistaOceanLocalY(76.21f, 0f, 500f)).IsEqualApprox(-2.9f, 1e-4f);

        // Null camera returns pure height offset.
        AssertThat(Engine_LevelScene.ComputeVistaOceanLocalY(53.50f, 2.60f, null)).IsEqualApprox(2.60f, 1e-4f);
    }
}
