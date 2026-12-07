#pragma once

#include <cstdint>
#include <cstring>

#include "host_core.h"
#include "presented_world.h"
#include "../../vfs/include/fable3_guest_build.h"

namespace refii::fable3::pose_gate {

using refii::fable3::GuestWord;
using refii::fable3::PlausibleGuest;
using refii::hostcore::GuestByteAt;

inline constexpr uint32_t kHeld = 0u;
inline constexpr uint32_t kPosed = 1u;
inline constexpr uint32_t kNotStated = 2u;

inline const refii::guest::Addr kPoseAll{0x83597017u};
inline const refii::guest::Addr kPoseAllVisible{0x83597016u};
inline const refii::guest::Addr kProxyFramesGate{0x832DF54Du};
inline const refii::guest::Addr kSecondView{0x835979F8u};

inline uint8_t Byte(const uint8_t* base, uint32_t address) {
    return PlausibleGuest(address) ? GuestByteAt(base, address) : 0u;
}

inline float Float(const uint8_t* base, uint32_t address) {
    const uint32_t bits = GuestWord(base, address);
    float value;
    std::memcpy(&value, &bits, sizeof(value));
    return value;
}

inline uint32_t Component(const uint8_t* base, uint32_t entity, uint32_t id) {
    const uint32_t first = GuestWord(base, entity + 0x54u);
    const uint32_t last = GuestWord(base, entity + 0x58u);
    if (!PlausibleGuest(first) || last < first || last - first > 8u * 256u) {
        return 0u;
    }

    for (uint32_t at = first; at < last; at += 8u) {
        if (GuestWord(base, at) == id) {
            const uint32_t component = GuestWord(base, at + 4u);
            return PlausibleGuest(component) ? component : 0u;
        }
    }

    return 0u;
}

inline bool HandleNames(const uint8_t* base, uint32_t slot, uint32_t entity) {
    const uint32_t holder = GuestWord(base, slot + 4u);
    return PlausibleGuest(holder) && GuestWord(base, holder) == entity;
}

inline bool FirstView(const uint8_t* base, uint32_t game, uint32_t comp3, float distanceSq) {
    const bool within = Float(base, comp3 + 0x6Cu) < distanceSq;
    const uint32_t proxy = GuestWord(base, comp3 + 0x18u);
    if (Byte(base, kProxyFramesGate) != 0u && PlausibleGuest(proxy)) {
        const uint32_t frame = GuestWord(base, GuestWord(base, GuestWord(base, game + 0xCu) + 4u) + 0x80u);
        const int32_t since = static_cast<int32_t>(frame - GuestWord(base, proxy + 8u));
        if (since > 30) {
            return false;
        }

        if (since < 4 && within) {
            return true;
        }
    }

    return Byte(base, comp3 + 0xEEu) != 0u && within;
}

inline bool SecondView(const uint8_t* base, uint32_t comp3, float distanceSq) {
    const uint32_t view = GuestWord(base, GuestWord(base, kSecondView) + 0x10u);
    if (!PlausibleGuest(view)) {
        return false;
    }

    const bool stands = (Byte(base, view + 0x1Cu) != 0u && Byte(base, view + 0x1Eu) != 0u) ||
                        GuestWord(base, view + refii::guest::Pick(0x5Cu, 0x58u)) != 0u;
    return stands && Byte(base, comp3 + 0xEFu) != 0u && Float(base, comp3 + 0x70u) < distanceSq;
}

inline uint32_t EvalPoseGateFromComp3(const uint8_t* base, uint32_t game, uint32_t entity, uint8_t flags,
                                      uint32_t entity_2c, uint32_t comp3) {
    if (base == nullptr || game == 0u || !PlausibleGuest(entity)) {
        return kNotStated;
    }
    if (Byte(base, kPoseAll) != 0u) {
        return kPosed;
    }
    if ((flags & 0x70u) != 0x70u) {
        return kPosed;
    }
    if ((entity_2c & 0x8u) == 0u || comp3 == 0u) {
        return kHeld;
    }
    if (Byte(base, kPoseAllVisible) != 0u || Byte(base, comp3 + 0xEAu) != 0u || Byte(base, comp3 + 0xEBu) != 0u) {
        return kPosed;
    }
    const uint32_t em = GuestWord(base, GuestWord(base, GuestWord(base, entity + 8u) + 4u) + 4u);
    if ((flags & 0x40u) != 0u && PlausibleGuest(em) &&
        (HandleNames(base, em + 0x7Cu, entity) || HandleNames(base, em + 0x84u, entity))) {
        return kPosed;
    }
    const float distance = Float(base, comp3 + 0x24u);
    const float distanceSq = distance * distance;
    return FirstView(base, game, comp3, distanceSq) || SecondView(base, comp3, distanceSq) ? kPosed : kHeld;
}

inline uint32_t EvalPoseGate(const uint8_t* base, uint32_t entity) {
    if (base == nullptr || !PlausibleGuest(entity)) {
        return kNotStated;
    }
    const uint32_t game = refii::fable3::PresentedGame(base);
    if (game == 0u) {
        return kNotStated;
    }
    const uint8_t flags = Byte(base, entity + 0x94u);
    if ((flags & 0x70u) != 0x70u) {
        return kPosed;
    }
    const uint32_t entity_2c = GuestWord(base, entity + 0x2Cu);
    if ((entity_2c & 0x8u) == 0u) {
        return Byte(base, kPoseAll) != 0u ? kPosed : kHeld;
    }
    const uint32_t comp3 = Component(base, entity, 3u);
    return EvalPoseGateFromComp3(base, game, entity, flags, entity_2c, comp3);
}

}  // namespace refii::fable3::pose_gate
