// The display box the GUI's router shows, as the box queues' own writes state it
// (hooks/display_box_router_stated.cpp).
#pragma once

#include <cstdint>

namespace refii::vfs {

/// The box the router hands input to: queue A's current box; none while A has a box waiting;
/// else queue B's current box. 0 when none.
uint32_t StatedShowingDisplayBox();

/// A box pushed onto `queue` (the push's r30); counts queue A's waiting boxes.
void DisplayBoxQueued(uint32_t queue);

}  // namespace refii::vfs
