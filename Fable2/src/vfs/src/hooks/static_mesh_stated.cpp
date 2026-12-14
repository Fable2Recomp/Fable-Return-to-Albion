#include "vfs_hooks_private.h"

#include <cstdint>

#include "core/fable2_entity_walk.h"
#include "core/payload_bridge.h"
#include "hooks/ppc_externs.h"

// A static mesh's model, taken at the guest's setter.
//
//   sub_828E7EE0(CECGraphicAppearanceStaticMesh* r3, const uint32_t* r4)   (disc sub_828AB128)
//       Component 4 (vtable slot 4 `li r3,4`). Stores the model `lwz r11,0(r4) ; stw r11,0x18(r3)`
//       (0x828E7EF4 / 0x828E7EFC; disc 0x828AB13C / 0x828AB144), the field the definition apply
//       (slot 8) filled from "Mesh"; r3+4 is the owning entity (`lwz r11,4(r3)` 0x828E7F00 /
//       0x828AB148). Its only caller is the upgradeable furniture's level apply (TU1 0x825CB35C in
//       sub_825CB190, disc 0x82560F7C in sub_82560DB0) with the "Level_<n>" record's "Mesh", reached
//       from the furniture screen's upgrade and from the furniture's activate (component slot 11,
//       run by lhEntity_Activate 0x8238BE58 / 0x82391628), so it runs again on every load.
//
// A model unlike the one held is stated: the entity's record leaves static ownership, so the
// dynamic path draws the entity's own model, and the walk samples the entity now.

REX_EXTERN(rex_CECGraphicAppearanceStaticMesh_SetMesh) {
  refii::vfs::EnsureAlternateSignalStack();
  REX_FUNC_PROLOGUE();
  const uint32_t component = ctx.r3.u32;
  const uint32_t model_at = ctx.r4.u32;
  const bool valid = base != nullptr && component >= 0x10000u && component < 0xC0000000u &&
                     model_at >= 0x10000u && model_at < 0xC0000000u;
  const uint32_t held = valid ? refii::vfs::LoadGuestU32(base, component + 0x18u) : 0u;
  const uint32_t stated = valid ? refii::vfs::LoadGuestU32(base, model_at) : 0u;
  __imp__rex_CECGraphicAppearanceStaticMesh_SetMesh(ctx, base);
  if (!valid || stated == held) {
    return;
  }
  const uint32_t entity = refii::vfs::LoadGuestU32(base, component + 4u);
  if (entity < 0x10000u || entity >= 0xC0000000u) {
    return;
  }
  const uint64_t uid = (static_cast<uint64_t>(refii::vfs::LoadGuestU32(base, entity + 0x14u)) << 32) |
                       refii::vfs::LoadGuestU32(base, entity + 0x18u);
  refii_bridge_static_world_state_model_changed(uid);
  refii::fable2::walk::MarkPartitionEntityDirty(entity);
}
