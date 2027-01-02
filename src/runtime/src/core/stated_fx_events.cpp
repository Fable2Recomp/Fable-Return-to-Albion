#include "core/stated_fx_events.h"

#include <algorithm>
#include <cstring>
#include <mutex>
#include <unordered_map>
#include <unordered_set>
#include <vector>

namespace {

static_assert(sizeof(RefiiFxEvent) == 96u, "RefiiFxEvent ABI size must stay 96 bytes");

constexpr uint32_t kMaxQueuedEvents = 4096u;
constexpr uint32_t kMaxSplineFloats = 65536u;

struct SplineSlot {
  uint32_t emitter_id = 0u;
  uint32_t flags = 0u;
  std::vector<float> points;
  uint32_t q_index = 0u;
};

struct ActiveEntry {
  uint64_t uid = 0u;
  uint32_t handle = 0u;
  uint32_t name_hash = 0u;
  uint32_t owner_entity = 0u;
  uint32_t attached_entity = 0u;
  uint32_t owner_record_hash = 0u;
  uint32_t scene = 0u;
  uint32_t flags = 0u;
  bool registered_in_manager = false;
  uint8_t missing_reconcile_passes = 0u;
  bool has_pos = false;
  bool has_orient = false;
  uint8_t emitted_initial_mask = 0u;
  bool has_fade = false;
  bool has_saturation = false;
  bool suppressed = false;
  float pos[3] = {0.0f, 0.0f, 0.0f};
  float orient[4] = {0.0f, 0.0f, 0.0f, 1.0f};
  float color[4] = {1.0f, 1.0f, 1.0f, 1.0f};
  float scale = 1.0f;
  float fade_seconds = 0.0f;
  uint32_t flushes = 0u;
  std::vector<SplineSlot> splines;
  // Unread queue coalescing indices (1-based index into g_queue; 0 = none queued).
  uint32_t q_transform = 0u;
  uint32_t q_color = 0u;
  uint32_t q_alpha = 0u;
  uint32_t q_scale = 0u;
};

std::mutex g_lock;
uint64_t g_next_uid = 1u;
std::unordered_map<uint32_t, ActiveEntry> g_active;
std::vector<RefiiFxEvent> g_queue;
std::vector<float> g_spline_arena;
bool g_overflow = false;
std::vector<RefiiFxEvent> g_resync_events;
std::vector<float> g_resync_points;
size_t g_resync_cursor = 0u;
std::unordered_set<uint32_t> g_host_owned_fx_records;

void ResetCoalesceIndices(ActiveEntry& e) {
  e.q_transform = 0u;
  e.q_color = 0u;
  e.q_alpha = 0u;
  e.q_scale = 0u;
  for (SplineSlot& slot : e.splines) {
    slot.q_index = 0u;
  }
}

void ResetAllCoalesceIndices() {
  for (auto& [_, entry] : g_active) {
    ResetCoalesceIndices(entry);
  }
}

void TriggerOverflow() {
  g_overflow = true;
  g_queue.clear();
  g_spline_arena.clear();
  g_resync_events.clear();
  g_resync_points.clear();
  g_resync_cursor = 0u;
  ResetAllCoalesceIndices();
}

bool TryPushEvent(const RefiiFxEvent& ev, uint32_t* out_idx_plus_one = nullptr) {
  if (g_overflow) {
    return false;
  }
  if (g_queue.size() >= kMaxQueuedEvents) {
    TriggerOverflow();
    return false;
  }
  g_queue.push_back(ev);
  if (out_idx_plus_one != nullptr) {
    *out_idx_plus_one = static_cast<uint32_t>(g_queue.size());
  }
  return true;
}

ActiveEntry& EnsureEntry(uint32_t handle) {
  auto it = g_active.find(handle);
  if (it != g_active.end()) {
    return it->second;
  }
  ActiveEntry entry{};
  entry.uid = g_next_uid++;
  entry.handle = handle;
  auto [inserted, _] = g_active.emplace(handle, std::move(entry));
  return inserted->second;
}

void EnqueueHandleKillOnly(const ActiveEntry& entry) {
  RefiiFxEvent ev{};
  ev.uid = entry.uid;
  ev.handle = entry.handle;
  ev.kind = REFII_FX_EVENT_KILL;
  ev.name_hash = entry.name_hash;
  ev.owner_entity = entry.owner_entity;
  ev.attached_entity = entry.attached_entity;
  ev.scene = entry.scene;
  ev.reserved = entry.owner_record_hash;
  TryPushEvent(ev);
}

void EnqueueKillEvent(const ActiveEntry& entry) {
  EnqueueHandleKillOnly(entry);
  if (entry.owner_record_hash != 0u && entry.owner_entity != 0u) {
    RefiiFxEvent act{};
    act.kind = REFII_FX_EVENT_ENTITY_FX_ACTIVE;
    act.name_hash = entry.owner_record_hash;
    act.owner_entity = entry.owner_entity;
    TryPushEvent(act);
  }
}

void BuildResyncSnapshot() {
  g_resync_events.clear();
  g_resync_points.clear();
  g_resync_cursor = 0u;

  RefiiFxEvent begin{};
  begin.kind = REFII_FX_EVENT_RESYNC_BEGIN;
  g_resync_events.push_back(begin);

  for (const auto& [_, e] : g_active) {
    if (e.name_hash == 0u || e.suppressed) {
      continue;
    }
    RefiiFxEvent create{};
    create.uid = e.uid;
    create.handle = e.handle;
    create.kind = REFII_FX_EVENT_CREATE;
    create.name_hash = e.name_hash;
    create.owner_entity = e.owner_entity;
    create.attached_entity = e.attached_entity;
    create.scene = e.scene;
    create.flags = e.flags;
    create.reserved = e.owner_record_hash;
    std::memcpy(create.pos, e.pos, sizeof(e.pos));
    std::memcpy(create.orient, e.orient, sizeof(e.orient));
    std::memcpy(create.color, e.color, sizeof(e.color));
    create.scalar = e.scale;
    g_resync_events.push_back(create);

    if (e.has_pos || e.has_orient) {
      RefiiFxEvent tf{};
      tf.uid = e.uid;
      tf.handle = e.handle;
      tf.kind = REFII_FX_EVENT_TRANSFORM;
      tf.flags = (e.has_pos ? REFII_FX_EVENT_FLAG_HAS_POS : 0u) |
                 (e.has_orient ? REFII_FX_EVENT_FLAG_HAS_ORIENT : 0u) |
                 (e.flags & REFII_FX_EVENT_FLAG_IDENTITY_ROT);
      std::memcpy(tf.pos, e.pos, sizeof(e.pos));
      std::memcpy(tf.orient, e.orient, sizeof(e.orient));
      g_resync_events.push_back(tf);
    }

    for (const SplineSlot& slot : e.splines) {
      if (slot.points.size() < 6u) {
        continue;
      }
      RefiiFxEvent sp{};
      sp.uid = e.uid;
      sp.handle = e.handle;
      sp.kind = REFII_FX_EVENT_SPLINE;
      sp.flags = slot.flags;
      sp.point_offset = static_cast<uint32_t>(g_resync_points.size());
      sp.point_count = static_cast<uint32_t>(slot.points.size() / 3u);
      sp.reserved = slot.emitter_id;
      g_resync_points.insert(g_resync_points.end(), slot.points.begin(), slot.points.end());
      g_resync_events.push_back(sp);
    }

    if (e.has_saturation) {
      RefiiFxEvent sat{};
      sat.uid = e.uid;
      sat.handle = e.handle;
      sat.kind = REFII_FX_EVENT_SATURATION_MASK;
      sat.flags = REFII_FX_EVENT_FLAG_SATURATION;
      g_resync_events.push_back(sat);
    }
    if (e.has_fade) {
      RefiiFxEvent fade{};
      fade.uid = e.uid;
      fade.handle = e.handle;
      fade.kind = REFII_FX_EVENT_FADE;
      fade.scalar = e.fade_seconds;
      g_resync_events.push_back(fade);
    }
  }

  RefiiFxEvent done{};
  done.kind = REFII_FX_EVENT_RESYNC_DONE;
  g_resync_events.push_back(done);
}

}  // namespace

namespace refii::runtime::fx_events {

void InitializeForTests() { refii_bridge_fx_ev_clear(); }

}  // namespace refii::runtime::fx_events

extern "C" {

void refii_bridge_fx_ev_create(uint32_t handle, uint32_t name_hash, uint32_t owner_entity,
                               uint32_t attached_entity, uint32_t flags) {
  if (handle == 0u) {
    return;
  }
  std::lock_guard<std::mutex> lock(g_lock);
  auto it = g_active.find(handle);
  if (it != g_active.end()) {
    ActiveEntry& e = it->second;
    const bool same_effect =
        e.name_hash == 0u || name_hash == 0u || e.name_hash == name_hash;
    if (!same_effect) {
      if (!e.suppressed) {
        EnqueueKillEvent(e);
      }
      g_active.erase(it);
    } else {
      if (e.suppressed) {
        return;
      }
      const bool became_named = e.name_hash == 0u && name_hash != 0u;
      const bool owner_or_attach_changed =
          (owner_entity != 0u && e.owner_entity != owner_entity) ||
          (attached_entity != 0u && e.attached_entity != attached_entity);
      if (name_hash != 0u) {
        e.name_hash = name_hash;
      }
      if (owner_entity != 0u) {
        e.owner_entity = owner_entity;
      }
      if (attached_entity != 0u) {
        e.attached_entity = attached_entity;
      }
      e.flags |= flags;
      if (became_named) {
        RefiiFxEvent ev{};
        ev.uid = e.uid;
        ev.handle = handle;
        ev.kind = REFII_FX_EVENT_CREATE;
        ev.name_hash = e.name_hash;
        ev.owner_entity = e.owner_entity;
        ev.attached_entity = e.attached_entity;
        ev.scene = e.scene;
        ev.flags = e.flags;
        ev.reserved = e.owner_record_hash;
        std::memcpy(ev.pos, e.pos, sizeof(e.pos));
        std::memcpy(ev.orient, e.orient, sizeof(e.orient));
        std::memcpy(ev.color, e.color, sizeof(e.color));
        ev.scalar = e.scale;
        TryPushEvent(ev);
      } else if (owner_or_attach_changed && e.name_hash != 0u) {
        // Host-ownership contract: RegisterInstance often creates the named entry with
        // owner=0/attached=0 before EmitEmitterAttach calls create(..., owner, attached) and
        // attach(..., owner, attached). Emit REFII_FX_EVENT_ATTACH here so the host learns the
        // attachment target while per-tick guest transforms stay suppressed below.
        RefiiFxEvent attach_ev{};
        attach_ev.uid = e.uid;
        attach_ev.handle = handle;
        attach_ev.kind = REFII_FX_EVENT_ATTACH;
        attach_ev.name_hash = e.name_hash;
        attach_ev.owner_entity = e.owner_entity;
        attach_ev.attached_entity = e.attached_entity;
        attach_ev.reserved = e.owner_record_hash;
        TryPushEvent(attach_ev);
      }
      return;
    }
  }

  ActiveEntry entry{};
  entry.uid = g_next_uid++;
  entry.handle = handle;
  entry.name_hash = name_hash;
  entry.owner_entity = owner_entity;
  entry.attached_entity = attached_entity;
  entry.flags = flags;
  auto [inserted, _] = g_active.emplace(handle, std::move(entry));
  if (name_hash != 0u) {
    RefiiFxEvent ev{};
    ev.uid = inserted->second.uid;
    ev.handle = handle;
    ev.kind = REFII_FX_EVENT_CREATE;
    ev.name_hash = name_hash;
    ev.owner_entity = owner_entity;
    ev.attached_entity = attached_entity;
    ev.flags = flags;
    std::memcpy(ev.color, inserted->second.color, sizeof(ev.color));
    ev.scalar = 1.0f;
    TryPushEvent(ev);
  }
}

void refii_bridge_fx_ev_mark_registered(uint32_t handle) {
  if (handle == 0u) {
    return;
  }
  std::lock_guard<std::mutex> lock(g_lock);
  ActiveEntry& e = EnsureEntry(handle);
  e.registered_in_manager = true;
}

void refii_bridge_fx_ev_scene(uint32_t handle, uint32_t scene) {
  if (handle == 0u) {
    return;
  }
  std::lock_guard<std::mutex> lock(g_lock);
  ActiveEntry& e = EnsureEntry(handle);
  e.scene = scene;
}

void refii_bridge_fx_ev_transform_xyz(uint32_t handle, const float* pos_xyz, const float* quat_xyzw,
                                      uint32_t flags) {
  if (handle == 0u) {
    return;
  }
  std::lock_guard<std::mutex> lock(g_lock);
  ActiveEntry& e = EnsureEntry(handle);
  if (e.suppressed) {
    return;
  }
  if ((flags & REFII_FX_EVENT_FLAG_HAS_POS) != 0u && pos_xyz != nullptr) {
    std::memcpy(e.pos, pos_xyz, sizeof(e.pos));
    e.has_pos = true;
  }
  if ((flags & REFII_FX_EVENT_FLAG_HAS_ORIENT) != 0u && quat_xyzw != nullptr) {
    std::memcpy(e.orient, quat_xyzw, sizeof(e.orient));
    e.has_orient = true;
  }
  if ((flags & REFII_FX_EVENT_FLAG_IDENTITY_ROT) != 0u) {
    e.flags |= REFII_FX_EVENT_FLAG_IDENTITY_ROT;
  } else if ((flags & REFII_FX_EVENT_FLAG_HAS_ORIENT) != 0u) {
    e.flags &= ~REFII_FX_EVENT_FLAG_IDENTITY_ROT;
  }

  // Host-attached or static-world-owned effects follow the host placement in Godot; once an
  // initial transform component (POS / ORIENT) has been stated, suppress redundant per-tick updates.
  constexpr uint8_t kPosBit = 1u << 0;
  constexpr uint8_t kOrientBit = 1u << 1;
  uint8_t req_mask = 0u;
  if ((flags & REFII_FX_EVENT_FLAG_HAS_POS) != 0u) req_mask |= kPosBit;
  if ((flags & REFII_FX_EVENT_FLAG_HAS_ORIENT) != 0u) req_mask |= kOrientBit;
  const bool suppress_repeat =
      e.attached_entity != 0u ||
      (e.owner_record_hash != 0u && refii_bridge_static_world_is_owned(e.owner_record_hash) != 0);
  if (suppress_repeat && req_mask != 0u && (e.emitted_initial_mask & req_mask) == req_mask) {
    return;
  }
  e.emitted_initial_mask |= req_mask;

  if (e.q_transform != 0u && e.q_transform <= g_queue.size()) {
    RefiiFxEvent& existing = g_queue[e.q_transform - 1u];
    if (existing.uid == e.uid && existing.kind == REFII_FX_EVENT_TRANSFORM) {
      if ((flags & REFII_FX_EVENT_FLAG_HAS_POS) != 0u) {
        std::memcpy(existing.pos, e.pos, sizeof(e.pos));
        existing.flags |= REFII_FX_EVENT_FLAG_HAS_POS;
      }
      if ((flags & REFII_FX_EVENT_FLAG_HAS_ORIENT) != 0u) {
        std::memcpy(existing.orient, e.orient, sizeof(e.orient));
        existing.flags |= REFII_FX_EVENT_FLAG_HAS_ORIENT;
      }
      if ((e.flags & REFII_FX_EVENT_FLAG_IDENTITY_ROT) != 0u) {
        existing.flags |= REFII_FX_EVENT_FLAG_IDENTITY_ROT;
      } else {
        existing.flags &= ~REFII_FX_EVENT_FLAG_IDENTITY_ROT;
      }
      return;
    }
  }

  RefiiFxEvent ev{};
  ev.uid = e.uid;
  ev.handle = handle;
  ev.kind = REFII_FX_EVENT_TRANSFORM;
  ev.flags = (e.has_pos ? REFII_FX_EVENT_FLAG_HAS_POS : 0u) |
             (e.has_orient ? REFII_FX_EVENT_FLAG_HAS_ORIENT : 0u) |
             (e.flags & REFII_FX_EVENT_FLAG_IDENTITY_ROT);
  std::memcpy(ev.pos, e.pos, sizeof(e.pos));
  std::memcpy(ev.orient, e.orient, sizeof(e.orient));
  TryPushEvent(ev, &e.q_transform);
}

void refii_bridge_fx_ev_attach(uint32_t handle, uint32_t owner_entity, uint32_t attached_entity,
                               uint32_t owner_record_hash) {
  if (handle == 0u) {
    return;
  }
  std::lock_guard<std::mutex> lock(g_lock);
  // Found, not claimed: an owner is stated for an effect its create already stated.
  auto it = g_active.find(handle);
  if (it == g_active.end() || it->second.suppressed) {
    return;
  }
  ActiveEntry& e = it->second;
  const bool record_hash_changed =
      (owner_record_hash != 0u && e.owner_record_hash != owner_record_hash);
  if (record_hash_changed) {
    e.owner_record_hash = owner_record_hash;
  }
  if (e.owner_entity == owner_entity && e.attached_entity == attached_entity &&
      !record_hash_changed) {
    return;
  }
  e.owner_entity = owner_entity;
  e.attached_entity = attached_entity;

  RefiiFxEvent ev{};
  ev.uid = e.uid;
  ev.handle = handle;
  ev.kind = REFII_FX_EVENT_ATTACH;
  ev.name_hash = e.name_hash;
  ev.owner_entity = owner_entity;
  ev.attached_entity = attached_entity;
  ev.reserved = e.owner_record_hash;
  TryPushEvent(ev);
}

void refii_bridge_fx_ev_color(uint32_t handle, float r, float g, float b) {
  if (handle == 0u) {
    return;
  }
  std::lock_guard<std::mutex> lock(g_lock);
  ActiveEntry& e = EnsureEntry(handle);
  if (e.suppressed) {
    return;
  }
  e.color[0] = r;
  e.color[1] = g;
  e.color[2] = b;

  if (e.q_color != 0u && e.q_color <= g_queue.size()) {
    RefiiFxEvent& existing = g_queue[e.q_color - 1u];
    if (existing.uid == e.uid && existing.kind == REFII_FX_EVENT_COLOR) {
      std::memcpy(existing.color, e.color, sizeof(e.color));
      return;
    }
  }

  RefiiFxEvent ev{};
  ev.uid = e.uid;
  ev.handle = handle;
  ev.kind = REFII_FX_EVENT_COLOR;
  std::memcpy(ev.color, e.color, sizeof(e.color));
  TryPushEvent(ev, &e.q_color);
}

void refii_bridge_fx_ev_alpha(uint32_t handle, float a) {
  if (handle == 0u) {
    return;
  }
  std::lock_guard<std::mutex> lock(g_lock);
  ActiveEntry& e = EnsureEntry(handle);
  if (e.suppressed) {
    return;
  }
  e.color[3] = a;

  if (e.q_alpha != 0u && e.q_alpha <= g_queue.size()) {
    RefiiFxEvent& existing = g_queue[e.q_alpha - 1u];
    if (existing.uid == e.uid && existing.kind == REFII_FX_EVENT_ALPHA) {
      existing.color[3] = a;
      existing.scalar = a;
      return;
    }
  }

  RefiiFxEvent ev{};
  ev.uid = e.uid;
  ev.handle = handle;
  ev.kind = REFII_FX_EVENT_ALPHA;
  std::memcpy(ev.color, e.color, sizeof(e.color));
  ev.scalar = a;
  TryPushEvent(ev, &e.q_alpha);
}

void refii_bridge_fx_ev_scale(uint32_t handle, float scale) {
  if (handle == 0u) {
    return;
  }
  std::lock_guard<std::mutex> lock(g_lock);
  ActiveEntry& e = EnsureEntry(handle);
  if (e.suppressed) {
    return;
  }
  e.scale = scale;

  if (e.q_scale != 0u && e.q_scale <= g_queue.size()) {
    RefiiFxEvent& existing = g_queue[e.q_scale - 1u];
    if (existing.uid == e.uid && existing.kind == REFII_FX_EVENT_SCALE) {
      existing.scalar = scale;
      return;
    }
  }

  RefiiFxEvent ev{};
  ev.uid = e.uid;
  ev.handle = handle;
  ev.kind = REFII_FX_EVENT_SCALE;
  ev.scalar = scale;
  TryPushEvent(ev, &e.q_scale);
}

void refii_bridge_fx_ev_spline(uint32_t handle, const float* points_xyz, uint32_t point_count,
                               uint32_t flags) {
  refii_bridge_fx_ev_spline_for_emitter(handle, 0u, points_xyz, point_count, flags);
}

void refii_bridge_fx_ev_spline_for_emitter(uint32_t handle, uint32_t emitter_id,
                                           const float* points_xyz, uint32_t point_count,
                                           uint32_t flags) {
  if (handle == 0u || points_xyz == nullptr || point_count < 2u) {
    return;
  }
  if (point_count > REFII_STATED_FX_SPLINE_POINTS) {
    point_count = REFII_STATED_FX_SPLINE_POINTS;
  }
  const uint32_t float_count = point_count * 3u;
  std::lock_guard<std::mutex> lock(g_lock);
  ActiveEntry& e = EnsureEntry(handle);
  if (e.suppressed) {
    return;
  }

  const uint32_t beam_bit = flags & REFII_FX_EVENT_FLAG_SPLINE_BEAM;
  SplineSlot* slot = nullptr;
  for (SplineSlot& candidate : e.splines) {
    if (candidate.emitter_id == emitter_id &&
        (candidate.flags & REFII_FX_EVENT_FLAG_SPLINE_BEAM) == beam_bit) {
      slot = &candidate;
      break;
    }
  }
  if (slot == nullptr) {
    if (e.splines.size() >= 16u) {
      slot = &e.splines.back();
      slot->q_index = 0u;
    } else {
      slot = &e.splines.emplace_back();
    }
    slot->emitter_id = emitter_id;
  }
  slot->points.assign(points_xyz, points_xyz + float_count);
  slot->flags = flags;

  if (g_overflow) {
    return;
  }

  if (slot->q_index != 0u && slot->q_index <= g_queue.size()) {
    RefiiFxEvent& existing = g_queue[slot->q_index - 1u];
    if (existing.uid == e.uid && existing.kind == REFII_FX_EVENT_SPLINE &&
        existing.reserved == emitter_id &&
        existing.point_count >= point_count &&
        existing.point_offset + float_count <= g_spline_arena.size()) {
      std::memcpy(g_spline_arena.data() + existing.point_offset, points_xyz,
                  float_count * sizeof(float));
      existing.point_count = point_count;
      existing.flags = flags;
      return;
    }
  }

  if (g_spline_arena.size() + float_count > kMaxSplineFloats) {
    TriggerOverflow();
    return;
  }
  const uint32_t offset = static_cast<uint32_t>(g_spline_arena.size());
  g_spline_arena.insert(g_spline_arena.end(), points_xyz, points_xyz + float_count);

  RefiiFxEvent ev{};
  ev.uid = e.uid;
  ev.handle = handle;
  ev.kind = REFII_FX_EVENT_SPLINE;
  ev.flags = flags;
  ev.point_offset = offset;
  ev.point_count = point_count;
  ev.reserved = emitter_id;
  TryPushEvent(ev, &slot->q_index);
}

void refii_bridge_fx_ev_fade(uint32_t handle, float seconds) {
  if (handle == 0u) {
    return;
  }
  std::lock_guard<std::mutex> lock(g_lock);
  auto it = g_active.find(handle);
  if (it == g_active.end() || it->second.suppressed) {
    return;
  }
  it->second.has_fade = true;
  it->second.fade_seconds = seconds;

  RefiiFxEvent ev{};
  ev.uid = it->second.uid;
  ev.handle = handle;
  ev.kind = REFII_FX_EVENT_FADE;
  ev.scalar = seconds;
  TryPushEvent(ev);
}

void refii_bridge_fx_ev_kill(uint32_t handle) {
  if (handle == 0u) {
    return;
  }
  std::lock_guard<std::mutex> lock(g_lock);
  auto it = g_active.find(handle);
  if (it == g_active.end()) {
    return;
  }
  if (!it->second.suppressed) {
    EnqueueKillEvent(it->second);
  }
  g_active.erase(it);
}

void refii_bridge_fx_ev_flush(uint32_t handle) {
  if (handle == 0u) {
    return;
  }
  std::lock_guard<std::mutex> lock(g_lock);
  auto it = g_active.find(handle);
  if (it == g_active.end() || it->second.suppressed) {
    return;
  }
  ++it->second.flushes;

  RefiiFxEvent ev{};
  ev.uid = it->second.uid;
  ev.handle = handle;
  ev.kind = REFII_FX_EVENT_FLUSH;
  TryPushEvent(ev);
}

void refii_bridge_fx_ev_saturation_mask(uint32_t handle) {
  if (handle == 0u) {
    return;
  }
  std::lock_guard<std::mutex> lock(g_lock);
  ActiveEntry& e = EnsureEntry(handle);
  if (e.suppressed || e.has_saturation) {
    return;
  }
  e.has_saturation = true;

  RefiiFxEvent ev{};
  ev.uid = e.uid;
  ev.handle = handle;
  ev.kind = REFII_FX_EVENT_SATURATION_MASK;
  ev.flags = REFII_FX_EVENT_FLAG_SATURATION;
  TryPushEvent(ev);
}

void refii_bridge_fx_ev_scene_kill(uint32_t scene) {
  std::lock_guard<std::mutex> lock(g_lock);
  for (auto it = g_active.begin(); it != g_active.end();) {
    if (it->second.scene == scene) {
      if (!it->second.suppressed) {
        EnqueueKillEvent(it->second);
      }
      it = g_active.erase(it);
    } else {
      ++it;
    }
  }
  RefiiFxEvent ev{};
  ev.kind = REFII_FX_EVENT_SCENE_KILL;
  ev.scene = scene;
  TryPushEvent(ev);
}

void refii_bridge_fx_ev_entity_active(uint32_t record_hash, uint32_t entity_addr, int32_t active) {
  if (record_hash == 0u && entity_addr == 0u) {
    return;
  }
  std::lock_guard<std::mutex> lock(g_lock);
  RefiiFxEvent ev{};
  ev.kind = REFII_FX_EVENT_ENTITY_FX_ACTIVE;
  ev.name_hash = record_hash;
  ev.owner_entity = entity_addr;
  ev.flags = active != 0 ? REFII_FX_EVENT_FLAG_ENTITY_ACTIVE : 0u;
  TryPushEvent(ev);
}

void refii_bridge_fx_ev_set_host_owned_records(const uint32_t* records, uint32_t count) {
  std::lock_guard<std::mutex> lock(g_lock);
  g_host_owned_fx_records.clear();
  if (records == nullptr || count == 0u) {
    return;
  }
  g_host_owned_fx_records.reserve(count);
  for (uint32_t i = 0u; i < count; ++i) {
    if (records[i] != 0u) {
      g_host_owned_fx_records.insert(records[i]);
    }
  }
}

int32_t refii_bridge_fx_ev_is_host_owned_record(uint32_t record_hash) {
  if (record_hash == 0u) {
    return 0;
  }
  std::lock_guard<std::mutex> lock(g_lock);
  return g_host_owned_fx_records.find(record_hash) != g_host_owned_fx_records.end() ? 1 : 0;
}

void refii_bridge_fx_ev_suppress_handle(uint32_t handle) {
  if (handle == 0u) {
    return;
  }
  std::lock_guard<std::mutex> lock(g_lock);
  ActiveEntry& e = EnsureEntry(handle);
  if (!e.suppressed) {
    e.suppressed = true;
    if (e.name_hash != 0u) {
      EnqueueHandleKillOnly(e);
    }
  }
}

void refii_bridge_fx_ev_reconcile_live_handles(const uint32_t* handles, uint32_t count) {
  std::lock_guard<std::mutex> lock(g_lock);
  if (g_active.empty()) {
    return;
  }
  static thread_local std::unordered_set<uint32_t> live_set;
  live_set.clear();
  if (handles != nullptr && count > 0u) {
    live_set.reserve(count);
    for (uint32_t i = 0u; i < count; ++i) {
      live_set.insert(handles[i]);
    }
  }
  for (auto it = g_active.begin(); it != g_active.end();) {
    if (live_set.find(it->first) != live_set.end()) {
      it->second.registered_in_manager = true;
      it->second.missing_reconcile_passes = 0u;
      ++it;
    } else if (it->second.registered_in_manager || ++it->second.missing_reconcile_passes >= 2u) {
      if (!it->second.suppressed) {
        EnqueueKillEvent(it->second);
      }
      it = g_active.erase(it);
    } else {
      ++it;
    }
  }
}

void refii_bridge_fx_ev_clear(void) {
  std::lock_guard<std::mutex> lock(g_lock);
  g_active.clear();
  g_queue.clear();
  g_spline_arena.clear();
  g_resync_events.clear();
  g_resync_points.clear();
  g_host_owned_fx_records.clear();
  g_resync_cursor = 0u;
  g_overflow = false;
  g_next_uid = 1u;
}

uint32_t refii_bridge_fx_ev_drain(RefiiFxEvent* out_events, uint32_t max_events,
                                   float* out_points, uint32_t max_points,
                                   uint32_t* out_point_count) {
  if (out_point_count != nullptr) {
    *out_point_count = 0u;
  }
  if (out_events == nullptr || max_events == 0u) {
    return 0u;
  }

  std::lock_guard<std::mutex> lock(g_lock);
  if (g_overflow) {
    if (g_resync_events.empty()) {
      BuildResyncSnapshot();
    }
    uint32_t written = 0u;
    uint32_t pts_written = 0u;
    while (g_resync_cursor < g_resync_events.size() && written < max_events) {
      RefiiFxEvent ev = g_resync_events[g_resync_cursor];
      if (ev.point_count > 0u) {
        const uint32_t floats = ev.point_count * 3u;
        if (out_points != nullptr && pts_written + floats <= max_points) {
          std::memcpy(out_points + pts_written, g_resync_points.data() + ev.point_offset,
                      floats * sizeof(float));
          ev.point_offset = pts_written;
          pts_written += floats;
        } else {
          if (written > 0u) {
            break;
          }
          ev.point_offset = 0u;
          ev.point_count = 0u;
        }
      }
      out_events[written++] = ev;
      ++g_resync_cursor;
    }
    if (out_point_count != nullptr) {
      *out_point_count = pts_written;
    }
    if (g_resync_cursor >= g_resync_events.size()) {
      g_resync_events.clear();
      g_resync_points.clear();
      g_resync_cursor = 0u;
      g_overflow = false;
    }
    return written;
  }

  if (g_queue.empty()) {
    return 0u;
  }

  uint32_t written = 0u;
  uint32_t pts_written = 0u;
  size_t consumed = 0u;
  for (; consumed < g_queue.size() && written < max_events; ++consumed) {
    RefiiFxEvent ev = g_queue[consumed];
    if (ev.point_count > 0u) {
      const uint32_t floats = ev.point_count * 3u;
      if (out_points != nullptr && pts_written + floats <= max_points &&
          ev.point_offset + floats <= g_spline_arena.size()) {
        std::memcpy(out_points + pts_written, g_spline_arena.data() + ev.point_offset,
                    floats * sizeof(float));
        ev.point_offset = pts_written;
        pts_written += floats;
      } else {
        if (written > 0u) {
          break;
        }
        ev.point_offset = 0u;
        ev.point_count = 0u;
      }
    }
    out_events[written++] = ev;
  }
  if (out_point_count != nullptr) {
    *out_point_count = pts_written;
  }

  if (consumed >= g_queue.size()) {
    g_queue.clear();
    g_spline_arena.clear();
    ResetAllCoalesceIndices();
  } else if (consumed > 0u) {
    g_queue.erase(g_queue.begin(), g_queue.begin() + static_cast<ptrdiff_t>(consumed));
    // Re-index active coalescing slots after partial drain.
    for (auto& [_, e] : g_active) {
      e.q_transform = e.q_transform > consumed ? e.q_transform - static_cast<uint32_t>(consumed) : 0u;
      e.q_color = e.q_color > consumed ? e.q_color - static_cast<uint32_t>(consumed) : 0u;
      e.q_alpha = e.q_alpha > consumed ? e.q_alpha - static_cast<uint32_t>(consumed) : 0u;
      e.q_scale = e.q_scale > consumed ? e.q_scale - static_cast<uint32_t>(consumed) : 0u;
      for (SplineSlot& slot : e.splines) {
        slot.q_index = slot.q_index > consumed ? slot.q_index - static_cast<uint32_t>(consumed) : 0u;
      }
    }
  }
  return written;
}

}  // extern "C"
