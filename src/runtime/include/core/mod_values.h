// refii — hard mods' named values. A mod's hook PUBLISHES a float under "<mod>.<name>"
// (combat.stamina) and Godot reads it; Godot SETS a setting and the hook reads it.
//
// A feed, not a mirror: the value is whatever the hook states, sampled nowhere else. Header-only
// wrappers over the C entries in core/payload_bridge.h, so a mod's hook imports only C names.

#pragma once

#include <string_view>

#include "core/payload_bridge.h"

namespace refii::mods {

inline void Publish(std::string_view key, float value) {
  refii_bridge_mod_publish_f32(key.data(), key.size(), value);
}

/// The last value published under `key`, or false when none has been.
inline bool Published(std::string_view key, float& out) {
  return refii_bridge_mod_value_f32(key.data(), key.size(), &out) != 0;
}

inline void SetSetting(std::string_view key, float value) {
  refii_bridge_mod_set_setting_f32(key.data(), key.size(), value);
}

/// The setting Godot gave `key`, or `fallback` when it has given none.
inline float Setting(std::string_view key, float fallback) {
  return refii_bridge_mod_setting_f32(key.data(), key.size(), fallback);
}

/// Posts an event to the host when its mask wants `kind` (the bus calls this after the native
/// and Lua handlers ran, so the fields are the verdict).
inline void PostEvent(int32_t kind, std::string_view fields) {
  refii_bridge_mod_event_post(kind, fields.data(), fields.size());
}

/// The host's masks (event and verdict) are kHostMaskWords words of 64 kinds: word w holds kinds
/// 64w..64w+63 (payload_bridge.h).
constexpr int32_t kHostMaskWords = REFII_MOD_HOST_MASK_WORDS;
constexpr int32_t kHostMaskCapacity = 64 * kHostMaskWords;

inline bool HostWantsEvent(int32_t kind) {
  if (kind < 0 || kind >= kHostMaskCapacity) {
    return false;
  }
  return ((refii_bridge_mod_host_event_mask_word(kind / 64) >> (kind % 64)) & 1u) != 0u;
}

// THE HOST'S SIDE of the same state (src/core/mod_values.cpp; linked by the host bridge, never
// by a mod): what RefiiHostDrainModEvents, RefiiHostSetModEventMask and RefiiHostPostModInput do.
/// Moves queued events into `out` as "<kind>\t<fields>\n" records up to `capacity` bytes;
/// an event that does not fit stays queued. Returns the bytes written.
size_t DrainEventsForHost(char* out, size_t capacity);
/// One word of the event mask (0..kHostMaskWords-1; others ignored). Every word 0 clears the queue.
void SetHostEventMaskWord(int32_t word, uint64_t mask);
void PostInputFromHost(std::string_view action, int32_t player, bool pressed);
void PostCommandFromHost(std::string_view line);
/// Moves the queued mod errors into `out`, one per line, oldest first. Returns the bytes written.
size_t DrainErrorsForHost(char* out, size_t capacity);
/// Godot's text lookup (Engine_ModText) as a registered function pointer, called on the asking
/// thread: writes the resolved text NUL-terminated into `out` (cut to `capacity`) and returns its
/// length, or -1. Passing nullptr unregisters it (Godot leaving the tree).
using HostModTextFn = int32_t (*)(const char* text, uint32_t length, char* out, uint32_t capacity);
void SetHostModTextLookup(HostModTextFn lookup);

/// Godot's Babel lookup by uint32 key and by tag string: returns UTF-16 unit count (>= 0),
/// -1 on miss, or -2 when no database is loaded/registered.
using HostTextLookupFn = int32_t (*)(uint32_t key, uint16_t* out_utf16, uint32_t capacity);
void SetHostTextLookup(HostTextLookupFn lookup);

using HostTextTagLookupFn = int32_t (*)(const char* tag, uint32_t length, uint16_t* out_utf16,
                                        uint32_t capacity);
void SetHostTextTagLookup(HostTextTagLookupFn lookup);

}  // namespace refii::mods
