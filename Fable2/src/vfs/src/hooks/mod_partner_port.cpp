// refii — GO TO PARTNER (Fable 2 co-op): one player's hero brought beside the other's, in the same level,
// by the guest's own teleport (core/refii_mod.h refii_mod_go_to_partner states the contract).
//
// PLAYER TWO TO PLAYER ONE IS THE SHIPPED HENCHMAN TELEPORT. A GUI input event whose code (+0x2C) is 13 goes from
// CGUIInput_vf6 (TU1 0x82402F70: `case 0xD`, `bl sub_82403920` 0x82403168) to `sub_82403920(this, event,
// mode)` (disc `sub_823B4B60`, the same 274 instructions; Fable2Input.cs names it player two's Back). Its
// event-type-6 arm reads nothing of `this` or `mode` (r3 is first written at 0x82403974 `lwz r3,0x9C(r31)`, r5 at 0x82403968
// `li r5,-1`; disc 0x823B4BB4 / 0x823B4BA8) and only three bytes of the event (r26):
//   0x82403930 lbz r11,8(r26) / cmpwi 6            the event type        disc 0x823B4B70
//   0x8240398C lwz r11,0x28(r26) / cmpw r11,r5     its pad == player two's record +0x28 (sub_82264230(players,2))
//   0x82403CE4 stb r28,0x38(r26)                   handled               disc 0x823B4F20
// and gates as the game gates the button: co-op (`lwz r11,0x11C(game)`, 0x82403998), no GUI flow
// (`lhGameFlow_IsGuiActive`, 0x824039B0), hero one's player component +0x7C clear of 0x8 and 0x400
// (0x82403B18..0x82403B30), player two's network component (91) simulated HERE (`sub_82214AF8`, 0x82403CA0)
// and its +0x11C byte clear of 0x2 (0x82403CB0; the disc keeps it as the byte +0x11D, `lbz r11,0x11D(r8)`
// 0x823B4EF0 — the one difference between the two arms), then `sub_8239D810(net, 0, 0)` (0x82403CCC / disc
// `sub_823891E8` 0x823B4F08) and the tutorial (`CompleteTutorial(74)`). So the event is built here and the
// game's own arm runs: every refusal is the game's.
//   sub_8239D810 (disc sub_823891E8, 0x544 bytes, identical): refused while the body's action manager (49)
//   has an action (vtable +0x58, `CECActionManagerSimple_vf22` = `*(m+0x10) != 0`), hero one's component 111
//   is missing or +0x6C set, hero one is FALLING (player mode 13: `li r4,0xD; bl sub_821E8B90` 0x8239DBB4), the
//   body's creature (20) +0x19 is set, or a teleport is already timed (net+0x108); else `stb 1,0x70(net)`
//   (0x8239DD18) and `stw now,0x108(net)` (0x8239DD30). CECNetwork's tick (0x8221FAAC `li r4,0; bl
//   sub_82178418`) then finishes it once `now >= net+0x108 + dword_8331965C / 1000 * 15.0` (1200 / 1000 * 15
//   = 15 counts of the clock dword_83319650, 0x82178444..0x8217848C; Debug.SetTeleportValue sets the 1200): `stb 0,0x70` and `sub_824B3AF8(body, hero one)` (0x821784B8, disc
//   0x82178280 `bl sub_8256B248`), the magic reset `sub_825F7318(body, 1, 0)` (Lua_Debug_ResetPlayerMagic's
//   body), event 81 at the new place, the henchman teleport FX, and FALLING cleared off the body.
//   So "moving" is net+0x70 standing after the call when no teleport was timed before it. A second ask
//   inside the wait is the game's own refusal (`lwz r11,0x108(r28)` 0x8239DD04, nothing stored): the clock
//   is the play-game update count (`addi r11,r11,1` / `stw r11,dword_83319650` in CGameModePlayGame_p_vf6
//   0x821D4AC4; disc dword_8331950C, 0x821D4874), so the wait is 15 updates, half a second at 30 Hz.
//
// PLAYER ONE TO PLAYER TWO has no shipped path (sub_82178418's destination is the entity of UID {1, 0}:
// `sub_82328870` → `sub_82264488(players, &{1,0})`). It is made of the same pieces with the roles swapped:
// the button's and the request's gates on the mover and the destination, then the finish's own placement —
// `sub_824B3AF8(mover, destination)`, the call `Creature.PlaceAllyNearHero(ally, hero)` binds (TU1
// 0x824B4710 tail-calls it with r3/r4 as given after both pass `(e+0x90) & 0x40`; disc 0x8256BE60 →
// sub_8256B248): the destination's position (its +0x7C vfunc +0x40), a navigable point sought near it
// (`sub_824B3150` with 0.5 / 1.2 / 5.0 stated, its answer the return), the mover set there through its own
// placement (+0x7C vfuncs +0x70 and +0x80) — and the finish's two resets of its mover. No FX and no event
// 81: those are the henchman's.
// Moving the hero needs the hero simulated here (`sub_82214AF8` on its network component): alone, local
// co-op, an online host. An online joiner moves only its own body (player two), and a host never moves
// the joiner's.

#include <cstdint>

#include <rex/logging.h>

#include "core/guest_build.h"
#include "core/guest_state.h"
#include "core/refii_mod.h"
#include "hooks/ppc_externs.h"
#include "vfs_hooks_private.h"

namespace {

using refii::mods::LoadU32;
using refii::mods::LoadU8;

bool Plausible(uint32_t at) { return at >= 0x10000u && at < 0xC0000000u; }

constexpr uint32_t kRoot = 0x83496AB8u;            // disc 0x83496920: root +0xC the game
constexpr uint32_t kGui = 0x83496B08u;             // disc 0x834968A4: GUI +0x1C the game flow
constexpr uint32_t kGamePlayers = 0x9Cu;           // the player map, `lwz r3,0x9C(r31)` 0x82403974
/// Lua_Global_GetGameMode(game) `lwz r3,0x11C(r3); blr`: 0 alone, 1 online, 2 local co-op (the word 0x82403998 tests).
constexpr uint32_t kGetGameMode = 0x82312DC8u;     // disc 0x8233D248
constexpr uint32_t kFindPlayer = 0x82264230u;      // disc 0x822641F0: (players, id, -1) -> Player
constexpr uint32_t kPlayerPad = 0x28u;             // Player +0x28, matched against the event's +0x28
constexpr uint32_t kBackHandler = 0x82403920u;     // disc 0x823B4B60
constexpr uint32_t kBackEventType = 6u;            // the arm `cmpwi cr6,r11,6` 0x8240393C
constexpr uint32_t kEventType = 0x08u;
constexpr uint32_t kEventPad = 0x28u;
constexpr uint32_t kEventBytes = 0x40u;            // +0x38 the last byte the arm writes
constexpr uint32_t kIsGuiActive = 0x821ECA30u;     // disc 0x821EC8A0: lhGameFlow_IsGuiActive(flow)
constexpr uint32_t kIsLocallySimulated = 0x82214AF8u;  // disc 0x82214C28: (network component) -> bool
constexpr uint32_t kPlaceNear = 0x824B3AF8u;       // disc 0x8256B248: (mover, destination) -> found
constexpr uint32_t kResetMagic = 0x825F7318u;      // disc 0x824B7560: (entity, 1, 0) as the finish calls it
constexpr uint32_t kHasMode = 0x821E8B90u;         // disc 0x821E8870: (mode handle, mode) -> bool
constexpr uint32_t kClearMode = 0x82389CD0u;       // disc 0x8238F4A0: CPlayer_ClearPlayerMode(handle, mode)
constexpr uint32_t kNetworkComponent = 91u;        // `*v23 >= 91` lookups, 0x82403BB4
constexpr uint32_t kNetTeleportPending = 0x70u;    // `stb r29,0x70(r28)` 0x8239DD18
constexpr uint32_t kNetTeleportAt = 0x108u;        // `stw r11,0x108(r28)` 0x8239DD30
constexpr uint32_t kActionManager = 49u;           // `lbz r10,0x31(r10)` 0x8239D85C
constexpr uint32_t kHasActionSlot = 22u;           // `lwz r10,0x58(r11); bctrl` 0x8239D954
constexpr uint32_t kCreatureComponent = 20u;
constexpr uint32_t kCreatureHeld = 0x19u;          // `lbz r11,0x19(r10)` 0x8239DCF8
constexpr uint32_t kSummonComponent = 111u;        // hero one's 111 (`lbz r10,0x6F(r11)` 0x8239D9AC)
constexpr uint32_t kSummonBusy = 0x6Cu;            // `lbz r11,0x6C(r11)` 0x8239DA94
constexpr uint32_t kPlayerComponent = 33u;
constexpr uint32_t kPlayerFlags = 0x7Cu;           // `lwz r11,0x7C(r11)` 0x82403B18
constexpr uint32_t kPlayerFlagsRefuse = 0x408u;    // `extrwi 1,28` (0x8) / `extrwi 1,21` (0x400)
constexpr uint32_t kPlayerHandle = 0x14u;          // comp33 +0x14 (`lwz r3,0x14(r11)` 0x8239DBA8)
constexpr uint32_t kModeFalling = 13u;             // EPlayerMode.PLAYER_MODE_FALLING

uint32_t Game(uint8_t* base) {
  const uint32_t root = LoadU32(base, refii::guest::Address(kRoot));
  return Plausible(root) ? LoadU32(base, root + 0xCu) : 0u;
}

bool CallBool(PPCContext& ctx, uint8_t* base, uint32_t address, uint32_t r3, uint32_t r4 = 0u, bool with_r4 = false) {
  PPCContext work = refii::mods::Frame(ctx);
  work.r3.u64 = r3;
  if (with_r4) {
    work.r4.u64 = r4;
  }
  return refii::mods::CallGuest(work, base, refii::guest::Address(address)) && (work.r3.u32 & 0xFFu) != 0;
}

/// Whether the body is simulated on this machine: the game's own test on its network component; a body
/// with none is not networked, so it is this machine's.
bool Simulated(PPCContext& ctx, uint8_t* base, uint32_t net) {
  return net == 0u || CallBool(ctx, base, kIsLocallySimulated, net);
}

bool HasMode(PPCContext& ctx, uint8_t* base, uint32_t hero, uint32_t mode) {
  const uint32_t player = refii_mod_component(base, hero, kPlayerComponent);
  const uint32_t handle = player != 0 ? LoadU32(base, player + kPlayerHandle) : 0u;
  return Plausible(handle) && CallBool(ctx, base, kHasMode, handle, mode, true);
}

const char* Said(int32_t outcome) {
  switch (outcome) {
    case REFII_PARTNER_MOVING: return "moving";
    case REFII_PARTNER_ABSENT: return "refused: no partner in this world";
    case REFII_PARTNER_NOT_HERE: return "refused: that hero is simulated on the other machine";
    case REFII_PARTNER_CUTSCENE: return "refused: a cutscene";
    default: return "refused by the game's own gates";
  }
}

/// Player two to player one: the henchman's Back, its event built and the game's own arm run.
int32_t BackToHero(PPCContext& ctx, uint8_t* base, uint32_t game, uint32_t net) {
  PPCContext find = refii::mods::Frame(ctx);
  find.r3.u64 = LoadU32(base, game + kGamePlayers);
  find.r4.u64 = 2u;
  find.r5.s64 = -1;
  if (!refii::mods::CallGuest(find, base, refii::guest::Address(kFindPlayer)) || !Plausible(find.r3.u32)) {
    return REFII_PARTNER_REFUSED;
  }
  const uint32_t pad = LoadU32(base, find.r3.u32 + kPlayerPad);
  // A teleport already timed: the arm below is refused by the game's own test (+0x108 set), and +0x70 still
  // standing from the first ask must not read as this one going.
  const bool timed = Plausible(net) &&
                     (LoadU8(base, net + kNetTeleportPending) != 0 || LoadU32(base, net + kNetTeleportAt) != 0);

  // The event below the callees' frames and their register home area, as DeliverStatedHit lays its record.
  PPCContext work = refii::mods::Frame(ctx, 0x300u);
  const uint32_t event = work.r1.u32 + 0x100u;
  for (uint32_t at = 0; at < kEventBytes; at += 4u) {
    refii::mods::StoreU32(base, event + at, 0u);
  }
  refii::mods::StoreU8(base, event + kEventType, static_cast<uint8_t>(kBackEventType));
  refii::mods::StoreU32(base, event + kEventPad, pad);
  work.r3.u64 = 0u;
  work.r4.u64 = event;
  work.r5.u64 = 0u;
  if (!refii::mods::CallGuest(work, base, refii::guest::Address(kBackHandler))) {
    return REFII_PARTNER_REFUSED;
  }
  if (timed) {
    REXLOG_INFO("Refii partner: player two's teleport was already timed; the game refused this ask");
    return REFII_PARTNER_REFUSED;
  }
  return Plausible(net) && LoadU8(base, net + kNetTeleportPending) != 0 ? REFII_PARTNER_MOVING : REFII_PARTNER_REFUSED;
}

/// Player one to player two: the button's and the request's gates with the roles swapped, then the finish's
/// placement and its two resets of the mover.
int32_t HeroToPartner(PPCContext& ctx, uint8_t* base, uint32_t game, uint32_t mover, uint32_t destination) {
  const uint32_t gui = LoadU32(base, refii::guest::Address(kGui));
  if (!Plausible(gui) || CallBool(ctx, base, kIsGuiActive, LoadU32(base, gui + 0x1Cu))) {
    return REFII_PARTNER_REFUSED;
  }
  PPCContext mode = refii::mods::Frame(ctx);
  mode.r3.u64 = game;
  if (!refii::mods::CallGuest(mode, base, refii::guest::Address(kGetGameMode)) || mode.r3.u32 == 0u) {
    return REFII_PARTNER_REFUSED;
  }
  // The destination: its player component's flags, its component 111, not falling.
  const uint32_t two = refii_mod_component(base, destination, kPlayerComponent);
  if (two != 0 && (LoadU32(base, two + kPlayerFlags) & kPlayerFlagsRefuse) != 0) {
    return REFII_PARTNER_REFUSED;
  }
  const uint32_t summon = refii_mod_component(base, destination, kSummonComponent);
  if (summon == 0 || LoadU8(base, summon + kSummonBusy) != 0 || HasMode(ctx, base, destination, kModeFalling)) {
    return REFII_PARTNER_REFUSED;
  }
  // The mover: no action under way, its creature not held.
  const uint32_t manager = refii_mod_component(base, mover, kActionManager);
  if (manager != 0) {
    PPCContext work = refii::mods::Frame(ctx);
    if (!refii::mods::CallVirtual(work, base, manager, kHasActionSlot) || (work.r3.u32 & 0xFFu) != 0) {
      return REFII_PARTNER_REFUSED;
    }
  }
  const uint32_t creature = refii_mod_component(base, mover, kCreatureComponent);
  if (creature != 0 && LoadU8(base, creature + kCreatureHeld) != 0) {
    return REFII_PARTNER_REFUSED;
  }

  PPCContext place = refii::mods::Frame(ctx);
  place.r3.u64 = mover;
  place.r4.u64 = destination;
  if (!refii::mods::CallGuest(place, base, refii::guest::Address(kPlaceNear))) {
    return REFII_PARTNER_REFUSED;
  }
  const bool found = (place.r3.u32 & 0xFFu) != 0;

  PPCContext magic = refii::mods::Frame(ctx);
  magic.r3.u64 = mover;
  magic.r4.u64 = 1u;
  magic.r5.u64 = 0u;
  refii::mods::CallGuest(magic, base, refii::guest::Address(kResetMagic));
  if (HasMode(ctx, base, mover, kModeFalling)) {
    PPCContext clear = refii::mods::Frame(ctx);
    clear.r3.u64 = LoadU32(base, refii_mod_component(base, mover, kPlayerComponent) + kPlayerHandle);
    clear.r4.u64 = kModeFalling;
    refii::mods::CallGuest(clear, base, refii::guest::Address(kClearMode));
  }
  REXLOG_INFO("Refii partner: the hero stands beside player two ({})",
              found ? "a navigable point beside them" : "no navigable point found: on their own spot");
  return REFII_PARTNER_MOVING;
}

}  // namespace

extern "C" int32_t refii_mod_go_to_partner(PPCContext* ctx, uint8_t* base, int32_t player) {
  if (ctx == nullptr || base == nullptr || (player != 1 && player != 2)) {
    return REFII_PARTNER_REFUSED;
  }
  const uint32_t game = Game(base);
  const uint32_t mover = refii_mod_player_hero(base, player);
  const uint32_t destination = refii_mod_player_hero(base, player == 1 ? 2 : 1);
  int32_t outcome = REFII_PARTNER_REFUSED;
  if (!Plausible(game) || !Plausible(mover) || refii_mod_entity_alive(base, mover) == 0) {
    outcome = REFII_PARTNER_REFUSED;
  } else if (!Plausible(destination) || refii_mod_entity_alive(base, destination) == 0) {
    outcome = REFII_PARTNER_ABSENT;
  } else {
    const uint32_t net = refii_mod_component(base, mover, kNetworkComponent);
    if (!Simulated(*ctx, base, net)) {
      outcome = REFII_PARTNER_NOT_HERE;
    } else if (refii_mod_in_cutscene(ctx, base, 0) != 0) {
      outcome = REFII_PARTNER_CUTSCENE;
    } else if (player == 2) {
      outcome = BackToHero(*ctx, base, game, net);
    } else {
      outcome = HeroToPartner(*ctx, base, game, mover, destination);
    }
  }
  REXLOG_INFO("Refii partner: player {} to player {}: {} ({})", player, player == 1 ? 2 : 1, Said(outcome), outcome);
  return outcome;
}
