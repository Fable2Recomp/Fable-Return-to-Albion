// The session player a Fable 3 package write saves (Fable3/src/hooks/src/save_writer_player.h).
// Build: c++ -std=c++20 -I Fable3/src/hooks/src tools/tests/f3_save_writer_player_test.cpp && ./a.out

#include <cstdio>
#include <initializer_list>

#include "save_writer_player.h"

using refii::fable3::SessionPlayerOfWrite;

int main() {
  // Alone and in couch co-op (owned 3) and on an online host (owned 1) the guest number is the
  // session number: SaveGame's Player 1, the bracket's Player 2.
  for (const unsigned owned : {3u, 1u}) {
    if (SessionPlayerOfWrite(1u, owned) != 1 || SessionPlayerOfWrite(2u, owned) != 2) {
      std::puts("f3_save_writer_player: FAILED (host/couch/solo)");
      return 1;
    }
  }
  // On an online client (owned 2) guest Player 1 is this machine's hero, the joiner: session player 2.
  static_assert(SessionPlayerOfWrite(1u, 2u) == 2);
  static_assert(SessionPlayerOfWrite(2u, 2u) == 1);
  // A number the guest never states is passed on as it came.
  static_assert(SessionPlayerOfWrite(0u, 2u) == 0);
  static_assert(SessionPlayerOfWrite(3u, 3u) == 3);
  std::puts("f3_save_writer_player: ok");
  return 0;
}
