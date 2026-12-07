// refii - FABLE 3'S ADOPTION POINTS: which save each user's hero comes from, stated to the
// achievement seam (achievement/achievement_runtime.h) before the guest reads that hero's
// achievements back; the drop-in join never adopting the save player one plays; and the joining
// player CHOOSING the save their hero comes from. Addresses are TU3 / disc.
//
// The read-back is per hero and runs once, when the hero's Player is set up:
// `lhSceneNode_SetupCamera` -> sub_8242D790 / sub_8240FF98 (0x8242D898) -> sub_823E3000 / sub_823C1A10,
// `lwz r4,0x28(r9)` (Player+0x28, the user) 0x823E3128, then `bl XUserCreateAchievementEnumerator`
// 0x823E3164 / 0x823C1B74 — so a binding is stated before the setup that follows it:
//
//   - Player one's load: the load mode's builder (rex_Game_BuildStart, mod_events_hooks.cpp).
//   - The drop-in join, sub_82459A80 / sub_8243A190 (r3 the joining pad's user: `mr r21,r3`
//     0x82459AA0 / `mr r20,r3` 0x8243A1B0): its hero is a new one until a save is adopted below. With no valid save the hero
//     is the generic one and a new save is made for it (sub_822F85A8 / sub_822F4D00, 0x8245AA84 /
//     0x8243B214), which the binding's hero then fills (the host attaches its character at that save's
//     first write).
//   - The adoption, sub_822FCB20 / sub_822F91D0 (r3 the profile manager, r4 the save's CCharString*,
//     r5 the user — the join `mr r5,r21` 0x8245A0C8 / `mr r5,r20` 0x8243A9A4).
//
// ONE SAVE SET: player two signs in to the shared profile (rexglue shadow xam_user.cpp), so the join
// lists the same saves player one's do (sub_822F5388 / sub_822F1B40 -> `j_XamContentCreateEnumerator(r3 =
// user, ..)` 0x822F540C; the content layer has one root for every user): `addi r5,r1,0x620+var_580` +
// `bl sub_822F5388` 0x82459DA0..0x82459DA8 / `addi r5,r1,0x210+var_1B0` + `bl sub_822F1B40`
// 0x8243A484..0x8243A48C fill a vector of save names (begin +4, end +8: `lwz r28,var_578` /
// `lwz r29,var_57C` 0x82459DAC..0x82459DB0, disc `lwz r11,var_1A8` / `lwz r31,var_1AC`
// 0x8243A490..0x8243A494). The join then walks it FROM THE BACK (`addi r31,r28,-4` 0x82459DC0, `addi
// r31,r31,-4` .. `cmplw r11,r29` / `bne` 0x82459EB4..0x82459EC0; disc `addi r25,r11,-4` 0x8243A4A0,
// 0x8243A570..0x8243A57C) and adopts the first save the qualify step passes: sub_822FBA38 / sub_822F80D0
// (r3 the manager, r4 the result, r5 the save's CCharString*, r6 the user; the call 0x82459E74 /
// 0x8243A558), whose "valid" is the result's +0x30 the join tests next (`lbz r10,0x620+var_590(r1)`
// 0x82459E78 / `lbz r10,0x210+var_160(r1)` 0x8243A55C). Before each call the walk resets the result:
// its three lists cleared by sub_82335018 / sub_82357A20 (`addi r3,r1,0x620+var_5B8` / `var_5AC` /
// `var_5A0` + `bl` 0x82459E30..0x82459E50, disc `var_188` / `var_17C` / `var_170` 0x8243A514..0x8243A534:
// result +8, +0x14, +0x20) and `stb +4`, `stw +0x2C`, `stb +0x30`, `stw +0x34`, `stb +0x38` zeroed
// (0x82459E3C, 0x82459E54..0x82459E68 / 0x8243A520, 0x8243A538..0x8243A54C) — every field the qualify
// writes (the SaveInfo reader sub_822F2FE8 / sub_822DDDF8: +4, the three package lists +8 / +0x14 /
// +0x20, BuildVersion +0x2C; the qualify itself +0x30 / +0x34 / +0x38, 0x822FBBDC..0x822FBC88).
//
// Inside the join, for the joining user (never the active user, player one's), the save player one
// plays is not valid: the manager's +0 (the name player one's save is written to: `sub_82228298((int
// *)a1, v26)` after the write, sub_822F8940 0x822F8BCC) or InitialSaveGameName (the save player one's
// game was loaded from).
//
// THE JOINING PLAYER CHOOSES. At the walk's first qualify call the hook qualifies every other save of
// the list itself — the guest's own qualify on the walk's own result object, reset between saves as the
// walk resets it — and asks the joining player (achievement/hero_save_choice.h: the guest thread waits
// for the answer, as it waits on the system UI the 360 showed over this join) to choose among the saves
// that passed, in the walk's order (the first is the one the walk would have taken), or a new hero.
// The walk then goes on as the guest's: the chosen save is qualified by the guest when the walk reaches
// it, and adopted by the guest's own adoption sub_822FCB20 with that save; every other save answers not
// valid. A new hero answers every save not valid: the guest's own no-save path, the generic hero and a
// new save of its own when the profile has room (`bl sub_822F5BD0` / `cmpwi r3,5` / `bge`
// 0x822F85F8..0x822F8600). With no other valid save, or no host to ask, nothing is asked and the walk
// is the guest's.
//
// A RE-MADE HERO KEEPS ITS SAVE. A drop-in is the START wrapper's first join, sub_824598D0 / sub_8243A0C8
// (`li r5,0` / `bl sub_82459A80` 0x824598E4..0x824598F0, disc 0x8243A0D8..0x8243A0E4; the wrapper's
// callers CGUIInput_vf6 0x8260142C / 0x825D6444 and the session's own TU3 0x823652F0 / 0x8239E6A0, disc
// 0x82447B80): there the player chooses. Every other join of that player re-makes the hero the drop-in
// made: the wrapper's second join (`li r5,1` / `bl sub_82459A80` 0x82459A34..0x82459A40, disc
// 0x8243A134..0x8243A140), the deferred one the busy world resumes (sub_8242AAD8 0x8242AB80 / 0x8242AC24,
// disc sub_8240D6D0 0x8240D770 / 0x8240D80C), TU3 0x8239F70C and disc 0x82448ADC. Those ask nothing while
// the guest still holds the choice: the manager's player-two user +0x148 is this user and its save +4 the
// chosen one (the adoption `sub_82228298(a1 + 1, a2)` / `a1[82] = a3` 0x822FCC1C..0x822FCC20; the new
// save `sub_82228298(a1 + 1, ..)` / `a1[82] = a2` 0x822F8868..0x822F886C) — or, for a new hero, a save
// the guest made after the answer (+4 changed since), else the new hero again; a drop-in that had nothing
// to choose is a new hero, one no host answered keeps the guest's own walk. The caller is told by the
// join's return address, as options_hooks.cpp tells the gamma reader's.
//
// PLAYER TWO'S SAVED MOD VALUES (src/runtime player_state.cpp, the store beside each save). They follow the
// hero the guest makes: a drop-in's hero is a new one until a save is adopted, so player two's store starts
// empty there; the adoption names player two's save — it sets the manager's +4 to the save and +0x148 to
// the user (`mr r31,r3` / `mr r28,r4` / `mr r27,r5`, then, when the profile's +0x1C and +0x1D are set,
// `addi r3,r31,4` / `bl sub_82228298` / `stw r27,0x148(r31)` 0x822FCC18..0x822FCC20; disc 0x822F91E4..
// 0x822F9204, 0x822F92C4..0x822F92CC) — and the store is read from that save unless it already holds that
// save's values (a re-made hero keeps what it gained since). Only where this machine plays player two.
// On an online client the same adoption makes this machine's hero, the joiner's, from InitialClientSave
// (r4, with the active user in r5) and leaves +4 / +0x148 alone; the joiner's store is read from that save
// there (joiner_store.h).
//
// EACH SAVE'S SUMMARY, AS THE GUEST'S OWN SAVE ROOM BUILDS IT. A save holds no summary its hero is not
// loaded for: SaveInfo is GameVersion + BuildVersion only (sub_822F2FE8 / sub_822EF8F0 -> sub_822DDDF8 /
// sub_82396F40). The save room's statue (`HeroStatue.SculptFromSaveGame`, TU3 sub_82A9A1B8 / disc
// Lua_HeroStatue_SculptFromSaveGame 0x82A59370) makes a hero from the save — sub_822FCCA0 / sub_822F92E0
// (r3 the manager `*(*(G+8)+0x94)` / `+0x98`, the one the join qualifies with, `lwz r16,0x94(r10)`
// 0x82459ACC / `lwz r17,0x98(r10)` 0x8243A1D0; r4 the save's CCharString*, r5 the user): HeroSave.bin's
// "HeroSave"/"HeroSaveData" deserialized into a new entity — and, while that entity lives (`+0x94 & 0x40`
// 0x82A9A1F4..0x82A9A204), builds the statue's record from it with sub_82A9A3D8 / sub_82A59500 (r3 the
// statue, r4 the save, r5 the entity), then destroys it (`bl NECMessages__CMessageOnDestroyed_ctor` =
// rex_lhEntity_Destroy 0x82A9A238 / 0x82A593E8); the sculpt between (Lua_HeroStatue_SculptFromEntity) is
// the statue's mesh. The record (72 bytes, `li r3,0x48` 0x82A9A744 / 0x82A5986C) is held at statue +0xAC /
// +0xC0 with its count block at +0xB0 / +0xC4 (`addi r31,r20,0xAC` / `bl sub_825FFF80` / `stw r22,0xAC(r20)`
// 0x82A9A788..0x82A9A794, disc `0xC0` / `bl sub_82D64B30` 0x82A598B0..0x82A598BC; the release drops the
// count and frees the record at zero); its words, record-based (`stw rN,0x28..0x40(r31)` 0x82A9A760..
// 0x82A9A77C / 0x82A59888..0x82A598A4): +0x28 the location's text key (the hero's component 15 +0x68, else
// TEXT_GUI_DEFAULT_LOCATION), +0x2C the relationships (STAT_SPOUSE_MARRIAGES + component 83's +0x28 and
// +0x10), +0x30 STAT_TIME_PLAYED in seconds, +0x34 / +0x38 / +0x3C the year / month / day (component 15
// +0x64 / +0x60 / +0x5C), +0x40 the save's index (sub_822F8468 / sub_822F4BC0 of the name). The save room's
// info box writes exactly those (sub_829677D0 / sub_82957E70: TEXT_GUI_DATE_FORMAT %year% +0x34, %month%
// +0x38, %day% +0x3C; TEXT_GUI_SAVE_GAME_TITLE %1% = +0x40 + 1; TEXT_GUI_ORB_TIME_PLAYED %1% = +0x30 x
// 1/3600 at one decimal, `li r5,1` 0x82967B58 / 0x829581F8; the location's text; outside a Live game
// TEXT_GUI_SCREEN_MAP_OVERLAY_RELATIONSHIPS with +0x2C). Before the joining player is asked, each save
// that passed is summarised so — the guest's three calls on a statue of our own on the guest stack, the
// sculpt left out — and its record's words go with its name; the record is released and the entity
// destroyed as the save room does.
//
// PLAYER ONE'S CONTINUE. After START the front end continues a save by itself, with no chooser: TU3
// sub_82318D30 / disc sub_82312520 (mod_events_hooks.cpp rex_FrontEnd_PickSave) lists the ACTIVE user's saves
// (`mr r3,r31` / `bl sub_822F5388` 0x82318EA8..0x82318EAC, disc `bl sub_822F1B40` 0x823126C8..0x823126CC),
// walks them from the back and stores the first valid one as InitialSaveGameName (sub_82228298 / sub_822295F0).
// TU3 alone has a second such walk, sub_822FF2D0 from CGUIGameComponent_p_ctor_1 (`bl` 0x82712F8C; the same
// list `bl sub_822F5388` 0x822FF46C, the qualify, the same store) — the disc's enumeration has no such caller.
// Fable 3 marks no save as a partner's: a hero-only save (HeroSave + SaveUID, neither EntityUID nor MainSave)
// is VALID (`stb r28,0x38(r29)` / `stb r28,0x30(r29)` / `stw r11,0x34(r29)` = 1 / 1 / 2, 0x822FBBDC..0x822FBBE4,
// disc 0x822F8374..0x822F8380), so the walk takes it, and the load starts a NEW game with it
// (CGameModeLoadSaveGame_p_ctor: `bl Lua_Global_IsSaveGameHeroSaveOnly` / `beq` 0x8234CDB4..0x8234CDC0 ->
// "Fable3", disc 0x82345A2C..0x82345A44). What keeps the partner's saves out of player one's continue on
// the 360 is the profile: the walk lists the active user's content only, and the partner's saves were the
// partner profile's. One shared save set lists them too, so while a continue walk enumerates, the content
// layer leaves out every save Refii's sidecar marks as the couch partner's (mod_events_hooks.cpp
// RaiseSaveWritten -> refii_save.json `partner_save`). A save the walk skips as not valid is not silent —
// the walk raises the incompatible-save box on it (`bl sub_822FBA38` 0x82318F64 then `bl sub_8231A738`
// 0x82318F9C; disc `bl sub_822F80D0` 0x82312758 then `bl sub_823139D8` 0x823127CC) — so the save is left out
// of the list, never answered not valid. The omission ends with the walk's list.

#include <atomic>
#include <cstdint>
#include <mutex>
#include <string>
#include <vector>

#include <rex/logging.h>
#include <rex/ppc.h>

#include "core/payload_bridge.h"
#include "mod_seam.h"
#include "../../vfs/include/fable3_guest_build.h"

REX_EXTERN(__imp__rex_CoopJoin_SetupHero);
REX_EXTERN(__imp__rex_lhSaveManager_QualifyHeroSave);
REX_EXTERN(__imp__rex_lhSaveManager_AdoptHeroSave);
REX_EXTERN(rex_Network_IsClient);

extern "C" uint64_t RefiiAchievementBindUser(uint32_t user_index, const char* save);
// The user a sign-in ask on this thread is for (rexglue shadow xam_user.cpp): the join's own sign-in round
// sub_8236B410 / disc `sub_82364B70` (`mr r4,r21` + `bl` 0x82459B30, disc `mr r4,r20` + `bl` 0x8243A234), asks for
// the joining pad's user.
extern "C" void RefiiXamSigninAskFor(int32_t user);
extern "C" int32_t RefiiHeroSaveChoiceAsk(uint32_t user, const char* names, const char* summaries, uint32_t count,
                                          uint32_t listed, uint32_t present_ms);
// The shadow content layer (rexglue-net/shadow content_manager.cpp): the couch partner's saves left out of the
// listings this thread makes while on.
extern "C" void RefiiContentListingOmitPartnerSaves(int32_t on);

namespace {

using namespace refii::fable3::seam;

/// InitialSaveGameName (TU3 0x83597958 / disc 0x83556E58): the save player one's game was loaded from.
const refii::guest::Addr kInitialSave{0x83597958u};
/// The active user (TU3 0x832DF7BC / disc 0x8329ED38): player one's.
const refii::guest::Addr kActiveUser{0x832DF7BCu};
/// InitialClientSave (TU3 0x8359795C / disc 0x83556E5C): the save an online client's hero comes from.
const refii::guest::Addr kInitialClientSave{0x8359795Cu};
/// The walk's list clear, sub_82335018 / sub_82357A20 (r3 the list).
const refii::guest::Addr kListClear{0x82335018u};
/// The qualify result's "valid" byte.
constexpr uint32_t kResultValid = 0x30u;
/// The save room's hero from a save, sub_822FCCA0 / sub_822F92E0 (r3 the manager, r4 the save, r5 the user).
const refii::guest::Addr kHeroFromSave{0x822FCCA0u};
/// The statue's record builder, sub_82A9A3D8 / sub_82A59500 (r3 the statue, r4 the save, r5 the entity).
const refii::guest::Addr kStatueRecord{0x82A9A3D8u};
/// The release of a counted pointer {object, count block}, sub_825FFF80 / sub_82D64B30 (r3 the pair).
const refii::guest::Addr kReleaseCounted{0x825FFF80u};
/// An entity's destroy, rex_lhEntity_Destroy (0x82415A18 / 0x823F36B0).
const refii::guest::Addr kEntityDestroy{0x82415A18u};
/// How long a question waits for a host to take it before the walk goes its own way.
constexpr uint32_t kPresentMs = 5000u;
/// The answers RefiiHeroSaveChoiceAsk gives besides an index.
constexpr int32_t kNewHero = -1;
constexpr int32_t kCancel = -3;

/// The return address of the START wrapper's first join (head note): a drop-in, where the player chooses.
const refii::guest::Addr kDropInReturn{0x824598F4u};

/// The return address of the continue's enumeration (PLAYER ONE'S CONTINUE): `bl sub_822F5388` 0x82318EAC /
/// `bl sub_822F1B40` 0x823126CC.
const refii::guest::Addr kContinueListReturn{0x82318EB0u};
/// TU3's second continue walk, sub_822FF2D0: `bl sub_822F5388` 0x822FF46C. No disc counterpart.
constexpr uint32_t kTu3GuiContinueListReturn = 0x822FF470u;

/// Inside one of player one's continue walks' enumeration on this thread.
thread_local bool t_continue_listing = false;

/// The drop-in join running on this thread.
struct Join {
  int32_t user = -1;
  /// The save-name vector the join's enumeration filled (begin +4, end +8), 0 until it has.
  uint32_t names = 0;
  enum class Mode { kUndecided, kGuest, kChosen, kNewHero, kCancelled } mode = Mode::kUndecided;
  std::string chosen;
};

thread_local Join t_join;

/// A user's choice at their drop-in, held for the joins that re-make their hero (head note): a save, a new
/// hero, or the guest's own pick (nothing to choose, or no host to ask).
struct Held {
  enum class Kind { kNone, kSave, kNewHero, kGuest } kind = Kind::kNone;
  /// The chosen save, or for a new hero the manager's +4 when it was chosen.
  std::string save;
};

std::mutex g_held_mutex;
Held g_held[4];

/// The raw text of the CCharString at `string` (a pointer to its {chars, ...} rep), or empty.
std::string SaveName(const uint8_t* base, uint32_t string) {
  const uint32_t rep = Word(base, string);
  const uint32_t chars = Plausible(rep) ? Word(base, rep) : 0u;
  if (!Plausible(chars)) {
    return {};
  }
  size_t n = 0;
  while (n < 64u && base[chars + n] != 0) {
    ++n;
  }
  return std::string(reinterpret_cast<const char*>(base + chars), n);
}

/// Network.IsClient (TU3 0x82209428 / disc 0x82209E50): the session in a game (+0x1C) as a client (+0x1E),
/// the test the adoption makes itself (0x822FCBA0..0x822FCBB8 / disc 0x822F924C..0x822F9264).
bool IsClient(const PPCContext& ctx, uint8_t* base) {
  PPCContext work = Frame(ctx);
  rex_Network_IsClient(work, base);
  return (work.r3.u32 & 0xFFu) != 0u;
}

/// The save player one plays: the manager's +0, or InitialSaveGameName.
bool PlayerOnes(const uint8_t* base, uint32_t manager, const std::string& save) {
  return !save.empty() && (save == SaveName(base, manager) || save == SaveName(base, kInitialSave));
}

/// The qualify answered "not valid" without running it.
void NotValid(PPCContext& ctx, uint8_t* base, uint32_t result) {
  base[result + kResultValid] = 0u;
  ctx.r3.u64 = 0u;
}

/// The result reset as the walk resets it before each qualify (head note).
void Reset(PPCContext& ctx, uint8_t* base, uint32_t result) {
  for (const uint32_t list : {0x8u, 0x14u, 0x20u}) {
    PPCContext work = Frame(ctx);
    work.r3.u64 = result + list;
    CallAt(work, base, kListClear);
  }
  base[result + 0x4u] = 0u;
  StoreU32(base, result + 0x2Cu, 0u);
  base[result + kResultValid] = 0u;
  StoreU32(base, result + 0x34u, 0u);
  base[result + 0x38u] = 0u;
}

/// A save's summary: the words of the statue record the save room builds for it (head note), "" when the
/// guest made no hero or no record from it. Fields split by ',': location key, relationships, seconds
/// played, year, month, day, save index.
std::string Summarise(PPCContext& ctx, uint8_t* base, uint32_t manager, uint32_t save, uint32_t user,
                      const std::string& name) {
  PPCContext work = Frame(ctx, 0x400u);
  work.r3.u64 = manager;
  work.r4.u64 = save;
  work.r5.u64 = user;
  if (!CallAt(work, base, kHeroFromSave)) {
    return {};
  }
  const uint32_t entity = work.r3.u32;
  if (!Live(base, entity)) {
    REXLOG_INFO("Refii co-op: the guest made no hero from '{}' to summarise", name);
    return {};
  }

  // The statue: a zeroed block of our own above the callees' frames; only its record pair is read.
  const uint32_t statue = work.r1.u32 + 0x100u;
  const uint32_t held = refii::guest::Pick(0xACu, 0xC0u);
  for (uint32_t at = 0; at < held + 8u; at += 4u) {
    StoreU32(base, statue + at, 0u);
  }
  work = Frame(ctx, 0x400u);
  work.r3.u64 = statue;
  work.r4.u64 = save;
  work.r5.u64 = entity;
  CallAt(work, base, kStatueRecord);

  std::string summary;
  const uint32_t record = Word(base, statue + held);
  if (Plausible(record)) {
    for (uint32_t at = 0x28u; at <= 0x40u; at += 4u) {
      if (!summary.empty()) {
        summary += ',';
      }
      summary += std::to_string(LoadU32(base, record + at));
    }
  }
  work = Frame(ctx, 0x400u);
  work.r3.u64 = statue + held;
  CallAt(work, base, kReleaseCounted);
  work = Frame(ctx, 0x400u);
  work.r3.u64 = entity;
  CallAt(work, base, kEntityDestroy);
  REXLOG_INFO("Refii co-op: '{}' summarised as the save room does: {}", name,
              summary.empty() ? std::string("no record") : summary);
  return summary;
}

/// The held choice of `user` while the guest still holds it, as the mode its re-made hero takes; kUndecided when none.
Join::Mode HeldMode(const uint8_t* base, uint32_t manager, uint32_t user, std::string& save) {
  Held held;
  {
    std::lock_guard<std::mutex> lock(g_held_mutex);
    held = g_held[user];
  }
  if (held.kind == Held::Kind::kNone) {
    return Join::Mode::kUndecided;
  }
  if (held.kind == Held::Kind::kGuest) {
    return Join::Mode::kGuest;
  }
  const bool bound = Word(base, manager + 0x148u) == user;
  const std::string kept = SaveName(base, manager + 4u);
  if (held.kind == Held::Kind::kSave) {
    if (!bound || kept != held.save) {
      return Join::Mode::kUndecided;
    }
    save = kept;
    return Join::Mode::kChosen;
  }
  // A new hero: the save the guest made for it since (+4 changed, +0x148 this user), else no save holds it.
  if (bound && !kept.empty() && kept != held.save) {
    save = kept;
    return Join::Mode::kChosen;
  }
  return Join::Mode::kNewHero;
}

/// How the join's walk answers, decided at its first qualify call (head note).
void Decide(PPCContext& ctx, uint8_t* base, uint32_t manager, uint32_t result, uint32_t user) {
  Join& join = t_join;
  join.mode = Join::Mode::kGuest;
  if (user >= 4u) {
    return;
  }
  std::string kept;
  const Join::Mode held = HeldMode(base, manager, user, kept);
  if (held == Join::Mode::kGuest) {
    REXLOG_INFO("Refii co-op: user {}'s re-made hero is the guest's own pick, as at the drop-in", user);
    return;
  }
  if (held == Join::Mode::kChosen && !PlayerOnes(base, manager, kept)) {
    join.mode = Join::Mode::kChosen;
    join.chosen = kept;
    REXLOG_INFO("Refii co-op: user {}'s re-made hero keeps '{}', the save chosen for it", user, kept);
    return;
  }
  if (held == Join::Mode::kNewHero) {
    join.mode = Join::Mode::kNewHero;
    REXLOG_INFO("Refii co-op: user {}'s re-made hero stays the new hero no save holds", user);
    return;
  }

  const uint32_t begin = Word(base, join.names + 4u);
  const uint32_t end = Word(base, join.names + 8u);
  if (!Plausible(join.names) || !Plausible(begin) || end < begin || end - begin > 4u * 256u) {
    return;
  }

  std::vector<std::string> valid;
  std::vector<uint32_t> slots;
  std::string names;
  for (uint32_t slot = end; slot > begin;) {
    slot -= 4u;
    const std::string save = SaveName(base, slot);
    if (save.empty() || PlayerOnes(base, manager, save)) {
      continue;
    }
    Reset(ctx, base, result);
    PPCContext probe = ctx;
    probe.r5.u64 = slot;
    __imp__rex_lhSaveManager_QualifyHeroSave(probe, base);
    const bool passed = base[result + kResultValid] != 0u;
    REXLOG_INFO("Refii co-op: '{}' {} the guest's qualify for user {}'s hero", save, passed ? "passes" : "fails",
                user);
    if (passed) {
      valid.push_back(save);
      slots.push_back(slot);
      names += save;
      names += '\x1F';
    }
  }
  Reset(ctx, base, result);
  std::string summaries;
  for (size_t i = 0; i < valid.size(); ++i) {
    summaries += Summarise(ctx, base, manager, slots[i], user, valid[i]);
    summaries += '\x1F';
  }
  if (valid.empty()) {
    // The guest's walk makes the generic hero and, with room, a save for it: a new hero.
    REXLOG_INFO("Refii co-op: no save but player one's passes for user {}: nothing to choose", user);
    std::lock_guard<std::mutex> lock(g_held_mutex);
    g_held[user] = Held{Held::Kind::kNewHero, SaveName(base, manager + 4u)};
    return;
  }

  const uint32_t listed = (end - begin) / 4u;
  REXLOG_INFO("Refii co-op: user {} chooses their hero from {} save(s) or a new hero (the profile holds {})", user,
              valid.size(), listed);
  const int32_t choice = RefiiHeroSaveChoiceAsk(user, names.c_str(), summaries.c_str(),
                                                static_cast<uint32_t>(valid.size()), listed, kPresentMs);
  Held answer{Held::Kind::kGuest, {}};
  if (choice >= 0 && static_cast<size_t>(choice) < valid.size()) {
    join.mode = Join::Mode::kChosen;
    join.chosen = valid[static_cast<size_t>(choice)];
    answer = Held{Held::Kind::kSave, join.chosen};
    REXLOG_INFO("Refii co-op: user {} chose '{}'", user, join.chosen);
  } else if (choice == kNewHero) {
    join.mode = Join::Mode::kNewHero;
    answer = Held{Held::Kind::kNewHero, SaveName(base, manager + 4u)};
    REXLOG_INFO("Refii co-op: user {} chose a new hero", user);
  } else if (choice == kCancel) {
    // Every save answers not valid, and past the walk the join takes its own cancel (RefiiF3JoinCancelled).
    join.mode = Join::Mode::kCancelled;
    answer = Held{};
    REXLOG_INFO("Refii co-op: user {} cancelled the join: no hero is made, no save adopted", user);
  } else {
    REXLOG_INFO("Refii co-op: no host answered user {}'s choice: the join takes the guest's own pick", user);
  }
  std::lock_guard<std::mutex> lock(g_held_mutex);
  g_held[user] = answer;
}

}  // namespace

namespace refii::fable3::binding {

/// Before the guest's enumeration (rex_SaveGame_EnumerateNames, `lr` its caller's return address): a continue
/// walk's list holds no save of the couch partner's (PLAYER ONE'S CONTINUE).
void SavesListing(uint32_t lr) {
  const bool tu3 = refii::guest::Current() == refii::guest::Build::kTu3;
  if (lr != kContinueListReturn && !(tu3 && lr == kTu3GuiContinueListReturn)) {
    return;
  }
  static std::atomic<int> said{0};
  if (said.fetch_add(1, std::memory_order_relaxed) < 4) {
    REXLOG_INFO("Refii saves: player one's continue lists no save of the couch partner's");
  }
  t_continue_listing = true;
  RefiiContentListingOmitPartnerSaves(1);
}

/// The save names the guest's enumeration filled (rex_SaveGame_EnumerateNames, mod_lua_hooks.cpp: r3 the
/// user, r5 the vector): kept when it is the joining user's list inside a join on this thread. A continue
/// walk's omission ends with its list: the save count and limit test after it count every save.
void SavesListed(uint32_t user, uint32_t names) {
  if (t_join.user >= 0 && user == static_cast<uint32_t>(t_join.user)) {
    t_join.names = names;
  }
  if (t_continue_listing) {
    t_continue_listing = false;
    RefiiContentListingOmitPartnerSaves(0);
  }
}

}  // namespace refii::fable3::binding

// The join's hero setup: the joining user's hero is a new one until sub_822FCB20 adopts a save; the
// qualify step below knows it is inside this join.
REX_EXTERN(rex_CoopJoin_SetupHero) {
  const uint32_t user = ctx.r3.u32;
  if (user < 4u) {
    RefiiAchievementBindUser(user, "");
    if (static_cast<uint32_t>(ctx.lr) == kDropInReturn) {
      // A drop-in: the player chooses again; no earlier choice is held for it.
      {
        std::lock_guard<std::mutex> lock(g_held_mutex);
        g_held[user] = Held{};
      }
      // Its hero is a new one until a save is adopted (head note, PLAYER TWO'S SAVED MOD VALUES).
      if (user != Word(base, kActiveUser) && (refii_bridge_player_owned() & 2u) != 0u) {
        refii_bridge_player_clear(2, 1);
      }
    }
  }
  const Join outer = t_join;
  t_join = Join{};
  t_join.user = user < 4u ? static_cast<int32_t>(user) : -1;
  RefiiXamSigninAskFor(t_join.user);
  __imp__rex_CoopJoin_SetupHero(ctx, base);
  RefiiXamSigninAskFor(-1);
  t_join = outer;
}

// The qualify step: inside a join, for the joining user (never player one's), the save player one plays
// is not valid for its hero, and the save the joining player chose is the only other one that may be.
REX_EXTERN(rex_lhSaveManager_QualifyHeroSave) {
  const uint32_t manager = ctx.r3.u32;
  const uint32_t result = ctx.r4.u32;
  const uint32_t user = ctx.r6.u32;
  if (t_join.user < 0 || user != static_cast<uint32_t>(t_join.user) || user == Word(base, kActiveUser) ||
      !Plausible(result)) {
    __imp__rex_lhSaveManager_QualifyHeroSave(ctx, base);
    return;
  }

  if (t_join.mode == Join::Mode::kUndecided) {
    Decide(ctx, base, manager, result, user);
  }

  const std::string save = SaveName(base, ctx.r5.u32);
  if (PlayerOnes(base, manager, save)) {
    NotValid(ctx, base, result);
    REXLOG_INFO("Refii co-op: '{}' is the save player one plays — not player two's hero (user {})", save, user);
    return;
  }
  switch (t_join.mode) {
    case Join::Mode::kChosen:
      if (save != t_join.chosen) {
        NotValid(ctx, base, result);
        return;
      }
      break;
    case Join::Mode::kNewHero:
    case Join::Mode::kCancelled:
      NotValid(ctx, base, result);
      return;
    default:
      break;
  }
  __imp__rex_lhSaveManager_QualifyHeroSave(ctx, base);
}

// The adoption: user r5's hero comes from the save r4 names; player two's store from the same save (head note):
// the drop-in's partner where the manager's +4 / +0x148 now name it, and on an online client this machine's
// hero, InitialClientSave adopted for the active user (joiner_store.h).
REX_EXTERN(rex_lhSaveManager_AdoptHeroSave) {
  const uint32_t manager = ctx.r3.u32;
  const uint32_t user = ctx.r5.u32;
  const std::string save = SaveName(base, ctx.r4.u32);
  const bool joiner = ctx.r4.u32 == static_cast<uint32_t>(kInitialClientSave) && user == Word(base, kActiveUser) &&
                      IsClient(ctx, base);
  if (user < 4u && !save.empty()) {
    RefiiAchievementBindUser(user, save.c_str());
  }
  __imp__rex_lhSaveManager_AdoptHeroSave(ctx, base);
  if (save.empty() || refii_bridge_player_loaded_from(2, save.c_str()) != 0) {
    return;
  }
  if (joiner) {
    REXLOG_INFO("Refii saves: this machine's hero (online, player two) comes from '{}'; its mod values are read from it",
                save);
    refii_bridge_player_load_saved(2, save.c_str());
  } else if ((refii_bridge_player_owned() & 2u) != 0u && Plausible(manager) && Word(base, manager + 0x148u) == user &&
             SaveName(base, manager + 4u) == save) {
    refii_bridge_player_load_saved(2, save.c_str());
  }
}

// THE JOIN CANCELLED. The guest's join has one way back: its sign-in rounds' warning box Cancel
// (sub_8236C588 / disc sub_82365898 answering 2), where it returns 0 at once (`li r3,0` / `addi r1,r1,0x620`
// / `b __restgprlr_15` 0x82459BC0..0x82459BD0, disc `li r3,0` / `addi r1,r1,0x210` / `b __restgprlr_16`
// 0x8243A2B0..0x8243A2C0) and the START wrapper makes nothing of a 0 (sub_824598D0: `if (!result || ..)`
// 0x82459910, no second join). The joining player's choice comes later, inside the walk; a Cancel there
// answers every save not valid, so the walk ends on its not-found arm with everything it made freed — each
// result's lists after its qualify (0x82459E88..0x82459EB0 / 0x8243A568..0x8243A56C) and the name vector
// (`bl sub_8229A7D8` / `bl sub_8221E388` 0x82459ED4..0x82459EDC, disc `bl sub_826CE160` 0x8243A584) — and
// from there (TU3 0x82459EE0 / disc 0x8243A588, the hero test that follows) the join takes that return.
bool RefiiF3JoinCancelled() {
  if (t_join.mode != Join::Mode::kCancelled) {
    return false;
  }
  REXLOG_INFO("Refii co-op: user {}'s join returns as the guest's own Cancel does: player two is not in", t_join.user);
  return true;
}
