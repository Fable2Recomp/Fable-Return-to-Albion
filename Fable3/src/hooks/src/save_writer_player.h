// refii - which SESSION player a Fable 3 package write saves, from the player the guest states.
//
// The package writers (WritePackage TU3 sub_822F9318 / disc sub_822F59B8, WriteHeroPackage TU3
// sub_822F9608 / disc sub_822F5CA8) take in r5 the guest player number, Player+0x24, the key of
// the players map (insert TU3 sub_82429788 / disc sub_8240CA18 `*(*a2 + 36)`), and save that
// player's hero (the hero writer passes it on to TU3 sub_822FA3C0 / disc sub_822F6A68, which looks
// the Player up by it). Every call site loads it from the Player it looked up:
//   SaveGame (TU3 sub_822F8940 / disc sub_822F5098) `li r4,1` + lookup, `lwz r5,0x24(r28)` at
//   TU3 0x822F8B78 / 0x822F8B94, disc 0x822F5238 / 0x822F5254;
//   the player-two bracket (TU3 sub_822F9108 / disc sub_822F57B0) `li r4,2` + lookup,
//   `lwz r5,0x24(r27)` at TU3 0x822F91A4, disc 0x822F584C.
//
// Guest Player 1 is the hero this machine plays (world+0x7C); on an online client that is the
// joiner, whom the session numbers player 2 (refii_bridge_player_owned() 2). So the guest number
// flips there, as PlayerHero() (mod_lua_hooks.cpp) flips world+0x7C; everywhere else (alone, couch,
// online host: owned 3 or 1) the guest number is the session number.

#pragma once

#include <cstdint>

namespace refii::fable3 {

/// The session player a package write saves: `stated` is the writer's r5, `owned` what
/// refii_bridge_player_owned() answers.
constexpr int32_t SessionPlayerOfWrite(uint32_t stated, uint32_t owned) {
  const int32_t player = static_cast<int32_t>(stated);
  if (owned == 2u && (player == 1 || player == 2)) {
    return 3 - player;
  }
  return player;
}

}  // namespace refii::fable3
