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
}
