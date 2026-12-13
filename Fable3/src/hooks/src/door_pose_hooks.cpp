// refiii -- Fable 3 CECDoor snap-to-state guard delegating to shared payload core.

#include <cstdint>

#include <rex/ppc/context.h>

#include "core/door_pose_guard.h"
#include "../../vfs/include/fable3_guest_build.h"

bool RefiiF3DoorSnapSkipPose(PPCRegister& has_graphic, PPCRegister& door) {
  const uint32_t anim_ctrl_offset = refii::guest::Pick(0x4Cu, 0x60u);
  return refii_payload_guard_door_snap_pose(has_graphic.u32, door.u32, anim_ctrl_offset, 0, "Fable3") != 0;
}
