// refii - Fable 3 keeps ten saved games, not five (the user's rule change, as Fable 2's six became
// ten: frontend_stated.cpp). Engine_Title.Fable3.SaveSlots states the same number for Godot.
//
// THE GUEST'S LIMIT is a compiled 5 at five compares per build, and nowhere else (TU3, disc after the
// slash; both builds the same instruction for instruction at each site):
//   - the save create sub_822F85A8 / sub_822F4D00: `bl sub_822F5BD0` / `cmpwi cr6,r3,5` / `bge`
//     0x822F85F8..0x822F8600 / 0x822F4D50..0x822F4D58; at the limit it returns 0 (`li r3,0`
//     0x822F8738 / 0x822F4E90) and no package is made;
//   - the front end's continue sub_82318D30 / sub_82312520 (nothing to continue): `bl sub_822F5BD0`
//     / `cmplwi cr6,r3,5` / `blt` 0x82318FD8..0x82318FE0 / 0x823128D4..0x823128DC; at the limit the
//     limit box (0x82318FE4 / 0x823128E0);
//   - the splash's accept sub_82319C38 / sub_82313128: `bl sub_822F5BD0` / `cmplwi cr6,r3,5` / `blt`
//     0x82319EA4..0x82319EAC / 0x823133F4..0x823133FC; at the limit the limit box (0x82319EB0 /
//     0x82313400);
//   - the Options' A arm sub_825F60A8 / sub_825CB588, page 1 row 3 (New Game), on the box's save
//     count +72 (base: the COptionsMenuBox): `lwz r11,0x48(r31)` / `cmpwi cr6,r11,5` / `blt`
//     0x825F63BC..0x825F63C8 / 0x825CB894..0x825CB8A0; at the limit the query with
//     TEXT_GUI_OPTIONS_NEWGAME_CANNOT_LIMIT (0x825F63CC / 0x825CB8A4), else ..._CONFIRM;
//   - the Options' Show sub_825F4408 / sub_825C98D8, the same +72: `lwz r11,0x48(r31)` / `cmpwi
//     cr6,r11,5` / `blt` 0x825F46FC..0x825F4704 / 0x825C9C5C..0x825C9C64; at the limit it dims the
//     New Game row (0x825F4708 / 0x825C9C68).
// The count sub_822F5BD0 / sub_822F2370 enumerates every content-type-1 package of the user into a
// 150-entry buffer (`XamContentCreateEnumerator(.., 150, ..)`, `XEnumerate(.., 0xB478, ..)` =
// 150 x 0x134) and has five callers per build: the four sites above and the Options' store of +72
// (0x825F6B2C / 0x825C97B0). The save list behind the room (sub_822F5388 / sub_822F1B40,
// Lua_Global_GetExistingSaveGameNames) grows vectors, so no guest buffer is sized by the limit.
//
// RefiiF3SaveLimitReached sits on each compare with the count's register and answers the compare's
// question against ten; the config sends true to the compare's at-limit branch and false to its other,
// so every site keeps its own consequence and all five move together.

#include <atomic>
#include <cstdint>

#include <rex/logging.h>
#include <rex/ppc.h>

namespace {

/// The saved games Fable 3 keeps (Engine_Title.Fable3.SaveSlots).
constexpr uint32_t kSaveSlots = 10u;

}  // namespace

bool RefiiF3SaveLimitReached(PPCRegister& count) {
  static std::atomic<bool> said{false};
  if (!said.exchange(true)) {
    REXLOG_INFO("[fable3-saves] the save limit is {} (a compare met {} saves)", kSaveSlots, count.u32);
  }
  return count.u32 >= kSaveSlots;
}
