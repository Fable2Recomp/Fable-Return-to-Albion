using System.Linq;
using Godot;
using GdUnit4;
using Refii.Launcher.Core;
using Refii.Models;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>`android_lean_tree_streams` (<see cref="Engine_MdlTreeStreams"/>): the decision and the CUSTOM1 conversion.</summary>
[TestSuite]
public sealed class AndroidLeanTreeStreamsTests
{
    [TestCase]
    public void WantedWhenKeyOnAndNoClassicRenderer()
    {
        AssertThat(Engine_MdlTreeStreams.LeanWanted(true, false)).IsTrue();
        AssertThat(Engine_MdlTreeStreams.LeanWanted(false, false)).IsFalse();
        AssertThat(Engine_MdlTreeStreams.LeanWanted(true, true)).IsFalse();
    }

    /// <summary>Enabled by default outside the classic renderer and registered on.</summary>
    [TestCase]
    public void EnabledByDefaultAndRegisteredOn()
    {
        RuntimeCVarDefinition row = RuntimeCVarSet.All.Single(d => d.Name == Engine_MdlTreeStreams.LeanKey);
        AssertThat(row.DefaultValue).IsEqual("true");
        AssertThat(Engine_MdlTreeStreams.LeanEnabled).IsTrue();
        AssertThat(Engine_MdlTreeStreams.LeanWanted()).IsEqual(!Engine_ClassicMaterial.Active);
    }

    [TestCase]
    public void EveryD3dColourByteRoundTripsExactly()
    {
        var floats = new float[256];
        for (int b = 0; b < 256; b++) floats[b] = b / 255f;
        byte[] bytes = Engine_MdlTreeStreams.ToRgba8(floats);
        for (int b = 0; b < 256; b++) AssertThat((int)bytes[b]).IsEqual(b);
    }

    [TestCase]
    public void OutOfRangeValuesClamp()
    {
        byte[] bytes = Engine_MdlTreeStreams.ToRgba8(new[] { -0.5f, 1.5f, 0f, 1f });
        AssertThat((int)bytes[0]).IsEqual(0);
        AssertThat((int)bytes[1]).IsEqual(255);
        AssertThat((int)bytes[2]).IsEqual(0);
        AssertThat((int)bytes[3]).IsEqual(255);
    }

    [TestCase, RequireGodotRuntime]
    public void ATreeShapeIsRecognisedAndATransferSurfaceIsNot()
    {
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = new[] { Vector3.Zero, Vector3.One };
        arrays[(int)Mesh.ArrayType.Custom1] = new float[8];
        arrays[(int)Mesh.ArrayType.Custom2] = new float[8];
        arrays[(int)Mesh.ArrayType.Custom3] = new float[8];
        AssertThat(Engine_MdlTreeStreams.IsTreeShape(arrays)).IsTrue();

        arrays[(int)Mesh.ArrayType.Custom0] = new float[8];
        AssertThat(Engine_MdlTreeStreams.IsTreeShape(arrays)).IsFalse();
    }
}
