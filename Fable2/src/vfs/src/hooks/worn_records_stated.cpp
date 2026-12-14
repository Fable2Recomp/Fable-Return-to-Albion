// WHAT AN ENTITY WEARS, ITS DYES AND ITS GENDER, STATED WHERE THE GUEST DRESSES THE BODY.
//
// The worn records live in the appearance-modifier component (id 15): a vector at +0x10..+0x14 of
// 24-byte records, +0 the item instance (its record handle at +4), owner entity at +4. Two calls
// consume the whole vector:
//
// - the part commit `sub_8217EDE0` (disc `sub_8217E6D0`, r3 = component 15), the only callee of
//   RebuildParts that takes it (TU1 0x8217FDCC, disc 0x8217F6BC), walks every record
//   (`lwz r11,0x10(r16)` / `lwz r3,0x14(r16)` TU1 0x8217EF88/0x8217EF90, disc 0x8217E878/0x8217E880;
//   `addi r29,r29,0x18`). The draw virtual runs RebuildParts before every texture rebuild
//   (`bl lhGraphicAppearanceMorph_RebuildParts` 0x8220DEFC, disc 0x8220E034), so the dyes read here
//   are the ones the same pass composites;
// - the static-mesh draw's loop (TU1 0x8222A2DC..0x8222A34C, disc 0x8222A3DC..) hands each record,
//   from the first (`lwz r31,0x10(r29)`), to the hider `sub_824C13A8` (disc `sub_82571FC0`) with
//   r3 = component 15, r4 = the record. The commit calls the same hider only for records with a model.
//
// The gender is the hider's own load: `lwz r11,0xC(r10)` / `cmpwi cr6,r11,1` (TU1 0x824C152C/0x824C1530,
// disc 0x82572144/0x82572148), r10 component 12 of the owner `lwz r11,4(r30)` (0x824C1410, disc
// 0x82572028), 1 female.
//
// A record's dye is its type-2 instance record — the extras vector at item+28..+32, stride 8, matched
// by the vtable `CInventoryInstanceDataDyed` 0x820C7E58 (disc 0x820C721C): +4 Colour1 (bytes blue,
// green, red, alpha), +8 Brightness1, +12 Colour2, +16 Brightness2. A slot is dyed when its brightness
// is not 0.0 or its colour is not `dword_8331B158` (opaque black, what the scrub restores).

#include <algorithm>
#include <cstdint>

#include "vfs_hooks_private.h"
#include "core/guest_build.h"
#include "core/guest_state.h"
#include "core/payload_bridge_fable2.h"
#include "hooks/ppc_externs.h"

PPC_EXTERN_FUNC(__imp__rex_lhAppearanceModifiers_BuildParts);
PPC_EXTERN_FUNC(__imp__rex_lhAppearanceModifiers_HideWornItem);

extern "C" uint8_t* RefiiGuestBase(void);

namespace {

constexpr uint32_t kOwner = 0x04u;
constexpr uint32_t kWornBegin = 0x10u;
constexpr uint32_t kWornEnd = 0x14u;
constexpr uint32_t kOpenByte = 0x3Du;
constexpr uint32_t kRecordBytes = 24u;
constexpr uint32_t kMaxItems = 256u;
constexpr uint32_t kWornWords = REFII_WORN_RECORD_WORDS;
constexpr uint32_t kMaxExtras = 16u;
constexpr uint32_t kUndyed = 0xFF000000u;  // `dword_8331B158` bytes 00 00 00 FF, packed low byte first

thread_local bool t_in_commit = false;

bool Plausible(uint32_t address) { return address >= 0x10000u && address < 0xC0000000u; }

uint32_t Colour(uint8_t* base, uint32_t at) {
  return static_cast<uint32_t>(refii::vfs::LoadGuestU8(base, at)) |
         (static_cast<uint32_t>(refii::vfs::LoadGuestU8(base, at + 1u)) << 8) |
         (static_cast<uint32_t>(refii::vfs::LoadGuestU8(base, at + 2u)) << 16) |
         (static_cast<uint32_t>(refii::vfs::LoadGuestU8(base, at + 3u)) << 24);
}

/// The component's whole worn vector, as the call about to consume it sees it.
void StateWorn(uint8_t* base, uint32_t component) {
  if (base == nullptr || !Plausible(component)) {
    return;
  }
  const uint32_t entity = refii::vfs::LoadGuestU32(base, component + kOwner);
  const uint32_t begin = refii::vfs::LoadGuestU32(base, component + kWornBegin);
  const uint32_t end = refii::vfs::LoadGuestU32(base, component + kWornEnd);
  if (!Plausible(entity) || (begin != end && (!Plausible(begin) || end < begin)) ||
      ((end - begin) % kRecordBytes) != 0u || (end - begin) / kRecordBytes > kMaxItems) {
    return;
  }
  const uint32_t open = refii::vfs::LoadGuestU8(base, component + kOpenByte) != 0u ? 1u : 0u;
  const uint32_t dyed_vtable = refii::guest::Address(0x820C7E58u);
  uint32_t words[kMaxItems * kWornWords];
  uint32_t items = 0u;
  for (uint32_t at = begin; at < end; at += kRecordBytes) {
    const uint32_t item = refii::vfs::LoadGuestU32(base, at);
    if (!Plausible(item)) {
      continue;
    }
    const uint32_t hash = refii::vfs::LoadGuestU32(base, item + 4u);
    if (hash == 0u) {
      continue;
    }
    uint32_t dye = 0u;
    const uint32_t extras = refii::vfs::LoadGuestU32(base, item + 28u);
    const uint32_t extras_end = refii::vfs::LoadGuestU32(base, item + 32u);
    if (Plausible(extras) && extras_end >= extras) {
      const uint32_t count = std::min((extras_end - extras) >> 3, kMaxExtras);
      for (uint32_t i = 0u; i < count && dye == 0u; ++i) {
        const uint32_t record = refii::vfs::LoadGuestU32(base, extras + 8u * i);
        if (Plausible(record) && refii::vfs::LoadGuestU32(base, record) == dyed_vtable) {
          dye = record;
        }
      }
    }
    uint32_t flags = 0u;
    uint32_t colour1 = kUndyed;
    uint32_t colour2 = kUndyed;
    uint32_t bright1 = 0u;
    uint32_t bright2 = 0u;
    if (dye != 0u) {
      colour1 = Colour(base, dye + 4u);
      bright1 = refii::vfs::LoadGuestU32(base, dye + 8u);
      colour2 = Colour(base, dye + 12u);
      bright2 = refii::vfs::LoadGuestU32(base, dye + 16u);
      // A float compare with 0.0: +0 and -0 are both undyed.
      if ((bright1 & 0x7FFFFFFFu) != 0u || colour1 != kUndyed) flags |= 1u;
      if ((bright2 & 0x7FFFFFFFu) != 0u || colour2 != kUndyed) flags |= 2u;
    }
    uint32_t* out = words + items * kWornWords;
    out[0] = hash;
    out[1] = open;
    out[2] = flags;
    out[3] = colour1;
    out[4] = bright1;
    out[5] = colour2;
    out[6] = bright2;
    ++items;
  }
  refii_bridge_worn_records_stated(entity, words, items);
}

}  // namespace

REX_EXTERN(rex_lhAppearanceModifiers_BuildParts) {
  REX_FUNC_PROLOGUE();
  StateWorn(base, ctx.r3.u32);
  const bool outer = t_in_commit;
  t_in_commit = true;
  __imp__rex_lhAppearanceModifiers_BuildParts(ctx, base);
  t_in_commit = outer;
}

REX_EXTERN(rex_lhAppearanceModifiers_HideWornItem) {
  REX_FUNC_PROLOGUE();
  const uint32_t component = ctx.r3.u32;
  if (!t_in_commit && Plausible(component) &&
      ctx.r4.u32 == refii::vfs::LoadGuestU32(base, component + kWornBegin)) {
    StateWorn(base, component);
  }
  __imp__rex_lhAppearanceModifiers_HideWornItem(ctx, base);
}

// The hider's gender test: before `cmpwi cr6,r11,1`, r11 the owner's CECGender +0xC, r30 component 15.
void RefiiWornHiderGender(PPCRegister& r11, PPCRegister& r30) {
  if (uint8_t* base = RefiiGuestBase()) {
    const uint32_t entity = refii::vfs::LoadGuestU32(base, r30.u32 + kOwner);
    if (Plausible(entity)) {
      refii_bridge_gender_stated(entity, r11.u32);
    }
  }
}
