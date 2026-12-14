// When a player's saved values start empty, and whose a key is (Fable2/src/vfs/include/core/player_store_rule.h): player one's
// at the front end's New Game commit, and at no other moment, for either player.
// Build: c++ -std=c++20 -I Fable2/src/vfs/include tools/tests/player_store_rule_test.cpp && ./a.out

#include <cassert>
#include <cstdio>
#include <cstring>
#include <initializer_list>

#include "core/player_store_rule.h"

using refii::players::StoreMoment;
using refii::players::StoreStartsEmpty;

int main() {
  // A new game begins a hero no save holds: player one's values start empty.
  static_assert(StoreStartsEmpty(StoreMoment::kNewGameCommitted, 1));
  // Player two's hero is the save they picked, a New Game is player one's.
  static_assert(!StoreStartsEmpty(StoreMoment::kNewGameCommitted, 2));

  // Loads, the co-op pick, saving, naming, a failed quest's reload and a new hero entity keep both
  // players' saved values (or replace them from a save, which is not emptying them).
  for (const StoreMoment moment : {StoreMoment::kSaveLoaded, StoreMoment::kCoopHeroLoaded, StoreMoment::kSaveWritten,
                                   StoreMoment::kSaveNamed, StoreMoment::kFailedQuestReload,
                                   StoreMoment::kNewHeroEntity}) {
    for (int player = 1; player <= 2; ++player) {
      assert(!StoreStartsEmpty(moment, player));
    }
  }
  // Not a player.
  assert(!StoreStartsEmpty(StoreMoment::kNewGameCommitted, 0));
  assert(!StoreStartsEmpty(StoreMoment::kNewGameCommitted, 3));

  // Whose a key is: the world's by prefix, the session's statements by prefix, every other the hero's.
  using refii::players::ScopeOf;
  using refii::players::StoreScope;
  static_assert(ScopeOf("refii.mods.main") == StoreScope::kWorld);
  static_assert(ScopeOf("refii.household.123") == StoreScope::kWorld);
  static_assert(ScopeOf("refii.lua.save") == StoreScope::kWorld);
  static_assert(ScopeOf("refii.properties.one") == StoreScope::kSession);
  static_assert(ScopeOf("refii.hero.mods") == StoreScope::kHero);
  static_assert(ScopeOf("refii.hero.idh") == StoreScope::kHero);
  static_assert(ScopeOf("souls_combat.stamina") == StoreScope::kHero);

  static_assert(ScopeOf("refii.claim.0000000100000002") == StoreScope::kWorld);
  static_assert(ScopeOf("refii.spouse.0000000100000002") == StoreScope::kWorld);
  static_assert(ScopeOf("refii.visitor.00000000ABCD.name") == StoreScope::kWorld);
  static_assert(ScopeOf("refii.owns.00000000ABCD.0000000100000002") == StoreScope::kHero);  // decision D10
  static_assert(ScopeOf("refii.partner.00000000ABCD") == StoreScope::kHero);

  // Player two's followers: keyed by the hero they brought, the henchman apart; a session statement.
  char key[refii::players::kFollowersKeyBytes];
  refii::players::FollowersKey(0x0123456789ABull, key);
  assert(std::strcmp(key, "refii.followers.0123456789AB") == 0);
  static_assert(ScopeOf("refii.followers.0123456789AB") == StoreScope::kSession);
  refii::players::FollowersKey(0u, key);
  assert(std::strcmp(key, "refii.followers.henchman") == 0);
  refii::players::FollowersKey(0xFFFFFFFFFFFFull, key);
  assert(std::strcmp(key, "refii.followers.FFFFFFFFFFFF") == 0);

  std::puts("player_store_rule: ok");
  return 0;
}
