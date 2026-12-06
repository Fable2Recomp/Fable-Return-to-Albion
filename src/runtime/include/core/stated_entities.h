#pragma once

#include "core/payload_bridge.h"

#ifdef __cplusplus
static_assert(sizeof(RefiiEntityDelta) == 144u, "RefiiEntityDelta ABI size must stay 144 bytes");
static_assert(sizeof(RefiiAttachmentRecord) == 144u, "RefiiAttachmentRecord ABI size must stay 144 bytes");
static_assert(sizeof(RefiiEntityFrameHeader) == 40u, "RefiiEntityFrameHeader ABI size must stay 40 bytes");
#endif
