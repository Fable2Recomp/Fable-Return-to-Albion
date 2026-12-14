// THE IN-GAME STATE'S LIFECYCLE: its Init and Shutdown, reached only through its vtable entries at
// 0x82001CD0 / 0x82001CD4 (both builds), each a `lwz r3,0xC(r3)` thunk with a tail branch:
//   Init     (TU1 0x82313268 / disc 0x8233D6E8) -> Game_InitDatabases
//   Shutdown (TU1 0x82313270 / disc 0x8233D6F0) -> sub_823117A8 / sub_8233BD40
//
// The players' heroes (core/players_state.h): Init replaces the entity manager
// (lhGameInit_CreateGameSystems deletes the old one) and Shutdown ends the session, so the slots
// are cleared before Init's body and after Shutdown's.
//
// The in-game flag (`byte_83496A5E`, disc `byte_834968C5`; 0 in the image and zeroed by the
// manager's constructor) has exactly these two writers per build:
//   Init:     `li r24,1` (0x82310A84 / 0x8233B01C), `stb r11,byte(r9)` with r11 = r24
//             (0x82311648 / 0x8233BBE0)
//   Shutdown: `li r30,0`, `stb r11,byte(r10)` with r11 = r30 (0x82311860 / 0x8233BDF8)
// Each store's block dominates every exit of its function, so a call that returns has set the flag.
// Stated-value key 56 (payload_bridge.h): 1 from Init's store (a midasm on it), 0 after Shutdown returned.
#include <cstdint>

#include "vfs_hooks_private.h"
#include "core/payload_bridge.h"
#include "core/players_state.h"
#include "hooks/ppc_externs.h"

PPC_EXTERN_FUNC(__imp__rex_lhInGameState_Init);
PPC_EXTERN_FUNC(__imp__rex_lhInGameState_Shutdown);

namespace {

constexpr uint32_t kInGame = 56u;

}  // namespace

REX_EXTERN(rex_lhInGameState_Init) {
    REX_FUNC_PROLOGUE();
    refii_bridge_players_session_ended();
    __imp__rex_lhInGameState_Init(ctx, base);
}

// Init's store of the in-game flag, `stb r11,byte_83496A5E` (TU1 0x82311648 / disc 0x8233BBE0).
void RefiiInGameFlagSet(PPCRegister& r11) {
    refii_bridge_stated_value(kInGame, r11.u32 & 0xFFu);
}

REX_EXTERN(rex_lhInGameState_Shutdown) {
    REX_FUNC_PROLOGUE();
    __imp__rex_lhInGameState_Shutdown(ctx, base);
    refii_bridge_players_session_ended();
    refii_bridge_stated_value(kInGame, 0u);
}
