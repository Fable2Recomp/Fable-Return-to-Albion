// THE WORLD FRAME COUNTER, STATED. `dword_83319650` (disc `dword_8331950C`, image value 1) has these writers
// per build, and every other reference is a load (`lwz`, or an `addi` base whose only uses are loads:
// sub_8218D1F8 0x8218D370 / 0x8218D530, sub_82878A30 0x82878A8C; disc 0x8218D100 / 0x8218D2C0, 0x827B58E4):
//   increment  CGameModePlayGame_p_vf6 `addi r11,r11,1` / `stw r11` TU1 0x821D4AC4 / disc 0x821D4874
//   increment  sub_823D9898 (after lhCameraManager_Update) 0x823D9904 / disc sub_82460E78 0x82460EE4
//   reset      sub_82350430 `li r11,1` / `stw r11` 0x8235075C / disc sub_8234A3D8 0x8234A704
//              (RefiiWorldFrameStore on each `stw`, r11 the word it writes)
//   load       sub_823509E8 `addi r5,…dword_83319650` / `bl Serializer_SerializeInt32` 0x82350A3C / 0x82350A40
//              (disc sub_8234A990 0x8234A9E4 / 0x8234A9E8): the archive's vf+32 fills or reads the word.
//              RefiiWorldFrameSerialized on the next instruction (0x82350A44 / 0x8234A9EC) states what the
//              serializer left there.
#include "hooks/world_frame_stated.h"

// The state is refii_vfs's (src/core/sim_clock_state.cpp), so the host bridge's RefiiHostGetSimTick reads
// the same word.
#include <rex/ppc.h>

#include "vfs_hooks_private.h"
#include "core/guest_build.h"
#include "core/payload_bridge_fable2.h"

extern "C" uint8_t* RefiiGuestBase(void);

namespace refii::vfs {

uint32_t GuestWorldFrame() { return refii_bridge_world_frame(); }

}  // namespace refii::vfs

void RefiiWorldFrameStore(PPCRegister& r11) { refii_bridge_world_frame_stated(r11.u32); }

void RefiiWorldFrameSerialized() {
    if (uint8_t* base = RefiiGuestBase(); base != nullptr) {
        refii_bridge_world_frame_stated(refii::vfs::LoadGuestU32(base, refii::guest::Address(0x83319650u)));
    }
}
