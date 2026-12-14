// refii — each entity's lighting zone as the guest's zone setter leaves its renderable. In librefii_vfs:
// the payload states (hooks/light_zone_stated.cpp), the host bridge reads (entity_feed.cpp), through the
// C entries in core/payload_bridge_fable2.h.

#include <cstdint>
#include <mutex>
#include <unordered_map>

#include "core/payload_bridge_fable2.h"

namespace {

std::mutex g_lock;
std::unordered_map<uint32_t, uint32_t> g_zones;

}  // namespace

extern "C" {

void refii_bridge_light_zone_stated(uint32_t entity, uint32_t zone) {
  std::lock_guard<std::mutex> lock(g_lock);
  g_zones[entity] = zone;
}

void refii_bridge_light_zone_forget(uint32_t entity) {
  std::lock_guard<std::mutex> lock(g_lock);
  g_zones.erase(entity);
}

int32_t refii_bridge_light_zone(uint32_t entity, uint32_t* zone) {
  std::lock_guard<std::mutex> lock(g_lock);
  const auto it = g_zones.find(entity);
  if (it == g_zones.end()) {
    return 0;
  }
  if (zone != nullptr) {
    *zone = it->second;
  }
  return 1;
}

}  // extern "C"
