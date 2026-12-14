// The backbuffer's size as the guest's stores state it (hooks/backbuffer_stated.cpp).
#pragma once

#include <cstdint>

namespace refii::vfs {

/// Stated-value keys (core/payload_bridge.h): the backbuffer's width and height in pixels, 0 until stated.
constexpr uint32_t kStatedBackbufferWidth = 59u;
constexpr uint32_t kStatedBackbufferHeight = 60u;

}  // namespace refii::vfs
