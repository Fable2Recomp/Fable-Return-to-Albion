// The mod take-out part (Fable2/src/vfs/include/core/entity_save_takeout_rule.h): a game item's index counts
// only the game's units; a mod unit's index is the one it has after the give-back, as the game stacks it;
// the section reads back as written (MT02) and an MT01 section still reads; a record whose mod is off is kept,
// not given, with its worn entries; the carried part (MODC) reads back as written and keeps an entry whose
// record was not given; the setting key is the one Godot states.
// Build: c++ -std=c++20 -Wall -Wextra -Werror -I Fable2/src/vfs/include tools/tests/entity_save_takeout_rule_test.cpp && ./a.out

#include <cassert>
#include <cstdio>

#include "core/entity_save_takeout_rule.h"

using namespace refii::saves::takeout;
using refii::saves::Bytes;
using refii::saves::Tag;

namespace {

/// The game's resolver (TU1 sub_824F1D50 / disc sub_8261BA38) over a list of node units: {node, unit}, or
/// {-1, 0} for its null ref. Signed, as `cmpw cr6,r10,r6`.
std::pair<int, int> Resolve(const std::vector<uint32_t>& units, int32_t index) {
  int32_t sum = 0;
  for (size_t i = 0; i < units.size(); ++i) {
    if (static_cast<int32_t>(units[i]) + sum > index) {
      return {static_cast<int>(i), index - sum};
    }
    sum += static_cast<int32_t>(units[i]);
  }
  return {-1, 0};
}

}  // namespace

int main() {
  // Game items: the units of the game's items before them; mod items count nothing.
  const std::vector<Node> nodes = {{0x100, 2, false},       {0x200, 5, true, 0xA0}, {0x300, 1, false},
                                   {0x400, 3, false},       {0x500, 1, true, 0xB0, true}, {0x600, 2, true, 0xA0}};
  assert(IndexWithout(nodes, 0x100, 0) == 0);
  assert(IndexWithout(nodes, 0x300, 0) == 2);
  assert(IndexWithout(nodes, 0x400, 1) == 4);
  assert(IndexWithout(nodes, 0x999, 0) == -1);
  const std::vector<Node> game = {{0x100, 2, false}, {0x300, 1, false}, {0x400, 3, false}};
  for (uint32_t item : {0x100u, 0x300u, 0x400u}) {
    assert(IndexWithout(nodes, item, 0) == IndexWithout(game, item, 0));
  }

  // Mod units: after the game's 6 units. Give-back in section order: 0x200's five units make rebuilt node
  // R0 (record A0); 0x500 (instance data) appends R1; 0x600's two units stack onto R0 (the first plain A0
  // node), so R0 holds 7 and R1 sits after them.
  assert(IndexWithout(nodes, 0x200, 0) == 6);
  assert(IndexWithout(nodes, 0x200, 4) == 10);
  assert(IndexWithout(nodes, 0x600, 0) == 11);
  assert(IndexWithout(nodes, 0x600, 1) == 12);
  assert(IndexWithout(nodes, 0x500, 0) == 13);
  assert(IndexWithout(nodes, 0x500, 1) == 14);  // no such unit: past the end
  // Never -1 for a mod unit (the resolver's signed compare binds -1 to the first item).
  for (const Node& node : nodes) {
    if (node.mod) {
      assert(IndexWithout(nodes, node.item, 0) >= 0);
    }
  }
  // A stock load (nothing given back): every mod index is past the game's units, so the resolver answers null.
  const std::vector<uint32_t> stock = {2, 1, 3};
  for (const Node& node : nodes) {
    if (node.mod) {
      assert(Resolve(stock, IndexWithout(nodes, node.item, 0)).first == -1);
    }
  }
  assert(Resolve(stock, -1).first == 0);  // what -1 did: the first item
  // Our load: the rebuilt list is the game's nodes, then R0 (7), R1 (1); each mod unit resolves to itself.
  const std::vector<uint32_t> ours = {2, 1, 3, 7, 1};
  assert(Resolve(ours, IndexWithout(nodes, 0x200, 3)) == std::make_pair(3, 3));
  assert(Resolve(ours, IndexWithout(nodes, 0x600, 1)) == std::make_pair(3, 6));
  assert(Resolve(ours, IndexWithout(nodes, 0x500, 0)) == std::make_pair(4, 0));

  // The stacking alone: plain units stack on the first plain node of the record, instance units each get one.
  const Rebuilt rebuilt = GiveBackList({{0xA0, 2, false}, {0xA0, 1, true}, {0xA0, 1, false}, {0xC0, 1, false}});
  assert((rebuilt.counts == std::vector<uint32_t>{3, 1, 1}));
  assert(rebuilt.at[2][0] == std::make_pair(0u, 2u));
  assert(rebuilt.at[1][0] == std::make_pair(1u, 0u));

  // MT02 round trip; nothing taken is no bytes; a short or long blob does not read; a worn entry past the
  // nodes does not read.
  Taken taken;
  taken.items = {{0xDEADBEEF, 3, 0, {}},
                 {0x12345678, 1, kViewed, {{kDyed, {1, 2, 3, 4, 5}}, {kAugmented, {}}}}};
  taken.worn = {{kWornList, 1, 0}, {kSwimList, 0, 2}};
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
  Taken stray = taken;
  stray.worn.push_back({kWornList, 9, 0});
  assert(!Decode(Encode(stray), back));

  // An MT01 section still reads: {record, units} nodes, each worn record on the first node of it, unit 0;
  // a worn record on no node gets a node of no units.
  {
    Bytes one;
    for (uint32_t v : {Tag("MT01"), 2u, 0xAAu, 2u, 0xBBu, 1u, 2u, 0xBBu, 0xCCu}) {
      refii::saves::detail::Put32(one, v);
    }
    Taken read;
    assert(Decode(one, read));
    assert(read.items.size() == 3 && read.items[0] == (Held{0xAA, 2, 0, {}}) && read.items[2] == (Held{0xCC, 0, 0, {}}));
    assert(read.worn.size() == 2 && read.worn[0] == (Worn{kWornList, 1, 0}) && read.worn[1] == (Worn{kWornList, 2, 0}));
    one.push_back(0);
    assert(!Decode(one, read));
  }

  // A mod that is off: its nodes are kept for the next write with their worn entries, the rest given; the
  // worn entries are renumbered on each side, and again when the kept part is appended.
  Taken given, kept;
  Split(taken, [](uint32_t r) { return r == 0x12345678u; }, given, kept);
  assert(given.items.size() == 1 && given.items[0].record == 0x12345678u);
  assert(given.worn.size() == 1 && given.worn[0] == (Worn{kWornList, 0, 0}));
  assert(kept.items.size() == 1 && kept.items[0].record == 0xDEADBEEFu);
  assert(kept.worn.size() == 1 && kept.worn[0] == (Worn{kSwimList, 0, 2}));
  const Taken next = WithKept(given, kept);
  assert(next.items.size() == 2 && next.items[1].record == 0xDEADBEEFu);
  assert(next.worn.size() == 2 && next.worn[1] == (Worn{kSwimList, 1, 2}));

  // The carried part (MODC) reads back as written; nothing carried writes nothing; a truncated blob, an entry
  // without a record, an empty or over-long slot name, or no entries does not read. Its split keeps an entry
  // whose record was not given back.
  {
    const std::vector<Carried> carried = {{0x12345678u, ".Hand.Right"}, {0xDEADBEEFu, ".SheathWeaponBack"}};
    const Bytes blob = EncodeCarried(carried);
    assert(blob.size() == 8u + 2u * 8u + 11u + 17u);
    std::vector<Carried> read;
    assert(DecodeCarried(blob, read) && read == carried);
    assert(EncodeCarried({}).empty() && !DecodeCarried(Bytes{}, read));
    auto cut = blob;
    cut.pop_back();
    assert(!DecodeCarried(cut, read));
    auto longer = blob;
    longer.push_back(0);
    assert(!DecodeCarried(longer, read));
    auto norecord = carried;
    norecord[0].record = 0u;
    assert(!DecodeCarried(EncodeCarried(norecord), read));
    auto blank = carried;
    blank[0].slot.clear();
    assert(!DecodeCarried(EncodeCarried(blank), read));
    auto wide = carried;
    wide[0].slot.assign(kSlotNameCap + 1u, 'x');
    assert(!DecodeCarried(EncodeCarried(wide), read));
    Bytes none;
    refii::saves::detail::Put32(none, Tag("MC01"));
    refii::saves::detail::Put32(none, 0u);
    assert(!DecodeCarried(none, read));
    assert(!DecodeCarried(Encode(taken), read) && !Decode(blob, given));
    std::vector<Carried> on, off;
    SplitCarried(carried, [](uint32_t r) { return r == 0x12345678u; }, on, off);
    assert(on.size() == 1 && on[0] == carried[0] && off.size() == 1 && off[0] == carried[1]);
    // A take writes the live entries, then the kept ones whose record no live entry carries.
    const std::vector<Carried> live = {{0x12345678u, ".SheathWeaponBack"}};
    const std::vector<Carried> merged = WithKeptCarried(live, carried);
    assert(merged.size() == 2 && merged[0] == live[0] && merged[1] == carried[1]);
    assert(WithKeptCarried({}, carried) == carried && WithKeptCarried(carried, {}) == carried);
    const std::vector<Carried> twice = {carried[1], carried[1]};
    assert(WithKeptCarried({}, twice).size() == 2 && WithKeptCarried(live, twice).size() == 3);
  }

  assert(Applies(kAugmented) && Applies(kDyed) && !Applies(0) && !Applies(3));
  assert(RecordKey(0x00AB12CDu) == "refii.mod_record.00ab12cd");
  std::puts("entity_save_takeout_rule: ok");
  return 0;
}
