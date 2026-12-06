// A scene's camera on a hero, stated at the call that sets it, for Godot's couch screen
// (Refii.Camera.Engine_CutsceneShot).
//
// `Player.SetOverrideCameraMode(component, mode, scope)` (TU1 0x823E31B8, disc 0x823C1B80; the Lua
// native, reached only from the registrar's data reference 0x823E9014 / 0x823C7A44) writes the
// player component's two override words by the scope (EInteractiveCutsceneRuleScope):
//   scope 0 ALWAYS   `stw r4,0xC4(r3)` + `stw r4,0xC8(r3)`   0x823E31DC / 0x823E31E0
//   scope 1 NORMAL   `stw r4,0xC4(r3)`                       0x823E31D4
//   scope 2 LOOK_AT  `stw r4,0xC8(r3)`                       0x823E31CC
//   scope >= 3       nothing (`cmplwi cr6,r5,3; bgelr cr6`)  0x823E31C4
// (disc the same instructions at 0x823C1B80..0x823C1BAC). +0xC4 and +0xC8 are CECPlayer's
// OverrideCameraModeNormal / OverrideCameraModeLookAt (its save, CECPlayer_vf9: `addi r5,r19,0xC4` /
// `addi r5,r19,0xC8` 0x823EBDE8 / 0x823EBE14, disc 0x823CA810 / 0x823CA83C), so r3 is a hero's player
// component (component 33). Posted as `@Camera.Override(player, mode, scope)` with the call's own
// arguments, the player found by comparing r3 with each hero's component 33. The scripts call it on a
// scene's beats, not per frame.

#include <atomic>
#include <cstdint>

#include "vfs_hooks_private.h"
#include "core/gui_native_calls.h"
#include "core/refii_mod.h"
#include "hooks/ppc_externs.h"

PPC_EXTERN_FUNC(__imp__rex_Player_SetOverrideCameraMode);

namespace {

constexpr uint32_t kPlayerComponent = 33u;
/// The largest scope the setter writes for.
constexpr uint32_t kScopeLookAt = 2u;

std::atomic<bool> g_logged{false};

int32_t PlayerOf(uint8_t* base, uint32_t component) {
    for (int32_t player = 1; player <= 2; ++player) {
        const uint32_t hero = refii_mod_player_hero(base, player);
        if (hero != 0u && refii_mod_component(base, hero, kPlayerComponent) == component) {
            return player;
        }
    }
    return 0;
}

refii::vfs::GuiNativeArgument Number(uint32_t value) {
    refii::vfs::GuiNativeArgument argument;
    argument.kind = refii::vfs::GuiNativeArgument::Kind::kNumber;
    argument.number = static_cast<float>(static_cast<int32_t>(value));
    return argument;
}

}  // namespace

REX_EXTERN(rex_Player_SetOverrideCameraMode) {
    const uint32_t component = ctx.r3.u32;
    const uint32_t mode = ctx.r4.u32;
    const uint32_t scope = ctx.r5.u32;
    __imp__rex_Player_SetOverrideCameraMode(ctx, base);

    if (!g_logged.exchange(true)) {
        REXLOG_INFO("Refii camera override: Player.SetOverrideCameraMode is stated (mode {}, scope {})", mode, scope);
    }
    if (base == nullptr || scope > kScopeLookAt) {
        return;
    }
    const int32_t player = PlayerOf(base, component);
    if (player == 0) {
        return;
    }

    refii::vfs::GuiNativeCall call;
    call.name = "@Camera.Override";
    call.arguments.push_back(Number(static_cast<uint32_t>(player)));
    call.arguments.push_back(Number(mode));
    call.arguments.push_back(Number(scope));
    refii::vfs::PostGuiNativeCall(std::move(call));
}
