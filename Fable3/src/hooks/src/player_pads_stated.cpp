// refii - which guest pad each local player plays on, stated at the call that sets it, for Godot's
// input layer (Godot/src/Titles/Fable3/Fable3ActingPlayer.cs).
//
// The Player constructor `(this, player, pad)` (TU3 sub_8245ACD0, disc sub_8243B418) stores the player
// key and the pad: `stw r4,0x24(r31)` / `stw r5,0x28(r31)` (TU3 0x8245AD30 / 0x8245AD38, disc 0x8243B478
// / 0x8243B480; r31 the Player). Player one's is built with the pad whose START the Startup accepted
// (`li r4,1` / `lwz r5,dword_832DF7BC` TU3 0x8242A6C4..0x8242A6CC; disc dword_8329ED38 0x8240D4F4..
// 0x8240D4FC; the accept stores that global, `stw r4,dword_832DF7BC` 0x82319C58 / `stw r31,dword_8329ED38`
// 0x82313224), player two's with the pad that joined (`li r4,2` TU3 0x8245A5C4 / disc 0x8243ABF8), and a
// rebuild copies both words from the Player it replaces (TU3 sub_8239EE30 0x8239EF9C..0x8239F0FC). The
// guest reads a player's pad back from +0x28 (`lwz r3,0x28(r3)` after FindPlayer(1), TU3 0x82429AE4 /
// disc 0x8240CD74). Posted as `@Player.Pad(player, pad)` with the call's own arguments, for players 1
// and 2 on pads 0..3.

#include <cstdint>

#include <rex/logging.h>
#include <rex/ppc.h>

#include "gui_statements.h"

REX_EXTERN(__imp__rex_Player_Ctor);

REX_EXTERN(rex_Player_Ctor) {
  const uint32_t player = ctx.r4.u32;
  const uint32_t pad = ctx.r5.u32;
  __imp__rex_Player_Ctor(ctx, base);

  if ((player != 1u && player != 2u) || pad > 3u) {
    return;
  }
  REXLOG_INFO("[fable3-players] player {} plays on pad {} (the Player constructor)", player, pad);
  refii::fable3::Statement("@Player.Pad")
      .Add(refii::fable3::Number(static_cast<float>(player)))
      .Add(refii::fable3::Number(static_cast<float>(pad)))
      .Post();
}
