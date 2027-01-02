using System.Collections.Generic;
using GdUnit4;
using Godot;
using Refii.Entities;
using Refii.Models;
using static GdUnit4.Assertions;

namespace Refii.Tests.Entities;

[TestSuite]
[RequireGodotRuntime]
public sealed class FadedCutoutsTests
{
    [TestCase]
    public void KeptDepthFollowsTheWorldsCutoutsAndPrecedesTheBody()
    {
        MeshInstance3D node = new();

        try
        {
            ShaderMaterial? overlay = Engine_EntityAppearance.OverlayFor(node, blended: true);

            AssertThat(overlay).IsNotNull();
            AssertThat(overlay?.RenderPriority ?? 0).IsGreater(Engine_MdlMaterial.CutoutRenderPriority);
            AssertThat(overlay?.RenderPriority ?? 0).IsLess(Engine_FadedCutouts.RaisedPriority);
            AssertThat(Engine_FadedCutouts.RaisedPriority).IsLess(0);
        }
        finally
        {
            node.Free();
        }
    }

    [TestCase]
    public void OnlyTheBodysCutoutsAreRaisedAndTheSharedMaterialIsLeftAlone()
    {
        ShaderMaterial skin = new();
        ShaderMaterial hair = new()
        {
            RenderPriority = Engine_MdlMaterial.CutoutRenderPriority,
        };
        QuadMesh quad = new();
        Godot.Collections.Array arrays = quad.GetMeshArrays();
        ArrayMesh mesh = new();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        mesh.SurfaceSetMaterial(0, skin);
        mesh.SurfaceSetMaterial(1, hair);
        MeshInstance3D node = new()
        {
            Mesh = mesh,
        };

        try
        {
            List<Engine_FadedCutouts.RaisedSurface> raised = Engine_FadedCutouts.CopiesFor(node);

            AssertThat(raised.Count).IsEqual(1);
            AssertThat(raised[0].Index).IsEqual(1);
            AssertThat(raised[0].Copy.RenderPriority).IsEqual(Engine_FadedCutouts.RaisedPriority);
            AssertThat(hair.RenderPriority).IsEqual(Engine_MdlMaterial.CutoutRenderPriority);
        }
        finally
        {
            node.Free();
        }
    }
}
