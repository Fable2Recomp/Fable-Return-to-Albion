// refii — AN ONLINE JOINER'S OWN HERO TAKES NO WORN-ITEM MESSAGE FROM THE HOST (Fable 2 co-op).
//
// Only the session host sends the worn-item messages: the send gates `sub_824C5D48` (0xD7, removed) and
// `sub_824C5528` (0xD6, added) test net+0x34 and net+0x35, and lhNetManager_AcceptJoinAsClient leaves +0x35
// clear on a client (TU1 0x82334ED8 `stb r11,0x34` / 0x82334EE4 `stb r30,0x35`). The joiner's own hero is
// the joiner's to dress (HeroState, the peer form); the host's copy of it is redressed from that statement
// (CoopRedressPlayer), and every take-off and wear the host's copy makes comes back as 0xD7 / 0xD6 / 0xD8:
//
//   0xD7 `sub_824C5E08` (disc `sub_82576A20`, called TU1 0x8239BBB8 / disc 0x82387590): `bl 0x824F1420`
//        (0x824C5F40) removes EVERY item of the record from the owner's inventory (FindItemByRecordHash +
//        `sub_824F12A0` in a loop) — the joiner lost a replaced hat outright.
//   0xD6 `sub_824C5718` (disc `sub_82576330`, 0x8239BAC8 / 0x823874A0): finds or makes the item
//        (CECInventory_AddOneOfRecord 0x824C5868) and wears it — a worn item re-made loses its state.
//   0xD8 `sub_824C5A20` (disc `sub_82576638`, 0x8239BCA0 / 0x82387678): the dye.
//
// Each takes r3 = the hero's component 15 (owner at +4: `lwz r11,4(r30)`), r4 = the message, returns
// nothing the caller reads, and changes only that hero's inventory and appearance before its own refresh
// (`sub_824C1FC8`, `sub_824C09C0`). On the joiner, a message about its own hero is the host's echo of the
// joiner's statement and is not applied; every other hero's (the host's hero one) is the guest's own.

#include <cstdint>

#include <rex/logging.h>

#include "core/refii_mod.h"
#include "core/refii_mod_requests.h"
#include "hooks/ppc_externs.h"
#include "vfs_hooks_private.h"

PPC_EXTERN_FUNC(__imp__rex_CECAppearanceModifiers_NetWornRemoved);
PPC_EXTERN_FUNC(__imp__rex_CECAppearanceModifiers_NetWornAdded);
PPC_EXTERN_FUNC(__imp__rex_CECAppearanceModifiers_NetWornDyed);

extern "C" int RefiiCoopGetOwnHero(void);

namespace {

using refii::mods::LoadU32;

bool JoinersOwnHero(uint8_t* base, uint32_t modifiers) {
  if (refii_mod_player_here(1) != 0 || refii_mod_player_here(2) == 0 || RefiiCoopGetOwnHero() == 0) {
    return false;
  }
  if (modifiers < 0x10000u || modifiers >= 0xE0000000u) {
    return false;
  }
  const uint32_t own = refii_mod_player_hero(base, 2);
  return own != 0u && LoadU32(base, modifiers + 4u) == own;
}

bool Dropped(uint8_t* base, uint32_t modifiers, const char* what) {
  if (!JoinersOwnHero(base, modifiers)) {
    return false;
  }
  static uint32_t logged = 0;
  if (logged < 16u) {
    ++logged;
    REXLOG_INFO("Refii co-op worn echo: the host's {} for this joiner's own hero is not applied (#{})", what,
                logged);
  }
  return true;
}

}  // namespace

REX_EXTERN(rex_CECAppearanceModifiers_NetWornRemoved) {
  REX_FUNC_PROLOGUE();
  if (Dropped(base, ctx.r3.u32, "worn-item removal (0xD7)")) {
    return;
  }
  __imp__rex_CECAppearanceModifiers_NetWornRemoved(ctx, base);
}

REX_EXTERN(rex_CECAppearanceModifiers_NetWornAdded) {
  REX_FUNC_PROLOGUE();
  if (Dropped(base, ctx.r3.u32, "worn-item wear (0xD6)")) {
    return;
  }
  __imp__rex_CECAppearanceModifiers_NetWornAdded(ctx, base);
}

REX_EXTERN(rex_CECAppearanceModifiers_NetWornDyed) {
  REX_FUNC_PROLOGUE();
  if (Dropped(base, ctx.r3.u32, "worn-item dye (0xD8)")) {
    return;
  }
  __imp__rex_CECAppearanceModifiers_NetWornDyed(ctx, base);
}
