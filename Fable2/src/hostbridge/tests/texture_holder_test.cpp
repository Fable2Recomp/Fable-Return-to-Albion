// The texture holders' boxes (render_suppression_hooks.cpp), answered on synthetic guest memory: a frame
// answers every holder a view lists, whichever holders sat in the list the frame before.
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <vector>

#include "core/guest_build.h"
#include "core/payload_bridge_fable2.h"
#include "core/rex_payload_bridge.h"
#include "vfs_hooks_private.h"

extern "C" void rex_lhRenderer_DrawScene(PPCContext& ctx, uint8_t* base);

namespace {

constexpr uint32_t kTableGlobals = 0x10000u;
constexpr uint32_t kViewTable = 0x10100u;
constexpr uint32_t kView = 0x11000u;
constexpr uint32_t kNodes = 0x12000u;
constexpr uint32_t kList = 0x13000u;
constexpr uint32_t kHolders = 0x14000u;
constexpr uint32_t kBoxes = 0x18000u;
constexpr uint32_t kHolderStride = 0x100u;
constexpr uint32_t kBoxStride = 0x10u;
constexpr uint32_t kHolderTag = 46u;
constexpr uint32_t kListed = 4u;

int g_failures = 0;

void Require(bool condition, const char* what) {
  if (!condition) {
    std::fprintf(stderr, "FAILED: %s\n", what);
    ++g_failures;
  }
}

struct Guest {
  std::vector<uint8_t> memory = std::vector<uint8_t>(0x20000u);

  void Put(uint32_t at, uint32_t value) {
    const uint32_t raw = __builtin_bswap32(value);
    std::memcpy(memory.data() + at, &raw, sizeof(raw));
  }

  uint32_t Get(uint32_t at) const {
    uint32_t raw = 0u;
    std::memcpy(&raw, memory.data() + at, sizeof(raw));
    return __builtin_bswap32(raw);
  }

  void ListHolders(uint32_t first) {
    for (uint32_t i = 0u; i < kListed; ++i) {
      const uint32_t holder = kHolders + (first + i) * kHolderStride;
      Put(holder + 4u, kHolderTag);
      Put(holder + 80u, kBoxes + (first + i) * kBoxStride);
      Put(kList + i * 4u, holder);
    }
  }

  uint32_t Answered(uint32_t first) const {
    uint32_t answered = 0u;
    for (uint32_t i = 0u; i < kListed; ++i) {
      answered += Get(kBoxes + (first + i) * kBoxStride + 8u);
    }
    return answered;
  }

  void Frame() {
    PPCContext ctx{};
    ctx.r3.u64 = kView;
    rex_lhRenderer_DrawScene(ctx, memory.data());
  }
};

/// An ambusher stays hidden until its own boxes are answered, and its holders take the slots of the ones
/// that finished before it.
void TestHoldersInReusedSlotsAreAnswered() {
  Guest guest;
  guest.Put(kTableGlobals, kViewTable);
  guest.Put(kTableGlobals + 4u, kViewTable + 4u);
  guest.Put(kViewTable, kView);
  guest.Put(kView + 3412u + 4u, kNodes);
  guest.Put(kView + 3412u + 8u, kNodes + 24u);
  guest.Put(kNodes, kHolderTag);
  guest.Put(kNodes + 12u, kList);
  guest.Put(kNodes + 16u, kList + kListed * 4u);

  guest.ListHolders(0u);
  guest.Frame();
  Require(guest.Answered(0u) == kListed, "the listed holders are answered");

  guest.ListHolders(kListed);
  guest.Frame();
  Require(guest.Answered(kListed) == kListed, "holders that took over the same slots are answered too");
}

}  // namespace

extern "C" {

uint32_t refii_guest_address(uint32_t tu1_address) {
  return tu1_address == 0x8349F79Cu ? kTableGlobals : tu1_address == 0x8349F7A0u ? kTableGlobals + 4u : tu1_address;
}

int32_t refii_bridge_guest_render_override(void) { return 0; }
int32_t refii_bridge_is_classic_renderer(void) { return 0; }
RefiiGuardedCopyFn refii_bridge_guarded_copy_fn(void) { return nullptr; }
uint16_t refii_bridge_log_register_category(const char*) { return 0u; }
int32_t refii_bridge_log_should(uint16_t, int32_t) { return 0; }
void refii_bridge_log_write(uint16_t, int32_t, const char*, int32_t, const char*, const char*, size_t) {}

void __imp__rex_lhRenderer_DrawScene(PPCContext&, uint8_t*) {}
void __imp__rex_lhRenderer_Tag8_11(PPCContext&, uint8_t*) {}
void __imp__rex_lhRenderer_ShadowAtlas16(PPCContext&, uint8_t*) {}
void __imp__rex_lhRenderer_LightMgr(PPCContext&, uint8_t*) {}
void __imp__rex_lhRenderer_Tag24Atmos(PPCContext&, uint8_t*) {}
void __imp__rex_lhRenderer_UpdateTag34Fades(PPCContext&, uint8_t*) {}
void __imp__rex_lhRenderView_UpdatePrewarm(PPCContext&, uint8_t*) {}
void __imp__rex_lhStreamedTexture_PollPendingCompletions(PPCContext&, uint8_t*) {}

}

int main() {
  TestHoldersInReusedSlotsAreAnswered();
  if (g_failures != 0) {
    std::fprintf(stderr, "refii_texture_holder_test: %d failure(s)\n", g_failures);
    return 1;
  }
  std::printf("refii_texture_holder_test: ok\n");
  return 0;
}
