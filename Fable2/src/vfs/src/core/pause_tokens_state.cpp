// refii — the pause book's minimap tokens as the guest places them, once per open. In librefii_vfs: the
// payload states (hooks/pause_tokens_stated.cpp, the ported OnEnter), the host bridge reads
// (entity_feed.cpp RefiiHostGetPauseTokens), through the C entries in core/payload_bridge_fable2.h.

#include <cstdint>
#include <mutex>

#include "core/payload_bridge_fable2.h"

namespace {

struct Tokens {
  bool has_hero = false;
  bool has_dog = false;
  float hero[3] = {};
  float dog[3] = {};
  float turn = 0.0f;
  float extent = 0.0f;
  uint32_t dog_entity = 0u;
  bool stated = false;
};

std::mutex g_lock;
Tokens g_tokens;

}  // namespace

extern "C" {

void refii_bridge_pause_tokens_begin(uint32_t dog_entity) {
  std::lock_guard<std::mutex> lock(g_lock);
  g_tokens = Tokens{};
  g_tokens.dog_entity = dog_entity;
  g_tokens.stated = true;
}

void refii_bridge_pause_token_note(uint32_t token, float x, float y, float z, float extent) {
  std::lock_guard<std::mutex> lock(g_lock);
  float* at = token == 0u ? g_tokens.hero : g_tokens.dog;
  at[0] = x;
  at[1] = y;
  at[2] = z;
  (token == 0u ? g_tokens.has_hero : g_tokens.has_dog) = true;
  g_tokens.extent = extent;
}

void refii_bridge_pause_token_turn(float turn) {
  std::lock_guard<std::mutex> lock(g_lock);
  g_tokens.turn = turn;
}

int32_t refii_bridge_pause_tokens(float* out, uint32_t capacity, uint32_t* dog_entity) {
  std::lock_guard<std::mutex> lock(g_lock);
  if (dog_entity != nullptr) {
    *dog_entity = g_tokens.dog_entity;
  }
  if (out == nullptr || capacity < REFII_PAUSE_TOKEN_FLOATS || !g_tokens.stated) {
    return 0;
  }
  out[0] = g_tokens.has_hero ? 1.0f : 0.0f;
  out[1] = g_tokens.hero[0];
  out[2] = g_tokens.hero[1];
  out[3] = g_tokens.hero[2];
  out[4] = g_tokens.turn;
  out[5] = g_tokens.has_dog ? 1.0f : 0.0f;
  out[6] = g_tokens.dog[0];
  out[7] = g_tokens.dog[1];
  out[8] = g_tokens.dog[2];
  out[9] = g_tokens.extent;
  return 1;
}

}  // extern "C"
