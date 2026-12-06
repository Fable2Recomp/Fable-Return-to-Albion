// refii — unified Modern-mode cloth simulation dispatch suppression.

#include <rex/ppc.h>

#include "core/payload_bridge.h"

REX_EXTERN(__imp__rex_lhClothSim_FrameDispatch);

REX_EXTERN(rex_lhClothSim_FrameDispatch) {
  refii_bridge_ensure_alternate_signal_stack();
  if (refii_bridge_is_classic_renderer() == 0) {
    ctx.r3.u64 = 0u;
    return;
  }
  __imp__rex_lhClothSim_FrameDispatch(ctx, base);
}
