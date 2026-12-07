// refii - which of Fable 3's games is presented, stated at the guest's make-current and at the
// game's destructor (the contract: Fable3/src/vfs/include/fable3_presented_game.h).
//
// rex_Game_MakeCurrent: TU3 sub_8234BFC0 / disc sub_82344C48, r3 = the game; stated after it
// returns, as its own store is. Its callers are the world components' Run (vtable slot 1:
// TU3 sub_8234F608 / disc 0x82347CB8, CGUIGameComponent_p_vf1 TU3 0x825349F8 / disc 0x8250F0B8),
// each passing the component's own game (component+0xC).
// rex_Game_Destroy: TU3 sub_8234F200 / disc sub_82347900, r3 = the game, before it is torn down.

#include <rex/ppc.h>

#include "../../vfs/include/fable3_presented_game.h"

REX_EXTERN(__imp__rex_Game_MakeCurrent);
REX_EXTERN(__imp__rex_Game_Destroy);

REX_EXTERN(rex_Game_MakeCurrent) {
  const uint32_t game = ctx.r3.u32;
  __imp__rex_Game_MakeCurrent(ctx, base);
  refiii_presented_game_made_current(game);
}

REX_EXTERN(rex_Game_Destroy) {
  refiii_presented_game_destroyed(ctx.r3.u32);
  __imp__rex_Game_Destroy(ctx, base);
}
