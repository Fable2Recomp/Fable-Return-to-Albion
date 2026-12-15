// THE EXPRESSION WHEEL'S OPEN BYTE, STATED. The GUI owner's `+0x23` (disc `+0x22`) has exactly three writers per
// build (every byte store at that offset in the GuiManager's code range):
//   ctor   `sub_8236D078` / disc `sub_82335218`: `stb r31,0x23(r23)` 0x8236D0A8 / `stb r30,0x22(r23)` 0x82335248
//   open   lhGuiManager_OpenExpressionWheel (r28 the owner, `li r29,1`): `stb r29,0x23(r28)` 0x8236F31C /
//          disc `stb r29,0x22(r28)` 0x8233751C
//   close  lhGuiManager_CloseExpressionWheel (r31 the owner, `li r9,0`): `stb r9,0x23(r31)` 0x8236F374 /
//          disc `stb r9,0x22(r31)` 0x82337574
// RefiiWheelOpenCleared sits on the ctor's store (its byte is 0 on both builds, in a different register per build);
// RefiiWheelOpenStore on open and close, with the owner and the byte it writes.
#include "hooks/wheel_open_stated.h"

#include <atomic>

#include <rex/ppc.h>

namespace {

/// The owner (high word) and its byte (low word).
std::atomic<uint64_t> g_wheel{0u};

}  // namespace

namespace refii::vfs {

bool StatedWheelOpen(uint32_t quick) {
    const uint64_t wheel = g_wheel.load(std::memory_order_acquire);
    return quick != 0u && static_cast<uint32_t>(wheel >> 32) == quick && (wheel & 0xFFu) != 0u;
}

}  // namespace refii::vfs

void RefiiWheelOpenStore(PPCRegister& owner, PPCRegister& value) {
    g_wheel.store((static_cast<uint64_t>(owner.u32) << 32) | (value.u32 & 0xFFu), std::memory_order_release);
}

void RefiiWheelOpenCleared(PPCRegister& owner) {
    g_wheel.store(static_cast<uint64_t>(owner.u32) << 32, std::memory_order_release);
}
