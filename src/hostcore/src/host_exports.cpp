// refii — the host bridge's shared exports: the ABI version, the save root and player state,
// the asset reader, the mod API, the app root, audio, controller input, the guest frame, the
// time base, achievements and rumble.

#include <algorithm>
#include <atomic>
#include <cctype>
#include <chrono>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <csignal>
#ifndef _WIN32
#include <dlfcn.h>
#include <fcntl.h>
#include <sys/syscall.h>
#include <sys/resource.h>
#include <setjmp.h>
#ifdef __APPLE__
#include <sys/ucontext.h>  // Darwin's <ucontext.h> demands _XOPEN_SOURCE; the types are all we use.
#else
#include <ucontext.h>
#endif
#include <unistd.h>
#include <ctime>
#endif
#include <cstring>
#include <span>
#include <exception>
#include <filesystem>
#include <fstream>
#include <memory>
#include <mutex>
#include <sstream>
#include <string>
#include <string_view>
#include <thread>
#include <unordered_map>
#include <vector>


#ifdef _WIN32
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#include <dbghelp.h>
#endif

#include <achievement/achievement_runtime.h>
#include <rex/chrono/clock.h>
#include <rex/cvar.h>
#include <rex/logging.h>
#include <rex/system/kernel_state.h>

#include "core/told_statements.h"
#include "core/host_asset_reader.h"
#include "core/precise_sleep.h"
#include "core/payload_bridge.h"
#include "core/rex_payload_bridge.h"
#include <rex/memory/utils.h>
#include <rex/system/mmio_handler.h>
#include <rex/system/xmemory.h>
#include <rex/rex_app.h>
#include <rex/ui/windowed_app.h>

#include <rex/filesystem/entry.h>
#include <rex/filesystem/vfs.h>
#include <rex/perf/counter.h>
#include <rex/runtime.h>
#include <rex/system/thread_state.h>
#include <rex/system/xsocket.h>
#include <rex/system/xthread.h>

#include <array>
#include <set>
#include <utility>
#ifdef REXGLUE_ENABLE_PROFILING
#include <tracy/Tracy.hpp>
#include <tracy/TracyC.h>
#endif

#include "host_input.h"
#include "anim_batch_cache.h"
#include "refii_host.h"

#include "host_abi.h"
#include "host_core.h"
#include "host_tracy.h"
#include "hang_watchdog.h"
#include "core/stated_static_world.h"
#include "core/twin_matrix_state.h"
#include "core/traced_mutex.h"
#include "core/audio_state.h"
#include "core/mod_values.h"
#include "core/event_relay.h"
#include "core/player_state.h"
#include "core/guest_tick_queue.h"
#include "core/gui_native_calls.h"
#include "core/queue_put_back.h"
#include "refii_payload/payload.h"
#include "core/mouse_look_state.h"
#include "core/movie_state.h"

using namespace refii::hostcore;

extern "C" {
/// ABI version. Bump on any breaking change so a stale library is detected rather than
/// crashing the editor. Full version changelog lives in docs/host_abi_history.md.
REFII_HOST_ABI_EXPORT int RefiiHostBridgeAbiVersion(void) { return 290; }

REFII_HOST_ABI_EXPORT void RefiiHostSetStaticOwnedRecords(const uint32_t* record_hashes, uint32_t count) {
    refii_bridge_static_world_set_owned_records(record_hashes, count);
}

REFII_HOST_ABI_EXPORT void RefiiHostSetStaticOwnedRecordsWithPositions(
    const uint32_t* record_hashes, const float* guest_positions_xyz, uint32_t count) {
    refii_bridge_static_world_set_owned_records_with_positions(
        record_hashes, guest_positions_xyz, count);
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostDrainStaticWorldEvents(RefiiStaticWorldEvent* out_events,
                                                                 uint32_t max_events) {
    return refii_bridge_static_world_drain(out_events, max_events);
}

REFII_HOST_ABI_EXPORT void RefiiHostClearStaticWorldState(void) {
    // Only clear host-owned static world & animation caches from Godot's delayed retirement.
    // Guest-owned tables (entities, appearance, morphs, lighting, world) are cleared
    // synchronously on the guest GameThread in rex_lhWorld_UnloadLevel; wiping them here later
    // races with the incoming level's freshly stated morphs/layers/entities.
    refii_bridge_static_world_clear();
    refii::hostcore::AnimBatchCache().Clear();
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostDrainEntityDeltas(RefiiEntityFrameHeader* out_header,
                                                            RefiiEntityDelta* out_deltas,
                                                            uint32_t max_deltas) {
    return refii_bridge_entities_drain(out_header, out_deltas, max_deltas);
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetStatedAttachments(uint32_t known_generation,
                                                               uint32_t* out_generation,
                                                               RefiiAttachmentRecord* out_records,
                                                               uint32_t max_records) {
    return refii_bridge_entities_get_attachments(known_generation, out_generation, out_records,
                                                 max_records);
}

/// Unified P4.3 generation-checked part morph targets (returns REFII_STATED_UNCHANGED_SENTINEL when unchanged).
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetEntityPartMorphs(uint32_t entity, uint32_t known_generation,
                                                            uint32_t* out_words,
                                                            uint32_t word_capacity,
                                                            uint32_t* out_generation,
                                                            uint64_t* out_statements) {
    return refii_bridge_part_morphs_read_checked(entity, known_generation, out_words, word_capacity,
                                                 out_generation, out_statements);
}

/// Unified P4.3 generation-checked texture composites / overlays / swaps / colour masks.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetEntityTextureLayers(uint32_t entity,
                                                               uint32_t known_generation,
                                                               uint32_t* out_words,
                                                               uint32_t word_capacity,
                                                               uint32_t* out_generation,
                                                               uint64_t* out_statements) {
    constexpr uint32_t kShellKinds = 0xFu;
    return refii_bridge_texture_layers_read_checked(
        entity, known_generation, out_words, word_capacity, kShellKinds, out_generation, out_statements);
}

/// Unified P4.3 guest-captured MorphParts + comp 7 eye hashes + displaced mask.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetEntityMorphParts(uint32_t entity, uint32_t known_generation,
                                                           uint32_t* out_hashes,
                                                           uint32_t max_hashes,
                                                           uint32_t* out_built,
                                                           uint64_t* out_displaced_mask,
                                                           uint32_t* out_generation) {
    return refii_bridge_morph_parts_read(entity, known_generation, out_hashes, max_hashes, out_built,
                                         out_displaced_mask, out_generation);
}

/// Unified P4.3 guest-captured PartHides formatted lines (`hash layer body name;name\n`).
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetEntityPartHides(uint32_t entity, uint32_t known_generation,
                                                           char* out_text, uint32_t text_capacity,
                                                           uint32_t* out_generation) {
    return refii_bridge_part_hides_read(entity, known_generation, out_text, text_capacity,
                                        out_generation);
}

/// Unified P4.3 coalesced dirty-appearance event queue.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostDrainAppearanceDirty(RefiiAppearanceDirtyEvent* out_events,
                                                               uint32_t max_events) {
    return refii_bridge_appearance_drain_dirty(out_events, max_events);
}

/// Sets the Fable 2 off-screen animated visibility workaround flag (`f2_keep_animated_in_view`).
REFII_HOST_ABI_EXPORT void RefiiHostSetKeepAnimatedInView(int enabled) {
    refii_bridge_set_keep_animated_in_view(enabled);
}

/// Updates the host viewport aspect ratio so Fable 2's visibility cone widens beyond 4:3 cleanly.
REFII_HOST_ABI_EXPORT void RefiiHostSetViewportAspect(float aspect) {
    refii_bridge_set_viewport_aspect(aspect);
}

/// Registers the facial bone/parent pairs for a guest skeleton key once per archetype/region.
REFII_HOST_ABI_EXPORT void RefiiHostRegisterFacialBones(
    uint64_t skeleton_key, const refii::hostcore::RefiiFacialBonePair* pairs, uint32_t count) {
    refii::hostcore::AnimBatchCache().RegisterFacialBones(skeleton_key, pairs, count);
}

/// Drains up to `max_events` unified FX lifecycle/transform/spline/entity events (Fable 2 & 3).
REFII_HOST_ABI_EXPORT uint32_t RefiiHostDrainFxEvents(RefiiFxEvent* out_events,
                                                          uint32_t max_events,
                                                          float* out_points,
                                                          uint32_t max_points,
                                                          uint32_t* out_point_count) {
    return refii_bridge_fx_ev_drain(out_events, max_events, out_points, max_points, out_point_count);
}

/// Registers level-placed FX record hashes owned by the host so Modern guest emits no duplicates.
REFII_HOST_ABI_EXPORT void RefiiHostSetHostOwnedFxRecords(const uint32_t* records, uint32_t count) {
    refii_bridge_fx_ev_set_host_owned_records(records, count);
}

/// Returns the current decal ring change serial and active owned-decal count for fast skip.
REFII_HOST_ABI_EXPORT void RefiiHostGetDecalStateMeta(uint32_t* out_serial, uint32_t* out_owned_count) {
    refii_bridge_world_decals_meta(out_serial, out_owned_count);
}

/// Unified decal ring export for both Fable 2 and Fable 3, oldest first (28 words per row:
/// [0..15] stated decal words including ownerEntity at [15], [16..27] owner twin's 3x4 matrix at owner + 336).
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetDecals(uint32_t* out, uint32_t capacity, uint32_t* out_serial) {
    constexpr uint32_t kDecalRowWords = REFII_WORLD_DECAL_WORDS + 12u;
    uint32_t stated[50u * REFII_WORLD_DECAL_WORDS];
    const uint32_t count = refii_bridge_world_decals_read(stated, 50u * REFII_WORLD_DECAL_WORDS, out_serial);
    if (out == nullptr) {
        return 0u;
    }
    auto* memory = SafeKernelMemory();
    const uint8_t* base = memory != nullptr ? memory->virtual_membase() : nullptr;
    const bool classic = refii_bridge_is_classic_renderer() != 0;
    const bool stated_twin_matrix = Title().stated_twin_matrix;
    uint32_t written = 0u;
    for (uint32_t i = 0u; i < count && (written + 1u) * kDecalRowWords <= capacity; ++i) {
        uint32_t* row = out + written * kDecalRowWords;
        std::memcpy(row, stated + i * REFII_WORLD_DECAL_WORDS, REFII_WORLD_DECAL_WORDS * sizeof(uint32_t));
        const uint32_t owner = row[1];
        const uint32_t owner_entity = row[15];
        const bool wants_owner = (classic || owner_entity == 0u) && owner >= 0x10000u && owner < 0xC0000000u;
        float stated_owner[12];
        if (wants_owner && stated_twin_matrix) {
            // The owner twin's world matrix as the guest's writers stated it (core/twin_matrix_state.h).
            if (refii_bridge_twin_matrix(owner, stated_owner) != 0u) {
                std::memcpy(row + REFII_WORLD_DECAL_WORDS, stated_owner, sizeof(stated_owner));
            } else {
                std::memset(row + REFII_WORLD_DECAL_WORDS, 0, 12u * sizeof(uint32_t));
            }
        } else if (wants_owner && base != nullptr) {
            CopyGuest(base, owner + 336u, row + REFII_WORLD_DECAL_WORDS, 12u * sizeof(uint32_t));
            rex::memory::copy_and_swap_32_unaligned(
                row + REFII_WORLD_DECAL_WORDS, row + REFII_WORLD_DECAL_WORDS, 12u);
        } else {
            std::memset(row + REFII_WORLD_DECAL_WORDS, 0, 12u * sizeof(uint32_t));
        }
        ++written;
    }
    return written;
}

/// Drains up to `max_events` sparse light-state change events pushed by guest light setters.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostDrainLightStateChanges(RefiiLightStateChangeEvent* out_events,
                                                                 uint32_t max_events) {
    return refii_bridge_lighting_drain_light_states(out_events, max_events);
}

/// Drains up to `max_events` sparse snow-push events pushed by guest weather msg 24.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostDrainSnowPushEvents(RefiiSnowPushEvent* out_events,
                                                              uint32_t max_events) {
    return refii_bridge_lighting_drain_snow_pushes(out_events, max_events);
}

// ============================================================================
// Shared P5.2 hoisted exports (previously duplicated across Fable2 & Fable3).
// ============================================================================

extern "C" uint32_t RefiiHostGetHudPulserStates(uint32_t* out_hashes, float* out_phases,
                                                uint32_t* out_modes, uint32_t capacity);

REFII_HOST_ABI_EXPORT uint32_t RefiiHostTakeToldStatements(uint32_t* out_words, uint32_t word_capacity) {
    return refii::vfs::TakeToldStatements(out_words, word_capacity);
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostTakeToldTexts(uint32_t* out_words, uint32_t word_capacity,
                                                      uint16_t* units, uint32_t unit_capacity) {
    return refii::vfs::TakeToldTexts(out_words, word_capacity, units, unit_capacity);
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostToldHeadlessFile(uint32_t presentation, uint32_t serial, char* out,
                                                         uint32_t capacity) {
    return refii::vfs::ToldHeadlessFile(presentation, serial, out, capacity);
}

REFII_HOST_ABI_EXPORT int32_t RefiiHostToldHeadlessElement(uint32_t presentation, uint32_t serial, uint32_t id,
                                                           uint32_t* parent_id, uint32_t* name_hash) {
    return refii::vfs::ToldHeadlessElement(presentation, serial, id, parent_id, name_hash) ? 1 : 0;
}

REFII_HOST_ABI_EXPORT void RefiiHostGetDrunkState(RefiiDrunkState* out) {
    if (out == nullptr) {
        return;
    }
    if (refii_bridge_drunk_needs_poll() != 0) {
        const auto& cb = Title();
        refii_bridge_drunk_set_mask(cb.poll_drunk_players != nullptr ? cb.poll_drunk_players() : 0u);
    }
    refii_bridge_drunk_read(out);
}

REFII_HOST_ABI_EXPORT void RefiiHostSetWorldBuildPending(uint32_t pending) {
    const bool is_pending = pending != 0u;
    refii_bridge_set_world_build_pending(is_pending ? 1 : 0);
    if (const auto& cb = Title(); cb.on_world_build_pending != nullptr) {
        cb.on_world_build_pending(is_pending);
    }
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostNoteWorldLook(uint32_t looking) {
    return refii_bridge_world_looked(looking != 0u ? 1 : 0) != 0 ? 1u : 0u;
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetHudPulsers(uint32_t* out_hashes, float* out_phases,
                                                      uint32_t capacity) {
    return RefiiHostGetHudPulserStates(out_hashes, out_phases, nullptr, capacity);
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetCollectedKeys(uint32_t* out, uint32_t capacity) {
    return out != nullptr ? refii_bridge_entities_get_collected_keys(out, capacity) : 0u;
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetDebugCallResult(uint64_t* out_seq, uint32_t* out_addr,
                                                           uint64_t* out_r3, char* out_note,
                                                           uint32_t note_capacity) {
    return refii_bridge_get_debug_call_result(out_seq, out_addr, out_r3, out_note, note_capacity);
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetStatedFx(uint32_t* out_words, uint32_t word_capacity) {
    constexpr uint32_t kStatedFxOutWords = 10u;
    constexpr uint32_t kMaxEffects = 1024u;
    if (out_words == nullptr || word_capacity < kStatedFxOutWords) {
        return 0u;
    }
    static thread_local uint32_t stated[kMaxEffects * REFII_STATED_FX_WORDS];
    const uint32_t rows = refii_bridge_fx_rows(stated, kMaxEffects * REFII_STATED_FX_WORDS);
    const uint32_t room = word_capacity / kStatedFxOutWords;
    uint32_t written = 0u;
    for (uint32_t i = 0u; i < rows && written < room; ++i) {
        const uint32_t* row = stated + i * REFII_STATED_FX_WORDS;
        if ((row[3] & REFII_STATED_FX_PLACED) == 0u) {
            continue;
        }
        uint32_t* out = out_words + written * kStatedFxOutWords;
        out[0] = row[0];
        out[1] = row[2];
        std::memcpy(out + 2, row + 4, 8u * sizeof(uint32_t));
        ++written;
    }
    return written;
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetStatedFxCount(void) {
    return refii_bridge_fx_statement_count();
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetWorldSprites(uint32_t* words, uint32_t word_capacity,
                                                        float* values, uint32_t value_capacity,
                                                        char* text, uint32_t text_capacity,
                                                        uint32_t max_icons) {
    constexpr uint32_t kWords = 8u;
    constexpr uint32_t kValues = 6u;
    constexpr uint32_t kMaxIcons = 1024u;
    if (text != nullptr && text_capacity > 0u) {
        text[0] = '\0';
    }
    if (words == nullptr || values == nullptr) {
        return 0u;
    }

    thread_local std::vector<uint32_t> icons(kMaxIcons);
    thread_local std::vector<uint32_t> table_words(kMaxIcons * REFII_WORLD_ICON_WORDS);
    thread_local std::vector<float> table_values(kMaxIcons * REFII_WORLD_ICON_VALUES);
    thread_local std::vector<char> table_text(256u * 1024u);
    const uint32_t count = refii_bridge_world_icons_read(
        icons.data(), table_words.data(), table_values.data(), table_text.data(),
        static_cast<uint32_t>(table_text.size()), kMaxIcons);

    const bool f3_rules = Title().world_sprites_fable3_rules;
    uint32_t written = 0u;
    uint32_t text_at = 0u;
    const char* at = table_text.data();
    for (uint32_t i = 0; i < count && written < max_icons; ++i) {
        const uint32_t* tw = table_words.data() + (i * REFII_WORLD_ICON_WORDS);
        const float* tv = table_values.data() + (i * REFII_WORLD_ICON_VALUES);
        at += std::strlen(at) + 1u;  // key
        const char* title = at;
        at += std::strlen(at) + 1u;
        const char* opinion = at;
        at += std::strlen(at) + 1u;
        const uint32_t stated = tw[REFII_WORLD_ICON_FLAGS_WORD];
        if ((stated & REFII_WORLD_ICON_VISIBLE) == 0u || (f3_rules && tw[0] == 0u)) {
            continue;
        }
        const bool pooled = tw[0] == REFII_WORLD_ICON_CLASS_HUD_ELEMENT;
        if (pooled) {
            title = "";
            opinion = "";
        }
        const uint32_t title_bytes = static_cast<uint32_t>(std::strlen(title)) + 1u;
        const uint32_t opinion_bytes = static_cast<uint32_t>(std::strlen(opinion)) + 1u;
        if ((written + 1u) * kWords > word_capacity || (written + 1u) * kValues > value_capacity ||
            (text != nullptr && text_at + title_bytes + opinion_bytes > text_capacity)) {
            break;
        }

        uint32_t* w = words + (written * kWords);
        float* v = values + (written * kValues);
        w[0] = tw[1];
        w[3] = tw[4];
        w[7] = icons[i];
        v[0] = tv[0];
        v[1] = tv[1];
        v[2] = tv[2];
        if (f3_rules) {
            uint32_t flags = (stated & REFII_WORLD_ICON_FADING) != 0u ? 1u : 0u;
            if (pooled) {
                flags |= 2u;
            } else {
                if ((stated & REFII_WORLD_ICON_RING_ON) != 0u) flags |= 8u;
                if ((stated & REFII_WORLD_ICON_RING_COMPLETE) != 0u) flags |= 16u;
                if ((stated & REFII_WORLD_ICON_IMAGE_LIVE) != 0u) flags |= 32u;
            }
            w[1] = tw[2];
            w[2] = (tw[3] & 0xFFFFFF00u) | 0xFFu;
            w[4] = (stated & REFII_WORLD_ICON_PERSISTENT) != 0u ? 1u : 0u;
            w[5] = flags;
            w[6] = 0xFFFFFFFFu;
            v[3] = tv[3];
            v[4] = tv[4];
            v[5] = tv[5];
        } else {
            w[1] = pooled ? 0u : tw[2];
            w[2] = pooled ? 0xFFFFFFFFu : tw[3];
            w[4] = !pooled && (stated & REFII_WORLD_ICON_PERSISTENT) != 0u ? 1u : 0u;
            w[5] = pooled
                       ? 2u
                       : ((stated & REFII_WORLD_ICON_FADING) != 0u ? 1u : 0u) |
                             (tw[7] == 2u ? 4u : 0u);
            w[6] = pooled ? tw[6] : 0xFFFFFFFFu;
            v[3] = pooled ? 1.0f : tv[3];
            v[4] = pooled ? 0.0f : tv[4];
            v[5] = pooled ? 0.0f : tv[5];
        }
        if (text != nullptr) {
            std::memcpy(text + text_at, title, title_bytes);
            text_at += title_bytes;
            std::memcpy(text + text_at, opinion, opinion_bytes);
            text_at += opinion_bytes;
        }
        ++written;
    }
    return written;
}
/// The HUD sprites as their owners' last draw passes posted them, and each owner's pass before
/// (refii_bridge_hud_sprites_read's rows, in key order); returns the owners written, or the owners held when
/// an out pointer is null. `out_serial` (may be null) is one more at every statement.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetHudSprites(uint32_t known_serial, uint32_t* out_owner_words,
                                                      float* out_owner_values, uint32_t max_owners,
                                                      uint32_t* out_sprite_words, float* out_sprite_values,
                                                      uint32_t max_sprites, uint32_t* out_serial) {
    return refii_bridge_hud_sprites_read(known_serial, out_owner_words, out_owner_values, max_owners,
                                         out_sprite_words, out_sprite_values, max_sprites, out_serial);
}

/// Player two's camera's fade book: up to `capacity` guest entity addresses and the camera alpha it gives each;
/// returns how many the book holds (may exceed `capacity`), or REFII_STATED_UNCHANGED_SENTINEL when
/// `known_serial != 0u` matches the current serial; `out_serial` (may be null) is updated.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetPartnerCameraAlphas(uint32_t known_serial, uint32_t* out_entities,
                                                               float* out_alphas, uint32_t capacity,
                                                               uint32_t* out_serial) {
    return refii_bridge_partner_camera_alphas_read(known_serial, out_entities, out_alphas, capacity, out_serial);
}

/// The owned entities whose alpha follows their owner's (the guest's OwnedEntity owner and OwnerEntity alpha message), and
/// that owner: up to `capacity` {owned, owner} guest entity addresses; returns how many are held (may exceed it).
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetAlphaOwners(uint32_t* out_owned, uint32_t* out_owners, uint32_t capacity) {
    return refii_bridge_alpha_owners_read(out_owned, out_owners, capacity);
}

extern "C" uint32_t RefiiSystemMessageBoxFront(char* out, uint32_t capacity);
extern "C" void RefiiXamNotePad(uint32_t user, int32_t connected);
extern "C" int RefiiSystemMessageBoxAnswer(uint32_t id, int32_t button);
extern "C" uint32_t RefiiHeroSaveChoiceFront(char* out, uint32_t capacity);
extern "C" int32_t RefiiHeroSaveChoiceAnswer(uint32_t id, int32_t choice);

/// The oldest system message box the guest waits on (XamShowMessageBoxUI), fields split by 0x1F:
/// id, user, flags, focused button, button count, title, text, the captions. 0 when none waits.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetSystemMessageBox(char* out, uint32_t capacity) {
    return RefiiSystemMessageBoxFront(out, capacity);
}

/// The shell's answer to system message box `id`: a button's index, -1 to cancel it. 0 when the
/// box is gone or has no such button.
REFII_HOST_ABI_EXPORT int RefiiHostAnswerSystemMessageBox(uint32_t id, int32_t button) {
    return RefiiSystemMessageBoxAnswer(id, button);
}

/// The save choice a joining player's hero waits on (the guest's join, achievement/hero_save_choice.h),
/// fields split by 0x1F: id, user, the profile's save count, the choice count, each save's name in the
/// guest's own order of preference, then each save's summary ("" for none). The record's length; 0 when
/// none waits. Copied when it fits.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetHeroSaveChoice(char* out, uint32_t capacity) {
    return RefiiHeroSaveChoiceFront(out, capacity);
}

/// The shell's answer to save choice `id`: a save's index, or -1 for a new hero. 0 when the question is
/// gone or the index is out of range.
REFII_HOST_ABI_EXPORT int RefiiHostAnswerHeroSaveChoice(uint32_t id, int32_t choice) {
    return RefiiHeroSaveChoiceAnswer(id, choice);
}

/// The loading screen, as the title's own calls state it: made by its manager, the fade its tick
/// leaves, the take-down requested and finished. Returns 1 while a screen exists.
REFII_HOST_ABI_EXPORT int RefiiHostGetLoadingScreen(uint32_t* out_manager, uint32_t* out_screen, float* out_fade,
                                                   uint32_t* out_requested, uint32_t* out_done) {
    return refii_bridge_loading_screen_read(out_manager, out_screen, out_fade, out_requested, out_done, nullptr,
                                            nullptr, nullptr, 0u);
}

/// The art the guest chose for its loading screen and the screen's kind, each in the title's own
/// terms, as its art decision stated them. Returns 1 when a name is held.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetLoadingScreenArt(uint32_t* out_type, uint32_t* out_body, char* name,
                                                           uint32_t capacity) {
    if (out_type != nullptr) *out_type = 0u;
    if (out_body != nullptr) *out_body = 0u;
    if (name != nullptr && capacity > 0u) name[0] = '\0';

    uint32_t kind = 0u;
    uint32_t body = 0u;
    if (refii_bridge_loading_screen_read(nullptr, nullptr, nullptr, nullptr, nullptr, &kind, &body, name,
                                         capacity) == 0) {
        if (name != nullptr && capacity > 0u) name[0] = '\0';
        return 0u;
    }

    if (out_type != nullptr) *out_type = kind;
    if (out_body != nullptr) *out_body = body;
    return name != nullptr && capacity > 0u && name[0] != '\0' ? 1u : 0u;
}

/// The camera statements after sequence `after`, oldest first, refii::camera::kRecordWords words
/// each, up to `max_records`; returns how many (src/runtime/include/core/camera_statements.h).
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetCameraStatements(uint32_t after, uint32_t* out_words,
                                                            uint32_t max_records) {
    return refii_bridge_camera_statements_read(after, out_words, max_records);
}

/// The camera the shell draws, as the guest's block (position, up, forward, horizontal FOV in
/// radians, cut), stated back each frame for the hooks that read it natively.
REFII_HOST_ABI_EXPORT void RefiiHostStateCamera(const float* eleven) {
    if (eleven != nullptr) {
        refii_bridge_camera_stated(eleven, eleven + 3, eleven + 6, eleven[9], eleven[10] != 0.0f ? 1 : 0);
    }
}

/// The screen and the views the shell draws this frame, refii::camera::kViewsWords floats
/// (src/runtime/include/core/camera_views.h).
REFII_HOST_ABI_EXPORT void RefiiHostStateCameraViews(const float* words, uint32_t count) {
    refii_bridge_camera_views_stated(words, count);
}

/// The display offset stated for `player` (1 or 2): seven floats into `out7` (right, up, back in metres
/// along the drawn camera's axes; yaw, pitch, roll, fov in degrees). 1 while one is stated.
REFII_HOST_ABI_EXPORT int32_t RefiiHostGetCameraOffset(int32_t player, float* out7) {
    return refii_bridge_camera_offset_read(player, out7);
}

/// The word a title's own call last stated under `key` (payload_bridge.h lists the keys); 0 until
/// one is.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostStatedValue(uint32_t key) { return refii_bridge_stated_value_now(key); }

/// The presentations the guest has live, five words each: address, its creation serial (a later
/// one is larger), name offset, state, and the screen id the guest loaded it for plus one (0 for
/// none). State bit 0 is set (live), bit 1 the
/// update gate is parked, bit 2 the draw gate is parked, bit 3 is set (stated, not read from a
/// tree). The names go NUL-separated into `names`. Returns how many there are, which may be more
/// than fitted.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetPresentations(uint32_t* words, uint32_t word_capacity, char* names,
                                                         uint32_t name_capacity) {
    constexpr uint32_t kMost = 256u;
    uint32_t told[kMost * 5u] = {};
    const uint32_t count = refii::vfs::ToldHeadlessList(told, kMost * 5u, names, name_capacity);
    const uint32_t listed = count < kMost ? count : kMost;
    for (uint32_t i = 0; i < listed; ++i) {
        if (words == nullptr || i * 5u + 4u >= word_capacity) {
            break;
        }
        const uint32_t gates = told[i * 5u + 3u];
        words[i * 5u] = told[i * 5u];
        words[i * 5u + 1u] = told[i * 5u + 1u];
        words[i * 5u + 2u] = told[i * 5u + 2u];
        words[i * 5u + 3u] = 9u | ((gates & 2u) != 0u ? 2u : 0u) | ((gates & 1u) != 0u ? 4u : 0u);
        words[i * 5u + 4u] = told[i * 5u + 4u];
    }
    return count;
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostPresentationsGeneration(void) {
    return refii::vfs::ToldHeadlessGeneration();
}

/// The screen the guest's screen setter last said is up, in the title's numbering; 0xFFFFFFFF when
/// it said none is.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostStatedScreen(void) { return refii_bridge_stated_screen_now(); }

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetSaveRoot(char* output, uint32_t capacity) {
    auto* state = rex::system::kernel_state();
    if (!output || capacity == 0 || !state || !state->emulator()) return 0;
    const auto path = state->emulator()->user_data_root().u8string();
    if (path.empty() || path.size() >= capacity) return 0;
    std::memcpy(output, path.data(), path.size());
    output[path.size()] = 0;
    return 1;
}

}  // extern "C"

namespace {

/// The running title's savegame folder of the signed-in profile, for the player state's save
/// files: the content manager's own path for savegame content (type 1), so it is the folder the
/// guest's saves are created in.
std::string PlayerStateSaveRoot() {
    auto* state = rex::system::kernel_state();
    if (!state || !state->emulator() || state->emulator()->user_data_root().empty() ||
        !state->content_manager() || !state->user_profile()) {
        return {};
    }
    const auto path = (state->content_manager()->ResolveTitleRoot(
                           state->user_profile()->xuid(), rex::system::xam::kCurrentlyRunningTitleId) /
                       "00000001")
                          .u8string();
    return std::string(path.begin(), path.end());
}

const bool g_player_state_rooted = [] {
    refii::players::SetSaveRootResolver(&PlayerStateSaveRoot);
    return true;
}();

}  // namespace

extern "C" {

/// The players' mod values and the relayed mod events this machine owes the co-op peer, one
/// message per line (see core/player_state.h, core/event_relay.h). Called every frame; the caller
/// sends them only inside a session.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostPlayerStateOutgoing(char* out, uint32_t capacity) {
    if (out == nullptr || capacity == 0) {
        return 0;
    }
    size_t written = refii::players::TakeOutgoing(out, capacity);
    written += refii::relay::TakeOutgoing(out + written, capacity - written);
    return static_cast<uint32_t>(written);
}

/// One co-op channel message; 1 when it was player state or a relayed event (taken), 0 for
/// anything else.
REFII_HOST_ABI_EXPORT int32_t RefiiHostPlayerStateReceive(const char* message, uint32_t length) {
    if (message == nullptr) {
        return 0;
    }
    const std::string_view text(message, length);
    return refii::relay::Receive(text) || refii::players::Receive(text) ? 1 : 0;
}

/// Both players' mod values and who owns them, as one line. Returns the bytes written.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostPlayerStateDescribe(char* out, uint32_t capacity) {
    if (out == nullptr || capacity == 0) {
        return 0;
    }
    const std::string text = refii::players::Describe();
    const size_t length = std::min<size_t>(text.size(), capacity - 1);
    std::memcpy(out, text.data(), length);
    out[length] = 0;
    return static_cast<uint32_t>(length);
}

/// Who this machine plays (core/player_state): 3 both (alone, couch co-op), 1 player one (online host),
/// 2 player two (online joiner), as the title states it each tick (Fable 2 DrivePlayerState, Fable 3
/// StateCoop).
REFII_HOST_ABI_EXPORT uint32_t RefiiHostPlayerOwned(void) { return refii_bridge_player_owned(); }

/// The mouse's account as of the last camera update (core/mouse_look_state.h), into
/// `out_values` (up to `count`): [0] the game tick of the last take; [1] yaw posted, [2] yaw taken
/// (cumulative, one origin, posted degrees), [3] yaw the camera turned for it (cumulative, its
/// degrees, rightward); [4] pitch posted, [5] pitch taken, [6] pitch the camera turned for it
/// (upward); [7] the camera's degrees per posted degree; [8..10] the pivot — for `mode` 1 the
/// focus's distance along the level line of sight in [8], for 3 the point [8] metres along the
/// camera's level forward, [9] along its level right, [10] up; [11] how a turn not yet taken is
/// drawn — 0 not at all, 1 orbit about the focus, 2 in place, 3 rigidly about the pivot with the
/// ranged aim (yaw, then pitch about the level right axis); [12] the target switches the mouse
/// handed to a lock, by flick or wheel notch (run total); [13] for mode 3 the camera's elevation bound in degrees; [14] the
/// ranged aim object whose reticule turns with the view (mode 3), else 0; [15..17] hero head pivot
/// in guest world space (x, y, z) when reported; [18] flag bits (bit 0 LookInverted, bit 1
/// HostAimApplied, bit 2 HasHead). Returns the state's
/// sequence — odd while an update is between taking and stating, so a read that straddles one can
/// be told from a whole one.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetMouseLook(double* out_values, uint32_t count) {
    return refii::vfs::MouseLookState(out_values, count);
}


/// A player's store value (core/player_state.h): 1 with it in `out`, 0 when the key is unset.
REFII_HOST_ABI_EXPORT int32_t RefiiHostGetPlayerValue(int32_t player, const char* key, float* out) {
    return key != nullptr ? refii_bridge_player_get(player, key, std::strlen(key), out) : 0;
}


/// A player's store TEXT (core/player_state.h): its length with the text in `out` (NUL-terminated,
/// cut to `capacity`), -1 when the key holds no text.
REFII_HOST_ABI_EXPORT int32_t RefiiHostGetPlayerText(int32_t player, const char* key, char* out, uint32_t capacity) {
    return key != nullptr ? refii_bridge_player_get_text(player, key, std::strlen(key), out, capacity) : -1;
}


/// Pump health: ticks observed, actions run, actions still queued.
///
/// Three numbers rather than one because they fail differently. Zero ticks is a hook that
/// never landed. Ticks climbing with a non-zero queue is the guest running but not yet ready
/// to take the action. Ticks climbing with an empty queue and no drains is nobody posting.
REFII_HOST_ABI_EXPORT void RefiiHostGuestTickPump(uint64_t* out_ticks, uint64_t* out_drained,
                            uint32_t* out_queued) {
    refii::vfs::GuestTickPumpCounters(out_ticks, out_drained, out_queued);
}


/// Asks the guest to perform a front-end action, BY NAME.
///
/// It does not happen here and it does not happen now. The name is queued, and the guest
/// picks it up on its own tick thread, in the title's tick pump hook (core/guest_tick_queue.h). That
/// indirection is the entire point: this call is safe from Godot's thread precisely because
/// it touches no guest state, and the work lands where the guest's own code would do it.
///
/// Returns the queue depth after posting. A depth that climbs is a pump that has stopped
/// draining — usually because the front end is not up, which holds actions rather than
/// dropping them.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostPostFrontEndAction(const char* name) {
    return refii::vfs::PostGuestTickAction(name);
}


/// Adds the mouse's camera turn since the last post: degrees at the profile's middle camera
/// sensitivity, right and up positive. The title's camera hook hands all of it to the local
/// player's active camera before that camera's next update.
REFII_HOST_ABI_EXPORT void RefiiHostPostMouseLook(float yaw_degrees, float pitch_degrees) {
    if (std::isfinite(yaw_degrees) && std::isfinite(pitch_degrees)) {
        refii::vfs::MouseLookPost(yaw_degrees, pitch_degrees);
    }
}


/// Adds mouse-wheel notches made while the mouse is the camera's, rightward positive: a notch down
/// +1, up -1. The local player's next camera update takes them; under a lock a mod states switches
/// by the wheel each is one target switch, to the right or the left, and otherwise they are
/// dropped.
REFII_HOST_ABI_EXPORT void RefiiHostPostMouseWheel(int32_t notches) {
    refii::vfs::MouseLookWheel(notches);
}


/// Whether the mouse is the player's look device (the host's device switch, stated every frame).
/// While it is, the camera it drives keeps its heading as the hero moves, and a target lock takes
/// the mouse as flicks between targets; a pad keeps the shipped camera.
REFII_HOST_ABI_EXPORT void RefiiHostSetMouseLookDevice(int32_t mouse) {
    refii::vfs::MouseLookSetDevice(mouse != 0);
}


/// Sets or clears the host-authoritative ranged aim direction (unit vector in guest world space).
/// While active, the guest's RangedCombatCamera adopts this forward direction directly instead of
/// chasing an eased cursor inside a cone.
REFII_HOST_ABI_EXPORT void RefiiHostSetHostAim(int32_t active, float fwd_x, float fwd_y, float fwd_z) {
    refii::vfs::MouseLookSetHostAim(active != 0, fwd_x, fwd_y, fwd_z);
}


/// Writes a player's session TEXT (core/player_state.h) for `player` (1 or 2): never saved, the same on
/// both co-op machines (the owner's write goes to the peer, a peer's to the owner). Returns 1 when written.
REFII_HOST_ABI_EXPORT int32_t RefiiHostSetPlayerText(int32_t player, const char* key, const char* text) {
    if (key == nullptr || (player != 1 && player != 2)) {
        return 0;
    }
    const char* value = text != nullptr ? text : "";
    refii_bridge_player_write_text(player, key, std::strlen(key), value, std::strlen(value), 0);
    return 1;
}


/// Writes a SAVED player value (core/player_state.h) for `player` (1 or 2), as a mod's would: kept
/// with that player's save, the same on both machines. Returns 1 when written.
REFII_HOST_ABI_EXPORT int32_t RefiiHostSetPlayerValue(int32_t player, const char* key, float value) {
    if (key == nullptr || (player != 1 && player != 2)) {
        return 0;
    }
    refii_bridge_player_write(player, key, std::strlen(key), value, 0, 1);
    return 1;
}

// =================== The movie the guest states (core/movie_state.h) ===================
//
// A title's Bink hooks state each call its players make into refii_runtime; Godot's GameVideo
// plays the movie natively from these and tells the guest when its copy has ended.

/// Copies the .bik the guest handed its Bink open, so the HOST can play it.
///
/// A player opened from a buffer the guest has already read (the startup logos) hands the bytes
/// straight over — no second read of a file already paid for. A movie opened BY NAME carries no
/// buffer and comes back from RefiiHostGetRequestedVideoName, which the host resolves itself.
///
/// Pass a null buffer to probe the size. `out_generation` changes on every request, including a
/// repeat of the same movie. Returns 1 on success, 0 when nothing has been requested or the
/// buffer is too small.
REFII_HOST_ABI_EXPORT int RefiiHostGetRequestedVideo(unsigned char* out, uint32_t capacity,
                                                     uint32_t* out_size, uint32_t* out_generation) {
    uint32_t address = 0;
    uint32_t size = 0;
    uint32_t generation = 0;
    uint32_t swapped = 0;
    refii::movie::Requested(&address, &size, &generation, &swapped);

    if (out_generation != nullptr) {
        *out_generation = generation;
    }
    if (out_size != nullptr) {
        *out_size = size;
    }

    if (address == 0 || size == 0) {
        return 0;
    }

    if (out == nullptr) {
        return 1;  // size probe
    }

    if (capacity < size) {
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

    // A loader that byte-swaps every dword on the way in — a big-endian console reading a
    // little-endian container — leaves 'iKIB' in memory rather than 'BIKi', which decodes as
    // nothing. Swapped back on the way out, the bytes are the file as it is on disc; a trailing
    // partial dword keeps its order, as it was never a whole word to swap.
    CopyGuest(base, address, out, size);
    if (swapped != 0) {
        rex::memory::copy_and_swap_32_unaligned(out, out, size / 4u);
    }
    return 1;
}

/// The PATH form of the same request — "game:\data\art\videos\....bik", resolved by the host
/// against the videos folders it indexes. `out_generation` is the SAME counter as the buffer
/// form: a request is one or the other. Returns the length written, 0 when the last request
/// carried a buffer instead.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetRequestedVideoName(char* out, uint32_t capacity,
                                                              uint32_t* out_generation) {
    uint32_t generation = 0;
    refii::movie::Requested(nullptr, nullptr, &generation, nullptr);
    if (out_generation != nullptr) {
        *out_generation = generation;
    }

    return refii::movie::RequestedName(out, capacity);
}

// ---------------------------------------------------------------- the UI cut's seam
// Shared: every title's game Lua VM has a `GUI` namespace, and a title's luaD_precall hook posts
// the calls into core/gui_native_calls.cpp; these drain and answer them for whichever title runs.

/// Answers one `GUI` predicate from the host, by name.
///
/// `kind` is 0 to clear (the guest's implementation runs again), 1 boolean, 2 float. `bits` is
/// 0/1 for a boolean and the float's raw bits for a float.
REFII_HOST_ABI_EXPORT void RefiiHostSetGuiPredicate(const char* name, uint32_t kind,
                                                    uint32_t bits) {
    if (name == nullptr) {
        return;
    }

    refii::vfs::SetGuiNativeAnswer(name, static_cast<refii::vfs::GuiNativeAnswerKind>(kind), bits);
}

/// Drains the `GUI.*` native calls intercepted since the last drain.
///
/// Each call arrives with the name the script used and the values it passed, before the
/// guest's own implementation has touched them. The encoding is flat: `out_utf8` receives
/// NUL-separated fields, `out_kinds` one byte per field. Each record is:
///
///     name \0 arg0 \0 arg1 \0 ... \0
///
/// with `out_kinds` holding the record's argument count followed by one kind byte per argument
/// (0 none, 1 number, 2 boolean, 3 string, 4 other). Numbers arrive as decimal text and
/// booleans as "0"/"1".
///
/// `lua_Number` is `float` in this title: the payload reads `*(float*)tv`, and taking eight
/// bytes as a double gives plausible garbage.
///
/// Returns the number of records written. Zero means nothing was called, which is the normal
/// answer on most frames.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostTakeGuiNativeCalls(char* out_utf8, uint32_t utf8_capacity,
                                                           uint8_t* out_kinds,
                                                           uint32_t kinds_capacity,
                                                           uint32_t max_records) {
    if (out_utf8 == nullptr || out_kinds == nullptr || utf8_capacity == 0 || kinds_capacity == 0) {
        return 0;
    }

    std::vector<refii::vfs::GuiNativeCall> calls = refii::vfs::TakeGuiNativeCalls();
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

    // The first call NOT handed over; it and everything after go back to the front of the queue.
    std::size_t handed = 0;
    for (const refii::vfs::GuiNativeCall& call : calls) {
        if (written >= max_records) {
            break;
        }
        if (kind_at + 1u + call.arguments.size() > kinds_capacity) {
            break;
        }

        const uint32_t text_mark = text_at;
        const uint32_t kind_mark = kind_at;
        bool ok = put(call.name);
        out_kinds[kind_at++] = static_cast<uint8_t>(call.arguments.size());

        // A table argument spends more than one kind byte, so each write tests for itself and
        // a record that runs out of either buffer is rolled back whole.
        const auto put_kind = [&](refii::vfs::GuiNativeArgument::Kind kind) {
            if (kind_at >= kinds_capacity) {
                return false;
            }
            out_kinds[kind_at++] = static_cast<uint8_t>(kind);
            return true;
        };

        for (const refii::vfs::GuiNativeArgument& argument : call.arguments) {
            if (!ok) break;
            ok = put_kind(argument.kind);
            if (!ok) break;
            switch (argument.kind) {
                case refii::vfs::GuiNativeArgument::Kind::kNumber:
                    ok = put(fmt::format("{}", argument.number));
                    break;
                case refii::vfs::GuiNativeArgument::Kind::kBoolean:
                    ok = put(argument.boolean ? "1" : "0");
                    break;
                case refii::vfs::GuiNativeArgument::Kind::kString:
                    ok = put(argument.text);
                    break;
                case refii::vfs::GuiNativeArgument::Kind::kTable:
                    // The field COUNT as a text field, then name/kind/value per field — the
                    // same flat two-buffer shape the rest of the record uses.
                    ok = put(fmt::format("{}", argument.fields.size()));
                    for (const refii::vfs::GuiNativeArgument::Field& field : argument.fields) {
                        if (!ok) break;
                        ok = put(field.name) && put_kind(field.kind);
                        if (!ok) break;
                        switch (field.kind) {
                            case refii::vfs::GuiNativeArgument::Kind::kNumber:
                                ok = put(fmt::format("{}", field.number));
                                break;
                            case refii::vfs::GuiNativeArgument::Kind::kBoolean:
                                ok = put(field.boolean ? "1" : "0");
                                break;
                            case refii::vfs::GuiNativeArgument::Kind::kString:
                                ok = put(field.text);
                                break;
                            default:
                                ok = put(std::string());
                                break;
                        }
                    }
                    break;
                default:
                    ok = put(std::string());
                    break;
            }
        }

        if (!ok) {
            // A record is all or nothing: half a call would attach the wrong argument list to
            // a name, so the partial write is rolled back and the drain stops here.
            text_at = text_mark;
            kind_at = kind_mark;
            break;
        }

        ++written;
        ++handed;
    }

    // NOTHING IS DROPPED. The caller drains again while calls wait; a first record that fits no
    // buffer makes it grow its buffers, and only one that still does not fit at the ceiling is
    // dropped, by name.
    if (handed < calls.size() && written == 0u &&
        (utf8_capacity >= refii::vfs::kDrainTextCeiling || kinds_capacity >= refii::vfs::kDrainKindCeiling)) {
        REXLOG_WARN("Refii UI cut: GUI call '{}' ({} argument(s)) fits no drain buffer ({} text bytes, {} kind bytes) — dropped",
                    calls[handed].name, calls[handed].arguments.size(), utf8_capacity, kinds_capacity);
        ++handed;
    }
    if (handed < calls.size()) {
        refii::vfs::PutBackGuiNativeCalls(calls, handed);
    }

    return written;
}

/// Counters for the UI cut's own report: how many native calls have been intercepted, how many
/// are waiting, and how many `GUI` names the registration hook resolved.
///
/// `named` is 0 until `RegisterGUI` has run and settles at the registered count, which
/// separates "nothing intercepted" from "the namespace was never seen".
REFII_HOST_ABI_EXPORT void RefiiHostGuiNativeCounters(uint64_t* out_intercepted,
                                                      uint32_t* out_pending,
                                                      uint32_t* out_named) {
    refii::vfs::GuiNativeCounters(out_intercepted, out_pending, out_named);
}

/// The sound of the movie the guest last opened, as the guest stated it: `out_sound` 0 for a
/// movie it plays silent; `out_ids` Bink track IDS, not file indices; `out_volumes` linear 0..1,
/// which can change while the movie plays. Returns the track count written.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetMovieSound(uint32_t* out_sound, uint32_t* out_ids,
                                                      float* out_volumes, uint32_t capacity) {
    return refii::movie::Sound(out_sound, out_ids, out_volumes, capacity);
}

/// Whether the guest still wants the movie the host is showing: 0 none, 1 still wanted, 2 the
/// guest has skipped it. The host stops on 2 rather than playing to its own end, or it keeps a
/// movie over whatever the guest has moved on to.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostMovieState(void) {
    return refii::movie::State();
}

/// Tells the guest the movie the host was showing has finished: the player's next draw sets its
/// own done byte, as its decode does at the last frame, so the guest advances when the movie
/// visibly ends rather than when its own invisible decode does. Returns the player retired, or 0.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostFinishMovie(void) {
    return refii::movie::Finish();
}

/// Where the guest wants the live movie drawn — the rect it states for itself, in its own 2D
/// screen space, so "fullscreen or embedded" needs no inference. Returns 0 when no movie is
/// live or none is stated yet.
REFII_HOST_ABI_EXPORT int RefiiHostGetMovieRect(float* out_x0, float* out_y0,
                                                float* out_x1, float* out_y1) {
    return refii::movie::Rect(out_x0, out_y0, out_x1, out_y1) != 0 ? 1 : 0;
}

/// The caption line the guest draws over its movie now, UTF-8 (the story movies' timed lines):
/// `out_generation` changes whenever it does. Returns the length written; 0 when it draws none.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetMovieCaption(char* out, uint32_t capacity, uint32_t* out_generation) {
    return refii::movie::Caption(out, capacity, out_generation);
}

extern "C" void RefiiVfsSetGuestRender(int32_t on);

/// Runs (1) or skips (0) the guest's own scene draw, or returns it to REFII_GUEST_RENDER (-1).
/// A reference instrument for the classic renderer: with the draw on, the title's constant
/// setters fill the device shadow. Additive and optional (the binding tolerates its absence),
/// so the ABI number is unchanged.
REFII_HOST_ABI_EXPORT void RefiiHostSetGuestRender(int32_t on) { RefiiVfsSetGuestRender(on); }

/// States the host's active renderer pipeline (0 = Modern, non-zero = Classic) so guest payload
/// hooks can skip Classic-only scene light culling and particle vertex-stream copies in Modern.
REFII_HOST_ABI_EXPORT void RefiiHostSetRendererMode(int32_t classic) {
    refii_bridge_set_classic_renderer(classic != 0 ? 1 : 0);
}

/// Monotonic generation bumped on every player-store state/entry/ownership mutation.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetPlayerStoreGeneration(void) {
    return refii_bridge_player_store_generation();
}

/// Installs Godot's asset reader, so the guest's loaders resolve through it and one mount
/// serves both sides.
///
/// `reader` is a C function pointer into managed code, called ON THE GUEST'S THREAD. It is
/// asked with a null buffer for the size, then again to fill one; it must be reentrant and must
/// not throw across the boundary. Passing nullptr unregisters, which Godot does on the way out
/// so a late guest read gets "no reader" rather than a torn-down runtime.
REFII_HOST_ABI_EXPORT void RefiiHostSetAssetReader(refii::vfs::HostAssetReaderFn reader) {
    refii::vfs::SetHostAssetReader(reader);
}

/// Installs Godot's text lookup for mods (Engine_ModText): Lua's Refii.text and a native mod's
/// refii_mod_text ask it, ON THE ASKING (guest) THREAD, through refii_bridge_mod_text. It must be
/// reentrant and must not throw across the boundary. nullptr unregisters. Additive and optional
/// (the binding tolerates its absence), so the ABI number is unchanged.
REFII_HOST_ABI_EXPORT void RefiiHostSetModTextLookup(refii::mods::HostModTextFn lookup) {
    refii::mods::SetHostModTextLookup(lookup);
}

/// Installs Godot's Babel text lookups by uint32 key and by tag string, called ON THE GUEST'S
/// THREAD through refii_bridge_host_text_lookup / refii_bridge_host_text_tag. Additive and optional.
REFII_HOST_ABI_EXPORT void RefiiHostSetTextLookup(refii::mods::HostTextLookupFn lookup) {
    refii::mods::SetHostTextLookup(lookup);
}

REFII_HOST_ABI_EXPORT void RefiiHostSetTextTagLookup(refii::mods::HostTextTagLookupFn lookup) {
    refii::mods::SetHostTextTagLookup(lookup);
}

/// Installs Godot's asset override query — answers whether an asset is a virtual mod override.
/// When true, native VFS prioritizes Godot's virtual asset over loose files on disk.
REFII_HOST_ABI_EXPORT void RefiiHostSetAssetOverrideQuery(
        refii::vfs::HostAssetIsOverrideFn query) {
    refii::vfs::SetHostAssetOverrideQuery(query);
}

/// Installs Godot's HASH index — same direction and threading as RefiiHostSetAssetReader, but
/// installed independently. `resolver` writes the asset's path and returns its length, 0 for
/// "no such hash".
REFII_HOST_ABI_EXPORT void RefiiHostSetAssetNameResolver(
        refii::vfs::HostAssetNameForHashFn resolver) {
    refii::vfs::SetHostAssetNameResolver(resolver);
}

/// A hard mod's published value by key ("combat.stamina"): 1 and the value when the mod's hook
/// has published one, 0 otherwise. The hook states it; nothing here samples the guest.
REFII_HOST_ABI_EXPORT int32_t RefiiHostGetModValue(const char* key, uint32_t key_length,
                                                    float* out_value) {
    if (key == nullptr) {
        return 0;
    }
    float value = 0.0f;
    if (!refii::mods::Published(std::string_view(key, key_length), value)) {
        return 0;
    }
    if (out_value != nullptr) {
        *out_value = value;
    }
    return 1;
}

/// Hands a hard mod a setting by key; its hook reads it with refii::mods::Setting.
REFII_HOST_ABI_EXPORT void RefiiHostSetModSetting(const char* key, uint32_t key_length,
                                                  float value) {
    if (key != nullptr) {
        refii::mods::SetSetting(std::string_view(key, key_length), value);
    }
}

/// Moves the mod events queued for the host into `out` as "<kind>\t<fields>\n" records (the
/// fields as the bus states them for Lua: numbers, true/false, 'strings'). Returns the bytes
/// written; an event that does not fit waits for the next call.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostDrainModEvents(char* out, uint32_t capacity) {
    return static_cast<uint32_t>(refii::mods::DrainEventsForHost(out, capacity));
}

/// Which event kinds the host wants posted: word 0 of the mask (bit = kind, kinds 0..63). The
/// mask is REFII_MOD_HOST_MASK_WORDS words (core/mod_values.h); the words past this one and the
/// next arrive through the command lane (`mask_word`). Every word 0 clears the queue.
REFII_HOST_ABI_EXPORT void RefiiHostSetModEventMask(uint64_t mask) {
    refii::mods::SetHostEventMaskWord(0, mask);
}

/// Word 1 of the same mask: kinds 64..127 (bit = kind − 64).
REFII_HOST_ABI_EXPORT void RefiiHostSetModEventMaskHigh(uint64_t mask) {
    refii::mods::SetHostEventMaskWord(1, mask);
}

/// A helper call or a query for the guest tick (the grammar is Fable2/src/vfs/src/hooks/mod_commands.cpp); a
/// query's reply comes back through RefiiHostDrainModEvents under kind 1000 with its id.
REFII_HOST_ABI_EXPORT void RefiiHostPostModCommand(const char* line, uint32_t line_length) {
    if (line != nullptr) {
        refii::mods::PostCommandFromHost(std::string_view(line, line_length));
    }
}

/// The mods' Lua errors since the last call, one per line, oldest first. Returns the bytes written.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostDrainModErrors(char* out, uint32_t capacity) {
    return static_cast<uint32_t>(refii::mods::DrainErrorsForHost(out, capacity));
}

/// The host's verdict handler for Godot scripts (null to remove), called on the guest thread.
REFII_HOST_ABI_EXPORT void RefiiHostSetModVerdictHandler(refii_mod_verdict_fn handler) {
    refii_bridge_mod_set_verdict_handler(handler);
}

/// A read-only query verb and its words ("VERB ARGS...") answered at once into `out` as
/// "ok=true|false,<fields>" — only from inside the verdict handler, on the guest thread; the length,
/// REFII_MOD_READ_OUTSIDE anywhere else, REFII_MOD_READ_REFUSED for a verb that is not a read.
REFII_HOST_ABI_EXPORT int32_t RefiiHostModVerdictRead(const char* line, size_t line_length, char* out, size_t capacity) {
    return refii_bridge_mod_verdict_read(line, line_length, out, capacity);
}

/// Which event kinds the verdict handler is asked about: word 0 (bit = kind, kinds 0..63); the
/// mask has the event mask's shape, its later words arriving through the command lane.
REFII_HOST_ABI_EXPORT void RefiiHostSetModVerdictMask(uint64_t mask) {
    refii_bridge_mod_set_verdict_mask_word(0, mask);
}

/// Word 1 of the same mask: kinds 64..127 (bit = kind − 64).
REFII_HOST_ABI_EXPORT void RefiiHostSetModVerdictMaskHigh(uint64_t mask) {
    refii_bridge_mod_set_verdict_mask_word(1, mask);
}

/// The entity a mod handle stands for (what a Godot script holds), or 0.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostModHandleAddress(uint32_t handle) {
    return refii_bridge_mod_handle_address(handle);
}

/// A mod input action's edge for player 1 or 2; the guest raises InputAction on its next tick.
REFII_HOST_ABI_EXPORT void RefiiHostPostModInput(const char* action, uint32_t action_length,
                                                 int32_t player, int32_t pressed) {
    if (action != nullptr) {
        refii::mods::PostInputFromHost(std::string_view(action, action_length), player, pressed != 0);
    }
}

/// States which directory owns this install, before the guest is brought up.
///
/// Embedded, GetExecutableFolder() is the HOST's directory — Godot's — so the guest's
/// config, saves and cache would land beside whatever binary is hosting it.
///
/// Must be called BEFORE RefiiHostInitialize: paths are resolved once, during startup.
REFII_HOST_ABI_EXPORT void RefiiHostSetAppRoot(const char* root) {
    RefiiSetAppRoot(root != nullptr && root[0] != '\0' ? std::filesystem::path{root}
                                                       : std::filesystem::path{});
}

/// States the runtime config file the guest loads its cvars from: the running title's own, never
/// another title's. The host knows which title it started; this core and the runtime serve every
/// title and name none.
///
/// Selects the user's own game module (Android's private copy) before guest initialization.
/// Returns zero with a diagnostic for an invalid path or a change after a load attempt.
REFII_HOST_ABI_EXPORT int RefiiHostSetGameModulePath(const char* path, char* out, std::size_t capacity) {
    std::string error;
    const bool success = refii::payload::SetModulePath(path != nullptr ? path : "", error);
    WriteOut(success ? "game module path selected" : error, out, capacity);
    return success ? 1 : 0;
}

/// Must be called BEFORE RefiiHostInitialize, with RefiiHostSetAppRoot: paths are resolved once.
REFII_HOST_ABI_EXPORT void RefiiHostSetConfigPath(const char* path) {
    RefiiSetConfigPath(path != nullptr && path[0] != '\0' ? std::filesystem::path{path}
                                                         : std::filesystem::path{});
}

/// Must be called BEFORE RefiiHostInitialize: the running title's log folder, which the guest's
/// logs, its crash record and the hang watchdog write into.
REFII_HOST_ABI_EXPORT void RefiiHostSetLogDirectory(const char* path) {
    RefiiSetLogDirectory(path != nullptr && path[0] != '\0' ? std::filesystem::path{path}
                                                            : std::filesystem::path{});
}

/// One error the host engine reported, kept for the crash record (the last 32 distinct lines,
/// repeats counted). Any thread, before or after RefiiHostInitialize.
REFII_HOST_ABI_EXPORT void RefiiHostNoteEngineError(const char* text) {
    RefiiNoteEngineError(text);
}

/// What the host engine last said of itself (adapter, graphics memory in use, window), one line,
/// the newest replacing the last; the crash record carries it.
REFII_HOST_ABI_EXPORT void RefiiHostNoteEngineState(const char* text) {
    RefiiNoteEngineState(text);
}

/// Arms native crash/abort/terminate handlers and resolves the title's crash log path early
/// (before shader warmup and guest initialization). Safe to call multiple times.
REFII_HOST_ABI_EXPORT void RefiiHostArmCrashHandlers(void) {
    ArmEarlyCrashHandlers();
}

// ---------------------------------------------------------------------------------
// Audio
// ---------------------------------------------------------------------------------

/// The frame geometry, so the host does not hard-code what the binary states. The frames
/// themselves are taken by the Godot audio effect in godot_audio_effect.cpp — in-process, on
/// Godot's audio thread — which also carries the output's configure, detach and stats exports.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostAudioSampleRate(void) { return refii::vfs::kGuestAudioSampleRate; }
REFII_HOST_ABI_EXPORT uint32_t RefiiHostAudioSamplesPerFrame(void) {
    return refii::vfs::kGuestAudioSamplesPerFrame;
}

/// Health. `pushed` settles at 187.5/s (48000/256) once the guest is producing; `dropped`
/// climbing means nothing is draining.
REFII_HOST_ABI_EXPORT void RefiiHostAudioStats(uint32_t* out_queued_frames, uint64_t* out_pushed,
                         uint64_t* out_popped, uint64_t* out_dropped,
                         int* out_driver_installed) {
    if (out_queued_frames != nullptr) {
        *out_queued_frames = refii::vfs::HostAudioQueuedFrames();
    }
    uint64_t pushed = 0;
    uint64_t popped = 0;
    uint64_t dropped = 0;
    refii::vfs::HostAudioCounters(&pushed, &popped, &dropped);
    if (out_pushed != nullptr) {
        *out_pushed = pushed;
    }
    if (out_popped != nullptr) {
        *out_popped = popped;
    }
    if (out_dropped != nullptr) {
        *out_dropped = dropped;
    }
    if (out_driver_installed != nullptr) {
        *out_driver_installed = refii::vfs::HostAudioDriverInstalled() ? 1 : 0;
    }
}

/// One live voice, flattened for P/Invoke. Mirrors refii::vfs::VoiceRecord field for
/// field; keep the two in step.
struct RefiiHostVoice {
    uint32_t handle;
    uint32_t generation;
    uint32_t sample_rate;
    uint32_t channels;
    uint32_t started;
    uint32_t retired;
    float volume;
    float pitch_ratio;
    uint32_t queued_bytes;
    uint32_t submitted_seq;
    float pan_left;
    float pan_right;
};

/// Snapshots the live voices. Pass a null buffer to count. Returns how many exist, which
/// may exceed `capacity` — the host should grow and ask again rather than lose voices.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetVoices(RefiiHostVoice* out, uint32_t capacity) {
    static_assert(sizeof(RefiiHostVoice) == sizeof(refii::vfs::VoiceRecord),
                  "RefiiHostVoice must mirror VoiceRecord exactly; a mismatch marshals "
                  "garbage into C# rather than failing to build");

    if (out == nullptr) {
        return refii::vfs::TakeVoiceRecords(nullptr, 0);
    }
    return refii::vfs::TakeVoiceRecords(reinterpret_cast<refii::vfs::VoiceRecord*>(out),
                                        capacity);
}

/// Drains one voice's PCM as interleaved 16-bit samples. `generation` guards against the
/// guest recycling a handle: a mismatch returns 0 rather than the wrong sound's audio.
/// Returns bytes written.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostTakeVoicePcm(uint32_t handle, uint32_t generation, void* out,
                               uint32_t capacity) {
    return refii::vfs::TakeVoicePcm(handle, generation, out, capacity);
}

/// Hands per-voice playback to the host. While set, the guest's MIXED frame is discarded
/// instead of queued, since Godot is playing the individual voices. The mixer keeps running
/// and keeps being credited: it is the audio clock.
REFII_HOST_ABI_EXPORT void RefiiHostSetVoicePlaybackOwned(int owned) {
    refii::vfs::SetVoiceCaptureOwnsOutput(owned != 0);
}

/// The host's arguments as a clamped ControllerState.
static refii::host::ControllerState HostControllerState(int connected, uint32_t buttons,
                                 uint32_t left_trigger, uint32_t right_trigger,
                                 int32_t thumb_lx, int32_t thumb_ly, int32_t thumb_rx,
                                 int32_t thumb_ry) {
    const auto clamp_axis = [](int32_t value) {
        if (value < -32768) return static_cast<int16_t>(-32768);
        if (value > 32767) return static_cast<int16_t>(32767);
        return static_cast<int16_t>(value);
    };

    refii::host::ControllerState state;
    state.connected = connected != 0;
    state.buttons = static_cast<uint16_t>(buttons & 0xFFFFu);
    state.left_trigger = static_cast<uint8_t>(left_trigger > 255 ? 255 : left_trigger);
    state.right_trigger = static_cast<uint8_t>(right_trigger > 255 ? 255 : right_trigger);
    state.thumb_lx = clamp_axis(thumb_lx);
    state.thumb_ly = clamp_axis(thumb_ly);
    state.thumb_rx = clamp_axis(thumb_rx);
    state.thumb_ry = clamp_axis(thumb_ry);
    return state;
}

/// Publishes one controller's state, in XInput terms, for the guest to read.
///
/// Godot owns input the same way it owns the window: it reads the real device and pushes
/// a snapshot here, and the guest's XInput calls are served from it. Translating to Xbox
/// vocabulary happens once, on the way in.
///
/// `buttons` is a mask of X_INPUT_GAMEPAD_* bits; triggers are 0..255; thumbsticks are
/// -32768..32767 with +Y up, which is the Xbox convention and NOT Godot's screen-space
/// one — the caller flips it.
///
/// Safe to call every frame from the host's main thread while the guest reads on its
/// own. The desktop keeps its seqlock; Android takes a small native snapshot lock so the
/// state and its optional consumption tag have one coherent lifetime.
REFII_HOST_ABI_EXPORT void RefiiHostSetControllerState(uint32_t user_index, int connected, uint32_t buttons,
                                 uint32_t left_trigger, uint32_t right_trigger,
                                 int32_t thumb_lx, int32_t thumb_ly, int32_t thumb_rx,
                                 int32_t thumb_ry) {
    refii::host::PublishControllerState(user_index, HostControllerState(connected, buttons,
        left_trigger, right_trigger, thumb_lx, thumb_ly, thumb_rx, thumb_ry));
    // A user signed in to the shared profile is signed out once its pad has gone (shadow xam_user.cpp).
    RefiiXamNotePad(user_index, connected);
}

/// Android's physical-phase publication. The tag is independent of analog packet updates; it is
/// acknowledged only after the input system copies a non-null state.
REFII_HOST_ABI_EXPORT void RefiiHostSetControllerStateTracked(uint32_t user_index, int connected,
                                 uint32_t buttons, uint32_t left_trigger, uint32_t right_trigger,
                                 int32_t thumb_lx, int32_t thumb_ly, int32_t thumb_rx,
                                 int32_t thumb_ry, uint64_t receipt_token) {
    refii::host::PublishControllerStateTracked(user_index, HostControllerState(connected, buttons,
        left_trigger, right_trigger, thumb_lx, thumb_ly, thumb_rx, thumb_ry), receipt_token);
    RefiiXamNotePad(user_index, connected);
}

/// The last successful non-null state-copy receipt (capabilities, vibration, NULL queries and
/// service-step counts excluded).
REFII_HOST_ABI_EXPORT uint64_t RefiiHostGetControllerReadReceipt(uint32_t user_index) {
    return refii::host::ControllerReadReceipt(user_index);
}

/// The guest's SIMULATION TICK, as the guest itself counts it.
///
/// `dword_83319650` is incremented by the world update, and it is the only thing in the
/// process that states when the simulation has actually advanced. Everything else a host
/// might time against — the audio clock, Godot's frame delta, wall time — measures OUR
/// clocks, and the whole question this answers is how the guest's clock relates to ours.
///
/// Two uses, and they are why it is exported rather than inferred:
///
/// 1. RATE. Sampled against wall time it gives the simulation rate directly. The sim is
///    paced by the audio device (the guest blocks in `PushHostAudioFrame`), and Godot
///    presents on vsync; those are two independent clocks, so a state that advances N times
///    a second sampled M times a second shows every character stepping unevenly however
///    correct each individual sample is. Knowing N is the difference between fixing that and
///    guessing at it.
///
/// 2. COHERENCE. Read before and after a pose copy it brackets the read. The rig arrays are
///    memcpy'd out of guest memory from Godot's thread while the simulation thread writes
///    them, with no lock on either side — so a straddled read is possible by construction,
///    and this is the cheapest thing that can DETECT one. Reading twice and comparing would
///    cost a second copy of the payload; a rig is up to 160 bones of 48 bytes and does not
///    deserve that.
///
/// Zero means the guest is absent. Callers must compare for INEQUALITY and must not assume
/// the value only ever grows, or grows by one: whether a level load resets it is not settled,
/// and a rate derived from a backwards step would be nonsense reported as fact.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetGuestFrame(void) {
    return refii_bridge_guest_frame();
}

/// The guest's time base, owned by the host: set the mode (negative leaves it), read the
/// counters, return the current mode.
///
/// Mode 0 is the real clock: the guest's loop runs its own wall-clock accumulator and, when it
/// falls behind, advances one step and re-bases, discarding the backlog (0x82276FA4). Mode 1
/// paces it — at most one high-frequency step between reads on a thread. Mode 2 drives it: time
/// moves only when the host grants steps, so the guest's tick rate is Godot's and its stepping
/// is deterministic (required for lockstep multiplayer).
///
/// `out_watchdog` counts lapses where no grant arrived and time resumed on its own so guest
/// threads on timed waits did not freeze. See rex_payload_bridge.h for the high-half fields.
REFII_HOST_ABI_EXPORT int RefiiHostSetTimeBaseMode(int mode, uint64_t* out_capped,
                                                   uint64_t* out_granted,
                                                   uint64_t* out_watchdog) {
    if (mode >= 0 || mode == -2 || mode == -3) {
        refii_bridge_rex_set_time_base_mode(mode);
    }

    refii_bridge_rex_time_base_stats(out_capped, out_granted, out_watchdog);
    return refii_bridge_rex_time_base_mode();
}

/// Grants the guest `steps` high-frequency steps of time. Driven mode only; ignored otherwise.
REFII_HOST_ABI_EXPORT void RefiiHostAdvanceTimeBase(uint32_t steps) {
    refii_bridge_rex_advance_time_base(steps);
}

/// Freezes or unfreezes the driven time base so intentional host holds (pause, load cover) do not
/// trigger the grant-silence watchdog.
REFII_HOST_ABI_EXPORT void RefiiHostSetTimeBaseFrozen(uint32_t frozen) {
    refii_bridge_rex_set_time_base_frozen(frozen != 0u ? 1 : 0);
}

//----------------------------------------------------------------------------------
// Achievements
//
// Godot owns achievements (Engine_Achievements): the definitions parsed from the title's XDBF,
// the unlock store and its file, the toast and the page. `refii_achievement` is the guest-facing
// seam only, and these exports are its two directions: the guest's writes and its UI
// requests come up; the XDBF comes up once; the unlocked set the host states goes down for the
// guest's own enumerator to read back.
//----------------------------------------------------------------------------------

/// Writes NEWER than `after_sequence`, oldest first. Returns how many were written.
///
/// A sequence, not a flushing queue: the seam keeps every write of the session stamped with a
/// monotonic sequence, so the read is idempotent and two readers cannot lose one between them.
/// `out_bindings` takes the serial of the writing user's binding (RefiiHostGetAchievementBindings),
/// 0 when the user was never bound.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetAchievementUnlocks(uint64_t after_sequence,
                                                             uint32_t* out_ids,
                                                             uint32_t* out_users,
                                                             uint64_t* out_sequences,
                                                             uint64_t* out_bindings,
                                                             uint32_t max_unlocks) {
    const std::vector<refii::achievement::AchievementUnlock> writes =
        refii::achievement::GetAchievementWritesAfter(after_sequence);
    if (writes.empty()) {
        return 0;
    }

    uint32_t written = 0;
    for (const auto& write : writes) {
        if (write.sequence <= after_sequence) continue;
        if (written >= max_unlocks) break;

        if (out_ids != nullptr) out_ids[written] = write.achievement_id;
        if (out_users != nullptr) out_users[written] = write.user_index;
        if (out_sequences != nullptr) out_sequences[written] = write.sequence;
        if (out_bindings != nullptr) out_bindings[written] = write.binding;
        ++written;
    }

    return written;
}

/// The title's XDBF resource. Returns the byte count — call with a null buffer to size it
/// first. Zero until the executable module has been launched.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetTitleXdbf(uint8_t* out_bytes, uint32_t capacity) {
    const std::vector<uint8_t> xdbf = refii::achievement::GetTitleXdbfSnapshot();
    if (out_bytes != nullptr && capacity != 0) {
        const size_t take = xdbf.size() < capacity ? xdbf.size() : capacity;
        std::memcpy(out_bytes, xdbf.data(), take);
    }

    return static_cast<uint32_t>(xdbf.size());
}

/// The guest's adoption points' bindings with a serial above `after_serial`, oldest first, one per
/// line: `serial<TAB>user<TAB>save<LF>` (save empty: a hero no save holds yet). Returns the bytes the
/// whole answer needs; writes it only when `capacity` holds it all (plus the null).
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetAchievementBindings(uint64_t after_serial, char* out, uint32_t capacity) {
    const std::vector<refii::achievement::UserBinding> bindings =
        refii::achievement::GetBindingsAfter(after_serial);
    if (bindings.empty()) {
        return 0;
    }
    std::string text;
    for (const auto& binding : bindings) {
        text += std::to_string(binding.serial) + '\t' + std::to_string(binding.user_index) + '\t' + binding.save + '\n';
    }
    if (out != nullptr && capacity > text.size()) {
        std::memcpy(out, text.data(), text.size());
        out[text.size()] = 0;
    }
    return static_cast<uint32_t>(text.size());
}

/// Every save's unlocked set, as the host's per-character stores have it, for the guest's per-user
/// `XamUserCreateAchievementEnumerator`: one save per line, `save<TAB>id:filetime,id:filetime,...<LF>`
/// (a filetime of 0: unlocked, time unknown). Replaces the previous statement.
REFII_HOST_ABI_EXPORT void RefiiHostSetSaveAchievementUnlocks(const char* table) {
    std::vector<refii::achievement::SaveUnlocks> saves;
    const std::string_view text = table != nullptr ? std::string_view(table) : std::string_view();
    for (size_t at = 0; at < text.size();) {
        size_t end = text.find('\n', at);
        if (end == std::string_view::npos) end = text.size();
        const std::string_view line = text.substr(at, end - at);
        at = end + 1;
        const size_t tab = line.find('\t');
        if (tab == std::string_view::npos || tab == 0) continue;
        refii::achievement::SaveUnlocks save;
        save.save = std::string(line.substr(0, tab));
        const std::string list(line.substr(tab + 1));
        for (size_t p = 0; p < list.size();) {
            size_t comma = list.find(',', p);
            if (comma == std::string::npos) comma = list.size();
            const std::string item = list.substr(p, comma - p);
            p = comma + 1;
            const size_t colon = item.find(':');
            const uint32_t id = static_cast<uint32_t>(std::strtoul(item.substr(0, colon).c_str(), nullptr, 10));
            if (id == 0) continue;
            save.ids.push_back(id);
            save.filetimes.push_back(colon == std::string::npos ? 0ull : std::strtoull(item.substr(colon + 1).c_str(), nullptr, 10));
        }
        saves.push_back(std::move(save));
    }
    refii::achievement::SetSaveUnlocks(std::move(saves));
}

/// How many times the guest has called `XamShowAchievementsUI` this session; the host opens
/// its page on every increment.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetAchievementsUiRequests(void) {
    return refii::achievement::GetAchievementsUiRequestCount();
}

/// The rumble the guest last asked for, 0..65535 per motor. Returns 1 on success.
REFII_HOST_ABI_EXPORT int RefiiHostGetVibration(uint32_t user_index, uint32_t* out_left, uint32_t* out_right) {
    uint16_t left = 0;
    uint16_t right = 0;
    if (!refii::host::TakeVibration(user_index, &left, &right)) {
        return 0;
    }

    if (out_left != nullptr) {
        *out_left = left;
    }
    if (out_right != nullptr) {
        *out_right = right;
    }
    return 1;
}
}  // extern "C"
