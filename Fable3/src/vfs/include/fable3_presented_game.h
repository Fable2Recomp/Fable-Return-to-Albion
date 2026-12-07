// refiii — the game of the world on screen, as the guest states it.
//
// The guest's make-current, TU3 sub_8234BFC0(game) / disc sub_82344C48, holds its argument in r26
// (`mr r26,r3`, TU3 0x8234BFD0 / disc 0x82344C58) and stores it to the current-game word on both of
// its paths (`stw r26,dword_83597030@l`, TU3 0x8234C008 and 0x8234CBB0 / disc 0x82344C90 and
// 0x82345838); every other exit is the allocator's throw. Nothing else in either executable writes
// that word. The game's deleting destructor, TU3 sub_8234F200(game) / disc sub_82347900 (slot 0 of
// the game's vtable, its one caller), ends it. Fable3/src/hooks/src/presented_game_hooks.cpp states
// both; the host bridge and the payload ask here. C linkage: the payload imports no C++ symbol.

#pragma once

#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/// The game last made current, 0 before one is or once it has been destroyed.
uint32_t refiii_presented_game(void);
void refiii_presented_game_made_current(uint32_t game);
void refiii_presented_game_destroyed(uint32_t game);

#ifdef __cplusplus
}  // extern "C"
#endif
