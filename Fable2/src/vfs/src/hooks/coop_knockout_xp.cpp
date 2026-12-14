// THE EXPERIENCE A KNOCKED-OUT HERO DROPS, PER HERO. The knockout drop is CECExperience's
// `sub_8256E600(CECExperience* r3, type r4, amount r5)` (disc `sub_8251CC30`; reached from the
// component's message handler through `sub_8256E458`, `bl` 0x8256E5C4): with +0x38 set it spawns
// orbs for the amount (`bl Lua_ExperienceReward_SpawnExperienceOrbs` 0x8256E764 / 0x8251CD94), then
// takes the amount from the type's pool (+0x10) and the total (`stw r7,0x2C(r31)` 0x8256E798 /
// 0x8251CDC8). Its entity is the component's +4 (`lwz r11,4(r31)` 0x8256E624 / 0x8251CC54).
// The shipped "XP lost" box (gameflow.lua, both death trackers) sums every orb on the level; in
// co-op the box shown for player two's knockout takes player two's own amount from here
// (Refii._xp_dropped, CoopHeroLua.cs).
#include <cstdint>

#include "core/refii_mod.h"
#include "hooks/ppc_externs.h"
#include "vfs_hooks_private.h"

PPC_EXTERN_FUNC(__imp__rex_CECExperience_DropExperience);

namespace refii::vfs {

namespace {
// Guest tick thread only: each hero's dropped amount not yet taken (index 0 hero one, 1 hero two).
uint32_t g_dropped[2] = {0u, 0u};
}  // namespace

uint32_t TakeDroppedExperience(int32_t player) {
  if (player != 1 && player != 2) {
    return 0u;
  }
  const uint32_t amount = g_dropped[player - 1];
  g_dropped[player - 1] = 0u;
  return amount;
}

}  // namespace refii::vfs

REX_EXTERN(rex_CECExperience_DropExperience) {
  REX_FUNC_PROLOGUE();
  const uint32_t component = ctx.r3.u32;
  const int32_t amount = static_cast<int32_t>(ctx.r5.u32);
  if (component >= 0x10000u && component < 0xC0000000u && amount > 0) {
    const uint32_t entity = refii::vfs::LoadGuestU32(base, component + 4u);
    for (int32_t player = 1; player <= 2; ++player) {
      if (entity != 0u && entity == refii_mod_player_hero(base, player)) {
        refii::vfs::g_dropped[player - 1] += static_cast<uint32_t>(amount);
      }
    }
  }
  __imp__rex_CECExperience_DropExperience(ctx, base);
}
