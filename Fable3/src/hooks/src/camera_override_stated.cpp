// refii - a scene's camera on a hero, stated at the call that sets it, for Godot's couch screen
// (Refii.Camera.Engine_CutsceneShot).
//
// `Player.SetOverrideCameraMode(component, mode, scope, data)` (TU3 0x8242F910, disc 0x82411C98; the
// Lua native, data-referenced by the registrar 0x82437F5C / disc 0x82419FA4 and by the network
// dispatch row 0x821178E8 / disc 0x82114388 that replays a peer's call) writes the player component's
// two override words by the scope (EInteractiveCutsceneRuleScope):
//   scope 0 ALWAYS   `stw r30,0xC0(r31)` + `stw r30,0xC4(r31)`   0x8242F954 / 0x8242F958
//   scope 1 NORMAL   `stw r30,0xC0(r31)`                         0x8242F94C
//   scope 2 LOOK_AT  `stw r30,0xC4(r31)`                         0x8242F958
//   scope >= 3       nothing (`cmplwi cr6,r29,3; bge`)          0x8242F940
// (disc 0x82411CD4 / 0x82411CD8 / 0x82411CCC / 0x82411CC0). +0xC0 and +0xC4 are CECPlayer's
// OverrideCameraModeNormal / OverrideCameraModeLookAt (its save, CECPlayer_vf11: `lwz r11,0xC0(r26)` /
// `lwz r8,0xC4(r26)` 0x8243BE3C / 0x8243BE78, disc 0x8241DE7C / 0x8241DEB8), so r3 is a hero's player
// component (component 37). Posted as `@Camera.Override(player, mode, scope)` with the call's own
// arguments, the player found by comparing r3 with each hero's component 37. The scripts call it on a
// scene's beats (CameraManager.SetCameraOverride), not per frame.

#include <atomic>
#include <cstdint>

#include <rex/logging.h>
#include <rex/ppc.h>

#include "gui_statements.h"
#include "mod_lua.h"
#include "mod_seam.h"

REX_EXTERN(__imp__rex_Player_SetOverrideCameraMode);

namespace {

constexpr uint32_t kPlayerComponent = 37u;
/// The largest scope the setter writes for.
constexpr uint32_t kScopeLookAt = 2u;

std::atomic<bool> g_logged{false};

int32_t PlayerOf(const uint8_t* base, uint32_t component) {
  for (int32_t player = 1; player <= 2; ++player) {
    const uint32_t hero = refii::fable3::modlua::Hero(base, player);
    if (refii::fable3::seam::Live(base, hero) &&
        refii::fable3::seam::Component(base, hero, kPlayerComponent) == component) {
      return player;
    }
  }
  return 0;
}

}  // namespace

REX_EXTERN(rex_Player_SetOverrideCameraMode) {
  const uint32_t component = ctx.r3.u32;
  const uint32_t mode = ctx.r4.u32;
  const uint32_t scope = ctx.r5.u32;
  __imp__rex_Player_SetOverrideCameraMode(ctx, base);

  if (!g_logged.exchange(true)) {
    REXLOG_INFO("[fable3-camera] Player.SetOverrideCameraMode is stated (mode {}, scope {})", mode, scope);
  }
  if (base == nullptr || scope > kScopeLookAt) {
    return;
  }
  const int32_t player = PlayerOf(base, component);
  if (player == 0) {
    return;
  }
  refii::fable3::Statement("@Camera.Override")
      .Add(refii::fable3::Number(static_cast<float>(player)))
      .Add(refii::fable3::Number(static_cast<float>(static_cast<int32_t>(mode))))
      .Add(refii::fable3::Number(static_cast<float>(scope)))
      .Post();
}
