// refii - Fable 2 host bridge shared internal helpers and guest declarations.
#pragma once

#include <algorithm>
#include "core/guest_build.h"
#include "core/stated_static_world.h"
#include <atomic>
#include <cctype>
#include <chrono>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <csignal>
#ifndef _WIN32
#include <dlfcn.h>
#include <execinfo.h>
#include <fcntl.h>
#include <sys/syscall.h>
#include <sys/resource.h>
#include <setjmp.h>
#ifdef __APPLE__
#include <sys/ucontext.h>  // Darwin's <ucontext.h> demands _XOPEN_SOURCE; the types are all we use.
#else
#include <ucontext.h>
#endif
#include <unistd.h>
#include <ctime>
#endif
#include <cstring>
#include <span>
#include <exception>
#include <filesystem>
#include <fstream>
#include <set>
#include <memory>
#include <mutex>
#include <sstream>
#include <string>
#include <string_view>
#include <thread>
#include <unordered_map>
#include <vector>

#if defined(__SSE__) || (defined(_MSC_VER) && (defined(_M_X64) || defined(_M_IX86)))
#include <xmmintrin.h>
#endif

#include <rex/chrono/clock.h>
#include <rex/cvar.h>
#include <rex/logging.h>

#include <rex/system/kernel_state.h>

#include "anim_batch_cache.h"
#include "appearance_sublist.h"
#include "core/host_asset_reader.h"
#include "core/precise_sleep.h"
#include "core/payload_bridge_fable2.h"
#include "core/property_condition.h"
#include "core/rex_payload_bridge.h"
#include <rex/memory/utils.h>
#include <rex/system/mmio_handler.h>
#include <rex/system/xmemory.h>
#include <rex/rex_app.h>
#include <rex/ui/windowed_app.h>

#include <rex/runtime.h>
#include <rex/system/xthread.h>

#include <array>
#include <utility>

#include "core/guest_memory.h"
#include "guest_span.h"
#include "host_abi.h"
#include "host_core.h"
#include "core/traced_mutex.h"

#include "core/hero_derived.h"

namespace refii::vfs {
uint64_t NewGameTransitionResult(uint32_t* generation);
uint32_t GuestTickPumpHeroStateApplied(uint32_t player);
int32_t GuestSavedGameCount();
void RefreshGuestSavedGameCount();
void FinishStuckInGameLoadingScreenFromHost(uint8_t* base);
int32_t FrontEndSubtitles();
int32_t CoopSplitInEffect();

/// Which pause tabs the guest's own predicate said it would offer, sampled on the GUI
/// tick. Bit N = tab N available, N in 2..8; 0 means not sampled yet.
uint32_t PauseTabsMask();

/// The pause minimap's quest markers the guest stated this open (gui_pause_hooks.cpp).
uint32_t PauseMarkers(uint32_t* out_tokens, float* out_world, uint32_t capacity);

// Defined in Fable2/src/vfs/src/core/target_highlight_state.cpp —
// what the guest's own setters stated, recorded by the hooks in the payload.
uint32_t StatedHighlightFor(uint32_t component);
// Fable2/src/vfs/src/core/entity_appearance_state.cpp — `out` takes kAppearanceWords words.
bool StatedAppearanceFor(uint32_t component, uint32_t* out);
// Fable2/src/vfs/src/core/item_dye_layer_state.cpp.
uint32_t StatedItemDyeLayers(uint32_t item_address, uint32_t* out, uint32_t capacity,
                             uint32_t* out_generation);

// Defined in Fable2/src/vfs/src/core/pubgame_state.cpp — the pub-game seam. The host posts what
// Godot's game said and the pump replacement in the payload drains it on the guest's render
// thread; the events come back the other way.
void ClaimPubGames(bool claimed);
void PostPubGameCommand(uint32_t kind, const char* text, const double* numbers,
                        const int64_t* integers);
uint32_t TakePubGameEvents();
// The session the manager's SetState stated (same file).
void StatedPubGame(uint32_t* out, char* game, uint32_t game_capacity, char* variation,
                   uint32_t variation_capacity);
bool StatedPubGameProfile(uint32_t* out, char* name, uint32_t name_capacity, char* language,
                          uint32_t language_capacity);

// Fable2/src/vfs/src/core/sim_clock_state.cpp — the game loop's clock and tick as the guest last stored them.
bool StatedSimClock(double* out_seconds, uint32_t* out_tick);
// Fable2/src/vfs/src/core/culture_state.cpp — row `index`'s locale code as the XLip getter wrote it.
uint32_t StatedCultureCode(uint32_t index, char* out, uint32_t capacity);
// Fable2/src/vfs/src/core/environment_state.cpp — the clock, precipitation and theme lists of the
// newest sim tick.
bool StatedTimeOfDay(float* out_fraction, int32_t* out_day, int32_t* out_frozen, int32_t* out_moon_phase);
bool StatedWeather(float* out);
uint32_t StatedThemes(bool blends, uint32_t* out_words, uint32_t max_entries);

// The characters behind an LHString handle — two hops, see core/guest_state.h. Declared, not
// included: this file cannot see the vfs hook headers that header pulls in.

// The captured menu rows — see RefiiHostGetMenuRow. The host reads and the payload writes, so
// the store lives with the pump's other state, not beside the hook. Capacities are size_t to
// match the definition exactly; widening them here would be a silent ODR mismatch.
uint32_t MenuRowLabel(uint32_t index, char* out_label, size_t label_capacity);

/// The screen the published capture belongs to — the key that says whose population it is.
uint32_t MenuScreenId();
uint32_t MenuRows(uint32_t index, char* out_name, size_t name_capacity, char* out_parent,
                  size_t parent_capacity, uint32_t* out_id, int32_t* out_event_type,
                  uint64_t* out_generation, int32_t* out_rating);
uint32_t MenuRowItem(uint32_t index, char* out_icon, size_t icon_capacity, int32_t* out_emphasis,
                     uint32_t* out_words, size_t word_capacity);
}  // namespace refii::vfs
#include "refii_host.h"

#include "core/gui_native_calls.h"
#include "core/queue_put_back.h"
#include "gui/gui_display_box.h"
#include "gui/gui_menu_chunks.h"
#include "gui/gui_told_statements.h"

#ifndef _WIN32
#pragma GCC visibility push(hidden)
#endif

namespace refii::fable2::bridge {

std::string ReadGuestString(const uint8_t* base, uint32_t handle, std::size_t cap = 256);
std::string ReadGuestWideString(const uint8_t* base, uint32_t handle, uint32_t cap = 256);
uint32_t write_guest_wide_string(const uint8_t* base, uint32_t at, char* out, uint32_t capacity);
uint32_t RefiiFnv1(const std::string& text);

uint32_t ResolvePlayerHero(const uint8_t* base);
uint32_t PlayerMapRecordForKey(const uint8_t* base, uint32_t wanted);
uint32_t PlayerEntityForKey(const uint8_t* base, uint32_t wanted);
uint32_t EntityComponent(const uint8_t* base, uint32_t entity, uint32_t id);

uint32_t ClassicThemeScene(const uint8_t* base);
uint32_t Fable2ClassicScene(const uint8_t* base);
uint32_t Fable2GetClassicSceneLights(float* out, uint32_t capacity);
uint32_t Fable2GetClassicWeather(float* out, uint32_t capacity);
uint32_t Fable2GetClassicParticles(float* out, uint32_t capacity);
uint32_t Fable2GetClassicTrails(float* out, uint32_t capacity);
void Fable2HaloSpan(const uint8_t* base, uint32_t* out_begin, uint32_t* out_end);
uint32_t Fable2FindComponent(const uint8_t* base, uint32_t entity, uint32_t component_id);
uint64_t Fable2SkeletonKey(const uint8_t* base, uint32_t entity);
uint32_t Fable2FxTwinTable(const uint8_t* base, uint32_t* out_table, uint32_t* out_end);
const std::unordered_map<uint32_t, uint32_t>& CachedParticleTwinOwners(uint8_t* base);
uint32_t Fable2DescribeGameFlowQueue(char* out, uint32_t capacity);
uint32_t Fable2GetHudTexts(uint32_t* out_hashes, uint32_t capacity, char* text,
                           uint32_t text_capacity);
uint32_t Fable2GetHudMeters(uint32_t* out_hashes, float* out_values, uint32_t capacity);
uint32_t Fable2GetHudPulserStates(uint32_t* out_hashes, float* out_phases, uint32_t* out_modes,
                                  uint32_t capacity);
int Fable2GetOptionsSliders(float* out_gamma, float* out_sfx, float* out_music, float* out_speech,
                            uint32_t* out_speaker);
uint32_t Fable2GetLanguages(uint32_t* out_current, char* names, uint32_t capacity);

#if defined(REXGLUE_ENABLE_REXNET)
bool GuestJoinedSession(const uint8_t* base);
uint32_t Fable2NetHostState(char* out, uint32_t capacity);
int Fable2NetSetJoinable(int on);
#endif

}  // namespace refii::fable2::bridge

#ifndef _WIN32
#pragma GCC visibility pop
#endif
