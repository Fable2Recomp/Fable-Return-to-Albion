#include "fable2_bridge_internal.h"

using namespace refii::hostcore;
using namespace refii::fable2::bridge;

namespace {


/// One NARROW LHString out of the guest, as NUL-terminated UTF-8.
///
/// The member at the offset is a `Rep*`, not the Rep — four bytes, not eight — so the two
/// consecutive strings at `+268` and `+272` do NOT overlap, which is worth stating because
/// assuming an inline 8-byte Rep makes them look as though they must. `Rep+0` is the character
/// data and `Rep+4` its length; `sub_821F0240` keeps the refcount at `Rep+12`.
///
/// Returns the number of bytes written INCLUDING the terminator, so a caller can pack several
/// strings back to back.
static uint32_t write_guest_narrow_string(const uint8_t* base, uint32_t at, char* out,
                                          uint32_t capacity) {
    if (out == nullptr || capacity == 0u) {
        return 0u;
    }

    const auto read32 = [base](uint32_t address) -> uint32_t { return GuestWordAt(base, address); };
    const auto plausible = [](uint32_t address) {
        return address >= 0x10000u && address < 0xC0000000u && (address & 3u) == 0u;
    };

    out[0] = '\0';
    if (at == 0u) {
        return 1u;
    }

    const uint32_t rep = read32(at);
    if (!plausible(rep)) {
        return 1u;
    }

    const uint32_t chars = read32(rep);
    const uint32_t length = read32(rep + 4u);
    if (!plausible(chars) || length == 0u || length >= 512u) {
        return 1u;
    }

    uint32_t written = 0;
    for (uint32_t i = 0; i < length && written + 1u < capacity; ++i) {
        const char c = static_cast<char>(GuestByteAt(base, chars + i));
        if (c == '\0') {
            break;
        }
        out[written++] = c;
    }

    out[written] = '\0';
    return written + 1u;
}

/// THE LOADING SCREEN OBJECT — and the one global that has to be right to reach it.
///
/// THE ROOT IS NOT `0x83496B08`. That global is the FRONT END's, and reading the loading screen
/// through it is how three of this file's four loading-screen readers came to return other
/// people's memory. The guest's own frame driver `sub_82388380` picks its root from a
/// three-deep fallback chain, verified instruction for instruction at 0x823885FC-0x82388644:
///
///     823885fc  lis    r11, dword_83496AB8@ha
///     8238860c  lwz    r11, dword_83496AB8@l(r11)   ; first choice
///     82388614  bne    cr6, loc_82388638            ; non-null wins
///     8238861c  lwz    r11, dword_83496AC0@l(r11)   ; else this
///     82388624  bne    cr6, loc_82388638
///     8238862c  lwz    r11, dword_8335C4C4@l(r11)   ; else this
///     82388634  beq    cr6, loc_82388648            ; all null: no loading screen at all
///     82388638  lwz    r11, 8(r11)                  ; owner   = *(app + 8)
///     82388640  lwz    r3,  0x24(r11)               ; manager = *(owner + 36)
///
/// and then `sub_82361AF8` takes `screen = *(manager + 4)`.
///
/// THE SYMPTOM THIS EXPLAINS, and why it was so easy to misread as bad offsets. The art reader
/// went through `RefiiHostGetLoadingScreen`, which already used the right roots; the tip and
/// layout readers used the front end's. Both landed on a 400-byte block, so both looked like
/// they were working — the art path, the type and the fade all read back correctly from the
/// real object, while the tip index and the list count came off a DIFFERENT, freed one and read
/// as rising floats around 3.3. Every offset involved was correct. Only the base was wrong.
///
/// One resolver now, so the four readers cannot drift apart again. Returns 0 when there is no
/// screen up, which is an ordinary state rather than a failure.
static uint32_t loading_screen_object(const uint8_t* base) {
    const auto read32 = [base](uint32_t at) -> uint32_t { return GuestWordAt(base, at); };
    const auto plausible = [](uint32_t address) {
        return address >= 0x10000u && address < 0xC0000000u && (address & 3u) == 0u;
    };

    for (uint32_t root : {refii::guest::Address(0x83496AB8u), refii::guest::Address(0x83496AC0u), refii::guest::Address(0x8335C4C4u)}) {
        const uint32_t app = read32(root);
        if (!plausible(app)) {
            continue;
        }

        const uint32_t owner = read32(app + 8u);
        if (!plausible(owner)) {
            continue;
        }

        const uint32_t manager = read32(owner + 36u);
        if (!plausible(manager)) {
            continue;
        }

        // 0 here is "no loading screen", not "wrong pointer" — `sub_82361458` clears it on
        // teardown. Keep looking rather than reporting the first root's silence as the answer.
        const uint32_t screen = read32(manager + 4u);
        if (plausible(screen)) {
            return screen;
        }
    }

    return 0;
}


}  // namespace

extern "C" {


/// The LOADING SCREEN's take-down handshake — the guest thread's one unbounded wait.
///
/// `sub_82361458` tears the loading screen down by asking for it and then blocking forever:
///
///     823614EC  stfs f0, 0xAC(r8)    ; obj+172 = 1.0f   fade
///     823614F0  stb  r10, 0xB0(r8)   ; obj+176 = 1      shutdown REQUESTED
///     823614FC  bl   RtlLeaveCriticalSection
///     82361528  li   r4, -1          ; INFINITE
///     8236152C  lwz  r3, 0xB4(r11)   ; obj+180 = the event
///     82361530  bl   sub_821969C8    ; WaitForSingleObjectEx(h, INFINITE, FALSE)
///
/// The only thing that ever signals that event is `sub_8235E5A0`, and only after the fade
/// counts 1.0 down to ~0 at 1/15 per tick — FIFTEEN ticks. Those ticks come from
/// `sub_82388380` on the guest's "3D Engine" thread, which ticks the loading screen and
/// then PRESENTS. With the renderer off and the guest never presenting, that loop does not
/// run, the fade never moves, the event is never set, and the game thread waits forever
/// with no log line and no error.
///
/// So this reports the handshake itself: fade, "shutdown requested", and the "done" latch
/// (obj+177) that `sub_8235E5A0` sets alongside the signal. A fade pinned at 1.0 with
/// requested=1 and done=0 IS the stall, stated by the guest's own fields.
///
/// Chain: `dword_83496AB8` -> +8 (the shared context) -> +36 (the manager) -> +4 (the
/// 400-byte screen, 0 when none). Fills manager, screen, fade, requested, done. Returns 1
/// when a screen object exists.
REFII_HOST_ABI_EXPORT int RefiiHostGetLoadingScreen(uint32_t* out_manager, uint32_t* out_screen, float* out_fade,
                              uint32_t* out_requested, uint32_t* out_done) {
    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0;
    }

    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0;
    }

    const auto read32 = [base](uint32_t at) { return GuestWordAt(base, at); };

    const auto read_float = [&read32](uint32_t at) {
        const uint32_t raw = read32(at);
        float value = 0.0f;
        std::memcpy(&value, &raw, sizeof(value));
        return value;
    };

    const auto plausible = [](uint32_t pointer) {
        return pointer >= 0x10000u && pointer < 0xC0000000u && (pointer & 3u) == 0u;
    };

    // The same priority the guest's own render loop uses at 0x8238860C: the game mode
    // first, then the front-end mode. Both carry the SAME context at +8, so the manager is
    // one object either way — but reading whichever is live avoids a null during the swap.
    uint32_t context = 0;
    // THREE ROOTS, NOT TWO — `sub_82388380` falls through 0x83496AB8, then 0x83496AC0, then
    // 0x8335C4C4 at 0x8238862C, and only gives up when all three are null.
    for (uint32_t mode_global : {refii::guest::Address(0x83496AB8u), refii::guest::Address(0x83496AC0u), refii::guest::Address(0x8335C4C4u)}) {
        const uint32_t mode = read32(mode_global);
        if (!plausible(mode)) {
            continue;
        }

        const uint32_t candidate = read32(mode + 8u);
        if (plausible(candidate)) {
            context = candidate;
            break;
        }
    }

    if (context == 0) {
        return 0;
    }

    const uint32_t manager = read32(context + 36u);
    if (!plausible(manager)) {
        return 0;
    }

    if (out_manager != nullptr) *out_manager = manager;

    // manager+4 is 0 when no loading screen exists. That is not a failure — it is the
    // answer "there is no screen to be waiting on".
    const uint32_t screen = read32(manager + 4u);
    if (out_screen != nullptr) *out_screen = screen;
    if (!plausible(screen)) {
        return 0;
    }

    if (out_fade != nullptr) *out_fade = read_float(screen + 172u);
    if (out_requested != nullptr) *out_requested = GuestByteAt(base, screen + 176u);
    if (out_done != nullptr) *out_done = GuestByteAt(base, screen + 177u);
    return 1;
}

/// WHICH loading screen the guest picked, so a host can draw the art the guest chose.
///
/// THE LOADING SCREEN IS NOT GAMEFACE. `sub_8235F108` submits its elements as direct textured
/// quads through `Render_GpuAccessLock_Enter` → `sub_821E1F40`; nothing in the module
/// (0x8235C000..0x82362000) touches a presentation. So there is no screen to mirror element by
/// element — the host draws the same textures itself, which is what makes this export the whole
/// interface rather than a hint.
///
/// TYPE is `*(u32*)(screen + 304)`, verified in `sub_8235F2F8`'s own switch at 0x8235F328. It
/// selects the art: 6 childhood, 7/8 saving, 9 loading, 0xA quitting, 0xB pubgames, 0xC
/// keystone, 0xD magedice, 0xE wizardstower; 1 is the gendered childhood pair chosen from
/// `g_StartHeroCreatureName`; 0/2/3/4/5 derive it from the destination region.
///
/// NAME is `screen + 272`, and it is an **LHString HANDLE, not a character buffer** — every
/// writer is `sub_822651A0(a1 + 272, <LHString>)`. So it needs TWO dereferences: the word at
/// +272 is a body pointer and the body's own first word is the `char*`. Reading it as a buffer,
/// or with one dereference, yields garbage that looks like a plausible string — the same shape
/// of mistake that once had every movie reported as already abandoned.
///
/// Returns 1 when a name was read. The raw pointers are reported too, so a run where the
/// indirection is wrong shows the addresses rather than silently producing an empty name.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetLoadingScreenArt(uint32_t* out_type, uint32_t* out_body, char* name,
                                      uint32_t capacity) {
    if (out_type != nullptr) *out_type = 0;
    if (out_body != nullptr) *out_body = 0;
    if (name != nullptr && capacity > 0) name[0] = '\0';

    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0;
    }

    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0;
    }

    const auto read32 = [base](uint32_t at) { return GuestWordAt(base, at); };

    const auto plausible = [](uint32_t pointer) {
        return pointer >= 0x10000u && pointer < 0xC0000000u && (pointer & 3u) == 0u;
    };

    uint32_t manager = 0;
    uint32_t screen = 0;
    float fade = 0.0f;
    uint32_t requested = 0;
    uint32_t done = 0;
    if (RefiiHostGetLoadingScreen(&manager, &screen, &fade, &requested, &done) == 0) {
        return 0;
    }

    if (out_type != nullptr) *out_type = read32(screen + 304u);

    const uint32_t body = read32(screen + 272u);
    if (out_body != nullptr) *out_body = body;
    if (!plausible(body)) {
        return 0;
    }

    const uint32_t text = read32(body);
    if (!plausible(text) || name == nullptr || capacity == 0) {
        return 0;
    }

    uint32_t i = 0;
    for (; i + 1u < capacity; ++i) {
        const char c = static_cast<char>(GuestByteAt(base, text + i));
        if (c == '\0') {
            break;
        }
        name[i] = c;
    }
    name[i] = '\0';
    return i > 0 ? 1u : 0u;
}


/// EVERYTHING THE LOADING SCREEN DRAWS BESIDES THE PAINTING — the tip, the banner, the spinner.
///
/// The screen is more than its art: the original also puts up a rotating TIP over a panel, a
/// "Loading <level>" banner, an animated spinner and a vignette. None of that is a Gameface
/// presentation, so none of it arrives through the element walk — it has to be read off the
/// screen object directly. Offsets measured from the SCREEN object (`manager+4`).
///
/// THE TIP IS A BABEL TAG, NOT A STRING. `sub_8235E420` resolves the tag GROUP named by
/// `dword_834975C0` (default `"GUI_SCREEN_LOADING_TIPS"`) and pushes every member tag onto the
/// std::list at `+380`; `sub_82360418` then picks entry `+300`, wrapping on the count at `+388`,
/// and advances it every ten seconds. So this returns the tag KEY and the host localises it
/// with its own Babel database — the alternative would be calling the guest's TextManager, and
/// this bridge does not call into the guest.
///
/// List walk: `+380` is the list object, so `+384` is `_Myhead` and `+388` is `_Mysize`. MSVC's
/// node is `{ _Next, _Prev, _Myval }`, hence the first element is `*(*(screen+384))` and the
/// value sits at node+8 — matching `sub_82360418`'s own `v9 = (_DWORD *)*v9` / `v9[2]`.
///
/// Fills SIX words — tip index, tip count, the current tip's tag key, the spinner's frame
/// counter, and the tips/banner enable bytes — and writes the level name then the host-set
/// overlay text as two NUL-separated UTF-8 strings. Returns 1 when a screen object was read.
REFII_HOST_ABI_EXPORT int RefiiHostGetLoadingScreenText(uint32_t* out, char* text, uint32_t capacity) {
    if (out != nullptr) {
        for (int i = 0; i < 6; ++i) {
            out[i] = 0;
        }
    }
    if (text != nullptr && capacity > 0u) {
        text[0] = '\0';
    }

    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0;
    }

    const uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0;
    }

    const auto read32 = [base](uint32_t at) -> uint32_t { return GuestWordAt(base, at); };
    const auto plausible = [](uint32_t address) {
        return address >= 0x10000u && address < 0xC0000000u && (address & 3u) == 0u;
    };

    const uint32_t screen = loading_screen_object(base);
    if (!plausible(screen)) {
        return 0;
    }

    if (out != nullptr) {
        const uint32_t index = read32(screen + 300u);
        const uint32_t count = read32(screen + 388u);

        out[0] = index;
        out[1] = count;
        out[3] = read32(screen + 168u);
        out[4] = GuestByteAt(base, screen + 313u);
        out[5] = GuestByteAt(base, screen + 314u);

        // Walk to the current tip. Bounded by the list's own count as well as by the index, so
        // a torn read cannot send this off the end of the chain.
        const uint32_t head = read32(screen + 384u);
        if (plausible(head) && count > 0u && index < count) {
            uint32_t node = read32(head);
            for (uint32_t step = 0; step < index && plausible(node); ++step) {
                node = read32(node);
            }

            if (plausible(node)) {
                out[2] = read32(node + 8u);
            }
        }
    }

    uint32_t written = 0;
    if (text != nullptr) {
        // THE TWO STRINGS ARE DIFFERENT WIDTHS, and reading either with the other's decoder
        // produces something that looks like a decoding bug rather than an encoding one.
        //
        // `+268` is the level NAME KEY, and it is NARROW — the same string instantiation as the
        // art path at `+272`, which this file already reads a byte at a time and gets right.
        // Reading it as UTF-16 halves its length and returns mojibake or nothing.
        //
        // `+280` is the host-set overlay, and it is WIDE (UTF-16, big-endian). It goes through
        // the other instantiation, `sub_82287C28` — the one Babel and the text manager return —
        // and `sub_82360968` searches it with the wide helpers. Reading it as bytes returns one
        // stray character, which is exactly what it was returning.
        written += write_guest_narrow_string(base, screen + 268u, text, capacity);
        written += write_guest_wide_string(base, screen + 280u, text + written,
                                           capacity > written ? capacity - written : 0u);
    }

    return 1;
}

/// HOW THE LOADING SCREEN LAYS ITS ART OUT — which of the guest's three paths is in force.
///
/// `sub_8235FDC0` does NOT draw the painting one way. It picks between three, and getting this
/// wrong mangles the picture rather than merely offsetting it:
///
///   +310 set  — the "quit without save" black fade: ONE quad (0,0,1280,720), plain 0..1 UVs.
///   +315 set  — a fixed art (`dword_8349AA04`): ONE quad, plain 0..1 UVs on a wide display,
///               or inset to (160,0,1120,720) — a centre crop — on 4:3.
///   otherwise — a normal level load: TWO quads. The 1280x720 painting is packed into a square
///               texture in two pieces and the right-hand 280 columns are stored ROTATED 90
///               degrees, so it must be reassembled:
///                 dest (0,0,1000,720)     u 0..0.9766  v 0..0.7031    straight
///                 dest (1000,0,1280,720)  u 0..0.7031  v 0.7266..1.0  u and v TRANSPOSED
///
/// Reassembling a fixed-art screen as though it were two pieces is exactly as wrong as
/// stretching a two-piece one flat, which is why the host cannot pick a single path and has to
/// be told. Offsets below are measured from the SCREEN object — the pointer at manager+4, the
/// same one `RefiiHostGetLoadingScreen` already returns.
///
/// Fills THREE words: the +315 fixed-art flag, the +310 quit-fade flag, and the +320 4:3 inset
/// flag. Returns 1 when a screen object was there to read.
REFII_HOST_ABI_EXPORT int RefiiHostGetLoadingScreenLayout(uint32_t* out) {
    if (out == nullptr) {
        return 0;
    }

    for (int i = 0; i < 3; ++i) {
        out[i] = 0;
    }

    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0;
    }

    const uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0;
    }

    const auto read32 = [base](uint32_t at) -> uint32_t { return GuestWordAt(base, at); };
    const auto plausible = [](uint32_t address) {
        return address >= 0x10000u && address < 0xC0000000u && (address & 3u) == 0u;
    };

    const uint32_t screen = loading_screen_object(base);
    if (!plausible(screen)) {
        return 0;
    }

    out[0] = GuestByteAt(base, screen + 315u);
    out[1] = GuestByteAt(base, screen + 310u);
    out[2] = GuestByteAt(base, screen + 320u);
    return 1;
}

}  // extern "C"
