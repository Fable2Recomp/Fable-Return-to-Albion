// A record id from the game's Lua (Fable2/src/vfs/include/core/lua_hash_rule.h): a number above 2^24 is refused.
// Build: c++ -std=c++20 -I Fable2/src/vfs/include tools/tests/lua_hash_rule_test.cpp && ./a.out

#include <cassert>
#include <cstdio>

#include "core/lua_hash_rule.h"

using refii::mods::LuaNumberIsExactHash;

int main() {
  // B27's id, as the VM holds it: the float nearest 0x3966741D is 0x39667400 — not the record written.
  const float in_vm = static_cast<float>(0x3966741Du);
  assert(static_cast<unsigned>(in_vm) == 0x39667400u);
  assert(!LuaNumberIsExactHash(static_cast<double>(in_vm)));
  // Every id up to 2^24 crosses exactly.
  static_assert(LuaNumberIsExactHash(0.0));
  static_assert(LuaNumberIsExactHash(16777216.0));
  static_assert(LuaNumberIsExactHash(12345.0));
  // Above it, or not a whole number, or negative: refused.
  static_assert(!LuaNumberIsExactHash(16777218.0));
  static_assert(!LuaNumberIsExactHash(1.5));
  static_assert(!LuaNumberIsExactHash(-1.0));
  std::puts("lua_hash_rule: ok");
  return 0;
}
