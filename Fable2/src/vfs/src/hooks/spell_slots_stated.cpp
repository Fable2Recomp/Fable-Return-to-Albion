// THE D-PAD SPELL SLOTS AS THE GUEST'S VALIDATOR LEAVES THEM.
//
// `sub_828B9050` (disc `sub_8283EBB8`, identical bodies) takes r3 = the CECSpellManager's int8 [2][5]
// slot table at manager+0x80, never writes r3, and is the last word on the table: it clears a slot
// whose will is no longer offered (`stbx r31,r7,r8` 0x828B9194, disc 0x8283ECFC) and fills an empty
// one. Every caller passes manager+0x80 and every writer of the table ends in it: SetSpellSlot
// (`addi r3,r30,0x80` 0x82541F44 then `bl` 0x82541F64/0x82541F68, disc 0x8242C984 / 0x8242C9A4/A8),
// the constructor's and vf8's resets, vf9's save load, SetAbilityLevel, sub_82541DE8 and the Lua plane
// setters. The owner is the manager's +4, stored by its constructor (`stw r4,4(r31)` 0x8253CC40, disc
// 0x82427698) and handed by SetSpellSlot to the locally-controlled test (`lwz r3,4(r30)` 0x82541F78,
// disc 0x8242C9B8).
//
// The offer planes are not stated here: the "awarded" plane setter stores without validating
// (`stb r29,0x9C(r11)` 0x82540F20, disc 0x8242B960). The open widget states them (@Spell.Widget).

#include <cstdint>

#include "vfs_hooks_private.h"
#include "core/guest_state.h"
#include "core/payload_bridge_fable2.h"
#include "hooks/ppc_externs.h"

PPC_EXTERN_FUNC(__imp__rex_SpellCastTable_Validate);

namespace {

constexpr uint32_t kTableInManager = 0x80u;
constexpr uint32_t kManagerOwner = 4u;
constexpr uint32_t kSlots = 5u;

}  // namespace

REX_EXTERN(rex_SpellCastTable_Validate) {
  REX_FUNC_PROLOGUE();
  const uint32_t table = ctx.r3.u32;
  __imp__rex_SpellCastTable_Validate(ctx, base);
  if (table < 0x10000u + kTableInManager) {
    return;
  }
  const uint32_t manager = table - kTableInManager;
  int8_t slots[kSlots];
  for (uint32_t i = 0u; i < kSlots; ++i) {
    slots[i] = static_cast<int8_t>(refii::vfs::LoadGuestU8(base, table + i));
  }
  refii_bridge_spell_slots_stated(refii::vfs::LoadGuestU32(base, manager + kManagerOwner), manager, slots);
}
