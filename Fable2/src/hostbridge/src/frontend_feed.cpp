#include "fable2_bridge_internal.h"

using namespace refii::hostcore;
using namespace refii::fable2::bridge;

extern "C" {

REFII_HOST_ABI_EXPORT uint64_t RefiiHostGetNewGameState(uint32_t* generation) {
    return refii::vfs::NewGameTransitionResult(generation);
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


/// The locale code of the language the guest runs in: the code the XLip getter wrote into the CURRENT
/// row of the installed-language table, the row the current index (stated-value key 57, index + 1)
/// names. Both are stated by the guest's own calls (Fable2/src/vfs/src/hooks/language_current_stated.cpp).
///
/// That code is what the guest switches by — `sub_82382C68` copies `96 * index + table` into the
/// settings block it hands XLip (`strcpy_s` at 0x82382CC8, then `sub_82BF6F18`) — so it names the
/// culture the guest's language roots (text, fonts, speechdoc) resolve under.
///
/// Writes a NUL-terminated ASCII code and returns its length; 0 while no language is current or its
/// code is not a plain culture name.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetCurrentCulture(char* out, uint32_t capacity) {
    if (out == nullptr || capacity == 0) {
        return 0;
    }
    out[0] = '\0';

    const uint32_t current = refii_bridge_stated_value_now(57u);
    if (current == 0u) {
        return 0;
    }
    return refii::vfs::StatedCultureCode(current - 1u, out, capacity);
}


/// Non-zero while the guest is IN its front end (title screen / main menu), stated value 18.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetFrontEndState(void) {
    return refii_bridge_stated_value_now(18u);
}

}  // extern "C"
