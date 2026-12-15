// The skeleton pass's pose-force byte, answered for the GUI's preview figures (hooks/preview_pose_read.cpp).
#pragma once

#include <cstdint>

namespace refii::vfs {

/// The preview figures the skeleton pass poses, refreshed once per guest tick from the stated set.
void SetPosedPreviewFigures(const uint32_t* entities, uint32_t count);

/// Whether `entity` is one of them.
bool IsPosedPreviewFigure(uint32_t entity);

}  // namespace refii::vfs
