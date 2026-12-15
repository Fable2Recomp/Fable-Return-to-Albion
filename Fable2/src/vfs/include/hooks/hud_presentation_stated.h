// The HUD's presentation as the HUD's own load and destructor state it (hooks/hud_presentation_stated.cpp).
#pragma once

#include <cstdint>

namespace refii::vfs {

/// The HUD presentation loaded since the last take, then 0 until the next load; 0 when the HUD that
/// loaded it was destroyed before it was taken.
uint32_t TakeLoadedHudPresentation();

}  // namespace refii::vfs
