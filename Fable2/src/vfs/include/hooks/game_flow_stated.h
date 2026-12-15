// The game's GameFlow command stack as its own list writes state it (hooks/game_flow_stated.cpp).
#pragma once

#include <cstdint>

namespace refii::vfs {

/// The flow the game's holder publishes (`*(game+0x80)+4`), or 0 out of a game.
uint32_t StatedGameFlow();

/// The command on top of `flow` (its last push not yet erased), or 0 when the stack is empty.
uint32_t StatedGameFlowTop(uint32_t flow);

/// The commands on `flow`'s stack, top first, as many as fit in `out`; returns how many it holds.
uint32_t StatedGameFlowCommands(uint32_t flow, uint32_t* out, uint32_t capacity);

}  // namespace refii::vfs
