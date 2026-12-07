// refii - Fable 3's null render frame: the draw skipped, the upkeep its post pass did kept, and the
// view pre-warm left to the guest and stated as each view completes.
//
// Every address is the Fable 3 TU3 IDB; the disc's are in the config rows.
//
// THE FRAME. sub_821989D8 is one frame of the 3D Engine thread, under the GPU lock
// (`bl sub_821989D8` 0x822E1B80). On the view path it runs the pre-warm driver sub_8227BE50
// (0x82198CD0), then the passes, then the draw sub_8226F480 (`bl` 0x82198D48), unconditionally.
// The draw's post pass sub_82C86FD8 (`bl` 0x8226F5C8) ends with the renderer's upkeep:
//   0x82C87178 bl sub_82D74418   unbind the device's vertex streams and indices
//   0x82C8717C bl sub_82C90A70   poll the streamed-texture completions (each pending job's
//                                vtable +20, `lwz r10,0x14(r11)` 0x82C90A98)
//   0x82C87180 bl sub_82C90C40   release the deferred vertex/index buffers the GPU is done with
//   0x82C87184 bl sub_82C90518   trim the resource heap off_832E5404 to its budget
// Nothing else does this while a view is up: the frame body's own copy (0x82198DC0..0x82198DCC)
// is on the no-view path only.
//
// MODERN. Godot draws, so the guest's draw is skipped and the four calls above are made here, in
// the post pass's order, through the guest's own functions. Without the poll no texture job
// completes while a view is up (the in-flight gate at 0x82CAA410 refuses new requests at 256/512)
// and every texture holder stays below the level the pre-warm waits for; without the release the
// deferred list (0x835A0908, count +8) only grows. The post pass also stores dword_832E5434 = 0
// and ++dword_832E542C (0x82C87194..0x82C871A0), the heap's generation that the trim's age test
// reads (sub_82DD6B10 `heap+0x28 - block+0x18 >= heap+0x2C`); that store is inline in the guest
// and has no function of its own, so it is not made here.
//
// CLASSIC. The guest's draw runs. A non-directional light stays active in the light manager
// (sub_82231588 -> sub_821F2EB0) only while `ctx+0x98 - L+0x94 <u 2` (0x821F306C..0x821F308C),
// ctx = scene+0x4EC; ctx+0x98 is advanced in the post pass (sub_82C8CEB8 -> sub_8227EA98,
// 0x82C8CFC8) and L+0x94 is stamped by the light's vtable +8, 0x8220E9B0 (`lwz r11,0x98(r11)` /
// `stwx`), from the draw's visibility walk. Skipping the draw freezes both, so no light the last
// drawn frame did not stamp would enter the classic feed's live mask (scene+0x4F4 +24).
//
// THE PRE-WARM. sub_82C8D540(view, f1 now) is asked by the driver for each view of the table
// *0x835A0070 whose warmed byte +0x500 is clear (`lbz r11,0x500(r31)` 0x8227BF80, `bl` 0x8227BFC0).
// It walks the view's meshes (tag 26) and texture holders (tag 46) through their level queries
// sub_82CB0E90 / sub_82CB87C0, which REQUEST the missing data through sub_82CA91B0 and return at
// once; there is no synchronous load in it. It sets +0x500 itself (`stb r11,0x500(r29)` 0x82C8D874)
// once every level is 2, the absolute deadline +0x518 has passed, or the level has been at least 1
// for dbl_832E93D0 (5.0) seconds. The driver publishes "some view still warming" to byte_83597320
// (0x8227BFE8) and the engine copies it to engine+0x264 (0x822E1BE0), the second half of
// IsEnginePreLoading (`lbz r11,0x264(r31)` 0x822E13E8). With the poll made above, the requests
// complete and the guest warms the view itself; the hook forwards and states it.
//
// A view the driver asked about last frame and not this one has been warmed (or left the table).
// Both hooks run on the 3D Engine thread, inside sub_821989D8, the driver before the draw.

#include <chrono>
#include <cstdint>
#include <unordered_map>

#include <rex/logging.h>
#include <rex/ppc.h>

#include "core/payload_bridge.h"

REX_EXTERN(__imp__rex_DrawScene);
REX_EXTERN(__imp__rex_lhRenderView_UpdatePrewarm);
REX_EXTERN(rex_lhRenderer_UnbindStreams);
REX_EXTERN(rex_lhStreamedTexture_PollPendingCompletions);
REX_EXTERN(rex_lhRenderer_ReleasePending);
REX_EXTERN(rex_lhRenderer_TrimHeap);

namespace {

using Clock = std::chrono::steady_clock;

struct WarmingView {
  uint32_t asks = 0u;
  uint64_t last_frame = 0u;
  double first_now = 0.0;
  double last_now = 0.0;
  Clock::time_point first_seen{};
};

std::unordered_map<uint32_t, WarmingView> g_warming;
uint64_t g_frame = 0u;
uint32_t g_frames_skipped = 0u;
uint32_t g_views_warmed = 0u;

bool LogNth(uint32_t n) { return n <= 64u || (n & (n - 1u)) == 0u; }

void StateWarmedViews() {
  for (auto it = g_warming.begin(); it != g_warming.end();) {
    if (it->second.last_frame == g_frame) {
      ++it;
      continue;
    }
    const WarmingView& view = it->second;
    const double host_seconds = std::chrono::duration<double>(Clock::now() - view.first_seen).count();
    const uint32_t address = it->first;
    it = g_warming.erase(it);
    ++g_views_warmed;
    if (LogNth(g_views_warmed)) {
      REXLOG_INFO("Refii view pre-warm: view 0x{:08X} warmed by the guest after {} asks, guest clock "
                  "{:.2f} -> {:.2f} s, {:.2f} s host; {} view(s) still warming (#{})",
                  address, view.asks, view.first_now, view.last_now, host_seconds, g_warming.size(),
                  g_views_warmed);
    }
    if (g_warming.empty()) {
      REXLOG_INFO("Refii view pre-warm: no view is warming (#{})", g_views_warmed);
    }
  }
}

}  // namespace

REX_EXTERN(rex_lhRenderView_UpdatePrewarm) {
  const uint32_t view = ctx.r3.u32;
  const double now = ctx.f1.f64;
  __imp__rex_lhRenderView_UpdatePrewarm(ctx, base);

  auto [it, first] = g_warming.try_emplace(view);
  WarmingView& warming = it->second;
  if (first) {
    warming.first_now = now;
    warming.first_seen = Clock::now();
    REXLOG_INFO("Refii view pre-warm: view 0x{:08X} asked at guest clock {:.2f} s; {} view(s) warming",
                view, now, g_warming.size());
  }
  ++warming.asks;
  warming.last_frame = g_frame;
  warming.last_now = now;
}

REX_EXTERN(rex_DrawScene) {
  StateWarmedViews();
  ++g_frame;

  if (refii_bridge_is_classic_renderer() != 0) {
    __imp__rex_DrawScene(ctx, base);
    return;
  }

  rex_lhRenderer_UnbindStreams(ctx, base);
  rex_lhStreamedTexture_PollPendingCompletions(ctx, base);
  rex_lhRenderer_ReleasePending(ctx, base);
  rex_lhRenderer_TrimHeap(ctx, base);
  ctx.r3.u64 = 0u;

  ++g_frames_skipped;
  if (g_frames_skipped % 300u == 1u) {
    REXLOG_INFO("Refii null-frame: frames={} views warmed={} warming={}", g_frames_skipped,
                g_views_warmed, g_warming.size());
  }
}
