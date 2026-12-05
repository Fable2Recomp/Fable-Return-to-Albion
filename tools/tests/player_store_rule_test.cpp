// When a player's saved values start empty (Fable2/src/vfs/include/core/player_store_rule.h): player one's
// at the front end's New Game commit, and at no other moment, for either player.
// Build: c++ -std=c++20 -I Fable2/src/vfs/include tools/tests/player_store_rule_test.cpp && ./a.out

#include <cassert>
#include <cstdio>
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

  std::puts("player_store_rule: ok");
  return 0;
}
