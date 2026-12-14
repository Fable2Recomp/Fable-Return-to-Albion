// refii — EACH CARRIED ITEM'S DYE, STATED. A dyed item instance holds a CInventoryInstanceDataDyed record
// among its instance data; the guest finds it with its own accessor and every consumer (the texture-layer
// builder, the Lua dye natives, the dye shop) asks that accessor, then the record's slot tests:
//   accessor   GetItemDyedData(item r3, CInventoryInstanceDataDyed** r4) TU1 `sub_823A1E18` / disc
//              `sub_82577A30`: `mr r31,r4 / li r4,2 / bl sub_82764B30` (disc `sub_82741948`), the
//              instance-data lookup by type (2 = Dyed: the vtable's slot 1 `li r3,2`, TU1 0x828EDC88 / disc
//              0x823314B8), `stw r3,0(r31) / li r3,1` when found (TU1 0x823A1E3C / disc 0x82577A54);
//   slot tests slot 1 dyed TU1 `sub_82608E40` / disc `sub_826182A0`, slot 2 TU1 `sub_82608EC0` / disc
//              `sub_82618320` (colour bytes against dword_8331B158 / dword_8331B008, else |brightness| >
//              flt_82099A80 / flt_82099AE0); the predicate Lua IsClothingItemDyed asks;
//   fields     colour 1 +4, brightness 1 +8, colour 2 +12, brightness 2 +16: no getter on either build —
//              every consumer reads them from the record the accessor returned (the builder `sub_825B7470`:
//              `825B775C lwz r9,4(r27) / 825B7760 lfs f0,8(r27) / 825B7830 lwz r9,0xC(r27) / 825B7834 lfs
//              f0,0x10(r27)`; disc 0x82469EAC / 0x82469EB0 / 0x82469F80 / 0x82469F84).
// Stated per owner at each inventory sample (guest_tick_pump.cpp SamplePlayerInventories), so the host's
// preview of a carried garment (Fable2Bridge.GetItemDyeLayers) shows what the guest would dye it.

#include <cstdint>
#include <vector>

#include "vfs_hooks_private.h"
#include "core/guest_build.h"
#include "core/guest_state.h"
#include "core/payload_bridge_fable2.h"
#include "core/refii_mod.h"

namespace {

constexpr uint32_t kUndyed = 0xFF000000u;

bool Heap(uint32_t at) { return at >= 0x10000u && at < 0xE0000000u; }

/// r3 of a guest call, `fallback` when the function is not known.
uint32_t Ask(PPCContext& ctx, uint8_t* base, uint32_t tu1, uint32_t r3, uint32_t r4, uint32_t fallback) {
  PPCContext work = refii::mods::Frame(ctx);
  work.r3.u64 = r3;
  work.r4.u64 = r4;
  return refii::mods::CallGuest(work, base, refii::guest::Address(tu1)) ? work.r3.u32 : fallback;
}

/// The record's colour as it lies in memory, packed from the low end.
uint32_t Colour(uint8_t* base, uint32_t at) {
  return static_cast<uint32_t>(refii::vfs::LoadGuestU8(base, at)) |
         (static_cast<uint32_t>(refii::vfs::LoadGuestU8(base, at + 1u)) << 8) |
         (static_cast<uint32_t>(refii::vfs::LoadGuestU8(base, at + 2u)) << 16) |
         (static_cast<uint32_t>(refii::vfs::LoadGuestU8(base, at + 3u)) << 24);
}

}  // namespace

namespace refii::vfs {

/// States the dye of each of `owner`'s carried items (guest tick thread): REFII_ITEM_DYE_WORDS words per
/// item {item, record hash, flags (bit 0 slot 1 dyed, bit 1 slot 2), colour 1, brightness 1 bits,
/// colour 2, brightness 2 bits}; an item with no Dyed record states flags 0 and the undyed colours.
void StateItemDyes(PPCContext& ctx, uint8_t* base, uint32_t owner, const std::vector<uint32_t>& items) {
  if (owner == 0u) {
    return;
  }
  std::vector<uint32_t> words;
  words.reserve(items.size() * REFII_ITEM_DYE_WORDS);
  for (const uint32_t item : items) {
    PPCContext work = refii::mods::Frame(ctx, 0x300u);
    const uint32_t out = (work.r1.u32 + 0x100u) & ~0xFu;
    refii::mods::StoreU32(base, out, 0u);
    work.r3.u64 = item;
    work.r4.u64 = out;
    const bool found = Heap(item) && refii::mods::CallGuest(work, base, refii::guest::Address(0x823A1E18u)) &&
                       (work.r3.u32 & 0xFFu) != 0u;
    const uint32_t dyed = found ? refii::mods::LoadU32(base, out) : 0u;
    uint32_t flags = 0u;
    uint32_t colour1 = kUndyed;
    uint32_t bright1 = 0u;
    uint32_t colour2 = kUndyed;
    uint32_t bright2 = 0u;
    if (Heap(dyed)) {
      flags |= (Ask(ctx, base, 0x82608E40u, dyed, 0u, 0u) & 0xFFu) != 0u ? 1u : 0u;
      flags |= (Ask(ctx, base, 0x82608EC0u, dyed, 0u, 0u) & 0xFFu) != 0u ? 2u : 0u;
      colour1 = Colour(base, dyed + 4u);
      bright1 = refii::mods::LoadU32(base, dyed + 8u);
      colour2 = Colour(base, dyed + 12u);
      bright2 = refii::mods::LoadU32(base, dyed + 16u);
    }
    words.push_back(item);
    words.push_back(Heap(item) ? refii::mods::LoadU32(base, item + 4u) : 0u);
    words.push_back(flags);
    words.push_back(colour1);
    words.push_back(bright1);
    words.push_back(colour2);
    words.push_back(bright2);
  }
  refii_bridge_item_dyes_stated(owner, words.data(), static_cast<uint32_t>(items.size()));
}

}  // namespace refii::vfs
