#pragma once

// refii — DRY guest-thread snapshot + HF refresh helper for MorphParts and PartHides.
// Runs synchronously inside RebuildParts (where MSVC std::set<LHString> RB-trees in built
// records are live and sorted) and refreshes active/opacity/eye state on the guest HF step.
// Links ONLY refii_runtime (`payload_bridge.h` + `GuestMemoryView`); zero hostcore/hostbridge deps.

#include <cstdint>
#include <cstring>
#include <string>
#include <vector>

#include "core/appearance_sublist.h"
#include "core/guest_span.h"
#include "core/payload_bridge.h"

namespace refii::hostcore {

struct AppearanceCaptureLayout {
  uint8_t morph_component_id;
  uint8_t eyes_component_id;
  uint32_t sublist_offset;
  uint32_t built_record_bytes;
  uint32_t rb_head_offset;
  uint32_t rb_size_offset;
  uint32_t sort_layer_offset;
  uint32_t body_flag_offset;     // UINT32_MAX when unused (F3 -> 0)
  uint32_t displaced_offset;
  uint32_t alpha_offset;         // UINT32_MAX when unused (F2 -> opaque 1.0f)
  uint32_t max_built_records;
};

inline constexpr AppearanceCaptureLayout kFable2AppearanceCaptureLayout{
    17u,
    7u,
    kFable2AppearanceSublistOffset,
    24u,
    8u,
    12u,
    16u,
    20u,
    21u,
    UINT32_MAX,
    64u,
};

inline constexpr AppearanceCaptureLayout kFable3AppearanceCaptureLayout{
    20u,
    7u,
    kFable3AppearanceSublistOffset,
    128u,
    0x28u,
    0x2Cu,
    0x34u,
    UINT32_MAX,
    0x71u,
    0x38u,
    256u,
};

namespace detail {

inline bool PlausibleAppearanceAddr(uint32_t address) {
  return address >= 0x10000u && address < 0xC0000000u;
}

inline bool PlausibleAppearancePtr(uint32_t address) {
  return PlausibleAppearanceAddr(address) && (address & 3u) == 0u;
}

template <typename Memory, typename FindComponentFn>
inline void AppendEyeHashes(const Memory& view, uint32_t entity, uint32_t renderable,
                            const AppearanceCaptureLayout& layout,
                            FindComponentFn&& find_component, uint32_t* out_hashes,
                            uint32_t& written, uint32_t max_hashes) {
  const uint32_t eyes = find_component(entity, layout.eyes_component_id);
  if (!PlausibleAppearancePtr(eyes) || view.Byte(eyes + 0x60u) == 0u ||
      !IsAppearanceSubcomponentActive(view, renderable, layout.sublist_offset, eyes + 0x0Cu)) {
    return;
  }
  const uint32_t right = view.Word(eyes + 0x18u);
  const uint32_t left = view.Word(eyes + 0x28u);
  if (right != 0u && written < max_hashes) {
    out_hashes[written++] = right;
  }
  if (left != 0u && written < max_hashes) {
    out_hashes[written++] = left;
  }
}

inline std::string ReadRbTreeNamesCsv(const GuestMemoryView& view, uint32_t set_head,
                                       uint32_t set_size) {
  if (!PlausibleAppearancePtr(set_head) || set_size == 0u || set_size > 64u) {
    return {};
  }
  uint32_t stack[64];
  uint32_t depth = 0u;
  uint32_t budget = 256u;
  const uint32_t root = view.Word(set_head + 4u);
  if (PlausibleAppearancePtr(root) && root != set_head) {
    stack[depth++] = root;
  }

  std::string csv;
  bool first = true;
  while (depth != 0u && budget-- != 0u) {
    const uint32_t node = stack[--depth];
    if (!PlausibleAppearancePtr(node) || node == set_head) {
      continue;
    }
    if (view.Byte(node + 17u) == 0u) {
      const uint32_t handle = view.Word(node + 12u);
      if (PlausibleAppearancePtr(handle)) {
        const uint32_t chars = view.Word(handle);
        const uint32_t length = view.Word(handle + 4u);
        if (PlausibleAppearanceAddr(chars) && length != 0u && length < 96u) {
          char name[96];
          uint32_t n = 0u;
          for (; n < length; ++n) {
            const uint8_t c = view.Byte(chars + n);
            if (c < 0x20u || c > 0x7Eu) {
              break;
            }
            name[n] = static_cast<char>(c);
          }
          if (n == length) {
            if (!first) {
              csv.push_back(';');
            }
            csv.append(name, n);
            first = false;
          }
        }
      }
    }
    const uint32_t left = view.Word(node);
    const uint32_t right = view.Word(node + 8u);
    if (depth + 2u <= 64u) {
      if (PlausibleAppearancePtr(left) && left != set_head) stack[depth++] = left;
      if (PlausibleAppearancePtr(right) && right != set_head) stack[depth++] = right;
    }
  }
  return csv;
}

}  // namespace detail

/// Synchronous capture immediately after `__imp__...RebuildParts`: walks the newly built records
/// and live `std::set<LHString>` RB-trees on the guest thread and pushes into `stated_appearance`.
template <typename FindComponentFn>
inline void CaptureAppearanceSnapshot(const GuestMemoryView& view, uint32_t entity,
                                      const AppearanceCaptureLayout& layout,
                                      FindComponentFn&& find_component) {
  if (view.base == nullptr || !detail::PlausibleAppearancePtr(entity)) {
    return;
  }

  const uint32_t renderable = find_component(entity, 3u);
  const uint32_t morph = find_component(entity, layout.morph_component_id);

  uint32_t hashes[REFII_MORPH_PARTS_MAX]{};
  uint32_t written = 0u;
  uint32_t built_count = 0u;
  uint64_t displaced_mask = 0ull;

  std::vector<std::string> hide_csvs;
  std::vector<RefiiPartHidePartInput> hide_inputs;

  const bool morph_active =
      detail::PlausibleAppearancePtr(morph) &&
      IsAppearanceSubcomponentActive(view, renderable, layout.sublist_offset, morph + 0x0Cu);

  if (detail::PlausibleAppearancePtr(morph)) {
    const uint32_t begin = view.Word(morph + 0x38u);
    const uint32_t end = view.Word(morph + 0x3Cu);
    const uint32_t capacity = view.Word(morph + 0x40u);
    const uint32_t stride = layout.built_record_bytes;
    const bool built_usable =
        detail::PlausibleAppearancePtr(begin) && end > begin && capacity >= end &&
        ((end - begin) % stride) == 0u && ((capacity - begin) % stride) == 0u &&
        (end - begin) <= stride * layout.max_built_records;

    if (built_usable) {
      built_count = (end - begin) / stride;
      hide_csvs.reserve(built_count);
      hide_inputs.reserve(built_count);

      for (uint32_t at = begin; at + stride <= end; at += stride) {
        const uint32_t hash = view.Word(at);
        float alpha = 1.0f;
        if (layout.alpha_offset != UINT32_MAX) {
          const uint32_t alpha_bits = view.Word(at + layout.alpha_offset);
          std::memcpy(&alpha, &alpha_bits, sizeof(alpha));
        }

        const bool opaque = layout.alpha_offset == UINT32_MAX || alpha > 0.9999f;
        const std::string csv = detail::ReadRbTreeNamesCsv(
            view, view.Word(at + layout.rb_head_offset), view.Word(at + layout.rb_size_offset));
        hide_csvs.push_back(csv);
        RefiiPartHidePartInput item{};
        item.model_hash = hash;
        item.sort_layer = static_cast<int32_t>(view.Word(at + layout.sort_layer_offset));
        item.is_body_part =
            layout.body_flag_offset != UINT32_MAX && view.Byte(at + layout.body_flag_offset) != 0u
                ? 1u
                : 0u;
        item.is_opaque = opaque ? 1u : 0u;
        hide_inputs.push_back(item);

        if (morph_active && hash != 0u && alpha > 0.0f && written < REFII_MORPH_PARTS_MAX) {
          if (written < 64u && view.Byte(at + layout.displaced_offset) != 0u) {
            displaced_mask |= (1ull << written);
          }
          hashes[written++] = hash;
        }
      }
      for (size_t i = 0; i < hide_inputs.size(); ++i) {
        hide_inputs[i].names_csv = hide_csvs[i].c_str();
      }
    } else if (morph_active) {
      const uint32_t first = view.Word(morph + 0x28u);
      const uint32_t last = view.Word(morph + 0x2Cu);
      if (detail::PlausibleAppearancePtr(first) && last > first && ((last - first) % 4u) == 0u &&
          (last - first) <= 0x4000u) {
        for (uint32_t at = first; at + 4u <= last && written < REFII_MORPH_PARTS_MAX; at += 4u) {
          const uint32_t hash = view.Word(at);
          if (hash != 0u) {
            hashes[written++] = hash;
          }
        }
      }
    }
  }

  // The guest also rebuilds a morph it has taken out of the active list and is about to put back.
  // That list is not what the entity draws; the walk states the parts once the step has ended.
  if (morph_active) {
    detail::AppendEyeHashes(view, entity, renderable, layout, find_component, hashes, written,
                            REFII_MORPH_PARTS_MAX);
    refii_bridge_morph_parts_set(entity, hashes, written, built_count, displaced_mask);
  }
  if (!hide_inputs.empty()) {
    refii_bridge_part_hides_set(entity, hide_inputs.data(),
                                static_cast<uint32_t>(hide_inputs.size()));
  } else {
    refii_bridge_part_hides_set(entity, nullptr, 0u);
  }
}

/// Single-entity guest HF step refresh: updates MorphParts active list (Hollow Man crumble,
/// F3 per-part alpha > 0, comp7 eyes, initial source list before first RebuildParts) and F3
/// PartHides opacities WITHOUT touching any RB-tree pointers.
template <typename Memory>
inline void RefreshSingleEntityAppearance(const Memory& memory, uint32_t entity,
                                          uint32_t renderable, uint32_t morph, uint32_t eyes,
                                          const AppearanceCaptureLayout& layout) {
  if (!detail::PlausibleAppearancePtr(entity) || (morph == 0u && eyes == 0u)) {
    return;
  }

  uint32_t hashes[REFII_MORPH_PARTS_MAX]{};
  uint32_t written = 0u;
  uint32_t built_count = 0u;
  uint64_t displaced_mask = 0ull;

  const bool morph_active =
      detail::PlausibleAppearancePtr(morph) &&
      IsAppearanceSubcomponentActive(memory, renderable, layout.sublist_offset, morph + 0x0Cu);

  if (detail::PlausibleAppearancePtr(morph)) {
    const uint32_t begin = memory.Word(morph + 0x38u);
    const uint32_t end = memory.Word(morph + 0x3Cu);
    const uint32_t capacity = memory.Word(morph + 0x40u);
    const uint32_t stride = layout.built_record_bytes;
    const bool built_usable =
        detail::PlausibleAppearancePtr(begin) && end > begin && capacity >= end &&
        ((end - begin) % stride) == 0u && ((capacity - begin) % stride) == 0u &&
        (end - begin) <= stride * layout.max_built_records;

    if (built_usable) {
      built_count = (end - begin) / stride;
      uint8_t opaque_flags[256]{};
      uint32_t idx = 0u;
      for (uint32_t at = begin; at + stride <= end && idx < 256u; at += stride, ++idx) {
        const uint32_t hash = memory.Word(at);
        float alpha = 1.0f;
        if (layout.alpha_offset != UINT32_MAX) {
          const uint32_t alpha_bits = memory.Word(at + layout.alpha_offset);
          std::memcpy(&alpha, &alpha_bits, sizeof(alpha));
        }
        opaque_flags[idx] = (layout.alpha_offset == UINT32_MAX || alpha > 0.9999f) ? 1u : 0u;

        if (morph_active && hash != 0u && alpha > 0.0f && written < REFII_MORPH_PARTS_MAX) {
          if (written < 64u && memory.Byte(at + layout.displaced_offset) != 0u) {
            displaced_mask |= (1ull << written);
          }
          hashes[written++] = hash;
        }
      }
      if (layout.alpha_offset != UINT32_MAX && idx != 0u) {
        refii_bridge_part_hides_set_opacities(entity, opaque_flags, idx);
      }
    } else if (morph_active) {
      const uint32_t first = memory.Word(morph + 0x28u);
      const uint32_t last = memory.Word(morph + 0x2Cu);
      if (detail::PlausibleAppearancePtr(first) && last > first && ((last - first) % 4u) == 0u &&
          (last - first) <= 0x4000u) {
        for (uint32_t at = first; at + 4u <= last && written < REFII_MORPH_PARTS_MAX; at += 4u) {
          const uint32_t hash = memory.Word(at);
          if (hash != 0u) {
            hashes[written++] = hash;
          }
        }
      }
    }
  }

  detail::AppendEyeHashes(
      memory, entity, renderable, layout,
      [&](uint32_t, uint8_t id) { return id == layout.eyes_component_id ? eyes : 0u; },
      hashes, written, REFII_MORPH_PARTS_MAX);
  refii_bridge_morph_parts_set(entity, hashes, written, morph_active ? built_count : 0u,
                               displaced_mask);
}

}  // namespace refii::hostcore
