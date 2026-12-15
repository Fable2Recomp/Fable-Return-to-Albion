// refii — A VISITING HERO'S DOG GOES HOME WITH THEM (the record and its rules: core/mpsave_dog_rule.h).
//
// TAKEN at each of player two's hero-package writes on the couch (lhSaveManager_WriteHeroPackage, player 2): the
// partner dog (RefiiCoopPlayerDog(2), component 97) — its two levels at +0xB8 / +0xBC, the record ids of its
// unlocked tricks, the first word of each 8-byte pair at +0x2E4..+0x2E8, and its breed (entity+0x1C) when it is
// not the one the dog was made as at the join (a breed changed in this world: Murgo's Mirror or a breed potion,
// both OnCarriedActionUseBase:ApplyDogChange) — merged into player two's `refii.dog.visit`, which the store then
// writes beside player two's own save with the hero package.
//
// GIVEN after the visitor's next load of that save (player one's store holds the record): once player one's dog
// is in the game (RefiiCoopPlayerDog(1), the players object's +196 holder), each level the record holds above
// the dog's through the game's own raise (Dog.RaiseSniffingLevelTo TU1 0x828152A0 / disc 0x8278B278,
// Dog.RaiseCombatLevelTo 0x82815410 / 0x8278B3E8: r3 the component, r4 the level), and each trick the dog does
// not know through Dog.UnlockTrickIfNecessary (0x828114D0 / 0x82787498: r3 the component, r4 the {record id,
// GDB entry} pair the record handle `sub_821DA348(pair, id)` / disc `sub_821D9ED8` makes) as a RESTORED trick
// (coop_dog_hooks.cpp RefiiCoopDogTrickRestored: appended, no lesson, no second achievement — the hero earned
// those when the dog learned it). A raise plays the game's own learning effect and message once.
// A breed the record holds, other than the dog's, comes first, through the game's own breed change
// (OnCarriedActionUseBase:ApplyDogChange, as Murgo's Mirror calls it): the dog is replaced by one of that breed
// that keeps its collar, sniffing level, needs and tricks. It is a restore — the copied tricks and sniffing level
// play no lesson — and the change's own combat level 5 (`Dog.RaiseCombatLevelTo(new_dog, 5)`) is held off, as
// the Mirror holds it, and the dog's own combat level is put back; the levels and tricks are then given to the
// new dog.
//
// DROPPED at the first full save of that save after it was given: the game's file then holds the dog as given.
// A load quit without saving keeps it, and the next load gives what the dog still lacks.
//
// Couch only: online, player two's hero and dog are the host's (the visit record's online beat, design §4.6,
// is not built), so nothing is taken there. The plain henchman's dog is nobody's.

#include <cstdint>
#include <cstdio>
#include <mutex>
#include <optional>
#include <string>
#include <vector>

#include <rex/logging.h>
#include <rex/ppc/context.h>

#include "core/coop_partner_dog_rule.h"
#include "core/guest_build.h"
#include "core/mpsave_dog_rule.h"
#include "core/payload_bridge_fable2.h"
#include "core/refii_mod.h"
#include "hooks/mpsave_dog.h"

extern "C" uint32_t RefiiCoopPlayerDog(uint8_t* base, int player);
extern "C" int RefiiCoopGetOwnHero(void);
extern "C" void RefiiCoopDogTrickRestoring(int on);
extern "C" uint32_t RefiiCoopPartnerDogMadeAs(void);
extern "C" uint32_t RefiiGdbRecordId(PPCContext* ctx, uint8_t* base, const char* name);
extern "C" REX_FUNC(rex_CECDog_RaiseSniffingLevel);
extern "C" REX_FUNC(rex_CECDog_RaiseCombatLevel);
extern "C" REX_FUNC(rex_CECDog_UnlockTrick);

namespace refii::mpsave {
namespace {

constexpr uint32_t kDogComponent = 97u;
constexpr uint32_t kSniffing = 0xB8u;
constexpr uint32_t kCombat = 0xBCu;
constexpr uint32_t kTricksBegin = 0x2E4u;
constexpr uint32_t kTricksEnd = 0x2E8u;
constexpr uint32_t kRecordHandle = 0x821DA348u;

struct State {
  std::mutex mutex;
  std::optional<DogRecord> waiting;  // player one's record, not given yet
  bool given = false;                // given since the load; dropped at the next full save
  bool breed_asked = false;          // the breed change was run since the load
};

State& S() {
  static State state;
  return state;
}

bool Plausible(uint32_t at) { return at >= 0x10000u && at < 0xC0000000u; }

std::optional<DogRecord> StoredRecord(int32_t player) {
  const std::string key(kDogVisitKey);
  const int32_t size = refii_bridge_player_blob_get(player, key.c_str(), nullptr, 0u);
  if (size <= 0) {
    return std::nullopt;
  }
  std::vector<uint8_t> bytes(static_cast<size_t>(size));
  DogRecord record;
  if (refii_bridge_player_blob_get(player, key.c_str(), bytes.data(), static_cast<uint32_t>(size)) != size ||
      !DecodeDog(bytes.data(), bytes.size(), record)) {
    return std::nullopt;
  }
  return record;
}

/// The dog component of `player`'s dog, 0 when that player has no dog in the game.
uint32_t DogComponent(uint8_t* base, int player) {
  const uint32_t dog = RefiiCoopPlayerDog(base, player);
  return dog != 0u && refii_mod_entity_alive(base, dog) != 0 ? refii_mod_component(base, dog, kDogComponent) : 0u;
}

std::vector<uint32_t> KnownTricks(uint8_t* base, uint32_t component) {
  std::vector<uint32_t> known;
  const uint32_t begin = refii::mods::LoadU32(base, component + kTricksBegin);
  const uint32_t end = refii::mods::LoadU32(base, component + kTricksEnd);
  if (!Plausible(begin) || end < begin || end - begin > 8u * 256u) {
    return known;
  }
  for (uint32_t at = begin; at + 8u <= end; at += 8u) {
    known.push_back(refii::mods::LoadU32(base, at));
  }
  return known;
}

DogRecord DogNow(uint8_t* base, uint32_t component) {
  DogRecord now;
  now.sniffing = static_cast<int32_t>(refii::mods::LoadU32(base, component + kSniffing));
  now.combat = static_cast<int32_t>(refii::mods::LoadU32(base, component + kCombat));
  now.tricks = KnownTricks(base, component);
  return now;
}

std::string Hex(uint32_t value) {
  char text[12];
  std::snprintf(text, sizeof(text), "0x%08X", value);
  return text;
}

std::string Words(const DogRecord& record) {
  return "levels " + std::to_string(record.sniffing) + "/" + std::to_string(record.combat) + ", " +
         std::to_string(record.tricks.size()) + " trick(s)" +
         (record.breed != 0u ? ", breed " + Hex(record.breed) : std::string());
}

/// The hero dog record named for `breed`, or null when it is none of the game's hero dogs.
const char* BreedName(PPCContext& ctx, uint8_t* base, uint32_t breed) {
  for (const char* name : refii::coop::kHeroDogBreeds) {
    if (RefiiGdbRecordId(&ctx, base, name) == breed) {
      return name;
    }
  }
  return nullptr;
}

/// Player one's dog made the hero dog `name` through the game's breed change, its combat level kept.
bool ChangeBreed(PPCContext& ctx, uint8_t* base, const char* name) {
  const std::string chunk =
      std::string("local handle = Refii.player_dog(1)\n"
                  "local dog = type(handle) == \"number\" and handle ~= 0 and Refii.entity(handle) or nil\n"
                  "if dog == nil or not dog:IsAlive() then return end\n"
                  "local record = GDB.GetRecord(\"") +
      name +
      "\")\n"
      "if record == nil or record:IsNull() or OnCarriedActionUseBase == nil\n"
      "  or OnCarriedActionUseBase.ApplyDogChange == nil then return end\n"
      "local combat = Refii._dog_combat(handle)\n"
      "local raise = Dog.RaiseCombatLevelTo\n"
      "Dog.RaiseCombatLevelTo = function() end\n"
      "local ok, failure = pcall(OnCarriedActionUseBase.ApplyDogChange, OnCarriedActionUseBase, dog, record)\n"
      "Dog.RaiseCombatLevelTo = raise\n"
      "if not ok then error(failure, 0) end\n"
      "local now = Refii.player_dog(1)\n"
      "if combat ~= nil and type(now) == \"number\" and now ~= 0 then raise(Refii.entity(now), combat) end\n";
  RefiiCoopDogTrickRestoring(1);
  PPCContext frame = refii::mods::Frame(ctx);
  const bool ran = refii_mod_run_game_lua(&frame, base, chunk.c_str()) != 0;
  RefiiCoopDogTrickRestoring(0);
  return ran;
}

/// `record` given to the dog component `component`: what the dog lacks of it.
void Give(PPCContext& ctx, uint8_t* base, uint32_t component, const DogRecord& record) {
  const DogGift gift = GiftFor(record, static_cast<int32_t>(refii::mods::LoadU32(base, component + kSniffing)),
                               static_cast<int32_t>(refii::mods::LoadU32(base, component + kCombat)),
                               KnownTricks(base, component));
  if (gift.sniffing > 0) {
    PPCContext raise = refii::mods::Frame(ctx);
    raise.r3.u64 = component;
    raise.r4.u64 = static_cast<uint32_t>(gift.sniffing);
    rex_CECDog_RaiseSniffingLevel(raise, base);
  }
  if (gift.combat > 0) {
    PPCContext raise = refii::mods::Frame(ctx);
    raise.r3.u64 = component;
    raise.r4.u64 = static_cast<uint32_t>(gift.combat);
    rex_CECDog_RaiseCombatLevel(raise, base);
  }
  uint32_t taught = 0u;
  RefiiCoopDogTrickRestoring(1);
  for (const uint32_t id : gift.tricks) {
    PPCContext frame = refii::mods::Frame(ctx, 0x200u);
    const uint32_t pair = (frame.r1.u32 + 0x80u) & ~0xFu;
    refii::mods::StoreU32(base, pair, 0u);
    refii::mods::StoreU32(base, pair + 4u, 0u);
    PPCContext make = frame;
    make.r3.u64 = pair;
    make.r4.u64 = id;
    if (!refii::mods::CallGuest(make, base, refii::guest::Address(kRecordHandle)) ||
        refii::mods::LoadU32(base, pair + 4u) == 0u) {
      continue;  // no such record in this game's database
    }
    PPCContext teach = frame;
    teach.r3.u64 = component;
    teach.r4.u64 = pair;
    rex_CECDog_UnlockTrick(teach, base);
    ++taught;
  }
  RefiiCoopDogTrickRestoring(0);
  REXLOG_INFO("Refii saves: the dog's record from a visit given to player one's dog ({}): level {} sniffing, {} "
              "combat raised, {} of {} trick(s) restored",
              Words(record), gift.sniffing, gift.combat, taught, gift.tricks.size());
}

void Tick(PPCContext* ctx, uint8_t* base, float) {
  if (ctx == nullptr || base == nullptr) {
    return;
  }
  State& s = S();
  DogRecord record;
  {
    std::lock_guard lock(s.mutex);
    if (!s.waiting) {
      return;
    }
    record = *s.waiting;
  }
  uint32_t component = DogComponent(base, 1);
  if (component == 0u) {
    return;
  }
  bool ask_breed = false;
  {
    std::lock_guard lock(s.mutex);
    ask_breed = !s.breed_asked;
    s.breed_asked = true;
  }
  const uint32_t breed = ask_breed ? BreedFor(record, refii_mod_entity_definition(base, RefiiCoopPlayerDog(base, 1))) : 0u;
  if (breed != 0u) {
    const char* name = BreedName(*ctx, base, breed);
    const bool ran = name != nullptr && ChangeBreed(*ctx, base, name);
    const uint32_t now = refii_mod_entity_definition(base, RefiiCoopPlayerDog(base, 1));
    REXLOG_INFO("Refii saves: player one's dog changed to the breed from a visit ({}, {}): {}", Hex(breed),
                name != nullptr ? name : "none of the hero dogs",
                now == breed ? "done" : (ran ? "the dog did not change" : "the change failed"));
    component = DogComponent(base, 1);
    if (component == 0u) {
      return;  // the new dog is not bound yet: the levels and tricks go to it next tick
    }
  }
  Give(*ctx, base, component, record);
  std::lock_guard lock(s.mutex);
  s.waiting.reset();
  s.given = true;
}

REFII_MOD_ON_TICK(Tick);

}  // namespace

void DogHeroPackageWritten(uint8_t* base) {
  if (RefiiCoopGetOwnHero() == 0) {
    return;
  }
  const uint32_t component = DogComponent(base, 2);
  if (component == 0u) {
    return;
  }
  DogRecord now = DogNow(base, component);
  now.breed = BreedTaken(refii_mod_entity_definition(base, RefiiCoopPlayerDog(base, 2)), RefiiCoopPartnerDogMadeAs());
  const DogRecord merged = MergeDog(StoredRecord(2).value_or(DogRecord{}), now);
  if (merged.Empty()) {
    return;
  }
  const std::vector<uint8_t> bytes = EncodeDog(merged);
  const std::string key(kDogVisitKey);
  refii_bridge_player_blob_set(2, key.c_str(), bytes.data(), static_cast<uint32_t>(bytes.size()));
  REXLOG_INFO("Refii saves: player two's dog taken into their visit record ({}; the dog now {})", Words(merged),
              Words(now));
}

void DogSaveLoaded() {
  State& s = S();
  std::optional<DogRecord> record = StoredRecord(1);
  std::lock_guard lock(s.mutex);
  s.waiting = std::move(record);
  s.given = false;
  s.breed_asked = false;
  if (s.waiting) {
    REXLOG_INFO("Refii saves: the save holds its hero's dog from a visit ({}); given once player one's dog is here",
                Words(*s.waiting));
  }
}

void DogPackageWritten() {
  State& s = S();
  std::lock_guard lock(s.mutex);
  if (!s.given) {
    return;
  }
  const std::string key(kDogVisitKey);
  refii_bridge_player_blob_set(1, key.c_str(), nullptr, 0u);
  s.given = false;
  REXLOG_INFO("Refii saves: the dog's record from a visit dropped; the game's save now holds the dog as given");
}

void DogNewGame() {
  State& s = S();
  std::lock_guard lock(s.mutex);
  s.waiting.reset();
  s.given = false;
  s.breed_asked = false;
}

}  // namespace refii::mpsave
