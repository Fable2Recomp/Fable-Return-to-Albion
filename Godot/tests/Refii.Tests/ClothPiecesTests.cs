using System;
using System.Collections.Generic;
using GdUnit4;
using Godot;
using Refii.Entities;
using Refii.Models;
using Refii.Physics;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>Checks how cloth blocks join to standalone models and layered outfits.</summary>
[TestSuite]
public sealed class ClothPiecesTests
{
    /// <summary>A standalone model gets its cloth from its own source map.</summary>
    [TestCase]
    [RequireGodotRuntime]
    public void StandaloneClothKeepsItsOwnSurfaceAndBoneIndices()
    {
        using ArrayMesh model = MakePart("cape", "cape_hinge", 2);
        // The prop streamer also sets PartPathsMeta on single-model meshes.
        model.SetMeta(Engine_MdlComposite.PartPathsMeta, new[] { "cape.mdl" });
        ClothPiece original = Cape(model);

        List<ClothPiece> pieces = Engine_ClothPieces.ForMesh(
            new[] { "cape.mdl" }, model,
            _ => throw new InvalidOperationException("A standalone model needs no part lookup"),
            (path, mesh) =>
            {
                AssertThat(path).IsEqual("cape.mdl");
                AssertThat(mesh).IsSame(model);
                return new[] { original };
            });

        AssertThat(pieces.Count).IsEqual(1);
        AssertThat(pieces[0]).IsSame(original);
    }

    /// <summary>Attaching cloth hides only its own surface, even after an absent input part.</summary>
    [TestCase(false)]
    [TestCase(true)]
    [RequireGodotRuntime]
    public void CompositeClothLeavesBootsVisibleAndUsesTheUnionRig(bool missingPart)
    {
        using ArrayMesh boots = MakePart("boots", "ankle", 1);
        using ArrayMesh cape = MakePart("cape", "cape_hinge", 2);
        Mesh? Resolve(string path) => path switch
        {
            "boots.mdl" => boots,
            "cape.mdl" => cape,
            _ => null,
        };
        string[] paths = missingPart ? new[] { "boots.mdl", "missing.mdl", "cape.mdl" }
            : new[] { "boots.mdl", "cape.mdl" };
        using ArrayMesh composite = Engine_MdlComposite.Build(paths, Resolve, out int resolved, out int missing)!;
        AssertThat(resolved).IsEqual(2);
        AssertThat(missing).IsEqual(missingPart ? 1 : 0);
        AssertThat(composite.HasMeta(Engine_MdlMesh.SourceVertexMapMeta)).IsTrue();

        using var material = new StandardMaterial3D();
        composite.SurfaceSetMaterial(2, material);
        ClothPiece original = Cape(cape);
        List<ClothPiece> pieces = Engine_ClothPieces.ForMesh(
            paths, composite, path => Resolve(path) as ArrayMesh,
            (path, mesh) =>
            {
                AssertThat(mesh).IsSame(path == "boots.mdl" ? boots : cape);
                return path == "cape.mdl" ? new[] { original } : Array.Empty<ClothPiece>();
            });

        AssertThat(pieces.Count).IsEqual(1);
        AssertThat(pieces[0].HiddenSurfaces).IsEqual(UInt128.One << 2);
        AssertThat(pieces[0].BoneRemap[1]).IsEqual(2);
        AssertThat(pieces[0].Material).IsSame(material);

        ClothPatch patch = ClothPatch.Capture(pieces)!;
        using ArrayMesh cloth = patch.Built;
        bool variants = Engine_BodyVariants.Enabled;
        Engine_BodyVariants.Enabled = true;
        var body = new MeshInstance3D { Mesh = composite };
        try
        {
            Engine_HiddenClusters.SetClothSurfaces(body, patch.DrivenMask);
            AssertThat(body.Mesh!.GetSurfaceCount()).IsEqual(2);
            AssertThat(((ArrayMesh)body.Mesh).SurfaceGetName(0)).IsEqual("boots0");
            AssertThat(((ArrayMesh)body.Mesh).SurfaceGetName(1)).IsEqual("cape0");
            Engine_HiddenClusters.SetClothSurfaces(body, UInt128.Zero);
            AssertThat(body.Mesh).IsSame(composite);
        }
        finally
        {
            Engine_HiddenClusters.SetClothSurfaces(body, UInt128.Zero);
            body.Free();
            Engine_BodyVariants.Enabled = variants;
        }
    }

    private static ClothPiece Cape(ArrayMesh part) => new()
    {
        ModelPath = "cape.mdl",
        Material = part.SurfaceGetMaterial(1),
        MaterialSurface = 1,
        HiddenSurfaces = UInt128.One << 1,
        BoneRemap = new[] { 0, 1 },
        Asset = new ClothAsset
        {
            BindPos = new[]
            {
                new PhysVec4(0, 0, 0, 1),
                new PhysVec4(1, 0, 0, 1),
                new PhysVec4(0, 1, 0, 1),
            },
            Indices = new ushort[] { 0, 1, 2 },
        },
    };

    private static ArrayMesh MakePart(string name, string joint, int surfaces)
    {
        var part = new ArrayMesh();
        var sourceMap = new int[surfaces * 3];
        for (int surface = 0; surface < surfaces; surface++)
        {
            var arrays = new Godot.Collections.Array();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = new[] { Vector3.Zero, Vector3.Right, Vector3.Up };
            arrays[(int)Mesh.ArrayType.Index] = new[] { 0, 1, 2 };
            arrays[(int)Mesh.ArrayType.Bones] = new[] { 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0 };
            arrays[(int)Mesh.ArrayType.Weights] = new[] { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f };
            Engine_MdlSurfaceArrays.Add(part, Mesh.PrimitiveType.Triangles, arrays, null);
            part.SurfaceSetName(surface, name + surface);
            for (int vertex = 0; vertex < 3; vertex++)
            {
                sourceMap[(surface * 3) + vertex] = (surface * 3) + vertex;
            }
        }

        float[] identity = { 0, 0, 0, 1, 0, 0, 0, 1, 1, 1, 0 };
        var rest = new float[2 * Engine_MdlMesh.BoneRestStride];
        identity.CopyTo(rest, 0);
        identity.CopyTo(rest, Engine_MdlMesh.BoneRestStride);
        part.SetMeta(Engine_MdlMesh.BoneNamesMeta, new[] { "root", joint });
        part.SetMeta(Engine_MdlMesh.BoneParentsMeta, new[] { -1, 0 });
        part.SetMeta(Engine_MdlMesh.BoneRestMeta, rest);
        part.SetMeta(Engine_MdlMesh.SourceVertexMapMeta, sourceMap);
        part.SetMeta(Engine_MdlMesh.SourceVertexTotalMeta, sourceMap.Length);
        return part;
    }
}
