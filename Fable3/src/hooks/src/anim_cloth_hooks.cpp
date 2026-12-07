#include <atomic>
#include <cstdint>
#include <cstring>

#include <rex/logging.h>
#include <rex/ppc.h>

#include "core/payload_bridge.h"
#include "../../vfs/include/core/fable3_entity_walk.h"
#include "../../vfs/include/fable3_guest_build.h"

REX_EXTERN(__imp__rex_lhSkeleton_PublishPose);
REX_EXTERN(__imp__rex_lhSkinning_BuildGpuPalette);

namespace {

constexpr uint32_t kPlayerComponent = 37u;
constexpr uint32_t kCreatureComponent = 24u;
const refii::guest::Addr kRagdollVtable{0x82006D00u};
const refii::guest::Addr kPhysicsProxyGetter{0x82EAA858u};

bool PlausibleGuest(uint32_t address) { return address >= 0x10000u && address < 0xC0000000u; }

uint32_t LoadGuestU32(const uint8_t* base, uint32_t address) {
  uint32_t value = 0u;
  std::memcpy(&value, base + address, sizeof(value));
  return __builtin_bswap32(value);
}

bool PhysicsOwnsPose(const uint8_t* base, uint32_t placement) {
  if (!PlausibleGuest(placement)) {
    return false;
  }
  const uint32_t vtable = LoadGuestU32(base, placement);
  if (!PlausibleGuest(vtable) || LoadGuestU32(base, vtable + 0x70u) != kPhysicsProxyGetter) {
    return false;
  }
  const uint32_t proxy = LoadGuestU32(base, placement + 0x20u);
  if (!PlausibleGuest(proxy)) {
    return false;
  }
  const uint32_t begin = LoadGuestU32(base, proxy + 4u);
  const uint32_t end = LoadGuestU32(base, proxy + 8u);
  if (!PlausibleGuest(begin) || end < begin || (end - begin) > 8u * 64u) {
    return false;
  }
  const uint32_t ragdoll_vt = static_cast<uint32_t>(kRagdollVtable);
  for (uint32_t at = begin; at + 8u <= end; at += 8u) {
    const uint32_t object = LoadGuestU32(base, at);
    if (!PlausibleGuest(object) || LoadGuestU32(base, object) != ragdoll_vt) {
      continue;
    }
    const uint32_t mode = LoadGuestU32(base, object + 0x40u);
    if (base[object + 0x44u] != 0u && (mode == 3u || mode == 4u)) {
      return true;
    }
  }
  return false;
}

bool ShouldPublishPoseInModern(const uint8_t* base, uint32_t comp6) {
  const uint32_t holder = LoadGuestU32(base, comp6 + 0x1Cu);
  const uint32_t existing_block = PlausibleGuest(holder) ? LoadGuestU32(base, holder) : 0u;
  if (existing_block == 0u) {
    return true;
  }
  if (LoadGuestU32(base, comp6 + 0x44u) != 0xFFFFFFFFu) {
    return true;
  }
  const uint32_t entity = LoadGuestU32(base, comp6 + 4u);
  if (!PlausibleGuest(entity)) {
    return true;
  }
  const refii::hostcore::GuestMemoryView view{base, refii_bridge_guarded_copy_fn()};
  const refii::fable3::walk::EntityFields fields(view, entity);
  const refii::fable3::walk::ComponentPairs components(view, fields, entity);
  if (components.Find(kCreatureComponent) == 0u) {
    return true;
  }
  if (components.Find(kPlayerComponent) != 0u) {
    return true;
  }
  if (PhysicsOwnsPose(base, fields.Word(0x80u))) {
    return true;
  }
  const uint32_t comp3 = components.Find(3u);
  if (comp3 != 0u) {
    if (base[comp3 + 234u] != 0u || base[comp3 + 235u] != 0u) {
      return true;
    }
    const refii::fable3::walk::RenderableFields look(view, comp3);
    if (refii::fable3::walk::HighlightWord(look) != 0x000000FFu) {
      return true;
    }
  }
  return false;
}

}  // namespace

// rex_lhClothSim_FrameDispatch lives in src/payload/src/core/cloth_hooks.cpp.

// sub_822291C0 (disc 0x8222A428): (primitive, mesh, f1 blend, palette vector) -> bool. Builds the
// GPU skin palette (one 3x4 matrix, 48 bytes, per bone) into the vector and writes nothing else;
// Fable 2's lhSkinning_BuildGpuPalette 0x8222E2B8 with its lerp, quaternion-to-matrix and parent
// concat inlined. Callers:
//   anim-mesh primitive slot 21 0x82CC8720 (disc 0x82C948F8): `beq` on 0 at 0x82CC8A40 (disc
//     0x82C94C18) skips the per-view stamps (+0x3BC + view*0x54, +0x490, +0x494) and the vertex
//     buffer upload sub_82CC7E78 (disc 0x82C94050);
//   cloth path 0x82260D00 (disc 0x822621F0), under the cloth dispatch and cloth-item creation;
//     the result is not read.
// Modern: Godot skins from the published pose, so 0 drops the build and the upload.
REX_EXTERN(rex_lhSkinning_BuildGpuPalette) {
  refii_bridge_ensure_alternate_signal_stack();
  if (refii_bridge_is_classic_renderer() == 0) {
    static std::atomic<bool> logged{false};
    if (!logged.exchange(true, std::memory_order_relaxed)) {
      REXLOG_INFO("[anim] skin palette build skipped (Modern)");
    }
    ctx.r3.u64 = 0u;
    return;
  }
  __imp__rex_lhSkinning_BuildGpuPalette(ctx, base);
}

REX_EXTERN(rex_lhSkeleton_PublishPose) {
  const uint32_t comp6 = ctx.r3.u32;
  if (refii_bridge_is_classic_renderer() == 0 && base != nullptr && PlausibleGuest(comp6) &&
      !ShouldPublishPoseInModern(base, comp6)) {
    ctx.r3.u64 = 0u;
    return;
  }
  __imp__rex_lhSkeleton_PublishPose(ctx, base);
}
