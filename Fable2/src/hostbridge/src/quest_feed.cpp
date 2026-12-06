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

/// One quest's task lines' COMPLETED bytes, in the order of the task vector: the
/// 8-byte entry at `quest+104..+108` is {+0 tag, +4 completed}, set by the Lua native
/// "SetObjectiveAsCompleted" (`sub_8251E400`). The pause root's objective line (`sub_82522E48`)
/// is the LAST entry whose byte is clear. Returns the entries written.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetQuestTaskStates(uint32_t record_id, uint8_t* out,
                                                           uint32_t capacity) {
    auto* memory = SafeKernelMemory();
    if (memory == nullptr || out == nullptr || capacity == 0u) {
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

        uint32_t count = 0;
        for (uint32_t entry = tasks; entry < tasks_end && count < capacity; entry += 8u) {
            out[count++] = base[entry + 4u] != 0u ? 1u : 0u;
        }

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
