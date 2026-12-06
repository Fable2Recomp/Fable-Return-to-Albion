// refii — unified Classic renderer and lighting C ABI exports parameterized by TitleCallbacks.

#include <cstdint>
#include <cstring>

#include "guest_span.h"
#include "host_abi.h"
#include "host_core.h"

namespace {

using refii::hostcore::GuestByteAt;
using refii::hostcore::GuestReader;
using refii::hostcore::GuestWord64At;
using refii::hostcore::GuestWordAt;
using refii::hostcore::ReadGuestWords;
using refii::hostcore::SafeKernelMemory;
using refii::hostcore::Title;

inline bool Plausible(uint32_t addr) { return addr >= 0x10000u && addr < 0xC0000000u; }

inline float ReadFloat(const uint8_t* base, uint32_t addr) {
    const uint32_t bits = GuestWordAt(base, addr);
    float v = 0.0f;
    std::memcpy(&v, &bits, sizeof(v));
    return v;
}

inline void ReadFloats(const uint8_t* base, uint32_t addr, float* to, uint32_t count) {
    if (count == 0u || !Plausible(addr)) {
        std::memset(to, 0, count * sizeof(float));
        return;
    }
    uint32_t words[64];
    uint32_t offset = 0u;
    const GuestReader reader{base};
    while (offset < count) {
        const uint32_t chunk = (count - offset) < 64u ? (count - offset) : 64u;
        ReadGuestWords(reader, addr + offset * 4u, words, chunk);
        std::memcpy(to + offset, words, chunk * sizeof(float));
        offset += chunk;
    }
}

template <typename Visit>
void ForEachTypedObjectList(const uint8_t* base, uint32_t scene,
                            const refii::hostcore::TitleCallbacks& cb, uint32_t wanted_type,
                            Visit&& visit) {
    const uint32_t list = scene + cb.classic_typed_list_offset;
    const uint32_t nodes_begin = GuestWordAt(base, list + 4u);
    const uint32_t nodes_end = GuestWordAt(base, list + 8u);
    if (!Plausible(nodes_begin) || nodes_end < nodes_begin || nodes_end - nodes_begin > 64u * 24u) {
        return;
    }
    for (uint32_t node = nodes_begin; node + 24u <= nodes_end; node += 24u) {
        if (GuestWordAt(base, node) != wanted_type) {
            continue;
        }
        const uint32_t objects_begin = GuestWordAt(base, node + cb.classic_node_objects_begin);
        const uint32_t objects_end = GuestWordAt(base, node + cb.classic_node_objects_end);
        if (!Plausible(objects_begin) || objects_end < objects_begin ||
            objects_end - objects_begin > 4u * 8192u) {
            continue;
        }
        if (!visit(objects_begin, objects_end)) {
            return;
        }
    }
}

bool ClassicManager(const uint8_t* base, const refii::hostcore::TitleCallbacks& cb,
                    uint32_t* out_entries, uint64_t* out_mask) {
    const uint32_t scene = cb.classic_scene != nullptr ? cb.classic_scene(base) : 0u;
    const uint32_t manager =
        scene != 0u ? GuestWordAt(base, scene + cb.classic_light_manager_offset) : 0u;
    if (!Plausible(manager)) {
        return false;
    }
    const uint32_t entries = GuestWordAt(base, manager + 8u);
    if (!Plausible(entries)) {
        return false;
    }
    *out_entries = entries;
    *out_mask = GuestWord64At(base, manager + 24u);
    return true;
}

}  // namespace

extern "C" {

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetSpotFrustums(float* out, uint32_t capacity) {
    constexpr uint32_t kRecord = 66u;
    if (out == nullptr || capacity < 1u) {
        return 0u;
    }
    out[0] = 0.0f;
    auto* memory = SafeKernelMemory();
    const uint8_t* base = memory != nullptr ? memory->virtual_membase() : nullptr;
    const auto& cb = Title();
    uint32_t entries = 0u;
    uint64_t mask = 0u;
    if (base == nullptr || !ClassicManager(base, cb, &entries, &mask)) {
        return 1u;
    }
    uint32_t used = 1u;
    uint32_t spots = 0u;
    for (uint32_t index = 0; index < 64u && used + kRecord <= capacity; ++index) {
        if ((mask & (1ull << index)) == 0u) {
            continue;
        }
        const uint32_t light = GuestWordAt(base, entries + index * 32u + 16u);
        if (!Plausible(light) || GuestWordAt(base, light + 4u) != 9u) {
            continue;
        }
        uint32_t count = GuestWordAt(base, light + 560u + 0x100u);
        if (count > 16u) {
            count = 16u;
        }
        float* f = out + used;
        std::memset(f, 0, kRecord * sizeof(float));
        f[0] = static_cast<float>(index);
        f[1] = static_cast<float>(count);
        ReadFloats(base, light + 560u, f + 2, count * 4u);
        used += kRecord;
        ++spots;
    }
    out[0] = static_cast<float>(spots);
    return used;
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetClassicShadowSpheres(float* out, uint32_t capacity) {
    constexpr uint32_t kStride = 8u;
    constexpr uint32_t kShadowSphere = 36u;
    if (out == nullptr || capacity < kStride) {
        return 0u;
    }
    auto* memory = SafeKernelMemory();
    const uint8_t* base = memory != nullptr ? memory->virtual_membase() : nullptr;
    const auto& cb = Title();
    const uint32_t scene =
        (base != nullptr && cb.classic_scene != nullptr) ? cb.classic_scene(base) : 0u;
    if (scene == 0u) {
        return 0u;
    }
    uint32_t written = 0u;
    ForEachTypedObjectList(base, scene, cb, kShadowSphere, [&](uint32_t begin, uint32_t end) {
        for (uint32_t at = begin; at + 4u <= end && (written + 1u) * kStride <= capacity; at += 4u) {
            const uint32_t sphere = GuestWordAt(base, at);
            if (!Plausible(sphere)) {
                continue;
            }
            float* o = out + written * kStride;
            ReadFloats(base, sphere + 176u, o, 3u);
            o[3] = ReadFloat(base, sphere + 224u);
            ReadFloats(base, sphere + 192u, o + 4, 3u);
            o[7] = ReadFloat(base, sphere + 228u);
            ++written;
        }
        return true;
    });
    return written;
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetClassicMists(float* out, uint32_t capacity) {
    constexpr uint32_t kStride = 36u;
    constexpr uint32_t kMist = 27u;
    if (out == nullptr || capacity < kStride) {
        return 0u;
    }
    auto* memory = SafeKernelMemory();
    const uint8_t* base = memory != nullptr ? memory->virtual_membase() : nullptr;
    const auto& cb = Title();
    const uint32_t scene =
        (base != nullptr && cb.classic_scene != nullptr) ? cb.classic_scene(base) : 0u;
    if (scene == 0u) {
        return 0u;
    }
    uint32_t written = 0u;
    ForEachTypedObjectList(base, scene, cb, kMist, [&](uint32_t begin, uint32_t end) {
        for (uint32_t at = begin; at + 4u <= end && (written + 1u) * kStride <= capacity; at += 4u) {
            const uint32_t mist = GuestWordAt(base, at);
            if (!Plausible(mist)) {
                continue;
            }
            float* o = out + written * kStride;
            ReadFloats(base, mist + 80u, o, 3u);
            ReadFloats(base, mist + 96u, o + 3, 3u);
            ReadFloats(base, mist + 192u, o + 6, 4u);
            o[10] = ReadFloat(base, mist + 184u);
            o[11] = ReadFloat(base, mist + 216u);
            o[12] = ReadFloat(base, mist + 220u);
            ReadFloats(base, mist + 264u, o + 13, 2u);
            o[15] = ReadFloat(base, mist + 316u);
            ReadFloats(base, mist + 320u, o + 16, 4u);
            o[20] = ReadFloat(base, mist + 344u);
            ReadFloats(base, mist + 352u, o + 21, 4u);
            ReadFloats(base, mist + 368u, o + 25, 4u);
            ReadFloats(base, mist + 224u, o + 29, 3u);
            ReadFloats(base, mist + 240u, o + 32, 3u);
            o[35] = Plausible(GuestWordAt(base, mist + 276u)) ? 1.0f : 0.0f;
            ++written;
        }
        return true;
    });
    return written;
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetClassicThemeTextures(uint32_t* out, uint32_t capacity) {
    constexpr uint32_t kSlots = 15u;
    constexpr uint32_t kPairs = 8u;
    constexpr uint32_t kStride = 1u + kPairs * 2u;
    if (out == nullptr || capacity < kSlots * kStride) {
        return 0u;
    }
    auto* memory = SafeKernelMemory();
    const uint8_t* base = memory != nullptr ? memory->virtual_membase() : nullptr;
    const auto& cb = Title();
    const uint32_t scene =
        (base != nullptr && cb.classic_scene != nullptr) ? cb.classic_scene(base) : 0u;
    if (scene == 0u) {
        return 0u;
    }
    std::memset(out, 0, kSlots * kStride * sizeof(uint32_t));
    const uint32_t theme = scene + 16u;
    for (uint32_t slot = 0u; slot < kSlots; ++slot) {
        const uint32_t offset = cb.classic_theme_texture_offsets[slot];
        if (offset == 0u) {
            continue;
        }
        uint32_t* row = out + slot * kStride;
        const uint32_t header = theme + offset;
        const uint32_t begin = GuestWordAt(base, header + 4u);
        const uint32_t end = GuestWordAt(base, header + 8u);
        if (!Plausible(begin) || end < begin || end - begin > 0x10000u) {
            continue;
        }
        const uint32_t count = (end - begin) >> 3;
        row[0] = count;
        const uint32_t take = count < kPairs ? count : kPairs;
        if (take > 0u) {
            ReadGuestWords(GuestReader{base}, begin, row + 1u, take * 2u);
        }
    }
    return kSlots * kStride;
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetClassicLights(float* out, uint32_t capacity) {
    constexpr uint32_t kStride = 20u;
    if (out == nullptr || capacity < kStride) {
        return 0u;
    }
    auto* memory = SafeKernelMemory();
    const uint8_t* base = memory != nullptr ? memory->virtual_membase() : nullptr;
    const auto& cb = Title();
    uint32_t entries = 0u;
    uint64_t mask = 0u;
    if (base == nullptr || !ClassicManager(base, cb, &entries, &mask) || mask == 0u) {
        return 0u;
    }
    uint32_t written = 0u;
    for (uint32_t index = 0u; index < 64u && (written + 1u) * kStride <= capacity; ++index) {
        if ((mask & (1ull << index)) == 0u) {
            continue;
        }
        const uint32_t entry = entries + index * 32u;
        const uint32_t light = GuestWordAt(base, entry + 16u);
        if (!Plausible(light)) {
            continue;
        }
        float* o = out + written * kStride;
        ReadFloats(base, entry, o, 4u);
        ReadFloats(base, light + 208u, o + 4, 3u);
        o[7] = ReadFloat(base, light + cb.classic_intensity_offset);
        ReadFloats(base, light + 304u, o + 8, 3u);
        o[11] = static_cast<float>(GuestWordAt(base, light + 4u));
        o[12] = ReadFloat(base, light + 320u);
        o[13] = ReadFloat(base, light + 324u);
        o[14] = ReadFloat(base, light + cb.classic_range_scale_offset);
        const uint32_t flag_word = GuestWordAt(base, light + cb.classic_flags_offset);
        uint32_t flags = 0u;
        flags |= ((flag_word >> 24) & 0xFFu) != 0u ? 1u : 0u;
        flags |= ((flag_word >> 16) & 0xFFu) != 0u ? 2u : 0u;
        flags |= ((flag_word >> 8) & 0xFFu) != 0u ? 4u : 0u;
        flags |= GuestByteAt(base, light + 484u) != 0u ? 8u : 0u;
        if (cb.classic_light_read_w220) {
            flags |= (flag_word & 0xFFu) != 0u ? 16u : 0u;
        }
        o[15] = static_cast<float>(flags);
        const uint32_t zone = GuestWordAt(base, light + 416u);
        std::memcpy(o + 16, &zone, sizeof(zone));
        o[17] = static_cast<float>(index);
        std::memcpy(o + 18, &light, sizeof(light));
        o[19] = cb.classic_light_read_w220 ? ReadFloat(base, light + 220u) : 0.0f;
        ++written;
    }
    return written;
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetClassicLocalLights(float* out, uint32_t capacity) {
    constexpr uint32_t kStride = 16u;
    if (out == nullptr || capacity < kStride) {
        return 0u;
    }
    auto* memory = SafeKernelMemory();
    const uint8_t* base = memory != nullptr ? memory->virtual_membase() : nullptr;
    const auto& cb = Title();
    uint32_t entries = 0u;
    uint64_t mask = 0u;
    if (base == nullptr || !ClassicManager(base, cb, &entries, &mask)) {
        return 0u;
    }
    uint32_t written = 0u;
    for (uint32_t index = 0u; index < 64u && (written + 1u) * kStride <= capacity; ++index) {
        if ((mask & (1ull << index)) == 0u) {
            continue;
        }
        const uint32_t light = GuestWordAt(base, entries + index * 32u + 16u);
        const uint32_t type = Plausible(light) ? GuestWordAt(base, light + 4u) : 0u;
        if (type != 8u && type != 9u) {
            continue;
        }
        float* o = out + written * kStride;
        std::memset(o, 0, kStride * sizeof(float));
        o[0] = static_cast<float>(index);
        ReadFloats(base, light + 288u, o + 1, 3u);
        ReadFloats(base, light + 304u, o + 4, 3u);
        const uint32_t shadow = GuestWordAt(base, light + 176u);
        const bool mapped = type == 9u && Plausible(shadow) &&
                            GuestByteAt(base, shadow + 8u) != 0u &&
                            GuestByteAt(base, light + cb.classic_flags_offset) != 0u &&
                            GuestByteAt(base, light + cb.classic_flags_offset + 2u) == 0u;
        o[7] = mapped ? 1.0f : 0.0f;
        o[8] = 2.0f * ReadFloat(base, light + 324u);
        o[10] = ReadFloat(base, light + cb.classic_range_scale_offset) * ReadFloat(base, light + 320u);
        if (cb.classic_shadow_params_on_light) {
            o[13] = ReadFloat(base, light + 420u);
            o[14] = ReadFloat(base, light + 424u);
            o[15] = ReadFloat(base, light + 428u);
        }
        if (mapped) {
            if (cb.classic_shadow_params_on_light) {
                o[9] = ReadFloat(base, light + 272u);
                o[11] = ReadFloat(base, light + 264u);
                o[12] = ReadFloat(base, light + 268u);
            } else {
                o[9] = ReadFloat(base, shadow + 56u);
                o[11] = ReadFloat(base, shadow + 48u);
                o[12] = ReadFloat(base, shadow + 52u);
            }
        }
        ++written;
    }
    return written;
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetLightHalos(float* out, uint32_t capacity) {
    constexpr uint32_t kFloats = 12u;
    if (out == nullptr || capacity < kFloats) {
        return 0u;
    }
    auto* memory = SafeKernelMemory();
    const uint8_t* base = memory != nullptr ? memory->virtual_membase() : nullptr;
    const auto& cb = Title();
    if (base == nullptr || cb.classic_halo_span == nullptr) {
        return 0u;
    }
    uint32_t begin = 0u;
    uint32_t end = 0u;
    cb.classic_halo_span(base, &begin, &end);
    if (!Plausible(begin) || end < begin || end - begin > 4u * 4096u) {
        return 0u;
    }
    uint32_t written = 0u;
    for (uint32_t at = begin; at < end && (written + 1u) * kFloats <= capacity; at += 4u) {
        const uint32_t light = GuestWordAt(base, at);
        if (!Plausible(light)) {
            continue;
        }
        const float intensity = ReadFloat(base, light + 240u);
        const float size = ReadFloat(base, light + 236u);
        const uint32_t texture = GuestWordAt(base, light + 460u);
        if (!(intensity >= 0.01f) || !(size >= 0.01f) || !Plausible(texture)) {
            continue;
        }
        if (cb.classic_halo_hash_on_light && GuestWordAt(base, texture + 76u) == 0x7FFFFFFFu) {
            continue;
        }
        const float scale = ReadFloat(base, light + cb.classic_halo_scale_offset) * intensity;
        float* o = out + written * kFloats;
        ReadFloats(base, light + 288u, o, 3u);
        o[3] = size;
        o[4] = ReadFloat(base, light + 208u) * scale;
        o[5] = ReadFloat(base, light + 212u) * scale;
        o[6] = ReadFloat(base, light + 216u) * scale;
        o[7] = ReadFloat(base, light + 244u);
        o[8] = ReadFloat(base, light + 248u);
        o[9] = ReadFloat(base, light + 252u);
        const uint32_t hash =
            cb.classic_halo_hash_on_light ? GuestWordAt(base, light + 260u) : GuestWordAt(base, texture + 28u);
        std::memcpy(o + 10, &hash, sizeof(hash));
        std::memcpy(o + 11, &light, sizeof(light));
        ++written;
    }
    return written;
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetClassicSceneLights(float* out, uint32_t capacity) {
    const auto& cb = Title();
    return cb.read_classic_scene_lights != nullptr ? cb.read_classic_scene_lights(out, capacity) : 0u;
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetClassicWeather(float* out, uint32_t capacity) {
    const auto& cb = Title();
    return cb.read_classic_weather != nullptr ? cb.read_classic_weather(out, capacity) : 0u;
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetClassicParticles(float* out, uint32_t capacity) {
    const auto& cb = Title();
    return cb.read_classic_particles != nullptr ? cb.read_classic_particles(out, capacity) : 0u;
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetClassicTrails(float* out, uint32_t capacity) {
    const auto& cb = Title();
    return cb.read_classic_trails != nullptr ? cb.read_classic_trails(out, capacity) : 0u;
}

}  // extern "C"
