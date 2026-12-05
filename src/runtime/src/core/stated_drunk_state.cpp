#include "core/stated_drunk_state.h"

#include <atomic>
#include <mutex>

namespace {

std::mutex g_drunk_lock;
uint32_t g_drunk_mask = 0u;
uint32_t g_drunk_generation = 1u;
bool g_drunk_needs_poll = false;

}  // namespace

extern "C" {

void refii_bridge_drunk_set_mask(uint32_t mask) {
  std::lock_guard<std::mutex> lock(g_drunk_lock);
  if (g_drunk_mask != mask) {
    g_drunk_mask = mask;
    ++g_drunk_generation;
  }
  g_drunk_needs_poll = (mask != 0u);
}

void refii_bridge_drunk_note_activity(void) {
  std::lock_guard<std::mutex> lock(g_drunk_lock);
  g_drunk_needs_poll = true;
  ++g_drunk_generation;
}

int32_t refii_bridge_drunk_needs_poll(void) {
  std::lock_guard<std::mutex> lock(g_drunk_lock);
  return (g_drunk_needs_poll || g_drunk_mask != 0u) ? 1 : 0;
}

void refii_bridge_drunk_read(RefiiDrunkState* out) {
  if (out == nullptr) {
    return;
  }
  std::lock_guard<std::mutex> lock(g_drunk_lock);
  out->generation = g_drunk_generation;
  out->drunk_mask = g_drunk_mask;
}

void refii_bridge_drunk_clear(void) {
  std::lock_guard<std::mutex> lock(g_drunk_lock);
  g_drunk_mask = 0u;
  g_drunk_needs_poll = true;
  ++g_drunk_generation;
}

}  // extern "C"
