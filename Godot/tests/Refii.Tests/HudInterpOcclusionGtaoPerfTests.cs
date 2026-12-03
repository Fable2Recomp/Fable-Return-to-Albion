namespace Refii.Tests;

using System;
using System.Collections.Generic;
using GdUnit4;
using Godot;
using Refii.Entities;
using Refii.Launcher.Core;
using Refii.Level;
using Refii.Lighting;
using Refii.Ui;
using static GdUnit4.Assertions;

/// <summary>
/// Pure-managed GdUnit4Net verification for Phase 1-5 changes (zero Godot Node instantiation):
/// HUD anchor interpolation and skew rejection, conservative inscribed BoxOccluder3D builder,
/// Issue #131 reversed-Z projection guard + GTAO CVar/searchability, reflection mask stripping,
/// ShadowProxy single-surface skip, and Config Revision 29 monotonic presets.
/// </summary>
[TestSuite]
public sealed class HudInterpOcclusionGtaoPerfTests
{
    private static (Vector3[] Verts, int[] Tris) BuildBoxMeshData(Vector3 min, Vector3 max)
    {
        var v = new Vector3[]
        {
            new(min.X, min.Y, min.Z),
            new(max.X, min.Y, min.Z),
            new(max.X, max.Y, min.Z),
            new(min.X, max.Y, min.Z),
            new(min.X, min.Y, max.Z),
            new(max.X, min.Y, max.Z),
            new(max.X, max.Y, max.Z),
            new(min.X, max.Y, max.Z),
        };
        int[] tris =
        {
            // Back (-Z)
            0, 2, 1, 0, 3, 2,
            // Front (+Z)
            4, 5, 6, 4, 6, 7,
            // Left (-X)
            0, 4, 7, 0, 7, 3,
            // Right (+X)
            1, 2, 6, 1, 6, 5,
            // Bottom (-Y)
            0, 1, 5, 0, 5, 4,
            // Top (+Y)
            3, 7, 6, 3, 6, 2,
        };
        return (v, tris);
    }

    private static (Vector3[] Verts, int[] Tris) CombineBoxes(params (Vector3 Min, Vector3 Max)[] boxes)
    {
        var verts = new List<Vector3>();
        var tris = new List<int>();
        foreach ((Vector3 bMin, Vector3 bMax) in boxes)
        {
            (Vector3[] bv, int[] bt) = BuildBoxMeshData(bMin, bMax);
            int offset = verts.Count;
            verts.AddRange(bv);
            foreach (int idx in bt)
            {
                tris.Add(offset + idx);
            }
        }
        return (verts.ToArray(), tris.ToArray());
    }

    [TestCase]
    public void HudAnchorTrackerRejectsTickSkewAndInterpolatesOffsets()
    {
        // When entity moved on XZ between previous (10,0,5) and stated (10.35,0,5),
        // an anchor matching previous tick selects prevStatedWorld.
        Vector3 prevStated = new(10.0f, 0.0f, 5.0f);
        Vector3 currStated = new(10.35f, 0.0f, 5.0f);
        Vector3 skewedAnchor = new(10.0f, 2.2f, 5.0f);
        Vector3 matched = Engine_HudAnchorTracker.ResolveSkewMatchedOrigin(skewedAnchor, currStated, prevStated);
        AssertThat(matched.IsEqualApprox(prevStated)).IsTrue();

        Vector3 freshAnchor = new(10.35f, 2.2f, 5.0f);
        Vector3 matchedCurr = Engine_HudAnchorTracker.ResolveSkewMatchedOrigin(freshAnchor, currStated, prevStated);
        AssertThat(matchedCurr.IsEqualApprox(currStated)).IsTrue();

        // SmoothTowards snaps non-finite current and approaches target monotonically.
        AssertThat(Engine_HudAnchorTracker.SmoothTowards(float.NaN, 0.8f, 0.016f, 18f)).IsEqual(0.8f);
        float mid = Engine_HudAnchorTracker.SmoothTowards(0.0f, 1.0f, 1f / 60f, 18f);
        AssertThat(mid).IsGreater(0.1f);
        AssertThat(mid).IsLess(0.9f);

        // Entity-bound ResolveWorldPosition absorbs tick skew in relative offset and adds drawnWorld.
        var tracker = new Engine_HudAnchorTracker();
        Vector3 guestAnchor = new(-10.0f, 5.0f, 2.0f); // -> Godot (10.0, 2.0, 5.0)
        Vector3 result = tracker.ResolveWorldPosition(
            key: 123u,
            guestAnchor: guestAnchor,
            entity: 456u,
            guestTick: 10u,
            nowUsec: 1_000_000UL,
            drawTick: 10.0,
            frameId: 1UL,
            resolveBasis: (uint _, out Vector3 drawn, out Vector3 stated, out Vector3 prev) =>
            {
                drawn = new Vector3(10.18f, 0.0f, 5.0f);
                stated = new Vector3(10.35f, 0.0f, 5.0f);
                prev = new Vector3(10.0f, 0.0f, 5.0f);
                return true;
            });
        AssertThat(result.IsEqualApprox(new Vector3(10.18f, 2.0f, 5.0f))).IsTrue();
        AssertThat(tracker.ActiveCount).IsEqual(1);

        tracker.PruneStale(2UL);
        AssertThat(tracker.ActiveCount).IsEqual(0);
    }

    [TestCase]
    public void ClassifyPropAndInscribedBoxesHandleSolidCutoutLWallAndHollowFrame()
    {
        var rockAabb = new Aabb(Vector3.Zero, new Vector3(3.0f, 2.5f, 2.0f));
        AssertThat(Engine_BuildingOccluders.ClassifyProp(
            "art/props/boulder_01.mdl", rockAabb, Transform3D.Identity, isFoliage: false, swaysInWind: false))
            .IsEqual(Engine_BuildingOccluders.OccluderKind.ConservativeBoxOrSlabs);

        AssertThat(Engine_BuildingOccluders.ClassifyProp(
            "art/props/grass_patch.mdl", rockAabb, Transform3D.Identity, isFoliage: true, swaysInWind: false))
            .IsEqual(Engine_BuildingOccluders.OccluderKind.None);

        AssertThat(Engine_BuildingOccluders.ClassifyProp(
            "art/props/stained_glass_window.mdl", rockAabb, Transform3D.Identity, isFoliage: false, swaysInWind: false))
            .IsEqual(Engine_BuildingOccluders.OccluderKind.None);

        AssertThat(Engine_BuildingOccluders.ClassifyProp(
            "art/buildings/bw/exterior.mdl", rockAabb, Transform3D.Identity, isFoliage: false, swaysInWind: false))
            .IsEqual(Engine_BuildingOccluders.OccluderKind.ArchitectureMesh);

        // Scaled small rock (1.5m * 2.0 = 3.0m) becomes eligible!
        var smallRock = new Aabb(Vector3.Zero, new Vector3(1.5f, 1.5f, 1.5f));
        var scaledXform = new Transform3D(Basis.FromScale(new Vector3(2f, 2f, 2f)), Vector3.Zero);
        AssertThat(Engine_BuildingOccluders.ClassifyProp(
            "art/props/rock_small.mdl", smallRock, scaledXform, isFoliage: false, swaysInWind: false))
            .IsEqual(Engine_BuildingOccluders.OccluderKind.ConservativeBoxOrSlabs);

        // 1. Solid 4x4x4 cube -> 1 inscribed box strictly inside [0,4]^3.
        (Vector3[] cubeV, int[] cubeT) = BuildBoxMeshData(Vector3.Zero, new Vector3(4f, 4f, 4f));
        Aabb[] cubeBoxes = Engine_BuildingOccluders.BuildConservativeInscribedBoxes(cubeV, cubeT);
        AssertThat(cubeBoxes.Length).IsEqual(1);
        AssertThat(cubeBoxes[0].Position.X).IsGreater(0.04f);
        AssertThat(cubeBoxes[0].End.X).IsLess(3.96f);

        // 2. Wall (X:[0,8], Y:[0,4], Z:[0,1]) with central window hole (X:[2,6], Y:[1,3]).
        // Solid frame consists of left pillar [0..2], right pillar [6..8], lintel [2..6, 3..4], sill [2..6, 0..1].
        (Vector3[] winV, int[] winT) = CombineBoxes(
            (new Vector3(0f, 0f, 0f), new Vector3(2f, 4f, 1f)),
            (new Vector3(6f, 0f, 0f), new Vector3(8f, 4f, 1f)),
            (new Vector3(2f, 0f, 0f), new Vector3(6f, 1f, 1f)),
            (new Vector3(2f, 3f, 0f), new Vector3(6f, 4f, 1f)));
        Aabb[] winBoxes = Engine_BuildingOccluders.BuildConservativeInscribedBoxes(winV, winT, maxBoxes: 3);
        var windowOpening = new Aabb(new Vector3(2.2f, 1.2f, 0.1f), new Vector3(3.6f, 1.6f, 0.8f));
        foreach (Aabb b in winBoxes)
        {
            AssertThat(b.Intersects(windowOpening)).IsFalse();
        }

        // 3. L-shaped solid wall -> 2 boxes.
        (Vector3[] lV, int[] lT) = CombineBoxes(
            (new Vector3(0f, 0f, 0f), new Vector3(6f, 4f, 1f)),
            (new Vector3(0f, 0f, 1f), new Vector3(1f, 4f, 6f)));
        Aabb[] lBoxes = Engine_BuildingOccluders.BuildConservativeInscribedBoxes(lV, lT, maxBoxes: 3);
        AssertThat(lBoxes.Length).IsGreaterEqual(2);

        // 4. Thin 0.15m hollow frame -> 0 boxes (rejected by thickness < 0.25m).
        (Vector3[] frameV, int[] frameT) = CombineBoxes(
            (new Vector3(0f, 0f, 0f), new Vector3(0.15f, 3f, 0.15f)),
            (new Vector3(2.85f, 0f, 0f), new Vector3(3f, 3f, 0.15f)),
            (new Vector3(0.15f, 0f, 0f), new Vector3(2.85f, 0.15f, 0.15f)),
            (new Vector3(0.15f, 2.85f, 0f), new Vector3(2.85f, 3f, 0.15f)));
        Aabb[] frameBoxes = Engine_BuildingOccluders.BuildConservativeInscribedBoxes(frameV, frameT, maxBoxes: 3);
        AssertThat(frameBoxes.Length).IsEqual(0);
    }

    [TestCase]
    public void EnsureReversedZeroToOneConvertsOpenGlAndPreservesReversedZ()
    {
        float near = 0.05f;
        float far = 200f;

        // Godot reversed-Z [0,1] perspective projection stays identical.
        Projection reversedZ = Projection.CreatePerspective(70f, 16f / 9f, near, far, false);
        // Flip back to reversed-Z form if CreatePerspective produced standard [0,1] or [-1,1]; construct explicitly:
        float qRev = near / (far - near);
        float wRev = (far * near) / (far - near);
        var revProj = new Projection(
            new Vector4(1f, 0f, 0f, 0f),
            new Vector4(0f, 1f, 0f, 0f),
            new Vector4(0f, 0f, qRev, -1f),
            new Vector4(0f, 0f, wRev, 0f));
        Projection outRev = Engine_ScreenSpaceAoEffect.EnsureReversedZeroToOne(in revProj);
        AssertThat(outRev.Z.Z).IsEqualApprox(qRev, 1e-6f);
        AssertThat(outRev.W.Z).IsEqualApprox(wRev, 1e-6f);

        // OpenGL [-1,1] projection (Z.Z < 0, W.Z < 0, Z.W == -1) converts to reversed-Z [0,1].
        float qGl = -(far + near) / (far - near);
        float wGl = -(2f * far * near) / (far - near);
        var glProj = new Projection(
            new Vector4(1f, 0f, 0f, 0f),
            new Vector4(0f, 1f, 0f, 0f),
            new Vector4(0f, 0f, qGl, -1f),
            new Vector4(0f, 0f, wGl, 0f));
        Projection converted = Engine_ScreenSpaceAoEffect.EnsureReversedZeroToOne(in glProj);
        AssertThat(converted.Z.Z).IsEqualApprox(qRev, 1e-5f);
        AssertThat(converted.W.Z).IsEqualApprox(wRev, 1e-5f);
        AssertThat(reversedZ.Determinant()).IsNotZero();
    }

    [TestCase]
    public void ScreenSpaceAoCVarShadowProxySkipAndReflectionMaskWork()
    {
        // screen_space_ao registration & searchability via "gtao" and "ssao".
        AssertThat(RuntimeCVarSet.TryGet("screen_space_ao", out RuntimeCVarDefinition? ssaoDef)).IsTrue();
        AssertThat(ssaoDef!.DefaultValue).IsEqual("true");
        SettingPresentation meta = SettingMetadata.Classify(ssaoDef);
        AssertThat(meta.Tab).IsEqual(SettingsTab.Graphics);
        AssertThat(meta.HandledByLightingModal).IsTrue();
        AssertThat(meta.Label.Contains("GTAO", StringComparison.OrdinalIgnoreCase)).IsTrue();
        AssertThat(meta.Label.Contains("SSAO", StringComparison.OrdinalIgnoreCase)).IsTrue();

        // Engine_ShadowProxy single-surface unrecorded merge skip.
        AssertThat(Engine_ShadowProxy.ShouldSkipUnrecordedMerge(1, UInt128.Zero, always: false)).IsTrue();
        AssertThat(Engine_ShadowProxy.ShouldSkipUnrecordedMerge(3, (UInt128.One << 1) | (UInt128.One << 2), always: false)).IsTrue();
        AssertThat(Engine_ShadowProxy.ShouldSkipUnrecordedMerge(2, UInt128.Zero, always: false)).IsFalse();
        AssertThat(Engine_ShadowProxy.ShouldSkipUnrecordedMerge(1, UInt128.Zero, always: true)).IsFalse();

        // Engine_LightZones.Zoned strips reflection mask when indoors.
        bool prevActive = Engine_LightZones.Active;
        bool prevInterior = Engine_LightingFrame.CurrentInterior;
        try
        {
            Engine_LightZones.Active = true;
            Engine_LightingFrame.CurrentInterior = false;
            uint indoorZone = 0x8000_0001u;
            uint inputLayers = Engine_ReflectionLayer.ReflectedLayers;
            uint zoned = Engine_LightZones.Zoned(inputLayers, indoorZone);
            AssertThat((zoned & Engine_ReflectionLayer.Mask) == 0u).IsTrue();
            AssertThat((zoned & Engine_LightZones.IndoorMask) != 0u).IsTrue();
        }
        finally
        {
            Engine_LightZones.Active = prevActive;
            Engine_LightingFrame.CurrentInterior = prevInterior;
        }
    }

    [TestCase]
    public void Revision29PresetsScaleMonotonicallyAcrossForwardTiers()
    {
        IReadOnlyDictionary<string, string> ultraLow = GraphicsPresets.Values(GraphicsPresets.UltraLow, SettingMetadata.DesktopForwardPlus)!;
        IReadOnlyDictionary<string, string> low = GraphicsPresets.Values(GraphicsPresets.Low, SettingMetadata.DesktopForwardPlus)!;
        IReadOnlyDictionary<string, string> balanced = GraphicsPresets.Values(GraphicsPresets.Balanced, SettingMetadata.DesktopForwardPlus)!;
        IReadOnlyDictionary<string, string> high = GraphicsPresets.Values(GraphicsPresets.High, SettingMetadata.DesktopForwardPlus)!;
        IReadOnlyDictionary<string, string> ultra = GraphicsPresets.Values(GraphicsPresets.Ultra, SettingMetadata.DesktopForwardPlus)!;

        AssertThat(int.Parse(ultraLow["anisotropic_filtering"])).IsLessEqual(int.Parse(low["anisotropic_filtering"]));
        AssertThat(int.Parse(low["anisotropic_filtering"])).IsLessEqual(int.Parse(balanced["anisotropic_filtering"]));
        AssertThat(int.Parse(balanced["anisotropic_filtering"])).IsLessEqual(int.Parse(high["anisotropic_filtering"]));
        AssertThat(int.Parse(high["anisotropic_filtering"])).IsLessEqual(int.Parse(ultra["anisotropic_filtering"]));

        AssertThat(int.Parse(ultraLow["placed_light_limit"])).IsLess(int.Parse(low["placed_light_limit"]));
        AssertThat(int.Parse(low["placed_light_limit"])).IsLess(int.Parse(balanced["placed_light_limit"]));
        AssertThat(int.Parse(balanced["placed_light_limit"])).IsLess(int.Parse(high["placed_light_limit"]));
        AssertThat(ultra["placed_light_limit"]).IsEqual("0");

        AssertThat(balanced["debanding"]).IsEqual("true");
        AssertThat(high["debanding"]).IsEqual("true");
        AssertThat(ultra["debanding"]).IsEqual("true");
    }
}
