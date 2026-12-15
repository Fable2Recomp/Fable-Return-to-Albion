#include "vfs_hooks_private.h"

#include <atomic>
#include <chrono>
#include <cstdlib>

#include "core/guest_yield_backoff.h"
#include "core/payload_bridge.h"
#include "hooks/ppc_externs.h"
#include "core/guest_build.h"

namespace {
struct CompactStartupVideoProgress {
  uint32_t update_guest = 0;
  uint32_t frame = 0;
  uint32_t index = 0;
  uint32_t count = 0;
  uint8_t complete = 0;
  uint32_t result = 0;
};

// The startup audit's own rate limit.

bool ShouldLogNativeStartupBikAudit(std::string_view key, uint32_t limit) {
  if (refii::vfs::RefiiStartupVideosPlaybackCriticalActive()) {
    return false;
  }

  static std::mutex mutex;
  static std::unordered_map<std::string, uint32_t> counts;

  std::lock_guard<std::mutex> lock(mutex);
  const uint32_t next_count = ++counts[std::string(key)];
  return next_count <= limit;
}

bool NativeStartupUpdateHasActiveMovie(uint8_t* base, uint32_t update_guest) {
  if (base == nullptr || !refii::vfs::LooksLikeGuestPointer(update_guest)) {
    return false;
  }

  const uint32_t vector_begin = refii::vfs::LoadGuestU32(base, update_guest + 56);
  const uint32_t vector_end = refii::vfs::LoadGuestU32(base, update_guest + 60);
  const uint32_t video_index = refii::vfs::LoadGuestU32(base, update_guest + 84);
  const uint32_t count =
      vector_end >= vector_begin ? (vector_end - vector_begin) / 8 : 0;
  return count != 0 && video_index < count;
}

void MaybeLogCompactStartupVideoProgress(uint8_t* base,
                                         uint32_t update_guest,
                                         uint32_t link_register,
                                         uint32_t result) {
  if (!refii::vfs::kTraceFrontendHandoffDiagnostics ||
      !refii::vfs::VfsTracingEnabled() ||
      refii::vfs::VfsVerboseIoTracingEnabled() || base == nullptr ||
      !refii::vfs::LooksLikeGuestPointer(update_guest)) {
    return;
  }

  const uint32_t vector_begin = refii::vfs::LoadGuestU32(base, update_guest + 56);
  const uint32_t vector_end = refii::vfs::LoadGuestU32(base, update_guest + 60);
  const uint32_t count =
      vector_end >= vector_begin ? (vector_end - vector_begin) / 8 : 0;

  CompactStartupVideoProgress progress;
  progress.update_guest = update_guest;
  progress.frame = refii::vfs::LoadGuestU32(base, update_guest + 4);
  progress.index = refii::vfs::LoadGuestU32(base, update_guest + 84);
  progress.count = count;
  progress.complete = refii::vfs::LoadGuestU8(base, update_guest + 96);
  progress.result = result;

  static std::mutex mutex;
  static CompactStartupVideoProgress last;
  static bool have_last = false;

  std::lock_guard<std::mutex> lock(mutex);
  const bool changed =
      !have_last || last.update_guest != progress.update_guest ||
      last.index != progress.index || last.count != progress.count ||
      last.complete != progress.complete || last.result != progress.result;
  const bool heartbeat = progress.frame != 0 && (progress.frame % 180) == 0 &&
                         last.frame != progress.frame;
  if (!changed && !heartbeat) {
    return;
  }

  have_last = true;
  last = progress;
  REXLOG_INFO("Refii VFS startup video progress lr=0x{:08X} update=0x{:08X} "
              "result=0x{:08X} frame={} index={}/{} complete={} boot_ms={}",
              link_register,
              progress.update_guest,
              progress.result,
              progress.frame,
              progress.index,
              progress.count,
              progress.complete != 0 ? "true" : "false",
              refii::vfs::RefiiBootTraceAgeMs());
}
} // namespace

REX_EXTERN(rex_lhApp_RunStartupLoop) {
  REX_FUNC_PROLOGUE();

  const PPCContext original_ctx = ctx;

  // The native startup update — the guest's own boot-movie pump, run and returned. This is the
  // path that runs; falling through to the synthetic path below leaves the boot-movie thread
  // silent once the videos end, so `sub_82378618` never runs and no presentation is bound.
  const bool native_startup_audit =
      !NativeStartupUpdateHasActiveMovie(base, original_ctx.r3.u32) &&
      ShouldLogNativeStartupBikAudit("NativeStartupUpdate_82377A00", 24);
  if (native_startup_audit) {
    REXLOG_INFO("Refii VFS native startup update enter sub_82377A00 "
                "lr=0x{:08X} update_timing=[{}] args=[{}]",
                original_ctx.lr,
                refii::vfs::FormatStartupVideoUpdateTimingState(
                    base, original_ctx.r3.u32),
                refii::vfs::FormatPostVideoBoundaryArgs(base, original_ctx));
  }

  __imp__rex_lhApp_RunStartupLoop(ctx, base);

  refii::vfs::RecordRefiiStartupUpdateSnapshot(base,
                                               original_ctx.r3.u32,
                                               original_ctx.lr,
                                               ctx.r3.u32);
  MaybeLogCompactStartupVideoProgress(base,
                                      original_ctx.r3.u32,
                                      original_ctx.lr,
                                      ctx.r3.u32);

  if (native_startup_audit) {
    REXLOG_INFO("Refii VFS native startup update exit sub_82377A00 "
                "lr=0x{:08X} result=0x{:08X} update_after=[{}] args_after=[{}]",
                original_ctx.lr,
                ctx.r3.u32,
                refii::vfs::FormatStartupVideoUpdateTimingState(
                    base, original_ctx.r3.u32),
                refii::vfs::FormatPostVideoBoundaryArgs(base, ctx));
  }
}

/// The command-stream drain, which headless spends its whole budget waiting for a GPU.
///
/// The startup movie's constructor `sub_82389040` asks the "3D Engine" thread for the D3D
/// device (`sub_823889A8`: `stb` 1 to `engine+192` at `0x823889CC`, then an infinite wait at
/// `0x823889F8`). Only `0x823882B4` releases it, reached once per engine-loop iteration with the
/// engine critical section held from `0x82388270` to `0x8238832C`; the requester needs that
/// lock, so it waits a whole frame. Headless, this drain runs its full budget (one presentation
/// period per slot, four slots a frame) inside that hold.
///
/// The guest's own early-out ends it: at `0x822DFE68` it returns immediately when `force == 0`
/// and `dbl_8335F7D8[slot] >= deadline` (`bge cr6, loc_822E1694` at `0x822DFE80`), so a deadline
/// of zero with force cleared takes that exit.
///
/// Only when the ring is empty: a queued packet is still drained, since the present gate's
/// fence is opcode 17 in this ring. `r4` is a slot index, not a pointer (`lwzx r31, r10, r9` at
/// `0x822DFE44` indexes `dword_8349F9B0`). Read cursor is slot+12, published write pointer
/// slot+60.
REX_EXTERN(rex_lhRenderCommandStream_Drain) {
  refii::vfs::EnsureAlternateSignalStack();
  REX_FUNC_PROLOGUE();

  // Headless only: with a renderer attached the producer can publish while this spins.
  static const bool headless = [] {
    const char* value = std::getenv("REX_EMBED_HEADLESS");
    return value != nullptr && value[0] == '1';
  }();

  // Not gated on `force`: callers already pass force 0 but a future deadline, so the
  // early-out's deadline test fails. The deadline is the lever.
  if (headless) {
    const uint32_t slot_index = ctx.r4.u32;
    const uint32_t slot =
        slot_index < 4u
            ? refii::vfs::LoadGuestU32(base, refii::guest::Address(0x8349F9B0u) + (slot_index * 4u))
            : 0u;
    const bool usable = refii::vfs::LooksLikeGuestPointer(slot);
    const uint32_t read_cursor = usable ? refii::vfs::LoadGuestU32(base, slot + 12u) : 0u;
    const uint32_t shared_wptr = usable ? refii::vfs::LoadGuestU32(base, slot + 60u) : 0u;

    // Log the inputs of the first few calls.
    static std::atomic<uint64_t> entered{0};
    const uint64_t seen = entered.fetch_add(1u, std::memory_order_relaxed) + 1u;
    if (seen <= 8u) {
      REXLOG_INFO(
          "Refii drain entry #{}: slot={} ring=0x{:08X} read=0x{:08X} wptr=0x{:08X} "
          "force={} deadline={:.6f}",
          static_cast<unsigned long long>(seen), slot_index, slot, read_cursor, shared_wptr,
          ctx.r5.u32, ctx.f1.f64);
    }

    if (usable && read_cursor == shared_wptr) {
      static std::atomic<uint64_t> skipped{0};
      const uint64_t n = skipped.fetch_add(1u, std::memory_order_relaxed) + 1u;
      if (n == 1u || (n % 20000u) == 0u) {
        REXLOG_INFO(
            "Refii drain: ring {} empty, taking the guest's own early-out rather than "
            "spinning a presentation period with the engine lock held (#{} so far)",
            slot_index, static_cast<unsigned long long>(n));
      }

      // Both, so the early-out at 0x822DFE80 is reached whichever way the caller set force.
      ctx.r5.u32 = 0u;
      ctx.f1.f64 = 0.0;
    }
  }

  REFII_VFS_NATIVE_PASSTHROUGH(rex_lhRenderCommandStream_Drain);
}

// THE WAITS THESE HOOKS TREAT AS THEIR OWN, named at the call site. Each midasm sits on the `bl` and
// marks this thread with the argument the callee will see; the callee's hook takes the mark when its entry
// matches and clears it. Every other caller of the same callee gets the plain call.
//   the tick wait's yield: lhGameLoop_Tick `bl SwitchToThread` TU1 0x82277344 / disc 0x82277208, after
//     `b loc_82277348` skips it on a due tick (RefiiTickWaitYieldCall, r1 the loop's frame);
//   the suspend ack: lhRenderer_SuspendThread `li r4,-1` / `addi r3,r31,0xC4` / `bl lhSyncEvent_Wait`
//     0x823889F0 / 0x823889F4 / 0x823889F8, disc 0x8236CB90 / 0x8236CB94 / 0x8236CB98
//     (RefiiLhSuspendAckWaitCall, r3 the event, controller+196);
//   the resume ack: lhRenderer_ResumeThread `li r4,-1` / `addi r3,r31,0x1CC` / `bl lhSyncEvent_Wait`
//     0x82388A60 / 0x82388A64 / 0x82388A68, disc 0x8236CC00 / 0x8236CC04 / 0x8236CC08
//     (RefiiLhResumeAckWaitCall, r3 the event, controller+460);
//   the present gate: lhRenderer_SyncThread `li r4,0x3E8` / `addi r3,r1,0x110+var_C0` / `bl lhSyncEvent_Wait`
//     0x82A3ECA4 / 0x82A3ECA8 / 0x82A3ECAC, disc 0x82A39254 / 0x82A39258 / 0x82A3925C, looping on
//     timeout through `beq loc_82A3ECA0` (RefiiPresentGateWaitCall, r3 the stack event).
namespace {
thread_local uint32_t t_tick_wait_yield = 0u;
thread_local uint32_t t_suspend_ack_wait = 0u;
thread_local uint32_t t_resume_ack_wait = 0u;
thread_local uint32_t t_present_gate_wait = 0u;

bool TakeWaitMark(uint32_t& mark, uint32_t value) {
  if (mark == 0u || value != mark) {
    return false;
  }
  mark = 0u;
  return true;
}
}  // namespace

void RefiiTickWaitYieldCall(PPCRegister& r1) { t_tick_wait_yield = r1.u32; }

void RefiiLhSuspendAckWaitCall(PPCRegister& r3) { t_suspend_ack_wait = r3.u32; }

void RefiiLhResumeAckWaitCall(PPCRegister& r3) { t_resume_ack_wait = r3.u32; }

void RefiiPresentGateWaitCall(PPCRegister& r3) { t_present_gate_wait = r3.u32; }

REX_EXTERN(rex_SwitchToThread) { // Lumen: SwitchToThread
  // Every guest thread yields here sooner or later; one thread_local test per call.
  refii::vfs::EnsureAlternateSignalStack();
  REX_FUNC_PROLOGUE();

  // Spend a long wait sleeping instead of yielding. Placed ahead of everything else in
  // this hook, including the native-passthrough early out, so the policy is not
  // conditional on the loose-asset backend.
  //
  // The game thread's "no game tick due yet" wait (the tick wait's yield, above) may sleep
  // longer: REFII_TICK_WAIT_SLEEP_US (`android_guest_tick_wait_us` in refii.toml), 500-8000 us, so a
  // tick may start that much later. Only this site: the drain wait (0x822DFF2C) holds the
  // GPU-access lock while it spins.
  {
    const bool tick_wait = TakeWaitMark(t_tick_wait_yield, ctx.r1.u32);
    static const uint32_t tick_wait_us = [] {
      const char* text = std::getenv("REFII_TICK_WAIT_SLEEP_US");
      const unsigned long parsed = text != nullptr ? std::strtoul(text, nullptr, 10) : 0ul;
      return parsed >= 500ul && parsed <= 8000ul ? static_cast<uint32_t>(parsed) : 0u;
    }();
    refii::vfs::MaybeBackOffBeforeGuestYield(ctx.lr, tick_wait ? tick_wait_us : 0u);
  }

  REFII_VFS_NATIVE_PASSTHROUGH(rex_SwitchToThread);
}

namespace {
// ---- lhRenderer suspend/resume handshake emulation (2026-08-02) ----------
// Save-load black screen root cause (runs 516/517/518). Ground truth from
// generated/refii_recomp.19.cpp: the "3D Engine" render-thread controller
// object obj carries flags +140 running / +148 stop / +192 suspend-request /
// +193 suspend-ack, and THREE auto-reset events signalled with PulseEvent
// (sub_822C9388), each waited INFINITE via sub_82B4F400(event_obj = obj +
// embed_offset, -1, 0) where the OS handle lives at event_obj+128:
//   A embed +196 (handle +324) suspend ack — waited in lhRenderer_SuspendThread
//     (the suspend ack, above), pulsed at lr 0x823882B8 AFTER the render thread stores
//     +192=0, +193=1;
//   B embed +328 (handle +456) resume kick — waited at lr 0x823882E0
//     (rex_lhRenderer_ThreadFunc), pulsed at lr 0x82388A40 (sub_82388A18);
//     the only other +456 xref is CloseHandle in the dtor sub_82388720;
//   C embed +460 (handle +588) resume ack — waited in lhRenderer_ResumeThread
//     (the resume ack, above), pulsed at lr 0x82388308 AFTER the render thread clears
//     +193.
// Every waiter releases the controller CS BEFORE entering its wait, and
// PulseEvent releases only threads ALREADY waiting — a pulse landing in that
// gap is silently discarded and, the waits being INFINITE, both the loading
// thread and the render thread park forever (run-518 watchdog autopsy: the
// pair parked together at stall onset). The loading screen is drawn by the
// LOADING thread while the render thread is suspended, so the result is a
// permanent black screen.
//
// Fix shape (waiter-side, guest state untouched): the FLAGS are the
// authoritative handshake state; the pulses are only wakeups. Each of the
// three waits runs in bounded slices through __imp__sub_82B4F400 (so a
// DELIVERED pulse still wakes it immediately) and additionally completes on
// its condition:
//   A completes when +193 == 1 (stored before the pulse, same CS),
//   C completes when +193 == 0 (cleared before the pulse, same CS),
//   B has no guest flag — the pulse IS the whole message — so the single
//     pulse site bumps a host-side epoch BEFORE the guest pulse and the wait
//     completes when epoch > consumed.
// A lost pulse therefore costs at most one slice instead of a permanent
// park. Behaviour is unchanged whenever the pulse is delivered.
// THE WORLD UPDATE'S PRESENT GATE. rex_lhRenderer_SyncThread (sub_82A3EC50)
// polls a present-completion event with a bounded 1000ms wait (the present gate,
// above) and re-loops while the result is timeout. The render side
// that signals it is off in this headless build, so the game thread parks here
// forever after New Game — the camera frozen in the void (the world loads, the
// guest is released, but the frame/camera pass never advances). Release it at
// the call site: signal the event and return signalled so the loop exits.
constexpr uint32_t kLhEventSuspendAckEmbedOffset = 196u;
constexpr uint32_t kLhEventResumeAckEmbedOffset = 460u;
constexpr uint32_t kLhSuspendAckFlagOffset = 193u;
// sub_82B4F400 result mapping (generated/refii_recomp.83.cpp): 2 = signalled
// (WAIT_OBJECT_0/ABANDONED), 1 = APC (WAIT_IO_COMPLETION), 0 = WAIT_TIMEOUT.
constexpr uint32_t kLhWaitResultSignalled = 2u;
constexpr uint32_t kStatedFrontEndMode = 18u;
constexpr uint32_t kStatedInGame = 56u;
constexpr uint32_t kLhWaitResultTimeout = 0u;
constexpr uint32_t kLhWaitSliceMs = 4u;

enum class LhWaitKind { kNone, kSuspendAck, kResumeAck };

// Returns true when it handled the wait (ctx.r3 holds the mapped result);
// false hands the call to the original INFINITE wait.
bool TryEmulateLhRendererHandshakeWait(PPCContext& ctx, uint8_t* base,
                                       const PPCContext& original_ctx, LhWaitKind kind) {
  // Only the two handshake waits, INFINITE as both call sites pass it (`li r4,-1`).
  if (kind == LhWaitKind::kNone || original_ctx.r4.u32 != 0xFFFFFFFFu) {
    return false;
  }
  const uint32_t lr = static_cast<uint32_t>(original_ctx.lr);
  const uint32_t controller_guest =
      original_ctx.r3.u32 - (kind == LhWaitKind::kSuspendAck ? kLhEventSuspendAckEmbedOffset
                                                              : kLhEventResumeAckEmbedOffset);
  const auto condition_satisfied = [&]() -> bool {
    const uint8_t ack =
        refii::vfs::LoadGuestU8(base, controller_guest + kLhSuspendAckFlagOffset);
    return kind == LhWaitKind::kSuspendAck ? (ack != 0) : (ack == 0);
  };
  const auto t0 = std::chrono::steady_clock::now();
  uint32_t slices = 0;
  bool recovered = false;
  for (;;) {
    // Condition FIRST: a pulse lost BEFORE this wait was entered (the exact
    // run-516/517/518 race window) is recovered without blocking at all.
    if (condition_satisfied()) {
      ctx.r3.u64 = kLhWaitResultSignalled;
      recovered = true;
      break;
    }
    ctx.r3.u32 = original_ctx.r3.u32;
    ctx.r4.s64 = static_cast<int32_t>(kLhWaitSliceMs);
    ctx.r5.u32 = original_ctx.r5.u32;
    __imp__rex_lhSyncEvent_Wait(ctx, base);
    ++slices;
    if (ctx.r3.u32 != kLhWaitResultTimeout) {
      break;
    }
  }
  if (recovered) {
    // Only a recovery is interesting: the original code would have parked
    // forever here. Expected once per lost pulse, i.e. rarely.
    static std::atomic<uint32_t> recovery_logs{0};
    const uint32_t count =
        recovery_logs.fetch_add(1, std::memory_order_relaxed) + 1u;
    if (count <= 16u || (count % 64u) == 0u) {
      const int64_t waited_ms =
          std::chrono::duration_cast<std::chrono::milliseconds>(
              std::chrono::steady_clock::now() - t0)
              .count();
      REXLOG_WARN(
          "Refii loading-screen handshake emulated #{}: {} satisfied by "
          "condition after a lost pulse — waited {}ms (slices={}) "
          "controller=0x{:08X} lr=0x{:08X}",
          count,
          kind == LhWaitKind::kSuspendAck ? "suspend ack" : "resume ack",
          waited_ms, slices, controller_guest, lr);
    }
  }
  return true;
}
}  // namespace

REX_EXTERN(rex_lhSyncEvent_Wait) {
  REX_FUNC_PROLOGUE();

  const PPCContext original_ctx = ctx;
  const bool present_gate = TakeWaitMark(t_present_gate_wait, original_ctx.r3.u32);
  LhWaitKind handshake = LhWaitKind::kNone;
  if (TakeWaitMark(t_suspend_ack_wait, original_ctx.r3.u32)) {
    handshake = LhWaitKind::kSuspendAck;
  } else if (TakeWaitMark(t_resume_ack_wait, original_ctx.r3.u32)) {
    handshake = LhWaitKind::kResumeAck;
  }

  // Names every unbounded wait once per caller. This is the guest's WaitForSingleObjectEx
  // wrapper, so a thread that parks forever parks here and only `lr` says which wait it was —
  // hence keying on the caller rather than a call count. `r4 == -1` is INFINITE; bounded waits
  // are not reported.
  if (original_ctx.r4.u32 == 0xFFFFFFFFu) {
    static std::atomic<uint32_t> infinite_wait_slots[64]{};
    const uint32_t caller = static_cast<uint32_t>(original_ctx.lr);
    if (caller != 0u) {
      bool first = false;
      for (auto& slot : infinite_wait_slots) {
        const uint32_t seen = slot.load(std::memory_order_relaxed);
        if (seen == caller) {
          break;
        }
        uint32_t expected = 0u;
        if (seen == 0u && slot.compare_exchange_strong(expected, caller, std::memory_order_relaxed)) {
          first = true;
          break;
        }
        if (expected == caller) {
          break;
        }
      }
      if (first) {
        REXLOG_INFO("Refii boot: INFINITE wait entered lr=0x{:08X} object=0x{:08X} "
                    "— if the run stalls, this is a candidate for where",
                    caller, original_ctx.r3.u32);
      }
    }
  }

  // A COMMAND-STREAM FENCE WAIT, not a present-completion event.
  //
  // sub_82A4EB08 builds the object this waits on: CreateEventA(0, 1, 0, 0) at +128, then
  // writes a 0xF0F0F0F0-tagged packet carrying it into the ring at dword_8349F9B0. The
  // consumer is sub_822DFE08, and Render_GpuAccessLock_Enter (0x82A4F0E0) picks between
  // them — 0x82A4F19C drains inline when this thread owns the lock, 0x82A4F1AC posts the
  // fence and waits (sub_82A3EC20) when it does not. Headless nothing drains the ring, so
  // the present gate's wait never completes and the game thread parks after New Game.
  //
  // Returning kLhWaitResultSignalled IS the release. Signalling the event first would be a
  // no-op: sub_82A3EC20 CloseHandle()s it at 0x82A3ECD4, two instructions after the wait
  // returns. (It also does not build — the payload reaches rex:: only through the C bridge.)
  //
  // The gate is NOT "past boot": it is "front end up OR databases up", and both are down through the
  // startup movies, where the original wait is deliberate. The front end's byte_83496AC4 is set by the front-end mode's enter (sub_82319340
  // @0x82319360) and cleared by its exit (sub_82319A40 @0x82319B24), stated as key 18; the in-game
  // byte_83496A5E is set by Game_InitDatabases (@0x82311648) and cleared by sub_823117A8, stated as key
  // 56 (payload_bridge.h). Each key covers its byte's span and holds a little past the clear.
  const bool frontend_or_databases_up =
      refii_bridge_stated_value_now(kStatedFrontEndMode) != 0u ||
      refii_bridge_stated_value_now(kStatedInGame) != 0u;
  if (present_gate && frontend_or_databases_up) {
    ctx.r3.u32 = kLhWaitResultSignalled;
    return;
  }

  // Both are also clear between the front-end mode's exit and `Game_InitDatabases`' store. A
  // present-gate wait in that window goes to a fence nothing
  // drains headless. The decision is unchanged, since no signal is yet known to separate the
  // two cases; this only logs the wait.
  if (present_gate) {
    static std::atomic<uint32_t> gap_waits{0u};
    const uint32_t seen = gap_waits.fetch_add(1u, std::memory_order_relaxed) + 1u;
    if (seen == 1u || seen == 64u) {
      REXLOG_WARN(
          "Refii present gate: wait #{} handed to the original with the front end DOWN and "
          "databases NOT up (stated 18=0, 56=0). Headless nothing drains this fence; "
          "if the game thread parks here, this is why.",
          seen);
    }
  }

  // lhRenderer suspend/resume handshake waits are emulated (bounded slices +
  // authoritative-flag completion) so a lost PulseEvent cannot park the
  // loading/render thread pair forever. This MUST run before the native
  // passthrough: that macro returns early in the native backend, which would
  // otherwise bypass the emulation and let the in-game suspend-ack wait
  // (sub_823889A8) park the game thread forever — the "camera in the void"
  // stall after New Game. Emulation is backend-independent; a lost pulse is a
  // no-present hazard, not a loose-asset one.
  if (TryEmulateLhRendererHandshakeWait(ctx, base, original_ctx, handshake)) {
    return;
  }

  REFII_VFS_NATIVE_PASSTHROUGH(rex_lhSyncEvent_Wait);
}

REX_EXTERN(rex_lhBinkPlayer_Dtor) {
  REX_FUNC_PROLOGUE();

  // BinkClose. r3 is B, the same handle the open hook publishes — and the caller frees the
  // player right after this returns (`sub_82389210`: close at 0x8238930C, free at 0x82389314,
  // manager slot nulled at 0x82389318). Retire the host's handle FIRST, before the passthrough
  // below, which returns straight out in a bank build.
  //
  // THE GUEST'S SKIP. Every caller passes its movie object's player, `addi r3,rX,0xC` (TU1
  // 0x82377D1C, 0x823891C8, 0x82389308, 0x82389390, 0x826E330C / disc 0x823787BC, 0x8236D060,
  // 0x8236D1A0, 0x8236D228, 0x826C6598); both constructors (TU1 `sub_82389040` / disc
  // `sub_8236CED8`, TU1 `sub_82388ED0` / disc `sub_8236CD68`) put the player at +0xC and clear the
  // object's skip byte `stb r30,0xF4(r29)`, which is player+0xE8. `lhApp_OnSkipMovieInput` (TU1
  // 0x82377E04 / disc 0x823788A4) and the title's attract skip set it; the holder frees the movie
  // on it with the done byte player+0xDD clear
  // (`lbz r11,0xF4(r11)` TU1 0x823892A4 / disc 0x8236D13C). Stated as the guest's stop, so the
  // host ends its copy.
  const uint32_t player = ctx.r3.u32;
  if (player != 0u && refii::vfs::LoadGuestU8(base, player + 0xE8u) != 0u &&
      refii::vfs::LoadGuestU8(base, player + 0xDDu) == 0u) {
    const uint32_t movie = player - 0xCu;
    REXLOG_INFO("Refii movie skipped by the guest: player=0x{:08X} at {:.2f} s of its {:.2f} s "
                "threshold, caller 0x{:08X}",
                player,
                refii::vfs::RefiiGuestF32FromWord(refii::vfs::LoadGuestU32(base, movie + 8u)),
                refii::vfs::RefiiGuestF32FromWord(refii::vfs::LoadGuestU32(base, movie + 4u)),
                static_cast<uint32_t>(ctx.lr));
    refii_bridge_movie_stopped(player);
  }
  refii::vfs::NoteBinkMovieClosed(player);

  REFII_VFS_NATIVE_PASSTHROUGH(rex_lhBinkPlayer_Dtor);
}

// THE CLOSE EVERY PLAYER DIES THROUGH (`sub_82A41CA0`, BinkClose at 0x82A41D60). The hook above sits
// on the front-end players' non-deleting destructor (`sub_82A41B00`); the UI sprite movie and the
// cutscene player are deleted through the vtable's slot 0, `sub_82A41A98`, which closes here and
// frees the player straight after — so `g_bink_player` and its rect outlived them, and a later
// finish wrote `+221` into freed heap. Retired FIRST, before the close (idempotent: the note is a
// compare-exchange on the published handle).
REX_EXTERN(rex_lhBinkPlayer_Close) {
  REX_FUNC_PROLOGUE();
  refii::vfs::NoteBinkMovieClosed(ctx.r3.u32);
  REFII_VFS_NATIVE_PASSTHROUGH(rex_lhBinkPlayer_Close);
}
