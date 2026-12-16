using GdUnit4;
using Godot;
using Refii.Core;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>Covers lossless memory hygiene helpers in <see cref="Engine_MemoryHygiene"/>.</summary>
[TestSuite]
public sealed class MemoryHygieneTests
{
    [TestCase]
    public void LevelAnimatorKeepsOneClipByDefault()
    {
        AssertThat(Engine_MemoryHygiene.LevelAnimatorOneClip).IsTrue();
    }

    [TestCase]
    public void ForgetMeshCopiesAndResolveClothPartGateOnMemoryTier()
    {
        string source = RepoSourceHelper.ReadGodotFile("src/Engine/core/Engine_MemoryHygiene.cs");
        AssertThat(source).Contains("Engine_MemoryTier.Wanted()");
        AssertThat(source).Contains("Engine_MdlSurfaceArrays.Forget(");
    }

    [TestCase]
    [RequireGodotRuntime]
    public void ForgetMeshCopiesHandlesEmptyNodeHierarchyCleanly()
    {
        var root = new Node3D();
        var meshNode = new MeshInstance3D();
        var multiMeshNode = new MultiMeshInstance3D();
        root.AddChild(meshNode);
        root.AddChild(multiMeshNode);
        try
        {
            Engine_MemoryHygiene.ForgetMeshCopies(root);

            AssertThat(meshNode.Mesh).IsNull();
        }
        finally
        {
            root.Free();
        }
    }

    [TestCase]
    public void ShouldReleaseStaticRegionMeshCopies_DefersOnlyWhileBakePending()
    {
        AssertThat(Engine_MemoryHygiene.ShouldReleaseStaticRegionMeshCopies(bakePending: false)).IsTrue();
        AssertThat(Engine_MemoryHygiene.ShouldReleaseStaticRegionMeshCopies(bakePending: true)).IsFalse();
    }

    [TestCase]
    [RequireGodotRuntime]
    public void ResolveClothPartReturnsNullForMissingAsset()
    {
        ArrayMesh? missing = Engine_MemoryHygiene.ResolveClothPart("res://does_not_exist_cloth_part.mdl");
        AssertThat(missing).IsNull();
    }
}
