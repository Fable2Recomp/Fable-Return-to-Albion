// refii — per-entity morph generation tracking and animation/cone runtime toggles
// (core/payload_bridge.h).

#include <atomic>
#include <cstdint>
#include <mutex>
#include <unordered_map>

#include "core/payload_bridge.h"

namespace {

std::mutex g_morph_gen_lock;
std::unordered_map<uint32_t, uint32_t> g_morph_generations;

std::atomic<int32_t> g_keep_animated_in_view{1};
std::atomic<float> g_viewport_aspect{0.0f};

}  // namespace

extern "C" {

void refii_bridge_morph_touch(uint32_t entity) {
  if (entity == 0u) {
    return;
  }
  {
    std::lock_guard<std::mutex> guard(g_morph_gen_lock);
    uint32_t& gen = g_morph_generations[entity];
    ++gen;
    if (gen == 0u) {
      gen = 1u;
    }
  }
  refii_bridge_appearance_mark_dirty(entity, REFII_APPEARANCE_DIRTY_MORPH_STATE);
}

uint32_t refii_bridge_morph_generation(uint32_t entity) {
  if (entity == 0u) {
    return 0u;
  }
  std::lock_guard<std::mutex> guard(g_morph_gen_lock);
  const auto it = g_morph_generations.find(entity);
  return it != g_morph_generations.end() ? it->second : 0u;
}

void refii_bridge_morph_clear(void) {
  std::lock_guard<std::mutex> guard(g_morph_gen_lock);
  g_morph_generations.clear();
}

void refii_bridge_set_keep_animated_in_view(int32_t enabled) {
  g_keep_animated_in_view.store(enabled != 0 ? 1 : 0, std::memory_order_release);
}

int32_t refii_bridge_keep_animated_in_view(void) {
  return g_keep_animated_in_view.load(std::memory_order_acquire);
}

void refii_bridge_set_viewport_aspect(float aspect) {
  g_viewport_aspect.store(aspect > 0.0f ? aspect : 0.0f, std::memory_order_release);
}

float refii_bridge_viewport_aspect(void) {
  return g_viewport_aspect.load(std::memory_order_acquire);
}

}  // extern "C"
