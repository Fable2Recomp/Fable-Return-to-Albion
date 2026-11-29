// THE CO-OP ITEM RULE'S ONE GUEST ENTRY (core/coop_item_rule.h states the rule): the item record's own data
// read from the database (mod_lua_natives.cpp), judged by the pure rule. The core Lua's inventory wrappers
// (Refii._coop_item) and the mods' add (refii_mod_add_items, every surface's add_item) both ask it.
#pragma once

#include <cstdint>

#include "core/coop_item_rule.h"

struct PPCContext;

namespace refii::vfs {

/// One add's verdict: who takes it, who gets their own copy, and the data it was judged on.
struct CoopItemVerdict {
  refii::coop::ItemReceivers who{1, 0};
  int32_t category = -1;
  int32_t rating = 0;
  int32_t story = 0;           ///< 1 a story record, 0 not, -1 the story table not resolved yet
  const char* why = nullptr;   ///< why there is no verdict (the record has no item data)
};

/// The verdict for one add of `record` from `source` (refii::coop::ItemSource) to `receiver` (1 or 2). False,
/// with `why`, when the record has no InventoryItemComponent Category to judge. Guest tick thread only.
bool CoopItemReceivers(PPCContext* ctx, uint8_t* base, uint32_t record, int32_t source, int32_t receiver,
                       CoopItemVerdict* out);

/// `count` (1..100) of `definition` to `entity` through the game's own add with NO rule (mod_api.cpp): the
/// core's own adds the rule has already placed — a partner's copy, a joiner's restated `invadd`, the host's
/// copy of a carried item. The last item in `out_last`; how many were added.
int32_t AddItemsAsShipped(PPCContext* ctx, uint8_t* base, uint32_t entity, uint32_t definition, int32_t count,
                          uint32_t* out_last);

}  // namespace refii::vfs
