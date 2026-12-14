// refii - Fable 2 host bridge HUD map markers, meter/pulser/text callbacks, and the stated spell slots.

#include "fable2_bridge_internal.h"
#include "core/players_state.h"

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

/// A player's five d-pad will slots as the guest's validator last left them (spell_slots_stated.cpp).
///
/// `player` 1 or 2, 0 the local player. `out` receives 6 words: [0] the CECSpellManager, 0 before
/// the hero's first statement; [1..5] the will on slot 0..4, or 0xFFFFFFFF for an empty slot.
/// Returns 1 when stated. What each slot may be given is the open widget's own statement
/// (`@Spell.Widget`), not this.
REFII_HOST_ABI_EXPORT int RefiiHostGetSpellSlots(int32_t player, uint32_t* out) {
    constexpr uint32_t kSlots = 5u;
    constexpr uint32_t kSpells = 8u;
    constexpr uint32_t kNone = 0xFFFFFFFFu;
    if (out == nullptr) {
        return 0;
    }
    out[0] = 0u;
    for (uint32_t i = 1u; i <= kSlots; ++i) {
        out[i] = kNone;
    }

    uint32_t hero = 0u;
    if (player == 1 || player == 2) {
        hero = refii_bridge_player_hero(player);
    } else if (auto* memory = SafeKernelMemory(); memory != nullptr && memory->virtual_membase() != nullptr) {
        hero = ResolvePlayerHero(memory->virtual_membase());
    }

    uint32_t manager = 0u;
    int8_t slots[kSlots] = {};
    if (hero == 0u || refii_bridge_spell_slots(hero, &manager, slots) == 0 || manager == 0u) {
        return 0;
    }
    out[0] = manager;
    for (uint32_t row = 0; row < kSlots; ++row) {
        const uint8_t assigned = static_cast<uint8_t>(slots[row]);
        out[1u + row] = assigned < kSpells ? assigned : kNone;
    }
    return 1;
}

/// Latches the host-computed timing meter pip position at the exact OS press timestamp
/// so the guest's next 15 Hz input dispatch judges what the player saw on screen.
REFII_HOST_ABI_EXPORT void RefiiHostLatchExpressionMeterPress(float position) {
    refii_bridge_latch_expression_meter_press(position);
}

}  // extern "C"
