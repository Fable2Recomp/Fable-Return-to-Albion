// refii - Fable 2 host bridge entity property, equipment, and world indicator feeds.

#include "fable2_bridge_internal.h"

using namespace refii::hostcore;
using namespace refii::fable2::bridge;

extern "C" {

/// WHICH GARMENTS ARE DYED, by the guest's own test `sub_826CAFA8`, sampled on the GUI tick for
/// what the hero wears and carries in categories 9..11 and 17..24 — one entry per ITEM INSTANCE,
/// since the dye is the instance's type-2 record. Three words per item: the item (its guest
/// address, the instance RefiiHostGetHeroInventoryItems names), its record hash, then flags —
/// bit 0 slot 1 dyed, bit 1 slot 2 dyed, bit 2 worn. Worn items are listed first, then the
/// inventory in list order. Returns the item count.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetDyeStates(uint32_t* out_words, uint32_t word_capacity) {
    return refii::vfs::SampledDyeStates(out_words, word_capacity);
}

/// One inventory item INSTANCE's dye composites, as the guest's own dye builder states them for
/// the item's dye component — [original, count | kind << 16, count x 7 layer words] per texture,
/// the words RefiiHostGetEntityTextureLayers uses. `item` is the instance's guest address, as
/// RefiiHostGetHeroInventoryItems and RefiiHostGetDyeStates name it. Empty for an item that is
/// not dyed. Returns the words written; `out_generation` moves when the layers changed.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetItemDyeLayers(uint32_t item, uint32_t* out_words,
                                                        uint32_t word_capacity,
                                                        uint32_t* out_generation) {
    return refii::vfs::StatedItemDyeLayers(item, out_words, word_capacity, out_generation);
}

/// WHAT THE WORLD MAP'S MINIMAP PAGE PLOTS FROM LIVE STATE — `sub_829ABFC0`'s inputs that are
/// not GDB: the current level's key and bounds, the dog, the primary quest's trail target, and
/// whether the primary quest is in this level.
///
///   [0]  current level key, `L+180` — the page plots the hero only when it equals the selected
///        region's key (`World_ComputeWorldLevelFnv1Key(World, "Albion", &firstLevel)`).
///   [1..4] `L+152, +156, +160, +164` — signed level bounds in metres (minX, minY, maxX, maxY);
///        the page's extent is `max(maxX − minX, maxY − minY)` and the projection divides the
///        RAW world position by it (0x829AEAE4..: `n = pos / extent; m = 240·(n − 0.5)`).
///   [5]  the dog entity: `sub_82363D38(roster)` = the weak reference at roster+192 (holder at
///        +196, entity at the holder's +0), drawn when its `+144 & 0x40` is set (`minimap11`).
///   [6]  1 when [7..9] hold a position: the trail target of the primary quest — the entity the
///        hero's component 33 weak-references at +316 (holder +320), its component 162, the
///        float4 at +32 (`sub_82551D40`). Plotted with `minimap1` when the primary quest is in
///        this level, `minimap17` (the exit) otherwise; the guest plots the same point for both.
///   [10] 1 when the primary quest's level name (`quest+132`) equals `L+172`, case-insensitive
///        (the `strcmpi` at 0x829AC...), 0 otherwise or when no quest is primary.
///   [11] the hero entity.
///   [12] how many TRAVELLING MERCHANTS follow, then their entities (`minimap10`): the page's
///        `sub_823235A0(mgr, &27, 2, out)` — list 2 of the entity manager (`*(*(party+12))+124`,
///        then `+ 12·2`: an intrusive list, node `{next, _, entity}`), each entity alive
///        (`+144 & 0x40`), of KIND 2 (`sub_822035E0(e, 2)`: the object at `e+120`, vtable slot
///        16 returns 2) and carrying component 27 (`sub_8250FD20`: bit 27 of the set at `e+36`),
///        then `sub_828738D8(comp27)`: the weak reference at comp27+16 (holder +20) alive, its
///        `+144 & 0x40` set and bit 26 of its `+36` set. The kind test is read, not called: the
///        slot's function is the two-word stub `li r3, 2; blr`.
///
/// `L = *(*(World+36)+4)`, `World = *(*(*(*(*(0x83496AB8+12)+88)+4)+8)+4)`, roster =
/// `*(*(*(*(0x83496AB8+12)+88)+4))`. Returns 1 when the level resolved; every other word is 0
/// when its chain did not.
/// O(1) tracked companion dog address from `HeroDerivedSnapshot()` without walking the minimap merchant list.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetCompanionEntity(void) {
    auto* memory = SafeKernelMemory();
    uint8_t* base = memory == nullptr ? nullptr : memory->virtual_membase();
    if (base == nullptr) {
        return 0u;
    }
    const uint32_t dog = refii::vfs::HeroDerivedSnapshot().dog_entity;
    return (dog >= 0x10000u && dog < 0xE0000000u && (GuestByteAt(base, dog + 144u) & 0x40u) != 0u)
               ? dog
               : 0u;
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetMinimapLive(uint32_t* out, uint32_t capacity) {
    constexpr uint32_t kWords = 13u;
    constexpr uint32_t kMaxMerchants = 32u;
    if (out == nullptr || capacity < kWords) {
        return 0u;
    }
    for (uint32_t i = 0; i < kWords; ++i) {
        out[i] = 0u;
    }

    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0u;
    }

    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0u;
    }

    const auto load_be32 = [base](uint32_t guest_address) { return GuestWordAt(base, guest_address); };
    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xE0000000u; };

    const uint32_t root = load_be32(refii::guest::Address(0x83496AB8u));
    const uint32_t game = plausible(root) ? load_be32(root + 12u) : 0u;
    const uint32_t holder = plausible(game) ? load_be32(game + 88u) : 0u;
    const uint32_t party = plausible(holder) ? load_be32(holder + 4u) : 0u;
    const uint32_t h = plausible(party) ? load_be32(party + 8u) : 0u;
    const uint32_t world = plausible(h) ? load_be32(h + 4u) : 0u;
    const uint32_t level_handle = plausible(world) ? load_be32(world + 36u) : 0u;
    const uint32_t level = plausible(level_handle) ? load_be32(level_handle + 4u) : 0u;
    if (!plausible(level)) {
        return 0u;
    }

    out[0] = load_be32(level + 180u);
    out[1] = load_be32(level + 152u);
    out[2] = load_be32(level + 156u);
    out[3] = load_be32(level + 160u);
    out[4] = load_be32(level + 164u);

    // The LOCAL player's dog, as the pump's dog sample found it: hero one's (players+196) or,
    // on a joiner, player two's own co-op dog.
    {
        const uint32_t dog = refii::vfs::HeroDerivedSnapshot().dog_entity;
        if (plausible(dog) && (GuestByteAt(base, dog + 144u) & 0x40u) != 0u) {
            out[5] = dog;
        }
    }

    const uint32_t hero = ResolvePlayerHero(base);
    if (!plausible(hero)) {
        return 1u;
    }
    out[11] = hero;

    const uint32_t comp33 = EntityComponent(base, hero, 33u);
    if (plausible(comp33)) {
        const uint32_t target_holder = load_be32(comp33 + 320u);
        const uint32_t target = plausible(target_holder) ? load_be32(target_holder) : 0u;
        const uint32_t comp162 = plausible(target) ? EntityComponent(base, target, 162u) : 0u;
        if (plausible(comp162)) {
            uint32_t bits[3];
            bool finite = true;
            for (uint32_t i = 0; i < 3u; ++i) {
                bits[i] = load_be32(comp162 + 32u + (4u * i));
                float f = 0.0f;
                std::memcpy(&f, &bits[i], sizeof(f));
                finite = finite && std::isfinite(f);
            }
            if (finite) {
                out[6] = 1u;
                out[7] = bits[0];
                out[8] = bits[1];
                out[9] = bits[2];
            }
        }
    }

    // The travelling merchants.
    {
        const uint32_t manager = plausible(party) ? party + 12u : 0u;
        const uint32_t inner = plausible(manager) ? load_be32(manager) : 0u;
        const uint32_t table = plausible(inner) ? load_be32(inner + 124u) : 0u;
        const uint32_t list = plausible(table) ? table + 24u : 0u;
        uint32_t node = plausible(list) ? load_be32(list) : 0u;
        const uint32_t tail = plausible(list) ? load_be32(list + 4u) : 0u;
        uint32_t count = 0u;
        for (uint32_t guard = 0; guard < 4096u && plausible(node) && count < kMaxMerchants; ++guard) {
            const uint32_t entity = load_be32(node + 8u);
            if (plausible(entity) && (GuestByteAt(base, entity + 144u) & 0x40u) != 0u) {
                // Component 27 present: bit 27 of the set at +36 (`sub_8250FD20` with &27).
                const bool has27 = (load_be32(entity + 36u) & (1u << 27)) != 0u;

                // Kind 2: `*(e+120)` -> vtable slot 16 -> `li r3, 2; blr`.
                bool kind2 = false;
                const uint32_t kind = load_be32(entity + 120u);
                const uint32_t kind_vtable = plausible(kind) ? load_be32(kind) : 0u;
                const uint32_t kind_fn = plausible(kind_vtable) ? load_be32(kind_vtable + 64u) : 0u;
                if (kind_fn >= refii::guest::Address(0x82000000u) && kind_fn < 0x83000000u) {
                    kind2 = load_be32(kind_fn) == 0x38600002u && load_be32(kind_fn + 4u) == 0x4E800020u;
                }

                if (has27 && kind2) {
                    const uint32_t comp27 = EntityComponent(base, entity, 27u);
                    const uint32_t owner_holder = plausible(comp27) ? load_be32(comp27 + 20u) : 0u;
                    const uint32_t owner = plausible(owner_holder) ? load_be32(owner_holder) : 0u;
                    if (plausible(owner) && (GuestByteAt(base, owner + 144u) & 0x40u) != 0u &&
                        (load_be32(owner + 36u) & (1u << 26)) != 0u &&
                        (kWords + count) < capacity) {
                        out[kWords + count] = entity;
                        ++count;
                    }
                }
            }

            if (node == tail) {
                break;
            }
            node = load_be32(node);
        }
        out[12] = count;
    }

    const uint32_t log = EntityComponent(base, hero, 102u);
    if (plausible(log)) {
        const uint32_t begin = load_be32(log + 16u);
        const uint32_t end = load_be32(log + 20u);
        if (plausible(begin) && end > begin && (end - begin) <= 0x10000u) {
            for (uint32_t at = begin; at + 12u <= end; at += 12u) {
                const uint32_t quest = load_be32(at + 4u);
                if (!plausible(quest) || GuestByteAt(base, quest + 20u) == 0u) {
                    continue;
                }
                const std::string quest_level = ReadGuestString(base, quest + 132u, 128u);
                const std::string here = ReadGuestString(base, level + 172u, 128u);
                if (!quest_level.empty() && quest_level.size() == here.size()) {
                    bool same = true;
                    for (std::size_t i = 0; i < here.size(); ++i) {
                        if (std::tolower(static_cast<unsigned char>(quest_level[i])) !=
                            std::tolower(static_cast<unsigned char>(here[i]))) {
                            same = false;
                            break;
                        }
                    }
                    out[10] = same ? 1u : 0u;
                }
                break;
            }
        }
    }

    return 1u;
}

/// THE BYTES OF ONE BONE MASK NODE — one per LIVE skeleton bone, 0..255, the weight the
/// overlay applies to that bone (`sub_82B7E3F8` writes `int(w*255+0.5)`, the bool setter 255
/// or 0; `sub_822A57D0` divides by 255 into the pose buffer's row2.W). Node layout
/// (`sub_82761CE8`): +28 skeleton id, +36 begin, +40 end of the byte vector. Returns the byte
/// count written (0 for a node that is not a mask or whose vector is not readable) and, when
/// asked, the skeleton id the mask was built against.
/// WHAT ANY ENTITY WEARS — RefiiHostGetWornItems for an entity other than the hero. The hider
/// the guest sends its mesh instance (`sub_82229BE0`) is built at commit time from the GDB, not
/// stored: for every record of the appearance-modifier component (id 15, the same vector the
/// hero walk reads) it merges (`sub_824C13A8`) the item's `ClustersCovered` property — or
/// `OverrideFemaleClustersCovered` when the gender component (id 12) holds 1 at +12, or the
/// `...Open...` variants when byte +61 of the component is set and the item's
/// `BodyAreasCovered` carries 0x800 — into the set of body cluster names its draw-list builder
/// (`sub_82274CE0`) skips. The host takes the worn hashes from here and the cluster names from
/// its own copy of the GDB. Writes 2 words per item: the GDB hash and a flags word (bit 0
/// female, bit 1 the component's open byte). Returns the item count; 0 on a torn walk.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetEntityWornItems(uint32_t entity, uint32_t* out_words,
                                                           uint32_t word_capacity) {
    if (out_words == nullptr || word_capacity < 2u) {
        return 0u;
    }
    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0u;
    }
    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0u;
    }
    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };
    if (!plausible(entity)) {
        return 0u;
    }
    const uint32_t appearance = EntityComponent(base, entity, 15u);
    if (appearance == 0u) {
        return 0u;
    }
    uint32_t flags = 0u;
    const uint32_t gender = EntityComponent(base, entity, 12u);
    if (gender != 0u && GuestWordAt(base, gender + 12u) == 1u) {
        flags |= 1u;
    }
    if (GuestByteAt(base, appearance + 61u) != 0u) {
        flags |= 2u;
    }
    const uint32_t begin = GuestWordAt(base, appearance + 16u);
    const uint32_t end = GuestWordAt(base, appearance + 20u);
    if (!plausible(begin) || !plausible(end) || end <= begin) {
        return 0u;
    }
    constexpr uint32_t kStride = 24u;
    const uint32_t span = end - begin;
    if ((span % kStride) != 0u || (span / kStride) > 256u) {
        return 0u;
    }
    uint32_t written = 0u;
    for (uint32_t at = begin; at < end && written + 2u <= word_capacity; at += kStride) {
        const uint32_t item = GuestWordAt(base, at);
        if (!plausible(item)) {
            continue;
        }
        const uint32_t hash = GuestWordAt(base, item + 4u);
        if (hash == 0u) {
            continue;
        }
        out_words[written++] = hash;
        out_words[written++] = flags;
    }
    if (GuestWordAt(base, appearance + 16u) != begin || GuestWordAt(base, appearance + 20u) != end) {
        return 0u;  // a push reallocated mid-walk
    }
    return written / 2u;
}

/// THE DYE ON EACH WORN ITEM, per item instance. The dye is the item's type-2 instance record
/// (`sub_823A1E18` = `sub_82764B30(item, 2)`: the extras vector at item+28..+32, stride 8,
/// elem+0 the object, matched here by its vtable `CInventoryInstanceDataDyed` 0x820C7E58, whose
/// slot 1 `sub_828EDC88` answers 2). Its words as `CInventoryInstanceDataDyed_vf5` saves them:
/// +4 Colour1 (bytes +0 blue, +1 green, +2 red, +3 alpha), +8 Brightness1, +12 Colour2,
/// +16 Brightness2. A slot is dyed by the guest's own test `sub_826CAFA8`: brightness != 0 or
/// colour != `dword_8331B158` (0x000000FF, opaque black, what the scrub `sub_826CAE08` restores).
/// Walks component 15's worn vector in the order RefiiHostGetEntityWornItems does. Writes
/// REFII_WORN_DYE_WORDS words per worn item: record hash, flags (bit 0 slot 1 dyed, bit 1 slot 2
/// dyed), colour 1, brightness 1 bits, colour 2, brightness 2 bits — a colour word packs the
/// bytes from the low end in memory order (blue | green << 8 | red << 16 | alpha << 24).
/// Returns the item count; 0 on a torn walk.
#define REFII_WORN_DYE_WORDS 6u
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetEntityWornDyes(uint32_t entity, uint32_t* out_words,
                                                          uint32_t word_capacity) {
    // `dword_8331B158` = 0x000000FF, bytes 00 00 00 FF, packed below as 0xFF000000.
    constexpr uint32_t kUndyed = 0xFF000000u;
    constexpr uint32_t kMaxExtras = 16u;
    if (out_words == nullptr || word_capacity < REFII_WORN_DYE_WORDS) {
        return 0u;
    }
    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0u;
    }
    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0u;
    }
    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };
    if (!plausible(entity)) {
        return 0u;
    }
    const uint32_t appearance = EntityComponent(base, entity, 15u);
    if (appearance == 0u) {
        return 0u;
    }
    const uint32_t dyed_vtable = refii::guest::Address(0x820C7E58u);
    const uint32_t begin = GuestWordAt(base, appearance + 16u);
    const uint32_t end = GuestWordAt(base, appearance + 20u);
    if (!plausible(begin) || !plausible(end) || end <= begin) {
        return 0u;
    }
    constexpr uint32_t kStride = 24u;
    const uint32_t span = end - begin;
    if ((span % kStride) != 0u || (span / kStride) > 256u) {
        return 0u;
    }
    // A colour word packs the four bytes in memory order from the low byte up:
    // blue | green << 8 | red << 16 | alpha << 24.
    const auto colour_of = [base](uint32_t at) {
        return static_cast<uint32_t>(GuestByteAt(base, at)) |
               (static_cast<uint32_t>(GuestByteAt(base, at + 1u)) << 8) |
               (static_cast<uint32_t>(GuestByteAt(base, at + 2u)) << 16) |
               (static_cast<uint32_t>(GuestByteAt(base, at + 3u)) << 24);
    };
    uint32_t written = 0u;
    for (uint32_t at = begin; at < end && written + REFII_WORN_DYE_WORDS <= word_capacity;
         at += kStride) {
        const uint32_t item = GuestWordAt(base, at);
        if (!plausible(item)) {
            continue;
        }
        const uint32_t hash = GuestWordAt(base, item + 4u);
        if (hash == 0u) {
            continue;
        }
        uint32_t dye = 0u;
        const uint32_t extras = GuestWordAt(base, item + 28u);
        const uint32_t extras_end = GuestWordAt(base, item + 32u);
        if (plausible(extras) && extras_end >= extras) {
            const uint32_t count = std::min((extras_end - extras) >> 3, kMaxExtras);
            for (uint32_t i = 0u; i < count && dye == 0u; ++i) {
                const uint32_t record = GuestWordAt(base, extras + 8u * i);
                if (plausible(record) && GuestWordAt(base, record) == dyed_vtable) {
                    dye = record;
                }
            }
        }
        uint32_t flags = 0u;
        uint32_t colour1 = kUndyed;
        uint32_t colour2 = kUndyed;
        uint32_t bright1 = 0u;
        uint32_t bright2 = 0u;
        if (dye != 0u) {
            colour1 = colour_of(dye + 4u);
            bright1 = GuestWordAt(base, dye + 8u);
            colour2 = colour_of(dye + 12u);
            bright2 = GuestWordAt(base, dye + 16u);
            // The test is a float compare with 0.0: +0 and -0 both read as undyed.
            if ((bright1 & 0x7FFFFFFFu) != 0u || colour1 != kUndyed) flags |= 1u;
            if ((bright2 & 0x7FFFFFFFu) != 0u || colour2 != kUndyed) flags |= 2u;
        }
        out_words[written++] = hash;
        out_words[written++] = flags;
        out_words[written++] = colour1;
        out_words[written++] = bright1;
        out_words[written++] = colour2;
        out_words[written++] = bright2;
    }
    if (GuestWordAt(base, appearance + 16u) != begin || GuestWordAt(base, appearance + 20u) != end) {
        return 0u;  // a push reallocated mid-walk
    }
    return written / REFII_WORN_DYE_WORDS;
}

/// THE SCARS ON AN ENTITY, as `CECMorph` (component 116) holds them: the vector at +20 (begin
/// +24, end +28) of 12-byte records the save names in `CECMorph_vf9` — +0 BodyArea (a mask),
/// +4 TextureMorphRecordID, +8 Permanent (byte). `sub_825B8420` draws each with the record's
/// `MorphTexture`/`ScarTextureSpec`/`ScarTextureBump` when +8 is set, the `...Fresh` ones when
/// not. Three words per scar: area, record, permanent (0/1). Returns the scar count; 0 on a torn
/// read or an entity with no morph component.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetEntityScars(uint32_t entity, uint32_t* out_words,
                                                       uint32_t word_capacity) {
    constexpr uint32_t kStride = 12u;
    if (out_words == nullptr || word_capacity < 3u) {
        return 0u;
    }
    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0u;
    }
    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0u;
    }
    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };
    if (!plausible(entity)) {
        return 0u;
    }
    const uint32_t morph = EntityComponent(base, entity, 116u);
    if (morph == 0u) {
        return 0u;
    }
    const uint32_t begin = GuestWordAt(base, morph + 24u);
    const uint32_t end = GuestWordAt(base, morph + 28u);
    if (begin == end) {
        return 0u;
    }
    if (!plausible(begin) || end < begin || ((end - begin) % kStride) != 0u ||
        (end - begin) / kStride > 64u) {
        return 0u;
    }
    uint32_t written = 0u;
    for (uint32_t at = begin; at < end && written + 3u <= word_capacity; at += kStride) {
        out_words[written++] = GuestWordAt(base, at);
        out_words[written++] = GuestWordAt(base, at + 4u);
        out_words[written++] = GuestByteAt(base, at + 8u) != 0u ? 1u : 0u;
    }
    if (GuestWordAt(base, morph + 24u) != begin || GuestWordAt(base, morph + 28u) != end) {
        return 0u;  // a push reallocated mid-read
    }
    return written / 3u;
}

/// AN ENTITY'S GENDER, as `CECGender` (component 12) states it: the enum at +12 that
/// `CECGender_vf9` saves as "Gender" and the hider `sub_824C13A8` tests (`lwz r11, 0xC(r10);
/// cmpwi cr6, r11, 1` at 0x824C152C, 1 = female). Returns the enum (1 female, 2 male), or 0 when
/// the entity has no gender component.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetEntityGender(uint32_t entity) {
    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0u;
    }
    uint8_t* base = memory->virtual_membase();
    if (base == nullptr || entity < 0x10000u || entity >= 0xC0000000u) {
        return 0u;
    }
    const uint32_t gender = EntityComponent(base, entity, 12u);
    return gender != 0u ? GuestWordAt(base, gender + 12u) : 0u;
}

/// WHAT EACH BUILT PART HIDES. The composite builder (`sub_8220DE88`, 0x8220E828..E8C0)
/// hides, on every part, the union of the cluster sets of every OTHER part whose sort layer is
/// strictly greater — a coat over a shirt, never a coat over itself. Both live on the
/// GraphicAppearanceMorph component's built vector (id 17, +0x38..+0x3C, 24-byte records):
/// model hash +0, an MSVC `std::set<LHString>` at +4 (head +8, size +12; nodes left/parent/
/// right/value/colour/isnil, the value an LHString handle whose object holds chars +0 and
/// length +4), the `ClusterSortLayer` +16 and the body-part byte +20. The guest built the
/// sets from the GDB with the wearer's gender and open state already applied
/// (`sub_8217EDE0`), so the host takes them as stated rather than re-deriving them.
/// Writes one line per part into out_text: `hash layer body name;name;...` (hash hex,
/// layer signed decimal, body 0/1), newline-separated. Returns the part count.
/// THE LIGHTING ZONE an entity's geometry is drawn in: a light lights a draw only when either
/// zone is 0 or both are equal (`sub_82AB6360`, 0x82AB6428-0x82AB644C). A CECBuilding's own
/// static geometry is in the zone of its definition hash, `entity+0x1C & 0x7FFFFFFF`, when
/// `entity+0x90 & 0x40` (StaticMesh AddToScene `sub_822370A8`, 0x82237260-0x822372B4), else 1;
/// everything else is in its renderable's zone at `+0xD0`, which `sub_822D8AA8` keeps by
/// `LightZoneMode` (+0xCC): the building under it, the owner's building, 1, or 0 for all.
/// Returns 1 (the mesh constructor's zone, `sub_82AA2658` 0x82AA26D8) for an entity with no
/// renderable.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetEntityLightZone(uint32_t entity) {
    auto* memory = SafeKernelMemory();
    uint8_t* base = memory != nullptr ? memory->virtual_membase() : nullptr;
    if (base == nullptr || entity < 0x10000u || entity >= 0xC0000000u) {
        return 1u;
    }
    constexpr uint32_t kBuilding = 67u;
    if (((GuestWordAt(base, entity + 0x24u + (kBuilding / 32u) * 4u) >> (kBuilding % 32u)) & 1u) != 0u) {
        const uint32_t building = EntityComponent(base, entity, kBuilding);
        if (building != 0u && (GuestWordAt(base, building + 0x1Cu) & (0x200u | 0x002u)) != 0u) {
            return 1u;
        }
        return (GuestByteAt(base, entity + 0x90u) & 0x40u) != 0u
            ? GuestWordAt(base, entity + 0x1Cu) & 0x7FFFFFFFu
            : 1u;
    }
    const uint32_t renderable = EntityComponent(base, entity, 3u);
    return renderable != 0u ? GuestWordAt(base, renderable + 0xD0u) : 1u;
}

/// THE ENTITY'S OWN LIGHTING ZONE, the renderable's `+0xD0` with no CECBuilding override: what
/// a light hosted on the entity lights from. `CECGraphicAppearanceLight` builds its light
/// descriptors from the renderable's zone word (`sub_825C2108` 0x825C23A4: `*(a3 + 52)` of the
/// renderable's zone block) and re-sends it through `sub_825C2060`, forcing 0 only for its own
/// IgnoreZoning byte (+126, 0x825C2074) — never the static-mesh definition-hash zone that
/// RefiiHostGetEntityLightZone reports for a CECBuilding's own geometry. Returns 1 for an entity
/// with no renderable; the IgnoreZoning answer stays with the light's record on the host side,
/// as for RefiiHostGetEntityLightZone.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetEntityOwnLightZone(uint32_t entity) {
    auto* memory = SafeKernelMemory();
    uint8_t* base = memory != nullptr ? memory->virtual_membase() : nullptr;
    if (base == nullptr || entity < 0x10000u || entity >= 0xC0000000u) {
        return 1u;
    }
    const uint32_t renderable = EntityComponent(base, entity, 3u);
    return renderable != 0u ? GuestWordAt(base, renderable + 0xD0u) : 1u;
}

/// THE STATED CLOTH DISTANCE. The renderable (component 3) holds its definition's
/// `MaxClothDistance` at +0x2C (TU1 `sub_82572438` @0x825724f4, disc `sub_825470E0` @0x8254719c).
/// The twin is built from the renderable's ten floats at +0x24: `addi r10, r30, 0x24`
/// (TU1 0x822372d4 in `sub_822370A8`, disc 0x82237314) into `sub_82A442E8`, whose loop
/// (0x82a44350) copies them to descriptor+0x3C; the animated gather copies the same ten
/// (0x82209938, `sub_82209480`). The twin's init (`sub_82AA2A68`) hands descriptor+0x3C to
/// vtable+0x60, `sub_82AA2B30` (disc `sub_82A985E8`), which stores block[1] at twin+0x124 and
/// block[2] at twin+0x128. The cloth gate `sub_821E34B0` (disc `sub_821E3070`) loads twin+0x128
/// The UIDs the guest considers DEAD — destroyed placements it will not respawn.
///
/// WHY THIS EXISTS. We draw the region's build-time copy of a placement and hide it while the
/// guest has a live entity for that record. Smash a barrel and the guest drops its entity, so
/// the copy comes back and stands where the smashed one was — a ghost. "No live entity" is not
/// "should be visible"; the missing term is the guest's own statement that the placement is
/// gone, and it keeps one.
///
/// `sub_82366088` inserts on every destroy. Verified in the disassembly, offsets measured from
/// the ENTITY and the ENTITY MANAGER respectively:
///
///   8236627c  ld   r11, 0x14(r31)   ; r31 = entity  -> the 64-bit UID, the map KEY
///   8236628c  lwz  r11, 0x84(r31)   ; LayerHash, the map VALUE
///   82366298  addi r4, r30, 0x94    ; r30 = EntityManager -> the map at +148
///
/// And the node layout from the save writer `sub_82367398`, which walks the same tree:
/// A villager's opinion of player `player` (1 or 2) by its network id: the five axes (love, fear,
/// attractiveness, morality, respect) into `out`. Player one's are the opinion component's current
/// axes (+44); player two's the set kept for them (current at block+20), or the villager's base
/// attitudes (+24) before player two has done anything there. The entity is found the guest's way,
/// in the UID map at players+136 (`sub_82264488`: {left +0, parent +4, right +8, key high +12, low
/// +16, value +20, nil byte +25}). Returns 1 when found.
REFII_HOST_ABI_EXPORT int RefiiHostGetOpinionOfUid(uint64_t uid, int player, float* out) {
    auto* memory = SafeKernelMemory();
    const uint8_t* base = memory != nullptr ? memory->virtual_membase() : nullptr;
    if (base == nullptr || out == nullptr || uid == 0u || (player != 1 && player != 2)) {
        return 0;
    }
    const auto plausible = [](uint32_t at) { return at >= 0x10000u && at < 0xC0000000u; };
    const auto word = [base](uint32_t at) { return GuestWordAt(base, at); };
    const uint32_t root = word(refii::guest::Address(0x83496AB8u));
    const uint32_t game = plausible(root) ? word(root + 12u) : 0u;
    const uint32_t manager = plausible(game) ? word(game + 88u) : 0u;
    const uint32_t cell = plausible(manager) ? word(manager + 4u) : 0u;
    const uint32_t players = plausible(cell) ? word(cell) : 0u;
    const uint32_t head = plausible(players) ? word(players + 140u) : 0u;
    if (!plausible(head)) {
        return 0;
    }
    const auto key = [&](uint32_t node) { return (static_cast<uint64_t>(word(node + 12u)) << 32) | word(node + 16u); };
    uint32_t found = head;
    uint32_t node = word(head + 4u);
    for (uint32_t steps = 0; steps < 96u && plausible(node) && GuestByteAt(base, node + 25u) == 0u; ++steps) {
        if (key(node) >= uid) {
            found = node;
            node = word(node);
        } else {
            node = word(node + 8u);
        }
    }
    if (found == head || key(found) != uid) {
        return 0;
    }
    const uint32_t entity = word(found + 20u);
    const uint32_t opinion = plausible(entity) ? EntityComponent(base, entity, 47u) : 0u;
    if (!plausible(opinion)) {
        return 0;
    }
    uint8_t two[REFII_OPINION_BLOCK_BYTES];
    const bool kept = player == 2 && refii_bridge_opinion_two_load(opinion, two) != 0;
    for (uint32_t axis = 0; axis < 5u; ++axis) {
        uint32_t raw = 0u;
        if (kept) {
            std::memcpy(&raw, two + 20u + (4u * axis), sizeof(raw));
            raw = __builtin_bswap32(raw);
        } else {
            raw = word(opinion + (player == 1 ? 44u : 24u) + (4u * axis));
        }
        std::memcpy(&out[axis], &raw, sizeof(raw));
    }
    return 1;
}

/// How many of the item definition `definition` (its GDB record hash, the game's FNV-1 of the
/// record's name) player `player`'s hero carries: the inventory component (13) list from its +16
/// sentinel, each node's item at +8 with the definition at +4 and the count at +12. -1 without the
/// hero.
REFII_HOST_ABI_EXPORT int32_t RefiiHostGetItemCount(int32_t player, uint32_t definition) {
    auto* memory = SafeKernelMemory();
    const uint8_t* base = memory != nullptr ? memory->virtual_membase() : nullptr;
    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xE0000000u; };
    const uint32_t hero = base != nullptr && (player == 1 || player == 2)
                              ? PlayerEntityForKey(base, static_cast<uint32_t>(player))
                              : 0u;
    const uint32_t inventory = plausible(hero) ? EntityComponent(base, hero, 13u) : 0u;
    if (!plausible(inventory)) {
        return -1;
    }
    const uint32_t sentinel = GuestWordAt(base, inventory + 16u);
    int32_t count = 0;
    uint32_t node = plausible(sentinel) ? GuestWordAt(base, sentinel) : 0u;
    for (uint32_t walked = 0; plausible(node) && node != sentinel && walked < 4096u; ++walked) {
        const uint32_t item = GuestWordAt(base, node + 8u);
        if (plausible(item) && GuestWordAt(base, item + 4u) == definition) {
            count += static_cast<int32_t>(GuestWordAt(base, item + 12u));
        }
        node = GuestWordAt(base, node);
    }
    return count;
}



/// The COMPONENTS one entity carries, as {id, pointer} pairs.
///
/// Which components an entity carries is a live-memory fact, and no decompile answers it. A
/// character whose component 6 holds `*(comp6 + 0x20) == 0` has no model hash there and can
/// only be drawn through the parts list on `CECGraphicAppearanceMorph` (component id 17) —
/// see RefiiHostGetEntityMorphParts — so which of the two applies has to be measured first.
///
/// This reads no offset INSIDE any component, only the list, so it depends on no layout
/// beyond the walk itself.
///
/// The walk is the entity's own component vector at `entity+0x48`..`entity+0x4C`, 8-byte
/// `{id, pointer}` pairs — the same walk `RefiiHostGetEntities` falls back to when the
/// accelerator at `entity+0x8C` is not plausible.
///
/// Writes `count * 2` words: id then pointer. Returns the number of PAIRS written, which is
/// capped at `max_pairs`; 0 means the entity has no readable component list.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetEntityComponents(uint32_t entity, uint32_t* out_pairs,
                                      uint32_t max_pairs) {
    if (out_pairs == nullptr || max_pairs == 0u) {
        return 0u;
    }

    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0u;
    }

    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0u;
    }

    const auto read32 = [base](uint32_t at) -> uint32_t { return GuestWordAt(base, at); };
    const auto plausible = [](uint32_t address) {
        return address >= 0x10000u && address < 0xC0000000u;
    };

    if (!plausible(entity)) {
        return 0u;
    }

    const uint32_t components = read32(entity + 0x48u);
    const uint32_t components_end = read32(entity + 0x4Cu);
    if (!plausible(components) || components_end <= components) {
        return 0u;
    }

    // Bounded against a torn read the same way the entity walk is: a component vector that
    // claims to be enormous is a bad pointer pair, not an entity with thousands of parts.
    const uint32_t span = components_end - components;
    if (span > 0x4000u) {
        return 0u;
    }

    uint32_t written = 0u;
    for (uint32_t at = components; at + 8u <= components_end && written < max_pairs;
         at += 8u) {
        out_pairs[written * 2u] = read32(at);
        out_pairs[(written * 2u) + 1u] = read32(at + 4u);
        ++written;
    }

    return written;
}

}  // extern "C"

namespace refii::fable2::bridge {

uint32_t Fable2FindComponent(const uint8_t* base, uint32_t entity, uint32_t component_id) {
    if (base == nullptr || entity < 0x10000u || entity >= 0xC0000000u) {
        return 0u;
    }
    return EntityComponent(base, entity, component_id);
}

}  // namespace refii::fable2::bridge
