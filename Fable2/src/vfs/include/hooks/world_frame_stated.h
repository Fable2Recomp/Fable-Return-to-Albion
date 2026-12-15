// The guest's world frame counter as its writers state it (hooks/world_frame_stated.cpp).
#pragma once

#include <cstdint>

namespace refii::vfs {

/// `dword_83319650` (disc `dword_8331950C`, Timing.GetWorldFrame): the play-game update count.
uint32_t GuestWorldFrame();

}  // namespace refii::vfs
