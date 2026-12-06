// refii — the view a title states, and the host's world-build hold (core/payload_bridge.h).
//
// Both cross from a title's hooks (the payload) to its host bridge, which live in different
// modules: the hook sees the guest's call, the bridge answers the shell. Neither knows a title.

#include <array>
#include <atomic>
#include <cstdint>
#include <cstring>
#include <mutex>

#include "core/payload_bridge.h"

namespace {

// Wait-free odd/even seqlocked snapshots so Godot's render thread reads with zero mutex lock.
std::mutex g_camera_write_mutex;
std::atomic<uint32_t> g_camera_seq{0u};
std::array<std::atomic<float>, 11> g_camera{};
std::atomic<bool> g_camera_stated{false};

std::mutex g_camera_pair_write_mutex;
std::atomic<uint32_t> g_camera_pair_seq{0u};
std::array<std::atomic<float>, 22> g_camera_pair{};
std::atomic<bool> g_camera_pair_stated{false};

std::atomic<int32_t> g_world_build_pending{0};

}  // namespace

extern "C" void refii_bridge_camera_stated(const float* position, const float* up,
                                           const float* forward, float horizontal_fov,
                                           int32_t snap) {
  if (position == nullptr || up == nullptr || forward == nullptr) {
    return;
  }

  std::lock_guard<std::mutex> lock(g_camera_write_mutex);
  const uint32_t seq = g_camera_seq.load(std::memory_order_relaxed);
  g_camera_seq.store(seq + 1u, std::memory_order_release);
  std::atomic_thread_fence(std::memory_order_seq_cst);
  for (int i = 0; i < 3; ++i) {
    g_camera[i].store(position[i], std::memory_order_relaxed);
    g_camera[3 + i].store(up[i], std::memory_order_relaxed);
    g_camera[6 + i].store(forward[i], std::memory_order_relaxed);
  }
  g_camera[9].store(horizontal_fov, std::memory_order_relaxed);
  g_camera[10].store(snap != 0 ? 1.0f : 0.0f, std::memory_order_relaxed);
  g_camera_stated.store(true, std::memory_order_relaxed);
  g_camera_seq.store(seq + 2u, std::memory_order_release);
}

extern "C" int32_t refii_bridge_camera_read(float* out) {
  if (out == nullptr) {
    return 0;
  }

  float scratch[11];
  for (int attempt = 0; attempt < 32; ++attempt) {
    const uint32_t s1 = g_camera_seq.load(std::memory_order_acquire);
    if ((s1 & 1u) != 0u) {
      continue;
    }
    if (!g_camera_stated.load(std::memory_order_relaxed)) {
      if (g_camera_seq.load(std::memory_order_acquire) == s1) {
        return 0;
      }
      continue;
    }
    for (size_t i = 0; i < 11u; ++i) {
      scratch[i] = g_camera[i].load(std::memory_order_relaxed);
    }
    std::atomic_thread_fence(std::memory_order_acquire);
    if (g_camera_seq.load(std::memory_order_relaxed) == s1) {
      std::memcpy(out, scratch, sizeof(scratch));
      return 1;
    }
  }
  return 0;
}

extern "C" void refii_bridge_camera_pair_stated(const float* live, const float* previous) {
  if (live == nullptr || previous == nullptr) {
    return;
  }

  std::lock_guard<std::mutex> lock(g_camera_pair_write_mutex);
  const uint32_t seq = g_camera_pair_seq.load(std::memory_order_relaxed);
  g_camera_pair_seq.store(seq + 1u, std::memory_order_release);
  std::atomic_thread_fence(std::memory_order_seq_cst);
  for (size_t i = 0; i < 11u; ++i) {
    g_camera_pair[i].store(live[i], std::memory_order_relaxed);
    g_camera_pair[11u + i].store(previous[i], std::memory_order_relaxed);
  }
  g_camera_pair_stated.store(true, std::memory_order_relaxed);
  g_camera_pair_seq.store(seq + 2u, std::memory_order_release);
}

extern "C" int32_t refii_bridge_camera_pair_read(float* out) {
  if (out == nullptr) {
    return 0;
  }

  float scratch[22];
  for (int attempt = 0; attempt < 32; ++attempt) {
    const uint32_t s1 = g_camera_pair_seq.load(std::memory_order_acquire);
    if ((s1 & 1u) != 0u) {
      continue;
    }
    if (!g_camera_pair_stated.load(std::memory_order_relaxed)) {
      if (g_camera_pair_seq.load(std::memory_order_acquire) == s1) {
        return 0;
      }
      continue;
    }
    for (size_t i = 0; i < 22u; ++i) {
      scratch[i] = g_camera_pair[i].load(std::memory_order_relaxed);
    }
    std::atomic_thread_fence(std::memory_order_acquire);
    if (g_camera_pair_seq.load(std::memory_order_relaxed) == s1) {
      std::memcpy(out, scratch, sizeof(scratch));
      return 1;
    }
  }
  return 0;
}

extern "C" void refii_bridge_set_world_build_pending(int32_t pending) {
  g_world_build_pending.store(pending != 0 ? 1 : 0, std::memory_order_release);
}

extern "C" int32_t refii_bridge_world_build_pending(void) {
  return g_world_build_pending.load(std::memory_order_acquire);
}
