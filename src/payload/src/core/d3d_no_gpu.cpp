// refii — unified no-GPU D3D ring init latch, synchronous InsertCallback completion, and Bink
// software decode skip while Godot plays the movie natively.

#include <cstdint>

#include <rex/logging.h>
#include <rex/ppc.h>

#include "core/payload_bridge.h"
#include "core/rex_payload_bridge.h"

REX_EXTERN(__imp__rex_D3DDevice_InitializeRingBuffer);
REX_EXTERN(__imp__rex_D3DDevice_InsertCallback);
REX_EXTERN(__imp__rex_ExpandBink);

namespace {

constexpr uint32_t kDeviceNoGpuByte = 0x2ABDu;
constexpr uint8_t kDeviceNoGpuBit = 0x02u;

}  // namespace

REX_EXTERN(rex_D3DDevice_InitializeRingBuffer) {
  const uint32_t device = ctx.r3.u32;
  __imp__rex_D3DDevice_InitializeRingBuffer(ctx, base);

  // The ring is initialised more than once per boot (device create, its resize, the first frame's
  // resize). The latch is set on every call and logged once, when it is first set.
  if (device != 0u) {
    const uint8_t before = base[device + kDeviceNoGpuByte];
    base[device + kDeviceNoGpuByte] = static_cast<uint8_t>(before | kDeviceNoGpuBit);
    if ((before & kDeviceNoGpuBit) != 0u) {
      return;
    }
    REXLOG_INFO("Refii boot: no-GPU latch armed after ring-buffer init (device=0x{:08X}, 0x{:02X} -> 0x{:02X})",
                device, before, before | kDeviceNoGpuBit);
  }
}

REX_EXTERN(rex_D3DDevice_InsertCallback) {
  const uint32_t device = ctx.r3.u32;
  uint32_t flags = ctx.r5.u32;
  const uint32_t callback = ctx.r6.u32;
  const uint32_t data = ctx.r7.u32;
  __imp__rex_D3DDevice_InsertCallback(ctx, base);

  if (device == 0u || (base[device + kDeviceNoGpuByte] & kDeviceNoGpuBit) == 0u) {
    return;
  }

  if ((flags & 6u) == 0u) {
    flags |= 6u;
  }

  if ((flags & 2u) == 0u || callback == 0u) {
    return;
  }

  if (refii_bridge_rex_has_function(callback) == 0) {
    REXLOG_WARN("Refii device: stream callback 0x{:08X} is not a known function; not run", callback);
    return;
  }

  PPCContext work = ctx;
  work.r3.u64 = data;
  using GuestFn = void (*)(PPCContext&, uint8_t*);
  reinterpret_cast<GuestFn>(refii_bridge_rex_resolve_indirect_function(callback))(work, base);
}

REX_EXTERN(rex_ExpandBink) {
  if (refii_bridge_movie_state() != 0) {
    ctx.r3.u64 = 0u;
    return;
  }
  __imp__rex_ExpandBink(ctx, base);
}
