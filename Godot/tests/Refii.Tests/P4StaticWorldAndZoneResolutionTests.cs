using System;
using System.IO;
using System.Runtime.InteropServices;
using GdUnit4;
using Godot;
using Refii.Entities;
using Refii.Host;
using static GdUnit4.Assertions;

namespace Refii.Tests;

[TestSuite]
public sealed class P4StaticWorldAndZoneResolutionTests
{
    [TestCase]
    public void StaticWorldEventAbi_Is48Bytes_AndUnpackStaticAppearancePreservesValues()
    {
        AssertThat(Marshal.SizeOf<HostBridge.StaticWorldEvent>()).IsEqual(48);

        uint alphaBits = BitConverter.SingleToUInt32Bits(0.5f);
        uint camAlphaBits = BitConverter.SingleToUInt32Bits(0.75f);
        uint scaleBits = BitConverter.SingleToUInt32Bits(1.25f);
        uint tintRgba8 = 0xFF804020u; // R=0x20, G=0x40, B=0x80, A=0xFF
        HostBridge.EntityAppearance look = Engine_StaticWorldRegistry.UnpackStaticAppearance(
            flags: 3, alphaBits, camAlphaBits, scaleBits, tintRgba8);

        AssertThat(look.Alpha).IsEqualApprox(0.5f, 1e-4f);
        AssertThat(look.CameraAlpha).IsEqualApprox(0.75f, 1e-4f);
        AssertThat(look.Scale).IsEqualApprox(1.25f, 1e-4f);
        AssertThat(look.TintLanes.X).IsEqualApprox(0x20 / 255f, 1e-3f);
        AssertThat(look.TintLanes.Y).IsEqualApprox(0x40 / 255f, 1e-3f);
        AssertThat(look.TintLanes.Z).IsEqualApprox(0x80 / 255f, 1e-3f);
        AssertThat(look.TintLanes.W).IsEqualApprox(1.0f, 1e-3f);
        AssertThat(look.Flags).IsEqual((byte)3);
    }

    [TestCase]
    public void StaticWorldRegistry_AppliesZonesAppearancePromotionsAndOverflowResync()
    {
        Engine_StaticWorldRegistry.BeginRegion("p4_test");
        try
        {
            const uint recA = 0x10010001u;
            const uint recB = 0x10010002u;
            const uint layerX = 0x20020001u;

            Engine_StaticWorldRegistry.RegisterStaticSingle(recA, node: null, layerHash: layerX);
            Engine_StaticWorldRegistry.RegisterStaticSingle(recB, node: null, layerHash: 0u);

            uint oneBits = BitConverter.SingleToUInt32Bits(1.0f);
            Engine_StaticWorldRegistry.ApplyEvents(new[]
            {
                new HostBridge.StaticWorldEvent
                {
                    Kind = (byte)HostBridge.StaticWorldEventKind.StaticZoneResolved,
                    RecordHash = recA,
                    EntityAddr = 0x42000100u,
                    Param0 = 12u,
                    Param1 = 14u,
                },
                new HostBridge.StaticWorldEvent
                {
                    Kind = (byte)HostBridge.StaticWorldEventKind.LayerStateChanged,
                    Flags = 0,
                    Param0 = layerX,
                },
            });
            AssertThat(Engine_StaticWorldRegistry.IsRecordHidden(recA)).IsTrue();

            // Overflow snapshot (ResyncBegin..ResyncDone) drops omitted hidden layerX and keeps newly stated recB highlight.
            Engine_StaticWorldRegistry.ApplyEvents(new[]
            {
                new HostBridge.StaticWorldEvent
                {
                    Kind = (byte)HostBridge.StaticWorldEventKind.ResyncBegin,
                },
                new HostBridge.StaticWorldEvent
                {
                    Kind = (byte)HostBridge.StaticWorldEventKind.StaticAppearanceChanged,
                    Flags = 1,
                    RecordHash = recB,
                    Param0 = 0xFFAA55FFu,
                    Param1 = oneBits,
                    Param2 = oneBits,
                    Param3 = oneBits,
                    Param4 = 0xFFFFFFFFu,
                },
                new HostBridge.StaticWorldEvent
                {
                    Kind = (byte)HostBridge.StaticWorldEventKind.ResyncDone,
                },
            });
            AssertThat(Engine_StaticWorldRegistry.IsRecordHidden(recA)).IsFalse();
            AssertThat(Engine_StaticWorldRegistry.GetActiveHighlight(recB)).IsEqual(0xFFAA55FFu);
        }
        finally
        {
            Engine_StaticWorldRegistry.Clear();
        }
    }

    [TestCase]
    public void RetiredTwinsAndDeadEmbreeHelpers_AreRemovedAndCoopKeysStayDynamic()
    {
        string root = RepoSourceHelper.RepoRoot;
        AssertThat(File.Exists(Path.Combine(root, "Godot", "src", "Engine", "entities", "Engine_StaticTwins.cs"))).IsFalse();

        string propsSrc = RepoSourceHelper.ReadGodotPartials("src/Engine/level/props", "Engine_LevelProps");
        string streamerSrc = RepoSourceHelper.ReadGodotPartials("src/Engine/level/props", "Engine_PropStreamer");
        AssertThat(propsSrc.Contains("StaticOccluderEligibleMetaName", StringComparison.Ordinal)).IsFalse();
        AssertThat(propsSrc.Contains("IsImmutableStaticOccluderCandidate", StringComparison.Ordinal)).IsFalse();
        AssertThat(streamerSrc.Contains("FilterOccluderPlacements", StringComparison.Ordinal)).IsFalse();

        string f3WalkSrc = RepoSourceHelper.ReadRepoFile("Fable3/src/vfs/include/core/fable3_entity_walk.h");
        AssertThat(f3WalkSrc.Contains("kCollectableComponent = 84u", StringComparison.Ordinal)).IsTrue();
        AssertThat(f3WalkSrc.Contains("collectable != 0u", StringComparison.Ordinal)).IsTrue();
    }

    [TestCase]
    public void StaticWorldRegistry_PacksOwnedRecordsAndNanPositionsForHeadlessHandles()
    {
        Engine_StaticWorldRegistry.BeginRegion("p4_pack_test");
        try
        {
            const uint recA = 0x10020001u;
            const uint recB = 0x10020002u;
            Engine_StaticWorldRegistry.RegisterStaticSingle(recA, node: null, layerHash: 0u);
            Engine_StaticWorldRegistry.RegisterStaticSingle(recB, node: null, layerHash: 0u);

            Engine_StaticWorldRegistry.PackOwnedRecordsAndPositions(out uint[] keys, out float[] positions);
            AssertThat(keys.Length).IsEqual(2);
            AssertThat(positions.Length).IsEqual(6);
            for (int i = 0; i < positions.Length; i++)
            {
                AssertThat(float.IsNaN(positions[i])).IsTrue();
            }

            Vector3 guest = new(300.19f, 69.85f, 102.01f);
            Vector3 roundTripped = Refii.Core.Engine_GuestCoords.GodotToGuest(
                Refii.Core.Engine_GuestCoords.GuestToGodot(guest));
            AssertThat(roundTripped.X).IsEqualApprox(guest.X, 1e-4f);
            AssertThat(roundTripped.Y).IsEqualApprox(guest.Y, 1e-4f);
            AssertThat(roundTripped.Z).IsEqualApprox(guest.Z, 1e-4f);
        }
        finally
        {
            Engine_StaticWorldRegistry.Clear();
        }
    }

    [TestCase]
    public void StandingScaleRelativeScaling_AvoidsDoubleScaleAndUnnecessarySwaps()
    {
        Transform3D standing25 = new(Basis.Identity.Scaled(new Vector3(2.5f, 2.5f, 2.5f)), new Vector3(1f, 2f, 3f));
        var h = new Engine_StaticWorldRegistry.StaticPropHandle(
            Node: null,
            MultiMeshSlot: 0,
            LayerHash: 0u,
            Standing: standing25,
            HiddenByGuest: false,
            BecameDynamic: false,
            StandingScale: 2.5f);

        // Guest scale matching baseline GDB scale (2.5) must leave Standing untouched (no 6.25 double-scale).
        Transform3D unchanged = Engine_StaticWorldRegistry.ComputeTargetTransform(h, 2.5f);
        AssertThat(unchanged.Basis.Column0.Length()).IsEqualApprox(2.5f, 1e-4f);

        // Live runtime scale 5.0 applies only relative factor 2.0 on top of Standing (result 5.0).
        Transform3D doubled = Engine_StaticWorldRegistry.ComputeTargetTransform(h, 5.0f);
        AssertThat(doubled.Basis.Column0.Length()).IsEqualApprox(5.0f, 1e-4f);

        // Scale-only EntityAppearance stays MultiMesh-compatible without forcing standalone swap.
        var scaledOnly = new HostBridge.EntityAppearance(
            Alpha: 1f,
            CameraAlpha: 1f,
            Scale: 2.5f,
            TintLanes: Vector4.One,
            Flags: 1);
        AssertThat(scaledOnly.IsConstructed).IsFalse();
        AssertThat(scaledOnly.HasDefaultShaderAppearance).IsTrue();
    }

    [TestCase, RequireGodotRuntime]
    public void MultiMeshSwapProxy_InheritsShadowVisibilityLighting_AndRecoversOnLateMeshStream()
    {
        Engine_StaticWorldRegistry.BeginRegion("p4_proxy_runtime_test");
        Node3D root = new();
        try
        {
            const uint recHash = 0x30030001u;
            var mm = new MultiMesh
            {
                TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                UseColors = true,
                InstanceCount = 1,
            };
            Transform3D slotTransform = new(Basis.Identity, new Vector3(4f, 5f, 6f));
            mm.SetInstanceTransform(0, slotTransform);
            mm.SetInstanceColor(0, new Color(0.25f, 0.5f, 0.75f, 0.8f));
            Refii.Level.Engine_PropShadow.RecordBuilt(mm, new[] { slotTransform });
            Refii.Level.Engine_PropShadow.RecordBuiltColors(
                mm,
                new float[]
                {
                    1f, 0f, 0f, 4f,
                    0f, 1f, 0f, 5f,
                    0f, 0f, 1f, 6f,
                    0.25f, 0.5f, 0.75f, 0.8f,
                },
                stride: 16,
                count: 1);

            var batched = new MultiMeshInstance3D
            {
                Multimesh = mm,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.On,
                VisibilityRangeBegin = 0f,
                VisibilityRangeEnd = 95f,
                VisibilityRangeEndMargin = 5f,
                VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Self,
            };
            batched.SetMeta(Refii.Lighting.Engine_LevelBakedLighting.BakeModeMetaName, 2);
            root.AddChild(batched);

            Engine_StaticWorldRegistry.RegisterStaticBatch(batched, new long[] { recHash }, null, new[] { slotTransform });

            // Event arrives BEFORE mesh finishes streaming.
            uint oneBits = BitConverter.SingleToUInt32Bits(1.0f);
            Engine_StaticWorldRegistry.ApplyEvents(new[]
            {
                new HostBridge.StaticWorldEvent
                {
                    Kind = (byte)HostBridge.StaticWorldEventKind.StaticAppearanceChanged,
                    Flags = 1,
                    RecordHash = recHash,
                    Param0 = 0xFF8800FFu,
                    Param1 = oneBits,
                    Param2 = oneBits,
                    Param3 = oneBits,
                    Param4 = 0xFFFFFFFFu,
                },
            });
            AssertThat(root.GetChildCount()).IsEqual(1);

            // Simulate late mesh arrival -> OnMultiMeshLoaded materializes proxy with lighting + range + shadow.
            mm.Mesh = new BoxMesh();
            Engine_StaticWorldRegistry.OnMultiMeshLoaded(batched);

            AssertThat(root.GetChildCount()).IsEqual(2);
            MeshInstance3D? proxy = null;
            for (int i = 0; i < root.GetChildCount(); i++)
            {
                if (root.GetChild(i) is MeshInstance3D mi && mi.Name.ToString().StartsWith("StaticSwap_", StringComparison.Ordinal))
                {
                    proxy = mi;
                    break;
                }
            }

            AssertThat(proxy).IsNotNull();
            AssertThat(proxy!.CastShadow).IsEqual(GeometryInstance3D.ShadowCastingSetting.On);
            AssertThat(proxy.VisibilityRangeEnd).IsEqualApprox(95f, 1e-4f);
            AssertThat(proxy.HasMeta(Refii.Lighting.Engine_LevelBakedLighting.ProbeMetaName)).IsTrue();
            AssertThat(proxy.HasMeta(Refii.Lighting.Engine_LevelBakedLighting.InstanceBakedAoMetaName)).IsTrue();
            AssertThat(proxy.GetMeta(Refii.Lighting.Engine_LevelBakedLighting.InstanceBakedAoMetaName).AsDouble())
                .IsEqualApprox(0.8, 1e-4);
        }
        finally
        {
            Engine_StaticWorldRegistry.Clear();
            Refii.Level.Engine_PropShadow.Forget();
            root.Free();
        }
    }
}
