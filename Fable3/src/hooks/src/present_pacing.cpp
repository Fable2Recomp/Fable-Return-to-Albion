// refii - Fable 3's present, paced to the vblank the null device does not have.
//
// On hardware every swap waited for its vblank; with no GPU the 3D Engine thread (sub_822E17B8)
// presents as fast as it can loop, measured ~1,300 presents a second into nothing. The guest
// states its own rate: its frame clock sub_82D7D048 advances by dword_8334FB74 / flt_8334FB78
// per present (presentation interval 2 over 60.0 Hz, read live 2026-10-30) — 30 Hz.
//
// THE STATEMENT. Both are written once, by the video setup sub_82D7C7E0 (disc sub_82D4A190), their one
// writer: `stfs f0,flt_8334FB78` 0x82D7C984 (the mode's refresh, XGetVideoMode's +0x14) and
// `stw r11,dword_8334FB74` 0x82D7C9B8 (sub_82D7C9E8's answer); disc 0x82D4A334 / 0x82D4A368. The setup
// has one exit (`li r3,1` 0x82D7C9D8 / 0x82D4A388), so the period is taken as it returns.
//
// THE SITE. The engine loop holds its lock (the critical section at the thread's argument)
// across the frame sub_822E1978 and releases it at 0x822E1924, then calls slot 3 of the app
// object (*dword_835A76A8, vtable 0x82002548) at 0x822E193C before re-entering at 0x822E1868.
// That call is sub_82D64560, an idle wait on the app's flags; it is the only point in the loop
// where the lock is free, so the frame's pacing sleep lives here and every waiter gets the
// whole period to take the lock — the same seam as Fable 2's rex_lhApp_IdleWaitForFlags.

#include <atomic>
#include <chrono>
#include <cstdint>
#include <cstring>

#include <rex/ppc.h>

#include "core/precise_sleep.h"
#include "../../vfs/include/fable3_guest_build.h"

REX_EXTERN(__imp__rex_App_IdleWaitForFlags);
REX_EXTERN(__imp__rex_Video_SetPresentTiming);

namespace {

const refii::guest::Addr kEngineLoopReturn{0x822E1940u};
const refii::guest::Addr kPresentInterval{0x8334FB74u};
const refii::guest::Addr kRefreshHz{0x8334FB78u};

uint32_t LoadGuestU32(const uint8_t* base, uint32_t address) {
  uint32_t value = 0;
  std::memcpy(&value, base + address, sizeof(value));
  return __builtin_bswap32(value);
}

/// One present period as the video setup stated it, in steady_clock ticks; zero until it has.
std::atomic<int64_t> g_period{0};

/// The period the setup's two stores give, or zero for none.
std::chrono::steady_clock::duration StatedPeriod(const uint8_t* base) {
  const int32_t interval = static_cast<int32_t>(LoadGuestU32(base, kPresentInterval));
  const uint32_t bits = LoadGuestU32(base, kRefreshHz);
  float refresh = 0.0f;
  std::memcpy(&refresh, &bits, sizeof(refresh));
  if (interval <= 0 || !(refresh > 0.0f)) {
    return std::chrono::steady_clock::duration::zero();
  }
  return std::chrono::duration_cast<std::chrono::steady_clock::duration>(
      std::chrono::duration<double>(static_cast<double>(interval) / refresh));
}

void PacePresent() {
  const std::chrono::steady_clock::duration period{g_period.load(std::memory_order_relaxed)};
  if (period == std::chrono::steady_clock::duration::zero()) {
    return;
  }

  static std::chrono::steady_clock::time_point next{};
  const auto now = std::chrono::steady_clock::now();
  if (next < now - period) {
    next = now;  // fell behind (a load, a stall): resume from now rather than catch up
  }

  if (next > now) {
    refii::PreciseSleepUntil(next);
  }

  next += period;
}

}  // namespace

REX_EXTERN(rex_App_IdleWaitForFlags) {
  const uint32_t caller = ctx.lr;
  __imp__rex_App_IdleWaitForFlags(ctx, base);
  if (caller == kEngineLoopReturn) {
    PacePresent();
  }
}

// (video parameters): the present interval and refresh, stored as it returns.
REX_EXTERN(rex_Video_SetPresentTiming) {
  __imp__rex_Video_SetPresentTiming(ctx, base);
  g_period.store(StatedPeriod(base).count(), std::memory_order_relaxed);
}
