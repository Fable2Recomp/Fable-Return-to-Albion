// THE GAMEFLOW COMMAND STACK, AS ITS WRITES STATE IT. A flow is a std::list of commands (`flow+4` the
// sentinel, `flow+8` the count, node+8 the command); its top is the last node. Every link and unlink
// of a flow's nodes is one of five calls of the shared list helpers, insert `sub_8261DAE8` / disc
// `sub_82858B28` (returns the new node in r3) and erase `sub_82848008` / disc `sub_828580F8`:
//   push      GameFlow_QueueCommand (r31 flow, r30 command), the insert before the sentinel,
//             midasm after it: TU1 0x823187CC / disc 0x8233A24C                      (RefiiGameFlowPushed)
//   pop top   sub_82318800 / disc sub_8233A280 (r30 flow), the erase of the last node `ld r5`,
//             midasm on the `bl`: 0x823188C8 / 0x8233A348                            (RefiiGameFlowErased)
//   pop below the same function's erase of the node r31 whose id matched, 0x82318990 / 0x8233A410
//                                                                                    (RefiiGameFlowErased)
//   park      sub_823189A0 / disc sub_8233A420 (r31 flow) empties the flow top-down into a local
//             list: erase of the last node, 0x82318ABC / 0x8233A53C                  (RefiiGameFlowParked)
//   restore   the same function puts each parked command back, bottom-up, with a new node:
//             midasm after the insert, 0x82318B64 / 0x8233A5E4                       (RefiiGameFlowRestored)
// The holder (`game+0x80`) publishes its flow at its ctor `sub_82318BC0` / disc `sub_8233A640`
// (`stw r30,4(r29)` 0x82318C64 / 0x82318C80, disc 0x8233A6E4 / 0x8233A700; `stw r11(=0),4(r29)`
// 0x82318C98 / 0x8233A718) and its dtor `sub_82318CF8` / disc `sub_8233A778` frees the list with no
// pop, midasm after the top's exit (r31 flow) 0x82318D54 / 0x8233A7D4 (RefiiGameFlowTornDown).
// Game_InitDatabases builds a new holder before deleting the old, so two flows can live at once: the
// stacks are kept per flow.
#include "hooks/game_flow_stated.h"

#include <atomic>
#include <mutex>
#include <unordered_map>
#include <vector>

#include <rex/ppc.h>

namespace {

struct Entry {
    uint32_t node = 0u;
    uint32_t command = 0u;
};

std::mutex g_lock;
std::unordered_map<uint32_t, std::vector<Entry>> g_stacks;
std::vector<Entry> g_parked;
std::atomic<uint32_t> g_published{0u};

void Erase(uint32_t flow, uint32_t node, bool park) {
    std::lock_guard lock(g_lock);
    auto found = g_stacks.find(flow);
    if (found == g_stacks.end()) {
        return;
    }
    std::vector<Entry>& stack = found->second;
    for (auto it = stack.rbegin(); it != stack.rend(); ++it) {
        if (it->node == node) {
            if (park) {
                g_parked.push_back(*it);
            }
            stack.erase(std::next(it).base());
            return;
        }
    }
}

}  // namespace

namespace refii::vfs {

uint32_t StatedGameFlow() { return g_published.load(std::memory_order_acquire); }

uint32_t StatedGameFlowTop(uint32_t flow) {
    std::lock_guard lock(g_lock);
    const auto found = g_stacks.find(flow);
    return found == g_stacks.end() || found->second.empty() ? 0u : found->second.back().command;
}

uint32_t StatedGameFlowCommands(uint32_t flow, uint32_t* out, uint32_t capacity) {
    std::lock_guard lock(g_lock);
    const auto found = g_stacks.find(flow);
    if (found == g_stacks.end()) {
        return 0u;
    }
    const std::vector<Entry>& stack = found->second;
    uint32_t written = 0u;
    for (auto it = stack.rbegin(); it != stack.rend() && written < capacity; ++it) {
        out[written++] = it->command;
    }
    return static_cast<uint32_t>(stack.size());
}

}  // namespace refii::vfs

void RefiiGameFlowPushed(PPCRegister& r31, PPCRegister& r30, PPCRegister& r3) {
    std::lock_guard lock(g_lock);
    g_stacks[r31.u32].push_back({r3.u32, r30.u32});
}

void RefiiGameFlowErased(PPCRegister& r30, PPCRegister& node) { Erase(r30.u32, node.u32, false); }

void RefiiGameFlowParked(PPCRegister& r31, PPCRegister& r5) { Erase(r31.u32, r5.u32, true); }

void RefiiGameFlowRestored(PPCRegister& r31, PPCRegister& r3) {
    std::lock_guard lock(g_lock);
    if (g_parked.empty()) {
        return;
    }
    const Entry parked = g_parked.back();
    g_parked.pop_back();
    g_stacks[r31.u32].push_back({r3.u32, parked.command});
}

void RefiiGameFlowPublished(PPCRegister& flow) { g_published.store(flow.u32, std::memory_order_release); }

void RefiiGameFlowTornDown(PPCRegister& r31) {
    {
        std::lock_guard lock(g_lock);
        g_stacks.erase(r31.u32);
    }
    uint32_t expected = r31.u32;
    g_published.compare_exchange_strong(expected, 0u, std::memory_order_acq_rel);
}
