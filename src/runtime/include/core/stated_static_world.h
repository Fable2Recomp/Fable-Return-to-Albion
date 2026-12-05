#pragma once

#include <cstring>

#include "core/payload_bridge.h"

#ifdef __cplusplus
static_assert(sizeof(RefiiStaticWorldEvent) == 48u, "RefiiStaticWorldEvent ABI size must stay 48 bytes");

inline uint32_t RefiiPackTintRgba8(const uint32_t* tint_bits_4) {
  if (tint_bits_4 == nullptr) {
    return 0xFFFFFFFFu;
  }
  uint32_t packed = 0u;
  for (uint32_t lane = 0u; lane < 4u; ++lane) {
    float v = 1.0f;
    std::memcpy(&v, &tint_bits_4[lane], sizeof(v));
    const float clamped = !(v > 0.0f) ? 0.0f : (v > 1.0f ? 1.0f : v);
    const uint32_t byte = static_cast<uint32_t>(clamped * 255.0f + 0.5f) & 0xFFu;
    packed |= (byte << (lane * 8u));
  }
  return packed;
}
#endif
