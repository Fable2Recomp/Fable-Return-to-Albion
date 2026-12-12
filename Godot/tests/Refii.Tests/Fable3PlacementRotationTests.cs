using System;
using GdUnit4;
using Godot;
using Refii.Gdb;
using Refii.Level;
using Refii.Lighting;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>Checks the axes used by static Fable III models in region space.</summary>
[TestSuite]
public sealed class Fable3PlacementRotationTests
{
    /// <summary>A quarter turn puts an offset floor under the furniture on its positive Y side.</summary>
    [TestCase]
    public void OffsetFloorFollowsTheGuestRotation()
    {
        float half = MathF.Sqrt(0.5f);
        var floor = new GdbPlacement
        {
            X = 12f, Y = 8f, Z = 3f, HasRotation = true, RotationIsQuaternion = true,
            RotZ = half, RotW = half, Scale = 2f,
        };
        float yaw = GdbTransformMath.QuaternionYaw(0, 0, half, half);
        var facing = GdbTransformMath.YawBasis(yaw) * Vector3.Right;
        AssertThat(facing.IsEqualApprox(Vector3.Back)).IsTrue();
        var furniture = new GdbPlacement { X = 12f, Y = 18f, Z = 3f };
        var point = GdbTransformMath.BuildTransform(floor.Clone()) * new Vector3(5, 0, 0);
        AssertThat(point.IsEqualApprox(GdbTransformMath.BuildTransform(furniture).Origin)).IsTrue();
    }

    /// <summary>Mixed rotations must convert the model axes before applying the guest quaternion.</summary>
    [TestCase]
    public void TiltedPlacementPreservesAllThreeRotatedAxes()
    {
        var q = new Quaternion(0.2f, -0.4f, 0.3f, 0.8f).Normalized();
        var local = new Vector3(4, 1, -3);
        var rotated = q * new Vector3(local.X, -local.Z, local.Y);
        var expected = new Vector3(rotated.X, rotated.Z, rotated.Y);
        var basis = GdbTransformMath.QuaternionBasis(q.X, q.Y, q.Z, q.W);
        AssertThat((basis * local).IsEqualApprox(expected)).IsTrue();
    }

    /// <summary>The cached heading must agree with the model even for non-unit rotations.</summary>
    [TestCase]
    public void HeadingFollowsNormalizedRotation()
    {
        var basis = GdbTransformMath.QuaternionBasis(0, 0, 0.5f, 0.5f);
        float yaw = GdbTransformMath.QuaternionYaw(0, 0, 0.5f, 0.5f);
        AssertThat(GdbTransformMath.YawBasis(yaw).Column0.IsEqualApprox(basis.Column0)).IsTrue();
        AssertThat(GdbTransformMath.QuaternionYaw(0, 0, 0, 0)).IsEqual(0f);
        AssertThat(GdbTransformMath.QuaternionYaw(0, 0, float.NaN, 1)).IsEqual(0f);
    }

    /// <summary>Both lighting caches depend on the positions of the rotated castle meshes.</summary>
    [TestCase]
    public void OldCastleBakesAreNotReused()
    {
        var level = new LevelEntry
        {
            World = "Fable3", LevelPath = @"albion\bowerstonecastle",
            Name = "bowerstonecastle", Scenario = "defaultscenario",
        };
        const string gdb = "worlds/fable3/albion/bowerstonecastle/defaultscenario/defaultscenario.gdb";
        const string path = "fable3/placement-v2/albion/bowerstonecastle/defaultscenario";
        AssertThat(Engine_LevelShadowMaps.GetShadowMapRelativePath(level, gdb)).IsEqual(path + ".shadows");
        AssertThat(Engine_LevelAmbientOcclusion.GetScenarioAoRelativePath(level, gdb)).IsEqual(path + ".ao");
    }
}
