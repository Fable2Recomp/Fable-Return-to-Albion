// refii — THE MOD TAKE-OUT PART, pure (hooks/entity_save_takeout.cpp holds the hooks). No guest memory
// here, so tools/tests/entity_save_takeout_rule_test.cpp runs it alone.
//
// A mod record is a GDB record id a running mod's patch adds: Godot states each one as the mod setting
// `refii.mod_record.<8 lowercase hex>` and their number as `refii.mod_records`
// (Engine_ModRecordStatement.cs, from GdbPatchCompositor.AddedRecordsByMod): 1 while a mounted mod adds it
// (taken out, given back at load), 0.5 for a mod a remount dropped while its items live (taken out, kept at
// load), 0 for none. The guest's database is one
// composite file, so no guest call tells a mod's record from the game's.
//
// While an entity holding a mod item is written, three of the game's writers see the entity as if the
// item had never been given (the game's bytes), and the part keeps the item beside the save (the section):
//   inventory   CECInventory_vf9 (TU1 0x824EF0B0 / disc 0x82618D98) walks the std::list at inv+0xC
//               (head node *(inv+0x10), node {next +0, prev +4, item +8}), writing each item's RecordID
//               (item+4); it is handed a list holding only the game's nodes;
//   index       TU1 sub_824F4360 / disc sub_8261E068 (r3 the inventory, r4 a ref {item, unit}) sums the
//               units (item+0xC) of the nodes before the item, -1 when absent; answered for the list the
//               load rebuilds (IndexWithout below);
//   worn        TU1 sub_824BE928 / disc sub_8256F540 (r3 a vector, begin +4 / end +8, 24-byte entries
//               {item +0, unit +4, ...}) writes each entry with an item; it is handed a vector without
//               the mod items' entries.
// The give-back at the entity's build re-makes each node through the game's own calls, in section order:
// CECInventory_AddOneOfRecord (notify 0) per unit; for a node with instance data, the unit split onto an
// item of its own (SplitUnit TU1 sub_82764F70 / disc sub_82741D88) and each instance added and read as the
// game's item reader does (AddInstance TU1 sub_82764BD8 / disc sub_827419F0, then the instance's vf5 with
// the read flag: TU1 8276427C..8276429C / disc 82741094..827410B4); a unit worn in the +0x0C list worn
// again through AddAndReplaceItem with the unit's own ref. A record that is no mod's record now (its mod is
// off) is given nothing and kept for the next write.
//
// THE GAME'S STACKING, which the index rule simulates: AddOneOfRecord (TU1 0x824F0820 / disc 0x8261A508)
// adds onto the FIRST node of the record whose instance vector (+0x1C begin, +0x20 end) is empty
// (`if (!v12 || !((v11[8] - v12) >> 3)) ++v11[3]`), else appends a node at the list's end; SplitUnit moves
// a unit of a Count > 1 node with no instances onto a new node appended at the end (`a2[3] = v6 - 1`,
// sub_8261DAE8(inv + 12, *(inv + 16), …) / disc sub_82858B28), and answers the item itself otherwise. So a
// plain unit stacks onto the first plain rebuilt node of its record, and a unit with instance data ends on
// a node of its own at the end.

#ifndef REFII_CORE_ENTITY_SAVE_TAKEOUT_RULE_H
#define REFII_CORE_ENTITY_SAVE_TAKEOUT_RULE_H

#include <cstddef>
#include <cstdint>
#include <cstdio>
#include <string>
#include <utility>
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

/// The instance types the game registers, the only two (TU1 sub_82607D48 / disc sub_826171A8: `v13[0] = 1`
/// with factory sub_82607BF8 / 826171CC `li r8,1`, then `v13[0] = 2` with sub_82607CC0 / 82617288 `li r8,2`).
/// AddInstance pushes its result even when the type is not registered (sub_822F5948 runs with a null
/// object), so only these are added.
inline constexpr uint32_t kAugmented = 1u;  // CInventoryInstanceDataAugmented, vf1 `li r3,1`
inline constexpr uint32_t kDyed = 2u;       // CInventoryInstanceDataDyed, vf1 `li r3,2`
inline bool Applies(uint32_t type) { return type == kAugmented || type == kDyed; }

/// One instance of an item: its type (the instance's vf1) and the bytes its own serializer (vf5) wrote
/// into a guest archive of ours. Opaque here.
struct Instance {
  uint32_t type = 0;
  Bytes bytes;
  bool operator==(const Instance&) const = default;
};

inline constexpr uint32_t kViewed = 1u;  // flags bit 0: item+0x14 (the writer's "Viewed", TU1 82763FD0 / disc 82740DE8)

/// One mod node of the inventory list.
struct Held {
  uint32_t record = 0;
  uint32_t units = 0;
  uint32_t flags = 0;
  std::vector<Instance> instances;
  bool operator==(const Held&) const = default;
};

/// The worn lists of comp15 (CECAppearanceModifierManager_vf9 TU1 824BE578 / 824BE5A4, disc 8256F190 /
/// 8256F1BC): +0x0C "Modifier", worn; +0x1C "ModifierRemovedForSwimming", held off while swimming and
/// pushed without a wear by the game's own read (TU1 824BE850 / disc 8256F46C).
inline constexpr uint32_t kWornList = 0x0Cu;
inline constexpr uint32_t kSwimList = 0x1Cu;

/// A worn entry: its list, the node (index into Taken::items) and the unit in it.
struct Worn {
  uint32_t list = kWornList;
  uint32_t node = 0;
  uint32_t unit = 0;
  bool operator==(const Worn&) const = default;
};

/// What the part keeps for one entity: the mod nodes in list order and their worn entries.
struct Taken {
  std::vector<Held> items;
  std::vector<Worn> worn;
  bool empty() const { return items.empty() && worn.empty(); }
  bool operator==(const Taken&) const = default;
};

// "MT02", u32 nodes, per node {u32 record, u32 units, u32 flags, u32 instances, per instance {u32 type,
// u32 size, size bytes}}, u32 worn, per worn {u32 list, u32 node, u32 unit}. Little-endian. Written always.
inline constexpr uint32_t kMagic = Tag("MT02");
// "MT01", u32 items, per item {u32 record, u32 units}, u32 worn, per worn u32 record. Read only.
inline constexpr uint32_t kMagicOne = Tag("MT01");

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
    detail::Put32(out, held.flags);
    detail::Put32(out, static_cast<uint32_t>(held.instances.size()));
    for (const Instance& instance : held.instances) {
      detail::Put32(out, instance.type);
      detail::Put32(out, static_cast<uint32_t>(instance.bytes.size()));
      out.insert(out.end(), instance.bytes.begin(), instance.bytes.end());
    }
  }
  detail::Put32(out, static_cast<uint32_t>(taken.worn.size()));
  for (const Worn& worn : taken.worn) {
    detail::Put32(out, worn.list);
    detail::Put32(out, worn.node);
    detail::Put32(out, worn.unit);
  }
  return out;
}

/// MT01: each worn record is the +0x0C list's, on the first node of the record, unit 0 (the
/// WearItemByDefHash it was given back through wears FindItemByRecordHash's first match); a record on no
/// node gets a node of no units, so nothing is lost.
inline bool DecodeOne(const Bytes& bytes, size_t at, Taken& out) {
  Taken read;
  uint32_t count = 0;
  if (!detail::Get32(bytes.data(), bytes.size(), at, count) || count > (bytes.size() / 8u)) {
    return false;
  }
  for (uint32_t i = 0; i < count; ++i) {
    Held held;
    if (!detail::Get32(bytes.data(), bytes.size(), at, held.record) || !detail::Get32(bytes.data(), bytes.size(), at, held.units)) {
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
    uint32_t node = 0;
    while (node < read.items.size() && read.items[node].record != record) {
      ++node;
    }
    if (node == read.items.size()) {
      read.items.push_back(Held{record, 0u, 0u, {}});
    }
    read.worn.push_back(Worn{kWornList, node, 0u});
  }
  if (at != bytes.size()) {
    return false;
  }
  out = std::move(read);
  return true;
}

inline bool Decode(const Bytes& bytes, Taken& out) {
  size_t at = 0;
  uint32_t magic = 0, count = 0;
  if (!detail::Get32(bytes.data(), bytes.size(), at, magic)) {
    return false;
  }
  if (magic == kMagicOne) {
    return DecodeOne(bytes, at, out);
  }
  if (magic != kMagic || !detail::Get32(bytes.data(), bytes.size(), at, count) || count > (bytes.size() / 16u)) {
    return false;
  }
  Taken read;
  for (uint32_t i = 0; i < count; ++i) {
    Held held;
    uint32_t instances = 0;
    if (!detail::Get32(bytes.data(), bytes.size(), at, held.record) ||
        !detail::Get32(bytes.data(), bytes.size(), at, held.units) ||
        !detail::Get32(bytes.data(), bytes.size(), at, held.flags) ||
        !detail::Get32(bytes.data(), bytes.size(), at, instances) || instances > (bytes.size() / 8u)) {
      return false;
    }
    for (uint32_t k = 0; k < instances; ++k) {
      Instance instance;
      uint32_t size = 0;
      if (!detail::Get32(bytes.data(), bytes.size(), at, instance.type) ||
          !detail::Get32(bytes.data(), bytes.size(), at, size) || size > bytes.size() - at) {
        return false;
      }
      instance.bytes.assign(bytes.begin() + static_cast<std::ptrdiff_t>(at),
                            bytes.begin() + static_cast<std::ptrdiff_t>(at + size));
      at += size;
      held.instances.push_back(std::move(instance));
    }
    read.items.push_back(std::move(held));
  }
  if (!detail::Get32(bytes.data(), bytes.size(), at, count) || count > (bytes.size() / 12u)) {
    return false;
  }
  for (uint32_t i = 0; i < count; ++i) {
    Worn worn;
    if (!detail::Get32(bytes.data(), bytes.size(), at, worn.list) ||
        !detail::Get32(bytes.data(), bytes.size(), at, worn.node) ||
        !detail::Get32(bytes.data(), bytes.size(), at, worn.unit) || worn.node >= read.items.size()) {
      return false;
    }
    read.worn.push_back(worn);
  }
  if (at != bytes.size()) {
    return false;
  }
  out = std::move(read);
  return true;
}

/// One node of the inventory list as the index accessor sees it: a mod node carries its record and
/// whether its instance vector is non-empty (it then gets a node of its own at the give-back).
struct Node {
  uint32_t item = 0;
  uint32_t units = 0;
  bool mod = false;
  uint32_t record = 0;
  bool instanced = false;
};

/// The give-back of `nodes` (record, units, instanced; in section order) onto a list holding no node of
/// these records, as the game stacks it: per node and unit, the rebuilt node it lands on and its unit
/// there, and each rebuilt node's units when the give-back is done.
struct Rebuilt {
  std::vector<uint32_t> counts;
  std::vector<std::vector<std::pair<uint32_t, uint32_t>>> at;  // [node][unit] = {rebuilt node, unit}
};

struct Mod {
  uint32_t record = 0;
  uint32_t units = 0;
  bool instanced = false;
};

inline Rebuilt GiveBackList(const std::vector<Mod>& nodes) {
  Rebuilt out;
  std::vector<uint32_t> records;
  std::vector<bool> plain;
  for (const Mod& node : nodes) {
    auto& units = out.at.emplace_back();
    for (uint32_t u = 0; u < node.units; ++u) {
      uint32_t target = static_cast<uint32_t>(out.counts.size());
      if (!node.instanced) {
        for (uint32_t r = 0; r < records.size(); ++r) {
          if (plain[r] && records[r] == node.record) {
            target = r;
            break;
          }
        }
      }
      if (target == out.counts.size()) {
        out.counts.push_back(0u);
        records.push_back(node.record);
        plain.push_back(!node.instanced);
      }
      units.emplace_back(target, out.counts[target]++);
    }
  }
  return out;
}

/// The index accessor for the list the load rebuilds: a game item's index counts the game's units before
/// it (the mod nodes are not in the written list); a mod unit's index is the one it will have once the
/// give-back has run (the game's units, then the rebuilt mod nodes before its own, then its unit there).
/// The game's resolver (TU1 sub_824F1D50 824F1DB0 / disc sub_8261BA38 8261BA98 `cmpw cr6,r10,r6`, a signed
/// compare) binds -1 to the FIRST item, so a mod unit never answers -1: past the game's units it resolves
/// null on a load that gives nothing back (824F1DF8 / the end-of-list return), and to the unit itself on
/// ours, where the give-back runs at the owner's build, before the Lua item refs resolve (TU1 82447E4C /
/// disc 824EB480) and before any component's lhEntity_Activate. -1 for an item not in the list, as the game.
inline int32_t IndexWithout(const std::vector<Node>& nodes, uint32_t item, uint32_t unit) {
  uint32_t game = 0;
  int32_t found = -1;
  std::vector<Mod> mods;
  for (const Node& node : nodes) {
    if (node.item == item && found < 0) {
      if (!node.mod) {
        return static_cast<int32_t>(game + unit);
      }
      found = static_cast<int32_t>(mods.size());
    }
    if (node.mod) {
      mods.push_back(Mod{node.record, node.units, node.instanced});
    } else {
      game += node.units;
    }
  }
  if (found < 0) {
    return -1;
  }
  const Rebuilt rebuilt = GiveBackList(mods);
  uint32_t total = 0;
  for (uint32_t count : rebuilt.counts) {
    total += count;
  }
  const auto& units = rebuilt.at[static_cast<size_t>(found)];
  if (unit >= units.size()) {
    return static_cast<int32_t>(game + total);  // no such unit: past the end, null to the resolver
  }
  uint32_t before = 0;
  for (uint32_t r = 0; r < units[unit].first; ++r) {
    before += rebuilt.counts[r];
  }
  return static_cast<int32_t>(game + before + units[unit].second);
}

/// What a give-back does with a kept section: the nodes whose records are mod records now (`given`), and
/// the rest, kept for the next write (`kept`), each worn entry following its node.
template <class IsMod>
inline void Split(const Taken& taken, IsMod&& is_mod, Taken& given, Taken& kept) {
  std::vector<std::pair<bool, uint32_t>> moved;  // per node: given?, its index there
  for (const Held& held : taken.items) {
    Taken& to = is_mod(held.record) ? given : kept;
    moved.emplace_back(&to == &given, static_cast<uint32_t>(to.items.size()));
    to.items.push_back(held);
  }
  for (const Worn& worn : taken.worn) {
    if (worn.node < moved.size()) {
      const auto [is_given, node] = moved[worn.node];
      (is_given ? given : kept).worn.push_back(Worn{worn.list, node, worn.unit});
    }
  }
}

/// A take with what was kept for the entity appended: kept nodes after the live ones, their worn entries
/// renumbered.
inline Taken WithKept(Taken live, const Taken& kept) {
  const uint32_t offset = static_cast<uint32_t>(live.items.size());
  live.items.insert(live.items.end(), kept.items.begin(), kept.items.end());
  for (const Worn& worn : kept.worn) {
    live.worn.push_back(Worn{worn.list, worn.node + offset, worn.unit});
  }
  return live;
}

// THE CARRIED PART ("MODC"), a section part of its own beside MODT: a mod weapon in a held-items slot (comp24)
// when the entity was written. Its entity is never written (hooks/mod_entity_unsaved.cpp), so the game's
// SlotEntity and CarrySlotToWeapon name a UniqueID no entity has and both resolvers drop it. A build that does
// not register MODC reads MODT whole and keeps MODC as it is (entity_save_sections.h Capture).
// Each entry is the weapon's record and the slot's name as the game's Carrying writer states it (CECCarrying_vf9
// TU1 0x824F92F8 / disc 0x824FEAC0, "SlotEntity"/"SlotName": 824F93F8 lwz r4,0(r29) / 824F93FC bl sub_824F9250;
// disc 824FEBC0 / 824FEBC4 bl sub_824FEA18). A sheath slot (`.SheathWeaponBack`, …) is the weapon sheathed,
// `.Hand.Right` drawn (TU1 0x8349B780 / disc 0x8349B180 ".Hand.Right", TU1 0x8349B788 / disc 0x8349B188
// ".SheathWeaponBack"). At load an entry whose record the take-out gave back is put on its hero again, player
// one's or player two's (hooks/entity_save_takeout.cpp ReequipCarried); one it did not give (its mod is off, no
// item made) or could not put back is kept for the next write.
inline constexpr uint32_t kCarriedTag = Tag("MODC");
// "MC01", u32 entries, per entry {u32 record, u32 size, size bytes of the slot name}. Little-endian. Written
// when anything is carried.
inline constexpr uint32_t kCarriedMagic = Tag("MC01");
/// Slot names are at most what the held-items message copies (strncpy_s(…, 0x40, …), TU1 AttachItemToSlot tail).
inline constexpr uint32_t kSlotNameCap = 0x40u;

struct Carried {
  uint32_t record = 0;
  std::string slot;
  bool operator==(const Carried&) const = default;
};

inline Bytes EncodeCarried(const std::vector<Carried>& carried) {
  Bytes out;
  if (carried.empty()) {
    return out;
  }
  detail::Put32(out, kCarriedMagic);
  detail::Put32(out, static_cast<uint32_t>(carried.size()));
  for (const Carried& entry : carried) {
    detail::Put32(out, entry.record);
    detail::Put32(out, static_cast<uint32_t>(entry.slot.size()));
    out.insert(out.end(), entry.slot.begin(), entry.slot.end());
  }
  return out;
}

inline bool DecodeCarried(const Bytes& bytes, std::vector<Carried>& out) {
  size_t at = 0;
  uint32_t magic = 0, count = 0;
  if (!detail::Get32(bytes.data(), bytes.size(), at, magic) || magic != kCarriedMagic ||
      !detail::Get32(bytes.data(), bytes.size(), at, count) || count == 0u || count > (bytes.size() / 9u)) {
    return false;
  }
  std::vector<Carried> read;
  for (uint32_t i = 0; i < count; ++i) {
    Carried entry;
    uint32_t size = 0;
    if (!detail::Get32(bytes.data(), bytes.size(), at, entry.record) ||
        !detail::Get32(bytes.data(), bytes.size(), at, size) || entry.record == 0u || size == 0u ||
        size > kSlotNameCap || size > bytes.size() - at) {
      return false;
    }
    entry.slot.assign(reinterpret_cast<const char*>(bytes.data()) + at, size);
    at += size;
    read.push_back(std::move(entry));
  }
  if (at != bytes.size()) {
    return false;
  }
  out = std::move(read);
  return true;
}

/// What a give-back does with the carried entries: those whose record was given back (`given`), and the rest,
/// kept for the next write (`kept`).
template <class Given>
inline void SplitCarried(const std::vector<Carried>& carried, Given&& was_given, std::vector<Carried>& given,
                         std::vector<Carried>& kept) {
  for (const Carried& entry : carried) {
    (was_given(entry.record) ? given : kept).push_back(entry);
  }
}

/// What a take writes: the live entries, then each kept one whose record no live entry already carries.
inline std::vector<Carried> WithKeptCarried(std::vector<Carried> live, const std::vector<Carried>& kept) {
  const size_t carried = live.size();
  for (const Carried& entry : kept) {
    bool held = false;
    for (size_t i = 0; i < carried && !held; ++i) {
      held = live[i].record == entry.record;
    }
    if (!held) {
      live.push_back(entry);
    }
  }
  return live;
}

}  // namespace refii::saves::takeout

#endif  // REFII_CORE_ENTITY_SAVE_TAKEOUT_RULE_H
