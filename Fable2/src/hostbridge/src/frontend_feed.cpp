#include "fable2_bridge_internal.h"

using namespace refii::hostcore;
using namespace refii::fable2::bridge;

extern "C" {


/// The front end's active screen presentation (`GUI+188` → `+20`) while the front end owns the
/// GUI, the key its told statements carry; 0 when there is none.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostFrontEndPresentation(void) {
    auto* memory = SafeKernelMemory();
    const uint8_t* base = memory != nullptr ? memory->virtual_membase() : nullptr;
    if (base == nullptr) {
        return 0u;
    }

    const auto plausible = [](uint32_t address) { return address >= 0x10000u && address < 0xC0000000u; };
    const uint32_t gui = GuestWordAt(base, refii::guest::Address(0x83496B08u));
    if (!plausible(gui) || GuestWordAt(base, gui) != refii::guest::Address(0x820A924Cu)) {
        return 0u;
    }

    const uint32_t active = GuestWordAt(base, gui + 188u);
    if (!plausible(active)) {
        return 0u;
    }

    const uint32_t presentation = GuestWordAt(base, active + 20u);
    return plausible(presentation) ? presentation : 0u;
}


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


/// Non-zero while the guest is IN its front end (title screen / main menu).
///
/// IDA-proven, and deliberately NOT the mode singleton `dword_83496AC0`. That global is a
/// pointer stored when `sub_8231A908` CONSTRUCTS the front-end mode (0x8231A988) and it
/// stays set forever after — so a host reading it would keep the menu on screen right
/// through gameplay. `byte_83496AC4` is the flag the front end actually maintains, with
/// exactly two writers: `= 1` in its OnEnter (0x82319360) and `= 0` in its OnExit
/// (0x82319B24).
///
/// The guest only enters that mode once every startup logo has played AND the "Permanent
/// Bank Mounter" handshake has completed — the boot-movie loop blocks at 0x82377D74 on
/// `sub_822F3B20` until the mounter sets its +5 byte. So this going true is the title
/// SAYING the boot sequence is over, rather than the host timing a movie and guessing.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetFrontEndState(void) {
    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0;
    }

    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0;
    }

    // byte_83496AC4 — one byte, so endianness does not enter into it.
    return GuestByteAt(base, refii::guest::Address(0x83496AC4u));
}

/// Every element of the active screen: its identity, its slide, and its live TEXT.
///
/// The text matters as much as the slide. A shipped `.bgf` carries placeholders — the
/// dialog panel authors "DEFAULT_TEXT_ID" — and the real string is written at runtime by
/// SetText (`sub_82425DD0`, which stores to the record at `**(element+4) + 140` and marks
/// `record+144` "set externally"). Other labels are tags the guest resolves through a
/// table that is NOT the Babel book — `GUI_CONTINUE_WITHOUT_SAVING` is absent from
/// `book.babel` under either FNV-1 variant. Reading what the element actually holds makes
/// both cases moot: it is the string the game is displaying, whatever produced it.
///
/// The string is a refcounted Rep: `+0` UTF-16 data, `+4` length in code units, `+8`
/// capacity, `+12` refcount. The characters are BIG-endian, like everything else the
/// guest wrote (`sub_822D6260` compares them with `lhz`, stride 2).
///
/// Two buffers so one walk fills both:
///   `words`  — 3 per element: {name hash, current slide, text offset}, where the offset
///              is an index into `text` in UTF-16 units, or 0xFFFFFFFF for no text.
///   `text`   — the strings, host-endian UTF-16, each NUL-terminated.
///
/// Returns the number of ELEMENTS available. Pass nulls to size the buffers.
/// The front end as a MODEL, not as widgets — what a natively rebuilt menu needs.
///
/// The element tree is not where the front end's meaning lives, so mirroring it is not enough.
/// The main menu has no C++ item list and no C++ highlight: items, order,
/// nesting and the highlight are all inside the shipped Lua object `g_Menu`. `sub_826E2220`
/// SPAWNS seven items into it one call at a time and keeps none of them, and root-menu
/// Up/Down never touch C++ state at all — they forward strings to Lua.
///
/// So there is nothing to read that says "item 3 is highlighted". A native menu owns its own
/// highlight; what it needs from the guest is which entries EXIST, because the guest's own
/// spawn conditions decide that and a host list that disagrees would offer a menu the guest
/// will not honour.
///
/// The two spawn conditions, at the instruction level:
///   signed in  — `lwz r4, dword_83496AF8` / `lwz r10, dword_83496A70` / `slw r7, r8, r4` /
///                `and r5, r7, r10`, and a zero result skips the Load Game spawn entirely.
///   languages  — `lwz r11, dword_83319934` / `cmplwi cr6, r11, 1` / `ble` past the spawn,
///                so the Language entry exists only for MORE THAN ONE installed language.
///
/// LOAD GAME IS NOT HERE, and that is deliberate. Its condition is signed-in AND at least one
/// save, and the save count comes from `sub_82443308`, which is a live
/// `XamContentCreateEnumerator` — a guest CALL, not a memory read. Everything in this bridge
/// is call-free by design, so the count is left to the caller, which in this port owns
/// storage anyway. Reporting a guessed count would be worse than reporting none.
///
/// Fills 11 words. Returns 1 when the front-end GUI is up, 0 otherwise.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetFrontEndModel(uint32_t* out) {
    if (out == nullptr) {
        return 0u;
    }

    for (int i = 0; i < 11; ++i) {
        out[i] = 0u;
    }

    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0u;
    }

    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0u;
    }

    const auto read32 = [base](uint32_t at) -> uint32_t { return GuestWordAt(base, at); };
    const auto plausible = [](uint32_t address) {
        return address >= 0x10000u && address < 0xC0000000u;
    };

    const uint32_t gui = GuestWordAt(base, refii::guest::Address(0x83496B08u));
    if (!plausible(gui) || read32(gui) != refii::guest::Address(0x820A924Cu)) {
        return 0u;  // the base-only instance the game republishes — no front end here
    }

    const uint32_t title = read32(gui + 180u);
    const uint32_t menu = read32(gui + 184u);
    const uint32_t active = read32(gui + 188u);

    const uint32_t user = GuestWordAt(base, refii::guest::Address(0x83496AF8u));
    const uint32_t signed_mask = GuestWordAt(base, refii::guest::Address(0x83496A70u));
    const bool signed_in = user < 32u && ((1u << user) & signed_mask) != 0u;

    out[0] = signed_in ? 1u : 0u;
    out[1] = user;
    out[2] = GuestWordAt(base, refii::guest::Address(0x83319934u));  // installed language count; > 1 spawns "Language"
    out[3] = GuestWordAt(base, refii::guest::Address(0x83319938u));  // current language index

    // The "new downloadable content" glyph: shown when the flag is set and the available
    // count differs from the count already seen.
    const uint32_t available = GuestWordAt(base, refii::guest::Address(0x83496B20u));
    const uint32_t seen = GuestWordAt(base, refii::guest::Address(0x83496B24u));
    out[4] = (GuestByteAt(base, refii::guest::Address(0x8331963Eu)) != 0u && (int32_t)available > 0 && available != seen) ? 1u : 0u;

    // WHICH SCREEN, by pointer identity. There is no title state that means "the menu is up" —
    // state 11 is consumed and reset to 0 in the same update, so reading it that way reports
    // the handover as never having happened.
    out[5] = (plausible(menu) && active == menu) ? 1u : 0u;
    out[6] = plausible(menu) ? read32(menu + 24u) : 0u;
    out[7] = plausible(title) ? read32(title + 24u) : 0u;
    out[8] = plausible(title) ? GuestByteAt(base, title + refii::guest::FrontEndTitleField(80u)) : 0u;  // the CAN_PRESS_A gate

    // The Load Game card cursor. NOT the menu highlight — it moves only on Left/Right and only
    // in menu state 5, and it indexes the save-card vector at menu+84.
    out[9] = plausible(menu) ? read32(menu + refii::guest::FrontEndMenuField(72u)) : 0u;

    // HOW MANY SAVES THE GUEST HAS ENUMERATED, from the same vector its own "Load Game"
    // branch tests before deciding whether to offer one:
    //
    //     826e03d0  lwz    r11, 8(r28)     ; end        (screen+88)
    //     826e03d8  lwz    r10, 4(r28)     ; begin      (screen+84)
    //     826e03dc  subf   r9, r10, r11
    //     826e03e0  srawi. r8, r9, 2       ; / 4 = count
    //     826e03e4  beq    -> "no save games"
    //
    // A std::vector of 4-byte entries, so the count is the byte span over 4. This is a stated
    // value read with no call, which a host-side guess at storage cannot be.
    //
    // CAVEAT, and it is why this is named "enumerated" rather than "saves": the guest fills
    // this vector when it enumerates, which it does on its own schedule. A zero here means
    // "the guest has not told us about any", NOT "there are none on the device" — the guest
    // decides that with a live XamContentCreateEnumerator, which is a call and not a read.
    uint32_t enumerated = 0;
    if (plausible(menu)) {
        const uint32_t begin = read32(menu + refii::guest::FrontEndMenuField(84u));
        const uint32_t end = read32(menu + refii::guest::FrontEndMenuField(88u));
        if (end >= begin && (end - begin) < 0x10000u) {
            enumerated = (end - begin) / 4u;
        }
    }
    out[10] = enumerated;

    return 1u;
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetSaveCards(uint32_t* out_cursor, uint32_t* out_base_slot,
                               char* text, uint32_t capacity) {
    if (out_cursor != nullptr) {
        *out_cursor = 0u;
    }
    if (out_base_slot != nullptr) {
        *out_base_slot = 0u;
    }
    if (text != nullptr && capacity > 0) {
        text[0] = '\0';
    }

    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0u;
    }

    const uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0u;
    }

    const auto read32 = [base](uint32_t at) -> uint32_t { return GuestWordAt(base, at); };
    const auto plausible = [](uint32_t address) {
        return address >= 0x10000u && address < 0xC0000000u && (address & 3u) == 0u;
    };

    const uint32_t gui = read32(refii::guest::Address(0x83496B08u));
    if (!plausible(gui) || read32(gui) != refii::guest::Address(0x820A924Cu)) {
        return 0u;  // the base-only instance the game republishes — no front end here
    }

    const uint32_t screen = read32(gui + 184u);
    if (!plausible(screen)) {
        return 0u;
    }

    const uint32_t files_begin = read32(screen + refii::guest::FrontEndMenuField(84u));
    const uint32_t files_end = read32(screen + refii::guest::FrontEndMenuField(88u));
    if (!plausible(files_begin) || files_end < files_begin ||
        (files_end - files_begin) >= 0x10000u) {
        return 0u;
    }

    const uint32_t count = (files_end - files_begin) / 4u;
    if (count == 0u) {
        return 0u;
    }

    if (out_cursor != nullptr) {
        *out_cursor = read32(screen + refii::guest::FrontEndMenuField(72u));
    }
    if (out_base_slot != nullptr) {
        *out_base_slot = read32(screen + refii::guest::FrontEndMenuField(76u));
    }

    if (text == nullptr || capacity == 0u) {
        return count;
    }

    // The description container's OWN bound, not the file count's. They agree by construction
    // — see the remarks — and disagreeing means the enumeration is half-done, which is a state
    // a host polling every frame will genuinely observe.
    const uint32_t text_begin = read32(screen + refii::guest::FrontEndMenuField(132u));
    const uint32_t text_end = read32(screen + refii::guest::FrontEndMenuField(136u));
    const uint32_t described =
        (plausible(text_begin) && text_end >= text_begin && (text_end - text_begin) < 0x10000u)
            ? (text_end - text_begin) / 4u
            : 0u;

    // ONE ENCODER, shared with the HUD text reader — see `write_guest_wide_string`. A card whose
    // text is not there yet still gets an entry, so the index a caller hands back to `LoadSave`
    // stays the guest's own rather than shifting under a missing description.
    uint32_t written = 0;
    for (uint32_t i = 0; i < count; ++i) {
        written += write_guest_wide_string(
            base, i < described ? text_begin + (i * 4u) : 0u, text + written,
            capacity > written ? capacity - written : 0u);
    }

    return count;
}

/// The load fan's save FILE names, in card order — the `szFileName` vector at the front-end
/// screen's +84/+88 (stride 4, each a string handle), the same container `LoadSave:N` indexes to
/// commit a load. NUL-separated UTF-8 into `text`; returns the count, 0 when the front end is
/// down or the list is not up. One name per card, empty where a handle does not read, so the
/// index stays the guest's own. ABI 218.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetSaveCardNames(char* text, uint32_t capacity) {
    if (text != nullptr && capacity > 0) {
        text[0] = '\0';
    }

    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0u;
    }

    const uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0u;
    }

    const auto read32 = [base](uint32_t at) -> uint32_t { return GuestWordAt(base, at); };
    const auto plausible = [](uint32_t address) {
        return address >= 0x10000u && address < 0xC0000000u && (address & 3u) == 0u;
    };

    const uint32_t gui = read32(refii::guest::Address(0x83496B08u));
    if (!plausible(gui) || read32(gui) != refii::guest::Address(0x820A924Cu)) {
        return 0u;
    }

    const uint32_t screen = read32(gui + 184u);
    if (!plausible(screen)) {
        return 0u;
    }

    const uint32_t files_begin = read32(screen + refii::guest::FrontEndMenuField(84u));
    const uint32_t files_end = read32(screen + refii::guest::FrontEndMenuField(88u));
    if (!plausible(files_begin) || files_end < files_begin ||
        (files_end - files_begin) >= 0x10000u) {
        return 0u;
    }

    const uint32_t count = (files_end - files_begin) / 4u;
    uint32_t written = 0;
    for (uint32_t i = 0; i < count; ++i) {
        const std::string name = ReadGuestString(base, files_begin + (i * 4u));
        if (text == nullptr || capacity == 0u) {
            continue;
        }
        const uint32_t room = capacity - written;
        if (room < 2u) {
            break;
        }
        const uint32_t take = static_cast<uint32_t>(std::min<std::size_t>(name.size(), room - 1u));
        std::memcpy(text + written, name.data(), take);
        written += take;
        text[written++] = '\0';
    }

    return count;
}


/// Whether the GUI the guest has published is the FRONT END's construction: `dword_83496B08`
/// holding an object whose vtable is 0x820A924C (`sub_82378230`, the class whose slots include
/// the GUI pump at 0x82379170), not the base-only instance `Game_InitDatabases` builds. Only
/// then do RefiiHostGetFrontEnd's screen fields mean anything.
REFII_HOST_ABI_EXPORT int RefiiHostFrontEndGuiIsUp(void) {
    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0;
    }

    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0;
    }

    const uint32_t gui = GuestWordAt(base, refii::guest::Address(0x83496B08u));
    if (gui < 0x10000u || gui >= 0xC0000000u) {
        return 0;
    }

    return refii::guest::ToTu1(GuestWordAt(base, gui)) == 0x820A924Cu ? 1 : 0;
}

/// The live state of the guest's front end, for Godot to mirror.
///
/// Walks the one global the whole front end hangs off — `0x83496B08`, published by the
/// GUI base ctor at 0x8237132C — down to the screen the guest currently has active:
///
///     GUI+180 startup/title screen   (96 B,  vtable 0x820D09C4)
///     GUI+184 main menu              (232 B, vtable 0x820D0934)
///     GUI+188 THE ACTIVE ONE         (set at 0x8237834C, switched by sub_82379488)
///
/// `screen+24` is the screen's own state int. For the title screen the proven values are
/// 9 legal sequence, 0 idle (this is where "press A" lives), 8 attract video, 10 start
/// sequence playing, 11 hand over to the main menu, 12 dialog. `startup+80` is the flag
/// the "CAN_PRESS_A" presentation event sets at 0x826E2E38 — A is IGNORED until it is 1
/// (`if (a2 == 36 && *(BYTE*)(a1+80))` at 0x826E3078). `menu+72` is the selected index.
///
/// Reading rather than driving, deliberately: the guest owns this state machine. Godot
/// needs to know which screen is up and which item is highlighted so it can draw them.
///
/// Also reports the active screen's SCENE SLIDE, which is what actually decides what the
/// front end looks like. Its Lua navigates with `goToSlide(SCENE, n)` over
/// `{PressStart=1, Title=2, NewGame=3, LoadGame=4, Option=5, Multiplayer=6, Debug=7}`,
/// and `frontendmainmenu.bgf` carries exactly seven slides on its root — one page each.
/// Without it a host draws every page at once.
///
/// The slide lives in the element itself: gameplan GoToSlide (`sub_82BB5760`) stores the
/// index to `element+43` at 0x82BB5860, and the getter (`sub_82BB5990`) reads that same
/// byte back at 0x82BB59AC. The chain to the root element is
/// `screen+20` (CPresentation, vtable 0x82006D48) -> `+492` (element manager, its vtable
/// slot +68 is literally `return *(u32*)(mgr+8)`) -> the root.
///
/// Fills TEN words: gui, active screen, which (0 none / 1 title / 2 menu), state,
/// press-A-armed, cursor, scene slide, slide count, the ACTIVE SCREEN'S VTABLE, and THE
/// GUI OBJECT'S OWN VTABLE.
///
/// The GUI's vtable is not belt and braces — it is the only thing that says whether these
/// fields mean anything. `dword_83496B08` has TWO writers, both through the same base ctor
/// `sub_823710A8` (the store is at 0x8237132C):
///
///   - `sub_82378230`, the front-end GUI, whose derived part holds +180 title,
///     +184 menu, +188 active;
///   - `Game_InitDatabases` (0x82310FF0), which builds a BASE-ONLY instance. The base ctor
///     initialises to +172 and no further, so +180/+184/+188 on that object are not screen
///     pointers at all.
///
/// Reading the second as though it were the first reports "the front end went nowhere" for a
/// game that has started, so the caller must check the vtable before believing `which`.
///
/// Returns 1 when the GUI exists.
REFII_HOST_ABI_EXPORT int RefiiHostGetFrontEnd(uint32_t* out) {
    if (out == nullptr) {
        return 0;
    }

    for (int i = 0; i < 10; ++i) {
        out[i] = 0;
    }

    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0;
    }

    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0;
    }

    // The guest is big-endian; every pointer and int below needs the swap.
    auto read32 = [base](uint32_t address) -> uint32_t { return GuestWordAt(base, address); };

    // A guest pointer, not an offset into anything of ours — sanity-check it before
    // chasing it, or a half-built GUI walks us into unmapped memory.
    auto plausible = [](uint32_t pointer) {
        return pointer >= 0x10000u && pointer < 0xC0000000u;
    };

    const uint32_t gui = GuestWordAt(base, refii::guest::Address(0x83496B08u));
    if (!plausible(gui)) {
        return 0;
    }

    out[0] = gui;
    out[9] = read32(gui);  // the GUI object's vtable — which of the two kinds this is
    if (out[9] != refii::guest::Address(0x820A924Cu)) {
        return 1;
    }

    const uint32_t startup = read32(gui + 180u);
    const uint32_t menu = read32(gui + 184u);
    const uint32_t active = read32(gui + 188u);
    if (!plausible(active)) {
        return 1;
    }

    out[1] = active;
    out[2] = active == startup ? 1u : (active == menu ? 2u : 0u);
    out[3] = read32(active + 24u);
    out[8] = read32(active);  // the screen's vtable — its identity

    if (plausible(startup)) {
        out[4] = GuestByteAt(base, startup + refii::guest::FrontEndTitleField(80u));
    }
    if (plausible(menu)) {
        out[5] = read32(menu + refii::guest::FrontEndMenuField(72u));
    }

    // The scene slide, down the presentation's own element tree.
    const uint32_t presentation = read32(active + 20u);
    if (plausible(presentation)) {
        const uint32_t root = read32(presentation + 492u + 8u);
        if (plausible(root)) {
            out[6] = GuestByteAt(base, root + 43u);  // current slide
            out[7] = GuestByteAt(base, root + 42u);  // how many it has, for a sanity check
        }
    }

    return 1;
}

///
/// Fills SIX words:
///
///   0,1  `gui+0x104` and `gui+0x10C` — the two refcounted cells the front-end Init builds from
///        the precomputed name hashes at 0x823787B8 and 0x82378868. Both NULL means Init never
///        ran: the constructor zeroes them (0x82378384 / 0x82378394) and only Init writes them.
///   2,3  each cell's `+8`, the gate at 0x8237919C/0x823791AC — a BOOLEAN mip-residency
///        predicate published by the streaming job `sub_82A67188`, not a resource pointer.
///        Either one zero and `sub_82379170` returns at 0x8237947C, discarding the whole
///        front-end frame. A missing file still passes (the 16x16 placeholder stores mip 0),
///        so zero means the streaming job is not being serviced, not that a texture is absent.
///   4    the title's presentation pointer (`title+20`), 0 before the `.bgf` is built.
///   5    1 when the title's last-input stamp at `title+72` has ever been written; the ctor
///        leaves it 0.0, so 0 means the screen is at its CONSTRUCTED state, not idle.
///
/// Returns 1 when the front-end GUI exists.
REFII_HOST_ABI_EXPORT int RefiiHostGetFrontEndInit(uint32_t* out) {
    if (out == nullptr) {
        return 0;
    }

    for (int i = 0; i < 6; ++i) {
        out[i] = 0;
    }

    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0;
    }

    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0;
    }

    const auto plausible = [](uint32_t pointer) {
        return pointer >= 0x10000u && pointer < 0xC0000000u;
    };

    const uint32_t gui = GuestWordAt(base, refii::guest::Address(0x83496B08u));
    if (!plausible(gui) || GuestWordAt(base, gui) != refii::guest::Address(0x820A924Cu)) {
        return 0;
    }

    const uint32_t cell_logo = GuestWordAt(base, gui + 0x104u);
    const uint32_t cell_button = GuestWordAt(base, gui + 0x10Cu);
    out[0] = cell_logo;
    out[1] = cell_button;
    if (plausible(cell_logo)) {
        out[2] = GuestWordAt(base, cell_logo + 8u);
    }
    if (plausible(cell_button)) {
        out[3] = GuestWordAt(base, cell_button + 8u);
    }

    const uint32_t title = GuestWordAt(base, gui + 180u);
    if (plausible(title) && GuestWordAt(base, title) == refii::guest::Address(0x820D09C4u)) {
        out[4] = GuestWordAt(base, title + 20u);
        out[5] = GuestWord64At(base, title + refii::guest::FrontEndTitleField(72u)) != 0u ? 1u : 0u;
    }

    return 1;
}

}  // extern "C"
