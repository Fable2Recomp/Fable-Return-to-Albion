// refii — ONE-TIME COLLECTABLES PER PLAYER (Fable 3's CECOneTimeCollectable, `sub_82948D70`):
// a silver key one player has taken stays in the world for the other, shown only to whoever still
// needs it, and goes once both have it. Which hero has taken a key is a fact of THIS world: the took mark
// `refii.took.<hero id>.<UniqueID>` in player one's store, written beside the host's save
// (core/mpsave_marks_rule.h). The same marks answer for the silver-key chests (refii_bridge_took).
//
// The payload (coop_world_hooks.cpp) tracks the live key entities by address and UniqueID;
// the host bridge reads each one's taken mask for Godot, which hides the key in the view of the
// player who has it. Here, in refii_vfs, because both link it.

#include <cstdint>
#include <cstdio>
#include <cstring>
#include <mutex>
#include <string>
#include <unordered_map>

#include "core/mpsave_marks_rule.h"
#include "core/payload_bridge_fable2.h"

namespace {

struct State {
  std::mutex mutex;
  std::unordered_map<uint32_t, uint64_t> keys;  // entity address -> UniqueID
};

State& Tables() {
  static State state;
  return state;
}

uint32_t MaskOf(uint64_t uid) {
  uint32_t mask = 0u;
  for (int32_t player = 1; player <= 2; ++player) {
    if (refii_bridge_took(player, uid) != 0) {
      mask |= 1u << (player - 1);
    }
  }
  return mask;
}

}  // namespace

extern "C" void refii_bridge_collectable_track(uint32_t address, uint64_t uid) {
  State& s = Tables();
  std::lock_guard lock(s.mutex);
  s.keys[address] = uid;
}

extern "C" void refii_bridge_collectable_forget(uint32_t address) {
  State& s = Tables();
  std::lock_guard lock(s.mutex);
  s.keys.erase(address);
}

extern "C" uint32_t refii_bridge_collectable_mask(uint64_t uid) { return MaskOf(uid); }

extern "C" void refii_bridge_collectable_take(int32_t player, uint64_t uid) { refii_bridge_take(player, uid); }

extern "C" int32_t refii_bridge_took(int32_t player, uint64_t uid) {
  if ((player != 1 && player != 2) || uid == 0u) {
    return 0;
  }
  const uint64_t id = refii_bridge_hero_id(player);
  const std::string key = refii::mpsave::TookKey(id, uid);
  float value = 0.0f;
  return refii_bridge_player_get(refii::mpsave::TookStore(player, id), key.c_str(), key.size(), &value) != 0 &&
                 value > 0.5f
             ? 1
             : 0;
}

extern "C" void refii_bridge_take(int32_t player, uint64_t uid) {
  if ((player != 1 && player != 2) || uid == 0u) {
    return;
  }
  const uint64_t id = refii_bridge_hero_id(player);
  const std::string key = refii::mpsave::TookKey(id, uid);
  refii_bridge_player_write(refii::mpsave::TookStore(player, id), key.c_str(), key.size(), 1.0f, 0, 1);
}

extern "C" uint32_t refii_bridge_collectable_masks(uint32_t* out, uint32_t capacity) {
  State& s = Tables();
  std::unordered_map<uint32_t, uint64_t> keys;
  {
    std::lock_guard lock(s.mutex);
    keys = s.keys;
  }
  uint32_t written = 0;
  for (const auto& [address, uid] : keys) {
    const uint32_t mask = MaskOf(uid);
    if (mask == 0u) {
      continue;
    }
    if (written + 2u > capacity) {
      break;
    }
    out[written++] = address;
    out[written++] = mask;
  }
  return written / 2u;
}
