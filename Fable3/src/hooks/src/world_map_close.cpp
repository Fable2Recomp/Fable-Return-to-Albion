// refii - the world map's close as the host asks for it: `world-map:close:<p>`, the guest's own
// close request made on the guest tick thread. TU3 / disc addresses; each offset names its base.
//
// THE REQUEST is WorldMap.Exit — TU3 sub_824ED768(M, pendingStop) / disc sub_824CDB60(M), M the
// map's game mode (CGameModeWorldMap, vtable TU3 0x82094918 / disc 0x82092E14). It only marks the
// mode: TU3 `stb r4,0xC0(r3)` 0x824ED778 (the pending fast-travel stop) and `stb r11,0x7D(r3)`
// 0x824ED780 (r11 = 1), disc `stb r11,0x79(r3)` 0x824CDB74, then one post through the GUI manager
// (`bl sub_823333B0` 0x824ED794 / `bl sub_8232C4A0` 0x824CDB88). The mode's own update (slot 7, TU3
// 0x824EC448 -> sub_824ED7C8 `lbz r11,0x7D(r3)` 0x824ED7D8 / disc 0x824CC9E0 `lbz r8,0x79(r31)`
// 0x824CCA4C) acts on the mark: the close TU3 sub_824ED850 / disc sub_824CDBB8 (Lua `CloseMap`, the
// switch home when the map was opened from the world, `MapScene_Present(H, 0)` 0x824ED99C /
// 0x824CDCEC, which map_table_hooks.cpp states), then the mode pops itself (`bl sub_8250AFD0`
// 0x824ED810 / `bl sub_824EAB78` 0x824CCA80). The map's Lua reaches the same function from B at
// its top level and from START (worldmap/input.lua ZoomOut, ExitToGame); those stay the pad's.
//
// WHICH MODE. The game mode stack states its top: a push calls slot 8 (LEAVE) on the old top and
// slot 5 (ENTER) on the new (TU3 sub_8242BD78 `lwz r8,0x20(r9)` / `bctrl` 0x8242BDB0..0x8242BDB8,
// `lwz r10,0x14(r11)` / `bctrl` 0x8242BDD0..0x8242BDD8; disc sub_8240E7A0 0x8240E7D8 / 0x8240E7F8),
// a pop of the top calls LEAVE on it and ENTER on the one beneath (sub_8242BDF8 0x8242BE94 /
// 0x8242BEBC; disc sub_8240E820 0x8240E8BC / 0x8240E8E4), and the stack's teardown calls LEAVE on
// the top (sub_8242C220 0x8242C250 / disc sub_8240EC48 0x8240EC78). The world map's ENTER and LEAVE
// (slots 5 / 8 of 0x82094918 / 0x82092E14, theirs alone) are map_input.cpp's rex_WorldMap_Enter /
// rex_WorldMap_Leave, so the map they last entered is the top: EnteredWorldMap(). Its update runs
// only on top, and a mark made with any other mode on top would wait for the next time it does, so
// with none entered the lever refuses.
//
// GUI.ToggleWorldMap IS NOT A CLOSE: with mode 12 on top it is a bare pop (`li r4,0xC` / `bl
// sub_8242BDF8` 0x8254D0F8..0x8254D100 / disc `bl sub_8240E820` 0x8251D310) whose remove slot (slot
// 8, TU3 0x824EC590 / disc 0x824CCB58) only takes the map's two input processes off the input
// manager: the scene stays presented and nothing can reach the map again.

#include <cstdint>

#include <rex/logging.h>
#include <rex/ppc.h>

#include "box_answers.h"
#include "mod_seam.h"
#include "../../vfs/include/fable3_guest_build.h"

namespace refii::fable3 {

bool AnswerWorldMapClose(PPCContext& ctx, uint8_t* base, const char* action) {
  const char* player = action + sizeof(kWorldMapCloseAction) - 1u;
  if ((player[0] != '1' && player[0] != '2') || player[1] != '\0') {
    REXLOG_WARN("[fable3-world-map] '{}' names no player; dropped", action);
    return false;
  }
  const uint32_t map = EnteredWorldMap();
  if (map == 0u) {
    REXLOG_INFO("[fable3-world-map] close asked by player {}: refused, no world map mode is entered", player[0]);
    return false;
  }
  PPCContext work = seam::Frame(ctx);
  work.r3.u64 = map;
  work.r4.u64 = 0u;
  if (!seam::CallAt(work, base, refii::guest::Pick(0x824ED768u, 0x824CDB60u))) {
    REXLOG_WARN("[fable3-world-map] close asked by player {}: WorldMap.Exit is not a recompiled function", player[0]);
    return false;
  }
  REXLOG_INFO("[fable3-world-map] close asked by player {}: WorldMap.Exit({:08X}) called", player[0], map);
  return true;
}

}  // namespace refii::fable3
