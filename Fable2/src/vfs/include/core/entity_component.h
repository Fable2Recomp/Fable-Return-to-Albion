#pragma once

// refii — ONE ENTITY'S COMPONENT BY ID, the one implementation every reader calls (the hooks, the
// mod API, the tick pump, the host bridge and the entity walk). Header-only, no linkage.
//
// The guest has no out-of-line getter: GetComponent<T> is inlined at every site, e.g. TU1
// 0x822E58C4 / disc 0x822E5FC4:
//   presence bit   `addi r3,r31,0x24` / `bl sub_822F03C8` (disc `sub_822F0598`), a bit test of
//                  word id>>5 at +0x24
//   index table    `lwz r11,0x8C(r31)` / `lwz r11,0x48(r31)` / `lbz r9,id(r10)` / `rotlwi r10,r9,3` /
//                  `add r8,r10,r11` / `lwz r11,4(r8)` — the byte at table+id is the pair's slot
//   no table       `addi r4,r31,0x44` / `bl sub_823088B0` (disc `sub_82303EC0`), a lower_bound over
//                  the sorted {id, component} pairs between +0x48 and +0x4C
// The pair's id is re-checked after the table hop (another thread may be rebuilding the table) and
// the pairs are walked when it misses; the guest's lower_bound answers garbage for an absent id,
// which the presence bit rules out first.

#include <cstdint>
#include <cstring>

#include "core/entity_walk_common.h"

namespace refii::fable2 {

/// The {id, component} pair entry of component `id` of an entity (the component at +4), or 0.
/// `field(offset)` reads the entity's word at +offset; `word` and `byte` read any guest address.
template <typename Field, typename Word, typename Byte>
inline uint32_t ComponentSlotOf(uint32_t id, Field field, Word word, Byte byte) {
  using refii::walk::PlausibleAddress;
  if (id >= 256u) {
    return 0u;
  }
  const uint32_t present = field(0x24u + (id / 32u) * 4u);
  if (((present >> (id % 32u)) & 1u) == 0u) {
    return 0u;
  }
  const uint32_t pairs = field(0x48u);
  const uint32_t pairs_end = field(0x4Cu);
  if (!PlausibleAddress(pairs) || pairs_end < pairs || (pairs_end - pairs) > 8u * 512u) {
    return 0u;
  }
  const uint32_t table = field(0x8Cu);
  if (PlausibleAddress(table)) {
    const uint32_t at = pairs + 8u * static_cast<uint32_t>(byte(table + id));
    if (at + 8u <= pairs_end && word(at) == id) {
      return at;
    }
  }
  for (uint32_t at = pairs; at + 8u <= pairs_end; at += 8u) {
    if (word(at) == id) {
      return at;
    }
  }
  return 0u;
}

/// Component `id` of an entity, or 0 (ComponentSlotOf's pair, its component).
template <typename Field, typename Word, typename Byte>
inline uint32_t ComponentOf(uint32_t id, Field field, Word word, Byte byte) {
  const uint32_t slot = ComponentSlotOf(id, field, word, byte);
  const uint32_t component = slot != 0u ? word(slot + 4u) : 0u;
  return refii::walk::PlausibleAddress(component) ? component : 0u;
}

namespace detail {

inline uint32_t ImageWord(const uint8_t* base, uint32_t at) {
  uint32_t be = 0u;
  std::memcpy(&be, base + at, sizeof(be));
  return __builtin_bswap32(be);
}

}  // namespace detail

/// The pair entry of component `id` of `entity` in the guest image at `base`, or 0.
inline uint32_t EntityComponentSlotAt(const uint8_t* base, uint32_t entity, uint32_t id) {
  if (base == nullptr || !refii::walk::PlausibleAddress(entity)) {
    return 0u;
  }
  const auto word = [base](uint32_t at) { return detail::ImageWord(base, at); };
  const auto byte = [base](uint32_t at) { return base[at]; };
  const auto field = [&](uint32_t offset) { return word(entity + offset); };
  return ComponentSlotOf(id, field, word, byte);
}

/// Component `id` of `entity` in the guest image at `base`, or 0.
inline uint32_t EntityComponentAt(const uint8_t* base, uint32_t entity, uint32_t id) {
  if (base == nullptr || !refii::walk::PlausibleAddress(entity)) {
    return 0u;
  }
  const auto word = [base](uint32_t at) { return detail::ImageWord(base, at); };
  const auto byte = [base](uint32_t at) { return base[at]; };
  const auto field = [&](uint32_t offset) { return word(entity + offset); };
  return ComponentOf(id, field, word, byte);
}

}  // namespace refii::fable2
