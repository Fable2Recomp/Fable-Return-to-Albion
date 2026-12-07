// EACH HERO'S QUEST LOG on the guest's tick thread, served by RefiiHostGetQuestLog (the bridge
// picks the log of the hero its resolver names). Nine words per quest of the QuestLog component
// (102): its vector at +0x10..+0x14, stride 12, the quest at +4 — the vector the guest's own
// collector `sub_8251CA50` (disc `sub_825F9410`) copies from (`lwz r31,0x10(r30)`,
// `lwz r11,4(r31)`, `addi r31,r31,0xC` at TU1 0x8251CA6C..0x8251CA94). The fields are plain
// members the save serialiser `sub_825237C8` names; the guest's pages read them in place.
//
// THE OBJECTIVE ENTITY is the guest's getter `sub_82523500` (disc `sub_825FFEC0`), r3 the quest:
// `addi r3,r3,0x54; lwz r11,4(r3); ... lwz r10,0(r11)` — the weak reference's holder and its
// entity, 0 when there is none (TU1 0x8252350C..0x8252351C; disc 0x825FFECC..0x825FFEDC). A
// holder whose entity has gone is released by the getter itself (`bl sub_82193E38`), as the
// world map's minimap page (`sub_829ABFC0` 0x829AD00C) has it released.
#include <cstdint>

#include "core/guest_build.h"
#include "core/guest_state.h"
#include "core/hero_feed.h"
#include "core/refii_mod.h"
#include "vfs_hooks_private.h"

namespace refii::vfs {

uint32_t HeroEntity(uint8_t* base);
uint32_t HeroComponent(uint8_t* base, uint32_t entity, uint32_t id);

namespace {

constexpr uint32_t kObjectiveEntityGet = 0x82523500u;

uint32_t ObjectiveEntity(PPCContext& ctx, uint8_t* base, PPCFunc* getter, uint32_t quest) {
  PPCContext work = ctx;
  work.r1.u32 = (ctx.r1.u32 - 0x100u) & ~0xFu;
  work.r3.u32 = quest;
  work.ctr.u32 = refii::guest::Address(kObjectiveEntityGet);
  return SafeInvokeGuestCall(getter, work, base) ? work.r3.u32 : 0u;
}

/// Rows for one hero; returns the quest count (0 for a torn or absent log).
uint32_t SampleOne(PPCContext& ctx, uint8_t* base, uint32_t hero, uint32_t* words) {
  const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };
  const uint32_t log = HeroComponent(base, hero, 102u);
  if (log == 0u) {
    return 0u;
  }
  const uint32_t begin = LoadGuestU32(base, log + 0x10u);
  const uint32_t end = LoadGuestU32(base, log + 0x14u);
  constexpr uint32_t kStride = 12u;
  if (!plausible(begin) || !plausible(end) || end <= begin || ((end - begin) % kStride) != 0u ||
      (end - begin) / kStride > 512u) {
    return 0u;
  }
  PPCFunc* getter = FindGuestFunction(refii::guest::Address(kObjectiveEntityGet));

  uint32_t found = 0u;
  for (uint32_t at = begin; at < end && found < REFII_QUEST_LOG_MAX; at += kStride) {
    const uint32_t quest = LoadGuestU32(base, at + 4u);
    if (!plausible(quest)) {
      continue;
    }
    uint32_t flags = 0u;
    flags |= LoadGuestU8(base, quest + 12u) != 0u ? 1u : 0u;
    flags |= LoadGuestU8(base, quest + 21u) != 0u ? 2u : 0u;
    flags |= LoadGuestU8(base, quest + 22u) != 0u ? 4u : 0u;
    flags |= LoadGuestU8(base, quest + 77u) != 0u ? 8u : 0u;
    flags |= LoadGuestU8(base, quest + 78u) != 0u ? 16u : 0u;
    // `Primary` and `Active` pick the banner the quest page opens with.
    flags |= LoadGuestU8(base, quest + 20u) != 0u ? 32u : 0u;
    flags |= LoadGuestU8(base, quest + 13u) != 0u ? 64u : 0u;

    uint32_t* row = words + found * REFII_QUEST_LOG_WORDS;
    row[0] = LoadGuestU32(base, quest + 4u);
    row[1] = flags;
    row[2] = LoadGuestU32(base, quest + 28u);  // Rating — the star strip's slide
    row[3] = LoadGuestU32(base, quest + 32u);  // RewardRenown
    row[4] = LoadGuestU32(base, quest + 36u);  // RewardMoney
    row[5] = LoadGuestU32(base, quest + 40u);  // CurrentObjectiveParameter, the `%1`
    row[6] = LoadGuestU32(base, quest + 44u);  // DaysRemaining, raw float bits
    // Task lines: the stride-8 vector at +104/+108; the last entry is the current task.
    const uint32_t tasks_begin = LoadGuestU32(base, quest + 104u);
    const uint32_t tasks_end = LoadGuestU32(base, quest + 108u);
    row[7] = plausible(tasks_begin) && tasks_end > tasks_begin &&
                     ((tasks_end - tasks_begin) % 8u) == 0u && (tasks_end - tasks_begin) <= 0x400u
                 ? (tasks_end - tasks_begin) / 8u
                 : 0u;
    const uint32_t target = getter != nullptr ? ObjectiveEntity(ctx, base, getter, quest) : 0u;
    row[8] = plausible(target) ? target : 0u;
    ++found;
  }
  return found;
}

}  // namespace

/// Once per pump tick: player one's hero, player two's, and the hero the menus act for.
void SampleQuestLog(PPCContext& ctx, uint8_t* base) {
  const uint32_t heroes[REFII_HERO_FEED_SLOTS] = {refii_mod_player_hero(base, 1),
                                                  refii_mod_player_hero(base, 2), HeroEntity(base)};
  static uint32_t words[REFII_QUEST_LOG_MAX * REFII_QUEST_LOG_WORDS];
  for (uint32_t slot = 0; slot < REFII_HERO_FEED_SLOTS; ++slot) {
    const uint32_t hero = heroes[slot];
    bool repeat = false;
    for (uint32_t before = 0; before < slot; ++before) {
      repeat = repeat || heroes[before] == hero;
    }
    if (hero == 0u || repeat) {
      refii_bridge_publish_quest_log(slot, 0u, nullptr, 0u);
      continue;
    }
    refii_bridge_publish_quest_log(slot, hero, words, SampleOne(ctx, base, hero, words));
  }
}

}  // namespace refii::vfs
