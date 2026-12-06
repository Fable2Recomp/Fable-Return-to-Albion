// refii - Fable 2 host bridge menu, front end, pause, quest, estate, pub game, and hero stats feeds.

#include "fable2_bridge_internal.h"

using namespace refii::hostcore;
using namespace refii::fable2::bridge;

namespace {

/// Whether a fast-travel region has any stop that is ACTIVE and states a destination — the test
/// `sub_82518380` makes (`lbz r11, 0(r31)` at 0x8251841C, `lwz r11, 8(r31)` at 0x82518404) and the
/// one that decides whether the region gets a row at all.
/// Every failure is 0 — a screen that is not open has no object.
static uint32_t ScreenObject(const uint8_t* base, uint32_t screen_id) {
    const auto read32 = [base](uint32_t at) { return GuestWordAt(base, at); };
    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };

    const uint32_t gui = read32(refii::guest::Address(0x83496B08u));
    if (!plausible(gui) || read32(gui) != refii::guest::Address(0x82001610u)) {
        return 0u;
    }

    const uint32_t owner = read32(gui + 28u);
    if (!plausible(owner)) {
        return 0u;
    }

    const uint32_t end_node = read32(owner + 72u);
    if (!plausible(end_node)) {
        return 0u;
    }

    uint32_t node = read32(end_node + 4u);
    for (uint32_t step = 0; step < 64u && plausible(node) && node != end_node; ++step) {
        const uint32_t key = refii::guest::ScreenIdToTu1(read32(node + 12u));
        if (key == screen_id) {
            const uint32_t screen = read32(node + 16u);
            return plausible(screen) ? screen : 0u;
        }

        node = read32(node + (screen_id < key ? 0u : 8u));
    }

    return 0u;
}

/// Vanilla Lua 5.1 type tags.
constexpr uint32_t kLuaTNil = 0u;

constexpr uint32_t kLuaTNumber = 3u;

constexpr uint32_t kLuaTString = 4u;

constexpr uint32_t kLuaTTable = 5u;

/// A TValue, split. `value` is the GC pointer, the boolean, or the float's bit pattern.
struct LuaValue {
    uint32_t tt = kLuaTNil;
    uint32_t value = 0u;
};

bool LuaPlausible(uint32_t pointer) { return pointer >= 0x10000u && pointer < 0xC0000000u; }

LuaValue LuaRead(const uint8_t* base, uint32_t at) {
    LuaValue out;
    out.value = GuestWordAt(base, at);
    out.tt = GuestWordAt(base, at + 4u);
    return out;
}

constexpr refii::guest::Addr kPubGameManager{0x834C20B8u};

constexpr uint32_t kPubGameNameOffset = 8u;

constexpr uint32_t kPubGameVariationOffset = 12u;

constexpr uint32_t kPubGameStateOffset = 52u;

constexpr uint32_t kPubGameProfileOffset = 124u;

constexpr uint32_t kPubProfileGoldOffset = 0x108u;

constexpr uint32_t kPubProfileDebtOffset = 0x130u;

}  // namespace

extern "C" {


REFII_HOST_ABI_EXPORT uint32_t RefiiHostUiDataGeneration(void) { return refii_bridge_ui_data_generation(); }




/// THE HIGHLIGHTED ROW GODOT STATES for an in-game screen's list (screen 0 clears it): the guest's
/// highlighted-row reader `sub_826C1B50` answers with it (gui_menu_hooks.cpp) instead of asking
/// its hidden Lua menu, so every screen handler acts on the row the player is on.
REFII_HOST_ABI_EXPORT void RefiiHostSetHighlightedRow(uint32_t screen, int32_t event_type, int32_t id,
                                                      const char* name, const char* label) {
    refii_bridge_set_stated_highlight(screen, event_type, id, name, label);
}

/// THE FOLD DEPTH OF GODOT'S LIST for one screen (TU1 in-game id, or 1010 its front-end main
/// menu); 0 clears. The guest's `g_Menu:IsHighlightedItemAtRoot()` readers `sub_826C1D98` and
/// `sub_826DED60` answer from it (gui_menu_hooks.cpp).
REFII_HOST_ABI_EXPORT void RefiiHostSetListFoldDepth(uint32_t screen, uint32_t depth) {
    refii_bridge_set_list_fold_depth(screen, depth);
}




/// The options screen's SLIDER pages — gamma, the three volumes and the speaker mode.
///
/// Screen-scoped: these live on the two page controllers the options screen constructs
/// (`sub_826D9AC0` puts page 3 at `screen+312` and page 4 at `screen+408`), so they exist only
/// while the screen is open. The profile blob is no alternative — every reader allocates 40
/// bytes, reads, and frees before returning.
///
/// Values are 0..1, the slider's own clamp (`sub_82881E38`). The pip sits at
/// `position.x = value * 440 - 210`, which is the caller's arithmetic.
///
/// These are the PAGE fields: page 4 refreshes its three on every 30/31 (`sub_829C1488(page,
/// 0)` from `sub_829C1668`), page 3 writes its one on commit only (`sub_829C07D0`). The value a
/// slider shows while it is being edited is the widget's own, RefiiHostGetOptionsPage's.
}  // extern "C"

namespace refii::fable2::bridge {

int Fable2GetOptionsSliders(float* out_gamma, float* out_sfx, float* out_music, float* out_speech,
                            uint32_t* out_speaker) {
    constexpr uint32_t kGamma = 7u, kSfx = 8u, kMusic = 9u, kSpeech = 10u, kSpeaker = 11u, kStated = 12u;
    const bool known = refii_bridge_stated_value_now(kStated) == 0x1Fu;
    const auto level = [known](uint32_t key) {
        const uint32_t raw = known ? refii_bridge_stated_value_now(key) : 0u;
        float value = 0.0f;
        std::memcpy(&value, &raw, sizeof(value));
        return value;
    };
    if (out_gamma != nullptr) *out_gamma = level(kGamma);
    if (out_sfx != nullptr) *out_sfx = level(kSfx);
    if (out_music != nullptr) *out_music = level(kMusic);
    if (out_speech != nullptr) *out_speech = level(kSpeech);
    if (out_speaker != nullptr) *out_speaker = known ? refii_bridge_stated_value_now(kSpeaker) : 0u;
    return known ? 1 : 0;
}

}  // namespace refii::fable2::bridge

extern "C" {



/// True while a menu population is in flight and the captured rows are not yet whole.
///
/// A consumer that rebuilds its model from the capture must hold its last whole population
/// while this is set, or the screen blanks between `DeleteAllSpawnedMenuItems` and the last
/// `SpawnButton`.
REFII_HOST_ABI_EXPORT int RefiiHostMenuPopulating(void) {
    return refii_bridge_menu_populating();
}

/// Drains the `g_Menu:` chunk calls captured since the last drain.
///
/// Each record is a chunk plus what was staged for it. The encoding is flat so a whole batch
/// crosses in two buffers: `out_utf8` receives NUL-separated fields, `out_kinds` one byte per
/// field. Per record:
///
///     chunk \0 name0 \0 value0 \0 name1 \0 value1 \0 ...
///
/// with `out_kinds` holding the record's ATTRIBUTE COUNT followed by one kind byte per attribute
/// (0 = string, 1 = number). Numbers arrive as their decimal text.
///
/// The presentation is part of the identity and is written as the record's first field, before
/// the chunk, in hex: `menu/menuemphasisandghosting` defines a SECOND `SetItemEmphasis` and
/// `SetItemGhosting` for the non-expandable menu with different semantics (`Float1` as a
/// boolean rather than the 0..3 enum, the field named `Ghosting` rather than `Ghosted`), and
/// which one runs depends on the presentation the chunk was dispatched to.
///
/// Returns the number of records written.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostTakeMenuChunks(char* out_utf8, uint32_t utf8_capacity,
                                                       uint8_t* out_kinds, uint32_t kinds_capacity,
                                                       uint32_t max_records) {
    if (out_utf8 == nullptr || out_kinds == nullptr || utf8_capacity == 0 || kinds_capacity == 0) {
        return 0;
    }

    std::vector<refii::vfs::MenuChunkCall> calls = refii::vfs::TakeMenuChunkCalls();
    if (calls.empty()) {
        return 0;
    }
    uint32_t written = 0;
    uint32_t text_at = 0;
    uint32_t kind_at = 0;

    const auto put = [&](const std::string& field) {
        if (text_at + field.size() + 1u > utf8_capacity) {
            return false;
        }
        std::memcpy(out_utf8 + text_at, field.data(), field.size());
        text_at += static_cast<uint32_t>(field.size());
        out_utf8[text_at++] = '\0';
        return true;
    };

    // The first chunk NOT handed over; it and everything after go back to the front of the queue.
    std::size_t handed = 0;
    for (const refii::vfs::MenuChunkCall& call : calls) {
        if (written >= max_records || kind_at + 1u + call.staged.size() > kinds_capacity) {
            break;
        }

        const uint32_t text_mark = text_at;
        const uint32_t kind_mark = kind_at;
        bool ok = put(fmt::format("{:08X}", call.presentation)) && put(call.chunk);
        out_kinds[kind_at++] = static_cast<uint8_t>(call.staged.size());

        for (const refii::vfs::MenuChunkAttribute& attribute : call.staged) {
            if (!ok) break;
            out_kinds[kind_at++] = attribute.is_number ? 1u : 0u;
            ok = put(attribute.name) &&
                 put(attribute.is_number ? fmt::format("{}", attribute.number) : attribute.text);
        }

        if (!ok) {
            // A record is all or nothing: half a chunk attaches the wrong attributes to a
            // name. Roll back and stop.
            text_at = text_mark;
            kind_at = kind_mark;
            break;
        }

        ++written;
        ++handed;
    }

    // Nothing is dropped: the caller drains again while chunks wait and grows its buffers for a
    // first record that fits none; only one past the ceiling is dropped, by name.
    if (handed < calls.size() && written == 0u &&
        (utf8_capacity >= refii::vfs::kDrainTextCeiling || kinds_capacity >= refii::vfs::kDrainKindCeiling)) {
        REXLOG_WARN("Refii menu chunks: chunk '{}' ({} attribute(s)) fits no drain buffer ({} text bytes, {} kind bytes) — dropped",
                    calls[handed].chunk, calls[handed].staged.size(), utf8_capacity, kinds_capacity);
        ++handed;
    }
    if (handed < calls.size()) {
        refii::vfs::PutBackMenuChunkCalls(calls, handed);
    }

    return written;
}

/// Recorded, pending and DROPPED menu-chunk counts. The queue has a ceiling, and a truncated
/// population is a menu silently missing rows.
REFII_HOST_ABI_EXPORT void RefiiHostMenuChunkCounters(uint64_t* out_recorded, uint32_t* out_pending,
                                                      uint64_t* out_dropped) {
    refii::vfs::MenuChunkCounters(out_recorded, out_pending, out_dropped);
}


/// The model hashes a COMPOSITE character is assembled from.
///
/// WHY THIS EXISTS. 29 of BWSSlums's 138 characters have a live 160-bone skeleton and a model
/// hash of exactly zero at comp6+0x20, so nothing draws them — they are people missing from
/// the street. `sub_82229BE0` proves zero is terminal on component 6:
///
///   82229ee4  lwz    r11, 0x14(r28)     ; r28 = comp6+12, so this is comp6+0x20
///   82229ef0  ble    cr6, loc_8222A3B8  ; hash == 0 -> branch past the ENTIRE mesh block
///
/// Their geometry is on `CECGraphicAppearanceMorph`, component id 17 — confirmed, not assumed:
/// `sub_8263C078` sets `v13[1] = 17` beside the class-name string in the 264-class registry,
/// and all 29 were measured to carry id 17.
///
/// TWO LISTS, AND WE READ THE ONE THAT IS ACTUALLY FILLED. Verified in `sub_8217FA50`:
///
///   comp17+0x28..0x2C  stride 4   the SOURCE hashes, written by the property loader
///   comp17+0x38..0x3C  stride 24  the BUILT part records, +0 = the same hash
///
/// `sub_8217FA50` maps the first to the second — `(a1[11] - a1[10]) >> 2` walks the source and
/// `sub_824C6388` pushes 24-byte records — and it is reached from `sub_8220DE88`, the per-frame
/// DRAW virtual. Our guest never draws, so the built list may never be populated at all, while
/// the source list is filled at construction from HeadModel / TorsoModel / LegsModel /
/// *Accessories / AdditionalModelFiles on the CharacterCreationRecord.
///
/// So the source list is what is returned, and the built count comes back separately rather
/// than being assumed either way. If `out_built` is non-zero the draw path does run here and
/// the 24-byte records are available too; if it is zero, this export is the only way in.
///
/// All offsets are measured from the COMPONENT POINTER. Writes up to `max_hashes` model
/// resource-name hashes and returns how many were written.
/// The pause-menu gate, so the owned view knows when it may stand in and when it must yield.
///
/// `out_screen_id` = `*(*(GUI+56)+4)` — the ACTIVE screen's id; **0 is the pause root**
/// (`sub_826A2C88` pushes id 0 at 0x826a2cd0). `out_modal_id` = `*(*(GUI+28)+44)` — the
/// pending query-box id, written only by the opener `sub_8236FA68` and reset to 0 by
/// `sub_8236FF58`. `out_modal_mode` = `*(*(GUI+28)+40)` — the modal LATCH: 1 idle,
/// 2 MessageBox (screen 3), 3 QueryBox (screen 19), 5 the numeric adjuster (screen 4); the
/// openers save/restore the current screen id, so `out_screen_id` is always the UNDERLYING
/// screen whatever box is up. `out_current_tab` = tabObj+4.
/// Returns 0 when the GUI object is not up, or is not the IN-GAME one: `dword_83496B08` has
/// two writers, and the front-end object's +56 is not a screen manager.
REFII_HOST_ABI_EXPORT int RefiiHostGetPauseState(uint32_t* out_screen_id, uint32_t* out_modal_id,
                                                 uint32_t* out_modal_mode,
                                                 uint32_t* out_current_tab) {
    if (out_screen_id != nullptr) *out_screen_id = 0xFFFFFFFFu;
    if (out_modal_id != nullptr) *out_modal_id = 0u;
    if (out_modal_mode != nullptr) *out_modal_mode = 1u;
    if (out_current_tab != nullptr) *out_current_tab = 0u;

    uint32_t mode = 1u;
    uint32_t id = 0u;
    uint32_t tab = 0u;
    if (refii_bridge_stated_pause(&mode, &id, &tab) == 0u) return 0;

    const uint32_t screen = refii_bridge_stated_screen_now();
    if (out_screen_id != nullptr) *out_screen_id = screen == 0xFFFFFFFFu ? 31u : screen;
    if (out_modal_id != nullptr) *out_modal_id = id;
    if (out_modal_mode != nullptr) *out_modal_mode = mode;
    if (out_current_tab != nullptr) *out_current_tab = tab;
    return 1;
}

/// Selects a pause tab THE GUEST'S OWN WAY — the lever `sub_8229ABD8` polls every GUI tick:
///
///   8229ace8  lwz r31, 0x4C(r11)     ; tabObj = *(GUI+76)
///   8229acf4  bl  sub_828C3748       ; fires when BYTE tabObj+13 set and FLOAT tabObj+20 <= now
///   8229ad0c  lwz r3, 8(r31)         ; requested (+8)
///   8229ad10  lwz r11, 4(r31)        ; current   (+4)
///   8229ad1c  bl  sub_826B89E0       ; the GUEST pushes the screen itself
///
/// So: `+8 = tab, +13 = 1, +20 = 0.0f` and nothing else — no deferred call, no thread hop.
/// Tabs: 1 root list, 2 map, 3 abilities, 4 items, 5 weapons, 6 clothing, 7 logbook,
/// 8 options (`sub_826B89E0`'s switch).
///
/// Refused (returns 0) unless the pause ROOT is the active screen (id 0) with no modal
/// pending — the same window in which the guest's own LB/RB nav runs. Availability
/// (`sub_826B83D0`: unlock flags and childhood) is the CALLER's job: `sub_826B89E0` does not
/// re-check it, so the host must not offer a tab the guest would ghost.
REFII_HOST_ABI_EXPORT int RefiiHostPauseTabSelect(uint32_t tab) {
    if (tab < 1u || tab > 8u) return 0;

    auto* memory = SafeKernelMemory();
    if (memory == nullptr) return 0;
    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) return 0;

    const auto read32 = [base](uint32_t at) { return GuestWordAt(base, at); };
    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };

    const uint32_t gui = read32(refii::guest::Address(0x83496B08u));
    if (!plausible(gui) || read32(gui) != refii::guest::Address(0x82001610u)) return 0;     // the IN-GAME object only

    const uint32_t screen = read32(gui + 56u);
    if (!plausible(screen) || read32(screen + 4u) != 0u) return 0;   // pause root only

    const uint32_t mgr = read32(gui + 28u);
    if (!plausible(mgr) || read32(mgr + 44u) != 0u) return 0;        // no modal pending

    const uint32_t tab_object = read32(gui + 76u);
    if (!plausible(tab_object)) return 0;

    const uint32_t requested = __builtin_bswap32(tab);
    StoreGuest(base, tab_object + 8u, &requested, sizeof(requested));
    const uint32_t zero_float = 0u;                                  // 0.0f, endian-free
    StoreGuest(base, tab_object + 20u, &zero_float, sizeof(zero_float));
    const uint8_t armed = 1u;
    StoreGuest(base, tab_object + 13u, &armed, sizeof(armed));       // the flag LAST

    return 1;
}

/// The display box that is up — `GUI.Display*Question`, the numeric adjuster and their
/// siblings — or 0 when none is.
///
/// The same walk `DispatchDisplayBoxAction` answers through: `guiOwner = *(GUI+28)`, the box
/// owner at `guiOwner+52` (as `IsDisplayBoxActive` 0x82305F10 passes it to `sub_822A5C50`), then
/// the router's own choice of showing box — see gui/gui_display_box.h. Open is the byte every
/// handler gates on (`sub_823CF3B0` `lbz r11, 0xC(r3)`). The vtable names the class —
/// 0x820AE688 the QueryBox, 0x820AE6A8 the NumericAdjuster.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetDisplayBox(uint32_t* out_vtable) {
    if (out_vtable != nullptr) *out_vtable = 0u;

    auto* memory = SafeKernelMemory();
    if (memory == nullptr) return 0;
    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) return 0;

    const auto read32 = [base](uint32_t at) { return GuestWordAt(base, at); };
    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };

    const uint32_t gui = read32(refii::guest::Address(0x83496B08u));
    if (!plausible(gui) || read32(gui) != refii::guest::Address(0x82001610u)) return 0;

    const uint32_t gui_owner = read32(gui + 28u);
    if (!plausible(gui_owner)) return 0;

    const uint32_t owner = read32(gui_owner + 52u);
    if (!plausible(owner)) return 0;

    const uint32_t box = refii::vfs::ShowingDisplayBox(owner, read32);
    if (!plausible(box) || GuestByteAt(base, box + 12u) == 0u) return 0;

    if (out_vtable != nullptr) *out_vtable = read32(box);
    return box;
}

/// The MenuBox's state, for the owned list: is one open, how many options, which is
/// selected, whether it can be cancelled, and which options the guest marked enabled.
///
/// Not element state: the controller at `*(guiOwner+56)` is a plain struct (no vtable) holding
/// the model — `+0` selected index, `+12` open flag, `+13` cancelled, `+14` cancelable,
/// `+20/+24` the option vector (stride 8, `{item*, refcell*}`), each item's `+4` byte its
/// ENABLED flag, which `sub_823DC720` re-checks on accept. Option LABELS are live element text.
///
/// Returns the option count (0 when no box is open), writes the enabled bits as a bitmask.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetMenuBox(uint32_t* out_selected, uint32_t* out_flags,
                                                   uint32_t* out_enabled_mask) {
    if (out_selected != nullptr) *out_selected = 0u;
    if (out_flags != nullptr) *out_flags = 0u;
    if (out_enabled_mask != nullptr) *out_enabled_mask = 0u;

    auto* memory = SafeKernelMemory();
    if (memory == nullptr) return 0;
    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) return 0;

    const auto read32 = [base](uint32_t at) { return GuestWordAt(base, at); };
    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };

    const uint32_t gui = read32(refii::guest::Address(0x83496B08u));
    if (!plausible(gui) || read32(gui) != refii::guest::Address(0x82001610u)) return 0;

    const uint32_t owner = read32(gui + 28u);
    if (!plausible(owner)) return 0;

    const uint32_t control = read32(owner + 56u);
    if (!plausible(control) || GuestByteAt(base, control + 12u) == 0u) return 0;  // no box open

    const uint32_t begin = read32(control + 20u);
    const uint32_t end = read32(control + 24u);
    if (begin == 0u || !plausible(begin) || end < begin) return 0;

    // The box caps at six; anything else is a torn read of a vector mid-grow.
    const uint32_t count = (end - begin) / 8u;
    if (count > 6u) return 0;

    if (out_selected != nullptr) *out_selected = read32(control + 0u);
    if (out_flags != nullptr) {
        // bit 0 cancelable, bit 1 already-cancelled, bit 2 the Orb box's player card — the card
        // object at +44, set by the Orb open `sub_823DB968` (0x823dba10) and cleared by the
        // close `sub_823DC2B0` (0x823dc3ec).
        *out_flags = (GuestByteAt(base, control + 14u) != 0u ? 1u : 0u) |
                     (GuestByteAt(base, control + 13u) != 0u ? 2u : 0u) |
                     (read32(control + 44u) != 0u ? 4u : 0u);
    }

    if (out_enabled_mask != nullptr) {
        uint32_t mask = 0u;
        for (uint32_t i = 0; i < count; ++i) {
            const uint32_t item = read32(begin + (i * 8u));
            if (plausible(item) && GuestByteAt(base, item + 4u) != 0u) {
                mask |= 1u << i;
            }
        }

        *out_enabled_mask = mask;
    }

    return count;
}

/// Which pause tabs the guest itself would offer, as its own predicate `sub_826B83D0` answered
/// when the pump called it on the GUI tick. There is no availability mask in the image, and the
/// tab push (`sub_826B89E0`) never re-checks the predicate.
///
/// Returns a bitmask with bit N = tab N (2..8); bits 0 and 1 are unused. Fails open to
/// all-available only when the pump has not sampled yet (guest not up, or the pause book not
/// yet opened).
REFII_HOST_ABI_EXPORT uint32_t RefiiHostPauseTabsAvailable(void) {
    constexpr uint32_t kAll = 0x1FCu;  // bits 2..8

    const uint32_t sampled = refii::vfs::PauseTabsMask();
    return sampled != 0u ? sampled : kAll;
}

/// The subtitles setting: 1 on, 0 off, -1 not sampled yet (front end not up, or too early).
REFII_HOST_ABI_EXPORT int RefiiHostGetSubtitles(void) {
    return refii::vfs::FrontEndSubtitles();
}

/// One captured menu row's IDENTITY — the half of a list that never touches an element.
///
/// Captured, not read: `g_Menu:CreateMenuItem` builds a pure Lua table the host cannot reach,
/// but `sub_826CE8D0` is handed the name, event type and 32-bit id in registers.
/// `sub_826CE110` (the `DeleteAllSpawnedMenuItems` wrapper) clears the capture — the one list
/// boundary the in-game and front-end populations share. The label arrives separately, through
/// the element tree, on the pool button's `Icon.Title`.
///
/// A row is committed through `RefiiHostPostFrontEndAction("MenuEvent:<name>:<type>:<id>")` —
/// the same `GUI:PushButtonEvent` the shipped `SelectMenuItem` would have made.
///
/// Returns the TOTAL row count regardless of `index`, so a caller sizes its loop from the first
/// call. `out_generation` is bumped on every spawn: equal generations mean the same list.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetMenuRow(uint32_t index, char* out_name,
                                                   uint32_t name_capacity, char* out_parent,
                                                   uint32_t parent_capacity, uint32_t* out_id,
                                                   int32_t* out_event_type,
                                                   uint64_t* out_generation,
                                                   int32_t* out_rating) {
    return refii::vfs::MenuRows(index, out_name, name_capacity, out_parent, parent_capacity,
                                out_id, out_event_type, out_generation, out_rating);
}

/// The SCREEN the captured rows belong to, or 0xFFFFFFFF when no in-game screen states one.
///
/// The capture is one list, so a template sourced `capture:Root` used to take whatever was
/// spawned last, whoever spawned it — the front end's `New Game` and `Continue` came up on the
/// real-estate screen above its own rows. This is the key that was missing: `manager+4` off the
/// in-game GUI, read by the payload at the boundary that clears the list. Compare it with the
/// screen a template is bound to and reject a population that belongs to another.
/// One captured row's ITEM HALF (ABI 270). Same total count as RefiiHostGetMenuRow.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetMenuRowItem(uint32_t index, char* out_icon, uint32_t icon_capacity,
                                                       int32_t* out_emphasis, uint32_t* out_words,
                                                       uint32_t word_capacity) {
    return refii::vfs::MenuRowItem(index, out_icon, icon_capacity, out_emphasis, out_words, word_capacity);
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetMenuScreenId(void) {
    return refii::vfs::MenuScreenId();
}

/// One captured row's DISPLAY LABEL — String2, the localised text with its decorations,
/// decoded from the wide staging string at capture. Returns the same total count as
/// RefiiHostGetMenuRow, so the two calls describe one list.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetMenuRowLabel(uint32_t index, char* out_label,
                                                        uint32_t label_capacity) {
    return refii::vfs::MenuRowLabel(index, out_label, label_capacity);
}



REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetGoldenCockInteraction(void) {
    auto* memory = SafeKernelMemory();
    if (memory == nullptr) return 0;
    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) return 0;
    const uint32_t root = GuestWordAt(base, refii::guest::Address(0x83496AB8u));
    const uint32_t game = LuaPlausible(root) ? GuestWordAt(base, root + 0xCu) : 0;
    const uint32_t state = LuaPlausible(game) ? GuestWordAt(base, game + 0xACu) : 0;
    if (!LuaPlausible(state)) return 0;
    const LuaValue globals = LuaRead(base, state + 72u);
    if (globals.tt != kLuaTTable || !LuaPlausible(globals.value)) return 0;
    const uint32_t count = GuestWordAt(base, globals.value + 8u);
    const uint32_t nodes = GuestWordAt(base, globals.value + 20u);
    if (!LuaPlausible(nodes) || count > 65536u) return 0;

    static constexpr char kTarget[] = "RefiiGoldenCockInteraction";
    static constexpr uint32_t kTargetLen = static_cast<uint32_t>(sizeof(kTarget) - 1u);

    auto read_sequence = [base](const uint32_t val_raw, const uint32_t val_tt) -> uint32_t {
        if (val_tt != kLuaTNumber) return 0u;
        float sequence = 0.0f;
        std::memcpy(&sequence, &val_raw, sizeof(sequence));
        return std::isfinite(sequence) && sequence >= 0.0f && sequence < 1000000.0f
            ? static_cast<uint32_t>(sequence) : 0u;
    };

    auto key_matches = [base](const uint32_t key_val, const uint32_t key_tt) -> bool {
        if (key_tt != kLuaTString || !LuaPlausible(key_val)) return false;
        if (GuestWordAt(base, key_val + 12u) != kTargetLen) return false;
        char buf[kTargetLen];
        CopyGuest(base, key_val + 16u, buf, kTargetLen);
        return std::memcmp(buf, kTarget, kTargetLen) == 0;
    };

    static uint32_t cached_state = 0u;
    static uint32_t cached_globals = 0u;
    static uint32_t cached_count = 0u;
    static uint32_t cached_nodes = 0u;
    static uint32_t cached_slot = UINT32_MAX;

    if (cached_state == state && cached_globals == globals.value &&
        cached_count == count && cached_nodes == nodes && cached_slot < count) {
        uint32_t slot_words[5] = {};
        CopyGuest(base, nodes + cached_slot * 20u, slot_words, sizeof(slot_words));
        if (key_matches(__builtin_bswap32(slot_words[2]), __builtin_bswap32(slot_words[3]))) {
            return read_sequence(__builtin_bswap32(slot_words[0]), __builtin_bswap32(slot_words[1]));
        }
        cached_slot = UINT32_MAX;
    }

    constexpr uint32_t kChunkNodes = 64u;
    uint32_t chunk[kChunkNodes * 5u];
    for (uint32_t base_i = 0u; base_i < count; base_i += kChunkNodes) {
        const uint32_t batch = std::min(kChunkNodes, count - base_i);
        CopyGuest(base, nodes + base_i * 20u, chunk, static_cast<std::size_t>(batch) * 20u);
        for (uint32_t j = 0u; j < batch; ++j) {
            const uint32_t* w = chunk + (j * 5u);
            if (!key_matches(__builtin_bswap32(w[2]), __builtin_bswap32(w[3]))) continue;
            cached_state = state;
            cached_globals = globals.value;
            cached_count = count;
            cached_nodes = nodes;
            cached_slot = base_i + j;
            return read_sequence(__builtin_bswap32(w[0]), __builtin_bswap32(w[1]));
        }
    }
    return 0;
}


REFII_HOST_ABI_EXPORT int RefiiHostGetPubGame(uint32_t* out,
                                              char* name,
                                              uint32_t name_capacity,
                                              char* variation,
                                              uint32_t variation_capacity) {
    if (out == nullptr) {
        return 0;
    }

    for (int i = 0; i < 6; ++i) {
        out[i] = 0;
    }

    if (name != nullptr && name_capacity > 0) {
        name[0] = '\0';
    }

    if (variation != nullptr && variation_capacity > 0) {
        variation[0] = '\0';
    }

    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0;
    }

    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0;
    }

    const auto read32 = [base](uint32_t address) -> uint32_t { return GuestWordAt(base, address); };

    const auto plausible = [](uint32_t pointer) {
        return pointer >= 0x10000u && pointer < 0xC0000000u;
    };

    const uint32_t state = read32(kPubGameManager + kPubGameStateOffset);
    const uint32_t profile = read32(kPubGameManager + kPubGameProfileOffset);

    out[0] = state;
    out[1] = plausible(profile) ? profile : 0u;

    if (out[1] != 0u) {
        // BIG ENDIAN, so the HIGH word is at the lower address. Reading these the other way round
        // turns 500 gold into 2,147,483,648 and the settlement would credit the difference.
        out[2] = read32(profile + kPubProfileGoldOffset);
        out[3] = read32(profile + kPubProfileGoldOffset + 4u);
        out[4] = read32(profile + kPubProfileDebtOffset);
        out[5] = read32(profile + kPubProfileDebtOffset + 4u);
    }

    const auto read_string = [&](uint32_t at, char* into, uint32_t capacity) {
        if (into == nullptr || capacity == 0) {
            return;
        }

        const uint32_t object = read32(at);
        if (!plausible(object)) {
            return;
        }

        const uint32_t text = read32(object);
        if (!plausible(text)) {
            return;
        }

        uint32_t i = 0;
        for (; i + 1 < capacity; ++i) {
            const char c = static_cast<char>(GuestByteAt(base, text + i));
            if (c == '\0') {
                break;
            }

            into[i] = c;
        }

        into[i] = '\0';
    };

    read_string(kPubGameManager + kPubGameNameOffset, name, name_capacity);
    read_string(kPubGameManager + kPubGameVariationOffset, variation, variation_capacity);
    return 1;
}

/// Godot plays the pub games: the guest's pump stops creating the Scaleform module and hands
/// the session to the host instead. See Fable2/src/vfs/src/hooks/pubgame_pump.cpp.
REFII_HOST_ABI_EXPORT int RefiiHostClaimPubGames(int claimed) {
    refii::vfs::ClaimPubGames(claimed != 0);
    return 1;
}

/// One fscommand from Godot's game. Kinds and argument slots are HostBridge.PubGameCommand;
/// the pump hands each to the branch of the guest's fscommand handler that would have taken it.
REFII_HOST_ABI_EXPORT int RefiiHostPostPubGameCommand(uint32_t kind,
                                                      const char* text,
                                                      double n0,
                                                      double n1,
                                                      double n2,
                                                      int64_t i0,
                                                      int64_t i1) {
    const double numbers[3] = {n0, n1, n2};
    const int64_t integers[2] = {i0, i1};
    refii::vfs::PostPubGameCommand(kind, text, numbers, integers);
    return 1;
}

/// What the pump told the movie since the last call; bits are HostBridge.PubGameEvent.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostTakePubGameEvents(void) {
    return refii::vfs::TakePubGameEvents();
}

/// What `sub_82EF18A0` hands the movie before `pubGame.Run`, read from the same places.
///
/// Fills 14 words: rank (int64 +0x110, high word first), the three per-game point slots
/// (int64 +0x118 + 8*i, `sub_82EE8770`), the tournament item bits (+0x35C, `sub_82EE88F0`), the
/// pad (mgr+116), the sound and music volumes as float bits (mgr+128/+132, 0..1), and the gold
/// and debt the session started from (mgr+96/+100). The name is the profile's UTF-16 string at
/// +8 (`sub_82EE8538`, handed over as a GFx StringW), written out as UTF-8; the language is the
/// two letters at mgr+104 after `sub_82467EF8`'s "sk" and missing-file fallbacks.
REFII_HOST_ABI_EXPORT int RefiiHostGetPubGameProfile(uint32_t* out,
                                                     char* name,
                                                     uint32_t name_capacity,
                                                     char* language,
                                                     uint32_t language_capacity) {
    if (out == nullptr) {
        return 0;
    }

    for (int i = 0; i < 14; ++i) {
        out[i] = 0;
    }

    if (name != nullptr && name_capacity > 0) {
        name[0] = '\0';
    }

    if (language != nullptr && language_capacity > 0) {
        language[0] = '\0';
    }

    auto* memory = SafeKernelMemory();
    uint8_t* base = memory != nullptr ? memory->virtual_membase() : nullptr;
    if (base == nullptr) {
        return 0;
    }

    const auto read32 = [base](uint32_t address) -> uint32_t { return GuestWordAt(base, address); };
    const uint32_t profile = read32(kPubGameManager + kPubGameProfileOffset);
    if (profile < 0x10000u || profile >= 0xC0000000u) {
        return 0;
    }

    out[0] = read32(profile + 0x110u);
    out[1] = read32(profile + 0x114u);
    for (uint32_t i = 0; i < 3; ++i) {
        out[2 + (i * 2)] = read32(profile + 0x118u + (i * 8u));
        out[3 + (i * 2)] = read32(profile + 0x11Cu + (i * 8u));
    }

    out[8] = read32(profile + 0x35Cu);
    out[9] = read32(kPubGameManager + 116u);
    out[10] = read32(kPubGameManager + 128u);
    out[11] = read32(kPubGameManager + 132u);
    out[12] = read32(kPubGameManager + 96u);
    out[13] = read32(kPubGameManager + 100u);

    if (name != nullptr && name_capacity > 1) {
        uint32_t written = 0;
        for (uint32_t i = 0; i < 64; ++i) {
            const uint32_t unit = (static_cast<uint32_t>(GuestByteAt(base, profile + 8u + i * 2u)) << 8) |
                                  GuestByteAt(base, profile + 9u + i * 2u);
            if (unit == 0u) {
                break;
            }

            char encoded[3];
            uint32_t length = 0;
            if (unit < 0x80u) {
                encoded[length++] = static_cast<char>(unit);
            } else if (unit < 0x800u) {
                encoded[length++] = static_cast<char>(0xC0u | (unit >> 6));
                encoded[length++] = static_cast<char>(0x80u | (unit & 0x3Fu));
            } else {
                encoded[length++] = static_cast<char>(0xE0u | (unit >> 12));
                encoded[length++] = static_cast<char>(0x80u | ((unit >> 6) & 0x3Fu));
                encoded[length++] = static_cast<char>(0x80u | (unit & 0x3Fu));
            }

            if (written + length + 1 > name_capacity) {
                break;
            }

            for (uint32_t k = 0; k < length; ++k) {
                name[written++] = encoded[k];
            }
        }

        name[written] = '\0';
    }

    if (language != nullptr && language_capacity > 2) {
        language[0] = static_cast<char>(GuestByteAt(base, kPubGameManager + 104u));
        language[1] = static_cast<char>(GuestByteAt(base, kPubGameManager + 105u));
        language[2] = '\0';
    }

    return 1;
}







}  // extern "C"
