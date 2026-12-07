// refii — each hero's vitals and quest log as the guest's own getters answer them on its tick
// thread (hooks/hero_vitals_sample.cpp, hooks/quest_log_sample.cpp), served to the host bridge
// (RefiiHostGetHeroVitals, RefiiHostGetQuestLog). The state is refii_vfs's
// (src/core/hero_feed_state.cpp): the payload publishes through these C entries, the bridge reads.

#pragma once

#include <cstdint>

#ifdef __cplusplus
extern "C" {
#endif

/// Heroes sampled per tick: player one's, player two's, and the hero the menus act for.
#define REFII_HERO_FEED_SLOTS 3u
/// RefiiHostGetHeroVitals' block: 17 words, 20 floats.
#define REFII_HERO_VITAL_WORDS 17u
#define REFII_HERO_VITAL_VALUES 20u
/// RefiiHostGetQuestLog's row: 9 words per quest, at most 256 quests.
#define REFII_QUEST_LOG_WORDS 9u
#define REFII_QUEST_LOG_MAX 256u

/// One slot's block for `hero` (0 empties the slot).
void refii_bridge_publish_hero_vitals(uint32_t slot, uint32_t hero, const uint32_t* words,
                                      const float* values);
/// Copies the block published for `hero`; 1 when one was, else 0 and nothing written.
uint32_t refii_bridge_hero_vitals_snapshot(uint32_t hero, uint32_t* words, uint32_t word_capacity,
                                           float* values, uint32_t value_capacity);

/// One slot's quest rows for `hero` (0 empties the slot): `quests` rows of REFII_QUEST_LOG_WORDS.
void refii_bridge_publish_quest_log(uint32_t slot, uint32_t hero, const uint32_t* words,
                                    uint32_t quests);
/// Copies as many whole rows as fit of the log published for `hero`; returns its row count.
uint32_t refii_bridge_quest_log_snapshot(uint32_t hero, uint32_t* words, uint32_t word_capacity);

#ifdef __cplusplus
}
#endif
