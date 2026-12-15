// The expression wheel's open byte as its writers state it (hooks/wheel_open_stated.cpp).
#pragma once

#include <cstdint>

namespace refii::vfs {

/// Whether the expression wheel of `quick` (the GUI owner `*(GUI+28)`) is open.
bool StatedWheelOpen(uint32_t quick);

}  // namespace refii::vfs
