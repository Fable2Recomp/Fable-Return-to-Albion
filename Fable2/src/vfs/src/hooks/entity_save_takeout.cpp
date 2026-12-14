// refii — THE MOD TAKE-OUT PART of the widened entity serializer (core/entity_save_takeout_rule.h holds
// the contract and the format; hooks/entity_save_wrap.h the part interface).
//
// The game's calls, read in the binary (TU1 / disc):
//
//   INVENTORY WRITER CECInventory_vf9 0x824EF0B0 / 0x82618D98 (r3 the inventory, r4 the archive, r6 the write
//     flag): on the write path it reads only +0x18 (824EF0E4 addi r5,r26,0x18 / disc 82618DCC), +0x19
//     (824EF10C / 82618DF4), the list proxy +0xC (824EF134 addi r22,r26,0xC / 82618E1C) and its head +0x10
//     (824EF130 lwz r11,0x10(r26), 824EF178 lwz r11,4(r22) / 82618E18, 82618E60); per node 824EF1BC
//     lwz r30,8(r29) the item, the RecordID from item+4 (824EF1D0 / 82618EB8), next 824EF268 lwz r29,0(r29).
//     So it is handed an object of ours: the inventory's first 0x20 bytes with +0x10 naming a circular
//     list of our nodes over the game's own items, in order, without the mod items.
//   INDEX sub_824F4360 / sub_8261E068 (r3 the inventory, r4 a ref {item, unit}): 824F439C lwz r10,8(r11) /
//     824F43A0 cmplw r10,r6 / 824F43A8 lwz r10,0xC(r10) / 824F43B0 add r8,r10,r8 / 824F43C4 add r3,r11,r8
//     / 824F43CC li r3,-1; disc 8261E0A4..8261E0D4. Answered here with the mod items absent.
//   WORN WRITER sub_824BE928 / sub_8256F540 (r3 the vector, r4, r5 the archive): 824BE940 lwz r31,4(r28) /
//     824BE944 lwz r11,8(r28) begin and end, 824BE990 lwz r11,0(r31) / cmplwi / beq an entry without an
//     item is skipped, entries 24 bytes; disc 8256F558, 8256F5A8. Called from
//     CECAppearanceModifierManager_vf9 with comp15+0xC and comp15+0x1C (824BE578 / 824BE5A4, disc
//     8256F190 / 8256F1BC). Handed a vector of ours without the mod items' entries.
//   GIVE-BACK CECInventory_AddOneOfRecord 0x824F0820 / 0x8261A508 (r3 a ref out, r4 the inventory, r5 the
//     record id, r6 notify): one unit per call; CECAppearanceModifiers_WearItemByDefHash 0x824BF068 /
//     0x8256FC80 (r3 comp15, r4 the record id).
//
// ACTIVE ONLY WHILE A SAVE IS WRITTEN: for the length of one serializer call of an entity that holds a
// mod item (the part's take/after), and for the length of the game's WritePackage (SaveWindow, so the
// Lua item persist's index numbers the same list). Outside both, each hook is the game's call.

#include <cstdint>
#include <cstring>
#include <map>
#include <string>
#include <mutex>
#include <vector>

#include <rex/logging.h>

#include "core/entity_component.h"
#include "core/entity_save_takeout_rule.h"
#include "core/guest_state.h"
#include "core/payload_bridge.h"
#include "core/refii_mod.h"
#include "hooks/entity_save_takeout.h"
#include "hooks/entity_save_wrap.h"
#include "hooks/ppc_externs.h"
#include "vfs_hooks_private.h"

PPC_EXTERN_FUNC(__imp__rex_CECInventory_Serialize);
PPC_EXTERN_FUNC(__imp__rex_CECInventory_IndexOfItem);
PPC_EXTERN_FUNC(__imp__rex_CECAppearanceModifiers_SerializeWorn);
PPC_EXTERN_FUNC(rex_CECInventory_AddOneOfRecord);
PPC_EXTERN_FUNC(rex_CECAppearanceModifiers_WearItemByDefHash);
PPC_EXTERN_FUNC(rex_lhTrackedObject_RemoveHandleRef);

namespace refii::saves {
namespace {

using refii::mods::LoadU32;
using refii::mods::StoreU32;
namespace to = refii::saves::takeout;

constexpr uint32_t kInventory = 13u;
constexpr uint32_t kModifiers = 15u;
constexpr uint32_t kWornLists[] = {0x0Cu, 0x1Cu};
constexpr uint32_t kEntryBytes = 24u;
constexpr uint32_t kListCap = 4096u;

thread_local int t_entity_window = 0;
thread_local int t_save_window = 0;
thread_local std::vector<bool> t_opened;

struct Kept {
  std::mutex mutex;
  /// Records of an entity's section whose mod is off now, by UniqueID key: given nothing, written again.
  std::map<uint64_t, to::Taken> by_key;
};

Kept& K() {
  static Kept kept;
  return kept;
}

bool Plausible(uint32_t at) { return at >= 0x10000u && at < 0xC0000000u; }

bool AnyModRecord() { return refii_bridge_mod_setting_f32(to::kCountKey, std::strlen(to::kCountKey), 0.0f) >= 1.0f; }

bool IsModRecord(uint32_t record) {
  if (record == 0u) {
    return false;
  }
  const std::string key = to::RecordKey(record);
  return refii_bridge_mod_setting_f32(key.data(), key.size(), 0.0f) >= 0.5f;
}

bool Active() { return (t_entity_window > 0 || t_save_window > 0) && AnyModRecord(); }

bool IsModItem(uint8_t* base, uint32_t item) { return Plausible(item) && IsModRecord(LoadU32(base, item + 4u)); }

/// The inventory list's nodes in order (head *(inv+0x10), node {next, prev, item}).
std::vector<uint32_t> Nodes(uint8_t* base, uint32_t inventory) {
  std::vector<uint32_t> nodes;
  const uint32_t head = LoadU32(base, inventory + 0x10u);
  if (!Plausible(head)) {
    return nodes;
  }
  for (uint32_t node = LoadU32(base, head); Plausible(node) && node != head && nodes.size() < kListCap;
       node = LoadU32(base, node)) {
    nodes.push_back(node);
  }
  return nodes;
}

std::vector<to::Node> Rule(uint8_t* base, uint32_t inventory) {
  std::vector<to::Node> out;
  for (uint32_t node : Nodes(base, inventory)) {
    const uint32_t item = LoadU32(base, node + 8u);
    out.push_back(to::Node{item, Plausible(item) ? LoadU32(base, item + 0xCu) : 0u, IsModItem(base, item)});
  }
  return out;
}

/// The live mod items of `entity`: inventory in list order, then the worn records.
to::Taken Live(uint8_t* base, uint32_t entity) {
  to::Taken taken;
  if (!AnyModRecord()) {
    return taken;
  }
  if (const uint32_t inventory = refii::fable2::EntityComponentAt(base, entity, kInventory)) {
    for (const to::Node& node : Rule(base, inventory)) {
      if (node.mod) {
        taken.items.push_back(to::Held{LoadU32(base, node.item + 4u), node.units});
      }
    }
  }
  if (const uint32_t modifiers = refii::fable2::EntityComponentAt(base, entity, kModifiers)) {
    for (uint32_t list : kWornLists) {
      const uint32_t begin = LoadU32(base, modifiers + list + 4u);
      const uint32_t end = LoadU32(base, modifiers + list + 8u);
      if (!Plausible(begin) || end < begin || (end - begin) / kEntryBytes > kListCap) {
        continue;
      }
      for (uint32_t at = begin; at + kEntryBytes <= end; at += kEntryBytes) {
        const uint32_t item = LoadU32(base, at);
        if (IsModItem(base, item)) {
          taken.worn.push_back(LoadU32(base, item + 4u));
        }
      }
    }
  }
  return taken;
}

Bytes Take(PPCContext&, uint8_t* base, uint32_t entity) {
  const to::Taken live = Live(base, entity);
  t_opened.push_back(!live.items.empty() || !live.worn.empty());
  if (t_opened.back()) {
    ++t_entity_window;
  }
  const uint64_t key = OwnerOfEntity(base, entity).key;
  std::lock_guard lock(K().mutex);
  const auto kept = K().by_key.find(key);
  return to::Encode(kept == K().by_key.end() ? live : to::WithKept(live, kept->second));
}

void After(PPCContext&, uint8_t*, uint32_t) {
  if (t_opened.empty()) {
    return;
  }
  if (t_opened.back()) {
    --t_entity_window;
  }
  t_opened.pop_back();
}

void Give(PPCContext& ctx, uint8_t* base, uint32_t entity, const Bytes& bytes) {
  to::Taken taken;
  if (!to::Decode(bytes, taken)) {
    return;
  }
  to::Taken given;
  to::Taken kept;
  to::Split(taken, IsModRecord, given, kept);
  {
    const uint64_t key = OwnerOfEntity(base, entity).key;
    std::lock_guard lock(K().mutex);
    if (kept.empty()) {
      K().by_key.erase(key);
    } else {
      K().by_key[key] = kept;
    }
  }
  const uint32_t inventory = refii::fable2::EntityComponentAt(base, entity, kInventory);
  const uint32_t modifiers = refii::fable2::EntityComponentAt(base, entity, kModifiers);
  const uint32_t frame = (ctx.r1.u32 - 0x100u) & ~0xFu;
  const uint32_t ref = frame + 0x60u;
  uint32_t units = 0u;
  for (const to::Held& held : given.items) {
    for (uint32_t n = 0; inventory != 0u && n < held.units && n < 999u; ++n) {
      for (uint32_t i = 0; i < 4u; ++i) StoreU32(base, ref + 4u * i, 0u);
      PPCContext add = ctx;
      add.r1.u32 = frame;
      add.r3.u32 = ref;
      add.r4.u32 = inventory;
      add.r5.u32 = held.record;
      add.r6.u32 = 0u;
      rex_CECInventory_AddOneOfRecord(add, base);
      const uint32_t item = LoadU32(base, ref);
      if (item != 0u) {
        PPCContext release = ctx;
        release.r1.u32 = frame;
        release.r3.u32 = item;
        release.r4.u32 = ref;
        rex_lhTrackedObject_RemoveHandleRef(release, base);
        ++units;
      }
    }
  }
  for (uint32_t record : given.worn) {
    if (modifiers == 0u) {
      break;
    }
    PPCContext wear = ctx;
    wear.r1.u32 = frame;
    wear.r3.u32 = modifiers;
    wear.r4.u32 = record;
    rex_CECAppearanceModifiers_WearItemByDefHash(wear, base);
  }
  REXLOG_INFO("Refii save sections: mod take-out gave entity 0x{:08X} {} unit(s) of {} mod record(s), wore {}; "
              "{} record(s) of a mod that is off kept for the next save",
              entity, units, given.items.size(), given.worn.size(), kept.items.size() + kept.worn.size());
}

/// A guest block of `bytes`, or 0.
uint32_t Alloc(PPCContext& ctx, uint8_t* base, uint32_t bytes) {
  return refii::vfs::CallLhMalloc(ctx, base, bytes);
}

}  // namespace

Part TakeOutPart() { return Part{to::kPartTag, &Take, &After, &Give}; }

void SaveWindow(bool open) { t_save_window += open ? 1 : (t_save_window > 0 ? -1 : 0); }

void ForgetKept() {
  std::lock_guard lock(K().mutex);
  K().by_key.clear();
}

}  // namespace refii::saves

// The inventory writer: r3 the inventory, r4 the archive, r6 the write flag. TU1 0x824EF0B0 / disc 0x82618D98.
REX_EXTERN(rex_CECInventory_Serialize) {
  REX_FUNC_PROLOGUE();
  using namespace refii::saves;
  const uint32_t inventory = ctx.r3.u32;
  if ((ctx.r6.u32 & 0xFFu) == 0u || !Plausible(inventory) || !Active()) {
    __imp__rex_CECInventory_Serialize(ctx, base);
    return;
  }
  std::vector<uint32_t> items;
  bool any_mod = false;
  for (uint32_t node : Nodes(base, inventory)) {
    const uint32_t item = LoadU32(base, node + 8u);
    if (IsModItem(base, item)) {
      any_mod = true;
    } else {
      items.push_back(item);
    }
  }
  if (!any_mod) {
    __imp__rex_CECInventory_Serialize(ctx, base);
    return;
  }
  // Our object: 0x20 bytes (the inventory's, +0x10 our head, +0x14 our count), then the head node and one
  // node per game item, each {next, prev, item}.
  const uint32_t count = static_cast<uint32_t>(items.size());
  const uint32_t block = Alloc(ctx, base, 0x20u + 12u * (count + 1u));
  if (block == 0u) {
    REXLOG_ERROR("Refii save sections: no guest block for the inventory take-out; the inventory is written as it is");
    __imp__rex_CECInventory_Serialize(ctx, base);
    return;
  }
  for (uint32_t at = 0; at < 0x20u; at += 4u) {
    StoreU32(base, block + at, LoadU32(base, inventory + at));
  }
  const uint32_t head = block + 0x20u;
  const auto node_at = [head](uint32_t i) { return head + 12u * i; };  // 0 the head, i the i-th game item
  for (uint32_t i = 0; i <= count; ++i) {
    const uint32_t at = node_at(i);
    StoreU32(base, at + 0u, node_at(i == count ? 0u : i + 1u));
    StoreU32(base, at + 4u, node_at(i == 0u ? count : i - 1u));
    StoreU32(base, at + 8u, i == 0u ? 0u : items[i - 1u]);
  }
  StoreU32(base, block + 0x10u, head);
  StoreU32(base, block + 0x14u, count);
  PPCContext write = ctx;
  write.r3.u32 = block;
  __imp__rex_CECInventory_Serialize(write, base);
  ctx.r3 = write.r3;
  refii::vfs::CallLhFree(ctx, base, block);
}

// The index accessor: r3 the inventory, r4 a ref {item, unit}. TU1 0x824F4360 / disc 0x8261E068.
REX_EXTERN(rex_CECInventory_IndexOfItem) {
  REX_FUNC_PROLOGUE();
  using namespace refii::saves;
  if (!Plausible(ctx.r3.u32) || !Plausible(ctx.r4.u32) || !Active()) {
    __imp__rex_CECInventory_IndexOfItem(ctx, base);
    return;
  }
  const int32_t index = takeout::IndexWithout(Rule(base, ctx.r3.u32), LoadU32(base, ctx.r4.u32),
                                              LoadU32(base, ctx.r4.u32 + 4u));
  ctx.r3.u64 = static_cast<uint64_t>(static_cast<int64_t>(index));
}

// The worn writer: r3 the vector (begin +4, end +8), r4, r5 the archive. TU1 0x824BE928 / disc 0x8256F540.
REX_EXTERN(rex_CECAppearanceModifiers_SerializeWorn) {
  REX_FUNC_PROLOGUE();
  using namespace refii::saves;
  const uint32_t vector = ctx.r3.u32;
  if (!Plausible(vector) || !Active()) {
    __imp__rex_CECAppearanceModifiers_SerializeWorn(ctx, base);
    return;
  }
  const uint32_t begin = LoadU32(base, vector + 4u);
  const uint32_t end = LoadU32(base, vector + 8u);
  if (!Plausible(begin) || end < begin || (end - begin) / kEntryBytes > kListCap) {
    __imp__rex_CECAppearanceModifiers_SerializeWorn(ctx, base);
    return;
  }
  std::vector<uint32_t> kept;
  for (uint32_t at = begin; at + kEntryBytes <= end; at += kEntryBytes) {
    if (!IsModItem(base, LoadU32(base, at))) {
      kept.push_back(at);
    }
  }
  if (kept.size() == (end - begin) / kEntryBytes) {
    __imp__rex_CECAppearanceModifiers_SerializeWorn(ctx, base);
    return;
  }
  // Our vector: the header word, begin, end, then the kept entries copied whole.
  const uint32_t bytes = static_cast<uint32_t>(kept.size()) * kEntryBytes;
  const uint32_t block = Alloc(ctx, base, 12u + (bytes == 0u ? 4u : bytes));
  if (block == 0u) {
    REXLOG_ERROR("Refii save sections: no guest block for the worn take-out; the worn list is written as it is");
    __imp__rex_CECAppearanceModifiers_SerializeWorn(ctx, base);
    return;
  }
  StoreU32(base, block, LoadU32(base, vector));
  StoreU32(base, block + 4u, block + 12u);
  StoreU32(base, block + 8u, block + 12u + bytes);
  for (size_t i = 0; i < kept.size(); ++i) {
    for (uint32_t w = 0; w < kEntryBytes; w += 4u) {
      StoreU32(base, block + 12u + static_cast<uint32_t>(i) * kEntryBytes + w, LoadU32(base, kept[i] + w));
    }
  }
  PPCContext write = ctx;
  write.r3.u32 = block;
  __imp__rex_CECAppearanceModifiers_SerializeWorn(write, base);
  ctx.r3 = write.r3;
  refii::vfs::CallLhFree(ctx, base, block);
}
