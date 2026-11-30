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
#include <cstdint>
#include <cstring>
#include <map>
#include <mutex>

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

std::mutex g_lock;
std::map<uint64_t, Owner>* g_owners = nullptr;
uint32_t g_serial = 0u;

std::map<uint64_t, Owner>& Owners() {
  if (g_owners == nullptr) {
    g_owners = new std::map<uint64_t, Owner>();
  }
  return *g_owners;
}

uint64_t Id(uint32_t kind, uint32_t key) { return (static_cast<uint64_t>(kind) << 32) | key; }

}  // namespace

extern "C" {

void refii_bridge_hud_sprites_stated(uint32_t kind, uint32_t key, uint32_t frame, const float* pass_values,
                                     uint32_t count, const uint32_t* words, const float* values) {
  std::lock_guard<std::mutex> lock(g_lock);
  std::map<uint64_t, Owner>& owners = Owners();
  ++g_serial;
  if (count == 0u || words == nullptr || values == nullptr) {
    owners.erase(Id(kind, key));
    return;
  }

  count = std::min(count, REFII_HUD_SPRITE_MAX);
  auto [found, inserted] = owners.try_emplace(Id(kind, key));
  Owner& owner = found->second;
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

uint32_t refii_bridge_hud_sprites_read(uint32_t* out_owner_words, float* out_owner_values, uint32_t max_owners,
                                       uint32_t* out_sprite_words, float* out_sprite_values,
                                       uint32_t max_sprites, uint32_t* out_serial) {
  std::lock_guard<std::mutex> lock(g_lock);
  const std::map<uint64_t, Owner>& owners = Owners();
  if (out_serial != nullptr) {
    *out_serial = g_serial;
  }
  if (out_owner_words == nullptr || out_owner_values == nullptr || out_sprite_words == nullptr ||
      out_sprite_values == nullptr) {
    return static_cast<uint32_t>(owners.size());
  }

  uint32_t written = 0u;
  uint32_t rows = 0u;
  for (const auto& [id, owner] : owners) {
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
