// refii — THE MOD TAKE-OUT PART, pure (hooks/entity_save_takeout.cpp holds the hooks). No guest memory
// here, so tools/tests/entity_save_takeout_rule_test.cpp runs it alone.
//
// A mod record is a GDB record id a running mod's patch adds: Godot states each one as the mod setting
// `refii.mod_record.<8 lowercase hex>` = 1 and their number as `refii.mod_records`
// (Engine_ModRecordStatement.cs, from GdbPatchCompositor.AddedRecordsByMod). The guest's database is one
// composite file, so no guest call tells a mod's record from the game's.
//
// While an entity holding a mod item is written, three of the game's writers see the entity as if the
// item had never been given (the game's bytes), and the part keeps the item's record and units beside
// the save (the section):
//   inventory   CECInventory_vf9 (TU1 0x824EF0B0 / disc 0x82618D98) walks the std::list at inv+0xC
//               (head node *(inv+0x10), node {next +0, prev +4, item +8}), writing each item's RecordID
//               (item+4); it is handed a list holding only the game's nodes;
//   index       TU1 sub_824F4360 / disc sub_8261E068 (r3 the inventory, r4 a ref {item, unit}) sums the
//               units (item+0xC) of the nodes before the item, -1 when absent; a mod item counts nothing
//               and is absent;
//   worn        TU1 sub_824BE928 / disc sub_8256F540 (r3 a vector, begin +4 / end +8, 24-byte entries
//               {item +0, unit +4, ...}) writes each entry with an item; it is handed a vector without
//               the mod items' entries.
// The give-back at the entity's build adds the units through the game's CECInventory_AddOneOfRecord
// (notify 0) and wears what was worn through CECAppearanceModifiers_WearItemByDefHash. A record that is
// no mod's record now (its mod is off) is given nothing and kept for the next write.

#ifndef REFII_CORE_ENTITY_SAVE_TAKEOUT_RULE_H
#define REFII_CORE_ENTITY_SAVE_TAKEOUT_RULE_H

#include <cstdint>
#include <cstdio>
#include <string>
#include <vector>

#include "core/entity_save_sections.h"

namespace refii::saves::takeout {

inline constexpr uint32_t kPartTag = Tag("MODT");
inline constexpr const char* kCountKey = "refii.mod_records";
inline constexpr const char* kRecordPrefix = "refii.mod_record.";

/// The setting key Godot states a mod record under.
inline std::string RecordKey(uint32_t record) {
  char text[32];
  std::snprintf(text, sizeof(text), "%s%08x", kRecordPrefix, record);
  return text;
}

struct Held {
  uint32_t record = 0;
  uint32_t units = 0;
  bool operator==(const Held&) const = default;
};

/// What the part keeps for one entity: the mod items in list order and the records worn.
struct Taken {
  std::vector<Held> items;
  std::vector<uint32_t> worn;
  bool empty() const { return items.empty() && worn.empty(); }
  bool operator==(const Taken&) const = default;
};

// "MT01", u32 items, per item {u32 record, u32 units}, u32 worn, per worn u32 record. Little-endian.
inline constexpr uint32_t kMagic = Tag("MT01");

inline Bytes Encode(const Taken& taken) {
  Bytes out;
  if (taken.empty()) {
    return out;
  }
  detail::Put32(out, kMagic);
  detail::Put32(out, static_cast<uint32_t>(taken.items.size()));
  for (const Held& held : taken.items) {
    detail::Put32(out, held.record);
    detail::Put32(out, held.units);
  }
  detail::Put32(out, static_cast<uint32_t>(taken.worn.size()));
  for (uint32_t record : taken.worn) {
    detail::Put32(out, record);
  }
  return out;
}

inline bool Decode(const Bytes& bytes, Taken& out) {
  Taken read;
  size_t at = 0;
  uint32_t magic = 0, count = 0;
  if (!detail::Get32(bytes.data(), bytes.size(), at, magic) || magic != kMagic ||
      !detail::Get32(bytes.data(), bytes.size(), at, count) || count > (bytes.size() / 8u)) {
    return false;
  }
  for (uint32_t i = 0; i < count; ++i) {
    Held held;
    if (!detail::Get32(bytes.data(), bytes.size(), at, held.record) ||
        !detail::Get32(bytes.data(), bytes.size(), at, held.units)) {
      return false;
    }
    read.items.push_back(held);
  }
  if (!detail::Get32(bytes.data(), bytes.size(), at, count) || count > (bytes.size() / 4u)) {
    return false;
  }
  for (uint32_t i = 0; i < count; ++i) {
    uint32_t record = 0;
    if (!detail::Get32(bytes.data(), bytes.size(), at, record)) {
      return false;
    }
    read.worn.push_back(record);
  }
  if (at != bytes.size()) {
    return false;
  }
  out = std::move(read);
  return true;
}

/// One node of the inventory list as the index accessor sees it.
struct Node {
  uint32_t item = 0;
  uint32_t units = 0;
  bool mod = false;
};

/// The index accessor with the mod items taken out: the units of the game's items before `item`,
/// plus `unit`; -1 for a mod item or an item not in the list.
inline int32_t IndexWithout(const std::vector<Node>& nodes, uint32_t item, uint32_t unit) {
  uint32_t sum = 0;
  for (const Node& node : nodes) {
    if (node.item == item) {
      return node.mod ? -1 : static_cast<int32_t>(sum + unit);
    }
    if (!node.mod) {
      sum += node.units;
    }
  }
  return -1;
}

/// What a give-back does with a kept section: the part of it whose records are mod records now
/// (`given`), and the rest, kept for the next write (`kept`).
template <class IsMod>
inline void Split(const Taken& taken, IsMod&& is_mod, Taken& given, Taken& kept) {
  for (const Held& held : taken.items) {
    (is_mod(held.record) ? given : kept).items.push_back(held);
  }
  for (uint32_t record : taken.worn) {
    (is_mod(record) ? given : kept).worn.push_back(record);
  }
}

/// A take with what was kept for the entity appended: kept items after the live ones.
inline Taken WithKept(Taken live, const Taken& kept) {
  live.items.insert(live.items.end(), kept.items.begin(), kept.items.end());
  live.worn.insert(live.worn.end(), kept.worn.begin(), kept.worn.end());
  return live;
}

}  // namespace refii::saves::takeout

#endif  // REFII_CORE_ENTITY_SAVE_TAKEOUT_RULE_H
