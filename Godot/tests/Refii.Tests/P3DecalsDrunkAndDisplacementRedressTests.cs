namespace Refii.Tests;

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using GdUnit4;
using Godot;
using Refii.Fx;
using static GdUnit4.Assertions;

/// <summary>
/// Headless P3.3 unit and structural tests verifying:
/// 100% host drunk fullscreen quad generation, parented Modern decal local transform math,
/// retirement of <c>RefiiHostGetEntityDisplacementParts</c> &amp; F2 <c>decal_state</c>,
/// <c>Engine_ClassicDisplacement.PumpQuads</c> gating &amp; scratch reuse,
/// and composite re-dress displacement detach/clear ordering in <c>GameEntities</c>.
/// </summary>
[TestSuite]
public sealed class P3DecalsDrunkAndDisplacementRedressTests
{
    [TestCase]
    public void ModernDrunkMath_BuildsExpectedFullscreenQuadAndClampsDegenerateSizes()
    {
        Span<Vector2> pts = stackalloc Vector2[4];
        Span<Vector2> uvs = stackalloc Vector2[4];

        Engine_ModernDrunkMath.BuildFullscreenQuad(new Vector2(1280f, 720f), new Vector2(256f, 256f), pts, uvs);
        AssertThat(pts[0]).IsEqual(new Vector2(0f, 0f));
        AssertThat(pts[1]).IsEqual(new Vector2(0f, 720f));
        AssertThat(pts[2]).IsEqual(new Vector2(1280f, 720f));
        AssertThat(pts[3]).IsEqual(new Vector2(1280f, 0f));
        AssertThat(uvs[0]).IsEqual(new Vector2(0f, 0f));
        AssertThat(uvs[1]).IsEqual(new Vector2(0f, 256f));
        AssertThat(uvs[2]).IsEqual(new Vector2(256f, 256f));
        AssertThat(uvs[3]).IsEqual(new Vector2(256f, 0f));

        Engine_ModernDrunkMath.BuildFullscreenQuad(Vector2.Zero, Vector2.Zero, pts, uvs);
        AssertThat(pts[2]).IsEqual(new Vector2(1f, 1f));
        AssertThat(uvs[2]).IsEqual(new Vector2(1f, 1f));
    }

    [TestCase]
    public void ModernDecalMath_ComputesExactParentLocalTransform()
    {
        var ownerWorld = new Transform3D(new Basis(Vector3.Up, 0.85f), new Vector3(12f, 3f, -7f));
        var worldDecal = new Transform3D(new Basis(Vector3.Right, 0.4f), new Vector3(13.5f, 3.25f, -6.1f));

        Transform3D local = Engine_ModernDecalMath.ComputeLocalDecalTransform(worldDecal, ownerWorld);
        Transform3D reconstructed = ownerWorld * local;
        AssertThat(reconstructed.Origin.DistanceTo(worldDecal.Origin) < 1e-4f).IsTrue();
        AssertThat((reconstructed.Basis * worldDecal.Basis.Inverse()).GetRotationQuaternion().AngleTo(Quaternion.Identity) < 1e-4f).IsTrue();
    }

    [TestCase]
    public void HostDrunkUnifiedDecalsAndCompositeRedress_StructuralContractsHold()
    {
        string drunkSrc = RepoSourceHelper.ReadGodotFile("src/Engine/fx/Engine_ModernDrunk.cs");
        AssertThat(drunkSrc.Contains("HostBridge.GetDrunkState", StringComparison.Ordinal)).IsTrue();

        string decalFeedSrc = RepoSourceHelper.ReadGodotFile("src/Engine/fx/Engine_DecalFeed.cs");
        AssertThat(decalFeedSrc.Contains("GetDecalStateMeta", StringComparison.Ordinal)).IsTrue();

        string modernDecalsSrc = RepoSourceHelper.ReadGodotFile("src/Engine/fx/Engine_ModernDecals.cs");
        AssertThat(modernDecalsSrc.Contains("ComputeLocalDecalTransform", StringComparison.Ordinal)).IsTrue();

        string classicDispSrc = RepoSourceHelper.ReadGodotFile("src/Engine/material/Engine_ClassicDisplacement.cs");
        AssertThat(classicDispSrc.Contains("Engine_GuestFrame.Changed", StringComparison.Ordinal)).IsTrue();

        string hostBridgeSrc = string.Concat(Array.ConvertAll(Directory.GetFiles(
            Path.Combine(RepoSourceHelper.RepoRoot, "Godot", "src", "host"),
            "HostBridge*.cs"), File.ReadAllText));
        AssertThat(hostBridgeSrc.Contains("RefiiHostGetEntityDisplacementParts", StringComparison.Ordinal)).IsFalse();

        string entitiesSrc = RepoSourceHelper.ReadGodotPartials("src/game", "GameEntities");
        int redressDetach = entitiesSrc.IndexOf("Engine_DisplacementMeshes.DetachParts(node);", StringComparison.Ordinal);
        int clearClusters = entitiesSrc.IndexOf("SetDisplacedSurfaces(node, System.UInt128.Zero);", StringComparison.Ordinal);
        int redressAttach = entitiesSrc.IndexOf("AttachDisplacementParts(rec, node, mesh);", StringComparison.Ordinal);
        int redressHidden = entitiesSrc.IndexOf("Engine_HiddenClusters.Apply(node, entity.Address);", redressAttach, StringComparison.Ordinal);
        AssertThat(redressDetach).IsGreaterEqual(0);
        AssertThat(clearClusters).IsGreater(redressDetach);
        AssertThat(redressAttach).IsGreaterEqual(0);
        AssertThat(redressHidden).IsGreater(redressAttach);

        string f2DecalStateCpp = Path.Combine(RepoSourceHelper.RepoRoot, "Fable2", "src", "vfs", "src", "core", "decal_state.cpp");
        AssertThat(File.Exists(f2DecalStateCpp)).IsFalse();
    }

    /// <summary>An owner freed with its decal still parented takes the decal's node with it: the next pump makes it
    /// again instead of placing the freed one.</summary>
    [TestCase]
    [RequireGodotRuntime]
    public void ADecalFreedWithItsOwnerIsMadeAgain()
    {
        const uint Texture = 5u;
        var root = new Node3D();
        ((SceneTree)Engine.GetMainLoop()).Root.AddChild(root);
        try
        {
            var decals = new Engine_ModernDecals();
            root.AddChild(decals);
            var feed = Private<Engine_DecalFeed>(decals, "_feed");
            Private<Engine_DecalFeed.Decal?[]>(feed, "_slots")[0] = new Engine_DecalFeed.Decal
            {
                Serial = 1u,
                Owner = 1u,
                Texture = Texture,
                Direction = new Vector3(0f, 0f, -1f),
                Half = Vector2.One,
            };
            Field(feed, "_hasSerial").SetValue(feed, true);
            Private<Dictionary<uint, (Texture2D? Texture, bool HasAlpha)>>(decals, "_textures")[Texture] =
                (new PlaceholderTexture2D(), true);

            Refii.Core.Engine_GuestFrame.Publish(0u);
            decals.Pump();
            AssertThat(decals.GetChildCount()).IsEqual(1);

            var owner = new Node3D();
            root.AddChild(owner);
            decals.GetChild(0).Reparent(owner);
            owner.Free();
            AssertThat(decals.GetChildCount()).IsEqual(0);

            decals.Pump();
            AssertThat(decals.GetChildCount()).IsEqual(1);
            AssertThat(decals.Drawn).IsEqual(1);
        }
        finally
        {
            root.Free();
        }
    }

    private static FieldInfo Field(object of, string name) =>
        of.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!;

    private static T Private<T>(object of, string name) => (T)Field(of, name).GetValue(of)!;
}
