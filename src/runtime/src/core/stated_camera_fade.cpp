// refii — player two's camera's fades (core/payload_bridge.h), between a title's Lua natives and the shell.
//
// Each camera fades what stands near it through GraphicAppearance.SetCameraAlpha, which writes one field per
// entity that every view draws. Player two's camera keeps its own book in local co-op and writes no field
// (the core camera chunks: Fable3CoreLua.cs, Fable 2's CoopHeroLua.cs); it states the book whole here at the
// end of each of its fade-ups, and the shell draws it in player two's half. Replaced whole, so an entity that
// died or faded back up leaves the book on the next statement.
//
// And each owned entity's owner, as the guest sets it, with whether its alpha still follows the owner's
// (refii_bridge_alpha_owner_*): player two's half draws such an entity at its owner's alpha and player two's
// camera's fade of the owner, not at the value player one's camera put in.

#include <atomic>
#include <cstdint>
#include <mutex>
#include <unordered_map>
#include <vector>

#include "core/payload_bridge.h"

namespace {

/// More than any camera fades at once (a mode fades what stands within twice its radius).
constexpr uint32_t kMaxEntries = 512u;

std::mutex g_lock;
std::vector<uint32_t> g_entities;
std::vector<float> g_alphas;
std::atomic<uint32_t> g_serial{0u};

/// An alpha not yet stated since the owner was set.
constexpr uint32_t kUnknownAlpha = 0xFFFFFFFFu;

struct Owned {
    uint32_t owner;
    uint32_t alpha_bits;
    bool follows;
};

std::mutex g_owner_lock;
std::unordered_map<uint32_t, Owned> g_owned;  // by the owned entity
std::atomic<uint32_t> g_owned_count{0u};

void Counted() { g_owned_count.store(static_cast<uint32_t>(g_owned.size()), std::memory_order_relaxed); }

}  // namespace

extern "C" void refii_bridge_partner_camera_alphas_set(const uint32_t* entities, const float* alphas,
                                                       uint32_t count) {
    std::lock_guard<std::mutex> lock(g_lock);
    g_entities.clear();
    g_alphas.clear();
    if (entities != nullptr && alphas != nullptr) {
        const uint32_t kept = count < kMaxEntries ? count : kMaxEntries;
        g_entities.assign(entities, entities + kept);
        g_alphas.assign(alphas, alphas + kept);
    }
    uint32_t next = g_serial.load(std::memory_order_relaxed) + 1u;
    if (next == 0u || next == REFII_STATED_UNCHANGED_SENTINEL) {
        next = 1u;
    }
    g_serial.store(next, std::memory_order_release);
}

extern "C" uint32_t refii_bridge_partner_camera_alphas_read(uint32_t known_serial, uint32_t* entities,
                                                            float* alphas, uint32_t capacity,
                                                            uint32_t* serial) {
    const uint32_t current = g_serial.load(std::memory_order_acquire);
    if (current == 0u) {
        if (serial != nullptr) {
            *serial = 0u;
        }
        return 0u;
    }
    if (known_serial != 0u && known_serial == current) {
        if (serial != nullptr) {
            *serial = current;
        }
        return REFII_STATED_UNCHANGED_SENTINEL;
    }

    std::lock_guard<std::mutex> lock(g_lock);
    if (serial != nullptr) {
        *serial = g_serial.load(std::memory_order_relaxed);
    }
    const uint32_t held = static_cast<uint32_t>(g_entities.size());
    if (entities != nullptr && alphas != nullptr) {
        const uint32_t n = held < capacity ? held : capacity;
        for (uint32_t i = 0; i < n; ++i) {
            entities[i] = g_entities[i];
            alphas[i] = g_alphas[i];
        }
    }
    return held;
}

extern "C" void refii_bridge_alpha_owner_set(uint32_t owned, uint32_t owner) {
    if (owned == 0u) {
        return;
    }
    std::lock_guard<std::mutex> lock(g_owner_lock);
    if (owner == 0u) {
        g_owned.erase(owned);
    } else {
        g_owned[owned] = Owned{owner, kUnknownAlpha, true};
    }
    Counted();
}

extern "C" void refii_bridge_alpha_owner_note(uint32_t entity, uint32_t owner, uint32_t alpha_bits) {
    if (entity == 0u || (owner == 0u && g_owned_count.load(std::memory_order_relaxed) == 0u)) {
        return;
    }
    std::lock_guard<std::mutex> lock(g_owner_lock);
    if (owner != 0u) {
        g_owned[entity] = Owned{owner, alpha_bits, true};
        Counted();
        return;
    }
    const auto it = g_owned.find(entity);
    if (it == g_owned.end()) {
        return;
    }
    if (it->second.alpha_bits != kUnknownAlpha && it->second.alpha_bits != alpha_bits) {
        it->second.follows = false;
    }
    it->second.alpha_bits = alpha_bits;
}

extern "C" void refii_bridge_alpha_owner_forget(uint32_t entity) {
    if (g_owned_count.load(std::memory_order_relaxed) == 0u) {
        return;
    }
    std::lock_guard<std::mutex> lock(g_owner_lock);
    g_owned.erase(entity);
    Counted();
}

extern "C" uint32_t refii_bridge_alpha_owners_read(uint32_t* owned, uint32_t* owners, uint32_t capacity) {
    std::lock_guard<std::mutex> lock(g_owner_lock);
    uint32_t held = 0u;
    for (const auto& [entity, entry] : g_owned) {
        if (!entry.follows) {
            continue;
        }
        if (owned != nullptr && owners != nullptr && held < capacity) {
            owned[held] = entity;
            owners[held] = entry.owner;
        }
        ++held;
    }
    return held;
}
