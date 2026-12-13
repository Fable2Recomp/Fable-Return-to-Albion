#pragma once

// refii -- header-only guard for CECDoor snap-to-state pose sampling across Fable 2 and Fable 3.

#include <cstdint>

#include "core/guest_memory.h"

namespace refii::door_guard {

/// Returns true when Block 2 of CECDoor's snap-to-state helper must be skipped because
/// the entity has graphic appearance (`has_graphic & 0xFF != 0`) yet the door lacks a usable
/// animation control / animation handle, while preserving Block 3's collision/physics update.
inline bool ShouldSkipDoorPoseSample(const uint8_t* base, uint32_t has_graphic, uint32_t door,
                                     uint32_t anim_ctrl_offset, bool validate_f2_anim_handle) {
  if ((has_graphic & 0xFFu) == 0u) {
    return false;
  }
  if (base == nullptr || !refii::guestmem::PlausibleGuest(door)) {
    return false;
  }

  const uint32_t anim_ctrl = refii::guestmem::LoadGuestU32(base, door + anim_ctrl_offset);
  if (!refii::guestmem::PlausibleGuest(anim_ctrl)) {
    return true;
  }

  if (validate_f2_anim_handle) {
    const int32_t anim_index = static_cast<int32_t>(refii::guestmem::LoadGuestU32(base, anim_ctrl + 0x04u));
    if (anim_index < 0) {
      return true;
    }
    const uint32_t ref_block = refii::guestmem::LoadGuestU32(base, anim_ctrl + 0x0Cu);
    if (!refii::guestmem::PlausibleGuest(ref_block) || refii::guestmem::LoadGuestU32(base, ref_block) == 0u) {
      return true;
    }
  }

  return false;
}

}  // namespace refii::door_guard

extern "C" int refii_payload_guard_door_snap_pose(uint32_t has_graphic, uint32_t door,
                                                  uint32_t anim_ctrl_offset,
                                                  int validate_f2_anim_handle,
                                                  const char* title_tag);
