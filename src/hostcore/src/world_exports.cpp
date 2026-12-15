// refii — unified FX mesh & entity metadata C ABI exports (entity UID, cloth distance,
// mesh parts, interior meshes, skeleton key, anim walk stats, FX meshes).

#include <atomic>
#include <cstdint>
#include <cstring>

#include "core/payload_bridge.h"
#include "core/twin_matrix_state.h"
#include "guest_span.h"
#include "host_abi.h"
#include "host_core.h"

namespace refii::hostcore {

AnimWalkCounters& SharedAnimWalkCounters() {
    static AnimWalkCounters counters;
    return counters;
}

}  // namespace refii::hostcore

namespace {

using refii::hostcore::GuestByteAt;
using refii::hostcore::GuestReader;
using refii::hostcore::GuestWordAt;
using refii::hostcore::ReadGuestWords;
using refii::hostcore::SafeKernelMemory;
using refii::hostcore::SharedAnimWalkCounters;
using refii::hostcore::Title;

inline bool Plausible(uint32_t addr) { return addr >= 0x10000u && addr < 0xC0000000u; }

bool ReadMeshRecordsVector(const uint8_t* base, uint32_t entity,
                           const refii::hostcore::TitleCallbacks& cb,
                           uint32_t* out_begin, uint32_t* out_end) {
    if (!Plausible(entity) || cb.find_component == nullptr) {
        return false;
    }
    constexpr uint8_t kMultiMeshId = 5u;
    if (cb.comp5_check_bitmask &&
        ((GuestWordAt(base, entity + 0x24u + (kMultiMeshId / 32u) * 4u) >> (kMultiMeshId % 32u)) &
         1u) == 0u) {
        return false;
    }
    const uint32_t component = cb.find_component(base, entity, kMultiMeshId);
    if (!Plausible(component)) {
        return false;
    }
    const uint32_t begin = GuestWordAt(base, component + cb.comp5_begin_offset);
    const uint32_t end = GuestWordAt(base, component + cb.comp5_end_offset);
    const uint32_t cap = GuestWordAt(base, component + cb.comp5_cap_offset);
    if (!Plausible(begin) || end <= begin || cap < end || ((end - begin) % 64u) != 0u ||
        ((cap - begin) % 64u) != 0u || (end - begin) > 0x10000u) {
        return false;
    }
    *out_begin = begin;
    *out_end = end;
    return true;
}

void ReadGuestFloats(const uint8_t* base, uint32_t at, float* to, uint32_t count) {
    if (count == 0u || !Plausible(at)) {
        std::memset(to, 0, count * sizeof(float));
        return;
    }
    uint32_t words[16];
    ReadGuestWords(GuestReader{base}, at, words, count);
    std::memcpy(to, words, count * sizeof(float));
}

}  // namespace

extern "C" {

REFII_HOST_ABI_EXPORT uint64_t RefiiHostGetEntityUid(uint32_t entity) {
    auto* memory = SafeKernelMemory();
    const uint8_t* base = memory != nullptr ? memory->virtual_membase() : nullptr;
    const auto& cb = Title();
    if (base == nullptr || !Plausible(entity)) {
        return 0u;
    }
    const uint32_t off = cb.entity_uid_offset;
    return (static_cast<uint64_t>(GuestWordAt(base, entity + off)) << 32) |
           GuestWordAt(base, entity + off + 4u);
}

REFII_HOST_ABI_EXPORT int RefiiHostGetEntityClothDistance(uint32_t entity, float* out_distance) {
    if (out_distance == nullptr) {
        return 0;
    }
    auto* memory = SafeKernelMemory();
    const uint8_t* base = memory != nullptr ? memory->virtual_membase() : nullptr;
    const auto& cb = Title();
    if (base == nullptr || !Plausible(entity) || cb.find_component == nullptr) {
        return 0;
    }
    const uint32_t renderable = cb.find_component(base, entity, 3u);
    if (!Plausible(renderable)) {
        return 0;
    }
    const uint32_t raw = GuestWordAt(base, renderable + cb.cloth_distance_offset);
    std::memcpy(out_distance, &raw, sizeof(*out_distance));
    return 1;
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetEntityMeshParts(uint32_t entity, uint32_t* out_hashes,
                                                           uint32_t max_hashes, uint32_t* out_total) {
    if (out_total != nullptr) {
        *out_total = 0u;
    }
    if (out_hashes == nullptr || max_hashes == 0u) {
        return 0u;
    }
    auto* memory = SafeKernelMemory();
    const uint8_t* base = memory != nullptr ? memory->virtual_membase() : nullptr;
    const auto& cb = Title();
    uint32_t begin = 0u, end = 0u;
    if (base == nullptr || !ReadMeshRecordsVector(base, entity, cb, &begin, &end)) {
        return 0u;
    }
    const uint32_t total = (end - begin) / 64u;
    if (out_total != nullptr) {
        *out_total = total;
    }
    const uint32_t bulk = total < 64u ? total : 64u;
    uint32_t rec_words[64u * 16u];
    if (bulk == total && total > 0u) {
        ReadGuestWords(GuestReader{base}, begin, rec_words, total * 16u);
    }
    uint32_t written = 0u;
    for (uint32_t idx = 0u; idx < total && written < max_hashes; ++idx) {
        const uint32_t hash = (bulk == total) ? rec_words[idx * 16u + 1u]
                                              : GuestWordAt(base, begin + idx * 64u + 4u);
        if (hash != 0u) {
            out_hashes[written++] = hash;
        }
    }
    return written;
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetEntityInteriorMeshes(uint32_t entity, uint32_t* out_hashes,
                                                                uint32_t max_hashes) {
    if (out_hashes == nullptr || max_hashes == 0u) {
        return 0u;
    }
    auto* memory = SafeKernelMemory();
    const uint8_t* base = memory != nullptr ? memory->virtual_membase() : nullptr;
    const auto& cb = Title();
    uint32_t begin = 0u, end = 0u;
    if (base == nullptr || !ReadMeshRecordsVector(base, entity, cb, &begin, &end)) {
        return 0u;
    }
    const uint32_t total = (end - begin) / 64u;
    const uint32_t bulk = total < 64u ? total : 64u;
    uint32_t rec_words[64u * 16u];
    if (bulk == total && total > 0u) {
        ReadGuestWords(GuestReader{base}, begin, rec_words, total * 16u);
    }
    uint32_t written = 0u;
    for (uint32_t idx = 0u; idx < total && written < max_hashes; ++idx) {
        const uint32_t hash = (bulk == total) ? rec_words[idx * 16u + 1u]
                                              : GuestWordAt(base, begin + idx * 64u + 4u);
        bool is_interior = false;
        if (cb.comp5_interior_mask != 0u) {
            const uint32_t word_idx = cb.comp5_interior_offset / 4u;
            const uint32_t w = (bulk == total) ? rec_words[idx * 16u + word_idx]
                                               : GuestWordAt(base, begin + idx * 64u + cb.comp5_interior_offset);
            is_interior = (w & cb.comp5_interior_mask) != 0u;
        } else {
            const uint32_t word_idx = cb.comp5_interior_offset / 4u;
            const uint32_t byte_shift = (3u - (cb.comp5_interior_offset & 3u)) * 8u;
            is_interior = (bulk == total)
                ? ((rec_words[idx * 16u + word_idx] >> byte_shift) & 0xFFu) != 0u
                : GuestByteAt(base, begin + idx * 64u + cb.comp5_interior_offset) != 0u;
        }
        if (hash != 0u && is_interior) {
            out_hashes[written++] = hash;
        }
    }
    return written;
}

REFII_HOST_ABI_EXPORT uint64_t RefiiHostGetEntitySkeletonKey(uint32_t entity) {
    auto* memory = SafeKernelMemory();
    const uint8_t* base = memory != nullptr ? memory->virtual_membase() : nullptr;
    const auto& cb = Title();
    if (base == nullptr || !Plausible(entity) || cb.read_skeleton_key == nullptr) {
        return 0u;
    }
    return cb.read_skeleton_key(base, entity);
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetAnimWalkStats(uint32_t* out_words, uint32_t capacity) {
    const auto& cb = Title();
    const uint32_t min_cap = cb.anim_walk_stats_five_required ? 5u : 4u;
    if (out_words == nullptr || capacity < min_cap) {
        return 0u;
    }
    auto& s = SharedAnimWalkCounters();
    s.enabled.store(true, std::memory_order_relaxed);
    out_words[0] = static_cast<uint32_t>(s.no_component_bit.load(std::memory_order_relaxed));
    out_words[1] = static_cast<uint32_t>(s.component_unresolved.load(std::memory_order_relaxed));
    out_words[2] = static_cast<uint32_t>(s.controller_found.load(std::memory_order_relaxed));
    out_words[3] = static_cast<uint32_t>(s.empty_list.load(std::memory_order_relaxed));
    if (capacity < 5u) {
        return 4u;
    }
    out_words[4] = static_cast<uint32_t>(s.linked.load(std::memory_order_relaxed));
    return 5u;
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetFxMeshes(float* out, uint32_t capacity) {
    constexpr uint32_t kFxMeshFloats = 24u;
    constexpr uint32_t kMaxFxMeshes = 1024u;
    if (out == nullptr || capacity < 1u) {
        return 0u;
    }
    out[0] = 0.0f;
    auto* memory = SafeKernelMemory();
    const uint8_t* base = memory != nullptr ? memory->virtual_membase() : nullptr;
    const auto& cb = Title();
    if (base == nullptr || cb.fx_twin_table == nullptr) {
        return 0u;
    }
    uint32_t table = 0u;
    uint32_t table_end = 0u;
    if (cb.fx_twin_table(base, &table, &table_end) == 0u || !Plausible(table)) {
        return 1u;
    }
    uint32_t used = 1u;
    uint32_t meshes = 0u;
    if (cb.use_stated_fx_meshes) {
        uint32_t descriptors[kMaxFxMeshes];
        uint64_t since[kMaxFxMeshes];
        const uint32_t stated = refii_bridge_fx_meshes_with_since(descriptors, since, kMaxFxMeshes);
        for (uint32_t i = 0u; i < stated && used + kFxMeshFloats <= capacity; ++i) {
            const uint32_t descriptor = descriptors[i];
            const uint32_t handle = GuestWordAt(base, descriptor + 4u);
            if (handle == 0u || handle == 0xFFFFFFFFu || handle > 0x100000u) {
                continue;
            }
            const uint32_t twin = GuestWordAt(base, table + handle * 4u);
            if (!Plausible(twin)) {
                continue;
            }
            float* m = out + used;
            // The twin's world matrix as the guest's writers stated it (core/twin_matrix_state.h); none
            // stated yet (the table slot is published before the initialiser writes it) is no row.
            if (cb.stated_twin_matrix) {
                if (refii_bridge_twin_matrix(twin, m + 3) == 0u) {
                    continue;
                }
            } else {
                ReadGuestFloats(base, twin + 336u, m + 3, 12u);
            }
            std::memcpy(m + 0, &descriptor, sizeof(float));
            const uint32_t hash = GuestWordAt(base, descriptor + 128u);
            std::memcpy(m + 1, &hash, sizeof(float));
            m[2] = static_cast<float>(GuestWordAt(base, descriptor + 20u));
            refii_bridge_fx_mesh_look_since(since[i], handle, m + 15);
            ReadGuestFloats(base, twin + 284u, m + 20, 3u);
            m[23] = static_cast<float>(GuestWordAt(base, twin + 4u));
            used += kFxMeshFloats;
            ++meshes;
        }
    } else {
        static thread_local uint32_t pairs[kMaxFxMeshes * 2u];
        const uint32_t stated = refii_bridge_world_fx_meshes_read(pairs, kMaxFxMeshes);
        const uint32_t desc_vt = cb.fx_mesh_descriptor_vtable != nullptr ? cb.fx_mesh_descriptor_vtable() : 0u;
        const uint32_t table_cap = table_end >= table ? (table_end - table) / 4u : 0u;
        for (uint32_t i = 0u; i < stated && used + kFxMeshFloats <= capacity; ++i) {
            const uint32_t id = pairs[i * 2u];
            const uint32_t descriptor = pairs[i * 2u + 1u];
            if (id >= table_cap || GuestWordAt(base, descriptor) != desc_vt ||
                GuestWordAt(base, descriptor + 4u) != id) {
                continue;
            }
            const uint32_t twin = GuestWordAt(base, table + id * 4u);
            if (!Plausible(twin)) {
                continue;
            }
            float* m = out + used;
            std::memcpy(m + 0, &descriptor, sizeof(float));
            const uint32_t hash = GuestWordAt(base, descriptor + 128u);
            std::memcpy(m + 1, &hash, sizeof(float));
            m[2] = static_cast<float>(GuestWordAt(base, descriptor + 20u));
            ReadGuestFloats(base, twin + 336u, m + 3, 12u);
            ReadGuestFloats(base, twin + 256u, m + 15, 4u);
            const uint32_t state = GuestWordAt(base, twin + 176u);
            float alpha = 1.0f;
            if (Plausible(state)) {
                float lanes[3];
                ReadGuestFloats(base, state + 104u, lanes, 2u);
                ReadGuestFloats(base, state + 16u, lanes + 2, 1u);
                const float clamped = lanes[2] < 0.0f ? 0.0f : (lanes[2] > 1.0f ? 1.0f : lanes[2]);
                alpha = lanes[0] + (lanes[1] - lanes[0]) * clamped;
            }
            m[19] = alpha;
            ReadGuestFloats(base, twin + 284u, m + 20, 3u);
            m[23] = static_cast<float>(GuestWordAt(base, twin + 4u));
            used += kFxMeshFloats;
            ++meshes;
        }
    }
    out[0] = static_cast<float>(meshes);
    return used;
}

}  // extern "C"
