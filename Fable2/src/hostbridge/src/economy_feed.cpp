#include "fable2_bridge_internal.h"

using namespace refii::hostcore;
using namespace refii::fable2::bridge;

extern "C" {


/// SCREEN 28'S ONE BUILDING — the real estate page, as data.
///
/// One record rather than a list: the screen's left column is a list of COMMANDS and there is a
/// single building, resolved when it opens. The pump samples it on the GUI tick while the screen
/// stands (`SampleRealEstate`); this only reads the shared store.
///
/// The numbers arrive already answered by the guest — value, economy, income, sale price and the
/// three not-owned price deltas each average or walk something the host has no business
/// reproducing. What the host does with them is entirely its own: the star bin, the
/// `&lt;gold_img&gt;` prefix, the negative recolour, which of the four Variable rows stands, and the
/// HOUSE-versus-SHOP legend are all decided from these fields.
///
/// `out_words` takes fifteen: record hash, type mask, owned, hasTenant, value, economy,
/// decoration, income, salePrice, sellingFees, notVacant, ownerKilled, heroOpinion, the
/// BONUSES record — a different record, off component 184 — and the hero's TITLE record, which
/// names the owner of a hero-owned building. Returns 1 when a building resolved.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetRealEstate(uint32_t* out_words, uint32_t word_capacity,
                                                     char* occupant, uint32_t occupant_capacity) {
    const refii::vfs::RealEstate estate = refii::vfs::RealEstateSnapshot();

    WriteOut(estate.occupant, occupant, occupant_capacity);

    const uint32_t words[] = {
        estate.record,
        estate.type_mask,
        estate.owned ? 1u : 0u,
        estate.has_tenant ? 1u : 0u,
        static_cast<uint32_t>(estate.value),
        static_cast<uint32_t>(estate.economy),
        static_cast<uint32_t>(estate.decoration),
        static_cast<uint32_t>(estate.income),
        static_cast<uint32_t>(estate.sale_price),
        static_cast<uint32_t>(estate.selling_fees),
        static_cast<uint32_t>(estate.not_vacant),
        static_cast<uint32_t>(estate.owner_killed),
        static_cast<uint32_t>(estate.hero_opinion),
        estate.bonuses_record,
        estate.title_record,
    };

    if (out_words != nullptr) {
        const uint32_t count =
            word_capacity < (sizeof(words) / sizeof(words[0])) ? word_capacity
                                                               : sizeof(words) / sizeof(words[0]);
        for (uint32_t i = 0; i < count; ++i) {
            out_words[i] = words[i];
        }
    }

    return estate.known ? 1u : 0u;
}

/// THE UPGRADE-FURNITURE PIECE (screen 26) — fifteen words: known, gate, installed level, kind,
/// type, value count, the building multiplier's bits, then up to eight per-level values. The host
/// derives every number on the page from these by the guest's own rules (`sub_825CBFC8`).
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetFurniture(uint32_t* out_words, uint32_t word_capacity) {
    const refii::vfs::Furniture furniture = refii::vfs::FurnitureSnapshot();
    uint32_t multiplier = 0;
    std::memcpy(&multiplier, &furniture.multiplier, sizeof(float));
    uint32_t words[15] = {
        furniture.known ? 1u : 0u,
        furniture.gate ? 1u : 0u,
        static_cast<uint32_t>(furniture.installed),
        static_cast<uint32_t>(furniture.kind),
        static_cast<uint32_t>(furniture.type),
        static_cast<uint32_t>(furniture.count),
        multiplier,
    };
    for (int i = 0; i < 8; ++i) {
        words[7 + i] = static_cast<uint32_t>(furniture.values[i]);
    }

    if (out_words != nullptr) {
        for (uint32_t i = 0; i < word_capacity && i < 15u; ++i) {
            out_words[i] = words[i];
        }
    }

    return furniture.known ? 1u : 0u;
}


/// THE SHOP'S FRONT PAGE (screen 22) — see `ShopFront`. Fifteen words: known, flags (1 trader,
/// 2 crier, 4 keeper name, 8 owner, 16 sale known), then the float bits of stars, wealth, owner
/// discount, love, hate, fear, special, sale factor, then sale days. The four strings — name
/// key, anecdote key, keeper name, title key — go NUL-separated into `text`.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetShopFront(uint32_t* out_words, uint32_t word_capacity,
                                                     char* text, uint32_t text_capacity) {
    const refii::vfs::ShopFront front = refii::vfs::ShopFrontSnapshot();
    const auto bits = [](float value) {
        uint32_t word = 0;
        std::memcpy(&word, &value, sizeof(word));
        return word;
    };
    const uint32_t words[] = {
        front.known ? 1u : 0u,
        (front.trader ? 1u : 0u) | (front.crier ? 2u : 0u) | (front.has_keeper_name ? 4u : 0u) |
            (front.owner ? 8u : 0u) | (front.sale_known ? 16u : 0u),
        bits(front.stars), bits(front.wealth), bits(front.owner_discount),
        bits(front.love), bits(front.hate), bits(front.fear), bits(front.special),
        bits(front.sale_factor), static_cast<uint32_t>(front.sale_days),
    };
    if (out_words != nullptr) {
        for (uint32_t i = 0; i < word_capacity && i < sizeof(words) / sizeof(words[0]); ++i) {
            out_words[i] = words[i];
        }
    }
    if (text != nullptr && text_capacity > 0u) {
        uint32_t at = 0;
        for (const char* piece : {front.name_key, front.anecdote_key, front.keeper_name, front.title_key}) {
            for (const char* c = piece; *c != '\0' && at + 1u < text_capacity; ++c) {
                text[at++] = *c;
            }
            if (at < text_capacity) {
                text[at++] = '\0';
            }
        }
    }
    return front.known ? 1u : 0u;
}


/// The active SALES AND SHORTAGES — the world map's `Sales` rows. Two words each:
/// {nameTagHash, isShortage}.
///
/// `record+20` is `NameTagHash`, a RAW FNV-1 text key rather than a string — `sub_829A40C0`
/// copies it to a stack dword and hands its address straight to `TextManager_GetString`. So this
/// export hands across a hash, exactly like the regions one, and no string crosses the boundary.
///
/// THE CHAIN, verified in disassembly (`sub_8246EC10`, 0x8246EC54..0x8246EC78):
///
///     lwz r11, dword_83496AB8 ; lwz r11, 0xC(r11) ; lwz r10, 0x58(r11)
///     lwz r9,  4(r10)         ; lwz r11, 0x64(r9)     the SalesAndShortages manager
///     addi r30, r11, 0x14     ; lwz r8, 0x18(r11)     the list object and its sentinel
///     lwz r31, 0(r8)                                  the first node; node+0 is `next`
///
/// The record is at `node+8`, 56 bytes, and its serializer `sub_82602CB8` names every field:
/// `+20` NameTagHash, `+36` Active, `+40` PriceMultiplier, `+48` RecordId. Selection is
/// `Active != 0` and the multiplier off 1.0 — BELOW is a sale, ABOVE a shortage, and the world
/// map lists both.
///
/// Both passes are inside `sub_8246EC10`: it fills one temporary intrusive list twice, first
/// with `Active && multiplier < 1.0`, then `Active && multiplier > 1.0`, and emits rows in that
/// order. Exactly 1.0 is admitted by neither. The row fields it reads off each node — `k[7]`,
/// `k[8]`, `k[9]`, `k[3] - today + k[2]` and the float at `k+48` — are the five this export
/// hands across, measured from the same node base.
///
/// The manager is destroyed and reallocated wholesale on level reset (`sub_8234EF58`), so the
/// chain is re-walked every call and never cached; the walk is also bounded, because a torn
/// `next` on an intrusive list would otherwise loop forever.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetSales(uint32_t* words, uint32_t word_capacity) {
    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0;
    }

    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0;
    }

    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };

    static constexpr uint32_t kSalesHops[] = {0xCu, 0x58u, 0x4u, 0x64u};

    uint32_t at = GuestWordAt(base, refii::guest::Address(0x83496AB8u));
    for (const uint32_t hop : kSalesHops) {
        if (!plausible(at)) {
            return 0;
        }

        at = GuestWordAt(base, at + hop);
    }

    const uint32_t manager = at;
    if (!plausible(manager)) {
        return 0;
    }

    const uint32_t sentinel = GuestWordAt(base, manager + 0x18u);
    if (!plausible(sentinel)) {
        return 0;
    }

    constexpr uint32_t kMaxSales = 64u;

    // FIVE WORDS, not two. The sales PAGE shows a description, a region and a countdown beside
    // the title, and `sub_829AAB50` reads all of them off the same record: `+24` and `+28` are
    // Babel key hashes like `+20`, and the days left is
    // `Duration - currentDayCount + activationDay` — the day the sale started is at `+0` and
    // its length at `+4`. Two words made the row but left the page blank.
    constexpr uint32_t kWordsPerSale = 5u;

    // The world's game-time manager, for the day the countdown is measured against.
    uint32_t clock = GuestWordAt(base, refii::guest::Address(0x83496AB8u));
    for (const uint32_t hop : {0xCu, 0x58u, 0x4u, 0x14u}) {
        clock = plausible(clock) ? GuestWordAt(base, clock + hop) : 0u;
    }

    const uint32_t today = plausible(clock) ? GuestWordAt(base, clock + 8u) : 0u;

    // Sales first, then shortages: the guest's row order.
    uint32_t found = 0;

    const auto pass = [&](bool shortage) {
        uint32_t node = GuestWordAt(base, sentinel);

        for (uint32_t step = 0; step < kMaxSales && plausible(node) && node != sentinel; ++step) {
            const uint32_t record = node + 8u;

            if (GuestByteAt(base, record + 36u) != 0u) {
                const uint32_t raw = GuestWordAt(base, record + 40u);
                float multiplier = 1.0f;
                std::memcpy(&multiplier, &raw, sizeof(multiplier));

                // Strict on both sides: exactly 1.0 is neither, and the guest lists neither.
                if (shortage ? multiplier > 1.0f : multiplier < 1.0f) {
                    if (words != nullptr && (found * kWordsPerSale + 4u) < word_capacity) {
                        uint32_t* row = words + found * kWordsPerSale;
                        row[0] = GuestWordAt(base, record + 20u);   // NameTag key hash
                        row[1] = GuestWordAt(base, record + 24u);   // DescriptionTag key hash
                        row[2] = GuestWordAt(base, record + 28u);   // RegionTag key hash
                        row[3] = GuestWordAt(base, record + 4u) - today +
                                 GuestWordAt(base, record);         // days left
                        row[4] = raw;                               // PriceMultiplier, raw bits
                    }

                    ++found;
                }
            }

            node = GuestWordAt(base, node);
        }
    };

    pass(/*shortage=*/false);
    pass(/*shortage=*/true);

    return found;
}


/// ONE SHOP ROW'S ASKING PRICE, by ticket.
///
/// What a shop charges is NOT the item's worth, so the item book's `ValueValue` cannot answer
/// for `PriceValue`. `sub_82992F90` — the guest's own price display — takes the shopkeeper off
/// screen 22, its `CECShopkeeper` (27), and calls `sub_82872910` to buy or `sub_828727B8` to
/// sell; both weight a base price by the shopkeeper's opinion axes and the shop's wealth, and
/// buy multiplies where sell divides, so there is no ratio to reproduce.
///
/// Named by the row's per-population TICKET. The pump answers a tick later while screen 22
/// stands, so the reply carries the ticket it is for and the page must check it.
REFII_HOST_ABI_EXPORT void RefiiHostSetShopPrice(uint32_t ticket, uint32_t sell) {
    refii::vfs::RequestShopPrice(ticket, sell != 0u);
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetShopPrice(uint32_t* out_ticket, int32_t* out_price,
                                                     uint32_t* out_record) {
    const refii::vfs::ShopPrice answer = refii::vfs::ShopPriceSnapshot();

    if (out_ticket != nullptr) {
        *out_ticket = answer.ticket;
    }

    if (out_price != nullptr) {
        *out_price = answer.price;
    }

    if (out_record != nullptr) {
        *out_record = answer.record;
    }

    return answer.known ? 1u : 0u;
}


/// A PLAYER'S PROPERTIES: the records of their hero's CECPlayerProperties (comp69: *(props+28) the
/// list's sentinel, the record at node+8, "PlayerBuildingData": +0/+4 the building's UID, +8 its
/// BuildingName tag, +12 marital home, +13 rented out, +14 dungeon, +15 home, +18 tenants,
/// +19 workers, +28 income per drop, +44 value, +48 bought for), with each building's condition and
/// a full repair's bill (core/property_condition.h). `player` 1 or 2, or 0 for the hero whose menus
/// are open (ResolvePlayerHero). One record per line: `uid(hex) \t name tag \t flags \t income
/// \t value \t condition \t repair bill \t bought for`, flags bit 0 marital, 1 rented, 2 dungeon, 3 home,
/// 4 tenants, 5 workers, 6 shared with the holder's partner (core/hero_partners.cpp). Returns the
/// byte count.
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
    std::string text;
    const uint32_t head = GuestWordAt(base, props + 28u);
    uint32_t node = heap(head) ? GuestWordAt(base, head) : 0u;
    for (uint32_t n = 0; heap(node) && node != head && n < 256u; ++n, node = GuestWordAt(base, node)) {
        const uint32_t record = GuestWordAt(base, node + 8u);
        if (!heap(record)) {
            continue;
        }
        const uint64_t uid = (static_cast<uint64_t>(GuestWordAt(base, record)) << 32) | GuestWordAt(base, record + 4u);
        const uint32_t rep = GuestWordAt(base, record + 8u);
        const uint32_t chars = heap(rep) ? GuestWordAt(base, rep) : 0u;
        std::string name;
        for (uint32_t i = 0; heap(chars) && i < 128u; ++i) {
            const char c = static_cast<char>(GuestByteAt(base, chars + i));
            if (c == '\0') {
                break;
            }
            name.push_back(c == '\t' || c == '\n' ? ' ' : c);
        }
        uint32_t flags = 0u;
        flags |= GuestByteAt(base, record + 12u) != 0u ? 1u : 0u;
        flags |= GuestByteAt(base, record + 13u) != 0u ? 2u : 0u;
        flags |= GuestByteAt(base, record + 14u) != 0u ? 4u : 0u;
        flags |= GuestByteAt(base, record + 15u) != 0u ? 8u : 0u;
        flags |= GuestByteAt(base, record + 18u) != 0u ? 16u : 0u;
        flags |= GuestByteAt(base, record + 19u) != 0u ? 32u : 0u;
        const uint64_t co_owner = refii_bridge_coowner(uid);
        flags |= co_owner != 0u && refii_bridge_partner_kind(holder, co_owner) > 0 ? 64u : 0u;
        const int32_t income = static_cast<int32_t>(GuestWordAt(base, record + 28u));
        const int32_t value = static_cast<int32_t>(GuestWordAt(base, record + 44u));
        float condition = 1.0f;
        const std::string key = refii::property::ConditionKey(uid);
        refii_bridge_player_get(1, key.c_str(), key.size(), &condition);
        condition = std::clamp(condition, 0.0f, 1.0f);
        const int32_t bought = static_cast<int32_t>(GuestWordAt(base, record + 48u));
        char line[512];
        std::snprintf(line, sizeof(line), "%016llX\t%s\t%u\t%d\t%d\t%.4f\t%d\t%d\n",
                      static_cast<unsigned long long>(uid), name.c_str(), flags, income, value, condition,
                      refii::property::RepairCost(value, condition), bought);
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

/// The world map's property row: names the UID the pump samples screen 28's numbers for (0 for
/// none) — see SamplePropertyEstate.
REFII_HOST_ABI_EXPORT void RefiiHostRequestPropertyEstate(uint64_t uid) {
    refii::vfs::RequestPropertyEstate(uid);
}

/// The answer for `uid`, in RefiiHostGetRealEstate's fifteen words. Returns 1 when the building
/// was sampled (its region is loaded), 0 when it was not or the answer is another row's.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetPropertyEstate(uint64_t uid, uint32_t* out_words, uint32_t word_capacity,
                                                         char* occupant, uint32_t occupant_capacity) {
    uint64_t answered = 0u;
    const refii::vfs::RealEstate estate = refii::vfs::PropertyEstateSnapshot(&answered);
    if (answered != uid || !estate.known) {
        return 0u;
    }
    WriteOut(estate.occupant, occupant, occupant_capacity);
    const uint32_t words[] = {
        estate.record,
        estate.type_mask,
        estate.owned ? 1u : 0u,
        estate.has_tenant ? 1u : 0u,
        static_cast<uint32_t>(estate.value),
        static_cast<uint32_t>(estate.economy),
        static_cast<uint32_t>(estate.decoration),
        static_cast<uint32_t>(estate.income),
        static_cast<uint32_t>(estate.sale_price),
        static_cast<uint32_t>(estate.selling_fees),
        static_cast<uint32_t>(estate.not_vacant),
        static_cast<uint32_t>(estate.owner_killed),
        static_cast<uint32_t>(estate.hero_opinion),
        estate.bonuses_record,
        estate.title_record,
    };
    if (out_words != nullptr) {
        const uint32_t count = std::min<uint32_t>(word_capacity, sizeof(words) / sizeof(words[0]));
        for (uint32_t i = 0; i < count; ++i) {
            out_words[i] = words[i];
        }
    }
    return 1u;
}

/// Sets the partnership in both heroes' saved values (0 ends it, 1 business, 2 married). Returns
/// 1 when both identities are known.
REFII_HOST_ABI_EXPORT int32_t RefiiHostSetPartnership(int32_t kind) { return refii_bridge_partnership_set(kind); }

}  // extern "C"
