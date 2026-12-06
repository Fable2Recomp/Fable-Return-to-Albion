#pragma once

// refii — shared guest WaitForFlags present-pacing helper (src/runtime/include/core/present_pacing_common.h).
// Keeps generated payload sources free of host C++ ABI imports by relying exclusively on STL
// chrono/thread primitives and C bridge exports.

#include <chrono>
#include <cstdint>
#include <thread>

#include "core/rex_payload_bridge.h"

namespace refii::pacing {

inline bool ShouldSpinOnSpinWait() {
  return refii_bridge_host_clock_driven() == 0;
}

inline void YieldShort() {
  std::this_thread::sleep_for(std::chrono::microseconds(250));
}

}  // namespace refii::pacing
