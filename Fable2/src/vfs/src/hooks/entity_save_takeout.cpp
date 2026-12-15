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
//     / 824F43CC li r3,-1; disc 8261E0A4..8261E0D4. Answered here for the list the load rebuilds: a game item
//     without the mod nodes before it, a mod unit at the index the give-back puts it at (IndexWithout). Its
//     callers persist the index (the worn writer, Lua_CInventoryItemPtr_GetPersistData TU1 82825D98 / disc
//     827EFBA0, CECInventoryItem_vf9 828B5788 / 828A9678), and the game resolves it at load (sub_824F1D50 /
//     sub_8261BA38) after the owner's build has given the mod units back (core/entity_save_takeout_rule.h).
//   WORN WRITER sub_824BE928 / sub_8256F540 (r3 the vector, r4, r5 the archive): 824BE940 lwz r31,4(r28) /
//     824BE944 lwz r11,8(r28) begin and end, 824BE990 lwz r11,0(r31) / cmplwi / beq an entry without an
//     item is skipped, entries 24 bytes; disc 8256F558, 8256F5A8. Called from
//     CECAppearanceModifierManager_vf9 with comp15+0xC and comp15+0x1C (824BE578 / 824BE5A4, disc
//     8256F190 / 8256F1BC). Handed a vector of ours without the mod items' entries.
//   WEAPON SET WRITER CECWeaponSetManager vf9 0x824A92F8 / 0x82491C48 (r3 the manager, mr r20,r3; r6 the write
//     flag): LastMelee/LastRanged/LastSecondary/LastDisarmed WeaponID, u32 record ids at +0x54/+0x58/+0x5C/+0x60,
//     each through the u32 writer (824A9344 addi r5,r20,0x54 / 824A934C bl sub_82390088, then 824A9380,
//     824A93BC, 824A93F8; disc 82491C94 / 82491C9C bl sub_82395BE0, 82491CD0, 82491D0C, 82491D48). +0x60 is
//     also stored by the disarm handler (824A7BAC / 824904FC stw r29,0x54(r28), r28 = the manager + 0xC). 0 is
//     the game's "none" (the constructor stores it; every reader skips 0), and the read path only copies the
//     values back (824A9AC8 / 82492418 stb r30,0x7C(r20) skips the reselection). Written with a mod record as 0.
//   ITEM (the per-item writer TU1 sub_82763F60 / disc sub_82740D78, r29 the item): Viewed the byte at +0x14
//     (82763FD0 addi r5,r29,0x14 / 82740DE8); the instance vector at +0x18 (begin +0x1C, end +0x20, 8-byte
//     elements {object, control}); per element, inside "InstanceData", InstanceType = the object's vf1
//     (827640D0 lwz r7,4(r8) / 82740EE8) and the object's own vf5(object, archive, flag) (8276414C lwz
//     r7,0x14(r8) / 82740F64, r5 = r22 the flag). Its read creates by type and reads the same vf5:
//     8276427C bl sub_82764BD8 (r3 the item, r4 the type) / 82764294 lwz r10,0x14(r11), r5 = r22; disc
//     82741094 bl sub_827419F0 / 827410AC.
//   GIVE-BACK, per node and unit:
//     CECInventory_AddOneOfRecord 0x824F0820 / 0x8261A508 (r3 a ref out, r4 the inventory, r5 the record id,
//       r6 notify): one unit, stacked or appended (core/entity_save_takeout_rule.h);
//     SplitUnit sub_82764F70 / sub_82741D88 (r3 a ref out, r4 the item, r5 the unit): for a node with instance
//       data, the unit onto an item of its own; the unit's handle refs follow it (`*v18 = v20; v18[1] = 0`);
//     AddInstance sub_82764BD8 / sub_827419F0 (r3 the item, r4 the type): the registered type's object,
//       pushed; then its vf5 with the read flag over the bytes its vf5 wrote at the take;
//     AddAndReplaceItem 0x824BECF8 / 0x8256F910 (r3 comp15, r4 the unit's ref): a unit of the +0x0C list worn
//       (the game's own call; WearItemByDefHash wears FindItemByRecordHash's first match instead).
//   CARRIED (comp24, the held items; the part MODC, core/entity_save_takeout_rule.h): slots at +0x10..+0x14,
//     12-byte entries {slot index, handle, holder}, the entity *(holder) (CECCarrying_vf9 824F9364 lwz
//     r29,0x10(r27) / 824F9390 lwz r11,8(r29) / 824F93A0 lwz r10,0(r11) / 824F93B8 lbz r11,0x90(r31) alive /
//     824F9484 addi r29,r29,0xC; disc 824FEB2C / 824FEB58 / 824FEB68 / 824FEB80 / 824FEC4C); the slot's name
//     sub_824F9250 / sub_824FEA18 (r3 comp24, r4 the entry's +0, an LHString* back: 824F93F8 / 824FEBC0).
//   RE-EQUIP, when the level activation sub_823640E0 / sub_8235F780 returns (rex_lhEntityManager_ActivateLevel;
//     its only caller is the world start sub_82350F80 / sub_8234AF28, from CmdLoadSaveGame_Update
//     823D7920 / 8245EF00 after SaveGame_LoadFromDevice, and CmdLevelChange_Update 823D6210 / 8245D7F0): it
//     sets +0xA8 = 1 (82364104 li r10,1 / 8236410C stb r10,0xA8(r25); disc 8235F7A4 / 8235F7AC), then calls the
//     post-load step sub_8238D7A0 / sub_82392F70 on each entity of its list (823642E0 lwz r3,8(r31) / 823642E4
//     bl; disc 8235F980 / 8235F984), which runs every enabled component's vf12 (8238D7E4 lwz r11,0(r3) /
//     8238D7E8 lwz r10,0x30(r11) / bctrl; disc 82392FB4 / 82392FB8). So every loaded entity's CECCarrying_vf12
//     (824F9760 / 824FEF28, the saved SlotEntity attaches) and weapon-set vf12 (824A9CF8 / 82492648) have run.
//     After it, not inside the walk: an entity made once +0xA8 is 1 runs the step itself (sub_8238B860 8238B98C
//     lbz r11,0xA8(r11) / 8238B99C bl sub_8238D7A0; disc 8239115C / 8239116C), so an equip inside would add the
//     weapon to the list being walked.
//     CECWeaponSet_EquipWeaponByRecord 0x824ABA28 / 0x82494378 (r3 comp28, r4 the record, r5 0): an entity with
//       no component 33 takes the queued action path (SheatheWeaponFullBody) whatever r5 is (824ABA48 lwz
//       r10,0x28(r6) / extrwi r9,r10,1,30 / beq 824ABB3C, 824ABB48 beq; disc 82494398 / 824943A4 / 82494498); the
//       hero has it, and comp33+0x7C bit 0 forces the direct path (824ABB4C..58 / 8249449C..A8). With r5 0
//       (824ABB88 clrlwi r11,r5,24 / 824ABB90 bne past it; disc 824944D8 / 824944E0) it takes the slot of the
//       record's WeaponType (824ABCA4 bl CECWeaponSet_GetSlotNameForRecord, a sheath slot: sub_824AC820's map,
//       default ".SheathWeaponBack"), InstantiateHeldRecord(comp13, record, "Weapon") 824ABF10, AttachItemToSlot
//       824ABF58, RecordDrawnItem 824AC07C (LastMelee/LastRanged), PlayWeaponDrawEffect 824AC088; disc
//       824945F4, 82494860, 824948A8, 824949CC, 824949D8.
//     A slot other than that one (".Hand.Right", drawn) is reached as Lua_Carrying_PutWeaponInSheatheSlot
//       (824FB450 / 82500C18) moves a weapon: release by entity sub_824FDA98 / sub_82503260 (r3 comp24, r4 the
//       entity), then CECHeldItems_AttachItemToSlot(comp24, slot, entity), the call CECCarrying_vf12 makes for a
//       SlotEntity (824F9858 / 824FF020).
//   HERO TWO'S RE-EQUIP, when lhNetManager_SetupHenchman 0x8233D090 / 0x8231FA68 returns having built it
//     (refii::saves::HeroTwoBuilt, from the SetupHenchman wrap). Its build is the create `bl sub_82315030` 0x8233D270
//     (disc `bl sub_82351390` 0x8231FC48) → `bl sub_823176C8` 0x82315108 (disc `bl sub_82353A28` 0x82351468) →
//     `bl sub_8238B9C8` 0x823176EC (disc `bl sub_82391198` 0x82353A4C) → `bl sub_8238B860` 0x8238BA7C / 0x8238BA9C
//     (disc `bl sub_82391030` 0x8239124C / 0x8239126C), which ends `bl lhEntity_Activate` 8238B984 / `lwz
//     r11,dword_83496B28` 8238B988 / `lbz r11,0xA8(r11)` 8238B98C / `beq` / `bl sub_8238D7A0` 8238B99C (disc
//     82391154 / 82391158 dword_83496954 / 8239115C / 8239116C bl sub_82392F70): with the level byte set, hero two's
//     post-load step has run when SetupHenchman returns; without it, the level activation runs it. The load builds
//     hero two after the activation: CmdLoadSaveGame_Update `bl sub_82350F80` 823D7920 (the world start, the
//     activation) then `bl sub_823276D0` 823D7938, whose `bl lhNetManager_SetupHenchman` (TU1 0x82327734) makes it
//     (disc 8245EF00 / 8245EF18 / 0x8230A354).
//     The equip's direct path wants component 33 (`lwz r6,4(r27)` / `lwz r10,0x28(r6)` / `extrwi r9,r10,1,30` /
//     `beq` 824ABA44..824ABA54, disc 82494394..824943A4: no component 33 is the queued action path); with it and
//     r5 0 the path is the direct one (824ABB4C..824ABB90 / 8249449C..824944E0).
//     On an online joiner the host arms hero two: each weapon goes to the co-op kit as the joiner's pick
//     (REFII_MOD_HOST_HERO_KIND, the route the joiner's weapons book and quick slots take).
//
// ACTIVE ONLY WHILE A SAVE IS WRITTEN: for the length of one serializer call of an entity that holds a
// mod item (the part's take/after), and for the length of the game's WritePackage (SaveWindow, so the
// Lua item persist's index numbers the same list). Outside both, each hook is the game's call.

#include <algorithm>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <map>
#include <string>
#include <mutex>
#include <unordered_map>
#include <utility>
#include <vector>

#include <rex/logging.h>

#include "core/entity_component.h"
#include "core/entity_save_takeout_rule.h"
#include "core/guest_state.h"
#include "core/mod_values.h"
#include "core/payload_bridge.h"
#include "core/refii_mod.h"
#include "core/refii_mod_events.h"
#include "hooks/entity_save_takeout.h"
#include "hooks/entity_save_wrap.h"
#include "hooks/ppc_externs.h"
#include "vfs_hooks_private.h"

PPC_EXTERN_FUNC(__imp__rex_CECInventory_Serialize);
PPC_EXTERN_FUNC(__imp__rex_CECInventory_IndexOfItem);
PPC_EXTERN_FUNC(__imp__rex_CECAppearanceModifiers_SerializeWorn);
PPC_EXTERN_FUNC(__imp__rex_CECWeaponSetManager_Serialize);
PPC_EXTERN_FUNC(__imp__rex_CECInventory_AddOneOfRecord);
PPC_EXTERN_FUNC(__imp__rex_CECAppearanceModifiers_AddAndReplaceItem);
PPC_EXTERN_FUNC(rex_CInventoryItem_SplitUnit);
PPC_EXTERN_FUNC(rex_CInventoryItem_AddInstance);
PPC_EXTERN_FUNC(rex_lhTrackedObject_RemoveHandleRef);
PPC_EXTERN_FUNC(rex_CECWeaponSet_EquipWeaponByRecord);
PPC_EXTERN_FUNC(rex_CECHeldItems_AttachItemToSlot);
PPC_EXTERN_FUNC(__imp__rex_lhEntityManager_ActivateLevel);

extern "C" int32_t RefiiCoopIsJoiner(uint8_t* base);

namespace refii::saves {
namespace {

using refii::mods::CallVirtual;
using refii::mods::Frame;
using refii::mods::LoadU32;
using refii::mods::LoadU8;
using refii::mods::StoreU32;
using refii::mods::StoreU8;
namespace to = refii::saves::takeout;

constexpr uint32_t kInventory = 13u;
constexpr uint32_t kModifiers = 15u;
constexpr uint32_t kCarrying = 24u;
constexpr uint32_t kWeaponSet = 28u;
constexpr uint32_t kEquipDirect = 33u;               // EquipWeaponByRecord's direct path wants it (824ABA54 / 824943A4)
constexpr uint32_t kEntityManager = 0x83496B28u;     // the entity manager (8238B988 / disc 0x83496954)
constexpr uint32_t kLevelActive = 0xA8u;             // its level byte (8238B98C / 8239115C)
constexpr uint64_t kHeroTwoKey = UniqueKey(2u, 0u);  // hero two's UniqueID {2,0}
constexpr uint32_t kSlotEntryBytes = 12u;
constexpr uint32_t kSlotCap = 64u;
constexpr uint32_t kSlotNameOf = 0x824F9250u;      // (r3 comp24, r4 slot index) -> LHString*
constexpr uint32_t kReleaseEntity = 0x824FDA98u;   // (r3 comp24, r4 the entity)
constexpr uint32_t kEntityFlags = 0x90u;           // 0x40 alive
constexpr uint32_t kEntityRecord = 0x1Cu;
constexpr uint32_t kWornLists[] = {to::kWornList, to::kSwimList};
constexpr uint32_t kEntryBytes = 24u;
constexpr uint32_t kListCap = 4096u;
constexpr uint32_t kInstanceCap = 16u;
constexpr uint32_t kTypeSlot = 1u;       // the instance's vf1: its InstanceType
constexpr uint32_t kSerializeSlot = 5u;  // the instance's vf5(object, archive, flag)
constexpr char kInstanceTop[] = "RefiiItemInstance";

thread_local int t_entity_window = 0;
thread_local int t_save_window = 0;
thread_local std::vector<bool> t_opened;
/// The stated answers, held while a window is open: the setting table does not change inside one write.
thread_local std::unordered_map<uint32_t, bool> t_answers;
thread_local int t_any = -1;

bool Windowed() { return t_entity_window > 0 || t_save_window > 0; }

void WindowClosed() {
  if (!Windowed()) {
    t_answers.clear();
    t_any = -1;
  }
}

struct Kept {
  std::mutex mutex;
  /// Records of an entity's section whose mod is off now, by UniqueID key: given nothing, written again.
  std::map<uint64_t, to::Taken> by_key;
  /// Carried entries of an entity's section whose record was not given back, by UniqueID key: written again.
  std::map<uint64_t, std::vector<to::Carried>> carried_kept;
  /// A hero as the load or the join built it, and what it carried: taken by its re-equip.
  struct Queued {
    uint32_t entity = 0;
    std::vector<to::Carried> carried;
  };
  /// By the hero's UniqueID key ({1,0} player one, {2,0} player two).
  std::map<uint64_t, Queued> reequip;
};

Kept& K() {
  static Kept kept;
  return kept;
}

bool Plausible(uint32_t at) { return at >= 0x10000u && at < 0xC0000000u; }

bool StatedAny() { return refii_bridge_mod_setting_f32(to::kCountKey, std::strlen(to::kCountKey), 0.0f) >= 1.0f; }

bool AnyModRecord() {
  if (!Windowed()) {
    return StatedAny();
  }
  if (t_any < 0) {
    t_any = StatedAny() ? 1 : 0;
  }
  return t_any != 0;
}

/// The stated rule, the one place it is written: a record Godot states 0.5 or more is a mod record (1 a
/// mounted mod's, 0.5 a dropped mod's whose items are still live).
bool StatedRecord(uint32_t record) {
  const std::string key = to::RecordKey(record);
  return refii_bridge_mod_setting_f32(key.data(), key.size(), 0.0f) >= 0.5f;
}

bool IsModRecord(uint32_t record) {
  if (record == 0u) {
    return false;
  }
  if (Windowed()) {
    if (const auto known = t_answers.find(record); known != t_answers.end()) {
      return known->second;
    }
  }
  const bool stated = StatedRecord(record);
  if (Windowed()) {
    t_answers.emplace(record, stated);
  }
  return stated;
}

bool Active() { return Windowed() && AnyModRecord(); }

/// A mod record a mounted mod still adds (stated 1); one stated 0.5 is a dropped mod's, kept rather than given back.
bool IsGivenRecord(uint32_t record) {
  if (record == 0u) {
    return false;
  }
  const std::string key = to::RecordKey(record);
  return refii_bridge_mod_setting_f32(key.data(), key.size(), 0.0f) >= 1.0f;
}

bool IsModItem(uint8_t* base, uint32_t item) { return Plausible(item) && IsModRecord(LoadU32(base, item + 4u)); }

/// The item's instance vector is non-empty, as AddOneOfRecord tests it before stacking.
bool Instanced(uint8_t* base, uint32_t item) {
  const uint32_t begin = LoadU32(base, item + 0x1Cu);
  return begin != 0u && LoadU32(base, item + 0x20u) > begin;
}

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
    const bool mod = IsModItem(base, item);
    out.push_back(to::Node{item, Plausible(item) ? LoadU32(base, item + 0xCu) : 0u, mod,
                           mod ? LoadU32(base, item + 4u) : 0u, mod && Instanced(base, item)});
  }
  return out;
}

/// An item's instances, each as its type and the bytes its own vf5 writes into a guest archive of ours, as
/// the item writer runs it. An instance whose bytes could not be written keeps its type (the give-back still
/// gives the unit its own node, and the instance its defaults).
std::vector<to::Instance> Instances(PPCContext& ctx, uint8_t* base, uint32_t item) {
  std::vector<to::Instance> out;
  const uint32_t begin = LoadU32(base, item + 0x1Cu);
  const uint32_t end = LoadU32(base, item + 0x20u);
  if (!Plausible(begin) || end <= begin || (end - begin) / 8u > kInstanceCap) {
    return out;
  }
  for (uint32_t at = begin; at + 8u <= end; at += 8u) {
    const uint32_t object = LoadU32(base, at);
    PPCContext type = Frame(ctx);
    if (!Plausible(object) || !CallVirtual(type, base, object, kTypeSlot)) {
      continue;
    }
    to::Instance instance;
    instance.type = type.r3.u32;
    instance.bytes = refii::vfs::GuestArchiveSave(ctx, base, kInstanceTop, [&](const refii::vfs::GuestArchive& a) {
      PPCContext write = a.frame;
      write.r4.u64 = a.archive;
      write.r5.u64 = 1u;
      CallVirtual(write, base, object, kSerializeSlot);
    });
    if (instance.bytes.empty()) {
      REXLOG_WARN("Refii save sections: instance type {} of item 0x{:08X} was not written; it comes back with its "
                  "defaults", instance.type, item);
    }
    out.push_back(std::move(instance));
  }
  return out;
}

/// The text of the guest LHString at `string` (two hops to the characters), empty past the slot-name cap.
std::string LhText(uint8_t* base, uint32_t string) {
  std::string text = refii::vfs::ReadGuestLhString(base, string);
  return text.size() <= to::kSlotNameCap ? text : std::string();
}

/// Each live entity in comp24's slots, with the entry's slot index, as the Carrying writer walks them.
template <class Visit>
void Slots(uint8_t* base, uint32_t carrying, Visit&& visit) {
  const uint32_t begin = LoadU32(base, carrying + 0x10u);
  const uint32_t end = LoadU32(base, carrying + 0x14u);
  if (!Plausible(begin) || end < begin || (end - begin) / kSlotEntryBytes > kSlotCap) {
    return;
  }
  for (uint32_t at = begin; at + kSlotEntryBytes <= end; at += kSlotEntryBytes) {
    const uint32_t holder = LoadU32(base, at + 8u);
    const uint32_t thing = Plausible(holder) ? LoadU32(base, holder) : 0u;
    if (Plausible(thing) && (LoadU8(base, thing + kEntityFlags) & 0x40u) != 0u) {
      visit(LoadU32(base, at), thing);
    }
  }
}

/// The name of comp24's slot `index`, through the game's own lookup (the one its Carrying writer calls).
std::string SlotName(PPCContext& ctx, uint8_t* base, uint32_t carrying, uint32_t index) {
  PPCContext call = Frame(ctx);
  call.r3.u64 = carrying;
  call.r4.u64 = index;
  if (!refii::mods::CallGuest(call, base, refii::guest::Address(kSlotNameOf))) {
    return {};
  }
  return LhText(base, call.r3.u32);
}

/// The live mod nodes of `entity` in list order, and the worn entries that name one of them.
to::Taken Live(PPCContext& ctx, uint8_t* base, uint32_t entity) {
  to::Taken taken;
  if (!AnyModRecord()) {
    return taken;
  }
  std::vector<uint32_t> items;
  if (const uint32_t inventory = refii::fable2::EntityComponentAt(base, entity, kInventory)) {
    for (const to::Node& node : Rule(base, inventory)) {
      if (node.mod) {
        items.push_back(node.item);
        taken.items.push_back(to::Held{node.record, node.units, LoadU8(base, node.item + 0x14u) != 0u ? to::kViewed : 0u,
                                       node.instanced ? Instances(ctx, base, node.item) : std::vector<to::Instance>{}});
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
        const auto found = std::find(items.begin(), items.end(), LoadU32(base, at));
        if (found != items.end()) {
          taken.worn.push_back(to::Worn{list, static_cast<uint32_t>(found - items.begin()), LoadU32(base, at + 4u)});
        }
      }
    }
  }
  return taken;
}

Bytes Take(PPCContext& ctx, uint8_t* base, uint32_t entity) {
  const to::Taken live = Live(ctx, base, entity);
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
  WindowClosed();
}

/// A guest call with the give-back's frame and r3..r6.
void Call(PPCContext& ctx, uint8_t* base, uint32_t frame, void (*fn)(PPCContext&, uint8_t*), uint32_t r3,
          uint32_t r4 = 0u, uint32_t r5 = 0u, uint32_t r6 = 0u) {
  PPCContext work = ctx;
  work.r1.u32 = frame;
  work.r3.u64 = r3;
  work.r4.u64 = r4;
  work.r5.u64 = r5;
  work.r6.u64 = r6;
  fn(work, base);
  ctx.r3 = work.r3;
}

void ZeroRef(uint8_t* base, uint32_t ref) {
  for (uint32_t i = 0; i < 4u; ++i) StoreU32(base, ref + 4u * i, 0u);
}

/// Gives `item` the instance `instance`: the registered type's object through AddInstance, read through its
/// own vf5 from the bytes its vf5 wrote, as the item reader does.
void GiveInstance(PPCContext& ctx, uint8_t* base, uint32_t frame, uint32_t item, const to::Instance& instance) {
  if (!to::Applies(instance.type)) {
    return;
  }
  Call(ctx, base, frame, rex_CInventoryItem_AddInstance, item, instance.type);
  const uint32_t object = ctx.r3.u32;
  if (!Plausible(object) || instance.bytes.empty()) {
    return;
  }
  refii::vfs::GuestArchiveLoad(ctx, base, kInstanceTop, instance.bytes, [&](const refii::vfs::GuestArchive& a) {
    PPCContext read = a.frame;
    read.r4.u64 = a.archive;
    read.r5.u64 = 0u;
    CallVirtual(read, base, object, kSerializeSlot);
  });
}

void Give(PPCContext& ctx, uint8_t* base, uint32_t entity, const Bytes& bytes) {
  to::Taken taken;
  if (!to::Decode(bytes, taken)) {
    return;
  }
  to::Taken given;
  to::Taken kept;
  to::Split(taken, IsGivenRecord, given, kept);
  const uint32_t inventory = refii::fable2::EntityComponentAt(base, entity, kInventory);
  const uint32_t modifiers = refii::fable2::EntityComponentAt(base, entity, kModifiers);
  const uint32_t frame = (ctx.r1.u32 - 0x100u) & ~0xFu;
  const uint32_t ref = frame + 0x60u;  // AddOneOfRecord's ref
  const uint32_t own = frame + 0x70u;  // SplitUnit's ref
  uint32_t units = 0u;
  uint32_t worn = 0u;
  for (uint32_t n = 0; n < given.items.size(); ++n) {
    const to::Held& held = given.items[n];
    uint32_t added = 0u;
    for (uint32_t u = 0; inventory != 0u && u < held.units && u < 999u; ++u) {
      ZeroRef(base, ref);
      // The game's own add, not our hooked one: a give-back is not a pickup, and raises no ItemAdded.
      Call(ctx, base, frame, __imp__rex_CECInventory_AddOneOfRecord, ref, inventory, held.record, 0u);
      uint32_t item = LoadU32(base, ref);
      if (item == 0u) {
        break;
      }
      uint32_t holder = ref;
      if (!held.instances.empty()) {
        ZeroRef(base, own);
        Call(ctx, base, frame, rex_CInventoryItem_SplitUnit, own, item, LoadU32(base, ref + 4u));
        // The split moved the unit's handle refs, ours among them, onto the unit's own item.
        if (const uint32_t moved = LoadU32(base, ref); moved != 0u) {
          Call(ctx, base, frame, rex_lhTrackedObject_RemoveHandleRef, moved, ref);
        }
        holder = own;
        item = LoadU32(base, own);
        for (const to::Instance& instance : held.instances) {
          if (item != 0u) {
            GiveInstance(ctx, base, frame, item, instance);
          }
        }
      }
      if (item != 0u && (held.flags & to::kViewed) != 0u) {
        StoreU8(base, item + 0x14u, 1u);  // the item reader's own store (TU1 82763FD0 / disc 82740DE8); no setter
      }
      for (const to::Worn& entry : given.worn) {
        if (item != 0u && modifiers != 0u && entry.node == n && entry.unit == u && entry.list == to::kWornList) {
          // The game's own wear, not our hooked one: a give-back raises no clothing_worn.
          Call(ctx, base, frame, __imp__rex_CECAppearanceModifiers_AddAndReplaceItem, modifiers, holder);
          ++worn;
        }
      }
      if (item != 0u) {
        Call(ctx, base, frame, rex_lhTrackedObject_RemoveHandleRef, item, holder);
      }
      ++added;
    }
    units += added;
    if (added < held.units) {
      // No item made (no inventory, or AddOneOfRecord's allocation failed): kept, so the next save carries it.
      const uint32_t node = static_cast<uint32_t>(kept.items.size());
      kept.items.push_back(to::Held{held.record, held.units - added, held.flags, held.instances});
      for (const to::Worn& entry : given.worn) {
        if (entry.node == n && entry.unit >= added) {
          kept.worn.push_back(to::Worn{entry.list, node, entry.unit - added});
        }
      }
    }
  }
  {
    const uint64_t key = OwnerOfEntity(base, entity).key;
    std::lock_guard lock(K().mutex);
    if (kept.empty()) {
      K().by_key.erase(key);
    } else {
      K().by_key[key] = kept;
    }
  }
  REXLOG_INFO("Refii save sections: mod take-out gave entity 0x{:08X} {} unit(s) of {} mod node(s), wore {}; "
              "{} node(s) kept for the next save (a mod that is off, or no item made)",
              entity, units, given.items.size(), worn, kept.items.size());
}

/// The records of `entity`'s mod nodes in its inventory.
std::vector<uint32_t> ModRecordsHeld(uint8_t* base, uint32_t entity) {
  std::vector<uint32_t> records;
  if (const uint32_t inventory = refii::fable2::EntityComponentAt(base, entity, kInventory)) {
    for (const to::Node& node : Rule(base, inventory)) {
      if (node.mod) {
        records.push_back(node.record);
      }
    }
  }
  return records;
}

bool Has(const std::vector<uint32_t>& records, uint32_t record) {
  return std::find(records.begin(), records.end(), record) != records.end();
}

/// The carried part's take: each live weapon in `entity`'s comp24 slots whose record is a mod node of its
/// inventory, with its slot's name, then the entries kept for its UniqueID.
Bytes TakeCarried(PPCContext& ctx, uint8_t* base, uint32_t entity) {
  std::vector<to::Carried> carried;
  const std::vector<uint32_t> held = AnyModRecord() ? ModRecordsHeld(base, entity) : std::vector<uint32_t>{};
  if (!held.empty()) {
    if (const uint32_t carrying = refii::fable2::EntityComponentAt(base, entity, kCarrying); carrying != 0u) {
      Slots(base, carrying, [&](uint32_t index, uint32_t thing) {
        const uint32_t record = LoadU32(base, thing + kEntityRecord);
        if (Has(held, record)) {
          std::string slot = SlotName(ctx, base, carrying, index);
          if (!slot.empty()) {
            carried.push_back(to::Carried{record, std::move(slot)});
          }
        }
      });
    }
  }
  const uint64_t key = OwnerOfEntity(base, entity).key;
  std::lock_guard lock(K().mutex);
  if (const auto kept = K().carried_kept.find(key); kept != K().carried_kept.end()) {
    // A kept entry carried again is put back: it stops being kept, so a later unequip is saved as one.
    std::erase_if(kept->second, [&](const to::Carried& e) {
      return std::any_of(carried.begin(), carried.end(), [&](const to::Carried& c) { return c.record == e.record; });
    });
    carried = to::WithKeptCarried(std::move(carried), kept->second);
  }
  return to::EncodeCarried(carried);
}

/// The carried part's give-back. The parts give in the order the sections' state registers them, the take-out
/// first, so a record it gave back is a mod node of the inventory now. A hero's given entries wait for its
/// re-equip: player one's for the level activation, player two's for its build's end (HeroTwoCarried).
void GiveCarried(PPCContext&, uint8_t* base, uint32_t entity, const Bytes& bytes) {
  std::vector<to::Carried> carried;
  if (!to::DecodeCarried(bytes, carried)) {
    return;
  }
  const std::vector<uint32_t> made = ModRecordsHeld(base, entity);
  std::vector<to::Carried> given;
  std::vector<to::Carried> kept;
  to::SplitCarried(carried, [&](uint32_t record) { return Has(made, record); }, given, kept);
  const Owner owner = OwnerOfEntity(base, entity);
  const uint64_t key = owner.key;
  const bool hero = owner.hero && TakesOut(owner);
  {
    std::lock_guard lock(K().mutex);
    if (kept.empty()) {
      K().carried_kept.erase(key);
    } else {
      K().carried_kept[key] = kept;
    }
    if (hero && !given.empty()) {
      K().reequip[key] = Kept::Queued{entity, given};
    }
  }
  REXLOG_INFO("Refii save sections: entity 0x{:08X} carried {} mod weapon(s); {} to put back on {}, {} kept for "
              "the next save (not given back)",
              entity, carried.size(), hero ? given.size() : 0u,
              owner.player == 2 ? "player two's hero when its build ends" : "the hero at the level activation",
              kept.size());
}

/// Entries of hero `key` that were not put back: kept for its next save.
void KeepCarried(uint64_t key, const std::vector<to::Carried>& entries) {
  if (entries.empty()) {
    return;
  }
  std::lock_guard lock(K().mutex);
  std::vector<to::Carried>& kept = K().carried_kept[key];
  kept = to::WithKeptCarried(std::move(kept), entries);
}

/// The held entity of `record` in comp24's slots and its slot index, or {0, 0}.
std::pair<uint32_t, uint32_t> HeldOfRecord(uint8_t* base, uint32_t carrying, uint32_t record) {
  std::pair<uint32_t, uint32_t> found{0u, 0u};
  Slots(base, carrying, [&](uint32_t index, uint32_t thing) {
    if (found.first == 0u && LoadU32(base, thing + kEntityRecord) == record) {
      found = {thing, index};
    }
  });
  return found;
}

/// A guest block of `bytes`, or 0.
uint32_t Alloc(PPCContext& ctx, uint8_t* base, uint32_t bytes) {
  return refii::vfs::CallLhMalloc(ctx, base, bytes);
}

/// The mod weapons hero `key` carried when its save was written, put back on `entity` once its post-load step
/// has run: the weapon set's EquipWeaponByRecord, then, for a slot other than the one that equip chooses, the
/// game's release and attach into the saved slot. An entry not put back is kept for the hero's next save. On an
/// online joiner hero two's go to the co-op kit as the joiner's pick (the host arms the body); nothing else.
void Reequip(PPCContext& ctx, uint8_t* base, uint64_t key, uint32_t entity, const std::vector<to::Carried>& carry) {
  if (carry.empty()) {
    return;
  }
  const char* const who = key == kHeroTwoKey ? "player two's hero" : "the hero";
  if (RefiiCoopIsJoiner(base) != 0) {
    if (key != kHeroTwoKey) {
      return;
    }
    for (const to::Carried& entry : carry) {
      char fields[64];
      std::snprintf(fields, sizeof(fields), "player=2,op='weapon',record='0x%08x'", entry.record);
      refii::mods::PostEvent(REFII_MOD_HOST_HERO_KIND, fields);
      REXLOG_INFO("Refii save sections: mod weapon {:08X} of player two's hero goes to the co-op kit; the host "
                  "arms it (it was saved in '{}')", entry.record, entry.slot);
    }
    KeepCarried(key, carry);  // written again until the host's replica carries it (WithKeptCarried dedupes)
    return;
  }
  // Still the hero GiveCarried queued: alive, its UniqueID (entity+0x14/+0x18, as OwnerOfEntity reads it).
  if (!Plausible(entity) || (LoadU8(base, entity + kEntityFlags) & 0x40u) == 0u ||
      UniqueKey(LoadU32(base, entity + 0x14u), LoadU32(base, entity + 0x18u)) != key) {
    REXLOG_WARN("Refii save sections: {} carried mod weapon(s) not put back: entity 0x{:08X} is not {} now; kept for "
                "the next save", carry.size(), entity, who);
    KeepCarried(key, carry);
    return;
  }
  const uint32_t weapons = refii::fable2::EntityComponentAt(base, entity, kWeaponSet);
  const uint32_t carrying = refii::fable2::EntityComponentAt(base, entity, kCarrying);
  if (weapons == 0u || carrying == 0u || refii::fable2::EntityComponentAt(base, entity, kEquipDirect) == 0u) {
    REXLOG_WARN("Refii save sections: {} carried mod weapon(s) not put back on {} 0x{:08X}: no weapon set, held "
                "items or component 33; kept for the next save", carry.size(), who, entity);
    KeepCarried(key, carry);
    return;
  }
  const PPCContext saved = ctx;
  const uint32_t frame = (saved.r1.u32 - 0x200u) & ~0xFu;
  const auto call = [&](void (*fn)(PPCContext&, uint8_t*), uint32_t r3, uint32_t r4 = 0u, uint32_t r5 = 0u) {
    PPCContext work = saved;
    work.r1.u32 = frame;
    work.r3.u64 = r3;
    work.r4.u64 = r4;
    work.r5.u64 = r5;
    fn(work, base);
    return work.r3.u32;
  };
  for (const to::Carried& entry : carry) {
    if (HeldOfRecord(base, carrying, entry.record).first == 0u) {
      call(rex_CECWeaponSet_EquipWeaponByRecord, weapons, entry.record, 0u);
    }
  }
  std::vector<to::Carried> missed;
  for (const to::Carried& entry : carry) {
    const auto [item, index] = HeldOfRecord(base, carrying, entry.record);
    if (item == 0u) {
      REXLOG_WARN("Refii save sections: mod weapon {:08X} was not put back on {} (the equip made no item); kept for "
                  "the next save", entry.record, who);
      missed.push_back(entry);
      continue;
    }
    PPCContext work = saved;
    work.r1.u32 = frame;
    const std::string now = SlotName(work, base, carrying, index);
    if (now != entry.slot) {
      const uint32_t name = frame + 0x80u;
      const uint32_t text = frame + 0xC0u;
      std::memcpy(base + text, entry.slot.c_str(), entry.slot.size() + 1u);
      call(rex_lhCharString_CtorFromCStr, name, text, 0xFFFFFFFFu);
      PPCContext release = saved;
      release.r1.u32 = frame;
      release.r3.u64 = carrying;
      release.r4.u64 = item;
      refii::mods::CallGuest(release, base, refii::guest::Address(kReleaseEntity));
      // A held_item handler can cancel the release (rex_CECHeldItems_ReleaseSlot honours e.cancel); attaching a
      // weapon still in a slot would leave two entries for it.
      if (HeldOfRecord(base, carrying, entry.record).first == 0u) {
        call(rex_CECHeldItems_AttachItemToSlot, carrying, name, item);
      } else {
        REXLOG_WARN("Refii save sections: mod weapon {:08X} stays in '{}': its release was cancelled", entry.record,
                    now);
      }
      call(rex_lhCharString_Dtor, name);
    }
    const auto [after, at] = HeldOfRecord(base, carrying, entry.record);
    PPCContext check = saved;
    check.r1.u32 = frame;
    REXLOG_INFO("Refii save sections: mod weapon {:08X} put back on {} in '{}' (it was saved in '{}')", entry.record,
                who, after != 0u ? SlotName(check, base, carrying, at) : std::string("no slot"), entry.slot);
  }
  KeepCarried(key, missed);
  ctx = saved;
}

/// The level activation: every hero queued is taken, applied or not.
void ReequipCarried(PPCContext& ctx, uint8_t* base) {
  std::map<uint64_t, Kept::Queued> queued;
  {
    std::lock_guard lock(K().mutex);
    queued = std::exchange(K().reequip, {});
  }
  for (const auto& [key, hero] : queued) {
    Reequip(ctx, base, key, hero.entity, hero.carried);
  }
}

}  // namespace

Part TakeOutPart() { return Part{to::kPartTag, &Take, &After, &Give}; }

Part CarriedPart() { return Part{to::kCarriedTag, &TakeCarried, nullptr, &GiveCarried}; }

void SaveWindow(bool open) {
  t_save_window += open ? 1 : (t_save_window > 0 ? -1 : 0);
  WindowClosed();
}

void ForgetKept() {
  std::lock_guard lock(K().mutex);
  K().by_key.clear();
  K().carried_kept.clear();
  K().reequip.clear();
}

void ForgetHeroTwo() {
  std::lock_guard lock(K().mutex);
  K().by_key.erase(kHeroTwoKey);
  K().carried_kept.erase(kHeroTwoKey);
  K().reequip.erase(kHeroTwoKey);
}

void HeroTwoCarried(PPCContext& ctx, uint8_t* base, uint32_t entity) {
  Kept::Queued hero;
  {
    std::lock_guard lock(K().mutex);
    const auto queued = K().reequip.find(kHeroTwoKey);
    if (queued == K().reequip.end() || queued->second.entity != entity) {
      return;
    }
    // The create ran the post-load step itself only with the level byte set (8238B98C / 8239115C); otherwise the
    // level activation runs it, and takes the queue then. A joiner hands the weapons to the kit either way.
    const uint32_t manager = LoadU32(base, refii::guest::Address(kEntityManager));
    if (RefiiCoopIsJoiner(base) == 0 && (!Plausible(manager) || LoadU8(base, manager + kLevelActive) == 0u)) {
      return;
    }
    hero = std::move(queued->second);
    K().reequip.erase(queued);
  }
  Reequip(ctx, base, kHeroTwoKey, hero.entity, hero.carried);
}

bool ModRecordsStated() { return AnyModRecord(); }

bool IsStatedModRecord(uint32_t record) { return record != 0u && AnyModRecord() && IsModRecord(record); }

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

// The index accessor: r3 the inventory, r4 a ref {item, unit}. TU1 0x824F4360 / disc 0x8261E068. A mod unit
// answers its post-give-back index, never -1 (the resolver's signed compare binds -1 to the first item).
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

// The weapon set writer: r3 the manager, r6 the write flag. TU1 0x824A92F8 / disc 0x82491C48. Its four last-weapon
// record ids are fields with no setter, so a mod record among them is stated 0 for the length of the write and put
// back after; nothing is given back at load, the next draw or switch states them again.
REX_EXTERN(rex_CECWeaponSetManager_Serialize) {
  REX_FUNC_PROLOGUE();
  using namespace refii::saves;
  const uint32_t manager = ctx.r3.u32;
  if ((ctx.r6.u32 & 0xFFu) == 0u || !Plausible(manager) || !Active()) {
    __imp__rex_CECWeaponSetManager_Serialize(ctx, base);
    return;
  }
  constexpr uint32_t kLastWeapon[] = {0x54u, 0x58u, 0x5Cu, 0x60u};
  uint32_t held[4] = {};
  bool any = false;
  for (int i = 0; i < 4; ++i) {
    held[i] = LoadU32(base, manager + kLastWeapon[i]);
    if (IsModRecord(held[i])) {
      StoreU32(base, manager + kLastWeapon[i], 0u);
      any = true;
    } else {
      held[i] = 0u;
    }
  }
  __imp__rex_CECWeaponSetManager_Serialize(ctx, base);
  if (!any) {
    return;
  }
  for (int i = 0; i < 4; ++i) {
    if (held[i] != 0u) {
      StoreU32(base, manager + kLastWeapon[i], held[i]);
    }
  }
  REXLOG_INFO("Refii save sections: the weapon set 0x{:08X} was written without its mod weapon record(s) "
              "(melee {:08X} ranged {:08X} secondary {:08X} disarmed {:08X})",
              manager, held[0], held[1], held[2], held[3]);
}

// The level activation: r3 the entity manager. TU1 0x823640E0 / disc 0x8235F780. When it returns every loaded
// entity's components have run vf12 (sub_8238D7A0 / sub_82392F70, +0x30); the hero's carried mod weapons go
// back on it then.
REX_EXTERN(rex_lhEntityManager_ActivateLevel) {
  REX_FUNC_PROLOGUE();
  __imp__rex_lhEntityManager_ActivateLevel(ctx, base);
  refii::saves::ReequipCarried(ctx, base);
}
