#include "core/stated_entities.h"

#include <atomic>
#include <cstring>
#include <mutex>
#include <unordered_map>
#include <unordered_set>
#include <utility>
#include <vector>

namespace {

constexpr uint32_t kMaxEntityDeltas = 16384u;

std::mutex g_state_mutex;
std::mutex g_queue_mutex;
std::mutex g_staging_mutex;

// Producer step staging (protected by g_staging_mutex).
RefiiEntityFrameHeader g_staging_header{};
std::vector<RefiiEntityDelta> g_staging_dynamics;
std::vector<RefiiAttachmentRecord> g_staging_attachments;
std::vector<std::pair<uint32_t, uint32_t>> g_staging_keys;
bool g_step_active = false;

// Producer diff state (protected by g_state_mutex; strict lock order: g_staging_mutex -> g_state_mutex -> g_queue_mutex).
std::unordered_map<uint32_t, RefiiEntityDelta> g_active_dynamics;
std::unordered_set<uint32_t> g_seen_scratch;
std::vector<uint32_t> g_despawn_scratch;
std::vector<RefiiEntityDelta> g_step_deltas;
std::vector<RefiiAttachmentRecord> g_cached_attachments;
std::vector<std::pair<uint32_t, uint32_t>> g_cached_keys;

// Host-drained delta ring & snapshots (protected exclusively by g_queue_mutex).
RefiiEntityDelta g_ring[kMaxEntityDeltas]{};
uint32_t g_head = 0u;
uint32_t g_count = 0u;
bool g_overflow = false;
bool g_resync_dirty = false;
bool g_resync_rebuild_needed = false;
std::vector<RefiiEntityDelta> g_resync_events;
size_t g_resync_cursor = 0u;

// Inline attachments and F3 comp-84 collectables snapshot (protected by g_queue_mutex).
std::vector<RefiiAttachmentRecord> g_active_attachments;
uint32_t g_attachment_generation = 1u;
std::vector<std::pair<uint32_t, uint32_t>> g_active_keys;

// Wait-free seqlocked header front buffer.
std::atomic<uint64_t> g_header_seq{0ull};
RefiiEntityFrameHeader g_header_front{};

// Tracks whether HighFrequencyUpdate published on this frame (cleared by FE/pause fallback).
constexpr uint32_t kMaxTwinEntitySlots = 16384u;
std::atomic<uint32_t> g_twin_entities[kMaxTwinEntitySlots]{};
std::atomic<bool> g_hf_published{false};

void PublishHeaderLocked(const RefiiEntityFrameHeader& header) {
  const uint64_t s = g_header_seq.load(std::memory_order_relaxed);
  g_header_seq.store(s + 1ull, std::memory_order_release);
  std::atomic_thread_fence(std::memory_order_release);
  g_header_front = header;
  std::atomic_thread_fence(std::memory_order_release);
  g_header_seq.store(s + 2ull, std::memory_order_release);
}

void BuildResyncSnapshotStateLocked(std::vector<RefiiEntityDelta>& out) {
  out.clear();
  out.reserve(g_active_dynamics.size() + 2u);

  RefiiEntityDelta begin{};
  begin.kind = static_cast<uint8_t>(REFII_ENTITY_DELTA_RESYNC_BEGIN);
  out.push_back(begin);

  for (const auto& [addr, state] : g_active_dynamics) {
    (void)addr;
    RefiiEntityDelta spawn = state;
    spawn.kind = static_cast<uint8_t>(REFII_ENTITY_DELTA_SPAWN);
    spawn.change_mask = 0x7Fu;
    out.push_back(spawn);
  }

  RefiiEntityDelta done{};
  done.kind = static_cast<uint8_t>(REFII_ENTITY_DELTA_RESYNC_DONE);
  out.push_back(done);
}

bool CommitToQueueStateLocked(const RefiiEntityDelta* deltas, size_t count,
                              const std::vector<RefiiAttachmentRecord>* new_attachments,
                              const std::vector<std::pair<uint32_t, uint32_t>>* new_keys) {
  std::unique_lock<std::mutex> qlock(g_queue_mutex);

  if (new_attachments != nullptr) {
    g_active_attachments = *new_attachments;
    ++g_attachment_generation;
    if (g_attachment_generation == 0u || g_attachment_generation == REFII_STATED_UNCHANGED_SENTINEL) {
      g_attachment_generation = 1u;
    }
  }
  if (new_keys != nullptr) {
    g_active_keys = *new_keys;
  }

  if (g_overflow) {
    if (count > 0u && !g_resync_events.empty()) {
      g_resync_dirty = true;
    }
    if (g_resync_events.empty() || g_resync_rebuild_needed) {
      qlock.unlock();
      std::vector<RefiiEntityDelta> snap;
      BuildResyncSnapshotStateLocked(snap);
      qlock.lock();
      if (g_overflow && (g_resync_events.empty() || g_resync_rebuild_needed)) {
        g_resync_events = std::move(snap);
        g_resync_cursor = 0u;
        g_resync_dirty = false;
        g_resync_rebuild_needed = false;
      }
    }
    return g_overflow;
  }

  if (count > 0u) {
    if (static_cast<size_t>(g_count) + count > kMaxEntityDeltas) {
      qlock.unlock();
      std::vector<RefiiEntityDelta> snap;
      BuildResyncSnapshotStateLocked(snap);
      qlock.lock();
      g_overflow = true;
      g_head = 0u;
      g_count = 0u;
      g_resync_events = std::move(snap);
      g_resync_cursor = 0u;
      g_resync_dirty = false;
      g_resync_rebuild_needed = false;
      return true;
    }

    for (size_t i = 0u; i < count; ++i) {
      g_ring[(g_head + g_count) % kMaxEntityDeltas] = deltas[i];
      ++g_count;
    }
  }

  return g_overflow;
}

uint8_t ComputeChangeMask(const RefiiEntityDelta& prev, const RefiiEntityDelta& cur) {
  uint8_t mask = 0u;

  if (std::memcmp(prev.pos, cur.pos, sizeof(cur.pos)) != 0 ||
      std::memcmp(prev.ori, cur.ori, sizeof(cur.ori)) != 0 ||
      std::memcmp(prev.prev_pos, cur.prev_pos, sizeof(cur.prev_pos)) != 0 ||
      std::memcmp(prev.prev_ori, cur.prev_ori, sizeof(cur.prev_ori)) != 0 ||
      ((prev.flags ^ cur.flags) & REFII_ENTITY_FLAG_INTERPOLATE) != 0u) {
    mask |= REFII_ENTITY_CHANGE_TRANSFORM;
  }

  if (prev.model_hash != cur.model_hash) {
    mask |= REFII_ENTITY_CHANGE_MODEL;
  }

  if (std::memcmp(&prev.alpha, &cur.alpha, sizeof(float)) != 0 ||
      std::memcmp(&prev.camera_alpha, &cur.camera_alpha, sizeof(float)) != 0 ||
      std::memcmp(&prev.scale, &cur.scale, sizeof(float)) != 0 ||
      std::memcmp(prev.tint, cur.tint, sizeof(cur.tint)) != 0 ||
      prev.appearance_flags != cur.appearance_flags) {
    mask |= REFII_ENTITY_CHANGE_APPEARANCE;
  }

  if (prev.highlight_rgba != cur.highlight_rgba) {
    mask |= REFII_ENTITY_CHANGE_HIGHLIGHT;
  }

  if (prev.light_zone != cur.light_zone || prev.own_light_zone != cur.own_light_zone) {
    mask |= REFII_ENTITY_CHANGE_ZONE;
  }

  constexpr uint8_t kMetaFlagMask =
      REFII_ENTITY_FLAG_IS_PRINCIPAL | REFII_ENTITY_FLAG_IS_MULTIMESH | REFII_ENTITY_FLAG_HAS_INTERIOR_MESH;
  if (prev.unique_id != cur.unique_id ||
      prev.record_hash != cur.record_hash ||
      prev.caster_flags != cur.caster_flags ||
      ((prev.flags ^ cur.flags) & kMetaFlagMask) != 0u) {
    mask |= REFII_ENTITY_CHANGE_STATIC_META;
  }

  if (std::memcmp(&prev.draw_distance, &cur.draw_distance, sizeof(float)) != 0 ||
      std::memcmp(&prev.draw_fade_factor, &cur.draw_fade_factor, sizeof(float)) != 0 ||
      ((prev.flags ^ cur.flags) & REFII_ENTITY_FLAG_HAS_DRAW_RANGE) != 0u) {
    mask |= REFII_ENTITY_CHANGE_RANGE;
  }

  return mask;
}

bool AttachmentsDiffer(const std::vector<RefiiAttachmentRecord>& a,
                       const std::vector<RefiiAttachmentRecord>& b) {
  if (a.size() != b.size()) {
    return true;
  }
  if (a.empty()) {
    return false;
  }
  return std::memcmp(a.data(), b.data(), a.size() * sizeof(RefiiAttachmentRecord)) != 0;
}

}  // namespace

extern "C" {

void refii_bridge_entities_clear(void) {
  std::scoped_lock lock(g_staging_mutex, g_state_mutex, g_queue_mutex);
  g_staging_dynamics.clear();
  g_staging_attachments.clear();
  g_staging_keys.clear();
  g_step_active = false;

  g_active_dynamics.clear();
  g_step_deltas.clear();
  g_cached_attachments.clear();
  g_cached_keys.clear();

  g_head = 0u;
  g_count = 0u;
  g_overflow = false;
  g_resync_dirty = false;
  g_resync_rebuild_needed = false;
  g_resync_events.clear();
  g_resync_cursor = 0u;

  g_active_attachments.clear();
  ++g_attachment_generation;
  if (g_attachment_generation == 0u || g_attachment_generation == REFII_STATED_UNCHANGED_SENTINEL) {
    g_attachment_generation = 1u;
  }
  g_active_keys.clear();

  RefiiEntityFrameHeader empty{};
  PublishHeaderLocked(empty);
  g_hf_published.store(false, std::memory_order_release);
}

void refii_bridge_entities_notify_destroyed(uint32_t entity_addr) {
  if (entity_addr == 0u) {
    return;
  }
  std::lock_guard<std::mutex> lock(g_state_mutex);
  auto it = g_active_dynamics.find(entity_addr);
  if (it == g_active_dynamics.end()) {
    return;
  }

  RefiiEntityDelta despawn{};
  despawn.kind = static_cast<uint8_t>(REFII_ENTITY_DELTA_DESPAWN);
  despawn.entity_addr = it->second.entity_addr;
  despawn.unique_id = it->second.unique_id;
  despawn.record_hash = it->second.record_hash;
  g_active_dynamics.erase(it);
  CommitToQueueStateLocked(&despawn, 1u, nullptr, nullptr);
}

void refii_bridge_entities_begin_step(uint64_t sim_tick, uint32_t guest_frame, uint32_t hero_p1_addr,
                                      uint32_t hero_p2_addr, uint32_t hero_p1_zone,
                                      uint32_t hero_p2_zone, uint32_t dog_p1_addr,
                                      uint32_t dog_p2_addr, uint16_t frame_flags) {
  std::lock_guard<std::mutex> lock(g_staging_mutex);
  g_staging_header.sim_tick = sim_tick;
  g_staging_header.guest_frame = guest_frame;
  g_staging_header.hero_p1_addr = hero_p1_addr;
  g_staging_header.hero_p2_addr = hero_p2_addr;
  g_staging_header.hero_p1_zone = hero_p1_zone;
  g_staging_header.hero_p2_zone = hero_p2_zone;
  g_staging_header.dog_p1_addr = dog_p1_addr;
  g_staging_header.dog_p2_addr = dog_p2_addr;
  g_staging_header.active_dynamic_count = 0u;
  g_staging_header.flags = frame_flags;

  g_staging_dynamics.clear();
  g_staging_attachments.clear();
  g_staging_keys.clear();
  g_step_active = true;
}

void refii_bridge_entities_submit_dynamic(const RefiiEntityDelta* state) {
  std::lock_guard<std::mutex> lock(g_staging_mutex);
  if (!g_step_active || state == nullptr || state->entity_addr == 0u) {
    return;
  }
  g_staging_dynamics.push_back(*state);
}

void refii_bridge_entities_submit_attachment(const RefiiAttachmentRecord* record) {
  std::lock_guard<std::mutex> lock(g_staging_mutex);
  if (!g_step_active || record == nullptr || record->child_addr == 0u || record->parent_addr == 0u) {
    return;
  }
  g_staging_attachments.push_back(*record);
}

void refii_bridge_entities_submit_collected_key(uint32_t entity_addr, uint32_t mask) {
  std::lock_guard<std::mutex> lock(g_staging_mutex);
  if (!g_step_active || entity_addr == 0u || mask == 0u) {
    return;
  }
  g_staging_keys.emplace_back(entity_addr, mask);
}

void refii_bridge_entities_end_step(void) {
  std::scoped_lock lock(g_staging_mutex, g_state_mutex);
  if (!g_step_active) {
    return;
  }
  g_step_active = false;
  g_step_deltas.clear();
  g_seen_scratch.clear();
  if (g_staging_dynamics.size() > g_seen_scratch.bucket_count()) {
    g_seen_scratch.reserve(g_staging_dynamics.size());
  }

  for (const RefiiEntityDelta& raw : g_staging_dynamics) {
    const uint32_t addr = raw.entity_addr;
    if (!g_seen_scratch.insert(addr).second) {
      continue;  // Ignore duplicate submissions in the same walk.
    }

    auto it = g_active_dynamics.find(addr);
    if (it == g_active_dynamics.end()) {
      RefiiEntityDelta spawn = raw;
      spawn.kind = static_cast<uint8_t>(REFII_ENTITY_DELTA_SPAWN);
      spawn.change_mask = 0x7Fu;
      g_active_dynamics.emplace(addr, spawn);
      g_step_deltas.push_back(spawn);
    } else {
      const uint8_t mask = ComputeChangeMask(it->second, raw);
      if (mask != 0u) {
        RefiiEntityDelta update = raw;
        update.kind = static_cast<uint8_t>(REFII_ENTITY_DELTA_UPDATE);
        update.change_mask = mask;
        it->second = update;
        g_step_deltas.push_back(update);
      }
    }
  }

  g_despawn_scratch.clear();
  for (const auto& [addr, _] : g_active_dynamics) {
    if (g_seen_scratch.find(addr) == g_seen_scratch.end()) {
      g_despawn_scratch.push_back(addr);
    }
  }
  for (uint32_t addr : g_despawn_scratch) {
    auto it = g_active_dynamics.find(addr);
    if (it != g_active_dynamics.end()) {
      RefiiEntityDelta despawn{};
      despawn.kind = static_cast<uint8_t>(REFII_ENTITY_DELTA_DESPAWN);
      despawn.entity_addr = it->second.entity_addr;
      despawn.unique_id = it->second.unique_id;
      despawn.record_hash = it->second.record_hash;
      g_active_dynamics.erase(it);
      g_step_deltas.push_back(despawn);
    }
  }

  const bool att_changed = AttachmentsDiffer(g_cached_attachments, g_staging_attachments);
  if (att_changed) {
    g_cached_attachments = g_staging_attachments;
  }
  const bool keys_changed = (g_cached_keys != g_staging_keys);
  if (keys_changed) {
    g_cached_keys = g_staging_keys;
  }

  const bool overflowed = CommitToQueueStateLocked(
      g_step_deltas.data(),
      g_step_deltas.size(),
      att_changed ? &g_cached_attachments : nullptr,
      keys_changed ? &g_cached_keys : nullptr);
  g_step_deltas.clear();

  const size_t active_count = g_active_dynamics.size();
  g_staging_header.active_dynamic_count =
      static_cast<uint16_t>(active_count > 0xFFFFu ? 0xFFFFu : active_count);
  if (overflowed) {
    g_staging_header.flags |= REFII_ENTITY_FRAME_RESYNC;
  }
  PublishHeaderLocked(g_staging_header);
}

uint32_t refii_bridge_entities_drain(RefiiEntityFrameHeader* out_header, RefiiEntityDelta* out_deltas,
                                     uint32_t max_deltas) {
  if (out_header != nullptr) {
    refii_bridge_entities_read_header(out_header);
  }
  if (out_deltas == nullptr || max_deltas == 0u) {
    return 0u;
  }

  std::unique_lock<std::mutex> lock(g_queue_mutex, std::try_to_lock);
  if (!lock.owns_lock()) {
    return 0u;
  }
  if (g_overflow) {
    if (g_resync_events.empty()) {
      if (out_header != nullptr) {
        out_header->flags |= REFII_ENTITY_FRAME_RESYNC;
      }
      return 0u;
    }
    uint32_t written = 0u;
    while (g_resync_cursor < g_resync_events.size() && written < max_deltas) {
      out_deltas[written++] = g_resync_events[g_resync_cursor++];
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
    if (out_header != nullptr && g_overflow) {
      out_header->flags |= REFII_ENTITY_FRAME_RESYNC;
    }
    return written;
  }

  const uint32_t take = g_count < max_deltas ? g_count : max_deltas;
  for (uint32_t i = 0u; i < take; ++i) {
    out_deltas[i] = g_ring[(g_head + i) % kMaxEntityDeltas];
  }
  g_head = (g_head + take) % kMaxEntityDeltas;
  g_count -= take;
  return take;
}

void refii_bridge_entities_read_header(RefiiEntityFrameHeader* out_header) {
  if (out_header == nullptr) {
    return;
  }
  for (;;) {
    const uint64_t s1 = g_header_seq.load(std::memory_order_acquire);
    if ((s1 & 1ull) != 0ull) {
      continue;
    }
    const RefiiEntityFrameHeader snapshot = g_header_front;
    std::atomic_thread_fence(std::memory_order_acquire);
    const uint64_t s2 = g_header_seq.load(std::memory_order_acquire);
    if (s1 == s2) {
      *out_header = snapshot;
      return;
    }
  }
}

uint32_t refii_bridge_entities_get_attachments(uint32_t known_generation, uint32_t* out_generation,
                                               RefiiAttachmentRecord* out_records,
                                               uint32_t max_records) {
  std::lock_guard<std::mutex> lock(g_queue_mutex);
  if (out_generation != nullptr) {
    *out_generation = g_attachment_generation;
  }
  if (known_generation != 0u && known_generation == g_attachment_generation) {
    return REFII_STATED_UNCHANGED_SENTINEL;
  }
  if (out_records == nullptr || max_records == 0u) {
    return 0u;
  }
  const uint32_t total = static_cast<uint32_t>(g_active_attachments.size());
  const uint32_t take = total < max_records ? total : max_records;
  if (take > 0u) {
    std::memcpy(out_records, g_active_attachments.data(), take * sizeof(RefiiAttachmentRecord));
  }
  return take;
}

uint32_t refii_bridge_entities_get_collected_keys(uint32_t* out_pairs, uint32_t capacity) {
  if (out_pairs == nullptr || capacity < 2u) {
    return 0u;
  }
  std::lock_guard<std::mutex> lock(g_queue_mutex);
  uint32_t pairs = 0u;
  for (const auto& [addr, mask] : g_active_keys) {
    if ((pairs * 2u) + 2u > capacity) {
      break;
    }
    out_pairs[pairs * 2u] = addr;
    out_pairs[(pairs * 2u) + 1u] = mask;
    ++pairs;
  }
  return pairs;
}

void refii_bridge_entities_mark_hf_published(void) {
  g_hf_published.store(true, std::memory_order_release);
}

int32_t refii_bridge_entities_consume_hf_published(void) {
  return g_hf_published.exchange(false, std::memory_order_acq_rel) ? 1 : 0;
}

void refii_bridge_world_twin_entity_set(uint32_t twin_index, uint32_t entity) {
  if (twin_index < kMaxTwinEntitySlots && entity != 0u) {
    g_twin_entities[twin_index].store(entity, std::memory_order_relaxed);
  }
}

uint32_t refii_bridge_world_twin_entity_lookup(uint32_t twin_index) {
  return twin_index < kMaxTwinEntitySlots
             ? g_twin_entities[twin_index].load(std::memory_order_relaxed)
             : 0u;
}

void refii_bridge_world_twin_entities_clear(void) {
  for (std::atomic<uint32_t>& slot : g_twin_entities) {
    slot.store(0u, std::memory_order_relaxed);
  }
}

}  // extern "C"
