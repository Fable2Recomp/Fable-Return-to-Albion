namespace Refii.Tests;

using System;
using GdUnit4;
using Godot;
using Refii.Level;
using Refii.Lighting;
using Refii.Models;
using static GdUnit4.Assertions;

/// <summary>
/// Headless unit tests for P1.3 &amp; P1.4: VFS <c>.mist</c> ingestion into
/// <see cref="Engine_ModernMist"/>, single volumetric fog writer logic across all 3 branches,
/// CVar-driven culling far distance, and <see cref="Engine_BuildingVolumes"/> shelter lookups
/// under P4A <c>HostVfsOwned</c> (including region X-mirror alignment).
/// </summary>
[TestSuite]
public sealed class P1ModernMistAndShelterTests
{
    [AfterTest]
    public void Cleanup()
    {
        Engine_BuildingVolumes.Clear();
    }

    [TestCase]
    public void FromMistFileVolume_ConvertsBoundsMotionAndRemap()
    {
        var src = new MistVolume
        {
            Density = 0.35f,
            GenScalar1 = 0.25f,
            GenScalar2 = 0.8f,
            PackedX = 3.0f,
            PackedY = 4.0f,
            Reciprocal = 0.5f,
        };
        src.BoxMin[0] = 10f;
        src.BoxMin[1] = 20f;
        src.BoxMin[2] = 5f;
        src.BoxSize[0] = 40f;
        src.BoxSize[1] = 50f;
        src.BoxSize[2] = 10f;
        src.Colour[0] = 0.2f;
        src.Colour[1] = 0.4f;
        src.Colour[2] = 0.6f;

        Engine_ClassicMist.Volume vol = Engine_ModernMist.FromMistFileVolume(src);

        AssertThat(vol.Min).IsEqual(new Vector3(10f, 20f, 5f));
        AssertThat(vol.Max).IsEqual(new Vector3(50f, 70f, 15f));
        AssertThat(MathF.Abs(vol.Density - 0.35f)).IsLess(1e-5f);
        AssertThat(MathF.Abs(vol.Speed - 0.8f)).IsLess(1e-5f);
        AssertThat(MathF.Abs(vol.Remap352.X - 1f / 40f)).IsLess(1e-5f);
        AssertThat(MathF.Abs(vol.Remap352.Y - 1f / 50f)).IsLess(1e-5f);
    }

    [TestCase]
    public void SingleVolumetricFogWriter_And_CvarFarDistance_AreConsistent()
    {
        AssertThat(Engine_ModernMist.CurrentFarDistanceMetres())
            .IsGreaterEqual(Engine_LevelLighting.VolumetricFogEndMetres);

        // Classic (!unified) never enables Godot volumetric fog.
        AssertThat(Engine_LevelLighting.ResolveVolumetricFogEnabled(unified: false, volBaseDensity: 0.2f, hasMistVolumes: true)).IsFalse();
        AssertThat(Engine_LevelLighting.ResolveVolumetricFogEnabled(unified: false, volBaseDensity: 0f, hasMistVolumes: false)).IsFalse();

        // Modern (unified) replaces Godot's built-in froxel VolumetricFog with analytical
        // fable_atmosphere + custom Engine_VolumetricLightShafts, so ResolveVolumetricFogEnabled stays false.
        AssertThat(Engine_LevelLighting.ResolveVolumetricFogEnabled(unified: true, volBaseDensity: 0.05f, hasMistVolumes: false)).IsFalse();
        AssertThat(Engine_LevelLighting.ResolveVolumetricFogEnabled(unified: true, volBaseDensity: 0f, hasMistVolumes: true)).IsFalse();
        AssertThat(Engine_LevelLighting.ResolveVolumetricFogEnabled(unified: true, volBaseDensity: 0f, hasMistVolumes: false)).IsFalse();
    }

    [TestCase]
    public void BuildingVolumes_RegistersMirroredBoxes_FindsTightestAndResolvesZoneFallback()
    {
        Engine_BuildingVolumes.Clear();
        AssertThat(Engine_BuildingVolumes.Count).IsEqual(0);

        // Placement at guest (100, 200, 10) -> region mirrored Godot world (-100, 10, 200).
        var regionMirror = new Transform3D(Basis.FromScale(new Vector3(-1f, 1f, 1f)), Vector3.Zero);
        var placementXform = new Transform3D(Basis.Identity, new Vector3(100f, 10f, 200f));
        Transform3D godotWorld = regionMirror * placementXform;

        // Large wing box (placement hash with high bit set -> masked zoneId = 0x12345678u).
        const uint buildingPlacementHash = 0x92345678u;
        const uint expectedZoneId = buildingPlacementHash & 0x7FFFFFFFu;
        Engine_BuildingVolumes.Register(
            buildingPlacementHash,
            godotWorld,
            new Vector3(-10f, -10f, -5f),
            new Vector3(10f, 10f, 5f));

        // Nested tighter closet placement with distinct zone ID inside the wing.
        const uint innerPlacementHash = 0x80ABCDEFu;
        Engine_BuildingVolumes.Register(
            innerPlacementHash,
            godotWorld,
            new Vector3(-2f, -2f, -2f),
            new Vector3(2f, 2f, 2f));

        AssertThat(Engine_BuildingVolumes.Count).IsEqual(2);

        // Point inside nested closet resolves to the tighter zone.
        Vector3 insideCloset = new(-100f, 10f, 200f);
        AssertThat(Engine_BuildingVolumes.TryFindContaining(insideCloset, out uint foundZone, out Transform3D toBox)).IsTrue();
        AssertThat(foundZone).IsEqual(innerPlacementHash & 0x7FFFFFFFu);
        Vector3 unitInside = toBox * insideCloset;
        AssertThat(MathF.Abs(unitInside.X) <= 1f && MathF.Abs(unitInside.Y) <= 1f && MathF.Abs(unitInside.Z) <= 1f).IsTrue();

        // Point inside outer wing (outside nested closet) resolves to building zone.
        Vector3 insideWing = new(-106f, 10f, 205f);
        AssertThat(Engine_BuildingVolumes.TryFindContaining(insideWing, out uint wingZone, out _)).IsTrue();
        AssertThat(wingZone).IsEqual(expectedZoneId);

        // Point well outdoors returns false.
        AssertThat(Engine_BuildingVolumes.TryFindContaining(new Vector3(500f, 10f, 500f), out _, out _)).IsFalse();

        // Direct zone lookup (used as single-mesh / doorway HeroZone fallback) succeeds.
        AssertThat(Engine_BuildingVolumes.TryGetBox(expectedZoneId, out Transform3D fallbackBox)).IsTrue();
        Vector3 fallbackUnit = fallbackBox * insideWing;
        AssertThat(MathF.Abs(fallbackUnit.X) <= 1f && MathF.Abs(fallbackUnit.Y) <= 1f && MathF.Abs(fallbackUnit.Z) <= 1f).IsTrue();

        Engine_BuildingVolumes.Clear();
        AssertThat(Engine_BuildingVolumes.Count).IsEqual(0);
    }
}
