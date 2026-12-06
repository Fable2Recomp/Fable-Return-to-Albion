// refii - Fable 2 host bridge HUD meter, pulser, text, spell wheel, and top-box feeds.

#include "fable2_bridge_internal.h"

using namespace refii::hostcore;
using namespace refii::fable2::bridge;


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

uint32_t Fable2GetHudMeters(uint32_t* /*out_hashes*/, float* /*out_values*/, uint32_t /*capacity*/) {
    return 0u;
}

}  // namespace refii::fable2::bridge

extern "C" {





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

uint32_t Fable2GetHudPulserStates(uint32_t* /*out_hashes*/, float* /*out_phases*/,
                                  uint32_t* /*out_modes*/, uint32_t /*capacity*/) {
    return 0u;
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

uint32_t Fable2GetHudTexts(uint32_t* /*out_hashes*/, uint32_t /*capacity*/, char* text,
                           uint32_t /*text_capacity*/) {
    if (text != nullptr) {
        text[0] = '\0';
    }
    return 0u;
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

    out[11] = refii_bridge_stated_value_now(1u);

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





}  // extern "C"
