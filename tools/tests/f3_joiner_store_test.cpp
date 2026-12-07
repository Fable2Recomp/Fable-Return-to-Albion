// The online joiner's store is read before it is written (Fable3/src/hooks/src/joiner_store.h).
// Build: c++ -std=c++20 -I Fable3/src/hooks/src tools/tests/f3_joiner_store_test.cpp && ./a.out

#include <cstdio>
#include <initializer_list>

#include "joiner_store.h"

using refii::fable3::LuaLoadFills;
using refii::fable3::StoreMayBeWritten;

int main() {
  // On an online client (owned 2) the joiner's store (session player 2) goes into a save only once it
  // was read from that save: refused before the adoption's read, and into any other save.
  static_assert(!StoreMayBeWritten(2u, 2, false));
  static_assert(StoreMayBeWritten(2u, 2, true));
  // Alone and in couch co-op (owned 3), on an online host (owned 1): the rule does not apply (the
  // runtime's own trust rule decides), read or not.
  for (const unsigned owned : {3u, 1u}) {
    for (const int player : {1, 2}) {
      if (!StoreMayBeWritten(owned, player, false) || !StoreMayBeWritten(owned, player, true)) {
        std::puts("f3_joiner_store: FAILED (host/couch/solo write)");
        return 1;
      }
    }
  }
  // A client's player 1 is the host's and is never written there (SessionPlayerOfWrite names 2 for its
  // own hero); the rule leaves it to the runtime.
  static_assert(StoreMayBeWritten(2u, 1, false));

  // The Lua save-load reads: alone and couch fill both stores, a host only player one's, a client none
  // (its own store is read at the adoption).
  static_assert(LuaLoadFills(3u, 1) && LuaLoadFills(3u, 2));
  static_assert(LuaLoadFills(1u, 1) && !LuaLoadFills(1u, 2));
  static_assert(!LuaLoadFills(2u, 1) && !LuaLoadFills(2u, 2));
  static_assert(!LuaLoadFills(0u, 1) && !LuaLoadFills(3u, 0) && !LuaLoadFills(3u, 3));

  // The order a client save runs in: join (store 2 not read), a write is refused, the adoption reads the
  // save, a write of that save goes through, a write of a save never read is refused.
  bool read_from_p = false;
  if (StoreMayBeWritten(2u, 2, read_from_p)) {
    std::puts("f3_joiner_store: FAILED (write before the read)");
    return 1;
  }
  read_from_p = true;
  const bool read_from_other = false;
  if (!StoreMayBeWritten(2u, 2, read_from_p) || StoreMayBeWritten(2u, 2, read_from_other)) {
    std::puts("f3_joiner_store: FAILED (write after the read)");
    return 1;
  }
  std::puts("f3_joiner_store: ok");
  return 0;
}
