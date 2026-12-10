namespace Refii.Tests.Modding;

using System;
using GdUnit4;
using Godot;
using Refii.Gdb;
using static GdUnit4.Assertions;
using GuestQuaternion = System.Numerics.Quaternion;
using GuestVector = System.Numerics.Vector3;

/// <summary>Checks that quaternion-based GDB placements agree with guest-space rotations.</summary>
[TestSuite]
public class StaticQuaternionPlacementTests
{
    /// <summary>A positive quarter turn about guest Z moves local X toward positive guest Y.</summary>
    [TestCase]
    public void QuaternionBasis_UsesAuthoredYaw()
    {
        float halfSqrtTwo = MathF.Sqrt(0.5f);
        Basis basis = GdbTransformMath.QuaternionBasis(0f, 0f, halfSqrtTwo, halfSqrtTwo);

        AssertThat(basis.X.DistanceTo(Vector3.Back)).IsLess(1e-5f);
        AssertThat(basis.Y.DistanceTo(Vector3.Up)).IsLess(1e-5f);
        AssertThat(basis.Z.DistanceTo(Vector3.Right)).IsLess(1e-5f);
    }

    /// <summary>An offset model vertex lands at its guest position after placement and the level root mirror.</summary>
    [TestCase]
    public void BuildTransform_AlignsOffsetModelWithGuestWorld()
    {
        GuestQuaternion rotation = GuestQuaternion.CreateFromYawPitchRoll(0.45f, -0.25f, 0.7f);
        var origin = new GuestVector(30f, -12f, 8f);
        var localVertex = new GuestVector(-3f, 7f, 2f);
        const float scale = 1.5f;
        Transform3D placement = GdbTransformMath.BuildTransform(new GdbPlacement
        {
            X = origin.X,
            Y = origin.Y,
            Z = origin.Z,
            RotX = rotation.X * 2f,
            RotY = rotation.Y * 2f,
            RotZ = rotation.Z * 2f,
            RotW = rotation.W * 2f,
            HasRotation = true,
            RotationIsQuaternion = true,
            Scale = scale,
        });

        var hostVertex = new Vector3(localVertex.X, localVertex.Z, -localVertex.Y);
        Vector3 regionVertex = placement * hostVertex;
        var worldVertex = new Vector3(-regionVertex.X, regionVertex.Y, regionVertex.Z);
        GuestVector guestVertex = origin + GuestVector.Transform(localVertex * scale, rotation);
        var expected = new Vector3(-guestVertex.X, guestVertex.Z, guestVertex.Y);

        AssertThat(worldVertex.DistanceTo(expected)).IsLess(1e-5f);
    }
}
