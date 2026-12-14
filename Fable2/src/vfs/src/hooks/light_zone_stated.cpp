// AN ENTITY'S LIGHTING ZONE, STATED BY THE SETTER THAT KEEPS IT.
//
// `sub_822D8AA8` (disc `sub_822D91A8`, identical bodies) is the renderable's zone setter, r3 = the
// renderable (component 3), owner entity at +4 (`lwz r11,4(r29)` TU1 0x822D8AF4, disc 0x822D91F4). By its
// LightZoneMode (+0xCC) it stores the zone at +0xD0: 1 first (`stw r30,0xD0(r29)` 0x822D8AC0, disc
// 0x822D91C0), then the building under it or the owner's building (0x822D8C48, 0x822D8C5C, 0x822D8DE0;
// disc 0x822D9348, 0x822D935C, 0x822D94E0), 1 (0x822D8C68, disc 0x822D9368) or 0 for all (0x822D8DFC,
// disc 0x822D94FC). Its callers are the component's vf11 (`b sub_822D8AA8` 0x82572430, disc 0x825470D8)
// and the re-zone walk `sub_821C1888` (disc `sub_821C1A88`). The renderable's constructor never stores
// +0xD0 (`sub_82571DF8` writes +0xCC 0x82571F6C and +0xD4 0x82571F70; disc `sub_82546AA0` 0x82546C14,
// 0x82546C18), so the setter is the zone's statement.

#include <cstdint>

#include "vfs_hooks_private.h"
#include "core/guest_state.h"
#include "core/payload_bridge_fable2.h"
#include "hooks/ppc_externs.h"

PPC_EXTERN_FUNC(__imp__rex_lhRenderable_SetLightZone);

REX_EXTERN(rex_lhRenderable_SetLightZone) {
  REX_FUNC_PROLOGUE();
  const uint32_t renderable = ctx.r3.u32;
  __imp__rex_lhRenderable_SetLightZone(ctx, base);
  if (renderable < 0x10000u || renderable >= 0xC0000000u) {
    return;
  }
  const uint32_t entity = refii::vfs::LoadGuestU32(base, renderable + 4u);
  if (entity >= 0x10000u && entity < 0xC0000000u) {
    refii_bridge_light_zone_stated(entity, refii::vfs::LoadGuestU32(base, renderable + 0xD0u));
  }
}
