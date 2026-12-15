// A visiting hero's personal state, home: the visit record (core/visit_record_rule.h).
//
// The guest's calls, read in the binary (TU1 / disc):
//
//   PLAYER TWO'S HERO PACKAGE (W2) is written by the save dispatcher's player-two write-back `sub_82445680` /
//     `sub_824E8C78` (callers the dispatcher `sub_82445398` 0x82445660 / `sub_824E8990` 0x824E8C58, and
//     `sub_826A6E70` 0x826A6F54 / `sub_824130C0` 0x824131A4) through `lhSaveManager_WriteHeroPackage` into SaveMgr+4
//     (`addi r30,r31,4` 0x82445698); the hooks in player_state_hooks.cpp see it return. The "saving" notice around
//     it (`sub_82448B38` / `sub_82448D80`) touches no component.
//   AN ONLINE JOINER'S OWN HERO PACKAGE is its dispatcher's only write on a client (key 2, SaveMgr+4, the hero
//     package alone: player_state_hooks.cpp), at its own save beats and at its leave (HandleLostConnection); the
//     joiner built that hero two from its own save (hooks/coop_hero_seed.cpp), so the record goes beside its own
//     save as on the couch. The online host never writes a hero package for player two (the write-back is local
//     co-op only), so a visit never writes the host's save for the joiner.
//   THE ENTITY SERIALIZER writes a component as `vf1(archive, "EC")`, `vf12(archive, "Hash", &hash)` (a u32
//     attribute: the writer's slot 12 `LHXML__CBinaryXMLWriteStream_vf12` 0x82C8A3F8 stores it as type 2), then the
//     component's slot 9 with the write flag (`li r6,1` / `mr r5,r20` mode 1 / `mr r4,r31` / `lwz r11,0x24(r7)`
//     0x8238C8E8..0x8238C900), then `vf3` (0x8238C904..0x8238C914), all inside `vf1(archive, "EntityComponents")`
//     (0x8238C81C); disc 0x82391FEC .. 0x823920E4, the same at the same offsets (`sub_82391C90`, 0x484 both). The
//     record is written the same way, by the same calls, for the seeded components only, into the guest archive
//     household_persist.cpp keeps other state in (GuestArchiveSave).
//   THE MOD TAKE-OUT: the inventory and worn writers the components' slot 9 reaches are hooked
//     (hooks/entity_save_takeout.cpp) and leave a mod record out inside an entity window; the record's writes run
//     inside one (refii::saves::WriteHeroTwo), so hero two's mod records go to its section, not the record.
//   PLAYER ONE'S SAVE LOAD (L1) builds hero one {1,0} inside `SaveGame_LoadFromDevice`: hooks/coop_hero_seed.cpp
//     hands that build the record's reader for the seeded components.
//   PLAYER ONE'S FULL PACKAGE (W1) writes hero one whole into the game's own mainsave.bin: a record read into
//     hero one at the load is in the game's file from then on, and goes.

#include <cstdint>
#include <cstring>
#include <string>
#include <vector>

#include <rex/logging.h>
#include <rex/ppc/context.h>

#include "core/coop_hero_seed_rule.h"
#include "core/payload_bridge_fable2.h"
#include "core/refii_mod.h"
#include "core/visit_record_rule.h"
#include "hooks/coop_hero_seed.h"
#include "hooks/entity_save_wrap.h"
#include "hooks/visit_record.h"
#include "vfs_hooks_private.h"

extern "C" int RefiiCoopGetOwnHero(void);

namespace refii::mpsave {
namespace {

using refii::mods::CallVirtual;
using refii::mods::StoreU32;

constexpr uint32_t kEnter = 1u;
constexpr uint32_t kLeave = 3u;
constexpr uint32_t kSerialize = 9u;
constexpr uint32_t kAttribute = 12u;
constexpr uint32_t kSaveMode = 1u;
constexpr uint32_t kWrite = 1u;
constexpr int32_t kMaxSave = 16 << 20;
constexpr char kMainSave[] = "mainsave.bin";

/// The save whose record was read into hero one at its load, dropped at the next full package.
std::string g_read_into;
/// The save a load armed the record for.
std::string g_loading;

bool Plausible(uint32_t at) { return at >= 0x10000u && at < 0xC0000000u; }

std::vector<uint8_t> MainSave(const std::string& save) {
  std::vector<uint8_t> bytes;
  const int32_t size = refii_bridge_save_file_get(save.c_str(), kMainSave, nullptr, 0u);
  if (size <= 0 || size > kMaxSave) {
    return bytes;
  }
  bytes.resize(static_cast<size_t>(size));
  if (refii_bridge_save_file_get(save.c_str(), kMainSave, bytes.data(), static_cast<uint32_t>(size)) != size) {
    bytes.clear();
  }
  return bytes;
}

uint64_t DigestOf(const std::vector<uint8_t>& bytes) { return refii::visit::Digest(bytes.data(), bytes.size()); }

std::vector<uint8_t> Blob(int32_t player) {
  const std::string key(refii::visit::kKey);
  const int32_t size = refii_bridge_player_blob_get(player, key.c_str(), nullptr, 0u);
  if (size <= 0) {
    return {};
  }
  std::vector<uint8_t> bytes(static_cast<size_t>(size));
  if (refii_bridge_player_blob_get(player, key.c_str(), bytes.data(), static_cast<uint32_t>(size)) != size) {
    return {};
  }
  return bytes;
}

uint32_t Slot(const refii::vfs::GuestArchive& a, uint8_t* base, uint32_t object, uint32_t slot, uint32_t r4 = 0u,
              uint32_t r5 = 0u, uint32_t r6 = 0u) {
  PPCContext work = a.frame;
  work.r4.u64 = r4;
  work.r5.u64 = r5;
  work.r6.u64 = r6;
  return Plausible(object) && CallVirtual(work, base, object, slot) ? work.r3.u32 : 0u;
}

/// The element names and the hash's u32 in the body's guest scratch.
struct Names {
  uint32_t components;
  uint32_t ec;
  uint32_t hash;
  uint32_t value;
};
Names Write(const refii::vfs::GuestArchive& a, uint8_t* base) {
  const Names names{a.names, a.names + 0x20u, a.names + 0x28u, a.names + 0x30u};
  std::memcpy(base + names.components, "EntityComponents", 17u);
  std::memcpy(base + names.ec, "EC", 3u);
  std::memcpy(base + names.hash, "Hash", 5u);
  return names;
}

}  // namespace

std::vector<uint8_t> WaitingVisit(int32_t player, const std::vector<uint8_t>& mainsave) {
  const std::vector<uint8_t> blob = Blob(player);
  refii::visit::Record record;
  if (blob.empty() || !refii::visit::Decode(blob.data(), blob.size(), record) ||
      !refii::visit::Applies(record.digest, DigestOf(mainsave))) {
    return {};
  }
  return std::move(record.archive);
}

void VisitHeroPackageWritten(PPCContext& ctx, uint8_t* base, const std::string& save) {
  if (base == nullptr || save.empty() || RefiiCoopGetOwnHero() == 0) {
    return;
  }
  const uint32_t two = refii_mod_player_hero(base, 2);
  if (!refii::coopseed::SeededFrom(two, save)) {
    REXLOG_INFO("Refii visit record: hero two was not built from save '{}' this session; no record is taken", save);
    return;
  }
  const uint64_t digest = DigestOf(MainSave(save));
  if (digest == 0u) {
    REXLOG_WARN("Refii visit record: save '{}' has no {}; no record is taken", save, kMainSave);
    return;
  }
  uint32_t written = 0u;
  std::vector<uint8_t> archive;
  // Hero two's mod records stay out of the record, as out of a save: what the take-out takes is hero two's
  // section, written into player two's store with this hero package (refii.hero.mods).
  refii::saves::WriteHeroTwo(ctx, base, two, [&] {
    archive = refii::vfs::GuestArchiveSave(ctx, base, refii::visit::kTop, [&](const refii::vfs::GuestArchive& a) {
      const Names names = Write(a, base);
      Slot(a, base, a.archive, kEnter, names.components);
      for (const refii::coopseed::Kind& kind : refii::coopseed::kKinds) {
        const uint32_t component = refii_mod_component(base, two, kind.id);
        if (component == 0u) {
          continue;
        }
        Slot(a, base, a.archive, kEnter, names.ec);
        StoreU32(base, names.value, kind.hash);
        Slot(a, base, a.archive, kAttribute, names.hash, names.value);
        Slot(a, base, component, kSerialize, a.archive, kSaveMode, kWrite);
        Slot(a, base, a.archive, kLeave);
        ++written;
      }
      Slot(a, base, a.archive, kLeave);
    });
  });
  if (archive.empty() || written == 0u) {
    REXLOG_WARN("Refii visit record: hero two's parts did not write; the record beside save '{}' is left as it is",
                save);
    return;
  }
  const std::vector<uint8_t> blob = refii::visit::Encode(digest, archive);
  const std::string key(refii::visit::kKey);
  refii_bridge_player_blob_set(2, key.c_str(), blob.data(), static_cast<uint32_t>(blob.size()));
  REXLOG_INFO("Refii visit record: {} part(s) of hero two go home beside save '{}' ({} bytes)", written, save,
              blob.size());
}

void VisitSaveLoading(PPCContext& ctx, uint8_t* base, const std::string& save, bool fail_quest) {
  g_read_into.clear();
  g_loading.clear();
  if (base == nullptr || save.empty()) {
    return;
  }
  const std::vector<uint8_t> blob = Blob(1);
  if (blob.empty()) {
    return;
  }
  refii::visit::Record record;
  if (!refii::visit::Decode(blob.data(), blob.size(), record)) {
    REXLOG_WARN("Refii visit record: the record beside save '{}' does not read; it is left as it is", save);
    return;
  }
  if (fail_quest) {
    REXLOG_INFO("Refii visit record: save '{}' loads its fail-quest file; the record waits for its main save", save);
    return;
  }
  if (!refii::visit::Applies(record.digest, DigestOf(MainSave(save)))) {
    REXLOG_INFO("Refii visit record: save '{}' was written elsewhere since the visit; its record is kept, not read",
                save);
    return;
  }
  if (refii::coopseed::ArmLoad(ctx, base, record.archive, save)) {
    g_loading = save;
  }
}

void VisitSaveLoaded(uint8_t* base, bool loaded) {
  const uint32_t read = refii::coopseed::DisarmLoad(base);
  if (g_loading.empty()) {
    return;
  }
  if (loaded && read != 0u) {
    g_read_into = g_loading;
    REXLOG_INFO("Refii visit record: {} part(s) of hero one read from the record beside save '{}'", read, g_loading);
  } else {
    REXLOG_WARN("Refii visit record: the load of save '{}' read none of its record ({} part(s))", g_loading, read);
  }
  g_loading.clear();
}

void VisitPackageWritten() {
  if (g_read_into.empty()) {
    return;
  }
  const std::string key(refii::visit::kKey);
  refii_bridge_player_blob_set(1, key.c_str(), nullptr, 0u);
  REXLOG_INFO("Refii visit record: hero one is in the game's own file now; the record read from save '{}' goes",
              g_read_into);
  g_read_into.clear();
}

void VisitNewGame() {
  g_read_into.clear();
  g_loading.clear();
}

}  // namespace refii::mpsave
