#include "fable2_bridge_internal.h"
#include "core/hero_feed.h"

using namespace refii::hostcore;
using namespace refii::fable2::bridge;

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

/// The resolved hero's vitals as the pump last sampled them on the guest's thread through the
/// guest's own getters (Fable2/src/vfs/src/hooks/hero_vitals_sample.cpp). Returns the hero, with
/// the buffers zeroed when no block was published for it yet.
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

    for (uint32_t i = 0; words != nullptr && i < word_capacity && i < REFII_HERO_VITAL_WORDS; ++i) words[i] = 0u;
    for (uint32_t i = 0; values != nullptr && i < value_capacity && i < REFII_HERO_VITAL_VALUES; ++i) values[i] = 0.0f;
    refii_bridge_hero_vitals_snapshot(hero, words, word_capacity, values, value_capacity);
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







/// The resolved hero's quest log, nine words per quest, as the pump last sampled it on the guest's
/// thread (Fable2/src/vfs/src/hooks/quest_log_sample.cpp): record, flags (1 +12, 2 +21, 4 +22,
/// 8 +77, 16 +78, 32 Primary +20, 64 Active +13), Rating, RewardRenown, RewardMoney, the
/// objective's `%1`, DaysRemaining bits, task-line count, and the objective entity the guest's
/// getter `sub_82523500` answers. Returns the quest count.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetQuestLog(uint32_t* words, uint32_t word_capacity) {
    auto* memory = SafeKernelMemory();
    uint8_t* base = memory != nullptr ? memory->virtual_membase() : nullptr;
    if (base == nullptr) {
        return 0;
    }
    return refii_bridge_quest_log_snapshot(ResolvePlayerHero(base), words, word_capacity);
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

}  // extern "C"
