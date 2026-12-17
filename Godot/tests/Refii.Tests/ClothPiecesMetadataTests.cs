using System;
using GdUnit4;
using Refii.Entities;
using Refii.Level;
using Refii.Models;
using Refii.Physics;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// Regression guards and headless unit tests for explicit cloth provenance binding, composite
/// part-slot alignment (shared across cloth and fur), header-only streaming-stub retry/caching
/// policies, hidden-cluster mesh-swap resets, and Hi-Z / Freeze View cloth visibility.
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
        AssertThat(src.IndexOf("CompositeMaterial(piece, mesh, slot, surfaceParts)", forMesh, StringComparison.Ordinal)).IsGreater(compositeCheck);
        AssertThat(src.IndexOf("mesh.SurfaceGetMaterial(piece.MaterialSurface)", singleCheck, StringComparison.Ordinal)).IsGreater(singleCheck);
    }

    [TestCase]
    public void TryBindRecordSurfaces_CompositeWithSkippedLeadingPart_BindsExactPartSlotNotBody()
    {
        // Input slots: [slot 0 = missing/stub, slot 1 = Hobbe_Caster body (surfaces 0..1), slot 2 = Hobbe_Caster_Outfit_01 (surfaces 2..4)]
        int[] partSlots = { 1, 2 };
        int resolvedClothPartIndex = 1; // dense index of Hobbe_Caster_Outfit_01 in PartPathsMeta
        int slot = Engine_CompositePolicy.ResolvePartSlot(resolvedClothPartIndex, partSlots);
        AssertThat(slot).IsEqual(2);

        int[] surfaceParts = { 1, 1, 2, 2, 2 };
        int[] surfaceClothRecords = { -1, -1, -1, 1, 1 };
        int[] vertexCounts = { 800, 120, 40, 90, 260 };

        bool bound = Engine_ClothPieces.TryBindRecordSurfaces(
            surfaceClothRecords,
            surfaceParts,
            slot,
            targetClothRecord: 1,
            vertexCounts,
            out UInt128 hidden,
            out int materialSurface);

        AssertThat(bound).IsTrue();
        // Only surfaces 3 and 4 (bits 3 and 4) belong to slot 2 / cloth record 1; body surfaces 0..1 must remain untouched.
        AssertThat(hidden).IsEqual((UInt128.One << 3) | (UInt128.One << 4));
        AssertThat(materialSurface).IsEqual(4);
    }

    [TestCase]
    public void TryBindRecordSurfaces_SkippedBareSurfaceAndDuplicatePaths_BindsExactClothRecord()
    {
        // Duplicate part paths in slots 0 and 2, with a dropped bare surface inside slot 0.
        int[] partSlots = { 0, 1, 2 };
        int[] surfaceParts = { 0, 1, 2, 2 };
        int[] surfaceClothRecords = { 0, -1, -1, 0 };
        int[] vertexCounts = { 150, 500, 110, 220 };

        int slot0 = Engine_CompositePolicy.ResolvePartSlot(0, partSlots);
        int slot2 = Engine_CompositePolicy.ResolvePartSlot(2, partSlots);

        AssertThat(Engine_ClothPieces.TryBindRecordSurfaces(
            surfaceClothRecords, surfaceParts, slot0, targetClothRecord: 0, vertexCounts,
            out UInt128 hidden0, out int mat0)).IsTrue();
        AssertThat(hidden0).IsEqual(UInt128.One << 0);
        AssertThat(mat0).IsEqual(0);

        AssertThat(Engine_ClothPieces.TryBindRecordSurfaces(
            surfaceClothRecords, surfaceParts, slot2, targetClothRecord: 0, vertexCounts,
            out UInt128 hidden2, out int mat2)).IsTrue();
        AssertThat(hidden2).IsEqual(UInt128.One << 3);
        AssertThat(mat2).IsEqual(3);
    }

    [TestCase]
    public void TryBindRecordSurfaces_SingleModel_BindsWithoutSourceVertexMap()
    {
        int[] surfaceClothRecords = { -1, 2, 2, 4 };
        int[] vertexCounts = { 900, 140, 320, 80 };

        bool bound = Engine_ClothPieces.TryBindRecordSurfaces(
            surfaceClothRecords,
            ReadOnlySpan<int>.Empty,
            targetPartSlot: -1,
            targetClothRecord: 2,
            vertexCounts,
            out UInt128 hidden,
            out int materialSurface);

        AssertThat(bound).IsTrue();
        AssertThat(hidden).IsEqual((UInt128.One << 1) | (UInt128.One << 2));
        AssertThat(materialSurface).IsEqual(2);

        bool missing = Engine_ClothPieces.TryBindRecordSurfaces(
            surfaceClothRecords,
            ReadOnlySpan<int>.Empty,
            targetPartSlot: -1,
            targetClothRecord: 3,
            vertexCounts,
            out UInt128 hiddenMissing,
            out int matMissing);

        AssertThat(missing).IsFalse();
        AssertThat(hiddenMissing).IsEqual(UInt128.Zero);
        AssertThat(matMissing).IsEqual(-1);
    }

    [TestCase]
    public void ResolvePartSlot_MapsDensePartIndexToSparseSlotForClothAndFur()
    {
        int[] sparseSlots = { 1, 3, 4 };
        AssertThat(Engine_CompositePolicy.ResolvePartSlot(0, sparseSlots)).IsEqual(1);
        AssertThat(Engine_CompositePolicy.ResolvePartSlot(1, sparseSlots)).IsEqual(3);
        AssertThat(Engine_CompositePolicy.ResolvePartSlot(2, sparseSlots)).IsEqual(4);
        AssertThat(Engine_CompositePolicy.ResolvePartSlot(5, sparseSlots)).IsEqual(5);
        AssertThat(Engine_CompositePolicy.ResolvePartSlot(2, ReadOnlySpan<int>.Empty)).IsEqual(2);
    }

    [TestCase]
    public void PropStreamer_HeaderOnlyFailure_IsNotLockedOutInsideGate()
    {
        AssertThat(Engine_PropStreamer.ShouldReturnCachedFailure(hasFailure: true, isHeaderOnly: true)).IsFalse();
        AssertThat(Engine_PropStreamer.ShouldReturnCachedFailure(hasFailure: true, isHeaderOnly: false)).IsTrue();
        AssertThat(Engine_PropStreamer.ShouldReturnCachedFailure(hasFailure: false, isHeaderOnly: false)).IsFalse();

        string src = RepoSourceHelper.ReadGodotFile("src/Engine/level/props/Engine_PropStreamer.cs");
        int resolveStart = src.IndexOf("public static ArrayMesh? Resolve(", StringComparison.Ordinal);
        int resolveEnd = src.IndexOf("private static bool PreferLowPrefetchConcurrency", resolveStart, StringComparison.Ordinal);
        AssertThat(resolveStart).IsGreater(0);
        AssertThat(resolveEnd).IsGreater(resolveStart);

        int firstCheck = src.IndexOf("ShouldReturnCachedFailure(", resolveStart, StringComparison.Ordinal);
        int secondCheck = src.IndexOf("ShouldReturnCachedFailure(", firstCheck + 1, StringComparison.Ordinal);
        AssertThat(firstCheck).IsGreater(resolveStart);
        AssertThat(secondCheck).IsGreater(firstCheck);
        AssertThat(secondCheck).IsLess(resolveEnd);
    }

    [TestCase]
    public void CompositePolicy_HeaderOnlyStubOrUnresolvedParts_NotPermanentlyCached()
    {
        AssertThat(Engine_CompositePolicy.ShouldCacheCompositeBuild(
            hasError: false, missingParts: 0, hasHeaderOnlyStub: false, hasUnresolvedParts: false)).IsTrue();
        AssertThat(Engine_CompositePolicy.ShouldCacheCompositeBuild(
            hasError: false, missingParts: 1, hasHeaderOnlyStub: false, hasUnresolvedParts: false)).IsTrue();
        AssertThat(Engine_CompositePolicy.ShouldCacheCompositeBuild(
            hasError: false, missingParts: 1, hasHeaderOnlyStub: true, hasUnresolvedParts: false)).IsFalse();
        AssertThat(Engine_CompositePolicy.ShouldCacheCompositeBuild(
            hasError: false, missingParts: 1, hasHeaderOnlyStub: false, hasUnresolvedParts: true)).IsFalse();
        AssertThat(Engine_CompositePolicy.ShouldCacheCompositeBuild(
            hasError: true, missingParts: 0, hasHeaderOnlyStub: false, hasUnresolvedParts: false)).IsFalse();

        AssertThat(Engine_CompositePolicy.ShouldPromoteProvisionalComposite(0, 3)).IsFalse();
        AssertThat(Engine_CompositePolicy.ShouldPromoteProvisionalComposite(2, 3)).IsFalse();
        AssertThat(Engine_CompositePolicy.ShouldPromoteProvisionalComposite(3, 3)).IsTrue();
    }

    [TestCase]
    public void HiddenClusters_MeshSwap_ResetsStaleClusterBitsBeforePresent()
    {
        AssertThat(Engine_HiddenClusters.ShouldResetStateForMeshSwap(0ul, 42ul)).IsFalse();
        AssertThat(Engine_HiddenClusters.ShouldResetStateForMeshSwap(42ul, 42ul)).IsFalse();
        AssertThat(Engine_HiddenClusters.ShouldResetStateForMeshSwap(41ul, 42ul)).IsTrue();
    }

    [TestCase]
    public void ClothBody_Attach_InitializesVisibilityFromParentForFreezeViewHiZ()
    {
        string src = RepoSourceHelper.ReadGodotFile("src/Engine/physics/cloth/Engine_ClothBody.cs");
        int attachStart = src.IndexOf("public static Engine_ClothBody? Attach(", StringComparison.Ordinal);
        int attachEnd = src.IndexOf("public static void Detach(", attachStart, StringComparison.Ordinal);
        AssertThat(attachStart).IsGreater(0);
        AssertThat(attachEnd).IsGreater(attachStart);

        int initVisible = src.IndexOf("Visible = node.IsVisibleInTree()", attachStart, StringComparison.Ordinal);
        AssertThat(initVisible).IsGreater(attachStart);
        AssertThat(initVisible).IsLess(attachEnd);
        AssertThat(src.Contains("GetFrustum()", StringComparison.Ordinal)).IsFalse();
        AssertThat(src.IndexOf("Engine_VisibilityOracle.Unregister(_clothVisibilitySlot)", StringComparison.Ordinal)).IsGreater(0);
    }
}
