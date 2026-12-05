// refii - Fable 3's cloth ABI stubs.
//
// Fable 3 runs cloth simulation natively on the host via Engine_ClothSolver (so cloth and hair move
// smoothly with the host-evaluated skeleton rather than staying rigid behind guest render-side poses).
// `stated_cloth.cpp` and `cloth_hooks.cpp` were retired in P0.2; these exports remain as NOT STATED
// stubs solely to preserve HostBridge ABI parity (TitleBoundaryTests).

#include <cstdint>

#include "host_abi.h"

extern "C" {

/// NOT STATED (0xFFFFFFFF), matching Fable 2's bridge: Godot drives Fable 3 cloth via Engine_ClothSolver.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetEntityClothPieces(uint32_t, uint32_t*, uint32_t) {
    return 0xFFFFFFFFu;
}

/// Retired along with stated cloth; returns 0 (no pieces stated).
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetClothPieceVertices(uint32_t, uint32_t, float*, uint32_t, double*) {
    return 0u;
}

}  // extern "C"
