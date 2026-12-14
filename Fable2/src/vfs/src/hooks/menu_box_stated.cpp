// THE MENU BOX, AS ITS POPULATE AND CLOSE STATE IT. Every opener goes through MenuBox_Open
// (`sub_823DC100`, disc `sub_8240C330`), whose populate `sub_823DC400` (disc `sub_8240C630`) is called
// with the controller in r3 (`mr r3,r31` / `bl` 0x823DC1EC..F4, disc 0x8240C41C..24) and returns 1 when
// the box is up; its other callers are the row-enable repopulate `sub_823DBBD0` (0x823DBC54, the same
// box) and `sub_826C7E90` (0x826C80BC, disc `sub_825A3DC0` 0x825A3FEC). The close `lhMenuBox_Close`
// (TU1 0x823DC2B0 / disc 0x8240C4E0, called from `sub_823DBC70` and lhMenuBox_Accept) takes the box in r3.
// The hooks are display_box_hooks.cpp's (populate) and mod_events.cpp's (close, through
// StateMenuBoxClose).
#include "hooks/menu_box_stated.h"

#include <atomic>

namespace refii::vfs {
namespace {

std::atomic<uint32_t> g_menu_box{0u};

}  // namespace

void MenuBoxOpened(uint32_t box) { g_menu_box.store(box, std::memory_order_relaxed); }

void MenuBoxClosing(uint32_t box) {
    uint32_t expected = box;
    g_menu_box.compare_exchange_strong(expected, 0u, std::memory_order_relaxed);
}

uint32_t StatedMenuBox() { return g_menu_box.load(std::memory_order_relaxed); }

}  // namespace refii::vfs
