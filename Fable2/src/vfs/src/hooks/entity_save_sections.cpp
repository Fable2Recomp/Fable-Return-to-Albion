// refii — THE WIDENED ENTITY SERIALIZER PAIR: our per-entity sections beside a save, written inside the
// game's own save call and read inside its own load (core/entity_save_sections.h holds the rules and the
// format; hooks/entity_save_wrap.h the entries).
//
// The game's calls, read in the binary (TU1 / disc):
//
//   THE SERIALIZER sub_8238C4C0 / sub_82391C90 (r3 the entity, r4 the archive, r5 the mode):
//     8238C4CC mr r29,r3 / 8238C4D0 mr r31,r4 / 8238C4D4 mr r20,r5 / 8238C4D8 bl sub_8238C238 (the header:
//     Name, UniqueID from entity+0x14, RecordID from +0x1C), then each component's slot 9 with the write
//     flag (8238C8E8 li r6,1 / 8238C8F8 lwz r11,0x24(r7) / 8238C900 bctrl); disc 82391C9C..82391CA8 and
//     823920B8..823920D0, the same. Three callers each: the save's EntityManager, mode 1 (82367228 /
//     823628C8), a level left, mode 2 (82367E40 / 823634E0), limbo, mode 2 (823695F4 / 82364B54). A mode-2
//     entity's bytes are kept by the game and copied into the next save as they are (sub_823690B0), so
//     its section is the one kept when it was written.
//   THE DESERIALIZER sub_8238C948 / sub_82392118 (r3 the entity, r4 the archive): 8238C960 bl sub_8238C238
//     (the header, UniqueID read into entity+0x14), 8238C970 bl lhEntityManager_Add, then the builder
//     sub_8238DCC8(entity, …) builds every component; all are built when it returns. Callers: a save's
//     load (82367320 / 823629C0), a level re-entered (82368384 / 82363A24), out of limbo (82369804 /
//     82364D64).
//   THE BUILDER'S PER-COMPONENT READ, sub_8238DCC8 / sub_82393498: r19 the entity (8238DCE0 mr r19,r3, the
//     only write of r19), r22 the archive (8238DCEC mr r22,r5), r28 the component (8238E828 lwz r28,4(r27)),
//     the component's element opened on r22 (8238E894 bctrl, archive vf1), then 8238E8E8 lwz r11,0(r28) /
//     8238E8EC li r6,0 / 8238E8F0 mr r5,r14 / 8238E8F4 mr r4,r22 / 8238E8F8 mr r3,r28 / 8238E8FC lwz r10,0x24(r11)
//     / 8238E904 bctrl, slot 9 reading from r4, and 8238E908..8238E914 the element closed on r22 (vf3); disc
//     823934B0, 823934BC, 82393FF8, 823940B8 .. 823940E4, the same. The midasm hook RefiiEntityComponentRead runs
//     before 8238E8F8 / 823940C8, where r4 is the read's archive alone.
//
// THE PARTS: the mod take-out and the carried weapons (hooks/entity_save_takeout.cpp), registered with the
// state, in that order (GiveBack runs them in it). They take nothing while no mod record is stated
// (core/entity_save_takeout_rule.h): then the serializer hook calls the game's serializer with the context it
// was given, the deserializer hook gives nothing, and the component-read hook calls no observer. The sections
// read from a save are kept as they are and written back (core/entity_save_sections.h Capture).

#include <atomic>
#include <cstdint>
#include <functional>
#include <mutex>
#include <optional>
#include <set>
#include <string>
#include <vector>

#include <rex/logging.h>

#include "core/entity_save_sections.h"
#include "core/payload_bridge_fable2.h"
#include "core/refii_mod.h"
#include "hooks/entity_save_takeout.h"
#include "hooks/entity_save_wrap.h"
#include "hooks/ppc_externs.h"
#include "vfs_hooks_private.h"

PPC_EXTERN_FUNC(__imp__rex_lhEntity_Serialize);
PPC_EXTERN_FUNC(__imp__rex_lhEntity_Deserialize);

extern "C" uint32_t refii_mod_player_hero(uint8_t* base, int32_t player);
extern "C" uint8_t* RefiiGuestBase(void);

namespace refii::saves {
namespace {

struct State {
  State() {
    // In this order: the carried part's give-back reads what the take-out's gave.
    for (const Part& part : {TakeOutPart(), CarriedPart()}) {
      parts.push_back(part);
      tags.insert(part.tag);
    }
  }
  std::mutex mutex;
  std::vector<Part> parts;
  std::set<uint32_t> tags;
  /// This save's world sections, by UniqueID: read at a load, kept as entities are written, written
  /// with the next full package.
  Sections world;
  /// The heroes' sections (player one, player two); nullopt while none was read or kept.
  std::optional<Section> hero[2];
  /// A blob that did not read is left as it is in the store, never rewritten from a partial read.
  bool world_unread = false;
  bool hero_unread[2] = {false, false};
  GivenMarks given;
  std::atomic<ComponentRead> component_read{nullptr};
  /// Since the last full package: serializer calls that wrote, and how many of them kept a section.
  uint32_t written = 0;
  uint32_t diverted = 0;
};

State& S() {
  static State state;
  return state;
}

bool Plausible(uint32_t at) { return at >= 0x10000u && at < 0xC0000000u; }

Bytes BlobOf(int32_t player, std::string_view key) {
  const std::string name(key);
  const int32_t size = refii_bridge_player_blob_get(player, name.c_str(), nullptr, 0u);
  if (size <= 0) {
    return {};
  }
  Bytes bytes(static_cast<size_t>(size));
  if (refii_bridge_player_blob_get(player, name.c_str(), bytes.data(), static_cast<uint32_t>(size)) != size) {
    return {};
  }
  return bytes;
}

void SetBlob(int32_t player, std::string_view key, const Bytes* bytes) {
  const std::string name(key);
  if (bytes == nullptr || bytes->empty()) {
    refii_bridge_player_blob_set(player, name.c_str(), nullptr, 0u);
    return;
  }
  refii_bridge_player_blob_set(player, name.c_str(), bytes->data(), static_cast<uint32_t>(bytes->size()));
}

/// A hero's section into `player`'s store under `key`: none kept leaves the store's blob as it is.
void PutHero(State& s, int32_t player, std::string_view key) {
  const int index = player - 1;
  if (s.hero_unread[index] || !s.hero[index]) {
    return;
  }
  const Bytes bytes = s.hero[index]->empty() ? Bytes{} : EncodeHero(*s.hero[index]);
  SetBlob(player, key, &bytes);
}

/// What the parts took for `owner`'s entity (an owner they take out of: TakesOut), kept where it belongs.
/// Called with the lock held.
void Keep(State& s, const Owner& owner, const Section& taken) {
  Section* held = nullptr;
  if (owner.hero) {
    std::optional<Section>& hero = s.hero[owner.player - 1];
    if (!hero) {
      hero.emplace();
    }
    held = &*hero;
  } else {
    held = &s.world[owner.key];
  }
  Capture(*held, taken, s.tags);
  if (!owner.hero && held->empty()) {
    s.world.erase(owner.key);
  }
}

/// The parts' take around `call`, for `entity`: what they took.
Section TakeAround(PPCContext& ctx, uint8_t* base, uint32_t entity, const std::vector<Part>& parts,
                   const std::function<void()>& call) {
  return WrapWrite(
      parts.size(),
      [&](size_t i, Section& out) {
        if (parts[i].take != nullptr) {
          PPCContext work = ctx;
          Bytes bytes = parts[i].take(work, base, entity);
          if (!bytes.empty()) {
            out[parts[i].tag] = std::move(bytes);
          }
        }
      },
      call,
      [&](size_t i) {
        if (parts[i].after != nullptr) {
          PPCContext work = ctx;
          parts[i].after(work, base, entity);
        }
      });
}

}  // namespace

void AddPart(const Part& part) {
  State& s = S();
  std::lock_guard lock(s.mutex);
  if (part.tag != 0u && s.tags.insert(part.tag).second) {
    s.parts.push_back(part);
  }
}

Owner OwnerOfEntity(uint8_t* base, uint32_t entity) {
  const uint64_t key = UniqueKey(refii::mods::LoadU32(base, entity + 0x14u), refii::mods::LoadU32(base, entity + 0x18u));
  const uint32_t two = refii_mod_player_hero(base, 2);
  return OwnerOf(key, two != 0u && two == entity, (refii_bridge_player_owned() & 2u) != 0u);
}

bool GiveBack(PPCContext& ctx, uint8_t* base, uint32_t entity) {
  State& s = S();
  std::vector<Part> parts;
  Section section;
  {
    std::lock_guard lock(s.mutex);
    if (s.parts.empty() || !Plausible(entity)) {
      return false;
    }
    const Owner owner = OwnerOfEntity(base, entity);
    const Section* held = nullptr;
    if (owner.hero) {
      held = s.hero[owner.player - 1] ? &*s.hero[owner.player - 1] : nullptr;
    } else if (const auto found = s.world.find(owner.key); found != s.world.end()) {
      held = &found->second;
    }
    if (held == nullptr || held->empty() || !s.given.First(entity, owner.key)) {
      return false;
    }
    parts = s.parts;
    section = *held;
  }
  bool given = false;
  for (const Part& part : parts) {
    const auto found = section.find(part.tag);
    if (part.give != nullptr && found != section.end()) {
      PPCContext work = ctx;
      part.give(work, base, entity, found->second);
      given = true;
    }
  }
  return given;
}

void SetComponentRead(ComponentRead observer) { S().component_read.store(observer, std::memory_order_release); }

void WriteHeroTwo(PPCContext& ctx, uint8_t* base, uint32_t entity, const std::function<void()>& write) {
  State& s = S();
  std::vector<Part> parts;
  {
    std::lock_guard lock(s.mutex);
    parts = s.parts;
  }
  const Owner owner = OwnerOfEntity(base, entity);
  if (parts.empty() || !Plausible(entity) || !owner.hero || owner.player != 2 || !TakesOut(owner)) {
    write();
    return;
  }
  const Section taken = TakeAround(ctx, base, entity, parts, write);
  std::lock_guard lock(s.mutex);
  Keep(s, owner, taken);
}

void PackageWritten(int32_t player, bool fail_quest) {
  if (player != 1 && player != 2) {
    return;
  }
  State& s = S();
  std::lock_guard lock(s.mutex);
  if (player == 1) {
    if (!s.world_unread) {
      const Bytes bytes = s.world.empty() ? Bytes{} : Encode(s.world);
      SetBlob(1, WorldKey(false), &bytes);
      if (fail_quest) {
        SetBlob(1, WorldKey(true), &bytes);
      }
    }
    PutHero(s, 1, HeroKey(false));
    if (fail_quest) {
      PutHero(s, 1, HeroKey(true));
    }
  } else {
    PutHero(s, 2, HeroKey(false));
  }
  REXLOG_INFO("Refii save sections: player {}'s package{} written; the game's serializer wrote {} entities since the "
              "last one, {} kept a section of ours ({} part(s) registered); {} world section(s) beside the save",
              player, fail_quest ? " and failquestsave.bin" : "", s.written, s.diverted, s.parts.size(), s.world.size());
  s.written = 0;
  s.diverted = 0;
}

void HeroPackageWritten(int32_t player) {
  if (player != 1 && player != 2) {
    return;
  }
  State& s = S();
  std::lock_guard lock(s.mutex);
  PutHero(s, player, HeroKey(false));
}

// Every kept record goes, hero two's too: no hero two outlives this load (the entity manager is replaced before
// the load reads, see HeroTwoBuilt), and hero[1], which holds hero two's kept records (the take writes them
// back with the live ones), is given again to the next body built from player two's save.
void SaveLoading(bool fail_quest) {
  ForgetKept();
  State& s = S();
  std::lock_guard lock(s.mutex);
  s.world.clear();
  s.world_unread = false;
  const Bytes world = BlobOf(1, WorldKey(fail_quest));
  if (!world.empty() && !Decode(world.data(), world.size(), s.world)) {
    s.world.clear();
    s.world_unread = true;
    REXLOG_WARN("Refii save sections: '{}' beside the save does not read; it is left as it is", WorldKey(fail_quest));
  }
  s.hero[0].reset();
  s.hero_unread[0] = false;
  const Bytes hero = BlobOf(1, HeroKey(fail_quest));
  if (!hero.empty()) {
    Section section;
    if (DecodeHero(hero.data(), hero.size(), section)) {
      s.hero[0] = std::move(section);
    } else {
      s.hero_unread[0] = true;
      REXLOG_WARN("Refii save sections: '{}' beside the save does not read; it is left as it is", HeroKey(fail_quest));
    }
  }
  s.given.NewEpoch();
}

void CoopHeroLoaded() {
  ForgetHeroTwo();
  State& s = S();
  std::lock_guard lock(s.mutex);
  s.hero[1].reset();
  s.hero_unread[1] = false;
  const Bytes hero = BlobOf(2, HeroKey(false));
  if (!hero.empty()) {
    Section section;
    if (DecodeHero(hero.data(), hero.size(), section)) {
      s.hero[1] = std::move(section);
    } else {
      s.hero_unread[1] = true;
      REXLOG_WARN("Refii save sections: player two's '{}' does not read; it is left as it is", HeroKey(false));
    }
  }
}

// The pick (LoadCoopHero, from the co-op screen's commit TU1 0x8243AF50 / disc 0x8247C208) runs before the body
// exists; SetupHenchman makes it after (the screen's Update TU1 0x824365DC / disc 0x824777FC), and its creation
// adds {2,0} to the manager before the builder runs (TU1 0x8238B8DC `bl lhEntityManager_Add` then 0x8238B8FC
// `bl sub_8238DCC8`; disc 0x823910AC / 0x823910CC). So hero two's section is given here, at the build. A
// player-one load replaces the entity manager before it reads (Game_InitDatabases TU1 0x82311238 /
// disc 0x8233B7D0 `stw r31,0x58(r27)` then lhGameInit_CreateGameSystems), so the next body is a new build too.
void HeroTwoBuilt(PPCContext& ctx, uint8_t* base, uint32_t entity) {
  State& s = S();
  {
    std::lock_guard lock(s.mutex);
    if (s.parts.empty() || !Plausible(entity)) {
      return;
    }
    s.given.Rebuilt(entity);
  }
  GiveBack(ctx, base, entity);
  HeroTwoCarried(ctx, base, entity);
}

void NewGame() {
  ForgetKept();
  State& s = S();
  std::lock_guard lock(s.mutex);
  s.world.clear();
  s.world_unread = false;
  s.hero[0].reset();
  s.hero_unread[0] = false;
  s.given.NewEpoch();
}

}  // namespace refii::saves

// The serializer: r3 the entity, r4 the archive, r5 the mode. TU1 0x8238C4C0 / disc 0x82391C90.
REX_EXTERN(rex_lhEntity_Serialize) {
  REX_FUNC_PROLOGUE();
  using namespace refii::saves;
  const uint32_t entity = ctx.r3.u32;
  const uint32_t mode = ctx.r5.u32;
  State& s = S();
  std::vector<Part> parts;
  {
    std::lock_guard lock(s.mutex);
    parts = s.parts;
  }
  if (parts.empty() || (mode != 1u && mode != 2u) || !Plausible(entity)) {
    if (mode == 1u || mode == 2u) {
      std::lock_guard lock(s.mutex);
      ++s.written;
    }
    __imp__rex_lhEntity_Serialize(ctx, base);
    return;
  }
  const Owner owner = OwnerOfEntity(base, entity);
  if (!TakesOut(owner)) {
    {
      std::lock_guard lock(s.mutex);
      ++s.written;
    }
    __imp__rex_lhEntity_Serialize(ctx, base);
    return;
  }
  const Section taken = TakeAround(ctx, base, entity, parts, [&] { __imp__rex_lhEntity_Serialize(ctx, base); });
  std::lock_guard lock(s.mutex);
  ++s.written;
  if (!taken.empty()) {
    ++s.diverted;
  }
  Keep(s, owner, taken);
}

// The deserializer: r3 the entity, every component built when it returns. TU1 0x8238C948 / disc 0x82392118.
REX_EXTERN(rex_lhEntity_Deserialize) {
  REX_FUNC_PROLOGUE();
  using namespace refii::saves;
  const uint32_t entity = ctx.r3.u32;
  __imp__rex_lhEntity_Deserialize(ctx, base);
  State& s = S();
  {
    std::lock_guard lock(s.mutex);
    if (s.parts.empty() || !Plausible(entity)) {
      return;
    }
    s.given.Rebuilt(entity);
  }
  PPCContext work = ctx;
  GiveBack(work, base, entity);
}

// The builder at a component's slot-9 read: r19 the entity, r28 the component, r4 the archive that read
// takes. TU1 0x8238E8F8 / disc 0x823940C8.
void RefiiEntityComponentRead(PPCRegister& r19, PPCRegister& r28, PPCRegister& r4) {
  const refii::saves::ComponentRead observer = refii::saves::S().component_read.load(std::memory_order_acquire);
  if (observer == nullptr) {
    return;
  }
  if (uint8_t* base = RefiiGuestBase()) {
    const uint32_t archive = observer(base, r19.u32, r28.u32, r4.u32);
    if (archive != 0u && archive != r4.u32) {
      r4.u64 = archive;
    }
  }
}
