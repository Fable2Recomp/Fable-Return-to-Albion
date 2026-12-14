// refii — WHEN A PLAYER'S SAVED VALUES START EMPTY (core/player_state.h's store: refii_player.txt and the
// blobs beside a save; hooks/player_state_hooks.cpp acts on it).
//
// A player's saved values are the hero's of the save they came from and, for player one, that save's
// world's (conditions, opened chests, households, the hero's identity refii.hero.idh/.idl). Only a NEW
// GAME begins a hero no save holds: the front end's New Game commit (TU1 sub_82379628 / disc
// sub_8237A0C8). Its one caller is lhGui_FrontendRoot_HandleGuiEvent's gender pick, the two events
// that name "CreatureHeroChild" / "CreatureHeroFemaleChild" (`bl sub_82379628` 0x826E0E3C / disc
// `bl sub_8237A0C8` 0x826C9264). It sets the start to "Albion", "BWSSlums", "QC010_ChildhoodStart"
// with an empty g_PendingLoadSaveName, makes the new game's content and gives the save manager its
// name (sub_82445050 / sub_824E8648; `lhCharString_Assign` 0x82445358, reached only once the content
// is made), then creates the in-game state. There player one's saved values start empty, before the
// commit runs, and the new hero's identity is made once it is in the game (core/hero_partners.cpp
// refii_bridge_hero_id_ensure).
//
// Every other moment keeps them or replaces them from a save, never empties them: a save's load
// replaces player one's (SaveGame_LoadFromDevice), the co-op hero pick replaces player two's
// (lhSaveManager_LoadCoopHero), a save written (Save and Continue, the autosave) keeps them, the save
// manager naming player one's package with no load keeps them, a failed quest's reload keeps them, and
// a new hero entity drops only the session values (refii_bridge_player_new_hero).

#ifndef REFII_CORE_PLAYER_STORE_RULE_H
#define REFII_CORE_PLAYER_STORE_RULE_H

#include <cstddef>
#include <cstdint>
#include <string_view>

namespace refii::players {

/// The moments a player's store meets.
enum class StoreMoment : uint8_t {
  kNewGameCommitted,   // the front end's New Game commit
  kSaveLoaded,         // player one's save loaded
  kCoopHeroLoaded,     // player two's hero loaded from the save they picked
  kSaveWritten,        // a package written: Save and Continue, the autosave, the quit
  kSaveNamed,          // SaveMgr+0 given a name with no load of it
  kFailedQuestReload,  // a failed quest's reload
  kNewHeroEntity,      // a new hero entity for the player
};

/// Whether `moment` begins a hero no save holds for player `player` (1 or 2), so that player's saved
/// values start empty there: player one at the New Game commit, nothing else.
constexpr bool StoreStartsEmpty(StoreMoment moment, int32_t player) {
  return moment == StoreMoment::kNewGameCommitted && player == 1;
}

/// WHOSE A KEY IS. Every key of the store (a value or a blob) belongs to the hero, wherever they play; to
/// the world of the save it sits beside; or to the session, a statement never written. One prefix table
/// decides it; a key no prefix names is the hero's. The entity sections are kept by it (world sections
/// written with a full save, hero sections with that hero's package); the store's own load and write go
/// by it at the scopes stage.
enum class StoreScope : uint8_t { kHero, kWorld, kSession };

struct ScopePrefix {
  std::string_view prefix;
  StoreScope scope;
};

inline constexpr ScopePrefix kScopePrefixes[] = {
    // This save's world.
    {"refii.condition.", StoreScope::kWorld},
    {"refii.claim.", StoreScope::kWorld},
    {"refii.spouse.", StoreScope::kWorld},
    {"refii.took.", StoreScope::kWorld},
    {"refii.coowned.", StoreScope::kWorld},
    {"refii.owed.", StoreScope::kWorld},
    {"refii.hop.", StoreScope::kWorld},
    {"refii.visitor.", StoreScope::kWorld},
    {"refii.household.", StoreScope::kWorld},
    {"refii.lua.", StoreScope::kWorld},
    {"refii.mods.", StoreScope::kWorld},  // the entity sections (core/entity_save_sections.h)
    // Statements of the session.
    {"refii.properties.", StoreScope::kSession},
    {"refii.followers.", StoreScope::kSession},
    {"refii.estate.", StoreScope::kSession},
    {"refii.world.", StoreScope::kSession},
    {"refii.shop", StoreScope::kSession},
    {"refii.card", StoreScope::kSession},
};

constexpr StoreScope ScopeOf(std::string_view key) {
  for (const ScopePrefix& entry : kScopePrefixes) {
    if (key.starts_with(entry.prefix)) {
      return entry.scope;
    }
  }
  return StoreScope::kHero;
}

/// PLAYER TWO'S FOLLOWERS as the host states them to an online joiner (household_persist.cpp
/// PublishFollowers, mod_events.cpp refii_household_follower_two): a session blob in player one's store
/// keyed by the hero player two brought (`refii.followers.<hero id, 12 hex digits>`), so a list stated for
/// one hero is never read for another; the plain henchman (no hero id) is `refii.followers.henchman`.
inline constexpr size_t kFollowersKeyBytes = 32;
inline void FollowersKey(uint64_t hero_id, char (&out)[kFollowersKeyBytes]) {
  constexpr char kHex[] = "0123456789ABCDEF";
  constexpr std::string_view kPrefix = "refii.followers.";
  size_t at = 0;
  for (const char c : kPrefix) {
    out[at++] = c;
  }
  if (hero_id == 0u) {
    for (const char c : std::string_view("henchman")) {
      out[at++] = c;
    }
  } else {
    for (int shift = 44; shift >= 0; shift -= 4) {
      out[at++] = kHex[(hero_id >> shift) & 0xFu];
    }
  }
  out[at] = '\0';
}

}  // namespace refii::players

#endif  // REFII_CORE_PLAYER_STORE_RULE_H
