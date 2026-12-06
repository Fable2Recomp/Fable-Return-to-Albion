// refii — renderer mode (Modern vs Classic) as SHARED WRITE-ONCE STATE in refii_runtime.
//
// Godot latches this flag once per game session via RefiiHostSetRendererMode before guest boot,
// and guest payload hooks read it via payload_bridge.h so Classic-only work (drawn-light culling,
// classic particle vertex stream copies) is skipped completely in Modern mode without risk of
// mid-session cross-pipeline switching.

#include <atomic>
#include <cstdint>

#include "core/payload_bridge.h"

namespace {
// 0 = Modern (default), 1 = Classic.
std::atomic<int32_t> g_classic_renderer{0};
std::atomic<bool> g_classic_renderer_latched{false};
}  // namespace

extern "C" {
int32_t refii_bridge_is_classic_renderer(void) {
    return g_classic_renderer.load(std::memory_order_acquire);
}

void refii_bridge_set_classic_renderer(int32_t classic) {
    const int32_t normalized = classic != 0 ? 1 : 0;
    if (!g_classic_renderer_latched.exchange(true, std::memory_order_acq_rel)) {
        g_classic_renderer.store(normalized, std::memory_order_release);
    }
}

int32_t refii_bridge_is_renderer_mode_latched(void) {
    return g_classic_renderer_latched.load(std::memory_order_acquire) ? 1 : 0;
}

void refii_bridge_reset_classic_renderer_for_test(void) {
    g_classic_renderer.store(0, std::memory_order_release);
    g_classic_renderer_latched.store(false, std::memory_order_release);
}
}  // extern "C"
