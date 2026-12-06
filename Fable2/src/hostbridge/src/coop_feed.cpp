// refii - Fable 2 host bridge co-op session, partner, prompt, and RexNet feeds.

#include "fable2_bridge_internal.h"

#if defined(REXGLUE_ENABLE_REXNET)
#include <rex/net/rexnet.h>
#include <rex/net/rexnet_ffi.h>
#include <rex/net/pseudonym.h>
#endif

using namespace refii::hostcore;
using namespace refii::fable2::bridge;

#if defined(REXGLUE_ENABLE_REXNET)
namespace refii::fable2::bridge {

/// `g_XrnmNetContext` — IDA names it; `sub_822EDCF0` reads the admit gates off it.
constexpr refii::guest::Addr kXrnmNetContext{0x83497490u};

/// Are we hosting a session at all — the session machinery's byte, never ours to write.
constexpr uint32_t kNetHostingByte = 0xF3u;

/// Will we admit a joiner: `XboxLive.SetSessionJoinable`'s byte.
constexpr uint32_t kNetJoinableByte = 0xF5u;

/// `g_XrnmNetContext`, or 0 when the guest has none yet.
uint32_t NetContext(const uint8_t* base) {
    const uint32_t context = base == nullptr ? 0u : GuestWordAt(base, kXrnmNetContext);
    return NetPlausible(context) ? context : 0u;
}

/// The guest's own bytes say it is in a session as a joiner: `g_XrnmNetContext` +52 session,
/// +54 joiner. TitleCallbacks::guest_joined_session.
bool GuestJoinedSession(const uint8_t* base) {
    const uint32_t context = NetContext(base);
    return context != 0u && GuestByteAt(base, context + 52u) != 0u &&
           GuestByteAt(base, context + 54u) != 0u;
}

}  // namespace refii::fable2::bridge
#endif

namespace {

/// The pad bound to player-map key 1 or 2, or 0xFFFFFFFF — `Player+0x28`, stored by the
/// Player ctor `sub_82389938` (`stw r5, 0x28(r31)` at 0x8238998c) from the joining pad. The
/// map is the only source of the pad; the ENTITY for a key is `PlayerEntityForKey`'s.
uint32_t PlayerPadForKey(const uint8_t* base, uint32_t wanted) {
    const uint32_t record = PlayerMapRecordForKey(base, wanted);
    return record == 0u ? 0xFFFFFFFFu : GuestWordAt(base, record + 0x28u);
}

/// The co-op screen's handler, off the same screen map the preview export walks, or 0 when screen
/// 24 is not the current screen. `step` is the walk step that refused, for a once-per-cause log.
static uint32_t CoopScreenHandler(uint8_t* base, int* step, uint32_t* detail) {
    const auto read32 = [base](uint32_t at) { return GuestWordAt(base, at); };
    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };
    const auto refuse = [&](int at, uint32_t why) {
        *step = at;
        *detail = why;
        return 0u;
    };

    const uint32_t gui = read32(refii::guest::Address(0x83496B08u));
    if (!plausible(gui) || read32(gui) != refii::guest::Address(0x82001610u)) return refuse(1, gui);
    const uint32_t manager = read32(gui + 56u);
    const uint32_t owner = read32(gui + 28u);
    if (!plausible(manager) || !plausible(owner)) return refuse(2, manager);
    if (refii::guest::ScreenIdToTu1(read32(manager + 4u)) != 24u) return refuse(3, read32(manager + 4u));

    const uint32_t end_node = read32(owner + 72u);
    if (!plausible(end_node)) return refuse(4, end_node);
    uint32_t node = read32(end_node + 4u);
    uint32_t handler = 0;
    for (uint32_t walk = 0; walk < 64u && plausible(node) && node != end_node; ++walk) {
        const uint32_t key = refii::guest::ScreenIdToTu1(read32(node + 12u));
        if (key == 24u) { handler = read32(node + 16u); break; }
        node = read32(node + (24u < key ? 0u : 8u));
    }
    if (!plausible(handler)) return refuse(5, handler);
    *step = 0;
    *detail = handler;
    return handler;
}

}  // namespace

extern "C" {

/// The next question a co-op script put to the partner: 1 with its ticket, kind (1 sleep, 2 sex,
/// 0 a mod's own question, its words in `text`), asking player and detail (the sleep type); 0 when
/// none is waiting.
REFII_HOST_ABI_EXPORT int32_t RefiiHostConsentTake(uint32_t* ticket, int32_t* kind, int32_t* asker, int32_t* detail,
                                                   char* text, uint32_t capacity) {
    if (ticket == nullptr || kind == nullptr || asker == nullptr || detail == nullptr) {
        return 0;
    }
    return refii_bridge_consent_take(ticket, kind, asker, detail, text, capacity);
}

/// The partner's answer to a question taken with RefiiHostConsentTake.
REFII_HOST_ABI_EXPORT void RefiiHostConsentGive(uint32_t ticket, int32_t yes) { refii_bridge_consent_give(ticket, yes); }

/// The player who owns the open in-game GUI: 2 when player two opened it (the guest routes their
/// pause to the henchman root and only they may close it), else 1. Sampled once per guest tick;
/// meaningful while a menu is open.
REFII_HOST_ABI_EXPORT int RefiiHostGetMenuOwner(void) { return refii_bridge_menu_owner_two() != 0 ? 2 : 1; }

/// The player whose expression wheel is open, 0 for none, as the wheel's open and close state it
/// (lhGuiManager OpenExpressionWheel TU1 0x8236F110 / disc 0x82337310, CloseExpressionWheel
/// 0x8236F340 / 0x82337540; mod_events.cpp).
REFII_HOST_ABI_EXPORT int RefiiHostGetExpressionWheelPlayer(void) { return refii_bridge_expression_wheel_player(); }

REFII_HOST_ABI_EXPORT int RefiiHostTakeExitRefused(void) { return refii_bridge_take_exit_refused(); }

/// The things whose use prompt answers player two this frame (coop_hero_hooks.cpp, the nearer
/// player rule), for seating their prompt icons in player two's half. Returns the count written.
REFII_HOST_ABI_EXPORT int RefiiHostGetExitWaiting(void) { return refii_bridge_exit_waiting(); }

/// The things whose use prompt only player two sees this frame (player one's half hides them):
/// each prompt's in-range test is run for both players (coop_hero_hooks.cpp). Returns the count.
REFII_HOST_ABI_EXPORT int RefiiHostGetPlayerOneHiddenPrompts(uint32_t* out, int capacity) {
    return refii_bridge_prompts_one_hidden(out, capacity);
}

/// Player two's own hold-to-use meter on split screen: the fraction 0..1, and whether they hold A.
/// The guest keeps one, for player one; player two's is integrated at the guest's own rates and
/// completes through the guest's own use (coop_hero_hooks.cpp).
/// Player two's own hold-to-use prompt in local co-op (the guest keeps one, player one's; player
/// two's is kept beside it, coop_hero_hooks.cpp): 1 with its guest world point (3 floats) and
/// title (UTF-8), 0 when they have none.
REFII_HOST_ABI_EXPORT int RefiiHostGetPlayerTwoHoldPrompt(float* out_at, char* title, uint32_t capacity) {
    return refii_bridge_player_two_hold_prompt_get(out_at, title, capacity);
}

/// Local co-op: the use-prompt text the player the guest's prompt is NOT for would be shown, per
/// thing (coop_hero_hooks.cpp, the dry pass): `thing \t player \t title` lines, UTF-8. Returns
/// the byte count, 0 when none or the buffer is short.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetPromptTitles(char* out, uint32_t capacity) {
    return refii_bridge_prompt_titles(out, capacity);
}

REFII_HOST_ABI_EXPORT int RefiiHostGetPlayerTwoHold(float* out_fraction, int* out_pressed) {
    float fraction = 0.0f;
    int32_t pressed = 0;
    refii_bridge_player_two_hold(&fraction, &pressed);
    if (out_fraction != nullptr) *out_fraction = fraction;
    if (out_pressed != nullptr) *out_pressed = pressed;
    return 1;
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetExitRequest(float* out_xyz) {
    return refii_bridge_exit_request(out_xyz);
}

REFII_HOST_ABI_EXPORT int RefiiHostGetPlayerTwoPrompts(uint32_t* out, int capacity) {
    return refii_bridge_prompts_two(out, capacity);
}

/// THE CO-OP SCREEN'S STATE (screen 24) — see `CoopScreen` in hero_derived.h. Twenty-two words:
/// known, session, online client, right signed in, accepted left/right, peer ready, flags
/// 297/298, child, child level, right save user, save chosen, three pickboxes' selected /
/// enabled / frame state, then the two profile widgets' states.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetCoopState(uint32_t* out_words, uint32_t word_capacity) {
    const refii::vfs::CoopScreen coop = refii::vfs::CoopScreenSnapshot();
    const uint32_t words[] = {
        coop.known ? 1u : 0u,
        static_cast<uint32_t>(coop.session),
        coop.online_client ? 1u : 0u,
        coop.right_signed_in ? 1u : 0u,
        coop.accepted_left ? 1u : 0u,
        coop.accepted_right ? 1u : 0u,
        coop.peer_ready ? 1u : 0u,
        coop.flag297 ? 1u : 0u,
        coop.flag298 ? 1u : 0u,
        coop.child ? 1u : 0u,
        coop.child_level ? 1u : 0u,
        static_cast<uint32_t>(coop.user_right_save),
        coop.save_chosen ? 1u : 0u,
        static_cast<uint32_t>(coop.pick_selected[0]),
        static_cast<uint32_t>(coop.pick_selected[1]),
        static_cast<uint32_t>(coop.pick_selected[2]),
        (coop.pick_enabled[0] ? 1u : 0u) | (coop.pick_enabled[1] ? 2u : 0u) | (coop.pick_enabled[2] ? 4u : 0u),
        static_cast<uint32_t>(coop.pick_state[0]),
        static_cast<uint32_t>(coop.pick_state[1]),
        static_cast<uint32_t>(coop.pick_state[2]),
        static_cast<uint32_t>(coop.profile_left),
        static_cast<uint32_t>(coop.profile_right),
    };
    if (out_words != nullptr) {
        for (uint32_t i = 0; i < word_capacity && i < sizeof(words) / sizeof(words[0]); ++i) {
            out_words[i] = words[i];
        }
    }
    return coop.known ? 1u : 0u;
}

/// The chosen co-op hero save's name, or 0 bytes when none is chosen.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetCoopHeroSaveName(char* out, uint32_t capacity) {
    if (out != nullptr && capacity != 0) out[0] = '\0';
    auto* memory = SafeKernelMemory();
    if (memory == nullptr) return 0;
    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) return 0;
    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };
    const uint32_t root = GuestWordAt(base, refii::guest::Address(0x83496AB8u));
    const uint32_t game = plausible(root) ? GuestWordAt(base, root + 12u) : 0u;
    const uint32_t saves = plausible(game) ? GuestWordAt(base, game + 148u) : 0u;
    if (!plausible(saves)) return 0;
    const std::string name = ReadGuestString(base, saves + 4u);
    WriteOut(name, out, capacity);
    return static_cast<uint32_t>(name.size());
}

/// The hero's looks that no other export carries. Returns 1 when the hero has component 57.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetHeroLooks(uint32_t* out_face, float* out_fat,
                                                     float* out_height, float* out_tan) {
    if (out_face != nullptr) *out_face = 0;
    if (out_fat != nullptr) *out_fat = 0.0f;
    if (out_height != nullptr) *out_height = 0.0f;
    if (out_tan != nullptr) *out_tan = 0.0f;
    auto* memory = SafeKernelMemory();
    if (memory == nullptr) return 0;
    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) return 0;
    const auto read_float = [base](uint32_t at) {
        const uint32_t word = GuestWordAt(base, at);
        float value = 0.0f;
        std::memcpy(&value, &word, sizeof(value));
        return value;
    };
    const uint32_t hero = ResolvePlayerHero(base);
    const uint32_t stats = hero != 0u ? EntityComponent(base, hero, 57u) : 0u;
    const uint32_t morph = hero != 0u ? EntityComponent(base, hero, 17u) : 0u;
    if (stats == 0u) return 0;
    if (out_face != nullptr && morph != 0u) *out_face = GuestWordAt(base, morph + 180u);
    if (out_fat != nullptr) *out_fat = read_float(stats + 56u);
    if (out_height != nullptr) *out_height = read_float(stats + 60u);
    if (out_tan != nullptr) *out_tan = read_float(stats + 52u);
    return 1;
}

/// The hero's equipped weapons as record ids: `sub_824AD108` stores the weapon entity's `+28`
/// into `comp28+84` (melee, 0x824AD264) or `+88` (ranged, 0x824AD400), and a live read
/// confirmed the slot holds a bare id, not a pointer. 0 for an empty slot. Returns 1 when the
/// hero has a weapon set at all.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetHeroWeapons(uint32_t* out_melee, uint32_t* out_ranged) {
    if (out_melee != nullptr) *out_melee = 0;
    if (out_ranged != nullptr) *out_ranged = 0;
    auto* memory = SafeKernelMemory();
    if (memory == nullptr) return 0;
    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) return 0;

    const uint32_t hero = ResolvePlayerHero(base);
    const uint32_t weapons = hero != 0u ? EntityComponent(base, hero, 28u) : 0u;
    if (weapons == 0u) return 0;

    if (out_melee != nullptr) *out_melee = GuestWordAt(base, weapons + 84u);
    if (out_ranged != nullptr) *out_ranged = GuestWordAt(base, weapons + 88u);
    return 1;
}

/// The weapon switches the menu has PENDING, as the ids the weapon rows carry; 0 for none
/// (ABI 236). The weapons list emphasises a pending choice before the weapon in hand
/// (`sub_826D0C08`): the two tracked handles at `*(*(0x83496B08) + 52)` — `+0` melee, `+16`
/// ranged (`sub_8218DF38` copies, 0x826d0d30 / 0x826d0d5c) — each object's `+4` against the
/// row's item (0x826d0d7c / 0x826d0d90); the held weapon of a class is emphasised only while
/// that class has nothing pending (0x826d0e04). The swap itself lands when play resumes.
/// Returns how many are pending.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetPendingWeapons(uint32_t* out_melee, uint32_t* out_ranged) {
    if (out_melee != nullptr) *out_melee = 0;
    if (out_ranged != nullptr) *out_ranged = 0;
    auto* memory = SafeKernelMemory();
    if (memory == nullptr) return 0;
    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) return 0;

    const uint32_t gui = GuestWordAt(base, refii::guest::Address(0x83496B08u));
    const uint32_t pending = gui != 0u ? GuestWordAt(base, gui + 52u) : 0u;
    if (pending == 0u) return 0;

    uint32_t found = 0;
    const uint32_t melee = GuestWordAt(base, pending);
    if (melee != 0u) {
        if (out_melee != nullptr) *out_melee = GuestWordAt(base, melee + 4u);
        ++found;
    }
    const uint32_t ranged = GuestWordAt(base, pending + 16u);
    if (ranged != 0u) {
        if (out_ranged != nullptr) *out_ranged = GuestWordAt(base, ranged + 4u);
        ++found;
    }
    return found;
}

/// The item entities a player holds, as net ids (ABI 135, 64-bit since 170). Component 24
/// entries of 12 bytes at `+16..+20`, holder at entry+8, item = `*holder` (`sub_824FB4E8`).
/// An item is melee or ranged by the guest's own test (`sub_824AD108` at 0x824AD254): component
/// 179's `+12` through `sub_82561420` — 2..4 melee, 5..8 ranged. Component 28's `+84`/`+88` are
/// NOT the key: on a body the client controls, the client's weapon-set message (`sub_824AB0A0`,
/// 0x824AB0BC..) zeroes both and refills them with entity id words, so on the host player two's
/// read 0/0 while both weapons hung on the body (2026-10-08) and the joiner was never told which
/// replicas to attach. The first held item of each class answers. The net
/// id is the entity's 64-bit uid, high word `entity+20`, low word `entity+24` — `sub_821B2390`
/// returns `(entity+0x14 << 32) | entity+0x18` on the host, and `sub_82334A60(manager, id)`
/// takes that whole value in r4. An entity made on the host carries its creation counter in the
/// HIGH word (`sub_8238B9C8`: `{counter, 0}`), so the low word alone reads as zero and names
/// nothing. Returns how many of the two were found.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetCoopHeldUids(uint32_t player, uint64_t* out_melee,
                                                        uint64_t* out_ranged) {
    if (out_melee != nullptr) *out_melee = 0u;
    if (out_ranged != nullptr) *out_ranged = 0u;
    auto* memory = SafeKernelMemory();
    if (memory == nullptr) return 0u;
    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) return 0u;
    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };
    const uint32_t entity = PlayerEntityForKey(base, player);
    if (entity == 0u) return 0u;
    const uint32_t held = EntityComponent(base, entity, 24u);
    if (held == 0u) return 0u;
    const uint32_t begin = GuestWordAt(base, held + 16u);
    const uint32_t end = GuestWordAt(base, held + 20u);
    if (!plausible(begin) || end < begin || (end - begin) > 12u * 64u) return 0u;
    uint32_t found = 0u;
    for (uint32_t at = begin; at + 12u <= end; at += 12u) {
        const uint32_t holder = GuestWordAt(base, at + 8u);
        if (!plausible(holder)) continue;
        const uint32_t item = GuestWordAt(base, holder);
        if (!plausible(item) || (GuestByteAt(base, item + 144u) & 0x40u) == 0u) continue;
        const uint32_t kind = EntityComponent(base, item, 179u);
        if (kind == 0u) continue;
        const uint32_t type = GuestWordAt(base, kind + 12u);
        const bool melee = type >= 2u && type <= 4u;
        const bool ranged = type >= 5u && type <= 8u;
        const uint64_t net = (static_cast<uint64_t>(GuestWordAt(base, item + 20u)) << 32) |
                             GuestWordAt(base, item + 24u);
        if (melee && out_melee != nullptr && *out_melee == 0u) {
            *out_melee = net;
            ++found;
        } else if (ranged && out_ranged != nullptr && *out_ranged == 0u) {
            *out_ranged = net;
            ++found;
        }
    }
    return found;
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetCoopSession(uint32_t* out_words, uint32_t capacity) {
    // [0] manager present, [1] session, [2] host, [3] client, [4] lost, [5] client joined,
    // [6] peer count, [7] player one entity, [8] player two entity, [9] game+140 copy present,
    // [10] game+284 — 0 front end, 1 game, 2 LOCAL co-op (the guest's own `IsLocalCoopGame`,
    // `sub_82340300`; set by `Coop_SetSharedScreenMode` 0x8233c34c), [11] player two's pad or
    // 0xFFFFFFFF. Words 10-11 are written only for a caller that asks for them.
    constexpr uint32_t kWords = 10u;
    constexpr uint32_t kLocalWords = 12u;
    if (out_words == nullptr || capacity < kWords) return 0;
    const uint32_t written = capacity >= kLocalWords ? kLocalWords : kWords;
    for (uint32_t i = 0; i < written; ++i) out_words[i] = 0u;
    auto* memory = SafeKernelMemory();
    if (memory == nullptr) return 0;
    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) return 0;
    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };

    const uint32_t manager = GuestWordAt(base, refii::guest::Address(0x83497490u));
    if (plausible(manager)) {
        out_words[0] = 1u;
        out_words[1] = GuestByteAt(base, manager + 52u);
        out_words[2] = GuestByteAt(base, manager + 53u);
        out_words[3] = GuestByteAt(base, manager + 54u);
        out_words[4] = GuestByteAt(base, manager + 238u);
        out_words[5] = GuestByteAt(base, manager + 221u);
        out_words[6] = GuestWordAt(base, manager + 100u);
    }
    out_words[7] = PlayerEntityForKey(base, 1u);
    out_words[8] = PlayerEntityForKey(base, 2u);
    const uint32_t root = GuestWordAt(base, refii::guest::Address(0x83496AB8u));
    const uint32_t game = plausible(root) ? GuestWordAt(base, root + 12u) : 0u;
    out_words[9] = plausible(game) && plausible(GuestWordAt(base, game + 140u)) ? 1u : 0u;
    if (written == kLocalWords) {
        out_words[10] = plausible(game) ? GuestWordAt(base, game + 284u) : 0u;
        out_words[11] = PlayerPadForKey(base, 2u);
    }
    return written;
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetCoopPlayerEntities(uint32_t* out_one, uint32_t* out_two) {
    if (out_one != nullptr) *out_one = 0;
    if (out_two != nullptr) *out_two = 0;
    auto* memory = SafeKernelMemory();
    if (memory == nullptr) return 0;
    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) return 0;
    if (out_one != nullptr) *out_one = PlayerEntityForKey(base, 1u);
    if (out_two != nullptr) *out_two = PlayerEntityForKey(base, 2u);
    return 1;
}

/// Both co-op screen figures, as words: [0] player two's henchman entity (`screen+276`), [1] its
/// preview ticket (`screen+284`), [2] player one's mannequin entity, [3] its ticket
/// (`screen+280`). The original spawns player one's figure itself — `sub_82436548` calls
/// `sub_826D7650(previewManager, sub_8222C1B8(players[0]), "LeftPage.model_proxy.model")`
/// (0x82436A2C), a `CreatureHeroMannequin*` dressed from the hero by component 192 — and keeps
/// only the ticket, so the entity is found in the preview manager `*(GUI+8)`: records
/// `*(pm+56)..*(pm+60)`, stride 24, `+4` entity holder, `+16` ticket. A word is 0 for a figure not
/// standing. Returns the words written, 0 when the screen is not up.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetCoopFigures(uint32_t* out_words, uint32_t capacity) {
    constexpr uint32_t kWords = 4u;
    if (out_words == nullptr || capacity < kWords) return 0;
    for (uint32_t i = 0; i < kWords; ++i) out_words[i] = 0u;
    auto* memory = SafeKernelMemory();
    if (memory == nullptr) return 0;
    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) return 0;
    const auto read32 = [base](uint32_t at) { return GuestWordAt(base, at); };
    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };

    int step = 0;
    uint32_t detail = 0;
    const uint32_t handler = CoopScreenHandler(base, &step, &detail);
    if (handler == 0u) return 0;

    const uint32_t henchman = read32(handler + 276u);
    if (plausible(henchman)) {
        out_words[0] = henchman;
        out_words[1] = read32(handler + 284u);
    }

    const uint32_t ticket = read32(handler + 280u);
    const uint32_t gui = read32(refii::guest::Address(0x83496B08u));
    const uint32_t previews = plausible(gui) ? read32(gui + 8u) : 0u;
    if (ticket != 0u && plausible(previews)) {
        const uint32_t begin = read32(previews + 56u);
        const uint32_t end = read32(previews + 60u);
        if (plausible(begin) && end >= begin && end - begin <= 24u * 64u) {
            for (uint32_t record = begin; record + 24u <= end; record += 24u) {
                if (read32(record + 16u) != ticket) continue;
                const uint32_t holder = read32(record + 4u);
                const uint32_t entity = plausible(holder) ? read32(holder) : 0u;
                if (plausible(entity)) {
                    out_words[2] = entity;
                    out_words[3] = ticket;
                }
                break;
            }
        }
    }
    return kWords;
}

/// The co-op screen's state, as words, for a host that draws the screen: [0] the left page's
/// focused row (`+44`), [1] the left page accepted (`+48`), [2] the right page's focused row
/// (`+156`), [3] the right page accepted (`+160`), [4] the save picker open (`+304`), [5] its
/// cursor (`+392`), [6] 0 (the first card is stated: `@CoopPicker.Open`, gui_headless_presentation.cpp),
/// [7] the saves listed (`+404..+408`), [8] a
/// bit per save whose header parsed (`*(+452) + 40i + 24`; A is refused on the others at
/// 0x82438DB4), [9] closing (`+268`). Verified against `sub_82434DD8` (the two row maps and
/// their focus/accept words), `sub_8243B070` (base slot by count, the header walk) and
/// `sub_82439738` (the cursor and its `min(count, 6)` bound).
///
/// The picker's card text is written to `text` as NUL-separated UTF-8 in save order — the
/// finished strings `sub_8243B678` builds into `+436` (display name, level, context line, or the
/// corrupt-save warning), the same LHStrings `sub_8243B618` puts on `loadgame.SaveGameDescription`.
/// Returns the words written, 0 when screen 24 is not up.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetCoopScreen(uint32_t* out_words, uint32_t capacity, char* text,
                                                      uint32_t text_capacity) {
    constexpr uint32_t kWords = 10u;
    if (text != nullptr && text_capacity > 0u) text[0] = '\0';
    if (out_words == nullptr || capacity < kWords) return 0;
    for (uint32_t i = 0; i < kWords; ++i) out_words[i] = 0u;
    auto* memory = SafeKernelMemory();
    if (memory == nullptr) return 0;
    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) return 0;
    const auto read32 = [base](uint32_t at) { return GuestWordAt(base, at); };
    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };

    int step = 0;
    uint32_t detail = 0;
    const uint32_t handler = CoopScreenHandler(base, &step, &detail);
    if (handler == 0u) return 0;

    out_words[0] = read32(handler + 44u);
    out_words[1] = GuestByteAt(base, handler + 48u);
    out_words[2] = read32(handler + 156u);
    out_words[3] = GuestByteAt(base, handler + 160u);
    out_words[4] = GuestByteAt(base, handler + 304u);
    out_words[5] = read32(handler + 392u);
    out_words[9] = GuestByteAt(base, handler + 268u);

    const uint32_t files_begin = read32(handler + 404u);
    const uint32_t files_end = read32(handler + 408u);
    const uint32_t count = plausible(files_begin) && files_end >= files_begin &&
                                   files_end - files_begin < 0x1000u
                               ? (files_end - files_begin) / 4u
                               : 0u;
    out_words[7] = count;

    const uint32_t headers = read32(handler + 452u);
    if (plausible(headers)) {
        for (uint32_t i = 0; i < count && i < 32u; ++i) {
            if (GuestByteAt(base, headers + (40u * i) + 24u) != 0u) out_words[8] |= 1u << i;
        }
    }

    if (text != nullptr && text_capacity > 0u) {
        const uint32_t text_begin = read32(handler + 436u);
        const uint32_t text_end = read32(handler + 440u);
        const uint32_t described = plausible(text_begin) && text_end >= text_begin &&
                                           text_end - text_begin < 0x1000u
                                       ? (text_end - text_begin) / 4u
                                       : 0u;
        uint32_t written = 0;
        for (uint32_t i = 0; i < count; ++i) {
            written += write_guest_wide_string(
                base, i < described ? text_begin + (i * 4u) : 0u, text + written,
                text_capacity > written ? text_capacity - written : 0u);
        }
    }
    return kWords;
}

/// Are we hosting, and will we admit a joiner? `hosting \t joinable`.
///
/// BOTH BYTES LIVE ON `g_XrnmNetContext` (`*(0x83497490)`), and both are read there by the
/// host's own admit test in `sub_822EDCF0`:
///
///     822edecc  lwz    r11, g_XrnmNetContext@l(r25)
///     822eded0  lbz    r10, 0xF3(r11)      ; hosting
///     822eded8  beq    cr6, loc_822EE5B0   ; not hosting -> refuse
///     822ededc  lbz    r11, 0xF5(r11)      ; joinable
///
/// +0xF3 is the session machinery's to set; +0xF5 is the one the title's own
/// `XboxLive.SetSessionJoinable` writes (`sub_8232CD28` is `*(ctx + 245) = a2`, and 245 = 0xF5).
REFII_HOST_ABI_EXPORT uint32_t RefiiNetHostState(char* out, uint32_t capacity) {
#if defined(REXGLUE_ENABLE_REXNET)
    rex::memory::Memory* memory = SafeKernelMemory();
    uint8_t* base = memory == nullptr ? nullptr : memory->virtual_membase();
    if (base == nullptr) {
        return 0;
    }

    const uint32_t context = NetContext(base);
    if (context == 0u) {
        return 0;
    }

    std::string row;
    Field(row, GuestByteAt(base, context + kNetHostingByte) != 0u ? "1" : "0", '\t');
    Field(row, GuestByteAt(base, context + kNetJoinableByte) != 0u ? "1" : "0", '\n');
    return Emit(row, out, capacity);
#else
    (void)out;
    (void)capacity;
    return 0;
#endif
}

/// Opens or closes our session to joiners — the byte `XboxLive.SetSessionJoinable` writes.
///
/// WRITTEN WHERE THE GAME READS IT rather than through the native: `sub_8232CD28` takes the
/// context bound at native registration, and that binding is not proved to be
/// `g_XrnmNetContext`. The admit test's own base is, so the byte is set there.
REFII_HOST_ABI_EXPORT int RefiiNetSetJoinable(int on) {
#if defined(REXGLUE_ENABLE_REXNET)
    rex::memory::Memory* memory = SafeKernelMemory();
    uint8_t* base = memory == nullptr ? nullptr : memory->virtual_membase();
    if (base == nullptr) {
        return 0;
    }

    const uint32_t context = NetContext(base);
    if (context == 0u) {
        return 0;
    }

    const uint8_t value = on != 0 ? 1u : 0u;
    return StoreGuest(base, context + kNetJoinableByte, &value, sizeof(value)) ? 1 : 0;
#else
    (void)on;
    return 0;
#endif
}

/// The HeroState version the pump last applied, in full, to player 1 or 2's current body — 0
/// when none has, after a reset, after that body was dropped, or when the guest memory is not
/// up. Godot acks the joiner's HeroState with it; the joiner stops resending at the ack.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetHeroStateApplied(uint32_t player) {
    if (SafeKernelMemory() == nullptr) {
        return 0u;
    }
    return refii::vfs::GuestTickPumpHeroStateApplied(player);
}



/// PLAYER TWO'S TARGETED READOUT on split screen. The guest keeps ONE readout, for the local hero
/// (`sub_82176808` on the block at `*(*(GUI+32)+112)`, its target set from hero one's targeting
/// only, `sub_8218FC60`), so player two's is built here from the SAME reads the guest's driver
/// makes, for hero two's own focus target (component 77, `GetFocusTarget` `sub_82843C40`:
/// `*(*(comp77 + 0xC8))`):
///   raised       — the target alive (+144 & 0x40) and a citizen (+36 bit 26 or +48 bit 1);
///   gift / axis  — component 131's first pending record (0x82176c4c..0x82176cd8): `axis = rec+4`,
///                  value `(rec+8 ± 1) × ±0.5`, behind the driver's one gate, the bytes +73/+75 of
///                  `*(*(*(game+88)+4)+104)` (0x82176c10) — read as the driver reads it; the button
///                  (`sub_825DD3C8`, a call) is not stated here;
///   opinion      — the opinion component's current axis (+44 + 4·axis), from the VILLAGER'S
///                  OPINION OF PLAYER TWO (core/coop_opinion.cpp) — their base attitudes until
///                  player two has done something there;
///   marry/divorce— the guest asks hero one's family and eligibility only; not stated.
/// The title is the guest's own composition, called for this target in the pump
/// (RefiiHostGetPlayerTwoHud). Words as RefiiHostGetTargetedQuery's; returns 12.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetPlayerTwoTargetedQuery(uint32_t* out_words, uint32_t capacity) {
    auto* memory = SafeKernelMemory();
    if (memory == nullptr || out_words == nullptr || capacity < 12u) {
        return 0u;
    }
    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0u;
    }
    for (uint32_t i = 0; i < 12u; ++i) {
        out_words[i] = 0u;
    }
    const auto plausible = [](uint32_t at) { return at >= 0x10000u && at < 0xC0000000u; };
    const auto word = [base](uint32_t at) { return GuestWordAt(base, at); };
    const auto f32 = [&](uint32_t at) {
        const uint32_t bits = word(at);
        float value = 0.0f;
        std::memcpy(&value, &bits, sizeof(value));
        return value;
    };
    const auto bits = [](float value) {
        uint32_t out = 0u;
        std::memcpy(&out, &value, sizeof(out));
        return out;
    };

    const uint32_t hero = PlayerEntityForKey(base, 2u);
    const uint32_t targeting = plausible(hero) ? EntityComponent(base, hero, 77u) : 0u;
    const uint32_t holder = plausible(targeting) ? word(targeting + 0xC8u) : 0u;
    const uint32_t target = plausible(holder) ? word(holder) : 0u;
    const bool alive = plausible(target) && (GuestByteAt(base, target + 144u) & 0x40u) != 0u;
    const bool citizen = alive && (((word(target + 36u) >> 26) & 1u) != 0u || ((word(target + 48u) >> 1) & 1u) != 0u);
    if (!citizen) {
        return 12u;
    }
    out_words[0] = 1u;
    out_words[1] = target;
    out_words[2] = target;

    // Gift and axis, behind the driver's gate (0x82176c10..0x82176c28).
    uint32_t axis = 0u;
    const uint32_t game = word(word(refii::guest::Address(0x83496AB8u)) + 12u);
    const uint32_t players = plausible(game) ? word(word(game + 88u) + 4u) : 0u;
    const uint32_t gate_object = plausible(players) ? word(players + 104u) : 0u;
    const bool gate = plausible(gate_object) && GuestByteAt(base, gate_object + 75u) == 0u &&
                      GuestByteAt(base, gate_object + 73u) != 0u;
    const uint32_t wants = EntityComponent(base, target, 131u);
    if (gate && plausible(wants) && GuestByteAt(base, wants + 32u) != 0u && word(wants + 20u) != 0u) {
        const uint32_t list = word(wants + 16u);
        const uint32_t node = plausible(list) ? word(list) : 0u;
        const uint32_t record = plausible(node) && node != list ? word(node + 8u) : 0u;
        if (plausible(record)) {
            axis = word(record + 4u);
            const float raw = f32(record + 8u);
            out_words[3] = 1u;
            out_words[4] = bits(axis == 1u ? (raw - 1.0f) * -0.5f : (raw + 1.0f) * 0.5f);
        }
    }
    out_words[6] = axis + 1u;

    // Opinion: the villager's opinion of player two.
    const uint32_t opinion = EntityComponent(base, target, 47u);
    if (plausible(opinion) && axis < 5u) {
        uint8_t two[REFII_OPINION_BLOCK_BYTES];
        float value = 0.0f;
        if (refii_bridge_opinion_two_load(opinion, two) != 0) {
            uint32_t raw = 0u;
            std::memcpy(&raw, two + 20u + (4u * axis), sizeof(raw));
            raw = __builtin_bswap32(raw);
            std::memcpy(&value, &raw, sizeof(value));
        } else {
            value = f32(opinion + 24u + (4u * axis));
        }
        out_words[11] = bits(axis == 1u ? (value - 1.0f) * -0.5f : (value + 1.0f) * 0.5f);
    }
    return 12u;
}

/// PLAYER TWO'S D-PAD AND TARGETED TITLE on split screen, from the guest's own builders called
/// for hero two each tick (guest_tick_pump.cpp, SamplePlayerTwoHud). `out` takes the title, then
/// the four d-pad icon paths (up, left, down, right), newline-separated; `out_target` the entity
/// the title is for (0 when none). Returns 1 when stated, 0 off split screen.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetPlayerTwoHud(uint32_t* out_target, char* out, uint32_t capacity) {
    return refii_bridge_player_two_hud(out_target, out, capacity);
}

}  // extern "C"
