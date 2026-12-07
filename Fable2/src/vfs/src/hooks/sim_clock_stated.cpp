// THE GAME LOOP'S CLOCK AND TICK, STATED. `lhGameLoop_Tick` (TU1 0x82276D10 / disc 0x82276C30) is the
// in-game state's Run (`lwz r3,0xC(r3)` then `b lhGameLoop_Tick`); r3 is the loop object, kept in r31
// (`mr r31,r3`, its only definition). Its two clock stores are `stfd f2,0x110(r31)` (TU1 0x82276F18 /
// disc 0x82276E38) and `stfd f0,0x110(r31)` (0x82276FBC / 0x82276EDC); it calls lhEngine_FrameUpdate
// with the same object (`mr r3,r31` 0x82277260 / 0x8227712C), whose `stw r9,0xFC(r31)` (0x821C9044 /
// 0x821C909C) is the tick's one increment. After the Tick returns, +0x110 and +0xFC of its own r3 are
// what this tick left. State in src/core/sim_clock_state.cpp.
#include <cstdint>
#include <cstring>

#include "vfs_hooks_private.h"
#include "core/guest_state.h"
#include "core/payload_bridge_fable2.h"
#include "hooks/ppc_externs.h"

PPC_EXTERN_FUNC(__imp__rex_lhGameLoop_Tick);

REX_EXTERN(rex_lhGameLoop_Tick) {
    REX_FUNC_PROLOGUE();
    const uint32_t loop = ctx.r3.u32;
    __imp__rex_lhGameLoop_Tick(ctx, base);
    if (loop == 0u) {
        return;
    }
    const uint64_t bits = refii::vfs::LoadGuestU64(base, loop + 0x110u);
    double seconds = 0.0;
    std::memcpy(&seconds, &bits, sizeof(seconds));
    refii_bridge_sim_clock_stated(seconds, refii::vfs::LoadGuestU32(base, loop + 0xFCu));
}
