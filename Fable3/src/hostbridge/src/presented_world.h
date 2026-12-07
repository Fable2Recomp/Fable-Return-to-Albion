// refii - which of Fable 3's worlds is on screen.
//
// In the retail front end two game components stand at once, each with its own game, world and
// entity manager: the front-end wrapper (the white room, then the Sanctuary) and the main game it
// creates on its first Run. Only one runs at a time, and the one running is the one presented.
//
// THE STATEMENT is the guest's make-current, stated by its hook with the game it was given and
// ended at that game's destructor (vfs/include/fable3_presented_game.h).

#pragma once

#include <cstdint>

#include "host_core.h"
#include "../../vfs/include/fable3_guest_build.h"
#include "../../vfs/include/fable3_presented_game.h"

namespace refii::fable3 {

inline bool PlausibleGuest(uint32_t address) { return address >= 0x10000u && address < 0xC0000000u; }

inline uint32_t GuestWord(const uint8_t* base, uint32_t address) {
    return PlausibleGuest(address) ? refii::hostcore::GuestWordAt(base, address) : 0u;
}

/// The game of the world on screen, or 0 when none is.
inline uint32_t PresentedGame(const uint8_t* /*base*/) { return refiii_presented_game(); }

}  // namespace refii::fable3
