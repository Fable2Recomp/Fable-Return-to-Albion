// The game's own Lua state as its create and destroy state it (hooks/game_lua_state_stated.cpp).
#pragma once

#include <cstdint>

namespace refii::vfs {

/// The game's Lua state (`game+0xAC`), or 0 before Game_InitDatabases made it and after the
/// in-game state's shutdown destroyed it.
uint32_t StatedGameLuaState();

}  // namespace refii::vfs
