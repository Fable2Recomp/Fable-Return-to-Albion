// THE LOADING SCREEN'S TAKE-DOWN REQUEST, STATED. The manager's shutdown `sub_82361458` (disc
// `sub_8235DA58`) asks the screen at `+4` to come down and then waits on its event:
//   `lwz r8,4(r30)` 0x823614D8, `stfs f0,0xAC(r8)` (f0 = 1.0, flt_82099490) 0x823614EC,
//   `li r10,1` / `stb r10,0xB0(r8)` 0x823614F0, `WaitForSingleObject(+0xB4, -1)` 0x82361530
//   (disc 0x8235DAD8, 0x8235DAEC, 0x8235DAF0, 0x8235DB30) — RefiiLoadingScreenRequested after the `stb`, r8.
// The only take-down in the guest is lhLoadingScreen_UpdateAndRender's (`sub_8235E5A0`, disc `sub_8235ABA0`):
//   `li r11,0` / `stb r11,0xB0(r31)` 0x8235E7CC, `stb r10,0xB1(r31)` 0x8235E7D0, `bl SetEvent` 0x8235E7D4
//   (disc 0x8235ADCC, 0x8235ADD0, 0x8235ADD4) — RefiiLoadingScreenTakenDown before the SetEvent, r31.
//   IDA names that callee PulseEvent; it is SetEvent: TU1 0x822C9388 / disc 0x822C9380 `li r4,0` +
//   `bl NtSetEvent` (xboxkrnl ordinal 0xF6).
// The request is taken once (src/core/guest_tick_pump_state.cpp): by the guest's take-down or the host
// step finisher.
#include <rex/ppc.h>

#include "core/payload_bridge_fable2.h"

void RefiiLoadingScreenRequested(PPCRegister& r8) {
    refii_bridge_loading_screen_requested(r8.u32);
    refii_bridge_loading_screen_updated(r8.u32, 1.0f, 1, 0);
}

void RefiiLoadingScreenTakenDown(PPCRegister& r31) { refii_bridge_loading_screen_taken_down(r31.u32); }
