#pragma once

#include "core/payload_bridge.h"

namespace refii::core {

/// Thin C++ wrapper over `stated_morph_state.cpp` for per-entity morph generations and
/// runtime animation/visibility cone flags across the shared `refii_runtime` boundary.
inline void TouchEntityMorph(uint32_t entity) {
  refii_bridge_morph_touch(entity);
}

inline uint32_t GetEntityMorphGeneration(uint32_t entity) {
  return refii_bridge_morph_generation(entity);
}

inline void ClearStatedMorphState() {
  refii_bridge_morph_clear();
}

inline void SetKeepAnimatedInView(bool enabled) {
  refii_bridge_set_keep_animated_in_view(enabled ? 1 : 0);
}

inline bool KeepAnimatedInView() {
  return refii_bridge_keep_animated_in_view() != 0;
}

inline void SetViewportAspect(float aspect) {
  refii_bridge_set_viewport_aspect(aspect);
}

inline float GetViewportAspect() {
  return refii_bridge_viewport_aspect();
}

}  // namespace refii::core
