// The spells menu's open flags as its own open, close and owner constructor state them
// (hooks/spells_menu_stated.cpp).
#pragma once

#include <cstdint>

namespace refii::vfs {

/// Whether the spells menu of `quick` (the GUI owner `*(GUI+28)`) is open for the player whose id
/// (`player+36`) is `which` — 2 player two, anything else player one.
bool StatedSpellsMenuOpen(uint32_t quick, uint32_t which);

}  // namespace refii::vfs
