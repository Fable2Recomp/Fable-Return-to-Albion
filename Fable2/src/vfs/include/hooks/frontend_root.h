// THE MAIN MENU'S ROWS, PORTED (hooks/gui_screen_stub_frontend_root.cpp): the menu's dispatcher (root
// vtable +16) is a stub and each row Godot activates is a lever, `FrontEndRow:<row>`, that runs the row's
// game logic as direct calls and states what follows (`@FrontEnd.Row`).
#pragma once

#include <cstdint>
#include <string>

#include <rex/ppc/context.h>

namespace refii::vfs {

/// The values the main menu's arms read for their calls (gui_screen_stub_frontend_root.cpp): the save
/// manager `*(*(app+12)+40)` (0 while the front end's state is not built), the session's pad
/// `dword_83496AF8` / disc `dword_83496934`, whether that pad is signed in (`dword_83496A70` /
/// `dword_834968D8`), the front-end GUI `*(*(app+8)+0x50)` the commits take, and the arms' device check —
/// the user's mapped device reads 1167 from `XamContentGetDeviceState`.
uint32_t FrontEndSaveManager(uint8_t* base);
uint32_t FrontEndSessionPad(uint8_t* base);
bool FrontEndPadSignedIn(uint8_t* base, uint32_t pad);
uint32_t FrontEndGuiObject(uint8_t* base);
bool FrontEndDeviceRemoved(PPCContext& ctx, uint8_t* base, uint32_t manager, uint32_t pad);

/// `FrontEndRow:<row>` for "New Game", "SubtitlesOn", "SubtitlesOff" and "Downloadable Content". False
/// while the front end is not up (the lever stays queued); true for any other row (refused, logged).
bool DispatchFrontEndRow(PPCContext& ctx, uint8_t* base, const std::string& row);

/// `NewGame:<boy|girl>` — the gender card's A: the device check (a pulled device states its warning, whose
/// accept commits), then the commit as the boy or the girl. False while the front end is not up (queued).
bool DispatchNewGame(PPCContext& ctx, uint8_t* base, bool female);

/// The session's pad's sign-in, as the main menu's activate found it (its `+205` snapshot); called by the
/// activate's hook before the activate runs. The Update states a sign-in or sign-out since as its warning.
void FrontEndMenuSignInNoted(uint8_t* base);

/// `FrontEndToTitle` — the main menu's outro after B at the list's root ended: the title made active.
bool DispatchFrontEndToTitle(PPCContext& ctx, uint8_t* base);

/// `Language:<id>` — a language row: the language set, the profile's setting written, the menu activated
/// again. False while the main menu is not built (queued).
bool DispatchLanguage(PPCContext& ctx, uint8_t* base, uint32_t id);

}  // namespace refii::vfs
