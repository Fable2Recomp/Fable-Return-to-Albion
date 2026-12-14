// Couch co-op: hero two's components read from player two's own save while the game builds the body.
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
// So for hero two at a couch join with player two in their own hero, the two midasms below give the builder a
// reader standing in that save's hero `EntityComponents`, and flag 1, for the seeded components only
// (core/coop_hero_seed_rule.h); every other component is built as before.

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

extern "C" int RefiiCoopGetOwnHero(void);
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

constexpr const char* kNameList[] = {"Header", "EntityManager", "Entities", "Entity", "UniqueID",
                                     "UIDGameID", "UIDEditorID", "EntityComponents", "EC", "Hash"};
enum Name { kHeader, kEntityManager, kEntities, kEntity, kUniqueId, kGameId, kEditorId, kComponents, kEc, kHash };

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

  /// The save's bytes in a guest memory file, the stream over it, and the reader standing in the hero's
  /// `EntityComponents`.
  bool Open(uint8_t* base, const std::vector<uint8_t>& bytes) {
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
    const uint32_t basic = LoadU32(base, block + kBasic);
    Call(base, 0x82B4D990u, block + kPacked, basic, kStreamBuffer, 0u);
    const uint32_t packed = LoadU32(base, block + kPacked);
    if (!Plausible(basic) || !Plausible(packed)) {
      Virtual(base, packed, kRelease);
      Virtual(base, basic, kRelease);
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

/// The seed while the guest builds hero two: armed between Open and Close, on the thread that runs SetupHenchman.
struct Armed {
  std::atomic<bool> on{false};
  uint32_t reader = 0u;
  refii::coopseed::Seed seed;
  bool component = false;
  uint32_t read = 0u;
  std::string save;
};

Armed g_seed;
std::unique_ptr<Chain> g_chain;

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

/// Before SetupHenchman: on a couch join that will CREATE hero two in player two's own hero, the reader the
/// builder takes for the seeded components.
extern "C" void RefiiCoopHeroSeedOpen(void* context, uint8_t* base) {
  if (context == nullptr || base == nullptr || g_seed.on.load(std::memory_order_relaxed) ||
      RefiiCoopGetOwnHero() == 0) {
    return;
  }
  const PPCContext& ctx = *static_cast<PPCContext*>(context);
  const uint32_t game = Game(base);
  if (!Plausible(game) || LoadU32(base, game + 0x11Cu) != kLocalCoop) {
    return;
  }
  const uint32_t saves = LoadU32(base, game + 0x94u);
  const std::string save = Plausible(saves) ? LhText(base, saves + 4u) : std::string();
  if (save.empty()) {
    return;
  }

  if (HeroTwoAlive(ctx, base, game)) {
    return;
  }
  const std::vector<uint8_t> bytes = MainSave(save);
  if (bytes.empty()) {
    REXLOG_WARN("Refii co-op seed: save '{}' has no {} to read; hero two is built from its definition", save,
                kMainSave);
    return;
  }

  std::vector<uint32_t> order;
  {
    Chain scan(ctx);
    if (scan.Open(base, bytes)) {
      order = scan.Hashes(base);
    }
    scan.Close(base);
  }
  refii::coopseed::Seed seed{order};
  if (seed.Held() == 0u) {
    REXLOG_WARN("Refii co-op seed: save '{}' holds no hero {{1,0}} parts to seed ({} element(s)); hero two is built "
                "from its definition",
                save, order.size());
    return;
  }
  auto chain = std::make_unique<Chain>(ctx);
  if (!chain->Open(base, bytes)) {
    chain->Close(base);
    REXLOG_WARN("Refii co-op seed: save '{}' did not open a second time; hero two is built from its definition",
                save);
    return;
  }
  g_seed.reader = chain->Reader();
  g_seed.seed = std::move(seed);
  g_seed.component = false;
  g_seed.read = 0u;
  g_seed.save = save;
  g_chain = std::move(chain);
  g_seed.on.store(true, std::memory_order_release);
  REXLOG_INFO("Refii co-op seed: hero two is built from save '{}' ({} of {} parts held, {} element(s))", save,
              g_seed.seed.Held(), std::size(refii::coopseed::kSeeded), order.size());
}

/// After SetupHenchman: the reader goes.
extern "C" void RefiiCoopHeroSeedClose(void* context, uint8_t* base) {
  (void)context;
  if (!g_seed.on.exchange(false, std::memory_order_acq_rel)) {
    return;
  }
  REXLOG_INFO("Refii co-op seed: {} part(s) of hero two read from save '{}'", g_seed.read, g_seed.save);
  g_seed.reader = 0u;
  g_seed.component = false;
  g_seed.seed = {};
  if (g_chain != nullptr && base != nullptr) {
    g_chain->Close(base);
  }
  g_chain.reset();
}

// Before `mr r5,r14` (TU1 0x8238E848 / disc 0x82394018): r14 the flag, r19 the entity, r22 the archive, r31 the
// def's {id, hash} entry.
void RefiiCoopHeroSeedArm(PPCRegister& r14, PPCRegister& r19, PPCRegister& r22, PPCRegister& r31) {
  if (!g_seed.on.load(std::memory_order_acquire) || r14.u32 != 0u || r22.u32 != 0u || !Plausible(r19.u32) ||
      !Plausible(r31.u32)) {
    return;
  }
  uint8_t* base = RefiiGuestBase();
  if (base == nullptr || !refii::coopseed::HeroTwo(LoadU32(base, r19.u32 + 0x14u), LoadU32(base, r19.u32 + 0x18u))) {
    return;
  }
  if (!g_seed.seed.Arm(LoadU32(base, r31.u32 + 4u))) {
    return;
  }
  g_seed.component = true;
  ++g_seed.read;
  r14.u64 = 1u;
  r22.u64 = g_seed.reader;
}

// At `cmplwi cr6,r24,0` (TU1 0x8238E91C / disc 0x823940EC): the component's read is done.
void RefiiCoopHeroSeedDisarm(PPCRegister& r14, PPCRegister& r22) {
  if (!g_seed.component) {
    return;
  }
  g_seed.component = false;
  r14.u64 = 0u;
  r22.u64 = 0u;
}
