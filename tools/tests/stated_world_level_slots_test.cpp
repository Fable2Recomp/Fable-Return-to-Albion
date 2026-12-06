// c++ -std=c++20 -I src/runtime/include -I tools/tests/stub tools/tests/stated_world_level_slots_test.cpp && ./a.out
// The level table in stated_world.cpp: a slot is held from a manager's up to its down, so a game per
// manager never runs the table out; with every slot held, a ninth manager's up is not recorded.
#include "../../src/runtime/src/core/stated_world.cpp"

#include <cstdio>
#include <cstdlib>

extern "C" uint32_t refii_bridge_guest_frame(void) { return 0u; }

static void Check(bool ok, const char* what) {
  if (!ok) {
    std::printf("FAILED: %s\n", what);
    std::exit(1);
  }
}

int main() {
  // A new manager per game, each unloaded before the next: far past the table's size.
  for (uint32_t game = 1u; game <= 40u; ++game) {
    const uint32_t manager = 0x40000000u + game * 0x100u;
    refii_bridge_level_stated(manager, 1);
    Check(refii_bridge_level_is_up(manager) == 1, "a manager's level reads up after its up");
    refii_bridge_level_stated(manager, 0);
    Check(refii_bridge_level_is_up(manager) == 0, "a manager's level reads down after its down");
  }

  // The same manager loading a level again (a level change) takes a slot again.
  refii_bridge_level_stated(0x41000000u, 1);
  refii_bridge_level_stated(0x41000000u, 0);
  refii_bridge_level_stated(0x41000000u, 1);
  Check(refii_bridge_level_is_up(0x41000000u) == 1, "a reload of the same manager reads up");
  refii_bridge_level_stated(0x41000000u, 0);

  // Eight standing at once fill the table; a ninth is not recorded until one goes down.
  for (uint32_t i = 0u; i < kManagers; ++i) {
    refii_bridge_level_stated(0x42000000u + i * 0x100u, 1);
  }
  refii_bridge_level_stated(0x43000000u, 1);
  Check(refii_bridge_level_is_up(0x43000000u) == 0, "a ninth standing manager is not recorded");
  refii_bridge_level_stated(0x42000000u, 0);
  refii_bridge_level_stated(0x43000000u, 1);
  Check(refii_bridge_level_is_up(0x43000000u) == 1, "a freed slot takes the next manager");
  Check(refii_bridge_level_is_up(0x42000100u) == 1, "the others still read up");

  // A down for a manager that holds no slot changes nothing.
  refii_bridge_level_stated(0x44000000u, 0);
  Check(refii_bridge_level_is_up(0x43000000u) == 1, "an unknown down leaves the table alone");

  std::printf("ok\n");
  return 0;
}
