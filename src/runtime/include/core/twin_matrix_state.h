// refii — a render twin's world matrix as its title's guest wrote it (core/twin_matrix_state.cpp).
//
// A title's hooks state the 3x4 matrix each time the guest's own writer stores it on a twin, and
// forget the twin when the guest destroys it; the host exports (FX meshes, decal owners) take it by
// twin address instead of reading the twin. Neither side names a title.
#pragma once

#include <cstdint>

#ifdef __cplusplus
extern "C" {
#endif

/// The twin at guest address `twin` now holds `rows`: three rows of four floats (rotation-scale
/// x, y, z then translation), host order.
void refii_bridge_twin_matrix_state(uint32_t twin, const float* rows);

/// The twin at guest address `twin` is gone.
void refii_bridge_twin_matrix_forget(uint32_t twin);

/// 1 and `out` (12 floats) the twin's stated matrix, or 0 when none is stated for it.
uint32_t refii_bridge_twin_matrix(uint32_t twin, float* out);

#ifdef __cplusplus
}
#endif
