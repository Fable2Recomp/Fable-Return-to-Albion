// THE BACKBUFFER'S SIZE, as the guest's own stores state it (Fable 2). `qword_834A5FE8` (disc
// `qword_834A5CD8`) {width, height} has two writers on each build, and no other data reference writes it:
//   lhGfx_CreateDevice: TU1 0x82B6F9A0 `stw r24,qword_834A5FE8` / 0x82B6F9A4 `stw r23,+4`, disc 0x82B69C58 /
//     0x82B69C5C — RefiiBackbufferCreated on the second store, r24 the width, r23 the height;
//   the device reset `sub_82B6EBC0` (disc `sub_82B68E78`): TU1 0x82B6EC84 `stw r31,(r30)` / 0x82B6EC8C
//     `stw r29,+4(r30)`, disc 0x82B68F3C / 0x82B68F44 — RefiiBackbufferReset on the second store, r31 the
//     width, r29 the height.
// Stated under keys 59 (width) and 60 (height) for the host's draws that place by it (hud_sprites_stated.cpp).
#include <cstdint>

#include "core/payload_bridge.h"
#include "hooks/backbuffer_stated.h"
#include "vfs_hooks_private.h"

namespace {

void State(uint32_t width, uint32_t height) {
    refii_bridge_stated_value(refii::vfs::kStatedBackbufferWidth, width);
    refii_bridge_stated_value(refii::vfs::kStatedBackbufferHeight, height);
}

}  // namespace

void RefiiBackbufferCreated(PPCRegister& r23, PPCRegister& r24) { State(r24.u32, r23.u32); }

void RefiiBackbufferReset(PPCRegister& r29, PPCRegister& r31) { State(r31.u32, r29.u32); }
