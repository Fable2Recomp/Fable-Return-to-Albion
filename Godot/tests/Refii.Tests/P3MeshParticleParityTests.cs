namespace Refii.Tests;

using System;
using GdUnit4;
using Godot;
using Refii.Fx;
using static GdUnit4.Assertions;

/// <summary>
/// Headless P3.1 unit tests verifying mesh-particle handedness (<c>det(FxGuestIdentity * basis) &gt; 0</c>),
/// sub-step slerp/scale interpolation, tight Oracle bounds (<c>ComputeFxOracleWorldBounds</c>),
/// and retirement of <c>Engine_FxMeshTwins</c> / <c>GuestMeshTwins</c> from Modern mode.
/// </summary>
[TestSuite]
public sealed class P3MeshParticleParityTests
{
    [TestCase]
    public void BuildMeshParticleBasis_AndAxisBasis_ProducePositiveWorldDeterminant()
    {
        float[] identityDrawn =
        [
            1f, 0f, 0f,
            0f, 1f, 0f,
            0f, 0f, 1f,
        ];
        Basis idBasis = Engine_FxSystem.BuildMeshParticleBasis(identityDrawn, 1.5f);
        float worldDet = (Engine_FxSystem.FxGuestIdentity * idBasis).Determinant();
        AssertThat(worldDet > 0f).OverrideFailureMessage($"Expected positive det, got {worldDet}").IsTrue();
        AssertThat(MathF.Abs(worldDet - (1.5f * 1.5f * 1.5f)) < 1e-4f).IsTrue();

        float c = MathF.Cos(0.7f);
        float s = MathF.Sin(0.7f);
        float[] yawDrawn =
        [
            c, 0f, s,
            0f, 1f, 0f,
            -s, 0f, c,
        ];
        Basis yawBasis = Engine_FxSystem.BuildMeshParticleBasis(yawDrawn, 2.0f);
        float yawWorldDet = (Engine_FxSystem.FxGuestIdentity * yawBasis).Determinant();
        AssertThat(MathF.Abs(yawWorldDet - 8.0f) < 1e-3f).IsTrue();

        Basis axisBasis = Engine_FxSystem.BuildMeshParticleAxisBasis(new Vector3(0f, 1f, 0f), 0.9f, 1.25f);
        float axisWorldDet = (Engine_FxSystem.FxGuestIdentity * axisBasis).Determinant();
        AssertThat(MathF.Abs(axisWorldDet - (1.25f * 1.25f * 1.25f)) < 1e-3f).IsTrue();
    }

    [TestCase]
    public void InterpolateMeshParticleTransform_PreservesHandednessAndInterpolatesSmoothly()
    {
        Basis b0 = Engine_FxSystem.BuildMeshParticleAxisBasis(Vector3.Up, 0.0f, 1.0f);
        Basis b1 = Engine_FxSystem.BuildMeshParticleAxisBasis(Vector3.Up, 1.0f, 3.0f);
        var prev = new Transform3D(b0, new Vector3(0f, 2f, 4f));
        var curr = new Transform3D(b1, new Vector3(10f, 6f, 8f));

        AssertThat(Engine_FxSystem.InterpolateMeshParticleTransform(prev, curr, 0.0f)).IsEqual(prev);
        AssertThat(Engine_FxSystem.InterpolateMeshParticleTransform(prev, curr, 1.0f)).IsEqual(curr);

        Transform3D mid = Engine_FxSystem.InterpolateMeshParticleTransform(prev, curr, 0.5f);
        AssertThat(mid.Origin.DistanceTo(new Vector3(5f, 4f, 6f)) < 1e-4f).IsTrue();
        AssertThat(mid.Basis.Column0.Length()).IsEqualApprox(2.0f, 1e-4f);
        AssertThat((Engine_FxSystem.FxGuestIdentity * mid.Basis).Determinant() > 0f).IsTrue();
    }

    [TestCase]
    public void ComputeFxOracleWorldBounds_MergesMeshParticlesAndUsesCompactFallback()
    {
        var xform = new Transform3D(Basis.Identity, new Vector3(10f, 5f, -3f));
        (Vector3 centerFallback, Vector3 halfFallback) = Engine_FxSystem.ComputeFxOracleWorldBounds(
            xform, null, null, null, 0f, null);
        AssertThat(centerFallback).IsEqual(xform.Origin);
        AssertThat(halfFallback).IsEqual(new Vector3(0.75f, 0.75f, 0.75f));

        var mpBox = new Aabb(new Vector3(14f, 5f, -3f), new Vector3(4f, 2f, 2f));
        (Vector3 centerMerged, Vector3 halfMerged) = Engine_FxSystem.ComputeFxOracleWorldBounds(
            xform, null, null, null, 0f, mpBox);
        AssertThat(centerMerged).IsEqual(new Vector3(16f, 6f, -2f));
        AssertThat(halfMerged).IsEqual(new Vector3(2.2f, 1.2f, 1.2f));
    }

    [TestCase]
    public void ModernSessionAndFableFx_DoNotPumpEngineFxMeshTwinsInModernMode()
    {
        string gameSessionSrc = RepoSourceHelper.ReadGodotFile("src/game/GameSession.cs");
        string fableFxSrc = RepoSourceHelper.ReadGodotFile("src/Engine/fx/FableFx.cs");

        AssertThat(gameSessionSrc.Contains("Engine_FxMeshTwins.Instance", StringComparison.Ordinal)).IsFalse();
        AssertThat(gameSessionSrc.Contains("Engine_FxMeshTwins.Pump", StringComparison.Ordinal)).IsFalse();
        AssertThat(fableFxSrc.Contains("GuestMeshTwins", StringComparison.Ordinal)).IsFalse();
        AssertThat(fableFxSrc.Contains("Engine_FxMeshTwins", StringComparison.Ordinal)).IsFalse();
    }
}
