// THE ENVIRONMENT THEMES AND THE WEATHER THEY COMPOSE, STATED. lhWorld_SimTick ticks the theme manager
// (`lwz r31,0x50(r27)`, world+0x50) and then composes it: the two list ticks `sub_822C0E08(mgr, list)`
// (TU1 0x822760E4/0x822760F4, disc sub_822C0E00 0x8227607C/0x8227608C) integrate each node's weight
// toward its target and store the sums (`stfs f1,0xA0(r31)` / `stfs f1,0xB0(r31)`); then
// `sub_8218EAF8` (TU1 0x82276104, disc sub_8218EB30 0x8227609C) is called with r3 = the manager
// (sub_822BD7F0 / sub_822BD510 returns its own r3) and folds the day set, the script blend list
// (`addi r30,r29,0x94`) and the stack (`addi r30,r29,0xA4`) into the blended record `*(mgr+0xC)`
// (`lwz r4,0xC(r29); lwz r3,0x58(r29); bl sub_82197938` 0x8218EC74..0x8218EC7C, disc sub_82197B50
// 0x8218ECAC..0x8218ECB4). After the compose returns, its own manager holds what this tick drew from:
// the two lists (sentinels at +152 and +168; node record at node+8: +0 name handle, +8 weight,
// +12 target) and the record's precipitation slots (+0x480 SnowSize, +0x490 SnowFallSpeed, +0x4A0
// RainSize, +0x4B0 RainDensity, the values the snow and rain draws gate on). Every writer of the
// lists — push, the time-control spell, the network packet, the ScriptOverride save restore — is
// seen on the tick after it. State in src/core/environment_state.cpp.
#include <cmath>
#include <cstdint>
#include <cstring>

#include "vfs_hooks_private.h"
#include "core/guest_state.h"
#include "core/payload_bridge_fable2.h"
#include "hooks/ppc_externs.h"

PPC_EXTERN_FUNC(__imp__rex_lhEnvironmentThemeManager_Compose);

namespace {

constexpr uint32_t kMaxThemes = 32u;

bool Plausible(uint32_t a) { return a >= 0x10000u && a < 0xE0000000u; }

/// {name FNV-1, weight bits, target bits} per node of the list whose sentinel is at mgr+`sentinel_offset`.
uint32_t ThemeList(uint8_t* base, uint32_t manager, uint32_t sentinel_offset, uint32_t* out_words) {
    const uint32_t sentinel = refii::vfs::LoadGuestU32(base, manager + sentinel_offset);
    if (!Plausible(sentinel)) {
        return 0u;
    }
    uint32_t written = 0u;
    uint32_t node = refii::vfs::LoadGuestU32(base, sentinel);
    for (uint32_t guard = 0; guard < kMaxThemes && Plausible(node) && node != sentinel; ++guard) {
        const uint32_t record = node + 8u;
        const uint32_t name = refii::vfs::LoadGuestU32(base, record);
        const uint32_t characters = Plausible(name) ? refii::vfs::LoadGuestU32(base, name) : 0u;
        char text[96] = {};
        if (Plausible(characters)) {
            refii::vfs::TryCopyGuestBytes(base, characters, text, sizeof(text) - 1u);
        }
        const size_t length = strnlen(text, sizeof(text));
        const uint32_t weight_bits = refii::vfs::LoadGuestU32(base, record + 8u);
        float weight = 0.0f;
        std::memcpy(&weight, &weight_bits, sizeof(weight));
        if (length > 0u && std::isfinite(weight)) {
            uint32_t hash = 0x811C9DC5u;
            for (size_t i = 0u; i < length; ++i) {
                hash = (hash * 0x01000193u) ^ static_cast<uint8_t>(text[i]);
            }
            out_words[written * 3u] = hash;
            out_words[(written * 3u) + 1u] = weight_bits;
            out_words[(written * 3u) + 2u] = refii::vfs::LoadGuestU32(base, record + 12u);
            ++written;
        }
        node = refii::vfs::LoadGuestU32(base, node);
    }
    return written;
}

}  // namespace

REX_EXTERN(rex_lhEnvironmentThemeManager_Compose) {
    REX_FUNC_PROLOGUE();
    const uint32_t manager = ctx.r3.u32;
    __imp__rex_lhEnvironmentThemeManager_Compose(ctx, base);
    if (!Plausible(manager)) {
        return;
    }

    uint32_t stack[kMaxThemes * 3u] = {};
    uint32_t blends[kMaxThemes * 3u] = {};
    const uint32_t stack_count = ThemeList(base, manager, 168u, stack);
    const uint32_t blend_count = ThemeList(base, manager, 152u, blends);
    refii_bridge_environment_themes_stated(stack, stack_count, blends, blend_count);

    const uint32_t blended = refii::vfs::LoadGuestU32(base, manager + 0x0Cu);
    if (blended == 0u) {
        return;
    }
    float weather[4] = {};
    static constexpr uint32_t kSlots[4] = {0x480u, 0x490u, 0x4A0u, 0x4B0u};
    for (int i = 0; i < 4; ++i) {
        const uint32_t raw = refii::vfs::LoadGuestU32(base, blended + kSlots[i]);
        std::memcpy(&weather[i], &raw, sizeof(weather[i]));
    }
    refii_bridge_environment_weather_stated(weather);
}
