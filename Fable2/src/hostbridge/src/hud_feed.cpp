// refii - Fable 2 host bridge HUD meter, pulser, text, spell wheel, and top-box feeds.

#include "fable2_bridge_internal.h"

using namespace refii::hostcore;
using namespace refii::fable2::bridge;

extern "C" int RefiiHostGetAbilitiesMode(void);

namespace {

/// Every live value the in-game HUD's METERS are holding, keyed by the name each is published
/// under.
///
/// THIS IS THE HUD'S WHOLE VALUE CONTRACT, and it is one read. Unlike the front end, the HUD
/// has no script to mirror: `hud.lua` carries no layout tables, no timing constants and — over
/// all 587 shipped chunks — no reader for a single hero stat. Its `g_HUD.State` health and mana
/// numbers are Anark authoring placeholders, each written in one chunk and read in none. What
/// the HUD has instead is a binding authored in `hud.bgf` — an element carries
/// `MeterName = "PlayerHealth"` — and C++ publishes a percentage against FNV-1 of that string
/// every frame. So a host reads the published values and draws whichever elements the FILE says
/// they belong to; nothing here has to know what a name MEANS.
///
/// THE CHAIN, every hop verified in the decompile rather than taken on report:
///
///   G        = *(0x83496B08)
///   GUIMgr   = *(G + 0x20)
///   vector   = *(GUIMgr + 0x20)         ; begin at +28, end at +32, stride 4
///   registry = *(begin + 4)             ; element [1] — the METER registry
///
/// The index is the guest's own: `sub_825E8DE0` bounds-checks the vector for at least two
/// entries and then passes `*(v31 + 4)` to `sub_823FE210` when it writes PlayerHealth
/// (0x825E9074..0x825E90D0). Text and pulsers live at other indices in the same vector and are
/// deliberately NOT read here — a second index taken on inference would be an offset reaching
/// running code without a decompile behind it.
///
/// THE MAP is a plain MSVC `std::_Tree`, and `sub_82375480` (its lower_bound) states the whole
/// layout without ambiguity:
///
///     v3 = *(map + 4);              // _Myhead, the sentinel
///     v4 = v3[1];                   // head+4 = _Parent = the ROOT
///     while ( !*((_BYTE *)v4 + 21) )        // node+21 = _Isnil
///       if ( (unsigned)v4[3] >= *a3 )       // node+12 = the KEY, unsigned
///         { v3 = v4; v4 = (int *)*v4; }     // node+0  = _Left
///       else v4 = (int *)v4[2];             // node+8  = _Right
///
/// and `sub_822A9C60` returns `*(node + 16)` — node+16 is the mapped RECORD. The map object
/// itself sits at `registry+4`, so `*(registry+8)` is `_Myhead`.
///
/// A RECORD IS A VECTOR OF ELEMENTS, not one element: `record+4`/`record+8` are begin/end,
/// stride 4, and the setters walk the whole span (`sub_823FE2D0` at 0x823FE3A8 does
/// `r10 += 4; cmplw r10, *(r3+8); bne`). One name genuinely drives several — "TopBoxY" is on
/// five elements and "CornerY" on eight — so the value is per NAME and the host applies it to
/// every element the file bound to that name.
///
/// THE VALUE IS `element + 0x14`, the CURRENT percent, 0..100. Its two neighbours are what
/// prove the roles: `sub_823FE2D0` writes the clamped target to `+0x1C`, zero to `+0x0C`, and
/// then either `rate = 0` into `+0x18` for an immediate set, or
/// `(target - *(float *)(e + 0x14)) / seconds` into `+0x18` for a tween — reading `+0x14` as
/// the value it is interpolating FROM. Taking `+0x14` rather than `+0x1C` is therefore taking
/// what is on screen now instead of where it is heading, which is what a bar should draw.
///
/// Fills two parallel arrays. Returns the number of meters FOUND, which may exceed
/// `capacity` — a caller that gets a bigger number than it asked for should resize and ask
/// again rather than assume it saw everything. Pass nulls to size the buffers.
/// The GUI's typed element registries, by index into the vector at `*(GUIMgr + 0x20)`.
///
/// NOT INFERRED. `sub_827F0F00` writes each sub-registry at a fixed offset paired with its own
/// vtable constant, and every one of those vtables' slot [3] decompiles to a one-line
/// `sub_8222CED0(a1, "<name>")` returning the `.bgf` attribute it binds on. The full set is
/// [0] ParticleEffect, [1] MeterName, [2] SlideFaderName, [3] SlideFader2Name, [4] PulserName,
/// [5] BoxName, [6] TextName, [7] an inert base instance, [8] TinterName, [9] SlideToggleName,
/// [10] SlideSetName, [11] PrimDescName, [12] ImageName.
///
/// Only the two this file reads are named here — an unused constant for a registry nobody
/// walks would be a claim with no code behind it to keep it honest.
constexpr uint32_t kGuiRegistryMeter = 1u;

constexpr uint32_t kGuiRegistryPulser = 4u;

constexpr uint32_t kGuiRegistryText = 6u;

/// Walks a guest `std::map<uint32, uint32>` into parallel key/value arrays.
///
/// Node layout from `sub_823C5E00` (the HUD script store's `operator[]`): `+0` left, `+4`
/// parent, `+8` right, `+12` KEY, `+16` VALUE, `+21` the `_Isnil` sentinel byte; `map+4` is
/// `_Myhead`, whose `_Parent` is the root. Bounded, explicit stack: this runs on Godot's thread
/// against memory the guest is mutating, so a torn pointer must cost a truncated answer.
///
/// `map_object` is the address of the map ITSELF, not of the container holding it.
static uint32_t walk_guest_u32_map(const uint8_t* base, uint32_t map_object, uint32_t* out_keys,
                                   uint32_t* out_values, uint32_t capacity) {
    const auto read32 = [base](uint32_t at) -> uint32_t { return GuestWordAt(base, at); };
    const auto plausible = [](uint32_t address) {
        return address >= 0x10000u && address < 0xC0000000u;
    };

    if (!plausible(map_object)) {
        return 0u;
    }

    const uint32_t head = read32(map_object + 4u);
    if (!plausible(head)) {
        return 0u;
    }

    const uint32_t root = read32(head + 4u);
    if (!plausible(root)) {
        return 0u;
    }

    constexpr uint32_t kMaxDepth = 64u;
    constexpr uint32_t kMaxNames = 512u;

    uint32_t stack[kMaxDepth];
    uint32_t depth = 0;
    uint32_t found = 0;

    stack[depth++] = root;

    while (depth > 0 && found < kMaxNames) {
        const uint32_t node = stack[--depth];
        if (!plausible(node) || GuestByteAt(base, node + 21u) != 0u) {
            continue;
        }

        if (out_keys != nullptr && out_values != nullptr && found < capacity) {
            out_keys[found] = read32(node + 12u);
            out_values[found] = read32(node + 16u);
        }

        ++found;

        if (depth + 2u <= kMaxDepth) {
            stack[depth++] = read32(node + 0u);
            stack[depth++] = read32(node + 8u);
        }
    }

    return found;
}

/// The HUD SCRIPT STORE — `*(*(0x83496B08 + 0x20) + 108)`, or 0 when the GUI is not up.
///
/// The element registries hold only the C++ publishers' ~20 named meters, nearly all scoped to
/// one screen; only `PlayerHealth`/`PlayerHealthMax` persist through gameplay, edge-triggered
/// (`sub_825E92C8` republishes only `if (*(_DWORD*)(v5+8) != a2)`).
///
/// The rest of `hud.bgf` is driven from the shipped Lua, by name, through four GUI natives
/// (`SetMeterRatioOverTime`, `SetMeterPercentOverTime`, `SetGUIText`, `ToggleElement`) which hash
/// the name at call time. Each caches its value in this store before forwarding it:
///
///     sub_82306928  sub_823C59E0(*(*(0x83496B08 + 32) + 108), Fnv1(name), ratio, time)
///     sub_823C59E0  *(float *)sub_823C5E00(store + 16, &hash) = ratio;     // 0x823c5a90
///     sub_823C5B00  *(_DWORD *)sub_8236A9B0(store + 28, &hash) = textId;   // 0x823c5b94
///
/// The store survives a presentation reload — `sub_823C4A88` serialises these two maps into
/// the save under `"HUDScriptElements"`. Units differ between the routes: the store holds the
/// RATIO (0..1) while `sub_823C59E0` publishes `ratio * 100` into the registry.
static uint32_t hud_script_store(const uint8_t* base) {
    const auto read32 = [base](uint32_t at) -> uint32_t { return GuestWordAt(base, at); };
    const auto plausible = [](uint32_t address) {
        return address >= 0x10000u && address < 0xC0000000u;
    };

    const uint32_t gui = read32(refii::guest::Address(0x83496B08u));
    if (!plausible(gui)) {
        return 0u;
    }

    const uint32_t manager = read32(gui + 0x20u);
    if (!plausible(manager)) {
        return 0u;
    }

    const uint32_t store = read32(manager + 108u);
    return plausible(store) ? store : 0u;
}

/// Walks one of the GUI's typed element registries, calling `visit(nameHash, element)` for the
/// FIRST element registered under each name.
///
/// ONE WALK FOR EVERY REGISTRY, because they are the same structure with different element
/// types behind them — `sub_827F0F00` builds all thirteen from one base whose register/lookup
/// code is shared. Writing the traversal twice is how the meter reader and the text reader
/// would drift apart on the day one of them learned something.
///
/// `index` selects the registry, and the indices are the guest's own, proven by each
/// sub-registry's vtable slot [3] returning its `.bgf` attribute name:
/// **[1] MeterName, [4] PulserName, [6] TextName, [9] SlideToggleName.**
///
/// THE FIRST ELEMENT PER NAME STANDS FOR THE NAME. One hash genuinely drives several elements
/// and every setter writes them all the same value in one loop, so reporting one per name
/// reports what the guest stated; asking per element would be asking which of several identical
/// answers was preferred.
///
/// Fills parallel `out_hashes` / `out_elements` arrays and returns the number of names found,
/// which may exceed `capacity` — a caller that gets a bigger number should resize and ask again
/// rather than assume it saw everything.
///
/// Deliberately NOT a template taking a visitor: this lives inside the file's `extern "C"`
/// block, and a template cannot have C language linkage. Handing back the pairs and letting
/// each reader pull the field it wants costs one small array and keeps the traversal in one
/// place, which is the point.
static uint32_t walk_gui_registry(const uint8_t* base, uint32_t index, uint32_t* out_hashes,
                                  uint32_t* out_elements, uint32_t capacity) {
    const auto read32 = [base](uint32_t at) -> uint32_t { return GuestWordAt(base, at); };
    const auto plausible = [](uint32_t address) {
        return address >= 0x10000u && address < 0xC0000000u;
    };

    const uint32_t gui = read32(refii::guest::Address(0x83496B08u));
    if (!plausible(gui)) {
        return 0u;
    }

    const uint32_t manager = read32(gui + 0x20u);
    if (!plausible(manager)) {
        return 0u;
    }

    const uint32_t vector = read32(manager + 0x20u);
    if (!plausible(vector)) {
        return 0u;
    }

    const uint32_t begin = read32(vector + 28u);
    const uint32_t end = read32(vector + 32u);
    if (!plausible(begin) || end <= begin || (end - begin) > 0x400u) {
        return 0u;
    }

    // The same bound the guest's own writers check before indexing — they `__trap()` on a
    // vector too short for the slot they want, and a host must simply decline instead.
    if (((end - begin) / 4u) <= index) {
        return 0u;
    }

    const uint32_t registry = read32(begin + (index * 4u));
    if (!plausible(registry)) {
        return 0u;
    }

    // The map object is at `registry+4`, so its `_Myhead` is at `registry+8` — which is exactly
    // what `sub_822A9C60` compares a found node against to detect `end()`.
    const uint32_t head = read32(registry + 8u);
    if (!plausible(head)) {
        return 0u;
    }

    const uint32_t root = read32(head + 4u);  // head->_Parent
    if (!plausible(root)) {
        return 0u;
    }

    // AN EXPLICIT STACK, NOT RECURSION. This runs on Godot's thread against memory another
    // thread is mutating, so a torn pointer must cost a truncated answer rather than the
    // process. The depth bound is the same reasoning: a red-black tree of N nodes is at most
    // 2*log2(N+1) deep, so 64 is unreachable for any real registry and a tree that asks for
    // more has been corrupted under us.
    constexpr uint32_t kMaxDepth = 64u;
    constexpr uint32_t kMaxNames = 512u;

    uint32_t stack[kMaxDepth];
    uint32_t depth = 0;
    uint32_t found = 0;

    stack[depth++] = root;

    while (depth > 0 && found < kMaxNames) {
        const uint32_t node = stack[--depth];
        if (!plausible(node) || GuestByteAt(base, node + 21u) != 0u) {
            continue;  // node+21 is _Isnil: the sentinel, or a pointer that cannot be a node
        }

        const uint32_t key = read32(node + 12u);
        const uint32_t record = read32(node + 16u);

        if (plausible(record)) {
            const uint32_t elements = read32(record + 4u);
            const uint32_t elements_end = read32(record + 8u);
            if (plausible(elements) && elements_end > elements) {
                const uint32_t element = read32(elements);
                if (plausible(element)) {
                    if (out_hashes != nullptr && out_elements != nullptr && found < capacity) {
                        out_hashes[found] = key;
                        out_elements[found] = element;
                    }

                    ++found;
                }
            }
        }

        if (depth + 2u <= kMaxDepth) {
            stack[depth++] = read32(node + 0u);  // _Left
            stack[depth++] = read32(node + 8u);  // _Right
        }
    }

    return found;
}

/// The TopBox manager's FRONT record — the box the HUD's `TopBox` group is showing. ABI 115.
///
/// `mgr = *(*(GUI+32)+88)`; `sub_8230D4F0`: channels are a vector at `mgr+8..+12` of Channel*,
/// each channel's records at `+4..+8` of Record*, and the front is the LAST non-null record of
/// the FIRST non-empty channel. Record (32 bytes, filled by `sub_823033D0` at 0x82303640–a4):
/// +0 FNV1(name), +4 title tag hash, +12 remaining ms as a FLOAT (`stfs` at 0x8230b5ac),
/// +16 ShowA, +17 IsHoldA, +24 ShowY, +25 IsHoldY. Records enter through Lua natives AND
/// natively (the quest objective, `sub_8251D818`), which is why the host reads the manager
/// rather than its own copy of the calls.
///
/// HOW A RECORD ENDS — the vector is the end condition; there is no done flag:
///   - lifetime: the HUD tick `sub_822BD220` → `sub_822CD618` → `sub_822CD6F0` walks every
///     channel, `*(float*)(rec+12) -= dt` (0x822cd74c) and at `<= 0` frees and ERASES the
///     record in that tick (0x822cd754–0x822cd79c). A record pushed with `+12 <= 0` is skipped
///     at 0x822cd74c and never expires: `DisplayInfoBoxParams` stores LifeTime×1000 with the
///     default −1.0 (0x82303618), the quest objective 20000.0 (0x8251d76c), the will name 0.0.
///     The countdown pauses while the GameFlow top state's kind is 1, 2 or 8 (0x822cd694).
///   - by name: `GUI.RemoveDisplayBox` → `sub_826B9AA8` → `sub_8230D0C0(mgr, Fnv1(name))` →
///     `sub_8230C130` erases every record with that hash (memmove at 0x8230c1a8).
///   - a completed hold (`sub_8230D2E0` meter ≥ 1.0 → `sub_8230D548`) posts message 34/101
///     (0x8230d61c) and does NOT touch the record; the script removes it.
/// So "present" below is exactly what the guest shows, and no host-side timer belongs here.
///
/// words: [0] present, [1] title hash, [2] showA, [3] holdA, [4] showY, [5] holdY, [6] channel,
/// [7] name hash, [8] remaining ms as int (the float truncated; <= 0 never expires). Returns 9,
/// or 0 with no manager.
/// The TopBox manager's FRONT record (`sub_8230D4F0`): the last record of the lowest-index
/// non-empty channel. Returns 0 with `channel` untouched when the manager is not up; sets
/// `manager_found` so a caller can tell "no manager" from "no record".
static uint32_t TopBoxFrontRecord(const uint8_t* base, uint32_t& channel, bool& manager_found) {
    const auto plausible = [](uint32_t at) { return at >= 0x10000u && at < 0xC0000000u; };
    manager_found = false;
    const uint32_t gui = GuestWordAt(base, refii::guest::Address(0x83496B08u));
    const uint32_t hud = plausible(gui) ? GuestWordAt(base, gui + 32u) : 0u;
    const uint32_t manager = plausible(hud) ? GuestWordAt(base, hud + 88u) : 0u;
    if (!plausible(manager)) {
        return 0u;
    }
    manager_found = true;

    // HIDDEN BY A SCRIPT: `GUI.SetTopBoxHidden` (`sub_82304C30` → `sub_8230C7A8`) writes
    // `mgr+0`, and `mgr+1` hides it the same way — the guest ORs the two. Hidden, it fades the
    // `TopBox` group out and KEEPS the records, so a front record alone does not mean shown.
    if (GuestByteAt(base, manager) != 0u || GuestByteAt(base, manager + 1u) != 0u) {
        return 0u;
    }

    const uint32_t channels_begin = GuestWordAt(base, manager + 8u);
    const uint32_t channels_end = GuestWordAt(base, manager + 12u);
    if (!plausible(channels_begin) || channels_end < channels_begin ||
        (channels_end - channels_begin) > 16u * 4u) {
        return 0u;
    }

    channel = 0u;
    for (uint32_t at = channels_begin; at < channels_end; at += 4u, ++channel) {
        const uint32_t list = GuestWordAt(base, at);
        if (!plausible(list)) {
            continue;
        }

        const uint32_t begin = GuestWordAt(base, list + 4u);
        const uint32_t end = GuestWordAt(base, list + 8u);
        if (!plausible(begin) || end <= begin || ((end - begin) & ~3u) == 0u) {
            continue;
        }

        const uint32_t last = GuestWordAt(base, end - 4u);
        if (plausible(last)) {
            return last;
        }
    }

    return 0u;
}

/// The spell-assignment widget's cursor and lists, as the guest keeps them: row +176, max row
/// +412, per-row count +180+4r, per-row cell +200+4r, per-row list +220+32r+4c. The same
/// 420-byte controller serves the quick wheel and the abilities blade (`sub_826B4358`).
/// 53 words out: widget, row, max row, 5 counts, 5 cells, 5x8 lists. 0 when the widget is not
/// plausible.
int ReadSpellWidget(const uint8_t* base, uint32_t widget, uint32_t* out) {
    constexpr uint32_t kRows = 5u;
    constexpr uint32_t kCells = 8u;
    const auto read32 = [base](uint32_t at) -> uint32_t { return GuestWordAt(base, at); };
    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };
    if (!plausible(widget)) {
        return 0;
    }

    const uint32_t row = read32(widget + 176u);
    const int32_t max_row = static_cast<int32_t>(read32(widget + 412u));
    if (row >= kRows || max_row < -1 || max_row >= static_cast<int32_t>(kRows)) {
        return 0;
    }

    out[0] = widget;
    out[1] = row;
    out[2] = static_cast<uint32_t>(max_row);
    for (uint32_t r = 0; r < kRows; ++r) {
        const uint32_t count = read32(widget + 180u + (4u * r));
        const uint32_t cell = read32(widget + 200u + (4u * r));
        out[3u + r] = count <= kCells ? count : 0u;
        out[8u + r] = cell < kCells ? cell : 0u;
        for (uint32_t c = 0; c < out[3u + r]; ++c) {
            out[13u + (kCells * r) + c] = read32(widget + 220u + (32u * r) + (4u * c));
        }
    }

    return 1;
}

}  // namespace

extern "C" {

/// THE PAUSE MINIMAP'S QUEST MARKERS, as the guest states them: each marker the pass
/// `sub_826A3150` (disc `sub_8240F508`) hands its placer `sub_826A3FD8` (disc `sub_82410390`) —
/// gui_pause_hooks.cpp. `out_hashes[i]` is the token, 0 `Quest`, 1 `QuestExit`, 2 `QuestGiver`
/// (`Foreground.ReusableTokens.<name>`); `out_values` takes 10 floats per marker, the world point
/// x, y, z then seven zeros. The table empties as each open's pass begins. Returns how many.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetMapMarkers(uint32_t* out_hashes,
                                                      float* out_values,
                                                      uint32_t cap) {
    if (out_hashes == nullptr || out_values == nullptr || cap == 0) {
        return 0;
    }
    uint32_t tokens[16] = {};
    float world[16 * 3] = {};
    const uint32_t count = refii::vfs::PauseMarkers(tokens, world, cap < 16u ? cap : 16u);
    for (uint32_t i = 0; i < count; ++i) {
        out_hashes[i] = tokens[i];
        float* record = out_values + (i * 10u);
        for (uint32_t lane = 0; lane < 10u; ++lane) {
            record[lane] = lane < 3u ? world[(i * 3u) + lane] : 0.0f;
        }
    }
    return count;
}

/// (`t += (1/15)/duration`, clamped; `dbl_83319660` is 15.0), and `CmdLevelChange_Update` /
/// `CmdLoadSaveGame_Update` both block on it, so writing `t` here would hang a level change.
///
/// The object is `*( *(0x83496B08) + 0x40 )` — TWO dereferences; one reads a different global:
///
///     82305ac4  lwz  r11, dword_83496B08@l(r11)   ; *(0x83496B08)
///     82305ac8  lwz  r3,  0x40(r11)               ; + 0x40
///     82305acc  stb  r10, 0x2C(r3)
///
/// It is not a pure fade manager — `+0x10`/`+0x14` are death-screen state and `+0x18..0x20`
/// the headline text. The colour is a lerp of two byte quads stored `[b, g, r, a]`, not RGBA:
/// `sub_822C7970` computes `out[i] = src[8+i] + t*(dst[12+i] - src[8+i])` truncated to bytes,
/// and the draw reassembles it as `(c[2], c[1], c[0], c[3]) / 255`; the truncation is
/// reproduced. `FadeScreenIn` targets `byte_83497BF4` = `00 00 00 00`, so "faded in" is
/// alpha zero.
///
/// <paramref name="out_rgba"/> takes four floats 0..1 in **RGBA** order (already unswizzled).
/// <paramref name="out_progress"/> takes `t`, <paramref name="out_locked"/> the lock at `+0x21`
/// that `LockScreenFade` writes and that `CmdLevelChange_Update` uses as its escape hatch.
///
/// Returns the fade object's address, or 0 before the GUI object exists.
}  // extern "C"

namespace refii::fable2::bridge {

uint32_t Fable2GetScreenFade(float* out_rgba, float* out_progress, uint32_t* out_locked) {
    if (out_rgba != nullptr) {
        out_rgba[0] = 0.0f;
        out_rgba[1] = 0.0f;
        out_rgba[2] = 0.0f;
        out_rgba[3] = 0.0f;
    }
    if (out_progress != nullptr) {
        *out_progress = 0.0f;
    }
    if (out_locked != nullptr) {
        *out_locked = 0u;
    }

    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0;
    }

    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0;
    }

    auto plausible = [](uint32_t pointer) {
        return pointer >= 0x10000u && pointer < 0xC0000000u;
    };

    const uint32_t owner = GuestWordAt(base, refii::guest::Address(0x83496B08u));
    if (!plausible(owner)) {
        return 0;
    }

    const uint32_t fade = GuestWordAt(base, owner + 0x40u);
    if (!plausible(fade)) {
        return 0;
    }

    const uint32_t bits = GuestWordAt(base, fade);
    float t = 0.0f;
    std::memcpy(&t, &bits, sizeof(t));

    // Clamped: this reads a word another thread is writing, and a NaN would reach the colour.
    if (!(t > 0.0f)) {
        t = 0.0f;  // also catches NaN
    } else if (t > 1.0f) {
        t = 1.0f;
    }

    uint8_t lerped[4] = {0, 0, 0, 0};
    for (uint32_t i = 0; i < 4u; ++i) {
        const float from = static_cast<float>(GuestByteAt(base, fade + 8u + i));
        const float to = static_cast<float>(GuestByteAt(base, fade + 12u + i));
        lerped[i] = static_cast<uint8_t>(from + t * (to - from));
    }

    if (out_rgba != nullptr) {
        // [b, g, r, a] -> RGBA. See the note above.
        out_rgba[0] = static_cast<float>(lerped[2]) * (1.0f / 255.0f);
        out_rgba[1] = static_cast<float>(lerped[1]) * (1.0f / 255.0f);
        out_rgba[2] = static_cast<float>(lerped[0]) * (1.0f / 255.0f);
        out_rgba[3] = static_cast<float>(lerped[3]) * (1.0f / 255.0f);
    }

    if (out_progress != nullptr) {
        *out_progress = t;
    }

    if (out_locked != nullptr) {
        *out_locked = GuestByteAt(base, fade + 0x21u);
    }

    return fade;
}

}  // namespace refii::fable2::bridge

extern "C" {

/// The FNV-1 hashes of the layers the guest has explicitly DEACTIVATED — worldMgr+72.
///
/// THIS IS THE LIST A HOST NEEDS, and it is not the one the name "active layers" suggests.
/// `sub_823662C8` reads a different container per the layer's `load` attribute:
///
///   823664d0  bne cr6, loc_82366548   AlwaysOn    -> spawn, consulting NEITHER list
///   823664e8  bl  sub_82320A68        InitiallyOn -> spawn iff ABSENT from +72
///   82366520  bl  sub_8244C428        else        -> spawn iff PRESENT in +60
///
/// `sub_82320A68` walks `W+72` and returns PRESENT — `subf/cntlzw/extrwi` then `xori r3, r8, 1`
/// at 0x82320AE4 — and the caller spawns on zero (`beq cr6, loc_82366548`, 0x823664F4). The
/// else-branch test is inline at `loc_823664F8` against r23, which `World_LoadLevel_Execute`
/// supplies as `a1 + 60` (0x8231C788).
///
/// The two are pinned by their writers touching BOTH off one base, which is what makes the
/// assignment airtight rather than a guess:
///
///   Layers.ActivateLayer   sub_8231D8F0  insert +60, erase  +72
///   Layers.DeactivateLayer sub_8231DBE0  erase  +60, insert +72
///
/// and `IsLayerActive` (`sub_8231DEA8`) tests +60 for presence.
///
/// Both lists are EMPTY on a new game: `sub_8231BF20` default-constructs each, and the only bulk
/// writer is `World_LoadLevelFromSaveHeader` (0x8231C7E4/0x8231C7F0), which the new-game path
/// through `CmdLevelChange_Update` never reaches. That is why a host must gate on THIS list —
/// gating on the activated one would hide every `InitiallyOn` layer in a fresh world.
}  // extern "C"

namespace refii::fable2::bridge {

uint32_t Fable2GetHudMeters(uint32_t* out_hashes, float* out_values, uint32_t capacity) {
    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0u;
    }

    const uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0u;
    }

    constexpr uint32_t kMaxNames = 512u;
    uint32_t elements[kMaxNames];
    const uint32_t want = capacity < kMaxNames ? capacity : kMaxNames;

    const uint32_t found =
        walk_gui_registry(base, kGuiRegistryMeter, out_hashes, elements, want);

    const uint32_t stored = found < want ? found : want;
    for (uint32_t i = 0; i < stored; ++i) {
        if (out_values == nullptr) {
            break;
        }

        const uint32_t raw = GuestWordAt(base, elements[i] + 0x14u);
        std::memcpy(&out_values[i], &raw, sizeof(out_values[i]));
    }

    return found;
}

}  // namespace refii::fable2::bridge

extern "C" {

/// The guest's expression/job timing meter object, `M = *(*(GUI+32)+44)`, as the fields the
/// HUD needs to draw it. ABI 114. The guest RUNS the meter (its natives are observed, not
/// suppressed: `StartExpressionMeterPip` → `sub_823D2120`, the pip tick `sub_822ACBF8`, the
/// judge `sub_823D21C0` on the guest's own A press) and answers its own predicates from this
/// object; the host only reads it. Layout from the decompile: +0 on, +4 mode (1 pip hero A,
/// 2 pip hero B, 3 bar-job fill), +12/+13 pip armed A/B, +14 latched, +16 position 0..100,
/// +20 speed %/s, +36/+37 hit A/B, +38 the meter's active latch, +40 colour band (0 low,
/// 1 med, 2 high).
///
/// +38 is +0x26, the active latch. `sub_823D1F98` raises it at 0x823D1FE0, `sub_823D1458`
/// clears it at 0x823D147C, and
/// `sub_823D1A48` reads it at 0x823D1BBC to skip its own reset block.
///
/// values: [0] on, [1] mode, [2] armedA, [3] armedB, [4] latched, [5] position, [6] speed,
/// [7] hitA, [8] hitB, [9] live, [10] band. Returns the count written, 0 with no meter.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetExpressionMeter(float* out_values, uint32_t capacity) {
    auto* memory = SafeKernelMemory();
    if (memory == nullptr || out_values == nullptr || capacity < 11u) {
        return 0u;
    }

    const uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0u;
    }

    const auto plausible = [](uint32_t at) { return at >= 0x10000u && at < 0xC0000000u; };
    const uint32_t gui = GuestWordAt(base, refii::guest::Address(0x83496B08u));
    const uint32_t hud = plausible(gui) ? GuestWordAt(base, gui + 32u) : 0u;
    const uint32_t meter = plausible(hud) ? GuestWordAt(base, hud + 44u) : 0u;
    if (!plausible(meter)) {
        return 0u;
    }

    const auto byte_at = [base](uint32_t addr) -> float {
        const uint32_t word = GuestWordAt(base, addr & ~3u);
        return static_cast<float>((word >> (8u * (3u - (addr & 3u)))) & 0xFFu);
    };
    const auto float_at = [base](uint32_t addr) -> float {
        const uint32_t raw = GuestWordAt(base, addr);
        float value;
        std::memcpy(&value, &raw, sizeof(value));
        return value;
    };

    out_values[0] = byte_at(meter + 0u);
    out_values[1] = static_cast<float>(static_cast<int32_t>(GuestWordAt(base, meter + 4u)));
    out_values[2] = byte_at(meter + 12u);
    out_values[3] = byte_at(meter + 13u);
    out_values[4] = byte_at(meter + 14u);
    out_values[5] = float_at(meter + 16u);
    out_values[6] = float_at(meter + 20u);
    out_values[7] = byte_at(meter + 36u);
    out_values[8] = byte_at(meter + 37u);
    out_values[9] = byte_at(meter + 38u);
    out_values[10] = static_cast<float>(static_cast<int32_t>(GuestWordAt(base, meter + 40u)));
    return 11u;
}

/// THE FRONT RECORD'S BODY, as its provider states it — read, not called.
///
/// `sub_821787D0` composes the TopBox from the front record: title `TextManager_HasKey(rec+4)`,
/// body from `(**(rec+8)+4)(&out)`. The object at rec+8 is one of four clones `sub_8230B648`
/// makes by the provider's slot-0 type code, and every one of them is data the host can read:
///   0  `off_820A4268`, 8 B:  body = Babel(obj+4)
///   1  `off_820A4270`, 20 B: Babel(obj+4) with %1/%2/%3 <- decimal obj+8/+12/+16 (`sub_8230B298`)
///   2  `off_820A4278`, 16 B: Babel(obj+4) with %s,%1 <- Babel(obj+8), %2 <- Babel(obj+12)
///   3  `off_820A16F0`, 12 B: the literal LHString at obj+8 (`0x822EA510` copies the handle)
/// Reading registry 6 instead is what showed the previous box's body under a new title: a
/// record with no title and no body only sets ButtonOnly and never rewrites TopMain
/// (0x82178A60), so the registry string outlives the record it belonged to.
///
/// Words: [0] present, [1] class 0..3 (0xFF = unrecognised vtable, treat as empty),
/// [2] obj+4, [3] obj+8, [4] obj+12, [5] obj+16, [6] title key (rec+4), [7] record hash.
/// `out_text` receives the class-3 literal as UTF-8, empty otherwise.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetTopBoxBody(uint32_t* out_words, uint32_t capacity,
                                                      char* out_text, uint32_t text_capacity) {
    auto* memory = SafeKernelMemory();
    if (memory == nullptr || out_words == nullptr || capacity < 8u) {
        return 0u;
    }
    const uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0u;
    }
    for (uint32_t i = 0; i < 8u; ++i) {
        out_words[i] = 0u;
    }
    if (out_text != nullptr && text_capacity != 0u) {
        out_text[0] = '\0';
    }

    const auto plausible = [](uint32_t at) { return at >= 0x10000u && at < 0xC0000000u; };
    uint32_t channel = 0u;
    bool manager_found = false;
    const uint32_t record = TopBoxFrontRecord(base, channel, manager_found);
    if (!manager_found) {
        return 0u;
    }
    if (record == 0u) {
        return 8u;
    }

    out_words[0] = 1u;
    out_words[6] = GuestWordAt(base, record + 4u);
    out_words[7] = GuestWordAt(base, record + 0u);
    const uint32_t provider = GuestWordAt(base, record + 8u);
    if (!plausible(provider)) {
        out_words[1] = 0xFFu;
        return 8u;
    }
    const uint32_t vtable = GuestWordAt(base, provider);
    uint32_t cls = 0xFFu;
    switch (refii::guest::ToTu1(vtable)) {
        case 0x820A4268u: cls = 0u; break;
        case 0x820A4270u: cls = 1u; break;
        case 0x820A4278u: cls = 2u; break;
        case 0x820A16F0u: cls = 3u; break;
        default: break;
    }
    out_words[1] = cls;
    if (cls == 0xFFu) {
        return 8u;
    }
    out_words[2] = GuestWordAt(base, provider + 4u);
    if (cls == 1u || cls == 2u) {
        out_words[3] = GuestWordAt(base, provider + 8u);
        out_words[4] = GuestWordAt(base, provider + 12u);
    }
    if (cls == 1u) {
        out_words[5] = GuestWordAt(base, provider + 16u);
    }
    if (cls == 3u && out_text != nullptr) {
        write_guest_wide_string(base, provider + 8u, out_text, text_capacity);
    }
    return 8u;
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetTopBoxFront(uint32_t* out_words, uint32_t capacity) {
    auto* memory = SafeKernelMemory();
    if (memory == nullptr || out_words == nullptr || capacity < 9u) {
        return 0u;
    }

    const uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0u;
    }

    for (uint32_t i = 0; i < 9u; ++i) {
        out_words[i] = 0u;
    }

    uint32_t channel = 0u;
    bool manager_found = false;
    const uint32_t record = TopBoxFrontRecord(base, channel, manager_found);
    if (!manager_found) {
        return 0u;
    }
    if (record == 0u) {
        return 9u;
    }

    const auto byte_at = [base](uint32_t addr) -> uint32_t {
        const uint32_t word = GuestWordAt(base, addr & ~3u);
        return (word >> (8u * (3u - (addr & 3u)))) & 0xFFu;
    };

    out_words[0] = 1u;
    out_words[1] = GuestWordAt(base, record + 4u);
    out_words[2] = byte_at(record + 16u);
    out_words[3] = byte_at(record + 17u);
    out_words[4] = byte_at(record + 24u);
    out_words[5] = byte_at(record + 25u);
    out_words[6] = channel;
    out_words[7] = GuestWordAt(base, record + 0u);
    // +12 is the countdown FLOAT `sub_822CD6F0` decrements; handed over as whole milliseconds.
    float remaining = 0.0f;
    const uint32_t remaining_bits = GuestWordAt(base, record + 12u);
    std::memcpy(&remaining, &remaining_bits, sizeof remaining);
    out_words[8] = std::isfinite(remaining) && std::fabs(remaining) < 2147483000.0f
        ? static_cast<uint32_t>(static_cast<int32_t>(remaining))
        : 0u;
    return 9u;
}

/// THE TARGETED-CITIZEN READOUT, as the guest's own per-frame record states it.
///
/// `sub_82176808` rebuilds the record at `*(*(0x83496B08 + 32) + 112)` — `*(GUI+32)` is the HUD,
/// and the block is a POINTER field (`lwz r3, 0x70(r11)` at 0x82178988, not `addi`) — then hands
/// **block + 8** to `sub_823FD410`, which publishes it by FNV-1 name hash. Every offset below is
/// from the BLOCK, so subtract 8 to match that function's own `a3` arithmetic:
///   +0  BYTE   prompt raised (`sub_823FD8E8` stores 1 at 0x823fd910; `sub_823FD9B0` stores 0)
///   +4  DWORD  the targeted entity; cleared at 0x82176fa4 when it fails the liveness gate
///   +8  DWORD  the entity as last published — `sub_823FD160` compares from here
///   +20 BYTE   gift on     -> reg 9  `TargetedGift`              0x823fd6d8
///   +24 float  gift value  -> reg 1  `TargetedGift`        x100  0x823fd698
///   +28 BYTE   button      -> reg 9  `TargetedQueryButton`       0x823fd71c
///   +32 DWORD  axis + 1    -> reg 10 `TargetedQuery`             0x823fd760
///   +36 BYTE   divorce     -> reg 9  `TargetedDivorce`           0x823fd884
///   +40 float  divorce val -> reg 1  `TargetedDivorce`     x100  0x823fd7ec
///   +44 BYTE   marry       -> reg 9  `TargetedMarry`             0x823fd8c4
///   +48 float  marry val   -> reg 1  `TargetedMarry`       x100  0x823fd834
///   +52 float  opinion — read by the CALLER and passed as `sub_823FD410`'s first argument,
///              which is why that function publishes it from `a1` and not from the record
///              (0x823fd7a4).
///
/// THE MARRY AND DIVORCE FIELDS ARE THE OTHER WAY ROUND from the obvious reading, and a working
/// note in this project had them swapped: +36/+40 publish under `dword_83497DAC`
/// (`TargetedDivorce`) and +44/+48 under `dword_83497DB0` (`TargetedMarry`). The predicates
/// agree — `sub_822684A8` asks the hero's family component whether this person is already in it,
/// `sub_8226B0D8` runs the marriage-eligibility test. Note also that both TOGGLES are always
/// published while only ONE of the two VALUES is (the if / else-if at 0x823fd7a8..0x823fd7f8).
///
/// The axis is component 131's first pending deed (`*(rec + 4)`, 0x82176cb8), published as
/// `axis + 1` (0x82176f10) and stated VERBATIM: `sub_828421F8` hands it straight to the slide
/// player `sub_82426BA8`, and registry 9's `sub_823FE848` reaches that SAME call through
/// `sub_82426CA8` with 1 or 2 — so the toggle's shift belongs to the toggle, not the channel.
/// Order from `sub_82428AB0` is Love, Fear, Attractiveness, Morality, Respect, giving 1 love,
/// 2 fear, 3 ugly — `LoveSlider`'s three slides.
///
/// Registry 10 is index 10 by the bound check `<= 0xA` and the slot `*(v35 + 40)` at 0x823fd748
/// / 0x823fd760, matching the table above the text reader. Registries 9 and 10 are write-through
/// — nothing stores the index on the element — so the host RE-DERIVES both from this record, the
/// same way it already does for 3 and 9.
///
/// Words: [0] prompt raised, [1] target entity, [2] published entity, [3] gift on,
/// [4] gift value bits, [5] button on, [6] slide-set index, [7] divorce on,
/// [8] divorce value bits, [9] marry on, [10] marry value bits, [11] opinion bits.
/// Returns 12, or 0 when the HUD or the record is not reachable.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetTargetedQuery(uint32_t* out_words, uint32_t capacity) {
    auto* memory = SafeKernelMemory();
    if (memory == nullptr || out_words == nullptr || capacity < 12u) {
        return 0u;
    }

    const uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0u;
    }

    for (uint32_t i = 0; i < 12u; ++i) {
        out_words[i] = 0u;
    }

    const auto plausible = [](uint32_t at) { return at >= 0x10000u && at < 0xC0000000u; };
    const uint32_t gui = GuestWordAt(base, refii::guest::Address(0x83496B08u));
    const uint32_t hud = plausible(gui) ? GuestWordAt(base, gui + 32u) : 0u;
    const uint32_t block = plausible(hud) ? GuestWordAt(base, hud + 112u) : 0u;
    if (!plausible(block)) {
        return 0u;
    }

    out_words[0] = GuestByteAt(base, block + 0u);
    out_words[1] = GuestWordAt(base, block + 4u);
    out_words[2] = GuestWordAt(base, block + 8u);
    out_words[3] = GuestByteAt(base, block + 20u);
    out_words[4] = GuestWordAt(base, block + 24u);
    out_words[5] = GuestByteAt(base, block + 28u);
    out_words[6] = GuestWordAt(base, block + 32u);
    out_words[7] = GuestByteAt(base, block + 36u);
    out_words[8] = GuestWordAt(base, block + 40u);
    out_words[9] = GuestByteAt(base, block + 44u);
    out_words[10] = GuestWordAt(base, block + 48u);
    out_words[11] = GuestWordAt(base, block + 52u);
    return 12u;
}

/// Every live PULSER the in-game HUD is holding — registry 4, `PulserName` — as its PHASE and
/// its MODE.
///
/// A pulser LOOPS the authored timeline: `sub_822C21E0` advances `rec+20` by `rec+24 · dt`
/// (mode `rec+12`: 0 loop with wrap, 1 one-shot then 2 stopped) and applies
/// `time = phase × 1000` to the element. The guest advances it; the host reads the phase at
/// +0x14 (same slot as the meter's current value) and scrubs its clone at the same tick.
///
/// THE MODE IS THE STATEMENT THAT IT RUNS. Starting (`sub_828F09C0`) sets the rate and mode 0;
/// stopping (`sub_828F0A28`) sets mode 1, and the advance finishes the loop, zeroes the phase,
/// applies tick 0 and leaves mode 2 — the phase then never changes again. A host that runs the
/// pulse on its own clock between statements must be told the stop, or it keeps the rate it
/// measured and pulses the low-health heart for the rest of the session.
}  // extern "C"

namespace refii::fable2::bridge {

uint32_t Fable2GetHudPulserStates(uint32_t* out_hashes, float* out_phases, uint32_t* out_modes,
                                  uint32_t capacity) {
    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0u;
    }

    const uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0u;
    }

    constexpr uint32_t kMaxNames = 512u;
    uint32_t elements[kMaxNames];
    const uint32_t want = capacity < kMaxNames ? capacity : kMaxNames;

    const uint32_t found =
        walk_gui_registry(base, kGuiRegistryPulser, out_hashes, elements, want);

    const uint32_t stored = found < want ? found : want;
    for (uint32_t i = 0; i < stored; ++i) {
        if (out_phases != nullptr) {
            const uint32_t raw = GuestWordAt(base, elements[i] + 0x14u);
            std::memcpy(&out_phases[i], &raw, sizeof(out_phases[i]));
        }
        if (out_modes != nullptr) {
            out_modes[i] = GuestWordAt(base, elements[i] + 0x0Cu);
        }
    }

    return found;
}

}  // namespace refii::fable2::bridge

extern "C" {

/// Every live TEXT the in-game HUD is holding, keyed by the name each is published under.
///
/// THE COMPANION TO THE METERS, and needed because the two halves of the HUD arrive by
/// different routes even though they share a registry structure. `hud.bgf` binds 18 text
/// elements — `TopTitle`, `TopMain`, `Subtitles`, `Counter1..4`, the four experience readouts
/// — and `sub_823FEB28(registry, hash, string)` writes each one:
///
/// <code>
/// v7 = *(_DWORD *)v6;                                   // the text element
/// sub_822B88A8((int *)(*(_DWORD *)v6 + 16), a3);        // element+0x10 = the LHString
/// *(_BYTE *)(v7 + 12) = 1;                              // element+0x0C = dirty
/// </code>
///
/// so the value is at **`element + 0x10`** and it is a REFCOUNTED LHString handle, read here
/// the same way the save-card descriptions are: `+0` UTF-16 data, `+4` length in code units,
/// characters BIG-endian.
///
/// IT IS THE RESOLVED STRING, NOT A TAG. Both writers localise first — `SetGUIText`
/// (`sub_823C5B00`) goes through `TextManager_GetString` before calling, and the mini-game
/// screen passes text it has already put through `sub_8230E0E8`. So a host must NOT put this
/// through Babel again; doing so would look up a sentence.
///
/// Strings are written to `text` as NUL-separated UTF-8, one per hash, in the same order as
/// `out_hashes`. The two buffers are sized SEPARATELY — a hash is four bytes and a string is a
/// sentence, so one capacity for both would either waste the array or truncate the text.
/// Returns the number of names found. Pass nulls to size the buffers.
}  // extern "C"

namespace refii::fable2::bridge {

uint32_t Fable2GetHudTexts(uint32_t* out_hashes, uint32_t capacity, char* text,
                           uint32_t text_capacity) {
    if (text != nullptr && text_capacity > 0) {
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

    constexpr uint32_t kMaxNames = 512u;
    uint32_t elements[kMaxNames];
    const uint32_t want = capacity < kMaxNames ? capacity : kMaxNames;

    const uint32_t found =
        walk_gui_registry(base, kGuiRegistryText, out_hashes, elements, want);

    const uint32_t stored = found < want ? found : want;
    uint32_t written = 0;
    for (uint32_t i = 0; i < stored && text != nullptr; ++i) {
        written += write_guest_wide_string(base, elements[i] + 0x10u, text + written,
                                           text_capacity > written ? text_capacity - written : 0u);
    }

    return found;
}

}  // namespace refii::fable2::bridge

extern "C" {

/// The WILL ASSIGNMENT state, for a Godot-owned spell widget.
///
/// `out` receives 14 words:
///   [0]  the CECSpellManager, 0 when the hero has none yet
///   [1..5]   the will on d-pad slot 0..4, or 0xFFFFFFFF for an empty slot
///   [6..10]  per slot, a bitmask of the wills that slot may be given
///   [11] the abilities screen's assignment-mode byte, or 0xFFFFFFFF when that screen is down
///   [12] player 1's quick-wheel assigner flag
///   [13] player 2's
/// Returns 1 when the manager resolved, 0 otherwise. The tail is zeroed either way.
///
/// The offering matrix is the only validation — `sub_82541F30` stores whatever byte it is
/// handed. `sub_826B4848` builds each row's list from two parallel byte planes, admitting a
/// will only when BOTH are set:
///
///     0x826b4ae4  v27 = mgr + 128 + row + 68;          // mgr + 196 + row
///     0x826b4af4  if ( *(v27 - 40) && *v27 )           // mgr + 156 + 5*s + row
///     0x826b4b14      spells[row][count++] = s;
///
/// with the loop bounds `while (v23 < 40)` stepping 8 (five rows) and `while (v26 - 2 < 8)`
/// (eight wills). The same `5*spell + row + 156/196` expression appears in the standalone
/// accessors `sub_825410C8` / `sub_82540EE8` / `sub_82541118`, from the same base.
///
/// The hero is NOT the player entity: the manager hangs off a sub-object two dereferences past
/// it. Chain from `sub_823B96E0` (0x823B970C..0x823B9730): the global at 0x83496AB8, `+12` the
/// game, `+88` then `+4`, one more load, `+108`, one more load. Read, never called.
REFII_HOST_ABI_EXPORT int RefiiHostGetSpellAssign(uint32_t* out) {
    constexpr uint32_t kWords = 14u;
    constexpr uint32_t kSlots = 5u;
    constexpr uint32_t kSpells = 8u;
    constexpr uint32_t kNone = 0xFFFFFFFFu;

    if (out != nullptr) {
        for (uint32_t i = 0; i < kWords; ++i) {
            out[i] = (i >= 1u && i <= kSlots) || i == 11u ? kNone : 0u;
        }
    }

    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0;
    }

    const uint8_t* base = memory->virtual_membase();
    if (base == nullptr || out == nullptr) {
        return 0;
    }

    const auto read32 = [base](uint32_t at) -> uint32_t { return GuestWordAt(base, at); };
    const auto read8 = [base](uint32_t at) -> uint8_t { return GuestByteAt(base, at); };
    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };

    // The quick-wheel assigner flags and the abilities screen's mode, read even when the
    // manager below does not resolve, so "open but no hero" is distinguishable from closed.
    const uint32_t gui = read32(refii::guest::Address(0x83496B08u));
    if (plausible(gui)) {
        const uint32_t owner = read32(gui + 28u);
        if (plausible(owner)) {
            out[12] = read8(owner + refii::guest::GuiOwnerField(36u));
            out[13] = read8(owner + refii::guest::GuiOwnerField(37u));
        }
    }

    out[11] = static_cast<uint32_t>(RefiiHostGetAbilitiesMode());

    const uint32_t hero = ResolvePlayerHero(base);
    // The callee's own two guards, so a half-built hero reports "no manager".
    if (!plausible(hero) || (read8(hero + 144u) & 0x40u) == 0u ||
        (read8(hero + 40u) & 0x01u) == 0u) {
        return 0;
    }

    // Component 56, by the guest's own two routes: the cached slot at `hero+140` first, then
    // the binary search over the sorted {id, pointer} pairs at `hero+72 .. hero+76`.
    constexpr uint32_t kSpellManagerComponent = 56u;
    uint32_t manager = 0u;

    const uint32_t cache = read32(hero + 140u);
    const uint32_t table = read32(hero + 72u);
    if (plausible(cache) && plausible(table)) {
        manager = read32(table + (static_cast<uint32_t>(read8(cache + 56u)) << 3) + 4u);
    } else if (plausible(table)) {
        const uint32_t end = read32(hero + 76u);
        if (end > table && (end - table) <= 0x2000u) {
            for (uint32_t at = table; at < end; at += 8u) {
                if (read32(at) == kSpellManagerComponent) {
                    manager = read32(at + 4u);
                    break;
                }
            }
        }
    }

    if (!plausible(manager)) {
        return 0;
    }

    out[0] = manager;

    for (uint32_t row = 0; row < kSlots; ++row) {
        const uint8_t assigned = read8(manager + 128u + row);

        // 0xFF is the guest's empty slot; anything past the will table has no icon.
        out[1u + row] = assigned < kSpells ? assigned : kNone;

        uint32_t offered = 0u;
        for (uint32_t spell = 0; spell < kSpells; ++spell) {
            const uint32_t index = (5u * spell) + row;
            if (read8(manager + 156u + index) != 0u && read8(manager + 196u + index) != 0u) {
                offered |= 1u << spell;
            }
        }

        out[6u + row] = offered;
    }

    return 1;
}

REFII_HOST_ABI_EXPORT int RefiiHostGetSpellWheel(uint32_t player, uint32_t* out, uint32_t capacity) {
    constexpr uint32_t kWords = 53u;
    if (out == nullptr || capacity < kWords) {
        return 0;
    }

    for (uint32_t i = 0; i < kWords; ++i) {
        out[i] = 0u;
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
    const auto read8 = [base](uint32_t at) -> uint8_t { return GuestByteAt(base, at); };
    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };

    const bool two = player == 2u;
    const uint32_t gui = read32(refii::guest::Address(0x83496B08u));
    const uint32_t quick = plausible(gui) ? read32(gui + 28u) : 0u;
    const uint32_t hud = plausible(gui) ? read32(gui + 32u) : 0u;
    if (!plausible(quick) || !plausible(hud) || read8(quick + refii::guest::GuiOwnerField(two ? 37u : 36u)) == 0u) {
        return 0;
    }

    return ReadSpellWidget(base, read32(hud + (two ? 96u : 92u)), out);
}

/// The abilities book's spell blade: screen 14's embedded widget at `screen + 200`
/// (`sub_826B4358` from the screen-14 ctor `sub_826C1E80`), read only while the abilities screen
/// is the active one and its assignment mode byte (`screen + 620`, the blade's open state) is set.
/// The screen object comes off the owner's screen map, keyed by TU1 screen id, as the co-op
/// mannequin's does. Same 53 words as RefiiHostGetSpellWheel.
REFII_HOST_ABI_EXPORT int RefiiHostGetSpellBlade(uint32_t* out, uint32_t capacity) {
    constexpr uint32_t kWords = 53u;
    constexpr uint32_t kAbilitiesScreen = 14u;
    if (out == nullptr || capacity < kWords) {
        return 0;
    }

    for (uint32_t i = 0; i < kWords; ++i) {
        out[i] = 0u;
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
    const auto read8 = [base](uint32_t at) -> uint8_t { return GuestByteAt(base, at); };
    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };

    const uint32_t gui = read32(refii::guest::Address(0x83496B08u));
    if (!plausible(gui) || read32(gui) != refii::guest::Address(0x82001610u)) {
        return 0;
    }

    const uint32_t manager = read32(gui + 56u);
    const uint32_t owner = read32(gui + 28u);
    if (!plausible(manager) || !plausible(owner) ||
        refii::guest::ScreenIdToTu1(read32(manager + 4u)) != kAbilitiesScreen) {
        return 0;
    }

    const uint32_t end_node = read32(owner + 72u);
    if (!plausible(end_node)) {
        return 0;
    }

    uint32_t node = read32(end_node + 4u);
    uint32_t screen = 0;
    for (uint32_t step = 0; step < 64u && plausible(node) && node != end_node; ++step) {
        const uint32_t key = refii::guest::ScreenIdToTu1(read32(node + 12u));
        if (key == kAbilitiesScreen) {
            screen = read32(node + 16u);
            break;
        }
        node = read32(node + (kAbilitiesScreen < key ? 0u : 8u));
    }

    if (!plausible(screen) || read8(screen + 620u) == 0u) {
        return 0;
    }

    return ReadSpellWidget(base, screen + 200u, out);
}

/// Every HUD value the shipped LUA has set, keyed by `FNV-1(name)` — the other fifty meters.
///
/// See `hud_script_store`. Values here are the RATIO, 0..1, as `SetMeterRatioOverTime` stated
/// it; merging with `RefiiHostGetHudMeters` needs a scale by 100.
///
/// Returns the number of names in the store, which may exceed `capacity`. Pass nulls to size
/// the buffers.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetHudScriptMeters(uint32_t* out_hashes, float* out_ratios,
                                                           uint32_t capacity) {
    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0u;
    }

    const uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0u;
    }

    const uint32_t store = hud_script_store(base);
    if (store == 0u) {
        return 0u;
    }

    constexpr uint32_t kMaxNames = 512u;
    uint32_t raw[kMaxNames];
    const uint32_t want = capacity < kMaxNames ? capacity : kMaxNames;

    const uint32_t found = walk_guest_u32_map(base, store + 16u, out_hashes, raw, want);

    const uint32_t stored = found < want ? found : want;
    for (uint32_t i = 0; i < stored && out_ratios != nullptr; ++i) {
        std::memcpy(&out_ratios[i], &raw[i], sizeof(out_ratios[i]));
    }

    return found;
}

/// Every HUD text the shipped Lua has set, as `FNV-1(name)` to the BABEL TEXT ID it was given.
///
/// A tag id, not a string — the difference from `RefiiHostGetHudTexts`. `SetGUIText` caches the
/// id it was handed (`*(_DWORD *)sub_8236A9B0(store + 28, &hash) = a3`, 0x823c5b94) before
/// putting it through `TextManager_GetString`, so the host resolves it through its own
/// `book.babel`, keyed by this hash. Read here, the value survives a presentation reload.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetHudScriptTexts(uint32_t* out_hashes, uint32_t* out_text_ids,
                                                          uint32_t capacity) {
    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0u;
    }

    const uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0u;
    }

    const uint32_t store = hud_script_store(base);
    if (store == 0u) {
        return 0u;
    }

    return walk_guest_u32_map(base, store + 28u, out_hashes, out_text_ids, capacity);
}

}  // extern "C"
