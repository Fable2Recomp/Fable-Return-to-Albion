// refii — the widened entity serializer pair (hooks/entity_save_sections.cpp), for the save hooks and the
// later stages that put a part in it. The sections and their rules: core/entity_save_sections.h.

#pragma once

#include <cstddef>
#include <cstdint>
#include <functional>

#include <rex/ppc/context.h>

#include "core/entity_save_sections.h"

namespace refii::saves {

/// A part of our per-entity state. Inside a serialize call that writes (mode 1 or 2) `take` takes the
/// entity's records of this part out of what the game is about to write, through the game's own calls,
/// and returns the bytes to keep for them (empty: nothing of this part on the entity); `after` puts back
/// what `take` took once the game has written. `give` hands this part's bytes back to a built entity
/// through the game's own calls. Each runs on the guest thread with a context of its own.
struct Part {
  uint32_t tag = 0;
  Bytes (*take)(PPCContext& ctx, uint8_t* base, uint32_t entity) = nullptr;
  void (*after)(PPCContext& ctx, uint8_t* base, uint32_t entity) = nullptr;
  void (*give)(PPCContext& ctx, uint8_t* base, uint32_t entity, const Bytes& bytes) = nullptr;
};

/// Registers a part (once, at start). The mod take-out (hooks/entity_save_takeout.h) is registered with the
/// state itself.
void AddPart(const Part& part);

/// The owner of `entity`'s section (its UniqueID read where the serializer's header reads it).
Owner OwnerOfEntity(uint8_t* base, uint32_t entity);

/// Gives `entity` its section back now, through each part's `give`: idempotent per build of the entity
/// (core/entity_save_sections.h GivenMarks). True when anything was given.
bool GiveBack(PPCContext& ctx, uint8_t* base, uint32_t entity);

/// "Entity E's component K is about to be read from archive A" — the deserializer's builder, at each
/// component's slot-9 read, once the archive is that call's r4 (TU1 0x8238E8F8 / disc 0x823940C8). The
/// observer returns the archive that read takes: `archive` for the game's own, or one of ours positioned
/// at that component (the visit record); the game's BeginChild / EndChild stay on its own archive (r22).
/// One observer; none today.
using ComponentRead = uint32_t (*)(uint8_t* base, uint32_t entity, uint32_t component, uint32_t archive);
void SetComponentRead(ComponentRead observer);

/// Hero two written into a record of ours (the visit record, hooks/visit_record.cpp): `write` runs with the
/// parts' take around it as the serializer's call does, so what is ours stays out of the record, and what they
/// took becomes hero two's section, written with player two's next hero package.
void WriteHeroTwo(PPCContext& ctx, uint8_t* base, uint32_t entity, const std::function<void()>& write);

// ---------------------------------------------------------------- the save hooks (player_state_hooks.cpp)

/// A full package was written for `player` (the game's WritePackage returned true): the world and hero
/// sections go into that player's store, under the main keys and, when the game wrote
/// failquestsave.bin too, under the fail-quest keys. Called before the store is written beside the save.
void PackageWritten(int32_t player, bool fail_quest);
/// A hero package alone was written for `player`: that hero's section goes into that player's store.
void HeroPackageWritten(int32_t player);
/// Player one's save is about to be read (its store just read): the sections of the file the game reads.
void SaveLoading(bool fail_quest);
/// Player two's hero was loaded from a save (its store just read): its hero section is read, to be given when
/// the body is built (HeroTwoBuilt).
void CoopHeroLoaded();
/// SetupHenchman built hero two's body `entity` from player two's own save (hooks/coop_hero_seed.cpp): its hero
/// section, given to it.
void HeroTwoBuilt(PPCContext& ctx, uint8_t* base, uint32_t entity);
/// The front end's New Game: no save's sections are player one's any more.
void NewGame();

}  // namespace refii::saves
