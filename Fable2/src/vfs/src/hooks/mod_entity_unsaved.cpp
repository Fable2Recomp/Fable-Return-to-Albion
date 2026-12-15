// refii — AN ENTITY MADE FROM A MOD RECORD IS NEVER WRITTEN BY THE GAME'S SAVE.
//
// The game's calls, read in the binary (TU1 / disc):
//
//   BUILDER sub_8238DCC8 / sub_82393498 (r3 the entity, r4 the record hash): `mr r19,r3` / `mr r31,r4` (TU1
//     8238DCE0 / 8238DCE4, disc 823934B0 / 823934B4), the record into entity+0x1C (8238DDC4 / 82393594 `stw
//     r10,0x1C(r19)` from sub_821DA348's out+0, which is r4). Every creation reaches it through sub_8238B860 /
//     sub_82391030 (8238B8FC / 823910CC: Lua CreateEntity, InstantiateItem for an equipped weapon, spawns), and
//     every load through the Entities reader (8238CAF4 / 823922C4, r4 = `lwz r4,0x1C(r23)` the saved record).
//   NEVER-SAVE FLAG entity+0x91 bit 0x40. The Entities writer tests it before it opens the entity's element (TU1
//     823671E0 `lbz r11,0x91(r31)` / 823671E4 `rlwinm r10,r11,0,25,25` / 82367200 `beq` past it; disc 82362880 /
//     82362884 / 823628A0), the level writer and the level-save check read it too, and the attach that passes the
//     carrier's save bit to a child reads the PARENT's +0x91 first (825EA4B4 / 8250C804). The game sets it on its
//     own runtime weapons: lhCoop_ArmHenchmanWeapons TU1 82316000 `ori r10,r11,0x40` / 82316004 `stb
//     r10,0x91(r30)`, disc 82352360 / 82352364. It has no setter, so it is stored as the game stores it.
//
// Set on entry, before the original: a load has already put the file's save bits into +0x90, and a child that a
// component attaches during the build must see the flag on its parent. The header serializer touches only 0x80 of
// +0x91 (8238C4AC `insrwi r8,r7,8,17`), so the flag survives a load.
//
// What the save then holds: no Entity element for the mod-record entity. A reference to it elsewhere in the save (a
// carrier's SlotEntity, the weapon set's CarrySlotToWeapon) names a UniqueID no entity has; both resolvers skip
// a missing one and drop the list (CECCarrying_vf12 824F9760 / 824FEF28, the weapon set's vf11 824A9AD8 /
// 82492428). The item itself is carried by the take-out (hooks/entity_save_takeout.cpp).
//
// The test is the take-out's (IsStatedModRecord): a session with no mod record answers from the count key alone.

#include <cstdint>

#include <rex/logging.h>

#include "core/refii_mod.h"
#include "hooks/entity_save_takeout.h"
#include "hooks/ppc_externs.h"

PPC_EXTERN_FUNC(__imp__rex_lhEntity_BuildFromRecord);

namespace {
constexpr uint32_t kFlags = 0x91u;
constexpr uint8_t kNeverSaved = 0x40u;
}  // namespace

// The builder: r3 the entity, r4 the record hash. TU1 0x8238DCC8 / disc 0x82393498.
REX_EXTERN(rex_lhEntity_BuildFromRecord) {
  REX_FUNC_PROLOGUE();
  const uint32_t entity = ctx.r3.u32;
  const uint32_t record = ctx.r4.u32;
  if (entity >= 0x10000u && entity < 0xC0000000u && refii::saves::IsStatedModRecord(record)) {
    const uint8_t flags = refii::mods::LoadU8(base, entity + kFlags);
    if ((flags & kNeverSaved) == 0u) {
      refii::mods::StoreU8(base, entity + kFlags, static_cast<uint8_t>(flags | kNeverSaved));
      REXLOG_DEBUG("Refii save sections: entity 0x{:08X} of mod record {:08X} is not written by the game's save",
                   entity, record);
    }
  }
  __imp__rex_lhEntity_BuildFromRecord(ctx, base);
}
