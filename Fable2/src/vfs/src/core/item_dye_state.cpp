// refii — each carried item's dye, as the guest's own dye accessor answers it (hooks/item_dye_stated.cpp).
// In librefii_vfs: the payload states on the guest's thread at each inventory sample, the host bridge
// reads (entity_feed.cpp RefiiHostGetItemDyeState), both through the C entries in
// core/payload_bridge_fable2.h.

#include <cstdint>
#include <mutex>
#include <unordered_map>
#include <vector>

#include "core/payload_bridge_fable2.h"

namespace {

std::mutex g_lock;
/// Per owner entity: REFII_ITEM_DYE_WORDS words per item, as the last sample stated them.
std::unordered_map<uint32_t, std::vector<uint32_t>> g_dyes;

}  // namespace

extern "C" {

void refii_bridge_item_dyes_stated(uint32_t owner, const uint32_t* words, uint32_t items) {
  std::lock_guard<std::mutex> lock(g_lock);
  if (items == 0u || words == nullptr) {
    g_dyes.erase(owner);
    return;
  }
  g_dyes[owner].assign(words, words + items * REFII_ITEM_DYE_WORDS);
}

uint32_t refii_bridge_item_dye(uint32_t item, uint32_t* out_words, uint32_t* owner) {
  if (item == 0u || out_words == nullptr) {
    return 0u;
  }
  std::lock_guard<std::mutex> lock(g_lock);
  for (const auto& [entity, words] : g_dyes) {
    for (size_t at = 0u; at + REFII_ITEM_DYE_WORDS <= words.size(); at += REFII_ITEM_DYE_WORDS) {
      if (words[at] != item) {
        continue;
      }
      for (uint32_t i = 1u; i < REFII_ITEM_DYE_WORDS; ++i) {
        out_words[i - 1u] = words[at + i];
      }
      if (owner != nullptr) {
        *owner = entity;
      }
      return 1u;
    }
  }
  return 0u;
}

}  // extern "C"
