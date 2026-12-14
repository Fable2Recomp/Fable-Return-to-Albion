// The menu box as its own populate and close state it (hooks/menu_box_stated.cpp).
#pragma once

#include <cstdint>

namespace refii::vfs {

/// rex_lhMenuBox_Populate returned 1 for `box` (r3, the controller `*(guiOwner+56)`).
void MenuBoxOpened(uint32_t box);

/// rex_lhMenuBox_Close is about to run on `box` (r3).
void MenuBoxClosing(uint32_t box);

/// The controller last populated and not closed since, 0 for none. An object to CALL.
uint32_t StatedMenuBox();

}  // namespace refii::vfs
