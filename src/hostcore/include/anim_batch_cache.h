#pragma once

#include <cstddef>
#include <cstdint>
#include <mutex>
#include <unordered_map>

namespace refii::hostcore {

inline constexpr uint8_t kRefiiAnimStatusAnimUnchanged = 1u << 0;
inline constexpr uint8_t kRefiiAnimStatusPostOpsUnchanged = 1u << 1;
inline constexpr uint8_t kRefiiAnimStatusHasPostOpHeader = 1u << 2;
inline constexpr uint8_t kRefiiAnimStatusLeavesTruncated = 1u << 3;
inline constexpr uint8_t kRefiiAnimStatusPostOpsTruncated = 1u << 4;

inline constexpr uint32_t kRefiiAnimRequestWantPostOps = 1u << 0;
inline constexpr uint32_t kRefiiAnimRequestForceRefresh = 1u << 1;

inline constexpr uint32_t kRefiiPoseRequestSparseScales = 1u << 0;
inline constexpr uint32_t kRefiiPoseRequestFacialQuats = 1u << 1;
inline constexpr uint32_t kRefiiPoseRequestForceRefresh = 1u << 2;

inline constexpr uint8_t kRefiiPoseDeltaStatusUnchanged = 1u << 0;
inline constexpr uint8_t kRefiiPoseDeltaStatusScalesTruncated = 1u << 1;
inline constexpr uint8_t kRefiiPoseDeltaStatusFacialTruncated = 1u << 2;
inline constexpr uint8_t kRefiiPoseDeltaStatusInvalidRig = 1u << 3;

inline constexpr uint32_t kRefiiAnimLeafFlagsMask = 0xFFu;
inline constexpr uint32_t kRefiiAnimLeafPriorityShift = 8u;
inline constexpr uint32_t kRefiiAnimLeafPriorityMask = 0xFFFFu;
inline constexpr uint32_t kRefiiAnimLeafTrackShift = 24u;
inline constexpr uint32_t kRefiiAnimLeafTrackMask = 0xFFu;

/// Packs leaf[4]: bits 0..7 = flags/role, bits 8..23 = 16-bit priority (preserves 0x100/0x3FF),
/// bits 24..31 = 8-bit track. Shared across Fable 2 and Fable 3 host bridges (ABI 288+).
inline constexpr uint32_t PackAnimLeafFlags(
    uint32_t flags_and_role, uint32_t priority, uint32_t track) noexcept {
    return (flags_and_role & kRefiiAnimLeafFlagsMask) |
           ((priority & kRefiiAnimLeafPriorityMask) << kRefiiAnimLeafPriorityShift) |
           ((track & kRefiiAnimLeafTrackMask) << kRefiiAnimLeafTrackShift);
}

/// Per-entity header emitted by RefiiHostGetDirtyAnimStates.
struct RefiiAnimBatchHeader {
    uint32_t entity;
    uint32_t anim_flags;
    uint32_t leaf_offset;      // word offset into out_leaf_words (units of u32)
    uint32_t post_op_offset;   // word offset into out_post_op_words (units of u32)
    uint16_t leaf_count;       // number of 12-word leaves written (0 if unchanged)
    uint16_t post_op_count;    // number of variable-length ops after 13-word header
    uint8_t pose_gate;         // 0=held, 1=posed, 2=not stated
    uint8_t status;            // bit0=anim_unchanged, bit1=post_ops_unchanged,
                               // bit2=has_post_op_header, bit3=leaves_truncated,
                               // bit4=post_ops_truncated
    uint16_t reserved;
};
static_assert(sizeof(RefiiAnimBatchHeader) == 24, "RefiiAnimBatchHeader ABI size must stay 24 bytes");

/// Per-entity request passed to RefiiHostGetPoseDeltas.
struct RefiiPoseDeltaRequest {
    uint32_t entity;
    uint32_t request_flags;    // bit0=want_sparse_scales, bit1=want_facial_quats, bit2=force_refresh
};
static_assert(sizeof(RefiiPoseDeltaRequest) == 8, "RefiiPoseDeltaRequest ABI size must stay 8 bytes");

/// Per-entity header emitted by RefiiHostGetPoseDeltas.
struct RefiiPoseDeltaHeader {
    uint32_t entity;
    uint32_t scale_offset;     // element index into out_scales
    uint32_t facial_offset;    // element index into out_facial_quats
    uint16_t scale_count;
    uint16_t facial_count;
    uint8_t status;            // bit0=unchanged, bit1=scales_truncated,
                               // bit2=facial_truncated, bit3=invalid_rig
    uint8_t reserved0;
    uint16_t reserved1;
};
static_assert(sizeof(RefiiPoseDeltaHeader) == 20, "RefiiPoseDeltaHeader ABI size must stay 20 bytes");

/// Sparse non-unit bone scale emitted by RefiiHostGetPoseDeltas.
struct RefiiSparseScale {
    uint16_t guest_bone;
    uint16_t pad;
    float sx;
    float sy;
    float sz;
};
static_assert(sizeof(RefiiSparseScale) == 16, "RefiiSparseScale ABI size must stay 16 bytes");

/// Local facial bone quaternion (conj(parent_q) * bone_q) emitted for close-up F2 facial rigs.
struct RefiiFacialQuat {
    uint16_t guest_bone;
    uint16_t pad;
    float qx;
    float qy;
    float qz;
    float qw;
};
static_assert(sizeof(RefiiFacialQuat) == 20, "RefiiFacialQuat ABI size must stay 20 bytes");

/// Reusable facial bone / parent pair passed into RefiiHostGetPoseDeltas.
struct RefiiFacialBonePair {
    uint16_t guest_bone;
    int16_t parent_guest_bone;
};
static_assert(sizeof(RefiiFacialBonePair) == 4, "RefiiFacialBonePair ABI size must stay 4 bytes");

inline constexpr uint64_t kRefiiFnv1aOffsetBasis = 14695981039346656037ULL;
inline constexpr uint64_t kRefiiFnv1aPrime = 1099511628211ULL;

inline uint64_t Fnv1aMixU32(uint64_t hash, uint32_t value) noexcept {
    hash ^= static_cast<uint64_t>(value & 0xFFu);
    hash *= kRefiiFnv1aPrime;
    hash ^= static_cast<uint64_t>((value >> 8) & 0xFFu);
    hash *= kRefiiFnv1aPrime;
    hash ^= static_cast<uint64_t>((value >> 16) & 0xFFu);
    hash *= kRefiiFnv1aPrime;
    hash ^= static_cast<uint64_t>((value >> 24) & 0xFFu);
    hash *= kRefiiFnv1aPrime;
    return hash;
}

inline uint64_t Fnv1aMixWords(uint64_t hash, const uint32_t* words, uint32_t count) noexcept {
    if (words == nullptr || count == 0u) {
        return hash;
    }
    for (uint32_t i = 0u; i < count; ++i) {
        hash = Fnv1aMixU32(hash, words[i]);
    }
    return hash;
}

inline uint64_t Fnv1aMixBytes(uint64_t hash, const void* data, size_t size) noexcept {
    if (data == nullptr || size == 0u) {
        return hash;
    }
    const auto* bytes = static_cast<const uint8_t*>(data);
    for (size_t i = 0u; i < size; ++i) {
        hash ^= bytes[i];
        hash *= kRefiiFnv1aPrime;
    }
    return hash;
}

/// Thread-safe per-entity dirty-hash cache shared by RefiiHostGetDirtyAnimStates and RefiiHostGetPoseDeltas.
/// Cleared in RefiiHostClearStaticWorldState so recycled guest addresses across region changes never collide.
class RefiiAnimBatchCache {
public:
    class BatchScope {
    public:
        explicit BatchScope(const RefiiAnimBatchCache& cache) : lock_(cache.mutex_) {}
        BatchScope(const BatchScope&) = delete;
        BatchScope& operator=(const BatchScope&) = delete;

    private:
        std::unique_lock<std::mutex> lock_;
    };

    BatchScope LockBatch() const { return BatchScope(*this); }

    void Clear();
    void Erase(uint32_t entity);

    bool IsAnimUnchanged(uint32_t entity, uint64_t hash, uint32_t anim_flags, uint16_t leaf_count) const;
    void CommitAnim(uint32_t entity, uint64_t hash, uint32_t anim_flags, uint16_t leaf_count);
    bool IsAnimUnchangedUnlocked(uint32_t entity, uint64_t hash, uint32_t anim_flags, uint16_t leaf_count) const;
    void CommitAnimUnlocked(uint32_t entity, uint64_t hash, uint32_t anim_flags, uint16_t leaf_count);

    bool IsPostOpsUnchanged(uint32_t entity, uint64_t hash, uint16_t post_op_count, bool has_header) const;
    void CommitPostOps(uint32_t entity, uint64_t hash, uint16_t post_op_count, bool has_header);
    bool IsPostOpsUnchangedUnlocked(uint32_t entity, uint64_t hash, uint16_t post_op_count, bool has_header) const;
    void CommitPostOpsUnlocked(uint32_t entity, uint64_t hash, uint16_t post_op_count, bool has_header);

    bool IsPoseDeltaUnchanged(uint32_t entity, uint32_t block_ptr, uint64_t hash, uint32_t request_flags) const;
    void CommitPoseDelta(uint32_t entity, uint32_t block_ptr, uint64_t hash, uint32_t request_flags);
    bool IsPoseDeltaUnchangedUnlocked(uint32_t entity, uint32_t block_ptr, uint64_t hash, uint32_t request_flags) const;
    bool MatchesPoseDeltaBlockUnlocked(uint32_t entity, uint32_t block_ptr, uint32_t request_flags) const;
    void CommitPoseDeltaUnlocked(uint32_t entity, uint32_t block_ptr, uint64_t hash, uint32_t request_flags);

    bool TryGetMorphHash(uint32_t entity, uint32_t gen, uint32_t record, uint32_t entries, uint32_t entries_end,
                         uint32_t height_bits, uint64_t* out_hash) const;
    void CommitMorphHash(uint32_t entity, uint32_t gen, uint32_t record, uint32_t entries, uint32_t entries_end,
                         uint32_t height_bits, uint64_t hash);

    void RegisterFacialBones(uint64_t skeleton_key, const RefiiFacialBonePair* pairs, uint32_t count);
    uint32_t GetFacialBones(uint64_t skeleton_key, RefiiFacialBonePair* out_pairs, uint32_t max_pairs) const;
    uint32_t GetFacialBonesUnlocked(uint64_t skeleton_key, RefiiFacialBonePair* out_pairs, uint32_t max_pairs) const;

private:
    static constexpr uint32_t kMaxFacialBones = 64u;

    struct FacialSkeletonEntry {
        uint32_t count = 0u;
        RefiiFacialBonePair pairs[kMaxFacialBones]{};
    };

    struct Entry {
        uint64_t anim_hash = 0u;
        uint32_t anim_flags = 0u;
        uint16_t leaf_count = 0u;
        bool has_anim = false;

        uint64_t post_op_hash = 0u;
        uint16_t post_op_count = 0u;
        bool has_post_op_header = false;
        bool has_post_ops = false;

        uint32_t pose_block_ptr = 0u;
        uint32_t pose_request_flags = 0u;
        uint64_t pose_delta_hash = 0u;
        bool has_pose_delta = false;

        uint32_t morph_gen = 0u;
        uint32_t morph_record = 0u;
        uint32_t morph_entries = 0u;
        uint32_t morph_entries_end = 0u;
        uint32_t morph_height_bits = 0u;
        uint64_t morph_hash = 0u;
        bool has_morph = false;
    };

    mutable std::mutex mutex_;
    std::unordered_map<uint32_t, Entry> entries_;
    std::unordered_map<uint64_t, FacialSkeletonEntry> facial_skeletons_;
};

RefiiAnimBatchCache& AnimBatchCache();

}  // namespace refii::hostcore
