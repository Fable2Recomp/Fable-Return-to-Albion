// refii — sparse Modern lighting & weather event streams (core/payload_bridge.h).
// Bounded mutex-protected ring buffers with atomic pending counts so idle frames drain in O(1)
// without acquiring a lock. On ring overflow, the oldest un-drained entry is overwritten so the
// latest state always wins.

#include <algorithm>
#include <array>
#include <atomic>
#include <cstdint>
#include <mutex>

#include "core/payload_bridge.h"

namespace {

constexpr uint32_t kMaxLightEvents = 256u;
constexpr uint32_t kMaxSnowEvents = 8u;

template <typename T, uint32_t Capacity>
struct EventRing {
  std::mutex lock;
  std::array<T, Capacity> items{};
  uint32_t head = 0u;
  uint32_t count = 0u;
  std::atomic<uint32_t> pending{0u};

  void Push(const T& item) {
    std::lock_guard<std::mutex> guard(lock);
    const uint32_t tail = (head + count) % Capacity;
    items[tail] = item;
    if (count < Capacity) {
      ++count;
    } else {
      head = (head + 1u) % Capacity;
    }
    pending.store(count, std::memory_order_release);
  }

  uint32_t Drain(T* out, uint32_t max_items) {
    if (out == nullptr || max_items == 0u || pending.load(std::memory_order_acquire) == 0u) {
      return 0u;
    }
    std::lock_guard<std::mutex> guard(lock);
    const uint32_t n = std::min(count, max_items);
    for (uint32_t i = 0u; i < n; ++i) {
      out[i] = items[(head + i) % Capacity];
    }
    head = (head + n) % Capacity;
    count -= n;
    pending.store(count, std::memory_order_release);
    return n;
  }

  void Clear() {
    std::lock_guard<std::mutex> guard(lock);
    head = 0u;
    count = 0u;
    pending.store(0u, std::memory_order_release);
  }
};

EventRing<RefiiLightStateChangeEvent, kMaxLightEvents> g_light_ring;
EventRing<RefiiSnowPushEvent, kMaxSnowEvents> g_snow_ring;

}  // namespace

extern "C" {

void refii_bridge_lighting_push_light_state(const RefiiLightStateChangeEvent* ev) {
  if (ev == nullptr) {
    return;
  }
  g_light_ring.Push(*ev);
}

uint32_t refii_bridge_lighting_drain_light_states(RefiiLightStateChangeEvent* out_events,
                                                  uint32_t max_events) {
  return g_light_ring.Drain(out_events, max_events);
}

void refii_bridge_lighting_push_snow_pushes(const RefiiSnowPushEvent* ev) {
  if (ev == nullptr) {
    return;
  }
  g_snow_ring.Push(*ev);
}

uint32_t refii_bridge_lighting_drain_snow_pushes(RefiiSnowPushEvent* out_events,
                                                 uint32_t max_events) {
  return g_snow_ring.Drain(out_events, max_events);
}

void refii_bridge_lighting_clear(void) {
  g_light_ring.Clear();
  g_snow_ring.Clear();
}

}  // extern "C"
