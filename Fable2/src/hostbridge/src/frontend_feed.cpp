#include "fable2_bridge_internal.h"

using namespace refii::hostcore;
using namespace refii::fable2::bridge;

extern "C" {

REFII_HOST_ABI_EXPORT uint64_t RefiiHostGetNewGameState(uint32_t* generation) {
    return refii::vfs::NewGameTransitionResult(generation);
}


/// The front end's own storage criteria, so a host-drawn menu gates on what the guest gates on.
///
/// THREE NUMBERS, AND THEY COME FROM DIFFERENT PLACES ON PURPOSE.
///
/// `signed_in` is `(1 << *0x83496AF8) & *0x83496A70` — the active XAM user index against the
/// signed-in bitmask that `sub_8230AEE8` rebuilds on notification 0xA. Pure memory, so it is
/// read here rather than posted.
///
/// `limit` is `dword_83319620`. The image holds 150; `sub_82378618` — the front-end enter,
/// vtable slot 0x820A9260 — unconditionally stores 6 over it before the menu can dispatch. So
/// this is read live and is only meaningful once the front end has entered, which is the same
/// moment the count below becomes meaningful.
///
/// `count` CANNOT be read. It is the return value of `sub_82443308`, a guest call, so it comes
/// from the tick pump's sample — see SampleSavedGameCount in guest_tick_pump.cpp. -1 means the
/// pump has not taken one yet, and a caller must not read that as "no saves": the front-end
/// menu is drawn from this, and answering 0 too early is how Load Game goes missing on a
/// profile that has six saves.
///
/// These are the exact inputs to the guest's two decisions. Load Game spawns when
/// `signed_in && count > 0` (`sub_826E2220` at 0x826E2264..0x826E2278); New Game is refused
/// with GUI_REACHED_SAVE_GAME_LIMIT_WARNING when `count >= limit` (0x826E0148).
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetSaveState(uint32_t* out_signed_in, int32_t* out_count,
                               uint32_t* out_limit) {
    if (out_signed_in != nullptr) {
        *out_signed_in = 0;
    }
    if (out_count != nullptr) {
        *out_count = -1;
    }
    if (out_limit != nullptr) {
        *out_limit = 0;
    }

    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0;
    }

    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0;
    }

    auto read32 = [base](uint32_t address) -> uint32_t { return GuestWordAt(base, address); };

    const uint32_t kActiveUserIndex = refii::guest::Address(0x83496AF8u);
    const uint32_t kSignedInMask = refii::guest::Address(0x83496A70u);
    const uint32_t kSaveSlotLimit = refii::guest::Address(0x83319620u);

    const uint32_t user = read32(kActiveUserIndex);
    const uint32_t mask = read32(kSignedInMask);

    if (out_signed_in != nullptr) {
        // Guarded shift: the index is a 0..3 XAM user index, but it is guest memory and a
        // shift by 32 or more is undefined rather than merely wrong.
        *out_signed_in = (user < 32u && ((mask >> user) & 1u) != 0u) ? 1u : 0u;
    }
    if (out_count != nullptr) {
        *out_count = refii::vfs::GuestSavedGameCount();
    }
    if (out_limit != nullptr) {
        *out_limit = read32(kSaveSlotLimit);
    }
    return 1;
}

/// The guest's installed-language table, so a host drawing the language menu draws the real one.
///
/// Base `dword_83319930`, stride 96, count `dword_83319934`, current index `dword_83319938`.
/// Within a row, `+0` is the ASCII locale code ("en-uk") and `+88` is a `WCHAR*` DISPLAY NAME.
/// The NAME is what the guest spawns its menu entry with — `sub_826E1C98` hands it straight to
/// the spawner at 0x826E1E88 and the front end resolves it through Babel afterwards — so that
/// is the string a host wants, not the locale code.
///
/// Names are written to `names` as NUL-separated UTF-8 in table order, so the caller splits on
/// the terminators. Returns the number of entries reported, or 0 when the table is not up.

}  // extern "C"

namespace refii::fable2::bridge {

uint32_t Fable2GetLanguages(uint32_t* out_current, char* names, uint32_t capacity) {
    if (out_current != nullptr) {
        *out_current = 0;
    }
    if (names != nullptr && capacity > 0) {
        names[0] = '\0';
    }

    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0;
    }

    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0;
    }

    auto read32 = [base](uint32_t address) -> uint32_t { return GuestWordAt(base, address); };

    auto plausible = [](uint32_t pointer) {
        return pointer >= 0x10000u && pointer < 0xC0000000u;
    };

    const uint32_t kLanguageTable = refii::guest::Address(0x83319930u);
    const uint32_t kLanguageCount = refii::guest::Address(0x83319934u);
    const uint32_t kLanguageCurrent = refii::guest::Address(0x83319938u);
    constexpr uint32_t kLanguageStride = 96u;
    constexpr uint32_t kLanguageNameOffset = 88u;

    const uint32_t table = read32(kLanguageTable);
    const uint32_t count = read32(kLanguageCount);
    if (!plausible(table) || count == 0 || count > 64u) {
        return 0;
    }

    if (out_current != nullptr) {
        *out_current = read32(kLanguageCurrent);
    }

    uint32_t written = 0;
    uint32_t reported = 0;
    for (uint32_t i = 0; i < count; ++i) {
        const uint32_t wide = read32(table + (i * kLanguageStride) + kLanguageNameOffset);
        ++reported;

        if (names == nullptr || capacity == 0) {
            continue;
        }

        // UTF-16 BE in guest memory, encoded out as UTF-8. Only the basic plane is handled:
        // a surrogate pair would be a language name outside it, which none of the shipped
        // locales are, and emitting a lone surrogate is worse than stopping at it.
        if (plausible(wide)) {
            for (uint32_t c = 0; c < 128u; ++c) {
                const uint16_t unit = GuestHalfAt(base, wide + (c * 2u));
                if (unit == 0) {
                    break;
                }

                char encoded[3];
                uint32_t length = 0;
                if (unit < 0x80u) {
                    encoded[0] = static_cast<char>(unit);
                    length = 1;
                } else if (unit < 0x800u) {
                    encoded[0] = static_cast<char>(0xC0u | (unit >> 6));
                    encoded[1] = static_cast<char>(0x80u | (unit & 0x3Fu));
                    length = 2;
                } else {
                    encoded[0] = static_cast<char>(0xE0u | (unit >> 12));
                    encoded[1] = static_cast<char>(0x80u | ((unit >> 6) & 0x3Fu));
                    encoded[2] = static_cast<char>(0x80u | (unit & 0x3Fu));
                    length = 3;
                }

                if (written + length + 1u >= capacity) {
                    break;
                }

                for (uint32_t b = 0; b < length; ++b) {
                    names[written++] = encoded[b];
                }
            }
        }

        if (written + 1u < capacity) {
            names[written++] = '\0';
        }
    }

    if (names != nullptr && written < capacity) {
        names[written] = '\0';
    }

    return reported;
}

}  // namespace refii::fable2::bridge

extern "C" {


/// The locale code of the language the guest runs in: `+0` of the CURRENT row of the
/// installed-language table (base `dword_83319930`, stride 96, current `dword_83319938`).
///
/// That code is what the guest switches by — `sub_82382C68` copies `96 * index + table` into
/// the settings block it hands XLip (`strcpy_s` at 0x82382CC8, then `sub_82BF6F18`) — so it
/// names the culture the guest's language roots (text, fonts, speechdoc) resolve under.
///
/// A switch frees and rebuilds the table on the tick thread (`sub_823826D8`: free at
/// 0x8238276C, reallocation at 0x82382810, rows filled after), so the read is taken twice and
/// kept only when both agree. Writes a NUL-terminated ASCII code and returns its length; 0
/// when the table is not up or the code is not a plain culture name.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetCurrentCulture(char* out, uint32_t capacity) {
    if (out == nullptr || capacity == 0) {
        return 0;
    }
    out[0] = '\0';

    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0;
    }

    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0;
    }

    const uint32_t kLanguageTable = refii::guest::Address(0x83319930u);
    const uint32_t kLanguageCount = refii::guest::Address(0x83319934u);
    const uint32_t kLanguageCurrent = refii::guest::Address(0x83319938u);
    constexpr uint32_t kLanguageStride = 96u;
    constexpr uint32_t kCodeCapacity = 16u;

    auto read_code = [&](char (&code)[kCodeCapacity + 1]) -> uint32_t {
        const uint32_t table = GuestWordAt(base, kLanguageTable);
        const uint32_t count = GuestWordAt(base, kLanguageCount);
        const uint32_t current = GuestWordAt(base, kLanguageCurrent);
        if (table < 0x10000u || table >= 0xC0000000u || count == 0 || count > 64u ||
            current >= count) {
            return 0;
        }

        const uint32_t row = table + (current * kLanguageStride);
        for (uint32_t i = 0; i < kCodeCapacity; ++i) {
            const char c = static_cast<char>(GuestByteAt(base, row + i));
            if (c == '\0') {
                code[i] = '\0';
                return i;
            }

            const bool plain = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                               (c >= '0' && c <= '9') || c == '-';
            if (!plain) {
                return 0;
            }
            code[i] = c;
        }
        return 0;
    };

    char first[kCodeCapacity + 1] = {};
    char second[kCodeCapacity + 1] = {};
    const uint32_t length = read_code(first);
    if (length == 0 || read_code(second) != length ||
        std::memcmp(first, second, length) != 0 || length + 1u > capacity) {
        return 0;
    }

    std::memcpy(out, first, length);
    out[length] = '\0';
    return length;
}


/// Triggers a background save-count sample on the guest tick thread.
REFII_HOST_ABI_EXPORT void RefiiHostRefreshSaveState(void) {
    refii::vfs::RefreshGuestSavedGameCount();
}

/// Non-zero while the guest is IN its front end (title screen / main menu), stated value 18.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetFrontEndState(void) {
    return refii_bridge_stated_value_now(18u);
}

}  // extern "C"
