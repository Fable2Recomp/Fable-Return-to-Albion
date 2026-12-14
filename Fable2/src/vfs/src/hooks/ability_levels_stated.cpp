// EACH HERO'S ABILITY LEVELS, AS THE GUEST STATES THEM. The level is the RAW slot, the number the
// 360 abilities screen shows (not `Lua_Stats_GetHeroAbilityLevel` 0x824E2DC8, which adds the timed
// Physique / Toughness / Speed bonus). Two sites state it, both with the stats component (c57) in hand:
//
//   the setter  `CECStats_SetAbilityLevel(c57, id, level, …)` (TU1 0x824E2F28 / disc 0x824A9698) — every
//               write: the abilities purchases and discard, the save load (CECStats vf10), Lua and debug.
//               All paths meet at its store, the clamped level in r23 (`stwx r23,r29,r24` TU1 0x824E3240 /
//               disc 0x824A99B0; r22 the id, r24 c57, r29 = (id + 0x44) * 4 from 0x824E2F50 / 0x824A96C0).
//   the screen  the abilities row spawner `sub_829A4FE8` (disc `sub_828F5F08`) reads the slot for each row
//               it builds (`lwzx r29,r5,r30` TU1 0x829A519C / disc 0x828F60BC; r30 c57, r31 the Type), on
//               every populate (OnEnter) and every restate.
//
// The hero vitals sample takes them from here (hero_vitals_sample.cpp).
#include <array>
#include <cstdint>
#include <mutex>
#include <unordered_map>

#include "vfs_hooks_private.h"

namespace {

constexpr uint32_t kAbilities = 15u;  // ids 1..14; slot 0 is never an ability

std::mutex g_mutex;
std::unordered_map<uint32_t, std::array<uint32_t, kAbilities>> g_levels;  // by stats component

void State(uint32_t stats, uint32_t id, uint32_t level) {
  if (stats < 0x10000u || id == 0u || id >= kAbilities) {
    return;
  }
  std::lock_guard lock(g_mutex);
  g_levels[stats][id] = level;
}

}  // namespace

namespace refii::vfs {

/// The levels stated for stats component `stats` into `out[0..14]`; false when none was stated.
bool StatedAbilityLevels(uint32_t stats, uint32_t* out) {
  std::lock_guard lock(g_mutex);
  const auto it = g_levels.find(stats);
  if (it == g_levels.end()) {
    return false;
  }
  for (uint32_t id = 0; id < kAbilities; ++id) {
    out[id] = it->second[id];
  }
  return true;
}

}  // namespace refii::vfs

// Before the setter's store: r22 the id, r23 the level it stores, r24 the stats component.
void RefiiAbilityLevelSet(PPCRegister& r22, PPCRegister& r23, PPCRegister& r24) {
  State(r24.u32, r22.u32, r23.u32);
}

// After the spawner's read: r29 the level, r30 the stats component, r31 the Type.
void RefiiAbilityLevelRead(PPCRegister& r29, PPCRegister& r30, PPCRegister& r31) {
  State(r30.u32, r31.u32, r29.u32);
}
