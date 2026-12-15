// refii — the render twins' world matrices a title states (core/twin_matrix_state.h).
//
// Written on the guest's threads (the render-message and render threads its writers run on), read
// on Godot's: each entry is copied whole under the lock, so a reader never sees half a matrix.

#include "core/twin_matrix_state.h"

#include <array>
#include <cstring>
#include <mutex>
#include <unordered_map>

namespace {

std::mutex g_lock;
std::unordered_map<uint32_t, std::array<float, 12>> g_matrices;

}  // namespace

extern "C" {

void refii_bridge_twin_matrix_state(uint32_t twin, const float* rows) {
  if (twin == 0u || rows == nullptr) {
    return;
  }
  std::array<float, 12> matrix;
  std::memcpy(matrix.data(), rows, sizeof(matrix));
  std::lock_guard<std::mutex> guard(g_lock);
  g_matrices[twin] = matrix;
}

void refii_bridge_twin_matrix_forget(uint32_t twin) {
  std::lock_guard<std::mutex> guard(g_lock);
  g_matrices.erase(twin);
}

uint32_t refii_bridge_twin_matrix(uint32_t twin, float* out) {
  if (out == nullptr) {
    return 0u;
  }
  std::lock_guard<std::mutex> guard(g_lock);
  const auto found = g_matrices.find(twin);
  if (found == g_matrices.end()) {
    return 0u;
  }
  std::memcpy(out, found->second.data(), sizeof(float) * 12u);
  return 1u;
}

}  // extern "C"
