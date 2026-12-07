// refii — the world icons and choice records a title states (core/payload_bridge.h): each icon as
// its own Init, Update and ring tick leave it, until the registry erases it or it is destroyed;
// each choice record from its creation to its deleter.
//
// DRAWN IS AN UPDATE OF THE GUEST'S LATEST STEP. Both titles draw an icon only inside an Update the
// registry's tick gives it with `visible` set (Fable 3 CWorldIcon3D's vt+64 at 0x822261B0; Fable 2's
// lhWorldIcon_Update draws at TU1 0x82242040), and both ticks give no Update at all while a GUI is up
// (Fable 3 sub_82613890 re-tests sub_821F7F98 at 0x826138C0; Fable 2 lhPromptManager_Update tests
// lhGameFlow_IsGuiActive at TU1 0x821C5BE8). So an icon is read back as visible only when an Update
// with `visible` set ran in the step the title last stated or the one before it: the title's pump
// states each step before that step's tick runs, so the one before covers the stretch of a step
// ahead of its tick. A latched `visible` outliving the Updates is not the guest's drawing.
//
// AN ICON PLACED ON THE GUEST'S SCREEN keeps its last placement beside the entry, untouched by the
// icon's restatements: the offset is the placed point minus the anchor projection stated before it in
// the same pass, and a placement with no projection since the last one pairs with nothing.
//
// It crosses from a title's hooks (the payload, on the guest's game thread) to its host bridge
// (on Godot's), which live in different modules; this is the one table both link. A statement
// replaces the entry whole under the lock, so a read never sees half of one. Reads come back in
// the order the entries were first stated.

#include <algorithm>
#include <atomic>
#include <cstdint>
#include <cstring>
#include <mutex>
#include <string>
#include <unordered_map>
#include <utility>
#include <vector>

#include "core/payload_bridge.h"

namespace {

struct Icon {
  uint64_t sequence = 0u;
  bool visible = false;
  /// The step stated when its last Update ran.
  uint64_t updated_step = 0u;
  uint32_t words[REFII_WORLD_ICON_WORDS]{};
  float values[REFII_WORLD_ICON_VALUES]{};
  std::string text;
  /// The anchor last projected (target x y z, screen x y, depth, height), and whether a placement may pair
  /// with it.
  float projected[7]{};
  bool projected_open = false;
  /// The last placement's read-back (REFII_WORLD_ICON_SCREEN_VALUES), valid when it paired.
  float screen[REFII_WORLD_ICON_SCREEN_VALUES]{};
  bool screen_valid = false;
};

struct Choice {
  uint64_t sequence = 0u;
  uint32_t words[REFII_EMOTION_CHOICE_WORDS]{};
  float values[REFII_EMOTION_CHOICE_VALUES]{};
  std::string text;
};

/// Far above the live population (a town of owned houses holds ~60 icons; the guest's choice list
/// holds a handful). A statement past the cap is dropped, never a live entry.
constexpr size_t kMaxIcons = 1024u;
constexpr size_t kMaxChoices = 64u;
constexpr uint32_t kMaxText = 4096u;

std::mutex g_lock;
std::unordered_map<uint32_t, Icon>* g_icons = nullptr;
std::unordered_map<uint32_t, Choice>* g_choices = nullptr;
std::vector<std::pair<uint32_t, const Icon*>> g_icon_order;
std::vector<std::pair<uint32_t, const Choice*>> g_choice_order;
bool g_icon_order_dirty = false;
bool g_choice_order_dirty = false;
std::atomic<uint32_t> g_icon_count{0u};
std::atomic<uint32_t> g_choice_count{0u};
uint64_t g_sequence = 0u;
/// The step the title stated last (refii_bridge_world_icons_step).
uint64_t g_step = 0u;

std::unordered_map<uint32_t, Icon>& Icons() {
  if (g_icons == nullptr) {
    g_icons = new std::unordered_map<uint32_t, Icon>();
  }
  return *g_icons;
}

std::unordered_map<uint32_t, Choice>& Choices() {
  if (g_choices == nullptr) {
    g_choices = new std::unordered_map<uint32_t, Choice>();
  }
  return *g_choices;
}

std::string Text(const char* text, uint32_t length) {
  if (text == nullptr) {
    return std::string();
  }
  return std::string(text, std::min(length, kMaxText));
}

/// Appends `text` (NUL-separated strings, `strings` of them) to `out` at `*at`, NUL-terminating
/// each; false, writing nothing, when they do not all fit.
bool PutText(const std::string& text, uint32_t strings, char* out, uint32_t capacity, uint32_t* at) {
  constexpr uint32_t kMaxStrings = 4u;
  std::pair<size_t, size_t> parts[kMaxStrings];
  const uint32_t count = std::min(strings, kMaxStrings);
  size_t from = 0u;
  size_t need = 0u;
  for (uint32_t i = 0; i < count; ++i) {
    const size_t end = from <= text.size() ? text.find('\0', from) : std::string::npos;
    const size_t stop = end == std::string::npos ? text.size() : end;
    const size_t start = std::min(from, text.size());
    const size_t length = stop >= from ? stop - from : 0u;
    parts[i] = {start, length};
    need += length + 1u;
    from = stop + 1u;
  }
  if (static_cast<size_t>(*at) + need > capacity) {
    return false;
  }
  for (uint32_t i = 0; i < count; ++i) {
    std::memcpy(out + *at, text.data() + parts[i].first, parts[i].second);
    *at += static_cast<uint32_t>(parts[i].second);
    out[(*at)++] = '\0';
  }
  return true;
}

template <typename Entry>
const std::vector<std::pair<uint32_t, const Entry*>>& EnsureOrder(
    const std::unordered_map<uint32_t, Entry>& table,
    std::vector<std::pair<uint32_t, const Entry*>>& cache,
    bool& dirty) {
  if (dirty) {
    cache.clear();
    cache.reserve(table.size());
    for (const auto& [key, entry] : table) {
      cache.emplace_back(key, &entry);
    }
    std::sort(cache.begin(), cache.end(),
              [](const auto& a, const auto& b) { return a.second->sequence < b.second->sequence; });
    dirty = false;
  }
  return cache;
}

}  // namespace

extern "C" {

void refii_bridge_world_icon_stated(uint32_t icon, int32_t visible, const uint32_t* words, const float* values,
                                    const char* text, uint32_t text_length) {
  if (icon == 0u || words == nullptr || values == nullptr) {
    return;
  }
  std::lock_guard<std::mutex> guard(g_lock);
  auto& icons = Icons();
  auto it = icons.find(icon);
  if (it == icons.end()) {
    if (icons.size() >= kMaxIcons) {
      return;
    }
    it = icons.emplace(icon, Icon{}).first;
    it->second.sequence = ++g_sequence;
    g_icon_order_dirty = true;
    g_icon_count.store(static_cast<uint32_t>(icons.size()), std::memory_order_relaxed);
  }
  Icon& entry = it->second;
  if (visible >= 0) {
    entry.visible = visible != 0;
    entry.updated_step = g_step;
  }
  std::memcpy(entry.words, words, sizeof(entry.words));
  std::memcpy(entry.values, values, sizeof(entry.values));
  entry.text = Text(text, text_length);
}

void refii_bridge_world_icons_step(uint64_t step) {
  std::lock_guard<std::mutex> guard(g_lock);
  g_step = step;
}

void refii_bridge_world_icon_removed(uint32_t icon) {
  if (g_icon_count.load(std::memory_order_relaxed) == 0u) {
    return;
  }
  std::lock_guard<std::mutex> guard(g_lock);
  auto& icons = Icons();
  if (icons.erase(icon) != 0u) {
    g_icon_order_dirty = true;
    g_icon_count.store(static_cast<uint32_t>(icons.size()), std::memory_order_relaxed);
  }
}

uint32_t refii_bridge_world_icons_read(uint32_t* out_icons, uint32_t* out_words, float* out_values, char* out_text,
                                       uint32_t text_capacity, uint32_t max_icons) {
  if (g_icon_count.load(std::memory_order_relaxed) == 0u) {
    return 0u;
  }
  std::lock_guard<std::mutex> guard(g_lock);
  uint32_t written = 0u;
  uint32_t text_at = 0u;
  for (const auto& [icon, entry] : EnsureOrder(Icons(), g_icon_order, g_icon_order_dirty)) {
    if (written >= max_icons) {
      break;
    }
    if (out_text != nullptr && !PutText(entry->text, 3u, out_text, text_capacity, &text_at)) {
      break;
    }
    if (out_icons != nullptr) {
      out_icons[written] = icon;
    }
    if (out_words != nullptr) {
      const bool drawn = entry->visible && entry->updated_step + 1u >= g_step;
      uint32_t* w = out_words + (written * REFII_WORLD_ICON_WORDS);
      std::memcpy(w, entry->words, sizeof(entry->words));
      w[REFII_WORLD_ICON_FLAGS_WORD] = (w[REFII_WORLD_ICON_FLAGS_WORD] & ~REFII_WORLD_ICON_VISIBLE) |
                                       (drawn ? REFII_WORLD_ICON_VISIBLE : 0u);
    }
    if (out_values != nullptr) {
      std::memcpy(out_values + (written * REFII_WORLD_ICON_VALUES), entry->values, sizeof(entry->values));
    }
    ++written;
  }
  return written;
}

void refii_bridge_world_icon_anchor_projected(uint32_t icon, const float* target, const float* screen, float height) {
  if (target == nullptr || screen == nullptr) {
    return;
  }
  std::lock_guard<std::mutex> guard(g_lock);
  auto it = Icons().find(icon);
  if (it == Icons().end()) {
    return;
  }
  Icon& entry = it->second;
  std::memcpy(entry.projected, target, 3u * sizeof(float));
  std::memcpy(entry.projected + 3, screen, 3u * sizeof(float));
  entry.projected[6] = height;
  entry.projected_open = true;
}

void refii_bridge_world_icon_screen_placed(uint32_t icon, float x, float y) {
  std::lock_guard<std::mutex> guard(g_lock);
  auto it = Icons().find(icon);
  if (it == Icons().end()) {
    return;
  }
  Icon& entry = it->second;
  const float* p = entry.projected;
  entry.screen_valid = entry.projected_open && p[5] > 0.0f && p[6] > 0.0f;
  entry.projected_open = false;
  if (entry.screen_valid) {
    const float out[REFII_WORLD_ICON_SCREEN_VALUES] = {p[0], p[1], p[2], x - p[3], y - p[4], p[6]};
    std::memcpy(entry.screen, out, sizeof(out));
  }
}

uint32_t refii_bridge_world_icon_screen_read(uint32_t icon, float* out_values) {
  std::lock_guard<std::mutex> guard(g_lock);
  auto it = Icons().find(icon);
  if (it == Icons().end() || !it->second.screen_valid) {
    return 0u;
  }
  if (out_values != nullptr) {
    std::memcpy(out_values, it->second.screen, sizeof(it->second.screen));
  }
  return 1u;
}

void refii_bridge_emotion_choice_stated(uint32_t record, const uint32_t* words, const float* values, const char* text,
                                        uint32_t text_length) {
  if (record == 0u || words == nullptr || values == nullptr) {
    return;
  }
  std::lock_guard<std::mutex> guard(g_lock);
  auto& choices = Choices();
  auto it = choices.find(record);
  if (it == choices.end()) {
    if (choices.size() >= kMaxChoices) {
      return;
    }
    it = choices.emplace(record, Choice{}).first;
    it->second.sequence = ++g_sequence;
    g_choice_order_dirty = true;
    g_choice_count.store(static_cast<uint32_t>(choices.size()), std::memory_order_relaxed);
  }
  Choice& entry = it->second;
  std::memcpy(entry.words, words, sizeof(entry.words));
  std::memcpy(entry.values, values, sizeof(entry.values));
  entry.text = Text(text, text_length);
}

void refii_bridge_emotion_choice_removed(uint32_t record) {
  if (g_choice_count.load(std::memory_order_relaxed) == 0u) {
    return;
  }
  std::lock_guard<std::mutex> guard(g_lock);
  auto& choices = Choices();
  if (choices.erase(record) != 0u) {
    g_choice_order_dirty = true;
    g_choice_count.store(static_cast<uint32_t>(choices.size()), std::memory_order_relaxed);
  }
}

uint32_t refii_bridge_emotion_choices_read(uint32_t* out_records, uint32_t* out_words, float* out_values,
                                           char* out_text, uint32_t text_capacity, uint32_t max_choices) {
  if (g_choice_count.load(std::memory_order_relaxed) == 0u) {
    return 0u;
  }
  std::lock_guard<std::mutex> guard(g_lock);
  uint32_t written = 0u;
  uint32_t text_at = 0u;
  for (const auto& [record, entry] : EnsureOrder(Choices(), g_choice_order, g_choice_order_dirty)) {
    if (written >= max_choices) {
      break;
    }
    if (out_text != nullptr && !PutText(entry->text, 3u, out_text, text_capacity, &text_at)) {
      break;
    }
    if (out_records != nullptr) {
      out_records[written] = record;
    }
    if (out_words != nullptr) {
      std::memcpy(out_words + (written * REFII_EMOTION_CHOICE_WORDS), entry->words, sizeof(entry->words));
    }
    if (out_values != nullptr) {
      std::memcpy(out_values + (written * REFII_EMOTION_CHOICE_VALUES), entry->values, sizeof(entry->values));
    }
    ++written;
  }
  return written;
}

}  // extern "C"
