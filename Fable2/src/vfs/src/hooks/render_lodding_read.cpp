// THE RENDER-LOD SWITCH, AT ITS ONE READER. `byte_833194A9` (disc `byte_8331937D`, image default 1) is
// written only by Lua_Debug_SetEnableRenderLodding (`stb r3` TU1 0x823BBCD4 / disc 0x823AD6E4) and read
// only by sub_822142E8 (disc sub_82214420):
//   `lbz r9,byte_833194A9@l(r10)` TU1 0x82214348 | disc 0x82214480
//   `cmplwi cr6,r9,0`             TU1 0x8221434C | disc 0x82214484
//   `beq`                         TU1 0x82214350 | disc 0x82214488
// The midasm sits on the compare: outside the classic renderer the reader sees 0, so the guest's LOD
// selection stays off (Godot owns LOD) without a store into the guest's global.
#include <cstdint>

#include <rex/ppc.h>

#include "core/payload_bridge.h"

void RefiiRenderLoddingRead(PPCRegister& r9) {
    if (refii_bridge_is_classic_renderer() == 0) {
        r9.u64 = 0u;
    }
}
