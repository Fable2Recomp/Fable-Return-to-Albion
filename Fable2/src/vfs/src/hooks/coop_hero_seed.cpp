// Co-op: hero two's components read from player two's own save while the game builds the body (couch, and an
// online joiner's own hero two).
//
// The guest's calls, read in the binary (TU1 / disc):
//
//   THE BODY IS MADE by `lhNetManager_SetupHenchman` (TU1 0x8233D090 / disc 0x8231FA68) when entity {2,0} is not
//     alive: `bl sub_82264488` / `lbz r11,0x90(r3)` / `rlwinm r10,r11,0,25,25` 0x8233D1F8..0x8233D208 (disc
//     0x8231FBD0..0x8231FBE0), else it retypes the body (0x8233D2E0 / 0x8231FCB8). Creation reaches the builder
//     `sub_8238DCC8` / `sub_82393498` through `sub_8238B860` / `sub_82391030` with no archive and flag 0
//     (`li r6,0` / `li r5,0` 0x8238B8EC / 0x823910BC), after `stw r11,0x14(r31)` / `stw r10,0x18(r31)` put the
//     id {2,0} on the entity (0x8238B8CC / 0x8239109C).
//   THE BUILDER'S COMPONENT LOOP is the save load's: r14 the flag (`mr r14,r6` 0x8238DCF0), r22 the archive
//     (`mr r22,r5` 0x8238DCEC), r19 the entity, r31 the def's {id, hash} entry; per component slot 8 takes r14
//     (`mr r5,r14` 0x8238E848 / 0x82394018), then with r22 set the archive's next `EC` element is opened, its
//     `Hash` compared with `*(r31+4)` and slot 9 reads it (`li r6,0` / `mr r5,r14` / `lwz r10,0x24(r11)`
//     0x8238E8EC..0x8238E8FC / 0x823940BC..0x823940CC), the element closed after; every path reaches
//     `cmplwi cr6,r24,0` 0x8238E91C / 0x823940EC, and r22 is tested once more at 0x8238E960 / 0x82394130. The
//     save load runs it with flag 1 (`li r5,1` 0x82367314 / 0x823629B4): no InitialItems, no InitialModifiers,
//     the components read onto their empty selves.
//   NO HERO PACKAGE for {2,0}: r24 = `sub_82448548(SaveMgr, entity)` / `sub_824EBB78` answers player one's
//     entity (0x824485A0..0x824485BC / 0x824EBBD0..0x824EBBEC) or its render object (0x824485D8 / 0x824EBC08), else 0.
//   THE SAVE is the guest's own documents, read with the guest's own reader as its loader reads them: `Header`
//     on one reader (SaveGame_DeserializeAndLoadLevel 0x82447BCC), then `EntityManager` on another over the
//     same stream (`sub_82366FD0` 0x82366FFC), `Entities` (`sub_82367278` 0x823672A4) and one `Entity` each,
//     whose `UniqueID` holds `UIDGameID` and `UIDEditorID` (`sub_824B27B8` 0x824B2810 / 0x824B284C, through
//     `sub_82390088`). The reader's slot 2 enters the next child only when it bears the name asked (any child
//     for none, `LHXML__CBinaryXMLReadStream_vf2_p` 0x82C8C1F8 / 0x82C859E0), slot 3 leaves the current one
//     past its unread children (0x82C8C2B8 / 0x82C85AA0), slot 12 reads a u32 attribute (0x82C8AE90).
//
//   AN ONLINE JOINER BUILDS ITS OWN HERO TWO the same way: SetupHenchman runs on the client (its client-only
//     bind of key 2 to a body it CREATED, `lbz r11,0x34(r28)` / `lbz r11,0x36(r28)` / `cmplwi cr6,r29,0` /
//     `li r4,2` / `bl sub_82264230` 0x8233D5E0..0x8233D624, disc 0x8231FFB8..0x8231FFFC), creating through
//     `sub_82315030` → `sub_823176C8` (`..., 2)`) → `sub_8238B9C8`, which puts {2,0} on the body (`stw r29,var_40`
//     / `stw r11,var_3C` 0x8238BA94 / 0x8238BA98, disc `sub_82391198` 0x82391264 / 0x82391268). The host's
//     replication never makes it: the create packet spawns only game ids 0 or above 4 (`cmplwi cr6,r31,4` /
//     `bgt` / `cmplwi cr6,r31,0` / `bne loc_8232EDE4` 0x8232EAFC..0x8232EB08, disc 0x823114D4..0x823114E0) and
//     updates an existing {1..4,0} in place ("CLIENT_SPAWN_ENTITY *** Clash - Updating", 0x8232EDE8). The
//     joiner's hero save is SaveMgr+4, its own pick (LoadCoopHero), the name its dispatcher writes on a client
//     (`sub_82444C40` `addi r4,r30,4` 0x82444CFC, disc `sub_824E8238` 0x824E82F4).
//
// So for hero two at a couch join, and at an online joiner's own build of it, with player two in their own hero,
// the two midasms below give the builder a reader standing in that save's hero `EntityComponents`, and flag 1,
// for the seeded components only (core/coop_hero_seed_rule.h); every other component is built as before. A visit
// record waiting beside that save (core/visit_record_rule.h), taken against the mainsave.bin the save still
// holds, is that hero as it last left a host's world: the join reads it instead. The online host never seeds:
// its hero two is the joiner's, whose save is on the joiner's machine.
//
// HOME: when player one's save loads, hero one {1,0} is built by the same loop with flag 1 and the save's reader
// as r22 (the deserializer `mr r5,r30` / `bl sub_8238DCC8` 0x8238CAEC / 0x8238CAF4, disc 0x823922BC /
// 0x823922C4), inside SaveGame_LoadFromDevice (0x82446E74 SaveGame_DeserializeAndLoadLevel → 0x82447C20
// World_LoadLevelFromSaveHeader → World_LoadLevel_Execute → Level_MountLevelVfsAndLoadResources 0x8250E3C4 →
// sub_82366FD0 0x82367068 → sub_82367278 0x82367320; disc 0x824EA4B4 → 0x824EB260 → … 0x825F3804 → 0x82362708
// → 0x823629C0). For the seeded components the midasms hand that loop the visit record's reader in place of the
// save's and give the save's back after: the builder's scan of the save's reader only moves forward past the
// element it did not open (0x8238E864..0x8238E8D8), so the next component finds its own.

#include <atomic>
#include <cstdint>
#include <cstring>
#include <iterator>
#include <memory>
#include <string>
#include <vector>

#include <rex/logging.h>
#include <rex/ppc/context.h>

#include "core/coop_hero_seed_rule.h"
#include "core/guest_build.h"
#include "core/guest_state.h"
#include "core/payload_bridge_fable2.h"
#include "core/refii_mod.h"
#include "core/visit_record_rule.h"
#include "hooks/coop_hero_seed.h"
#include "hooks/entity_save_wrap.h"
#include "hooks/visit_record.h"

extern "C" int RefiiCoopGetOwnHero(void);
extern "C" int32_t RefiiCoopIsJoiner(uint8_t* base);
extern "C" uint8_t* RefiiGuestBase(void);

namespace {

using refii::mods::CallGuest;
using refii::mods::CallVirtual;
using refii::mods::Frame;
using refii::mods::LoadU32;
using refii::mods::StoreU32;

constexpr uint32_t kTryEnter = 2u;
constexpr uint32_t kLeave = 3u;
constexpr uint32_t kRelease = 2u;
constexpr uint32_t kAttribute = 12u;
constexpr uint32_t kStreamBuffer = 0x10000u;
constexpr uint32_t kLocalCoop = 2u;
constexpr int32_t kMaxSave = 16 << 20;
constexpr char kMainSave[] = "mainsave.bin";

constexpr uint32_t kFile = 0x000u;
constexpr uint32_t kBasic = 0x008u;
constexpr uint32_t kPacked = 0x010u;
constexpr uint32_t kUid = 0x018u;
constexpr uint32_t kValue = 0x020u;
constexpr uint32_t kHeaderReader = 0x040u;
constexpr uint32_t kEntityReader = 0x120u;
constexpr uint32_t kNames = 0x200u;
constexpr uint32_t kBlock = 0x300u;

constexpr const char* kNameList[] = {"Header",    "EntityManager",    "Entities", "Entity", "UniqueID",
                                     "UIDGameID", "UIDEditorID",      "EntityComponents",   "EC",
                                     "Hash",      refii::visit::kTop};
enum Name {
  kHeader,
  kEntityManager,
  kEntities,
  kEntity,
  kUniqueId,
  kGameId,
  kEditorId,
  kComponents,
  kEc,
  kHash,
  kRecordTop
};

bool Plausible(uint32_t at) { return at >= 0x10000u && at < 0xC0000000u; }

uint32_t Game(uint8_t* base) {
  const uint32_t root = LoadU32(base, refii::guest::Address(0x83496AB8u));
  return Plausible(root) ? LoadU32(base, root + 12u) : 0u;
}

/// The text of the LHString at `at` ({char*, length} behind one pointer), or empty.
std::string LhText(uint8_t* base, uint32_t at) {
  const uint32_t rep = Plausible(at) ? LoadU32(base, at) : 0u;
  if (!Plausible(rep)) {
    return {};
  }
  const uint32_t text = LoadU32(base, rep);
  const uint32_t length = LoadU32(base, rep + 4u);
  if (!Plausible(text) || length == 0u || length > 64u) {
    return {};
  }
  return std::string(reinterpret_cast<const char*>(base + text), length);
}

/// One guest copy of the save, its stream, and the two readers the loader would use on it.
struct Chain {
  PPCContext frame;
  uint32_t block = 0u;
  uint32_t file = 0u;
  uint32_t names[std::size(kNameList)] = {};
  bool header_made = false;
  bool entity_made = false;

  explicit Chain(const PPCContext& ctx) : frame(Frame(ctx, 0x200u)) {}

  uint32_t Call(uint8_t* base, uint32_t address, uint32_t r3, uint32_t r4 = 0u, uint32_t r5 = 0u,
                uint32_t r6 = 0u) const {
    PPCContext work = frame;
    work.r3.u64 = r3;
    work.r4.u64 = r4;
    work.r5.u64 = r5;
    work.r6.u64 = r6;
    return CallGuest(work, base, refii::guest::Address(address)) ? work.r3.u32 : 0u;
  }

  uint32_t Virtual(uint8_t* base, uint32_t object, uint32_t slot, uint32_t r4 = 0u, uint32_t r5 = 0u) const {
    PPCContext work = frame;
    work.r4.u64 = r4;
    work.r5.u64 = r5;
    return Plausible(object) && CallVirtual(work, base, object, slot) ? work.r3.u32 : 0u;
  }

  uint32_t Reader() const { return block + kEntityReader; }

  bool Enter(uint8_t* base, uint32_t reader, Name name) const {
    return (Virtual(base, reader, kTryEnter, names[name]) & 0xFFu) != 0u;
  }

  /// Into the next child named `name` of the reader's element, past the ones before it.
  bool EnterAfter(uint8_t* base, uint32_t reader, Name name, uint32_t limit) const {
    for (uint32_t n = 0; n < limit; ++n) {
      if (Enter(base, reader, name)) {
        return true;
      }
      if ((Virtual(base, reader, kTryEnter, 0u) & 0xFFu) == 0u) {
        return false;
      }
      Virtual(base, reader, kLeave);
    }
    return false;
  }

  /// The bytes in a guest memory file and the zlib stream over it (`packed`), its basic stream (`basic`);
  /// the element names written into the block. False when either could not be made.
  bool Streams(uint8_t* base, const std::vector<uint8_t>& bytes, uint32_t& basic, uint32_t& packed) {
    PPCContext work = frame;
    block = refii::vfs::CallLhMalloc(work, base, kBlock);
    if (!Plausible(block)) {
      block = 0u;
      return false;
    }
    std::memset(base + block, 0, kBlock);
    uint32_t at = block + kNames;
    for (size_t i = 0; i < std::size(kNameList); ++i) {
      const size_t size = std::strlen(kNameList[i]) + 1u;
      std::memcpy(base + at, kNameList[i], size);
      names[i] = at;
      at += static_cast<uint32_t>((size + 3u) & ~size_t{3});
    }
    Call(base, 0x82B4AF20u, block + kFile, static_cast<uint32_t>(bytes.size()), 0u);
    file = LoadU32(base, block + kFile);
    const uint32_t data = Plausible(file) ? LoadU32(base, file + 20u) : 0u;
    if (!Plausible(data)) {
      return false;
    }
    std::memcpy(base + data, bytes.data(), bytes.size());
    Call(base, 0x82B4E3F0u, block + kBasic, file, 0u, kStreamBuffer);
    basic = LoadU32(base, block + kBasic);
    Call(base, 0x82B4D990u, block + kPacked, basic, kStreamBuffer, 0u);
    packed = LoadU32(base, block + kPacked);
    if (!Plausible(basic) || !Plausible(packed)) {
      Virtual(base, packed, kRelease);
      Virtual(base, basic, kRelease);
      return false;
    }
    return true;
  }

  /// A save's bytes: the reader standing in the hero's `EntityComponents`.
  bool OpenSave(uint8_t* base, const std::vector<uint8_t>& bytes) {
    uint32_t basic = 0u;
    uint32_t packed = 0u;
    if (!Streams(base, bytes, basic, packed)) {
      return false;
    }
    const uint32_t header = block + kHeaderReader;
    const uint32_t reader = Reader();
    Call(base, 0x82C8BF70u, header, packed);
    header_made = true;
    const bool headed = (Call(base, 0x82C8A910u, header, names[kHeader]) & 0xFFu) != 0u;
    if (headed) {
      Virtual(base, header, kLeave);
      Call(base, 0x82C8BF70u, reader, packed);
      entity_made = true;
    }
    Virtual(base, packed, kRelease);
    Virtual(base, basic, kRelease);
    if (!headed || (Call(base, 0x82C8A910u, reader, names[kEntityManager]) & 0xFFu) == 0u ||
        !EnterAfter(base, reader, kEntities, 16u)) {
      return false;
    }
    for (uint32_t n = 0; n < 65536u && Enter(base, reader, kEntity); ++n) {
      if (EnterAfter(base, reader, kUniqueId, 16u)) {
        StoreU32(base, block + kUid, 0xFFFFFFFFu);
        StoreU32(base, block + kUid + 4u, 0xFFFFFFFFu);
        Call(base, 0x82390088u, reader, names[kGameId], block + kUid);
        Call(base, 0x82390088u, reader, names[kEditorId], block + kUid + 4u);
        Virtual(base, reader, kLeave);
        if (refii::coopseed::SavedHero(LoadU32(base, block + kUid), LoadU32(base, block + kUid + 4u))) {
          return EnterAfter(base, reader, kComponents, 64u);
        }
      }
      Virtual(base, reader, kLeave);
    }
    return false;
  }

  /// A visit record's archive (core/visit_record_rule.h): the reader standing in its `EntityComponents`.
  bool OpenRecord(uint8_t* base, const std::vector<uint8_t>& archive) {
    uint32_t basic = 0u;
    uint32_t packed = 0u;
    if (!Streams(base, archive, basic, packed)) {
      return false;
    }
    const uint32_t reader = Reader();
    Call(base, 0x82C8BF70u, reader, packed);
    entity_made = true;
    Virtual(base, packed, kRelease);
    Virtual(base, basic, kRelease);
    return (Call(base, 0x82C8A910u, reader, names[kRecordTop]) & 0xFFu) != 0u &&
           EnterAfter(base, reader, kComponents, 4u);
  }

  bool Open(uint8_t* base, const std::vector<uint8_t>& bytes, bool record) {
    return record ? OpenRecord(base, bytes) : OpenSave(base, bytes);
  }

  /// The hashes of the hero's `EC` elements in stream order; the reader is spent.
  std::vector<uint32_t> Hashes(uint8_t* base) const {
    std::vector<uint32_t> order;
    const uint32_t reader = Reader();
    for (uint32_t n = 0; n < 512u && Enter(base, reader, kEc); ++n) {
      StoreU32(base, block + kValue, 0u);
      if ((Virtual(base, reader, kAttribute, names[kHash], block + kValue) & 0xFFu) != 0u) {
        order.push_back(LoadU32(base, block + kValue));
      }
      Virtual(base, reader, kLeave);
    }
    return order;
  }

  void Close(uint8_t* base) {
    if (entity_made) {
      Call(base, 0x82C8B610u, Reader());
    }
    if (header_made) {
      Call(base, 0x82C8B610u, block + kHeaderReader);
    }
    if (Plausible(file)) {
      Virtual(base, file, kRelease);
    }
    if (block != 0u) {
      PPCContext work = frame;
      refii::vfs::CallLhFree(work, base, block);
    }
    block = 0u;
    file = 0u;
    header_made = false;
    entity_made = false;
  }
};

/// The seed while the guest builds a hero: armed around SetupHenchman (hero two at a join) or around
/// LoadFromDevice (hero one at a load), on the thread that runs it.
struct Armed {
  std::atomic<bool> on{false};
  refii::coopseed::Build build = refii::coopseed::Build::kJoin;
  uint32_t reader = 0u;
  refii::coopseed::Seed seed;
  bool component = false;
  uint32_t kept_flag = 0u;
  uint32_t kept_archive = 0u;
  uint32_t read = 0u;
  uint32_t entity = 0u;
  bool record = false;
  std::string save;
};

Armed g_seed;
std::unique_ptr<Chain> g_chain;

/// The hero two the last join built from a save's own components, and that save.
struct Seeded {
  uint32_t entity = 0u;
  std::string save;
};
Seeded g_seeded;

/// Reads `bytes` twice (the scan only moves forward): the hashes in order, then a reader left standing for the
/// builder. Armed on success.
bool ArmFrom(const PPCContext& ctx, uint8_t* base, refii::coopseed::Build build, const std::vector<uint8_t>& bytes,
             bool record, const std::string& save) {
  std::vector<uint32_t> order;
  {
    Chain scan(ctx);
    if (scan.Open(base, bytes, record)) {
      order = scan.Hashes(base);
    }
    scan.Close(base);
  }
  refii::coopseed::Seed seed{order};
  if (seed.Held() == 0u) {
    REXLOG_WARN("Refii co-op seed: {} of save '{}' holds none of the seeded parts ({} element(s))",
                record ? "the visit record" : "the hero {1,0}", save, order.size());
    return false;
  }
  auto chain = std::make_unique<Chain>(ctx);
  if (!chain->Open(base, bytes, record)) {
    chain->Close(base);
    REXLOG_WARN("Refii co-op seed: {} of save '{}' did not open a second time", record ? "the visit record" : "the save",
                save);
    return false;
  }
  g_seed.build = build;
  g_seed.reader = chain->Reader();
  g_seed.seed = std::move(seed);
  g_seed.component = false;
  g_seed.read = 0u;
  g_seed.entity = 0u;
  g_seed.record = record;
  g_seed.save = save;
  g_chain = std::move(chain);
  g_seed.on.store(true, std::memory_order_release);
  return true;
}

/// Ends the arming; the components read.
uint32_t Disarm(uint8_t* base) {
  if (!g_seed.on.exchange(false, std::memory_order_acq_rel)) {
    return 0u;
  }
  const uint32_t read = g_seed.read;
  g_seed.reader = 0u;
  g_seed.component = false;
  g_seed.seed = {};
  if (g_chain != nullptr && base != nullptr) {
    g_chain->Close(base);
  }
  g_chain.reset();
  return read;
}

/// SetupHenchman's own test: entity {2,0} found by `sub_82264488(**(*(game+88)+4), &uid)` and alive
/// (0x8233D1EC..0x8233D208 / 0x8231FBC4..0x8231FBE0).
bool HeroTwoAlive(const PPCContext& ctx, uint8_t* base, uint32_t game) {
  const uint32_t manager = LoadU32(base, game + 88u);
  const uint32_t cell = Plausible(manager) ? LoadU32(base, manager + 4u) : 0u;
  const uint32_t entities = Plausible(cell) ? LoadU32(base, cell) : 0u;
  if (!Plausible(entities)) {
    return false;
  }
  PPCContext work = Frame(ctx, 0x200u);
  const uint32_t uid = work.r1.u32 + 0x80u;
  StoreU32(base, uid, 2u);
  StoreU32(base, uid + 4u, 0u);
  work.r3.u64 = entities;
  work.r4.u64 = uid;
  if (!CallGuest(work, base, refii::guest::Address(0x82264488u))) {
    return false;
  }
  return Plausible(work.r3.u32) && refii_mod_entity_alive(base, work.r3.u32) != 0;
}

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

}  // namespace

/// Before SetupHenchman: on a couch join, or on an online joiner, that will CREATE hero two in player two's own
/// hero, the reader the builder takes for the seeded components.
extern "C" void RefiiCoopHeroSeedOpen(void* context, uint8_t* base) {
  if (context == nullptr || base == nullptr || g_seed.on.load(std::memory_order_relaxed)) {
    return;
  }
  const PPCContext& ctx = *static_cast<PPCContext*>(context);
  const uint32_t game = Game(base);
  if (!Plausible(game) || HeroTwoAlive(ctx, base, game)) {
    return;
  }
  // A body made now is a new hero two: none is the seeded one until this join seeds it.
  g_seeded = {};
  if (RefiiCoopGetOwnHero() == 0 || (LoadU32(base, game + 0x11Cu) != kLocalCoop && RefiiCoopIsJoiner(base) == 0)) {
    return;
  }
  const uint32_t saves = LoadU32(base, game + 0x94u);
  const std::string save = Plausible(saves) ? LhText(base, saves + 4u) : std::string();
  if (save.empty()) {
    return;
  }
  const std::vector<uint8_t> bytes = MainSave(save);
  if (bytes.empty()) {
    REXLOG_WARN("Refii co-op seed: save '{}' has no {} to read; hero two is built from its definition", save,
                kMainSave);
    return;
  }
  const std::vector<uint8_t> visit = refii::mpsave::WaitingVisit(2, bytes);
  if (!visit.empty() && ArmFrom(ctx, base, refii::coopseed::Build::kJoin, visit, true, save)) {
    REXLOG_INFO("Refii co-op seed: hero two is built from the visit record beside save '{}' ({} of {} parts held)",
                save, g_seed.seed.Held(), std::size(refii::coopseed::kSeeded));
    return;
  }
  if (!ArmFrom(ctx, base, refii::coopseed::Build::kJoin, bytes, false, save)) {
    REXLOG_WARN("Refii co-op seed: hero two is built from its definition");
    return;
  }
  REXLOG_INFO("Refii co-op seed: hero two is built from save '{}' ({} of {} parts held)", save, g_seed.seed.Held(),
              std::size(refii::coopseed::kSeeded));
}

/// After SetupHenchman: the reader goes; a body built with player two's own inventory is given hero two's
/// section (refii::saves::HeroTwoBuilt).
extern "C" void RefiiCoopHeroSeedClose(void* context, uint8_t* base) {
  if (context == nullptr || !g_seed.on.load(std::memory_order_acquire) ||
      g_seed.build != refii::coopseed::Build::kJoin) {
    return;
  }
  const bool whole = g_seed.seed.inventory && g_seed.entity != 0u;
  const uint32_t entity = g_seed.entity;
  const std::string save = g_seed.save;
  const bool record = g_seed.record;
  const uint32_t read = Disarm(base);
  REXLOG_INFO("Refii co-op seed: {} part(s) of hero two read from {} '{}'", read,
              record ? "the visit record beside save" : "save", save);
  if (whole) {
    g_seeded = {entity, save};
    PPCContext work = *static_cast<PPCContext*>(context);
    refii::saves::HeroTwoBuilt(work, base, entity);
  }
}

namespace refii::coopseed {

bool ArmLoad(const PPCContext& ctx, uint8_t* base, const std::vector<uint8_t>& archive, const std::string& save) {
  if (base == nullptr || archive.empty() || g_seed.on.load(std::memory_order_relaxed)) {
    return false;
  }
  return ArmFrom(ctx, base, Build::kLoad, archive, true, save);
}

uint32_t DisarmLoad(uint8_t* base) {
  if (!g_seed.on.load(std::memory_order_acquire) || g_seed.build != Build::kLoad) {
    return 0u;
  }
  return Disarm(base);
}

bool SeededFrom(uint32_t entity, const std::string& save) {
  return entity != 0u && entity == g_seeded.entity && !save.empty() && save == g_seeded.save;
}

}  // namespace refii::coopseed

// Before `mr r5,r14` (TU1 0x8238E848 / disc 0x82394018): r14 the flag, r19 the entity, r22 the archive, r31 the
// def's {id, hash} entry.
void RefiiCoopHeroSeedArm(PPCRegister& r14, PPCRegister& r19, PPCRegister& r22, PPCRegister& r31) {
  if (!g_seed.on.load(std::memory_order_acquire) || g_seed.component || !Plausible(r19.u32) || !Plausible(r31.u32)) {
    return;
  }
  uint8_t* base = RefiiGuestBase();
  if (base == nullptr || !refii::coopseed::BuildTakes(g_seed.build, LoadU32(base, r19.u32 + 0x14u),
                                                      LoadU32(base, r19.u32 + 0x18u), r14.u32, r22.u32)) {
    return;
  }
  if (!g_seed.seed.Arm(LoadU32(base, r31.u32 + 4u))) {
    return;
  }
  g_seed.component = true;
  g_seed.kept_flag = r14.u32;
  g_seed.kept_archive = r22.u32;
  g_seed.entity = r19.u32;
  ++g_seed.read;
  r14.u64 = 1u;
  r22.u64 = g_seed.reader;
}

// At `cmplwi cr6,r24,0` (TU1 0x8238E91C / disc 0x823940EC): the component's read is done; the builder's own
// flag and archive back.
void RefiiCoopHeroSeedDisarm(PPCRegister& r14, PPCRegister& r22) {
  if (!g_seed.component) {
    return;
  }
  g_seed.component = false;
  r14.u64 = g_seed.kept_flag;
  r22.u64 = g_seed.kept_archive;
}
