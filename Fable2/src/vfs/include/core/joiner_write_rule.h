// WHO MAY CHANGE A HERO FROM A NETWORK CLIENT (mod_api.cpp JoinerRefuses; the catalog's HeroWriteOwnerMeaning).
// Pure: the caller states the machine and the write.
//
// THE GAME CHANGES A PURSE, RENOWN, MORALITY, PURITY AND EXPERIENCE ONLY ON THE SESSION HOST. Each writer reads the
// net context (game+0x8C) and goes on only with its +0x34 and +0x35 both set; else, unless the entity's component 91
// says it is a replica here (+0x6B), it returns having changed nothing:
//   CECMoney_Modify          TU1 0x8242E708..0x8242E738 (lbz 0x34 0x8242E710, lbz 0x35 0x8242E71C) -> LABEL_84, no add;
//                            disc 0x8239E82C..0x8239E83C
//   lhHeroStats_ModifyMorality  TU1 0x824D5CDC..0x824D5D1C `if (!host && (!net91 || !*(net91+107))) return`;
//                            disc 0x8249CE4C..0x8249CE84
//   lhHeroStats_ModifyPurity TU1 0x824D6CF0..0x824D6D28; disc 0x8249DE60..0x8249DE98 (the same shape)
//   lhHeroStats_ModifyRenown TU1 0x824D6418..0x824D6444 (!host -> LABEL_90, after the replica's own add at 0x824D63DC);
//                            disc 0x8249D588..0x8249D598
//   CECExperience_Modify     TU1 0x8256DC54..0x8256DC80; disc 0x8251C284..0x8251C294
// On an online joiner the call is therefore a silent no-op (run B25: give_gold on the joiner's own hero answered true,
// the purse unchanged on both machines), and no joiner-to-host purse relay exists: such a write is refused there.
// Player one's hero on a joiner is the host's: every write to it is refused. CECExperience_Spend has no such gate
// (no net read in it): it changes the joiner's copy of its own hero.
#pragma once

#include <cstdint>

namespace refii::coop {

/// A hero write, by the gate the game's own writer has.
enum class HeroWriteGate : int32_t {
  kLocal = 0,      ///< no session gate (an inventory add, experience spent): the machine's own copy changes
  kHostOnly = 1,   ///< changed only on the session host (net +0x34 && +0x35): gold, renown, morality, purity, experience given
};

/// Whether a write is refused: on an online joiner, any write to player one's hero (the host's), and a host-only
/// write to anything while this machine is not the session host.
constexpr bool JoinerWriteRefused(bool online_joiner, int32_t player, HeroWriteGate gate, bool session_host) {
  return online_joiner && (player == 1 || (gate == HeroWriteGate::kHostOnly && !session_host));
}

}  // namespace refii::coop
