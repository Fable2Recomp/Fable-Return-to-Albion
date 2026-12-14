// AN ENTITY'S SCARS, STATED BY THE PASS THAT PAINTS THEM.
//
// The scar pass `sub_825B8420` (disc `sub_8246AB70`, identical bodies), called once per texture rebuild
// by the draw virtual (`bl sub_825B8420` 0x8220F938, disc 0x8220FA70), takes r30 = the morph component
// (owner entity `lwz r11,4(r30)` 0x825B8470, disc 0x8246ABC0), finds its CECMorph (component 116) in
// r10, and walks its scar vector: `lwz r11,0x1C(r10)` / `lwz r9,0x18(r10)` (TU1 0x825B8588/0x825B8590,
// disc 0x8246ACD8/0x8246ACE0), 12-byte records the save names in `CECMorph_vf9` — +0 BodyArea (a mask),
// +4 TextureMorphRecordID, +8 Permanent (byte). The midasm sits before the first of those loads, so an
// empty vector is stated too.

#include <cstdint>

#include "vfs_hooks_private.h"
#include "core/guest_state.h"
#include "core/payload_bridge_fable2.h"

extern "C" uint8_t* RefiiGuestBase(void);

namespace {

constexpr uint32_t kRecordBytes = 12u;
constexpr uint32_t kMaxScars = 64u;

bool Plausible(uint32_t address) { return address >= 0x10000u && address < 0xC0000000u; }

}  // namespace

// Before `lwz r11,0x1C(r10)`: r10 the CECMorph, r30 the morph component.
void RefiiScarPassRecords(PPCRegister& r10, PPCRegister& r30) {
  uint8_t* base = RefiiGuestBase();
  if (base == nullptr || !Plausible(r10.u32) || !Plausible(r30.u32)) {
    return;
  }
  const uint32_t entity = refii::vfs::LoadGuestU32(base, r30.u32 + 4u);
  const uint32_t begin = refii::vfs::LoadGuestU32(base, r10.u32 + 0x18u);
  const uint32_t end = refii::vfs::LoadGuestU32(base, r10.u32 + 0x1Cu);
  if (!Plausible(entity) || (begin != end && (!Plausible(begin) || end < begin)) ||
      ((end - begin) % kRecordBytes) != 0u || (end - begin) / kRecordBytes > kMaxScars) {
    return;
  }
  uint32_t words[kMaxScars * 3u];
  uint32_t scars = 0u;
  for (uint32_t at = begin; at < end; at += kRecordBytes) {
    words[scars * 3u] = refii::vfs::LoadGuestU32(base, at);
    words[scars * 3u + 1u] = refii::vfs::LoadGuestU32(base, at + 4u);
    words[scars * 3u + 2u] = refii::vfs::LoadGuestU8(base, at + 8u) != 0u ? 1u : 0u;
    ++scars;
  }
  refii_bridge_scars_stated(entity, words, scars);
}
