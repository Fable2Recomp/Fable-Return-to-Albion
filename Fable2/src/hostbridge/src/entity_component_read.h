#pragma once

#include "core/entity_component.h"
#include "host_core.h"

namespace refii::fable2::bridge {

/// One component off an entity by id, or 0 (core/entity_component.h), for a host thread. The guest
/// frees entities while the host reads them, so every read here is guarded; EntityComponentAt reads
/// the image directly and is for hooks, which run on the guest's own thread.
inline uint32_t EntityComponent(const uint8_t* base, uint32_t entity, uint32_t id) {
    if (!refii::walk::PlausibleAddress(entity)) {
        return 0u;
    }

    const auto word = [base](uint32_t at) { return refii::hostcore::GuestWordAt(base, at); };
    const auto byte = [base](uint32_t at) { return refii::hostcore::GuestByteAt(base, at); };
    const auto field = [&](uint32_t offset) { return word(entity + offset); };
    return refii::fable2::ComponentOf(id, field, word, byte);
}

}  // namespace refii::fable2::bridge
