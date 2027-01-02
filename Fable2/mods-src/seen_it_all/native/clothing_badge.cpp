#include "core/refii_mod.h"

#include <algorithm>
#include <vector>

// "Clothing !" on the pause menu never goes away. This is a Fable 2 defect: the hero holds every
// outfit of the game from the start, and the Outfits page lists one only once the hero owns a piece
// of it. The pause menu counts the unlisted ones as new too, and nothing can mark them as seen.
//
// The pause root's populate (TU1 `sub_8298DF98` / disc `sub_82842860`) has the categories counted into
// a table on its stack, {count, new, ..} of 16 bytes each, and labels its rows from it:
//
//     828428F8  bl  sub_82409198                   ; the counts, into r1+192
//     8284290C  bl  lhCharString_CtorFromCStr      ; the first row's name
//     ...       lwz r7, 596(r1)                    ; the outfits' new ones, for "Clothing !"
//
// At the second call the outfits' new ones become the ones the Outfits page lists.
//
// A mod hooks whole functions only, so the one call is known by its return address.

REFII_MOD_ORIGINAL(rex_lhCharString_CtorFromCStr);

namespace {

constexpr uint32_t kCountsReadyTu1 = 0x8298E04Cu;
constexpr uint32_t kCountsReadyDisc = 0x82842910u;
constexpr uint32_t kCountTable = 192u;
constexpr uint32_t kCountTableStride = 16u;
constexpr uint32_t kCountTableNew = 4u;

constexpr uint32_t kInventoryComponent = 13u;
constexpr uint32_t kOutfitCategory = 25u;
constexpr uint32_t kItemRecord = 0x04u;
constexpr uint32_t kItemCategory = 0x10u;
constexpr uint32_t kItemViewed = 0x14u;
constexpr uint32_t kItemHandleSize = 16u;

constexpr uint32_t kEnumerateItems = 0x824F1E60u;
constexpr uint32_t kReleaseItemVector = 0x823134C0u;
constexpr uint32_t kOutfitParts = 0x826CC618u;
constexpr uint32_t kFreeRecordVector = 0x825B9F60u;

using refii::mods::LoadU32;

// A guest vector, {proxy, begin, end, capacity}, in a stack frame of its own below the caller's.
struct GuestVector {
  GuestVector(const PPCContext& ctx, uint8_t* base) : frame(refii::mods::Frame(ctx)), address(frame.r1.u32 + 0x20u) {
    for (uint32_t word = 0u; word < 16u; word += 4u) {
      refii::mods::StoreU32(base, address + word, 0u);
    }
  }

  uint32_t Begin(const uint8_t* base) const { return LoadU32(base, address + 4u); }
  uint32_t End(const uint8_t* base) const { return LoadU32(base, address + 8u); }

  void Call(uint8_t* base, uint32_t function, uint32_t r3, uint32_t r4 = 0u, uint32_t r5 = 0u) const {
    PPCContext work = frame;
    work.r3.u64 = r3;
    work.r4.u64 = r4;
    work.r5.u64 = r5;
    refii::mods::CallGuest(work, base, refii::guest::Address(function));
  }

  PPCContext frame;
  uint32_t address;
};

bool OwnsPiece(const PPCContext& ctx, uint8_t* base, uint32_t outfit_handle, const std::vector<uint32_t>& owned) {
  const GuestVector parts(ctx, base);
  parts.Call(base, kOutfitParts, 0u, outfit_handle, parts.address);
  bool found = false;
  for (uint32_t at = parts.Begin(base); at < parts.End(base); at += 4u) {
    found = found || std::find(owned.begin(), owned.end(), LoadU32(base, at)) != owned.end();
  }
  parts.Call(base, kFreeRecordVector, parts.address);
  return found;
}

uint32_t NewListedOutfits(const PPCContext& ctx, uint8_t* base, uint32_t inventory) {
  const GuestVector items(ctx, base);
  items.Call(base, kEnumerateItems, inventory, items.address);
  std::vector<uint32_t> owned;
  std::vector<uint32_t> new_outfits;
  for (uint32_t handle = items.Begin(base); handle < items.End(base); handle += kItemHandleSize) {
    const uint32_t item = LoadU32(base, handle);
    if (item == 0u) {
      continue;
    }
    owned.push_back(LoadU32(base, item + kItemRecord));
    if (LoadU32(base, item + kItemCategory) == kOutfitCategory && refii::mods::LoadU8(base, item + kItemViewed) == 0u) {
      new_outfits.push_back(handle);
    }
  }
  const auto listed = std::count_if(new_outfits.begin(), new_outfits.end(),
                                    [&](uint32_t handle) { return OwnsPiece(items.frame, base, handle, owned); });
  items.Call(base, kReleaseItemVector, items.address);
  return static_cast<uint32_t>(listed);
}

}  // namespace

REX_EXTERN(rex_lhCharString_CtorFromCStr) {
  if (static_cast<uint32_t>(ctx.lr) == refii::guest::Pick(kCountsReadyTu1, kCountsReadyDisc)) {
    const uint32_t hero = refii_mod_local_hero(base);
    const uint32_t inventory = hero != 0u ? refii_mod_component(base, hero, kInventoryComponent) : 0u;
    if (inventory != 0u) {
      const uint32_t outfits = ctx.r1.u32 + kCountTable + kOutfitCategory * kCountTableStride;
      refii::mods::StoreU32(base, outfits + kCountTableNew, NewListedOutfits(ctx, base, inventory));
    }
  }

  __imp__rex_lhCharString_CtorFromCStr(ctx, base);
}
