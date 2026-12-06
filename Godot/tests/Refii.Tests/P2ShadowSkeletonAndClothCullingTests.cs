namespace Refii.Tests;

using System;
using System.IO;
using GdUnit4;
using Refii.Entities;
using Refii.Physics;
using static GdUnit4.Assertions;

/// <summary>
/// Headless P2A tests for selective <c>ShadowBones</c> sharing policy, occluded outdoor
/// shadow-bleed proxy visibility, <see cref="Engine_ClothBody.ShouldRemainVisible"/> Freeze View
/// guard, and P2A source invariants.
/// </summary>
[TestSuite]
public sealed class P2ShadowSkeletonAndClothCullingTests
{
    [TestCase]
    public void ShouldUseDedicatedShadowSkeleton_MatchesPolicyMatrix()
    {
        // Moving full-rate NPC without hidden parts shares live body Skeleton3D.
        AssertThat(Engine_ShadowSkeletons.ShouldUseDedicatedShadowSkeleton(
            hasHiddenParts: false, everyFrame: true, isFarRig: false, placedShadowsEnabled: true, isCharacter: true)).IsFalse();

        // First-person / HiddenPartModifier always keeps dedicated ShadowBones so shadows stay full-bodied.
        AssertThat(Engine_ShadowSkeletons.ShouldUseDedicatedShadowSkeleton(
            hasHiddenParts: true, everyFrame: true, isFarRig: false, placedShadowsEnabled: false, isCharacter: true)).IsTrue();

        // Stationary character near active placed lights keeps 15 Hz dedicated ShadowBones.
        AssertThat(Engine_ShadowSkeletons.ShouldUseDedicatedShadowSkeleton(
            hasHiddenParts: false, everyFrame: false, isFarRig: false, placedShadowsEnabled: true, isCharacter: true)).IsTrue();

        // Far rigs, non-character props, or worlds with placed shadows disabled share live skeleton.
        AssertThat(Engine_ShadowSkeletons.ShouldUseDedicatedShadowSkeleton(
            hasHiddenParts: false, everyFrame: false, isFarRig: true, placedShadowsEnabled: true, isCharacter: true)).IsFalse();
        AssertThat(Engine_ShadowSkeletons.ShouldUseDedicatedShadowSkeleton(
            hasHiddenParts: false, everyFrame: false, isFarRig: false, placedShadowsEnabled: true, isCharacter: false)).IsFalse();
        AssertThat(Engine_ShadowSkeletons.ShouldUseDedicatedShadowSkeleton(
            hasHiddenParts: false, everyFrame: false, isFarRig: false, placedShadowsEnabled: false, isCharacter: true)).IsFalse();
    }

    [TestCase]
    public void ComputeShadowProxyVisible_PreservesOccludedOutdoorSunShadowBleed()
    {
        // Visible body + unculled shadow -> proxy visible.
        AssertThat(Engine_ShadowSkeletons.ComputeShadowProxyVisible(
            oracleShadowSuppressed: false, bodyMeshOracleCulled: false, bodyVisibleInTree: true, bodyParentVisibleInTree: true)).IsTrue();

        // Body mesh culled behind wall while outdoor sun shadow reaches camera (!shadowSuppressed) -> keep proxy visible!
        AssertThat(Engine_ShadowSkeletons.ComputeShadowProxyVisible(
            oracleShadowSuppressed: false, bodyMeshOracleCulled: true, bodyVisibleInTree: false, bodyParentVisibleInTree: true)).IsTrue();

        // Guest hid the entity parent itself -> proxy hidden even when oracle flags false.
        AssertThat(Engine_ShadowSkeletons.ComputeShadowProxyVisible(
            oracleShadowSuppressed: false, bodyMeshOracleCulled: true, bodyVisibleInTree: false, bodyParentVisibleInTree: false)).IsFalse();

        // Shadow suppressed -> proxy always hidden.
        AssertThat(Engine_ShadowSkeletons.ComputeShadowProxyVisible(
            oracleShadowSuppressed: true, bodyMeshOracleCulled: true, bodyVisibleInTree: true, bodyParentVisibleInTree: true)).IsFalse();
    }

    [TestCase]
    public void ClothFreezeViewGuardAndP2ASourceInvariants_Hold()
    {
        AssertThat(Engine_ClothBody.ShouldRemainVisible(parentVisibleInTree: true, frozenHidden: false)).IsTrue();
        AssertThat(Engine_ClothBody.ShouldRemainVisible(parentVisibleInTree: false, frozenHidden: false)).IsFalse();
        AssertThat(Engine_ClothBody.ShouldRemainVisible(parentVisibleInTree: true, frozenHidden: true)).IsFalse();

        string clipAnimSrc = RepoSourceHelper.ReadGodotPartials("src/Engine/animation", "Engine_ClipAnimator");
        int takeStatedIdx = clipAnimSrc.IndexOf("private void TakeStatedPose(", StringComparison.Ordinal);
        AssertThat(takeStatedIdx).IsGreater(0);
        int takeStatedEnd = clipAnimSrc.IndexOf("private void RefreshMorph(", takeStatedIdx, StringComparison.Ordinal);
        AssertThat(takeStatedEnd).IsGreater(takeStatedIdx);
        string takeStatedBody = clipAnimSrc[takeStatedIdx..takeStatedEnd];
        AssertThat(takeStatedBody.Contains("HostBridge.GetEntityPose", StringComparison.Ordinal)).IsFalse();

        string clothSrc = RepoSourceHelper.ReadGodotFile("src/Engine/physics/cloth/Engine_ClothBody.cs");
        AssertThat(clothSrc.Contains("IsNodeFrozenHidden", StringComparison.Ordinal)).IsTrue();
        AssertThat(clothSrc.Contains("DrawStated", StringComparison.Ordinal)).IsFalse();

        string shadowSkelSrc = RepoSourceHelper.ReadGodotFile("src/Engine/entities/Engine_ShadowSkeletons.cs");
        AssertThat(shadowSkelSrc.Contains("if (ByLive.Count == 0)", StringComparison.Ordinal)).IsTrue();

        string clothStatedPath = Path.Combine(
            RepoSourceHelper.RepoRoot, "Godot", "src", "Engine", "physics", "cloth", "Engine_ClothStated.cs");
        AssertThat(File.Exists(clothStatedPath)).IsFalse();
    }
}
