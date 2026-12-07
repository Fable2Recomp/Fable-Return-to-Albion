// THE GAME LOOP'S CLOCK AND TICK, STATED AT THEIR STORES. `lhGameLoop_Tick` (TU1 0x82276D10 / disc
// 0x82276C30) is the in-game state's Run and loops until the world comes down, so each value is taken
// at the guest's own store, a midasm before it with the register it stores:
//   clock    lhGameLoop_Tick       `stfd f2,0x110(r31)` every iteration  TU1 0x82276F18 | disc 0x82276E38
//   re-base  lhGameLoop_Tick       `stfd f0,0x110(r31)` one step, now    TU1 0x82276FBC | disc 0x82276EDC
//   tick     lhEngine_FrameUpdate  `stw r9,0xFC(r31)` the one increment  TU1 0x821C9044 | disc 0x821C909C
// lhEngine_FrameUpdate's one caller is lhGameLoop_Tick (`bl` TU1 0x82277264 / disc 0x82277130), with
// the same loop object. State in src/core/sim_clock_state.cpp.
#include <cstdint>

#include <rex/ppc.h>

#include "core/payload_bridge_fable2.h"

void RefiiSimClockStepped(PPCRegister& f2) { refii_bridge_sim_clock_stated(f2.f64); }

void RefiiSimClockRebased(PPCRegister& f0) { refii_bridge_sim_clock_stated(f0.f64); }

void RefiiSimTickCounted(PPCRegister& r9) { refii_bridge_sim_tick_stated(r9.u32); }
