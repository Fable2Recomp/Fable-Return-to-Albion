// refii — the HUD sprites a title states (core/payload_bridge.h): each owner's screen sprites as its
// latest draw pass posted them, and the pass before.
//
// THE PREVIOUS PASS IS THE CONSUMER'S. The guest's sprite render object keeps the state the message
// before the newest one gave it: Fable 2's handler (render object vtable TU1 0x820F6E50 slot 5,
// sub_82A685F0) copies its rect and rotation (+116..+132) to +96..+112 when a message of a newer batch
// time arrives (0x82A6862C..0x82A68678), and its draw (slot 17, 0x82A67A78) blends the two by
// clamp((render time - previous time) / (newest time - previous time), 0, 1) (0x82A67B14..0x82A67B88,
// sub_82A67898). Colour and texture are the newest message's (stored once, +176 / +156). So a pass of
// the same frame as the current one replaces it without moving it to previous.
//
// It crosses from a title's hooks (the payload, on the guest's game thread) to the host bridge (on
// Godot's), which live in different modules; this is the one table both link. A statement replaces an
// owner whole under the lock, so a read never sees half a pass.

#include <algorithm>
#include <atomic>
#include <cstdint>
#include <cstring>
#include <mutex>
#include <utility>
#include <vector>

#include "core/payload_bridge.h"

namespace {

struct Pass {
  uint32_t frame = 0u;
  uint32_t count = 0u;
  float values[REFII_HUD_SPRITE_PASS_VALUES]{};
  uint32_t words[REFII_HUD_SPRITE_MAX * REFII_HUD_SPRITE_WORDS]{};
  float sprites[REFII_HUD_SPRITE_MAX * REFII_HUD_SPRITE_VALUES]{};
};

struct Owner {
  Pass current;
  Pass previous;
  bool has_previous = false;
};

struct OwnerEntry {
  uint64_t id = 0u;
  Owner owner;
};

std::mutex g_lock;
std::vector<OwnerEntry>* g_owners = nullptr;
std::atomic<uint32_t> g_serial{0u};

std::vector<OwnerEntry>& Owners() {
  if (g_owners == nullptr) {
    g_owners = new std::vector<OwnerEntry>();
  }
  return *g_owners;
}

uint32_t BumpSerialLocked() {
  uint32_t next = g_serial.load(std::memory_order_relaxed) + 1u;
  if (next == 0u || next == REFII_STATED_UNCHANGED_SENTINEL) {
    next = 1u;
  }
  g_serial.store(next, std::memory_order_release);
  return next;
}

uint64_t Id(uint32_t kind, uint32_t key) { return (static_cast<uint64_t>(kind) << 32) | key; }

}  // namespace

extern "C" {

void refii_bridge_hud_sprites_stated(uint32_t kind, uint32_t key, uint32_t frame, const float* pass_values,
                                     uint32_t count, const uint32_t* words, const float* values) {
  std::lock_guard<std::mutex> lock(g_lock);
  std::vector<OwnerEntry>& owners = Owners();
  BumpSerialLocked();
  const uint64_t id = Id(kind, key);
  auto it = std::lower_bound(owners.begin(), owners.end(), id,
                             [](const OwnerEntry& entry, uint64_t target) { return entry.id < target; });
  const bool found_exact = (it != owners.end() && it->id == id);
  if (count == 0u || words == nullptr || values == nullptr) {
    if (found_exact) {
      owners.erase(it);
    }
    return;
  }

  count = std::min(count, REFII_HUD_SPRITE_MAX);
  bool inserted = !found_exact;
  if (inserted) {
    it = owners.insert(it, OwnerEntry{id, Owner{}});
  }
  Owner& owner = it->owner;
  if (!inserted && owner.current.frame != frame) {
    owner.previous = owner.current;
    owner.has_previous = true;
  }

  Pass& pass = owner.current;
  pass.frame = frame;
  pass.count = count;
  if (pass_values != nullptr) {
    std::memcpy(pass.values, pass_values, sizeof(pass.values));
  } else {
    std::memset(pass.values, 0, sizeof(pass.values));
  }
  std::memcpy(pass.words, words, count * REFII_HUD_SPRITE_WORDS * sizeof(uint32_t));
  std::memcpy(pass.sprites, values, count * REFII_HUD_SPRITE_VALUES * sizeof(float));
}

uint32_t refii_bridge_hud_sprites_read(uint32_t known_serial, uint32_t* out_owner_words,
                                       float* out_owner_values, uint32_t max_owners,
                                       uint32_t* out_sprite_words, float* out_sprite_values,
                                       uint32_t max_sprites, uint32_t* out_serial) {
  const uint32_t current_serial = g_serial.load(std::memory_order_acquire);
  if (current_serial == 0u) {
    if (out_serial != nullptr) {
      *out_serial = 0u;
    }
    return known_serial == 0u ? 0u : 0u;
  }
  if (known_serial != 0u && known_serial == current_serial) {
    if (out_serial != nullptr) {
      *out_serial = current_serial;
    }
    return REFII_STATED_UNCHANGED_SENTINEL;
  }

  std::lock_guard<std::mutex> lock(g_lock);
  const std::vector<OwnerEntry>& owners = Owners();
  if (out_serial != nullptr) {
    *out_serial = g_serial.load(std::memory_order_relaxed);
  }
  if (out_owner_words == nullptr || out_owner_values == nullptr || out_sprite_words == nullptr ||
      out_sprite_values == nullptr) {
    return static_cast<uint32_t>(owners.size());
  }

  uint32_t written = 0u;
  uint32_t rows = 0u;
  for (const OwnerEntry& entry : owners) {
    const uint64_t id = entry.id;
    const Owner& owner = entry.owner;
    const uint32_t previous = owner.has_previous ? owner.previous.count : 0u;
    if (written >= max_owners || rows + owner.current.count + previous > max_sprites) {
      break;
    }

    uint32_t* w = out_owner_words + (written * REFII_HUD_SPRITE_OWNER_WORDS);
    w[0] = static_cast<uint32_t>(id >> 32);
    w[1] = static_cast<uint32_t>(id);
    w[2] = owner.current.frame;
    w[3] = owner.current.count;
    w[4] = owner.has_previous ? owner.previous.frame : 0u;
    w[5] = previous;
    float* v = out_owner_values + (written * 2u * REFII_HUD_SPRITE_PASS_VALUES);
    std::memcpy(v, owner.current.values, sizeof(owner.current.values));
    if (owner.has_previous) {
      std::memcpy(v + REFII_HUD_SPRITE_PASS_VALUES, owner.previous.values, sizeof(owner.previous.values));
    } else {
      std::memset(v + REFII_HUD_SPRITE_PASS_VALUES, 0, sizeof(owner.previous.values));
    }

    for (const Pass* pass : {&owner.current, owner.has_previous ? &owner.previous : nullptr}) {
      if (pass == nullptr) {
        continue;
      }
      std::memcpy(out_sprite_words + (rows * REFII_HUD_SPRITE_WORDS), pass->words,
                  pass->count * REFII_HUD_SPRITE_WORDS * sizeof(uint32_t));
      std::memcpy(out_sprite_values + (rows * REFII_HUD_SPRITE_VALUES), pass->sprites,
                  pass->count * REFII_HUD_SPRITE_VALUES * sizeof(float));
      rows += pass->count;
    }
    ++written;
  }
  return written;
}

}  // extern "C"
