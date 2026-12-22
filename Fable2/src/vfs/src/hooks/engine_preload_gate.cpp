// THE PRELOAD GATE. `Lua_Debug_IsEnginePreLoading(engine)` (TU1 0x82387B38 / disc 0x8236BCD8),
// bound to Lua as "IsEnginePreLoading", answers whether the 3D Engine is still preloading. Under
// the engine's lock (`lhScopedLock_Acquire` on engine+0x38) it answers 0 only when both hold:
//   the render clock has passed the render deadline  `lfd f0,0x98(r31)` / `lfd f13,0xB0(r31)` /
//                                                     `fcmpu` / `ble` -> 1 (0x82387B5C..68,
//                                                     disc 0x8236BCFC..08)
//   the streaming byte is clear                       `lbz r11,0x258(r31)` / `bne` -> 1
//                                                     (0x82387B6C / 0x8236BD0C)
// Its askers: CmdLevelChange_Update state 7 (0x823D65D0 / 0x8245DBB0), CmdLoadSaveGame_Update
// (0x823D79E0 / 0x8245EFC0), and the spin WaitForEngineToPreLoad (0x82387CFC / 0x8236BE9C).
//
// Godot renders, so the deadline (stamped by lhRenderer_SetRenderDeadline) gates nothing: the
// answer is the guest's own with that comparison taken out. A 1 with engine+0x258 clear can only
// have come from the deadline, and becomes 0. While the host builds the region the answer is 1,
// which holds the guest in its own loading screen (Fable 3's rex_Engine_IsPreLoading, the same).
// It is also 1 until a host on another thread has looked for the load since the ask
// (core/world_look_gate.h): state 7 asks once, and the 0 of a busy host lost the hold.
#include <atomic>
#include <chrono>
#include <cstdint>

#include "vfs_hooks_private.h"
#include "core/guest_state.h"
#include "core/payload_bridge.h"

PPC_EXTERN_FUNC(__imp__rex_lhRenderer_IsEnginePreLoading);

namespace {

constexpr uint32_t kStreamingBusy = 0x258u;

// One wait = asks answered 1 until the first 0. Logged when it ends, so a run can time each load.
std::atomic<int64_t> g_wait_since_ns{0};
std::atomic<int64_t> g_host_held_since_ns{0};
std::atomic<uint32_t> g_wait_asks{0u};
std::atomic<uint32_t> g_unheld_logged{0u};
constexpr uint32_t kUnheldLogCap = 64u;

int64_t NowNs() {
  return std::chrono::duration_cast<std::chrono::nanoseconds>(
             std::chrono::steady_clock::now().time_since_epoch())
      .count();
}

}  // namespace

REX_EXTERN(rex_lhRenderer_IsEnginePreLoading) {
  REX_FUNC_PROLOGUE();
  const uint32_t engine = ctx.r3.u32;
  __imp__rex_lhRenderer_IsEnginePreLoading(ctx, base);

  const bool host_building = refii_bridge_world_build_holds_guest() != 0;
  if (host_building) {
    ctx.r3.u64 = 1;
  } else if (ctx.r3.u32 != 0u && engine != 0u && refii::vfs::LoadGuestU8(base, engine + kStreamingBusy) == 0u) {
    ctx.r3.u64 = 0;
  }

  const int64_t now = NowNs();
  if (ctx.r3.u32 != 0u) {
    int64_t unset = 0;
    g_wait_since_ns.compare_exchange_strong(unset, now, std::memory_order_relaxed);
    if (host_building) {
      unset = 0;
      g_host_held_since_ns.compare_exchange_strong(unset, now, std::memory_order_relaxed);
    }
    g_wait_asks.fetch_add(1u, std::memory_order_relaxed);
    return;
  }

  const int64_t since = g_wait_since_ns.exchange(0, std::memory_order_relaxed);
  const int64_t held = g_host_held_since_ns.exchange(0, std::memory_order_relaxed);
  const uint32_t asks = g_wait_asks.exchange(0u, std::memory_order_relaxed);
  if (since != 0) {
    REXLOG_INFO("[preload] IsEnginePreLoading answered 0 after {} ms and {} asks (the host build hold began {} ms before)",
                (now - since) / 1000000, asks, held != 0 ? (now - held) / 1000000 : 0);
  } else if (g_unheld_logged.fetch_add(1u, std::memory_order_relaxed) < kUnheldLogCap) {
    // The two load commands ask once per state and advance on 0 (TU1 0x823D65D0 / 0x823D79E0,
    // disc 0x8245DBB0 / 0x8245EFC0); Lua's IsEnginePreLoading can ask at will, hence the cap.
    REXLOG_INFO("[preload] IsEnginePreLoading answered 0 at the first ask: the host held no build");
  }
}
