// refii - Fable 2 host bridge core lifecycle, build helpers, no-GPU driver, and shared internal helpers.

#include "fable2_bridge_internal.h"
#include "core/entity_component.h"
#include "core/players_state.h"

#if defined(REXGLUE_ENABLE_REXNET)
#include <rex/net/rexnet.h>
#include <rex/net/rexnet_ffi.h>
#include <rex/net/pseudonym.h>
#endif

using namespace refii::hostcore;
using namespace refii::fable2::bridge;

namespace refii::fable2::bridge {

std::string ReadGuestString(const uint8_t* base, uint32_t handle, std::size_t cap) {
    // Reject non-virtual ranges and unaligned handle/inner slots (e.g. freed ASCII text like "ALL]")
    // before issuing a guarded guest read. Character buffers themselves may be byte-aligned.
    const auto plausible_ptr = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u && (a & 3u) == 0u; };
    const auto plausible_chars = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };
    if (base == nullptr || !plausible_ptr(handle)) {
        return std::string();
    }
    const uint32_t inner = GuestWordAt(base, handle);
    if (inner == 0 || !plausible_ptr(inner)) {
        return std::string();
    }
    const uint32_t characters = GuestWordAt(base, inner);
    if (!plausible_chars(characters)) {
        return std::string();
    }
    // A 64-byte block at a time, never across one: a read reaches no page the characters up to the
    // NUL do not already lie on. This runs for every attachment's dummy on every guest frame.
    std::string out;
    while (out.size() < cap) {
        const uint32_t at = characters + static_cast<uint32_t>(out.size());
        const std::size_t chunk = std::min<std::size_t>(64u - (at & 63u), cap - out.size());
        char block[64];
        CopyGuest(base, at, block, chunk);
        const void* end = std::memchr(block, 0, chunk);
        if (end != nullptr) {
            out.append(block, static_cast<const char*>(end) - block);
            break;
        }
        out.append(block, chunk);
    }
    return out;
}

/// A guest WIDE string handle. The game has TWO string classes and they are not
/// interchangeable:
///
///   * `char***` — two hops to 8-bit characters. Element names, region names, the record names
///     at `record+8`. `ReadGuestString` above reads this one, and it is correct for it.
///   * The refcounted LHString — the SAME two hops, but the characters are UTF-16 and the block
///     carries its own length. Verified by decompile, not taken from a report: `sub_822D6408`
///     allocates a 16-byte block and counts its source as `_WORD`; `sub_82B3FDC8` finishes with
///     `a1[1] = count`, `*(_WORD *)(2*count + data) = 0` and `XMemCpy(data, src, 2 * count)`.
///     Its formatter `sub_8230AE78` prints through the wide literal at 0x820A3D7C, whose bytes
///     are `00 25 00 64 00 00` — `L"%d"`.
///
/// Block layout, from `sub_82B3FDC8`: `+0` character data, `+4` length in WIDE UNITS, `+8`
/// capacity in bytes with a flag in bit 0, `+12` refcount (the word `sub_822B88A8` reserves on
/// when it assigns a handle).
///
/// Reading this class byte-wise returns EMPTY for all ASCII content, because the high byte of
/// every unit is the 0 the walk stops at — the guest is big-endian. That is what left the good
/// and evil deed sprites with an icon and no amount.
///
/// UTF-16 BE out as UTF-8, basic plane only: a surrogate pair cannot appear in these strings,
/// and emitting a lone surrogate is worse than stopping at it.
std::string ReadGuestWideString(const uint8_t* base, uint32_t handle, uint32_t cap) {
    const auto plausible_ptr = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u && (a & 3u) == 0u; };
    const auto plausible_chars = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };
    if (base == nullptr || !plausible_ptr(handle)) {
        return std::string();
    }
    const uint32_t block = GuestWordAt(base, handle);
    if (!plausible_ptr(block)) {
        return std::string();  // the guest's own empty string
    }
    const uint32_t characters = GuestWordAt(base, block);
    if (!plausible_chars(characters)) {
        return std::string();
    }

    uint32_t length = GuestWordAt(base, block + 4u);
    if (length > cap) {
        length = cap;
    }

    std::string out;
    for (uint32_t c = 0; c < length; ++c) {
        const uint16_t unit = GuestHalfAt(base, characters + (c * 2u));
        if (unit == 0) {
            break;
        }

        if (unit < 0x80u) {
            out.push_back(static_cast<char>(unit));
        } else if (unit < 0x800u) {
            out.push_back(static_cast<char>(0xC0u | (unit >> 6)));
            out.push_back(static_cast<char>(0x80u | (unit & 0x3Fu)));
        } else {
            out.push_back(static_cast<char>(0xE0u | (unit >> 12)));
            out.push_back(static_cast<char>(0x80u | ((unit >> 6) & 0x3Fu)));
            out.push_back(static_cast<char>(0x80u | (unit & 0x3Fu)));
        }
    }

    return out;
}

/// FNV-1 over a name, the hash Babel keys on — multiply then xor, 32-bit.
uint32_t RefiiFnv1(const std::string& text) {
    uint32_t hash = 0x811C9DC5u;
    for (const char c : text) {
        hash = (hash * 0x01000193u) ^ static_cast<uint8_t>(c);
    }

    return hash;
}

/// The local player's hero ENTITY, or 0 when there is not one yet: the one rule the payload answers
/// too (refii_bridge_local_hero, core/players_state.h — the guest's GetLocalPlayer key, player two
/// while local player two owns the menus, the other hero outside a session). Every failure is 0,
/// meaning "no hero", not "error": before a save is loaded there is none.
uint32_t ResolvePlayerHero(const uint8_t* base) {
    // Change-keyed, so a blank readout names its key once.
    static std::atomic<uint32_t> last_hero{0xFFFFFFFFu};
    uint32_t key = 0u;
    const uint32_t hero = refii_bridge_local_hero(base, &key);
    if (last_hero.exchange(hero) != hero) {
        REXLOG_INFO("Refii hero resolver: player key {} → entity {:08X}", key, hero);
    }
    return hero;
}

/// The player map's record for key 1 or 2 — the sorted stride-12 map `{s32 key, u32 record,
/// u32}` at `game+0x9C` (+8 begin, +12 end), as `sub_82264230`'s lower_bound reads it — or 0.
/// The record is the Player object: `+16` its entity handle's control block, `+0x28` its pad.
uint32_t PlayerMapRecordForKey(const uint8_t* base, uint32_t wanted) {
    if (base == nullptr) return 0u;
    const auto read32 = [base](uint32_t at) { return GuestWordAt(base, at); };
    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };
    const uint32_t game_root = read32(refii::guest::Address(0x83496AB8u));
    if (!plausible(game_root)) return 0u;
    const uint32_t game = read32(game_root + 12u);
    if (!plausible(game)) return 0u;
    const uint32_t player_map = read32(game + 0x9Cu);
    if (!plausible(player_map)) return 0u;
    uint32_t entry = read32(player_map + 8u);
    const uint32_t entries_end = read32(player_map + 12u);
    if (!plausible(entry) || entries_end < entry || (entries_end - entry) > 12u * 64u) return 0u;
    for (; entry < entries_end; entry += 12u) {
        if (read32(entry) != wanted) continue;
        const uint32_t record = read32(entry + 4u);
        return plausible(record) ? record : 0u;
    }
    return 0u;
}

/// The entity of player 1 or 2, or 0, as the entity manager's Add states it
/// (core/players_state.h): both machines, both co-op modes.
uint32_t PlayerEntityForKey(const uint8_t* base, uint32_t wanted) {
    (void)base;
    return wanted == 1u || wanted == 2u ? refii_bridge_player_hero(static_cast<int32_t>(wanted)) : 0u;
}

/// One component off an entity by id, or 0 (core/entity_component.h).
uint32_t EntityComponent(const uint8_t* base, uint32_t entity, uint32_t id) {
    return refii::fable2::EntityComponentAt(base, entity, id);
}

/// Encodes the guest LHString whose HANDLE sits at `at` as NUL-terminated UTF-8 into `out`.
///
/// Returns the bytes written INCLUDING the terminator, so a caller packing several strings back
/// to back advances by the return value. Writes just the terminator for an absent or unreadable
/// string, which keeps one entry per name even when a name has no text yet — a caller joining
/// parallel arrays must not have them slip.
///
/// The Rep layout is the guest's usual one, verified in `sub_82425DD0`'s neighbours and used
/// identically by the element-text walker: `+0` UTF-16 data, `+4` length in code units, and the
/// characters are BIG-endian like everything else the guest wrote. Only the basic plane is
/// handled — a surrogate pair would be a string outside it, and emitting a lone surrogate is
/// worse than stopping at it.
uint32_t write_guest_wide_string(const uint8_t* base, uint32_t at, char* out,
                                        uint32_t capacity) {
    if (out == nullptr || capacity == 0u) {
        return 0u;
    }

    // `at == 0` is the caller's way of saying "no string here" — the save-card reader uses it
    // for a card whose description has not been built yet. Guarded rather than left to the
    // plausibility test below, because address 0 is a real, readable place in the guest's
    // address space and reading it would be a genuine read of the wrong thing.
    if (at == 0u) {
        out[0] = '\0';
        return 1u;
    }

    const auto read32 = [base](uint32_t address) -> uint32_t { return GuestWordAt(base, address); };
    const auto plausible = [](uint32_t address) {
        return address >= 0x10000u && address < 0xC0000000u;
    };

    uint32_t written = 0;
    const uint32_t rep = read32(at);
    if (plausible(rep)) {
        const uint32_t chars = read32(rep);
        const uint32_t length = read32(rep + 4u);
        if (plausible(chars) && length > 0u && length < 512u) {
            for (uint32_t c = 0; c < length; ++c) {
                const uint16_t unit = GuestHalfAt(base, chars + (c * 2u));
                if (unit == 0) {
                    break;
                }

                char encoded[3];
                uint32_t bytes = 0;
                if (unit < 0x80u) {
                    encoded[0] = static_cast<char>(unit);
                    bytes = 1;
                } else if (unit < 0x800u) {
                    encoded[0] = static_cast<char>(0xC0u | (unit >> 6));
                    encoded[1] = static_cast<char>(0x80u | (unit & 0x3Fu));
                    bytes = 2;
                } else {
                    encoded[0] = static_cast<char>(0xE0u | (unit >> 12));
                    encoded[1] = static_cast<char>(0x80u | ((unit >> 6) & 0x3Fu));
                    encoded[2] = static_cast<char>(0x80u | (unit & 0x3Fu));
                    bytes = 3;
                }

                if (written + bytes + 1u >= capacity) {
                    break;
                }

                for (uint32_t b = 0; b < bytes; ++b) {
                    out[written++] = encoded[b];
                }
            }
        }
    }

    out[written++] = '\0';
    return written;
}

}  // namespace refii::fable2::bridge

namespace {

namespace remaster {

REXCVAR_DEFINE_BOOL(fx_weapon_augment_always_active, true, "Gameplay",
                    "Keep weapon augmentation particle effects active and playing continuously while moving (walking/running).")
    .lifecycle(rex::cvar::Lifecycle::kHotReload);

PPCFunc* g_original_CAugmentation_MovementCheck = nullptr;

void Hook_CAugmentation_MovementCheck(PPCContext& ctx, uint8_t* base) {
    if (!REXCVAR_GET(fx_weapon_augment_always_active)) {
        if (g_original_CAugmentation_MovementCheck != nullptr) {
            g_original_CAugmentation_MovementCheck(ctx, base);
        }
        return;
    }

    const uint32_t comp = ctx.r3.u32;
    if (comp < 0x10000u || comp >= 0xC0000000u) {
        ctx.r3.u32 = 0;
        return;
    }

    const uint32_t weapon = GuestWordAt(base, comp + 4u);
    if (weapon < 0x10000u || weapon >= 0xC0000000u) {
        ctx.r3.u32 = 0;
        return;
    }

    // Check weapon entity flag: bit 13 at +52 (sub_825A0098: (*(_DWORD *)(weapon + 52) >> 13) & 1)
    const uint32_t flags = GuestWordAt(base, weapon + 52u);
    if (((flags >> 13) & 1u) != 0u) {
        ctx.r3.u32 = 0;
        return;
    }

    // Weapon is equipped and active: keep the effect alive continuously during movement
    ctx.r3.u32 = 1u;
}

void InstallWeaponAugmentationHook() {
    rex::Runtime* runtime = rex::Runtime::instance();
    if (runtime == nullptr || runtime->function_dispatcher() == nullptr) {
        return;
    }

    const uint32_t addr = refii::guest::Address(0x825A0098u);
    PPCFunc* original = runtime->function_dispatcher()->GetFunction(addr);
    if (original != nullptr && g_original_CAugmentation_MovementCheck == nullptr) {
        g_original_CAugmentation_MovementCheck = original;
        runtime->function_dispatcher()->SetFunction(addr, Hook_CAugmentation_MovementCheck);
    }
}

}  // namespace remaster

void Fable2Initialized() {
    remaster::InstallWeaponAugmentationHook();
}

void Fable2AfterStep() {
    if (auto* step_memory = SafeKernelMemory()) {
        if (uint8_t* step_base = step_memory->virtual_membase()) {
            refii::vfs::FinishStuckInGameLoadingScreenFromHost(step_base);
        }
    }
}

void Fable2Shutdown() {
}

uint32_t Fable2PollDrunkPlayers() {
    auto* memory = SafeKernelMemory();
    const uint8_t* base = memory != nullptr ? memory->virtual_membase() : nullptr;
    if (base == nullptr) {
        return 0u;
    }
    uint32_t bits = 0u;
    for (uint32_t player = 1u; player <= 2u; ++player) {
        const uint32_t hero = PlayerEntityForKey(base, player);
        const uint32_t drink = hero >= 0x10000u && hero < 0xC0000000u ? EntityComponent(base, hero, 157u) : 0u;
        if (drink < 0x10000u || drink >= 0xC0000000u) {
            continue;
        }
        const uint32_t level = GuestWordAt(base, drink + 12u);
        const uint32_t limit = GuestWordAt(base, drink + 36u);
        float a = 0.0f, b = 0.0f;
        std::memcpy(&a, &level, sizeof(a));
        std::memcpy(&b, &limit, sizeof(b));
        if (a >= b) {
            bits |= 1u << (player - 1u);
        }
    }
    return bits;
}

/// The device's constant shadows: `sub_8221A880` writes VS cN at dev + 16*(N+120) and
/// `sub_82214E30` PS cN at dev + 16*(N+376), dev = *(0x83360364).
bool Fable2ConstantShadows(const uint8_t* base, uint32_t* out_vs, uint32_t* out_ps) {
    const uint32_t device = GuestWordAt(base, refii::guest::Address(0x83360364u));
    if (device < 0x10000u || device >= 0xC0000000u) {
        return false;
    }
    *out_vs = device + 0x780u;
    *out_ps = device + 0x1780u;
    return true;
}

const bool g_fable2_registered = [] {
    TitleCallbacks callbacks{};
    callbacks.on_initialized = &Fable2Initialized;
    callbacks.after_step = &Fable2AfterStep;
    callbacks.on_shutdown = &Fable2Shutdown;
    callbacks.constant_shadows = &Fable2ConstantShadows;
    callbacks.poll_drunk_players = &Fable2PollDrunkPlayers;
    callbacks.describe_game_flow_queue = &Fable2DescribeGameFlowQueue;
    callbacks.guest_address = &refii_guest_address;
    callbacks.guest_address_to_named = &refii_guest_address_to_tu1;
    callbacks.guest_build = &refii_guest_build;
    callbacks.use_stated_hud = false;
    callbacks.use_stated_options = false;
    callbacks.read_hud_texts = &Fable2GetHudTexts;
    callbacks.read_hud_meters = &Fable2GetHudMeters;
    callbacks.read_hud_pulser_states = &Fable2GetHudPulserStates;
    callbacks.read_screen_fade = nullptr;
    callbacks.read_options_sliders = &Fable2GetOptionsSliders;
    callbacks.read_languages = &Fable2GetLanguages;
    callbacks.find_component = &Fable2FindComponent;
    callbacks.read_skeleton_key = &Fable2SkeletonKey;
    callbacks.entity_uid_offset = 20u;
    callbacks.cloth_distance_offset = 0x2Cu;
    callbacks.comp5_begin_offset = 0x14u;
    callbacks.comp5_end_offset = 0x18u;
    callbacks.comp5_cap_offset = 0x1Cu;
    callbacks.comp5_interior_offset = 0x38u;
    callbacks.comp5_interior_mask = 0x2000u;
    callbacks.comp5_check_bitmask = true;
    callbacks.anim_walk_stats_five_required = false;
    callbacks.classic_scene = &Fable2ClassicScene;
    callbacks.classic_typed_list_offset = 3412u;
    callbacks.classic_node_objects_begin = 12u;
    callbacks.classic_node_objects_end = 16u;
    callbacks.classic_light_manager_offset = 3684u;
    callbacks.classic_intensity_offset = 448u;
    callbacks.classic_range_scale_offset = 452u;
    callbacks.classic_flags_offset = 336u;
    callbacks.classic_light_read_w220 = false;
    callbacks.classic_shadow_params_on_light = false;
    callbacks.classic_halo_hash_on_light = false;
    callbacks.classic_halo_scale_offset = 448u;
    callbacks.classic_halo_span = &Fable2HaloSpan;
    for (uint32_t i = 0u; i < 15u; ++i) {
        callbacks.classic_theme_texture_offsets[i] = 16u * (194u + i);
    }
    callbacks.read_classic_scene_lights = &Fable2GetClassicSceneLights;
    callbacks.read_classic_weather = &Fable2GetClassicWeather;
    callbacks.read_classic_particles = &Fable2GetClassicParticles;
    callbacks.read_classic_trails = &Fable2GetClassicTrails;
    callbacks.use_stated_fx_meshes = true;
    callbacks.fx_twin_table = &Fable2FxTwinTable;
    callbacks.fx_mesh_descriptor_vtable = nullptr;
#if defined(REXGLUE_ENABLE_REXNET)
    callbacks.guest_joined_session = &GuestJoinedSession;
    callbacks.net_host_state = &Fable2NetHostState;
    callbacks.net_set_joinable = &Fable2NetSetJoinable;
#endif
    RegisterTitle(callbacks);
    return true;
}();

}  // namespace

extern "C" {

/// Whether the guest is IN GAME, as the guest itself states it: stated-value key 56, set by the
/// in-game state's Init and cleared by its Shutdown (Fable2/src/vfs/src/hooks/in_game_state_stated.cpp),
/// the only two writers of `byte_83496A5E` (disc `byte_834968C5`). This is the signal to use rather than
/// inferring from the front end going away: `dword_83496B08` is re-pointed at a 176-byte base-only GUI
/// at that moment, so every front-end field reads out of bounds.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostIsInGame(void) {
    return refii_bridge_stated_value_now(56u);
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetSimTick(void) {
    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0;
    }

    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0;
    }

    uint32_t raw;
    raw = __builtin_bswap32(GuestWordAt(base, refii::guest::Address(0x83319650u)));
    return __builtin_bswap32(raw);
}

/// The guest's own simulation clock, in seconds, and its game-tick counter.
///
/// `sub_82276D10` is the in-game loop; it derives its step from two stated rates
/// (`dbl_83319660` = 15.0 game ticks/s, `dbl_83319668` = 30.0 HF/s, raised from the image's
/// 15.0 at 0x82310900, so the image bytes give the wrong HF rate) and advances its clock by
/// exactly 1/30 s per HF step:
///
///     0x82276f14  fmadd f2, f3, f27, f26     ; base + steps*(1/30)
///     0x82276f18  stfd  f2, 0x110(r31)       ; game+0x110 = the sim clock, seconds
///
/// More than one step behind, it advances one step and re-bases, discarding the lost time:
///
///     82276fa4  cmpwi cr6, r30, 1
///     82276fb0  ble   cr6, loc_82276FC8      ; owed <= 1 -> normal
///     82276fb4  addi  r29, r28, 1            ; advance exactly one
///     82276fb8  fmadd f0, f27, f24, f31      ; f24 = 0.0, so f0 = now
///     82276fbc  stfd  f0, 0x110(r31)         ; sim clock := now
///
/// So the tick rate is not a constant: 15/s while it keeps up, lower under load, with
/// discontinuous resets.
///
/// `out_tick` is `*(*(0x83496AB8) + 0x0C) + 0xFC`, measured from the second deref (the 288-byte
/// loop object), not the 16-byte game root. Zeroed at construction (0x82310630) and incremented
/// once per game tick at 0x821c9044 with no gate — unlike `dword_83319650`, whose increment
/// self-gates on the front GameFlow command matching (0x821d46e8), which is reset to 1 on world
/// teardown (0x8235075c) and saved as "WorldFrame" (0x82350A34).
///
/// Returns 0 when the world is not up, in which case neither output is written.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetSimClock(double* out_seconds, uint32_t* out_tick) {
    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0;
    }

    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0;
    }

    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };

    const uint32_t root = GuestWordAt(base, refii::guest::Address(0x83496AB8u));
    if (!plausible(root)) {
        return 0;
    }

    const uint32_t game = GuestWordAt(base, root + 0xCu);
    if (!plausible(game)) {
        return 0;
    }

    const uint64_t bits = GuestWord64At(base, game + 0x110u);
    double seconds = 0.0;
    std::memcpy(&seconds, &bits, sizeof(seconds));

    // Seconds since the loop based itself. Negative or non-finite is a torn read or a world
    // that has not started.
    if (!std::isfinite(seconds) || seconds < 0.0) {
        return 0;
    }

    if (out_seconds != nullptr) {
        *out_seconds = seconds;
    }

    if (out_tick != nullptr) {
        *out_tick = GuestWordAt(base, game + 0xFCu);
    }

    return 1;
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostInstallWeaponAugmentHook(void) {
    remaster::InstallWeaponAugmentationHook();
    return remaster::g_original_CAugmentation_MovementCheck != nullptr ? 1u : 0u;
}

}  // extern "C"
