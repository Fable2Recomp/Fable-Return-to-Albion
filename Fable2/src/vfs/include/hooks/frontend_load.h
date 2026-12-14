// THE LOAD GAME ROW AND ITS FAN, PORTED (hooks/gui_screen_stub_frontend_load.cpp): the main menu's "Load
// Game" arm and its load card's A are levers that make the arms' game calls and state what follows; the
// fan is Godot's.
#pragma once

#include <cstdint>

#include <rex/ppc/context.h>

namespace refii::vfs {

/// `FrontEndRow:Load Game` — the save list taken from the device and stated, then `@FrontEnd.Row` ("Load
/// Game", outcome, count): `fan` two or more saves (Godot opens its fan), `loaded` the one save loads,
/// `warning` a stated warning carries the rest. False while the front end is not up (queued).
bool DispatchLoadGame(PPCContext& ctx, uint8_t* base);

/// `LoadSave:<index>` — A on a load card: the device check, the save's header read again, then the load
/// or the warning that says why not. States `@FrontEnd.Row` ("LoadSave", `loaded` | `warning`, index).
bool DispatchLoadSave(PPCContext& ctx, uint8_t* base, uint32_t index);

}  // namespace refii::vfs
