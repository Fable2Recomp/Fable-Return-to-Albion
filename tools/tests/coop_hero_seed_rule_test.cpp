// c++ -std=c++20 -Wall -Wextra -Werror -I Fable2/src/vfs/include tools/tests/coop_hero_seed_rule_test.cpp
#include <cstdio>
#include <cstdlib>
#include <iterator>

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

  // The kinds the record writes: every seeded hash once, in the hero's order, with its GetECType id.
  static_assert(std::size(kKinds) == std::size(kSeeded));
  static_assert(kKinds[0].id == 13u && kKinds[0].hash == kInventory && kKinds[1].id == 15u &&
                kKinds[1].hash == kModifiers && kKinds[2].id == 56u && kKinds[2].hash == kSpells &&
                kKinds[3].id == 154u && kKinds[3].hash == kExpressions);
  Seed record{{kKinds[0].hash, kKinds[1].hash, kKinds[2].hash, kKinds[3].hash}};
  CHECK(record.Held() == 4u && record.Arm(kInventory) && record.Arm(kModifiers) && record.Arm(kSpells) &&
        record.Arm(kExpressions));

  // Hero two's creation at a join: no flag, no archive. Hero one's build in a save load: flag 1 and the save's.
  static_assert(BuildTakes(Build::kJoin, 2u, 0u, 0u, 0u));
  static_assert(!BuildTakes(Build::kJoin, 2u, 0u, 1u, 0u));
  static_assert(!BuildTakes(Build::kJoin, 2u, 0u, 0u, 0x40001000u));
  static_assert(!BuildTakes(Build::kJoin, 1u, 0u, 0u, 0u));
  static_assert(BuildTakes(Build::kLoad, 1u, 0u, 1u, 0x40001000u));
  static_assert(!BuildTakes(Build::kLoad, 1u, 0u, 1u, 0u));
  static_assert(!BuildTakes(Build::kLoad, 1u, 0u, 0u, 0x40001000u));
  static_assert(!BuildTakes(Build::kLoad, 2u, 0u, 1u, 0x40001000u));
  static_assert(!BuildTakes(Build::kLoad, 1u, 3u, 1u, 0x40001000u));

  std::puts("coop_hero_seed_rule: ok");
  return 0;
}
