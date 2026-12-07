// THE POSE PUBLISH. `sub_821FF010(comp6)` (disc `sub_821FEF30`) allocates a fresh block into the
// holder at comp6+0x24 (`sub_821F5C18`), XMemCpy's comp6+0x30 into the block's buffer (block+0x10)
// for (skel+0x30 - skel+0x2C) >> 3 bones of 48 bytes, skel = comp6+0x94, then writes the
// attachment override (comp6+0x3C/+0x40) into that copy (0x821FF010..0x821FF11C, disc
// 0x821FEF30..0x821FF03C). The block is never written again. On return the block it built is
// stated for the entity comp6+4, tagged with block+8.
#include <cstdint>
#include <cstring>

#include <rex/ppc.h>

#include "core/payload_bridge.h"
#include "core/stated_pose_bridge.h"

REX_EXTERN(__imp__rex_lhSkeleton_PublishPoseBlock);

namespace {

constexpr uint32_t kMaxBones = 256u;

bool PlausibleGuest(uint32_t address) { return address >= 0x10000u && address < 0xC0000000u; }

uint32_t LoadGuestU32(const uint8_t* base, uint32_t address) {
  uint32_t raw = 0u;
  std::memcpy(&raw, base + address, sizeof(raw));
  return __builtin_bswap32(raw);
}

}  // namespace

REX_EXTERN(rex_lhSkeleton_PublishPoseBlock) {
  refii_bridge_ensure_alternate_signal_stack();
  const uint32_t comp6 = ctx.r3.u32;
  __imp__rex_lhSkeleton_PublishPoseBlock(ctx, base);
  if (base == nullptr || !PlausibleGuest(comp6)) {
    return;
  }
  const uint32_t entity = LoadGuestU32(base, comp6 + 4u);
  const uint32_t holder = LoadGuestU32(base, comp6 + 0x24u);
  const uint32_t skeleton = LoadGuestU32(base, comp6 + 0x94u);
  if (!PlausibleGuest(entity) || !PlausibleGuest(holder) || !PlausibleGuest(skeleton)) {
    return;
  }
  const uint32_t block = LoadGuestU32(base, holder);
  if (!PlausibleGuest(block)) {
    return;
  }
  const uint32_t buffer = LoadGuestU32(base, block + 0x10u);
  const uint32_t table_begin = LoadGuestU32(base, skeleton + 0x2Cu);
  const uint32_t table_finish = LoadGuestU32(base, skeleton + 0x30u);
  if (!PlausibleGuest(buffer) || table_finish <= table_begin) {
    return;
  }
  uint32_t bones = (table_finish - table_begin) >> 3;
  if (bones > kMaxBones) {
    bones = kMaxBones;
  }
  refii_bridge_pose_published(entity, block, LoadGuestU32(base, block + 8u), base + buffer, bones);
}
