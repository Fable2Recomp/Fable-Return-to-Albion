// refii — each spell manager's d-pad slots as the guest's own validator leaves them.
//
// In librefii_vfs, not the hook set: the payload states on the guest's thread
// (hooks/spell_slots_stated.cpp) and the host bridge reads (hud_feed.cpp RefiiHostGetSpellSlots),
// both through the C entries in core/payload_bridge_fable2.h.

#include <cstdint>
#include <mutex>

#include "core/payload_bridge_fable2.h"

namespace {

struct StatedSlots {
  uint32_t owner = 0u;
  uint32_t manager = 0u;
  uint32_t serial = 0u;
  int8_t slots[5] = {-1, -1, -1, -1, -1};
};

/// The heroes plus the few casting NPCs; a full table gives up its least recently stated entry.
constexpr uint32_t kEntries = 16u;

std::mutex g_lock;
StatedSlots g_entries[kEntries];
uint32_t g_serial = 0u;

}  // namespace

extern "C" {

void refii_bridge_spell_slots_stated(uint32_t owner, uint32_t manager, const int8_t* slots) {
  if (owner == 0u || manager == 0u || slots == nullptr) {
    return;
  }
  std::lock_guard<std::mutex> lock(g_lock);
  StatedSlots* target = nullptr;
  StatedSlots* oldest = &g_entries[0];
  for (StatedSlots& entry : g_entries) {
    if (entry.owner == owner) {
      target = &entry;
      break;
    }
    if (entry.serial < oldest->serial) {
      oldest = &entry;
    }
  }
  if (target == nullptr) {
    target = oldest;
  }
  target->owner = owner;
  target->manager = manager;
  target->serial = ++g_serial;
  for (uint32_t i = 0u; i < 5u; ++i) {
    target->slots[i] = slots[i];
  }
}

int32_t refii_bridge_spell_slots(uint32_t owner, uint32_t* manager, int8_t* slots) {
  if (owner == 0u) {
    return 0;
  }
  std::lock_guard<std::mutex> lock(g_lock);
  for (const StatedSlots& entry : g_entries) {
    if (entry.owner != owner) {
      continue;
    }
    if (manager != nullptr) {
      *manager = entry.manager;
    }
    if (slots != nullptr) {
      for (uint32_t i = 0u; i < 5u; ++i) {
        slots[i] = entry.slots[i];
      }
    }
    return 1;
  }
  return 0;
}

}  // extern "C"
