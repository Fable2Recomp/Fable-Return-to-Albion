// refii — the world clock, the environment-theme lists and the composed precipitation, as the guest's
// own update calls left them each sim tick: the time by lhGameTimeManager_Update
// (Fable2/src/vfs/src/hooks/mod_events.cpp), the rest by the theme compose
// (Fable2/src/vfs/src/hooks/environment_stated.cpp). Written on the guest thread; the host bridge's
// lighting exports read on Godot's.

#include <cstdint>
#include <cstring>
#include <mutex>

#include "core/payload_bridge_fable2.h"

namespace refii::vfs {
namespace {

constexpr uint32_t kMaxThemes = 32u;

struct ThemeList {
    uint32_t count = 0u;
    uint32_t words[kMaxThemes * 3u] = {};
};

std::mutex g_lock;
bool g_time_stated = false;
float g_fraction = 0.0f;
int32_t g_day = 0;
int32_t g_frozen = 0;
int32_t g_moon_phase = -1;
bool g_weather_stated = false;
float g_weather[4] = {};
ThemeList g_stack;
ThemeList g_blends;

uint32_t CopyThemes(const ThemeList& list, uint32_t* out_words, uint32_t max_entries) {
    if (out_words == nullptr) {
        return 0u;
    }
    const uint32_t count = list.count < max_entries ? list.count : max_entries;
    std::memcpy(out_words, list.words, count * 3u * sizeof(uint32_t));
    return count;
}

void SetThemes(ThemeList& list, const uint32_t* words, uint32_t count) {
    list.count = words != nullptr ? (count < kMaxThemes ? count : kMaxThemes) : 0u;
    if (list.count != 0u) {
        std::memcpy(list.words, words, list.count * 3u * sizeof(uint32_t));
    }
}

}  // namespace

/// The day fraction (raw, unwrapped), day count, stopped flag and moon phase the newest Update left.
bool StatedTimeOfDay(float* out_fraction, int32_t* out_day, int32_t* out_frozen, int32_t* out_moon_phase) {
    std::lock_guard<std::mutex> guard(g_lock);
    if (!g_time_stated) {
        return false;
    }
    *out_fraction = g_fraction;
    *out_day = g_day;
    *out_frozen = g_frozen;
    *out_moon_phase = g_moon_phase;
    return true;
}

/// SnowSize, SnowFallSpeed, RainSize, RainDensity of the newest compose.
bool StatedWeather(float* out) {
    std::lock_guard<std::mutex> guard(g_lock);
    if (!g_weather_stated) {
        return false;
    }
    std::memcpy(out, g_weather, sizeof(g_weather));
    return true;
}

/// {name hash, weight bits, target bits} per theme on the stack (`blends` false) or the script blend list.
uint32_t StatedThemes(bool blends, uint32_t* out_words, uint32_t max_entries) {
    std::lock_guard<std::mutex> guard(g_lock);
    return CopyThemes(blends ? g_blends : g_stack, out_words, max_entries);
}

}  // namespace refii::vfs

extern "C" {

void refii_bridge_environment_time_stated(float fraction, int32_t day, int32_t frozen, int32_t moon_phase) {
    std::lock_guard<std::mutex> guard(refii::vfs::g_lock);
    refii::vfs::g_time_stated = true;
    refii::vfs::g_fraction = fraction;
    refii::vfs::g_day = day;
    refii::vfs::g_frozen = frozen;
    refii::vfs::g_moon_phase = moon_phase;
}

void refii_bridge_environment_weather_stated(const float* values) {
    if (values == nullptr) {
        return;
    }
    std::lock_guard<std::mutex> guard(refii::vfs::g_lock);
    refii::vfs::g_weather_stated = true;
    std::memcpy(refii::vfs::g_weather, values, sizeof(refii::vfs::g_weather));
}

void refii_bridge_environment_themes_stated(const uint32_t* stack, uint32_t stack_count, const uint32_t* blends,
                                            uint32_t blend_count) {
    std::lock_guard<std::mutex> guard(refii::vfs::g_lock);
    refii::vfs::SetThemes(refii::vfs::g_stack, stack, stack_count);
    refii::vfs::SetThemes(refii::vfs::g_blends, blends, blend_count);
}

}  // extern "C"
