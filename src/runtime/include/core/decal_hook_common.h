#pragma once

// refii — shared owned-decal capture helper used by Fable 2 (decals.cpp) and Fable 3
// (world_hooks.cpp) to emit uniform 16-word decal state including resolved ownerEntity.

#include <cstdint>
#include <cstring>

#include "core/guest_memory.h"
#include "core/payload_bridge.h"

namespace refii::decals {

inline void CaptureDecalFromGuestWords(const uint8_t* base, uint32_t scene, uint32_t target_twin,
                                       uint32_t decal_words_src_addr, uint32_t decal_hash_words,
                                       uint32_t owned_words_offset) {
  if (base == nullptr || !refii::guestmem::PlausibleGuest(decal_words_src_addr)) {
    return;
  }
  uint32_t words[REFII_WORLD_DECAL_WORDS]{};
  words[0] = target_twin;
  for (uint32_t i = 0u; i < 14u && (i + 1u) < REFII_WORLD_DECAL_WORDS; ++i) {
    words[i + 1u] = refii::guestmem::LoadGuestU32(base, decal_words_src_addr + i * 4u);
  }
  if (decal_hash_words != 0u) {
    words[1] = refii::guestmem::LoadGuestU32(base, decal_words_src_addr + owned_words_offset);
  }
  words[15] = refii_bridge_world_twin_entity_lookup(target_twin);
  refii_bridge_world_decal_stated(scene, words);
}

inline void DropDecalsForTwin(uint32_t twin_index) {
  refii_bridge_world_decals_cleared(twin_index);
}

}  // namespace refii::decals
