// refii — THE OWNERSHIP MARKS of the multiplayer save (core/mpsave_marks.cpp acts on them): what a visiting
// hero owns in the host's world, kept as world values in player one's store (core/player_store_rule.h).
//
// The game holds no owner on a building (a building is owned only while it is on a hero's property list,
// the owned test sub_828D14E8 / disc sub_828B0B38) and no marriage test on a villager
// (Lua_PlayerFamily_CanMarry 0x827AE2C0 / disc 0x82823F20 tests only alive and not a child). So when the
// visiting hero is gone, their house reads as for sale and their spouse as single. The marks say who:
//   refii.claim.<building uid>    = "<hero id>:<price paid>"  set when the game buys it for a visiting
//                                   hero, cleared when the game sells it for them or buys it for hero one
//   refii.spouse.<villager uid>   = "<hero id>"               set when the game marries the villager to a
//                                   visiting hero, cleared at their divorce or widowing, or hero one's
//                                   marriage to that villager
//   refii.visitor.<hero id>.name  = the hero's name, refreshed each time they are in the game
//   refii.took.<hero id>.<uid>    = 1                         that hero has opened this silver-key chest or taken
//                                   this silver key in this world (design §3.3); a hero with no id yet (the
//                                   henchman) marks it in their own player's store, which a save of theirs never
//                                   holds (a world key: player two writes hero keys only)
// and on the visitor's own side (hero scope, decision D10, the host's world wins):
//   refii.owns.<host id>.<uid>    = 1 a building, 2 a spouse, 0 no longer
// A mark for hero one is never written (the game's file holds hero one's). An empty text is no mark.
//
// THE ABSENT OWNER IS AN OWNER (decision D7): nobody buys, sells or changes an absent visitor's building,
// and nobody marries their spouse. THE GAME'S FILE WINS (design §5.5): a building hero one's list holds is
// hero one's, whatever the claim says — the claim goes, and the visitor is owed the price they paid
// (decision D8; nothing is owed for a marriage).

#ifndef REFII_CORE_MPSAVE_MARKS_RULE_H
#define REFII_CORE_MPSAVE_MARKS_RULE_H

#include <cstdint>
#include <cstdio>
#include <string>
#include <string_view>

namespace refii::mpsave {

inline std::string ClaimKey(uint64_t uid) {
  char key[48];
  std::snprintf(key, sizeof(key), "refii.claim.%016llX", static_cast<unsigned long long>(uid));
  return key;
}

inline std::string SpouseKey(uint64_t uid) {
  char key[48];
  std::snprintf(key, sizeof(key), "refii.spouse.%016llX", static_cast<unsigned long long>(uid));
  return key;
}

inline std::string VisitorNameKey(uint64_t id) {
  char key[48];
  std::snprintf(key, sizeof(key), "refii.visitor.%012llX.name", static_cast<unsigned long long>(id));
  return key;
}

inline std::string OwnsKey(uint64_t host, uint64_t uid) {
  char key[64];
  std::snprintf(key, sizeof(key), "refii.owns.%012llX.%016llX", static_cast<unsigned long long>(host),
                static_cast<unsigned long long>(uid));
  return key;
}

inline std::string TookKey(uint64_t id, uint64_t uid) {
  char key[64];
  std::snprintf(key, sizeof(key), "refii.took.%012llX.%016llX", static_cast<unsigned long long>(id),
                static_cast<unsigned long long>(uid));
  return key;
}

/// The store a took mark of `player`'s hero (id `id`) goes in: player one's, the world's, for a hero with an id;
/// otherwise that player's own.
constexpr int32_t TookStore(int32_t player, uint64_t id) { return id != 0u ? 1 : player; }

/// A mark's text: the hero id (12 hex digits), with the price paid after ':' for a claim.
struct Mark {
  uint64_t id = 0;
  int32_t price = 0;
};

inline std::string MarkText(uint64_t id, int32_t price) {
  char text[40];
  if (price > 0) {
    std::snprintf(text, sizeof(text), "%012llX:%d", static_cast<unsigned long long>(id), price);
  } else {
    std::snprintf(text, sizeof(text), "%012llX", static_cast<unsigned long long>(id));
  }
  return text;
}

constexpr Mark ParseMark(std::string_view text) {
  Mark mark;
  size_t at = 0;
  for (; at < text.size() && text[at] != ':'; ++at) {
    const char c = text[at];
    const int digit = c >= '0' && c <= '9' ? c - '0' : c >= 'A' && c <= 'F' ? c - 'A' + 10 : c >= 'a' && c <= 'f' ? c - 'a' + 10 : -1;
    if (digit < 0 || at >= 12) {
      return {};
    }
    mark.id = (mark.id << 4) | static_cast<uint64_t>(digit);
  }
  if (at < text.size()) {
    int64_t price = 0;
    for (size_t i = at + 1; i < text.size(); ++i) {
      if (text[i] < '0' || text[i] > '9' || price > 100000000) {
        return {mark.id, 0};
      }
      price = price * 10 + (text[i] - '0');
    }
    mark.price = static_cast<int32_t>(price);
  }
  return mark;
}

/// What a property change does to the building's claim: kSet for a visiting hero (player two with an id)
/// who now owns it, kClear when the game sold it for them or bought it for hero one, kKeep otherwise.
enum class ClaimChange : uint8_t { kKeep, kSet, kClear };

constexpr ClaimChange ClaimOnProperty(int32_t player, uint64_t hero_id, bool owned) {
  if (player == 2 && hero_id != 0u) {
    return owned ? ClaimChange::kSet : ClaimChange::kClear;
  }
  return player == 1 && owned ? ClaimChange::kClear : ClaimChange::kKeep;
}

/// The hero who owns a building while not in the game: the claim's hero, unless that hero is here (player
/// one's id, or player two's while they brought a hero) — then the property list answers, as it always has.
constexpr uint64_t AbsentClaimant(uint64_t claim, uint64_t id_one, uint64_t id_two) {
  return claim != 0u && claim != id_one && claim != id_two ? claim : 0u;
}

/// Whether the hero with id `marrier` (0: none, the henchman or a stock hero) may marry a villager marked
/// as `mark`'s spouse: only that hero; an unmarked villager by anyone.
constexpr bool MarryAllowed(uint64_t mark, uint64_t marrier) { return mark == 0u || mark == marrier; }

}  // namespace refii::mpsave

#endif
