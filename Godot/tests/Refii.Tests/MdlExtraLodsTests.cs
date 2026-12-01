using System;
using GdUnit4;
using Godot;
using Refii.Models;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>Covers extra LOD generation policy in <see cref="Engine_MdlExtraLods"/>.</summary>
[TestSuite]
public sealed class MdlExtraLodsTests
{
    [TestCase]
    public void TrunkMinIndicesMatchesFarModelThreshold()
    {
        AssertThat(Engine_MdlExtraLods.TrunkMinIndices).IsEqual(150);
        string src = RepoSourceHelper.ReadGodotFile("src/Engine/mdl/Engine_MdlExtraLods.cs");
        AssertThat(src).Contains("Engine_TreeCardLods.Build(");
        AssertThat(src).Contains("Engine_MdlAutoLod.GenerateFor(");
        AssertThat(src).Contains("Engine_MdlAutoLod.Generate(");
    }

    [TestCase]
    [RequireGodotRuntime]
    public void EmptyVerticesAndZeroMinimumsReturnNull()
    {
        AssertThat(Engine_MdlExtraLods.TrunkMinIndices).IsEqual(150);
        Engine_MdlSurfaceArrays.Levels? result = Engine_MdlExtraLods.For(
            default!,
            default!,
            ReadOnlySpan<Vector3>.Empty,
            new Godot.Collections.Array(),
            ReadOnlySpan<int>.Empty);
        AssertThat(result).IsNull();
    }
}
