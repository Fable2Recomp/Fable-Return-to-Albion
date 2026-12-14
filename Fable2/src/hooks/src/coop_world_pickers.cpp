// Co-op: the world's own questions about "the hero", answered for the hero they are about (Fable 2).
//
// Each site below is the shipped idiom `lwz r3,0(*(*(game+0x58)+4))` / `bl lhEntity_GetModel` — hero one,
// players+0x68 — in code that is really asking about one particular hero. The midasm sits on the instruction
// after the `bl` (r3 = hero one) and answers hero two only when what the guest states at that call names hero
// two. Only while player two brought a hero (RefiiCoopGetOwnHero): the plain henchman keeps every shipped read.
// Addresses are TU1 / disc; each function's instructions are identical on both builds.
//
// A BUILDING'S OWNER. CECBuilding vf12 (0x8282A0E0 / 0x8274C418) is the building's activation: the entity
// activation `sub_8238D7A0` calls every component's slot 12 (`lwz r10,0x30(r11)` / `bctrl` 0x8238D7E8, from
// the create at 0x8238B99C). It asks three times whether the hero owns this building — `bl lhEntity_GetModel`
// 0x8282A124 / 0x8282A2C8 / 0x8282A74C (disc 0x8274C45C / 0x8274C600 / 0x8274CA84), each followed by the
// hero's comp69 and the owned test `sub_828D14E8(comp69, *(building+4))` (0x8282A270 / 0x8282A414 /
// 0x8282A898): the "hero's home" byte +84, the random condition drift of a building nobody owns, and its
// condition reset. The employ routine `sub_8294AD98` (0x82983668; r28 the workplace, `bl lhEntity_GetModel`
// 0x8294ADD4 / 0x829836A4) asks the same of `*(r28+4)` before `sub_828D3BD8(comp69, building, 0, 1)`. Each
// is answered by the hero whose comp69 owns the building, by the guest's own test, made at the function's
// entry where the building is stated (RefiiCoopOwnerHero).
//
// A CRIME'S CRIMINAL. `sub_827CD500` counts tracked stat 0x45 and the Desperado title on hero one only when
// its second argument is hero one: `mr r17,r4` 0x827CD520, `bl lhEntity_GetModel` 0x827CD81C, `cmplw
// r17,r3` / `bne` 0x827CD84C..0x827CD850, `li r4,0x45` / `bl CECStats_ModifyTrackedStat` 0x827CD960..
// 0x827CD968 (disc `sub_82852DE8`: 0x82852E08, 0x82853104, 0x82853134). Its argument is the criminal: its
// only caller `sub_827CE5B8` passes its own second argument (`mr r24,r4` 0x827CE5E0 → `mr r4,r24`
// 0x827CEAB8; disc `sub_82853EA0` 0x82853EC8 → 0x828543A0), whose callers are both in CECCrime_Add
// (0x827C9C10) with `mr r4,r28` (0x827CA774 / 0x827CAAC0), r28 the perpetrator argument (`mr r28,r4`
// 0x827C9C34), replaced by a dead riser's caster (`bl Lua_DeadRiser_GetCastingEntity` 0x827C9D90 / `mr
// r28,r3` 0x827C9D94) and accepted only as a player (`bl sub_82232778` 0x827C9DB0: players+104 or +112);
// disc 0x8284F51C, 0x8284F678 / 0x8284F67C, 0x8285005C / 0x828503A8. So r17 is the criminal hero.
//
// A CHEST'S OPENER. `sub_825949E0` (from Lua_Chest_Open 0x825941F8, r29 the chest component) counts the
// chest on the hero's world-map record (comp250) once (+15): `bl lhEntity_GetModel` 0x82594A14 (disc
// `sub_8253DF30` 0x8253DF64). The opener is the user the use routine ran the chest's script for
// (RefiiModPlayerWhoUsed: CECOnActionUse_Use's stated user).
//
// A PROXIMITY FLIT SWITCH. CECFlitSwitch vf14 (the per-tick update, 0x822D3980 / 0x822D40B8) in mode 1
// (`lwz r11,0x74(r31)` / `cmpwi r11,1` 0x822D3C48) measures hero one (`bl lhEntity_GetModel` 0x822D3C68 /
// `mr r29,r3`) against the switch's radius (`lfs f0,0x4C(r31)` / `fcmpu` / `bgt` 0x822D3CD8..0x822D3CFC;
// disc 0x822D43A0). The hero measured is the nearer of the two.
//
// THE DOG'S TRIGGERS. CECDogTrigger vf12 (activation, 0x82928600 / 0x829424D8) binds the trigger to hero one:
// `bl lhEntity_GetModel` 0x82928758 → `mr r4,r3` → `Lua_Trigger_SetToTriggerOnSpecificEntity(comp92, hero)`
// 0x82928790 (disc 0x82942630). That setter ADDS the entity to the trigger's list (+36..+44, a find then a
// push, 0x828DA3E8), so the activation is run once more for hero two (RefiiCoopDogTriggerBinds). Its hit
// handler `sub_829289C8` (r30 the entrant; disc `sub_829428A0`) acts only for hero one (`bl
// lhEntity_GetModel` 0x82928A24 / `cmplw r30,r3` 0x82928A28) and then leads with the global dog (`bl
// sub_82363D38` 0x82928A44, players+0xC0): hero two entering answers hero two and hero two's own dog.
//
// THE GROUP'S REGROUP POINT. CECCombat vf11 (init, 0x8277A380 / 0x82794AF8) and vf14 (update, 0x8277A5B8 /
// 0x82794D30), while +133 is set, store hero one's position at comp+0x20 (`bl lhEntity_GetModel` 0x8277A3C4 /
// 0x8277A5F0, its placement vf+0x40, `stvx128 v0,r31,r8` with r8 = 0x20). The hero is the nearer one (user
// decision 2026-12-05, Q10).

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
/// The player of the newest use of `thing` (mod_events.cpp, CECOnActionUse_Use's stated user), or 0.
extern "C" int32_t RefiiModPlayerWhoUsed(uint8_t* base, uint32_t thing);
extern "C" uint32_t RefiiCoopPlayerDog(uint8_t* base, int player);

extern "C" REX_FUNC(__imp__rex_CECBuilding_OnActivate);
extern "C" REX_FUNC(__imp__rex_lhWorkplace_Employ);
extern "C" REX_FUNC(__imp__rex_CECFlitSwitch_Update);
extern "C" REX_FUNC(__imp__rex_CECDogTrigger_OnActivate);
extern "C" REX_FUNC(__imp__rex_CECCombat_Init);
extern "C" REX_FUNC(__imp__rex_CECCombat_Update);

namespace {

constexpr uint32_t kProperties = 69u;
constexpr uint32_t kWorldMapRecord = 250u;

bool Plausible(uint32_t at) { return at >= 0x10000u && at < 0xC0000000u; }

/// Player two's hero when player two brought one, else 0.
uint32_t OwnHeroTwo(uint8_t* base) {
  return base != nullptr && RefiiCoopGetOwnHero() != 0 ? refii_mod_player_hero(base, 2) : 0u;
}

/// Hero two when its comp69 owns `building`: the guest's own test `sub_828D14E8(comp69, building)` (disc
/// `sub_828B0B38`). Else 0.
uint32_t HeroTwoOwns(PPCContext& ctx, uint8_t* base, uint32_t building) {
  const uint32_t two = OwnHeroTwo(base);
  const uint32_t props = two != 0u ? refii_mod_component(base, two, kProperties) : 0u;
  if (props == 0u || !Plausible(building)) {
    return 0u;
  }
  PPCContext work = refii::mods::Frame(ctx);
  work.r3.u64 = props;
  work.r4.u64 = building;
  return refii::mods::CallGuest(work, base, refii::guest::Address(0x828D14E8u)) && (work.r3.u32 & 0xFFu) != 0u
             ? two
             : 0u;
}

float DistanceSquared(const float* a, const float* b) {
  const float x = a[0] - b[0];
  const float y = a[1] - b[1];
  const float z = a[2] - b[2];
  return x * x + y * y + z * z;
}

/// Hero two when it stands nearer `entity` than hero one (each by its placement), else 0.
uint32_t NearerHeroTwo(PPCContext& ctx, uint8_t* base, uint32_t entity) {
  const uint32_t two = OwnHeroTwo(base);
  const uint32_t one = base != nullptr ? refii_mod_player_hero(base, 1) : 0u;
  if (two == 0u || one == 0u || !Plausible(entity) || refii_mod_entity_alive(base, two) == 0) {
    return 0u;
  }
  float at[3], a[3], b[3];
  if (refii_mod_entity_position(&ctx, base, entity, at) == 0 || refii_mod_entity_position(&ctx, base, two, b) == 0) {
    return 0u;
  }
  if (refii_mod_entity_alive(base, one) == 0 || refii_mod_entity_position(&ctx, base, one, a) == 0) {
    return two;
  }
  return DistanceSquared(b, at) < DistanceSquared(a, at) ? two : 0u;
}

/// The hero the running building activation or employ is about (0: the guest's hero one).
thread_local uint32_t t_owner_hero = 0u;
/// The nearer hero for the running flit switch update.
thread_local uint32_t t_flit_hero = 0u;
/// The hero the running dog trigger activation binds (0: the guest's hero one).
thread_local uint32_t t_dog_bind_hero = 0u;
/// The nearer hero for the running combat init or update.
thread_local uint32_t t_regroup_hero = 0u;

/// Runs `body` with `slot` holding `answer` for its duration.
void Scoped(uint32_t& slot, uint32_t answer, PPCContext& ctx, uint8_t* base, void (*body)(PPCContext&, uint8_t*)) {
  const uint32_t previous = slot;
  slot = answer;
  body(ctx, base);
  slot = previous;
}

}  // namespace

// CECBuilding vf12 (r3 the component): the building `*(r3+4)` is the one its three hero reads ask about.
REX_EXTERN(rex_CECBuilding_OnActivate) {
  const uint32_t building = Plausible(ctx.r3.u32) ? refii::vfs::LoadGuestU32(base, ctx.r3.u32 + 4u) : 0u;
  Scoped(t_owner_hero, HeroTwoOwns(ctx, base, building), ctx, base, __imp__rex_CECBuilding_OnActivate);
}

// The employ routine (r3 the workplace): its building `*(r3+4)`.
REX_EXTERN(rex_lhWorkplace_Employ) {
  const uint32_t building = Plausible(ctx.r3.u32) ? refii::vfs::LoadGuestU32(base, ctx.r3.u32 + 4u) : 0u;
  Scoped(t_owner_hero, HeroTwoOwns(ctx, base, building), ctx, base, __imp__rex_lhWorkplace_Employ);
}

// After `bl lhEntity_GetModel` in the two functions above (0x8282A128, 0x8282A2CC, 0x8282A750, 0x8294ADD8;
// disc 0x8274C460, 0x8274C604, 0x8274CA88, 0x829836A8): the owner hero.
void RefiiCoopOwnerHero(PPCRegister& r3) {
  if (t_owner_hero != 0u) {
    r3.u64 = t_owner_hero;
  }
}

// After `bl lhEntity_GetModel` 0x827CD81C (disc 0x82853104), r17 the criminal: a crime of hero two's counts on
// hero two.
void RefiiCoopCriminalHero(PPCRegister& r3, PPCRegister& r17) {
  const uint32_t two = OwnHeroTwo(RefiiGuestBase());
  if (two != 0u && r17.u32 == two) {
    r3.u64 = two;
  }
}

// After `bl lhEntity_GetModel` 0x82594A14 (disc 0x8253DF64), r29 the chest component: the chest counts on the
// map of the player whose use opened it, when that hero keeps a map record.
void RefiiCoopChestOpener(PPCRegister& r3, PPCRegister& r29) {
  uint8_t* base = RefiiGuestBase();
  const uint32_t two = OwnHeroTwo(base);
  if (two == 0u || !Plausible(r29.u32) || refii_mod_component(base, two, kWorldMapRecord) == 0u) {
    return;
  }
  if (RefiiModPlayerWhoUsed(base, refii::vfs::LoadGuestU32(base, r29.u32 + 4u)) == 2) {
    r3.u64 = two;
  }
}

// CECFlitSwitch vf14 (r3 the switch): in proximity mode (+0x74 == 1) the nearer hero to the switch's entity.
REX_EXTERN(rex_CECFlitSwitch_Update) {
  const uint32_t sw = ctx.r3.u32;
  const bool proximity = Plausible(sw) && refii::vfs::LoadGuestU32(base, sw + 0x74u) == 1u;
  const uint32_t nearer = proximity ? NearerHeroTwo(ctx, base, refii::vfs::LoadGuestU32(base, sw + 4u)) : 0u;
  Scoped(t_flit_hero, nearer, ctx, base, __imp__rex_CECFlitSwitch_Update);
}

// Before `mr r29,r3` 0x822D3C6C (disc 0x822D43A4): the hero the switch measures.
void RefiiCoopFlitHero(PPCRegister& r3) {
  if (t_flit_hero != 0u) {
    r3.u64 = t_flit_hero;
  }
}

// CECDogTrigger vf12 (r3 the component): the shipped binding of hero one, then the same binding of hero two.
REX_EXTERN(rex_CECDogTrigger_OnActivate) {
  const PPCContext entry = ctx;
  __imp__rex_CECDogTrigger_OnActivate(ctx, base);
  const uint32_t two = OwnHeroTwo(base);
  if (two == 0u || refii_mod_entity_alive(base, two) == 0) {
    return;
  }
  PPCContext again = entry;
  Scoped(t_dog_bind_hero, two, again, base, __imp__rex_CECDogTrigger_OnActivate);
}

// Before `mr r4,r3` 0x8292875C (disc 0x82942634): the hero the trigger is set to fire on.
void RefiiCoopDogTriggerBinds(PPCRegister& r3) {
  if (t_dog_bind_hero != 0u) {
    r3.u64 = t_dog_bind_hero;
  }
}

// Before `cmplw r30,r3` 0x82928A28 (disc 0x82942900), r30 the entrant: hero two entering is the hero.
void RefiiCoopDogTriggerEntrant(PPCRegister& r3, PPCRegister& r30) {
  const uint32_t two = OwnHeroTwo(RefiiGuestBase());
  if (two != 0u && r30.u32 == two) {
    r3.u64 = two;
  }
}

// After `bl sub_82363D38` 0x82928A44 (disc `bl sub_8235F3D8` 0x8294291C), r30 the entrant: hero two's own dog
// leads hero two (0: hero two has none, and no dog acts).
void RefiiCoopDogTriggerDog(PPCRegister& r3, PPCRegister& r30) {
  uint8_t* base = RefiiGuestBase();
  const uint32_t two = OwnHeroTwo(base);
  if (two != 0u && r30.u32 == two) {
    r3.u64 = RefiiCoopPlayerDog(base, 2);
  }
}

// CECCombat vf11 / vf14 (r3 the component): while +133 is set, the nearer hero to the component's entity.
namespace {
uint32_t RegroupHero(PPCContext& ctx, uint8_t* base) {
  const uint32_t comp = ctx.r3.u32;
  return Plausible(comp) && refii::vfs::LoadGuestU8(base, comp + 133u) != 0u
             ? NearerHeroTwo(ctx, base, refii::vfs::LoadGuestU32(base, comp + 4u))
             : 0u;
}
}  // namespace

REX_EXTERN(rex_CECCombat_Init) { Scoped(t_regroup_hero, RegroupHero(ctx, base), ctx, base, __imp__rex_CECCombat_Init); }

REX_EXTERN(rex_CECCombat_Update) {
  Scoped(t_regroup_hero, RegroupHero(ctx, base), ctx, base, __imp__rex_CECCombat_Update);
}

// After `bl lhEntity_GetModel` 0x8277A3C4 / 0x8277A5F0 (disc 0x82794B3C / 0x82794D68): the hero whose position
// the group keeps.
void RefiiCoopRegroupHero(PPCRegister& r3) {
  if (t_regroup_hero != 0u) {
    r3.u64 = t_regroup_hero;
  }
}
