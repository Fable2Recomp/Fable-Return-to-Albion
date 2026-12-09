#pragma once

// refii — Fable 2 header-only entity, placement, attachment, layer, and dead-entity walker
// shared by the guest step-end delta producer (boot_lifecycle.cpp) and host unit tests
// (refii_entity_walk_test). Uses GuestSpan / Memory readers; zero host-library linkage.

#include <algorithm>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <mutex>
#include <unordered_map>
#include <unordered_set>
#include <vector>

#include "core/appearance_snapshot.h"
#include "core/appearance_sublist.h"
#include "core/entity_component.h"
#include "core/entity_walk_common.h"
#include "core/guest_span.h"
#include "core/payload_bridge.h"
#include "core/stated_static_world.h"

namespace refii::fable2::walk {

using refii::hostcore::GuestBlockWord;
using refii::hostcore::GuestSpan;
using refii::hostcore::ReadGuestWords;

constexpr uint32_t kMaxListed = 32768u;
constexpr uint32_t kOne = 0x3F800000u;
constexpr uint32_t kIdentity[4] = {0u, 0u, 0u, kOne};
constexpr uint16_t kNoDirect = 0xFFFFu;
constexpr uint16_t kNoHop = 0xFFFFu;
constexpr uint32_t kAttachmentName = 64u;
constexpr uint32_t kDefaultHighlightRgba = 0x000000FFu;

inline bool Plausible(uint32_t address) { return refii::walk::PlausibleAddress(address); }
inline bool PlausibleAligned(uint32_t address) { return refii::walk::PlausibleAlignedPointer(address); }

inline float FloatOf(uint32_t bits) {
  float value = 0.0f;
  std::memcpy(&value, &bits, sizeof(value));
  return value;
}

template <typename Memory>
inline uint32_t WordAt(const Memory& memory, uint32_t address) {
  return Plausible(address) ? memory.Word(address) : 0u;
}

using EntityFields = GuestSpan<0x14u, 0x91u>;
using RenderableFields = GuestSpan<0x24u, 0xD4u>;

/// Reads the 8 CECGraphicAppearance words directly from the already-loaded RenderableFields
/// snapshot (matching hooks/entity_appearance.cpp StateAppearance) when the stated-appearance
/// cache has no entry (e.g., persisted entities after ClearStatedAppearances on region unload).
inline void ReadAppearanceFromLook(const RenderableFields& look, uint32_t* out) {
  out[0] = look.Word(0x70u);  // alpha (+112)
  out[1] = look.Word(0x74u);  // camera alpha (+116)
  out[2] = look.Word(0x6Cu);  // scale (+108)
  out[3] = look.Word(0x50u);  // tint R (+80)
  out[4] = look.Word(0x54u);  // tint G (+84)
  out[5] = look.Word(0x58u);  // tint B (+88)
  out[6] = look.Word(0x5Cu);  // tint A (+92)
  out[7] = (look.Byte(0xC5u) != 0u ? 1u : 0u) |
           (look.Byte(0xC4u) != 0u ? 2u : 0u) |
           (look.Byte(0xC0u) != 0u ? 4u : 0u);
}

inline bool Live(const EntityFields& fields) { return (fields.Byte(0x90u) & 0x40u) != 0u; }

/// The one component lookup (core/entity_component.h), over this walk's snapshot of the entity.
template <typename Memory>
inline uint32_t EntityComponent(const Memory& memory, const EntityFields& fields, uint32_t entity,
                                uint8_t id) {
  if (!Plausible(entity)) {
    return 0u;
  }
  return refii::fable2::ComponentOf(
      id, [&](uint32_t offset) { return fields.Word(offset); },
      [&](uint32_t address) { return memory.Word(address); },
      [&](uint32_t address) { return memory.Byte(address); });
}

struct Ec2Layout {
  uint32_t tu1_vtable;
  uint16_t pos;
  uint16_t ori;
  bool hybrid;
  bool delegate;
};

constexpr Ec2Layout kEc2Layouts[] = {
    {0x82006F88u, 0x20u, kNoDirect, false, false},
    {0x82007258u, 0x20u, 0x30u, false, false},
    {0x820E6048u, 0x20u, 0x30u, false, false},
    {0x820CA190u, 0x40u, 0x30u, false, false},
    {0x82007038u, 0x70u, kNoDirect, true, false},
    {0x820071A0u, 0x70u, kNoDirect, true, false},
    {0x820C4B90u, 0x70u, kNoDirect, true, false},
    {0x820070F0u, kNoDirect, kNoDirect, false, true},
    {0x82007308u, kNoDirect, kNoDirect, false, true},
    {0x820073B8u, kNoDirect, kNoDirect, false, true},
    {0x820C6E58u, kNoDirect, kNoDirect, false, true},
    {0x820CB140u, kNoDirect, kNoDirect, false, true},
};

struct DelegateLayout {
  uint32_t tu1_vtable;
  uint16_t pos;
  uint16_t ori;
  uint16_t hop;
  bool dispatch;
};

constexpr DelegateLayout kDelegateLayouts[] = {
    {0x82006B30u, 0x50u, 0x60u, kNoHop, false},
    {0x820069C8u, 0x40u, 0x50u, kNoHop, false},
    {0x82006A40u, 0u, 0u, 0x38u, true},
    {0x82005460u, 0xF0u, 0x100u, kNoHop, false},
    {0x82005B80u, 0x110u, 0x150u, 0x2Cu, false},
};

template <typename Memory>
inline bool UnitQuaternionAt(const Memory& memory, uint32_t at, uint32_t* out) {
  return refii::walk::UnitQuaternionAt(memory, at, out);
}

template <typename Memory, typename TranslateFn>
inline bool ReadPhantomPosition(const Memory& memory, uint32_t proxy, TranslateFn&& translate,
                                uint32_t* out) {
  if (!Plausible(proxy) || memory.Word(proxy) != translate(0x82005720u)) {
    return false;
  }
  const uint32_t phantom = memory.Word(proxy + 0x2Cu);
  if (!Plausible(phantom)) {
    return false;
  }
  uint32_t lanes[3];
  ReadGuestWords(memory, phantom + 0xD0u, lanes, 3u);
  for (int i = 0; i < 3; ++i) {
    if (!std::isfinite(FloatOf(lanes[i]))) {
      return false;
    }
  }
  std::memcpy(out, lanes, sizeof(lanes));
  return true;
}

template <typename Memory, typename TranslateFn>
inline bool ReadPhantomQuaternion(const Memory& memory, uint32_t proxy, TranslateFn&& translate,
                                  uint32_t* out) {
  if (!Plausible(proxy) || memory.Word(proxy) != translate(0x82005720u)) {
    return false;
  }
  const uint32_t phantom = memory.Word(proxy + 0x2Cu);
  if (!Plausible(phantom)) {
    return false;
  }
  uint32_t raw[12];
  ReadGuestWords(memory, phantom + 0xA0u, raw, 12u);
  float m[12];
  for (int i = 0; i < 12; ++i) {
    m[i] = FloatOf(raw[i]);
    if (!std::isfinite(m[i])) {
      return false;
    }
  }
  const float m00 = m[0], m10 = m[1], m20 = m[2];
  const float m01 = m[4], m11 = m[5], m21 = m[6];
  const float m02 = m[8], m12 = m[9], m22 = m[10];
  float x, y, z, w;
  const float trace = m00 + m11 + m22;
  if (trace > 0.0f) {
    const float s = std::sqrt(trace + 1.0f) * 2.0f;
    w = 0.25f * s;
    x = (m21 - m12) / s;
    y = (m02 - m20) / s;
    z = (m10 - m01) / s;
  } else if (m00 > m11 && m00 > m22) {
    const float s = std::sqrt(1.0f + m00 - m11 - m22) * 2.0f;
    w = (m21 - m12) / s;
    x = 0.25f * s;
    y = (m01 + m10) / s;
    z = (m02 + m20) / s;
  } else if (m11 > m22) {
    const float s = std::sqrt(1.0f + m11 - m00 - m22) * 2.0f;
    w = (m02 - m20) / s;
    x = (m01 + m10) / s;
    y = 0.25f * s;
    z = (m12 + m21) / s;
  } else {
    const float s = std::sqrt(1.0f + m22 - m00 - m11) * 2.0f;
    w = (m10 - m01) / s;
    x = (m02 + m20) / s;
    y = (m12 + m21) / s;
    z = 0.25f * s;
  }
  if (!std::isfinite(x) || !std::isfinite(y) || !std::isfinite(z) || !std::isfinite(w)) {
    return false;
  }
  const float length = (x * x) + (y * y) + (z * z) + (w * w);
  if (!(length > 0.98f && length < 1.02f)) {
    return false;
  }
  const float lanes[4] = {x, y, z, w};
  std::memcpy(out, lanes, sizeof(lanes));
  return true;
}

template <typename Memory, typename TranslateFn>
inline bool FollowDelegate(const Memory& memory, uint32_t object, TranslateFn&& translate,
                           uint32_t& source, uint16_t& pos, uint16_t& ori, uint32_t& unrecognised) {
  for (int depth = 0; depth < 4; ++depth) {
    const uint32_t vtable = memory.Word(object);
    const DelegateLayout* layout = nullptr;
    for (const DelegateLayout& candidate : kDelegateLayouts) {
      if (translate(candidate.tu1_vtable) == vtable) {
        layout = &candidate;
        break;
      }
    }
    if (layout == nullptr) {
      unrecognised = vtable;
      return false;
    }
    if (layout->hop == kNoHop) {
      source = object;
      pos = layout->pos;
      ori = layout->ori;
      return true;
    }
    const uint32_t next = memory.Word(object + layout->hop);
    if (!Plausible(next)) {
      source = 0u;
      pos = kNoDirect;
      ori = kNoDirect;
      return true;
    }
    if (!layout->dispatch) {
      source = next;
      pos = layout->pos;
      ori = layout->ori;
      return true;
    }
    object = next;
  }
  unrecognised = memory.Word(object);
  return false;
}

template <typename Memory, typename TranslateFn>
inline bool LivePlacement(const Memory& memory, uint32_t placement, TranslateFn&& translate,
                          uint32_t* out_position, uint32_t* out_orientation,
                          uint32_t* out_vtable) {
  *out_vtable = 0u;
  std::memset(out_position, 0, 3u * sizeof(uint32_t));
  std::memcpy(out_orientation, kIdentity, sizeof(kIdentity));
  if (!PlausibleAligned(placement)) {
    return false;
  }

  const uint32_t vtable = memory.Word(placement);
  const Ec2Layout* layout = nullptr;
  for (const Ec2Layout& candidate : kEc2Layouts) {
    if (translate(candidate.tu1_vtable) == vtable) {
      layout = &candidate;
      break;
    }
  }
  if (layout == nullptr) {
    *out_vtable = vtable;
    return false;
  }

  bool resolved = false;
  uint32_t source = placement;
  uint16_t pos_off = layout->pos;
  uint16_t ori_off = layout->ori;

  if (layout->hybrid) {
    const uint32_t body = memory.Word(placement + 0x20u);
    const uint32_t sub = PlausibleAligned(body) ? memory.Word(body + 0x38u) : 0u;
    uint32_t chained = 0u;
    uint16_t chained_pos = kNoDirect;
    uint16_t chained_ori = kNoDirect;
    uint32_t unrecognised = 0u;

    if (ReadPhantomQuaternion(memory, sub, translate, out_orientation)) {
      ori_off = kNoDirect;
      if (memory.Byte(placement + 0xA4u) == 0u &&
          ReadPhantomPosition(memory, sub, translate, out_position)) {
        pos_off = kNoDirect;
        resolved = true;
      }
    } else if (UnitQuaternionAt(memory, placement + 0xE0u, out_orientation)) {
      ori_off = kNoDirect;
    } else if (PlausibleAligned(sub) &&
               FollowDelegate(memory, sub, translate, chained, chained_pos, chained_ori,
                              unrecognised) &&
               chained != 0u && chained_ori != kNoDirect) {
      if (UnitQuaternionAt(memory, chained + chained_ori, out_orientation)) {
        ori_off = kNoDirect;
      }
      if (memory.Byte(placement + 0xA4u) == 0u) {
        source = chained;
        pos_off = chained_pos;
      }
    }
  } else if (layout->delegate) {
    const uint32_t body = memory.Word(placement + 0x20u);
    if (!PlausibleAligned(body)) {
      resolved = true;
    } else {
      uint32_t chained = 0u;
      uint16_t chained_pos = kNoDirect;
      uint16_t chained_ori = kNoDirect;
      uint32_t unrecognised = 0u;
      if (!FollowDelegate(memory, body, translate, chained, chained_pos, chained_ori, unrecognised)) {
        *out_vtable = unrecognised;
        return false;
      }
      if (chained == 0u) {
        resolved = true;
      } else {
        source = chained;
        pos_off = chained_pos;
        ori_off = chained_ori;
      }
    }
  }

  if (!resolved && pos_off != kNoDirect) {
    ReadGuestWords(memory, source + pos_off, out_position, 3u);
    resolved = true;
  }
  if (!resolved) {
    *out_vtable = vtable;
    return false;
  }

  if (ori_off != kNoDirect && !UnitQuaternionAt(memory, source + ori_off, out_orientation)) {
    std::memcpy(out_orientation, kIdentity, sizeof(kIdentity));
  }
  return true;
}

template <typename Memory>
inline bool ReadRep(const Memory& memory, uint32_t field, char* out, uint32_t capacity, bool whole) {
  return refii::walk::ReadGuestRepString(memory, field, out, capacity, whole);
}

template <typename Memory>
inline uint32_t ModelHashOf(const Memory& memory, const EntityFields& fields, uint32_t entity) {
  constexpr struct {
    uint8_t id;
    uint16_t offset;
  } kSlots[] = {{4u, 0x18u}, {6u, 0x20u}, {10u, 0x14u}, {11u, 0x14u}};
  for (const auto& slot : kSlots) {
    const uint32_t comp = EntityComponent(memory, fields, entity, slot.id);
    if (Plausible(comp)) {
      const uint32_t hash = memory.Word(comp + slot.offset);
      if (hash != 0u) {
        return hash;
      }
    }
  }
  return 0u;
}

template <typename Memory>
inline void MultiMeshFlags(const Memory& memory, const EntityFields& fields, uint32_t entity,
                           bool* out_is_multimesh, bool* out_has_interior) {
  *out_is_multimesh = false;
  *out_has_interior = false;
  const uint32_t comp = EntityComponent(memory, fields, entity, 5u);
  if (!Plausible(comp)) {
    return;
  }
  const uint32_t begin = memory.Word(comp + 0x14u);
  const uint32_t end = memory.Word(comp + 0x18u);
  const uint32_t cap = memory.Word(comp + 0x1Cu);
  if (!Plausible(begin) || end <= begin || cap < end || ((end - begin) % 64u) != 0u ||
      ((cap - begin) % 64u) != 0u || (end - begin) > 0x10000u) {
    return;
  }
  for (uint32_t at = begin; at + 64u <= end; at += 64u) {
    const uint32_t hash = memory.Word(at + 4u);
    if (hash != 0u) {
      *out_is_multimesh = true;
      if ((memory.Word(at + 0x38u) & 0x2000u) != 0u) {
        *out_has_interior = true;
        return;
      }
    }
  }
}

template <typename Memory>
inline uint32_t EntityLightZone(const Memory& memory, const EntityFields& fields, uint32_t entity,
                                uint32_t renderable, const RenderableFields* look) {
  constexpr uint8_t kBuilding = 67u;
  if (((fields.Word(0x24u + ((kBuilding / 32u) * 4u)) >> (kBuilding % 32u)) & 1u) != 0u) {
    const uint32_t building = EntityComponent(memory, fields, entity, kBuilding);
    if (building != 0u && (memory.Word(building + 0x1Cu) & (0x200u | 0x002u)) != 0u) {
      return 1u;
    }
    return Live(fields) ? (fields.Word(0x1Cu) & 0x7FFFFFFFu) : 1u;
  }
  return (Plausible(renderable) && look != nullptr) ? look->Word(0xD0u) : 1u;
}

template <typename Memory, typename Visit>
inline uint32_t CollectAttachments(const Memory& memory, const EntityFields& fields, uint32_t entity,
                                   uint32_t* written, uint32_t max_records, Visit&& visit) {
  if (*written >= max_records) {
    return 0u;
  }
  const uint32_t attachment = EntityComponent(memory, fields, entity, 22u);
  if (!Plausible(attachment)) {
    return 0u;
  }
  const uint32_t sentinel = memory.Word(attachment + 16u);
  if (!Plausible(sentinel)) {
    return 0u;
  }
  uint32_t link = memory.Word(sentinel);
  uint32_t local = 0u;
  for (uint32_t depth = 0u; depth < 64u && *written < max_records && link != sentinel && Plausible(link);
       ++depth) {
    const uint32_t record = memory.Word(link + 8u);
    link = memory.Word(link);
    if (!Plausible(record)) {
      continue;
    }
    const uint32_t slot = memory.Word(record + 4u);
    const uint32_t child = Plausible(slot) ? memory.Word(slot) : 0u;
    if (!Plausible(child) || (memory.Byte(child + 144u) & 0x40u) == 0u) {
      continue;
    }
    RefiiAttachmentRecord rec{};
    rec.child_addr = child;
    rec.parent_addr = entity;
    rec.dummy_index = memory.Word(record + 12u);
    rec.ticket = memory.Word(record + 144u);
    ReadRep(memory, record + 8u, rec.dummy_name, kAttachmentName, false);
    uint32_t mat_bits[16];
    ReadGuestWords(memory, record + 0x50u, mat_bits, 16u);
    for (int i = 0; i < 16; ++i) {
      rec.grip_matrix[i] = FloatOf(mat_bits[i]);
    }
    visit(rec);
    ++(*written);
    ++local;
  }
  return local;
}

template <typename Memory>
inline uint32_t ReadDeactivatedLayers(const Memory& memory, uint32_t wm, uint32_t* out, uint32_t capacity) {
  return refii::walk::ReadDeactivatedLayersAt(memory, wm, 72u + 4u, 72u + 8u, out, capacity);
}

template <typename Memory>
inline uint32_t ReadDeadEntities(const Memory& memory, uint32_t em, uint64_t* out_uids, uint32_t max_uids) {
  return refii::walk::ReadDeadEntityUidsAt(memory, em, 152u, 156u, out_uids, max_uids);
}

struct HooksCallbacks {
  void* user = nullptr;
  bool (*stated_appearance)(uint32_t renderable, uint32_t* out_words) = nullptr;
  uint32_t (*stated_highlight)(uint32_t renderable) = nullptr;
  void (*apply_keep_animated)(void* user, uint32_t renderable) = nullptr;
  void (*note_unknown_vtable)(uint32_t vtable) = nullptr;
  uint32_t (*collectable_masks)(uint32_t* out, uint32_t capacity) = nullptr;
  bool (*creature_left_corpse)(uint32_t creature) = nullptr;
  bool enable_partition = false;
};

using PartitionState = refii::walk::PartitionState;

inline void SwapRemoveValue(std::vector<uint32_t>& vec, uint32_t value) {
  refii::walk::SwapRemoveUint32(vec, value);
}

template <typename Memory>
inline void RegisterEntityTwinIndices(const Memory& memory, const EntityFields& fields, uint32_t entity) {
  const uint32_t mask_low = fields.Word(0x24u);
  if ((mask_low & 0x10u) != 0u) {
    const uint32_t comp4 = EntityComponent(memory, fields, entity, 4u);
    if (Plausible(comp4)) {
      const uint32_t idx = WordAt(memory, comp4 + 16u);
      if (idx != 0xFFFFFFFFu) {
        refii_bridge_world_twin_entity_set(idx, entity);
        return;
      }
    }
  }
  if ((mask_low & 0x20u) != 0u) {
    const uint32_t comp5 = EntityComponent(memory, fields, entity, 5u);
    if (Plausible(comp5)) {
      const uint32_t begin = WordAt(memory, comp5 + 16u);
      const uint32_t end = WordAt(memory, comp5 + 20u);
      if (Plausible(begin) && end > begin && (end - begin) <= 64u * 16u) {
        for (uint32_t at = begin; at + 64u <= end; at += 64u) {
          if (memory.Byte(at + 60u) != 0u) {
            const uint32_t idx = WordAt(memory, at);
            if (idx != 0xFFFFFFFFu) {
              refii_bridge_world_twin_entity_set(idx, entity);
              return;
            }
          }
        }
      }
    }
  }
}

inline PartitionState& StepPartitionState() {
  static PartitionState state;
  return state;
}

inline void NotifyEntityAdded(uint32_t entity) { StepPartitionState().NotifyAdd(entity); }
inline void NotifyEntityDestroyed(uint32_t entity) { StepPartitionState().NotifyDestroy(entity); }
inline void MarkPartitionEntityDirty(uint32_t entity) { StepPartitionState().MarkDirty(entity); }
inline void InvalidatePartition() { StepPartitionState().Invalidate(); }

using StaticWorldStepGuard = refii::walk::StaticWorldStepGuard;

template <typename Memory, typename TranslateFn>
inline void PublishGuestStep(const Memory& memory, uint32_t em, uint32_t wm, uint64_t sim_tick,
                             uint32_t guest_frame, uint32_t hero_p1_addr, uint32_t hero_p2_addr,
                             bool keep_animated_in_view, TranslateFn&& translate,
                             const HooksCallbacks& callbacks = {}, uint32_t dog_p1_addr = 0u,
                             uint32_t dog_p2_addr = 0u) {
  static uint32_t step_serial = 0u;
  ++step_serial;

  StaticWorldStepGuard static_world_lock;

  if (refii_bridge_static_world_should_sync_auxiliaries(step_serial) != 0) {
    constexpr uint32_t kMaxAux = 4096u;
    uint32_t layers_buf[kMaxAux];
    const uint32_t lc = ReadDeactivatedLayers(memory, wm, layers_buf, kMaxAux);
    refii_bridge_static_world_sync_deactivated_layers(layers_buf, lc < kMaxAux ? lc : kMaxAux);
    uint64_t dead_buf[kMaxAux];
    const uint32_t dc = ReadDeadEntities(memory, em, dead_buf, kMaxAux);
    refii_bridge_static_world_sync_dead_entities(dead_buf, dc);
  }

  auto resolve_zone_for = [&](uint32_t eaddr) -> uint32_t {
    if (!Plausible(eaddr)) {
      return 1u;
    }
    const EntityFields f(memory, eaddr);
    const uint32_t r = EntityComponent(memory, f, eaddr, 3u);
    if (!Plausible(r)) {
      return 1u;
    }
    const RenderableFields look(memory, r);
    return EntityLightZone(memory, f, eaddr, r, &look);
  };

  const uint32_t hero_p1_zone = resolve_zone_for(hero_p1_addr);
  const uint32_t hero_p2_zone = resolve_zone_for(hero_p2_addr);

  uint16_t frame_flags = 0u;
  if (!Plausible(em)) {
    if (callbacks.enable_partition) {
      StepPartitionState().ClearPartition();
      StepPartitionState().last_em = 0u;
    }
    refii_bridge_entities_begin_step(sim_tick, guest_frame, hero_p1_addr, hero_p2_addr,
                                     hero_p1_zone, hero_p2_zone, dog_p1_addr, dog_p2_addr,
                                     frame_flags);
    if (callbacks.collectable_masks != nullptr) {
    constexpr uint32_t kMaxCollectedKeys = 256u;
    uint32_t key_pairs[kMaxCollectedKeys * 2u];
    const uint32_t key_count = callbacks.collectable_masks(key_pairs, kMaxCollectedKeys * 2u);
    for (uint32_t i = 0u; i < key_count; ++i) {
      refii_bridge_entities_submit_collected_key(key_pairs[i * 2u], key_pairs[i * 2u + 1u]);
    }
  }

  refii_bridge_entities_end_step();
    return;
  }

  uint32_t node = memory.Word(em + 8u);
  const uint32_t counted = memory.Word(em + 0x10u);
  const uint32_t guard = counted > 0u && counted < 65536u ? counted + 16u : 65536u;

  refii_bridge_entities_begin_step(sim_tick, guest_frame, hero_p1_addr, hero_p2_addr, hero_p1_zone,
                                   hero_p2_zone, dog_p1_addr, dog_p2_addr, frame_flags);

  uint32_t att_written = 0u;
  constexpr uint32_t kMaxAttachments = 4096u;
  const bool armed = refii_bridge_static_world_is_armed() != 0;

  auto process_entity = [&](uint32_t entity, bool force_static_check, bool* out_kept_static,
                            bool refresh_appearance = true, bool* out_alive = nullptr) {
    if (out_kept_static) {
      *out_kept_static = false;
    }
    if (!PlausibleAligned(entity)) {
      if (out_alive) {
        *out_alive = false;
      }
      return;
    }
    const EntityFields fields(memory, entity);
    if (!Live(fields)) {
      if (out_alive) {
        *out_alive = false;
      }
      return;
    }
    if (out_alive) {
      *out_alive = true;
    }

    const uint32_t comp_mask_low = fields.Word(0x24u);
    const bool has_attach = ((comp_mask_low >> 22u) & 1u) != 0u;
    if (has_attach) {
      CollectAttachments(memory, fields, entity, &att_written, kMaxAttachments,
                         [](const RefiiAttachmentRecord& rec) {
                           refii_bridge_entities_submit_attachment(&rec);
                         });
    }

    const uint32_t placement = fields.Word(0x7Cu);
    if (!PlausibleAligned(placement)) {
      return;
    }

    const uint32_t record_hash = fields.Word(0x1Cu);
    constexpr uint32_t kDynamicMask = (1u << 6u) | (1u << 17u) | (1u << 20u);
    const bool has_dynamic_bits = (comp_mask_low & kDynamicMask) != 0u;
    const bool is_owned = armed && record_hash != 0u &&
                          refii_bridge_static_world_is_owned(record_hash) != 0;
    (void)force_static_check;

    uint32_t pos_bits[3] = {};
    uint32_t ori_bits[4] = {0u, 0u, 0u, kOne};
    uint32_t bad_vtable = 0u;
    if (!LivePlacement(memory, placement, translate, pos_bits, ori_bits, &bad_vtable)) {
      if (bad_vtable != 0u && callbacks.note_unknown_vtable != nullptr) {
        callbacks.note_unknown_vtable(bad_vtable);
      }
      return;
    }

    const uint32_t renderable = EntityComponent(memory, fields, entity, 3u);
    const uint32_t creature = has_dynamic_bits ? EntityComponent(memory, fields, entity, 20u) : 0u;
    const uint32_t anim_mesh = has_dynamic_bits ? EntityComponent(memory, fields, entity, 6u) : 0u;
    const uint32_t morph = has_dynamic_bits ? EntityComponent(memory, fields, entity, 17u) : 0u;
    const uint64_t uid =
        (static_cast<uint64_t>(fields.Word(0x14u)) << 32) | fields.Word(0x18u);

    uint32_t prev_pos_bits[3] = {};
    uint32_t prev_ori_bits[4] = {0u, 0u, 0u, kOne};
    uint32_t highlight_rgba = kDefaultHighlightRgba;
    uint32_t appearance[8] = {kOne, kOne, kOne, kOne, kOne, kOne, kOne, 1u};
    bool interpolate = false;
    uint32_t caster_flags = 0xFFFFFFFFu;
    float draw_distance = 0.0f;
    float fade_factor = 0.0f;
    bool has_draw_range = false;
    uint32_t light_zone = 1u;
    uint32_t own_light_zone = 1u;

    const bool plausible_renderable = Plausible(renderable);
    if (plausible_renderable) {
      const RenderableFields look(memory, renderable);
      const uint32_t comp_hl = look.Word(0x60u);
      const uint32_t stated_hl =
          callbacks.stated_highlight != nullptr ? callbacks.stated_highlight(renderable) : 0u;
      highlight_rgba = stated_hl != 0u ? stated_hl : comp_hl;

      const bool have_stated_appearance =
          callbacks.stated_appearance != nullptr && callbacks.stated_appearance(renderable, appearance);
      if (!have_stated_appearance) {
        ReadAppearanceFromLook(look, appearance);
      }
      if (refii::hostcore::IsDeadCreature(memory, creature)) {
        appearance[7] |= refii::hostcore::kAppearanceDeadCreature;
        if (callbacks.creature_left_corpse != nullptr && callbacks.creature_left_corpse(creature)) {
          appearance[7] |= refii::hostcore::kAppearanceGuestCorpse;
        }
      }

      own_light_zone = look.Word(0xD0u);
      light_zone = EntityLightZone(memory, fields, entity, renderable, &look);

      if (keep_animated_in_view && callbacks.apply_keep_animated != nullptr) {
        callbacks.apply_keep_animated(callbacks.user, renderable);
      }

      if (is_owned) {
        const bool p4a_dynamic = creature != 0u || anim_mesh != 0u || morph != 0u;
        if (refii_bridge_static_world_try_consume_stationary(
                record_hash, uid, entity, pos_bits, ori_bits, p4a_dynamic ? 1 : 0, highlight_rgba,
                appearance[0], appearance[1], appearance[2], RefiiPackTintRgba8(appearance + 3),
                appearance[7], light_zone, own_light_zone) != 0) {
          if (out_kept_static) {
            *out_kept_static = !has_attach;
          }
          return;
        }
      }

      prev_pos_bits[0] = look.Word(0xA0u);
      prev_pos_bits[1] = look.Word(0xA4u);
      prev_pos_bits[2] = look.Word(0xA8u);
      prev_ori_bits[0] = look.Word(0xB0u);
      prev_ori_bits[1] = look.Word(0xB4u);
      prev_ori_bits[2] = look.Word(0xB8u);
      prev_ori_bits[3] = look.Word(0xBCu);
      interpolate = look.Byte(0xC9u) != 0u;

      caster_flags = look.Word(0x8Cu) & ~0x100u;
      if (look.Byte(0xC1u) != 0u) {
        caster_flags |= 0x100u;
      }

      fade_factor = FloatOf(look.Word(0x24u));
      draw_distance = FloatOf(look.Word(0x28u));
      has_draw_range = true;
    } else {
      light_zone = EntityLightZone(memory, fields, entity, 0u, nullptr);
      if (is_owned) {
        const bool p4a_dynamic = creature != 0u || anim_mesh != 0u || morph != 0u;
        if (refii_bridge_static_world_try_consume_stationary(
                record_hash, uid, entity, pos_bits, ori_bits, p4a_dynamic ? 1 : 0, highlight_rgba,
                appearance[0], appearance[1], appearance[2], RefiiPackTintRgba8(appearance + 3),
                appearance[7], light_zone, own_light_zone) != 0) {
          if (out_kept_static) {
            *out_kept_static = !has_attach;
          }
          return;
        }
      }
    }

    PartitionState* partition_state = callbacks.enable_partition ? &StepPartitionState() : nullptr;
    uint32_t model_hash = 0u;
    bool is_mm = false;
    bool has_interior = false;
    bool have_meta = false;
    if (partition_state != nullptr && !refresh_appearance) {
      const auto meta_it = partition_state->static_meta.find(entity);
      if (meta_it != partition_state->static_meta.end()) {
        model_hash = meta_it->second.model_hash;
        is_mm = meta_it->second.is_mm;
        has_interior = meta_it->second.has_interior;
        have_meta = true;
      }
    }
    if (!have_meta) {
      model_hash = ModelHashOf(memory, fields, entity);
      MultiMeshFlags(memory, fields, entity, &is_mm, &has_interior);
      if (partition_state != nullptr) {
        partition_state->static_meta[entity] =
            refii::walk::EntityStaticMeta{model_hash, is_mm, has_interior};
      }
    }
    if (refresh_appearance) {
      const uint32_t eyes = EntityComponent(memory, fields, entity, 7u);
      if (morph != 0u || eyes != 0u) {
        refii::hostcore::RefreshSingleEntityAppearance(
            memory, entity, renderable, morph, eyes,
            refii::hostcore::kFable2AppearanceCaptureLayout);
      }
    }

    RefiiEntityDelta delta{};
    delta.entity_addr = entity;
    delta.unique_id = uid;
    delta.record_hash = record_hash;
    delta.model_hash = model_hash;
    delta.highlight_rgba = highlight_rgba;
    delta.caster_flags = caster_flags;
    for (int i = 0; i < 3; ++i) {
      delta.pos[i] = FloatOf(pos_bits[i]);
      delta.prev_pos[i] = FloatOf(prev_pos_bits[i]);
    }
    for (int i = 0; i < 4; ++i) {
      delta.ori[i] = FloatOf(ori_bits[i]);
      delta.prev_ori[i] = FloatOf(prev_ori_bits[i]);
      delta.tint[i] = FloatOf(appearance[3 + i]);
    }
    delta.alpha = FloatOf(appearance[0]);
    delta.camera_alpha = FloatOf(appearance[1]);
    delta.scale = FloatOf(appearance[2]);
    delta.appearance_flags = static_cast<uint8_t>(appearance[7] & 0xFFu);
    delta.draw_distance = draw_distance;
    delta.draw_fade_factor = fade_factor;
    delta.light_zone = light_zone;
    delta.own_light_zone = own_light_zone;

    uint8_t sflags = 0u;
    if (interpolate) sflags |= REFII_ENTITY_FLAG_INTERPOLATE;
    if (entity == hero_p1_addr || entity == hero_p2_addr) sflags |= REFII_ENTITY_FLAG_IS_PRINCIPAL;
    if (is_mm) sflags |= REFII_ENTITY_FLAG_IS_MULTIMESH;
    if (has_interior) sflags |= REFII_ENTITY_FLAG_HAS_INTERIOR_MESH;
    if (has_draw_range) sflags |= REFII_ENTITY_FLAG_HAS_DRAW_RANGE;
    delta.flags = sflags;

    refii_bridge_entities_submit_dynamic(&delta);
  };

  if (callbacks.enable_partition && armed && counted >= 256u && counted < 65536u) {
    PartitionState& p = StepPartitionState();
    static thread_local std::vector<uint32_t> adds;
    static thread_local std::vector<uint32_t> destroys;
    static thread_local std::unordered_set<uint32_t> dirty;
    adds.clear();
    destroys.clear();
    dirty.clear();
    bool need_reconcile = false;
    {
      std::lock_guard<std::mutex> lock(p.pending_mutex);
      adds.swap(p.pending_adds);
      destroys.swap(p.pending_destroys);
      dirty.swap(p.pending_dirty);
      need_reconcile = p.pending_full_reconcile;
      p.pending_full_reconcile = false;
    }

    const uint32_t owned_gen = refii_bridge_static_world_generation();
    const size_t tracked_total = p.dynamic_entities.size() + p.static_entities.size();
    const std::ptrdiff_t counted_delta =
        static_cast<std::ptrdiff_t>(counted) - static_cast<std::ptrdiff_t>(p.last_counted);
    const std::ptrdiff_t pending_net =
        static_cast<std::ptrdiff_t>(adds.size()) - static_cast<std::ptrdiff_t>(destroys.size());
    if (need_reconcile || p.last_em != em || p.last_armed != armed ||
        p.last_owned_gen != owned_gen || tracked_total == 0u ||
        (p.last_counted != counted && counted_delta != pending_net)) {
      p.ClearPartition();
      p.last_em = em;
      p.last_armed = armed;
      p.last_owned_gen = owned_gen;
      p.last_counted = counted;

      for (uint32_t steps = 0u; PlausibleAligned(node) && steps < guard; ++steps) {
        uint32_t link[3];
        ReadGuestWords(memory, node, link, 3u);
        const uint32_t entity = link[2];
        node = link[0];
        if (!PlausibleAligned(entity)) {
          break;
        }
        bool kept_static = false;
        bool alive = true;
        process_entity(entity, true, &kept_static, true, &alive);
        if (!alive) {
          continue;
        }
        if (kept_static) {
          if (p.static_set.insert(entity).second) {
            p.static_entities.push_back(entity);
            RegisterEntityTwinIndices(memory, EntityFields(memory, entity), entity);
          }
        } else {
          if (p.dynamic_set.insert(entity).second) {
            p.dynamic_entities.push_back(entity);
            p.appearance_captured.insert(entity);
            RegisterEntityTwinIndices(memory, EntityFields(memory, entity), entity);
          }
        }
      }
    } else {
      p.last_counted = counted;
      for (uint32_t e : destroys) {
        if (p.dynamic_set.erase(e) > 0u) {
          SwapRemoveValue(p.dynamic_entities, e);
        }
        if (p.static_set.erase(e) > 0u) {
          SwapRemoveValue(p.static_entities, e);
        }
        p.appearance_captured.erase(e);
        p.static_meta.erase(e);
        dirty.erase(e);
      }
      for (uint32_t de : dirty) {
        p.static_meta.erase(de);
      }

      for (uint32_t e : adds) {
        if (!p.dynamic_set.count(e) && !p.static_set.count(e)) {
          dirty.insert(e);
          if (p.dynamic_set.insert(e).second) {
            p.dynamic_entities.push_back(e);
            if (Plausible(e)) {
              const EntityFields add_fields(memory, e);
              if (Live(add_fields)) {
                RegisterEntityTwinIndices(memory, add_fields, e);
              }
            }
          }
        }
      }

      // 1. Check all dynamic entities (100% every step), evicting dead entities immediately.
      for (size_t i = 0u; i < p.dynamic_entities.size();) {
        const uint32_t entity = p.dynamic_entities[i];
        bool kept_static = false;
        bool alive = true;
        const bool need_appearance =
            p.appearance_captured.insert(entity).second || (dirty.count(entity) != 0u);
        process_entity(entity, dirty.count(entity) != 0u, &kept_static, need_appearance, &alive);
        if (!alive) {
          p.dynamic_set.erase(entity);
          p.dynamic_entities[i] = p.dynamic_entities.back();
          p.dynamic_entities.pop_back();
          p.appearance_captured.erase(entity);
          p.static_meta.erase(entity);
          continue;
        }
        if (kept_static) {
          p.dynamic_set.erase(entity);
          p.dynamic_entities[i] = p.dynamic_entities.back();
          p.dynamic_entities.pop_back();
          if (p.static_set.insert(entity).second) {
            p.static_entities.push_back(entity);
          }
        } else {
          ++i;
        }
      }

      // 2. Check dirty static entities immediately + 1/8th time-sliced static entities.
      const size_t n_static = p.static_entities.size();
      static thread_local std::vector<uint32_t> check_static;
      check_static.clear();
      for (size_t i = (step_serial & 7u); i < n_static; i += 8u) {
        check_static.push_back(p.static_entities[i]);
      }
      for (uint32_t de : dirty) {
        if (p.static_set.count(de) != 0u) {
          check_static.push_back(de);
        }
      }
      p.seen_scratch.clear();
      for (uint32_t entity : check_static) {
        if (!p.seen_scratch.insert(entity).second) {
          continue;
        }
        bool kept_static = false;
        bool alive = true;
        const bool need_appearance =
            p.appearance_captured.insert(entity).second || (dirty.count(entity) != 0u);
        process_entity(entity, true, &kept_static, need_appearance, &alive);
        if (!alive) {
          p.static_set.erase(entity);
          SwapRemoveValue(p.static_entities, entity);
          p.appearance_captured.erase(entity);
          p.static_meta.erase(entity);
          continue;
        }
        if (!kept_static) {
          p.static_set.erase(entity);
          SwapRemoveValue(p.static_entities, entity);
          if (p.dynamic_set.insert(entity).second) {
            p.dynamic_entities.push_back(entity);
          }
        }
      }
    }
  } else {
    if (callbacks.enable_partition) {
      StepPartitionState().last_em = 0u;
    }
    for (uint32_t steps = 0u; Plausible(node) && steps < guard; ++steps) {
      uint32_t link[3];
      ReadGuestWords(memory, node, link, 3u);
      const uint32_t entity = link[2];
      node = link[0];
      if (!Plausible(entity)) {
        break;
      }
      process_entity(entity, false, nullptr);
    }
  }

  if (callbacks.collectable_masks != nullptr) {
    constexpr uint32_t kMaxCollectedKeys = 256u;
    uint32_t key_pairs[kMaxCollectedKeys * 2u];
    const uint32_t key_count = callbacks.collectable_masks(key_pairs, kMaxCollectedKeys * 2u);
    for (uint32_t i = 0u; i < key_count; ++i) {
      refii_bridge_entities_submit_collected_key(key_pairs[i * 2u], key_pairs[i * 2u + 1u]);
    }
  }

  refii_bridge_entities_end_step();
}

}  // namespace refii::fable2::walk
