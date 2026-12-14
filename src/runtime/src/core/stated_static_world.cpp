#include "core/stated_static_world.h"

#include <cmath>
#include <cstring>
#include <mutex>
#include <unordered_map>
#include <unordered_set>
#include <vector>

namespace {

constexpr uint32_t kMaxQueuedEvents = 16384u;
constexpr uint32_t kDefaultHighlightRgba = 0x000000FFu;
constexpr uint32_t kDefaultFloatOneBits = 0x3F800000u;
constexpr uint32_t kDefaultTintRgba8 = 0xFFFFFFFFu;

struct StaticBaseline {
  float px = 0.0f;
  float py = 0.0f;
  float pz = 0.0f;
  float qx = 0.0f;
  float qy = 0.0f;
  float qz = 0.0f;
  float qw = 1.0f;
  uint32_t entity_addr = 0u;
  uint64_t record_uid = 0ull;
  uint32_t highlight_rgba = kDefaultHighlightRgba;
  uint32_t alpha_bits = kDefaultFloatOneBits;
  uint32_t cam_alpha_bits = kDefaultFloatOneBits;
  uint32_t scale_bits = kDefaultFloatOneBits;
  uint32_t tint_rgba8 = kDefaultTintRgba8;
  uint32_t appearance_flags = 1u;
  uint32_t light_zone = 0u;
  uint32_t own_light_zone = 0u;
};

struct PromotedRecord {
  uint32_t entity_addr = 0u;
  uint64_t record_uid = 0ull;
  uint32_t record_hash = 0u;
};

struct HostStandingPos {
  float px = 0.0f;
  float py = 0.0f;
  float pz = 0.0f;
};

float BitsToFloat(uint32_t bits) {
  float v = 0.0f;
  std::memcpy(&v, &bits, sizeof(v));
  return v;
}

std::mutex g_producer_mutex;
std::mutex g_queue_mutex;
thread_local bool tl_holds_step_lock = false;

class ConditionalProducerLock {
 public:
  ConditionalProducerLock() : owns_(!tl_holds_step_lock) {
    if (owns_) {
      g_producer_mutex.lock();
    }
  }
  ~ConditionalProducerLock() {
    if (owns_) {
      g_producer_mutex.unlock();
    }
  }
  ConditionalProducerLock(const ConditionalProducerLock&) = delete;
  ConditionalProducerLock& operator=(const ConditionalProducerLock&) = delete;

 private:
  bool owns_;
};

// Producer-owned state (protected exclusively by g_producer_mutex).
std::unordered_set<uint32_t> g_owned_records;
std::unordered_map<uint32_t, HostStandingPos> g_host_positions;
std::unordered_map<uint32_t, StaticBaseline> g_baselines;
std::unordered_map<uint32_t, PromotedRecord> g_promoted_records;
std::unordered_map<uint64_t, uint32_t> g_uid_to_record_hash;
/// Entities whose guest stated a model other than the one their definition placed. Their
/// records draw through the dynamic path, which carries the live model; kept across region
/// resets because the guest states the model once, when the entity activates.
std::unordered_set<uint64_t> g_model_stated_uids;
std::unordered_set<uint32_t> g_prev_deactivated_layers;
std::unordered_set<uint64_t> g_prev_dead_uids;
std::unordered_set<uint32_t> g_scratch_u32;
std::unordered_set<uint64_t> g_scratch_u64;
std::vector<RefiiStaticWorldEvent> g_step_events;
bool g_armed = false;
bool g_force_aux_sync = false;
uint32_t g_owned_generation = 0u;

// Host-drained queue state (protected exclusively by g_queue_mutex).
// Strict lock order: g_producer_mutex -> g_queue_mutex. drain() ONLY acquires g_queue_mutex.
RefiiStaticWorldEvent g_ring[kMaxQueuedEvents]{};
uint32_t g_head = 0u;
uint32_t g_count = 0u;
bool g_overflow = false;
std::vector<RefiiStaticWorldEvent> g_resync_events;
size_t g_resync_cursor = 0u;
bool g_resync_dirty = false;
bool g_resync_rebuild_needed = false;

uint32_t ResolveRecordHashLocked(uint64_t uid) {
  auto it = g_uid_to_record_hash.find(uid);
  if (it != g_uid_to_record_hash.end()) {
    return it->second;
  }
  const uint32_t low = static_cast<uint32_t>(uid);
  if ((uid >> 32) == 0ull) {
    return low;
  }
  if (low != 0u && g_owned_records.find(low) != g_owned_records.end()) {
    return low;
  }
  return 0u;
}

RefiiStaticWorldEvent MakeAppearanceEvent(uint32_t record_hash, uint64_t record_uid, uint32_t entity_addr,
                                          uint32_t highlight_rgba, uint32_t alpha_bits, uint32_t cam_alpha_bits,
                                          uint32_t scale_bits, uint32_t tint_rgba8, uint32_t appearance_flags) {
  RefiiStaticWorldEvent ev{};
  ev.kind = static_cast<uint8_t>(REFII_STATIC_WORLD_APPEARANCE);
  ev.flags = static_cast<uint8_t>(appearance_flags & 0xFFu);
  ev.entity_addr = entity_addr;
  ev.record_uid = record_uid;
  ev.record_hash = record_hash;
  ev.param0 = highlight_rgba;
  ev.param1 = alpha_bits;
  ev.param2 = scale_bits;
  ev.param3 = cam_alpha_bits;
  ev.param4 = tint_rgba8;
  return ev;
}

RefiiStaticWorldEvent MakeZoneEvent(uint32_t record_hash, uint64_t record_uid, uint32_t entity_addr,
                                    uint32_t light_zone, uint32_t own_light_zone) {
  RefiiStaticWorldEvent ev{};
  ev.kind = static_cast<uint8_t>(REFII_STATIC_WORLD_ZONE_RESOLVED);
  ev.entity_addr = entity_addr;
  ev.record_uid = record_uid;
  ev.record_hash = record_hash;
  ev.param0 = light_zone;
  ev.param1 = own_light_zone;
  return ev;
}

bool HasNonDefaultAppearance(uint32_t highlight_rgba, uint32_t alpha_bits, uint32_t cam_alpha_bits,
                             uint32_t scale_bits, uint32_t tint_rgba8, uint32_t appearance_flags) {
  return highlight_rgba != kDefaultHighlightRgba || alpha_bits != kDefaultFloatOneBits ||
         cam_alpha_bits != kDefaultFloatOneBits || scale_bits != kDefaultFloatOneBits ||
         tint_rgba8 != kDefaultTintRgba8 || (appearance_flags & 0x07u) != 1u;
}

void BuildResyncSnapshotProducerLocked(std::vector<RefiiStaticWorldEvent>& out) {
  out.clear();

  RefiiStaticWorldEvent begin{};
  begin.kind = static_cast<uint8_t>(REFII_STATIC_WORLD_RESYNC_BEGIN);
  out.push_back(begin);

  for (uint32_t layer_hash : g_prev_deactivated_layers) {
    RefiiStaticWorldEvent ev{};
    ev.kind = static_cast<uint8_t>(REFII_STATIC_WORLD_LAYER_STATE);
    ev.flags = 0u;
    ev.param0 = layer_hash;
    out.push_back(ev);
  }

  for (uint64_t uid : g_prev_dead_uids) {
    RefiiStaticWorldEvent ev{};
    ev.kind = static_cast<uint8_t>(REFII_STATIC_WORLD_DEAD_ENTITY);
    ev.flags = 1u;
    ev.record_uid = uid;
    ev.record_hash = ResolveRecordHashLocked(uid);
    out.push_back(ev);
  }

  for (const auto& [hash, promoted] : g_promoted_records) {
    RefiiStaticWorldEvent ev{};
    ev.kind = static_cast<uint8_t>(REFII_STATIC_WORLD_BECAME_DYNAMIC);
    ev.entity_addr = promoted.entity_addr;
    ev.record_uid = promoted.record_uid;
    ev.record_hash = promoted.record_hash;
    out.push_back(ev);
  }

  for (const auto& [record_hash, b] : g_baselines) {
    out.push_back(
        MakeZoneEvent(record_hash, b.record_uid, b.entity_addr, b.light_zone, b.own_light_zone));
    if (HasNonDefaultAppearance(b.highlight_rgba, b.alpha_bits, b.cam_alpha_bits, b.scale_bits,
                                b.tint_rgba8, b.appearance_flags)) {
      out.push_back(MakeAppearanceEvent(record_hash, b.record_uid, b.entity_addr,
                                        b.highlight_rgba, b.alpha_bits, b.cam_alpha_bits,
                                        b.scale_bits, b.tint_rgba8, b.appearance_flags));
    }
  }

  RefiiStaticWorldEvent done{};
  done.kind = static_cast<uint8_t>(REFII_STATIC_WORLD_RESYNC_DONE);
  out.push_back(done);
}

void CommitEventsProducerLocked(const RefiiStaticWorldEvent* events, size_t count) {
  std::unique_lock<std::mutex> qlock(g_queue_mutex);
  if (g_overflow) {
    if (count > 0u && !g_resync_events.empty()) {
      g_resync_dirty = true;
    }
    if (g_resync_events.empty() || g_resync_rebuild_needed) {
      qlock.unlock();
      std::vector<RefiiStaticWorldEvent> snap;
      BuildResyncSnapshotProducerLocked(snap);
      qlock.lock();
      if (g_overflow && (g_resync_events.empty() || g_resync_rebuild_needed)) {
        g_resync_events = std::move(snap);
        g_resync_cursor = 0u;
        g_resync_dirty = false;
        g_resync_rebuild_needed = false;
      }
    }
    return;
  }

  if (count == 0u) {
    return;
  }

  if (static_cast<size_t>(g_count) + count > kMaxQueuedEvents) {
    qlock.unlock();
    std::vector<RefiiStaticWorldEvent> snap;
    BuildResyncSnapshotProducerLocked(snap);
    qlock.lock();
    g_overflow = true;
    g_head = 0u;
    g_count = 0u;
    g_resync_events = std::move(snap);
    g_resync_cursor = 0u;
    g_resync_dirty = false;
    g_resync_rebuild_needed = false;
    return;
  }

  for (size_t i = 0u; i < count; ++i) {
    g_ring[(g_head + g_count) % kMaxQueuedEvents] = events[i];
    ++g_count;
  }
}

void PushLocked(const RefiiStaticWorldEvent& ev) {
  if (tl_holds_step_lock) {
    g_step_events.push_back(ev);
    return;
  }
  CommitEventsProducerLocked(&ev, 1u);
}

void PromoteLocked(uint32_t record_hash, uint64_t record_uid, uint32_t entity_addr) {
  g_owned_records.erase(record_hash);
  g_host_positions.erase(record_hash);
  g_baselines.erase(record_hash);
  g_promoted_records[record_hash] = PromotedRecord{entity_addr, record_uid, record_hash};
  RefiiStaticWorldEvent ev{};
  ev.kind = static_cast<uint8_t>(REFII_STATIC_WORLD_BECAME_DYNAMIC);
  ev.entity_addr = entity_addr;
  ev.record_uid = record_uid;
  ev.record_hash = record_hash;
  PushLocked(ev);
}

void ResetAllLocked() {
  g_owned_records.clear();
  g_host_positions.clear();
  g_baselines.clear();
  g_promoted_records.clear();
  g_uid_to_record_hash.clear();
  g_prev_deactivated_layers.clear();
  g_prev_dead_uids.clear();
  g_step_events.clear();
  g_armed = false;
  g_force_aux_sync = false;

  std::lock_guard<std::mutex> qlock(g_queue_mutex);
  g_resync_events.clear();
  g_resync_cursor = 0u;
  g_head = 0u;
  g_count = 0u;
  g_overflow = false;
  g_resync_dirty = false;
  g_resync_rebuild_needed = false;
}

}  // namespace

extern "C" {

void refii_bridge_static_world_begin_step(void) {
  if (!tl_holds_step_lock) {
    g_producer_mutex.lock();
    tl_holds_step_lock = true;
    g_step_events.clear();
  }
}

void refii_bridge_static_world_end_step(void) {
  if (tl_holds_step_lock) {
    if (!g_step_events.empty()) {
      CommitEventsProducerLocked(g_step_events.data(), g_step_events.size());
      g_step_events.clear();
    } else {
      CommitEventsProducerLocked(nullptr, 0u);
    }
    tl_holds_step_lock = false;
    g_producer_mutex.unlock();
  }
}

void refii_bridge_static_world_clear(void) {
  ConditionalProducerLock lock;
  ResetAllLocked();
  ++g_owned_generation;
}

void refii_bridge_static_world_set_owned_records_with_positions(
    const uint32_t* hashes, const float* guest_positions_xyz, uint32_t count) {
  ConditionalProducerLock lock;
  ResetAllLocked();
  if (hashes != nullptr && count > 0u) {
    g_owned_records.reserve(count);
    if (guest_positions_xyz != nullptr) {
      g_host_positions.reserve(count);
    }
    for (uint32_t i = 0u; i < count; ++i) {
      const uint32_t h = hashes[i];
      if (h != 0u) {
        g_owned_records.insert(h);
        if (guest_positions_xyz != nullptr) {
          const float hx = guest_positions_xyz[i * 3u + 0u];
          const float hy = guest_positions_xyz[i * 3u + 1u];
          const float hz = guest_positions_xyz[i * 3u + 2u];
          if (std::isfinite(hx) && std::isfinite(hy) && std::isfinite(hz)) {
            g_host_positions[h] = HostStandingPos{hx, hy, hz};
          }
        }
      }
    }
  }
  g_armed = !g_owned_records.empty();
  g_force_aux_sync = g_armed;
  ++g_owned_generation;
}

void refii_bridge_static_world_set_owned_records(const uint32_t* hashes, uint32_t count) {
  refii_bridge_static_world_set_owned_records_with_positions(hashes, nullptr, count);
}

uint32_t refii_bridge_static_world_generation(void) {
  ConditionalProducerLock lock;
  return g_owned_generation;
}

int32_t refii_bridge_static_world_is_armed(void) {
  ConditionalProducerLock lock;
  return g_armed ? 1 : 0;
}

int32_t refii_bridge_static_world_is_owned(uint32_t record_hash) {
  if (record_hash == 0u) {
    return 0;
  }
  ConditionalProducerLock lock;
  return (g_armed && g_owned_records.find(record_hash) != g_owned_records.end()) ? 1 : 0;
}

uint32_t refii_bridge_static_world_owned_count(void) {
  ConditionalProducerLock lock;
  return static_cast<uint32_t>(g_owned_records.size());
}

int32_t refii_bridge_static_world_should_sync_auxiliaries(uint32_t walk_serial) {
  ConditionalProducerLock lock;
  if (!g_armed) {
    return 0;
  }
  if (g_force_aux_sync) {
    g_force_aux_sync = false;
    return 1;
  }
  return (walk_serial % 15u) == 1u ? 1 : 0;
}

void refii_bridge_static_world_sync_deactivated_layers(const uint32_t* hashes, uint32_t count) {
  ConditionalProducerLock lock;
  if (!g_armed) {
    return;
  }

  g_scratch_u32.clear();
  if (hashes != nullptr && count > 0u) {
    g_scratch_u32.reserve(count);
    for (uint32_t i = 0u; i < count; ++i) {
      const uint32_t h = hashes[i];
      if (h != 0u) {
        g_scratch_u32.insert(h);
        if (g_prev_deactivated_layers.find(h) == g_prev_deactivated_layers.end()) {
          RefiiStaticWorldEvent ev{};
          ev.kind = static_cast<uint8_t>(REFII_STATIC_WORLD_LAYER_STATE);
          ev.flags = 0u;
          ev.param0 = h;
          PushLocked(ev);
        }
      }
    }
  }

  for (uint32_t prev_h : g_prev_deactivated_layers) {
    if (g_scratch_u32.find(prev_h) == g_scratch_u32.end()) {
      RefiiStaticWorldEvent ev{};
      ev.kind = static_cast<uint8_t>(REFII_STATIC_WORLD_LAYER_STATE);
      ev.flags = 1u;
      ev.param0 = prev_h;
      PushLocked(ev);
    }
  }

  g_prev_deactivated_layers.swap(g_scratch_u32);
}

void refii_bridge_static_world_sync_dead_entities(const uint64_t* uids, uint32_t count) {
  ConditionalProducerLock lock;
  if (!g_armed) {
    return;
  }

  g_scratch_u64.clear();
  if (uids != nullptr && count > 0u) {
    g_scratch_u64.reserve(count);
    for (uint32_t i = 0u; i < count; ++i) {
      const uint64_t uid = uids[i];
      if (uid != 0ull) {
        g_scratch_u64.insert(uid);
        if (g_prev_dead_uids.find(uid) == g_prev_dead_uids.end()) {
          RefiiStaticWorldEvent ev{};
          ev.kind = static_cast<uint8_t>(REFII_STATIC_WORLD_DEAD_ENTITY);
          ev.flags = 1u;
          ev.record_uid = uid;
          ev.record_hash = ResolveRecordHashLocked(uid);
          PushLocked(ev);
        }
      }
    }
  }

  for (uint64_t prev_uid : g_prev_dead_uids) {
    if (g_scratch_u64.find(prev_uid) == g_scratch_u64.end()) {
      RefiiStaticWorldEvent ev{};
      ev.kind = static_cast<uint8_t>(REFII_STATIC_WORLD_DEAD_ENTITY);
      ev.flags = 0u;
      ev.record_uid = prev_uid;
      ev.record_hash = ResolveRecordHashLocked(prev_uid);
      PushLocked(ev);
    }
  }

  g_prev_dead_uids.swap(g_scratch_u64);
}

void refii_bridge_static_world_state_model_changed(uint64_t record_uid) {
  if (record_uid == 0ull) {
    return;
  }
  ConditionalProducerLock lock;
  g_model_stated_uids.insert(record_uid);
}

int32_t refii_bridge_static_world_try_consume_stationary(
    uint32_t record_hash,
    uint64_t record_uid,
    uint32_t entity_addr,
    const uint32_t* pos_bits,
    const uint32_t* ori_bits,
    int32_t has_dynamic_component,
    uint32_t highlight_rgba,
    uint32_t alpha_bits,
    uint32_t cam_alpha_bits,
    uint32_t scale_bits,
    uint32_t tint_rgba8,
    uint32_t appearance_flags,
    uint32_t light_zone,
    uint32_t own_light_zone) {
  if (record_hash == 0u || pos_bits == nullptr || ori_bits == nullptr) {
    return 0;
  }

  ConditionalProducerLock lock;
  if (!g_armed || g_owned_records.find(record_hash) == g_owned_records.end()) {
    return 0;
  }

  if (record_uid != 0ull) {
    g_uid_to_record_hash.try_emplace(record_uid, record_hash);
  }

  if (has_dynamic_component != 0 ||
      (record_uid != 0ull && g_model_stated_uids.find(record_uid) != g_model_stated_uids.end())) {
    PromoteLocked(record_hash, record_uid, entity_addr);
    return 0;
  }

  const float px = BitsToFloat(pos_bits[0]);
  const float py = BitsToFloat(pos_bits[1]);
  const float pz = BitsToFloat(pos_bits[2]);
  const float qx = BitsToFloat(ori_bits[0]);
  const float qy = BitsToFloat(ori_bits[1]);
  const float qz = BitsToFloat(ori_bits[2]);
  const float qw = BitsToFloat(ori_bits[3]);

  auto it = g_baselines.find(record_hash);
  if (it == g_baselines.end()) {
    const auto host_it = g_host_positions.find(record_hash);
    if (host_it != g_host_positions.end()) {
      const float hdx = px - host_it->second.px;
      const float hdy = py - host_it->second.py;
      const float hdz = pz - host_it->second.pz;
      if (((hdx * hdx) + (hdy * hdy) + (hdz * hdz)) > 0.01f) {
        PromoteLocked(record_hash, record_uid, entity_addr);
        return 0;
      }
    }

    StaticBaseline b{};
    b.px = px;
    b.py = py;
    b.pz = pz;
    b.qx = qx;
    b.qy = qy;
    b.qz = qz;
    b.qw = qw;
    b.entity_addr = entity_addr;
    b.record_uid = record_uid;
    b.highlight_rgba = highlight_rgba;
    b.alpha_bits = alpha_bits;
    b.cam_alpha_bits = cam_alpha_bits;
    b.scale_bits = scale_bits;
    b.tint_rgba8 = tint_rgba8;
    b.appearance_flags = appearance_flags;
    b.light_zone = light_zone;
    b.own_light_zone = own_light_zone;
    g_baselines.emplace(record_hash, b);

    PushLocked(MakeZoneEvent(record_hash, record_uid, entity_addr, light_zone, own_light_zone));

    if (HasNonDefaultAppearance(highlight_rgba, alpha_bits, cam_alpha_bits, scale_bits,
                                tint_rgba8, appearance_flags)) {
      PushLocked(MakeAppearanceEvent(record_hash, record_uid, entity_addr, highlight_rgba,
                                     alpha_bits, cam_alpha_bits, scale_bits, tint_rgba8,
                                     appearance_flags));
    }
    return 1;
  }

  StaticBaseline& b = it->second;
  const float dx = px - b.px;
  const float dy = py - b.py;
  const float dz = pz - b.pz;
  const float dot = std::fabs((qx * b.qx) + (qy * b.qy) + (qz * b.qz) + (qw * b.qw));
  if (((dx * dx) + (dy * dy) + (dz * dz)) > 0.0004f || dot < 0.9995f) {
    PromoteLocked(record_hash, record_uid, entity_addr);
    return 0;
  }

  b.entity_addr = entity_addr;
  if (record_uid != 0ull) {
    b.record_uid = record_uid;
  }

  if (light_zone != b.light_zone || own_light_zone != b.own_light_zone) {
    b.light_zone = light_zone;
    b.own_light_zone = own_light_zone;
    PushLocked(MakeZoneEvent(record_hash, record_uid, entity_addr, light_zone, own_light_zone));
  }

  if (highlight_rgba != b.highlight_rgba || alpha_bits != b.alpha_bits ||
      cam_alpha_bits != b.cam_alpha_bits || scale_bits != b.scale_bits ||
      tint_rgba8 != b.tint_rgba8 || appearance_flags != b.appearance_flags) {
    b.highlight_rgba = highlight_rgba;
    b.alpha_bits = alpha_bits;
    b.cam_alpha_bits = cam_alpha_bits;
    b.scale_bits = scale_bits;
    b.tint_rgba8 = tint_rgba8;
    b.appearance_flags = appearance_flags;
    PushLocked(MakeAppearanceEvent(record_hash, record_uid, entity_addr, highlight_rgba,
                                   alpha_bits, cam_alpha_bits, scale_bits, tint_rgba8,
                                   appearance_flags));
  }

  return 1;
}

uint32_t refii_bridge_static_world_drain(RefiiStaticWorldEvent* out_events, uint32_t max_events) {
  if (out_events == nullptr || max_events == 0u) {
    return 0u;
  }

  std::unique_lock<std::mutex> lock(g_queue_mutex, std::try_to_lock);
  if (!lock.owns_lock()) {
    return 0u;
  }
  if (g_overflow) {
    if (g_resync_events.empty()) {
      return 0u;
    }
    uint32_t written = 0u;
    while (g_resync_cursor < g_resync_events.size() && written < max_events) {
      out_events[written++] = g_resync_events[g_resync_cursor++];
    }
    if (g_resync_cursor >= g_resync_events.size()) {
      g_resync_events.clear();
      g_resync_cursor = 0u;
      if (g_resync_dirty) {
        g_resync_dirty = false;
        g_resync_rebuild_needed = true;
      } else {
        g_overflow = false;
        g_resync_rebuild_needed = false;
      }
    }
    return written;
  }

  const uint32_t take = g_count < max_events ? g_count : max_events;
  for (uint32_t i = 0u; i < take; ++i) {
    out_events[i] = g_ring[(g_head + i) % kMaxQueuedEvents];
  }
  g_head = (g_head + take) % kMaxQueuedEvents;
  g_count -= take;
  return take;
}

}  // extern "C"
