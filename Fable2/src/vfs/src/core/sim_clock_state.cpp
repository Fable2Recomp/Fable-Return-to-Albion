// refii — the game loop's clock and tick as each lhGameLoop_Tick left them
// (Fable2/src/vfs/src/hooks/sim_clock_stated.cpp writes on the guest thread; the host bridge's
// RefiiHostGetSimClock reads on Godot's).

#include <cstdint>
#include <mutex>

#include "core/payload_bridge_fable2.h"

namespace refii::vfs {
namespace {

std::mutex g_lock;
bool g_stated = false;
double g_seconds = 0.0;
uint32_t g_tick = 0u;

}  // namespace

/// The clock and tick of the newest finished Tick; false until one has run.
bool StatedSimClock(double* out_seconds, uint32_t* out_tick) {
    std::lock_guard<std::mutex> guard(g_lock);
    if (!g_stated) {
        return false;
    }
    if (out_seconds != nullptr) {
        *out_seconds = g_seconds;
    }
    if (out_tick != nullptr) {
        *out_tick = g_tick;
    }
    return true;
}

}  // namespace refii::vfs

extern "C" void refii_bridge_sim_clock_stated(double seconds, uint32_t tick) {
    std::lock_guard<std::mutex> guard(refii::vfs::g_lock);
    refii::vfs::g_stated = true;
    refii::vfs::g_seconds = seconds;
    refii::vfs::g_tick = tick;
}
