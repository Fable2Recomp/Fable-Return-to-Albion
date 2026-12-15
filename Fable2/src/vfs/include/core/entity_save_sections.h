// refii — OUR PER-ENTITY SECTIONS BESIDE A SAVE: the widened entity serializer pair's state
// (hooks/entity_save_sections.cpp). Pure: no guest memory here, so tools/tests/entity_save_sections_test.cpp
// runs it alone.
//
// The game writes every entity of a save, and every entity that leaves play, through ONE serializer
// (TU1 sub_8238C4C0 / disc sub_82391C90: r3 the entity, r4 the archive, r5 the mode, 1 a save's
// EntityManager, 2 an entity leaving play), and builds every entity it reads back through one
// deserializer (TU1 sub_8238C948 / disc sub_82392118: all components built when it returns). Both are
// wrapped. Inside that call a PART (a later stage: the mod take-out, the visit record) may take what is
// ours out of what the game is about to write and put it back after, and the bytes it keeps for that
// entity form the entity's SECTION. The game's own bytes are the game's: with no part registered the
// wrap only calls the game's function, unchanged.
//
// WHERE A SECTION BELONGS (its OWNER):
//   - the save's own hero, UniqueID {UIDGameID 1, UIDEditorID 0} (Engine_SaveHero.cs reads a save's hero the
//     same way): player one's HERO section, written beside this save;
//   - player two's hero (the live hero of player two, never {1,0} in the host's world): player two's HERO
//     section, written beside player two's own save (couch, and an online joiner's own hero two). On the
//     online host player two's store is the joiner's, so nothing is taken there: that hero is written whole
//     (TakesOut). The game never writes hero two through the serializer anyway: its creation sets +0x91 bit
//     0x40 (TU1 0x82315654 / disc 0x823519B4 `ori r10,r11,0x40`) and the save's and the level-left writers
//     skip that bit (TU1 0x823671E4 / 0x82367BD0, disc 0x82362884 / 0x82363270 `rlwinm …,0,25,25`);
//   - every other entity: this save's WORLD section, by UniqueID.
// The scopes are core/player_store_rule.h's: the hero blobs are hero scope, the world blobs world scope.
//
// KEPT PER GAME FILE: WritePackage's fifth argument makes WriteSave write the same stream into
// failquestsave.bin as well (TU1 0x824457E8 `mr r29,r7`; decompiled: `if (a5) v18 = &FailQuestSave` before
// `lhSaveManager_WriteSave(a1, MainSave, v18)`), and LoadFromDevice's third reads failquestsave.bin instead
// of mainsave.bin (TU1 0x82446B10, `if (a3)` → g_SaveName_FailQuestSave). So the sections are written
// under the main keys at every full save and under the fail-quest keys too when the game writes that
// file, and a load reads the keys of the file the game reads.

#ifndef REFII_CORE_ENTITY_SAVE_SECTIONS_H
#define REFII_CORE_ENTITY_SAVE_SECTIONS_H

#include <cstddef>
#include <cstdint>
#include <map>
#include <set>
#include <string_view>
#include <tuple>
#include <vector>

#include "core/player_store_rule.h"

namespace refii::saves {

using Bytes = std::vector<uint8_t>;
/// One entity's section: each part's bytes by the part's tag.
using Section = std::map<uint32_t, Bytes>;
/// A game file's world sections, by UniqueID key.
using Sections = std::map<uint64_t, Section>;

/// A part's tag from its four characters.
constexpr uint32_t Tag(const char (&text)[5]) {
  return (static_cast<uint32_t>(static_cast<uint8_t>(text[0])) << 24) |
         (static_cast<uint32_t>(static_cast<uint8_t>(text[1])) << 16) |
         (static_cast<uint32_t>(static_cast<uint8_t>(text[2])) << 8) | static_cast<uint32_t>(static_cast<uint8_t>(text[3]));
}

/// An entity's key: its UniqueID as the serializer's header writes it (entity+0x14 UIDGameID, +0x18
/// UIDEditorID; TU1 sub_8238C238 `sub_824B27B8(a1 + 20, …)`, sub_824B27B8 writes `a1` then `a1 + 4`).
constexpr uint64_t UniqueKey(uint32_t game, uint32_t editor) {
  return (static_cast<uint64_t>(game) << 32) | editor;
}

/// The save's own hero.
inline constexpr uint64_t kSaveHeroKey = UniqueKey(1u, 0u);

/// Where an entity's section goes.
enum class Sink : uint8_t {
  kThisSave,     // beside the save the game is writing (player one's store)
  kVisitorSave,  // beside player two's own save (player two's store, written at player two's hero package)
  kSendBuffer,   // player two is played on another machine (the online host): nothing is taken
};

struct Owner {
  Sink sink = Sink::kThisSave;
  int32_t player = 1;  // whose store
  bool hero = false;   // a hero section (hero scope) or a world one (world scope)
  uint64_t key = 0;    // the UniqueID key (world sections)
};

/// The owner of the entity with `key`; `hero_two` when it is player two's live hero, `two_here` when
/// player two is played on this machine.
constexpr Owner OwnerOf(uint64_t key, bool hero_two, bool two_here) {
  if (key == kSaveHeroKey) {
    return Owner{Sink::kThisSave, 1, true, key};
  }
  if (hero_two) {
    return Owner{two_here ? Sink::kVisitorSave : Sink::kSendBuffer, 2, true, key};
  }
  return Owner{Sink::kThisSave, 1, false, key};
}

/// Whether the parts take anything out of `owner`'s entity: not for a hero two played on another machine,
/// whose store is not here; that entity is written whole.
constexpr bool TakesOut(const Owner& owner) { return owner.sink != Sink::kSendBuffer; }

/// The store blobs (refii_blob_<key>.bin beside the save), by game file.
inline constexpr std::string_view kWorldMainKey = "refii.mods.main";
inline constexpr std::string_view kWorldFailQuestKey = "refii.mods.failquest";
inline constexpr std::string_view kHeroMainKey = "refii.hero.mods";
inline constexpr std::string_view kHeroFailQuestKey = "refii.hero.mods.failquest";

static_assert(refii::players::ScopeOf(kWorldMainKey) == refii::players::StoreScope::kWorld);
static_assert(refii::players::ScopeOf(kWorldFailQuestKey) == refii::players::StoreScope::kWorld);
static_assert(refii::players::ScopeOf(kHeroMainKey) == refii::players::StoreScope::kHero);
static_assert(refii::players::ScopeOf(kHeroFailQuestKey) == refii::players::StoreScope::kHero);

constexpr std::string_view WorldKey(bool fail_quest) { return fail_quest ? kWorldFailQuestKey : kWorldMainKey; }
constexpr std::string_view HeroKey(bool fail_quest) { return fail_quest ? kHeroFailQuestKey : kHeroMainKey; }

// ---------------------------------------------------------------- the blob format
// "RES1", u32 entries; per entry: u64 key, u32 parts; per part: u32 tag, u32 length, bytes. Little-endian.
// A hero blob is the same with one entry, key 0. A blob that does not read is left alone (never
// rewritten from a partial read): Decode returns false and the caller keeps the bytes it had.

inline constexpr uint32_t kMagic = Tag("RES1");

namespace detail {
inline void Put32(Bytes& out, uint32_t v) {
  for (int i = 0; i < 4; ++i) out.push_back(static_cast<uint8_t>(v >> (8 * i)));
}
inline void Put64(Bytes& out, uint64_t v) {
  Put32(out, static_cast<uint32_t>(v));
  Put32(out, static_cast<uint32_t>(v >> 32));
}
inline bool Get32(const uint8_t* data, size_t size, size_t& at, uint32_t& v) {
  if (at > size || size - at < 4) return false;
  v = 0;
  for (int i = 0; i < 4; ++i) v |= static_cast<uint32_t>(data[at + i]) << (8 * i);
  at += 4;
  return true;
}
}  // namespace detail

inline Bytes Encode(const Sections& sections) {
  Bytes out;
  detail::Put32(out, kMagic);
  detail::Put32(out, static_cast<uint32_t>(sections.size()));
  for (const auto& [key, section] : sections) {
    detail::Put64(out, key);
    detail::Put32(out, static_cast<uint32_t>(section.size()));
    for (const auto& [tag, bytes] : section) {
      detail::Put32(out, tag);
      detail::Put32(out, static_cast<uint32_t>(bytes.size()));
      out.insert(out.end(), bytes.begin(), bytes.end());
    }
  }
  return out;
}

inline bool Decode(const uint8_t* data, size_t size, Sections& out) {
  Sections read;
  size_t at = 0;
  uint32_t magic = 0, entries = 0;
  if (data == nullptr || !detail::Get32(data, size, at, magic) || magic != kMagic ||
      !detail::Get32(data, size, at, entries)) {
    return false;
  }
  for (uint32_t e = 0; e < entries; ++e) {
    uint32_t low = 0, high = 0, parts = 0;
    if (!detail::Get32(data, size, at, low) || !detail::Get32(data, size, at, high) ||
        !detail::Get32(data, size, at, parts)) {
      return false;
    }
    Section& section = read[(static_cast<uint64_t>(high) << 32) | low];
    for (uint32_t p = 0; p < parts; ++p) {
      uint32_t tag = 0, length = 0;
      if (!detail::Get32(data, size, at, tag) || !detail::Get32(data, size, at, length) || size - at < length) {
        return false;
      }
      section[tag].assign(data + at, data + at + length);
      at += length;
    }
  }
  if (at != size) {
    return false;
  }
  out = std::move(read);
  return true;
}

/// A hero section as a blob (one entry, key 0), and back.
inline Bytes EncodeHero(const Section& section) { return Encode(Sections{{0u, section}}); }
inline bool DecodeHero(const uint8_t* data, size_t size, Section& out) {
  Sections read;
  if (!Decode(data, size, read) || read.size() > 1u) {
    return false;
  }
  out = read.empty() ? Section{} : std::move(read.begin()->second);
  return true;
}

// ---------------------------------------------------------------- the rules

/// A capture of an entity's section: the parts registered now replace theirs (a part that took nothing
/// leaves none), and a part whose taker is not registered now (its mod is off, a later build's) is kept
/// as it was, to be written back.
inline void Capture(Section& held, const Section& taken, const std::set<uint32_t>& registered) {
  for (auto it = held.begin(); it != held.end();) {
    it = registered.contains(it->first) ? held.erase(it) : std::next(it);
  }
  for (const auto& [tag, bytes] : taken) {
    if (registered.contains(tag) && !bytes.empty()) {
      held[tag] = bytes;
    }
  }
}

/// Give-back runs once per build of an entity: the same entity at the same address, built once, given
/// its section once, however often the give-back is asked for. A new build (the deserializer ran for
/// it again) or a new load (the sections were read again: a new epoch) gives again.
class GivenMarks {
 public:
  /// True the first time for (entity, key) in this epoch; marks it.
  bool First(uint32_t entity, uint64_t key) { return marks_.emplace(entity, key, epoch_).second; }
  /// The deserializer built `entity` again.
  void Rebuilt(uint32_t entity) {
    std::erase_if(marks_, [entity](const auto& mark) { return std::get<0>(mark) == entity; });
  }
  /// The sections were read again (a load).
  void NewEpoch() {
    marks_.clear();
    ++epoch_;
  }

 private:
  std::set<std::tuple<uint32_t, uint64_t, uint32_t>> marks_;
  uint32_t epoch_ = 1;
};

/// The serializer wrap's order, pure: with no part registered it is the game's call alone. Otherwise
/// each part takes what is ours out of what the game is about to write (appending its bytes), the
/// game's call runs, and each part puts back what it took, in reverse order. Returns what the parts
/// took.
template <class Take, class Call, class After>
Section WrapWrite(size_t part_count, Take&& take, Call&& call, After&& after) {
  Section taken;
  if (part_count == 0u) {
    call();
    return taken;
  }
  for (size_t i = 0; i < part_count; ++i) {
    take(i, taken);
  }
  call();
  for (size_t i = part_count; i-- > 0;) {
    after(i);
  }
  return taken;
}

}  // namespace refii::saves

#endif  // REFII_CORE_ENTITY_SAVE_SECTIONS_H
