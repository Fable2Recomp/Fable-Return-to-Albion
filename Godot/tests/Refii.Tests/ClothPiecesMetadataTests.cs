using System;
using GdUnit4;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// Regression guards for <see cref="Refii.Physics.Engine_ClothPieces.ForMesh"/>: composite characters
/// carry both <c>SourceVertexMapMeta</c> and composite metadata (<c>PartPathsMeta</c> /
/// <c>SurfacePartsMeta</c>), so composite lifting must run BEFORE the single-model fallback, and
/// single-model pieces must resolve the live surface material from the caller's mesh rather than
/// reusing the first mesh's cached material.
/// </summary>
[TestSuite]
public sealed class ClothPiecesMetadataTests
{
    [TestCase]
    public void ForMesh_ChecksCompositeMetadataBeforeSourceVertexMapAndResolvesLiveSingleMaterial()
    {
        string src = RepoSourceHelper.ReadGodotFile("src/Engine/physics/cloth/Engine_ClothPieces.cs");
        int forMesh = src.IndexOf("public static List<ClothPiece> ForMesh(", StringComparison.Ordinal);
        AssertThat(forMesh).IsGreater(0);

        int compositeCheck = src.IndexOf("Engine_MdlComposite.PartPathsMeta", forMesh, StringComparison.Ordinal);
        int surfacePartsCheck = src.IndexOf("Engine_MdlComposite.SurfacePartsMeta", forMesh, StringComparison.Ordinal);
        int singleCheck = src.IndexOf("Engine_MdlMesh.SourceVertexMapMeta", forMesh, StringComparison.Ordinal);

        AssertThat(compositeCheck).IsGreater(forMesh);
        AssertThat(surfacePartsCheck).IsGreater(compositeCheck);
        AssertThat(singleCheck).IsGreater(surfacePartsCheck);
        AssertThat(src.IndexOf("CompositeMaterial(piece, mesh, i, surfaceParts)", forMesh, StringComparison.Ordinal)).IsGreater(compositeCheck);
        AssertThat(src.IndexOf("mesh.SurfaceGetMaterial(piece.MaterialSurface)", singleCheck, StringComparison.Ordinal)).IsGreater(singleCheck);
    }
}
