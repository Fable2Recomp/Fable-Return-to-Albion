// refii — the rig loop's view-gate answer per entity (core/stated_pose_bridge.h).

#include <cstdint>
#include <mutex>
#include <unordered_map>

#include "core/stated_pose_bridge.h"

namespace {

std::mutex g_gate_lock;
std::unordered_map<uint32_t, uint8_t> g_gate_answers;

}  // namespace

extern "C" {

void refii_bridge_pose_gate_stated(uint32_t entity, uint32_t posed) {
  if (entity == 0u) {
    return;
  }
  std::lock_guard<std::mutex> guard(g_gate_lock);
  g_gate_answers[entity] = posed != 0u ? 1u : 0u;
}

uint32_t refii_bridge_pose_gate_answer(uint32_t entity) {
  std::lock_guard<std::mutex> guard(g_gate_lock);
  const auto it = g_gate_answers.find(entity);
  return it != g_gate_answers.end() ? it->second : 2u;
}

void refii_bridge_pose_gate_clear(void) {
  std::lock_guard<std::mutex> guard(g_gate_lock);
  g_gate_answers.clear();
}

}  // extern "C"
