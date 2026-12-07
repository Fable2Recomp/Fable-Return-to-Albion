using System;
using GdUnit4;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// Stage P5.4 cache-leak closure, Classic/Modern boundary isolation, Classic Hi-Z shadow
/// preservation, <c>_ormMetallicStrength</c> bug fix, and dead/twin residue removal tests.
/// </summary>
[TestSuite]
public sealed class P5CacheLeaksAndModeBoundaryTests
{
    [TestCase]
    public void LevelCachesReleaseRegion_ClearsAllElevenLeakyRegionCachesAndBoneRoots()
    {
        string cachesSrc = RepoSourceHelper.ReadGodotFile("src/Engine/core/Engine_LevelCaches.cs");
        foreach (string expectedClear in new[]
        {
            "Engine_ClassicFur.Clear()",
            "Engine_DisplacementMeshes.Clear()",
            "Engine_CelestialElements.ClearTextures()",
            "Engine_SkyOverlay.Clear()",
            "Engine_ClassicSkyDome.Clear()",
            "Engine_ClassicSkyElements.Clear()",
            "Engine_Clouds.ClearDensityAlpha()",
            "Engine_WaterMaterial.ClearRegionCaches()",
            "Engine_FxRecipePieces.Clear()",
            "Engine_ModernDecals.ClearTextures()",
            "Engine_NodeNames.Clear()",
            "Engine_LevelLights.ClearHostRecords()",
            "Engine_ClassicFxBoneRoots.Clear()",
        })
        {
            AssertThat(cachesSrc.Contains(expectedClear, StringComparison.Ordinal))
                .OverrideFailureMessage($"ReleaseRegion missing {expectedClear}").IsTrue();
        }
    }

    [TestCase]
    public void ClassicModeIsolation_HiZShadowsPostFxLightsCelestialsAndOrmAreClean()
    {
        string entitiesSrc = RepoSourceHelper.ReadGodotPartials("src/game", "GameEntities");
        AssertThat(entitiesSrc.Contains("Engine_ClassicCasters.SetHiZSuppressed(node, cullMesh && !cullShadow)", StringComparison.Ordinal)).IsTrue();
        AssertThat(entitiesSrc.Contains("!Refii.Core.Engine_RendererMode.ClassicActive && (inView || principal)", StringComparison.Ordinal)).IsTrue();

        string postFxSrc = RepoSourceHelper.ReadGodotPartials("src/Engine/Lighting", "Engine_PostFxEffect");
        AssertThat(postFxSrc.Contains("!ultraLowPost && !Refii.Core.Engine_RendererMode.ClassicActive", StringComparison.Ordinal)).IsTrue();

        string levelLightsSrc = RepoSourceHelper.ReadGodotPartials("src/Engine/Lighting", "Engine_LevelLights");
        AssertThat(levelLightsSrc.Contains("if (Refii.Core.Engine_RendererMode.ClassicActive)", StringComparison.Ordinal)).IsTrue();
        AssertThat(levelLightsSrc.Contains("return 0;", StringComparison.Ordinal)).IsTrue();
        AssertThat(levelLightsSrc.Contains("if (!Refii.Core.Engine_RendererMode.ClassicActive)", StringComparison.Ordinal)).IsTrue();

        string levelFxSrc = RepoSourceHelper.ReadGodotFile("src/Engine/level/props/Engine_LevelFx.cs");
        AssertThat(levelFxSrc.Contains("if (Refii.Core.Engine_RendererMode.ClassicActive || !GodotObject.IsInstanceValid(region))", StringComparison.Ordinal)).IsTrue();

        string texSettingsSrc = RepoSourceHelper.ReadGodotFile("src/Engine/tex/Engine_TexSettings.cs");
        AssertThat(texSettingsSrc.Contains("_ormEnabled = modernized && orm;", StringComparison.Ordinal)).IsTrue();
        // Verify REFII_PUBGAME_RASTER_PERCENT block no longer overwrites _ormMetallicStrength
        int rasterIdx = texSettingsSrc.IndexOf("REFII_PUBGAME_RASTER_PERCENT", StringComparison.Ordinal);
        AssertThat(rasterIdx).IsGreater(0);
        string rasterSnippet = texSettingsSrc.Substring(rasterIdx, Math.Min(160, texSettingsSrc.Length - rasterIdx));
        AssertThat(rasterSnippet.Contains("_ormMetallicStrength", StringComparison.Ordinal)).IsFalse();

        string levelLightingSrc = RepoSourceHelper.ReadGodotFile("src/Engine/Lighting/Engine_LevelLighting.cs");
        AssertThat(levelLightingSrc.Contains("new Refii.Models.Engine_ClassicScreenShadow { View = view }", StringComparison.Ordinal)).IsTrue();
    }

    [TestCase]
    public void DeadTwinResidueAndFallbackBranches_AreRemoved()
    {
        string registrySrc = RepoSourceHelper.ReadGodotFile("src/Engine/entities/Engine_StaticWorldRegistry.cs");
        AssertThat(registrySrc.Contains("RegionOwnershipMode", StringComparison.Ordinal)).IsFalse();
        AssertThat(registrySrc.Contains("ShouldRetireEntityBatches", StringComparison.Ordinal)).IsFalse();

        string updatesSrc = RepoSourceHelper.ReadGodotFile("src/Engine/core/Engine_InstanceUpdates.cs");
        AssertThat(updatesSrc.Contains("BatchSlot", StringComparison.Ordinal)).IsFalse();
        AssertThat(updatesSrc.Contains("TwinDriven", StringComparison.Ordinal)).IsFalse();
        AssertThat(updatesSrc.Contains("StaticWorld", StringComparison.Ordinal)).IsTrue();

        string windSrc = RepoSourceHelper.ReadGodotFile("src/Engine/material/Engine_SceneWind.cs");
        string atmoSrc = RepoSourceHelper.ReadGodotFile("src/Engine/level/environment/Engine_GuestAtmosphere.cs");
        AssertThat(windSrc.Contains("Engine_GuestAtmosphere.Read()", StringComparison.Ordinal)).IsFalse();
        AssertThat(atmoSrc.Contains("public static float InterpolatedSeconds(", StringComparison.Ordinal)).IsFalse();

        string viewsSrc = RepoSourceHelper.ReadGodotFile("src/Engine/core/Engine_Views.cs");
        string oracleSrc = RepoSourceHelper.ReadGodotPartials("src/Engine/core", "Engine_VisibilityOracle");
        AssertThat(viewsSrc.Contains("SphereInAnyView(", StringComparison.Ordinal)).IsFalse();
        AssertThat(viewsSrc.Contains("SphereInView(", StringComparison.Ordinal)).IsFalse();
        AssertThat(oracleSrc.Contains("IsSphereInAnyView(", StringComparison.Ordinal)).IsFalse();
    }
}
