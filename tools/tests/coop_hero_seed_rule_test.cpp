// c++ -std=c++20 -Wall -Wextra -Werror -I Fable2/src/vfs/include tools/tests/coop_hero_seed_rule_test.cpp
#include <cstdio>
#include <cstdlib>

#include "core/coop_hero_seed_rule.h"

using namespace refii::coopseed;

#define CHECK(x)                                                   \
  do {                                                             \
    if (!(x)) {                                                    \
      std::fprintf(stderr, "%s:%d: %s\n", __FILE__, __LINE__, #x); \
      std::exit(1);                                                \
    }                                                              \
  } while (0)

int main() {
  // The hashes a real mainsave.bin's hero {1,0} carries (Engine_SaveHero's Fnv1(name + "Component")).
  static_assert(kInventory == 0x1C7D7B74u);
  static_assert(kModifiers == 0x549D93BEu);
  static_assert(kSpells == 0xC4B12503u);
  static_assert(kExpressions == 0xB758A964u);
  static_assert(SavedHero(1u, 0u) && !SavedHero(2u, 0u) && HeroTwo(2u, 0u) && !HeroTwo(2u, 1u));

  constexpr uint32_t kGender = 0x1DE3DF3Fu;
  constexpr uint32_t kStats = 0x2137636Bu;
  constexpr uint32_t kMoney = 0xE21AB7A0u;

  // A save's order: everything armed once, in order; what is not seeded never is.
  Seed seed{{kGender, kInventory, kModifiers, kSpells, kStats, kMoney, kExpressions}};
  CHECK(seed.Held() == 4u);
  CHECK(!seed.Arm(kGender));
  CHECK(seed.Arm(kInventory));
  CHECK(seed.Arm(kModifiers));
  CHECK(seed.Arm(kSpells));
  CHECK(!seed.Arm(kStats));
  CHECK(!seed.Arm(kMoney));
  CHECK(!seed.Arm(kSpells));
  CHECK(seed.Arm(kExpressions));
  CHECK(seed.cursor == 7u);

  // A kind the save lacks is not armed and moves nothing: the ones after it still are.
  Seed lacking{{kInventory, kModifiers, kExpressions}};
  CHECK(lacking.Held() == 3u);
  CHECK(lacking.Arm(kInventory));
  CHECK(!lacking.Arm(kSpells));
  CHECK(lacking.cursor == 1u);
  CHECK(lacking.Arm(kModifiers));
  CHECK(lacking.Arm(kExpressions));

  // An element behind the reader is never armed: the scan cannot go back.
  Seed behind{{kExpressions, kSpells}};
  CHECK(behind.Arm(kSpells));
  CHECK(!behind.Arm(kExpressions));

  // The worn list comes only with the inventory it indexes.
  Seed bare{{kModifiers, kSpells}};
  CHECK(!bare.Arm(kModifiers));
  CHECK(bare.Arm(kSpells));
  Seed skipped{{kInventory, kModifiers}};
  CHECK(!skipped.Arm(kModifiers));

  Seed empty{};
  CHECK(empty.Held() == 0u && !empty.Arm(kInventory));

  std::puts("coop_hero_seed_rule: ok");
  return 0;
}
