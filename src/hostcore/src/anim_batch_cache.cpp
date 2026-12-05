#include "anim_batch_cache.h"

namespace refii::hostcore {

void RefiiAnimBatchCache::Clear() {
    std::lock_guard<std::mutex> lock(mutex_);
    entries_.clear();
    facial_skeletons_.clear();
}

void RefiiAnimBatchCache::Erase(uint32_t entity) {
    if (entity == 0u) {
        return;
    }
    std::lock_guard<std::mutex> lock(mutex_);
    entries_.erase(entity);
}

bool RefiiAnimBatchCache::IsAnimUnchanged(uint32_t entity, uint64_t hash, uint32_t anim_flags,
                                          uint16_t leaf_count) const {
    if (entity == 0u) {
        return false;
    }
    std::lock_guard<std::mutex> lock(mutex_);
    const auto it = entries_.find(entity);
    if (it == entries_.end() || !it->second.has_anim) {
        return false;
    }
    const Entry& entry = it->second;
    return entry.anim_hash == hash && entry.anim_flags == anim_flags && entry.leaf_count == leaf_count;
}

void RefiiAnimBatchCache::CommitAnim(uint32_t entity, uint64_t hash, uint32_t anim_flags,
                                     uint16_t leaf_count) {
    if (entity == 0u) {
        return;
    }
    std::lock_guard<std::mutex> lock(mutex_);
    Entry& entry = entries_[entity];
    entry.anim_hash = hash;
    entry.anim_flags = anim_flags;
    entry.leaf_count = leaf_count;
    entry.has_anim = true;
}

bool RefiiAnimBatchCache::IsPostOpsUnchanged(uint32_t entity, uint64_t hash, uint16_t post_op_count,
                                             bool has_header) const {
    if (entity == 0u) {
        return false;
    }
    std::lock_guard<std::mutex> lock(mutex_);
    const auto it = entries_.find(entity);
    if (it == entries_.end() || !it->second.has_post_ops) {
        return false;
    }
    const Entry& entry = it->second;
    return entry.post_op_hash == hash &&
           entry.post_op_count == post_op_count &&
           entry.has_post_op_header == has_header;
}

void RefiiAnimBatchCache::CommitPostOps(uint32_t entity, uint64_t hash, uint16_t post_op_count,
                                        bool has_header) {
    if (entity == 0u) {
        return;
    }
    std::lock_guard<std::mutex> lock(mutex_);
    Entry& entry = entries_[entity];
    entry.post_op_hash = hash;
    entry.post_op_count = post_op_count;
    entry.has_post_op_header = has_header;
    entry.has_post_ops = true;
}

bool RefiiAnimBatchCache::IsPoseDeltaUnchanged(uint32_t entity, uint32_t block_ptr, uint64_t hash,
                                               uint32_t request_flags) const {
    if (entity == 0u) {
        return false;
    }
    std::lock_guard<std::mutex> lock(mutex_);
    const auto it = entries_.find(entity);
    if (it == entries_.end() || !it->second.has_pose_delta) {
        return false;
    }
    const Entry& entry = it->second;
    return entry.pose_block_ptr == block_ptr &&
           entry.pose_delta_hash == hash &&
           entry.pose_request_flags == request_flags;
}

void RefiiAnimBatchCache::CommitPoseDelta(uint32_t entity, uint32_t block_ptr, uint64_t hash,
                                          uint32_t request_flags) {
    if (entity == 0u) {
        return;
    }
    std::lock_guard<std::mutex> lock(mutex_);
    Entry& entry = entries_[entity];
    entry.pose_block_ptr = block_ptr;
    entry.pose_delta_hash = hash;
    entry.pose_request_flags = request_flags;
    entry.has_pose_delta = true;
}

RefiiAnimBatchCache& AnimBatchCache() {
    static RefiiAnimBatchCache instance;
    return instance;
}

void RefiiAnimBatchCache::RegisterFacialBones(uint64_t skeleton_key, const RefiiFacialBonePair* pairs,
                                              uint32_t count) {
    if (skeleton_key == 0u || pairs == nullptr || count == 0u) {
        return;
    }
    const uint32_t take = count < kMaxFacialBones ? count : kMaxFacialBones;
    std::lock_guard<std::mutex> lock(mutex_);
    FacialSkeletonEntry& dst = facial_skeletons_[skeleton_key];
    dst.count = take;
    for (uint32_t i = 0u; i < take; ++i) {
        dst.pairs[i] = pairs[i];
    }
}

uint32_t RefiiAnimBatchCache::GetFacialBones(uint64_t skeleton_key, RefiiFacialBonePair* out_pairs,
                                             uint32_t max_pairs) const {
    if (skeleton_key == 0u || out_pairs == nullptr || max_pairs == 0u) {
        return 0u;
    }
    std::lock_guard<std::mutex> lock(mutex_);
    const auto it = facial_skeletons_.find(skeleton_key);
    if (it == facial_skeletons_.end()) {
        return 0u;
    }
    const uint32_t take = it->second.count < max_pairs ? it->second.count : max_pairs;
    for (uint32_t i = 0u; i < take; ++i) {
        out_pairs[i] = it->second.pairs[i];
    }
    return take;
}

}  // namespace refii::hostcore
