// refii — the bones the guest's pose publisher put into each entity's newest block
// (core/stated_pose_bridge.h).

#include <algorithm>
#include <cstdint>
#include <cstring>
#include <mutex>
#include <unordered_map>
#include <vector>

#include "core/stated_pose_bridge.h"

namespace {

constexpr uint32_t kBoneBytes = 48u;
constexpr uint32_t kMaxBones = 256u;

struct PublishedPose {
  uint32_t block = 0u;
  uint32_t skeleton_tag = 0u;
  uint32_t bone_count = 0u;
  std::vector<uint8_t> bones;
};

std::mutex g_publish_lock;
std::unordered_map<uint32_t, PublishedPose> g_published;

}  // namespace

extern "C" {

void refii_bridge_pose_published(uint32_t entity, uint32_t block, uint32_t skeleton_tag,
                                 const void* bones_be, uint32_t bone_count) {
  if (entity == 0u || block == 0u || bones_be == nullptr || bone_count == 0u) {
    return;
  }
  const uint32_t count = std::min(bone_count, kMaxBones);
  std::lock_guard<std::mutex> guard(g_publish_lock);
  PublishedPose& slot = g_published[entity];
  slot.block = block;
  slot.skeleton_tag = skeleton_tag;
  slot.bone_count = count;
  slot.bones.resize(static_cast<size_t>(count) * kBoneBytes);
  std::memcpy(slot.bones.data(), bones_be, slot.bones.size());
}

uint32_t refii_bridge_pose_published_bones(uint32_t entity, uint32_t block, uint32_t skeleton_tag,
                                           void* out_bones_be, uint32_t max_bones) {
  if (out_bones_be == nullptr || max_bones == 0u) {
    return 0u;
  }
  std::lock_guard<std::mutex> guard(g_publish_lock);
  const auto it = g_published.find(entity);
  if (it == g_published.end() || it->second.block != block ||
      it->second.skeleton_tag != skeleton_tag) {
    return 0u;
  }
  const uint32_t count = std::min(it->second.bone_count, max_bones);
  std::memcpy(out_bones_be, it->second.bones.data(), static_cast<size_t>(count) * kBoneBytes);
  return count;
}

void refii_bridge_pose_published_clear(void) {
  std::lock_guard<std::mutex> guard(g_publish_lock);
  g_published.clear();
}

}  // extern "C"
