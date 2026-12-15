#pragma once

// A visiting hero's personal state, home (hooks/visit_record.cpp).
//
// THE RECORD is a hero-scope blob in the visitor's own store, beside their own save: the seeded components of
// hero two (core/coop_hero_seed_rule.h kKinds) as the game's own writer writes them, in the guest's archive
// (top `RefiiVisitRecord`, one `EntityComponents` element, one `EC` element per component with its `Hash`, the
// shape the save's entity takes), behind the digest of the save's mainsave.bin it was taken against.
//
// Its life: written at every hero package the game writes for player two while player two plays the hero the
// join built from that save (on the couch, by the host's machine; online, by the joiner's own: the peer form);
// read into hero one when that save is loaded and its mainsave.bin is still the one the record was taken
// against; dropped at the first full package written after it was read (the game's own
// file then holds everything). A record whose save was written elsewhere since (another game, an older build)
// is not read and not dropped.

#include <cstddef>
#include <cstdint>
#include <string_view>
#include <vector>

#include "core/player_store_rule.h"

namespace refii::visit {

inline constexpr std::string_view kKey = "refii.hero.visit";
static_assert(refii::players::ScopeOf(kKey) == refii::players::StoreScope::kHero);

/// The guest archive's top element.
inline constexpr char kTop[] = "RefiiVisitRecord";

inline constexpr uint8_t kMagic[4] = {'R', 'V', 'R', '1'};
inline constexpr size_t kHeader = 12u;

/// FNV-1a 64 of a file's bytes; 0 for no file.
constexpr uint64_t Digest(const uint8_t* data, size_t size) {
  if (data == nullptr || size == 0u) {
    return 0u;
  }
  uint64_t hash = 0xCBF29CE484222325ull;
  for (size_t i = 0; i < size; ++i) {
    hash = (hash ^ data[i]) * 0x100000001B3ull;
  }
  return hash != 0u ? hash : 1u;
}

/// "RVR1", u64 digest (little-endian), then the archive's bytes.
inline std::vector<uint8_t> Encode(uint64_t digest, const std::vector<uint8_t>& archive) {
  std::vector<uint8_t> out(kMagic, kMagic + 4);
  for (int shift = 0; shift < 64; shift += 8) {
    out.push_back(static_cast<uint8_t>(digest >> shift));
  }
  out.insert(out.end(), archive.begin(), archive.end());
  return out;
}

struct Record {
  uint64_t digest = 0u;
  std::vector<uint8_t> archive;
};

/// False for bytes that are not a record (too short, wrong magic, no digest, no archive).
inline bool Decode(const uint8_t* data, size_t size, Record& out) {
  if (data == nullptr || size <= kHeader || data[0] != kMagic[0] || data[1] != kMagic[1] || data[2] != kMagic[2] ||
      data[3] != kMagic[3]) {
    return false;
  }
  uint64_t digest = 0u;
  for (int i = 7; i >= 0; --i) {
    digest = (digest << 8) | data[4 + i];
  }
  if (digest == 0u) {
    return false;
  }
  out.digest = digest;
  out.archive.assign(data + kHeader, data + size);
  return true;
}

/// Whether a record taken against `taken` is read for a save whose mainsave.bin digests to `now`.
constexpr bool Applies(uint64_t taken, uint64_t now) { return taken != 0u && taken == now; }

}  // namespace refii::visit
