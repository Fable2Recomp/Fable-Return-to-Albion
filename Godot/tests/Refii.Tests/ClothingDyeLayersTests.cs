using System;
using GdUnit4;
using Refii.Core;
using Refii.Gdb;
using Refii.Hero;
using Refii.Host;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// Headless tests for <see cref="Engine_ClothingDyeLayers"/>: GDB resolution via
/// <see cref="GdbPatchDatabase"/>, layer emission (single-slot base copy vs dual-slot, open-coat
/// override, <c>GdbHash.Null</c> filtering), big-endian tint packing, and <c>MergeWornDyes</c>.
/// </summary>
[TestSuite]
public sealed class ClothingDyeLayersTests
{
    private const uint OrigClosed = 0x10000001u;
    private const uint OrigClosed2 = 0x10000002u;
    private const uint OrigOpen = 0x20000001u;
    private const uint L1 = 0x30000001u;
    private const uint L2 = 0x30000002u;
    private const uint LD = 0x30000003u;
    private const uint OpenL1 = 0x40000001u;

    [TestCase]
    public void PackTint_MatchesHeroTextureMorphBigEndianOrder()
    {
        uint packed = Engine_ClothingDyeLayers.PackTint(new ClothingSlotDye(Red: 0xAA, Green: 0xBB, Blue: 0xCC, Brightness: 0.25f));
        AssertThat(packed).IsEqual(0xCCBBAAFFu);
    }

    [TestCase]
    public void BuildForItem_EmitsExactLayersForSingleDualAndOpenStates()
    {
        var spec = new ClothingDyeSpec(
            BodyAreasCovered: 0x800u,
            Primary: new DyeBlock(OrigClosed, L1, L2, LD),
            Secondary: new DyeBlock(OrigClosed2, L1, GdbHash.Null, GdbHash.Null),
            OpenPrimary: new DyeBlock(OrigOpen, OpenL1, L2, GdbHash.Null),
            OpenSecondary: null);

        var primary = new ClothingSlotDye(0x10, 0x20, 0x30, 0.5f);
        var secondary = new ClothingSlotDye(0x40, 0x50, 0x60, -0.25f);

        // Undyed -> empty
        AssertThat(Engine_ClothingDyeLayers.BuildForItem(spec, null, null, isOpen: false).Length).IsEqual(0);

        // Primary only -> includes Layer 9 base copy
        HostBridge.GuestTextureComposite[] pOnly =
            Engine_ClothingDyeLayers.BuildForItem(spec, primary, null, isOpen: false);
        AssertThat(pOnly.Length).IsEqual(2);
        AssertThat(pOnly[0].Original).IsEqual(OrigClosed);
        AssertThat(pOnly[0].Layers.Length).IsEqual(4); // Orig(0), OrigCopy(1), L1(1), Detail(1)
        AssertThat(pOnly[0].Layers[0]).IsEqual(new HostBridge.GuestTextureLayer(OrigClosed, 0, 1f, false, 0xFFFFFFFFu, 0f));
        AssertThat(pOnly[0].Layers[1]).IsEqual(new HostBridge.GuestTextureLayer(OrigClosed, 1, 1f, false, 0xFFFFFFFFu, 0f));
        AssertThat(pOnly[0].Layers[2]).IsEqual(new HostBridge.GuestTextureLayer(L1, 1, 1f, true, 0x302010FFu, 0.5f));
        AssertThat(pOnly[0].Layers[3]).IsEqual(new HostBridge.GuestTextureLayer(LD, 1, 1f, false, 0xFFFFFFFFu, 0f));

        // Dual slots -> no Layer 9 base copy; secondary block with empty Layer2 is skipped when only secondary dyed, kept when primary dyed
        HostBridge.GuestTextureComposite[] dual =
            Engine_ClothingDyeLayers.BuildForItem(spec, primary, secondary, isOpen: false);
        AssertThat(dual.Length).IsEqual(2);
        AssertThat(dual[0].Layers.Length).IsEqual(4); // Orig(0), L1(1), L2(1), Detail(1)
        AssertThat(dual[0].Layers[1].Tint).IsEqual(0x302010FFu);
        AssertThat(dual[0].Layers[2].Tint).IsEqual(0x605040FFu);
        AssertThat(dual[0].Layers[2].Brightness).IsEqual(-0.25f);

        // Open coat -> uses OverrideOpenDyeTextures when isOpen=true & bit 0x800 set
        HostBridge.GuestTextureComposite[] open =
            Engine_ClothingDyeLayers.BuildForItem(spec, primary, null, isOpen: true);
        AssertThat(open.Length).IsEqual(1);
        AssertThat(open[0].Original).IsEqual(OrigOpen);
        AssertThat(open[0].Layers[2].Texture).IsEqual(OpenL1);

        // Closed coat or missing 0x800 bit keeps normal DyeTextures even when OpenPrimary exists
        var noOpenBit = spec with { BodyAreasCovered = 0x10u };
        HostBridge.GuestTextureComposite[] closedBit =
            Engine_ClothingDyeLayers.BuildForItem(noOpenBit, primary, null, isOpen: true);
        AssertThat(closedBit[0].Original).IsEqual(OrigClosed);

        // Empty OverrideOpenDyeTextures.OriginalTexture (GdbHash.Null) falls back to DyeTextures
        var nullOpen = spec with { OpenPrimary = new DyeBlock(GdbHash.Null, OpenL1, GdbHash.Null, GdbHash.Null) };
        HostBridge.GuestTextureComposite[] fallback =
            Engine_ClothingDyeLayers.BuildForItem(nullOpen, primary, null, isOpen: true);
        AssertThat(fallback[0].Original).IsEqual(OrigClosed);
    }

    [TestCase]
    public void SpecForAndMergeWornDyes_ResolveFromGdbAndMergeCleanly()
    {
        GdbMulti gdb = BuildTestClothingGdb(
            itemHash: 0xAA000001u,
            areasMask: 0x800u,
            primaryOrig: OrigClosed,
            openOrig: OrigOpen);

        ClothingDyeSpec? spec = Engine_ClothingDyeLayers.SpecFor(0xAA000001u, gdb);
        AssertThat(spec.HasValue).IsTrue();
        AssertThat(spec!.Value.BodyAreasCovered).IsEqual(0x800u);
        AssertThat(spec.Value.Primary!.Value.OriginalTexture).IsEqual(OrigClosed);
        AssertThat(spec.Value.Primary!.Value.Layer2).IsEqual(0u); // GdbHash.Null normalized to 0
        AssertThat(spec.Value.OpenPrimary!.Value.OriginalTexture).IsEqual(OrigOpen);

        var overlay = new HostBridge.GuestTextureComposite(
            OrigClosed,
            new[] { new HostBridge.GuestTextureLayer(0x77770001u, 1, 0.4f, false, 0u, 0f) },
            Overlay: true, Wildcard: false);
        var skin = new HostBridge.GuestTextureComposite(
            0x55550001u,
            new[] { new HostBridge.GuestTextureLayer(0x55550002u, 1, 1f, false, 0u, 0f) },
            Overlay: false, Wildcard: false);
        var guestWithStaleCoat = new[]
        {
            skin,
            overlay,
            new HostBridge.GuestTextureComposite(
                OrigClosed,
                new[]
                {
                    new HostBridge.GuestTextureLayer(OrigClosed, 0, 1f, false, 0xFFFFFFFFu, 0f),
                    new HostBridge.GuestTextureLayer(L1, 1, 1f, true, 0x112233FFu, 0f),
                },
                Overlay: false, Wildcard: false),
        };

        // 1. Dyed coat replaces stale composite while keeping skin & overlay intact.
        var dyed = Engine_ClothingDyeLayers.MergeWornDyes(
            guestWithStaleCoat,
            new[] { new ClothingDyeState(0xAA000001u, new ClothingSlotDye(255, 0, 0, 0.1f), null) },
            isOpen: false,
            gdb);
        AssertThat(dyed.Length).IsEqual(3);
        AssertThat(dyed[0]).IsEqual(skin);
        AssertThat(dyed[1]).IsEqual(overlay);
        AssertThat(dyed[2].Layers[2].Tint).IsEqual(0x0000FFFFu);

        // 2. Scrubbed (undyed) coat drops stale dye composite without touching skin or overlay.
        var scrubbed = Engine_ClothingDyeLayers.MergeWornDyes(
            guestWithStaleCoat,
            new[] { new ClothingDyeState(0xAA000001u, null, null) },
            isOpen: false,
            gdb);
        AssertThat(scrubbed.Length).IsEqual(2);
        AssertThat(scrubbed[0]).IsEqual(skin);
        AssertThat(scrubbed[1]).IsEqual(overlay);

        // 3. No stale composites & undyed item returns the exact guest array reference (zero allocation).
        var cleanGuest = new[] { skin, overlay };
        var passthrough = Engine_ClothingDyeLayers.MergeWornDyes(
            cleanGuest,
            new[] { new ClothingDyeState(0xAA000001u, null, null) },
            isOpen: false,
            gdb);
        AssertThat(ReferenceEquals(passthrough, cleanGuest)).IsTrue();
    }

    private static GdbMulti BuildTestClothingGdb(
        uint itemHash, uint areasMask, uint primaryOrig, uint openOrig)
    {
        var db = new GdbPatchDatabase();

        uint modHash = itemHash + 1u;
        uint areasHash = itemHash + 2u;
        uint dyeHash = itemHash + 3u;
        uint openHash = itemHash + 4u;

        var item = new GdbPatchEntry(itemHash, 0x01);
        item.Properties.Add(new GdbPatchProperty(
            Engine_GameHash.Fnv1("AppearanceModifierComponent"), GdbFieldType.Reference, modHash));
        db.Entries.Add(item);

        var mod = new GdbPatchEntry(modHash, 0x01);
        mod.Properties.Add(new GdbPatchProperty(
            Engine_GameHash.Fnv1("BodyAreasCovered"), GdbFieldType.Reference, areasHash));
        mod.Properties.Add(new GdbPatchProperty(
            Engine_GameHash.Fnv1("DyeTextures"), GdbFieldType.Reference, dyeHash));
        mod.Properties.Add(new GdbPatchProperty(
            Engine_GameHash.Fnv1("OverrideOpenDyeTextures"), GdbFieldType.Reference, openHash));
        db.Entries.Add(mod);

        var areas = new GdbPatchEntry(areasHash, 0x01);
        areas.Properties.Add(new GdbPatchProperty(0xA8329560u, GdbFieldType.Enum, areasMask));
        db.Entries.Add(areas);

        var dye = new GdbPatchEntry(dyeHash, 0x01);
        dye.Properties.Add(new GdbPatchProperty(Engine_GameHash.Fnv1("OriginalTexture"), GdbFieldType.String, primaryOrig));
        dye.Properties.Add(new GdbPatchProperty(Engine_GameHash.Fnv1("Layer1"), GdbFieldType.String, L1));
        dye.Properties.Add(new GdbPatchProperty(Engine_GameHash.Fnv1("Layer2"), GdbFieldType.String, GdbHash.Null));
        dye.Properties.Add(new GdbPatchProperty(Engine_GameHash.Fnv1("LayerDetail"), GdbFieldType.String, LD));
        db.Entries.Add(dye);

        var open = new GdbPatchEntry(openHash, 0x01);
        open.Properties.Add(new GdbPatchProperty(Engine_GameHash.Fnv1("OriginalTexture"), GdbFieldType.String, openOrig));
        open.Properties.Add(new GdbPatchProperty(Engine_GameHash.Fnv1("Layer1"), GdbFieldType.String, OpenL1));
        db.Entries.Add(open);

        return GdbMulti.Build(new[] { GdbWriter.Serialize(db) });
    }
}
