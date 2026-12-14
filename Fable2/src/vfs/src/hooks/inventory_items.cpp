// An inventory's items as the guest lists them — see core/inventory_items.h.
#include "core/inventory_items.h"

#include "core/guest_build.h"
#include "core/refii_mod.h"

namespace refii::vfs {

namespace {
constexpr uint32_t kEnumerateItems = 0x824F1E60u;
constexpr uint32_t kReleaseItemVector = 0x823134C0u;
constexpr uint32_t kItemUsableFromInventory = 0x827649C8u;
constexpr uint32_t kMaxItems = 4096u;
}  // namespace

// The vector is `{ proxy, begin, end, capacity }` with 16-byte handles, `+0` the item: the enumerator
// reserves through `sub_824F45F8` and appends one handle per item, returning the count;
// `sub_823134C0` (disc `sub_8233D9A8`) drops each handle and frees the storage. The vector lives in
// the claimed frame, above where either callee builds its own.
std::vector<uint32_t> InventoryItems(PPCContext& ctx, uint8_t* base, uint32_t inventory) {
  std::vector<uint32_t> items;
  if (inventory == 0u) {
    return items;
  }
  PPCContext work = refii::mods::Frame(ctx);
  const uint32_t vector = work.r1.u32 + 0x20u;
  for (uint32_t word = 0; word < 4u; ++word) {
    refii::mods::StoreU32(base, vector + word * 4u, 0u);
  }
  work.r3.u32 = inventory;
  work.r4.u32 = vector;
  if (!refii::mods::CallGuest(work, base, refii::guest::Address(kEnumerateItems))) {
    return items;
  }
  const uint32_t count = work.r3.u32;
  const uint32_t begin = refii::mods::LoadU32(base, vector + 4u);
  for (uint32_t i = 0; begin != 0u && i < count && i < kMaxItems; ++i) {
    const uint32_t item = refii::mods::LoadU32(base, begin + 16u * i);
    if (item != 0u) {
      items.push_back(item);
    }
  }
  work = refii::mods::Frame(ctx);
  work.r3.u32 = vector;
  refii::mods::CallGuest(work, base, refii::guest::Address(kReleaseItemVector));
  return items;
}

bool InventoryItemUsable(PPCContext& ctx, uint8_t* base, uint32_t item) {
  if (item == 0u) {
    return false;
  }
  PPCContext work = refii::mods::Frame(ctx);
  work.r3.u32 = item;
  return refii::mods::CallGuest(work, base, refii::guest::Address(kItemUsableFromInventory)) &&
         (work.r3.u32 & 0xFFu) != 0u;
}

}  // namespace refii::vfs
