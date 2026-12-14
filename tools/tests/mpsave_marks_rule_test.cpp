// The multiplayer save's ownership marks (Fable2/src/vfs/include/core/mpsave_marks_rule.h): keys, the mark's text,
// who a property change marks, the absent owner, and who may marry a marked villager.
// Build: c++ -std=c++20 -I Fable2/src/vfs/include tools/tests/mpsave_marks_rule_test.cpp && ./a.out

#include <cassert>
#include <cstdio>

#include "core/mpsave_marks_rule.h"
#include "core/player_store_rule.h"

using namespace refii::mpsave;

int main() {
  assert(ClaimKey(0x0000000100000002ull) == "refii.claim.0000000100000002");
  assert(SpouseKey(0xABCDEF0012345678ull) == "refii.spouse.ABCDEF0012345678");
  assert(VisitorNameKey(0x0123456789ABull) == "refii.visitor.0123456789AB.name");
  assert(OwnsKey(0x1ull, 0x2ull) == "refii.owns.000000000001.0000000000000002");
  assert(TookKey(0x0123456789ABull, 0x0000000100000002ull) == "refii.took.0123456789AB.0000000100000002");
  static_assert(TookStore(2, 0x0123456789ABull) == 1);  // a visiting hero: the host's world
  static_assert(TookStore(1, 0x0123456789ABull) == 1);
  static_assert(TookStore(2, 0u) == 2);                 // the henchman: their own, never saved
  static_assert(refii::players::ScopeOf("refii.took.0123456789AB.0000000100000002") ==
                refii::players::StoreScope::kWorld);

  // The text round trip, with and without a price; a broken text is no mark.
  assert(MarkText(0x0123456789ABull, 15000) == "0123456789AB:15000");
  assert(MarkText(0x0123456789ABull, 0) == "0123456789AB");
  static_assert(ParseMark("0123456789AB:15000").id == 0x0123456789ABull);
  static_assert(ParseMark("0123456789AB:15000").price == 15000);
  static_assert(ParseMark("0123456789AB").price == 0);
  static_assert(ParseMark("").id == 0u);
  static_assert(ParseMark("XYZ").id == 0u);
  static_assert(ParseMark("0123456789ABC").id == 0u);  // 13 digits: not an id
  static_assert(ParseMark("0123456789AB:12x").id == 0x0123456789ABull && ParseMark("0123456789AB:12x").price == 0);

  // A visiting hero (player two with an id) marks what the game bought for them and clears what it sold;
  // hero one's purchase clears a claim; the henchman marks nothing; hero one's sale keeps the claim.
  static_assert(ClaimOnProperty(2, 7u, true) == ClaimChange::kSet);
  static_assert(ClaimOnProperty(2, 7u, false) == ClaimChange::kClear);
  static_assert(ClaimOnProperty(2, 0u, true) == ClaimChange::kKeep);
  static_assert(ClaimOnProperty(1, 9u, true) == ClaimChange::kClear);
  static_assert(ClaimOnProperty(1, 9u, false) == ClaimChange::kKeep);

  // Absent: a claim whose hero is neither player here (same id twice is allowed, decision D4).
  static_assert(AbsentClaimant(7u, 1u, 2u) == 7u);
  static_assert(AbsentClaimant(7u, 1u, 7u) == 0u);  // here as player two: the property list answers
  static_assert(AbsentClaimant(7u, 7u, 0u) == 0u);
  static_assert(AbsentClaimant(0u, 1u, 2u) == 0u);
  static_assert(AbsentClaimant(7u, 1u, 0u) == 7u);  // host alone

  // Only the marked hero marries a marked villager; anyone an unmarked one.
  static_assert(MarryAllowed(0u, 0u));
  static_assert(MarryAllowed(0u, 5u));
  static_assert(MarryAllowed(5u, 5u));
  static_assert(!MarryAllowed(5u, 6u));
  static_assert(!MarryAllowed(5u, 0u));

  std::puts("mpsave_marks_rule: ok");
  return 0;
}
