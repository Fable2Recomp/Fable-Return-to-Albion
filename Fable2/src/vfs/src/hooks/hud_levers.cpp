// THE HUD'S TWO LEVERS (S7 B10): the safety toggle and the target's villager card, each the guest's
// own call with the guest's own gates. Neither is a screen; the guest tick pump dispatches them
// (guest_tick_pump.cpp) and declares them with the ported screens' levers (hooks/gui_screen_stubs.h).
//
// PLAYER TWO'S OWN, on the shared machine (local co-op) and only while player two brought a hero: the plain
// henchman keeps the 360's refusals. Each runs the same guest call for hero two, and only inside that call
// do three rows answer for player two:
//   - the safety gate `sub_823E0B50` refuses hero two's component outright (players+0x70/+0x74 against
//     `*(comp33+4)`, `cmplw r10,r11` TU1 0x823E0BB0 / disc 0x823BF578) — the henchman rule; for hero two's
//     lever its own may-toggle byte +0x1A decides (RefiiCoopSafetyGateForHeroTwo). The wheel's own build asks
//     the same gate for its Safety wedge's enable (`sub_826AB1F8` 0x826AB770 / disc `sub_8258E938` 0x8258EEB0,
//     the result `mr r7,r3` into SetItemState slot 6) on the owner's hero — hero two's on player two's wheel
//     (coop_ui_hooks.cpp RefiiCoopWheelHero) — so player two's wedge is lifted the same way
//     (RefiiCoopWheelSafetyGate), else it stands on slide 1 'empty' with no title or picture;
//   - the wedge's title and picture choosers (TU1 `sub_826ACEA8` / `sub_826AD080`, disc `sub_825905E8` /
//     `sub_825907C0`, called only from the wheel build) take no wheel: each asks hero one's safety
//     (players+0x6C). On player two's own wheel they ask hero two's (RefiiCoopWheelSafetyChooser);
//   - the safety getter `Lua_Player_IsSafetyModeEnabled` (TU1 `sub_821EE348` / disc `sub_821EE210`, the
//     wheel's, the Lua native's and combat's one reader) answers hero ONE's comp33+0x19 for hero two's
//     component in local co-op (game+0x11C == 2, `cmpwi cr6,r10,2` TU1 0x821EE3EC / disc 0x821EE2B4) — the
//     henchman follows hero one. The setter `sub_823E0788` stores hero two's own +0x19 regardless, so a hero
//     two who is player two's own hero answers its own state (RefiiCoopSafetyStateForHeroTwo);
//   - the card's raw-Y arm takes player-map key 1's record (`li r4,1` / `bl sub_82264230` TU1 0x823FDAA4 /
//     disc 0x8256D1D4) for the pad's user, the hero standing still, and the hero's comp77 +196 target holder:
//     key 2's for player two's card (RefiiCoopCardKey);
//   - the card's opener states the GUI owner as player one (`li r4,0` before the pause root's vf+32,
//     TU1 0x826CCD08 / disc 0x82583A30): player two (RefiiCoopCardOwner).
// The card's target is the arm's `*(T+4)` and its first gate `*(u8*)T` ("the HUD shows a target", else the
// target must be the one in the hero's comp77 +196 holder).
//
// PLAYER TWO'S OWN Y REACHES THE ARM. Player two's GUI input (vtable 0x820F0694 at G+0x18; player one's is
// 0x82002390 at G+0x14), given the record whose +0x24 is 2 by `lhGui_RegisterPlayer` (TU1 0x82371860 / disc
// 0x82305A78, the store at 0x823718A0 / disc 0x82305AB8), takes the events of its record's user (`cmpw r10,r9`
// TU1 0x829C1C84 / disc 0x82845F4C) into the same raw pass and the same arm, which refuses them at its user gate
// (key 1's +0x28 against the event's, 0x823FDC64..0x823FDC70 / disc 0x8256D394..0x8256D3A0); on a joiner key 1
// is absent and r27 is 0 (0x823FDC5C / disc 0x8256D38C). The arm's entry (rex_lhGuiHud_TargetQueryArm) runs an
// event of player two's user on hero two.
//
// PLAYER ONE'S T+4 is stated by CECTargeted's HUD routine `sub_8218FC60` (disc `sub_8218FC98`), wired to hero
// one: `stw r31,4(r8)` 0x82190058 / disc 0x82190090. No call states player two's, so the wrapper applies that
// routine's gates on hero two (CardTargetTwo): the target is hero two's focus (`sub_82843C40(comp77)`, disc
// `sub_8277A5A0`); the targeted byte is hero two's (+0x22, written for players+0x74's entity by
// `lhECTargeted_SetTargetedByPlayer` 0x8242810C / disc 0x82397EE4; hero one's is +0x21, 0x8218FC8C); the
// lock is `Lua_Targeted_IsTargetLockedByHero` (0x822950B0 / disc 0x82294C68), which reads players+0x6C's hero
// itself: its holder test `sub_824CFCB8(comp77+0xC4, target)` is the arm's own gate on hero two, its
// comp33+0x88 <= 1e-4 (0x82295360 / disc 0x82294F18) is read here; comp33 +0x3B clear and the frame counter
// past comp33+0x40 + 10 (0x8218FE18..0x8218FE3C / disc 0x8218FE50..0x8218FE74); no comp 97 / no comp 217 on
// the target (0x8218FE58 / 0x8218FE6C, disc 0x8218FE90 / 0x8218FEA4); safety on (`bl
// Lua_Player_IsSafetyModeEnabled` 0x8218FFB4 / disc 0x8218FFEC, the guest's getter on hero two's comp33); the
// HUD top box enabled (`lbz byte_83319583` 0x8218FFD8 / disc byte_833194A0 0x82190010).
//
// AN ONLINE JOINER BUILDS NO COMP 26 (the client switch's default arm, `jpt_8238DF3C` / `jpt_8239370C`), so
// the arm's villager gate (`extrwi r9,r10,1,5` of +0x24 0x823FDCD4, else comp 97 0x823FDCE4; disc 0x8256D404 /
// 0x8256D414) refuses every villager there. The host states it instead: the joiner's `cardask` answer
// (coop_villager_use.cpp CardForJoiner) carries whether the host's copy has comp 26, and inside the arm that
// statement stands for the missing component (RefiiCoopCardVillagerStated). A press the host has not answered
// yet asks and refuses; the answer re-runs player two's Y (JoinerCardVillager). Its own guest opens its own card.
#include <cstdint>
#include <cstring>
#include <initializer_list>

#include <rex/logging.h>

#include "core/guest_build.h"
#include "core/refii_mod.h"
#include "hooks/gui_screen_stub_support.h"
#include "hooks/gui_screen_stubs.h"
#include "hooks/ppc_externs.h"
#include "vfs_hooks_private.h"

extern "C" uint8_t* RefiiGuestBase(void);
extern "C" int RefiiCoopGetOwnHero(void);
extern "C" int32_t RefiiCoopIsJoiner(uint8_t* base);
extern "C" int32_t refii_mod_opinion_enter(PPCContext* ctx, uint8_t* base, uint32_t villager, uint32_t hero);
extern "C" void refii_mod_opinion_leave(void);

using namespace refii::vfs::stub;
using refii::mods::LoadF32;
using refii::mods::LoadU32;
using refii::mods::StoreU32;

namespace {

/// Inside a lever run for hero two (the gate / the card's arm and opener).
thread_local bool t_safety_hero_two = false;
/// The wheel's build is about to ask the safety gate for player two's own wheel (consumed by the gate).
thread_local bool t_safety_wheel_two = false;
thread_local bool t_card_player_two = false;
/// Inside player two's card run on an online joiner, for a target the host states is a villager.
thread_local bool t_card_villager_stated = false;
/// The wheel's build is about to ask a Safety-wedge chooser for player two's own wheel (consumed by the chooser).
thread_local bool t_safety_chooser_two = false;

/// Player two's hero, for a lever of player two's on the shared machine; 0 for the henchman or online.
uint32_t LeverHeroTwo(uint8_t* base, uint32_t player) {
  return player == 2u && RefiiCoopGetOwnHero() != 0 && refii_mod_coop_mode(base) == 1 ? refii_mod_player_hero(base, 2)
                                                                                      : 0u;
}

/// Player two's hero for the card: player two's lever hero, or an online joiner's own living hero (never the
/// henchman); 0 otherwise.
uint32_t CardHeroTwo(uint8_t* base) {
  if (const uint32_t two = LeverHeroTwo(base, 2u); two != 0u) {
    return two;
  }
  const uint32_t own =
      RefiiCoopIsJoiner(base) != 0 && RefiiCoopGetOwnHero() != 0 ? refii_mod_player_hero(base, 2) : 0u;
  return Plausible(own) && (base[own + 0x90u] & 0x40u) != 0u ? own : 0u;
}

bool Alive(const uint8_t* base, uint32_t entity) { return Plausible(entity) && (base[entity + 0x90u] & 0x40u) != 0u; }

/// Player two's card target: the gates `sub_8218FC60` applies before stating hero one's T+4, each on hero two
/// (header). 0 with `why` set when one refuses.
uint32_t CardTargetTwo(PPCContext& ctx, uint8_t* base, uint32_t frame, uint32_t two, const char** why) {
  const uint32_t comp77 = refii_mod_component(base, two, 77u);
  const uint32_t target = comp77 != 0u ? Call(ctx, base, frame, 0x82843C40u, {comp77}) : 0u;
  if (!Alive(base, target)) {
    *why = "hero two focuses on nothing";
    return 0u;
  }
  const uint32_t targeted = refii_mod_component(base, target, 23u);
  if (targeted == 0u || base[targeted + 0x22u] == 0u) {
    *why = "not hero two's target (CECTargeted +0x22)";
    return 0u;
  }
  const uint32_t comp33 = refii_mod_component(base, two, 33u);
  if (comp33 == 0u) {
    *why = "hero two has no component 33";
    return 0u;
  }
  if (!(LoadF32(base, comp33 + 0x88u) <= 1.0e-4f)) {
    *why = "not locked (comp33 +0x88)";
    return 0u;
  }
  const uint32_t counter = LoadU32(base, refii::guest::Address(0x83319650u));
  if (base[comp33 + 0x3Bu] != 0u || counter <= LoadU32(base, comp33 + 0x40u) + 10u) {
    *why = "hero two's comp33 +0x3B / +0x40 gate";
    return 0u;
  }
  if (refii_mod_component(base, target, 97u) != 0u || refii_mod_component(base, target, 217u) != 0u) {
    *why = "a dog or a player: no card from the HUD";
    return 0u;
  }
  if ((Call(ctx, base, frame, 0x821EE348u, {comp33}) & 0xFFu) == 0u) {
    *why = "hero two's safety is off";
    return 0u;
  }
  if (base[refii::guest::Address(0x83319583u)] == 0u) {
    *why = "the HUD top box is disabled";
    return 0u;
  }
  return target;
}

}  // namespace

// The HUD's raw-Y arm `sub_823FDA78(T, event)` / disc `sub_8256D1A8`. A Y event (+8 == 14) of player two's user
// (player-map key 2's record +0x28), while player two has a hero of their own here (CardHeroTwo), runs the arm
// on hero two: T a stand-in holding CardTargetTwo's target, key 2's record (RefiiCoopCardKey), player two the
// card's owner (RefiiCoopCardOwner). Any other event is the guest's.
REX_EXTERN(rex_lhGuiHud_TargetQueryArm) {
  REX_FUNC_PROLOGUE();
  const uint32_t event = ctx.r4.u32;
  const bool y = !t_card_player_two && Plausible(event) && base[event + 8u] == 14u;
  const uint32_t game = y ? Game(base) : 0u;
  const uint32_t two = Plausible(game) ? CardHeroTwo(base) : 0u;
  // Stack: the arm's caller's r1 is R. Claim: frame F = (R - 0x600) & ~0xF, data D = F + 0x200; T is D..D+8.
  // Every guest call below runs with r1 = F, so its frames lie under F, below T.
  const Scratch s = Claim(ctx);
  const uint32_t record =
      two != 0u ? Call(ctx, base, s.frame, 0x82264230u, {LoadU32(base, game + 0x9Cu), 2u}) : 0u;
  if (!Plausible(record) || LoadU32(base, record + 0x28u) != LoadU32(base, event + 0x28u)) {
    __imp__rex_lhGuiHud_TargetQueryArm(ctx, base);
    return;
  }
  const bool press = LoadU32(base, event + 0x2Cu) == 13u;
  ctx.r3.u64 = 0u;
  const char* why = nullptr;
  const uint32_t villager = CardTargetTwo(ctx, base, s.frame, two, &why);
  if (villager == 0u) {
    if (press) {
      REXLOG_INFO("Refii HUD: player two's Y — no card: {}", why);
    }
    return;
  }
  const bool joiner = RefiiCoopIsJoiner(base) != 0;
  bool stated = false;
  if (joiner && refii_mod_component(base, villager, 26u) == 0u) {
    const int32_t answer = refii::vfs::JoinerCardVillager(base, villager);
    if (answer <= 0) {
      if (press) {
        REXLOG_INFO("Refii HUD: player two's Y on 0x{:08X} — {}", villager,
                    answer < 0 ? "asked the host whether it is a villager" : "the host states no villager");
      }
      return;
    }
    stated = true;
  }
  // The opinion scope's own guest calls run from r1 = R - 0x200 down past D (`sub_827957E8` and its calls reach
  // R - 0x530), so T is written after it is entered. Its leave makes no guest call.
  const int32_t scoped = joiner ? 0 : refii_mod_opinion_enter(&ctx, base, villager, two);
  const uint32_t target = s.data;
  std::memset(base + target, 0, 8u);
  StoreU32(base, target + 4u, villager);
  t_card_player_two = true;
  t_card_villager_stated = stated;
  const uint32_t opened = Call(ctx, base, s.frame, 0x823FDA78u, {target, event});
  t_card_villager_stated = false;
  t_card_player_two = false;
  if (scoped != 0) {
    refii_mod_opinion_leave();
  }
  ctx.r3.u64 = opened & 0xFFu;
  if (press || (opened & 0xFFu) != 0u) {
    REXLOG_INFO("Refii HUD: player two's Y on 0x{:08X}{} — the card {}", villager,
                stated ? " (a villager by the host's statement)" : "",
                (opened & 0xFFu) != 0u ? "opened" : "refused by the arm's gates");
  }
}

// Before `cmplw r10,r11` in `sub_823E0B50` (r10 the component's entity, r11 hero two).
void RefiiCoopSafetyGateForHeroTwo(PPCRegister& r10, PPCRegister& r11) {
  const bool wheel_two = t_safety_wheel_two;
  t_safety_wheel_two = false;
  if ((t_safety_hero_two || wheel_two) && r10.u32 == r11.u32) {
    r11.u64 = 0u;
  }
}

// Before the wheel build's gate call for its Safety wedge (`mr r3,r11` TU1 0x826AB76C / disc 0x8258EEAC; r30 the
// wheel W, W+24 its owner's player id, `sub_826A9A60` 0x826A9A80): player two's own wheel, while player two's lever
// would act (LeverHeroTwo), asks the gate as that lever does. The gate is the very next call, reached on every path.
void RefiiCoopWheelSafetyGate(PPCRegister& r30) {
  uint8_t* base = RefiiGuestBase();
  t_safety_wheel_two = base != nullptr && r30.u32 >= 0x10000u && r30.u32 < 0xC0000000u &&
                       LoadU32(base, r30.u32 + 24u) == 2u && LeverHeroTwo(base, 2u) != 0u;
}

// Before the wheel build's chooser calls (`mr r3,r30` TU1 0x826AB5F0 / 0x826AB610, disc 0x8258ED30 / 0x8258ED50;
// r30 the wheel W): player two's own wheel, as RefiiCoopWheelSafetyGate. The chooser is the very next call.
void RefiiCoopWheelSafetyTitle(PPCRegister& r30) {
  uint8_t* base = RefiiGuestBase();
  t_safety_chooser_two = base != nullptr && r30.u32 >= 0x10000u && r30.u32 < 0xC0000000u &&
                         LoadU32(base, r30.u32 + 24u) == 2u && LeverHeroTwo(base, 2u) != 0u;
}

// In each chooser after its hero-one load (`addi r3,r11,0x68` / `lwz r11,0x6C(r11)`, at the `cmplwi cr6,r11,0`
// TU1 0x826ACED4 / 0x826AD0AC, disc 0x82590614 / 0x825907EC; r3 = players+0x68, r11 = hero one's reference):
// for player two's own wheel, hero two's slot (players+0x70, reference players+0x74), as the getter loads it.
void RefiiCoopWheelSafetyChooser(PPCRegister& r3, PPCRegister& r11) {
  const bool two = t_safety_chooser_two;
  t_safety_chooser_two = false;
  uint8_t* base = two ? RefiiGuestBase() : nullptr;
  if (base == nullptr) {
    return;
  }
  r3.u64 = r3.u32 + 8u;
  r11.u64 = LoadU32(base, r3.u32 + 4u);
}

// Before `cmpwi cr6,r10,2` in the safety getter (r10 = game+0x11C, 2 local co-op): player two's own hero answers
// its own component, not hero one's.
void RefiiCoopSafetyStateForHeroTwo(PPCRegister& r10) {
  if (r10.u32 == 2u && RefiiCoopGetOwnHero() != 0) {
    r10.u64 = 0u;
  }
}

// Before `bl sub_82264230` in the card's raw-Y arm (r4 the player-map key).
void RefiiCoopCardKey(PPCRegister& r4) {
  if (t_card_player_two && r4.u32 == 1u) {
    r4.u64 = 2u;
  }
}

// Before the pause root's vf+32 in the card's opener (r4 the owner, 0 player one).
void RefiiCoopCardOwner(PPCRegister& r4) {
  if (t_card_player_two) {
    r4.u64 = 1u;
  }
}

// Before `cmplwi cr6,r10,0` after the arm's comp-97 test (TU1 0x823FDCE8 / disc 0x8256D418; r10 the bit, reached only
// when the target has no comp 26): on an online joiner, a target the host states is a villager passes.
void RefiiCoopCardVillagerStated(PPCRegister& r10) {
  if (t_card_villager_stated && t_card_player_two) {
    r10.u64 = 1u;
  }
}

namespace refii::vfs {

bool DispatchSafetyToggle(PPCContext& ctx, uint8_t* base, uint32_t player) {
  // The expression wheel's own branch for its top item 6, `lhGuiExpressionWheel_Accept` TU1
  // 0x826AA344..0x826AA4DC / disc 0x8258DA84..0x8258DC1C: HERO ONE (`sub_8222C1B8(W)` 0x826AA35C,
  // W = `*(*(GAME+0x58)+4)`), alive (0x826AA36C); nothing unless the wheel's owner is player one
  // (r4, 0x826AA390); its component 33; "may toggle" `sub_823E0B50(comp33)` (0x826AA4B0 /
  // 0x823BF518: 0 for hero two's component, else comp33+0x1A); then the safety setter
  // `sub_823E0788(comp33, !sub_821EE348(comp33))` (0x826AA4C4 / 0x826AA4DC; 0x823BF150, 0x821EE210),
  // which does nothing on no change and else stores comp33+0x19, raises tutorial 86 on the way off,
  // pushes the network state and plays SE_SAFETY_ON / SE_SAFETY_OFF. Player two's lever: hero two's
  // component, the gate's henchman rule lifted for the call (RefiiCoopSafetyGateForHeroTwo).
  const Scratch s = Claim(ctx);
  const uint32_t two = LeverHeroTwo(base, player);
  if (player != 1u && two == 0u) {
    REXLOG_INFO("Refii guest-tick pump: SafetyToggle:{} — player two brought no hero here: the 360's refusal", player);
    return true;
  }
  uint32_t hero = two;
  if (hero == 0u) {
    const uint32_t game = Game(base);
    const uint32_t holder = Plausible(game) ? LoadU32(base, game + 0x58u) : 0u;
    const uint32_t world = Plausible(holder) ? LoadU32(base, holder + 4u) : 0u;
    hero = Plausible(world) ? Call(ctx, base, s.frame, 0x8222C1B8u, {LoadU32(base, world)}) : 0u;
  }
  const uint32_t comp33 =
      Plausible(hero) && (base[hero + 0x90u] & 0x40u) != 0u ? refii_mod_component(base, hero, 33u) : 0u;
  t_safety_hero_two = two != 0u;
  const bool may = comp33 != 0u && (Call(ctx, base, s.frame, 0x823E0B50u, {comp33}) & 0xFFu) != 0u;
  t_safety_hero_two = false;
  if (!may) {
    REXLOG_INFO("Refii guest-tick pump: SafetyToggle:{} — {}", player,
                comp33 == 0u ? "no live hero, dropped" : "the guest's gate (sub_823E0B50) refuses it");
    return true;
  }
  const uint32_t on = (Call(ctx, base, s.frame, 0x821EE348u, {comp33}) & 0xFFu) == 0u ? 1u : 0u;
  Call(ctx, base, s.frame, 0x823E0788u, {comp33, on});
  REXLOG_INFO("Refii guest-tick pump: SafetyToggle:{} — safety set {} (sub_823E0788 on comp33 0x{:08X})", player,
              on != 0u ? "ON" : "OFF", comp33);
  return true;
}

bool DispatchTargetQuery(PPCContext& ctx, uint8_t* base, uint32_t player) {
  // The HUD's raw-Y arm, `sub_823FDA78(T, event)` TU1 / disc `sub_8256D1A8`, called by the GUI's raw
  // input router with T = `*(*(G+0x20)+0x70)` (0x8240369C / disc 0x823B48DC). It reads three fields
  // of the event and nothing else (r28 at 0x823FDC68, 0x823FDC74, 0x823FDC90): +0x28 the pad's user,
  // which must be player-map key 1's (`record+0x28`, 0x823FDC64..0x823FDC70); +0x2C 13 press, 14 held
  // or 15 release (0x823FDC78..0x823FDC8C); byte +8 == 14, Y (0x823FDC94). Every other gate is the
  // guest's and reads its own state: the HUD shows a target or the hero's comp77 +196 holder holds
  // it, the target is alive with component 26 or 97, the hero is alive and standing still; then the
  // card's handler and its opener `sub_826CCC88(h, *(T+4))` (0x823FDD8C / disc `sub_825839B0` 0x8256D4BC).
  // The event here is those three fields with the acting player's own user; player two's runs on hero two
  // at the arm's entry (rex_lhGuiHud_TargetQueryArm).
  const Scratch s = Claim(ctx);
  if (player != 1u && CardHeroTwo(base) == 0u) {
    REXLOG_INFO("Refii guest-tick pump: TargetQuery:{} — player two brought no hero here: the 360's refusal", player);
    return true;
  }
  const uint32_t g = Gui(base);
  const uint32_t hud = Plausible(g) ? LoadU32(base, g + 0x20u) : 0u;
  const uint32_t target = Plausible(hud) ? LoadU32(base, hud + 0x70u) : 0u;
  const uint32_t game = Game(base);
  const uint32_t record = Plausible(game) ? Call(ctx, base, s.frame, 0x82264230u,
                                                 {LoadU32(base, game + 0x9Cu), player != 1u ? 2u : 1u})
                                          : 0u;
  if (!Plausible(target) || !Plausible(record)) {
    REXLOG_INFO("Refii guest-tick pump: TargetQuery:{} — {}", player,
                !Plausible(target) ? "no HUD target object, dropped" : "no such player on this machine, dropped");
    return true;
  }
  const uint32_t event = s.data;
  std::memset(base + event, 0, 0x40u);
  base[event + 8u] = 14u;
  StoreU32(base, event + 0x28u, LoadU32(base, record + 0x28u));
  StoreU32(base, event + 0x2Cu, 13u);
  Call(ctx, base, s.frame, 0x823FDA78u, {target, event});
  REXLOG_INFO("Refii guest-tick pump: TargetQuery:{} — sub_823FDA78 ran; the stated screen is now {}", player,
              refii_bridge_stated_screen_now());
  return true;
}

}  // namespace refii::vfs
