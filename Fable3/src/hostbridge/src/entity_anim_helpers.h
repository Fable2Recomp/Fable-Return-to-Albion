#pragma once

#include <cmath>
#include <cstdint>
#include <cstring>

#include "anim_batch_cache.h"
#include "guest_span.h"

namespace refii::fable3::anim {

inline constexpr uint32_t kHelperMaxBones = 512u;
inline constexpr uint32_t kHelperBoneMorphWordsPerBone = 8u;
inline constexpr uint32_t kHelperBoneMorphOutWords = 7u;

inline float BitsToFloat(uint32_t bits) noexcept {
    float v;
    std::memcpy(&v, &bits, sizeof(v));
    return v;
}

/// Reads bone parent indices from `skeleton+0x38` ({u32 name_hash, i32 parent}[count]) using
/// a single bulk `ReadGuestWords` copy and clamps out-of-range parent indices to -1.
template <typename Memory>
void ReadAndClampBoneParents(const Memory& memory, uint32_t skeleton, uint32_t count, int32_t* out_parents) {
    if (out_parents == nullptr || count == 0u || count > kHelperMaxBones) {
        return;
    }
    const uint32_t records_ptr = memory.Word(skeleton + 0x38u);
    if (records_ptr < 0x10000u || records_ptr >= 0xC0000000u) {
        for (uint32_t bone = 0u; bone < count; ++bone) {
            out_parents[bone] = -1;
        }
        return;
    }
    static thread_local uint32_t records[kHelperMaxBones * 2u];
    refii::hostcore::ReadGuestWords(memory, records_ptr, records, count * 2u);
    for (uint32_t bone = 0u; bone < count; ++bone) {
        const int32_t parent = static_cast<int32_t>(records[(bone * 2u) + 1u]);
        out_parents[bone] = (parent >= 0 && static_cast<uint32_t>(parent) < count) ? parent : -1;
    }
}

/// Bulk-copies the F3 dense bone-morph buffer (`bones * 8` u32 words) in a single pass and
/// extracts non-identity [bone, ox, oy, oz, sx, sy, sz] records.
template <typename Memory>
uint32_t BulkScanBoneMorph(const Memory& memory, uint32_t first, uint32_t bones, uint32_t* out_words,
                           uint32_t word_capacity) {
    if (out_words == nullptr || word_capacity < kHelperBoneMorphOutWords || bones == 0u || bones > kHelperMaxBones) {
        return 0u;
    }
    static thread_local uint32_t buf[kHelperMaxBones * kHelperBoneMorphWordsPerBone];
    refii::hostcore::ReadGuestWords(memory, first, buf, bones * kHelperBoneMorphWordsPerBone);

    const uint32_t max_entries = word_capacity / kHelperBoneMorphOutWords;
    uint32_t written = 0u;
    for (uint32_t bone = 0u; bone < bones && written < max_entries; ++bone) {
        const uint32_t base_idx = bone * kHelperBoneMorphWordsPerBone;
        bool identity = true;
        for (uint32_t lane = 0u; lane < 3u; ++lane) {
            if (BitsToFloat(buf[base_idx + lane]) != 0.0f ||
                BitsToFloat(buf[base_idx + 4u + lane]) != 1.0f) {
                identity = false;
                break;
            }
        }
        if (identity) {
            continue;
        }
        uint32_t* out = out_words + (written * kHelperBoneMorphOutWords);
        out[0] = bone;
        out[1] = buf[base_idx + 0u];
        out[2] = buf[base_idx + 1u];
        out[3] = buf[base_idx + 2u];
        out[4] = buf[base_idx + 4u];
        out[5] = buf[base_idx + 5u];
        out[6] = buf[base_idx + 6u];
        ++written;
    }
    return written;
}

/// Extracts sparse non-unit bone scales (`|s - 1.0f| > 1e-5f`) from 12-word guest bone transforms
/// (`+0x20` scale lane at words 8..10 per bone). Returns total non-unit bones found (even if output
/// buffer truncated) and writes up to `max_scales` elements.
inline uint32_t ExtractSparseNonUnitScales(const uint32_t* bone_words, uint32_t bone_count,
                                           refii::hostcore::RefiiSparseScale* out_scales,
                                           uint32_t max_scales, uint64_t* out_hash) {
    uint64_t hash = refii::hostcore::kRefiiFnv1aOffsetBasis;
    uint32_t total = 0u;
    if (bone_words == nullptr) {
        if (out_hash != nullptr) *out_hash = hash;
        return 0u;
    }
    for (uint32_t b = 0u; b < bone_count; ++b) {
        const uint32_t* w = bone_words + (b * 12u);
        const float sx = BitsToFloat(w[8]);
        const float sy = BitsToFloat(w[9]);
        const float sz = BitsToFloat(w[10]);
        if (std::fabs(sx - 1.0f) > 1e-5f ||
            std::fabs(sy - 1.0f) > 1e-5f ||
            std::fabs(sz - 1.0f) > 1e-5f) {
            hash = refii::hostcore::Fnv1aMixU32(hash, b);
            hash = refii::hostcore::Fnv1aMixU32(hash, w[8]);
            hash = refii::hostcore::Fnv1aMixU32(hash, w[9]);
            hash = refii::hostcore::Fnv1aMixU32(hash, w[10]);
            if (out_scales != nullptr && total < max_scales) {
                out_scales[total] = refii::hostcore::RefiiSparseScale{
                    static_cast<uint16_t>(b), 0u, sx, sy, sz};
            }
            ++total;
        }
    }
    if (out_hash != nullptr) {
        *out_hash = hash;
    }
    return total;
}

}  // namespace refii::fable3::anim
