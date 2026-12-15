// refii — Fable 2's entries of the payload/host C ABI.
//
// The contract is core/payload_bridge.h's, which this includes: C linkage, explicit-width
// scalars, no ownership crossing. These are the entries whose state is Fable 2's (refii_vfs):
// its movies, effects, appearances, menus, co-op screens and sampled pages. The shared entries
// (voice capture, the tick queue, mods, player state, the relay, consent, names, the mouse's
// turn, host assets) are in that header and their state in refii_runtime.

#pragma once

#include "core/payload_bridge.h"

#ifdef __cplusplus
extern "C" {
#endif

void refii_bridge_new_game_result(uint32_t success);
void refii_bridge_new_game_generation(void);

/// The front end's subtitles setting as the guest last stated it: 1 on, 0 off, -1 unknown.
void refii_bridge_front_end_note_subtitles(int32_t state);

/// Which pause tabs the guest's own predicate (`sub_826B83D0`) answered yes for, bit N = tab N
/// for N in 2..8. The predicate runs in the payload, on the guest thread; the answer is read by
/// the host bridge, so it has to cross here rather than by C++ symbol.
void refii_bridge_note_pause_tabs(uint32_t mask);

/// Local co-op split screen IN EFFECT (the switch, local co-op, and player two's Player built
/// with its own camera manager), stated by the pump each guest tick; read by the host bridge's
/// RefiiHostGetCoopSession word [12].
void refii_bridge_note_coop_split_in_effect(int32_t in_effect);

/// The pause minimap's quest markers as the guest states them (hooks/gui_pause_hooks.cpp): the
/// pass begins (the table empties), then one note per marker — `token` 0 Quest, 1 QuestExit,
/// 2 QuestGiver (`Foreground.ReusableTokens.<name>`), and the world point it projects.
void refii_bridge_pause_markers_begin(void);
void refii_bridge_pause_marker_note(uint32_t token, float x, float y, float z);

// The targeting highlight colour the guest states. Wrappers: refii::vfs::NoteHighlight* in
// vfs_hooks_private.h. Same direction of travel, same reason — the table is in refii_vfs
// (src/core/target_highlight_state.cpp). RGBA packed big-endian, R in the top byte.
void refii_bridge_note_highlight_colour(uint32_t component, uint32_t rgba);
// Who targets each thing, as lhECTargeted_SetTargetedByPlayer leaves its two bytes (+0x21 player
// one, +0x22 player two): mask bit 0 player one, bit 1 player two, 0 drops the thing. `interact`:
// the targeted component raises the shared "Interact" icon (+0x27). The host copies them out as
// (thing, mask) pairs (RefiiHostGetTargetedBy); `interact_only` keeps the icon raisers.
void refii_bridge_note_targeted_by(uint32_t thing, uint32_t mask, int32_t interact);
int32_t refii_bridge_targeted_by(uint32_t* out_pairs, int32_t capacity_pairs, int32_t interact_only);

// Each renderable's stated appearance. Wrappers: refii::vfs::NoteAppearance / ForgetAppearance
// in vfs_hooks_private.h; the table is in refii_vfs (src/core/entity_appearance_state.cpp).
// Words, as the guest keeps them on CECGraphicAppearance (offsets from the component):
//   0 alpha +112, 1 camera alpha +116, 2 scale +108 (float bits),
//   3..6 tint +80, +84, +88, +92 (float bits, memory order),
//   7 flags: kAppearanceDrawable = +197 non-zero, kAppearanceSaturation = +196 non-zero,
//     kAppearanceNoAlphaDepth = +192 non-zero (the definition's DisableAlphaDepthWrites, vf8
//     `sub_825720A8` 0x825721b8 `stb r3, 0xC0(r31)`; disc `sub_82546D50` 0x82546e60).
enum {
  kAppearanceWords = 8,
  kAppearanceFlags = 7,
  kAppearanceDrawable = 1,
  kAppearanceSaturation = 2,
  kAppearanceNoAlphaDepth = 4,
};
void refii_bridge_note_appearance(uint32_t component, const uint32_t* words);
void refii_bridge_forget_appearance(uint32_t component);

// Part morphs & texture layers live in unified src/runtime/src/core/stated_appearance.cpp
// (`core/payload_bridge.h`). Constants below remain for existing hook arrays.

// The dead creatures the guest leaves lying: `CECCreature_FinishDeath` ran on the CECCreature
// (component 20) since its constructor. Wrappers: refii::vfs::NoteCreatureCorpse /
// ForgetCreatureCorpse in vfs_hooks_private.h; table in src/core/creature_corpse_state.cpp.
void refii_bridge_note_creature_corpse(uint32_t creature);
void refii_bridge_forget_creature_corpse(uint32_t creature);
int32_t refii_bridge_creature_left_corpse(uint32_t creature);
enum {
  kPartMorphParts = 24,
  kPartMorphTargets = 16,
};


// Each character's texture work as the guest states it. Wrappers: refii::vfs::BeginTextureLayers
// / NoteTextureLayers; table in src/core/texture_layer_state.cpp. A layer is kTextureLayerWords
// words: 0 texture id, 1 blend mode (0 opaque, 1 alpha, 2 additive, 3 blend-factor, 4 masked),
// 2 weight (float bits), 3 has-tint, 4 tint bytes B G R A (memory order) — an overlay's spec
// texture id instead —, 5 brightness (float bits), 6 bump texture id (overlays only).
// `kind` 0 is a composite stated to `sub_825B38B0`, layer 0 the base. `kind` 1 is the OVERLAY
// list sent as command type 14 through `sub_8222AAC8`: scars and blend-mode-0 morphs, drawn
// over the finished material; texture id is the overlay's diffuse.
// `kind` 2 is a WHOLE-ENTITY SWAP (`sub_825B7100`, the shadow creature's and component 192's):
// original 0 every diffuse map, 1 every specular map, 2 every normal map; one layer, the
// replacement at weight 1.
// `begin` drops what the entity stated before.
enum {
  kTextureLayerWords = 7,
  kTextureLayersPerTexture = 16,
  kTextureLayerTextures = 40,
};

// Decals are unified in src/runtime/src/core/stated_world.cpp (core/payload_bridge.h).
enum {
  kDecalWords = 16,
};

// FX mesh particle descriptors & twin tint/alpha state are unified in
// src/runtime/src/core/stated_world.cpp (core/payload_bridge.h).

// The pub-game seam. The host claims the guest's pub-game module and posts the fscommands
// Godot's game issues; the pump replacement (Fable2/src/vfs/src/hooks/pubgame_pump.cpp, on the guest's render
// thread) drains them into the guest's own handlers and reports back what the movie would have
// been told. State in src/core/pubgame_state.cpp. `numbers` is 3 doubles, `integers` 2.
int32_t refii_bridge_pubgame_claimed(void);
int32_t refii_bridge_pubgame_take_command(uint32_t* kind, char* text, size_t text_capacity,
                                          double* numbers, int64_t* integers);
void refii_bridge_pubgame_note_event(uint32_t bits);
// The manager's state as its SetState stated it, and the session it stated beside it: the profile
// (0 none), the game and variation, 18 words (gold, debt, then RefiiHostGetPubGameProfile's 14), the
// profile's name in UTF-8 and the two-letter language.
void refii_bridge_pubgame_stated_state(uint32_t state);
void refii_bridge_pubgame_stated_session(uint32_t profile, const char* game, const char* variation,
                                         const uint32_t* words, const char* name, const char* language);

// Keyed form. The capture is ONE list, so without a key a template sourced `capture:Root`
// takes whatever was spawned last, whoever spawned it — the front end's rows once appeared on
// the real-estate screen. `screen_id` is `manager+4` off the in-game GUI, read at the
// boundary; 0xFFFFFFFF means "no in-game screen states this population" (the front end).
void refii_bridge_menu_spawn_begin_for(uint32_t screen_id);

// Labelled form: String2 (display text) decoded from UTF-16BE at capture.
void refii_bridge_menu_spawn_row_labelled(const char* name, const char* parent, uint32_t id,
                                          int32_t event_type, int32_t rating,
                                          const char* label);

// The row just spawned: its String3 icon (SpawnButton's r6), and, for an item row, the item the row
// builder `sub_826CE230` was handed (hooks/item_rows_stated.cpp) or the item its ticket was filed
// against — record, instance, count, category, viewed. `item_flags`: kMenuRowItem, kMenuRowViewed.
void refii_bridge_menu_spawn_row_item(const char* icon, uint32_t item_flags, uint32_t record,
                                      uint32_t item, uint32_t count, uint32_t category);

// The mark `g_Menu:SetItemEmphasisByIndex()` states for the row just spawned (Float1, 0..3).
void refii_bridge_menu_row_emphasis_last(int32_t level);

// `g_Menu:SetItemEmphasis()` (`sub_823DFA98`: String1, Float1): the mark of the captured row so named.
void refii_bridge_menu_row_emphasis_named(const char* name, int32_t level);

// THE SPAWN SINK (state in src/core/guest_tick_pump_state.cpp), for the host's run of an online joiner's shop
// (hooks/coop_shop_for_joiner.cpp): `begin` opens it on this thread — every refii_bridge_menu_spawn_* /
// row_emphasis_* call above then goes into it, not into the capture; `end` closes it and makes its rows the
// wire text of core/joiner_shop_statement.h (a statement holding only rows), returning that text's size; `read`
// copies at most `capacity` bytes of it into `out` and returns how many. Not nested.
void refii_bridge_menu_sink_begin(void);
uint32_t refii_bridge_menu_sink_end(void);
uint32_t refii_bridge_menu_sink_read(char* out, uint32_t capacity);

enum {
  kMenuRowItem = 1,    // the row stands for an inventory item
  kMenuRowViewed = 2,  // that item's `+0x14` byte was set when the row was built
  kMenuRowCounted = 4, // count / category / viewed are the row builder's (not only the ticket's)
};
// Menu capture settle bracket: `spawn_begin` marks the rows partial, `_settle` clears it.
void refii_bridge_menu_settle(void);
// The open GUI's owner: 1 when PLAYER TWO owns it (the guest's `sub_8236E400`), else 0. Set by the
// payload once per guest tick, read by the host bridge (RefiiHostGetMenuOwner).
void refii_bridge_set_menu_owner_two(int32_t two);
int32_t refii_bridge_menu_owner_two(void);
// The player whose expression wheel is open (the record id its open stated), 0 for none: set and
// cleared by the open / close hooks (mod_events.cpp), read by the host
// (RefiiHostGetExpressionWheelPlayer).
void refii_bridge_set_expression_wheel_player(int32_t player);
int32_t refii_bridge_expression_wheel_player(void);
// A region exit refused `player` (1 or 2) because their partner was out of range (the travel
// rule, coop_hero_hooks.cpp). Once per approach; read-and-cleared by the host
// (RefiiHostTakeExitRefused) as a mask, bit 0 player one, bit 1 player two.
void refii_bridge_note_exit_refused(int32_t player);
int32_t refii_bridge_take_exit_refused(void);
// The things whose use prompt answers player two (coop_hero_hooks.cpp), published by the payload
// once a frame; the host copies them out (RefiiHostGetPlayerTwoPrompts). Returns the count.
// The things whose use prompt shows this frame and which players see it (bit 0 player one, bit 1
// player two: the guest's own in-range test run for each), published by coop_hero_hooks.cpp.
void refii_bridge_set_prompt_masks(const uint32_t* things, const uint8_t* masks, int32_t count);
// Online: this machine's player stands waiting at a region exit for their partner (the travel
// rule). Set by the payload once a frame; the host restates it to the peer (RefiiHostGetExitWaiting).
void refii_bridge_set_exit_waiting(int32_t waiting);
// The online joiner used a region exit at this guest position (coop_hero_hooks.cpp, the exit's
// fire on a joiner). Each use bumps the sequence; the host restates the newest to the peer
// (RefiiHostGetExitRequest), whose exit update fires the exit standing there.
void refii_bridge_set_exit_request(float x, float y, float z);
uint32_t refii_bridge_exit_request(float* out_xyz);
int32_t refii_bridge_exit_waiting(void);
int32_t refii_bridge_prompts_two(uint32_t* out, int32_t capacity);
// The things only player two sees (player one's half hides their icon).
int32_t refii_bridge_prompts_one_hidden(uint32_t* out, int32_t capacity);
// Player two's own hold-to-use meter (coop_hero_hooks.cpp): the fraction 0..1 and whether A is held.
void refii_bridge_player_two_hold_state(float fraction, int32_t pressed);
void refii_bridge_player_two_hold(float* fraction, int32_t* pressed);
// Player two's own hold prompt (coop_hero_hooks.cpp): up, its guest world point and title (UTF-8).
void refii_bridge_player_two_hold_prompt(int32_t up, const float* at, const char* title);
int32_t refii_bridge_player_two_hold_prompt_get(float* at, char* title, uint32_t capacity);
// Local co-op: the use prompt text the OTHER player (not the one the guest's prompt is for) would be
// shown, per thing (coop_hero_hooks.cpp, the dry pass): `thing \t player \t title` lines.
void refii_bridge_set_prompt_titles(const char* text);
// Property notices for the host (hooks/src/property_hooks.cpp): kind 0 a rented home fell into
// disrepair (its tenants stop paying), 1 repaired, 2 not enough gold to repair, 3 nothing to repair.
void refii_bridge_property_notice_post(uint64_t uid);
void refii_bridge_property_notice_post_kind(int32_t kind, uint64_t uid);
int32_t refii_bridge_property_notice_take(int32_t* kind, uint64_t* uid);
uint32_t refii_bridge_prompt_titles(char* out, uint32_t capacity);
// Player two's household actions for the co-op peer to run (mod_events.cpp, the core Lua's
// Refii._household): the joiner's estate actions, gifts, furniture and bed for the host, the host's
// kept gifts for the joiner. `<action>:<uid hex>:<value>`, oldest first; take returns the length,
// 0 when none.
void refii_bridge_estate_intent_post(const char* text);
uint32_t refii_bridge_estate_intent_take(char* out, uint32_t capacity);
int32_t refii_bridge_menu_populating(void);


// THE ENTITY MANAGER AND ITS LEVEL BYTE (src/core/guest_tick_pump_state.cpp, hooks/entity_manager_stated.cpp):
// the manager lhGameInit_CreateGameSystems built, `+0xA8` as the level activation and unload store it, and
// its destructor. Guest thread writes; any thread reads.
void refii_bridge_entity_manager_made(uint32_t manager);
void refii_bridge_entity_manager_level(uint32_t manager, uint32_t active);
void refii_bridge_entity_manager_gone(uint32_t manager);
uint32_t refii_bridge_entity_manager(void);
int32_t refii_bridge_level_active(void);

// THE LOADING SCREEN'S TAKE-DOWN REQUEST (same file, hooks/loading_request_stated.cpp): the screen
// `sub_82361458` asked to come down. One take per request across the host step finisher and the guest's
// own take-down; take answers 1 only to the caller that took it. Pending: asked and not yet taken.
// Latched: the screen the pump latched done itself (the joiner's finish), whose later request no guest
// take-down can answer.
void refii_bridge_loading_screen_requested(uint32_t screen);
void refii_bridge_loading_screen_taken_down(uint32_t screen);
int32_t refii_bridge_take_loading_screen_request(uint32_t screen);
int32_t refii_bridge_loading_screen_request_pending(uint32_t screen);
void refii_bridge_loading_screen_latched(uint32_t screen);

// Loose-asset and VFS gates. Wrappers: refii::vfs::* in loose_asset_hooks.h.
//
// int32_t rather than bool: a one-byte C++ bool and a C _Bool agree on the ABIs we build
// for, but this header is the one place that must not depend on them continuing to.
int32_t refii_bridge_vfs_loose_asset_override_tracing_enabled(void);
int32_t refii_bridge_vfs_tracing_enabled(void);
int32_t refii_bridge_vfs_verbose_io_tracing_enabled(void);
int32_t refii_bridge_vfs_loose_gameface_binary_overrides_enabled(void);

// STRINGS ARE WRITTEN INTO A CALLER BUFFER, never returned.
//
// Every one of these returns the length the value NEEDS, whether or not it fitted, and
// writes at most `capacity` bytes. A caller that gets back more than it offered retries
// with a bigger buffer — see the wrappers. Returning a std::string instead would allocate
// on one side of the boundary and free on the other, which is the one thing this ABI
// cannot do.
size_t refii_bridge_vfs_loose_asset_root(char* out, size_t capacity);
size_t refii_bridge_vfs_normalize_loose_asset_key(const char* key, size_t length,
                                                  char* out, size_t capacity);

// Search roots are enumerated rather than returned as a container, for the same reason.
uint32_t refii_bridge_vfs_loose_asset_search_root_count(void);
size_t refii_bridge_vfs_loose_asset_search_root(uint32_t index, char* out, size_t capacity);

int32_t refii_bridge_vfs_should_defer_loose_bank_container(const char* path, size_t length);

//
void refii_bridge_publish_hero_derived(const void* sampled);
void refii_bridge_hero_derived_snapshot(void* out);
/// The same walk with each record's ITEM INSTANCE: five words per record {recordId, count,
/// category, viewed, item} — the item at `node+8`, the guest address the dye layers key on
/// (kItemDyeLayerWords). The snapshot call returns the record count and
/// copies as many whole records as fit.
void refii_bridge_publish_hero_inventory_items(const uint32_t* words, uint32_t count);
uint32_t refii_bridge_hero_inventory_items_snapshot(uint32_t* out, uint32_t word_capacity);
/// Player 1's or 2's inventory as the pump last walked it (SamplePlayerInventories), whoever's menus
/// are open: four words per record {recordId, count, category, flags}, flags bit 0 viewed and bit 1
/// worn. Publishing never bumps the UI generation (no menu lists it). The snapshot call returns the
/// record count, 0 for any other player, and copies as many whole records as fit.
void refii_bridge_publish_player_inventory(int32_t player, const uint32_t* words, uint32_t count);
uint32_t refii_bridge_player_inventory_snapshot(int32_t player, uint32_t* out, uint32_t word_capacity);
/// THE TITLE RECORD a stats component holds, as the guest stored it at c57+0x5C. Three writers, each stated
/// by its hook (mod_events.cpp): the setter `Lua_Stats_SetTitleRecord(c57, &name)` (TU1 0x824D8568 / disc
/// 0x8249F6E0; `std r26,0x5C(r30)` 0x824D8608 / 0x8249F780, only for a title the hero has unlocked; called
/// by the title deed 0x8296CD98 / 0x828E9480 and from Lua), the stats' own load CECStats_vf9 (`stw
/// r10,0x5C(r17)` 0x824DCAD0 / 0x824A3360) and the stats constructor (`stw r30,0x5C(r31)` with r30 = 0,
/// 0x824D5594 / 0x8249C73C). `refii_bridge_title_record` answers 0 for a component never stated.
void refii_bridge_state_title_record(uint32_t stats, uint32_t record);
uint32_t refii_bridge_title_record(uint32_t stats);

/// 1 while a captured menu row stands for the inventory item `item` (its guest address), else 0
/// (guest_tick_pump_state.cpp; refii::vfs::MenuRowsHoldItem).
int32_t refii_bridge_menu_rows_hold_item(uint32_t item);

/// The attribute `name` staged for the menu chunk about to run (gui_menu_chunks.cpp): 1 and its text
/// (NUL-terminated, cut to `text_capacity`) and number, else 0. Either out may be null.
int32_t refii_bridge_staged_menu_attribute(const char* name, char* text, uint32_t text_capacity, float* number);

// The rest of the pump's sampled pages, on the same terms as the two above: the payload
// samples on the guest thread and publishes, the host asks for the one row it is showing.
// Each POD goes over as const void* because its definition is in hero_derived.h, which is
// C++; the host casts it back. "sell" is int32_t rather than bool for the reason the
// contract gives at the top of this file.

/// The highlighted row Godot's list states for an in-game screen (screen 0 clears): what the
/// guest's `g_Menu:GetHighlightedMenuItemData()` reader `sub_826C1B50` answers with instead of
/// asking its hidden Lua menu. Name and label are copied, NUL-terminated, at most 127 bytes.
void refii_bridge_set_stated_highlight(uint32_t screen, int32_t event_type, int32_t id,
                                       const char* name, const char* label);
/// Copies the statement out; false when none stands.
bool refii_bridge_get_stated_highlight(uint32_t* screen, int32_t* event_type, int32_t* id,
                                       char* name, char* label, uint32_t capacity);
/// The name the guest spawned the row with id `id` under, among the LAST rows it spawned: the
/// trailing run of the capture whose event type is `event_type`. The furniture screen's list is
/// spawned onto the capture without a population boundary (its rows follow the previous
/// screen's), so its rows are that trailing run and are not keyed by screen. False when none.
bool refii_bridge_menu_last_spawned_row_name(int32_t event_type, uint32_t id, char* name,
                                             uint32_t capacity);
/// The fold depth of Godot's list for one screen (TU1 in-game id, or 1010 the front end's main
/// menu): how many open folders the highlighted row sits below the root. 0 clears. The guest's
/// `g_Menu:IsHighlightedItemAtRoot()` readers answer "at root" for depth 0 or none stated.
void refii_bridge_set_list_fold_depth(uint32_t screen, uint32_t depth);
uint32_t refii_bridge_list_fold_depth(uint32_t screen);
// EACH HERO'S OWNED PROPERTIES (src/core/property_list_state.cpp), as the guest's own calls state them
// (hooks/src/property_list_hooks.cpp): keyed by the owner's CECPlayerProperties (hero component 69) and the
// building's UID. A record's fields are "PlayerBuildingData"'s (the guest's serializer `sub_828CE118`
// names them: +0/+4 BuildingID, +8 Name, +12 IsMaritalHome, +13 IsRentalProperty, +14 Dungeon, +15 IsHome,
// +18 HasTenants, +19 HasWorkers, +28 Income, +44 CurrentValue, +48 BoughtFor).
enum {
  REFII_PROPERTY_MARITAL = 1u << 0,
  REFII_PROPERTY_RENTED = 1u << 1,
  REFII_PROPERTY_DUNGEON = 1u << 2,
  REFII_PROPERTY_HOME = 1u << 3,
  REFII_PROPERTY_TENANTS = 1u << 4,
  REFII_PROPERTY_WORKERS = 1u << 5,
};
enum {
  REFII_PROPERTY_FIELD_TENANTS = 0,
  REFII_PROPERTY_FIELD_WORKERS = 1,
  REFII_PROPERTY_FIELD_VALUE = 2,
  REFII_PROPERTY_FIELD_INCOME = 3,
};
typedef struct RefiiStatedProperty {
  uint64_t uid;
  uint32_t flags;    // REFII_PROPERTY_*
  int32_t income;    // +28
  int32_t value;     // +44
  int32_t bought;    // +48
  char name[96];     // +8, the BuildingName tag
} RefiiStatedProperty;
/// Forgets every property of `props` (the loader empties the list, the component is destroyed).
void refii_bridge_property_list_clear(uint32_t props);
/// States one property of `props`, told by `record` (the guest's own record, 0 for none).
void refii_bridge_property_list_put(uint32_t props, uint32_t record, const RefiiStatedProperty* property);
void refii_bridge_property_list_remove(uint32_t props, uint64_t uid);
/// Sets or clears one REFII_PROPERTY_* flag of `props`' property `uid`.
void refii_bridge_property_list_flag(uint32_t props, uint64_t uid, uint32_t flag, int32_t on);
/// One field (REFII_PROPERTY_FIELD_*) of the property `record` was told with.
void refii_bridge_property_list_record_field(uint32_t record, int32_t field, int32_t value);
/// `props`' properties in UID order, as many as fit; returns how many it holds.
uint32_t refii_bridge_property_list_snapshot(uint32_t props, RefiiStatedProperty* out, uint32_t capacity);

// What the guest TELLS a presentation's elements (refii_bridge_told_*) is shared state: its
// entries are in core/payload_bridge.h, its queues in src/runtime/src/core/told_statements.cpp.

void refii_bridge_stage_menu_attribute(const char* name, size_t name_length,
                                       const char* text, size_t text_length,
                                       float number, int32_t is_number);

// The runner the two stagers feed. Pointer and length, not std::string: the chunk text is
// carried verbatim and the host copies it into its own queue.
void refii_bridge_run_menu_chunk(const char* chunk, size_t length, uint32_t presentation);

/// How many rows `presentation`'s current populate stated on its ROOT — `SpawnButton`s since its
/// `DeleteAllSpawnedMenuItems` / `RepopulateMenuFromPopulationScript` / script init, `String4`
/// "Root" or none, one per name, saved and restored by `PushMenuState` / `PopMenuState`. The
/// shipped `CountSpawnedItems` counts exactly `MenuRoot.ChildItems`.
uint32_t refii_bridge_menu_root_rows(uint32_t presentation);

/// The 1-based place, in `presentation`'s current populate, of the row its last `SpawnButton`
/// named — the shipped `GetLastItemIndex` (`NumberOfItems - 1`, the root item taking index 0),
/// which is the index `SetItemEmphasisByIndex` then names. 0 when nothing was spawned.
uint32_t refii_bridge_menu_last_spawn_ordinal(uint32_t presentation);

/// `String2` as `presentation`'s last `GetMenuItemDataByName` wrote it — the named row's text tag
/// in its current populate (`SpawnButton`, then the refresh statements), else "No Text Tag".
/// Taken once; false when that statement has not run since.
bool refii_bridge_menu_by_name_text_tag(uint32_t presentation, char* out, size_t capacity);

// PLAYER TWO BROUGHT A HERO (src/core/hero_partners.cpp): a character from a save, standing in their
// own hero's body, rather than the plain henchman. THE ONE STATEMENT every hero-only feature keys on
// (the dog, the household, property, per-hero opinion, crime, deeds, progression, shops, the pause
// book): the plain henchman gets none of them, as on the 360. Set by the pump's CoopHeroBody action
// (the host's own pick locally; the joiner's `coop.hero=` online), cleared with the co-op session.
// The payload's hooks read it as RefiiCoopGetOwnHero (guest_tick_pump.cpp).
int32_t refii_bridge_two_is_hero(void);
void refii_bridge_two_is_hero_set(int32_t on);

// HERO IDENTITY AND PARTNERSHIPS (src/core/hero_partners.cpp), Fable 3's player-to-player marriage
// and business partnership: a hero's id (48 bits, kept with its save; 0 not yet known), made once by
// the machine that plays the hero; a partnership in both partners' stores (1 business, 2 married);
// a building's co-owner (the world's, player one's store) and the gold owed to an absent partner.
uint64_t refii_bridge_hero_id(int32_t player);
void refii_bridge_hero_id_ensure(int32_t player);
int32_t refii_bridge_partner_kind(int32_t player, uint64_t other);
// The partnership between the two heroes in the game (both stores agree), 0 none.
int32_t refii_bridge_partnership(void);
int32_t refii_bridge_partnership_set(int32_t kind);
uint64_t refii_bridge_coowner(uint64_t uid);
void refii_bridge_coowner_set(uint64_t uid, uint64_t id);
int32_t refii_bridge_owed(uint64_t id);
void refii_bridge_owed_add(uint64_t id, int32_t gold);

// THE OWNERSHIP MARKS of the multiplayer save (src/core/mpsave_marks.cpp, rules core/mpsave_marks_rule.h):
// the game bought (owned 1, `price` paid) or sold (0) building `uid` for player `player`'s hero; the hero
// who owns `uid` while not in the game (0 none) — `present_owner` the player whose property list holds it,
// and 1 drops the claim (the game's file wins) with the visitor owed what they paid; the game married
// (1) or parted (0) player `player`'s hero and villager `villager`; whether that hero may marry them; the name
// kept in this world for hero `id` (its length into `out`, 0 none).
void refii_mpsave_property_changed(int32_t player, uint64_t uid, int32_t owned, int32_t price);
uint64_t refii_mpsave_absent_claimant(uint64_t uid, int32_t present_owner);
int32_t refii_mpsave_visitor_name(uint64_t id, char* out, uint32_t capacity);
void refii_mpsave_spouse_changed(int32_t player, uint64_t villager, int32_t married);
int32_t refii_mpsave_may_marry(int32_t player, uint64_t villager);

// ONE-TIME COLLECTABLES PER PLAYER (src/core/coop_collectables.cpp): silver keys by entity address and
// UniqueID; a player's taking is that hero's took mark in this world. The mask is bit 0 player one, bit 1
// player two.
void refii_bridge_collectable_track(uint32_t address, uint64_t uid);
void refii_bridge_collectable_forget(uint32_t address);
uint32_t refii_bridge_collectable_mask(uint64_t uid);
void refii_bridge_collectable_take(int32_t player, uint64_t uid);
// - THE TOOK MARKS (core/mpsave_marks_rule.h): whether `player`'s hero has opened the silver-key chest or taken
//   the silver key with UniqueID `uid` in this world, and the mark that they have.
int32_t refii_bridge_took(int32_t player, uint64_t uid);
void refii_bridge_take(int32_t player, uint64_t uid);
// - the host reads (address, mask) pairs of the tracked keys someone has taken; returns the pairs.
uint32_t refii_bridge_collectable_masks(uint32_t* out, uint32_t capacity);

// A VILLAGER'S OPINION OF PLAYER TWO (src/core/coop_opinion.cpp), by the opinion component's
// address: the component's per-hero regions in guest byte order (mod_events.cpp kOpinionRegions),
// starting with +24..+64 (base and current axes) then +176..+236 (the five modifier lists).
#define REFII_OPINION_BLOCK_BYTES 208
int32_t refii_bridge_opinion_two_load(uint32_t component, uint8_t* out);
void refii_bridge_opinion_two_store(uint32_t component, const uint8_t* in);
void refii_bridge_opinion_two_forget(uint32_t component);
// Hero one's slot (the player record `players`'s +108 holder) as our readers must see it on any
// thread: an opinion scope for hero two lends it to hero two for one guest call
// (refii_bridge_hero_slot_lend / _return); a read overlapping a lend answers the real holder.
void refii_bridge_hero_slot_lend(uint32_t real_holder);
void refii_bridge_hero_slot_return(void);
uint32_t refii_bridge_hero_one_holder(const uint8_t* base, uint32_t players);
// Hero one's real holder while the calling thread has the slot lent, else 0.
uint32_t refii_bridge_hero_slot_lent_here(void);

// PLAYER TWO'S SPLIT-SCREEN HUD (src/core/coop_hud_two.cpp): their targeted readout and d-pad
// icons, from the guest's own builders and driver called for hero two (hooks/guest_tick_pump.cpp,
// hooks/p2_targeted_stated.cpp).
// - the pump states the d-pad each tick (known 0 off split screen; icons: up, left, down, right);
void refii_bridge_player_two_hud_state(int32_t known, const char* const* icons);
// - the readout as the driver published it: 12 words in RefiiHostGetTargetedQuery's layout (null:
//   no living citizen in focus) and the title the publisher composes; known 0 off split screen;
void refii_bridge_player_two_targeted_state(int32_t known, const uint32_t* words, const char* title);
// - the host reads the title then the four icon paths, newline-separated, and the targeted
//   entity; returns 1 when stated.
uint32_t refii_bridge_player_two_hud(uint32_t* target, char* out, uint32_t capacity);
// - the host reads the readout's 12 words; returns 12 when stated, else 0.
uint32_t refii_bridge_player_two_targeted(uint32_t* words, uint32_t capacity);
// - nonzero while player two's d-pad fill runs (the shared tutorial calls are skipped); the
//   payload's own (the pump sets it, coop_hero_hooks.cpp reads it).
int32_t refii_bridge_dpad_query_two(void);

// Safe C-linkage queries for stated appearance & highlights in Fable 2 (P4.2 / P4.3).
int32_t refii_bridge_fable2_stated_appearance_for(uint32_t component, uint32_t* out_words);
uint32_t refii_bridge_fable2_stated_highlight_for(uint32_t component);
void refii_bridge_fable2_clear_appearance_and_highlights(void);

// THE LOADING SCREEN'S TEXT (src/core/loading_text_state.cpp), as the screen's own calls state it
// (hooks/loading_screen_stated.cpp):
// - made: a constructor ran — its manager, whether it draws the banner, its level name and its
//   text (UTF-8, either may be empty); tips are on in every constructor.
// - gone: the screen's destructor.
// - overlay: the manager's set-text call; taken when that manager made the stated screen.
// - tip: the tag the screen's tip draw resolved, with the index and count it selected from.
// - spinner: one spinner draw.
// - read: six words (tip index, tip count, tip tag, spinner frame = draws less one, tips,
//   banner) and the level name then the overlay as two NUL-terminated strings; 0 with no screen.
void refii_bridge_loading_text_made(uint32_t manager, uint32_t screen, int32_t banner, const char* level,
                                    const char* overlay);
void refii_bridge_loading_text_gone(uint32_t screen);
int32_t refii_bridge_loading_text_overlay(uint32_t manager, const char* text);
void refii_bridge_loading_text_tip(uint32_t screen, uint32_t key, uint32_t index, uint32_t count);
void refii_bridge_loading_text_spinner(uint32_t screen);
int32_t refii_bridge_loading_text_read(uint32_t* out_words, char* text, uint32_t capacity);

// EACH SPELL MANAGER'S D-PAD SLOTS (src/core/spell_slots_state.cpp), as the guest's validator leaves the
// table (hooks/spell_slots_stated.cpp): keyed by the manager's owner entity (manager+4), five slots, -1
// empty. A new manager is stated at once (its constructor's reset ends in the validator); the read
// answers 0 before an owner's first statement.
void refii_bridge_spell_slots_stated(uint32_t owner, uint32_t manager, const int8_t* slots);
int32_t refii_bridge_spell_slots(uint32_t owner, uint32_t* manager, int8_t* slots);

// WHAT EACH ENTITY WEARS, ITS GENDER AND ITS SCARS (src/core/worn_records_state.cpp), as the guest's own
// calls consume them (hooks/worn_records_stated.cpp, hooks/scars_stated.cpp), keyed by the entity:
// - a worn record is REFII_WORN_RECORD_WORDS words {record hash, open byte (component 15 +0x3D), dye
//   flags (bit 0 slot 1 dyed, bit 1 slot 2), colour 1, brightness 1 bits, colour 2, brightness 2 bits},
//   a colour packing its bytes in memory order from the low end;
// - gender is CECGender +0xC as the hider tests it (1 female, 2 male), 0 before it has;
// - a scar is REFII_SCAR_WORDS words {body area, record, permanent 0/1};
// - the readers copy at most `capacity` records and return how many; `forget` at lhEntity_Destroy.
#define REFII_WORN_RECORD_WORDS 7u
#define REFII_SCAR_WORDS 3u
void refii_bridge_worn_records_stated(uint32_t entity, const uint32_t* words, uint32_t items);
void refii_bridge_gender_stated(uint32_t entity, uint32_t gender);
void refii_bridge_scars_stated(uint32_t entity, const uint32_t* words, uint32_t scars);
void refii_bridge_stated_looks_forget(uint32_t entity);
uint32_t refii_bridge_worn_records(uint32_t entity, uint32_t* out_words, uint32_t capacity, uint32_t* gender);
uint32_t refii_bridge_stated_gender(uint32_t entity);
uint32_t refii_bridge_stated_scars(uint32_t entity, uint32_t* out_words, uint32_t capacity);

// EACH CARRIED ITEM'S DYE (src/core/item_dye_state.cpp), as the guest's dye accessor answers it at each
// inventory sample (hooks/item_dye_stated.cpp), keyed by the owner entity: REFII_ITEM_DYE_WORDS words per item
// {item, record hash, flags (bit 0 slot 1 dyed, bit 1 slot 2), colour 1, brightness 1 bits, colour 2,
// brightness 2 bits}. The read copies the six words after the item and names the owner; 0 when unstated.
#define REFII_ITEM_DYE_WORDS 7u
void refii_bridge_item_dyes_stated(uint32_t owner, const uint32_t* words, uint32_t items);
uint32_t refii_bridge_item_dye(uint32_t item, uint32_t* out_words, uint32_t* owner);

// EACH ENTITY'S LIGHTING ZONE (src/core/light_zone_state.cpp): its renderable's +0xD0 as the zone setter
// leaves it (hooks/light_zone_stated.cpp). The read answers 0 before the setter has run for the entity.
void refii_bridge_light_zone_stated(uint32_t entity, uint32_t zone);
void refii_bridge_light_zone_forget(uint32_t entity);
int32_t refii_bridge_light_zone(uint32_t entity, uint32_t* zone);

// THE PAUSE BOOK'S MINIMAP TOKENS (src/core/pause_tokens_state.cpp), as the guest places them once per open
// (hooks/pause_tokens_stated.cpp): `begin` from the ported OnEnter before the placer runs, with the dog to
// plot instead of the guest's when the pause is player two's (their own co-op dog, 0 none); `note` per token
// (0 hero, 1 dog) with its world point and the screen's extent; `turn` the hero token's. The read writes
// REFII_PAUSE_TOKEN_FLOATS {has hero, x, y, z, turn, has dog, x, y, z, extent}; 0 before the first open.
#define REFII_PAUSE_TOKEN_FLOATS 10u
void refii_bridge_pause_tokens_begin(uint32_t dog_entity);
void refii_bridge_pause_token_note(uint32_t token, float x, float y, float z, float extent);
void refii_bridge_pause_token_turn(float turn);
int32_t refii_bridge_pause_tokens(float* out, uint32_t capacity, uint32_t* dog_entity);

// THE GAME LOOP'S CLOCK AND TICK (src/core/sim_clock_state.cpp, hooks/sim_clock_stated.cpp): loop+0x110
// seconds at each of lhGameLoop_Tick's two stores, and loop+0xFC at lhEngine_FrameUpdate's increment.
void refii_bridge_sim_clock_stated(double seconds);
void refii_bridge_sim_tick_stated(uint32_t tick);
// THE WORLD FRAME COUNTER (same file, hooks/world_frame_stated.cpp): `dword_83319650` (disc `dword_8331950C`)
// at each of its stores and after the save's serializer; 1, the image value, before the first.
void refii_bridge_world_frame_stated(uint32_t frame);
uint32_t refii_bridge_world_frame(void);

// THE INSTALLED LANGUAGES' CODES (src/core/culture_state.cpp, hooks/language_current_stated.cpp): the
// code the XLip getter wrote for row `index`. The current index is stated-value key 57.
void refii_bridge_culture_code_stated(uint32_t index, const char* code);

// THE ENVIRONMENT (src/core/environment_state.cpp): the clock after lhGameTimeManager_Update
// (hooks/mod_events.cpp); after the theme compose (hooks/environment_stated.cpp) the four precipitation
// floats and both theme lists as {name hash, weight bits, target bits} per entry.
void refii_bridge_environment_time_stated(float fraction, int32_t day, int32_t frozen, int32_t moon_phase);
void refii_bridge_environment_weather_stated(const float* values);
void refii_bridge_environment_themes_stated(const uint32_t* stack, uint32_t stack_count, const uint32_t* blends,
                                            uint32_t blend_count);

// HOST-CAPTURED TIMING METER PRESS LATCH (src/core/expression_meter_press_state.cpp):
// Host writes exact displayed pip position at OS press time; RefiiCoopJobMeterPlayer applies it
// to meter+16 before sub_823D21C0 judges the hit, eliminating 15 Hz poll-phase desync.
void refii_bridge_latch_expression_meter_press(float position);
int32_t refii_bridge_peek_expression_meter_press_latch(float* out_position);
void refii_bridge_clear_expression_meter_press_latch(void);

#ifdef __cplusplus
}  // extern "C"
#endif
