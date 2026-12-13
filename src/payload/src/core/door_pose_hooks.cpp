// refii -- shared payload core implementation preventing CECDoor snap-to-state null dereferences
// during save/level load when a door lacks an animation control (Fable 2 Disc/TU1, Fable 3 Disc/TU3).

#include <atomic>
#include <cstdint>

#include <rex/logging.h>

#include "core/door_pose_guard.h"
#include "core/rex_payload_bridge.h"

namespace {

std::atomic<bool> g_logged_skip{false};

}  // namespace

extern "C" int refii_payload_guard_door_snap_pose(uint32_t has_graphic, uint32_t door,
                                                  uint32_t anim_ctrl_offset,
                                                  int validate_f2_anim_handle,
                                                  const char* title_tag) {
  const uint8_t* base = refii_bridge_rex_virtual_membase();
  if (!refii::door_guard::ShouldSkipDoorPoseSample(base, has_graphic, door, anim_ctrl_offset,
                                                   validate_f2_anim_handle != 0)) {
    return 0;
  }
  if (!g_logged_skip.exchange(true, std::memory_order_relaxed)) {
    REXLOG_WARN(
        "{}: CECDoor snap-to-state skipped pose sample for null/invalid animation control "
        "(door=0x{:08X}); collision update preserved",
        title_tag != nullptr ? title_tag : "Refii", door);
  }
  return 1;
}
