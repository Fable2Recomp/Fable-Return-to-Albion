// refii — host-captured press position for the timing meter (jobs and expressions), so the
// guest's 15 Hz poll judges the exact position the host displayed when the player pressed A/E.

#include <algorithm>
#include <atomic>
#include <chrono>
#include <cmath>
#include <cstdint>
#include <cstring>

#include "core/payload_bridge_fable2.h"

namespace {

constexpr int64_t kPressLatchMaxAgeMs = 300;

std::atomic<uint32_t> g_pos_bits{0u};
std::atomic<int64_t> g_stamp_ms{0};
std::atomic<bool> g_armed{false};

int64_t NowMs() {
    return std::chrono::duration_cast<std::chrono::milliseconds>(
               std::chrono::steady_clock::now().time_since_epoch())
        .count();
}

}  // namespace

extern "C" void refii_bridge_latch_expression_meter_press(float position) {
    if (!std::isfinite(position)) {
        return;
    }
    const float clamped = std::clamp(position, 0.0f, 100.0f);
    uint32_t bits = 0u;
    std::memcpy(&bits, &clamped, sizeof(bits));
    g_pos_bits.store(bits, std::memory_order_relaxed);
    g_stamp_ms.store(NowMs(), std::memory_order_relaxed);
    g_armed.store(true, std::memory_order_release);
}

extern "C" int32_t refii_bridge_peek_expression_meter_press_latch(float* out_position) {
    if (!g_armed.load(std::memory_order_acquire)) {
        return 0;
    }
    const int64_t age = NowMs() - g_stamp_ms.load(std::memory_order_relaxed);
    if (age < 0 || age > kPressLatchMaxAgeMs) {
        g_armed.store(false, std::memory_order_release);
        return 0;
    }
    if (out_position != nullptr) {
        const uint32_t bits = g_pos_bits.load(std::memory_order_relaxed);
        std::memcpy(out_position, &bits, sizeof(bits));
    }
    return 1;
}

extern "C" void refii_bridge_clear_expression_meter_press_latch(void) {
    g_armed.store(false, std::memory_order_release);
}
