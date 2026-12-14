// THE HUD'S SCREEN SPRITES, STATED AT THEIR POSTS. The aim reticule's petals and Time Control's dial are not
// Gameface elements: each draw builds a sprite command on its stack (vtable TU1 0x820A9264, disc 0x820A80DC;
// 0x40 bytes, serialised by sub_82A41990) and posts it to the render command stream — the first time
// `lhRenderCommandStream_PostCreateCommand(cmd, scene, 1)` (TU1 0x821DE2E8), which returns the sprite's
// handle, then `RenderObject_PostMessage_p(handle, cmd, 1)` (TU1 0x82261AC0). The command, as its consumer
// reads it (render object vtable TU1 0x820F6E50 slot 5 sub_82A685F0, disc slot 5 sub_82A62428; its type is
// 14, `li r3,0xE` at vtable slot 1 0x8285A6B0, so the UVs are the corners' and +4 flips them):
//   +4   flags: bit 16 flips u, bit 17 flips v (0x82A68898..0x82A688E8)
//   +12  left   +16 top   +20 right   +24 bottom   ints, backbuffer pixels, y down (0x82A686B4..0x82A686CC)
//   +28  rotation, radians, counter-clockwise on screen (0x82A686D4)
//   +32  the texture's resource hash (0x82A686E8)
//   +48  red   +52 green   +56 blue   +60 alpha, floats (0x82A686D8..0x82A686E4)
// Each post is stated here, at the call, from the command it is handed; each draw pass is an owner, and
// the pass's sprites replace the owner's whole (core/payload_bridge.h: refii_bridge_hud_sprites_stated).
// A sprite the pass does not post is one the guest no longer draws: the passes below post every live
// sprite of their record and destroy the rest.
//
// THE RETICULE (owner kOwnerReticule, key the player). `sub_82179710(record, phase)` (disc
// `sub_821794E0`) calls `HudReticule_Draw(record, i, phase)` (TU1 0x82179778, disc 0x82179548) for the
// four petals i = 0..3 and bumps the record's +0x34 counter. Its caller `sub_822939B0` (disc
// `sub_82293568`) passes `*(hud+0x48)` and `*(hud+0x48)+0x40` (0x82293B60 / 0x82293B70, disc 0x82293718 /
// 0x82293728); the setter picks the same record for player one, `*(*(GUI+0x20)+0x48)`, and +0x40 for
// player two (`lwz r10,0x20(r11)` / `lwz r31,0x48(r10)` / `addi r31,r11,0x40` 0x8287C6DC..0x8287C6F0,
// disc 0x827B9534..0x827B9548), and states which it chose at its store (reticule_hooks.cpp). In HudReticule_Draw, r31 is the record and r30 = (i + 9)*4 (`addi
// r5,r29,9` / `slwi r30,r5,2` 0x82179A64 / 0x82179A74, disc 0x82179834 / 0x82179844); a petal whose
// handle `*(record + r30)` is -1 is created, else messaged:
//   create  0x82179AD4 `bl lhRenderCommandStream_PostCreateCommand`, r3 = the command   disc 0x821798A4
//   message 0x82179AE8 `bl RenderObject_PostMessage_p`, r4 = the command                 disc 0x821798B8
// An inactive record (`lbz r11,0(r31)` 0x82179794) posts nothing and destroys the petal (0x82179B28).
// The petals are placed about the record's point (+4, +8: pixels from the screen centre, y up, as the
// setter projected it): `cx = (int)(+4 + sin*r) + (int)(width*0.5)` (0x82179960, 0x82179A38) and `cy =
// (int)(cos*r - +8) + (int)(height*0.5)` (0x82179964, 0x82179A40), width and height the backbuffer's
// (`lwz r10,qword_834A5FE8` 0x82179968 and `+4` 0x8217993C; disc qword_834A5CD8). So the pass's origin is
// (+4 + (int)(width*0.5), (int)(height*0.5) - +8): Godot places the point (its camera owns it), and each
// petal is drawn where the guest put it relative to that point.
//
// THE DIAL (owner kOwnerTimeDial, key the player: 0 player one, 1 player two). The record is D = comp118 +
// 484 (the dial tick `sub_822B5150` takes component 118 by the entity's fast index `lbz r10,0x76(r10)`
// 0x822B51CC and hands `addi r3,r10,0x1E4` 0x822B52D4); the component's +4 is its entity, as every
// component's is (`lhHeroStats_GetMorality` 0x8223D364 `lwz r11,4(r30)` then the entity's +0x24 flags), and
// the entity is matched to the players' heroes as the entity manager's Add stated them. `sub_8260BA60(D)` (disc
// `sub_82613290`), called by the dial's tick only while D+4 stands, posts each built segment i = 0, 1
// (handle `D + 0x20 + 0x28*i`; a -1 is skipped, 0x8260BAB0): `RenderObject_PostMessage_p(handle, cmd, 1)`
// at 0x8260BB6C (disc 0x8261339C), r4 = the command, r26 = D, r31 = D + 0x2C + 0x28*i (`addi r31,r26,0x2C`
// 0x8260BA90, `addi r31,r31,0x28` 0x8260BB80). Its build `sub_8260B708` makes both squares about the
// backbuffer's centre (`qword_834A5FE8 / 2`, 0x8260B750..0x8260B818), which is the pass's origin. Its close
// `sub_8260B6A0(D)` (disc `sub_82612ED0`) destroys both sprites when D+6 and D+5 stand
// (0x8260B6AC..0x8260B6EC), which states the owner empty.
#include <cstdint>
#include <cstring>

#include "vfs_hooks_private.h"
#include "core/guest_build.h"
#include "core/guest_state.h"
#include "core/payload_bridge.h"
#include "core/players_state.h"
#include "hooks/backbuffer_stated.h"
#include "hooks/ppc_externs.h"

extern "C" uint8_t* RefiiGuestBase(void);

namespace refii::vfs {
int ReticuleRecordPlayer(uint32_t record);
}  // namespace refii::vfs

namespace {

/// Owner kinds; GameUi's HudSpriteOwnerReticule / HudSpriteOwnerTimeDial name the same numbers.
constexpr uint32_t kOwnerReticule = 1u;
constexpr uint32_t kOwnerTimeDial = 2u;

/// The backbuffer's size as its writers stated it (backbuffer_stated.cpp).
uint32_t BackbufferWidth() { return refii_bridge_stated_value_now(refii::vfs::kStatedBackbufferWidth); }
uint32_t BackbufferHeight() { return refii_bridge_stated_value_now(refii::vfs::kStatedBackbufferHeight); }

bool Plausible(uint32_t at) { return at >= 0x10000u && at < 0xC0000000u; }

float F32(uint8_t* base, uint32_t at) {
    const uint32_t bits = refii::vfs::LoadGuestU32(base, at);
    float value;
    std::memcpy(&value, &bits, sizeof value);
    return value;
}

/// One draw pass of one owner, open on the guest thread that runs it.
struct Pass {
    bool open = false;
    uint32_t kind = 0u;
    uint32_t key = 0u;
    uint32_t record = 0u;
    uint32_t count = 0u;
    float values[REFII_HUD_SPRITE_PASS_VALUES]{};
    uint32_t words[REFII_HUD_SPRITE_MAX * REFII_HUD_SPRITE_WORDS]{};
    float sprites[REFII_HUD_SPRITE_MAX * REFII_HUD_SPRITE_VALUES]{};
};

thread_local Pass g_pass;

/// What the log last said per owner, so it speaks once per change of the set's shape.
struct Said {
    bool used = false;
    uint32_t kind = 0u;
    uint32_t key = 0u;
    uint32_t count = 0u;
    uint32_t texture = 0u;
};
thread_local Said g_said[8];

void Begin(uint8_t* base, uint32_t kind, uint32_t key, uint32_t record, float origin_x, float origin_y) {
    g_pass = Pass{};
    g_pass.open = true;
    g_pass.kind = kind;
    g_pass.key = key;
    g_pass.record = record;
    g_pass.values[0] = origin_x;
    g_pass.values[1] = origin_y;
    g_pass.values[2] = static_cast<float>(BackbufferWidth());
    g_pass.values[3] = static_cast<float>(BackbufferHeight());
}

/// The command `cmd` the pass's record posts as its sprite `index`.
void Sprite(uint8_t* base, uint32_t record, uint32_t index, uint32_t cmd) {
    if (!g_pass.open || record != g_pass.record || g_pass.count >= REFII_HUD_SPRITE_MAX || !Plausible(cmd)) {
        return;
    }

    uint32_t* w = g_pass.words + (g_pass.count * REFII_HUD_SPRITE_WORDS);
    float* v = g_pass.sprites + (g_pass.count * REFII_HUD_SPRITE_VALUES);
    w[0] = index;
    w[1] = refii::vfs::LoadGuestU32(base, cmd + 32u);
    w[2] = refii::vfs::LoadGuestU32(base, cmd + 4u);
    for (uint32_t i = 0; i < 4u; ++i) {
        v[i] = static_cast<float>(static_cast<int32_t>(refii::vfs::LoadGuestU32(base, cmd + 12u + (4u * i))));
    }
    v[4] = F32(base, cmd + 28u);
    for (uint32_t i = 0; i < 4u; ++i) {
        v[5u + i] = F32(base, cmd + 48u + (4u * i));
    }
    ++g_pass.count;
}

/// Logs an owner's pass when its sprite count or first texture differs from the last it logged.
void Say(const Pass& pass) {
    const uint32_t texture = pass.count != 0u ? pass.words[1] : 0u;
    Said* slot = nullptr;
    for (Said& said : g_said) {
        if (said.used && said.kind == pass.kind && said.key == pass.key) {
            slot = &said;
            break;
        }
    }
    if (slot == nullptr) {
        if (pass.count == 0u) {
            return;
        }
        slot = &g_said[0];
        for (Said& said : g_said) {
            if (!said.used || said.count == 0u) {
                slot = &said;
                break;
            }
        }
    } else if (slot->count == pass.count && slot->texture == texture) {
        return;
    }
    *slot = {true, pass.kind, pass.key, pass.count, texture};

    const char* owner = pass.kind == kOwnerReticule ? "reticule player" : "time dial player";
    if (pass.count == 0u) {
        REXLOG_INFO("[hud-sprites] {} {:X}: 0 sprites stated (frame {})", owner, pass.key, refii_bridge_guest_frame());
        return;
    }
    const float* v = pass.sprites;
    REXLOG_INFO("[hud-sprites] {} {:X}: {} sprite{} stated (frame {}), texture {:08X}, first rect ({}, {}, {}, {}) "
                "rot {:.4f} rgba ({:.3f}, {:.3f}, {:.3f}, {:.3f}) about ({:.1f}, {:.1f}) of {}x{}",
                owner, pass.key, pass.count, pass.count == 1u ? "" : "s", refii_bridge_guest_frame(), texture, v[0],
                v[1], v[2], v[3], v[4], v[5], v[6], v[7], v[8], pass.values[0], pass.values[1], pass.values[2],
                pass.values[3]);
}

void End() {
    if (!g_pass.open) {
        return;
    }
    g_pass.open = false;
    Say(g_pass);
    refii_bridge_hud_sprites_stated(g_pass.kind, g_pass.key, refii_bridge_guest_frame(), g_pass.values, g_pass.count,
                                    g_pass.words, g_pass.sprites);
}

/// The player whose Time Control dial record `dial` is (0 or 1); -1 for neither.
int DialPlayer(uint8_t* base, uint32_t dial) {
    const uint32_t owner = refii::vfs::LoadGuestU32(base, dial - 484u + 4u);
    if (owner == 0u) return -1;
    return owner == refii_bridge_player_hero(1) ? 0 : owner == refii_bridge_player_hero(2) ? 1 : -1;
}

}  // namespace

// sub_82179710(record, phase): one record's four petals.
REX_EXTERN(rex_lhHudReticule_DrawRecord) {
    REX_FUNC_PROLOGUE();
    const uint32_t record = ctx.r3.u32;
    const int player = refii::vfs::ReticuleRecordPlayer(record);
    if (player >= 0) {
        const float width = static_cast<float>(BackbufferWidth());
        const float height = static_cast<float>(BackbufferHeight());
        Begin(base, kOwnerReticule, static_cast<uint32_t>(player), record,
              F32(base, record + 4u) + static_cast<float>(static_cast<int32_t>(width * 0.5f)),
              static_cast<float>(static_cast<int32_t>(height * 0.5f)) - F32(base, record + 8u));
    }
    __imp__rex_lhHudReticule_DrawRecord(ctx, base);
    if (player >= 0) {
        End();
    }
}

// HudReticule_Draw's create: before `bl lhRenderCommandStream_PostCreateCommand`, r3 the command.
void RefiiHudReticuleSpriteCreate(PPCRegister& r3, PPCRegister& r30, PPCRegister& r31) {
    if (uint8_t* base = RefiiGuestBase()) {
        Sprite(base, r31.u32, (r30.u32 >> 2) - 9u, r3.u32);
    }
}

// HudReticule_Draw's message: before `bl RenderObject_PostMessage_p`, r4 the command.
void RefiiHudReticuleSpriteMessage(PPCRegister& r4, PPCRegister& r30, PPCRegister& r31) {
    if (uint8_t* base = RefiiGuestBase()) {
        Sprite(base, r31.u32, (r30.u32 >> 2) - 9u, r4.u32);
    }
}

// sub_8260BA60(D): the dial's two segments.
REX_EXTERN(rex_lhSlowTimeDial_Draw) {
    REX_FUNC_PROLOGUE();
    const uint32_t dial = ctx.r3.u32;
    const int player = DialPlayer(base, dial);
    if (player < 0) {
        __imp__rex_lhSlowTimeDial_Draw(ctx, base);
        return;
    }
    const uint32_t width = BackbufferWidth();
    const uint32_t height = BackbufferHeight();
    Begin(base, kOwnerTimeDial, static_cast<uint32_t>(player), dial, static_cast<float>(static_cast<int32_t>(width) / 2),
          static_cast<float>(static_cast<int32_t>(height) / 2));
    __imp__rex_lhSlowTimeDial_Draw(ctx, base);
    End();
}

// The dial's message: before `bl RenderObject_PostMessage_p`, r4 the command, r26 the dial, r31 its segment.
void RefiiSlowTimeDialSpriteMessage(PPCRegister& r4, PPCRegister& r26, PPCRegister& r31) {
    if (uint8_t* base = RefiiGuestBase()) {
        Sprite(base, r26.u32, (r31.u32 - r26.u32 - 0x2Cu) / 0x28u, r4.u32);
    }
}

// sub_8260B6A0(D): destroys both sprites only when D+6 and D+5 stand.
REX_EXTERN(rex_lhSlowTimeDial_Close) {
    REX_FUNC_PROLOGUE();
    const uint32_t dial = ctx.r3.u32;
    const bool closing = refii::vfs::LoadGuestU8(base, dial + 6u) != 0u && refii::vfs::LoadGuestU8(base, dial + 5u) != 0u;
    const int player = closing ? DialPlayer(base, dial) : -1;
    __imp__rex_lhSlowTimeDial_Close(ctx, base);
    if (player >= 0) {
        Begin(base, kOwnerTimeDial, static_cast<uint32_t>(player), dial, 0.0f, 0.0f);
        End();
    }
}
