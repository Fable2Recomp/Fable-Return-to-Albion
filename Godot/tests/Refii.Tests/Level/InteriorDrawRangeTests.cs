namespace Refii.Tests.Level;

using System;
using Godot;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Level;

/// <summary>
/// The draw range of building interiors (<see cref="Engine_PropStreamer.InteriorDrawRange"/>): the
/// door reach is measured from the interior's nearest point, while Godot measures the range end from
/// its box centre. Issues 179, 190 and 192: Castle Fairfax's childhood hallway vanished from the door.
/// </summary>
[TestSuite]
public class InteriorDrawRangeTests
{
    /// <summary>Lucien's tower bridge interior as the level data states it: about 78 x 18 x 9 m, unscaled (its box size read in game).</summary>
    private static readonly Vector3 BridgeInterior = new(78.33f, 18.07f, 8.84f);

    /// <summary>The arrival shot's eye, measured in game from the bridge interior's box centre.</summary>
    private const float ArrivalShotToCentre = 45.1f;

    /// <summary>A room shaped like a box of zero size reaches exactly the door reach.</summary>
    [TestCase]
    public void APointInteriorReachesTheDoorReach()
    {
        AssertThat(Engine_PropStreamer.InteriorDrawRange(Vector3.Zero, Vector3.One, 1f, 1f))
            .IsEqual(Engine_PropStreamer.InteriorDoorReachMetres);
    }

    /// <summary>Half the box's diagonal is added, so the reach is to the nearest wall, not the centre.</summary>
    [TestCase]
    public void HalfTheDiagonalIsAdded()
    {
        float end = Engine_PropStreamer.InteriorDrawRange(new Vector3(6f, 8f, 0f), Vector3.One, 1f, 1f);
        AssertThat(end).IsEqualApprox(45f + 5f, 0.001f);
    }

    /// <summary>The instance's scale grows the box, and a mirrored axis counts by its size.</summary>
    [TestCase]
    public void ScaleAndMirroringCountBySize()
    {
        float scaled = Engine_PropStreamer.InteriorDrawRange(new Vector3(3f, 4f, 0f), new Vector3(2f, 2f, 2f), 1f, 1f);
        float mirrored = Engine_PropStreamer.InteriorDrawRange(new Vector3(3f, 4f, 0f), new Vector3(-2f, 2f, -2f), 1f, 1f);
        AssertThat(scaled).IsEqualApprox(45f + 5f, 0.001f);
        AssertThat(mirrored).IsEqualApprox(scaled, 0.001f);
    }

    /// <summary>The object-distance scale still moves the reach, held to 0.7..2; unset or broken counts as 1.</summary>
    [TestCase]
    public void TheObjectDistanceScaleIsHeld()
    {
        AssertThat(Engine_PropStreamer.InteriorDrawRange(Vector3.Zero, Vector3.One, 0.8f, 1f)).IsEqualApprox(36f, 0.001f);
        AssertThat(Engine_PropStreamer.InteriorDrawRange(Vector3.Zero, Vector3.One, 0.25f, 1f)).IsEqualApprox(31.5f, 0.001f);
        AssertThat(Engine_PropStreamer.InteriorDrawRange(Vector3.Zero, Vector3.One, 4f, 1f)).IsEqualApprox(90f, 0.001f);
        AssertThat(Engine_PropStreamer.InteriorDrawRange(Vector3.Zero, Vector3.One, 0f, 1f)).IsEqual(45f);
        AssertThat(Engine_PropStreamer.InteriorDrawRange(Vector3.Zero, Vector3.One, float.NaN, 1f)).IsEqual(45f);
    }

    /// <summary>The caller's reach scale multiplies the reach but not the box, which is geometry.</summary>
    [TestCase]
    public void TheReachScaleLeavesTheBoxAlone()
    {
        float end = Engine_PropStreamer.InteriorDrawRange(new Vector3(6f, 8f, 0f), Vector3.One, 1f, 2f);
        AssertThat(end).IsEqualApprox(90f + 5f, 0.001f);
    }

    /// <summary>A size that is not a number falls back to the reach alone instead of an endless range.</summary>
    [TestCase]
    public void ABrokenSizeFallsBackToTheReach()
    {
        AssertThat(Engine_PropStreamer.InteriorDrawRange(new Vector3(float.NaN, 1f, 1f), Vector3.One, 1f, 1f)).IsEqual(45f);
        AssertThat(Engine_PropStreamer.InteriorDrawRange(new Vector3(float.PositiveInfinity, 1f, 1f), Vector3.One, 1f, 1f)).IsEqual(45f);
    }

    /// <summary>
    /// The reported case end to end: from the arrival shot, at every object distance the presets use
    /// (Android's 0.8 included), the bridge interior is inside its range, as the old centre-measured
    /// 45 m (and 36 m) was not.
    /// </summary>
    [TestCase]
    public void TheFairfaxHallwayDrawsFromTheCastleDoors()
    {
        foreach (float objectDistance in new[] { 0.7f, 0.8f, 1f, 1.5f, 2f })
        {
            float oldEnd = Engine_PropStreamer.InteriorDoorReachMetres * Math.Clamp(objectDistance, 0.7f, 2f);
            float end = Engine_PropStreamer.InteriorDrawRange(BridgeInterior, Vector3.One, objectDistance, 1f);
            AssertThat(end).IsGreater(ArrivalShotToCentre);
            AssertThat(end).IsGreater(oldEnd);
        }

        AssertThat(Engine_PropStreamer.InteriorDoorReachMetres * 1f).IsLess(ArrivalShotToCentre);
    }

    /// <summary>
    /// A small room still stops drawing a door reach away: the fix adds only the room's own half
    /// diagonal, so the saving the reach was added for (rooms you cannot see into) stays.
    /// </summary>
    [TestCase]
    public void ASmallRoomKeepsItsSaving()
    {
        float end = Engine_PropStreamer.InteriorDrawRange(new Vector3(8f, 4f, 8f), Vector3.One, 1f, 1f);
        AssertThat(end).IsLess(52f);
        AssertThat(end).IsGreater(45f);
    }

    /// <summary>The streamer's interior branch states its range through the helper, not a bare 45 m to the centre.</summary>
    [TestCase]
    public void TheStreamerUsesTheHelperForInteriors()
    {
        string source = StreamerSource();
        int branch = source.IndexOf("if (IsInteriorMeshPath(modelPath))", StringComparison.Ordinal);
        AssertThat(branch).IsGreater(0);
        string body = source.Substring(branch, 600);
        AssertThat(body).Contains("InteriorDrawRange(mesh.GetAabb().Size, instance.Transform.Basis.Scale, effectiveCullScale, reachScale)");
        AssertThat(body).NotContains("45f * Math.Clamp");
    }

    private static string StreamerSource([System.Runtime.CompilerServices.CallerFilePath] string source = "") =>
        System.IO.File.ReadAllText(System.IO.Path.GetFullPath(System.IO.Path.Combine(
            System.IO.Path.GetDirectoryName(source)!, "../../../src/Engine/level/props/Engine_PropStreamer.RangesAndPrefetch.cs")));
}
