// WHO MAY CHANGE A HERO FROM A NETWORK CLIENT (mod_api.cpp JoinerRefuses; the catalog's HeroWriteOwnerMeaning).
// Pure: the caller states the machine and the write.
//
// THE GAME CHANGES A PURSE, RENOWN, MORALITY AND PURITY ONLY ON THE SESSION HOST. Each writer reads the net context
// (game+0x8C) and goes on only with its +0x34 and +0x35 both set; else, unless the entity's component 91 says it is a
// replica here (+0x6B), it returns having changed nothing:
//   CECMoney_Modify          TU1 0x8242E708..0x8242E738 (lbz 0x34 0x8242E710, lbz 0x35 0x8242E71C) -> LABEL_84, no add;
//                            disc 0x8239E82C..0x8239E83C
//   lhHeroStats_ModifyMorality  TU1 0x824D5CDC..0x824D5D1C `if (!host && (!net91 || !*(net91+107))) return`;
//                            disc 0x8249CE4C..0x8249CE84
//   lhHeroStats_ModifyPurity TU1 0x824D6CF0..0x824D6D28; disc 0x8249DE60..0x8249DE98 (the same shape)
//   lhHeroStats_ModifyRenown TU1 0x824D6418..0x824D6444 (!host -> LABEL_90, after the replica's own add at 0x824D63DC);
//                            disc 0x8249D588..0x8249D598
// Player one's hero on a joiner is the host's: every write to it is refused.
// THE JOINER'S OWN HERO (player two there) IS ITS OWN for experience and, through the host, gold:
//   CECExperience_Modify off the host goes on for hero two when its r6 is clear: `clrlwi r11,r30` / `bne` return, then
//                            `bl lhEntity_GetRenderObject` / `cmplw r31,r3` / `bne` return (TU1 0x8256DC84..0x8256DCA4;
//                            disc 0x8251C2B4..0x8251C2D4), and the change goes to the host as 0x34 (TU1 0x8256E254..
//                            0x8256E284), which applies it in its receive. CECExperience_Spend pays through it (r6 0).
//   gold                     the game's own call is a no-op there; the mod API sends the change to the host
//                            (mod_events.cpp RelayJoinerGold), which makes it and sends it back (0x2F).
#pragma once

#include <cstdint>

namespace refii::coop {

/// A hero write, by the gate the game's own writer has.
enum class HeroWriteGate : int32_t {
  kLocal = 0,      ///< no session gate (an inventory add, experience spent): the machine's own copy changes
  kHostOnly = 1,   ///< changed only on the session host (net +0x34 && +0x35): renown, morality, purity
  kOwnHero = 2,    ///< off the host, the machine's own hero only (player two on a joiner): experience given, gold
};

/// Whether a write is refused: on an online joiner, any write to player one's hero (the host's), a host-only write
/// to anything while this machine is not the session host, and an own-hero write to anything but its own hero.
constexpr bool JoinerWriteRefused(bool online_joiner, int32_t player, HeroWriteGate gate, bool session_host) {
  return online_joiner && (player == 1 || (!session_host && (gate == HeroWriteGate::kHostOnly ||
                                                             (gate == HeroWriteGate::kOwnHero && player != 2))));
}

}  // namespace refii::coop
