// PLAYER TWO'S TARGETED READOUT, from the guest's own driver run for hero two.
//
// The guest keeps one readout, the local hero's: `sub_822939B0` calls the driver `sub_82176808(block)` (disc
// `sub_821765D0`) on `*(GUI+0x70)` (0x82293C6C / 0x82293C70). The driver's only input is the block's target,
// `+4` (0x82176828 `lwz r11,4(r24)`; disc 0x821765F0); it decides alive and citizen (+144, +36, +48), the
// gift (component 131, behind the gate `*(*(*(game+88)+4)+104)` +73 / +75), the give button
// (`Lua_NPCRewardGiver_IsReadyToGiveReward` 0x82176C64), the opinion (component 47 +44 + 4·axis, 0x82176E30),
// divorce (`sub_822684A8` 0x82176E58) and marry (`DoesPlayerFitGenderPreference` 0x82176E88), the last two
// for `*(players+108)`, and publishes the record through `sub_823FD410(r3 block, r4 record, f1 opinion)` at
// 0x82176F38 (disc `sub_8256CB40` at 0x82176D00) — record +0 entity, +4 name, +8 occupation, +0xC gift on,
// +0x10 gift, +0x14 button, +0x18 slide set (axis + 1), +0x1C / +0x20 divorce, +0x24 / +0x28 marry.
//
// Here hero two's update keeps a block of its own, sets its target to hero two's focus target (`GetFocusTarget`
// `sub_82843C40(component 77)`, disc `sub_8277A5A0`) and runs the driver inside player two's opinion scope
// (mod_events.cpp WithPlayerTwoOpinion), which lends `players+108` to hero two and puts their own set in the
// villager's component 47. `+8` is cleared first, so the driver never takes its opinion-only exit
// `sub_823FD330` (0x82176F74, which writes the shared meter), and `+0` stays 0, so its hide `sub_823FD9B0`
// is a no-op (`0x823FD9C4 lbz r11,0(r3)`). The publish of OUR block is answered here and the guest's
// publisher is not run (it writes player one's registry and sends message 221): the title is built as
// the publisher builds it (`sub_821F0240(tmp, record+8)`, `sub_823C87B0(&title, *record, tmp)`), and the
// record copy's two strings are released as its tail releases them (`lhCharString_Dtor(record+8)`,
// `LHString` dtor on record+4). A henchman (no hero of their own) gets the default henchman's opinion
// (every axis at the opinion constructor's 0) and no marry or divorce row.
#include <cstdint>
#include <cstring>
#include <string>

#include "core/guest_build.h"
#include "core/payload_bridge_fable2.h"
#include "core/refii_mod.h"
#include "vfs_hooks_private.h"

extern "C" int RefiiCoopGetOwnHero(void);

namespace refii::vfs {

uint32_t HeroComponent(uint8_t* base, uint32_t entity, uint32_t id);
std::string ReadStatedWideLhString(uint8_t* base, uint32_t handle);
bool WithPlayerTwoOpinion(PPCContext& ctx, uint8_t* base, uint32_t comp, uint32_t hero,
                          void (*fn)(PPCContext&, uint8_t*, void*), void* arg);

namespace {

constexpr uint32_t kAlloc = 0x8221F258u;
constexpr uint32_t kFocusTarget = 0x82843C40u;
constexpr uint32_t kDriver = 0x82176808u;
constexpr uint32_t kCharStringCopy = 0x821F0240u;
constexpr uint32_t kTargetedTitle = 0x823C87B0u;
constexpr uint32_t kCharStringDtor = 0x82214DD8u;
constexpr uint32_t kStringDtor = 0x821C67F8u;
constexpr uint32_t kBlockBytes = 0x38u;

bool Plausible(uint32_t at) { return at >= 0x10000u && at < 0xC0000000u; }

uint32_t Call(PPCContext& ctx, uint8_t* base, uint32_t frame, uint32_t tu1_address, uint32_t r3, uint32_t r4 = 0u,
              uint32_t r5 = 0u) {
  PPCFunc* fn = FindGuestFunction(refii::guest::Address(tu1_address));
  if (fn == nullptr) {
    return 0u;
  }
  PPCContext work = ctx;
  work.r1.u32 = frame;
  work.r3.u32 = r3;
  work.r4.u32 = r4;
  work.r5.u32 = r5;
  work.ctr.u32 = refii::guest::Address(tu1_address);
  return SafeInvokeGuestCall(fn, work, base) ? work.r3.u32 : 0u;
}

uint32_t Bits(float value) {
  uint32_t out = 0u;
  std::memcpy(&out, &value, sizeof(out));
  return out;
}

uint32_t g_block = 0u;      // guest thread only
bool g_published = false;   // the driver published our block in this run
bool g_hero_two = false;    // player two is a hero of their own (the opinion scope entered)

void RunDriver(PPCContext& ctx, uint8_t* base, void*) {
  Call(ctx, base, (ctx.r1.u32 - 0x200u) & ~0xFu, kDriver, g_block);
}

}  // namespace

/// From hero two's player update while player two's HUD is stated (p2_hud_stated.cpp): player two's readout
/// for `hero` (hero two), or none.
void DrivePlayerTwoTargeted(PPCContext& ctx, uint8_t* base, uint32_t hero) {
  const uint32_t frame = (ctx.r1.u32 - 0x200u) & ~0xFu;
  if (g_block == 0u) {
    const uint32_t block = Call(ctx, base, frame, kAlloc, kBlockBytes);
    if (!Plausible(block)) {
      refii_bridge_player_two_targeted_state(0, nullptr, nullptr);
      return;
    }
    for (uint32_t at = 0; at < kBlockBytes; at += 4u) {
      StoreGuestU32(base, block + at, 0u);
    }
    g_block = block;
  }

  const uint32_t targeting = hero != 0u ? HeroComponent(base, hero, 77u) : 0u;
  const uint32_t target = targeting != 0u ? Call(ctx, base, frame, kFocusTarget, targeting) : 0u;
  StoreGuestU32(base, g_block, 0u);
  StoreGuestU32(base, g_block + 4u, target);
  StoreGuestU32(base, g_block + 8u, 0u);
  g_published = false;
  g_hero_two = false;
  if (target != 0u) {
    g_hero_two = WithPlayerTwoOpinion(ctx, base, HeroComponent(base, target, 47u), hero, RunDriver, nullptr);
  }
  if (!g_published) {
    refii_bridge_player_two_targeted_state(1, nullptr, "");
  }
}

/// The readout publisher's call, `sub_823FD410(r3 block, r4 record, f1 opinion)`: true when it is player
/// two's block, answered here; the caller then does not run the guest's publisher.
bool PlayerTwoTargetedPublish(PPCContext& ctx, uint8_t* base) {
  if (g_block == 0u || ctx.r3.u32 != g_block) {
    return false;
  }
  const uint32_t record = ctx.r4.u32;
  const uint32_t frame = (ctx.r1.u32 - 0x200u) & ~0xFu;
  const uint32_t entity = LoadGuestU32(base, record);
  const auto f32 = [base](uint32_t at) {
    const uint32_t bits = LoadGuestU32(base, at);
    float value = 0.0f;
    std::memcpy(&value, &bits, sizeof(value));
    return value;
  };
  const uint32_t axis_set = LoadGuestU32(base, record + 0x18u);
  uint32_t words[12] = {};
  words[0] = Plausible(entity) && (LoadGuestU8(base, entity + 144u) & 0x40u) != 0u ? 1u : 0u;
  words[1] = entity;
  words[2] = entity;
  words[3] = LoadGuestU8(base, record + 0x0Cu);
  words[4] = Bits(f32(record + 0x10u));
  words[5] = LoadGuestU8(base, record + 0x14u);
  words[6] = axis_set;
  if (g_hero_two) {
    words[7] = LoadGuestU8(base, record + 0x1Cu);
    words[8] = Bits(f32(record + 0x20u));
    words[9] = LoadGuestU8(base, record + 0x24u);
    words[10] = Bits(f32(record + 0x28u));
    words[11] = Bits(static_cast<float>(ctx.f1.f64));
  } else {
    // The opinion constructor's 0 on the axis, on the driver's scale (axis 1 reads inverted).
    words[11] = Bits(0.5f);
  }

  std::string title;
  if (words[0] != 0u) {
    const uint32_t occupation = frame + 0x60u;
    const uint32_t text = frame + 0x64u;
    StoreGuestU32(base, occupation, 0u);
    StoreGuestU32(base, text, 0u);
    Call(ctx, base, frame, kCharStringCopy, occupation, record + 8u);
    Call(ctx, base, frame, kTargetedTitle, text, entity, occupation);
    title = ReadStatedWideLhString(base, text);
    Call(ctx, base, frame, kStringDtor, text);
  }
  Call(ctx, base, frame, kCharStringDtor, record + 8u);
  Call(ctx, base, frame, kStringDtor, record + 4u);

  refii_bridge_player_two_targeted_state(1, words, title.c_str());
  g_published = true;
  return true;
}

}  // namespace refii::vfs
