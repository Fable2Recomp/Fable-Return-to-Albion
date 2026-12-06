// refii — shared host bridge exports for HUD elements, screen fade, options sliders,
// installed languages, guest build/address translation, per-player camera, and GameFlow queue.

#include <cstdint>

#include "core/payload_bridge.h"
#include "host_abi.h"
#include "host_core.h"

namespace {

constexpr uint32_t kMaxNames = 512u;
constexpr float kDefaultGamma = 0.5f;
constexpr float kDefaultMusic = 1.0f;
constexpr float kDefaultSfx = 1.0f;
constexpr float kDefaultVoice = 0.9f;
constexpr uint32_t kDefaultSpeaker = 2u;

bool Unit(float value) { return value >= 0.0f && value <= 1.0f; }

}  // namespace

extern "C" {

REFII_HOST_ABI_EXPORT int32_t RefiiHostGuestBuild(void) {
    const auto& cb = refii::hostcore::Title();
    return cb.guest_build != nullptr ? cb.guest_build() : 0;
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGuestAddress(uint32_t named_address) {
    const auto& cb = refii::hostcore::Title();
    return cb.guest_address != nullptr ? cb.guest_address(named_address) : named_address;
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGuestAddressToTu1(uint32_t live_address) {
    const auto& cb = refii::hostcore::Title();
    return cb.guest_address_to_named != nullptr ? cb.guest_address_to_named(live_address) : live_address;
}

REFII_HOST_ABI_EXPORT int RefiiHostGetPlayerCamera(int key, float* out) {
    const auto& cb = refii::hostcore::Title();
    return cb.read_player_camera != nullptr ? cb.read_player_camera(key, out) : 0;
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostDescribeGameFlowQueue(char* out, uint32_t capacity) {
    if (out != nullptr && capacity > 0u) {
        out[0] = '\0';
    }
    const auto& cb = refii::hostcore::Title();
    return cb.describe_game_flow_queue != nullptr ? cb.describe_game_flow_queue(out, capacity) : 0u;
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetHudTexts(uint32_t* out_hashes, uint32_t capacity,
                                                   char* text, uint32_t text_capacity) {
    if (text != nullptr && text_capacity > 0u) {
        text[0] = '\0';
    }
    const auto& cb = refii::hostcore::Title();
    if (!cb.use_stated_hud && cb.read_hud_texts != nullptr) {
        return cb.read_hud_texts(out_hashes, capacity, text, text_capacity);
    }
    const uint32_t want = capacity < kMaxNames ? capacity : kMaxNames;
    return refii_bridge_hud_read(REFII_HUD_KIND_TEXT, out_hashes, nullptr, nullptr, text,
                                 text_capacity, want);
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetHudMeters(uint32_t* out_hashes, float* out_values,
                                                    uint32_t capacity) {
    const auto& cb = refii::hostcore::Title();
    if (!cb.use_stated_hud && cb.read_hud_meters != nullptr) {
        return cb.read_hud_meters(out_hashes, out_values, capacity);
    }
    const uint32_t want = capacity < kMaxNames ? capacity : kMaxNames;
    return refii_bridge_hud_read(REFII_HUD_KIND_METER, out_hashes, out_values, nullptr, nullptr, 0u,
                                 want);
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetHudPulserStates(uint32_t* out_hashes, float* out_phases,
                                                           uint32_t* out_modes, uint32_t capacity) {
    const auto& cb = refii::hostcore::Title();
    if (!cb.use_stated_hud && cb.read_hud_pulser_states != nullptr) {
        return cb.read_hud_pulser_states(out_hashes, out_phases, out_modes, capacity);
    }
    const uint32_t want = capacity < kMaxNames ? capacity : kMaxNames;
    return refii_bridge_hud_read(REFII_HUD_KIND_PULSER, out_hashes, out_phases, out_modes, nullptr,
                                 0u, want);
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetScreenFade(float* out_rgba, float* out_progress,
                                                     uint32_t* out_locked) {
    const auto& cb = refii::hostcore::Title();
    if (!cb.use_stated_hud && cb.read_screen_fade != nullptr) {
        return cb.read_screen_fade(out_rgba, out_progress, out_locked);
    }
    uint8_t from[4]{};
    uint8_t to[4]{};
    float t = 0.0f;
    uint32_t locked = 0u;
    const uint32_t fader = refii_bridge_screen_fade_read(from, to, &t, &locked);
    t = !(t > 0.0f) ? 0.0f : (t > 1.0f ? 1.0f : t);

    uint8_t lerped[4] = {0, 0, 0, 0};
    for (uint32_t i = 0; i < 4u; ++i) {
        const float a = static_cast<float>(from[i]);
        const float b = static_cast<float>(to[i]);
        lerped[i] = static_cast<uint8_t>(a + (t * (b - a)));
    }

    if (out_rgba != nullptr) {
        out_rgba[0] = static_cast<float>(lerped[2]) * (1.0f / 255.0f);
        out_rgba[1] = static_cast<float>(lerped[1]) * (1.0f / 255.0f);
        out_rgba[2] = static_cast<float>(lerped[0]) * (1.0f / 255.0f);
        out_rgba[3] = static_cast<float>(lerped[3]) * (1.0f / 255.0f);
    }
    if (out_progress != nullptr) *out_progress = t;
    if (out_locked != nullptr) *out_locked = locked;
    return fader;
}

REFII_HOST_ABI_EXPORT int RefiiHostGetOptionsSliders(float* out_gamma, float* out_sfx,
                                                     float* out_music, float* out_speech,
                                                     uint32_t* out_speaker) {
    const auto& cb = refii::hostcore::Title();
    if (!cb.use_stated_options && cb.read_options_sliders != nullptr) {
        return cb.read_options_sliders(out_gamma, out_sfx, out_music, out_speech, out_speaker);
    }
    float values[REFII_OPTION_COUNT] = {};
    const uint32_t stated = refii_bridge_options_read(values, REFII_OPTION_COUNT);
    auto pick = [&](uint32_t option, float fallback) {
        return (stated & (1u << option)) != 0u && Unit(values[option]) ? values[option] : fallback;
    };
    if (out_gamma != nullptr) *out_gamma = pick(REFII_OPTION_GAMMA, kDefaultGamma);
    if (out_sfx != nullptr) *out_sfx = pick(REFII_OPTION_SFX, kDefaultSfx);
    if (out_music != nullptr) *out_music = pick(REFII_OPTION_MUSIC, kDefaultMusic);
    if (out_speech != nullptr) *out_speech = pick(REFII_OPTION_VOICE, kDefaultVoice);
    if (out_speaker != nullptr) {
        const float speaker = values[REFII_OPTION_SPEAKER];
        *out_speaker = (stated & (1u << REFII_OPTION_SPEAKER)) != 0u && speaker >= 0.0f &&
                               speaker <= 2.0f
                           ? static_cast<uint32_t>(speaker)
                           : kDefaultSpeaker;
    }
    return stated != 0u ? 1 : 0;
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetLanguages(uint32_t* out_current, char* names,
                                                    uint32_t capacity) {
    const auto& cb = refii::hostcore::Title();
    if (!cb.use_stated_options && cb.read_languages != nullptr) {
        return cb.read_languages(out_current, names, capacity);
    }
    int32_t current = -1;
    const uint32_t count = refii_bridge_cultures_read(&current, names, capacity);
    if (out_current != nullptr) {
        *out_current = current < 0 ? 0xFFFFFFFFu : static_cast<uint32_t>(current);
    }
    return count;
}

}  // extern "C"
