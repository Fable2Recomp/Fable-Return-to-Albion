#include "fable2_bridge_internal.h"

using namespace refii::hostcore;
using namespace refii::fable2::bridge;

namespace {

bool RefiiRegionHasActiveStop(const uint8_t* base, uint32_t region) {
    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };

    // Both vectors are pairs, stride 8 (`sub_82518380`): the outer walk is `v8 += 2` on an
    // `int**` (0x82518478) ending at `*(region+20)`, the inner `v11 += 2` on an `int*`
    // (0x82518468) ending at `level+12`. Only the first word of each pair is an entry.
    const uint32_t levels = GuestWordAt(base, region + 16u);
    const uint32_t levelsEnd = GuestWordAt(base, region + 20u);
    if (!plausible(levels) || !plausible(levelsEnd) || levelsEnd < levels ||
        ((levelsEnd - levels) % 8u) != 0u || ((levelsEnd - levels) / 8u) > 256u) {
        return false;
    }

    for (uint32_t levelSlot = levels; levelSlot < levelsEnd; levelSlot += 8u) {
        const uint32_t level = GuestWordAt(base, levelSlot);
        if (!plausible(level)) {
            continue;
        }

        const uint32_t stops = GuestWordAt(base, level + 8u);
        const uint32_t stopsEnd = GuestWordAt(base, level + 12u);
        if (!plausible(stops) || !plausible(stopsEnd) || stopsEnd < stops ||
            ((stopsEnd - stops) % 8u) != 0u || ((stopsEnd - stops) / 8u) > 256u) {
            continue;
        }

        for (uint32_t stopSlot = stops; stopSlot < stopsEnd; stopSlot += 8u) {
            const uint32_t stop = GuestWordAt(base, stopSlot);
            if (plausible(stop) && GuestByteAt(base, stop) != 0u &&
                !ReadGuestString(base, stop + 8u).empty()) {
                return true;
            }
        }
    }

    return false;
}


}  // namespace

extern "C" {


/// The hero's VITALS, as pure reads: the component data the C++ screen managers spawn their
/// rows from. Every field is a single aligned load in the guest, which is what makes it safe
/// to read from Godot's thread. From the accessors' own bytes:
///
///     GetHealth      0x829495D0  C0 23 00 14  lfs f1, 0x14(r3) ; blr
///     GetBaseHealth  0x828BF918  C0 23 00 18  lfs f1, 0x18(r3) ; blr
///     GetMaxHealth   0x82314BD0  C0 23 00 1C  lfs f1, 0x1C(r3) ; blr
///     GetMoney       0x82EB55A8  80 63 00 0C  lwz r3,  0x0C(r3) ; blr
///     Invulnerable   0x824CA750  88 63 01 31  lbz r3, 0x131(r3) ; blr
///     CantDie        0x824CA758  88 63 01 33  lbz r3, 0x133(r3) ; blr
///
/// `CECHealth+0x10` is NOT health: it is an incoming-damage multiplier initialised to 1.0.
/// Health starts at `+0x14`.
///
/// Three values are not answered here — they can only be CALLED:
///
///   * Displayed Morality, Purity and Renown: the stored fields are BASE, and the accessors add
///     real-estate and worship bonuses from the maps at `stats+0x84`/`+0x9C` (bonus types 11,
///     12 and 10) plus an Evil/Holy term from a global config string.
///   * Ability levels for ids 2, 3 and 6, which take buffed arms and clamp against a game-defs
///     ceiling. The raw slots are reported and flagged; only the displayed NUMBER is wrong.
///
/// Those accessors' map walks carry MSVC iterator-debug checks that TRAP (`twui r0, 0x16`) if
/// another thread mutates the map, so anything derived stays a thread-constrained call.
///
/// Layout. <paramref name="words"/> takes 17:
///
///     [0]      gold                    CECMoney+0x0C, i32
///     [1]      renown, BASE            CECStats+0x1C, i32
///     [2]      flags: bit0 invulnerable, bit1 cantDie
///     [3..16]  ability levels for ids 1..14, RAW (`stats+0x110 + 4*id`)
///
/// <paramref name="values"/> takes 20:
///
///     [0..2]   health, baseHealth, maxHealth
///     [3..4]   morality, purity — BASE
///     [5..8]   moralityMin, moralityMax, purityMin, purityMax
///     [9..11]  strength, skill, will — BODY MORPH percentages in [0,1], NOT experience
///     [12..15] experience AVAILABLE  per pool: General, Strength, Skill, Will
///     [16..19] experience TOTAL EARNED per pool, same order
///
/// Spent is `total - available`; the guest keeps no spent counter. Returns the hero entity, or
/// 0 when there is not one.
/// The hero's DERIVED state — what the guest's own accessors answer, not what its fields hold.
/// `sub_8223D320` adds the GDB script constants `EvilMoralityAddition`/`HolyMoralityAddition`
/// to the raw field plus real-estate and worship terms; `sub_821C7D30` adds modifier 10 and
/// clamps. The logbook's personality bands test at 0.375 and 0.625 of the normalised range.
/// The pump samples the accessors on the guest tick thread; this only reads the shared store.
///
/// Fills 5 words and 26 floats:
///   words  0 known · 1 renown · 2 dog present · 3 dog state index · 4 (unused) ·
///          5 dog combat level · 6 dog searching level · 7 learned-trick count ·
///          8 stat counters valid
///   floats 0..5 morality/min/max, purity/min/max · 6..16 the eleven attractiveness terms
///          17 attractiveness slider fraction 0..1 · 20..25 spell damage multiplier by LEVEL
///
/// `stats` takes the 124 logbook counters and `trick_ids` the learned tricks' GDB RECORD IDS
/// (not name hashes — the guest stores what its hash-to-id lookup returned).
///
/// Returns 1 once the pump has sampled a hero at least once.
/// The hero's COMPLETED QUESTS — one entry per row of the logbook's quests page.
///
/// Filtered on the guest thread (three byte tests on the quest object) and left UNSORTED. The
/// page's order is descending by the GDB property `DisplayPriority`; the guest sorts before
/// filtering, but filtering preserves relative order, so sorting afterwards is equivalent.
/// Returns the TOTAL count regardless of `capacity`.
/// The CRIME screen's arrest notice — screen 21's own fields, read where they live.
///
/// No sampling needed: the opener `sub_823C4128` composes the two notices into LHStrings on
/// the screen object and writes the fine beside them, so every value is a plain load off the
/// id->handler map walk at `*(GUI+28) + 68`. The strings are already Babel-resolved text.
///
///   `screen+32` the charge notice · `screen+36` the community-service detail ·
///   `screen+40` the fine · `screen+44` PayFine offered · `screen+45` CommunityService offered
///
/// Returns 1 when the crime screen exists.
/// The world map's region info page, for the region the host last asked for.
///
/// Two calls, one round trip: `RefiiHostSetWorldMapRegion` names the region and this reads
/// back what the pump sampled, one tick later — sampling calls eleven guest providers and must
/// happen on the guest thread. Every field is a finished string, because every provider
/// produces one (distance and travel time worded, counts paired, merchants comma-joined).
///
/// Returns the REGION COUNT, so a caller can bound its cursor; 0 means nothing sampled yet.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetWorldMapRegion(uint32_t* out_index,
                                                          char* name, uint32_t name_capacity,
                                                          char* distance, uint32_t distance_capacity,
                                                          char* travel, uint32_t travel_capacity,
                                                          char* counts, uint32_t counts_capacity,
                                                          char* merchants,
                                                          uint32_t merchants_capacity,
                                                          int32_t* out_stars,
                                                          char* level_name,
                                                          uint32_t level_capacity,
                                                          uint32_t* out_level_key,
                                                          char* scenario,
                                                          uint32_t scenario_capacity) {
    const refii::vfs::WorldMapRegion region = refii::vfs::WorldMapRegionSnapshot();

    // The minimap page's keys — see the sampler. Null-safe so an older caller shape still works.
    if (level_name != nullptr && level_capacity != 0u) {
        WriteOut(region.level_name, level_name, level_capacity);
    }
    if (out_level_key != nullptr) {
        *out_level_key = region.level_key;
    }
    if (scenario != nullptr && scenario_capacity != 0u) {
        WriteOut(region.scenario, scenario, scenario_capacity);
    }

    // Which region this is; a caller that asked for another one is holding a stale answer.
    if (out_index != nullptr) *out_index = region.index;

    // The economy is a star count, not a string, so it rides beside the worded fields.
    if (out_stars != nullptr) *out_stars = region.stars;

    WriteOut(region.name, name, name_capacity);
    WriteOut(region.distance, distance, distance_capacity);
    WriteOut(region.travel, travel, travel_capacity);
    WriteOut(region.merchants, merchants, merchants_capacity);

    // The seven collectable counts as one tab-separated line, in the page's own order.
    std::string packed;
    packed.append(region.fine).append("\t");
    packed.append(region.owned).append("\t");
    packed.append(region.chests).append("\t");
    packed.append(region.digspots).append("\t");
    packed.append(region.divespots).append("\t");
    packed.append(region.gargoyles).append("\t");
    packed.append(region.silver_keys);
    WriteOut(packed, counts, counts_capacity);

    return region.count;
}


/// Names the region the pump should sample next — see RefiiHostGetWorldMapRegion.
REFII_HOST_ABI_EXPORT void RefiiHostSetWorldMapRegion(uint32_t index) {
    refii::vfs::RequestWorldMapRegion(index);
}

REFII_HOST_ABI_EXPORT int RefiiHostGetCrimeScreen(int32_t* out_fine, uint32_t* out_flags,
                                                  char* charge, uint32_t charge_capacity,
                                                  char* service, uint32_t service_capacity) {
    if (out_fine != nullptr) *out_fine = 0;
    if (out_flags != nullptr) *out_flags = 0u;

    auto* memory = SafeKernelMemory();
    if (memory == nullptr) return 0;
    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) return 0;

    const auto read32 = [base](uint32_t at) { return GuestWordAt(base, at); };
    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };

    const uint32_t gui = read32(refii::guest::Address(0x83496B08u));
    if (!plausible(gui) || read32(gui) != refii::guest::Address(0x82001610u)) return 0;

    const uint32_t owner = read32(gui + 28u);
    if (!plausible(owner)) return 0;

    const uint32_t end_node = read32(owner + 72u);
    if (!plausible(end_node)) return 0;

    constexpr uint32_t kCrimeScreenId = 21u;
    uint32_t node = read32(end_node + 4u);
    for (uint32_t step = 0; step < 64u && plausible(node) && node != end_node; ++step) {
        const uint32_t key = refii::guest::ScreenIdToTu1(read32(node + 12u));
        if (key == kCrimeScreenId) {
            const uint32_t screen = read32(node + 16u);
            if (!plausible(screen)) return 0;

            if (out_fine != nullptr) {
                *out_fine = static_cast<int32_t>(read32(screen + 40u));
            }

            if (out_flags != nullptr) {
                uint32_t flags = 0u;
                if (GuestByteAt(base, screen + 44u) != 0u) flags |= 1u;   // PayFine
                if (GuestByteAt(base, screen + 45u) != 0u) flags |= 2u;   // CommunityService
                *out_flags = flags;
            }

            WriteOut(ReadGuestString(base, screen + 32u), charge, charge_capacity);
            WriteOut(ReadGuestString(base, screen + 36u), service, service_capacity);
            return 1;
        }

        node = read32(node + (kCrimeScreenId < key ? 0u : 8u));
    }

    return 0;
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetCompletedQuests(uint32_t index, uint32_t* out_record,
                                                           int32_t* out_money,
                                                           int32_t* out_renown,
                                                           char* out_conclusion,
                                                           uint32_t conclusion_capacity) {
    static refii::vfs::QuestEntry entries[refii::vfs::kMaxCompletedQuests];
    const uint32_t total = refii::vfs::QuestSnapshot(entries, refii::vfs::kMaxCompletedQuests);

    if (index < total && index < refii::vfs::kMaxCompletedQuests) {
        const refii::vfs::QuestEntry& entry = entries[index];
        if (out_record != nullptr) *out_record = entry.record;
        if (out_money != nullptr) *out_money = entry.money;
        if (out_renown != nullptr) *out_renown = entry.renown;
        WriteOut(entry.conclusion, out_conclusion, conclusion_capacity);
    }

    return total;
}

REFII_HOST_ABI_EXPORT int RefiiHostGetHeroDerived(uint32_t* words, uint32_t word_capacity,
                                                  float* values, uint32_t value_capacity,
                                                  char* title_tag, uint32_t title_capacity,
                                                  char* dog_name, uint32_t dog_capacity,
                                                  int32_t* stats, uint32_t stats_capacity,
                                                  uint32_t* trick_ids, uint32_t trick_capacity) {
    const refii::vfs::HeroDerived hero = refii::vfs::HeroDerivedSnapshot();

    const auto word = [words, word_capacity](uint32_t slot, uint32_t value) {
        if (words != nullptr && slot < word_capacity) words[slot] = value;
    };

    const auto real = [values, value_capacity](uint32_t slot, float value) {
        if (values != nullptr && slot < value_capacity) values[slot] = value;
    };

    word(0, hero.known ? 1u : 0u);
    word(1, static_cast<uint32_t>(hero.renown));
    word(2, hero.dog_known ? 1u : 0u);
    word(3, static_cast<uint32_t>(hero.dog_state));
    word(4, 0u);  // was a trick bitmask; the ids go across in their own buffer now

    real(0, hero.morality);
    real(1, hero.morality_min);
    real(2, hero.morality_max);
    real(3, hero.purity);
    real(4, hero.purity_min);
    real(5, hero.purity_max);

    for (uint32_t i = 0; i < 11u; ++i) {
        real(6u + i, hero.attractiveness[i]);
    }

    real(17, hero.attractiveness_fraction);
    // int32 levels 1..5, published as words; reading them as floats gives denormal garbage.
    word(5, static_cast<uint32_t>(hero.dog_combat));
    word(6, static_cast<uint32_t>(hero.dog_searching));
    word(7, hero.dog_trick_count);
    word(8, hero.stats_known ? 1u : 0u);
    word(9, hero.dog_name_key);
    word(10, hero.dog_definition);
    word(11, hero.dog_entity);

    for (uint32_t i = 0; i < 6u; ++i) {
        real(20u + i, hero.spell_damage[i]);
    }

    // Fixed-size char arrays in the store, already NUL-terminated by the sampler.
    if (stats != nullptr) {
        const uint32_t count =
            stats_capacity < refii::vfs::HeroDerived::kStatCount
                ? stats_capacity
                : refii::vfs::HeroDerived::kStatCount;
        for (uint32_t i = 0; i < count; ++i) {
            stats[i] = hero.stats[i];
        }
    }

    if (trick_ids != nullptr) {
        const uint32_t count = trick_capacity < hero.dog_trick_count ? trick_capacity
                                                                    : hero.dog_trick_count;
        for (uint32_t i = 0; i < count; ++i) {
            trick_ids[i] = hero.dog_trick_ids[i];
        }
    }

    WriteOut(hero.title_tag, title_tag, title_capacity);
    WriteOut(hero.dog_name, dog_name, dog_capacity);
    return hero.known ? 1 : 0;
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetHeroVitals(uint32_t* words, uint32_t word_capacity,
                                                     float* values, uint32_t value_capacity) {
    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0;
    }

    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0;
    }

    const uint32_t hero = ResolvePlayerHero(base);
    if (hero == 0u || (words == nullptr && values == nullptr)) {
        return hero;
    }

    const auto word = [&](uint32_t index, uint32_t value) {
        if (words != nullptr && index < word_capacity) {
            words[index] = value;
        }
    };
    const auto real = [&](uint32_t index, float value) {
        if (values != nullptr && index < value_capacity) {
            values[index] = value;
        }
    };
    const auto read_float = [base](uint32_t at) {
        const uint32_t bits = GuestWordAt(base, at);
        float out = 0.0f;
        std::memcpy(&out, &bits, sizeof(out));
        return out;
    };

    for (uint32_t i = 0; i < 17u; ++i) word(i, 0u);
    for (uint32_t i = 0; i < 20u; ++i) real(i, 0.0f);

    // Component ids are the ones each component's own registration stores beside its name —
    // CECInventory 13, CECHealth 36, CECStats 57, CECMoney 81, CECExperience 164.
    if (const uint32_t money = EntityComponent(base, hero, 81u)) {
        word(0, GuestWordAt(base, money + 0x0Cu));
    }

    if (const uint32_t health = EntityComponent(base, hero, 36u)) {
        real(0, read_float(health + 0x14u));
        real(1, read_float(health + 0x18u));
        real(2, read_float(health + 0x1Cu));

        uint32_t flags = 0u;
        if (GuestByteAt(base, health + 0x131u) != 0u) flags |= 1u;
        if (GuestByteAt(base, health + 0x133u) != 0u) flags |= 2u;
        word(2, flags);
    }

    if (const uint32_t stats = EntityComponent(base, hero, 57u)) {
        word(1, GuestWordAt(base, stats + 0x1Cu));

        real(3, read_float(stats + 0x10u));
        real(4, read_float(stats + 0x24u));
        real(5, read_float(stats + 0x14u));
        real(6, read_float(stats + 0x18u));
        real(7, read_float(stats + 0x28u));
        real(8, read_float(stats + 0x2Cu));

        real(9, read_float(stats + 0x40u));
        real(10, read_float(stats + 0x44u));
        real(11, read_float(stats + 0x48u));

        // Ids 1..14; slot 0 is never a hero ability, and the guest's own loop skips it.
        for (uint32_t id = 1u; id <= 14u; ++id) {
            word(2u + id, GuestWordAt(base, stats + 0x110u + 4u * id));
        }
    }

    // Two heap arrays, four floats each, through the vector headers based at +0x0C and +0x1C,
    // so the DATA pointers are at +0x10 and +0x20. Pools: General, Strength, Skill, Will.
    if (const uint32_t experience = EntityComponent(base, hero, 164u)) {
        const uint32_t available = GuestWordAt(base, experience + 0x10u);
        const uint32_t earned = GuestWordAt(base, experience + 0x20u);
        const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };

        for (uint32_t pool = 0; pool < 4u; ++pool) {
            if (plausible(available)) {
                real(12u + pool, read_float(available + 4u * pool));
            }
            if (plausible(earned)) {
                real(16u + pool, read_float(earned + 4u * pool));
            }
        }
    }

    return hero;
}

/// The hero's INVENTORY — what the items, weapons, clothing, gift and shop screens are lists OF.
///
/// An MS-STL `std::list`, not an array, and `+0x14` is not the item count. `+0x10` is
/// `_Myhead`, a POINTER to a heap-allocated 16-byte self-linked sentinel node; `+0x14` is
/// `_Mysize`, the number of RECORDS, while the number of ITEMS is the sum of every record's
/// `Count`. From `GetNumberOfItems` (`sub_824F23D0`):
///
///     824f23d0  addi  r9, r3, 0xC      ; the list header is based at inv+0x0C
///     824f23d4  lwz   r8, 0x10(r3)     ; sentinel = *(inv+0x10)
///     824f23dc  lwz   r11, 4(r9)       ; == the same word
///     824f23e0  lwz   r11, 0(r11)      ; node = node->next
///     824f23f0  cmplw cr6, r11, r8
///     824f23f4  beqlr cr6              ; stop AT THE SENTINEL
///     824f2408  lwz   r7, 8(r11)       ; the item hangs at node+8
///     824f2410  lwz   r10, 0xC(r7)     ; Count
///     824f2414  add   r3, r10, r3      ; ...summed
///
/// (The `twui r0, 0x16` between those lines are MSVC iterator-debug traps; this walk bounds
/// its own hops instead.)
///
/// SERVED FROM THE PUMP'S SNAPSHOT, walked on the guest's own thread (SampleHeroInventory in
/// guest_tick_pump.cpp) every 15 ticks and on the tick after a UI change. Walked from here, on
/// Godot's thread, the list was read while the guest patched it — `_Mysize` is bumped before
/// the links and an erase frees its node the moment a `Count` reaches zero — and a torn read
/// was a list with a row missing or doubled.
///
/// The hero's inventory snapshot with each record's ITEM INSTANCE: five words per record — {recordId, count,
/// category, flags, item} — the item the inventory list node holds (`node+8`), the key the dye
/// exports use (RefiiHostGetDyeStates, RefiiHostGetItemDyeLayers). Two records of one id are two
/// instances, dyed apart. `item` is 0 when the pump published without instances. Returns the
/// number of records in the snapshot, which may exceed what fitted.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetHeroInventoryItems(uint32_t* words, uint32_t word_capacity) {
    return refii_bridge_hero_inventory_items_snapshot(words, word_capacity);
}

/// PLAYER 1's OR 2's INVENTORY, whoever's menus are open — what a mod reads for a named player
/// (`RefiiHost.inventory_items`). Served from the pump's snapshot (SamplePlayerInventories, walked
/// on the guest's thread beside the hero's) of the hero `refii_mod_player_hero` resolves, the
/// entity manager's player slots the guest itself reads. Four words per record — {recordId, count,
/// category, flags}, with flags bit 1 set when the hero WEARS that
/// record (component 15's worn vector). Returns the number of records, 0 for any other player.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetPlayerInventory(int32_t player, uint32_t* words,
                                                           uint32_t word_capacity) {
    return refii_bridge_player_inventory_snapshot(player, words, word_capacity);
}

/// The AUGMENTS socketed into one inventory record — the weapon page's augment lines.
///
/// They are instance state, not GDB: `sub_82469AE8` (the category-1 handler of the details
/// fill `sub_824698D8`) takes the slot COUNT from the definition's
/// `AugmentableComponent.NumberOfSlots` and the CONTENTS from the item's type-1 extra record,
/// found by `sub_82764B30(item, 1)`:
///
///     item+28 / item+32   extras vector, stride 8, elem+0 = object; vtable slot 1 = its type
///     type 1              ctor `sub_82607BF8`: 20 bytes, vtable 0x820C7E40
///     rec+8 / rec+12      pairs, stride 16 (0x8246A030: `srawi r8, r9, 4`)
///     pair+0 / pair+8     PrimaryType / SecondaryType GDB record id (`sub_82608610` reads
///                         `NameTag` off each; secondary 0 when there is none)
///
/// The record is matched by its vtable, never by calling the guest's slot. Two words a pair.
/// Returns the pair count, or 0xFFFFFFFF when no inventory record of that id carries the
/// extra — which is "never seeded", where the guest falls back to the definition's
/// `InitialAugmentations`, NOT "no augments". A RecordID is not unique across records (a stack
/// splits when one instance takes instance data), so the first record HOLDING the extra wins.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetItemAugments(uint32_t record_id, uint32_t* words,
                                                        uint32_t word_capacity) {
    constexpr uint32_t kNone = 0xFFFFFFFFu;
    const uint32_t kAugmentRecordVtable = refii::guest::Address(0x820C7E40u);
    constexpr uint32_t kMaxRecords = 4096u;
    constexpr uint32_t kMaxExtras = 16u;
    constexpr uint32_t kMaxPairs = 16u;

    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return kNone;
    }

    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return kNone;
    }

    const uint32_t hero = ResolvePlayerHero(base);
    const uint32_t inventory = hero != 0u ? EntityComponent(base, hero, 13u) : 0u;
    if (inventory == 0u) {
        return kNone;
    }

    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };

    const uint32_t sentinel = GuestWordAt(base, inventory + 0x10u);
    if (!plausible(sentinel)) {
        return kNone;
    }

    uint32_t hops = 0;
    for (uint32_t node = GuestWordAt(base, sentinel);
         plausible(node) && node != sentinel && hops < kMaxRecords;
         node = GuestWordAt(base, node), ++hops) {
        const uint32_t item = GuestWordAt(base, node + 8u);
        if (!plausible(item) || GuestWordAt(base, item + 0x04u) != record_id) {
            continue;
        }

        const uint32_t begin = GuestWordAt(base, item + 28u);
        const uint32_t end = GuestWordAt(base, item + 32u);
        if (!plausible(begin) || end < begin) {
            continue;
        }

        const uint32_t extras = std::min((end - begin) >> 3, kMaxExtras);
        for (uint32_t i = 0; i < extras; ++i) {
            const uint32_t record = GuestWordAt(base, begin + 8u * i);
            if (!plausible(record) || GuestWordAt(base, record) != kAugmentRecordVtable) {
                continue;
            }

            const uint32_t first = GuestWordAt(base, record + 8u);
            const uint32_t last = GuestWordAt(base, record + 12u);
            if (first == 0u) {
                return 0u;
            }
            if (!plausible(first) || last < first) {
                return kNone;
            }

            const uint32_t pairs = std::min((last - first) >> 4, kMaxPairs);
            for (uint32_t pair = 0; pair < pairs; ++pair) {
                if (words != nullptr && pair * 2u + 1u < word_capacity) {
                    words[pair * 2u] = GuestWordAt(base, first + 16u * pair);
                    words[pair * 2u + 1u] = GuestWordAt(base, first + 16u * pair + 8u);
                }
            }
            return pairs;
        }
    }

    return kNone;
}


/// The FAST-TRAVEL REGIONS that have at least one active stop — the world map's `Regions` rows.
/// One word each: FNV-1 of the region's name, which IS its Babel key, so the caller resolves the
/// display text against the shipped book and this never hands a string across the boundary. A
/// name we read wrongly therefore resolves to nothing and draws nothing, rather than drawing
/// rubbish.
///
/// THE CHAIN, verified in disassembly (`sub_829A3A30`, 0x829A3A4C..0x829A3A70):
///
///     lwz r11, dword_83496AB8   the app global
///     lwz r10, 0xC(r11)         +12
///     lwz r9,  0x58(r10)        +0x58
///     lwz r8,  4(r9)            +4    the world manager
///     lwz r25, 8(r8)            +8
///     lwz r7,  4(r25)           +4    the current world
///     lwz r3,  0xC(r7)          +0xC  the FastTravelManager
///
/// Below it: regions are `vector<Region*>` at FTM+8/+12 (stride 4 — a vector of POINTERS), a
/// region's name handle is `Region+0` and its levels `vector<Level*>` at Region+16/+20; a level's
/// stops are at Level+8/+12. A region is listed only when some stop is ACTIVE (`Stop+0` non-zero)
/// and states a destination (`Stop+8` non-empty) — that is what "Regions (7)" counts, not the
/// number of regions authored.
///
/// The topology is built once from `FastTravelList.txt` during boot and never grows again; only
/// `Stop+0`, one byte, changes at runtime. So there is no reallocation hazard here — but the
/// manager itself is released and replaced on level change (`sub_8231C358`, `sub_8234EF58`), so
/// the chain is re-walked every call and never cached.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetFastTravelRegions(uint32_t* words,
                                                             uint32_t word_capacity) {
    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0;
    }

    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0;
    }

    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };

    // The six hops above, in order. Each is checked before it is followed, so a chain that is
    // not up yet — between a level change releasing the manager and the next one building it —
    // returns nothing instead of dereferencing whatever is there.
    static constexpr uint32_t kFastTravelHops[] = {0xCu, 0x58u, 0x4u, 0x8u, 0x4u, 0xCu};

    uint32_t at = GuestWordAt(base, refii::guest::Address(0x83496AB8u));
    for (const uint32_t hop : kFastTravelHops) {
        if (!plausible(at)) {
            return 0;
        }

        at = GuestWordAt(base, at + hop);
    }

    const uint32_t manager = at;
    if (!plausible(manager)) {
        return 0;
    }

    // PAIRS, STRIDE 8 — this said "pointers, so stride 4" and it was wrong.
    //
    // `sub_82518330` is the guest's own walk of this container and it steps `v4 += 2` on a
    // `_DWORD*` (0x8251836C), taking `*v4` when non-zero. A stride of 4 reads the second word of
    // every pair as a region as well; those failed the plausibility test and were skipped, so the
    // list came out right by accident rather than by construction.
    const uint32_t begin = GuestWordAt(base, manager + 8u);
    const uint32_t end = GuestWordAt(base, manager + 12u);
    if (begin == 0u && end == 0u) {
        return 0;
    }

    constexpr uint32_t kMaxRegions = 128u;
    if (!plausible(begin) || !plausible(end) || end < begin ||
        ((end - begin) % 8u) != 0u || ((end - begin) / 8u) > kMaxRegions) {
        return 0;
    }

    // AND THE INDEX IS THE IDENTITY, not the name. `sub_826C7E90` — the handler for event 41 —
    // takes the row's Float1, subtracts the 999 the spawner added, and indexes THIS container's
    // walk output with it (`4 * v6 + v31`). It never looks at the name. So the ordinal a row
    // carries has to be its position in the guest's own output, which counts every non-null
    // entry — including regions with no active stop, which are walked but never spawned.
    uint32_t found = 0;
    uint32_t ordinal = 0;
    for (uint32_t slot = begin; slot < end; slot += 8u) {
        const uint32_t region = GuestWordAt(base, slot);
        if (region == 0u) {
            continue;
        }

        // Past the null test the entry is in the guest's output and has consumed an ordinal,
        // whatever we go on to decide about it.
        const uint32_t here = ordinal++;
        if (!plausible(region) || !RefiiRegionHasActiveStop(base, region)) {
            continue;
        }

        const std::string name = ReadGuestString(base, region);
        if (name.empty()) {
            continue;
        }

        if (words != nullptr && (found * 2u + 1u) < word_capacity) {
            words[found * 2u] = RefiiFnv1(name);
            words[found * 2u + 1u] = here;
        }

        ++found;
    }

    return found;
}

/// The hero's QUEST LOG — three words each: {recordId, flags, 0}.
///
/// `flags` bit 0 Unlocked, 1 Completed, 2 Failed, 3 AppearOnWorldMap, 4 Viewed. The world map's
/// Quests and Jobs rows are the same container filtered differently, and the split between them is
/// the quest definition's GDB `Type` (5 == Job), which the caller reads from `recordId` rather
/// than here — the host has no GDB.
///
/// THE CONTAINER, verified in disassembly (`sub_8251CA50`):
///
///     lwz r31, 0x10(r30)   begin
///     lwz r11, 0x14(r30)   end
///     lwz r11, 4(r31)      the Quest*   -- element + 4
///     addi r31, r31, 0xC   stride       -- 12 bytes per entry
///
/// It is a sorted flat map: element+0 is FNV-1 of the quest name, element+4 the `Quest*`,
/// element+8 unread by anything. The guest SORTS its own rows by the GDB `DisplayPriority` of each
/// quest afterwards (`sub_82529258` with comparator `sub_8251C9C0`), so container order is not
/// display order.
///
/// The quest's own fields, from the serializer `sub_825237C8` which names them: `+4` RecordID (the
/// GDB record hash — `sub_82522CB0` resolves it and reads `NameTag` off it), `+12` Unlocked, `+21`
/// Completed, `+22` Failed, `+77` AppearOnWorldMap, `+78` Viewed.
///
/// A PLAIN VECTOR WITH NO LOCK: accepting or dropping a quest reallocates it. Same treatment as
/// the worn vector — the bounds are re-read afterwards and a walk that saw them move is discarded.
/// The world map's family members, newest sample first-to-last. `out_names` is a flat block of
/// `stride`-byte NUL-terminated UTF-8 names; the return is the TOTAL the store holds, which may
/// exceed `capacity` so a caller can size its buffer from the first call.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetFamily(char* out_names, uint32_t stride,
                                                  uint32_t capacity) {
    if (out_names == nullptr || stride == 0u || capacity == 0u) {
        return 0;
    }

    refii::vfs::FamilyMember members[refii::vfs::kMaxFamilyMembers];
    const uint32_t total = refii::vfs::FamilySnapshot(members, refii::vfs::kMaxFamilyMembers);
    const uint32_t copied = total < capacity ? total : capacity;
    for (uint32_t i = 0; i < copied; ++i) {
        std::snprintf(out_names + (static_cast<std::size_t>(i) * stride), stride, "%s",
                      members[i].name);
    }

    return total;
}


/// ONE FAMILY MEMBER'S PAGE, as eleven fixed-width strings.
///
/// `sub_829B04E0` is the family page and it is almost entirely a read: ten of its eleven text
/// elements are already-formatted `LHString`s at fixed offsets in the 52-byte record
/// `sub_8246F020` builds, set with `sub_82425DD0` (the setter that takes formatted text, not a
/// tag). The eleventh, the region, is `sub_82518490(regionMgr, record+16)` and IS a tag.
///
/// The page picks its member BY ORDINAL into that vector — the same ordinal the row carries —
/// so `index` is the row's id and nothing needs a key.
///
/// `out` is a flat block of `count` strings of `stride` bytes each, in this fixed order:
///
///     0 name              1 children          2 region (a TAG)    3 distance
///     4 travel            5 note              6 daily upkeep      7 total upkeep
///     8 happiness         9 home happiness   10 upkeep happiness  11 A-button (a TAG)
///
/// Field 11 is empty when the guest HIDES the button, which two of `sub_82470A78`'s branches do.
///
/// Returns how many fields were written.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetFamilyDetails(uint32_t index, char* out,
                                                         uint32_t stride, uint32_t count) {
    if (out == nullptr || stride == 0u || count == 0u) {
        return 0;
    }

    refii::vfs::FamilyMember members[refii::vfs::kMaxFamilyMembers];
    const uint32_t total = refii::vfs::FamilySnapshot(members, refii::vfs::kMaxFamilyMembers);
    if (index >= total) {
        return 0;
    }

    const refii::vfs::FamilyMember& member = members[index];
    const char* const fields[] = {
        member.name,      member.children,     member.region,
        member.distance,  member.travel,       member.note,
        member.daily_upkeep, member.total_upkeep, member.happiness,
        member.home_happiness, member.upkeep_happiness, member.prompt,
    };

    const uint32_t fields_count = static_cast<uint32_t>(sizeof(fields) / sizeof(fields[0]));
    const uint32_t written = count < fields_count ? count : fields_count;
    for (uint32_t i = 0; i < written; ++i) {
        std::snprintf(out + (static_cast<std::size_t>(i) * stride), stride, "%s", fields[i]);
    }

    return written;
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetQuestLog(uint32_t* words, uint32_t word_capacity) {
    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0;
    }

    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0;
    }

    const uint32_t hero = ResolvePlayerHero(base);
    if (hero == 0u) {
        return 0;
    }

    // 102 — QuestLog.
    const uint32_t log = EntityComponent(base, hero, 102u);
    if (log == 0u) {
        return 0;
    }

    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };

    const uint32_t begin = GuestWordAt(base, log + 0x10u);
    const uint32_t end = GuestWordAt(base, log + 0x14u);
    if (begin == 0u && end == 0u) {
        return 0;  // an empty log, not a failure
    }

    if (!plausible(begin) || !plausible(end) || end < begin) {
        return 0;
    }

    constexpr uint32_t kStride = 12u;
    constexpr uint32_t kMaxQuests = 512u;

    // EIGHT WORDS, not three. The world map's quest and job pages show a great deal more than
    // "does this quest exist": the star rating, both rewards, the objective's `%1` parameter
    // and the days remaining are all plain fields on the quest object, and the pages are blank
    // without them. Every offset is from the save serialiser `sub_825237C8`, which names them.
    // NINE since ABI 166: word 8 is the quest's OBJECTIVE ENTITY (`sub_82523500`: the weak
    // reference at +84, holder at +88, entity at the holder's +0), which the world map's
    // minimap page plots as an "other quest" marker (`sub_829ABFC0`, `minimap3`).
    constexpr uint32_t kWordsPerQuest = 9u;

    const uint32_t span = end - begin;
    if ((span % kStride) != 0u || (span / kStride) > kMaxQuests) {
        return 0;
    }

    uint32_t found = 0;
    for (uint32_t at = begin; at < end; at += kStride) {
        const uint32_t quest = GuestWordAt(base, at + 4u);
        if (!plausible(quest)) {
            continue;
        }

        if (words != nullptr && (found * kWordsPerQuest + 8u) < word_capacity) {
            uint32_t flags = 0u;
            flags |= GuestByteAt(base, quest + 12u) != 0u ? 1u : 0u;
            flags |= GuestByteAt(base, quest + 21u) != 0u ? 2u : 0u;
            flags |= GuestByteAt(base, quest + 22u) != 0u ? 4u : 0u;
            flags |= GuestByteAt(base, quest + 77u) != 0u ? 8u : 0u;
            flags |= GuestByteAt(base, quest + 78u) != 0u ? 16u : 0u;

            // `Primary` and `Active` pick the banner the quest page opens with.
            flags |= GuestByteAt(base, quest + 20u) != 0u ? 32u : 0u;
            flags |= GuestByteAt(base, quest + 13u) != 0u ? 64u : 0u;

            uint32_t* row = words + found * kWordsPerQuest;
            row[0] = GuestWordAt(base, quest + 4u);
            row[1] = flags;
            row[2] = GuestWordAt(base, quest + 28u);   // Rating — the star strip's slide
            row[3] = GuestWordAt(base, quest + 32u);   // RewardRenown
            row[4] = GuestWordAt(base, quest + 36u);   // RewardMoney
            row[5] = GuestWordAt(base, quest + 40u);   // CurrentObjectiveParameter, the `%1`
            row[6] = GuestWordAt(base, quest + 44u);   // DaysRemaining, raw float bits

            {
                const uint32_t holder = GuestWordAt(base, quest + 88u);
                const uint32_t target = plausible(holder) ? GuestWordAt(base, holder) : 0u;
                row[8] = plausible(target) ? target : 0u;
            }

            // How many task lines it has. The vector at +104/+108 is stride 8,
            // `{ LHString babelTag; u8 Succeeded; }`; the LAST entry is the current task and
            // everything before it is a completed one. The tags themselves cross through
            // RefiiHostGetQuestTasks, which only the highlighted quest ever needs.
            const uint32_t tasks_begin = GuestWordAt(base, quest + 104u);
            const uint32_t tasks_end = GuestWordAt(base, quest + 108u);
            row[7] = plausible(tasks_begin) && tasks_end > tasks_begin &&
                             ((tasks_end - tasks_begin) % 8u) == 0u &&
                             (tasks_end - tasks_begin) <= 0x400u
                         ? (tasks_end - tasks_begin) / 8u
                         : 0u;
        }

        ++found;
    }

    if (GuestWordAt(base, log + 0x10u) != begin || GuestWordAt(base, log + 0x14u) != end) {
        return 0;
    }

    return found;
}

/// Whether the golden trail is following a SALE or a FAMILY MEMBER rather than the primary
/// quest: the TrailOverrideInfo pointer at quest log +40 (component 102; `sub_8251CC00` frees
/// it when a quest is made primary, `sub_82520428` serialises it). The world map's re-emphasis
/// `sub_829A3260` (0x829a3770..0x829a37a8) shows the primary quest as merely ACTIVE while it is
/// set — emphasis 1 means "what the trail follows". Returns 1 when set, 0 when clear or unknown.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetQuestTrailOverride(void) {
    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0u;
    }

    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0u;
    }

    const uint32_t hero = ResolvePlayerHero(base);
    if (hero == 0u) {
        return 0u;
    }

    const uint32_t log = EntityComponent(base, hero, 102u);
    if (log == 0u) {
        return 0u;
    }

    const uint32_t override_info = GuestWordAt(base, log + 40u);
    return override_info >= 0x10000u && override_info < 0xC0000000u ? 1u : 0u;
}

/// ONE JOB'S JOURNEY — its distance and travel time, both already worded by the guest's own
/// providers. `RefiiHostSetQuestTravel` names the quest; the pump answers a tick later while
/// screen 23 stands, so the reply carries the record it is for and a page must check it.
REFII_HOST_ABI_EXPORT void RefiiHostSetQuestTravel(uint32_t record) {
    refii::vfs::RequestQuestTravel(record);
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetQuestTravel(uint32_t* out_record, char* distance,
                                                       uint32_t distance_capacity, char* travel,
                                                       uint32_t travel_capacity, char* region,
                                                       uint32_t region_capacity, char* prompt,
                                                       uint32_t prompt_capacity, char* days,
                                                       uint32_t days_capacity) {
    const refii::vfs::QuestTravel journey = refii::vfs::QuestTravelSnapshot();

    if (out_record != nullptr) {
        *out_record = journey.record;
    }

    WriteOut(journey.distance, distance, distance_capacity);
    WriteOut(journey.travel, travel, travel_capacity);
    WriteOut(journey.region, region, region_capacity);
    WriteOut(journey.prompt, prompt, prompt_capacity);
    WriteOut(journey.days, days, days_capacity);
    return journey.known ? 1u : 0u;
}

/// ONE QUEST'S TASK LINES, as tab-separated Babel TAGS.
///
/// The world map's quest page is one concatenated string and the task lines are most of it:
/// `sub_829AFBC0` emits the LAST entry under "Current Task" and `sub_829AFCC0` bullets every
/// entry before it under "Completed Tasks". The vector is at `quest+104`/`+108`, stride 8, each
/// entry `{ LHString babelTag; u8 Succeeded; }` — and `Succeeded` is stored but never read by
/// the page: POSITION is what makes a task current rather than completed.
///
/// Tags cross, not sentences: `sub_8230E268` Babel-resolves each one and substitutes `%1` with
/// the quest's `CurrentObjectiveParameter`, and the host does both itself.
///
/// Keyed by RECORD ID rather than by index, because the list is rebuilt on every ask and an
/// index taken from a previous walk names a different quest.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetQuestTasks(uint32_t record_id, char* out,
                                                      uint32_t capacity) {
    if (out != nullptr && capacity > 0u) {
        out[0] = '\0';
    }

    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0;
    }

    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0;
    }

    const uint32_t hero = ResolvePlayerHero(base);
    const uint32_t log = hero != 0u ? EntityComponent(base, hero, 102u) : 0u;
    if (log == 0u) {
        return 0;
    }

    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };

    const uint32_t begin = GuestWordAt(base, log + 0x10u);
    const uint32_t end = GuestWordAt(base, log + 0x14u);
    if (!plausible(begin) || !plausible(end) || end < begin || ((end - begin) % 12u) != 0u) {
        return 0;
    }

    for (uint32_t at = begin; at < end; at += 12u) {
        const uint32_t quest = GuestWordAt(base, at + 4u);
        if (!plausible(quest) || GuestWordAt(base, quest + 4u) != record_id) {
            continue;
        }

        const uint32_t tasks = GuestWordAt(base, quest + 104u);
        const uint32_t tasks_end = GuestWordAt(base, quest + 108u);
        if (!plausible(tasks) || tasks_end <= tasks || ((tasks_end - tasks) % 8u) != 0u ||
            (tasks_end - tasks) > 0x400u) {
            return 0;
        }

        std::string packed;
        uint32_t count = 0;
        for (uint32_t entry = tasks; entry < tasks_end; entry += 8u) {
            if (count != 0u) {
                packed.push_back('\t');
            }

            // The tag is a NARROW string — a Babel key, not display text. Read with this
            // file's own local reader: the VFS library's is not exported, and calling it links
            // as a dangling lazy PLT entry that ends the process with a symbol lookup error.
            packed.append(ReadGuestString(base, entry));
            ++count;
        }

        WriteOut(packed, out, capacity);
        return count;
    }

    return 0;
}

/// The items the hero is currently WEARING, two words each — {recordId, category}.
///
/// Needed because a clothing list must not offer what is already on: the guest drops the worn
/// garment from its own list when the stack holds only one (`sub_8242FB28`). Godot builds that
/// list from the data areas now, so it needs the same fact.
///
/// THE CONTAINER, verified in disassembly rather than from the decompiler, which renders the
/// walk misleadingly (`IsWearingItemOfType`, 0x824C4380):
///
///     lwz r11, 0x10(r3)   begin        -> component + 16
///     lwz r7,  0x14(r3)   end          -> component + 20
///     lwz r10, 0(r11)     the item     -> element + 0 is an Entity*
///     lwz r10, 4(r10)     record hash  -> item + 4, the same field sub_824F1C90 matches
///     addi r11, r11, 0x18 stride       -> 24 bytes per element
///
/// `component + 12` is the container OBJECT — the MSVC checked-iterator base word, whose address
/// is the owner token in every `twui r0, 0x16` guard. It is never read for data and neither do
/// we. Category is `item + 16` (`sub_824C4418`). There is a SECOND identical vector at
/// `component + 28`, the pending list, which this must not walk.
///
/// NOTHING SYNCHRONISES THIS. No mutator or reader in the component takes a lock, so the guest
/// assumes single-threaded access, and a push REALLOCATES: `sub_824C6878` allocates, destroys the
/// old range and frees it before publishing the new pointers. A host walk interleaved with that
/// dereferences freed memory. So the begin pointer is re-read after the copy and a walk that saw
/// it move is discarded entirely rather than reported half-torn.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetWornItems(uint32_t* words, uint32_t word_capacity) {
    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0;
    }

    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0;
    }

    const uint32_t hero = ResolvePlayerHero(base);
    if (hero == 0u) {
        return 0;
    }

    // 15 — AppearanceModifierManager.
    const uint32_t appearance = EntityComponent(base, hero, 15u);
    if (appearance == 0u) {
        return 0;
    }

    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };

    const uint32_t begin = GuestWordAt(base, appearance + 16u);
    const uint32_t end = GuestWordAt(base, appearance + 20u);
    if (begin == 0u && end == 0u) {
        return 0;  // an empty vector, not a failure
    }

    if (!plausible(begin) || !plausible(end) || end < begin) {
        return 0;
    }

    constexpr uint32_t kStride = 24u;
    constexpr uint32_t kMaxItems = 256u;
    constexpr uint32_t kWordsPerItem = 2u;

    const uint32_t span = end - begin;
    if ((span % kStride) != 0u || (span / kStride) > kMaxItems) {
        return 0;
    }

    uint32_t found = 0;
    for (uint32_t at = begin; at < end; at += kStride) {
        const uint32_t item = GuestWordAt(base, at);
        if (!plausible(item)) {
            continue;
        }

        if (words != nullptr && (found * kWordsPerItem + 1u) < word_capacity) {
            words[found * kWordsPerItem] = GuestWordAt(base, item + 4u);
            words[found * kWordsPerItem + 1u] = GuestWordAt(base, item + 16u);
        }

        ++found;
    }

    // The buffer moved under us — a push reallocated mid-walk, so everything above may have come
    // out of freed memory. Report nothing rather than something wrong; the next poll is one frame
    // away and a clothing list briefly offering a worn item is a far smaller fault than acting on
    // garbage.
    if (GuestWordAt(base, appearance + 16u) != begin ||
        GuestWordAt(base, appearance + 20u) != end) {
        return 0;
    }

    return found;
}

}  // extern "C"
