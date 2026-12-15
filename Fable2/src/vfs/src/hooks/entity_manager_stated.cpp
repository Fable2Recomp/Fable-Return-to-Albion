// THE ENTITY MANAGER AND ITS LEVEL BYTE, STATED. The manager lhGameInit_CreateGameSystems builds is the
// object `**(*(game+0x58)+4)` names (Game_InitDatabases `lwz r3,4(r11)` / `bl lhGameInit_CreateGameSystems`
// TU1 0x82311240 / disc 0x8233B7D8; CreateGameSystems `stw r31,0(r25)` 0x8234F0FC / 0x82348FEC). Its `+0xA8`
// has these byte writers per build (scan of every `stb …,0xA8(` in .text) and the destructor ends it:
//   made      ctor `sub_82363120` (disc `sub_8235E7C0`): `li r30,0` 0x8236313C, `stb r30,0xA8(r31)`
//             0x82363338 (disc 0x8235E7DC, 0x8235E9D8) — RefiiEntityManagerMade after the store, r31
//   active    `sub_823640E0` (disc `sub_8235F780`, from CmdLevelChange_Update / CmdLoadSaveGame_Update):
//             `mr r25,r3` 0x823640F0, `li r10,1` / `stb r10,0xA8(r25)` 0x8236410C (disc 0x8235F790,
//             0x8235F7AC) — RefiiEntityManagerLevel after the store, r25 r10
//   unloaded  `sub_82364698` (disc `sub_8235FD38`, from lhWorld_UnloadLevel): `mr r23,r3` 0x823646A4,
//             `li r24,0` 0x823646D4, `stb r24,0xA8(r23)` 0x82364ADC (disc 0x8235FD44, 0x8235FD74,
//             0x8236017C) — RefiiEntityManagerLevel after the store, r23 r24
//   gone      destructor body `sub_823634B8` (disc `sub_8235EB58`), only from the deleting destructor in
//             the vtable's slot 0: `mr r31,r3` 0x823634C4 / 0x8235EB64 — RefiiEntityManagerGone, r3
// The state is refii_vfs's (src/core/guest_tick_pump_state.cpp), so the host step finisher reads it too.
#include <rex/ppc.h>

#include "core/payload_bridge_fable2.h"

void RefiiEntityManagerMade(PPCRegister& r31) { refii_bridge_entity_manager_made(r31.u32); }

void RefiiEntityManagerLevel(PPCRegister& manager, PPCRegister& value) {
    refii_bridge_entity_manager_level(manager.u32, value.u32 & 0xFFu);
}

void RefiiEntityManagerGone(PPCRegister& r3) { refii_bridge_entity_manager_gone(r3.u32); }
