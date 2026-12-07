// refii — each hero's vitals and quest log, published by the payload's pump on the guest tick
// thread and read by the host bridge on Godot's. In refii_vfs for guest_tick_pump_state.cpp's
// reason: the two ends live in different libraries.

#include "core/hero_feed.h"

#include <algorithm>
#include <array>
#include <cstring>
#include <mutex>
#include <vector>

namespace {

struct VitalsSlot {
  uint32_t hero = 0u;
  std::array<uint32_t, REFII_HERO_VITAL_WORDS> words{};
  std::array<float, REFII_HERO_VITAL_VALUES> values{};
};

struct QuestLogSlot {
  uint32_t hero = 0u;
  std::vector<uint32_t> words;
};

std::mutex g_vitals_mutex;
std::array<VitalsSlot, REFII_HERO_FEED_SLOTS> g_vitals;

std::mutex g_quest_log_mutex;
std::array<QuestLogSlot, REFII_HERO_FEED_SLOTS> g_quest_logs;

}  // namespace

extern "C" void refii_bridge_publish_hero_vitals(uint32_t slot, uint32_t hero, const uint32_t* words,
                                                 const float* values) {
  if (slot >= REFII_HERO_FEED_SLOTS) {
    return;
  }
  std::lock_guard lock(g_vitals_mutex);
  VitalsSlot& held = g_vitals[slot];
  held.hero = words != nullptr && values != nullptr ? hero : 0u;
  if (held.hero != 0u) {
    std::memcpy(held.words.data(), words, sizeof(uint32_t) * REFII_HERO_VITAL_WORDS);
    std::memcpy(held.values.data(), values, sizeof(float) * REFII_HERO_VITAL_VALUES);
  }
}

extern "C" uint32_t refii_bridge_hero_vitals_snapshot(uint32_t hero, uint32_t* words,
                                                      uint32_t word_capacity, float* values,
                                                      uint32_t value_capacity) {
  if (hero == 0u) {
    return 0u;
  }
  std::lock_guard lock(g_vitals_mutex);
  for (const VitalsSlot& held : g_vitals) {
    if (held.hero != hero) {
      continue;
    }
    if (words != nullptr) {
      std::memcpy(words, held.words.data(),
                  sizeof(uint32_t) * std::min<uint32_t>(word_capacity, REFII_HERO_VITAL_WORDS));
    }
    if (values != nullptr) {
      std::memcpy(values, held.values.data(),
                  sizeof(float) * std::min<uint32_t>(value_capacity, REFII_HERO_VITAL_VALUES));
    }
    return 1u;
  }
  return 0u;
}

extern "C" void refii_bridge_publish_quest_log(uint32_t slot, uint32_t hero, const uint32_t* words,
                                               uint32_t quests) {
  if (slot >= REFII_HERO_FEED_SLOTS) {
    return;
  }
  const uint32_t rows = words != nullptr ? std::min<uint32_t>(quests, REFII_QUEST_LOG_MAX) : 0u;
  std::lock_guard lock(g_quest_log_mutex);
  QuestLogSlot& held = g_quest_logs[slot];
  held.hero = hero;
  held.words.assign(words, words + static_cast<size_t>(rows) * REFII_QUEST_LOG_WORDS);
}

extern "C" uint32_t refii_bridge_quest_log_snapshot(uint32_t hero, uint32_t* words,
                                                    uint32_t word_capacity) {
  if (hero == 0u) {
    return 0u;
  }
  std::lock_guard lock(g_quest_log_mutex);
  for (const QuestLogSlot& held : g_quest_logs) {
    if (held.hero != hero) {
      continue;
    }
    const uint32_t rows = static_cast<uint32_t>(held.words.size() / REFII_QUEST_LOG_WORDS);
    if (words != nullptr) {
      const uint32_t fits = std::min(rows, word_capacity / REFII_QUEST_LOG_WORDS);
      std::memcpy(words, held.words.data(), sizeof(uint32_t) * fits * REFII_QUEST_LOG_WORDS);
    }
    return rows;
  }
  return 0u;
}
