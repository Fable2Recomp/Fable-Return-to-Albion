#pragma once

#include <cmath>
#include <cstdint>
#include <cstring>
#include <mutex>
#include <unordered_map>
#include <unordered_set>
#include <vector>

namespace refii::hostcore {

/// Compact 32-byte sparse lifecycle event emitted by both Fable 2 and Fable 3 host bridges
/// for VFS-owned static world placements (Phase P4A).
struct RefiiStaticWorldEvent {
    uint8_t kind;          // 1 = LayerStateChanged, 2 = DeadEntityChanged, 3 = EntityBecameDynamic, 4 = StaticAppearanceChanged
    uint8_t flags;         // kind 1: active(1/0); kind 2: dead(1)/restored(0); kind 4: appearance_flags
    uint16_t pad;
    uint32_t entity_addr;  // kind 3/4: guest entity address
    uint64_t record_uid;   // kind 2/3/4: 64-bit guest UniqueId
    uint32_t record_hash;  // kind 2: resolved .save record hash; kind 3/4: 32-bit .save record hash
    uint32_t param0;       // kind 1: layer_hash; kind 4: highlight_rgba
    uint32_t param1;       // kind 4: alpha_bits (IEEE-754 float bits)
    uint32_t param2;       // kind 4: scale_bits (IEEE-754 float bits)
};
static_assert(sizeof(RefiiStaticWorldEvent) == 32, "RefiiStaticWorldEvent ABI size must stay 32 bytes");

enum class StaticWorldEventKind : uint8_t {
    LayerStateChanged = 1,
    DeadEntityChanged = 2,
    EntityBecameDynamic = 3,
    StaticAppearanceChanged = 4,
};

/// Title-agnostic thread-safe tracker for VFS-owned stationary `.save` records and sparse delta events.
class StaticWorldState {
public:
    static constexpr uint32_t kMaxQueuedEvents = 4096u;
    static constexpr uint32_t kMaxAuxScratch = 4096u;

    void Clear() {
        std::lock_guard<std::mutex> lock(mutex_);
        owned_records_.clear();
        baselines_.clear();
        uid_to_record_hash_.clear();
        prev_deactivated_layers_.clear();
        prev_dead_uids_.clear();
        head_ = 0u;
        count_ = 0u;
        armed_ = false;
        force_aux_sync_ = false;
    }

    void SetStaticOwnedRecords(const uint32_t* hashes, uint32_t count) {
        std::lock_guard<std::mutex> lock(mutex_);
        owned_records_.clear();
        baselines_.clear();
        uid_to_record_hash_.clear();
        prev_deactivated_layers_.clear();
        prev_dead_uids_.clear();
        head_ = 0u;
        count_ = 0u;
        if (hashes != nullptr && count > 0u) {
            owned_records_.reserve(count);
            for (uint32_t i = 0u; i < count; ++i) {
                if (hashes[i] != 0u) {
                    owned_records_.insert(hashes[i]);
                }
            }
        }
        armed_ = !owned_records_.empty();
        force_aux_sync_ = armed_;
    }

    bool IsArmed() const {
        std::lock_guard<std::mutex> lock(mutex_);
        return armed_;
    }

    bool ShouldSyncAuxiliaries(uint32_t walk_serial) {
        std::lock_guard<std::mutex> lock(mutex_);
        if (!armed_) {
            return false;
        }
        if (force_aux_sync_) {
            force_aux_sync_ = false;
            return true;
        }
        return (walk_serial % 15u) == 1u;
    }

    uint32_t DrainEvents(RefiiStaticWorldEvent* out, uint32_t max_events) {
        if (out == nullptr || max_events == 0u) {
            return 0u;
        }

        std::lock_guard<std::mutex> lock(mutex_);
        const uint32_t take = count_ < max_events ? count_ : max_events;
        for (uint32_t i = 0u; i < take; ++i) {
            out[i] = ring_[(head_ + i) % kMaxQueuedEvents];
        }
        head_ = (head_ + take) % kMaxQueuedEvents;
        count_ -= take;
        return take;
    }

    void SyncDeactivatedLayers(const uint32_t* hashes, uint32_t count) {
        std::lock_guard<std::mutex> lock(mutex_);
        if (!armed_) {
            return;
        }

        scratch_u32_.clear();
        if (hashes != nullptr && count > 0u) {
            scratch_u32_.reserve(count);
            for (uint32_t i = 0u; i < count; ++i) {
                const uint32_t h = hashes[i];
                if (h != 0u) {
                    scratch_u32_.insert(h);
                    if (prev_deactivated_layers_.find(h) == prev_deactivated_layers_.end()) {
                        PushLocked(RefiiStaticWorldEvent{
                            static_cast<uint8_t>(StaticWorldEventKind::LayerStateChanged),
                            0u,  // active = false (deactivated)
                            0u,
                            0u,
                            0ull,
                            0u,
                            h,
                            0u,
                            0u,
                        });
                    }
                }
            }
        }

        for (uint32_t prev_h : prev_deactivated_layers_) {
            if (scratch_u32_.find(prev_h) == scratch_u32_.end()) {
                PushLocked(RefiiStaticWorldEvent{
                    static_cast<uint8_t>(StaticWorldEventKind::LayerStateChanged),
                    1u,  // active = true (reactivated)
                    0u,
                    0u,
                    0ull,
                    0u,
                    prev_h,
                    0u,
                    0u,
                });
            }
        }

        prev_deactivated_layers_.swap(scratch_u32_);
    }

    void SyncDeadEntities(const uint64_t* uids, uint32_t count) {
        std::lock_guard<std::mutex> lock(mutex_);
        if (!armed_) {
            return;
        }

        scratch_u64_.clear();
        if (uids != nullptr && count > 0u) {
            scratch_u64_.reserve(count);
            for (uint32_t i = 0u; i < count; ++i) {
                const uint64_t uid = uids[i];
                if (uid != 0ull) {
                    scratch_u64_.insert(uid);
                    if (prev_dead_uids_.find(uid) == prev_dead_uids_.end()) {
                        PushLocked(RefiiStaticWorldEvent{
                            static_cast<uint8_t>(StaticWorldEventKind::DeadEntityChanged),
                            1u,  // dead = true
                            0u,
                            0u,
                            uid,
                            ResolveRecordHashLocked(uid),
                            0u,
                            0u,
                            0u,
                        });
                    }
                }
            }
        }

        for (uint64_t prev_uid : prev_dead_uids_) {
            if (scratch_u64_.find(prev_uid) == scratch_u64_.end()) {
                PushLocked(RefiiStaticWorldEvent{
                    static_cast<uint8_t>(StaticWorldEventKind::DeadEntityChanged),
                    0u,  // dead = false (restored by layer cycle)
                    0u,
                    0u,
                    prev_uid,
                    ResolveRecordHashLocked(prev_uid),
                    0u,
                    0u,
                    0u,
                });
            }
        }

        prev_dead_uids_.swap(scratch_u64_);
    }

    /// Evaluates whether a walked entity is an unchanged/appearance-only stationary VFS placement.
    /// Returns true if the entity row should be SKIPPED from the guest entity feed.
    bool TryConsumeStationaryStatic(
        uint32_t record_hash,
        uint64_t record_uid,
        uint32_t entity_addr,
        const uint32_t pos_bits[3],
        const uint32_t ori_bits[4],
        bool has_dynamic_component,
        uint32_t highlight_rgba,
        uint32_t alpha_bits,
        uint32_t scale_bits,
        uint32_t appearance_flags) {
        if (record_hash == 0u) {
            return false;
        }

        std::lock_guard<std::mutex> lock(mutex_);
        if (!armed_ || owned_records_.find(record_hash) == owned_records_.end()) {
            return false;
        }

        if (record_uid != 0ull) {
            uid_to_record_hash_[record_uid] = record_hash;
        }

        if (has_dynamic_component) {
            PromoteLocked(record_hash, record_uid, entity_addr);
            return false;
        }

        const float px = BitsToFloat(pos_bits[0]);
        const float py = BitsToFloat(pos_bits[1]);
        const float pz = BitsToFloat(pos_bits[2]);
        const float qx = BitsToFloat(ori_bits[0]);
        const float qy = BitsToFloat(ori_bits[1]);
        const float qz = BitsToFloat(ori_bits[2]);
        const float qw = BitsToFloat(ori_bits[3]);

        auto it = baselines_.find(record_hash);
        if (it == baselines_.end()) {
            Baseline b{};
            b.px = px; b.py = py; b.pz = pz;
            b.qx = qx; b.qy = qy; b.qz = qz; b.qw = qw;
            b.highlight_rgba = highlight_rgba;
            b.alpha_bits = alpha_bits;
            b.scale_bits = scale_bits;
            b.appearance_flags = appearance_flags;
            baselines_.emplace(record_hash, b);

            if (highlight_rgba != 0x000000FFu || alpha_bits != 0x3F800000u ||
                scale_bits != 0x3F800000u || (appearance_flags & 1u) == 0u) {
                PushLocked(RefiiStaticWorldEvent{
                    static_cast<uint8_t>(StaticWorldEventKind::StaticAppearanceChanged),
                    static_cast<uint8_t>(appearance_flags & 0xFFu),
                    0u,
                    entity_addr,
                    record_uid,
                    record_hash,
                    highlight_rgba,
                    alpha_bits,
                    scale_bits,
                });
            }
            return true;
        }

        Baseline& b = it->second;
        const float dx = px - b.px;
        const float dy = py - b.py;
        const float dz = pz - b.pz;
        const float dot = std::fabs((qx * b.qx) + (qy * b.qy) + (qz * b.qz) + (qw * b.qw));
        if (((dx * dx) + (dy * dy) + (dz * dz)) > 0.0004f || dot < 0.9995f) {
            PromoteLocked(record_hash, record_uid, entity_addr);
            return false;
        }

        if (highlight_rgba != b.highlight_rgba ||
            alpha_bits != b.alpha_bits ||
            scale_bits != b.scale_bits ||
            appearance_flags != b.appearance_flags) {
            b.highlight_rgba = highlight_rgba;
            b.alpha_bits = alpha_bits;
            b.scale_bits = scale_bits;
            b.appearance_flags = appearance_flags;
            PushLocked(RefiiStaticWorldEvent{
                static_cast<uint8_t>(StaticWorldEventKind::StaticAppearanceChanged),
                static_cast<uint8_t>(appearance_flags & 0xFFu),
                0u,
                entity_addr,
                record_uid,
                record_hash,
                highlight_rgba,
                alpha_bits,
                scale_bits,
            });
        }

        return true;
    }

private:
    struct Baseline {
        float px, py, pz;
        float qx, qy, qz, qw;
        uint32_t highlight_rgba;
        uint32_t alpha_bits;
        uint32_t scale_bits;
        uint32_t appearance_flags;
    };

    static float BitsToFloat(uint32_t bits) {
        float v;
        std::memcpy(&v, &bits, sizeof(v));
        return v;
    }

    uint32_t ResolveRecordHashLocked(uint64_t uid) const {
        auto it = uid_to_record_hash_.find(uid);
        if (it != uid_to_record_hash_.end()) {
            return it->second;
        }
        return (uid >> 32) == 0ull ? static_cast<uint32_t>(uid) : 0u;
    }

    void PromoteLocked(uint32_t record_hash, uint64_t record_uid, uint32_t entity_addr) {
        owned_records_.erase(record_hash);
        baselines_.erase(record_hash);
        PushLocked(RefiiStaticWorldEvent{
            static_cast<uint8_t>(StaticWorldEventKind::EntityBecameDynamic),
            0u,
            0u,
            entity_addr,
            record_uid,
            record_hash,
            0u,
            0u,
            0u,
        });
    }

    void PushLocked(const RefiiStaticWorldEvent& ev) {
        if (count_ == kMaxQueuedEvents) {
            head_ = (head_ + 1u) % kMaxQueuedEvents;
            --count_;
        }
        ring_[(head_ + count_) % kMaxQueuedEvents] = ev;
        ++count_;
    }

    mutable std::mutex mutex_;
    std::unordered_set<uint32_t> owned_records_;
    std::unordered_map<uint32_t, Baseline> baselines_;
    std::unordered_map<uint64_t, uint32_t> uid_to_record_hash_;
    std::unordered_set<uint32_t> prev_deactivated_layers_;
    std::unordered_set<uint64_t> prev_dead_uids_;
    std::unordered_set<uint32_t> scratch_u32_;
    std::unordered_set<uint64_t> scratch_u64_;
    RefiiStaticWorldEvent ring_[kMaxQueuedEvents]{};
    uint32_t head_ = 0u;
    uint32_t count_ = 0u;
    bool armed_ = false;
    bool force_aux_sync_ = false;
};

inline StaticWorldState& StaticWorld() {
    static StaticWorldState instance;
    return instance;
}

}  // namespace refii::hostcore
