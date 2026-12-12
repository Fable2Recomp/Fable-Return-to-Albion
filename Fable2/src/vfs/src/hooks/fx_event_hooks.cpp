#include <cmath>
#include <cstdint>
#include <cstring>
#include <vector>

#include <rex/ppc.h>

#include "core/guest_build.h"
#include "core/guest_memory.h"
#include "core/payload_bridge.h"

REX_EXTERN(__imp__rex_ParticleSystem_RegisterInstance);
REX_EXTERN(__imp__rex_ParticleSystem_Kill);
REX_EXTERN(__imp__rex_ParticleSystem_KillWithFadeOutFrames);
REX_EXTERN(__imp__rex_ParticleSystem_SetAlpha);
REX_EXTERN(__imp__rex_ParticleSystem_Flush);
REX_EXTERN(__imp__rex_ParticleSystem_RetirePass);
REX_EXTERN(__imp__rex_CSplineEntity_SetPoints);
REX_EXTERN(__imp__rex_CSplineParticleEmitter_SetBeamPoints);
REX_EXTERN(__imp__rex_CSplineParticleEmitter_vf26);
REX_EXTERN(__imp__rex_CECParticleEmitter_SetSpline);
REX_EXTERN(__imp__rex_CECParticleEmitter_CreateEffect);
REX_EXTERN(__imp__rex_CECParticleEmitter_SetEnabled);
REX_EXTERN(__imp__rex_CECParticleEmitter_AttachToEntity);
REX_EXTERN(__imp__rex_CParticleEmitter_SimulateAndWriteVB);
REX_EXTERN(__imp__rex_ParticleSubEmitter_Step);

namespace {

constexpr uint32_t kEntityRecordHashOffset = 0x1Cu;
constexpr uint32_t kRegistryBeginTu1 = 0x8349E480u;
constexpr uint32_t kRegistryEndTu1 = 0x8349E484u;

using refii::guestmem::LoadGuestF32;
using refii::guestmem::LoadGuestU32;
using refii::guestmem::LoadGuestU8;
using refii::guestmem::PlausibleGuest;

bool Plausible(uint32_t address) { return PlausibleGuest(address); }
uint32_t LoadU32(const uint8_t* base, uint32_t address) { return LoadGuestU32(base, address); }
uint8_t LoadU8(const uint8_t* base, uint32_t address) { return LoadGuestU8(base, address); }
float LoadF32(const uint8_t* base, uint32_t address) { return LoadGuestF32(base, address); }

void MatrixRowsToQuat(const float* m, float* out_quat, bool& out_identity) {
  // 3x3 row-major upper-left of 4x4 at element+0x20: rows (r0, r1, r2).
  const float r00 = m[0], r01 = m[1], r02 = m[2];
  const float r10 = m[4], r11 = m[5], r12 = m[6];
  const float r20 = m[8], r21 = m[9], r22 = m[10];
  out_identity = (r00 == 1.0f && r01 == 0.0f && r02 == 0.0f &&
                  r10 == 0.0f && r11 == 1.0f && r12 == 0.0f &&
                  r20 == 0.0f && r21 == 0.0f && r22 == 1.0f);
  if (out_identity) {
    out_quat[0] = 0.0f;
    out_quat[1] = 0.0f;
    out_quat[2] = 0.0f;
    out_quat[3] = 1.0f;
    return;
  }
  // Convert row-major vectors into quaternion matching WorldFeed RowsOf transpose convention.
  const float m00 = r00, m01 = r10, m02 = r20;
  const float m10 = r01, m11 = r11, m12 = r21;
  const float m20 = r02, m21 = r12, m22 = r22;
  const float trace = m00 + m11 + m22;
  float x, y, z, w;
  if (trace > 0.0f) {
    const float s = std::sqrt(trace + 1.0f) * 2.0f;
    w = 0.25f * s;
    x = (m21 - m12) / s;
    y = (m02 - m20) / s;
    z = (m10 - m01) / s;
  } else if (m00 > m11 && m00 > m22) {
    const float s = std::sqrt(std::max(1.0f + m00 - m11 - m22, 1e-6f)) * 2.0f;
    w = (m21 - m12) / s;
    x = 0.25f * s;
    y = (m01 + m10) / s;
    z = (m02 + m20) / s;
  } else if (m11 > m22) {
    const float s = std::sqrt(std::max(1.0f + m11 - m00 - m22, 1e-6f)) * 2.0f;
    w = (m02 - m20) / s;
    x = (m01 + m10) / s;
    y = 0.25f * s;
    z = (m12 + m21) / s;
  } else {
    const float s = std::sqrt(std::max(1.0f + m22 - m00 - m11, 1e-6f)) * 2.0f;
    w = (m10 - m01) / s;
    x = (m02 + m20) / s;
    y = (m12 + m21) / s;
    z = 0.25f * s;
  }
  out_quat[0] = x;
  out_quat[1] = y;
  out_quat[2] = z;
  out_quat[3] = w;
}

void PublishInitialRootTransform(const uint8_t* base, uint32_t instance) {
  const uint32_t begin = LoadU32(base, instance + 12u);
  const uint32_t end = LoadU32(base, instance + 16u);
  if (!Plausible(begin) || end <= begin || end - begin > 8u * 256u) {
    return;
  }
  const uint32_t element = LoadU32(base, begin);
  if (!Plausible(element)) {
    return;
  }
  float m[16];
  for (uint32_t i = 0u; i < 16u; ++i) {
    m[i] = LoadF32(base, element + 0x20u + i * 4u);
    if (!std::isfinite(m[i])) {
      return;
    }
  }
  const float pos[3] = {m[12], m[13], m[14]};
  if (pos[0] == 0.0f && pos[1] == 0.0f && pos[2] == 0.0f) {
    return;
  }
  float quat[4];
  bool identity = false;
  MatrixRowsToQuat(m, quat, identity);
  refii_bridge_fx_ev_transform_xyz(
      instance, pos, quat,
      REFII_FX_EVENT_FLAG_HAS_POS | REFII_FX_EVENT_FLAG_HAS_ORIENT |
          (identity ? REFII_FX_EVENT_FLAG_IDENTITY_ROT : 0u));
}

void PushSplineFromVector(const uint8_t* base, uint32_t handle, uint32_t emitter_id,
                          uint32_t vec_begin, uint32_t vec_end, uint32_t flags) {
  if (handle == 0u || !Plausible(vec_begin) || vec_end <= vec_begin ||
      ((vec_end - vec_begin) & 0xFu) != 0u) {
    return;
  }
  const uint32_t count = (vec_end - vec_begin) >> 4;
  if (count < 2u || count > REFII_STATED_FX_SPLINE_POINTS) {
    return;
  }
  static thread_local float pts[REFII_STATED_FX_SPLINE_POINTS * 3u];
  for (uint32_t i = 0u; i < count; ++i) {
    const uint32_t at = vec_begin + i * 16u;
    pts[i * 3u + 0u] = LoadF32(base, at + 0u);
    pts[i * 3u + 1u] = LoadF32(base, at + 4u);
    pts[i * 3u + 2u] = LoadF32(base, at + 8u);
    if (!std::isfinite(pts[i * 3u + 0u]) || !std::isfinite(pts[i * 3u + 1u]) ||
        !std::isfinite(pts[i * 3u + 2u])) {
      return;
    }
  }
  refii_bridge_fx_ev_spline_for_emitter(handle, emitter_id, pts, count, flags);
}

void ClearStoppedEmitterActiveCount(uint8_t* base, uint32_t emitter) {
  if (base == nullptr ||
      !((emitter >= 0x10000u && emitter < 0x84000000u) ||
        (emitter >= 0xA0000000u && emitter < 0xC0000000u)) ||
      (emitter & 3u) != 0u) {
    return;
  }
  auto copy_fn = refii_bridge_guarded_copy_fn();
  auto load32_be = [&](uint32_t addr, uint32_t* out) -> bool {
    uint32_t raw = 0u;
    if (copy_fn != nullptr) {
      if (!copy_fn(base, addr, &raw, sizeof(raw))) return false;
    } else {
      std::memcpy(&raw, base + addr, sizeof(raw));
    }
    *out = __builtin_bswap32(raw);
    return true;
  };
  uint32_t emitting = 0u;
  uint32_t active_particles = 0u;
  uint8_t dying = 0u;
  uint32_t age_bits = 0u;
  uint32_t fade_bits = 0u;
  if (load32_be(emitter + 196u, &emitting) && load32_be(emitter + 340u, &active_particles) &&
      active_particles != 0u) {
    if (copy_fn != nullptr ? copy_fn(base, emitter + 260u, &dying, sizeof(dying))
                           : (dying = base[emitter + 260u], true)) {
      bool stopped = (emitting == 0u);
      if (!stopped && dying != 0u && load32_be(emitter + 252u, &age_bits) &&
          load32_be(emitter + 264u, &fade_bits)) {
        float age = 0.0f;
        float fade = 0.0f;
        std::memcpy(&age, &age_bits, sizeof(age));
        std::memcpy(&fade, &fade_bits, sizeof(fade));
        stopped = age > fade;
      }
      if (stopped) {
        std::memset(base + emitter + 340u, 0, sizeof(uint32_t));
      }
    }
  }
}

void EmitEmitterAttach(const uint8_t* base, uint32_t emitter, uint32_t explicit_parent,
                       bool emit_entity_active, int32_t active) {
  if (!Plausible(emitter)) {
    return;
  }
  const uint32_t handle = LoadU32(base, emitter + 16u);
  const uint32_t owner = LoadU32(base, emitter + 4u);
  uint32_t attached = explicit_parent;
  if (attached == 0u) {
    const uint32_t box = LoadU32(base, emitter + 32u);
    attached = Plausible(box) ? LoadU32(base, box) : 0u;
    if (!Plausible(attached)) {
      attached = 0u;
    }
  }
  // Host-ownership contract: resolve the .save record hash from the attached host prop when present
  // (CECParticleAttacher children are synthetic Particle entities whose own record_hash is the
  // template 0xB41624EA, while `attached` holds the real host fixture record hash). Never suppress
  // handles permanently in C++ so static-to-dynamic promotion hands off cleanly without data loss.
  const uint32_t host_entity = (attached != 0u) ? attached : owner;
  const uint32_t host_record_hash =
      Plausible(host_entity) ? LoadU32(base, host_entity + kEntityRecordHashOffset) : 0u;
  if (emit_entity_active && host_record_hash != 0u && Plausible(host_entity)) {
    refii_bridge_fx_ev_entity_active(host_record_hash, host_entity, active);
  }
  if (handle != 0u && Plausible(owner)) {
    const uint32_t name_hash = LoadU32(base, handle + 4u);
    // Host-ownership contract: pass 0u, 0u here (matching Fable 3) so refii_bridge_fx_ev_attach
    // owns the attach state transition cleanly and emits REFII_FX_EVENT_ATTACH once.
    refii_bridge_fx_ev_create(handle, name_hash, 0u, 0u, REFII_FX_EVENT_FLAG_STARTED);
    refii_bridge_fx_ev_attach(handle, owner, attached, host_record_hash);
  }
}

uint32_t RegistrySpanCount(const uint8_t* base) {
  const uint32_t rbegin = LoadU32(base, refii::guest::Address(kRegistryBeginTu1));
  const uint32_t rend = LoadU32(base, refii::guest::Address(kRegistryEndTu1));
  if (!Plausible(rbegin) || rend < rbegin || ((rend - rbegin) % 28u) != 0u ||
      (rend - rbegin) > 28u * 4096u) {
    return 0u;
  }
  return (rend - rbegin) / 28u;
}

}  // namespace

REX_EXTERN(rex_ParticleSystem_RegisterInstance) {
  refii_bridge_ensure_alternate_signal_stack();
  const uint32_t ptr_pair = ctx.r3.u32;
  __imp__rex_ParticleSystem_RegisterInstance(ctx, base);
  if (refii_bridge_is_classic_renderer() != 0 || base == nullptr || !Plausible(ptr_pair)) {
    return;
  }
  const uint32_t instance = LoadU32(base, ptr_pair);
  if (!Plausible(instance)) {
    return;
  }
  const uint32_t name_hash = LoadU32(base, instance + 4u);
  refii_bridge_fx_ev_create(instance, name_hash, 0u, 0u, REFII_FX_EVENT_FLAG_STARTED);
  refii_bridge_fx_ev_mark_registered(instance);
  PublishInitialRootTransform(base, instance);
}

REX_EXTERN(rex_ParticleSystem_Kill) {
  refii_bridge_ensure_alternate_signal_stack();
  const uint32_t instance = ctx.r3.u32;
  __imp__rex_ParticleSystem_Kill(ctx, base);
  if (refii_bridge_is_classic_renderer() == 0 && instance != 0u) {
    refii_bridge_fx_ev_kill(instance);
  }
}

REX_EXTERN(rex_ParticleSystem_KillWithFadeOutFrames) {
  refii_bridge_ensure_alternate_signal_stack();
  const uint32_t instance = ctx.r3.u32;
  const int32_t frames = static_cast<int32_t>(ctx.r4.u32);
  __imp__rex_ParticleSystem_KillWithFadeOutFrames(ctx, base);
  if (refii_bridge_is_classic_renderer() == 0 && instance != 0u) {
    const float seconds = frames > 0 ? static_cast<float>(frames) / 30.0f : 0.0f;
    refii_bridge_fx_ev_fade(instance, seconds);
  }
}

REX_EXTERN(rex_ParticleSystem_SetAlpha) {
  refii_bridge_ensure_alternate_signal_stack();
  const uint32_t instance = ctx.r3.u32;
  const float alpha = static_cast<float>(ctx.f1.f64);
  __imp__rex_ParticleSystem_SetAlpha(ctx, base);
  if (refii_bridge_is_classic_renderer() == 0 && instance != 0u) {
    refii_bridge_fx_ev_alpha(instance, alpha);
  }
}

REX_EXTERN(rex_ParticleSystem_Flush) {
  refii_bridge_ensure_alternate_signal_stack();
  const uint32_t instance = ctx.r3.u32;
  __imp__rex_ParticleSystem_Flush(ctx, base);
  if (refii_bridge_is_classic_renderer() == 0 && instance != 0u) {
    refii_bridge_fx_ev_flush(instance);
  }
}

REX_EXTERN(rex_ParticleSystem_RetirePass) {
  refii_bridge_ensure_alternate_signal_stack();
  const bool modern = refii_bridge_is_classic_renderer() == 0 && base != nullptr;
  const uint32_t before = modern ? RegistrySpanCount(base) : 0u;
  __imp__rex_ParticleSystem_RetirePass(ctx, base);
  if (!modern) {
    return;
  }
  const uint32_t rbegin = LoadU32(base, refii::guest::Address(kRegistryBeginTu1));
  const uint32_t rend = LoadU32(base, refii::guest::Address(kRegistryEndTu1));
  if (!Plausible(rbegin) || rend < rbegin || ((rend - rbegin) % 28u) != 0u) {
    return;
  }
  const uint32_t after = (rend - rbegin) / 28u;
  if (after > 4096u) {
    return;
  }
  static thread_local std::vector<uint32_t> live_handles;
  static thread_local uint32_t last_reconcile_count = 0u;
  static thread_local uint32_t last_reconcile_hash = 0u;
  static thread_local uint32_t passes_since_reconcile = 0u;
  live_handles.clear();
  live_handles.reserve(after);
  uint32_t hash = 2166136261u;
  for (uint32_t i = 0u; i < after; ++i) {
    const uint32_t inst = LoadU32(base, rbegin + i * 28u);
    if (Plausible(inst)) {
      live_handles.push_back(inst);
      hash = (hash ^ inst) * 16777619u;
    }
  }
  if (after >= before && after == last_reconcile_count && hash == last_reconcile_hash &&
      ++passes_since_reconcile < 30u) {
    return;
  }
  last_reconcile_count = after;
  last_reconcile_hash = hash;
  passes_since_reconcile = 0u;
  refii_bridge_fx_ev_reconcile_live_handles(
      live_handles.data(), static_cast<uint32_t>(live_handles.size()));
}

REX_EXTERN(rex_CSplineEntity_SetPoints) {
  refii_bridge_ensure_alternate_signal_stack();
  const uint32_t spline_node = ctx.r3.u32;
  const uint32_t vec = ctx.r4.u32;
  __imp__rex_CSplineEntity_SetPoints(ctx, base);
  if (refii_bridge_is_classic_renderer() != 0 || base == nullptr || !Plausible(spline_node) ||
      !Plausible(vec)) {
    return;
  }
  const uint32_t handle = LoadU32(base, spline_node + 232u);
  const uint32_t vbegin = LoadU32(base, vec + 4u);
  const uint32_t vend = LoadU32(base, vec + 8u);
  PushSplineFromVector(base, handle, 0u, vbegin, vend, 0u);
}

REX_EXTERN(rex_CSplineParticleEmitter_SetBeamPoints) {
  refii_bridge_ensure_alternate_signal_stack();
  const uint32_t node = ctx.r3.u32;
  __imp__rex_CSplineParticleEmitter_SetBeamPoints(ctx, base);
  if (refii_bridge_is_classic_renderer() != 0 || base == nullptr || !Plausible(node)) {
    return;
  }
  const uint32_t handle = LoadU32(base, node + 232u);
  const uint32_t type_ptr = LoadU32(base, node + 208u);
  const uint32_t emitter_id = Plausible(type_ptr) ? LoadU32(base, type_ptr + 4u) : 0u;
  const uint32_t vbegin = LoadU32(base, node + 456u);
  const uint32_t vend = LoadU32(base, node + 460u);
  PushSplineFromVector(base, handle, emitter_id, vbegin, vend, REFII_FX_EVENT_FLAG_SPLINE_BEAM);
}

REX_EXTERN(rex_CSplineParticleEmitter_vf26) {
  refii_bridge_ensure_alternate_signal_stack();
  if (refii_bridge_is_classic_renderer() == 0) {
    ClearStoppedEmitterActiveCount(base, ctx.r3.u32);
    return;
  }
  __imp__rex_CSplineParticleEmitter_vf26(ctx, base);
}

REX_EXTERN(rex_CECParticleEmitter_SetSpline) {
  refii_bridge_ensure_alternate_signal_stack();
  const uint32_t emitter = ctx.r3.u32;
  __imp__rex_CECParticleEmitter_SetSpline(ctx, base);
  if (refii_bridge_is_classic_renderer() == 0 && base != nullptr) {
    EmitEmitterAttach(base, emitter, 0u, false, 1);
  }
}

REX_EXTERN(rex_CECParticleEmitter_CreateEffect) {
  refii_bridge_ensure_alternate_signal_stack();
  const uint32_t emitter = ctx.r3.u32;
  __imp__rex_CECParticleEmitter_CreateEffect(ctx, base);
  if (refii_bridge_is_classic_renderer() == 0 && base != nullptr) {
    EmitEmitterAttach(base, emitter, 0u, true, 1);
  }
}

REX_EXTERN(rex_CECParticleEmitter_SetEnabled) {
  refii_bridge_ensure_alternate_signal_stack();
  const uint32_t emitter = ctx.r3.u32;
  const uint32_t enable = static_cast<uint8_t>(ctx.r4.u32);
  const uint32_t handle_before =
      (base != nullptr && Plausible(emitter)) ? LoadU32(base, emitter + 16u) : 0u;
  __imp__rex_CECParticleEmitter_SetEnabled(ctx, base);
  if (refii_bridge_is_classic_renderer() != 0 || base == nullptr || !Plausible(emitter)) {
    return;
  }
  if (enable == 0u && handle_before != 0u) {
    refii_bridge_fx_ev_kill(handle_before);
  }
  EmitEmitterAttach(base, emitter, 0u, true, enable != 0u ? 1 : 0);
}

REX_EXTERN(rex_CECParticleEmitter_AttachToEntity) {
  refii_bridge_ensure_alternate_signal_stack();
  const uint32_t emitter = ctx.r3.u32;
  const uint32_t parent = ctx.r4.u32;
  __imp__rex_CECParticleEmitter_AttachToEntity(ctx, base);
  if (refii_bridge_is_classic_renderer() == 0 && base != nullptr) {
    EmitEmitterAttach(base, emitter, Plausible(parent) ? parent : 0u, false, 1);
  }
}

REX_EXTERN(rex_CParticleEmitter_SimulateAndWriteVB) {
  refii_bridge_ensure_alternate_signal_stack();
  if (refii_bridge_is_classic_renderer() == 0) {
    // When skipping simulation in Modern mode, stopped manual Mode 3 trails (e.g. killed weapon
    // swings) still have active particle count *(emitter + 340) > 0, preventing
    // NParticleSystem::CParticleEmitterInstance_vf6 / RetirePass from retiring them.
    ClearStoppedEmitterActiveCount(base, ctx.r3.u32);
    return;
  }
  __imp__rex_CParticleEmitter_SimulateAndWriteVB(ctx, base);
}

REX_EXTERN(rex_ParticleSubEmitter_Step) {
  refii_bridge_ensure_alternate_signal_stack();
  if (refii_bridge_is_classic_renderer() == 0 && base != nullptr && Plausible(ctx.r3.u32)) {
    std::memset(base + ctx.r3.u32 + 20u, 0, sizeof(uint32_t));
    ctx.r3.u64 = 0u;
    return;
  }
  __imp__rex_ParticleSubEmitter_Step(ctx, base);
}
