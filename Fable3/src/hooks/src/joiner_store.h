// refii - the online joiner's saved mod values (src/runtime player_state.cpp, refii_player.txt and the
// blobs beside a save): read from the save the joiner's hero comes from before anything is written
// over them.
//
// On an online client the guest makes this machine's hero from the save the client brings: the level
// load's player setup (TU3 sub_8242A0F0 / disc sub_8240D150) adopts it with the adoption
// (rex_lhSaveManager_AdoptHeroSave, TU3 sub_822FCB20 / disc sub_822F91D0) — r3 the save manager
// (`lwz r31,0x94(r10)` 0x8242A18C / `lwz r31,0x98(r10)` 0x8240D1EC), r4 the client's save
// InitialClientSave (`addi r24,r11,dword_8359795C@l` 0x8242A158 / `addi r30,r11,dword_83556E5C@l`
// 0x8240D1BC, then `mr r4,r24` 0x8242A29C / `mr r4,r30` 0x8240D2F8), r5 the active user
// (`lwz r5,dword_832DF7BC@l(r26)` 0x8242A200 / `lwz r5,dword_8329ED38@l(r24)` 0x8240D260), `bl`
// 0x8242A2A8 / 0x8240D304 — on the arm taken when the session's server byte +0x1D is clear
// (`lbz r11,0x1D(r11)` 0x8242A1E8, `beq` 0x8242A208; disc 0x8240D248, 0x8240D268). The session is
// `*(*0x835979F8 + 0x10)`; Network.IsClient is its +0x1C and +0x1E (TU3 0x82209434 / 0x82209440, disc
// 0x82209E5C / 0x82209E68), IsServer +0x1C and +0x1D (0x82252FAC / 0x82252FB8, disc 0x82253D6C /
// 0x82253D78). The client's hero writes go to the same save: SaveGame names the package with TU3
// sub_822F8020 / disc sub_822F4778 (`addi r3,r1,0xE0+var_90` / `bl` 0x822F8AFC..0x822F8B00, disc
// `addi r3,r1,0xD0+var_80` 0x822F51C4..0x822F51C8) and passes it to both writers (`addi r4,r1,
// 0xE0+var_90` 0x822F8B80 / 0x822F8B9C, disc `0xD0+var_80` 0x822F5240 / 0x822F525C); on a client
// (`lbz r10,0x1C` / `lbz r11,0x1E` 0x822F8074 / 0x822F8080, disc 0x822F47CC / 0x822F47D8) that name is
// InitialClientSave when it is not empty (`addi r4,r11,dword_8359795C@l` 0x822F80A4 / `dword_83556E5C`
// 0x822F47FC, copied out by `bl sub_82225850` 0x822F80FC / `bl sub_82226960` 0x822F4854).
//
// The level-load mode runs that setup again (CGameModeLoadLevel_vf6: TU3 `bl sub_8239EE30` 0x827571C8,
// which calls it at 0x8239F014; disc `bl sub_8240D150` 0x827229A8), so a store already read from that save is not read again: it holds the values gained
// since. The runtime forgets the read once the other player's store is written into the same save (its
// values are then no longer that save's).

#pragma once

#include <cstdint>

namespace refii::fable3 {

/// Whether session player `player`'s store may be written into the save a package write names:
/// `owned` is refii_bridge_player_owned(), `read_from_save` whether the store was read from that save
/// (refii_bridge_player_loaded_from). On an online client (owned 2) the joiner's store (player 2) is
/// written only into the save it was read from; everywhere else the runtime's own trust rule decides.
constexpr bool StoreMayBeWritten(uint32_t owned, int32_t player, bool read_from_save) {
  return owned != 2u || player != 2 || read_from_save;
}

/// Whether a save load's Lua read (_player_load_saved: the main save into player 1, the henchman save
/// into player 2, as the guest numbers its own players) fills that session player's store here: only
/// on the machine that plays both guest players' heroes as itself (alone, couch: owned 3) or on an
/// online host for player 1 (owned 1). On an online client the guest's Player 1 is the joiner, whose
/// store is read at the adoption, and the other store is the host's.
constexpr bool LuaLoadFills(uint32_t owned, int32_t player) {
  return (player == 1 || player == 2) && owned != 2u && ((owned >> (player - 1)) & 1u) != 0u;
}

}  // namespace refii::fable3
