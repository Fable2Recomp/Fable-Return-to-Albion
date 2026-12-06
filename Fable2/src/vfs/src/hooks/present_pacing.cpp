#include <chrono>
#include <cstdlib>
#include <cstdint>
#include "vfs_hooks_private.h"
#include "core/fable2_entity_walk.h"
#include "core/payload_bridge_fable2.h"
#include "core/precise_sleep.h"
#include "core/rex_payload_bridge.h"
#include "core/guest_build.h"

// ============================================================================================
// PRESENT PACING — the vblank the null device does not have.
//
// On hardware every swap waited for a vblank (presentation interval 2 at 60 Hz = 30 fps) and
// the CPU felt it through the swap fence in `D3DDevice_Swap`. The no-GPU latch makes every
// fence pass at once, so the 3D Engine thread presented ~186 times a second into nothing,
// two cores spinning (measured 2026-09-04) and Godot's main thread starved on a 16-core box
// at load 22. `rex_lhRenderer_EndScene` (0x82B6F1D0, `Render_PresentFrame`) is the guest's
// present; after it returns this thread sleeps until the next 1/REFII_PRESENT_HZ boundary,
// the wait a vblank would have imposed. The completion publisher stamps completions in real
// time, so the sim clock (`sub_82B6FCE8` from the completion stamp) sees a steady 30 Hz.
// REFII_PRESENT_HZ=0 leaves the guest unthrottled.
// ============================================================================================
namespace {
std::chrono::steady_clock::duration PresentPeriod() {
  static const std::chrono::steady_clock::duration period = [] {
    const char* value = std::getenv("REFII_PRESENT_HZ");
    int hz = 30;
    if (value != nullptr) {
      hz = std::atoi(value);
    }
    if (hz <= 0) {
      return std::chrono::steady_clock::duration::zero();
    }
    return std::chrono::duration_cast<std::chrono::steady_clock::duration>(
        std::chrono::duration<double>(1.0 / hz));
  }();
  return period;
}

void PaceGuestPresent() {
  const auto period = PresentPeriod();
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

REX_EXTERN(rex_lhRenderer_EndScene) {
  REX_FUNC_PROLOGUE();
  const uint32_t caller = ctx.lr;
  __imp__rex_lhRenderer_EndScene(ctx, base);

  // NOT for the 3D Engine's own present (0x8238866C in `sub_82388380`): that thread holds the
  // engine context lock across its whole frame (entered at 0x82388270 and again at 0x823883E4,
  // released only at 0x8238832C), and a 33 ms sleep under it left the lock free for
  // microseconds a frame. The kernel's auto-reset event (`PosixCondition<Event>`: a flag and a
  // condition variable) lets the leaving thread consume its own wake-up when it re-enters at
  // // once, so a queued game-thread waiter starves: the engine pause request before each boot
  // // movie (`sub_823889A8` -> RtlEnterCriticalSection). That present is paced after the frame
  // // instead — see `sub_82A1AC40` below.
  if (caller != refii::guest::Address(0x82388670u)) {
    PaceGuestPresent();
  }
}

// Slot 3 of the app object's vtable (`off_82002818` + 12, built in `sub_822EA228`), called by
// the 3D Engine thread proc at 0x82388344 once per loop — after it released the engine context
// lock at 0x8238832C and before it re-enters at 0x82388270. The only point in the loop where the
// lock is free, so the frame's pacing sleep lives here: every waiter gets a whole present
// period to take the lock, and the frame itself is paced exactly as before.
REX_EXTERN(rex_lhApp_IdleWaitForFlags) {
  REX_FUNC_PROLOGUE();
  const uint32_t caller = ctx.lr;
  __imp__rex_lhApp_IdleWaitForFlags(ctx, base);
  if (caller == refii::guest::Address(0x82388348u)) {
    PaceGuestPresent();
  }
}

// ============================================================================================
// THE GUEST FRAME. `sub_821A61B0(loop, alpha)` is the 30 Hz HF pass of the main loop
// (`sub_82276D10`, game thread): it runs after the game tick and writes every character's
// pose into comp6+0x30 (`sub_8220D1B8` → `sub_82204FF0` → `sub_821F2C78`) with the camera.
// The guest keeps no counter of it — the HF index is a local — so this is the one place the
// host learns that a new frame of guest state is in memory. Godot reads that state once per
// count and interpolates between counts.
// ============================================================================================
namespace refii::vfs {

extern "C" uint32_t RefiiCoopPlayerDog(uint8_t* base, int player);

void PublishEntityStep(uint8_t* base, bool from_hf) {
  if (base == nullptr) {
    return;
  }

  static std::atomic<uint64_t> s_sim_tick{0ull};
  const uint64_t sim_tick = s_sim_tick.fetch_add(1ull, std::memory_order_relaxed) + 1ull;
  const uint32_t guest_frame =
      from_hf ? (refii_bridge_guest_frame() + 1u) : refii_bridge_guest_frame();

  const uint32_t em = refii::vfs::LoadGuestU32(base, refii::guest::Address(0x83496B28u));
  auto step_ptr = [base](uint32_t at, uint32_t offset) -> uint32_t {
    if (!refii::fable2::walk::Plausible(at)) {
      return 0u;
    }
    return refii::vfs::LoadGuestU32(base, at + offset);
  };
  const uint32_t wm = [&]() -> uint32_t {
    uint32_t at = refii::vfs::LoadGuestU32(base, refii::guest::Address(0x83496AB8u));
    at = step_ptr(at, 0x0Cu);
    at = step_ptr(at, 0x58u);
    at = step_ptr(at, 0x04u);
    at = step_ptr(at, 0x08u);
    at = step_ptr(at, 0x04u);
    return refii::fable2::walk::Plausible(at) ? at : 0u;
  }();

  uint32_t hero_p1 = 0u;
  uint32_t hero_p2 = 0u;
  if (refii::fable2::walk::Plausible(em)) {
    const uint32_t obj1 = refii_bridge_hero_one_holder(base, em);
    if (refii::fable2::walk::Plausible(obj1)) {
      const uint32_t e1 = refii::vfs::LoadGuestU32(base, obj1);
      if (refii::fable2::walk::Plausible(e1)) hero_p1 = e1;
    }
    const uint32_t obj2 = refii::vfs::LoadGuestU32(base, em + 116u);
    if (refii::fable2::walk::Plausible(obj2)) {
      const uint32_t e2 = refii::vfs::LoadGuestU32(base, obj2);
      if (refii::fable2::walk::Plausible(e2)) hero_p2 = e2;
    }
  }

  refii::fable2::walk::HooksCallbacks callbacks{};
  callbacks.enable_partition = true;
  callbacks.user = base;
  callbacks.stated_appearance = [](uint32_t renderable, uint32_t* out_words) -> bool {
    return refii_bridge_fable2_stated_appearance_for(renderable, out_words) != 0;
  };
  callbacks.stated_highlight = [](uint32_t renderable) -> uint32_t {
    return refii_bridge_fable2_stated_highlight_for(renderable);
  };
  callbacks.apply_keep_animated = [](void* user_base, uint32_t renderable) {
    auto* mem = static_cast<uint8_t*>(user_base);
    if (mem == nullptr || !refii::fable2::walk::Plausible(renderable) || mem[renderable + 202u] != 0u) {
      return;
    }
    const uint32_t radius_bits = refii::vfs::LoadGuestU32(mem, renderable + 40u);
    float radius = 0.0f;
    std::memcpy(&radius, &radius_bits, sizeof(radius));
    if (radius > 0.0f && std::isfinite(radius)) {
      mem[renderable + 202u] = 1u;
    }
  };
  callbacks.collectable_masks = &refii_bridge_collectable_masks;
  callbacks.creature_left_corpse = [](uint32_t creature) -> bool {
    return refii_bridge_creature_left_corpse(creature) != 0;
  };

  const uint32_t dog_p1 = RefiiCoopPlayerDog(base, 1);
  const uint32_t dog_p2 = (hero_p2 != 0u) ? RefiiCoopPlayerDog(base, 2) : 0u;

  refii::fable2::walk::PublishGuestStep(
      refii::hostcore::GuestMemoryView{base, refii_bridge_guarded_copy_fn()}, em, wm, sim_tick,
      guest_frame, hero_p1, hero_p2,
      refii_bridge_keep_animated_in_view() != 0,
      [](uint32_t addr) { return refii::guest::Address(addr); }, callbacks, dog_p1, dog_p2);
  if (from_hf) {
    refii_bridge_entities_mark_hf_published();
  }
}

}  // namespace refii::vfs

extern "C" void RefiiCoopOwnPauseRunsPoses(PPCContext* ctx, uint8_t* base, double alpha);

REX_EXTERN(rex_lhGameLoop_HighFrequencyUpdate) {
  REX_FUNC_PROLOGUE();
  const double alpha = ctx.f1.f64;
  __imp__rex_lhGameLoop_HighFrequencyUpdate(ctx, base);
  RefiiCoopOwnPauseRunsPoses(&ctx, base, alpha);
  refii::vfs::PublishEntityStep(base, /*from_hf=*/true);
  refii_bridge_note_guest_frame();
}

