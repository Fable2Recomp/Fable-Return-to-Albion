// PLAYER TWO'S HEALTH AS THE HOST STATES IT. The HUD health widget's player-two update
// `sub_825E98C8(widget, current, healthMax, fullMax)` (disc `sub_82405688`) is how the game itself tells
// every machine player two's health: on the session host the HUD calls it with player two's Health
// component (+0x14 current, +0x1C max, +0x20 full max) and it first sends net packet 234 (vtable
// `off_820A65F4`, its +4 player-one byte 0: `stb r9,0xD0+var_5C(r1)` 0x825E993C, gated on net +0x34 &&
// +0x35 0x825E98F8..0x825E9920); an online joiner receives that packet in
// `lhNetManager_ProcessInboundGamePacket` case 234 and calls the same entry with the host's values
// (`bl sub_825E98C8` 0x8233356C; disc `bl sub_82405688` 0x82315F44). A client builds no Health
// component (kind 36), so on a joiner this call is the one statement of its own hero's health: the
// values are kept here for the mods' health read (mod_api.cpp refii_mod_health), integers as stated.
//
// A JOIN RESTATES IT. The HUD's update (`sub_821A5C68`, disc `sub_821A5AC8`) states player two's health only
// when it changed or the widget's force byte +58 is set (`sub_825E9748` 0x825E989C, disc `sub_82405508`
// 0x8240565C), and clears the byte each pass (`stb r11,0x3A(r30)` 0x821A5E44, disc 0x821A5CA4), hero two
// updated or not. The host's state send to a joiner sets it (`sub_823392D8` 0x82339B48, disc `sub_8231BCB0`
// 0x8231C520, called by `sub_8233B6B0` / disc `sub_8231E088`); the byte is held from that send until the
// player-two update has run once, so a joiner whose health equals the last joiner's is told it.
#include <cstdint>
#include <mutex>

#include <rex/logging.h>

#include "core/refii_mod.h"
#include "vfs_hooks_private.h"
#include "hooks/ppc_externs.h"

namespace {

std::mutex g_lock;
int32_t g_current = 0;
int32_t g_max = 0;
bool g_stated = false;
bool g_join_owes_statement = false;

constexpr uint32_t kWidgetForce = 0x3Au;

}  // namespace

namespace refii::vfs {

/// Player two's health as the HUD was last told it (current, max), or false before any statement.
bool StatedPlayerTwoHealth(int32_t* current, int32_t* max) {
  std::lock_guard<std::mutex> lock(g_lock);
  if (!g_stated) {
    return false;
  }
  *current = g_current;
  *max = g_max;
  return true;
}

}  // namespace refii::vfs

REX_EXTERN(rex_lhHudHealthWidget_UpdatePlayerTwo) {
  REX_FUNC_PROLOGUE();
  {
    std::lock_guard<std::mutex> lock(g_lock);
    g_current = static_cast<int32_t>(ctx.r4.u32);
    g_max = static_cast<int32_t>(ctx.r5.u32);
    g_stated = true;
    if (g_join_owes_statement) {
      g_join_owes_statement = false;
      REXLOG_INFO("Refii HUD health: player two's health stated after the join's state send ({} of {})", g_current, g_max);
    }
  }
  __imp__rex_lhHudHealthWidget_UpdatePlayerTwo(ctx, base);
}

REX_EXTERN(rex_lhNetManager_SendHudStateToJoiner) {
  REX_FUNC_PROLOGUE();
  __imp__rex_lhNetManager_SendHudStateToJoiner(ctx, base);
  std::lock_guard<std::mutex> lock(g_lock);
  g_join_owes_statement = true;
}

REX_EXTERN(rex_lhHudHealthWidget_Update) {
  REX_FUNC_PROLOGUE();
  {
    std::lock_guard<std::mutex> lock(g_lock);
    if (g_join_owes_statement && ctx.r3.u32 != 0) {
      refii::mods::StoreU8(base, ctx.r3.u32 + kWidgetForce, 1u);
    }
  }
  __imp__rex_lhHudHealthWidget_Update(ctx, base);
}
