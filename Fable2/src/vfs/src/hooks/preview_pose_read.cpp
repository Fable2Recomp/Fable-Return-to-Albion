// THE POSE FORCE, AT ITS ONE READER. comp3 (CECGraphicAppearance) `+0x84` is read only by the skeleton pass
// `sub_8220D1B8` / disc `sub_8220D2F0`: `lbz r23,0x84(r26)` TU1 0x8220D4CC / disc 0x8220D604 (r26 comp3, r27 the
// entity). Set, it poses the entity past the visibility and distance gates, sets `comp3+0x90 |= 4` and clears
// the byte (0x8220DC38 / 0x8220DD70). Its other writers are the ctor (0) and an inline set inside the
// chest-snap animation `sub_82594278` 0x82594720 / disc 0x8253DC70.
// The midasm on the next instruction (`beq cr6` on an earlier compare, TU1 0x8220D4D0 / disc 0x8220D608)
// answers 1 for a preview figure the GUI's scene has filed (preview_figures_stated.cpp): the guest poses
// figures only from the Gameface render path, which the headless host never runs.
#include "hooks/preview_pose_read.h"

#include <array>
#include <atomic>

#include <rex/ppc.h>

namespace {

constexpr uint32_t kCapacity = 8u;

std::array<std::atomic<uint32_t>, kCapacity> g_figures{};

}  // namespace

namespace refii::vfs {

void SetPosedPreviewFigures(const uint32_t* entities, uint32_t count) {
    for (uint32_t i = 0u; i < kCapacity; ++i) {
        g_figures[i].store(i < count ? entities[i] : 0u, std::memory_order_relaxed);
    }
}

bool IsPosedPreviewFigure(uint32_t entity) {
    if (entity == 0u) return false;
    for (const std::atomic<uint32_t>& figure : g_figures) {
        if (figure.load(std::memory_order_relaxed) == entity) return true;
    }
    return false;
}

}  // namespace refii::vfs

void RefiiPreviewPoseForceRead(PPCRegister& r23, PPCRegister& r27) {
    if (r23.u32 == 0u && refii::vfs::IsPosedPreviewFigure(r27.u32)) {
        r23.u64 = 1u;
    }
}
