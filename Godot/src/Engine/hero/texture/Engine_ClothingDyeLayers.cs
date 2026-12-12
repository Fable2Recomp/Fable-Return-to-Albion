using System;
using System.Collections.Generic;
using Refii.Core;
using Refii.Gdb;
using Refii.Host;

namespace Refii.Hero;

/// <summary>One clothing dye slot as stored on a guest item's <c>CInventoryInstanceDataDyed</c>.</summary>
public readonly record struct ClothingSlotDye(byte Red, byte Green, byte Blue, float Brightness);

/// <summary>One item's record hash and its two dye slots (null when that slot is undyed).</summary>
public readonly record struct ClothingDyeState(uint RecordHash, ClothingSlotDye? Primary, ClothingSlotDye? Secondary);

/// <summary>One GDB dye texture block (<c>DyeTextures</c>, <c>DyeTextures_2</c>, or open override).</summary>
public readonly record struct DyeBlock(uint OriginalTexture, uint Layer1, uint Layer2, uint LayerDetail);

/// <summary>Resolved dye texture blocks and <c>BodyAreasCovered</c> bitmask for one item record.</summary>
public readonly record struct ClothingDyeSpec(
    uint BodyAreasCovered,
    DyeBlock? Primary,
    DyeBlock? Secondary,
    DyeBlock? OpenPrimary,
    DyeBlock? OpenSecondary);

/// <summary>
/// Host-driven builder of Fable 2 clothing dye texture composites. Reads the item definition's
/// <c>AppearanceModifierComponent</c> (<c>DyeTextures</c>, <c>DyeTextures_2</c>,
/// <c>OverrideOpenDyeTextures</c>, <c>OverrideOpenDyeTextures_2</c>, <c>BodyAreasCovered</c>)
/// once per record from GDB and produces exact <see cref="HostBridge.GuestTextureComposite"/> records
/// without calling into the guest.
/// </summary>
public static class Engine_ClothingDyeLayers
{
    private const uint BodyAreaMaskCoatOpen = 0x800u;
    private const int BitmaskWalkDepth = 64;

    private static readonly uint FieldAppearanceModifier = Engine_GameHash.Fnv1("AppearanceModifierComponent");
    private static readonly uint FieldBodyAreasCovered = Engine_GameHash.Fnv1("BodyAreasCovered");
    private static readonly uint FieldDyeTextures = Engine_GameHash.Fnv1("DyeTextures");
    private static readonly uint FieldDyeTextures2 = Engine_GameHash.Fnv1("DyeTextures_2");
    private static readonly uint FieldOverrideOpenDyeTextures = Engine_GameHash.Fnv1("OverrideOpenDyeTextures");
    private static readonly uint FieldOverrideOpenDyeTextures2 = Engine_GameHash.Fnv1("OverrideOpenDyeTextures_2");
    private static readonly uint FieldOriginalTexture = Engine_GameHash.Fnv1("OriginalTexture");
    private static readonly uint FieldLayer1 = Engine_GameHash.Fnv1("Layer1");
    private static readonly uint FieldLayer2 = Engine_GameHash.Fnv1("Layer2");
    private static readonly uint FieldLayerDetail = Engine_GameHash.Fnv1("LayerDetail");

    private static readonly object SpecLock = new();
    private static GdbMulti? _cachedMulti;
    private static readonly Dictionary<uint, ClothingDyeSpec?> SpecCache = new();

    /// <summary>Clears cached GDB dye specs (normally unnecessary; reference change on <see cref="GdbMulti"/> auto-invalidates).</summary>
    public static void Invalidate()
    {
        lock (SpecLock)
        {
            _cachedMulti = null;
            SpecCache.Clear();
        }
    }

    /// <summary>Packs RGB into the big-endian <c>B, G, R, A</c> word expected by <c>Engine_HeroTextureMorph.Colourise</c>.</summary>
    public static uint PackTint(ClothingSlotDye dye) =>
        ((uint)dye.Blue << 24) | ((uint)dye.Green << 16) | ((uint)dye.Red << 8) | 0xFFu;

    /// <summary>True when a GDB texture hash is populated (neither zero nor FNV-1 empty string <see cref="GdbHash.Null"/>).</summary>
    public static bool IsValidTexture(uint hash) => hash != 0u && hash != GdbHash.Null;

    /// <summary>Looks up and caches an item record's dye texture specification from the active GDB (or catalog).</summary>
    public static ClothingDyeSpec? SpecFor(uint recordHash, GdbMulti? gdb = null)
    {
        if (recordHash == 0u || recordHash == GdbHash.Null)
        {
            return null;
        }

        GdbMulti? multi = gdb ?? Engine_GameGdb.Database ?? Engine_GdbCatalog.All;
        if (multi is null)
        {
            return null;
        }

        lock (SpecLock)
        {
            if (!ReferenceEquals(multi, _cachedMulti))
            {
                _cachedMulti = multi;
                SpecCache.Clear();
            }

            if (SpecCache.TryGetValue(recordHash, out ClothingDyeSpec? cached))
            {
                return cached;
            }
        }

        ClothingDyeSpec? resolved = ResolveSpec(multi, recordHash);
        lock (SpecLock)
        {
            if (ReferenceEquals(multi, _cachedMulti))
            {
                SpecCache[recordHash] = resolved;
            }
        }

        return resolved;
    }

    /// <summary>Builds the texture composites for one item instance from GDB and its live dye state.</summary>
    public static HostBridge.GuestTextureComposite[] BuildForItem(
        uint recordHash,
        ClothingSlotDye? primary,
        ClothingSlotDye? secondary,
        bool isOpen,
        GdbMulti? gdb = null)
    {
        if (primary is null && secondary is null)
        {
            return Array.Empty<HostBridge.GuestTextureComposite>();
        }

        ClothingDyeSpec? spec = SpecFor(recordHash, gdb);
        if (spec is null)
        {
            return Array.Empty<HostBridge.GuestTextureComposite>();
        }

        return BuildForItem(spec.Value, primary, secondary, isOpen);
    }

    /// <summary>Builds the texture composites for an already-resolved <see cref="ClothingDyeSpec"/>.</summary>
    public static HostBridge.GuestTextureComposite[] BuildForItem(
        ClothingDyeSpec spec,
        ClothingSlotDye? primary,
        ClothingSlotDye? secondary,
        bool isOpen)
    {
        if (primary is null && secondary is null)
        {
            return Array.Empty<HostBridge.GuestTextureComposite>();
        }

        bool useOpen = isOpen &&
                       (spec.BodyAreasCovered & BodyAreaMaskCoatOpen) != 0u &&
                       spec.OpenPrimary is { } openFirst &&
                       IsValidTexture(openFirst.OriginalTexture);

        DyeBlock? first = useOpen ? spec.OpenPrimary : spec.Primary;
        DyeBlock? second = useOpen ? spec.OpenSecondary : spec.Secondary;

        bool hasFirst = first is { } b1 && IsValidTexture(b1.OriginalTexture);
        bool hasSecond = second is { } b2 && IsValidTexture(b2.OriginalTexture);
        if (!hasFirst && !hasSecond)
        {
            return Array.Empty<HostBridge.GuestTextureComposite>();
        }

        var output = new List<HostBridge.GuestTextureComposite>(2);
        if (hasFirst && hasSecond && first!.Value.OriginalTexture == second!.Value.OriginalTexture)
        {
            AddComposite(output, first.Value, second.Value, primary, secondary);
        }
        else
        {
            if (hasFirst)
            {
                AddComposite(output, first!.Value, null, primary, secondary);
            }
            if (hasSecond)
            {
                AddComposite(output, second!.Value, null, primary, secondary);
            }
        }

        return output.Count == 0 ? Array.Empty<HostBridge.GuestTextureComposite>() : output.ToArray();
    }

    /// <summary>
    /// Merges host-computed worn clothing dye composites onto an entity's guest texture composites.
    /// Matching non-overlay, non-wildcard composites are replaced by the host's authoritative dye
    /// composites; stale guest dye composites for explicitly undyed (e.g. scrubbed) worn items
    /// are dropped; unmatched guest composites (skins, tattoos, scars, hair, overlays, wildcards)
    /// are preserved.
    /// </summary>
    public static HostBridge.GuestTextureComposite[] MergeWornDyes(
        HostBridge.GuestTextureComposite[] guestLayers,
        IReadOnlyList<ClothingDyeState> wornDyes,
        bool isOpen,
        GdbMulti? gdb = null)
    {
        if (wornDyes.Count == 0)
        {
            return guestLayers;
        }

        List<HostBridge.GuestTextureComposite>? hostComposites = null;
        HashSet<uint>? scrubbedOriginals = null;
        List<DyeBlock>? scrubbedBlocks = null;

        for (int i = 0; i < wornDyes.Count; i++)
        {
            ClothingDyeState state = wornDyes[i];
            if (state.Primary is null && state.Secondary is null)
            {
                if (guestLayers.Length > 0 && SpecFor(state.RecordHash, gdb) is { } undyedSpec)
                {
                    CollectSpecBlocks(undyedSpec, ref scrubbedOriginals, ref scrubbedBlocks);
                }
                continue;
            }

            HostBridge.GuestTextureComposite[] built =
                BuildForItem(state.RecordHash, state.Primary, state.Secondary, isOpen, gdb);
            if (built.Length == 0)
            {
                continue;
            }

            hostComposites ??= new List<HostBridge.GuestTextureComposite>(built.Length * 2);
            for (int j = 0; j < built.Length; j++)
            {
                int existing = FindOriginal(hostComposites, built[j].Original);
                if (existing >= 0)
                {
                    hostComposites[existing] = built[j];
                }
                else
                {
                    hostComposites.Add(built[j]);
                }
            }
        }

        bool hasHost = hostComposites is { Count: > 0 };
        bool hasScrubCandidate = scrubbedOriginals is not null && guestLayers.Length > 0;
        if (!hasHost && !hasScrubCandidate)
        {
            return guestLayers;
        }

        bool anyScrubbed = false;
        if (!hasHost)
        {
            for (int i = 0; i < guestLayers.Length; i++)
            {
                if (IsStaleUndyedComposite(guestLayers[i], scrubbedOriginals!, scrubbedBlocks!))
                {
                    anyScrubbed = true;
                    break;
                }
            }
            if (!anyScrubbed)
            {
                return guestLayers;
            }
        }

        int extra = hasHost ? hostComposites!.Count : 0;
        var merged = new List<HostBridge.GuestTextureComposite>(guestLayers.Length + extra);
        bool[]? replaced = hasHost ? new bool[hostComposites!.Count] : null;

        for (int i = 0; i < guestLayers.Length; i++)
        {
            HostBridge.GuestTextureComposite guest = guestLayers[i];
            if (!guest.Overlay && !guest.Wildcard)
            {
                int match = hasHost ? FindOriginal(hostComposites!, guest.Original) : -1;
                if (match >= 0)
                {
                    if (!replaced![match])
                    {
                        merged.Add(hostComposites![match]);
                        replaced[match] = true;
                    }
                    continue;
                }

                if (hasScrubCandidate && IsStaleUndyedComposite(guest, scrubbedOriginals!, scrubbedBlocks!))
                {
                    continue;
                }
            }

            merged.Add(guest);
        }

        if (hasHost)
        {
            for (int i = 0; i < hostComposites!.Count; i++)
            {
                if (!replaced![i])
                {
                    merged.Add(hostComposites[i]);
                }
            }
        }

        return merged.ToArray();
    }

    private static void CollectSpecBlocks(
        ClothingDyeSpec spec, ref HashSet<uint>? originals, ref List<DyeBlock>? blocks)
    {
        AddBlock(spec.Primary, ref originals, ref blocks);
        AddBlock(spec.Secondary, ref originals, ref blocks);
        AddBlock(spec.OpenPrimary, ref originals, ref blocks);
        AddBlock(spec.OpenSecondary, ref originals, ref blocks);

        static void AddBlock(DyeBlock? maybe, ref HashSet<uint>? originals, ref List<DyeBlock>? blocks)
        {
            if (maybe is { } b && IsValidTexture(b.OriginalTexture))
            {
                originals ??= new HashSet<uint>();
                blocks ??= new List<DyeBlock>(4);
                originals.Add(b.OriginalTexture);
                blocks.Add(b);
            }
        }
    }

    private static bool IsStaleUndyedComposite(
        HostBridge.GuestTextureComposite guest, HashSet<uint> originals, List<DyeBlock> blocks)
    {
        if (guest.Overlay || guest.Wildcard || !originals.Contains(guest.Original))
        {
            return false;
        }

        for (int i = 0; i < blocks.Count; i++)
        {
            DyeBlock b = blocks[i];
            if (b.OriginalTexture != guest.Original)
            {
                continue;
            }

            bool allDyeLayers = guest.Layers.Length > 0;
            for (int j = 0; j < guest.Layers.Length; j++)
            {
                uint tex = guest.Layers[j].Texture;
                if (tex != b.OriginalTexture && tex != b.Layer1 && tex != b.Layer2 && tex != b.LayerDetail)
                {
                    allDyeLayers = false;
                    break;
                }
            }
            if (allDyeLayers)
            {
                return true;
            }
        }

        return false;
    }

    private static int FindOriginal(List<HostBridge.GuestTextureComposite> list, uint original)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Original == original)
            {
                return i;
            }
        }

        return -1;
    }

    private static void AddComposite(
        List<HostBridge.GuestTextureComposite> output,
        DyeBlock block,
        DyeBlock? extraBlock,
        ClothingSlotDye? primary,
        ClothingSlotDye? secondary)
    {
        bool singleSlot = (primary is not null) ^ (secondary is not null);
        var layers = new List<HostBridge.GuestTextureLayer>(8)
        {
            // Base layer (mode 0, opaque).
            new(block.OriginalTexture, 0, 1f, false, 0xFFFFFFFFu, 0f),
        };

        if (singleSlot)
        {
            // Guest layer 9: preserves base shading beneath a single dyed slot.
            layers.Add(new(block.OriginalTexture, 1, 1f, false, 0xFFFFFFFFu, 0f));
        }

        AppendBlockLayers(layers, block, primary, secondary);
        if (extraBlock is { } extra)
        {
            AppendBlockLayers(layers, extra, primary, secondary);
        }

        // Only emit if at least one dye or detail layer sits atop the base; otherwise nothing to composite.
        int minLayers = singleSlot ? 2 : 1;
        if (layers.Count > minLayers)
        {
            output.Add(new HostBridge.GuestTextureComposite(
                block.OriginalTexture, layers.ToArray(), Overlay: false, Wildcard: false));
        }
    }

    private static void AppendBlockLayers(
        List<HostBridge.GuestTextureLayer> layers,
        DyeBlock block,
        ClothingSlotDye? primary,
        ClothingSlotDye? secondary)
    {
        if (primary is { } p && IsValidTexture(block.Layer1))
        {
            layers.Add(new(block.Layer1, 1, 1f, true, PackTint(p), p.Brightness));
        }

        if (secondary is { } s && IsValidTexture(block.Layer2))
        {
            layers.Add(new(block.Layer2, 1, 1f, true, PackTint(s), s.Brightness));
        }

        if (IsValidTexture(block.LayerDetail))
        {
            layers.Add(new(block.LayerDetail, 1, 1f, false, 0xFFFFFFFFu, 0f));
        }
    }

    private static ClothingDyeSpec? ResolveSpec(GdbMulti multi, uint recordHash)
    {
        if (!multi.TryLookup(recordHash, out GdbCursor cursor))
        {
            return null;
        }

        GdbCursor modifier = cursor;
        if (multi.TryFindInherited(
                cursor, FieldAppearanceModifier, (int)GdbFieldType.Reference,
                out _, out uint modRef, out _) &&
            IsRef(modRef) && multi.TryLookup(modRef, out GdbCursor modCursor))
        {
            modifier = modCursor;
        }

        uint areas = 0u;
        if (multi.TryFindInherited(
                modifier, FieldBodyAreasCovered, (int)GdbFieldType.Reference,
                out _, out uint areasRef, out _) &&
            IsRef(areasRef))
        {
            areas = CollectBitmask(multi, areasRef);
        }

        DyeBlock? primary = ReadDyeBlock(multi, modifier, FieldDyeTextures);
        DyeBlock? secondary = ReadDyeBlock(multi, modifier, FieldDyeTextures2);
        DyeBlock? openPrimary = ReadDyeBlock(multi, modifier, FieldOverrideOpenDyeTextures);
        DyeBlock? openSecondary = ReadDyeBlock(multi, modifier, FieldOverrideOpenDyeTextures2);

        if (primary is null && secondary is null && openPrimary is null && openSecondary is null)
        {
            return null;
        }

        return new ClothingDyeSpec(areas, primary, secondary, openPrimary, openSecondary);
    }

    private static DyeBlock? ReadDyeBlock(GdbMulti multi, GdbCursor modifier, uint fieldHash)
    {
        if (!multi.TryFindInherited(
                modifier, fieldHash, (int)GdbFieldType.Reference,
                out _, out uint blockRef, out _) ||
            !IsRef(blockRef) || !multi.TryLookup(blockRef, out GdbCursor block))
        {
            return null;
        }

        uint original = ReadTexHash(multi, block, FieldOriginalTexture);
        uint layer1 = ReadTexHash(multi, block, FieldLayer1);
        uint layer2 = ReadTexHash(multi, block, FieldLayer2);
        uint detail = ReadTexHash(multi, block, FieldLayerDetail);

        if (!IsValidTexture(original) && !IsValidTexture(layer1) &&
            !IsValidTexture(layer2) && !IsValidTexture(detail))
        {
            return null;
        }

        return new DyeBlock(original, layer1, layer2, detail);
    }

    private static uint ReadTexHash(GdbMulti multi, GdbCursor block, uint fieldHash)
    {
        if (!multi.TryFindInherited(block, fieldHash, -1, out _, out uint value, out GdbFieldType type))
        {
            return 0u;
        }

        return type is GdbFieldType.String or GdbFieldType.ResourceReference or GdbFieldType.Enum
            ? (IsValidTexture(value) ? value : 0u)
            : 0u;
    }

    private static uint CollectBitmask(GdbMulti multi, uint listHash)
    {
        if (!multi.TryLookup(listHash, out GdbCursor walk))
        {
            return 0u;
        }

        uint mask = 0u;
        var inherited = new HashSet<uint>();
        var visited = new HashSet<uint>();

        for (int depth = 0; depth < BitmaskWalkDepth; depth++)
        {
            var local = new List<uint>();
            foreach ((uint hash, GdbFieldType type, uint raw) in walk.View.RawFields(walk.Record))
            {
                if (hash == GdbView.HashParent || inherited.Contains(hash))
                {
                    continue;
                }

                local.Add(hash);
                if (type == GdbFieldType.Enum)
                {
                    mask |= raw;
                }
            }

            foreach (uint hash in local)
            {
                inherited.Add(hash);
            }

            if (!walk.View.TryFindLocalRaw(walk.Record, GdbView.HashParent, (int)GdbFieldType.Reference, out uint parent, out _) ||
                !IsRef(parent) || !visited.Add(parent) || !multi.TryLookup(parent, out walk))
            {
                break;
            }
        }

        return mask;
    }

    private static bool IsRef(uint value) => value != 0u && value != GdbHash.Null;
}
