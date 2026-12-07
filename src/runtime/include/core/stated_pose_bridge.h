#pragma once

// What a title's per-frame rig loop states per entity, between its hooks and its host bridge.
// stated_pose_gate.cpp: the answer of the rig loop's view gate. stated_pose_publish.cpp: the
// bones the guest's pose publisher copied into a fresh block.

#include <cstdint>

extern "C" {

// The rig loop's view gate answered `posed` (0 or 1) for `entity`.
void refii_bridge_pose_gate_stated(uint32_t entity, uint32_t posed);
// The last answer for `entity`: 0 or 1, 2 when the gate has not answered for it.
uint32_t refii_bridge_pose_gate_answer(uint32_t entity);
void refii_bridge_pose_gate_clear(void);

// The publisher put `bone_count` 48-byte big-endian bones into `block` for `entity`;
// `skeleton_tag` is block+8.
void refii_bridge_pose_published(uint32_t entity, uint32_t block, uint32_t skeleton_tag,
                                 const void* bones_be, uint32_t bone_count);
// Copies the bones published in `block` for `entity`, when `block` is the last one published
// for it and its tag is `skeleton_tag`. Returns the bones copied (at most `max_bones`), 0 otherwise.
uint32_t refii_bridge_pose_published_bones(uint32_t entity, uint32_t block, uint32_t skeleton_tag,
                                           void* out_bones_be, uint32_t max_bones);
void refii_bridge_pose_published_clear(void);

}  // extern "C"
