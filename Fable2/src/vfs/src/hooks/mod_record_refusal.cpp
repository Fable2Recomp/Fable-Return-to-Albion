// refii — A MOD RECORD IS NOT HANDED TO A SYSTEM THE GAME'S OWN SAVE WRITES (hooks/mod_record_refusal.h).
//
// The refusals sit on the guest function that receives the record, so every route reaches them: the shipped
// Lua natives a mod's Lua calls in the game VM, Refii.*, a Godot script's run_lua, a C++ mod's run_game_lua and
// the game's own callers. Each skips the game's call; the natives return nothing to Lua.
//
//   SAVING ENTITY   Entity.SetAsGameSaving TU1 0x823B1478 / disc 0x825BC9E0 and Entity.SetAsLevelSaving
//     0x823B1338 / 0x825BC8A0 (r3 the entity's smart pointer). The native first refreshes the pointer (TU1
//     823B148C / 823B134C `bl sub_82227390`; disc 825BC9F4 / 825BC8B4 `bl sub_822274B0`: a stale handle is
//     looked up again by the pointer's UniqueID), then sets the bit only on a live entity: `bl lhSmartPtr_Deref;
//     lbz r11,0x90(r3); rlwinm r10,r11,0,25,25` (0x40, TU1 823B14C0 / 823B1380, disc 825BCA28 / 825BC8E8), then
//     `ori r10,r11,1 (2); stb r10,0x90(r3)` (TU1 823B14EC / 823B13AC, disc 825BCA54 / 825BC914). The hook takes
//     the entity through lhScriptEntityRef_Resolve (TU1 0x82227560 / disc 0x82227680: `bl` that same refresh at
//     82227574 / 82227694, then `lwz r11,4(r31); lwz r10,0(r11)`), so it refuses exactly the entity the native
//     would mark. The entity header writer writes the record from entity+0x1C (TU1 8238C2A4 / disc 82391A74
//     `lwz r8,0x1C(r31)`). A mod record's entity is not made saving.
//   EXPRESSION      the performer's set-available leaf TU1 0x82415178 / disc 0x823E75B0 (IDA's name for it,
//     AddSimpleWorldIcon_p_ctor, is wrong): `mr r30,r3` the performer, `mr r29,r4` a {record, entry} pair,
//     `mr r26,r5` on; with r5 set and the record not among the known (+0x88..+0x8C, 20-byte entries) it pushes
//     the pair at +0x84 (TU1 82415208 `lwz r11,0(r29)` .. 82415234 `bl sub_82417FA0`). Called by the Lua native
//     (TU1 82415B30 / disc 823E7F68), the reward giver (82841F08 / 827AF0B8), sub_82392250 (8239C268 /
//     82387C40), sub_824162E8 that registers the leaf itself as the Lua method SetExpressionRecordAsAvailable
//     (TU1 82416604 / disc 823E8A3C `addi r6,r7,<leaf>@l`) and sub_82419A28 (82419A50 / disc 823EBF70). Refused
//     when switched on for a mod record.
//   ABILITY         the ability component's record leaf TU1 0x82762FF8 / disc 0x82737D40 (r3 the component, r4
//     the record: `mr r30,r4; bl sub_821DA348` stores {r4, entry}; `stw r10,0xC(r31)`). Called by the Lua native
//     after the name resolver (TU1 82762FD0 `bl sub_8219C5E8`, 82762FD8 `lwz r4,var_20(r1)`) and sub_82392250.
//   TITLE and GIFT  in their existing hooks (mod_events.cpp rex_CECStats_AddUnlockedTitle,
//     rex_lhGiftComponent_GiveGift), one call into RefuseModRecord each.
//
// A record is a mod record when its key is stated 0.5 or more: 1 a mounted mod's, 0.5 a dropped mod's. The
// test is the take-out's own (hooks/entity_save_takeout.h IsStatedModRecord), and it answers at once from the
// count key when no mod record is stated, so a session with no mod builds no key.
//
// THE SAVE BITS A COMPONENT SETS ITSELF (CECCreature_vf8 ORs 0x01 into entity+0x90 with no SetAs call, TU1
// 823A35D8 / disc 82431B90) are left alone: an entity of a mod record carries the game's never-save flag from its
// build (hooks/mod_entity_unsaved.cpp), and the Entities writer skips it whatever its save bits say.

#include "hooks/mod_record_refusal.h"

#include <cstdint>
#include <cstdio>
#include <cstring>
#include <mutex>
#include <set>
#include <string>
#include <utility>

#include <rex/logging.h>

#include "core/payload_bridge.h"
#include "core/refii_mod.h"
#include "hooks/entity_save_takeout.h"
#include "hooks/ppc_externs.h"
#include "vfs_hooks_private.h"

PPC_EXTERN_FUNC(__imp__rex_CEntity_SetAsGameSaving);
PPC_EXTERN_FUNC(__imp__rex_CEntity_SetAsLevelSaving);
PPC_EXTERN_FUNC(__imp__rex_ExpressionPerformer_SetExpressionAvailable);
PPC_EXTERN_FUNC(__imp__rex_PlayerAbility_SetAbilityRecord);
PPC_EXTERN_FUNC(__imp__rex_lhScriptEntityRef_Resolve);

namespace refii::saves {

bool RefuseModRecord(uint32_t record, const char* what) {
  if (!IsStatedModRecord(record)) {
    return false;
  }
  static std::mutex mutex;
  static std::set<std::pair<uint32_t, std::string>> told;
  bool first = false;
  {
    std::lock_guard lock(mutex);
    first = told.emplace(record, what).second;
  }
  if (first) {
    char text[256];
    std::snprintf(text, sizeof(text),
                  "mod record %08x refused as %s: the game's save would write it, and a game without the mod "
                  "has no such record",
                  record, what);
    refii_bridge_mod_error_post(text, std::strlen(text));
    REXLOG_WARN("[mods] {}", text);
  }
  return true;
}

}  // namespace refii::saves

namespace {

using refii::mods::LoadU32;
using refii::saves::RefuseModRecord;

constexpr uint32_t kEntityRecord = 0x1Cu;
constexpr uint32_t kEntityFlags = 0x90u;
constexpr uint8_t kEntityLive = 0x40u;

/// The record of the entity an Entity native (r3 its smart pointer) would make saving: the entity the guest's
/// lhScriptEntityRef_Resolve gives (the native's own refresh, then the handle's object), when it carries the
/// 0x40 the native tests. 0 when the native would set no bit, or when no mod record is stated (then nothing is
/// called).
uint32_t SavingEntityRecord(const PPCContext& ctx, uint8_t* base) {
  if (!refii::saves::ModRecordsStated()) {
    return 0u;
  }
  PPCContext work = refii::mods::Frame(ctx);
  work.r3.u64 = ctx.r3.u32;
  __imp__rex_lhScriptEntityRef_Resolve(work, base);
  const uint32_t entity = work.r3.u32;
  if (entity == 0u || (refii::mods::LoadU8(base, entity + kEntityFlags) & kEntityLive) == 0u) {
    return 0u;
  }
  return LoadU32(base, entity + kEntityRecord);
}

}  // namespace

REX_EXTERN(rex_CEntity_SetAsGameSaving) {
  REX_FUNC_PROLOGUE();
  if (RefuseModRecord(SavingEntityRecord(ctx, base), "a saving entity (SetAsGameSaving)")) {
    return;
  }
  __imp__rex_CEntity_SetAsGameSaving(ctx, base);
}

REX_EXTERN(rex_CEntity_SetAsLevelSaving) {
  REX_FUNC_PROLOGUE();
  if (RefuseModRecord(SavingEntityRecord(ctx, base), "a saving entity (SetAsLevelSaving)")) {
    return;
  }
  __imp__rex_CEntity_SetAsLevelSaving(ctx, base);
}

REX_EXTERN(rex_ExpressionPerformer_SetExpressionAvailable) {
  REX_FUNC_PROLOGUE();
  if ((ctx.r5.u32 & 0xFFu) != 0u && ctx.r4.u32 != 0u &&
      RefuseModRecord(LoadU32(base, ctx.r4.u32), "an expression")) {
    return;
  }
  __imp__rex_ExpressionPerformer_SetExpressionAvailable(ctx, base);
}

REX_EXTERN(rex_PlayerAbility_SetAbilityRecord) {
  REX_FUNC_PROLOGUE();
  if (RefuseModRecord(ctx.r4.u32, "an ability")) {
    return;
  }
  __imp__rex_PlayerAbility_SetAbilityRecord(ctx, base);
}
