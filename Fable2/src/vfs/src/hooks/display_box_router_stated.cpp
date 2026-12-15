// THE BOX THE ROUTER SHOWS, AS ITS QUEUES' WRITES STATE IT. The box owner `*(*(GUI+28)+0x34)` holds two
// queues, A at owner+4 and B at owner+0x20; each is {vtable, vector of counted refs at +4..+0x10, current
// box +0x14, its ref +0x18}. The router (`sub_82403350` / disc `sub_823B4590`) hands input to A's current
// box, to none while A has a box waiting (`lwz +8`, `lwz +0xC`, `srawi. 3`, TU1 0x824035B4.. / disc
// 0x823B4804..), else to B's current box.
//   owner     the GuiManager ctor stores a new owner `stw r27,0x34(r23)` TU1 0x8236D24C / disc 0x823353E8
//             (after releasing any old one) and the teardown `sub_82373458` / disc `sub_82307830` stores 0,
//             `stw r28,0x34(r30)` 0x823735B4 / 0x8230798C                 (RefiiBoxRouterOwner)
//   shown     the queue's one vtable slot, activate `sub_826B9C90` / disc `sub_8240D6F8`: stores the head
//             as current (`addi r30,r3,0x14`; `stw r28,0(r30)`) and Opens it; midasm after `lwz r3,0(r30)`
//             0x826B9CE0 / 0x8240D748, r3 the box                          (RefiiBoxShown)
//   released  the queue tick `sub_822C2480` / disc `sub_822C2478` (r30 the queue) releases current once its
//             vf+0x14 answers 0: `mr r3,r31` 0x822C24F0 / 0x822C24E8         (RefiiBoxReleased)
//   waiting   the push (`sub_826B99D8` / disc `sub_8240D440`, r30 the queue; RefiiBoxQueued in
//             display_box_hooks.cpp) adds one; the erase `sub_826B9E60` / disc `sub_8240D8C8` has two calls,
//             the tick's after an activate (r31 = queue+4, 0x822C2610 / 0x822C2608) and remove-by-name's
//             (r30 = queue+4, 0x826B9C64 / 0x8240D6CC)                     (RefiiBoxDequeued)
#include "hooks/display_box_router_stated.h"

#include <atomic>

#include <rex/ppc.h>

namespace {

constexpr uint32_t kQueueA = 4u;
constexpr uint32_t kQueueB = 0x20u;
constexpr uint32_t kCurrent = 0x14u;
constexpr uint32_t kVector = 4u;

std::atomic<uint32_t> g_owner{0u};
std::atomic<uint32_t> g_a_current{0u};
std::atomic<uint32_t> g_b_current{0u};
std::atomic<int32_t> g_a_waiting{0};

void Reset(uint32_t owner) {
    g_a_current.store(0u, std::memory_order_relaxed);
    g_b_current.store(0u, std::memory_order_relaxed);
    g_a_waiting.store(0, std::memory_order_relaxed);
    g_owner.store(owner, std::memory_order_release);
}

std::atomic<uint32_t>* CurrentOf(uint32_t queue) {
    const uint32_t owner = g_owner.load(std::memory_order_acquire);
    if (owner == 0u) return nullptr;
    if (queue == owner + kQueueA) return &g_a_current;
    if (queue == owner + kQueueB) return &g_b_current;
    return nullptr;
}

bool IsQueueA(uint32_t queue) {
    const uint32_t owner = g_owner.load(std::memory_order_acquire);
    return owner != 0u && queue == owner + kQueueA;
}

}  // namespace

namespace refii::vfs {

uint32_t StatedShowingDisplayBox() {
    if (const uint32_t a = g_a_current.load(std::memory_order_relaxed); a != 0u) return a;
    if (g_a_waiting.load(std::memory_order_relaxed) > 0) return 0u;
    return g_b_current.load(std::memory_order_relaxed);
}

void DisplayBoxQueued(uint32_t queue) {
    if (IsQueueA(queue)) g_a_waiting.fetch_add(1, std::memory_order_relaxed);
}

}  // namespace refii::vfs

void RefiiBoxRouterOwner(PPCRegister& owner) { Reset(owner.u32); }

void RefiiBoxShown(PPCRegister& r3, PPCRegister& r30) {
    if (std::atomic<uint32_t>* current = CurrentOf(r30.u32 - kCurrent)) {
        current->store(r3.u32, std::memory_order_relaxed);
    }
}

void RefiiBoxReleased(PPCRegister& r30) {
    if (std::atomic<uint32_t>* current = CurrentOf(r30.u32)) {
        current->store(0u, std::memory_order_relaxed);
    }
}

void RefiiBoxDequeued(PPCRegister& vector) {
    if (!IsQueueA(vector.u32 - kVector)) return;
    int32_t waiting = g_a_waiting.load(std::memory_order_relaxed);
    while (waiting > 0 && !g_a_waiting.compare_exchange_weak(waiting, waiting - 1, std::memory_order_relaxed)) {
    }
}
