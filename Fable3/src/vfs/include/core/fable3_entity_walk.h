#pragma once

// refii — Fable 3 header-only entity, placement, attachment, collectable, layer, and dead-entity
// walker shared by the guest step-end delta producer (view_feed.cpp) and host bridge/tests
// (entity_feed.cpp, entity_walk_test.cpp). Zero host-library linkage.

#include <algorithm>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <initializer_list>
#include <mutex>
#include <unordered_set>
#include <vector>

#include "core/appearance_snapshot.h"
#include "core/appearance_sublist.h"
#include "core/entity_walk_common.h"
#include "core/guest_span.h"
#include "core/payload_bridge.h"
#include "core/stated_static_world.h"
#include "../fable3_guest_build.h"

namespace refii::fable3::walk {

using refii::hostcore::GuestBlockWord;
using refii::hostcore::GuestSpan;
using refii::hostcore::ReadGuestWords;

constexpr uint32_t kMaxListed = 32768u;
constexpr uint32_t kEntityStride = 29u;
constexpr uint32_t kOne = 0x3F800000u;
constexpr uint32_t kAppearanceDrawable = 1u;
constexpr uint32_t kAppearanceSaturationMask = 2u;
constexpr uint32_t kAppearanceNoAlphaDepthWrites = 4u;
constexpr uint32_t kCreatureComponent = 24u;
constexpr uint32_t kAttachmentComponent = 26u;
constexpr uint32_t kMultipleMeshComponent = 5u;
constexpr uint32_t kLightComponent = 8u;
constexpr uint32_t kBuildingComponent = 79u;
constexpr uint32_t kCollectableComponent = 84u;
constexpr uint32_t kMeshRecordBytes = 64u;
constexpr uint32_t kAttachmentGripWords = 18u;
constexpr uint32_t kAttachmentName = 64u;

inline bool Plausible(uint32_t address) { return refii::walk::PlausibleAddress(address); }
inline bool PlausibleAligned(uint32_t address) { return refii::walk::PlausibleAlignedPointer(address); }

template <typename Memory>
inline uint32_t WordAt(const Memory& memory, uint32_t address) {
  return Plausible(address) ? memory.Word(address) : 0u;
}

using EntityFields = GuestSpan<0x18u, 0x95u>;
using RenderableFields = GuestSpan<0x24u, 0x124u>;

inline uint32_t EntityWord(const EntityFields& fields, uint32_t entity, uint32_t offset) {
  return Plausible(entity + offset) ? fields.Word(offset) : 0u;
}

inline bool Live(const EntityFields& fields) { return (fields.Byte(0x94u) & 0x40u) != 0u; }

template <typename Memory>
inline void ListNode(const Memory& memory, uint32_t node, uint32_t* out_entity, uint32_t* out_next) {
  uint32_t link[3];
  ReadGuestWords(memory, node, link, 3u);
  *out_next = link[0];
  *out_entity = link[2];
}

struct ComponentPairs {
  static constexpr uint32_t kMaxBytes = 8u * 128u;

  uint8_t bytes[kMaxBytes];
  uint32_t pairs = 0u;

  template <typename Memory>
  ComponentPairs(const Memory& memory, const EntityFields& fields, uint32_t entity) {
    const uint32_t first = EntityWord(fields, entity, 0x54u);
    const uint32_t last = EntityWord(fields, entity, 0x58u);
    if (!Plausible(first) || last < first || last - first > kMaxBytes) {
      return;
    }

    pairs = (last - first + 7u) / 8u;
    memory.Copy(first, bytes, pairs * 8u);
  }

  uint32_t Find(uint32_t id) const {
    for (uint32_t pair = 0; pair < pairs; ++pair) {
      if (GuestBlockWord(bytes, pair * 2u) == id) {
        const uint32_t component = GuestBlockWord(bytes, (pair * 2u) + 1u);
        return Plausible(component) ? component : 0u;
      }
    }
    return 0u;
  }
};

constexpr uint16_t kNoField = 0xFFFFu;

enum class PlacementKind : uint8_t { Direct, Delegate, Hybrid };

struct Placement {
  uint32_t vtable;
  PlacementKind kind;
  uint16_t position;
  uint16_t orientation;
};

constexpr Placement kPlacements[] = {
    {0x82007C50u, PlacementKind::Direct, 0x20u, 0x30u},
    {0x820079C8u, PlacementKind::Direct, 0x20u, 0x30u},
    {0x82007AA0u, PlacementKind::Direct, 0x20u, kNoField},
    {0x8209D448u, PlacementKind::Direct, 0x40u, 0x30u},
    {0x82007D28u, PlacementKind::Delegate, 0u, 0u},
    {0x820B8030u, PlacementKind::Delegate, 0u, 0u},
    {0x820078F0u, PlacementKind::Delegate, 0u, 0u},
    {0x82007ED8u, PlacementKind::Delegate, 0u, 0u},
    {0x82007B78u, PlacementKind::Hybrid, 0u, 0u},
    {0x82007E00u, PlacementKind::Hybrid, 0u, 0u},
    {0x820B0C68u, PlacementKind::Hybrid, 0u, 0u},
};

struct PlacementTarget {
  uint32_t vtable;
  uint16_t inner;
  uint16_t position;
  uint16_t orientation;
  bool hop;
  bool matrix;
};

constexpr PlacementTarget kDelegateTargets[] = {
    {0x82006F18u, 0u, 0x50u, 0x60u, false, false},
    {0x82007018u, 0u, 0x40u, 0x50u, false, false},
    {0x82007190u, 0u, 0u, 0u, true, false},
};

constexpr PlacementTarget kBodyTargets[] = {
    {0x82005BD0u, 0u, 0x100u, 0x110u, false, false},
    {0x82005FF0u, 0x38u, 0x120u, 0x160u, false, false},
    {0x82005D20u, 0x50u, 0xD0u, 0xA0u, false, true},
};

const refii::guest::Addr kSharedLightOrientation{0x83599460u};
constexpr uint32_t kIdentity[4] = {0u, 0u, 0u, kOne};

inline float FloatOf(uint32_t bits) {
  float value = 0.0f;
  std::memcpy(&value, &bits, sizeof(value));
  return value;
}

template <typename Memory>
inline bool UnitQuaternionAt(const Memory& memory, uint32_t at, uint32_t* out) {
  return refii::walk::UnitQuaternionAt(memory, at, out);
}

template <size_t N>
inline const PlacementTarget* FindTarget(const PlacementTarget (&targets)[N], uint32_t vtable) {
  const uint32_t named = refii::guest::ToTu3(vtable);
  for (const PlacementTarget& target : targets) {
    if (target.vtable == named) {
      return &target;
    }
  }
  return nullptr;
}

template <typename Memory>
inline bool QuaternionOfColumns(const Memory& memory, uint32_t at, uint32_t* out) {
  uint32_t bits[12];
  ReadGuestWords(memory, at, bits, 12u);
  float m[12];
  for (uint32_t i = 0; i < 12u; ++i) {
    m[i] = FloatOf(bits[i]);
    if (!std::isfinite(m[i])) {
      return false;
    }
  }

  float q[4];
  const float trace = m[0] + m[5] + m[10];
  if (trace > 0.0f) {
    const float s = std::sqrt(trace + 1.0f);
    const float f = 0.5f / s;
    q[3] = s * 0.5f;
    q[0] = (m[6] - m[9]) * f;
    q[1] = (m[8] - m[2]) * f;
    q[2] = (m[1] - m[4]) * f;
  } else {
    uint32_t i = m[5] > m[0] ? 1u : 0u;
    if (m[10] > m[5u * i]) i = 2u;
    const uint32_t j = (i + 1u) % 3u;
    const uint32_t k = (i + 2u) % 3u;
    const float s = std::sqrt((m[5u * i] - (m[5u * j] + m[5u * k])) + 1.0f);
    if (!(s > 0.0f)) {
      return false;
    }
    const float f = 0.5f / s;
    q[i] = s * 0.5f;
    q[j] = (m[(4u * i) + j] + m[(4u * j) + i]) * f;
    q[k] = (m[(4u * i) + k] + m[(4u * k) + i]) * f;
    q[3] = (m[(4u * j) + k] - m[(4u * k) + j]) * f;
  }

  for (uint32_t lane = 0; lane < 4u; ++lane) {
    std::memcpy(&out[lane], &q[lane], sizeof(float));
  }
  return true;
}

template <typename Memory>
inline bool ReadTarget(const Memory& memory, uint32_t object, const PlacementTarget& target,
                       uint32_t* out_position, uint32_t* out_orientation) {
  uint32_t from = object;
  if (target.inner != 0u) {
    from = WordAt(memory, object + target.inner);
    if (from == 0u) {
      std::memset(out_position, 0, 3u * sizeof(uint32_t));
      std::memcpy(out_orientation, kIdentity, sizeof(kIdentity));
      return true;
    }
    if (!Plausible(from)) {
      return false;
    }
  }
  ReadGuestWords(memory, from + target.position, out_position, 3u);
  return target.matrix ? QuaternionOfColumns(memory, from + target.orientation, out_orientation)
                       : UnitQuaternionAt(memory, from + target.orientation, out_orientation);
}

template <typename Memory>
inline bool ReadBody(const Memory& memory, uint32_t body, uint32_t* out_position,
                     uint32_t* out_orientation, uint32_t* out_vtable) {
  const uint32_t body_vtable = Plausible(body) ? memory.Word(body) : 0u;
  const PlacementTarget* target = FindTarget(kBodyTargets, body_vtable);
  if (target == nullptr) {
    *out_vtable = body_vtable;
    return false;
  }
  return ReadTarget(memory, body, *target, out_position, out_orientation);
}

template <typename Memory>
inline bool LivePlacement(const Memory& memory, uint32_t placement, uint32_t* out_position,
                          uint32_t* out_orientation, uint32_t* out_vtable) {
  *out_vtable = 0u;
  if (!PlausibleAligned(placement)) {
    return false;
  }
  const uint32_t vtable = memory.Word(placement);
  *out_vtable = vtable;
  const Placement* layout = nullptr;
  const uint32_t named = refii::guest::ToTu3(vtable);
  for (const Placement& candidate : kPlacements) {
    if (candidate.vtable == named) {
      layout = &candidate;
      break;
    }
  }
  if (layout == nullptr) {
    return false;
  }

  switch (layout->kind) {
    case PlacementKind::Direct:
      ReadGuestWords(memory, placement + layout->position, out_position, 3u);
      if (layout->orientation == kNoField) {
        if (!UnitQuaternionAt(memory, kSharedLightOrientation, out_orientation)) {
          std::memcpy(out_orientation, kIdentity, sizeof(kIdentity));
        }
      } else if (!UnitQuaternionAt(memory, placement + layout->orientation, out_orientation)) {
        return false;
      }
      return true;

    case PlacementKind::Delegate: {
      const uint32_t object = WordAt(memory, placement + 0x20u);
      if (object == 0u) {
        std::memset(out_position, 0, 3u * sizeof(uint32_t));
        std::memcpy(out_orientation, kIdentity, sizeof(kIdentity));
        return true;
      }
      const uint32_t object_vtable = PlausibleAligned(object) ? memory.Word(object) : 0u;
      const PlacementTarget* target = FindTarget(kDelegateTargets, object_vtable);
      if (target == nullptr) {
        *out_vtable = object_vtable;
        return false;
      }
      if (!target->hop) {
        return ReadTarget(memory, object, *target, out_position, out_orientation);
      }
      const uint32_t body = WordAt(memory, object + 0x38u);
      if (body == 0u) {
        std::memset(out_position, 0, 3u * sizeof(uint32_t));
        std::memcpy(out_orientation, kIdentity, sizeof(kIdentity));
        return true;
      }
      return ReadBody(memory, body, out_position, out_orientation, out_vtable);
    }

    case PlacementKind::Hybrid: {
      const uint32_t object = WordAt(memory, placement + 0x20u);
      const uint32_t body = PlausibleAligned(object) ? WordAt(memory, object + 0x38u) : 0u;
      if (body == 0u) {
        ReadGuestWords(memory, placement + 0x80u, out_position, 3u);
        std::memcpy(out_orientation, kIdentity, sizeof(kIdentity));
        return true;
      }
      if (!ReadBody(memory, body, out_position, out_orientation, out_vtable)) {
        return false;
      }
      if (memory.Byte(placement + 0xB4u) != 0u) {
        ReadGuestWords(memory, placement + 0x80u, out_position, 3u);
      }
      return true;
    }
  }
  return false;
}

inline uint32_t HighlightWord(const RenderableFields& look) {
  uint32_t bytes[3];
  bool lit = false;
  for (uint32_t lane = 0; lane < 3u; ++lane) {
    const float value = FloatOf(look.Word(0xD0u + (lane * 4u)));
    const float clamped = !(value > 0.0f) ? 0.0f : (value > 1.0f ? 1.0f : value);
    bytes[lane] = static_cast<uint32_t>(clamped * 255.0f + 0.5f);
    lit = lit || bytes[lane] != 0u;
  }
  return lit ? (bytes[2] << 24) | (bytes[1] << 16) | (bytes[0] << 8) | 0xFFu : 0x000000FFu;
}

inline uint32_t AppearanceFlagsWord(const RenderableFields& look, bool dead_creature) {
  uint32_t flags =
      look.Byte(0xE5u) != 0u && look.Word(refii::guest::Pick(0x120u, 0x114u)) == 0u
          ? kAppearanceDrawable
          : 0u;
  if (look.Byte(0xE4u) != 0u) {
    flags |= kAppearanceSaturationMask;
  }
  if (look.Byte(0xE0u) != 0u) {
    flags |= kAppearanceNoAlphaDepthWrites;
  }
  if (dead_creature) {
    flags |= refii::hostcore::kAppearanceDeadCreature;
  }
  return flags;
}

struct DefaultStaticFilter {
  bool operator()(uint32_t, uint64_t, uint32_t, uint32_t, const uint32_t*, const uint32_t*, bool,
                  uint32_t, const uint32_t*) const {
    return false;
  }
};

struct NoAttachmentVisit {
  void operator()(uint32_t, uint32_t, uint32_t, uint32_t) const {}
};

template <typename Memory, typename Visit>
inline void CollectEntityAttachments(const Memory& memory, uint32_t entity,
                                     const ComponentPairs& components, uint32_t* written,
                                     uint32_t max_records, Visit&& visit) {
  if (*written >= max_records) {
    return;
  }
  const uint32_t attachment = components.Find(kAttachmentComponent);
  const uint32_t sentinel = attachment == 0u ? 0u : WordAt(memory, attachment + 0xCu);
  if (!Plausible(sentinel)) {
    return;
  }
  uint32_t link = memory.Word(sentinel);
  for (uint32_t depth = 0u; depth < 64u && *written < max_records && link != sentinel && Plausible(link);
       ++depth) {
    uint32_t record = 0u;
    ListNode(memory, link, &record, &link);
    const uint32_t child = Plausible(record) ? WordAt(memory, WordAt(memory, record + 4u)) : 0u;
    if (!Plausible(child) || (memory.Byte(child + 0x94u) & 0x40u) == 0u) {
      continue;
    }
    visit(entity, record, child, *written);
    ++(*written);
  }
}

template <typename Memory, typename NoteUnknown, typename StaticFilter = DefaultStaticFilter,
          typename AttachmentVisit = NoAttachmentVisit>
inline uint32_t WalkEntities(const Memory& memory, uint32_t em, uint32_t* out, uint32_t max_entities,
                             NoteUnknown&& note_unknown, StaticFilter&& static_filter = {},
                             uint32_t* out_att_count = nullptr, uint32_t max_attachments = 0u,
                             AttachmentVisit&& attachment_visit = {}) {
  const bool want_entities = out != nullptr && max_entities > 0u;
  const bool want_attachments = out_att_count != nullptr && max_attachments > 0u;
  uint32_t written = 0u;
  uint32_t att_written = 0u;
  uint32_t node = WordAt(memory, em + 4u);
  for (uint32_t walked = 0u;
       Plausible(node) && walked < kMaxListed &&
       ((want_entities && written < max_entities) || (want_attachments && att_written < max_attachments));
       ++walked) {
    uint32_t entity = 0u;
    ListNode(memory, node, &entity, &node);
    if (!Plausible(entity)) {
      continue;
    }
    const EntityFields fields(memory, entity);
    if (!Live(fields)) {
      continue;
    }
    const ComponentPairs components(memory, fields, entity);
    if (want_attachments && att_written < max_attachments) {
      CollectEntityAttachments(memory, entity, components, &att_written, max_attachments, attachment_visit);
    }
    if (!want_entities || written >= max_entities) {
      continue;
    }
    const uint32_t renderable = components.Find(3u);
    if (renderable == 0u) {
      continue;
    }
    uint32_t model = 0u;
    for (uint32_t id : {6u, 4u}) {
      const uint32_t mesh = components.Find(id);
      if (mesh != 0u && (model = memory.Word(mesh + 0x18u)) != 0u) {
        break;
      }
    }
    uint32_t* row = out + (written * kEntityStride);
    const RenderableFields look(memory, renderable);
    look.Words(0xA0u, row + 12, 3u);
    look.Words(0xB0u, row + 15, 4u);
    uint32_t vtable = 0u;
    const bool live = LivePlacement(memory, EntityWord(fields, entity, 0x80u), row, row + 3, &vtable);
    if (!live) {
      std::memcpy(row, row + 12, 7u * sizeof(uint32_t));
      if (vtable != 0u) {
        note_unknown(vtable);
      }
    }
    row[7] = model;
    row[8] = entity;
    row[9] = fields.Word(0x18u);
    row[10] = fields.Word(0x1Cu);
    row[11] = fields.Word(0x20u);
    row[19] = live && look.Byte(0xE9u) != 0u ? 1u : 0u;
    row[20] = HighlightWord(look);

    uint32_t* appearance = row + 21;
    appearance[0] = look.Word(0x7Cu);
    appearance[1] = look.Word(0x80u);
    appearance[2] = look.Word(0x78u);
    look.Words(0x50u, appearance + 3, 4u);
    const uint32_t creature = components.Find(kCreatureComponent);
    appearance[7] = AppearanceFlagsWord(look, refii::hostcore::IsDeadCreature(memory, creature));
    const bool has_dynamic = creature != 0u || components.Find(6u) != 0u || components.Find(84u) != 0u;
    const uint64_t uid = (static_cast<uint64_t>(row[9]) << 32) | row[10];
    if (static_filter(row[11], uid, entity, renderable, row, row + 3, has_dynamic, row[20], appearance)) {
      continue;
    }
    ++written;
  }
  if (out_att_count != nullptr) {
    *out_att_count = att_written;
  }
  return written;
}

template <typename Memory, typename Visit>
inline uint32_t ForEachAttachment(const Memory& memory, uint32_t em, uint32_t max_records, Visit&& visit) {
  uint32_t written = 0u;
  uint32_t node = WordAt(memory, em + 4u);
  for (uint32_t walked = 0u; Plausible(node) && walked < kMaxListed && written < max_records; ++walked) {
    uint32_t entity = 0u;
    ListNode(memory, node, &entity, &node);
    if (!Plausible(entity)) {
      continue;
    }
    const EntityFields fields(memory, entity);
    if (!Live(fields)) {
      continue;
    }
    CollectEntityAttachments(memory, entity, ComponentPairs(memory, fields, entity), &written, max_records, visit);
  }
  return written;
}

template <typename Memory>
inline bool ReadRep(const Memory& memory, uint32_t field, char* out, uint32_t capacity, bool whole) {
  return refii::walk::ReadGuestRepString(memory, field, out, capacity, whole);
}

template <typename Memory>
inline uint32_t PresentedGame(const Memory& memory) {
  const uint32_t kComponentManager = refii::guest::Address(0x83596F3Cu);
  const uint32_t kPresentedGame = refii::guest::Address(0x83597030u);
  const uint32_t kMainGameComponent = refii::guest::Address(0x82001A84u);
  const uint32_t kGuiWorldComponent = refii::guest::Address(0x82096D7Cu);

  const uint32_t game = WordAt(memory, kPresentedGame);
  if (!Plausible(game)) {
    return 0u;
  }
  const uint32_t sentinel = WordAt(memory, WordAt(memory, kComponentManager));
  uint32_t node = WordAt(memory, sentinel);
  for (uint32_t walked = 0u; Plausible(node) && node != sentinel && walked < 8u; ++walked) {
    const uint32_t component = WordAt(memory, node + 8u);
    const uint32_t vtable = WordAt(memory, component);
    if ((vtable == kMainGameComponent || vtable == kGuiWorldComponent) &&
        WordAt(memory, component + 0xCu) == game) {
      return game;
    }
    node = WordAt(memory, node);
  }
  return 0u;
}

template <typename Memory>
inline uint32_t EntityManager(const Memory& memory) {
  const uint32_t game = PresentedGame(memory);
  if (game == 0u || memory.Byte(game + 0xBAu) == 0u) {
    return 0u;
  }
  const uint32_t em = WordAt(memory, WordAt(memory, WordAt(memory, game + 0x1Cu) + 4u) + 4u);
  return Plausible(em) ? em : 0u;
}

template <typename Memory>
inline uint32_t WorldManager(const Memory& memory) {
  const uint32_t game = PresentedGame(memory);
  const uint32_t container = game == 0u ? 0u : WordAt(memory, WordAt(memory, game + 0x1Cu) + 4u);
  const uint32_t world = WordAt(memory, WordAt(memory, container + 0x10u) + 4u);
  return Plausible(world) ? world : 0u;
}

template <typename Memory>
inline uint32_t HeroAtSlot(const Memory& memory, uint32_t em, uint32_t slot) {
  if (!Plausible(em)) {
    return 0u;
  }
  const uint32_t entity = WordAt(memory, WordAt(memory, em + slot));
  return Plausible(entity) ? entity : 0u;
}

template <typename Memory>
inline bool LightIgnoresZoning(const Memory& memory, const ComponentPairs& components) {
  const uint32_t light = components.Find(kLightComponent);
  return light != 0u && memory.Byte(light + 0x9Au) != 0u;
}

template <typename Memory>
inline void ComputeLightZones(const Memory& memory, const EntityFields& fields,
                              const ComponentPairs& components, uint32_t renderable,
                              const RenderableFields& look, uint32_t* out_light_zone,
                              uint32_t* out_own_light_zone) {
  if (LightIgnoresZoning(memory, components)) {
    *out_light_zone = 0u;
    *out_own_light_zone = 0u;
    return;
  }
  if (renderable == 0u) {
    *out_light_zone = 1u;
    *out_own_light_zone = 1u;
    return;
  }
  const uint32_t own_zone = look.Word(refii::guest::Pick(0x100u, 0xF4u));
  *out_own_light_zone = own_zone;
  if (components.Find(kBuildingComponent) != 0u &&
      look.Word(refii::guest::Pick(0xFCu, 0xF0u)) == 0u) {
    *out_light_zone = Live(fields) ? (fields.Word(0x20u) & 0x7FFFFFFFu) : 1u;
  } else {
    *out_light_zone = own_zone;
  }
}

template <typename Memory>
inline void MultiMeshFlags(const Memory& memory, const ComponentPairs& components,
                           bool* out_is_multimesh, bool* out_has_interior) {
  *out_is_multimesh = false;
  *out_has_interior = false;
  const uint32_t comp = components.Find(kMultipleMeshComponent);
  if (comp == 0u) {
    return;
  }
  const uint32_t begin = WordAt(memory, comp + 0x10u);
  const uint32_t end = WordAt(memory, comp + 0x14u);
  const uint32_t cap = WordAt(memory, comp + 0x18u);
  if (!Plausible(begin) || end <= begin || cap < end || ((end - begin) % kMeshRecordBytes) != 0u ||
      ((cap - begin) % kMeshRecordBytes) != 0u || (end - begin) > 0x10000u) {
    return;
  }
  for (uint32_t at = begin; at + kMeshRecordBytes <= end; at += kMeshRecordBytes) {
    if (memory.Word(at + 4u) != 0u) {
      *out_is_multimesh = true;
      if (memory.Byte(at + 0x3Cu) != 0u) {
        *out_has_interior = true;
        return;
      }
    }
  }
}

template <typename Memory>
inline uint32_t ReadDeactivatedLayers(const Memory& memory, uint32_t wm, uint32_t* out,
                                      uint32_t capacity) {
  return refii::walk::ReadDeactivatedLayersAt(memory, wm, 0x4Cu, 0x50u, out, capacity);
}

template <typename Memory>
inline uint32_t ReadDeadEntities(const Memory& memory, uint32_t em, uint64_t* out_uids,
                                 uint32_t max_uids) {
  return refii::walk::ReadDeadEntityUidsAt(memory, em, 0xECu, 0xF0u, out_uids, max_uids);
}

using PartitionState = refii::walk::PartitionState;

inline void SwapRemoveValue(std::vector<uint32_t>& vec, uint32_t value) {
  refii::walk::SwapRemoveUint32(vec, value);
}

template <typename Memory>
inline void RegisterEntityTwinIndices(const Memory& memory, const ComponentPairs& components,
                                      uint32_t entity) {
  const uint32_t comp4 = components.Find(4u);
  if (comp4 != 0u) {
    const uint32_t idx = WordAt(memory, comp4 + 16u);
    if (idx != 0xFFFFFFFFu) {
      refii_bridge_world_twin_entity_set(idx, entity);
      return;
    }
  }
  const uint32_t comp5 = components.Find(5u);
  if (comp5 != 0u) {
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

inline PartitionState& StepPartitionState() {
  static PartitionState state;
  return state;
}

inline void NotifyEntityAdded(uint32_t entity) { StepPartitionState().NotifyAdd(entity); }
inline void NotifyEntityDestroyed(uint32_t entity) { StepPartitionState().NotifyDestroy(entity); }
inline void MarkPartitionEntityDirty(uint32_t entity) { StepPartitionState().MarkDirty(entity); }
inline void InvalidatePartition() { StepPartitionState().Invalidate(); }

using StaticWorldStepGuard = refii::walk::StaticWorldStepGuard;

template <typename Memory>
inline void PublishGuestStep(const Memory& memory, uint64_t sim_tick, uint32_t guest_frame,
                             bool enable_partition = false, uint32_t dog_p1_addr = 0u,
                             uint32_t dog_p2_addr = 0u) {
  static uint32_t step_serial = 0u;
  ++step_serial;

  StaticWorldStepGuard static_world_lock;

  const uint32_t em = EntityManager(memory);
  const uint32_t wm = WorldManager(memory);
  if (refii_bridge_static_world_should_sync_auxiliaries(step_serial) != 0) {
    constexpr uint32_t kMaxAux = 4096u;
    uint32_t layers_buf[kMaxAux];
    const uint32_t lc = ReadDeactivatedLayers(memory, wm, layers_buf, kMaxAux);
    refii_bridge_static_world_sync_deactivated_layers(layers_buf, lc < kMaxAux ? lc : kMaxAux);
    uint64_t dead_buf[kMaxAux];
    const uint32_t dc = ReadDeadEntities(memory, em, dead_buf, kMaxAux);
    refii_bridge_static_world_sync_dead_entities(dead_buf, dc);
  }

  const uint32_t hero_p1 = HeroAtSlot(memory, em, 0x80u);
  const uint32_t hero_p2 = HeroAtSlot(memory, em, 0x88u);
  auto resolve_zone_for = [&](uint32_t eaddr) -> uint32_t {
    if (!Plausible(eaddr)) {
      return 1u;
    }
    const EntityFields f(memory, eaddr);
    const ComponentPairs comps(memory, f, eaddr);
    const uint32_t r = comps.Find(3u);
    if (r == 0u) {
      return LightIgnoresZoning(memory, comps) ? 0u : 1u;
    }
    const RenderableFields look(memory, r);
    uint32_t lz = 1u, own = 1u;
    ComputeLightZones(memory, f, comps, r, look, &lz, &own);
    return lz;
  };
  const uint32_t hero_p1_zone = resolve_zone_for(hero_p1);
  const uint32_t hero_p2_zone = resolve_zone_for(hero_p2);

  if (em == 0u) {
    if (enable_partition) {
      StepPartitionState().ClearPartition();
      StepPartitionState().last_em = 0u;
    }
    refii_bridge_entities_begin_step(sim_tick, guest_frame, hero_p1, hero_p2, hero_p1_zone,
                                     hero_p2_zone, dog_p1_addr, dog_p2_addr, 0u);
    refii_bridge_entities_end_step();
    return;
  }

  refii_bridge_entities_begin_step(sim_tick, guest_frame, hero_p1, hero_p2, hero_p1_zone,
                                   hero_p2_zone, dog_p1_addr, dog_p2_addr, 0u);

  uint32_t att_written = 0u;
  constexpr uint32_t kMaxAttachments = 4096u;
  const bool armed = refii_bridge_static_world_is_armed() != 0;

  auto process_entity = [&](uint32_t entity, bool* out_kept_static, bool refresh_appearance = true,
                            bool* out_alive = nullptr) {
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
    const ComponentPairs components(memory, fields, entity);

    const bool has_attach = components.Find(kAttachmentComponent) != 0u;
    if (has_attach) {
      CollectEntityAttachments(memory, entity, components, &att_written, kMaxAttachments,
                               [&](uint32_t parent, uint32_t record, uint32_t child, uint32_t) {
                                 RefiiAttachmentRecord rec{};
                                 rec.child_addr = child;
                                 rec.parent_addr = parent;
                                 rec.dummy_index = memory.Word(record + 0xCu);
                                 rec.ticket = memory.Word(record + 0x90u);
                                 ReadRep(memory, record + 8u, rec.dummy_name, kAttachmentName, false);
                                 uint32_t mat_bits[16];
                                 ReadGuestWords(memory, record + 0x50u, mat_bits, 16u);
                                 for (int i = 0; i < 16; ++i) {
                                   rec.grip_matrix[i] = FloatOf(mat_bits[i]);
                                 }
                                 refii_bridge_entities_submit_attachment(&rec);
                               });
    }

    const uint32_t collectable = components.Find(kCollectableComponent);
    if (collectable != 0u) {
      auto taken = [](uint32_t s) { return s == 1u || s == 2u; };
      const uint32_t mask = (taken(memory.Word(collectable + 0xCu)) ? 1u : 0u) |
                            (taken(memory.Word(collectable + 0x10u)) ? 2u : 0u);
      if (mask != 0u) {
        refii_bridge_entities_submit_collected_key(entity, mask);
      }
    }

    const uint32_t renderable = components.Find(3u);
    if (renderable == 0u) {
      return;
    }

    const uint32_t uid_hi = fields.Word(0x18u);
    const uint32_t uid_lo = fields.Word(0x1Cu);
    const uint64_t uid = (static_cast<uint64_t>(uid_hi) << 32) | uid_lo;
    const uint32_t record_hash = fields.Word(0x20u);
    const bool is_owned = armed && record_hash != 0u &&
                          refii_bridge_static_world_is_owned(record_hash) != 0;

    const RenderableFields look(memory, renderable);
    uint32_t prev_pos_bits[3] = {};
    uint32_t prev_ori_bits[4] = {};
    look.Words(0xA0u, prev_pos_bits, 3u);
    look.Words(0xB0u, prev_ori_bits, 4u);

    uint32_t pos_bits[3] = {};
    uint32_t ori_bits[4] = {};
    uint32_t vtable = 0u;
    const bool live_place =
        LivePlacement(memory, EntityWord(fields, entity, 0x80u), pos_bits, ori_bits, &vtable);
    if (!live_place) {
      std::memcpy(pos_bits, prev_pos_bits, sizeof(pos_bits));
      std::memcpy(ori_bits, prev_ori_bits, sizeof(ori_bits));
    }

    const uint32_t highlight_rgba = HighlightWord(look);
    const uint32_t alpha_bits = look.Word(0x7Cu);
    const uint32_t cam_alpha_bits = look.Word(0x80u);
    const uint32_t scale_bits = look.Word(0x78u);
    uint32_t tint_bits[4] = {};
    look.Words(0x50u, tint_bits, 4u);
    const uint32_t creature = components.Find(kCreatureComponent);
    const uint32_t anim_mesh = components.Find(6u);
    const uint32_t morph = components.Find(20u);
    const uint32_t eyes = components.Find(7u);
    const uint32_t app_flags =
        AppearanceFlagsWord(look, refii::hostcore::IsDeadCreature(memory, creature));

    uint32_t light_zone = 1u, own_light_zone = 1u;
    ComputeLightZones(memory, fields, components, renderable, look, &light_zone, &own_light_zone);

    if (is_owned) {
      const bool has_dynamic =
          creature != 0u || anim_mesh != 0u || collectable != 0u || morph != 0u;
      if (refii_bridge_static_world_try_consume_stationary(
              record_hash, uid, entity, pos_bits, ori_bits, has_dynamic ? 1 : 0, highlight_rgba,
              alpha_bits, cam_alpha_bits, scale_bits, RefiiPackTintRgba8(tint_bits), app_flags,
              light_zone, own_light_zone) != 0) {
        if (out_kept_static) {
          *out_kept_static = !has_attach && collectable == 0u;
        }
        return;
      }
    }

    PartitionState* partition_state = enable_partition ? &StepPartitionState() : nullptr;
    uint32_t model = 0u;
    bool is_mm = false, has_interior = false;
    bool have_meta = false;
    if (partition_state != nullptr && !refresh_appearance) {
      const auto meta_it = partition_state->static_meta.find(entity);
      if (meta_it != partition_state->static_meta.end()) {
        model = meta_it->second.model_hash;
        is_mm = meta_it->second.is_mm;
        has_interior = meta_it->second.has_interior;
        have_meta = true;
      }
    }
    if (!have_meta) {
      if (anim_mesh != 0u) {
        model = memory.Word(anim_mesh + 0x18u);
      }
      if (model == 0u) {
        const uint32_t static_mesh = components.Find(4u);
        if (static_mesh != 0u) {
          model = memory.Word(static_mesh + 0x18u);
        }
      }
      MultiMeshFlags(memory, components, &is_mm, &has_interior);
      if (partition_state != nullptr) {
        partition_state->static_meta[entity] =
            refii::walk::EntityStaticMeta{model, is_mm, has_interior};
      }
    }

    if (refresh_appearance && (morph != 0u || eyes != 0u)) {
      refii::hostcore::RefreshSingleEntityAppearance(
          memory, entity, renderable, morph, eyes,
          refii::hostcore::kFable3AppearanceCaptureLayout);
    }

    uint32_t caster_flags = look.Word(0x90u) & ~0x100u;
    if (look.Byte(0xE1u) != 0u) {
      caster_flags |= 0x100u;
    }

    RefiiEntityDelta delta{};
    delta.entity_addr = entity;
    delta.unique_id = uid;
    delta.record_hash = record_hash;
    delta.model_hash = model;
    delta.highlight_rgba = highlight_rgba;
    delta.caster_flags = caster_flags;
    for (int i = 0; i < 3; ++i) {
      delta.pos[i] = FloatOf(pos_bits[i]);
      delta.prev_pos[i] = FloatOf(prev_pos_bits[i]);
    }
    for (int i = 0; i < 4; ++i) {
      delta.ori[i] = FloatOf(ori_bits[i]);
      delta.prev_ori[i] = FloatOf(prev_ori_bits[i]);
      delta.tint[i] = FloatOf(tint_bits[i]);
    }
    delta.alpha = FloatOf(alpha_bits);
    delta.camera_alpha = FloatOf(cam_alpha_bits);
    delta.scale = FloatOf(scale_bits);
    delta.appearance_flags = static_cast<uint8_t>(app_flags & 0xFFu);
    delta.draw_distance = FloatOf(look.Word(0x24u));
    delta.draw_fade_factor = FloatOf(look.Word(0x28u));
    delta.light_zone = light_zone;
    delta.own_light_zone = own_light_zone;

    uint8_t sflags = REFII_ENTITY_FLAG_HAS_DRAW_RANGE;
    if (live_place && look.Byte(0xE9u) != 0u) sflags |= REFII_ENTITY_FLAG_INTERPOLATE;
    if (entity == hero_p1 || entity == hero_p2) sflags |= REFII_ENTITY_FLAG_IS_PRINCIPAL;
    if (is_mm) sflags |= REFII_ENTITY_FLAG_IS_MULTIMESH;
    if (has_interior) sflags |= REFII_ENTITY_FLAG_HAS_INTERIOR_MESH;
    delta.flags = sflags;

    refii_bridge_entities_submit_dynamic(&delta);
  };

  const uint32_t counted = memory.Word(em + 0xCu);
  uint32_t node = WordAt(memory, em + 4u);

  if (enable_partition && armed && counted >= 256u && counted < kMaxListed) {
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

      for (uint32_t walked = 0u; PlausibleAligned(node) && walked < kMaxListed; ++walked) {
        uint32_t entity = 0u;
        ListNode(memory, node, &entity, &node);
        if (!PlausibleAligned(entity)) {
          continue;
        }
        bool kept_static = false;
        bool alive = true;
        process_entity(entity, &kept_static, true, &alive);
        if (!alive) {
          continue;
        }
        if (kept_static) {
          if (p.static_set.insert(entity).second) {
            p.static_entities.push_back(entity);
            const EntityFields tf(memory, entity);
            RegisterEntityTwinIndices(memory, ComponentPairs(memory, tf, entity), entity);
          }
        } else {
          if (p.dynamic_set.insert(entity).second) {
            p.dynamic_entities.push_back(entity);
            p.appearance_captured.insert(entity);
            const EntityFields tf(memory, entity);
            RegisterEntityTwinIndices(memory, ComponentPairs(memory, tf, entity), entity);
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
              const EntityFields tf(memory, e);
              if (Live(tf)) {
                RegisterEntityTwinIndices(memory, ComponentPairs(memory, tf, e), e);
              }
            }
          }
        }
      }

      // 1. Check all dynamic entities every step, evicting dead entities immediately.
      for (size_t i = 0u; i < p.dynamic_entities.size();) {
        const uint32_t entity = p.dynamic_entities[i];
        bool kept_static = false;
        bool alive = true;
        const bool need_appearance =
            p.appearance_captured.insert(entity).second || (dirty.count(entity) != 0u);
        process_entity(entity, &kept_static, need_appearance, &alive);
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
        process_entity(entity, &kept_static, need_appearance, &alive);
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
    if (enable_partition) {
      StepPartitionState().last_em = 0u;
    }
    for (uint32_t walked = 0u; Plausible(node) && walked < kMaxListed; ++walked) {
      uint32_t entity = 0u;
      ListNode(memory, node, &entity, &node);
      if (!Plausible(entity)) {
        continue;
      }
      process_entity(entity, nullptr);
    }
  }

  refii_bridge_entities_end_step();
}

}  // namespace refii::fable3::walk
