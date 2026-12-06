#pragma once

#include "core/payload_bridge.h"

namespace refii::core {

/// Inline C++ view over the cross-DLL renderer-mode flag in `refii_runtime`.
/// Stays header-only so payload DLLs import only the `extern "C"` entry point.
inline bool IsClassicMode() {
    return refii_bridge_is_classic_renderer() != 0;
}

}  // namespace refii::core
