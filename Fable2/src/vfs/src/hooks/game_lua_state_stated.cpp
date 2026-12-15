// THE GAME'S LUA STATE, STATED. `game+0xAC` has exactly two writers per build:
//   made       Game_InitDatabases `bl lhCreateLuaState` / `stw r3,0xAC(r27)`, TU1 0x82310E2C / 0x82310E30,
//              disc 0x8233B3C4 / 0x8233B3C8 (r27 the game, `mr r27,r3` at entry)
//   destroyed  lhInGameState_Shutdown's body `sub_823117A8` / disc `sub_8233BD40`: `lwz r3,0xAC(r31)`,
//              `bl lhDestroyLuaHeap`, `stw r30,0xAC(r31)` TU1 0x82311A18 / 0x82311A24 / 0x82311A28, disc
//              0x8233BFB0 / 0x8233BFBC / 0x8233BFC0, r30 = 0 (`li r30,0` 0x82311850 / 0x8233BDE8)
// A midasm on each store (RefiiGameLuaStateStore) states the word it writes.
#include "hooks/game_lua_state_stated.h"

#include <atomic>

#include <rex/ppc.h>

namespace {

std::atomic<uint32_t> g_state{0u};

}  // namespace

namespace refii::vfs {

uint32_t StatedGameLuaState() { return g_state.load(std::memory_order_acquire); }

}  // namespace refii::vfs

void RefiiGameLuaStateStore(PPCRegister& value) { g_state.store(value.u32, std::memory_order_release); }
