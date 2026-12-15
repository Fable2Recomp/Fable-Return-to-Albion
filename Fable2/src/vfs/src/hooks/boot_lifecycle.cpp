#include <atomic>
#include <unordered_map>
#include <chrono>
#include <cstring>
#include <cstdlib>
#include <thread>
#include "vfs_hooks_private.h"
#include "core/fable2_entity_walk.h"
#include "core/payload_bridge_fable2.h"
#include "core/precise_sleep.h"
#include "core/rex_payload_bridge.h"
#include "core/guest_build.h"

namespace {
constexpr refii::guest::Addr kFableRendererFrameCriticalSection{0x8349F7FCu};
constexpr uint32_t kFableCriticalSectionRecursionOffset = 0x14u;
constexpr uint32_t kFableCriticalSectionOwnerOffset = 0x18u;
std::atomic<uint32_t> g_fable_renderer_dynamic_critical_section{0};

bool ShouldLogNativeStartupPlaybackAudit(std::string_view key,
                                         uint32_t first_count,
                                         uint32_t interval) {

  if (!refii::vfs::kTraceFrontendHandoffDiagnostics ||
      !refii::vfs::VfsTracingEnabled() ||
      !refii::vfs::VfsVerboseIoTracingEnabled()) {
    return false;
  }
  if (refii::vfs::RefiiStartupVideosPlaybackCriticalActive()) {
    return false;
  }

  static std::mutex mutex;
  static std::unordered_map<std::string, uint32_t> counts;

  std::lock_guard<std::mutex> lock(mutex);
  const uint32_t next_count = ++counts[std::string(key)];
  return next_count <= first_count ||
         (interval != 0 && (next_count % interval) == 0);
}

uint32_t CurrentFableGuestThreadObject() {
  return refii_bridge_rex_xthread_guest_object();
}

uint32_t FableCriticalSectionRecursionDepthForCurrentThread(
    uint8_t *base, uint32_t critical_section_guest) {
  if (base == nullptr || critical_section_guest == 0) {
    return 0;
  }
  const uint32_t owner_guest = refii::vfs::LoadGuestU32(
      base, critical_section_guest + kFableCriticalSectionOwnerOffset);
  if (owner_guest == 0 || owner_guest != CurrentFableGuestThreadObject()) {
    return 0;
  }
  return std::min<uint32_t>(
      refii::vfs::LoadGuestU32(
          base, critical_section_guest + kFableCriticalSectionRecursionOffset),
      16u);
}

uint32_t FableRendererCriticalSectionForCurrentThread(uint8_t *base) {
  const uint32_t dynamic =
      g_fable_renderer_dynamic_critical_section.load(std::memory_order_acquire);
  if (FableCriticalSectionRecursionDepthForCurrentThread(base, dynamic) != 0) {
    return dynamic;
  }
  return kFableRendererFrameCriticalSection;
}

uint32_t ReleaseFableCriticalSectionForStartupVideoWait(
    const PPCContext &ctx, uint8_t *base, uint32_t critical_section_guest) {
  const uint32_t release_count =
      FableCriticalSectionRecursionDepthForCurrentThread(base,
                                                         critical_section_guest);
  for (uint32_t i = 0; i < release_count; ++i) {
    PPCContext critical_ctx = ctx;
    critical_ctx.r3.u32 = critical_section_guest;
    __imp__RtlLeaveCriticalSection(critical_ctx, base);
  }
  return release_count;
}

void ReacquireFableCriticalSectionForStartupVideoWait(
    const PPCContext &ctx, uint8_t *base, uint32_t critical_section_guest,
    uint32_t acquire_count) {
  for (uint32_t i = 0; i < acquire_count; ++i) {
    PPCContext critical_ctx = ctx;
    critical_ctx.r3.u32 = critical_section_guest;
    __imp__RtlEnterCriticalSection(critical_ctx, base);
  }
}

bool ShouldTraceGameDataBootBoundary() {
  return refii::vfs::kTraceFrontendHandoffDiagnostics && refii::vfs::VfsTracingEnabled();
}

// THE CALLS THESE HOOKS TREAT AS THEIR OWN, named at the call site:
//   the startup frame's wait: lhBinkMoviePlayer_Ctor's `bctrl` / `bl lhRenderer_SuspendThread` TU1 0x823890E4 /
//     0x823890E8, disc 0x8236CF7C / 0x8236CF80 (RefiiStartupFrameWaitCall, r1 the Ctor's frame);
//   GameData's final close: lhGameData_Init's `addi r3,r1,0xF0+var_90` / `bl lhFile_CloseAndRelease` 0x822F4200 /
//     0x822F4204, disc 0x822F3D10 / 0x822F3D14, its only call of it (RefiiGameDataFinalClose, r3 the file).
// Each callee's hook takes its mark when its entry matches (the same r1, the same file) and clears it.
thread_local uint32_t t_startup_frame_wait_call = 0u;
thread_local uint32_t t_game_data_final_close = 0u;

bool TakeMark(uint32_t& mark, uint32_t value) {
  if (mark == 0u || value != mark) {
    return false;
  }
  mark = 0u;
  return true;
}
} // namespace

void RefiiStartupFrameWaitCall(PPCRegister& r1) { t_startup_frame_wait_call = r1.u32; }

void RefiiGameDataFinalClose(PPCRegister& r3) { t_game_data_final_close = r3.u32; }

    // Ring-buffer init latch & synchronous InsertCallback live in src/payload/src/core/d3d_no_gpu.cpp.

REX_EXTERN(rex_lhRenderer_SuspendThread) {
  REX_FUNC_PROLOGUE();

  const PPCContext original_ctx = ctx;
  const uint32_t owner_guest = original_ctx.r3.u32;
  const uint32_t handoff_guest =
      owner_guest != 0 ? refii::vfs::LoadGuestU32(base, owner_guest + 4) : 0;
  const bool native_startup_frame_wait = TakeMark(t_startup_frame_wait_call, original_ctx.r1.u32);

  const bool tracing = refii::vfs::VfsTracingEnabled();
  const bool measure_time = tracing || native_startup_frame_wait;
  const auto begin = measure_time ? std::chrono::steady_clock::now()
                                  : std::chrono::steady_clock::time_point{};
  if (tracing) {
    refii::vfs::RecordRefiiRenderProducerScheduleSnapshot(
        base, owner_guest, original_ctx.lr, original_ctx.r6.u32,
        original_ctx.r5.u32, original_ctx.f1.f64);
  }
  const bool trace = refii::vfs::ShouldTracePostVideoTextureOwnedHandoffProbe(
                         "StartupVideoFrame_823889A8") ||
                     (refii::vfs::kTraceNonVfsBootFrameProbes &&
                      refii::vfs::VfsTracingEnabled() &&
                      (native_startup_frame_wait ||
                       refii::vfs::ShouldTracePostVideoBoundaryProbe(
                           "PostVideoFrame_823889A8")));
  if (trace) {
    REXLOG_INFO("VFS trace startup-video frame handshake enter sub_823889A8 "
                "lr=0x{:08X} owner=0x{:08X} handoff=0x{:08X} "
                "state=[{}] args=[{}] post_video=[{}] main_menu=[{}]",
                original_ctx.lr, owner_guest, handoff_guest,
                refii::vfs::FormatPostVideoFrameWaitState(base, owner_guest),
                refii::vfs::FormatPostVideoBoundaryArgs(base, original_ctx),
                refii::vfs::FormatRefiiPostVideoHandoffTraceForLog(),
                refii::vfs::FormatRefiiMainMenuBlockerTraceForLog());
  }

  const uint32_t renderer_critical_section =
      FableRendererCriticalSectionForCurrentThread(base);
  const uint32_t render_frame_lock_release_count =
      native_startup_frame_wait
          ? ReleaseFableCriticalSectionForStartupVideoWait(
                ctx, base, renderer_critical_section)
          : 0u;
  __imp__rex_lhRenderer_SuspendThread(ctx, base);
  if (render_frame_lock_release_count != 0) {
    ReacquireFableCriticalSectionForStartupVideoWait(
        original_ctx, base, renderer_critical_section,
        render_frame_lock_release_count);
  }

  const int64_t elapsed_ms = measure_time
      ? std::chrono::duration_cast<std::chrono::milliseconds>(
            std::chrono::steady_clock::now() - begin)
            .count()
      : 0;
  if (refii::vfs::RefiiPostVideoVfsHandoffTraceActive()) {
    refii::vfs::RecordRefiiPostVideoStageTiming("sub_823889A8", original_ctx.lr,
                                                ctx.r3.u32, elapsed_ms);
  }
  if (trace) {
    refii::vfs::RecordRefiiPostVideoUiEvent(
        "StartupVideoFrame_823889A8", original_ctx.lr, ctx.r3.u32, owner_guest,
        handoff_guest, original_ctx.r5.u32);
    REXLOG_INFO("VFS trace startup-video frame handshake exit sub_823889A8 "
                "lr=0x{:08X} result=0x{:08X} elapsed_ms={} state_after=[{}] "
                "post_video=[{}] main_menu=[{}]",
                original_ctx.lr, ctx.r3.u32, elapsed_ms,
                refii::vfs::FormatPostVideoFrameWaitState(base, owner_guest),
                refii::vfs::FormatRefiiPostVideoHandoffTraceForLog(),
                refii::vfs::FormatRefiiMainMenuBlockerTraceForLog());
  }
  if (native_startup_frame_wait &&
      (elapsed_ms >= 50 || render_frame_lock_release_count != 0) &&
      refii::vfs::ShouldLogRepeatedVfsTraceOperation(
          "StartupVideoFrameWaitNativeHandoff", 16)) {
    REXLOG_INFO(
        "Refii VFS startup-video native handoff wait "
        "lr=0x{:08X} result=0x{:08X} elapsed_ms={} "
        "released_render_frame_lock={} owner=0x{:08X} handoff=0x{:08X} "
        "state_after=[{}]",
        original_ctx.lr,
        ctx.r3.u32,
        elapsed_ms,
        render_frame_lock_release_count,
        owner_guest,
        handoff_guest,
        refii::vfs::FormatPostVideoFrameWaitState(base, owner_guest));
  }
  if (elapsed_ms >= 250 && refii::vfs::RefiiPostVideoVfsHandoffTraceActive() &&
      refii::vfs::ShouldLogRepeatedVfsTraceOperation(
          "PostVideoStageSlow_sub_823889A8", 8)) {
    REXLOG_INFO("Refii VFS post-video stage slow "
                "stage=sub_823889A8 lr=0x{:08X} result=0x{:08X} "
                "elapsed_ms={} stage_timing=[{}] handoff=[{}] main_menu=[{}]",
                original_ctx.lr, ctx.r3.u32, elapsed_ms,
                refii::vfs::FormatRefiiPostVideoStageTimingForLog(),
                refii::vfs::FormatRefiiPostVideoHandoffTraceForLog(),
                refii::vfs::FormatRefiiMainMenuBlockerTraceForLog());
  }
}

// ============================================================================================
// THE MOVIE'S DESTINATION RECT, as the guest states it. `sub_82A41E30(B, rect, z, rotation,
// mirrorU, mirrorV)` is a leaf: r3 is the player B (the r3 `sub_82A41B48` opens, and the base
// every Bink offset in this tree is measured from), r4 points at four SIGNED INTS — left, top,
// right, bottom in back-buffer pixels — which it converts and stores as floats at B+8/+0xC/
// +0x10/+0x14 (`extsw; std; lfd; fcfid; frsp; stfs` x4, 0x82A41E30..0x82A41EB8). The draw
// `sub_82A41F10` builds its quad from those as two corners.
//
// All four callers state it AFTER the open, 12-29 instructions later: the two front-end
// constructors (`sub_82388ED0` 0x82389018, `sub_82389040` 0x82389148) and the cutscene player
// (`sub_823C1658` 0x823C1A04) once, the UI sprite's movie component (`sub_82A83E20`
// 0x82A83EDC) on create and again on every element update. No constructor initialises
// B+8..B+0x3C, so until this call those bytes are whatever the heap held.
//
// // The host takes the ARGUMENTS here: polling the floats out of B between the open and this
// // call reads that uninitialised heap as a rect.
// ============================================================================================
REX_EXTERN(rex_lhBinkPlayer_SetDestRect) {
  REX_FUNC_PROLOGUE();
  const uint32_t player = ctx.r3.u32;
  const uint32_t rect = ctx.r4.u32;
  __imp__rex_lhBinkPlayer_SetDestRect(ctx, base);
  if (player == 0 || rect == 0) {
    return;
  }

  refii::vfs::NoteBinkMovieRect(
      player,
      static_cast<int32_t>(refii::vfs::LoadGuestU32(base, rect)),
      static_cast<int32_t>(refii::vfs::LoadGuestU32(base, rect + 4)),
      static_cast<int32_t>(refii::vfs::LoadGuestU32(base, rect + 8)),
      static_cast<int32_t>(refii::vfs::LoadGuestU32(base, rect + 12)));
}

// A TRACK'S VOLUME, as the guest states it. `sub_82A41D88(B, id, volume)` clamps f1 to 0..1
// and calls `BinkSetVolume(*(B+64), id, volume * 32768)`; it does nothing when B+222 (the
// sound byte) is clear (0x82A41DA4). The cutscene player states two after every open: track 0
// at `movie+84` and the voice track at `movie+88` (0x823C1A20, 0x823C1A30).
//
// The arguments are taken BEFORE the call: the open hook below clears the sound byte, so the
// original returns early and the guest's copy of the track stays silent.
REX_EXTERN(rex_lhBinkPlayer_SetTrackVolume) {
  REX_FUNC_PROLOGUE();
  refii::vfs::NoteBinkVolume(ctx.r3.u32, ctx.r4.u32, static_cast<float>(ctx.f1.f64));
  __imp__rex_lhBinkPlayer_SetTrackVolume(ctx, base);
}

namespace {

void NoteFable2BinkSound(uint8_t* base, uint32_t player, uint32_t sound) {
  constexpr uint32_t kMaxStatedTracks = 8u;
  constexpr uint32_t kBinkTrackCountAddr = 0x834FC4B8u;
  constexpr uint32_t kBinkTrackIdsAddr = 0x834FC4C0u;
  uint32_t count = 0u;
  uint32_t ids[kMaxStatedTracks]{};
  if (sound != 0u && base != nullptr) {
    const uint32_t raw_count =
        refii::vfs::LoadGuestU32(base, refii::guest::Address(kBinkTrackCountAddr));
    count = raw_count < kMaxStatedTracks ? raw_count : kMaxStatedTracks;
    const uint32_t ids_base = refii::guest::Address(kBinkTrackIdsAddr);
    for (uint32_t i = 0u; i < count; ++i) {
      ids[i] = refii::vfs::LoadGuestU32(base, ids_base + i * 4u);
    }
  }
  refii_bridge_movie_sound(player, sound, ids, count);
}

}  // namespace

REX_EXTERN(rex_lhBinkPlayer_Open) {
  REX_FUNC_PROLOGUE();

  // THE HOST PLAYS THE SOUND, from the same decode that produces the picture. The guest's
  // `sound` argument (r5, stored at B+222 by `stb r5, 0xDE(r30)` 0x82A41B68) is recorded and
  // then passed on as 0, which takes the opener's own mute branch — `BinkSetVolume(bink, id,
  // 0)` for ids 0..4 at 0x82A41C48..0x82A41C88. The guest's voices still run, silent, so
  // `BinkWait` keeps its audio clock. Without this the movie is heard twice, the guest's copy
  // on the guest's own decode timing.
  NoteFable2BinkSound(base, ctx.r3.u32, ctx.r5.u32 & 0xFFu);
  ctx.r5.u64 = 0;

  // r4 is the file name handed to BinkOpen (`sub_832BB4B8(a2, *(a1 + 224))`). Capturing
  // it is what lets the host play the video itself rather than scraping the guest's
  // decoded planes — no dependence on the guest's render path or its frame timing. Read
  // BEFORE the call, which is free to clobber the argument registers.
  refii::vfs::NoteBinkVideoRequested(base, ctx.r4.u32);

  // Bink movie open. r3 is B, the BINK object; saved now because the call returns its own
  // value in r3.
  const uint32_t bink_object = ctx.r3.u32;

  // BINKFRAMEBUFFERS is inline at player+68 (sub_82A42D20: `v2 = a1 + 68;
  // memset(a1 + 68, 0, 0x78); BinkGetFrameBuffersInfo(*(a1 + 64), v2)`), so the ADDRESS is
  // valid on entry even though the contents are filled during the call.
  //
  // PUBLISHED AFTER THE CALL: `sub_82A42D20` fills the frame-buffer block during it, and a
  // host that saw the player earlier would read that block half-built.
  //
  // The rect is a second guest call and cannot be atomic with this one. It does not need to
  // be: publishing the player CLEARS the stated rect, and `BinkMovieDestRect` answers "none
  // yet" until the `sub_82A41E30` hook above states one for this player.
  __imp__rex_lhBinkPlayer_Open(ctx, base);
  refii_bridge_movie_open(bink_object);
}

PPC_EXTERN_FUNC(__imp__rex_lhBinkPlayer_Draw);

// THE PER-FRAME DRAW, `Render_DrawBinkMovieFrame(B)` (TU1 0x82A41F10 / disc 0x82A3BC58, `mr r29,r3`
// 0x82A41F2C / 0x82A3BC74), sets the player's DONE byte B+0xDD on its own last frame (`lwz r11,0xC(r3)`
// FrameNum, `lwz r10,8(r3)` Frames, `cmplw`, `stb r22,0xDD(r29)` with r22 = 1: TU1 0x82A42CD8..0x82A42CF0,
// disc 0x82A3CA20..0x82A3CA38). Every owner draws before it tests that byte in the same tick: the front-end
// holder (`bl` 0x82389270, `lbz r10,0xE9(r11)` 0x82389298 = B+0xDD with B = M+0xC; disc 0x8236D108), the
// cutscene player (`bl` 0x823C17AC, `lbz r10,0xDD(r11)` 0x823C18D0; disc 0x824F7DF4). When the host has
// ended its copy of B, the draw ends B the same way, so the guest advances when the movie visibly ends.
REX_EXTERN(rex_lhBinkPlayer_Draw) {
  REX_FUNC_PROLOGUE();
  constexpr uint32_t kDone = 0xDDu;
  const uint32_t player = ctx.r3.u32;
  __imp__rex_lhBinkPlayer_Draw(ctx, base);
  if (refii_bridge_movie_host_finished(player) != 0) {
    base[player + kDone] = 1u;
  }
}

REX_EXTERN(rex_lhBinkMoviePlayer_Ctor) {
  REX_FUNC_PROLOGUE();

  // The Ctor's one caller is lhApp_RunStartupLoop (`bl` TU1 0x82377CD0 / disc 0x82378770; its other
  // reference is its .pdata entry), so every call is the startup frame's construct.
  const PPCContext original_ctx = ctx;
  constexpr bool native_startup_frame_construct = true;
  const bool measure_time = native_startup_frame_construct || refii::vfs::VfsTracingEnabled();
  const auto begin = measure_time ? std::chrono::steady_clock::now()
                                  : std::chrono::steady_clock::time_point{};
  const bool native_startup_audit =
      native_startup_frame_construct &&
      ShouldLogNativeStartupPlaybackAudit("NativeStartupFrame_82389040", 4, 1);
  const bool trace =
      refii::vfs::ShouldTracePostVideoTextureOwnedHandoffProbe(
          "StartupVideoFrame_82389040");
  if (native_startup_audit && !trace) {
    REXLOG_INFO(
        "Refii VFS native startup frame construct enter sub_82389040 "
        "lr=0x{:08X} frame_object=0x{:08X} render_resource=0x{:08X} "
        "frame_source=0x{:08X} source_words={}",
        original_ctx.lr, original_ctx.r3.u32, original_ctx.r4.u32,
        original_ctx.r5.u32,
        refii::vfs::FormatGuestWordsIfPointer(base, original_ctx.r5.u32, 4));
  }
  if (trace) {
    REXLOG_INFO(
        "VFS trace startup-video frame object construct enter "
        "sub_82389040 lr=0x{:08X} args=[{}] frame_object=0x{:08X} "
        "render_resource=0x{:08X} frame_source=0x{:08X} "
        "frame_source_words={} post_video=[{}] main_menu=[{}]",
        original_ctx.lr,
        refii::vfs::FormatPostVideoBoundaryArgs(base, original_ctx),
        original_ctx.r3.u32, original_ctx.r4.u32, original_ctx.r5.u32,
        refii::vfs::FormatGuestWordsIfPointer(base, original_ctx.r5.u32, 8),
        refii::vfs::FormatRefiiPostVideoHandoffTraceForLog(),
        refii::vfs::FormatRefiiMainMenuBlockerTraceForLog());
  }

  const uint32_t renderer_critical_section =
      FableRendererCriticalSectionForCurrentThread(base);
  const uint32_t render_frame_lock_release_count =
      native_startup_frame_construct
          ? ReleaseFableCriticalSectionForStartupVideoWait(
                ctx, base, renderer_critical_section)
          : 0u;
  __imp__rex_lhBinkMoviePlayer_Ctor(ctx, base);
  if (render_frame_lock_release_count != 0) {
    ReacquireFableCriticalSectionForStartupVideoWait(
        original_ctx, base, renderer_critical_section,
        render_frame_lock_release_count);
  }

  const int64_t elapsed_ms = measure_time
      ? std::chrono::duration_cast<std::chrono::milliseconds>(
            std::chrono::steady_clock::now() - begin)
            .count()
      : 0;
  if (refii::vfs::RefiiPostVideoVfsHandoffTraceActive()) {
    refii::vfs::RecordRefiiPostVideoStageTiming("sub_82389040", original_ctx.lr,
                                                ctx.r3.u32, elapsed_ms);
  }

  if (trace || (native_startup_audit && !trace)) {
    refii::vfs::RecordRefiiPostVideoUiEvent(
        "StartupVideoFrame_82389040", original_ctx.lr, ctx.r3.u32,
        original_ctx.r3.u32, original_ctx.r4.u32, original_ctx.r5.u32);
  }
  if (native_startup_audit && !trace) {
    REXLOG_INFO(
        "Refii VFS native startup frame construct exit sub_82389040 "
        "lr=0x{:08X} result=0x{:08X} elapsed_ms={} "
        "frame_object_after={}",
        original_ctx.lr, ctx.r3.u32, elapsed_ms,
        refii::vfs::FormatGuestWordsIfPointer(base, original_ctx.r3.u32, 8));
  }
  if (native_startup_frame_construct &&
      (elapsed_ms >= 50 || render_frame_lock_release_count != 0)) {
    static std::atomic<uint32_t> startup_construct_logs{0};
    const uint32_t count =
        startup_construct_logs.fetch_add(1, std::memory_order_relaxed) + 1u;
    if (count <= 16u || (count % 120u) == 0u) {
      REXLOG_INFO(
          "Refii VFS startup-video native frame construct handoff #{} "
          "lr=0x{:08X} result=0x{:08X} elapsed_ms={} "
          "released_render_frame_lock={} frame_object=0x{:08X} "
          "render_resource=0x{:08X} frame_source=0x{:08X} "
          "finished={} failed={} bink=0x{:08X} bink_frame={}/{}",
          count, original_ctx.lr, ctx.r3.u32, elapsed_ms,
          render_frame_lock_release_count, original_ctx.r3.u32,
          original_ctx.r4.u32, original_ctx.r5.u32,
          refii::vfs::LoadGuestU8(base, original_ctx.r3.u32 + 233u),
          refii::vfs::LoadGuestU8(base, original_ctx.r3.u32 + 244u),
          refii::vfs::LoadGuestU32(base, original_ctx.r3.u32 + 76u),
          refii::vfs::LoadGuestU32(
              base,
              refii::vfs::LoadGuestU32(base, original_ctx.r3.u32 + 76u) +
                  12u),
          refii::vfs::LoadGuestU32(
              base,
              refii::vfs::LoadGuestU32(base, original_ctx.r3.u32 + 76u) +
                  8u));
    }
  }
  if (trace) {
    REXLOG_INFO(
        "VFS trace startup-video frame object construct exit "
        "sub_82389040 lr=0x{:08X} result=0x{:08X} elapsed_ms={} "
        "frame_object_after={} post_video=[{}] main_menu=[{}]",
        original_ctx.lr, ctx.r3.u32, elapsed_ms,
        refii::vfs::FormatGuestWordsIfPointer(base, original_ctx.r3.u32, 16),
        refii::vfs::FormatRefiiPostVideoHandoffTraceForLog(),
        refii::vfs::FormatRefiiMainMenuBlockerTraceForLog());
  }
  if (elapsed_ms >= 250 && refii::vfs::RefiiPostVideoVfsHandoffTraceActive() &&
      refii::vfs::ShouldLogRepeatedVfsTraceOperation(
          "PostVideoStageSlow_sub_82389040", 8)) {
    REXLOG_INFO("Refii VFS post-video stage slow "
                "stage=sub_82389040 lr=0x{:08X} result=0x{:08X} "
                "elapsed_ms={} stage_timing=[{}] handoff=[{}] main_menu=[{}]",
                original_ctx.lr, ctx.r3.u32, elapsed_ms,
                refii::vfs::FormatRefiiPostVideoStageTimingForLog(),
                refii::vfs::FormatRefiiPostVideoHandoffTraceForLog(),
                refii::vfs::FormatRefiiMainMenuBlockerTraceForLog());
  }
}

REX_EXTERN(rex_lhFile_CloseAndRelease) {
  REX_FUNC_PROLOGUE();

  // No native passthrough macro: it would return before the Refii-owned check. The call to the
  // original at the end is the passthrough for the guest's own objects.

  const PPCContext original_ctx = ctx;
  const bool trace = ShouldTraceGameDataBootBoundary();
  if (trace) {
    REXLOG_INFO("VFS trace GameData file close/release enter lr=0x{:08X} "
                "file=0x{:08X} words=0x{:08X} 0x{:08X} 0x{:08X} 0x{:08X}",
                original_ctx.lr, original_ctx.r3.u32,
                refii::vfs::LooksLikeGuestPointer(original_ctx.r3.u32)
                    ? refii::vfs::LoadGuestU32(base, original_ctx.r3.u32 + 0)
                    : 0,
                refii::vfs::LooksLikeGuestPointer(original_ctx.r3.u32)
                    ? refii::vfs::LoadGuestU32(base, original_ctx.r3.u32 + 4)
                    : 0,
                refii::vfs::LooksLikeGuestPointer(original_ctx.r3.u32)
                    ? refii::vfs::LoadGuestU32(base, original_ctx.r3.u32 + 8)
                    : 0,
                refii::vfs::LooksLikeGuestPointer(original_ctx.r3.u32)
                    ? refii::vfs::LoadGuestU32(base, original_ctx.r3.u32 + 12)
                    : 0);
  }

  if (TakeMark(t_game_data_final_close, original_ctx.r3.u32) &&
      refii::vfs::LooksLikeGuestPointer(original_ctx.r3.u32)) {
    const uint32_t vtable = refii::vfs::LoadGuestU32(base, original_ctx.r3.u32);
    const uint32_t total_stream =
        refii::vfs::LoadGuestU32(base, original_ctx.r3.u32 + 8);
    const uint32_t read_stream =
        refii::vfs::LoadGuestU32(base, original_ctx.r3.u32 + 12);
    const bool has_refii_stream =
        refii::vfs::IsRefiiHostDiskStream(base, total_stream) ||
        refii::vfs::IsRefiiHostDiskStream(base, read_stream);
    const bool known_lh_file_vtable =
        vtable == refii::guest::Address(0x8200DF08u) || vtable == refii::guest::Address(0x820A4928u);
    if (!known_lh_file_vtable) {
      PPCContext release_ctx = original_ctx;
      if (refii::vfs::IsRefiiHostDiskStream(base, total_stream)) {
        refii::vfs::ReleaseGuestObject(release_ctx, base, total_stream);
      }
      if (read_stream != total_stream &&
          refii::vfs::IsRefiiHostDiskStream(base, read_stream)) {
        refii::vfs::ReleaseGuestObject(release_ctx, base, read_stream);
      }
      if (trace || refii::vfs::VfsTracingEnabled()) {
        REXLOG_WARN("Refii VFS skipped invalid GameData lhFile final close "
                    "lr=0x{:08X} file=0x{:08X} vtable=0x{:08X} "
                    "total=0x{:08X} read=0x{:08X} released_refii={}",
                    original_ctx.lr, original_ctx.r3.u32, vtable, total_stream,
                    read_stream, has_refii_stream);
      }
      ctx.r3.u32 = original_ctx.r3.u32;
      return;
    }
  }

  __imp__rex_lhFile_CloseAndRelease(ctx, base);

  if (trace) {
    REXLOG_INFO("VFS trace GameData file close/release exit lr=0x{:08X} "
                "result=0x{:08X}",
                original_ctx.lr, ctx.r3.u32);
  }
}

// ============================================================================================
// THE FRONT END'S AUDIO PRELOAD, QUEUED AT ONCE. `rex_lhFrontEndState_LoadAudioBanks` (TU1
// 0x823191F8, unpatched 0x82354A70) is the body of the "Front end audio loading" thread the
// front end starts at init (0x82319268 via 0x823192E0). For every bank `audio.lua` registered
// with its preload flag (+12) and no handle yet (+8) it calls `lhGameData_LoadNamedBankEntry`,
// then `SleepEx(400, 1)` (0x82319244-0x8231924C).
//
// The load only queues the bank: `lhGameData_LoadNamedBankEntry` passes 1 as the last argument
// (`li r6, 1` at 0x822F4830) down to `sub_82C04280`, which waits on its sync event only when it
// is 0. So the sleeps are pacing for the 360's disc and nothing else. Leaving the front end
// polls `Sleep(100)` until this thread sets +192 (0x8231A1B0-0x8231A1FC), so a save picked
// before the last sleep had run sat on the save cards for the rest of them: 4.4 s measured.
//
// The walk is the guest's, the same entries in the same order; only the sleeps are gone.
// ============================================================================================
REX_EXTERN(rex_lhFrontEndState_LoadAudioBanks) {
  REX_FUNC_PROLOGUE();
  const auto load32 = [base](uint32_t at) {
    uint32_t raw;
    std::memcpy(&raw, base + at, sizeof(raw));
    return __builtin_bswap32(raw);
  };

  const uint32_t state = ctx.r3.u32;
  const uint32_t list_begin = refii::guest::Address(0x834975CCu);
  const uint32_t list_end = refii::guest::Address(0x834975D0u);

  const PPCContext saved = ctx;
  uint32_t queued = 0;
  for (uint32_t entry = load32(list_begin); entry != load32(list_end); entry += 16u) {
    if (base[entry + 12u] == 0u || load32(entry + 8u) != 0u) {
      continue;
    }
    ctx = saved;
    ctx.r3.u32 = load32(state + 136u);
    ctx.r4.u32 = entry;
    rex_lhGameData_LoadNamedBankEntry(ctx, base);
    ++queued;
  }
  ctx = saved;

  REXLOG_INFO("Refii front-end audio: {} preload bank(s) queued at once (the guest paced them "
              "400 ms apart)", queued);
}
