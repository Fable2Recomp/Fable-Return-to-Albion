// EACH HERO'S VITALS, answered by the guest's own getters on its tick thread and served by
// RefiiHostGetHeroVitals (the bridge picks the block of the hero its resolver names).
//
// The getters take the component in r3 (both builds identical):
//   money    TU1 0x82EB55A8 `lwz r3,0xC(r3); blr`   disc 0x830418B0
//   health   TU1 0x829495D0 `lfs f1,0x14(r3); blr`  disc 0x824B5498
//   max      TU1 0x82314BD0 `lfs f1,0x1C(r3); blr`  disc 0x82350F48
// The rest of the block is what the guest reads in place, with no getter that answers it:
//   ability levels  c57 +0x110 + 4*id, the abilities screen's own read (TU1 0x829A5190
//                   `addi r6,r31,0x44` / 0x829A519C `lwzx r29,r5,r30`; disc 0x828F60B0 / 0x828F60BC);
//   experience      c164's two float pools. Its getters (TU1 0x8256DA38 / 0x8256DA58, disc
//                   0x8251C068 / 0x8251C088) answer `fctiwz` of the pool, an integer; the block
//                   carries the float the kit and the screens use.
//   stats, health +0x18 and the +0x131/+0x133 bytes: read as before.
#include <cstdint>
#include <cstring>

#include "core/guest_build.h"
#include "core/guest_state.h"
#include "core/hero_feed.h"
#include "core/refii_mod.h"
#include "vfs_hooks_private.h"

namespace refii::vfs {

uint32_t HeroEntity(uint8_t* base);
uint32_t HeroComponent(uint8_t* base, uint32_t entity, uint32_t id);

namespace {

constexpr uint32_t kMoneyGet = 0x82EB55A8u;
constexpr uint32_t kHealthGet = 0x829495D0u;
constexpr uint32_t kHealthMaxGet = 0x82314BD0u;

/// One guest getter on a frame below the caller's; the context it returned in.
bool CallGetter(PPCContext& ctx, uint8_t* base, uint32_t tu1_address, uint32_t r3, PPCContext& out) {
  PPCFunc* fn = FindGuestFunction(refii::guest::Address(tu1_address));
  if (fn == nullptr) {
    return false;
  }
  out = ctx;
  out.r1.u32 = (ctx.r1.u32 - 0x100u) & ~0xFu;
  out.r3.u32 = r3;
  out.ctr.u32 = refii::guest::Address(tu1_address);
  return SafeInvokeGuestCall(fn, out, base);
}

float FloatAt(uint8_t* base, uint32_t at) {
  const uint32_t bits = LoadGuestU32(base, at);
  float value = 0.0f;
  std::memcpy(&value, &bits, sizeof(value));
  return value;
}

void SampleOne(PPCContext& ctx, uint8_t* base, uint32_t hero, uint32_t* words, float* values) {
  const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };
  PPCContext answer;

  // Component ids as each component's registration states them — CECHealth 36, CECStats 57,
  // CECMoney 81, CECExperience 164.
  if (const uint32_t money = HeroComponent(base, hero, 81u)) {
    if (CallGetter(ctx, base, kMoneyGet, money, answer)) {
      words[0] = answer.r3.u32;
    }
  }

  if (const uint32_t health = HeroComponent(base, hero, 36u)) {
    if (CallGetter(ctx, base, kHealthGet, health, answer)) {
      values[0] = static_cast<float>(answer.f1.f64);
    }
    values[1] = FloatAt(base, health + 0x18u);
    if (CallGetter(ctx, base, kHealthMaxGet, health, answer)) {
      values[2] = static_cast<float>(answer.f1.f64);
    }
    uint32_t flags = 0u;
    if (LoadGuestU8(base, health + 0x131u) != 0u) flags |= 1u;
    if (LoadGuestU8(base, health + 0x133u) != 0u) flags |= 2u;
    words[2] = flags;
  }

  if (const uint32_t stats = HeroComponent(base, hero, 57u)) {
    words[1] = LoadGuestU32(base, stats + 0x1Cu);
    values[3] = FloatAt(base, stats + 0x10u);
    values[4] = FloatAt(base, stats + 0x24u);
    values[5] = FloatAt(base, stats + 0x14u);
    values[6] = FloatAt(base, stats + 0x18u);
    values[7] = FloatAt(base, stats + 0x28u);
    values[8] = FloatAt(base, stats + 0x2Cu);
    values[9] = FloatAt(base, stats + 0x40u);
    values[10] = FloatAt(base, stats + 0x44u);
    values[11] = FloatAt(base, stats + 0x48u);
    // Ids 1..14; slot 0 is never a hero ability, and the guest's own loop skips it.
    for (uint32_t id = 1u; id <= 14u; ++id) {
      words[2u + id] = LoadGuestU32(base, stats + 0x110u + 4u * id);
    }
  }

  // Two heap arrays of four floats (General, Strength, Skill, Will), data at +0x10 and +0x20.
  if (const uint32_t experience = HeroComponent(base, hero, 164u)) {
    const uint32_t available = LoadGuestU32(base, experience + 0x10u);
    const uint32_t earned = LoadGuestU32(base, experience + 0x20u);
    for (uint32_t pool = 0; pool < 4u; ++pool) {
      if (plausible(available)) values[12u + pool] = FloatAt(base, available + 4u * pool);
      if (plausible(earned)) values[16u + pool] = FloatAt(base, earned + 4u * pool);
    }
  }
}

}  // namespace

/// Once per pump tick: player one's hero, player two's, and the hero the menus act for.
void SampleHeroVitals(PPCContext& ctx, uint8_t* base) {
  const uint32_t heroes[REFII_HERO_FEED_SLOTS] = {refii_mod_player_hero(base, 1),
                                                  refii_mod_player_hero(base, 2), HeroEntity(base)};
  for (uint32_t slot = 0; slot < REFII_HERO_FEED_SLOTS; ++slot) {
    const uint32_t hero = heroes[slot];
    bool repeat = false;
    for (uint32_t before = 0; before < slot; ++before) {
      repeat = repeat || heroes[before] == hero;
    }
    if (hero == 0u || repeat) {
      refii_bridge_publish_hero_vitals(slot, 0u, nullptr, nullptr);
      continue;
    }
    uint32_t words[REFII_HERO_VITAL_WORDS] = {};
    float values[REFII_HERO_VITAL_VALUES] = {};
    SampleOne(ctx, base, hero, words, values);
    refii_bridge_publish_hero_vitals(slot, hero, words, values);
  }
}

}  // namespace refii::vfs
