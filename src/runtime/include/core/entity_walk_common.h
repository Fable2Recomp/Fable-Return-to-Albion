#pragma once

// refii — shared entity, placement, layer, dead-entity, and partition helpers shared by
// Fable 2 (fable2_entity_walk.h) and Fable 3 (fable3_entity_walk.h). Header-only with zero
// host-library linkage so standalone entity_walk_test executables link cleanly.

#include <cmath>
#include <cstdint>
#include <cstring>
#include <mutex>
#include <unordered_map>
#include <unordered_set>
#include <vector>

#include "core/guest_span.h"
#include "core/payload_bridge.h"
#include "core/stated_static_world.h"

namespace refii::walk {

constexpr uint32_t kCommonOne = 0x3F800000u;
constexpr uint32_t kCommonIdentity[4] = {0u, 0u, 0u, kCommonOne};

inline bool PlausibleAddress(uint32_t address) {
  // Reject NULL/low guard pages and the unmapped Xbox 360 address gap (0x84000000..0x9FFFFFFF).
  return (address >= 0x10000u && address < 0x84000000u) ||
         (address >= 0xA0000000u && address < 0xC0000000u);
}

inline bool PlausibleAlignedPointer(uint32_t address) {
  return (address & 3u) == 0u && PlausibleAddress(address);
}

inline float FloatFromBits(uint32_t bits) {
  float value = 0.0f;
  std::memcpy(&value, &bits, sizeof(value));
  return value;
}

template <typename Memory>
inline uint32_t SafeWordAt(const Memory& memory, uint32_t address) {
  return PlausibleAddress(address) ? memory.Word(address) : 0u;
}

inline void SwapRemoveUint32(std::vector<uint32_t>& vec, uint32_t value) {
  for (size_t i = 0; i < vec.size();) {
    if (vec[i] == value) {
      vec[i] = vec.back();
      vec.pop_back();
    } else {
      ++i;
    }
  }
}

template <typename Memory>
inline bool UnitQuaternionAt(const Memory& memory, uint32_t at, uint32_t* out) {
  uint32_t bits[4];
  refii::hostcore::ReadGuestWords(memory, at, bits, 4u);
  float length = 0.0f;
  for (int i = 0; i < 4; ++i) {
    const float q = FloatFromBits(bits[i]);
    if (!std::isfinite(q)) {
      return false;
    }
    length += q * q;
  }
  if (!(length > 0.98f && length < 1.02f)) {
    return false;
  }
  std::memcpy(out, bits, sizeof(bits));
  return true;
}

template <typename Memory>
inline bool ReadGuestRepString(const Memory& memory, uint32_t field, char* out, uint32_t capacity,
                               bool whole) {
  std::memset(out, 0, capacity);
  const uint32_t rep = SafeWordAt(memory, field);
  uint32_t head[2] = {0u, 0u};
  if (PlausibleAddress(rep)) {
    refii::hostcore::ReadGuestWords(memory, rep, head, 2u);
  }
  const uint32_t chars = head[0];
  const uint32_t length = head[1];
  if (!PlausibleAddress(chars) || length == 0u || length > 1024u || (whole && length >= capacity)) {
    return false;
  }
  const uint32_t copied = length < capacity ? length : capacity - 1u;
  memory.Copy(chars, out, copied);
  for (uint32_t i = 0; i < copied; ++i) {
    const uint8_t c = static_cast<uint8_t>(out[i]);
    if (c < 0x20u || c > 0x7Eu) {
      std::memset(out, 0, capacity);
      return false;
    }
  }
  return true;
}

template <typename Memory>
inline uint32_t ReadDeactivatedLayersAt(const Memory& memory, uint32_t wm, uint32_t head_offset,
                                        uint32_t size_offset, uint32_t* out, uint32_t capacity) {
  if (!PlausibleAddress(wm)) {
    return 0u;
  }
  const uint32_t head = SafeWordAt(memory, wm + head_offset);
  const uint32_t size = memory.Word(wm + size_offset);
  if (!PlausibleAddress(head) || size > 4096u) {
    return 0u;
  }
  uint32_t written = 0u;
  uint32_t node = memory.Word(head);
  for (uint32_t guard = 0u; guard <= size + 8u && node != head && PlausibleAddress(node);
       ++guard) {
    if (out != nullptr && written < capacity) {
      out[written] = memory.Word(node + 8u);
    }
    ++written;
    node = memory.Word(node);
  }
  return written;
}

template <typename Memory>
inline uint32_t ReadDeadEntityUidsAt(const Memory& memory, uint32_t em, uint32_t head_offset,
                                     uint32_t count_offset, uint64_t* out_uids, uint32_t max_uids) {
  if (!PlausibleAddress(em) || out_uids == nullptr || max_uids == 0u) {
    return 0u;
  }
  const uint32_t head = SafeWordAt(memory, em + head_offset);
  if (!PlausibleAddress(head)) {
    return 0u;
  }
  constexpr uint32_t kMaxNodes = 8192u;
  const uint32_t stated = memory.Word(em + count_offset);
  uint32_t budget = stated < kMaxNodes ? stated + 1u : kMaxNodes;
  uint32_t stack[64];
  uint32_t depth = 0u;
  uint32_t written = 0u;
  const uint32_t root = SafeWordAt(memory, head + 4u);
  if (PlausibleAddress(root) && root != head) {
    stack[depth++] = root;
  }
  while (depth != 0u && written < max_uids && budget-- != 0u) {
    const uint32_t node = stack[--depth];
    if (!PlausibleAddress(node) || node == head) {
      continue;
    }
    if (memory.Byte(node + 25u) == 0u) {
      const uint64_t hi = memory.Word(node + 12u);
      const uint64_t lo = memory.Word(node + 16u);
      out_uids[written++] = (hi << 32) | lo;
    }
    const uint32_t left = memory.Word(node);
    const uint32_t right = memory.Word(node + 8u);
    if (depth + 2u <= 64u) {
      if (PlausibleAddress(left) && left != head) stack[depth++] = left;
      if (PlausibleAddress(right) && right != head) stack[depth++] = right;
    }
  }
  return written;
}

struct StaticWorldStepGuard {
  StaticWorldStepGuard() { refii_bridge_static_world_begin_step(); }
  ~StaticWorldStepGuard() { refii_bridge_static_world_end_step(); }
  StaticWorldStepGuard(const StaticWorldStepGuard&) = delete;
  StaticWorldStepGuard& operator=(const StaticWorldStepGuard&) = delete;
};

struct EntityStaticMeta {
  uint32_t model_hash = 0u;
  bool is_mm = false;
  bool has_interior = false;
};

struct PartitionState {
  std::mutex pending_mutex;
  std::vector<uint32_t> pending_adds;
  std::vector<uint32_t> pending_destroys;
  std::unordered_set<uint32_t> pending_dirty;
  bool pending_full_reconcile = true;

  uint32_t last_em = 0u;
  bool last_armed = false;
  uint32_t last_owned_gen = 0u;
  std::vector<uint32_t> dynamic_entities;
  std::vector<uint32_t> static_entities;
  std::unordered_set<uint32_t> dynamic_set;
  std::unordered_set<uint32_t> static_set;
  std::unordered_set<uint32_t> appearance_captured;
  std::unordered_map<uint32_t, EntityStaticMeta> static_meta;
  std::unordered_set<uint32_t> seen_scratch;
  uint32_t net_added_since_sync = 0u;
  uint32_t last_counted = 0u;

  void ClearPartition() {
    dynamic_entities.clear();
    static_entities.clear();
    dynamic_set.clear();
    static_set.clear();
    appearance_captured.clear();
    static_meta.clear();
    pending_full_reconcile = false;
  }

  void NotifyAdd(uint32_t entity) {
    if (!PlausibleAddress(entity)) return;
    std::lock_guard<std::mutex> lock(pending_mutex);
    pending_adds.push_back(entity);
  }

  void NotifyDestroy(uint32_t entity) {
    if (!PlausibleAddress(entity)) return;
    std::lock_guard<std::mutex> lock(pending_mutex);
    pending_destroys.push_back(entity);
  }

  void MarkDirty(uint32_t entity) {
    if (!PlausibleAddress(entity)) return;
    std::lock_guard<std::mutex> lock(pending_mutex);
    pending_dirty.insert(entity);
  }

  void Invalidate() {
    std::lock_guard<std::mutex> lock(pending_mutex);
    pending_full_reconcile = true;
  }
};

}  // namespace refii::walk
