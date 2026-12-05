using System;
using GdUnit4;
using Godot;
using Refii.Core;
using Refii.Lighting;
using static GdUnit4.Assertions;

namespace Refii.Tests;

[TestSuite]
public sealed class P4CullingCoopFreezeAndClassicParityTests
{
    private static Plane[] FrontViewFrustum() =>
        new[]
        {
            new Plane(new Vector3(0f, 0f, 1f), -0.1f),
            new Plane(new Vector3(0f, 0f, -1f), 100f),
            new Plane(new Vector3(-1f, 0f, 0f), 30f),
            new Plane(new Vector3(1f, 0f, 0f), 30f),
            new Plane(new Vector3(0f, -1f, 0f), 30f),
            new Plane(new Vector3(0f, 1f, 0f), 30f),
        };

    [TestCase]
    public void PublishGpuReadback_OutOfOrderSplitScreen_AdvancesHysteresisOncePerPair()
    {
        Engine_VisibilityOracle.Clear();
        try
        {
            Plane[] frustum = FrontViewFrustum();
            Engine_VisibilityOracle.SetTestView(0, active: true, Vector3.Zero, Vector3.Forward, frustum);
            Engine_VisibilityOracle.SetTestView(1, active: true, new Vector3(2f, 0f, 0f), Vector3.Forward, frustum);

            int slot = Engine_VisibilityOracle.Register(
                Engine_VisibilityOracle.VisibilityCategory.Character,
                new Vector3(0f, 1f, -20f),
                new Vector3(0.85f, 1.25f, 0.85f),
                nearGuardMetres: 2.0f,
                farDistanceMetres: 40.0f);

            uint[] allHidden = new uint[Engine_VisibilityOracle.BitWordCount];

            // 4 pairs arriving View 1 BEFORE View 0 must NOT trigger early 5-frame sleep.
            for (int f = 0; f < Engine_VisibilityOracle.SleepAfterFrames - 1; f++)
            {
                Engine_VisibilityOracle.SetTestView(0, active: true, Vector3.Zero, Vector3.Forward, frustum);
                Engine_VisibilityOracle.SetTestView(1, active: true, new Vector3(2f, 0f, 0f), Vector3.Forward, frustum);
                Engine_VisibilityOracle.PublishGpuReadback(1, allHidden, 2);
                Engine_VisibilityOracle.PublishGpuReadback(0, allHidden, 2);
            }
            AssertThat(Engine_VisibilityOracle.Query(slot, out _))
                .IsNotEqual(Engine_VisibilityOracle.VisibilityTier.Occluded);

            // 5th pair reaches SleepAfterFrames cleanly.
            Engine_VisibilityOracle.SetTestView(0, active: true, Vector3.Zero, Vector3.Forward, frustum);
            Engine_VisibilityOracle.SetTestView(1, active: true, new Vector3(2f, 0f, 0f), Vector3.Forward, frustum);
            Engine_VisibilityOracle.PublishGpuReadback(1, allHidden, 2);
            Engine_VisibilityOracle.PublishGpuReadback(0, allHidden, 2);
            AssertThat(Engine_VisibilityOracle.Query(slot, out _))
                .IsEqual(Engine_VisibilityOracle.VisibilityTier.Occluded);
        }
        finally
        {
            Engine_VisibilityOracle.Clear();
        }
    }

    [TestCase]
    public void CategoryBreakdowns_DoesNotDoubleCountVisibleFarIntoDistanceCulled()
    {
        Engine_VisibilityOracle.Clear();
        try
        {
            Plane[] frustum = FrontViewFrustum();
            Engine_VisibilityOracle.SetTestView(0, active: true, Vector3.Zero, Vector3.Forward, frustum);

            // Register far slot (> farDistanceMetres) so it reports VisibleFar, not DistanceCulled.
            int slot = Engine_VisibilityOracle.Register(
                Engine_VisibilityOracle.VisibilityCategory.Character,
                new Vector3(0f, 1f, -35f),
                new Vector3(0.5f, 1f, 0.5f),
                nearGuardMetres: 1.0f,
                farDistanceMetres: 15.0f);
            Engine_VisibilityOracle.Query(slot);

            foreach (Engine_VisibilityOracle.CategoryBreakdown b in Engine_VisibilityOracle.GetCategoryBreakdowns())
            {
                if (b.Category == Engine_VisibilityOracle.VisibilityCategory.Character)
                {
                    AssertThat(b.VisibleFar).IsEqual(1);
                    AssertThat(b.DistanceCulled).IsEqual(0);
                }
            }
        }
        finally
        {
            Engine_VisibilityOracle.Clear();
        }
    }

    [TestCase]
    public void OracleIsSphereInFrustum_MatchesLightShadowBudgetSphereInView()
    {
        Plane[] frustum = FrontViewFrustum();
        AssertThat(Engine_VisibilityOracle.IsSphereInFrustum(frustum, new Vector3(0f, 0f, -10f), 1.0f))
            .IsEqual(Engine_LightShadowBudget.SphereInView(frustum, new Vector3(0f, 0f, -10f), 1.0f));
        AssertThat(Engine_VisibilityOracle.IsSphereInFrustum(frustum, new Vector3(0f, 0f, 5f), 1.0f))
            .IsEqual(Engine_LightShadowBudget.SphereInView(frustum, new Vector3(0f, 0f, 5f), 1.0f));
    }

    [TestCase]
    public void CullingFreezeCoopClassicAndLevelCaches_EnforceArchitecturalContracts()
    {
        string cachesSrc = RepoSourceHelper.ReadGodotFile("src/Engine/core/Engine_LevelCaches.cs");
        AssertThat(cachesSrc.Contains("Engine_ShadowReach.ClearCaches()", StringComparison.Ordinal)).IsTrue();
        AssertThat(cachesSrc.Contains("Engine_ClassicZones.Clear()", StringComparison.Ordinal)).IsTrue();
        AssertThat(cachesSrc.Contains("Engine_LightZones.Clear()", StringComparison.Ordinal)).IsTrue();
        AssertThat(cachesSrc.Contains("Engine_HiddenClusters.Clear()", StringComparison.Ordinal)).IsTrue();

        string auditSrc = RepoSourceHelper.ReadGodotFile("src/Engine/core/Engine_CullingAudit.cs");
        string shadowReachSrc = RepoSourceHelper.ReadGodotFile("src/Engine/Lighting/Engine_ShadowReach.cs");
        string shadowSkelSrc = RepoSourceHelper.ReadGodotFile("src/Engine/entities/Engine_ShadowSkeletons.cs");
        string waterSrc = RepoSourceHelper.ReadGodotFile("src/Engine/level/water/Engine_WaterReflection.cs");
        string bakedSrc = RepoSourceHelper.ReadGodotFile("src/Engine/Lighting/Engine_LevelBakedLighting.cs");
        string classicCastersSrc = RepoSourceHelper.ReadGodotFile("src/Engine/material/Engine_ClassicCasters.cs");
        string staticHizSrc = RepoSourceHelper.ReadGodotFile("src/Engine/level/props/Engine_StaticHiZCuller.cs");
        string foliageSrc = RepoSourceHelper.ReadGodotFile("src/Engine/level/props/Engine_GpuIndirectFoliage.cs");
        string foliageGlsl = RepoSourceHelper.ReadGodotFile("src/Engine/level/props/fable_multimesh_cull.glsl");

        AssertThat(auditSrc.Contains("Engine_LightZones.IndoorMask", StringComparison.Ordinal)).IsTrue();
        AssertThat(shadowReachSrc.Contains("FreezeFreeCamActive", StringComparison.Ordinal)).IsTrue();
        AssertThat(shadowReachSrc.Contains("Engine_LightZones.IndoorMask", StringComparison.Ordinal)).IsTrue();
        AssertThat(shadowSkelSrc.Contains("FreezeFreeCamActive", StringComparison.Ordinal)).IsTrue();
        AssertThat(waterSrc.Contains("GetFrustum(", StringComparison.Ordinal)).IsFalse();
        AssertThat(waterSrc.Contains("TryGetViewPlanes(", StringComparison.Ordinal)).IsTrue();

        // Classic branch of AttachLighting/Apply must not attach Engine_ModernFur.
        int classicIdx = bakedSrc.IndexOf("Engine_RendererMode.ClassicActive", StringComparison.Ordinal);
        int modernIdx = bakedSrc.IndexOf("long modernFrom =", StringComparison.Ordinal);
        AssertThat(classicIdx >= 0 && modernIdx > classicIdx).IsTrue();
        string classicBlock = bakedSrc.Substring(classicIdx, modernIdx - classicIdx);
        AssertThat(classicBlock.Contains("Engine_ModernFur.Attach", StringComparison.Ordinal)).IsFalse();

        AssertThat(classicCastersSrc.Contains("SetHiZSuppressed(", StringComparison.Ordinal)).IsTrue();
        AssertThat(staticHizSrc.Contains("DynamicOracleHeadroomSlots", StringComparison.Ordinal)).IsTrue();
        AssertThat(staticHizSrc.Contains("UnregisterNode(", StringComparison.Ordinal)).IsTrue();
        AssertThat(foliageSrc.Contains("320 bytes", StringComparison.Ordinal)).IsTrue();
        AssertThat(foliageGlsl.Contains("frustum_planes_v1[6]", StringComparison.Ordinal)).IsTrue();
        AssertThat(foliageGlsl.Contains("cam_pos_v1", StringComparison.Ordinal)).IsTrue();
    }
}
