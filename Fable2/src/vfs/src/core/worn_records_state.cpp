// refii — what each entity wears, its dyes, its gender and its scars, as the guest states them where it
// dresses and paints the body. In librefii_vfs: the payload states on the guest's thread
// (hooks/worn_records_stated.cpp, hooks/scars_stated.cpp) and the host bridge reads (entity_feed.cpp),
// both through the C entries in core/payload_bridge_fable2.h.

#include <cstdint>
#include <mutex>
#include <unordered_map>
#include <vector>

#include "core/payload_bridge_fable2.h"

namespace {

struct StatedLooks {
  std::vector<uint32_t> worn;   // per item: REFII_WORN_RECORD_WORDS words
  std::vector<uint32_t> scars;  // per scar: REFII_SCAR_WORDS words
  uint32_t gender = 0u;
};

std::mutex g_lock;
std::unordered_map<uint32_t, StatedLooks> g_looks;

}  // namespace

extern "C" {

void refii_bridge_worn_records_stated(uint32_t entity, const uint32_t* words, uint32_t items) {
  std::lock_guard<std::mutex> lock(g_lock);
  g_looks[entity].worn.assign(words, words + items * REFII_WORN_RECORD_WORDS);
}

void refii_bridge_gender_stated(uint32_t entity, uint32_t gender) {
  std::lock_guard<std::mutex> lock(g_lock);
  g_looks[entity].gender = gender;
}

void refii_bridge_scars_stated(uint32_t entity, const uint32_t* words, uint32_t scars) {
  std::lock_guard<std::mutex> lock(g_lock);
  g_looks[entity].scars.assign(words, words + scars * REFII_SCAR_WORDS);
}

void refii_bridge_stated_looks_forget(uint32_t entity) {
  std::lock_guard<std::mutex> lock(g_lock);
  g_looks.erase(entity);
}

uint32_t refii_bridge_worn_records(uint32_t entity, uint32_t* out_words, uint32_t capacity, uint32_t* gender) {
  std::lock_guard<std::mutex> lock(g_lock);
  const auto it = g_looks.find(entity);
  if (gender != nullptr) {
    *gender = it != g_looks.end() ? it->second.gender : 0u;
  }
  if (it == g_looks.end() || out_words == nullptr) {
    return 0u;
  }
  const uint32_t items = static_cast<uint32_t>(it->second.worn.size() / REFII_WORN_RECORD_WORDS);
  const uint32_t copied = items < capacity ? items : capacity;
  for (uint32_t i = 0u; i < copied * REFII_WORN_RECORD_WORDS; ++i) {
    out_words[i] = it->second.worn[i];
  }
  return copied;
}

uint32_t refii_bridge_stated_gender(uint32_t entity) {
  std::lock_guard<std::mutex> lock(g_lock);
  const auto it = g_looks.find(entity);
  return it != g_looks.end() ? it->second.gender : 0u;
}

uint32_t refii_bridge_stated_scars(uint32_t entity, uint32_t* out_words, uint32_t capacity) {
  std::lock_guard<std::mutex> lock(g_lock);
  const auto it = g_looks.find(entity);
  if (it == g_looks.end() || out_words == nullptr) {
    return 0u;
  }
  const uint32_t scars = static_cast<uint32_t>(it->second.scars.size() / REFII_SCAR_WORDS);
  const uint32_t copied = scars < capacity ? scars : capacity;
  for (uint32_t i = 0u; i < copied * REFII_SCAR_WORDS; ++i) {
    out_words[i] = it->second.scars[i];
  }
  return copied;
}

}  // extern "C"
