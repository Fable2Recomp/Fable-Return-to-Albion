#include <cstdint>
#include <cstring>

#include <rex/ppc.h>

#include "core/guest_build.h"
#include "core/payload_bridge.h"

REX_EXTERN(__imp__rex_lhClothSim_FrameDispatch);
REX_EXTERN(__imp__rex_lhSkinning_BuildGpuPalette);
REX_EXTERN(__imp__rex_lhSkeleton_FoldAndPublishPose);
REX_EXTERN(__imp__rex_CECGraphicAppearanceMorph_CommitSkeletalMorphs);

namespace {

constexpr uint32_t kCompEntityOffset = 4u;
constexpr uint32_t kComp6FoldedFlagOffset = 228u;
constexpr uint32_t kEntityMaskLowOffset = 0x24u;
constexpr uint32_t kEntityMaskMidOffset = 0x28u;
constexpr uint32_t kEntityFlagsOffset = 0x90u;
constexpr uint32_t kRagdollFlagMask = 0x8u;

bool PlausibleGuest(uint32_t address) { return address >= 0x10000u && address < 0xC0000000u; }

uint32_t LoadGuestU32(const uint8_t* base, uint32_t address) {
  uint32_t raw = 0u;
  std::memcpy(&raw, base + address, sizeof(raw));
  return __builtin_bswap32(raw);
}

uint8_t LoadGuestU8(const uint8_t* base, uint32_t address) { return base[address]; }

uint32_t FindEntityComponent(const uint8_t* base, uint32_t entity, uint32_t id) {
  if (!PlausibleGuest(entity) || id >= 256u) {
    return 0u;
  }
  const uint32_t present = LoadGuestU32(base, entity + kEntityMaskLowOffset + (id / 32u) * 4u);
  if (((present >> (id % 32u)) & 1u) == 0u) {
    return 0u;
  }
  const uint32_t pairs = LoadGuestU32(base, entity + 0x48u);
  const uint32_t pairs_end = LoadGuestU32(base, entity + 0x4Cu);
  if (!PlausibleGuest(pairs) || pairs_end < pairs || (pairs_end - pairs) > 8u * 512u) {
    return 0u;
  }
  const uint32_t accelerator = LoadGuestU32(base, entity + 0x8Cu);
  if (PlausibleGuest(accelerator)) {
    const uint32_t slot = LoadGuestU8(base, accelerator + id);
    const uint32_t at = pairs + 8u * slot;
    if (at + 8u <= pairs_end && LoadGuestU32(base, at) == id) {
      const uint32_t component = LoadGuestU32(base, at + 4u);
      return PlausibleGuest(component) ? component : 0u;
    }
  }
  for (uint32_t at = pairs; at + 8u <= pairs_end; at += 8u) {
    if (LoadGuestU32(base, at) == id) {
      const uint32_t component = LoadGuestU32(base, at + 4u);
      return PlausibleGuest(component) ? component : 0u;
    }
  }
  return 0u;
}

bool ShouldFoldPoseInModern(const uint8_t* base, uint32_t comp6) {
  const uint32_t entity = LoadGuestU32(base, comp6 + kCompEntityOffset);
  if (!PlausibleGuest(entity)) {
    return true;
  }
  if ((LoadGuestU8(base, entity + kEntityFlagsOffset) & kRagdollFlagMask) != 0u) {
    return true;
  }
  const uint32_t mask_low = LoadGuestU32(base, entity + kEntityMaskLowOffset);
  const uint32_t mask_mid = LoadGuestU32(base, entity + kEntityMaskMidOffset);
  constexpr uint32_t kComp22AttachmentBit = 1u << 22u;
  constexpr uint32_t kComp28WeaponBit = 1u << 28u;
  constexpr uint32_t kComp33PlayerSettingsBit = 1u << (33u - 32u);
  if ((mask_low & (kComp22AttachmentBit | kComp28WeaponBit)) != 0u ||
      (mask_mid & kComp33PlayerSettingsBit) != 0u) {
    return true;
  }
  // Keep targeting/active combat actors active (component 77 = 0x4D, bucket 2).
  const uint32_t mask_hi = LoadGuestU32(base, entity + 0x2Cu);
  constexpr uint32_t kComp77TargetingBit = 1u << (77u - 64u);
  if ((mask_hi & kComp77TargetingBit) != 0u) {
    return true;
  }
  const uint32_t comp3 = FindEntityComponent(base, entity, 3u);
  if (comp3 != 0u && LoadGuestU8(base, comp3 + 132u) != 0u) {
    return true;
  }
  return false;
}

}  // namespace

REX_EXTERN(rex_lhClothSim_FrameDispatch) {
  refii_bridge_ensure_alternate_signal_stack();
  if (refii_bridge_is_classic_renderer() == 0) {
    ctx.r3.u64 = 0u;
    return;
  }
  __imp__rex_lhClothSim_FrameDispatch(ctx, base);
}

REX_EXTERN(rex_lhSkinning_BuildGpuPalette) {
  refii_bridge_ensure_alternate_signal_stack();
  if (refii_bridge_is_classic_renderer() == 0) {
    ctx.r3.u64 = ctx.r3.u32;
    return;
  }
  __imp__rex_lhSkinning_BuildGpuPalette(ctx, base);
}

REX_EXTERN(rex_lhSkeleton_FoldAndPublishPose) {
  refii_bridge_ensure_alternate_signal_stack();
  const uint32_t comp6 = ctx.r3.u32;
  if (refii_bridge_is_classic_renderer() == 0 && base != nullptr && PlausibleGuest(comp6) &&
      !ShouldFoldPoseInModern(base, comp6)) {
    const_cast<uint8_t*>(base)[comp6 + kComp6FoldedFlagOffset] = 1u;
    return;
  }
  __imp__rex_lhSkeleton_FoldAndPublishPose(ctx, base);
}

REX_EXTERN(rex_CECGraphicAppearanceMorph_CommitSkeletalMorphs) {
  refii_bridge_ensure_alternate_signal_stack();
  const uint32_t morph = ctx.r3.u32;
  __imp__rex_CECGraphicAppearanceMorph_CommitSkeletalMorphs(ctx, base);
  if (base != nullptr && PlausibleGuest(morph)) {
    const uint32_t entity = LoadGuestU32(base, morph + kCompEntityOffset);
    if (PlausibleGuest(entity)) {
      refii_bridge_morph_touch(entity);
    }
  }
}
