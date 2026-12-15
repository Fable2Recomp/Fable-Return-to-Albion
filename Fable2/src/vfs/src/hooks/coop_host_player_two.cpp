// refii — THE ONLINE HOST KEEPS PLAYER TWO'S PLAYER (Fable 2 co-op, 4b), and the host's per-player script rules
// for that player go to the joiner.
//
// THE PLAYER. The player map at game+0x9C holds {key, Player, ref}; a Player (ctor TU1 0x82389938 / disc 0x8238F108)
// is +0x24 its key, +0x28 its pad, +0xC/+0x10 the handle of the hero it is bound to. On an online host the guest
// keeps key 1 only: `lhScene_UpdateNodes`' host arm (net +0x34 and +0x35, game+0x11C != 2) does nothing with key 1
// present and key 2 absent (`cmplwi cr6,r30,0` / `beq loc_82316C14` TU1 0x82316A18..0x82316A1C, disc
// 0x82352D78..0x82352D7C), and erases key 2 when both are present (0x82316A20..0x82316B8C / disc 0x82352D80..
// 0x82352EEC). Here, while a peer is joined (CoopSessionLive) and hero two stands, the host holds a key-2 Player
// made by the guest's own `lhScene_CreateNode(players, 0, 0, 0, 2, 0, pad, 0)` — the client arm's arguments
// (`li r7,2` / `li r10,0` TU1 0x82316BFC..0x82316C00) with pad -1: no local pad is the peer's, and -1 equals no
// event's pad (every compare reads Player+0x28) — and bound to hero two by the guest's own
// `Player::BindEntity(player, hero, 1)` (`lhSceneNode_SetupCamera`, TU1 0x82389D60 / disc 0x8238F530). It is made
// where the guest states hero two: after `lhNetManager_SetupHenchman` (coop_player_hooks.cpp calls
// RefiiCoopHostPlayerTwoEnsure) and after `lhScene_UpdateNodes` (a level change rebuilds key 1 there, through
// `PlayerManager::EnsurePlayers` 0x82317030 / disc 0x82353390).
//
// The guest's own bind on a client (SetupHenchman's client arm, `lbz r11,0x34(r28)` / `lbz r11,0x36(r28)` TU1
// 0x8233D5E0..0x8233D5EC, disc 0x8231FFB8..0x8231FFC4) is not opened: it binds only when it creates the body (its
// r29, TU1 0x8233D60C `cmplwi cr6,r29,0` / `bne`), never after a level change, and then moves the Player's
// camera manager (`lwz r10,4(r31)` / `lwz r3,4(r10)` / `bl lhEntity_UpdateTransform` 0x8233D6A0..0x8233D6C8),
// which a host's key 2 does not have (the ctor builds one for key < 2 or a client only: TU1 0x823899A0 `blt` /
// 0x823899B4 `lbz r9,0x34` / 0x823899C0 `lbz r11,0x36` / 0x823899DC `beq loc_82389A7C`).
//
// HERO TWO STAYS WITHOUT CECPlayer ON THE HOST. BindEntity adds CECPlayer (33) when the body lacks it (TU1 0x82389E30
// `lwz r11,0x28(r29)` / `extrwi r10,r11,1,30` .. 0x82389F54 `bl sub_8238CD68(entity, "CECPlayer", 0)` / 0x82389F5C
// `bl sub_823E0628(cec, player)`; disc 0x8238F600 .. 0x8238F724 / 0x8238F72C), and the host's body-build strips it
// from hero two on purpose (TU1 0x823154C8 `li r4,0x21` / 0x823154D0 `bl lhEntity_RemoveComponent`; disc
// 0x82351828 / 0x82351830). Its presence is the guest's "this is a played hero" test, e.g. the interact action the
// joiner's net 0x9E replays on the host (`bl sub_82545D20` TU1 0x8297676C on the client) stops for a body without
// it (`lwz r11,0x28(r22)` / `extrwi r10,r11,1,30` / `beq loc_82976B78` 0x82976A70..0x82976A84, then `beq
// loc_82977904` 0x82976B84). For a Player whose key is 2 and whose pad is no local user on an online host, the
// bind skips that step (RefiiCoopPeerPlayerBodyKept) and goes on at the camera test (TU1 0x82389F60 / disc
// 0x8238F730), which spawns nothing for key 2 on a host. What the bind does keep: the handle (0x82389D90..
// 0x82389D9C), the input processors (`bl sub_8238A270` 0x82389DB8: each one's player is its entity's CECPlayer's
// key, `CInputProcessRangedAiming_vf4` 0x822D2FB8, -1 without one) and the game mode's per-player registration
// (`bl sub_823D8AA8` 0x82389E2C).
//
// THE KEY IS KEPT WHILE THE PEER IS JOINED: the host arm's erase is skipped for such a Player
// (RefiiCoopPeerPlayerKept). The leave runs it: HandleLostConnection (`sub_8232D4D8`) sets net+0xEE first and clears
// net+0xDD (`stb r21,0xEE(r23)` 0x8232D518, `stb r27,0xDD(r23)` 0x8232D678) before `SetSharedScreenMode(net, 0, -1)`
// (`bl` TU1 0x8232DE88 / disc 0x82310860), and clears the host byte only after it (`stb r27,0x35(r23)` 0x8232E010 /
// disc 0x823109E8). SetSharedScreenMode (TU1 0x8233C2A0 / disc 0x8231EC78) makes the node update only with net+0xE2
// (AllowHenchman) set (`lbz r11,0xE2(r31)` / `beq loc_8233C4BC` 0x8233C318..0x8233C330) and the game's started byte
// (`lbz r11,byte_83496A5E` / `beq loc_8233C438` 0x8233C3E8..0x8233C3FC): `lhScene_UpdateNodes(players, 0, "", pad)`
// (0x8233C400..0x8233C434; disc 0x8231EDD8..0x8231EE0C), whose host arm erases key 2 (unpublished from the GUI by
// `lhScene_UpdateHeightfield`, 0x82316A78). With AllowHenchman clear the peer's Player would outlive the session,
// bound to a hero that is gone, and later readers take its hero unguarded (`Lua_Stats_SetTitleAsFreeToBuy`: `bl
// sub_8229EE78` / `lwz r9,0x14(r3)` 0x824D877C / 0x824D8784, disc 0x8249F8F4 / 0x8249F8FC). So after the call, when
// the session is lost (net+0xEE), the host byte still stands, the game is started and the peer's Player is still
// held, the same node update is made (ErasePeerPlayer). A Player the bind did not take is erased the same way.
//
// THE PAD-DISCONNECT CHECK (`sub_82316768` / disc `sub_82352AC8`, the end of every PlayerManager traversal) asks
// XInputGetState for key 2's pad once its hero stands (`lwz r3,0x28(r31)` / `bl XInputGetState` / `addi
// r11,r3,-0x48F` TU1 0x82316810..0x82316818, disc 0x82352B70..0x82352B78). The peer holds that player's pad, so for
// a pad that is no local user on an online host the connected path is taken (0x82316840 / 0x82352BA0):
// RefiiCoopPeerPlayerPadHeld.
//
// THE SCRIPT RULES. `CECPlayer::AddScriptRules(cec, rules, name, scope)` (TU1 0x823E2898 / disc 0x823C1260),
// `RemoveScriptRules(cec, rules, name, scope)` (0x823E2B68 / 0x823C1530) and `RemoveAllScriptRules(cec, name, scope)`
// (0x823E2E58 / 0x823C1820) apply a rule set on one CECPlayer and, when key 2 exists and is bound to another live
// body, the same set on that body's CECPlayer (`li r4,2` / `bl sub_82264230` / `bl sub_8229EE78` / `lwz r11,4(r29)`
// / `cmplw r11,r3` TU1 0x823E2910..0x823E2944, then the recursion 0x823E2AA4). On the host that body is the joiner's
// hero, played on the joiner: at the body's CECPlayer test (Add TU1 0x823E2978 / disc 0x823C1340, Remove 0x823E2C48
// / 0x823C1610, RemoveAll 0x823E2F28 / 0x823C18F0; r3 the body) the stated arguments go to the joiner and the
// host's copy is skipped (to after the recursion: 0x823E2AA8 / 0x823C1470, 0x823E2D78 / 0x823C1740, 0x823E3054 /
// 0x823C1A1C). The joiner makes the same call on its own hero's CECPlayer (PlayerRulesFromHost); its own key 2 is
// that hero, so the call does not mirror again (`beq loc_823E2AA8` 0x823E2944). The rule set is named by its text,
// which is the same on both builds. The interactive-cutscene rules `sub_823E2270(cec, mask, scope)` (disc
// `sub_823C0C38`, from Lua_Player_SetInteractiveCutsceneRules) mirror the same way (`li r4,2` / `bl sub_82264230` /
// `bl sub_8229EE78` / `lwz r10,4(r31)` / `beq loc_823E2414` 0x823E228C..0x823E22C4, the body test `lwz
// r10,0x28(r11)` 0x823E22F8 / disc 0x823C0CC0, the recursion 0x823E2410 / 0x823C0DD8, after it 0x823E2414 /
// 0x823C0DDC; r30 the mask, r29 the scope).

#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <string>

#include <rex/logging.h>

#include "core/guest_build.h"
#include "core/guest_state.h"
#include "core/payload_bridge_fable2.h"
#include "core/refii_mod.h"
#include "hooks/ppc_externs.h"
#include "vfs_hooks_private.h"

extern "C" uint8_t* RefiiGuestBase(void);

PPC_EXTERN_FUNC(__imp__rex_lhScene_UpdateNodes);
PPC_EXTERN_FUNC(__imp__rex_lhNetManager_SetSharedScreenMode);
PPC_EXTERN_FUNC(rex_lhScene_CreateNode);
PPC_EXTERN_FUNC(rex_lhSceneNode_SetupCamera);

namespace refii::vfs {
bool CoopSessionLive(uint8_t* base);
}  // namespace refii::vfs

namespace {

using refii::mods::CallGuest;
using refii::mods::Frame;
using refii::mods::LoadU32;
using refii::mods::LoadU8;

constexpr uint32_t kGameRoot = 0x83496AB8u;
constexpr uint32_t kFindPlayer = 0x82264230u;    // disc 0x822641F0: (players, key) -> Player or 0
constexpr uint32_t kAddRules = 0x823E2898u;      // disc 0x823C1260
constexpr uint32_t kRemoveRules = 0x823E2B68u;   // disc 0x823C1530
constexpr uint32_t kRemoveAllRules = 0x823E2E58u;  // disc 0x823C1820
constexpr uint32_t kCutsceneRules = 0x823E2270u;   // disc 0x823C0C38: (cec, mask, scope)
constexpr uint32_t kHeroOfPlayer = 0x8229EE78u;    // disc 0x82455F20: (Player) -> its hero
constexpr uint32_t kGameStarted = 0x83496A5Eu;     // disc 0x834968C5
constexpr uint32_t kPlayerKey = 0x24u;
constexpr uint32_t kPlayerPad = 0x28u;
constexpr uint32_t kCecPlayer = 33u;
constexpr uint32_t kLocalUsers = 4u;
constexpr char kRulesPrefix[] = "prules|";

bool Heap(uint32_t at) { return at >= 0x10000u && at < 0xC0000000u; }

uint32_t Game(uint8_t* base) {
  const uint32_t root = LoadU32(base, refii::guest::Address(kGameRoot));
  const uint32_t game = Heap(root) ? LoadU32(base, root + 0xCu) : 0u;
  return Heap(game) ? game : 0u;
}

/// This machine hosts an online session: net +0x34 and +0x35, and the game is not local co-op (game+0x11C != 2).
bool OnlineHost(uint8_t* base) {
  const uint32_t game = base != nullptr ? Game(base) : 0u;
  const uint32_t net = game != 0u ? LoadU32(base, game + 0x8Cu) : 0u;
  return Heap(net) && LoadU8(base, net + 0x34u) != 0u && LoadU8(base, net + 0x35u) != 0u &&
         LoadU32(base, game + 0x11Cu) != 2u;
}

/// A Player of key 2 whose pad is no local user, on an online host: the peer's player.
bool PeerPlayer(uint8_t* base, uint32_t player) {
  return Heap(player) && LoadU32(base, player + kPlayerKey) == 2u && LoadU32(base, player + kPlayerPad) >= kLocalUsers &&
         OnlineHost(base);
}

/// The hero a Player is bound to: the guest's own `sub_8229EE78(player)`.
uint32_t BoundHero(const PPCContext& ctx, uint8_t* base, uint32_t player) {
  PPCContext work = Frame(ctx, 0x100u);
  work.r3.u64 = player;
  return CallGuest(work, base, refii::guest::Address(kHeroOfPlayer)) ? work.r3.u32 : 0u;
}

bool g_erasing_peer_player = false;

uint32_t FindPlayer(const PPCContext& ctx, uint8_t* base, uint32_t players, uint32_t key) {
  PPCContext work = Frame(ctx, 0x100u);
  work.r3.u64 = players;
  work.r4.u64 = key;
  return CallGuest(work, base, refii::guest::Address(kFindPlayer)) && Heap(work.r3.u32) ? work.r3.u32 : 0u;
}

uint32_t Players(uint8_t* base) {
  const uint32_t game = Game(base);
  const uint32_t players = game != 0u ? LoadU32(base, game + 0x9Cu) : 0u;
  return Heap(players) ? players : 0u;
}

/// SetSharedScreenMode's own node update, `lhScene_UpdateNodes(players, 0, "", -1)` (TU1 0x8233C400..0x8233C434),
/// with the peer's Player let through the erase skip: its host arm erases key 2.
void ErasePeerPlayer(PPCContext& ctx, uint8_t* base, uint32_t players) {
  PPCContext frame = Frame(ctx, 0x200u);
  const uint32_t name = (frame.r1.u32 + 0x100u) & ~0xFu;
  const uint32_t chars = name + 0x10u;
  base[chars] = 0u;
  PPCContext make = frame;
  make.r3.u64 = name;
  make.r4.u64 = chars;
  make.r5.s64 = -1;
  rex_lhCharString_CtorFromCStr(make, base);
  PPCContext update = frame;
  update.r3.u64 = players;
  update.r4.u64 = 0u;
  update.r5.u64 = name;
  update.r6.s64 = -1;
  g_erasing_peer_player = true;
  __imp__rex_lhScene_UpdateNodes(update, base);
  g_erasing_peer_player = false;
  PPCContext drop = frame;
  drop.r3.u64 = name;
  rex_lhCharString_Dtor(drop, base);
  REXLOG_INFO("Refii co-op host: the joiner's Player erased ({})",
              FindPlayer(ctx, base, players, 2u) == 0u ? "gone" : "STILL HELD");
}

/// The joiner's hero on this host is the body the peer's key-2 Player holds: made with pad -1 where absent, bound
/// to hero two where bound to anything else.
void EnsurePeerPlayer(PPCContext& ctx, uint8_t* base) {
  if (base == nullptr || !OnlineHost(base) || !refii::vfs::CoopSessionLive(base)) {
    return;
  }
  const uint32_t hero = refii_mod_player_hero(base, 2);
  if (hero == 0u || refii_mod_entity_alive(base, hero) == 0) {
    return;
  }
  const uint32_t players = Players(base);
  if (players == 0u || FindPlayer(ctx, base, players, 1u) == 0u) {
    return;
  }
  uint32_t player = FindPlayer(ctx, base, players, 2u);
  if (player == 0u) {
    PPCContext make = Frame(ctx, 0x200u);
    make.r3.u64 = players;
    make.r4.u64 = 0u;
    make.r5.u64 = 0u;
    make.r6.u64 = 0u;
    make.r7.u64 = 2u;
    make.r8.u64 = 0u;
    make.r9.u64 = 0xFFFFFFFFu;
    make.r10.u64 = 0u;
    rex_lhScene_CreateNode(make, base);
    player = FindPlayer(ctx, base, players, 2u);
    REXLOG_INFO("Refii co-op host: the joiner's player two has a Player here (0x{:08X}, pad -1)", player);
  }
  if (player == 0u || !PeerPlayer(base, player) || BoundHero(ctx, base, player) == hero) {
    return;
  }
  PPCContext bind = Frame(ctx, 0x200u);
  bind.r3.u64 = player;
  bind.r4.u64 = hero;
  bind.r5.u64 = 1u;
  rex_lhSceneNode_SetupCamera(bind, base);
  if (BoundHero(ctx, base, player) == hero) {
    REXLOG_INFO("Refii co-op host: the joiner's Player 0x{:08X} holds hero two 0x{:08X}", player, hero);
    return;
  }
  REXLOG_WARN("Refii co-op host: the joiner's Player 0x{:08X} did not take hero two 0x{:08X}", player, hero);
  ErasePeerPlayer(ctx, base, players);
}

/// The rule call for hero two goes to the joiner: online host, `body` hero two, played on the peer.
bool RulesGoToJoiner(uint8_t* base, uint32_t body) {
  return base != nullptr && body != 0u && refii_mod_coop_mode(base) == 2 && body == refii_mod_player_hero(base, 2) &&
         refii_mod_player_here(2) == 0;
}

void PostRules(char op, uint32_t rules, const std::string& name, uint32_t scope) {
  char text[320];
  std::snprintf(text, sizeof(text), "%s%c|%08X|%u|%s", kRulesPrefix, op, rules, scope, name.c_str());
  refii_bridge_estate_intent_post(text);
  REXLOG_INFO("Refii co-op host: script rules '{}' {} {:08X} (scope {}) for the joiner's hero go to the joiner", name,
              op == 'a' ? "add" : op == 'r' ? "remove" : op == 'x' ? "remove all" : "cutscene set", rules, scope);
}

}  // namespace

extern "C" void RefiiCoopHostPlayerTwoEnsure(void* ctx, uint8_t* base) {
  if (ctx != nullptr) {
    EnsurePeerPlayer(*static_cast<PPCContext*>(ctx), base);
  }
}

// `PlayerManager::SyncToSessionMode(players, a2, a3, pad)` (TU1 0x823168D8 / disc 0x82352C38): the guest's own player
// set for the session; then the peer's Player where a peer is joined.
REX_EXTERN(rex_lhScene_UpdateNodes) {
  REX_FUNC_PROLOGUE();
  const PPCContext entry = ctx;
  __imp__rex_lhScene_UpdateNodes(ctx, base);
  PPCContext after = entry;
  EnsurePeerPlayer(after, base);
}

// `SetSharedScreenMode(net, shared, pad)` (TU1 0x8233C2A0 / disc 0x8231EC78). After a lost session's call
// (HandleLostConnection, net+0xEE set, the host byte not yet cleared) the peer's Player is erased when the call made
// no node update of its own.
REX_EXTERN(rex_lhNetManager_SetSharedScreenMode) {
  REX_FUNC_PROLOGUE();
  const PPCContext entry = ctx;
  const uint32_t net = ctx.r3.u32;
  __imp__rex_lhNetManager_SetSharedScreenMode(ctx, base);
  if (!Heap(net) || LoadU8(base, net + 0xEEu) == 0u || !OnlineHost(base) ||
      LoadU8(base, refii::guest::Address(kGameStarted)) == 0u) {
    return;
  }
  PPCContext after = entry;
  const uint32_t players = Players(base);
  const uint32_t player = players != 0u ? FindPlayer(after, base, players, 2u) : 0u;
  if (player != 0u && PeerPlayer(base, player)) {
    ErasePeerPlayer(after, base, players);
  }
}

// BindEntity's CECPlayer step (TU1 0x82389E30 / disc 0x8238F600, r27 the Player): true goes on at the camera test
// (0x82389F60 / 0x8238F730) for the peer's Player.
bool RefiiCoopPeerPlayerBodyKept(PPCRegister& r27) {
  uint8_t* base = RefiiGuestBase();
  return base != nullptr && PeerPlayer(base, r27.u32);
}

// The host arm's erase of key 2 (TU1 0x82316A20 / disc 0x82352D80, r30 key 2's Player): true skips it (to 0x82316C14 /
// 0x82352F74) for the peer's Player while the peer is joined.
bool RefiiCoopPeerPlayerKept(PPCRegister& r30) {
  uint8_t* base = RefiiGuestBase();
  return base != nullptr && !g_erasing_peer_player && PeerPlayer(base, r30.u32) && refii::vfs::CoopSessionLive(base);
}

// The pad-disconnect check's key-2 read (TU1 0x82316810 / disc 0x82352B70, r31 key 2's Player): true takes the
// connected path (0x82316840 / 0x82352BA0) for the peer's Player.
bool RefiiCoopPeerPlayerPadHeld(PPCRegister& r31) {
  uint8_t* base = RefiiGuestBase();
  return base != nullptr && PeerPlayer(base, r31.u32);
}

// The rule mirror's body test (r3 the body). Add: r27 the name, r28 the rules, r30 the scope (TU1 0x823E2978 / disc
// 0x823C1340). True skips the host's copy.
bool RefiiCoopRulesAddForJoiner(PPCRegister& r3, PPCRegister& r27, PPCRegister& r28, PPCRegister& r30) {
  uint8_t* base = RefiiGuestBase();
  if (!RulesGoToJoiner(base, r3.u32)) {
    return false;
  }
  PostRules('a', r28.u32, refii::vfs::ReadStatedLhBytes(base, r27.u32), r30.u32);
  return true;
}

// Remove: r27 the rules, r28 the name, r30 the scope (TU1 0x823E2C48 / disc 0x823C1610).
bool RefiiCoopRulesRemoveForJoiner(PPCRegister& r3, PPCRegister& r27, PPCRegister& r28, PPCRegister& r30) {
  uint8_t* base = RefiiGuestBase();
  if (!RulesGoToJoiner(base, r3.u32)) {
    return false;
  }
  PostRules('r', r27.u32, refii::vfs::ReadStatedLhBytes(base, r28.u32), r30.u32);
  return true;
}

// RemoveAll: r28 the name, r30 the scope (TU1 0x823E2F28 / disc 0x823C18F0).
bool RefiiCoopRulesRemoveAllForJoiner(PPCRegister& r3, PPCRegister& r28, PPCRegister& r30) {
  uint8_t* base = RefiiGuestBase();
  if (!RulesGoToJoiner(base, r3.u32)) {
    return false;
  }
  PostRules('x', 0u, refii::vfs::ReadStatedLhBytes(base, r28.u32), r30.u32);
  return true;
}

// The interactive-cutscene rules' body test (TU1 0x823E22F8 / disc 0x823C0CC0): r11 the body, r29 the scope, r30 the
// mask. True skips the host's copy (to 0x823E2414 / 0x823C0DDC).
bool RefiiCoopCutsceneRulesForJoiner(PPCRegister& r11, PPCRegister& r29, PPCRegister& r30) {
  uint8_t* base = RefiiGuestBase();
  if (!RulesGoToJoiner(base, r11.u32)) {
    return false;
  }
  PostRules('c', r30.u32, std::string(), r29.u32);
  return true;
}

namespace refii::vfs {

// `prules|<a|r|x|c>|<rules hex>|<scope>|<name>` from the host (mod_events.cpp ReplayEstateIntent): on the online
// joiner, the same rule call on its own hero's CECPlayer, the name made by `lhCharString_CtorFromCStr(out, text, -1)`
// (the call releases it: `mr r3,r27` / `bl lhCharString_Dtor` at each function's end, TU1 0x823E2B58). `c` is the
// cutscene set, `sub_823E2270(cec, mask, scope)`, which takes no name.
bool PlayerRulesFromHost(PPCContext& ctx, uint8_t* base, const std::string& text) {
  if (text.rfind(kRulesPrefix, 0) != 0) {
    return false;
  }
  char op = 0;
  unsigned rules = 0u;
  unsigned scope = 0u;
  int consumed = 0;
  const char* body = text.c_str() + std::strlen(kRulesPrefix);
  if (std::sscanf(body, "%c|%x|%u|%n", &op, &rules, &scope, &consumed) != 3 || consumed <= 0 ||
      (op != 'a' && op != 'r' && op != 'x' && op != 'c')) {
    REXLOG_WARN("Refii co-op joiner: script rules '{}' unreadable; dropped", text);
    return true;
  }
  const std::string name(body + consumed);
  if (refii_mod_coop_mode(base) != 3) {
    return true;
  }
  const uint32_t hero = refii_mod_player_hero(base, 2);
  const uint32_t cec = hero != 0u ? refii_mod_component(base, hero, kCecPlayer) : 0u;
  if (cec == 0u || name.size() > 0x180u) {
    REXLOG_WARN("Refii co-op joiner: script rules '{}' from the host find no player component on this hero; dropped",
                name);
    return true;
  }
  PPCContext frame = Frame(ctx, 0x400u);
  PPCContext call = frame;
  call.r3.u64 = cec;
  bool made = false;
  if (op == 'c') {
    call.r4.u64 = rules;
    call.r5.u64 = scope;
    made = CallGuest(call, base, refii::guest::Address(kCutsceneRules));
  } else {
    const uint32_t string = (frame.r1.u32 + 0x100u) & ~0xFu;
    const uint32_t chars = string + 0x10u;
    std::memcpy(base + chars, name.c_str(), name.size() + 1u);
    refii::mods::StoreU32(base, string, 0u);
    PPCContext make = frame;
    make.r3.u64 = string;
    make.r4.u64 = chars;
    make.r5.u64 = 0xFFFFFFFFu;
    rex_lhCharString_CtorFromCStr(make, base);
    if (op == 'x') {
      call.r4.u64 = string;
      call.r5.u64 = scope;
      made = CallGuest(call, base, refii::guest::Address(kRemoveAllRules));
    } else {
      call.r4.u64 = rules;
      call.r5.u64 = string;
      call.r6.u64 = scope;
      made = CallGuest(call, base, refii::guest::Address(op == 'a' ? kAddRules : kRemoveRules));
    }
  }
  REXLOG_INFO("Refii co-op joiner: the host's script rules '{}' {} {:08X} (scope {}) {} this hero", name,
              op == 'a' ? "add" : op == 'r' ? "remove" : op == 'x' ? "remove all" : "cutscene set", rules, scope,
              made ? "made on" : "NOT made on");
  return true;
}

}  // namespace refii::vfs
