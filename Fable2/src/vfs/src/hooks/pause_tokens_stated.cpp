// THE PAUSE BOOK'S MINIMAP TOKENS, AS THE GUEST PLACES THEM.
//
// The pause root's token placer `sub_826A2F98` (disc `sub_8240F350`), run once per open by the ported OnEnter
// (gui_screen_stub_pause_root.cpp), turns the hero token — `fmsubs f3,f11,f0,f12` then `bl sub_824254C8`
// SetRotation (TU1 0x826A3074 / 0x826A3078, disc 0x8240F42C / 0x8240F430) — and hands each token to the
// placer `sub_826A3F30` (disc `sub_824102E8`): r3 the screen, r4 the token's path (`mr r4,r29` "MiniMap.Player"
// 0x826A3098 / `mr r4,r26` "MiniMap.Dog" 0x826A3110; disc 0x8240F450 / 0x8240F4C8), r5 the world point
// (`addi r5,r1,var_80` / `var_70`). Those two `bl`s (TU1 0x826A30A8 / 0x826A3120, disc 0x8240F460 /
// 0x8240F4D8) are its only callers. Its body projects r5 by the screen's extent — `sub_826A3C00(…, r4 = h)`
// reading `lfs f13,0x38(r31)` (0x826A3C3C; disc `sub_8240FFB8` `lfs f13,0x34(r31)` 0x8240FFF4), the value the
// OnEnter stored — and sets the element's position: Godot's layout, so the body is skipped.

#include <cstdint>
#include <cstring>
#include <string>

#include "core/guest_build.h"
#include "core/guest_state.h"
#include "core/payload_bridge_fable2.h"
#include "vfs_hooks_private.h"

extern "C" uint8_t* RefiiGuestBase(void);

namespace {

bool Plausible(uint32_t at) { return at >= 0x10000u && at < 0xC0000000u; }

float GuestFloat(uint8_t* base, uint32_t at) {
  const uint32_t bits = refii::vfs::LoadGuestU32(base, at);
  float value = 0.0f;
  std::memcpy(&value, &bits, sizeof value);
  return value;
}

}  // namespace

// The placer's entry, TU1 0x826A3F30 / disc 0x824102E8: r3 the screen, r4 the token's path, r5 the world point.
bool RefiiPauseToken(PPCRegister& r3, PPCRegister& r4, PPCRegister& r5) {
  uint8_t* base = RefiiGuestBase();
  if (base == nullptr || !Plausible(r4.u32) || !Plausible(r5.u32)) {
    return true;
  }
  const std::string path = refii::vfs::ReadGuestLhString(base, r4.u32);
  const std::size_t dot = path.rfind('.');
  const std::string leaf = dot == std::string::npos ? path : path.substr(dot + 1u);
  const uint32_t token = leaf == "Player" ? 0u : leaf == "Dog" ? 1u : 0xFFFFFFFFu;
  if (token != 0xFFFFFFFFu) {
    const float extent = Plausible(r3.u32) ? GuestFloat(base, r3.u32 + refii::guest::Pick(0x38u, 0x34u)) : 0.0f;
    refii_bridge_pause_token_note(token, GuestFloat(base, r5.u32), GuestFloat(base, r5.u32 + 4u),
                                  GuestFloat(base, r5.u32 + 8u), extent);
  }
  return true;
}

// The hero token's SetRotation call, TU1 0x826A3078 / disc 0x8240F430: f3 the turn.
void RefiiPauseTokenTurn(PPCRegister& f3) { refii_bridge_pause_token_turn(static_cast<float>(f3.f64)); }
