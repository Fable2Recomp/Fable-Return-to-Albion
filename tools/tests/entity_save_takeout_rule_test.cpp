// The mod take-out part (Fable2/src/vfs/include/core/entity_save_takeout_rule.h): the index the game's
// writers number against is the index of a list that never held the mod items; the section reads back as
// written; a record whose mod is off is kept, not given; the setting key is the one Godot states.
// Build: c++ -std=c++20 -Wall -Wextra -Werror -I Fable2/src/vfs/include tools/tests/entity_save_takeout_rule_test.cpp && ./a.out

#include <cassert>
#include <cstdio>

#include "core/entity_save_takeout_rule.h"

using namespace refii::saves::takeout;

int main() {
  // Units before the item, the mod items counting nothing; a mod item and an absent one answer -1.
  const std::vector<Node> nodes = {{0x100, 2, false}, {0x200, 5, true}, {0x300, 1, false}, {0x400, 3, false}};
  assert(IndexWithout(nodes, 0x100, 0) == 0);
  assert(IndexWithout(nodes, 0x300, 0) == 2);
  assert(IndexWithout(nodes, 0x400, 1) == 4);
  assert(IndexWithout(nodes, 0x200, 0) == -1);
  assert(IndexWithout(nodes, 0x999, 0) == -1);
  // The same list without the mod node numbers the same.
  const std::vector<Node> game = {{0x100, 2, false}, {0x300, 1, false}, {0x400, 3, false}};
  for (uint32_t item : {0x100u, 0x300u, 0x400u}) {
    assert(IndexWithout(nodes, item, 0) == IndexWithout(game, item, 0));
  }

  // Round trip; nothing taken is no bytes; a short or long blob does not read.
  Taken taken;
  taken.items = {{0xDEADBEEF, 3}, {0x12345678, 1}};
  taken.worn = {0x12345678};
  const auto bytes = Encode(taken);
  Taken back;
  assert(Decode(bytes, back) && back == taken);
  assert(Encode(Taken{}).empty());
  auto cut = bytes;
  cut.pop_back();
  assert(!Decode(cut, back));
  auto longer = bytes;
  longer.push_back(0);
  assert(!Decode(longer, back));

  // A mod that is off: its records are kept for the next write, the rest given.
  Taken given, kept;
  Split(taken, [](uint32_t r) { return r == 0x12345678u; }, given, kept);
  assert(given.items.size() == 1 && given.items[0].record == 0x12345678u && given.worn.size() == 1);
  assert(kept.items.size() == 1 && kept.items[0].record == 0xDEADBEEFu && kept.worn.empty());
  const Taken next = WithKept(given, kept);
  assert(next.items.size() == 2 && next.items[1].record == 0xDEADBEEFu);

  assert(RecordKey(0x00AB12CDu) == "refii.mod_record.00ab12cd");
  std::puts("entity_save_takeout_rule: ok");
  return 0;
}
