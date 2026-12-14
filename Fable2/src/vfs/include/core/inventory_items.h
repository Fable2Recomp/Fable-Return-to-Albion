// An inventory's items as the guest lists them, for every reader that names an inventory (the pump's
// snapshots, the mod API). Guest tick thread only.
#ifndef REFII_VFS_CORE_INVENTORY_ITEMS_H_
#define REFII_VFS_CORE_INVENTORY_ITEMS_H_

#include <cstdint>
#include <vector>

#include <rex/ppc.h>

namespace refii::vfs {

/// The items of `inventory` (component 13) in the guest's order, by its own enumerator
/// `sub_824F1E60(comp13, &vector)` (disc `sub_8261BB48`) — what `Lua_Debug_TraceHeroInventory` calls.
/// An item's fields have no getter; every guest caller reads them inline: `+4` record, `+0xC` count,
/// `+0x10` category, `+0x14` viewed.
std::vector<uint32_t> InventoryItems(PPCContext& ctx, uint8_t* base, uint32_t inventory);

/// The item's own "usable from the inventory" test (TU1 0x827649C8 / disc 0x827417E0): the definition's
/// InventoryItemComponent "UsableFromInventory" — what the Items page's use and its A button ask.
bool InventoryItemUsable(PPCContext& ctx, uint8_t* base, uint32_t item);

}  // namespace refii::vfs

#endif  // REFII_VFS_CORE_INVENTORY_ITEMS_H_
