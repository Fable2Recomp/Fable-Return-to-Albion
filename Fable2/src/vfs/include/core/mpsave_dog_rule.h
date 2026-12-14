// refii — A VISITING HERO'S DOG GOES HOME WITH THEM (hooks/mpsave_dog.cpp acts on it). Pure: no guest memory here,
// so tools/tests/mpsave_dog_rule_test.cpp runs it alone.
//
// The dog a hero brings to someone else's game is a new entity made from their save (coop_dog_hooks.cpp Spawn);
// what it learns there — a level of either track, a trick — is on that entity only, and the game writes no dog
// for player two. So the hero's own blob `refii.dog.visit` (hero scope, beside the visitor's save) holds the
// dog's two levels and its unlocked tricks as the dog stood at each of player two's hero-package writes, and the
// visitor's next load of that save in our build gives them to the hero's own dog through the game's own calls.
//
// The dog component (97), read on both builds:
//   +0xB8 the sniffing level, raised by Dog.RaiseSniffingLevelTo (TU1 0x828152A0 / disc 0x8278B278:
//         `lwz r11,0xB8(r31); cmpw r4,r11; ble` then `stw r4,0xB8(r31)`, 0x828152B8..0x828152C4 /
//         0x8278B290..0x8278B29C) — only ever raised;
//   +0xBC the combat level, Dog.RaiseCombatLevelTo (0x82815410 / 0x8278B3E8, the same at +0xBC);
//   +0x2E4..+0x2E8 the unlocked tricks, 8-byte {record id, GDB entry} pairs, appended by
//         Dog.UnlockTrickIfNecessary (0x828114D0 / 0x82787498: `lwz r11,0x2E4(r29); lwz r10,0x2E8(r29)`
//         0x82811518 / 0x827874E0) for a record not already on it.
//   the breed: the dog entity's record id (entity+0x1C, the first word of the record pair Lua_CEntity_GetRecord
//         copies: `addi r11,r3,0x1C; lwz r10,0(r11)` TU1 0x823B10A0 / disc 0x825BC608). A breed is changed by
//         replacing the dog (OnCarriedActionUseBase:ApplyDogChange, shipped Lua), so it is taken only when the dog
//         stands as another breed than it was made with at the join (0: unchanged on this visit).
// Levels only rise and a trick is only added, so a record is merged, never replaced: a second visit made from the
// older save cannot lower what the first one brought home. A breed changed on a later visit replaces an earlier
// one; a visit that changed none keeps it.
//
// Blob: "RDV2", u32 sniffing, u32 combat, u32 breed, u32 count, count × u32 trick record ids. Little-endian.
// "RDV1" (no breed word) still reads, as breed 0. A blob that does not read is no record.

#ifndef REFII_CORE_MPSAVE_DOG_RULE_H
#define REFII_CORE_MPSAVE_DOG_RULE_H

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <string_view>
#include <vector>

namespace refii::mpsave {

inline constexpr std::string_view kDogVisitKey = "refii.dog.visit";
inline constexpr uint32_t kDogMaxTricks = 64u;

struct DogRecord {
  int32_t sniffing = 0;
  int32_t combat = 0;
  std::vector<uint32_t> tricks;
  uint32_t breed = 0u;

  bool Empty() const { return sniffing <= 0 && combat <= 0 && tricks.empty() && breed == 0u; }
};

/// The breed a take states: the dog's record when it is not the one the dog was made with, else 0.
inline uint32_t BreedTaken(uint32_t standing, uint32_t made_with) {
  return standing != 0u && standing != made_with ? standing : 0u;
}

/// `had` with what `now` adds: each level the higher of the two, the tricks of both, in first-seen order.
inline DogRecord MergeDog(const DogRecord& had, const DogRecord& now) {
  DogRecord out = had;
  out.sniffing = std::max(had.sniffing, now.sniffing);
  out.combat = std::max(had.combat, now.combat);
  out.breed = now.breed != 0u ? now.breed : had.breed;
  for (const uint32_t trick : now.tricks) {
    if (trick != 0u && out.tricks.size() < kDogMaxTricks &&
        std::find(out.tricks.begin(), out.tricks.end(), trick) == out.tricks.end()) {
      out.tricks.push_back(trick);
    }
  }
  return out;
}

/// What giving `record` to a dog that stands at `sniffing` / `combat` with `known` tricks does: a level only
/// where the record's is higher (0 none), and the record's tricks the dog does not know.
struct DogGift {
  int32_t sniffing = 0;
  int32_t combat = 0;
  std::vector<uint32_t> tricks;

  bool Empty() const { return sniffing == 0 && combat == 0 && tricks.empty(); }
};

/// The breed giving `record` to a dog of breed `standing` changes it to, or 0.
inline uint32_t BreedFor(const DogRecord& record, uint32_t standing) {
  return record.breed != 0u && record.breed != standing ? record.breed : 0u;
}

inline DogGift GiftFor(const DogRecord& record, int32_t sniffing, int32_t combat, const std::vector<uint32_t>& known) {
  DogGift gift;
  gift.sniffing = record.sniffing > sniffing ? record.sniffing : 0;
  gift.combat = record.combat > combat ? record.combat : 0;
  for (const uint32_t trick : record.tricks) {
    if (trick != 0u && std::find(known.begin(), known.end(), trick) == known.end()) {
      gift.tricks.push_back(trick);
    }
  }
  return gift;
}

inline constexpr uint8_t kDogMagic[4] = {'R', 'D', 'V', '2'};
inline constexpr uint8_t kDogMagicV1[4] = {'R', 'D', 'V', '1'};

inline std::vector<uint8_t> EncodeDog(const DogRecord& record) {
  std::vector<uint8_t> out(kDogMagic, kDogMagic + 4);
  const auto put = [&out](uint32_t v) {
    for (int i = 0; i < 4; ++i) out.push_back(static_cast<uint8_t>(v >> (8 * i)));
  };
  put(static_cast<uint32_t>(std::max(record.sniffing, 0)));
  put(static_cast<uint32_t>(std::max(record.combat, 0)));
  put(record.breed);
  const uint32_t count = static_cast<uint32_t>(std::min<size_t>(record.tricks.size(), kDogMaxTricks));
  put(count);
  for (uint32_t i = 0; i < count; ++i) put(record.tricks[i]);
  return out;
}

inline bool DecodeDog(const uint8_t* data, size_t size, DogRecord& out) {
  if (data == nullptr || size < 16u) {
    return false;
  }
  const bool v2 = std::equal(kDogMagic, kDogMagic + 4, data);
  if (!v2 && !std::equal(kDogMagicV1, kDogMagicV1 + 4, data)) {
    return false;
  }
  const auto get = [data](size_t at) {
    uint32_t v = 0;
    for (int i = 0; i < 4; ++i) v |= static_cast<uint32_t>(data[at + i]) << (8 * i);
    return v;
  };
  const size_t head = v2 ? 20u : 16u;
  if (size < head) {
    return false;
  }
  const uint32_t count = get(head - 4u);
  if (count > kDogMaxTricks || size != head + 4u * static_cast<size_t>(count)) {
    return false;
  }
  DogRecord read;
  read.sniffing = static_cast<int32_t>(std::min<uint32_t>(get(4), 1000u));
  read.combat = static_cast<int32_t>(std::min<uint32_t>(get(8), 1000u));
  read.breed = v2 ? get(12) : 0u;
  for (uint32_t i = 0; i < count; ++i) read.tricks.push_back(get(head + 4u * i));
  out = std::move(read);
  return true;
}

}  // namespace refii::mpsave

#endif
