#pragma once

#include <cstdint>

namespace refii::hooks {

/// Repairs Fable 2 experience orbs that drop below valid terrain sectors (e.g. Z = -999.47) or
/// stall against cemetery/dungeon obstacles and the hero's capsule while RT sucking is active.
/// `hero_position` is the guest address of the target hero's position as the orb's update itself
/// read it (its physics getter's out vector, x/y/z floats); `orb` the orb component.
void FixupExperienceOrb(uint8_t* base, uint32_t hero_position, uint32_t orb);

}  // namespace refii::hooks
