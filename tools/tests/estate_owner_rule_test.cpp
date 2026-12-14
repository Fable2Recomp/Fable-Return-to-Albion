// Who may act on a property in co-op (Fable2/src/vfs/include/core/estate_owner_rule.h): the owner, or
// the other hero while the two are married or business partners; a building no hero owns is open.
// Redecorating and furniture swaps are the current owner's alone, partners included.
// Build: c++ -std=c++20 -I Fable2/src/vfs/include tools/tests/estate_owner_rule_test.cpp && ./a.out

#include <cassert>
#include <cstdio>

#include "core/estate_owner_rule.h"

using refii::coop::EstateAccess;
using refii::coop::EstateAccessFor;
using refii::coop::EstateActionAllowed;
using refii::coop::EstateActsFor;
using refii::coop::EstateMayDecorate;
using refii::coop::EstateOwnerCopyServes;
using refii::coop::EstatePartnerBinding;
using refii::coop::EstatePartnerBindingFor;
using refii::coop::EstatePartnershipHere;
using refii::coop::EstateSwapPromptFor;

int main() {
  // No hero owns it: open to either player, who may buy it and nothing else.
  for (int viewer = 1; viewer <= 2; ++viewer) {
    assert(EstateAccessFor(viewer, 0, 0) == EstateAccess::kOpen);
    assert(EstateActionAllowed(true, viewer, 0, 0));
    assert(!EstateActionAllowed(false, viewer, 0, 0));
    assert(EstateActsFor(viewer, 0, 2) == viewer);
  }
  // Their own: every action but buying it again.
  for (int viewer = 1; viewer <= 2; ++viewer) {
    for (int partnership = 0; partnership <= 2; ++partnership) {
      assert(EstateAccessFor(viewer, viewer, partnership) == EstateAccess::kOwner);
      assert(!EstateActionAllowed(true, viewer, viewer, partnership));
      assert(EstateActionAllowed(false, viewer, viewer, partnership));
      assert(EstateActsFor(viewer, viewer, partnership) == viewer);
    }
  }
  // The other hero's, both directions: refused without a partnership.
  assert(EstateAccessFor(1, 2, 0) == EstateAccess::kRefused);
  assert(EstateAccessFor(2, 1, 0) == EstateAccess::kRefused);
  assert(!EstateActionAllowed(false, 1, 2, 0));
  assert(!EstateActionAllowed(false, 2, 1, 0));
  assert(!EstateActionAllowed(true, 2, 1, 0));
  assert(EstateActsFor(2, 1, 0) == 2);
  // Married (2) or business partners (1): everything, acting as the owner; never a purchase of it.
  for (int partnership = 1; partnership <= 2; ++partnership) {
    assert(EstateAccessFor(1, 2, partnership) == EstateAccess::kPartner);
    assert(EstateAccessFor(2, 1, partnership) == EstateAccess::kPartner);
    assert(EstateActionAllowed(false, 1, 2, partnership));
    assert(EstateActionAllowed(false, 2, 1, partnership));
    assert(!EstateActionAllowed(true, 2, 1, partnership));
    assert(EstateActsFor(2, 1, partnership) == 1);
    assert(EstateActsFor(1, 2, partnership) == 2);
  }
  // The partnership decided by: the host and local co-op read their own; an online joiner takes the
  // host's statement once it has arrived, its own before; anything outside 0..2 is none.
  for (int own = 0; own <= 2; ++own) {
    for (int stated = 0; stated <= 2; ++stated) {
      assert(EstatePartnershipHere(false, true, stated, own) == own);
      assert(EstatePartnershipHere(true, true, stated, own) == stated);
      assert(EstatePartnershipHere(true, false, stated, own) == own);
    }
  }
  assert(EstatePartnershipHere(true, true, 3, 1) == 0);
  assert(EstatePartnershipHere(false, false, 0, -1) == 0);
  // A joiner whose own reading is none while the host's says partners: partners, both ways, married too.
  for (int stated = 1; stated <= 2; ++stated) {
    const int partnership = EstatePartnershipHere(true, true, stated, 0);
    assert(EstateAccessFor(2, 1, partnership) == EstateAccess::kPartner);
    assert(EstateActsFor(2, 1, partnership) == 1);
  }
  // The owner's copy serves a bound screen with its properties and its targeting; the purse is not asked.
  assert(EstateOwnerCopyServes(true, true));
  assert(!EstateOwnerCopyServes(true, false));
  assert(!EstateOwnerCopyServes(false, true));
  // A partner's binding: the owner's hero when it serves; else the viewer's with the owner's properties
  // lent (the joiner's copy of the host's hero has no targeting); else the page only.
  assert(EstatePartnerBindingFor(true, true, false, false) == EstatePartnerBinding::kOwner);
  assert(EstatePartnerBindingFor(true, false, true, true) == EstatePartnerBinding::kViewerOwnersProperties);
  assert(EstatePartnerBindingFor(true, false, true, false) == EstatePartnerBinding::kNone);
  assert(EstatePartnerBindingFor(true, false, false, true) == EstatePartnerBinding::kNone);
  assert(EstatePartnerBindingFor(false, false, true, true) == EstatePartnerBinding::kNone);
  assert(EstatePartnerBindingFor(false, true, true, true) == EstatePartnerBinding::kNone);
  // Redecorating and swaps: the current owner only, partners refused; nobody on a building no hero owns.
  assert(EstateMayDecorate(1, 1));
  assert(EstateMayDecorate(2, 2));
  assert(!EstateMayDecorate(1, 2));
  assert(!EstateMayDecorate(2, 1));
  assert(!EstateMayDecorate(1, 0));
  assert(!EstateMayDecorate(2, 0));
  assert(!EstateMayDecorate(0, 0));
  for (int partnership = 1; partnership <= 2; ++partnership) {
    assert(EstateAccessFor(2, 1, partnership) == EstateAccess::kPartner);
    assert(!EstateMayDecorate(2, 1));
  }
  // A redecorating stands while its starter owns the building; a sale or a departure ends it.
  assert(EstateMayDecorate(2, 2));
  assert(!EstateMayDecorate(2, 0));
  assert(!EstateMayDecorate(1, 2));
  // The swap prompt: only for a targeter who started the building's redecorating.
  assert(EstateSwapPromptFor(true, false, 1));
  assert(!EstateSwapPromptFor(true, false, 2));
  assert(EstateSwapPromptFor(false, true, 2));
  assert(!EstateSwapPromptFor(false, true, 1));
  assert(EstateSwapPromptFor(true, true, 1));
  assert(EstateSwapPromptFor(true, true, 2));
  assert(EstateSwapPromptFor(false, false, 1));   // the lock-on path is hero one's
  assert(!EstateSwapPromptFor(false, false, 2));
  for (int a = 0; a <= 1; ++a) {
    for (int b = 0; b <= 1; ++b) {
      assert(!EstateSwapPromptFor(a != 0, b != 0, 0));
    }
  }
  std::puts("estate owner rule: ok");
  return 0;
}
