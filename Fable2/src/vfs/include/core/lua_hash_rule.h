// A RECORD ID OR HASH FROM THE GAME'S LUA (Fable 2: every number in its VM is a 32-bit float). Pure.
//
// A float holds every integer up to 2^24 exactly and nothing finer above it: a record id written as a number
// literal (`0x3966741D`) is already rounded when a native reads it (B27: `equip_weapon(1, 0x3966741D)` reached the
// pump as 0x39667400). Ids cross as "0x…" text (Refii.hash, Refii._item_record, every event field); a NUMBER above
// 2^24 is refused rather than used as some other record.
#pragma once

#include <cstdint>

namespace refii::mods {

/// The largest integer every Lua number (a 32-bit float) holds exactly.
constexpr double kLuaExactIntegers = 16777216.0;

/// Whether a Lua number is a record id or hash as written: a whole number in [0, 2^24].
constexpr bool LuaNumberIsExactHash(double value) {
  return value >= 0.0 && value <= kLuaExactIntegers && value == static_cast<double>(static_cast<uint32_t>(value));
}

}  // namespace refii::mods
