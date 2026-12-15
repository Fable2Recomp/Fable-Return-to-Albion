// refii — EACH STATS COMPONENT'S TITLE RECORD, AS ITS SETTER STORED IT.
//
// THIS FILE MUST BE IN librefii_vfs, NOT IN THE PPC HOOK SET (the rule of target_highlight_state.cpp beside
// it): the hooks in hooks/mod_events.cpp write and the pump's SampleHeroDerived (hooks/guest_tick_pump.cpp)
// reads, both on the guest's thread; the host takes it from the HeroDerived words.
//
// Keyed by the stats component (hero component 57). The value is the record hash the guest stored at
// c57+0x5C, stated by each of its writers: the setter `Lua_Stats_SetTitleRecord` (only a title the hero has
// unlocked), the stats' own load CECStats_vf9 (the saved "TitleRecordID") and the stats constructor (0).

#include <cstdint>
#include <mutex>
#include <unordered_map>

#include "core/payload_bridge_fable2.h"

namespace {

std::mutex g_title_mutex;
std::unordered_map<uint32_t, uint32_t> g_title_records;

}  // namespace

extern "C" void refii_bridge_state_title_record(uint32_t stats, uint32_t record) {
  if (stats == 0u) {
    return;
  }
  std::lock_guard<std::mutex> lock(g_title_mutex);
  g_title_records[stats] = record;
}

extern "C" uint32_t refii_bridge_title_record(uint32_t stats) {
  std::lock_guard<std::mutex> lock(g_title_mutex);
  const auto found = g_title_records.find(stats);
  return found == g_title_records.end() ? 0u : found->second;
}
