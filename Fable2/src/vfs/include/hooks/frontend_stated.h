// The front end's stated model (hooks/frontend_stated.cpp): what the hooks in other files tell it.
#pragma once

#include <cstdint>

namespace refii::vfs {

/// After the main menu's activate (rex_lhGui_FrontendRoot_PopulateMainMenu, r3 `menu`).
void FrontEndMenuActivated(uint32_t menu);

/// The front end's two screens as their own activates stated them (the title's
/// `sub_826E30F0`, the main menu's `sub_826E1F70`, each with the screen in r3), 0 before the
/// activate ran or once the front-end GUI is gone. Objects to CALL, never to read.
uint32_t FrontEndTitleScreen();
uint32_t FrontEndMenuScreen();

/// The active one of the two (the title's while it is active, the main menu's while that is), 0
/// when the front end is not up or neither is active. `activation` counts the screens made active
/// across every front end (the construction's title, each switch): a new count is a new screen.
uint32_t FrontEndActiveScreen(uint32_t* activation);

/// Whether the front-end GUI exists (its constructor ran and its destructor has not).
bool FrontEndUp();

/// The session's pad (`dword_83496AF8` / disc `dword_83496934`) as its writers stated it: the title's A
/// (FrontEndNoteSessionPad) or an accepted invite. 0 until one has.
uint32_t FrontEndPad();

/// The TitleStart lever wrote `pad` as the session's (gui_screen_stub_frontend_title.cpp).
void FrontEndNoteSessionPad(uint32_t pad);

}  // namespace refii::vfs
