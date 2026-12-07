// refii — guest Lua GC slice step run against the real clock rather than host-throttled mftb.

#include <rex/ppc.h>

#include "core/rex_payload_bridge.h"

REX_EXTERN(__imp__rex_lhLua_GcSliceStep);

REX_EXTERN(rex_lhLua_GcSliceStep) {
  refii_bridge_rex_time_base_real_slice(1);
  __imp__rex_lhLua_GcSliceStep(ctx, base);
  refii_bridge_rex_time_base_real_slice(0);
}
