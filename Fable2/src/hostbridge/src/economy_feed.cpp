#include "fable2_bridge_internal.h"

using namespace refii::hostcore;
using namespace refii::fable2::bridge;

extern "C" {

/// A PLAYER'S PROPERTIES: the records of their hero's CECPlayerProperties (comp69). One record per
/// line: `uid(hex) \t name tag \t flags \t income \t value \t condition \t repair bill \t bought for`,
/// flags bit 0 marital, 1 rented, 2 dungeon, 3 home, 4 tenants, 5 workers, 6 shared with the holder's
/// partner (core/hero_partners.cpp), 7 held by that partner: a property the other hero bought while
/// partnered with this one (its co-owner is this hero) is listed for both, its real owner's record.
/// Returns the byte count.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetProperties(int32_t player, char* out, uint32_t capacity) {
    auto* memory = SafeKernelMemory();
    const uint8_t* base = memory != nullptr ? memory->virtual_membase() : nullptr;
    if (base == nullptr || out == nullptr || capacity == 0u) {
        return 0u;
    }
    const auto heap = [](uint32_t at) { return at >= 0x10000u && at < 0xE0000000u; };
    const uint32_t hero = player == 1 || player == 2 ? PlayerEntityForKey(base, static_cast<uint32_t>(player))
                                                     : ResolvePlayerHero(base);
    const uint32_t props = heap(hero) ? EntityComponent(base, hero, 69u) : 0u;
    if (!heap(props)) {
        return 0u;
    }
    const int32_t holder = hero == PlayerEntityForKey(base, 2u) ? 2 : 1;
    const auto stated = [](uint32_t of) {
        std::vector<RefiiStatedProperty> list(refii_bridge_property_list_snapshot(of, nullptr, 0u));
        list.resize(refii_bridge_property_list_snapshot(of, list.data(), static_cast<uint32_t>(list.size())));
        return list;
    };
    std::vector<std::pair<RefiiStatedProperty, bool>> owned;
    for (const RefiiStatedProperty& property : stated(props)) {
        owned.emplace_back(property, false);
    }
    // The partner's purchases shared with this hero (Purchase, property_hooks.cpp: the co-owner is the
    // buyer's partner's identity), from the partner hero's own stated list.
    const uint64_t me = refii_bridge_hero_id(holder);
    const uint32_t other = PlayerEntityForKey(base, static_cast<uint32_t>(3 - holder));
    const uint32_t other_props = me != 0u && heap(other) && other != hero ? EntityComponent(base, other, 69u) : 0u;
    if (heap(other_props) && refii_bridge_partner_kind(holder, refii_bridge_hero_id(3 - holder)) > 0) {
        for (const RefiiStatedProperty& property : stated(other_props)) {
            if (refii_bridge_coowner(property.uid) == me) {
                owned.emplace_back(property, true);
            }
        }
    }
    std::string text;
    for (const auto& [property, partners] : owned) {
        uint32_t flags = property.flags & 0x3Fu;
        const uint64_t co_owner = refii_bridge_coowner(property.uid);
        flags |= co_owner != 0u && refii_bridge_partner_kind(holder, co_owner) > 0 ? 64u : 0u;
        flags |= partners ? (64u | 128u) : 0u;
        float condition = 1.0f;
        const std::string key = refii::property::ConditionKey(property.uid);
        refii_bridge_player_get(1, key.c_str(), key.size(), &condition);
        condition = std::clamp(condition, 0.0f, 1.0f);
        char line[512];
        std::snprintf(line, sizeof(line), "%016llX\t%s\t%u\t%d\t%d\t%.4f\t%d\t%d\n",
                      static_cast<unsigned long long>(property.uid), property.name, flags, property.income,
                      property.value, condition, refii::property::RepairCost(property.value, condition),
                      property.bought);
        text += line;
    }
    if (text.size() + 1u > capacity) {
        return 0u;
    }
    std::memcpy(out, text.c_str(), text.size() + 1u);
    return static_cast<uint32_t>(text.size());
}

/// The oldest property notice (core/payload_bridge.h): 1 with its kind (0 fell into disrepair,
/// 1 repaired, 2 not enough gold, 3 nothing to repair, 6 a purchase shared with the partner: the
/// building's UID; 4 owed gold paid on return, 5 a sale's half paid to the partner: the gold in
/// `uid`), 0 when none.
REFII_HOST_ABI_EXPORT int32_t RefiiHostTakePropertyNotice(int32_t* kind, uint64_t* uid) {
    return refii_bridge_property_notice_take(kind, uid);
}

/// THE PARTNERSHIP between the two heroes in the game, Fable 3's (core/hero_partners.cpp): 1 with
/// its kind (0 none, 1 business partners, 2 married) when both heroes are here with their
/// identities known, 0 otherwise.
REFII_HOST_ABI_EXPORT int32_t RefiiHostGetPartnership(int32_t* kind) {
    if (kind != nullptr) *kind = 0;
    if (refii_bridge_hero_id(1) == 0u || refii_bridge_hero_id(2) == 0u) {
        return 0;
    }
    if (kind != nullptr) *kind = refii_bridge_partnership();
    return 1;
}

/// The oldest household action for the co-op peer (mod_events.cpp): a joiner's estate action,
/// gift, furniture level or bed for the host to run for its hero two, or the host's kept gift for
/// the joiner. `<action>:<uid hex>:<value>`. Returns its length, 0 when none.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostTakeEstateIntent(char* out, uint32_t capacity) {
    return refii_bridge_estate_intent_take(out, capacity);
}

/// Sets the partnership in both heroes' saved values (0 ends it, 1 business, 2 married). Returns
/// 1 when both identities are known.
REFII_HOST_ABI_EXPORT int32_t RefiiHostSetPartnership(int32_t kind) { return refii_bridge_partnership_set(kind); }

}  // extern "C"
