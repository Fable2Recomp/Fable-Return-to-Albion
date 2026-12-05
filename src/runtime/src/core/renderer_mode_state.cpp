// refii — renderer mode (Modern vs Classic) as SHARED STATE in refii_runtime.
//
// Godot sets this flag via RefiiHostSetRendererMode when booting or switching lighting_model,
// and guest payload hooks read it via payload_bridge.h so Classic-only work (drawn-light culling,
// classic particle vertex stream copies) is skipped completely in Modern mode.

#include <atomic>
#include <cstdint>

#include "core/payload_bridge.h"

namespace {
// 0 = Modern (default), 1 = Classic.
std::atomic<int32_t> g_classic_renderer{0};
}  // namespace

extern "C" {
int32_t refii_bridge_is_classic_renderer(void) {
    return g_classic_renderer.load(std::memory_order_relaxed);
}

void refii_bridge_set_classic_renderer(int32_t classic) {
    g_classic_renderer.store(classic != 0 ? 1 : 0, std::memory_order_relaxed);
}
}  // extern "C"
