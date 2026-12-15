// refii — the game loop's clock and tick, and the world frame counter, as the guest last stored them
// (Fable2/src/vfs/src/hooks/sim_clock_stated.cpp and world_frame_stated.cpp write on the guest thread at
// each store; the host bridge's RefiiHostGetSimClock and RefiiHostGetSimTick read on Godot's). The clock store runs on every loop iteration,
// spins included, so the state is lock-free.

#include <atomic>
#include <cstdint>

#include "core/payload_bridge_fable2.h"

namespace refii::vfs {
namespace {

std::atomic<bool> g_stated{false};
std::atomic<double> g_seconds{0.0};
std::atomic<uint32_t> g_tick{0u};
// `dword_83319650` (disc `dword_8331950C`) holds 1 in the image until its first store.
std::atomic<uint32_t> g_world_frame{1u};

}  // namespace

/// The newest stored clock and tick; false until the clock has been stored once.
bool StatedSimClock(double* out_seconds, uint32_t* out_tick) {
    if (!g_stated.load(std::memory_order_acquire)) {
        return false;
    }
    if (out_seconds != nullptr) {
        *out_seconds = g_seconds.load(std::memory_order_relaxed);
    }
    if (out_tick != nullptr) {
        *out_tick = g_tick.load(std::memory_order_relaxed);
    }
    return true;
}

/// The world frame counter as its writers last stored it (hooks/world_frame_stated.cpp).
uint32_t StatedWorldFrame() { return g_world_frame.load(std::memory_order_relaxed); }

}  // namespace refii::vfs

extern "C" void refii_bridge_sim_clock_stated(double seconds) {
    refii::vfs::g_seconds.store(seconds, std::memory_order_relaxed);
    refii::vfs::g_stated.store(true, std::memory_order_release);
}

extern "C" void refii_bridge_sim_tick_stated(uint32_t tick) {
    refii::vfs::g_tick.store(tick, std::memory_order_relaxed);
}

extern "C" void refii_bridge_world_frame_stated(uint32_t frame) {
    refii::vfs::g_world_frame.store(frame, std::memory_order_relaxed);
}

extern "C" uint32_t refii_bridge_world_frame(void) { return refii::vfs::StatedWorldFrame(); }
