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


/// The abilities screen's spell-assignment mode — the guest's own byte at `screen14+620`.
///
/// The only three writers are the ctor (0), `sub_826C2480` (1, via Lua UI event 23 off an
/// A-press on a spell row) and `sub_826C25C0` (0, on code 37 or deactivate) — the byte IS the
/// mode. Not inferrable from element state: the blade widget's `Adjuster` components are
/// authored-active in `abilitiesscreen.bgf`, so they read as open the moment the screen is.
///
/// Returns 1 in assignment mode, 0 on the normal list, -1 when the screen object does not
/// exist (never pushed yet, or the map walk failed).
REFII_HOST_ABI_EXPORT int RefiiHostGetAbilitiesMode(void) {
    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return -1;
    }

    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return -1;
    }

    const auto read32 = [base](uint32_t at) { return GuestWordAt(base, at); };
    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };

    const uint32_t gui = read32(refii::guest::Address(0x83496B08u));
    if (!plausible(gui) || read32(gui) != refii::guest::Address(0x82001610u)) {
        return -1;
    }

    const uint32_t owner = read32(gui + 28u);
    if (!plausible(owner)) {
        return -1;
    }

    // The id -> screen-handler map at owner+68 — same read-only, step-bounded walk the
    // preview-object export uses (node +0 left, +8 right, +12 key, +16 value; end at +72).
    const uint32_t end_node = read32(owner + 72u);
    if (!plausible(end_node)) {
        return -1;
    }

    constexpr uint32_t kAbilitiesScreenId = 14u;
    uint32_t node = read32(end_node + 4u);
    for (uint32_t step = 0; step < 64u && plausible(node) && node != end_node; ++step) {
        const uint32_t key = refii::guest::ScreenIdToTu1(read32(node + 12u));
        if (key == kAbilitiesScreenId) {
            const uint32_t handler = read32(node + 16u);
            if (!plausible(handler)) {
                return -1;
            }

            return GuestByteAt(base, handler + 620u) != 0 ? 1 : 0;
        }

        node = read32(node + (kAbilitiesScreenId < key ? 0u : 8u));
    }

    return -1;
}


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


/// THE VILLAGER CARD'S SUBJECT (screen 10): three words — known, the subject's component-20 name
/// key (`+48`) and its rename byte (`+34`). The card's rename prompt (`elements.buttons`) is on
/// slide 1 iff `sub_823A3C40` holds: the byte set and the key not one of the five
/// `TEXT_CREATURE_NAME_CHILDSPLAYCHARITY_*` (0x826cd14c..84) — the host compares the key.
/// The subject is the entity at `screen+28` (`sub_826CCC88`; 0x826ccfd0). Plain reads.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetQueryCard(uint32_t* out_words, uint32_t word_capacity) {
    if (out_words == nullptr || word_capacity < 3u) {
        return 0u;
    }

    out_words[0] = out_words[1] = out_words[2] = 0u;
    auto* memory = SafeKernelMemory();
    const uint8_t* base = memory != nullptr ? memory->virtual_membase() : nullptr;
    if (base == nullptr) {
        return 0u;
    }

    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };
    const uint32_t screen = ScreenObject(base, 10u);
    const uint32_t subject = plausible(screen) ? GuestWordAt(base, screen + 28u) : 0u;
    const uint32_t record = plausible(subject) ? EntityComponent(base, subject, 20u) : 0u;
    if (!plausible(record)) {
        return 0u;
    }

    out_words[0] = 1u;
    out_words[1] = GuestWordAt(base, record + 48u);
    out_words[2] = GuestByteAt(base, record + 34u);
    return 1u;
}

/// The OPTIONS screen's settings — pages 1 and 2, all of it plain loads.
///
/// Nothing here needs the guest thread: page 1's three accessors are each a field read behind
/// a component walk.
///
/// Bases differ per row. Four values live on the local player's component 33; SUBTITLES lives
/// on the GUI manager — `*(*(*(0x83496B08+32)+68)+4)` — a different root object entirely.
///
/// Breadcrumb size is a FLOAT, not an index. `sub_829BE5F8` walks component 33's owner to
/// component 162 and answers `byte[+331] ? flt_83319198 : 0.0f`; the row then picks the last of
/// {0.0, 0.5, 1.0, 1.5, 2.0} that is <= the value. `flt_83319198` is written by the commit
/// path, so it is read, never assumed.
///
/// Fills 6 words: 0 known · 1 subtitles · 2 tutorial boxes · 3 multiplayer orbs (0..2) ·
/// 4 auto-joinable · 5 camera look inverted; and one float: the breadcrumb size.
REFII_HOST_ABI_EXPORT int RefiiHostGetOptions(uint32_t* words, uint32_t word_capacity,
                                              float* out_breadcrumb) {
    if (out_breadcrumb != nullptr) *out_breadcrumb = 0.0f;

    auto* memory = SafeKernelMemory();
    if (memory == nullptr) return 0;
    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) return 0;

    const auto read32 = [base](uint32_t at) { return GuestWordAt(base, at); };
    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };
    const auto word = [words, word_capacity](uint32_t slot, uint32_t value) {
        if (words != nullptr && slot < word_capacity) words[slot] = value;
    };

    const uint32_t hero = ResolvePlayerHero(base);
    const uint32_t settings = hero != 0u ? EntityComponent(base, hero, 33u) : 0u;
    if (settings == 0u) {
        word(0, 0u);
        return 0;
    }

    word(0, 1u);

    // SUBTITLES — the GUI manager's own byte, not component 33's.
    const uint32_t gui = read32(refii::guest::Address(0x83496B08u));
    const uint32_t owner = plausible(gui) ? read32(gui + 32u) : 0u;
    const uint32_t block = plausible(owner) ? read32(owner + 68u) : 0u;
    word(1, plausible(block) ? GuestByteAt(base, block + 4u) : 0u);

    word(2, GuestByteAt(base, settings + 40u));                        // TutorialTextEnabled
    word(3, read32(settings + 72u));                                   // LivePresenceMode 0..2
    word(4, read32(settings + 76u) != 0u ? 1u : 0u);                   // MultiplayerJoinable
    word(5, GuestByteAt(base, settings + 42u));                        // CameraLookInverted

    // BREADCRUMB — component 162 on the object component 33 points at.
    const uint32_t linked = read32(settings + 320u);
    const uint32_t object = plausible(linked) ? read32(linked) : 0u;
    if (plausible(object) && (GuestByteAt(base, object + 144u) & 0x40u) != 0u) {
        const uint32_t trail = EntityComponent(base, object, 162u);
        if (trail != 0u && GuestByteAt(base, trail + 331u) != 0u && out_breadcrumb != nullptr) {
            const uint32_t raw = read32(refii::guest::Address(0x83319198u));
            float value = 0.0f;
            std::memcpy(&value, &raw, sizeof(value));
            *out_breadcrumb = value;
        }
    }

    return 1;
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
    if (out_gamma != nullptr) *out_gamma = 0.0f;
    if (out_sfx != nullptr) *out_sfx = 0.0f;
    if (out_music != nullptr) *out_music = 0.0f;
    if (out_speech != nullptr) *out_speech = 0.0f;
    if (out_speaker != nullptr) *out_speaker = 0u;

    auto* memory = SafeKernelMemory();
    if (memory == nullptr) return 0;
    const uint8_t* base = memory->virtual_membase();
    if (base == nullptr) return 0;

    constexpr uint32_t kOptionsScreenId = 18u;
    const uint32_t screen = ScreenObject(base, kOptionsScreenId);
    if (screen == 0u) return 0;

    const auto read_float = [base](uint32_t at) {
        const uint32_t word = GuestWordAt(base, at);
        float value = 0.0f;
        std::memcpy(&value, &word, sizeof(value));
        return value;
    };

    if (out_gamma != nullptr) *out_gamma = read_float(screen + 312u + 0x30u);
    if (out_sfx != nullptr) *out_sfx = read_float(screen + 408u + 0x2Cu);
    if (out_music != nullptr) *out_music = read_float(screen + 408u + 0x30u);
    if (out_speech != nullptr) *out_speech = read_float(screen + 408u + 0x34u);
    if (out_speaker != nullptr) *out_speaker = GuestWordAt(base, screen + 408u + 0x38u);
    return 1;
}

}  // namespace refii::fable2::bridge

extern "C" {

/// One page of the options screen AS THE GUEST HOLDS IT — its row cursor and every row widget's
/// own state — so the host paints the page's captions and pips from the data point the guest's
/// handler moves, never from a record of its own.
///
/// The screen's page group is at `screen+28` (`sub_826D9AC0` zeroes its timer there; it is the
/// `*(float*)this <= 0.5` gate of `sub_829907F0`) and its pages are the vector at `group+12..16`
/// (`screen+40/44`), one pointer per page in screen order: Game (inline at `screen+72`, vtable
/// `off_820F03EC`), Controls (`screen+184`), Video (`screen+312`), Audio (`screen+408`). Every
/// page keeps a keyed widget map at `page+28` — `sub_82484B70` builds its header node at
/// `page+32`, the count is `page+36` — and the selected row's key at `page+40`:
/// `sub_829C0438(page+28, n)` stores `*(map+12) = n`, the `a1[10]` each page handler reads on
/// 28/29 (`sub_829BFA28` page 1, `sub_829C02D8` page 2, `sub_829C0B58` page 3, `sub_829C1668`
/// page 4; the handler's `this` is the page — page 1's ctor writes `screen+112 = -1`).
/// A row's widget is found the way `sub_829C18B8` finds it, the map's own lower_bound
/// (`sub_82A177D8`): nodes are {left +0, parent +4, right +8, key +12, widget +16, nil byte +25}.
/// A pickbox keeps its index at `widget+36` (`sub_828820B0` steps it) and a slider its 0..1
/// value at `widget+40` — the field page 4 copies into its own +44..+52 on every 30/31
/// (`sub_829C1488(page, 0)`) and page 3 copies into its +48 only on 36 (`sub_829C07D0`), which
/// is why a pip read from the page fields stood still while gamma was edited.
///
/// `page` is the page's index in the vector. Fills `out_cursor` with the selected key (-1 before
/// the page has been shown) and, per row, `indices[n]` / `values[n]` with the widget's +36 / +40;
/// a row with no widget keeps -1 / 0. Returns the map's row count, 0 when the screen or the page
/// is not live. Guest memory is only read.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetOptionsPage(uint32_t page, int32_t* out_cursor,
                                                       int32_t* indices, float* values,
                                                       uint32_t capacity) {
    if (out_cursor != nullptr) *out_cursor = -1;
    for (uint32_t n = 0; n < capacity; ++n) {
        if (indices != nullptr) indices[n] = -1;
        if (values != nullptr) values[n] = 0.0f;
    }

    auto* memory = SafeKernelMemory();
    if (memory == nullptr) return 0u;
    const uint8_t* base = memory->virtual_membase();
    if (base == nullptr) return 0u;

    constexpr uint32_t kOptionsScreenId = 18u;
    const uint32_t screen = ScreenObject(base, kOptionsScreenId);
    if (screen == 0u) return 0u;

    const auto read32 = [base](uint32_t at) { return GuestWordAt(base, at); };
    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };

    const uint32_t pages_begin = read32(screen + 40u);
    const uint32_t pages_end = read32(screen + 44u);
    if (!plausible(pages_begin) || pages_end < pages_begin) return 0u;
    const uint32_t page_count = (pages_end - pages_begin) >> 2;
    if (page_count > 8u || page >= page_count) return 0u;
    const uint32_t object = read32(pages_begin + 4u * page);
    if (!plausible(object)) return 0u;

    if (out_cursor != nullptr) *out_cursor = static_cast<int32_t>(read32(object + 40u));

    const uint32_t head = read32(object + 32u);
    const uint32_t rows = read32(object + 36u);
    if (!plausible(head) || rows > 8u) return 0u;

    for (uint32_t n = 0; n < rows && n < capacity; ++n) {
        // `sub_82A177D8`: from the root, remember the last node whose key is >= n.
        const auto key = [&](uint32_t node) { return static_cast<int32_t>(read32(node + 12u)); };
        uint32_t best = head;
        uint32_t node = read32(head + 4u);
        for (uint32_t step = 0; step < 64u && plausible(node) && GuestByteAt(base, node + 25u) == 0u;
             ++step) {
            if (key(node) >= static_cast<int32_t>(n)) {
                best = node;
                node = read32(node);
            } else {
                node = read32(node + 8u);
            }
        }
        if (best == head || key(best) != static_cast<int32_t>(n)) continue;

        const uint32_t widget = read32(best + 16u);
        if (!plausible(widget)) continue;
        if (indices != nullptr) indices[n] = static_cast<int32_t>(read32(widget + 36u));
        if (values != nullptr) {
            const uint32_t raw = read32(widget + 40u);
            float value = 0.0f;
            std::memcpy(&value, &raw, sizeof(value));
            values[n] = value;
        }
    }

    return rows;
}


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

    auto* memory = SafeKernelMemory();
    if (memory == nullptr) return 0;
    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) return 0;

    const auto read32 = [base](uint32_t at) { return GuestWordAt(base, at); };
    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };

    const uint32_t gui = read32(refii::guest::Address(0x83496B08u));
    if (!plausible(gui) || read32(gui) != refii::guest::Address(0x82001610u)) return 0;

    const uint32_t screen = read32(gui + 56u);
    if (out_screen_id != nullptr && plausible(screen)) *out_screen_id = refii::guest::ScreenIdToTu1(read32(screen + 4u));

    const uint32_t mgr = read32(gui + 28u);
    if (plausible(mgr)) {
        if (out_modal_id != nullptr) *out_modal_id = read32(mgr + 44u);
        if (out_modal_mode != nullptr) *out_modal_mode = read32(mgr + 40u);
    }

    const uint32_t tab = read32(gui + 76u);
    if (out_current_tab != nullptr && plausible(tab)) *out_current_tab = read32(tab + 4u);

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


/// Every Gameface presentation the guest currently has live — HUD, menus and front end.
///
/// ONE REGISTRY, NO SPECIAL CASES. The three owners keep their `CPresentation*` in three
/// different places (`wrapper+20` for the front end, `GUI+32 -> +4` for the HUD,
/// `mgr+12+4*id` for the menus), but every one of them is also appended to a single array on
/// the AKPlayer at `GUI+16`. Enumerating that array means the host never has to know which
/// kind of screen it is looking at — and `GUI+16` is a BASE-class field, zeroed in
/// `sub_823710A8` and populated by base-class code, so unlike `GUI+188` it survives the
/// object swap when the game takes the GUI over.
///
/// The array is DENSE: removal (`sub_82BEDC90`) memmoves the tail down and decrements the
/// count, so there are no holes to skip and indices are not stable across removals.
///
/// WHETHER IT IS ACTUALLY SHOWING is a separate question from whether it is live, and this
/// answers both. In game the guest keeps `pausemainmenu.bgf` and `menucycler.bgf` in the
/// registry permanently with valid roots while neither is on screen, so a host that draws
/// everything live puts a closed pause menu over the running game.
///
/// The gate is the ROOT ELEMENT's own `active` bit, read straight out of
/// `CPresentation::Update` (`sub_822AC880`):
///
///     822ac9c4  lwz    r4, 0x1F4(r30)     ; root = *(pres + 500)
///     822ac9d4  lhz    r11, 0x1C(r4)      ; the flags halfword
///     822ac9d8  rlwinm r10, r11, 0,18,18  ; bit 18 MSB-first == 0x2000
///     822ac9e0  beq    cr6, loc_822AC9EC  ; clear -> skip the entire tree walk
///
/// It is bit `0x2000` (`active`) and NOT `0x1000` (`globalactive`). That distinction is the
/// whole trap: the flag writer is a plain mask set/clear with no cross-linking, and the only
/// code that clears `0x1000` lives inside the tree walk that this gate skips — so a hidden
/// presentation keeps `globalactive` set on its root forever. Following `0x1000` here would
/// report every closed menu as visible.
///
/// `pres+873` is checked too, but it means FROZEN rather than hidden: non-zero returns before
/// the per-frame lists are wiped, so the presentation holds last frame's content instead of
/// becoming empty.
///
/// Five words per presentation — {address, root, name offset, state, active count} — where
/// state bit 0 is "root active", bit 1 is "frozen". The active count is the guest's own
/// answer: `pres+84` is a 48-byte array rebuilt every frame with exactly the globally-active
/// elements, so its count (at `pres+124`) is zero for a screen that is contributing nothing.
///
/// The names are written
/// into <paramref name="names"/> as NUL-separated ASCII. The NAME is the only discriminator
/// there is: every presentation shares one vtable (`off_82006D48`), so the class cannot tell
/// the HUD from a menu; the string at `presentation+12` can. It is an AKString — `char*` at
/// +12, u16 length at +16 — and it holds the path the factory was handed, e.g. the one ending
/// `HUD.bgf`. Match on a SUFFIX rather than the whole string: the path is built by
/// `LHFile_MakePathOSConformant` and its prefix and slash direction are not established.
///
/// Returns the number of live presentations, which may exceed what fitted.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetPresentations(uint32_t* words, uint32_t word_capacity,
                                   char* names, uint32_t name_capacity) {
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
        return pointer >= 0x10000u && pointer < 0xC0000000u && (pointer & 3u) == 0u;
    };

    const uint32_t gui = GuestWordAt(base, refii::guest::Address(0x83496B08u));
    if (!plausible(gui)) {
        return 0;
    }

    const uint32_t player = read32(gui + 16u);
    if (!plausible(player)) {
        return 0;
    }

    const uint32_t array = read32(player + 72u);
    const uint32_t count = read32(player + 80u);
    if (!plausible(array)) {
        return 0;
    }

    // A ceiling on a count read out of guest memory, so a corrupted word cannot walk off.
    constexpr uint32_t kMaxPresentations = 256u;
    constexpr uint32_t kMaxNameChars = 260u;

    uint32_t found = 0;
    uint32_t chars = 0;

    // The headless presentations (hooks/gui_headless_presentation.cpp) are in no kernel list, so
    // the array never holds them; the payload states each one's life. Listed after the array,
    // with state bit 3 (8) saying so: a headless root carries no flags of the file's, so its
    // `active` is the file's authored root (set, bit 0), and the draw and update bytes are the
    // guest's own writes to the real CPresentation (+872 vf +92, +873 vf +100).
    uint32_t headless[kMaxPresentations] = {};
    const uint32_t headless_count =
        std::min<uint32_t>(refii::vfs::ToldHeadlessLive(headless, kMaxPresentations), kMaxPresentations);
    const uint32_t listed = std::min<uint32_t>(count, kMaxPresentations);

    for (uint32_t i = 0; i < listed + headless_count; ++i) {
        const bool is_headless = i >= listed;
        const uint32_t presentation = is_headless ? headless[i - listed] : read32(array + i * 4u);
        if (!plausible(presentation)) {
            continue;
        }

        // Null-checked: the pool is installed through a pointer to the +492 subobject, so
        // during load a live presentation can have no root.
        const uint32_t root = read32(presentation + 492u + 8u);

        uint32_t offset = 0xFFFFFFFFu;
        const uint32_t text = read32(presentation + 12u);
        const uint16_t length = GuestHalfAt(base, presentation + 16u);

        if (plausible(text) && length > 0 && length < kMaxNameChars) {
            offset = chars;
            for (uint16_t c = 0; c < length; ++c) {
                if (names != nullptr && chars < name_capacity) {
                    names[chars] = static_cast<char>(GuestByteAt(base, text + c));
                }
                ++chars;
            }
            if (names != nullptr && chars < name_capacity) {
                names[chars] = '\0';
            }
            ++chars;
        }

        // Is it SHOWING? The root's own `active` bit, and the freeze byte.
        uint32_t state = is_headless ? 9u : 0u;
        if (plausible(root) && !is_headless) {
            const uint16_t flags = GuestHalfAt(base, root + 0x1Cu);
            if ((flags & 0x2000u) != 0u) {
                state |= 1u;
            }
        }
        // The two presentation-level suppression bytes, INVERTED — 0 is live, 1 is parked.
        // The constructor zeroes both, so a presentation is born visible.
        //
        //   +0x369 (873) gates the per-frame UPDATE. `CPresentation::Update` reads it first
        //                (`lbz r11, 0x369(r30)` at 0x822AC890) and returns immediately.
        //   +0x368 (872) gates the SCENE DRAW. `CScene`'s slot-5 fetches the owning
        //                presentation from `scene+4` and calls its vtable +0x60
        //                (`sub_822CD108`, `lbz r3, 0x368(r3); blr`), branching past the draw
        //                when it is non-zero.
        //
        // The pause menu and the menu cycler are loaded and then written (1,1); the HUD's
        // loader never touches either byte.
        if (GuestByteAt(base, presentation + 873u) != 0u) {
            state |= 2u;
        }
        if (GuestByteAt(base, presentation + 872u) != 0u) {
            state |= 4u;
        }

        // The guest's own count of globally-active elements this frame — zero for a screen
        // that is drawing nothing. Reported alongside the flag, not instead of it.
        const uint32_t active_count = read32(presentation + 124u);

        if (words != nullptr && (found * 5u + 4u) < word_capacity) {
            words[found * 5u] = presentation;
            words[found * 5u + 1u] = plausible(root) ? root : 0u;
            words[found * 5u + 2u] = offset;
            words[found * 5u + 3u] = state;
            words[found * 5u + 4u] = active_count;
        }
        ++found;
    }

    return found;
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

/// THE INVENTORY SCREEN'S MODE — 1 Items, 3 Weapons, 4 Clothing, 0 when unknown.
///
/// Screen 15 is not three screens, it is one with a mode word, and the whole list changes with
/// it. `sub_829B0A58` reads it and branches: mode 1 spawns the item headers (`sub_829B1578`),
/// mode 3 the `Melee`/`Ranged` pair (`sub_829B1890`), and the shared row builder
/// `sub_829B1968` then buckets each item by category — `Category == 1 -> 3`, `<= 16 || > 24 ->
/// 1`, else `4` — and keeps only the bucket matching the mode.
///
/// The guest reads it as `*(*sub_8243BD60(guiMgr + 68, &15) + 372)`. `sub_8243BD60` is
/// `std::map<int, Screen*>::operator[]` — it INSERTS a default when the key is absent
/// (`sub_8243C198` at 0x8243BE3C), so it must not be called from here. The descent is
/// reproduced read-only instead: node `+0` left, `+4` parent, `+8` right, `+12` key, `+16`
/// value, `+25` the nil byte, with the head at `map + 4` and the root at `head[1]`.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetInventoryScreenMode(void) {
    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0;
    }

    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0;
    }

    const auto read32 = [base](uint32_t address) -> uint32_t { return GuestWordAt(base, address); };
    const auto plausible = [](uint32_t at) { return at >= 0x10000u && at < 0xC0000000u; };

    const uint32_t gui = read32(refii::guest::Address(0x83496B08u));
    const uint32_t manager = plausible(gui) ? read32(gui + 28u) : 0u;
    const uint32_t map = plausible(manager) ? manager + 68u : 0u;
    const uint32_t head = map != 0u ? read32(map + 4u) : 0u;
    if (!plausible(head)) {
        return 0;
    }

    constexpr int32_t kInventoryScreenKey = 15;

    // lower_bound, exactly the loop at 0x8243BD7C — descend left while the node's key is at or
    // above the one wanted, remembering the last such node.
    uint32_t candidate = head;
    uint32_t node = read32(head + 4u);
    for (int guard = 0; guard < 64 && plausible(node); ++guard) {
        if (GuestByteAt(base, node + 25u) != 0u) {
            break;
        }

        const int32_t key =
            static_cast<int32_t>(refii::guest::ScreenIdToTu1(read32(node + 12u)));
        if (key >= kInventoryScreenKey) {
            candidate = node;
            node = read32(node);
        } else {
            node = read32(node + 8u);
        }
    }

    // The guest would insert here; we simply have no answer.
    if (candidate == head ||
        static_cast<int32_t>(refii::guest::ScreenIdToTu1(read32(candidate + 12u))) !=
            kInventoryScreenKey) {
        return 0;
    }

    const uint32_t screen = read32(candidate + 16u);
    if (!plausible(screen)) {
        return 0;
    }

    return read32(screen + 372u);
}

/// THE LOGBOOK OPENED ON ANOTHER PLAYER — an orb's View Stats. 1 when it is, else 0.
///
/// The orb box's answer (`sub_8281E410`, bit 4) looks the player up by XUID and calls
/// `sub_823C48D8(gui, member + 0xA0)`, which stores that stats object at logbook `screen+24` and
/// the mode 2 at `screen+4` (vtable 0x820D0110 slot +32, `stw r4,4(r3)`). The logbook's open
/// (`sub_826D8DD8`) reads the mode: 2 repopulates `'LogbookMenuOrb'` and fills the stats page
/// (`sub_829BAEB8`) from `*(screen+24)` instead of the hero's own.
///
/// That object's accessors (vtable 0x820A9B6C): slot 0 `*(this + 8 + 4*id)` for ids below 124
/// (0x82390C18, `addi r11,r4,2; slwi; lwzx`), slot 1 `*(this + 504 + 4*id)` for the rest, slot 2
/// the name at `this+4`, an 8-bit string (`sub_82B3F968` widens `**handle` byte by byte). The
/// counters are what the peer's type-11 reply copied in (`sub_822F8F38`).
REFII_HOST_ABI_EXPORT int RefiiHostGetLogbookOrbView(int32_t* stats, uint32_t stats_capacity,
                                                     char* name, uint32_t name_capacity) {
    if (name != nullptr && name_capacity != 0u) {
        name[0] = '\0';
    }

    auto* memory = SafeKernelMemory();
    uint8_t* base = memory != nullptr ? memory->virtual_membase() : nullptr;
    if (base == nullptr) {
        return 0;
    }

    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };
    constexpr uint32_t kLogbookScreen = 17u;
    constexpr uint32_t kOrbMode = 2u;
    constexpr uint32_t kCounters = 124u;

    const uint32_t screen = ScreenObject(base, kLogbookScreen);
    if (screen == 0u || GuestWordAt(base, screen + 4u) != kOrbMode) {
        return 0;
    }

    const uint32_t viewed = GuestWordAt(base, screen + 24u);
    if (!plausible(viewed)) {
        return 0;
    }

    if (stats != nullptr) {
        const uint32_t count = stats_capacity < kCounters ? stats_capacity : kCounters;
        for (uint32_t id = 0; id < count; ++id) {
            stats[id] = static_cast<int32_t>(GuestWordAt(base, viewed + 8u + 4u * id));
        }
    }

    if (name != nullptr && name_capacity != 0u) {
        WriteOut(ReadGuestString(base, viewed + 4u), name, name_capacity);
    }

    return 1;
}

REFII_HOST_ABI_EXPORT int RefiiHostGetInGameScreen(uint32_t* out) {
    if (out == nullptr) {
        return 0;
    }

    for (int i = 0; i < 36; ++i) {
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

    auto read32 = [base](uint32_t address) -> uint32_t { return GuestWordAt(base, address); };

    auto plausible = [](uint32_t pointer) {
        return pointer >= 0x10000u && pointer < 0xC0000000u;
    };

    const uint32_t gui = read32(refii::guest::Address(0x83496B08u));
    if (!plausible(gui)) {
        return 0;
    }

    out[0] = gui;
    out[1] = read32(gui);

    // THE BASE GUI ONLY — the construction the running game uses, vtable 0x82001610, written by
    // the base ctor `sub_823710A8` at 0x8237111C and left in place by `Game_InitDatabases`. The
    // front end's derived construction publishes the same global with vtable 0x820A924C, and
    // its +56 is not a screen manager.
    if (refii::guest::ToTu1(out[1]) != 0x82001610u) {
        return 0;
    }

    const uint32_t manager = read32(gui + 56u);
    if (!plausible(manager)) {
        return 0;
    }

    out[2] = manager;

    // NOT RANGE-CHECKED TO 0..29 HERE. 31 is the guest's own "no screen up" and the caller
    // needs to see it; clamping it into the array's range would report the pause menu as open
    // for a player who is simply walking around.
    out[3] = refii::guest::ScreenIdToTu1(read32(manager + 4u));

    // The thirty per-screen slots, ID order. `sub_823DCBE0` indexes them as `a1[id + 3]`, i.e.
    // manager + 0x0C + 4*id, for id < 30.
    //
    // REPORTED BY TU1 ID in both builds. Without the title update there are twenty-nine, keyed
    // by ids one lower from 13 up, and TU1's id 13 has no slot at all -- so each TU1 id is
    // looked up at the running build's own slot and 13 reads as empty there.
    for (uint32_t id = 0; id < 30u; ++id) {
        const uint32_t slot = refii::guest::ScreenManagerSlot(id);
        out[4 + id] = slot != 0u ? read32(manager + slot) : 0u;
    }

    // The shared slot. Screens not in `sub_823DCDA0`'s dedicated list take turns in this one,
    // so a presentation found here belongs to whichever ID currently owns it.
    out[34] = refii::guest::ScreenIdToTu1(read32(manager + refii::guest::ScreenManagerField(0x98u)));
    out[35] = read32(manager + refii::guest::ScreenManagerField(0x9Cu));
    return 1;
}

/// The LIVE attribute values of every element on the active screen.
///
/// This is what a .bgf alone cannot tell you. The shipped file holds the authored
/// attributes and the slides that override them, but the screen's Lua then moves and
/// hides things at runtime: Page.Initialize does `setAttribute(DimensionsImage,
/// "opacity", 0)`, Page.ArrangeItemsVertically writes "position.y" per item, DisplayBox
/// writes "textstring". A host that reads only the file draws all of that where the file
/// put it — which is a dialog panel sitting over the main menu that the game has hidden.
///
/// Layout verified directly, not taken second-hand (sub_822848E0, and sub_82284948 for
/// the value offset):
///
///   base  = (*(u16*)(elem + 28) & 1) ? elem + 68 : elem + 32
///   count = *(u8*)(elem + 31)
///   record = 8 bytes; id = *(u32*)(rec + 0) >> 5; VALUE = *(u32*)(rec + 4)
///
/// `ids` are sdbm hashes of the attribute names (sub_82189140), which is exactly what
/// Engine_GameHash.Sdbm computes — the caller passes them so the hash lives in one place.
///
/// Emits TWO words per (element, id) in walk order: the raw value and 1/0 for present.
/// The value is raw bits; a float attribute is a big-endian float, already swapped here.
/// Returns the number of ELEMENTS walked.
/// Reads named attributes off every element of one presentation.
///
/// <paramref name="requested_presentation"/> is a `CPresentation*` from
/// <see cref="RefiiHostGetPresentations"/>, or 0 for the front end's active screen; the
/// front-end chain alone cannot reach the HUD, whose whole-HUD hide is `opacity` 0 on one group.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetUiAttributes(uint32_t requested_presentation,
                                  const uint32_t* ids, uint32_t id_count,
                                  uint32_t* out, uint32_t out_capacity) {
    if (ids == nullptr || id_count == 0) {
        return 0;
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
        return pointer >= 0x10000u && pointer < 0xC0000000u && (pointer & 3u) == 0u;
    };

    uint32_t presentation = requested_presentation;
    if (presentation == 0u) {
        const uint32_t gui = GuestWordAt(base, refii::guest::Address(0x83496B08u));
        if (!plausible(gui)) {
            return 0;
        }

        const uint32_t active = read32(gui + 188u);
        if (!plausible(active)) {
            return 0;
        }

        presentation = read32(active + 20u);
    }

    if (!plausible(presentation)) {
        return 0;
    }

    const uint32_t root = read32(presentation + 492u + 8u);
    if (!plausible(root)) {
        return 0;
    }

    // One attribute of one element, or "absent".
    auto find = [&](uint32_t element, uint32_t id, uint32_t* value) -> bool {
        const uint16_t flags = static_cast<uint16_t>(read32(element + 28u) >> 16);
        const uint32_t records = (flags & 1u) != 0 ? element + 68u : element + 32u;
        const uint32_t count = GuestByteAt(base, element + 31u);

        for (uint32_t i = 0; i < count; ++i) {
            const uint32_t record = records + i * 8u;
            if ((read32(record) >> 5) == id) {
                *value = read32(record + 4u);
                return true;
            }
        }

        return false;
    };

    constexpr uint32_t kMaxElements = 16384u;

    uint32_t found = 0;
    uint32_t element = root;

    while (element != 0 && found < kMaxElements) {
        if (!plausible(element)) {
            break;
        }

        // Each row leads with the element address and its name hash, so the caller can check
        // its ordinal join against the element walk (a separate call the tree may change
        // between).
        const uint32_t stride = 2u + id_count * 2u;
        const uint32_t row = found * stride;
        if (out != nullptr && (row + 1u) < out_capacity) {
            out[row] = element;
            out[row + 1u] = read32(element);  // the element's name hash
        }

        for (uint32_t i = 0; i < id_count; ++i) {
            const uint32_t slot = row + 2u + i * 2u;
            uint32_t value = 0;
            const bool present = find(element, ids[i], &value);
            if (out != nullptr && (slot + 1u) < out_capacity) {
                out[slot] = value;
                out[slot + 1u] = present ? 1u : 0u;
            }
        }

        ++found;

        const uint32_t child = read32(element + 20u);
        if (plausible(child)) {
            element = child;
            continue;
        }

        // Bounded: a torn tree whose parent links form a cycle would otherwise hold the
        // caller here for ever.
        int climbed = 0;
        while (element != 0) {
            if (element == root || ++climbed > 16384) {
                element = 0;
                break;
            }

            const uint32_t sibling = read32(element + 16u);
            if (plausible(sibling)) {
                element = sibling;
                break;
            }

            const uint32_t parent = read32(element + 12u);
            element = plausible(parent) ? parent : 0;
        }
    }

    return found;
}

/// The clothing screen's mannequin — the `CreatureHeroMannequin*` screen 16 spawns at open and
/// dresses on a press (and, in the remaster, on `Inventory:tryon`). 0 when the screen is not up.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetClothingMannequin(void) {
    return refii::vfs::ClothingMannequinSnapshot();
}

/// The 3D PREVIEW OBJECT the current in-game screen shows — the spinning weapon or item.
///
/// There is no mesh element: the ring's interior is a plain transform anchor and the guest
/// spawns a real scene entity at it. Everything needed to draw it is in a 128-byte plain
/// struct (no vptr) built by `sub_82536B68`, at a fixed offset in the screen handler. Six
/// screens have one:
///
///   id  8 receive-items   handler+96    anchor "Foreground.SpinningCube.Cube"
///   id 15 items/weapons   handler+128   anchor "Foreground.Book.Pages.Page1.Contents.
///   id 22 shop            handler+160          ModelHider.model_proxy.model"
///   id 25 gift giving     handler+128
///   id 26 item selection  handler+128
///   id 27 decoration      handler+128
///
/// Fields from previewObj: +0 the previewed entity, **+64 the SPAWNED byte**, +68 render id,
/// +80 GUIScreenTranslationOffset, +96 GUIScreenRotationOffset, +112 GUIScreenScaleMultiplier,
/// +120 GUIScreenRotationAxis, **+124 the model resource-name hash**.
///
/// "Is something shown" is +64, not +124: the hash is sticky, since `sub_828C3FD8` clears only
/// +64 and sets +68 to -1. The hash is `rex_lhResourceName_ComputeHash(lowercase(path))` — the
/// currency the model index keys on, not an index.
///
/// The handler comes out of the guest's own screen map at `guiOwner+68` (a std::map keyed by
/// screen id: node +0 left, +4 parent, +8 right, +12 key, +16 value; the end node is at
/// `guiOwner+72`). Walked READ-ONLY and step-bounded rather than calling `sub_8236FFC0`,
/// because this runs on the host thread.
///
/// Returns the screen id whose preview is live, or 0.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetUiPreviewObject(uint32_t* out_model_hash,
                                                           uint32_t* out_entity,
                                                           float* out_values,
                                                           uint32_t value_count) {
    if (out_model_hash != nullptr) *out_model_hash = 0;
    if (out_entity != nullptr) *out_entity = 0;

    auto* memory = SafeKernelMemory();
    if (memory == nullptr) return 0;
    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) return 0;

    const auto read32 = [base](uint32_t at) { return GuestWordAt(base, at); };
    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };
    const auto read_float = [base](uint32_t at) {
        const uint32_t word = GuestWordAt(base, at);
        float value = 0.0f;
        std::memcpy(&value, &word, sizeof(value));
        return value;
    };

    const uint32_t gui = read32(refii::guest::Address(0x83496B08u));
    if (!plausible(gui) || read32(gui) != refii::guest::Address(0x82001610u)) return 0;

    const uint32_t manager = read32(gui + 56u);
    const uint32_t owner = read32(gui + 28u);
    if (!plausible(manager) || !plausible(owner)) return 0;

    const uint32_t screen_id = refii::guest::ScreenIdToTu1(read32(manager + 4u));
    uint32_t preview_offset = 0;
    switch (screen_id) {
        case 8u: preview_offset = 96u; break;
        case 22u: preview_offset = 160u; break;
        // Clothing (16) keeps its preview at the same +128 as the gift family: its back
        // handler `sub_826D2560` clears it with `sub_828C3FD8(screen + 128)` at 0x826d280c.
        case 15u: case 16u: case 25u: case 26u: case 27u: preview_offset = 128u; break;
        default: return 0;  // this screen has no preview object
    }

    // The screen -> handler map, descended by key. Bounded: a mid-edit tree must not hang.
    const uint32_t end_node = read32(owner + 72u);
    if (!plausible(end_node)) return 0;
    uint32_t node = read32(end_node + 4u);  // the header's parent is the root
    uint32_t handler = 0;
    for (uint32_t step = 0; step < 64u && plausible(node) && node != end_node; ++step) {
        const uint32_t key = refii::guest::ScreenIdToTu1(read32(node + 12u));
        if (key == screen_id) {
            handler = read32(node + 16u);
            break;
        }

        node = read32(node + (screen_id < key ? 0u : 8u));
    }

    if (!plausible(handler)) return 0;

    const uint32_t preview = handler + preview_offset;
    if (GuestByteAt(base, preview + 64u) == 0u) return 0;  // nothing spawned — the panel is empty

    if (out_model_hash != nullptr) *out_model_hash = read32(preview + 124u);
    if (out_entity != nullptr) *out_entity = read32(preview);

    // translation xyz, rotation xyz, scale, rotation axis — in the struct's own order.
    if (out_values != nullptr) {
        const uint32_t offsets[] = { 80u, 84u, 88u, 96u, 100u, 104u, 112u, 120u };
        for (uint32_t i = 0; i < value_count && i < 8u; ++i) {
            out_values[i] = i == 7u
                ? static_cast<float>(static_cast<int32_t>(read32(preview + offsets[i])))
                : read_float(preview + offsets[i]);
        }
    }

    return screen_id;
}

}  // extern "C"
