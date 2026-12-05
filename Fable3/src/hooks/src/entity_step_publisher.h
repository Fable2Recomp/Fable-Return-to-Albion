#pragma once

#include <cstdint>

namespace refii::fable3 {

/// P4.2 coherent guest-thread entity delta, attachment, and comp-84 collectable snapshot publisher.
/// Defined in view_feed.cpp; called from HF update and App_TickInput FE/pause fallback.
void PublishEntityStep(uint8_t* base, bool from_hf);

}  // namespace refii::fable3
