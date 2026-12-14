// Who may change a hero from a network client (Fable2/src/vfs/include/core/joiner_write_rule.h).
// Build: c++ -std=c++20 -I Fable2/src/vfs/include tools/tests/joiner_write_rule_test.cpp && ./a.out

#include <cassert>
#include <cstdio>
#include <initializer_list>

#include "core/joiner_write_rule.h"

using refii::coop::HeroWriteGate;
using refii::coop::JoinerWriteRefused;

int main() {
  // Alone, in local co-op and on an online host nothing is refused, for either hero, either gate.
  for (int player = 0; player <= 2; ++player) {
    for (const HeroWriteGate gate : {HeroWriteGate::kLocal, HeroWriteGate::kHostOnly, HeroWriteGate::kOwnHero}) {
      assert(!JoinerWriteRefused(false, player, gate, true));
      assert(!JoinerWriteRefused(false, player, gate, false));
    }
  }
  // On a joiner player one's hero is the host's: refused whatever the write.
  static_assert(JoinerWriteRefused(true, 1, HeroWriteGate::kLocal, false));
  static_assert(JoinerWriteRefused(true, 1, HeroWriteGate::kHostOnly, false));
  static_assert(JoinerWriteRefused(true, 1, HeroWriteGate::kOwnHero, false));
  // The joiner's own hero: a host-only write (renown, morality, purity) is refused — the game would change nothing
  // there; a local one (an item, experience spent) is not, nor an own-hero one (experience given: the game changes
  // the joiner's own hero and sends it; gold: the host makes it).
  static_assert(JoinerWriteRefused(true, 2, HeroWriteGate::kHostOnly, false));
  static_assert(!JoinerWriteRefused(true, 2, HeroWriteGate::kLocal, false));
  static_assert(!JoinerWriteRefused(true, 2, HeroWriteGate::kOwnHero, false));
  // Any other entity: the host-only and the own-hero writes.
  static_assert(JoinerWriteRefused(true, 0, HeroWriteGate::kHostOnly, false));
  static_assert(JoinerWriteRefused(true, 0, HeroWriteGate::kOwnHero, false));
  static_assert(!JoinerWriteRefused(true, 0, HeroWriteGate::kLocal, false));
  std::puts("joiner_write_rule: ok");
  return 0;
}
