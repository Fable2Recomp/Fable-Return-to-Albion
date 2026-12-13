// refii -- Fable 2 CECDoor snap-to-state guard delegating to shared payload core.

#include <rex/ppc/context.h>

#include "core/door_pose_guard.h"

bool RefiiF2DoorSnapSkipPose(PPCRegister& has_graphic, PPCRegister& door) {
  return refii_payload_guard_door_snap_pose(has_graphic.u32, door.u32, 0x40u, 1, "Fable2") != 0;
}
