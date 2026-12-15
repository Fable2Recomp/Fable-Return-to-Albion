// THE HUD PRESENTATION, STATED. The HUD object's `+4` is written in three places per build:
//   ctor      zeroes it (TU1 0x823C9394 / disc 0x823F9C4C)
//   load      the HUD's load `sub_823CA428` / disc `sub_823FACE0` (r31 the HUD) hands `&hud+4` and "HUD.bgf" to
//             lhGuiPresentation_LoadIfUnloaded (0x823CA460 / 0x823FAD18), which stores the presentation
//             (`stw r3,0(r31)` 0x823DCBB0 / 0x823FE8C8); the load then passes it on, `lwz r4,0(r30)` /
//             `bl lhGuiPresentation_RunInitScripts` 0x823CA470 / 0x823CA47C (disc 0x823FAD28 / 0x823FAD34).
//             RefiiHudPresentationLoaded sits on that `bl`: r4 the presentation (0 when HUD.bgf did not open),
//             r31 the HUD.
//   dtor      `sub_823C9FB8` / disc `sub_823FA870`: `li r31,0` / `stw r31,4(r30)` 0x823C9FCC / 0x823FA884,
//             RefiiHudPresentationGone on that store, r30 the HUD.
// The load runs only from GUI vtable slot 1 behind the one-shot byte GUI+102, so a new presentation is a new
// GUI's HUD.
#include "hooks/hud_presentation_stated.h"

#include <atomic>

#include <rex/ppc.h>

namespace {

/// The HUD (high word) and the presentation it loaded (low word), not yet taken.
std::atomic<uint64_t> g_loaded{0u};

}  // namespace

namespace refii::vfs {

uint32_t TakeLoadedHudPresentation() {
    return static_cast<uint32_t>(g_loaded.exchange(0u, std::memory_order_acq_rel));
}

}  // namespace refii::vfs

void RefiiHudPresentationLoaded(PPCRegister& r4, PPCRegister& r31) {
    g_loaded.store((static_cast<uint64_t>(r31.u32) << 32) | r4.u32, std::memory_order_release);
}

void RefiiHudPresentationGone(PPCRegister& r30) {
    uint64_t loaded = g_loaded.load(std::memory_order_acquire);
    while (static_cast<uint32_t>(loaded >> 32) == r30.u32 &&
           !g_loaded.compare_exchange_weak(loaded, 0u, std::memory_order_acq_rel)) {
    }
}
