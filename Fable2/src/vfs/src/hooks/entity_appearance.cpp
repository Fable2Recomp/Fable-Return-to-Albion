#include "vfs_hooks_private.h"

#include <cstdint>

#include "core/payload_bridge.h"
#include "hooks/ppc_externs.h"
#include "core/fable2_entity_walk.h"

// Each entity's look, taken where the guest states it.
//
// CECGraphicAppearance (component 3, constructor `sub_82571DF8`) is the renderable. Every one
// of its appearance setters stores its argument and then calls `sub_82573318(comp3)`:
//
//   SetAlpha        sub_82573220  +112  store 0x825732cc, call 0x825732f8
//   SetCameraAlpha  sub_82573128  +116  store 0x825731d4, call 0x82573200
//   SetScale        sub_82573078  +108  store 0x825730c0, call 0x82573110
//   SetAsDrawable   sub_825725A8  +197  store 0x825725cc, call 0x8257266c
//   tint (bytes)    sub_82573570  +80   call 0x82573754
//   tint (vector)   sub_82573770  +80   call 0x82573818
//   SaturationMask  sub_822B8188  +196  call 0x822b820c
//
// and `sub_82573318` packs exactly those fields into the appearance record it replicates. It is
// the one place every change passes, so it is hooked once rather than each setter seven times.
// This is how a creature's death reaches Godot: DeathType 5/6/7 ramp SetAlpha(1 - t/T) through
// `sub_82681868`, and every death tints the body {103,103,103,255} through `sub_82573570`
// (`sub_823A4E98`, 0x823a69c4).
//
// A LOAD writes Alpha, TintColour, SaturationMask and Scale straight into the component
// (`sub_82572238`, no setter), so that is hooked too. The constructor and destructor drop what
// was stated for the address: component memory is reused.
//
// THE DEFINITION states +192, DisableAlphaDepthWrites (vf8 `sub_825720A8`, 0x825721b8
// `stb r3, 0xC0(r31)`; disc `sub_82546D50`, 0x82546e60), the class's only writer of it. Each
// replication the command builder (`sub_82572C18`, disc `sub_825478C0`) posts model command 16
// whenever the opacity product is below 1.0 OR +192 is set, its alpha reference 255 when +192 is
// set or the product is under 1e-4, else -1 (0x82572c58..0x82572c94: `lbz r10, 0xC0(r31)` /
// `li r11, -1` / `li r11, 0xFF`). The twin keeps a reference >= 0 at its +228 (0x822d9e7c), 254
// from its constructor (`sub_82AA2658`), and binds it as ALPHAREF under ALPHAFUNC GREATER
// (`dword_83316F5C` = 4) on its alpha-tested draws: the colour draw of a surface that is not a
// cutout only (`sub_82220CA8` 0x82220d50 -> `sub_822251D8` 0x82225ac4) and the depth-only draw
// (`sub_822015B8` 0x822016fc). GREATER 255 passes nothing, so those draws write no colour and no
// depth and a translucent surface is left with its blended draw alone. Shipped, only the base
// definition (#330c5a47) names the field, and false.
//
// AN OWNER'S ALPHA IS ITS OWNED ENTITIES'. SetAlpha and SetCameraAlpha both send the entity message
// `off_820C378C` (slot +4 answers 2) carrying the product +112 * +116 (`sub_82202D58`, 0x825732E4 /
// 0x825731EC). The OwnerEntity component (vtable 0x820E4278, slot +28 0x820E4294 = `sub_828E8160`; disc
// 0x820E1348 / `sub_828C0998`) takes type 2 to `sub_828E8210` (disc `sub_828C0A48`), which calls SetAlpha
// `sub_82573220` on each owned entity's renderable with that value (`lfs f1,4(r27); bl` 0x828E83F0 / disc
// 0x828C0C28). Owners: a building and its doors (shopgroupmind.lua OBJECT_DOOR), an anvil and its hammer
// and metal piece (behaviourblacksmith.lua). Player one's camera fade is in that product; player two's
// camera writes no field. So the guest's own statements of ownership are taken where it makes them:
//   set     `Lua_OwnedEntity_SetOwner(CECOwnedEntity* r3, owner r4)` TU1 0x828C7210 / disc 0x828AB818 (from the
//           GDB "Owner" property `sub_828C7598`, Lua OwnedEntity.SetOwner and Breakable.Break): out of the old
//           owner's list, into the new one's CECEntityOwner (component 63) list (`sub_82456118` / `sub_82704F68`);
//   gone    the owned component's slot +60 TU1 `sub_828C7698` (vtable 0x820044FC) / disc `sub_828ABCA0`
//           (0x8200451C): out of its owner's list (`sub_828E80F8` / `sub_828C0770`);
// and each alpha the owner's message sets says which owner it came from (refii_bridge_alpha_owner_note). Player
// two's half draws an owned entity whose alpha follows its owner's at the owner's alpha and player two's
// camera's fade of the owner (Godot Engine_ViewFade); an alpha it is given otherwise ends that until the
// owner's next.

namespace {

/// The owner whose alpha message is being set on its owned entities on this thread (its entity), or 0.
thread_local uint32_t t_alpha_owner = 0u;

void StateAppearance(uint8_t* base, uint32_t component) {
  if (component == 0u) {
    return;
  }

  uint32_t words[kAppearanceWords];
  words[0] = refii::vfs::LoadGuestU32(base, component + 112u);
  words[1] = refii::vfs::LoadGuestU32(base, component + 116u);
  words[2] = refii::vfs::LoadGuestU32(base, component + 108u);
  words[3] = refii::vfs::LoadGuestU32(base, component + 80u);
  words[4] = refii::vfs::LoadGuestU32(base, component + 84u);
  words[5] = refii::vfs::LoadGuestU32(base, component + 88u);
  words[6] = refii::vfs::LoadGuestU32(base, component + 92u);
  words[kAppearanceFlags] =
      (refii::vfs::LoadGuestU8(base, component + 197u) != 0u ? kAppearanceDrawable : 0u) |
      (refii::vfs::LoadGuestU8(base, component + 196u) != 0u ? kAppearanceSaturation : 0u) |
      (refii::vfs::LoadGuestU8(base, component + 192u) != 0u ? kAppearanceNoAlphaDepth : 0u);
  refii::vfs::NoteAppearance(component, words);
  refii_bridge_alpha_owner_note(refii::vfs::LoadGuestU32(base, component + 4u), t_alpha_owner, words[0]);
  if (base != nullptr && component >= 0x10000u && component < 0xC0000000u) {
    refii::fable2::walk::MarkPartitionEntityDirty(refii::vfs::LoadGuestU32(base, component + 4u));
  }
}

}  // namespace

// sub_828E8210(CECOwnerEntity* r3, message r4): the owner's entity is the component's +4 (the component
// base's, `CECGraphicAppearance_Ctor` `stw r4,4(r31)` 0x82571E1C / disc 0x82546AC4); each SetAlpha it makes states its owner.
REX_EXTERN(rex_CECOwnerEntity_OnChangedAlpha) {
  refii::vfs::EnsureAlternateSignalStack();
  REX_FUNC_PROLOGUE();
  const uint32_t outer = t_alpha_owner;
  t_alpha_owner = ctx.r3.u32 != 0u ? refii::vfs::LoadGuestU32(base, ctx.r3.u32 + 4u) : 0u;
  __imp__rex_CECOwnerEntity_OnChangedAlpha(ctx, base);
  t_alpha_owner = outer;
}

// (CECOwnedEntity* r3, owner entity r4): the owned entity is the component's +4; 0 or a dead owner leaves it none.
REX_EXTERN(rex_CECOwnedEntity_SetOwner) {
  refii::vfs::EnsureAlternateSignalStack();
  REX_FUNC_PROLOGUE();
  const uint32_t component = ctx.r3.u32;
  const uint32_t owner = ctx.r4.u32;
  __imp__rex_CECOwnedEntity_SetOwner(ctx, base);
  if (component != 0u) {
    refii_bridge_alpha_owner_set(refii::vfs::LoadGuestU32(base, component + 4u), owner);
  }
}

REX_EXTERN(rex_CECOwnedEntity_Detach) {
  refii::vfs::EnsureAlternateSignalStack();
  REX_FUNC_PROLOGUE();
  if (ctx.r3.u32 != 0u) {
    refii_bridge_alpha_owner_set(refii::vfs::LoadGuestU32(base, ctx.r3.u32 + 4u), 0u);
  }
  __imp__rex_CECOwnedEntity_Detach(ctx, base);
}

REX_EXTERN(rex_CECGraphicAppearance_ReplicateAppearance) {
  refii::vfs::EnsureAlternateSignalStack();
  REX_FUNC_PROLOGUE();
  StateAppearance(base, ctx.r3.u32);
  REFII_VFS_NATIVE_PASSTHROUGH(rex_CECGraphicAppearance_ReplicateAppearance);
}

// sub_825728E8(CECGraphicAppearance* r3) (disc sub_82547590): WHAT THE ENTITY DRAWS is about to change.
// It tells every linked subcomponent to drop what it submitted. The guest calls it before each change
// of the +12 list or of a listed mesh: the morph's and the eyes' removal, the animated mesh's model
// (disc sub_82550450), the morph rebuild (disc sub_8246B220), and the electric shock that takes a
// creature's morph out, draws its skeleton in its place and puts the morph back (disc sub_82977498).
// The walk holds the model and the parts it read until the entity is marked, so the mark is made here;
// it reads them at the end of the step, after the change. The setters skip the call while +144 bit
// 0x80 is still set, which the walk tests itself.
REX_EXTERN(rex_CECGraphicAppearance_Invalidate) {
  refii::vfs::EnsureAlternateSignalStack();
  REX_FUNC_PROLOGUE();
  const uint32_t component = ctx.r3.u32;
  if (base != nullptr && component >= 0x10000u && component < 0xC0000000u) {
    refii::fable2::walk::MarkPartitionEntityDirty(refii::vfs::LoadGuestU32(base, component + 4u));
  }
  REFII_VFS_NATIVE_PASSTHROUGH(rex_CECGraphicAppearance_Invalidate);
}

// sub_82572238(CECGraphicAppearance* r3, archive r4, version r5): both directions; a save
// restates what the component already holds, which records nothing new.
REX_EXTERN(rex_CECGraphicAppearance_Serialize) {
  refii::vfs::EnsureAlternateSignalStack();
  REX_FUNC_PROLOGUE();
  const uint32_t component = ctx.r3.u32;
  __imp__rex_CECGraphicAppearance_Serialize(ctx, base);
  StateAppearance(base, component);
}

// vf8 `sub_825720A8(CECGraphicAppearance* r3, definition r4)`: the definition's fields, +192
// among them, written after the constructor.
REX_EXTERN(rex_CECGraphicAppearance_ApplyDefinition) {
  refii::vfs::EnsureAlternateSignalStack();
  REX_FUNC_PROLOGUE();
  const uint32_t component = ctx.r3.u32;
  __imp__rex_CECGraphicAppearance_ApplyDefinition(ctx, base);
  StateAppearance(base, component);
}

REX_EXTERN(rex_CECGraphicAppearance_Ctor) {
  refii::vfs::EnsureAlternateSignalStack();
  REX_FUNC_PROLOGUE();
  refii::vfs::ForgetAppearance(ctx.r3.u32);
  REFII_VFS_NATIVE_PASSTHROUGH(rex_CECGraphicAppearance_Ctor);
}

REX_EXTERN(rex_CECGraphicAppearance_ScalarDtor) {
  refii::vfs::EnsureAlternateSignalStack();
  REX_FUNC_PROLOGUE();
  refii::vfs::ForgetAppearance(ctx.r3.u32);
  if (ctx.r3.u32 != 0u) {
    refii_bridge_alpha_owner_forget(refii::vfs::LoadGuestU32(base, ctx.r3.u32 + 4u));
  }
  REFII_VFS_NATIVE_PASSTHROUGH(rex_CECGraphicAppearance_ScalarDtor);
}
