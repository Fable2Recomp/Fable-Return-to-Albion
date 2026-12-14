// refii — PLAYER TWO'S SPLIT-SCREEN HUD: their targeted readout and d-pad icons, as the pump states
// them from the guest's own builders and driver called for hero two (hooks/guest_tick_pump.cpp,
// SamplePlayerTwoHud; hooks/p2_targeted_stated.cpp), read by the host bridge. Here, in refii_vfs,
// because both link it.

#include <cstdint>
#include <cstdio>
#include <mutex>
#include <string>

#include "core/payload_bridge_fable2.h"

namespace {

struct State {
  std::mutex mutex;
  bool known = false;
  std::string icons[4];
  bool readout_known = false;
  uint32_t words[12] = {};
  std::string title;
};

State& Hud() {
  static State state;
  return state;
}

}  // namespace

extern "C" void refii_bridge_player_two_hud_state(int32_t known, const char* const* icons) {
  State& s = Hud();
  std::lock_guard lock(s.mutex);
  s.known = known != 0;
  if (!s.known) {
    return;
  }
  for (uint32_t i = 0; i < 4u; ++i) {
    s.icons[i] = icons != nullptr && icons[i] != nullptr ? icons[i] : "";
  }
}

extern "C" void refii_bridge_player_two_targeted_state(int32_t known, const uint32_t* words, const char* title) {
  State& s = Hud();
  std::lock_guard lock(s.mutex);
  s.readout_known = known != 0;
  for (uint32_t i = 0; i < 12u; ++i) {
    s.words[i] = s.readout_known && words != nullptr ? words[i] : 0u;
  }
  s.title = s.readout_known && title != nullptr ? title : "";
}

extern "C" uint32_t refii_bridge_player_two_hud(uint32_t* target, char* out, uint32_t capacity) {
  State& s = Hud();
  std::lock_guard lock(s.mutex);
  if (!s.known || out == nullptr || capacity == 0u) {
    return 0u;
  }
  if (target != nullptr) {
    *target = s.readout_known && !s.title.empty() ? s.words[1] : 0u;
  }
  std::string text = s.readout_known ? s.title : std::string();
  for (const std::string& icon : s.icons) {
    text += '\n';
    text += icon;
  }
  std::snprintf(out, capacity, "%s", text.c_str());
  return 1u;
}

extern "C" uint32_t refii_bridge_player_two_targeted(uint32_t* words, uint32_t capacity) {
  State& s = Hud();
  std::lock_guard lock(s.mutex);
  if (!s.readout_known || words == nullptr || capacity < 12u) {
    return 0u;
  }
  for (uint32_t i = 0; i < 12u; ++i) {
    words[i] = s.words[i];
  }
  return 12u;
}
