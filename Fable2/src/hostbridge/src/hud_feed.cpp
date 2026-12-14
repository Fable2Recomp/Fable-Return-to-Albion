// refii - Fable 2 host bridge HUD map markers, meter/pulser/text callbacks, and spell assignment feed.

#include "fable2_bridge_internal.h"

using namespace refii::hostcore;
using namespace refii::fable2::bridge;

extern "C" {

/// THE PAUSE MINIMAP'S QUEST MARKERS, as the guest states them: each marker the pass
/// `sub_826A3150` (disc `sub_8240F508`) hands its placer `sub_826A3FD8` (disc `sub_82410390`) —
/// gui_pause_hooks.cpp. `out_hashes[i]` is the token, 0 `Quest`, 1 `QuestExit`, 2 `QuestGiver`
/// (`Foreground.ReusableTokens.<name>`); `out_values` takes 10 floats per marker, the world point
/// x, y, z then seven zeros. The table empties as each open's pass begins. Returns how many.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetMapMarkers(uint32_t* out_hashes,
                                                      float* out_values,
                                                      uint32_t cap) {
    if (out_hashes == nullptr || out_values == nullptr || cap == 0) {
        return 0;
    }
    uint32_t tokens[16] = {};
    float world[16 * 3] = {};
    const uint32_t count = refii::vfs::PauseMarkers(tokens, world, cap < 16u ? cap : 16u);
    for (uint32_t i = 0; i < count; ++i) {
        out_hashes[i] = tokens[i];
        float* record = out_values + (i * 10u);
        for (uint32_t lane = 0; lane < 10u; ++lane) {
            record[lane] = lane < 3u ? world[(i * 3u) + lane] : 0.0f;
        }
    }
    return count;
}

}  // extern "C"

namespace refii::fable2::bridge {

uint32_t Fable2GetHudMeters(uint32_t* /*out_hashes*/, float* /*out_values*/, uint32_t /*capacity*/) {
    return 0u;
}

uint32_t Fable2GetHudPulserStates(uint32_t* /*out_hashes*/, float* /*out_phases*/,
                                  uint32_t* /*out_modes*/, uint32_t /*capacity*/) {
    return 0u;
}

uint32_t Fable2GetHudTexts(uint32_t* /*out_hashes*/, uint32_t /*capacity*/, char* text,
                           uint32_t /*text_capacity*/) {
    if (text != nullptr) {
        text[0] = '\0';
    }
    return 0u;
}

}  // namespace refii::fable2::bridge

extern "C" {

/// The WILL ASSIGNMENT state, for a Godot-owned spell widget.
///
/// `out` receives 14 words:
///   [0]  the CECSpellManager, 0 when the hero has none yet
///   [1..5]   the will on d-pad slot 0..4, or 0xFFFFFFFF for an empty slot
///   [6..10]  per slot, a bitmask of the wills that slot may be given
///   [11] the abilities screen's assignment-mode byte, or 0xFFFFFFFF when that screen is down
///   [12] player 1's quick-wheel assigner flag
///   [13] player 2's
/// Returns 1 when the manager resolved, 0 otherwise. The tail is zeroed either way.
///
/// The offering matrix is the only validation — `sub_82541F30` stores whatever byte it is
/// handed. `sub_826B4848` builds each row's list from two parallel byte planes, admitting a
/// will only when BOTH are set:
///
///     0x826b4ae4  v27 = mgr + 128 + row + 68;          // mgr + 196 + row
///     0x826b4af4  if ( *(v27 - 40) && *v27 )           // mgr + 156 + 5*s + row
///     0x826b4b14      spells[row][count++] = s;
///
/// with the loop bounds `while (v23 < 40)` stepping 8 (five rows) and `while (v26 - 2 < 8)`
/// (eight wills). The same `5*spell + row + 156/196` expression appears in the standalone
/// accessors `sub_825410C8` / `sub_82540EE8` / `sub_82541118`, from the same base.
///
/// The hero is NOT the player entity: the manager hangs off a sub-object two dereferences past
/// it. Chain from `sub_823B96E0` (0x823B970C..0x823B9730): the global at 0x83496AB8, `+12` the
/// game, `+88` then `+4`, one more load, `+108`, one more load. Read, never called.
REFII_HOST_ABI_EXPORT int RefiiHostGetSpellAssign(uint32_t* out) {
    constexpr uint32_t kWords = 14u;
    constexpr uint32_t kSlots = 5u;
    constexpr uint32_t kSpells = 8u;
    constexpr uint32_t kNone = 0xFFFFFFFFu;

    if (out != nullptr) {
        for (uint32_t i = 0; i < kWords; ++i) {
            out[i] = (i >= 1u && i <= kSlots) || i == 11u ? kNone : 0u;
        }
    }

    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0;
    }

    const uint8_t* base = memory->virtual_membase();
    if (base == nullptr || out == nullptr) {
        return 0;
    }

    const auto read32 = [base](uint32_t at) -> uint32_t { return GuestWordAt(base, at); };
    const auto read8 = [base](uint32_t at) -> uint8_t { return GuestByteAt(base, at); };
    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };

    out[11] = refii_bridge_stated_value_now(1u);

    const uint32_t hero = ResolvePlayerHero(base);
    // The callee's own two guards, so a half-built hero reports "no manager".
    if (!plausible(hero) || (read8(hero + 144u) & 0x40u) == 0u ||
        (read8(hero + 40u) & 0x01u) == 0u) {
        return 0;
    }

    // Component 56, by the guest's own two routes: the cached slot at `hero+140` first, then
    // the binary search over the sorted {id, pointer} pairs at `hero+72 .. hero+76`.
    constexpr uint32_t kSpellManagerComponent = 56u;
    uint32_t manager = 0u;

    const uint32_t cache = read32(hero + 140u);
    const uint32_t table = read32(hero + 72u);
    if (plausible(cache) && plausible(table)) {
        manager = read32(table + (static_cast<uint32_t>(read8(cache + 56u)) << 3) + 4u);
    } else if (plausible(table)) {
        const uint32_t end = read32(hero + 76u);
        if (end > table && (end - table) <= 0x2000u) {
            for (uint32_t at = table; at < end; at += 8u) {
                if (read32(at) == kSpellManagerComponent) {
                    manager = read32(at + 4u);
                    break;
                }
            }
        }
    }

    if (!plausible(manager)) {
        return 0;
    }

    out[0] = manager;

    for (uint32_t row = 0; row < kSlots; ++row) {
        const uint8_t assigned = read8(manager + 128u + row);

        // 0xFF is the guest's empty slot; anything past the will table has no icon.
        out[1u + row] = assigned < kSpells ? assigned : kNone;

        uint32_t offered = 0u;
        for (uint32_t spell = 0; spell < kSpells; ++spell) {
            const uint32_t index = (5u * spell) + row;
            if (read8(manager + 156u + index) != 0u && read8(manager + 196u + index) != 0u) {
                offered |= 1u << spell;
            }
        }

        out[6u + row] = offered;
    }

    return 1;
}

/// Latches the host-computed timing meter pip position at the exact OS press timestamp
/// so the guest's next 15 Hz input dispatch judges what the player saw on screen.
REFII_HOST_ABI_EXPORT void RefiiHostLatchExpressionMeterPress(float position) {
    refii_bridge_latch_expression_meter_press(position);
}

}  // extern "C"
