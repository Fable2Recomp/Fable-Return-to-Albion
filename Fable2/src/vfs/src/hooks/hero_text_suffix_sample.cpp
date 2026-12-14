// THE HERO'S TEXT SUFFIX, as the guest's own getter answers it. `sub_8230FC40(CharString* out)` (disc
// `sub_82303898`) is what the guest's text lookup `sub_8230E3A0` asks first (0x8230E3B8): `_HM` for a
// component-12 sex of 2 (0x8230FDDC `cmpwi cr6,r11,2` → `lhCharString_CtorFromCStr(r31, "_HM")`; disc
// 0x82303A34), `_HF` for 1 (0x8230FDFC; disc 0x82303A54), else the empty string (0x8230FE28). The pump
// calls it on a scratch frame, reads the string and frees it with `lhCharString_Dtor` (TU1 0x82214DD8 /
// disc 0x82214F08), and states 2 / 1 / 0 as stated value 58 (payload_bridge.h).
#include <cstdint>
#include <cstring>

#include "core/guest_build.h"
#include "core/payload_bridge.h"
#include "vfs_hooks_private.h"

namespace refii::vfs {

namespace {

constexpr uint32_t kHeroSuffixGet = 0x8230FC40u;
constexpr uint32_t kCharStringDtor = 0x82214DD8u;
constexpr uint32_t kStatedHeroTextSuffix = 58u;

bool Plausible(uint32_t at) { return at >= 0x10000u && at < 0xC0000000u; }

bool Call(PPCContext& ctx, uint8_t* base, uint32_t frame, uint32_t tu1_address, uint32_t r3) {
  PPCFunc* fn = FindGuestFunction(refii::guest::Address(tu1_address));
  if (fn == nullptr) {
    return false;
  }
  PPCContext work = ctx;
  work.r1.u32 = frame;
  work.r3.u32 = r3;
  work.ctr.u32 = refii::guest::Address(tu1_address);
  return SafeInvokeGuestCall(fn, work, base);
}

}  // namespace

/// On the pump's hero cadence: the suffix the guest's text lookup would take now.
void SampleHeroTextSuffix(PPCContext& ctx, uint8_t* base) {
  const uint32_t frame = (ctx.r1.u32 - 0x200u) & ~0xFu;
  const uint32_t slot = frame + 0x80u;
  StoreGuestU32(base, slot, 0u);
  if (!Call(ctx, base, frame, kHeroSuffixGet, slot)) {
    return;
  }
  const uint32_t body = LoadGuestU32(base, slot);
  const uint32_t text = Plausible(body) ? LoadGuestU32(base, body) : 0u;
  char said[4] = {};
  for (uint32_t i = 0; Plausible(text) && i < 3u; ++i) {
    said[i] = static_cast<char>(LoadGuestU8(base, text + i));
    if (said[i] == 0) {
      break;
    }
  }
  Call(ctx, base, frame, kCharStringDtor, slot);
  const uint32_t value = std::strcmp(said, "_HM") == 0 ? 2u : std::strcmp(said, "_HF") == 0 ? 1u : 0u;
  refii_bridge_stated_value(kStatedHeroTextSuffix, value);
}

}  // namespace refii::vfs
