// THE RIG VIEW GATE. `sub_822142E8(comp3, f1 radius, r5)` (disc `sub_82214420`) answers whether
// an entity is in view. Its first test returns 1 when comp3+0xCA (`SetAsAlwaysInView`) is set
// (0x82214308, disc 0x82214440), before any side effect. While `f2_keep_animated_in_view` is on,
// a component with a positive radius at comp3+0x28 takes that same branch here.
//
// The per-frame rig loop `sub_8220D1B8` (disc `sub_8220D2F0`) consumes the answer at
// `mr r29,r3` 0x8220D4A8 (disc 0x8220D5E0), r27 the entity (comp3 = r26 came from its
// component table, `lwz r11,0x8C(r27)` / `lwz r11,0x48(r27)`), and evaluates the rig only on 1.
// The midasm there states the answer per entity for the classic pose gate.
#include <cmath>
#include <cstdint>
#include <cstring>

#include <rex/ppc.h>

#include "core/payload_bridge.h"
#include "core/stated_pose_bridge.h"

REX_EXTERN(__imp__rex_lhVisibility_RigInView);

bool RefiiPoseGateKeepsAnimated(const uint8_t* base, uint32_t comp3) {
  if (refii_bridge_keep_animated_in_view() == 0 || base == nullptr || comp3 < 0x10000u ||
      comp3 >= 0xC0000000u) {
    return false;
  }
  uint32_t radius_bits = 0u;
  std::memcpy(&radius_bits, base + comp3 + 0x28u, sizeof(radius_bits));
  radius_bits = __builtin_bswap32(radius_bits);
  float radius = 0.0f;
  std::memcpy(&radius, &radius_bits, sizeof(radius));
  return radius > 0.0f && std::isfinite(radius);
}

REX_EXTERN(rex_lhVisibility_RigInView) {
  refii_bridge_ensure_alternate_signal_stack();
  if (RefiiPoseGateKeepsAnimated(base, ctx.r3.u32)) {
    ctx.r3.u64 = 1u;
    return;
  }
  __imp__rex_lhVisibility_RigInView(ctx, base);
}

// Midasm before `mr r29,r3` 0x8220D4A8 (disc 0x8220D5E0): r3 the gate's answer, r27 the entity.
void RefiiPoseGateAnswered(PPCRegister& r3, PPCRegister& r27) {
  refii_bridge_pose_gate_stated(r27.u32, r3.u32 & 0xFFu);
}
