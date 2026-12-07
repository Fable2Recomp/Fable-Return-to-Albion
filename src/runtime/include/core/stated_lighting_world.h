#pragma once

#include "core/payload_bridge.h"

namespace refii::core {

/// Thin C++ wrapper over `stated_lighting_world.cpp` for pushing sparse lighting/snow events
/// across the shared `refii_runtime` boundary.
inline void PushLightStateChange(const RefiiLightStateChangeEvent& ev) {
  refii_bridge_lighting_push_light_state(&ev);
}

inline uint32_t DrainLightStateChanges(RefiiLightStateChangeEvent* out_events, uint32_t max_events) {
  return refii_bridge_lighting_drain_light_states(out_events, max_events);
}

inline void PushSnowPushes(const RefiiSnowPushEvent& ev) {
  refii_bridge_lighting_push_snow_pushes(&ev);
}

inline uint32_t DrainSnowPushEvents(RefiiSnowPushEvent* out_events, uint32_t max_events) {
  return refii_bridge_lighting_drain_snow_pushes(out_events, max_events);
}

inline void ClearStatedLightingWorld() {
  refii_bridge_lighting_clear();
}

}  // namespace refii::core
