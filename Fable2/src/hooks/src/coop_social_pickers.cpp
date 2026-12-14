// Co-op: what villagers say and give, answered for the hero it is about (Fable 2).
//
// As coop_world_pickers.cpp: each site follows a `bl lhEntity_GetModel` (hero one, players+0x68) in code that
// is asking about one hero, and answers hero two only from what the guest states there, only while player two
// brought a hero (RefiiCoopGetOwnHero). Addresses are TU1 / disc; each function's instructions are identical
// on both builds unless a note says otherwise.
//
// THE TITLE A LINE NAMES. `sub_825D6CB0(out, talk, line)` (disc `sub_82448180`), called only by Lua_Talk_Talk
// (0x825D7B60 / 0x825D7D34; disc 0x82449030 / 0x82449204), gives a line key holding "_HTL" the hero's title
// suffix — hero one's comp57 +92 (`bl lhEntity_GetModel` 0x825D6D5C; disc 0x8244822C). Talk.Talk states whom
// the line is for, its entity argument (4th, `bl lhScriptEntityRef_Resolve` / `mr r30,r3` 0x825D7B4C..
// 0x825D7B50; 3rd, `mr r31,r3` 0x825D7D24; 0 when absent, `li r30,0` 0x825D7B10 / `li r31,0` 0x825D7CE4),
// resolved before the call. A line for hero two takes hero two's title; a line for nobody, said while a
// villager serves hero two (the opinion scope, refii_mod_opinion_scope_two), the same.
//
// EXTENDABLE EXPRESSIONS. `sub_82415BE8(book, expression)` and its twin `sub_82415F10` (disc `sub_823E8020` /
// `sub_823E8348`) first ask `sub_824143F8(book)` whether the book is hero one's (`*(book+4)` against
// players+104/+108; `bl` 0x82415BFC / 0x82415F24), and for any other book substitute hero one's comp154 in a
// loop that ends only on hero one's book (`bl lhEntity_GetModel` 0x82415C28, `bl sub_824143F8` again at the
// loop's foot). Their callers state the book: the performer's own (PerformExpressionLoop vf15 / vf16, `mr
// r3,r29` 0x8284F614 / `mr r3,r26` 0x828512B0) and the wheel's (`sub_826ABCD0` 0x826AC13C / 0x826AC14C, the
// wheel owner's book through RefiiCoopWheelHero). Hero two's book answers "a hero's book" at the first test
// (0x82415C00 / 0x82415F28; disc 0x823E8038 / 0x823E8360), so its own entries decide.
//
// A VILLAGER'S REWARD. The reward giver's prompt test `sub_821C7588` (r30 the giver; `bl lhEntity_GetModel`
// 0x821C75F4; disc `sub_821C75E0` 0x821C764C) and its random money reward `sub_825DEFF0` (r28 the giver; `bl`
// 0x825DF2C0; disc `sub_82452800` 0x82452AD0) name no hero: they go to the hero the villager likes more (user
// decision 2026-12-05, Q9) — the love axis of each hero's own opinion set (refii_mod_opinion). The leftovers
// `sub_825DDAF8(giver, message)` (disc `sub_82451308`) give to hero one (`bl` 0x825DDB50) after testing that the
// message's entity `*(r31+4)` is a player (`bl sub_82232778`): that player. The money reward's "work harder"
// test `sub_827DE668` (disc `sub_827A5610`) asks whether hero one's comp69 owns the giver's workplace
// (`*(a1+28)`, then `sub_828D14E8` at its tail): hero two's ownership answers it too.
//
// THE SALE NOTICE. `sub_82603E10` and `sub_82603B28` (disc `sub_8260F448` / `sub_8260F160`) raise
// "HUDSuggestionWorldSaleShortage" on hero one's comp33 (`Lua_Player_AddHUDSuggestionOfType(comp33, &type,
// &"U", 100)` 0x826041FC / 0x82603DBC, `Lua_Player_SetHUDSuggestionOfTypeDuration(comp33, &type, 60.0)`
// 0x82604230 / 0x82603DF0) after starting the sale; neither runs twice. Inside them each of the two calls is
// made once more, unchanged, for hero two's comp33.
//
// THE TITLE BOUGHT. The shop's OnExit runs `sub_8296AF98(comp124)` (from 0x826AE254), which announces
// "NewTitle" with hero one as its subject (`bl lhEntity_GetModel` 0x8296B038 / `mr r6,r3`; disc 0x828E7720):
// the hero who shopped.
//
// THE FAMILY PAGE. lhWorldMap_BuildFamilyList's `sub_827A95E0` (0x8246F7F4) writes the family events from hero
// one (`bl lhEntity_GetModel` 0x827A9790; disc `sub_8281F240` 0x8281F3F0; the two bodies differ only in their
// jump table's address): the map's owner's.

#include <cstdint>

#include <rex/logging.h>
#include <rex/ppc/context.h>
#include <rex/ppc/func.h>

#include "core/guest_build.h"
#include "core/guest_state.h"
#include "core/refii_mod.h"

extern "C" uint8_t* RefiiGuestBase(void);
/// Player two brought a hero (a character from a save) rather than standing as the plain henchman.
extern "C" int RefiiCoopGetOwnHero(void);
/// coop_hero_hooks.cpp: local player two's shop is the one up.
extern "C" int RefiiCoopShoppingPlayerTwo(void);
/// coop_hero_hooks.cpp: the shopper's hero, also inside the host's run of an online joiner's shop step.
void RefiiCoopShopHero(PPCRegister& r3);

extern "C" REX_FUNC(__imp__rex_NPCRewardGiver_WorkplaceOwned);
extern "C" REX_FUNC(__imp__rex_lhWorldSaleShortage_Begin);
extern "C" REX_FUNC(__imp__rex_lhWorldSaleShortage_Notify);
extern "C" REX_FUNC(__imp__rex_Lua_Player_AddHUDSuggestionOfType);
extern "C" REX_FUNC(__imp__rex_Lua_Player_SetHUDSuggestionOfTypeDuration);

namespace {

constexpr uint32_t kPlayer = 33u;
constexpr uint32_t kProperties = 69u;
constexpr int kLove = 0;

bool Plausible(uint32_t at) { return at >= 0x10000u && at < 0xC0000000u; }

/// Player two's hero when player two brought one, else 0.
uint32_t OwnHeroTwo(uint8_t* base) {
  return base != nullptr && RefiiCoopGetOwnHero() != 0 ? refii_mod_player_hero(base, 2) : 0u;
}

/// Hero two when `villager` loves hero two more than hero one (each hero's own opinion set), else 0.
uint32_t LikedMoreHeroTwo(uint8_t* base, uint32_t villager) {
  const uint32_t two = OwnHeroTwo(base);
  float one_axes[5] = {};
  float two_axes[5] = {};
  if (two == 0u || !Plausible(villager) || refii_mod_opinion(base, villager, 1, one_axes) == 0 ||
      refii_mod_opinion(base, villager, 2, two_axes) == 0) {
    return 0u;
  }
  return two_axes[kLove] > one_axes[kLove] ? two : 0u;
}

/// The entity Talk.Talk named as the line's listener, for the `sub_825D6CB0` call it makes next.
thread_local uint32_t t_listener = 0u;
/// Depth of the sale functions on this thread.
thread_local int t_sale = 0;

}  // namespace

// Before `addi r3,r1,…` ahead of `bl sub_825D6CB0` in Lua_Talk_Talk (0x825D7B5C r30 / 0x825D7D30 r31; disc
// 0x8244902C / 0x82449200): the listener Talk.Talk stated.
void RefiiCoopTalkListener(PPCRegister& listener) { t_listener = listener.u32; }

// After `bl lhEntity_GetModel` 0x825D6D5C (disc 0x8244822C): the title of the hero the line is for.
void RefiiCoopTalkTitleHero(PPCRegister& r3) {
  const uint32_t two = OwnHeroTwo(RefiiGuestBase());
  const uint32_t listener = t_listener;
  t_listener = 0u;
  if (two != 0u && (listener == two || (listener == 0u && refii_mod_opinion_scope_two() != 0))) {
    r3.u64 = two;
  }
}

// After `bl sub_824143F8` 0x82415BFC / 0x82415F24 (disc 0x823E8034 / 0x823E835C), r29 the book: hero two's book
// is a hero's book.
void RefiiCoopBookIsHeros(PPCRegister& r3, PPCRegister& r29) {
  uint8_t* base = RefiiGuestBase();
  const uint32_t two = OwnHeroTwo(base);
  if (two != 0u && (r3.u32 & 0xFFu) == 0u && Plausible(r29.u32) && refii::vfs::LoadGuestU32(base, r29.u32 + 4u) == two) {
    r3.u64 = 1u;
  }
}

// After `bl lhEntity_GetModel` in the prompt test 0x821C75F4 (r30) and the money reward 0x825DF2C0 (r28) (disc
// 0x821C764C, 0x82452AD0), the giver component in `giver`: the hero its villager likes more.
void RefiiCoopRewardHero(PPCRegister& r3, PPCRegister& giver) {
  uint8_t* base = RefiiGuestBase();
  if (base == nullptr || !Plausible(giver.u32)) {
    return;
  }
  if (const uint32_t two = LikedMoreHeroTwo(base, refii::vfs::LoadGuestU32(base, giver.u32 + 4u))) {
    r3.u64 = two;
  }
}

// After `bl lhEntity_GetModel` 0x825DDB50 (disc 0x82451360), r31 the message: the player it names.
void RefiiCoopRewardRecipient(PPCRegister& r3, PPCRegister& r31) {
  uint8_t* base = RefiiGuestBase();
  const uint32_t two = OwnHeroTwo(base);
  if (two != 0u && Plausible(r31.u32) && refii::vfs::LoadGuestU32(base, r31.u32 + 4u) == two) {
    r3.u64 = two;
  }
}

// `sub_827DE668(giver)`: the giver's workplace is a hero's when hero two's comp69 owns it, by the guest's own
// test `sub_828D14E8(comp69, workplace)` on the workplace the routine itself dereferences (`*(*(a1+32))`).
REX_EXTERN(rex_NPCRewardGiver_WorkplaceOwned) {
  const uint32_t giver = ctx.r3.u32;
  const PPCContext entry = ctx;
  __imp__rex_NPCRewardGiver_WorkplaceOwned(ctx, base);
  const uint32_t two = OwnHeroTwo(base);
  if ((ctx.r3.u32 & 0xFFu) != 0u || two == 0u || !Plausible(giver)) {
    return;
  }
  const uint32_t holder = refii::vfs::LoadGuestU32(base, giver + 32u);
  const uint32_t workplace = Plausible(holder) ? refii::vfs::LoadGuestU32(base, holder) : 0u;
  const uint32_t props = refii_mod_component(base, two, kProperties);
  if (!Plausible(workplace) || props == 0u || refii_mod_entity_alive(base, workplace) == 0) {
    return;
  }
  PPCContext work = refii::mods::Frame(entry);
  work.r3.u64 = props;
  work.r4.u64 = workplace;
  if (refii::mods::CallGuest(work, base, refii::guest::Address(0x828D14E8u)) && (work.r3.u32 & 0xFFu) != 0u) {
    ctx.r3.u64 = 1u;
  }
}

REX_EXTERN(rex_lhWorldSaleShortage_Begin) {
  ++t_sale;
  __imp__rex_lhWorldSaleShortage_Begin(ctx, base);
  --t_sale;
}

REX_EXTERN(rex_lhWorldSaleShortage_Notify) {
  ++t_sale;
  __imp__rex_lhWorldSaleShortage_Notify(ctx, base);
  --t_sale;
}

namespace {

/// Inside a sale function, a HUD suggestion call made for hero one's comp33 is made again for hero two's.
void AlsoForHeroTwo(PPCContext& ctx, uint8_t* base, void (*call)(PPCContext&, uint8_t*)) {
  const PPCContext entry = ctx;
  call(ctx, base);
  if (t_sale <= 0) {
    return;
  }
  const uint32_t two = OwnHeroTwo(base);
  const uint32_t one = refii_mod_player_hero(base, 1);
  const uint32_t mine = two != 0u ? refii_mod_component(base, two, kPlayer) : 0u;
  if (mine == 0u || one == 0u || entry.r3.u32 != refii_mod_component(base, one, kPlayer)) {
    return;
  }
  PPCContext again = entry;
  again.r3.u64 = mine;
  call(again, base);
}

}  // namespace

REX_EXTERN(rex_Lua_Player_AddHUDSuggestionOfType) {
  AlsoForHeroTwo(ctx, base, __imp__rex_Lua_Player_AddHUDSuggestionOfType);
}

REX_EXTERN(rex_Lua_Player_SetHUDSuggestionOfTypeDuration) {
  AlsoForHeroTwo(ctx, base, __imp__rex_Lua_Player_SetHUDSuggestionOfTypeDuration);
}

// Before `mr r6,r3` 0x8296B03C (disc 0x828E7724): the hero who bought.
void RefiiCoopNewTitleBuyer(PPCRegister& r3) {
  uint8_t* base = RefiiGuestBase();
  const uint32_t two = OwnHeroTwo(base);
  if (two != 0u && RefiiCoopShoppingPlayerTwo() != 0) {
    r3.u64 = two;
    return;
  }
  RefiiCoopShopHero(r3);
}

// After `bl lhEntity_GetModel` 0x827A9790 (disc 0x8281F3F0): the map's owner — hero two while player two's
// menus are the ones open.
void RefiiCoopFamilyPageHero(PPCRegister& r3) {
  uint8_t* base = RefiiGuestBase();
  const uint32_t two = OwnHeroTwo(base);
  if (two != 0u && refii_mod_menu_player(base) == 2) {
    r3.u64 = two;
  }
}
