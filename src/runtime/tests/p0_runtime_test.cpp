// Host unit tests for Stage P0 shared runtime state in `refii_runtime`.
// Covers renderer mode state, appearance forget & slot recycling past 512 entities,
// world-icon cached ordering & empty fast-path, mod-error atomic drain, and player-store generation.

#include <atomic>
#include <cassert>
#include <chrono>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <iterator>
#include <limits>
#include <string>
#include <thread>
#include <vector>

#include <rex/string/utf8.h>

#include "anim_batch_cache.h"
#include "core/audio_state.h"
#include "core/door_pose_guard.h"
#include "core/entity_walk_common.h"
#include "core/gui_native_calls.h"
#include "core/mod_values.h"
#include "core/mouse_look_state.h"
#include "core/payload_bridge.h"
#include "core/rex_payload_bridge.h"
#include "core/refii_mod_bus.h"
#include "core/stated_entities.h"
#include "core/stated_fx_events.h"
#include "core/stated_static_world.h"
#include "core/told_statements.h"
#include "core/world_look_gate.h"

namespace {

void TestRendererMode() {
  refii_bridge_reset_classic_renderer_for_test();
  assert(refii_bridge_is_renderer_mode_latched() == 0);
  assert(refii_bridge_is_classic_renderer() == 0);

  // First call latches Classic mode for the session; conflicting subsequent writes are ignored.
  refii_bridge_set_classic_renderer(1);
  assert(refii_bridge_is_renderer_mode_latched() == 1);
  assert(refii_bridge_is_classic_renderer() == 1);
  refii_bridge_set_classic_renderer(0);
  assert(refii_bridge_is_classic_renderer() == 1);

  refii_bridge_reset_classic_renderer_for_test();
  assert(refii_bridge_is_renderer_mode_latched() == 0);
  assert(refii_bridge_is_classic_renderer() == 0);

  // First call latching Modern rejects conflicting Classic write until reset in tests.
  refii_bridge_set_classic_renderer(0);
  assert(refii_bridge_is_renderer_mode_latched() == 1);
  assert(refii_bridge_is_classic_renderer() == 0);
  refii_bridge_set_classic_renderer(42);
  assert(refii_bridge_is_classic_renderer() == 0);

  refii_bridge_reset_classic_renderer_for_test();
}

void TestStatedLightingWorld() {
  refii_bridge_lighting_clear();

  RefiiLightStateChangeEvent drained_lights[8] = {};
  RefiiSnowPushEvent drained_snow[4] = {};
  assert(refii_bridge_lighting_drain_light_states(drained_lights, 8u) == 0u);
  assert(refii_bridge_lighting_drain_snow_pushes(drained_snow, 4u) == 0u);

  // Verify overflow wraps oldest out so latest 256 survive in FIFO order.
  for (uint32_t i = 1u; i <= 260u; ++i) {
    RefiiLightStateChangeEvent ev{};
    ev.record_hash = 0x1000u + i;
    ev.entity_addr = 0x80000000u + i;
    ev.active = static_cast<uint8_t>(i & 1u);
    ev.flags = REFII_LIGHT_EVENT_HAS_COLOR;
    ev.r = static_cast<float>(i);
    refii_bridge_lighting_push_light_state(&ev);
  }
  RefiiLightStateChangeEvent batch[260] = {};
  const uint32_t got_lights = refii_bridge_lighting_drain_light_states(batch, 260u);
  assert(got_lights == 256u);
  assert(batch[0].record_hash == 0x1005u);
  assert(batch[255].record_hash == 0x1000u + 260u);
  assert(refii_bridge_lighting_drain_light_states(drained_lights, 8u) == 0u);

  for (uint32_t i = 1u; i <= 10u; ++i) {
    RefiiSnowPushEvent snow{};
    snow.clock_seconds = static_cast<float>(i) * 0.5f;
    snow.slots[0] = static_cast<float>(i);
    refii_bridge_lighting_push_snow_pushes(&snow);
  }
  RefiiSnowPushEvent snow_batch[10] = {};
  const uint32_t got_snow = refii_bridge_lighting_drain_snow_pushes(snow_batch, 10u);
  assert(got_snow == 8u);
  assert(snow_batch[0].clock_seconds == 1.5f);
  assert(snow_batch[7].clock_seconds == 5.0f);

  RefiiLightStateChangeEvent clear_ev{};
  clear_ev.record_hash = 42u;
  refii_bridge_lighting_push_light_state(&clear_ev);
  refii_bridge_lighting_clear();
  assert(refii_bridge_lighting_drain_light_states(drained_lights, 8u) == 0u);
}

void TestAppearanceForgetAndRecyclePastCap() {
  // Spawn 700 short-lived entities (> kMaxEntities = 512) and forget each on destruction.
  // Before P0.3, slots were never released and entities >= 512 dropped silently.
  const uint32_t sample_morphs[2] = {0x11111111u, 0x3F800000u};
  const uint32_t sample_layers[REFII_TEXTURE_LAYER_WORDS] = {0x22222222u, 1u, 0x3F800000u, 0u, 0u, 0u, 0u};
  uint32_t out_morphs[8] = {};
  uint32_t out_layers[16] = {};
  uint32_t gen = 0u;
  uint64_t statements = 0u;

  for (uint32_t i = 1u; i <= 700u; ++i) {
    const uint32_t entity = 0x84000000u + (i * 0x100u);
    refii_bridge_part_morph_stated(entity, 0xAABB0000u + i, sample_morphs, 1u);

    refii_bridge_texture_layers_begin(entity);
    refii_bridge_texture_layers_stated(entity, 0xCCDD0000u + i, 1u, sample_layers, 1u);
    refii_bridge_texture_layers_end(entity);

    assert(refii_bridge_part_morphs_read(entity, out_morphs, 8u, &gen, &statements) == 4u);
    assert(refii_bridge_texture_layers_read(entity, out_layers, 16u, 0xFFu, &gen, &statements) ==
           2u + REFII_TEXTURE_LAYER_WORDS);

    refii_bridge_appearance_forget(entity);

    assert(refii_bridge_part_morphs_read(entity, out_morphs, 8u, &gen, &statements) == 0u);
    assert(refii_bridge_texture_layers_read(entity, out_layers, 16u, 0xFFu, &gen, &statements) == 0u);
  }
}

void TestWorldIconsOrderAndEmptyFastPath() {
  uint32_t ids[8] = {};
  uint32_t words[8 * REFII_WORLD_ICON_WORDS] = {};
  float values[8 * REFII_WORLD_ICON_VALUES] = {};
  char text[1024] = {};

  assert(refii_bridge_world_icons_read(ids, words, values, text, sizeof(text), 8u) == 0u);
  assert(refii_bridge_emotion_choices_read(ids, words, values, text, sizeof(text), 8u) == 0u);

  uint32_t icon_words[REFII_WORLD_ICON_WORDS] = {};
  float icon_values[REFII_WORLD_ICON_VALUES] = {};
  const char name1[] = "a\0b\0c";
  const char name2[] = "d\0e\0f";
  refii_bridge_world_icon_stated(100u, 1, icon_words, icon_values, name1, sizeof(name1) - 1u);
  refii_bridge_world_icon_stated(200u, 1, icon_words, icon_values, name2, sizeof(name2) - 1u);

  const uint32_t read_count =
      refii_bridge_world_icons_read(ids, words, values, text, sizeof(text), 8u);
  assert(read_count == 2u);
  assert(ids[0] == 100u && ids[1] == 200u);

  refii_bridge_world_icon_removed(100u);
  assert(refii_bridge_world_icons_read(ids, words, values, text, sizeof(text), 8u) == 1u);
  assert(ids[0] == 200u);

  refii_bridge_world_icon_removed(200u);
  assert(refii_bridge_world_icons_read(ids, words, values, text, sizeof(text), 8u) == 0u);
}

void TestModErrorsAtomicDrain() {
  char buf[512] = {};
  assert(refii::mods::DrainErrorsForHost(buf, sizeof(buf)) == 0u);

  const char err[] = "testmod: sample error";
  refii_bridge_mod_error_post(err, sizeof(err) - 1u);
  const size_t drained = refii::mods::DrainErrorsForHost(buf, sizeof(buf));
  assert(drained > 0u);
  assert(std::string(buf, drained) == "testmod: sample error\n");
  assert(refii::mods::DrainErrorsForHost(buf, sizeof(buf)) == 0u);
}

void TestPlayerStoreGeneration() {
  refii_bridge_player_set_owned(1u);
  const uint32_t g0 = refii_bridge_player_store_generation();
  assert(g0 >= 1u);

  const char key[] = "test_slider";
  refii_bridge_player_write(1, key, sizeof(key) - 1u, 0.75f, 0, 1);
  const uint32_t g1 = refii_bridge_player_store_generation();
  assert(g1 > g0);

  // Redundant write with identical value + saved flag should be a no-op.
  refii_bridge_player_write(1, key, sizeof(key) - 1u, 0.75f, 0, 1);
  assert(refii_bridge_player_store_generation() == g1);

  refii_bridge_player_clear(1, 1);
  const uint32_t g2 = refii_bridge_player_store_generation();
  assert(g2 > g1);
}

void TestMorphGenerationAndBatchCache() {
  static_assert(sizeof(refii::hostcore::RefiiAnimBatchHeader) == 24u);
  static_assert(sizeof(refii::hostcore::RefiiPoseDeltaRequest) == 8u);
  static_assert(sizeof(refii::hostcore::RefiiPoseDeltaHeader) == 20u);
  static_assert(sizeof(refii::hostcore::RefiiSparseScale) == 16u);
  static_assert(sizeof(refii::hostcore::RefiiFacialQuat) == 20u);
  static_assert(sizeof(refii::hostcore::RefiiFacialBonePair) == 4u);

  refii_bridge_morph_clear();
  const uint32_t entity = 0x84001234u;
  assert(refii_bridge_morph_generation(entity) == 0u);
  refii_bridge_morph_touch(entity);
  const uint32_t m1 = refii_bridge_morph_generation(entity);
  assert(m1 == 1u);
  refii_bridge_morph_touch(entity);
  assert(refii_bridge_morph_generation(entity) == 2u);
  refii_bridge_morph_clear();
  assert(refii_bridge_morph_generation(entity) == 0u);

  assert(refii_bridge_keep_animated_in_view() == 1);
  refii_bridge_set_keep_animated_in_view(0);
  assert(refii_bridge_keep_animated_in_view() == 0);
  refii_bridge_set_keep_animated_in_view(1);
  assert(refii_bridge_keep_animated_in_view() == 1);

  refii_bridge_set_viewport_aspect(16.0f / 9.0f);
  assert(std::fabs(refii_bridge_viewport_aspect() - (16.0f / 9.0f)) < 1e-4f);
  refii_bridge_set_viewport_aspect(0.0f);

  refii::hostcore::RefiiAnimBatchCache cache;
  assert(!cache.IsAnimUnchanged(entity, 0x1234ULL, 1u, 2u));
  cache.CommitAnim(entity, 0x1234ULL, 1u, 2u);
  assert(cache.IsAnimUnchanged(entity, 0x1234ULL, 1u, 2u));
  assert(!cache.IsAnimUnchanged(entity, 0x1235ULL, 1u, 2u));
  assert(!cache.IsAnimUnchanged(entity, 0x1234ULL, 9u, 2u));

  // Simulated truncation must not overwrite cache until retry commits cleanly.
  cache.CommitPostOps(entity, 0xAAAULL, 1u, true);
  assert(cache.IsPostOpsUnchanged(entity, 0xAAAULL, 1u, true));
  assert(!cache.IsPostOpsUnchanged(entity, 0xBBBULL, 2u, true));

  // Pose delta request_flags transitions (e.g., entering anim_facial_distance) must miss cache.
  cache.CommitPoseDelta(entity, 0x85000000u, 0x777ULL, refii::hostcore::kRefiiPoseRequestSparseScales);
  {
    auto lock = cache.LockBatch();
    (void)lock;
    assert(cache.MatchesPoseDeltaBlockUnlocked(entity, 0x85000000u, refii::hostcore::kRefiiPoseRequestSparseScales));
    assert(!cache.MatchesPoseDeltaBlockUnlocked(entity, 0x85001000u, refii::hostcore::kRefiiPoseRequestSparseScales));
    assert(!cache.MatchesPoseDeltaBlockUnlocked(
        entity, 0x85000000u,
        refii::hostcore::kRefiiPoseRequestSparseScales | refii::hostcore::kRefiiPoseRequestFacialQuats));
  }
  assert(cache.IsPoseDeltaUnchanged(entity, 0x85000000u, 0x777ULL, refii::hostcore::kRefiiPoseRequestSparseScales));
  assert(!cache.IsPoseDeltaUnchanged(
      entity, 0x85000000u, 0x777ULL,
      refii::hostcore::kRefiiPoseRequestSparseScales | refii::hostcore::kRefiiPoseRequestFacialQuats));

  const refii::hostcore::RefiiFacialBonePair pairs[2] = {{12u, 3u}, {14u, 12u}};
  cache.RegisterFacialBones(0x8888000000000010ULL, pairs, 2u);
  refii::hostcore::RefiiFacialBonePair out_pairs[4]{};
  assert(cache.GetFacialBones(0x8888000000000010ULL, out_pairs, 4u) == 2u);
  assert(out_pairs[0].guest_bone == 12u && out_pairs[0].parent_guest_bone == 3);
  assert(out_pairs[1].guest_bone == 14u && out_pairs[1].parent_guest_bone == 12);

  cache.Clear();
  assert(!cache.IsAnimUnchanged(entity, 0x1234ULL, 1u, 2u));
  assert(cache.GetFacialBones(0x8888000000000010ULL, out_pairs, 4u) == 0u);
}

void Require(bool cond, const char* msg) {
  if (!cond) {
    std::fprintf(stderr, "p0_runtime_test FAILED: %s\n", msg);
    std::fflush(stderr);
    std::_Exit(1);
  }
}

void TestFxEventBusLifecycleAndOverflow() {
  static_assert(sizeof(RefiiFxEvent) == 96u, "RefiiFxEvent ABI size must stay 96 bytes");
  refii_bridge_fx_ev_clear();
  refii_bridge_fx_ev_set_host_owned_records(nullptr, 0u);

  const uint32_t handle = 0x1001u;
  const uint32_t owner = 0x10001000u;
  const uint32_t record_hash = 0xCAFEBABEu;
  refii_bridge_fx_ev_create(handle, 0x12345678u, owner, 0u, 0u);
  refii_bridge_fx_ev_mark_registered(handle);
  const float pos1[3] = {1.0f, 2.0f, 3.0f};
  const float quat1[4] = {0.0f, 0.0f, 0.0f, 1.0f};
  refii_bridge_fx_ev_transform_xyz(handle, pos1, quat1, REFII_FX_EVENT_FLAG_HAS_POS | REFII_FX_EVENT_FLAG_HAS_ORIENT);
  const float pos2[3] = {4.0f, 5.0f, 6.0f};
  refii_bridge_fx_ev_transform_xyz(handle, pos2, quat1, REFII_FX_EVENT_FLAG_HAS_POS | REFII_FX_EVENT_FLAG_HAS_ORIENT);
  refii_bridge_fx_ev_color(handle, 0.25f, 0.5f, 0.75f);
  refii_bridge_fx_ev_alpha(handle, 0.8f);
  refii_bridge_fx_ev_scale(handle, 2.0f);

  RefiiFxEvent evs[64] = {};
  float pts[64] = {};
  uint32_t pt_count = 0u;
  uint32_t count = refii_bridge_fx_ev_drain(evs, 64u, pts, 64u, &pt_count);
  Require(count >= 2u, "initial drain count >= 2");
  Require(evs[0].kind == REFII_FX_EVENT_CREATE, "first event is CREATE");
  const uint64_t uid1 = evs[0].uid;
  Require(uid1 > 0u, "first FX instance uid > 0");
  for (uint32_t i = 1u; i < count; ++i) {
    Require(evs[i].uid == uid1, "all events for active FX carry its instance uid");
  }

  // Reusing the same handle after KILL allocates a strictly greater monotonic 64-bit uid.
  const uint32_t reuse_h = 0x1009u;
  refii_bridge_fx_ev_create(reuse_h, 0x99887766u, owner, 0u, 0u);
  refii_bridge_fx_ev_kill(reuse_h);
  refii_bridge_fx_ev_create(reuse_h, 0x99887766u, owner, 0u, 0u);
  RefiiFxEvent reuse_evs[16] = {};
  uint32_t reuse_count = refii_bridge_fx_ev_drain(reuse_evs, 16u, pts, 64u, &pt_count);
  Require(reuse_count == 3u, "reuse lifecycle emits CREATE, KILL, CREATE");
  Require(reuse_evs[0].kind == REFII_FX_EVENT_CREATE && reuse_evs[1].kind == REFII_FX_EVENT_KILL &&
              reuse_evs[2].kind == REFII_FX_EVENT_CREATE,
          "reuse event kinds match CREATE, KILL, CREATE");
  Require(reuse_evs[0].uid > uid1 && reuse_evs[1].uid == reuse_evs[0].uid &&
              reuse_evs[2].uid > reuse_evs[0].uid,
          "monotonic 64-bit uids never collide across handle reuse");
  uint32_t tf_count = 0u;
  float last_tf_x = 0.0f;
  for (uint32_t i = 0u; i < count; ++i) {
    if (evs[i].kind == REFII_FX_EVENT_TRANSFORM) {
      ++tf_count;
      last_tf_x = evs[i].pos[0];
    }
  }
  Require(tf_count == 1u, "unread transform coalesced to 1");
  Require(last_tf_x == 4.0f, "coalesced transform keeps latest position");

  // Attached transform suppression vs free-moving (owner != 0, attached == 0).
  const uint32_t attached_target = 0x10002000u;
  refii_bridge_fx_ev_attach(handle, owner, attached_target, 0u);
  const float pos3[3] = {7.0f, 8.0f, 9.0f};
  refii_bridge_fx_ev_transform_xyz(handle, pos3, quat1, REFII_FX_EVENT_FLAG_HAS_POS);
  count = refii_bridge_fx_ev_drain(evs, 64u, pts, 64u, &pt_count);
  for (uint32_t i = 0u; i < count; ++i) {
    Require(evs[i].kind != REFII_FX_EVENT_TRANSFORM, "attached handle suppresses TRANSFORM");
  }
  refii_bridge_fx_ev_attach(handle, owner, 0u, 0u);
  refii_bridge_fx_ev_transform_xyz(handle, pos3, quat1, REFII_FX_EVENT_FLAG_HAS_POS);
  count = refii_bridge_fx_ev_drain(evs, 64u, pts, 64u, &pt_count);
  bool saw_tf_after_detach = false;
  for (uint32_t i = 0u; i < count; ++i) {
    if (evs[i].kind == REFII_FX_EVENT_TRANSFORM && evs[i].pos[0] == 7.0f) {
      saw_tf_after_detach = true;
    }
  }
  Require(saw_tf_after_detach, "detached free-moving handle resumes TRANSFORM");

  // Host-owned standing record suppression preserves ENTITY_FX_ACTIVE events.
  refii_bridge_fx_ev_set_host_owned_records(&record_hash, 1u);
  Require(refii_bridge_fx_ev_is_host_owned_record(record_hash) == 1, "host-owned record registered");
  Require(refii_bridge_fx_ev_is_host_owned_record(0xDEADBEEFu) == 0, "unrelated record not host-owned");
  const uint32_t static_handle = 0x2002u;
  refii_bridge_fx_ev_create(static_handle, 0x22223333u, owner, 0u, 0u);
  refii_bridge_fx_ev_attach(static_handle, owner, 0u, record_hash);
  refii_bridge_fx_ev_suppress_handle(static_handle);
  refii_bridge_fx_ev_entity_active(record_hash, owner, 0);
  count = refii_bridge_fx_ev_drain(evs, 64u, pts, 64u, &pt_count);
  bool saw_entity_active = false;
  for (uint32_t i = 0u; i < count; ++i) {
    if (evs[i].kind == REFII_FX_EVENT_ENTITY_FX_ACTIVE) {
      saw_entity_active = (evs[i].name_hash == record_hash &&
                           evs[i].owner_entity == owner &&
                           (evs[i].flags & REFII_FX_EVENT_FLAG_ENTITY_ACTIVE) == 0u);
    }
  }
  Require(saw_entity_active, "ENTITY_FX_ACTIVE preserved across suppression");

  // Reconcile kills handle absent from live set.
  const uint32_t live_only = static_handle;
  refii_bridge_fx_ev_reconcile_live_handles(&live_only, 1u);
  count = refii_bridge_fx_ev_drain(evs, 64u, pts, 64u, &pt_count);
  bool saw_reconcile_kill = false;
  for (uint32_t i = 0u; i < count; ++i) {
    if (evs[i].handle == handle && evs[i].kind == REFII_FX_EVENT_KILL) {
      saw_reconcile_kill = true;
    }
  }
  Require(saw_reconcile_kill, "reconcile emits KILL for absent handle");

  // Repeated unread updates on one handle coalesce cleanly without overflowing.
  refii_bridge_fx_ev_clear();
  refii_bridge_fx_ev_set_host_owned_records(nullptr, 0u);
  const uint32_t live_h = 0x3003u;
  refii_bridge_fx_ev_create(live_h, 0x44445555u, owner, 0u, 0u);
  refii_bridge_fx_ev_mark_registered(live_h);
  for (uint32_t i = 0u; i < 128u; ++i) {
    refii_bridge_fx_ev_color(live_h, 1.0f, 0.5f, static_cast<float>(i) / 128.0f);
  }
  count = refii_bridge_fx_ev_drain(evs, 64u, pts, 64u, &pt_count);
  Require(count == 2u, "unread color updates coalesce into 2 total events");

  // Genuine ring overflow (> kMaxQueuedEvents = 4096) emits RESYNC_BEGIN..RESYNC_DONE snapshot.
  for (uint32_t i = 0u; i < 4200u; ++i) {
    refii_bridge_fx_ev_create(0x10000u + i, 0x55556666u, owner, 0u, 0u);
  }
  std::vector<RefiiFxEvent> resync_evs(512u);
  bool saw_resync_begin = false;
  bool saw_resync_create = false;
  bool saw_resync_done = false;
  for (uint32_t pass = 0u; pass < 32u; ++pass) {
    count = refii_bridge_fx_ev_drain(resync_evs.data(), 512u, pts, 64u, &pt_count);
    if (count == 0u) {
      break;
    }
    if (pass == 0u) {
      saw_resync_begin = (resync_evs[0].kind == REFII_FX_EVENT_RESYNC_BEGIN);
    }
    for (uint32_t i = 0u; i < count; ++i) {
      if (resync_evs[i].kind == REFII_FX_EVENT_CREATE && resync_evs[i].handle == live_h) {
        saw_resync_create = true;
      }
      if (resync_evs[i].kind == REFII_FX_EVENT_RESYNC_DONE) {
        saw_resync_done = true;
      }
    }
  }
  Require(saw_resync_begin, "overflow starts with RESYNC_BEGIN");
  Require(saw_resync_create, "overflow snapshot includes live handle CREATE");
  Require(saw_resync_done, "overflow ends with RESYNC_DONE");
  refii_bridge_fx_ev_clear();
  Require(refii_bridge_fx_ev_drain(evs, 64u, pts, 64u, &pt_count) == 0u, "clear drains empty");
}

void TestUnifiedDecalsAndDrunkState() {
  static_assert(sizeof(RefiiDrunkState) == 8u, "RefiiDrunkState ABI size must stay 8 bytes");
  refii_bridge_world_clear();

  RefiiDrunkState drunk = {};
  refii_bridge_drunk_read(&drunk);
  const uint32_t gen0 = drunk.generation;
  Require(gen0 >= 1u && drunk.drunk_mask == 0u, "drunk starts with mask 0");
  refii_bridge_drunk_set_mask(0u);
  Require(refii_bridge_drunk_needs_poll() == 0, "sober set_mask(0) clears drunk_needs_poll");

  refii_bridge_drunk_note_activity();
  Require(refii_bridge_drunk_needs_poll() == 1, "activity enables drunk poll");
  refii_bridge_drunk_set_mask(0x01u);
  refii_bridge_drunk_read(&drunk);
  Require(drunk.generation > gen0 && drunk.drunk_mask == 0x01u, "drunk mask increments generation");

  refii_bridge_world_twin_entity_set(7u, 0x20004000u);
  Require(refii_bridge_world_twin_entity_lookup(7u) == 0x20004000u, "twin entity lookup returns set entity");

  const uint32_t decal_owner = 0x10009000u;
  uint32_t words[REFII_WORLD_DECAL_WORDS] = {};
  words[1] = decal_owner;
  words[2] = 0x11112222u;
  words[15] = refii_bridge_world_twin_entity_lookup(7u);
  refii_bridge_world_decal_stated(words);

  uint32_t serial1 = 0u;
  uint32_t owned1 = 0u;
  refii_bridge_world_decals_meta(&serial1, &owned1);
  Require(serial1 >= 1u && owned1 == 1u, "decal stated updates serial and owned count");

  uint32_t out_decals[REFII_WORLD_DECAL_WORDS * 4u] = {};
  uint32_t read_serial = 0u;
  uint32_t decal_count = refii_bridge_world_decals_read(
      out_decals, static_cast<uint32_t>(std::size(out_decals)), &read_serial);
  Require(decal_count == 1u, "reads 1 stated decal");
  Require(read_serial == serial1, "decal read serial matches meta");
  Require(out_decals[0] == serial1 && out_decals[2] == 0x11112222u && out_decals[15] == 0x20004000u,
          "decal words including ownerEntity round-trip");

  refii_bridge_world_decals_dropped(decal_owner);
  uint32_t serial2 = 0u;
  uint32_t owned2 = 99u;
  refii_bridge_world_decals_meta(&serial2, &owned2);
  Require(serial2 > serial1 && owned2 == 0u, "dropped removes owned decals and advances serial");

  refii_bridge_world_decal_stated(words);
  refii_bridge_world_decals_cleared();
  Require(refii_bridge_world_decals_read(
              out_decals, static_cast<uint32_t>(std::size(out_decals)), &read_serial) == 0u,
          "decals_cleared empties decal ring");
  Require(refii_bridge_world_twin_entity_lookup(7u) == 0x20004000u,
          "decals_cleared preserves twin entity mappings");

  refii_bridge_world_decal_stated(words);
  refii_bridge_world_clear();
  refii_bridge_drunk_read(&drunk);
  Require(drunk.drunk_mask == 0u, "world_clear resets drunk state");
  Require(refii_bridge_world_twin_entity_lookup(7u) == 0u, "world_clear resets twin entity table");
  Require(refii_bridge_world_decals_read(
              out_decals, static_cast<uint32_t>(std::size(out_decals)), &read_serial) == 0u,
          "world_clear empties decal ring");
}

void TestStatedStaticWorldEventsAndOverflow() {
  static_assert(sizeof(RefiiStaticWorldEvent) == 48u, "RefiiStaticWorldEvent ABI size must stay 48 bytes");
  refii_bridge_static_world_clear();
  Require(refii_bridge_static_world_is_armed() == 0, "static world starts unarmed");

  const uint32_t owned[2] = {0xCAFE0001u, 0xCAFE0002u};
  refii_bridge_static_world_set_owned_records(owned, 2u);
  Require(refii_bridge_static_world_is_armed() == 1, "static world arms after owned records set");
  Require(refii_bridge_static_world_owned_count() == 2u, "owned record count is 2");

  uint32_t fone = 0u;
  const float one = 1.0f;
  std::memcpy(&fone, &one, sizeof(fone));
  uint32_t ftwo = 0u;
  const float two = 2.0f;
  std::memcpy(&ftwo, &two, sizeof(ftwo));
  const uint32_t pos0[3] = {fone, 0u, 0u};
  const uint32_t pos1[3] = {ftwo, 0u, 0u};
  const uint32_t ori[4] = {0u, 0u, 0u, fone};

  const int32_t c0 = refii_bridge_static_world_try_consume_stationary(
      0xCAFE0001u, 0x1122334455667788ull, 0x10001000u, pos0, ori, 0,
      0x000000FFu, fone, fone, fone, 0xFFFFFFFFu, 1u, 7u, 9u);
  Require(c0 == 1, "first stationary sample consumed by VFS");

  const int32_t c1 = refii_bridge_static_world_try_consume_stationary(
      0xCAFE0001u, 0x1122334455667788ull, 0x10001000u, pos0, ori, 0,
      0xFF0000FFu, fone, fone, fone, 0xFFFFFFFFu, 1u, 7u, 9u);
  Require(c1 == 1, "highlight change keeps static prop stationary");

  const int32_t c2 = refii_bridge_static_world_try_consume_stationary(
      0xCAFE0001u, 0x1122334455667788ull, 0x10001000u, pos1, ori, 0,
      0xFF0000FFu, fone, fone, fone, 0xFFFFFFFFu, 1u, 7u, 9u);
  Require(c2 == 0, "moved prop promotes to dynamic and exits VFS skip");

  const uint32_t layers[1] = {0xABCD0001u};
  refii_bridge_static_world_sync_deactivated_layers(layers, 1u);
  refii_bridge_static_world_sync_deactivated_layers(nullptr, 0u);
  const uint64_t dead[2] = {0x1122334455667788ull, 0x00000000CAFE0002ull};
  refii_bridge_static_world_sync_dead_entities(dead, 2u);
  refii_bridge_static_world_sync_dead_entities(nullptr, 0u);

  RefiiStaticWorldEvent evs[16]{};
  const uint32_t n = refii_bridge_static_world_drain(evs, 16u);
  Require(n == 9u, "drains 9 sparse static world events before overflow");
  Require(evs[0].kind == REFII_STATIC_WORLD_ZONE_RESOLVED && evs[0].param0 == 7u && evs[0].param1 == 9u,
          "first event resolves zones");
  Require(evs[1].kind == REFII_STATIC_WORLD_APPEARANCE && evs[1].param0 == 0xFF0000FFu,
          "second event pushes static highlight change");
  Require(evs[2].kind == REFII_STATIC_WORLD_BECAME_DYNAMIC && evs[2].record_hash == 0xCAFE0001u,
          "third event emits dynamic promotion");
  Require(evs[3].kind == REFII_STATIC_WORLD_LAYER_STATE && evs[3].flags == 0u,
          "fourth event deactivates layer");
  Require(evs[4].kind == REFII_STATIC_WORLD_LAYER_STATE && evs[4].flags == 1u,
          "fifth event reactivates layer");
  Require(evs[5].kind == REFII_STATIC_WORLD_DEAD_ENTITY && evs[5].flags == 1u,
          "sixth event marks first dead entity");
  Require(evs[6].kind == REFII_STATIC_WORLD_DEAD_ENTITY && evs[6].flags == 1u,
          "seventh event marks second dead entity");
  Require(evs[7].kind == REFII_STATIC_WORLD_DEAD_ENTITY && evs[7].flags == 0u,
          "eighth event restores first dead entity");
  Require(evs[8].kind == REFII_STATIC_WORLD_DEAD_ENTITY && evs[8].flags == 0u,
          "ninth event restores second dead entity");

  // Trigger overflow (> 16384 queued events) and verify RESYNC_BEGIN..RESYNC_DONE snapshot.
  const uint32_t bulk_layer[1] = {0xABCD0002u};
  refii_bridge_static_world_sync_deactivated_layers(bulk_layer, 1u);
  for (uint32_t i = 0u; i < 8250u; ++i) {
    uint32_t dyn_layer[2] = {0xABCD0002u, 0x50000000u + (i & 1u)};
    refii_bridge_static_world_sync_deactivated_layers(dyn_layer, 2u);
    uint32_t restore[1] = {0xABCD0002u};
    refii_bridge_static_world_sync_deactivated_layers(restore, 1u);
  }

  std::vector<RefiiStaticWorldEvent> resync(512u);
  bool saw_begin = false;
  bool saw_layer = false;
  bool saw_done = false;
  for (uint32_t pass = 0u; pass < 32u; ++pass) {
    const uint32_t got = refii_bridge_static_world_drain(resync.data(), 512u);
    if (got == 0u) {
      break;
    }
    if (pass == 0u && resync[0].kind == REFII_STATIC_WORLD_RESYNC_BEGIN) {
      saw_begin = true;
    }
    for (uint32_t i = 0u; i < got; ++i) {
      if (resync[i].kind == REFII_STATIC_WORLD_LAYER_STATE && resync[i].param0 == 0xABCD0002u) {
        saw_layer = true;
      }
      if (resync[i].kind == REFII_STATIC_WORLD_RESYNC_DONE) {
        saw_done = true;
      }
    }
  }
  Require(saw_begin && saw_layer && saw_done, "static world overflow emits RESYNC_BEGIN..RESYNC_DONE snapshot");
  refii_bridge_static_world_clear();
  Require(refii_bridge_static_world_drain(evs, 16u) == 0u, "static world clear empties ring");
}

void TestSeqlockedEntityDeltaStream() {
  static_assert(sizeof(RefiiEntityDelta) == 144u, "RefiiEntityDelta ABI size must stay 144 bytes");
  static_assert(sizeof(RefiiAttachmentRecord) == 144u, "RefiiAttachmentRecord ABI size must stay 144 bytes");
  static_assert(sizeof(RefiiEntityFrameHeader) == 40u, "RefiiEntityFrameHeader ABI size must stay 40 bytes");

  refii_bridge_entities_clear();

  RefiiEntityDelta d{};
  d.entity_addr = 0x10001000u;
  d.unique_id = 0x12340001ull;
  d.model_hash = 0xAABB0011u;
  d.highlight_rgba = 0x000000FFu;
  d.caster_flags = 0u;
  d.pos[0] = 10.0f;
  d.ori[3] = 1.0f;
  d.alpha = 1.0f;
  d.camera_alpha = 1.0f;
  d.scale = 1.0f;
  for (float& c : d.tint) {
    c = 1.0f;
  }
  d.light_zone = 5u;
  d.own_light_zone = 5u;

  RefiiAttachmentRecord att{};
  att.child_addr = 0x10003000u;
  att.parent_addr = 0x10001000u;
  att.dummy_index = 4u;
  att.ticket = 11u;
  std::snprintf(att.dummy_name, sizeof(att.dummy_name), "hand_r");
  att.grip_matrix[0] = 1.0f;
  att.grip_matrix[15] = 1.0f;

  // Step 1: SPAWN + attachment + comp-84 collectable key.
  refii_bridge_entities_begin_step(100ull, 1u, 0x10001000u, 0x10002000u, 5u, 6u, 0x10001100u, 0u, 0u);
  refii_bridge_entities_submit_dynamic(&d);
  refii_bridge_entities_submit_attachment(&att);
  refii_bridge_entities_submit_collected_key(0x10004000u, 3u);
  refii_bridge_entities_end_step();

  RefiiEntityFrameHeader hdr{};
  RefiiEntityDelta out[16]{};
  uint32_t count = refii_bridge_entities_drain(&hdr, out, 16u);
  Require(count == 1u && out[0].kind == REFII_ENTITY_DELTA_SPAWN && out[0].entity_addr == 0x10001000u,
          "first step emits SPAWN delta");
  Require(hdr.sim_tick == 100ull && hdr.hero_p1_zone == 5u && hdr.hero_p2_zone == 6u &&
              hdr.dog_p1_addr == 0x10001100u && hdr.dog_p2_addr == 0u &&
              hdr.active_dynamic_count == 1u,
          "seqlocked frame header matches submitted state");

  uint32_t att_gen = 0u;
  RefiiAttachmentRecord att_out[8]{};
  Require(refii_bridge_entities_get_attachments(0u, &att_gen, att_out, 8u) == 1u,
          "returns inline attachment record");
  Require(att_out[0].ticket == 11u && std::strcmp(att_out[0].dummy_name, "hand_r") == 0,
          "attachment dummy name and ticket round-trip");
  Require(refii_bridge_entities_get_attachments(att_gen, &att_gen, att_out, 8u) == REFII_STATED_UNCHANGED_SENTINEL,
          "unchanged attachment generation returns REFII_STATED_UNCHANGED_SENTINEL fast-skip");

  uint32_t key_pairs[8]{};
  Require(refii_bridge_entities_get_collected_keys(key_pairs, 8u) == 1u &&
              key_pairs[0] == 0x10004000u && key_pairs[1] == 3u,
          "comp-84 collected key pair round-trips");

  // Step 2: Identical state produces 0 deltas.
  refii_bridge_entities_begin_step(101ull, 2u, 0x10001000u, 0x10002000u, 5u, 6u, 0x10001100u, 0u, 0u);
  refii_bridge_entities_submit_dynamic(&d);
  refii_bridge_entities_submit_attachment(&att);
  refii_bridge_entities_end_step();
  count = refii_bridge_entities_drain(&hdr, out, 16u);
  Require(count == 0u && hdr.sim_tick == 101ull, "identical entity produces zero delta rows");

  // Step 3: Transform + appearance changes emit UPDATE mask.
  d.pos[0] = 12.5f;
  d.scale = 1.25f;
  refii_bridge_entities_begin_step(102ull, 3u, 0x10001000u, 0x10002000u, 5u, 6u, 0x10001100u, 0u, 0u);
  refii_bridge_entities_submit_dynamic(&d);
  refii_bridge_entities_end_step();
  count = refii_bridge_entities_drain(&hdr, out, 16u);
  Require(count == 1u && out[0].kind == REFII_ENTITY_DELTA_UPDATE &&
              (out[0].change_mask & REFII_ENTITY_CHANGE_TRANSFORM) != 0u &&
              (out[0].change_mask & REFII_ENTITY_CHANGE_APPEARANCE) != 0u,
          "moved/scaled entity sets TRANSFORM and APPEARANCE change mask");

  // Step 4: Missing entity emits DESPAWN.
  refii_bridge_entities_begin_step(103ull, 4u, 0x10001000u, 0x10002000u, 5u, 6u, 0u, 0u, 0u);
  refii_bridge_entities_end_step();
  count = refii_bridge_entities_drain(&hdr, out, 16u);
  Require(count == 1u && out[0].kind == REFII_ENTITY_DELTA_DESPAWN && out[0].entity_addr == 0x10001000u,
          "omitted entity emits DESPAWN");

  // Ring overflow (> 16384 unread deltas) produces RESYNC_BEGIN..RESYNC_DONE.
  for (uint32_t step = 0u; step < 300u; ++step) {
    refii_bridge_entities_begin_step(200ull + step, 10u + step, 0x10001000u, 0u, 1u, 1u, 0u, 0u, 0u);
    for (uint32_t j = 0u; j < 64u; ++j) {
      RefiiEntityDelta bulk = d;
      bulk.entity_addr = 0x20000000u + j * 16u;
      bulk.pos[0] = static_cast<float>(step);
      refii_bridge_entities_submit_dynamic(&bulk);
    }
    refii_bridge_entities_end_step();
  }
  std::vector<RefiiEntityDelta> resync_out(512u);
  bool saw_resync_begin = false;
  bool saw_resync_spawn = false;
  bool saw_resync_done = false;
  for (uint32_t pass = 0u; pass < 32u; ++pass) {
    const uint32_t got = refii_bridge_entities_drain(&hdr, resync_out.data(), 512u);
    if (got == 0u) {
      break;
    }
    if (pass == 0u && resync_out[0].kind == REFII_ENTITY_DELTA_RESYNC_BEGIN) {
      saw_resync_begin = true;
    }
    for (uint32_t i = 0u; i < got; ++i) {
      if (resync_out[i].kind == REFII_ENTITY_DELTA_SPAWN && resync_out[i].entity_addr == 0x20000000u) {
        saw_resync_spawn = true;
      }
      if (resync_out[i].kind == REFII_ENTITY_DELTA_RESYNC_DONE) {
        saw_resync_done = true;
      }
    }
  }
  Require(saw_resync_begin && saw_resync_spawn && saw_resync_done,
          "entity delta ring overflow emits RESYNC_BEGIN..RESYNC_DONE");

  // Concurrent seqlock header + drain stress check.
  refii_bridge_entities_clear();
  std::atomic<bool> stop_reader{false};
  std::atomic<bool> torn{false};
  std::thread reader([&]() {
    uint64_t last_tick = 0ull;
    RefiiEntityDelta tmp[32]{};
    while (!stop_reader.load(std::memory_order_acquire)) {
      RefiiEntityFrameHeader h{};
      refii_bridge_entities_read_header(&h);
      if (h.sim_tick != 0ull && (h.sim_tick < last_tick || h.active_dynamic_count > 16u)) {
        torn.store(true, std::memory_order_release);
        break;
      }
      if (h.sim_tick != 0ull) {
        last_tick = h.sim_tick;
      }
      const uint32_t n = refii_bridge_entities_drain(&h, tmp, 32u);
      for (uint32_t i = 0u; i < n; ++i) {
        if (tmp[i].kind < REFII_ENTITY_DELTA_SPAWN || tmp[i].kind > REFII_ENTITY_DELTA_RESYNC_DONE) {
          torn.store(true, std::memory_order_release);
          break;
        }
      }
    }
  });

  for (uint32_t s = 1u; s <= 400u; ++s) {
    refii_bridge_entities_begin_step(500ull + s, s, 0x10001000u, 0u, 3u, 1u, 0u, 0u, 0u);
    d.entity_addr = 0x10001000u;
    d.pos[1] = static_cast<float>(s);
    refii_bridge_entities_submit_dynamic(&d);
    refii_bridge_entities_end_step();
  }
  stop_reader.store(true, std::memory_order_release);
  reader.join();
  Require(!torn.load(std::memory_order_acquire), "concurrent seqlock reader observed zero torn reads");
  refii_bridge_entities_clear();
}

void TestUnifiedAppearancePartHidesAndGenFastSkip() {
  refii_bridge_appearance_clear_all();
  const uint32_t entity = 0x10005000u;

  // 1. PartHides guest snapshot + opacity update + generation fast-skip.
  const RefiiPartHidePartInput parts[2] = {
      {0x11112222u, 1, 1, 1, "hood;collar"},
      {0x33334444u, 2, 0, 1, "bracer"},
  };
  refii_bridge_part_hides_set(entity, parts, 2u);
  const uint8_t opacities[2] = {1u, 0u};
  refii_bridge_part_hides_set_opacities(entity, opacities, 2u);

  char buf[512] = {};
  uint32_t hide_gen = 0u;
  const uint32_t len = refii_bridge_part_hides_read(entity, REFII_STATED_UNCHANGED_SENTINEL, buf, sizeof(buf), &hide_gen);
  Require(len > 0u && hide_gen != 0u && std::strstr(buf, "hood") != nullptr,
          "PartHides snapshot formats captured cover clusters");

  buf[0] = 'Z';
  const uint32_t skipped_hides = refii_bridge_part_hides_read(entity, hide_gen, buf, sizeof(buf), &hide_gen);
  Require(skipped_hides == REFII_STATED_UNCHANGED_SENTINEL && buf[0] == 'Z',
          "PartHides generation fast-skip avoids buffer overwrite");

  // 2. MorphParts snapshot + generation fast-skip.
  const uint32_t mhashes[2] = {0xAAAA0001u, 0xAAAA0002u};
  refii_bridge_morph_parts_set(entity, mhashes, 2u, 2u, 0x02ull);
  uint32_t out_hashes[8]{};
  uint32_t out_built = 0u;
  uint64_t out_disp = 0ull;
  uint32_t mp_gen = 0u;
  Require(refii_bridge_morph_parts_read(entity, REFII_STATED_UNCHANGED_SENTINEL, out_hashes, 8u, &out_built, &out_disp, &mp_gen) == 2u &&
              out_built == 2u && out_disp == 0x02ull && mp_gen != 0u,
          "MorphParts round-trips hashes and displaced mask");
  out_hashes[0] = 0xDEADC0DEu;
  Require(refii_bridge_morph_parts_read(entity, mp_gen, out_hashes, 8u, &out_built, &out_disp, &mp_gen) == REFII_STATED_UNCHANGED_SENTINEL &&
              out_hashes[0] == 0xDEADC0DEu,
          "MorphParts generation fast-skip returns REFII_STATED_UNCHANGED_SENTINEL before memcpy");

  // 3. PartMorphs + TextureLayers generation fast-skip + Dirty queue + Forget/ClearAll.
  const uint32_t morph_pairs[2] = {0x99990001u, 0x3F000000u};
  refii_bridge_part_morph_stated(entity, 0x88880001u, morph_pairs, 1u);
  uint32_t pm_buf[32]{};
  uint32_t pm_gen = 0u;
  uint64_t pm_stmt = 0ull;
  Require(refii_bridge_part_morphs_read_checked(entity, REFII_STATED_UNCHANGED_SENTINEL, pm_buf, 32u, &pm_gen, &pm_stmt) > 0u && pm_gen != 0u,
          "PartMorphs reads new generation");
  pm_buf[0] = 0x12345678u;
  Require(refii_bridge_part_morphs_read_checked(entity, pm_gen, pm_buf, 32u, &pm_gen, &pm_stmt) == REFII_STATED_UNCHANGED_SENTINEL &&
              pm_buf[0] == 0x12345678u,
          "PartMorphs generation fast-skip avoids memcpy");

  refii_bridge_texture_layers_begin(entity);
  const uint32_t tex_layer[REFII_TEXTURE_LAYER_WORDS] = {0x77770001u, 0u, 0x3F800000u, 0u, 0xFFFFFFFFu, 0x3F800000u, 0u};
  refii_bridge_texture_layers_stated(entity, 0x66660001u, 0u, tex_layer, 1u);
  refii_bridge_texture_layers_end(entity);
  uint32_t tl_buf[64]{};
  uint32_t tl_gen = 0u;
  uint64_t tl_stmt = 0ull;
  Require(refii_bridge_texture_layers_read_checked(entity, REFII_STATED_UNCHANGED_SENTINEL, tl_buf, 64u, 0x0Fu, &tl_gen, &tl_stmt) > 0u && tl_gen != 0u,
          "TextureLayers reads new generation");
  tl_buf[0] = 0xCAFEBABEu;
  Require(refii_bridge_texture_layers_read_checked(entity, tl_gen, tl_buf, 64u, 0x0Fu, &tl_gen, &tl_stmt) == REFII_STATED_UNCHANGED_SENTINEL &&
              tl_buf[0] == 0xCAFEBABEu,
          "TextureLayers generation fast-skip avoids memcpy");

  refii_bridge_morph_touch(entity);
  refii_bridge_appearance_mark_dirty(entity, REFII_APPEARANCE_DIRTY_WORN_DYES);
  RefiiAppearanceDirtyEvent dirty[8]{};
  const uint32_t dcount = refii_bridge_appearance_drain_dirty(dirty, 8u);
  Require(dcount == 1u && dirty[0].entity_addr == entity &&
              (dirty[0].dirty_mask & REFII_APPEARANCE_DIRTY_ALL) == REFII_APPEARANCE_DIRTY_ALL,
          "dirty appearance queue coalesces all 6 dirty flags for entity");

  uint32_t tracked[8]{};
  Require(refii_bridge_appearance_list_tracked_entities(tracked, 8u) == 1u && tracked[0] == entity,
          "tracked appearance list reports entity");
  refii_bridge_appearance_forget(entity);
  Require(refii_bridge_appearance_list_tracked_entities(tracked, 8u) == 0u,
          "appearance forget removes tracked entity");
  refii_bridge_appearance_clear_all();
}

void TestStatedWorldModernFxZeroDoubleBookkeeping() {
  refii_bridge_reset_classic_renderer_for_test();
  refii_bridge_set_classic_renderer(0);
  refii_bridge_fx_ev_clear();
  refii_bridge_world_clear();

  const uint32_t handle = 0x51000011u;
  const uint32_t name_hash = 0x52000022u;
  const float pos[4] = {1.0f, 2.0f, 3.0f, 1.0f};
  const float ori[4] = {0.0f, 0.0f, 0.0f, 1.0f};
  refii_bridge_fx_created(handle, name_hash);
  refii_bridge_fx_position(handle, pos);
  refii_bridge_fx_orientation(handle, ori);
  refii_bridge_fx_started(handle);

  // In Modern mode, all refii_bridge_fx_* calls forward ONLY to stated_fx_events and return early
  // without inserting into Classic stated_world g_fx (count stays 0).
  Require(refii_bridge_fx_statement_count() == 0u,
          "Modern mode skips Classic g_fx double bookkeeping");

  RefiiFxEvent events[16]{};
  float pts[64]{};
  uint32_t pt_count = 0u;
  const uint32_t drained = refii_bridge_fx_ev_drain(events, 16u, pts, 64u, &pt_count);
  Require(drained >= 1u, "Modern mode pushes FX events to event bus");

  refii_bridge_fx_killed(handle);
  refii_bridge_fx_ev_clear();
  refii_bridge_world_clear();
  refii_bridge_reset_classic_renderer_for_test();
}

void TestStaticWorldBatchLockAndOwnedFastPath() {
  refii_bridge_static_world_clear();
  refii_bridge_entities_clear();

  const uint32_t owned[2] = {0x61000001u, 0x61000002u};
  refii_bridge_static_world_set_owned_records(owned, 2u);
  refii_bridge_static_world_begin_step();
  Require(refii_bridge_static_world_is_owned(0x61000001u) == 1,
          "batch-locked fast check identifies host-owned record");
  Require(refii_bridge_static_world_is_owned(0x61000003u) == 0,
          "batch-locked fast check rejects unowned record");
  refii_bridge_static_world_end_step();

  static_assert(sizeof(RefiiEntityFrameHeader) == 40u, "RefiiEntityFrameHeader ABI 255+ must be 40 bytes");
  refii_bridge_entities_begin_step(9u, 9u, 0x40001000u, 0x40002000u, 1u, 1u, 0x40003000u, 0x40004000u, 0u);
  refii_bridge_entities_end_step();
  RefiiEntityFrameHeader hdr{};
  (void)refii_bridge_entities_drain(&hdr, nullptr, 0u);
  Require(hdr.guest_frame == 9u && hdr.hero_p1_addr == 0x40001000u && hdr.hero_p2_addr == 0x40002000u &&
              hdr.dog_p1_addr == 0x40003000u && hdr.dog_p2_addr == 0x40004000u,
          "40B EntityFrameHeader carries inline dog_p1_addr and dog_p2_addr");

  refii_bridge_entities_clear();
  refii_bridge_static_world_clear();
}

void TestSeqlockedCameraAndMouseLook() {
  std::atomic<bool> stop{false};
  std::thread writer([&] {
    for (int i = 1; i <= 500; ++i) {
      const float v = static_cast<float>(i);
      const float pos[3] = {v, v * 2.0f, v * 3.0f};
      const float up[3] = {0.0f, 0.0f, 1.0f};
      const float fwd[3] = {0.0f, 1.0f, 0.0f};
      refii_bridge_camera_stated(pos, up, fwd, 1.2f, 0);

      float take_y = 0.0f, take_p = 0.0f;
      refii_bridge_mouse_look_take(&take_y, &take_p);
      refii_bridge_mouse_look_state_ex(static_cast<uint32_t>(i), take_y, take_p, 0.0f,
                                       1.0f, 0.5f, 1.0f, 2.0f, 0.0f, 0.0f, 60.0f,
                                       1, 0u, v, v, v, 0u);
    }
    stop.store(true, std::memory_order_release);
  });

  while (!stop.load(std::memory_order_acquire)) {
    float cam[11]{};
    if (refii_bridge_camera_read(cam) != 0) {
      Require(std::fabs(cam[1] - cam[0] * 2.0f) < 1e-4f && std::fabs(cam[2] - cam[0] * 3.0f) < 1e-4f,
              "seqlocked camera read never tears");
    }
    double ml[19]{};
    const uint32_t seq = refii::vfs::MouseLookState(ml, 19u);
    if ((seq & 1u) == 0u && ml[0] > 0.0) {
      Require(std::fabs(ml[15] - ml[0]) < 1e-4 && std::fabs(ml[16] - ml[0]) < 1e-4,
              "seqlocked mouse look read never tears");
    }
  }
  writer.join();
}

int32_t TestBusDoubleHandler(int32_t kind, const char* fields, size_t length, char* out, size_t capacity, void* /*user*/) {
  const double d = refii_mod_bus_number(fields, length, "delta");
  const int written = std::snprintf(out, capacity, "delta=%.0f", d * 2.0);
  (void)kind;
  return written > 0 ? written : 0;
}

void TestZeroAllocModValuesPlayerStateAndModBus() {
  refii_bridge_mod_publish_f32("p5.speed", 8u, 1.75f);
  float v = 0.0f;
  Require(refii_bridge_mod_value_f32("p5.speed", 8u, &v) == 1 && v == 1.75f,
          "transparent string_view mod value lookup returns published value");
  refii_bridge_mod_set_setting_f32("p5.opt", 6u, 3.5f);
  Require(refii_bridge_mod_setting_f32("p5.opt", 6u, 0.0f) == 3.5f,
          "transparent string_view mod setting lookup returns set value");

  refii_bridge_player_set_owned(3u);
  const uint32_t g0 = refii_bridge_player_store_generation();
  refii_bridge_player_write(1, "p5.gold", 7u, 42.0f, 0, 0);
  const uint32_t g1 = refii_bridge_player_store_generation();
  // Restating exact same value takes the no-op fast path without bumping generation.
  refii_bridge_player_write(1, "p5.gold", 7u, 42.0f, 0, 0);
  const uint32_t g2 = refii_bridge_player_store_generation();
  float pval = 0.0f;
  Require(refii_bridge_player_get(1, "p5.gold", 7u, &pval) == 1 && pval == 42.0f && g1 != g0 && g2 == g1,
          "player_state transparent lookup & identical write no-op fast path");

  Require(refii_mod_bus_subscribe("p5_gold", &TestBusDoubleHandler, nullptr, 10) == 1,
          "mod_bus subscribe succeeds");
  refii_mod_bus_name("p5_gold", 61);
  Require(refii_mod_bus_wants(61) == 1 && refii_mod_bus_wants(62) == 0,
          "lock-free atomic bitset answers refii_mod_bus_wants for kind < 64");
  char ans[128]{};
  const int32_t n = refii_mod_bus_run(61, "who=hero,delta=25", 17u, ans, sizeof(ans));
  Require(n > 0 && std::strcmp(ans, "delta=50") == 0,
          "stack POD handler buffer + string_view/from_chars parses delta cleanly");
}

void TestAudioVoiceGateWhenStage2Off() {
  refii::vfs::SetVoiceCaptureOwnsOutput(false);
  Require(refii_bridge_voice_capture_needed() == 0,
          "voice capture gated off when Stage 2 voice playback is off");
  refii::vfs::SetVoiceCaptureOwnsOutput(true);
  Require(refii_bridge_voice_capture_needed() == 1,
          "voice capture enabled when Stage 2 voice playback owns output");
  refii::vfs::SetVoiceCaptureOwnsOutput(false);
  Require(refii_bridge_voice_capture_needed() == 0,
          "voice capture returns to gated off state cleanly");
}

void TestP6BatchLockTouchGenGuestMoveAndDecalOwner() {
  // 1. RefiiAnimBatchCache single-lock batch API & touch-generation short-circuit.
  refii::hostcore::RefiiAnimBatchCache cache;
  const uint32_t entity = 0x10009999u;
  const refii::hostcore::RefiiFacialBonePair facial_pairs[2] = {{15u, 4u}, {18u, 15u}};
  cache.RegisterFacialBones(0x9999000000000020ULL, facial_pairs, 2u);
  {
    auto scope = cache.LockBatch();
    (void)scope;
    Require(!cache.IsAnimUnchangedUnlocked(entity, 0x1111ULL, 1u, 3u),
            "unlocked anim miss before commit");
    cache.CommitAnimUnlocked(entity, 0x1111ULL, 1u, 3u);
    Require(cache.IsAnimUnchangedUnlocked(entity, 0x1111ULL, 1u, 3u),
            "unlocked anim hit after commit");
    cache.CommitPostOpsUnlocked(entity, 0x2222ULL, 2u, true);
    Require(cache.IsPostOpsUnchangedUnlocked(entity, 0x2222ULL, 2u, true),
            "unlocked post-ops hit after commit");
    refii::hostcore::RefiiFacialBonePair out_facial[4]{};
    Require(cache.GetFacialBonesUnlocked(0x9999000000000020ULL, out_facial, 4u) == 2u &&
                out_facial[0].guest_bone == 15u && out_facial[1].guest_bone == 18u,
            "unlocked facial bones read inside LockBatch without recursive mutex deadlock");
  }

  uint64_t morph_hash = 0u;
  Require(!cache.TryGetMorphHash(entity, 5u, 0x10001000u, 0x10002000u, 0x10002040u, 0x3F800000u,
                                 &morph_hash),
          "morph touch-gen miss before commit");
  cache.CommitMorphHash(entity, 5u, 0x10001000u, 0x10002000u, 0x10002040u, 0x3F800000u, 0xABCDEFull);
  Require(cache.TryGetMorphHash(entity, 5u, 0x10001000u, 0x10002000u, 0x10002040u, 0x3F800000u,
                                &morph_hash) &&
              morph_hash == 0xABCDEFull,
          "morph touch-gen hit with matching generation and vector spans");
  Require(!cache.TryGetMorphHash(entity, 6u, 0x10001000u, 0x10002000u, 0x10002040u, 0x3F800000u,
                                 &morph_hash),
          "morph touch-gen bump invalidates cached hash immediately");

  // 2. Owned-decal ownerEntity preservation & ownerTwin drop in StatedWorld / StatedEntities.
  refii_bridge_world_decals_cleared();
  refii_bridge_world_twin_entities_clear();
  const uint32_t twin_index = 42u;
  const uint32_t owner_twin = 0x10112200u;
  const uint32_t owner_entity = 0x10223300u;
  refii_bridge_world_twin_entity_set(twin_index, owner_entity);
  Require(refii_bridge_world_twin_entity_lookup(twin_index) == owner_entity,
          "twin -> ownerEntity mapping resolves cleanly");

  uint32_t decal_words[REFII_WORLD_DECAL_WORDS]{};
  decal_words[1] = owner_twin;
  decal_words[2] = 0xDECA1111u;
  decal_words[15] = owner_entity;
  refii_bridge_world_decal_stated(decal_words);

  uint32_t out_decals[REFII_WORLD_DECAL_WORDS * 4]{};
  uint32_t decal_serial = 0u;
  const uint32_t cap_words = REFII_WORLD_DECAL_WORDS * 4u;
  const uint32_t decal_count = refii_bridge_world_decals_read(out_decals, cap_words, &decal_serial);
  Require(decal_count == 1u && out_decals[1] == owner_twin && out_decals[15] == owner_entity,
          "stated decal preserves both ownerTwin and ownerEntity");

  refii_bridge_world_decals_dropped(owner_twin);
  Require(refii_bridge_world_decals_read(out_decals, cap_words, &decal_serial) == 0u,
          "owner teardown drops decals matching ownerTwin");
  refii_bridge_world_twin_entities_clear();

  // 3. entity_walk_common.h SwapRemoveUint32 O(1) swap-remove.
  std::vector<uint32_t> vals{10u, 20u, 30u, 40u};
  refii::walk::SwapRemoveUint32(vals, 20u);
  Require(vals.size() == 3u && vals[1] == 40u,
          "SwapRemoveUint32 performs O(1) swap-pop");
}

void TestFxCreateToAttachAndSuppression() {
  refii_bridge_fx_ev_clear();
  refii_bridge_fx_ev_set_host_owned_records(nullptr, 0u);

  const uint32_t handle = 0x43245CE0u;
  const uint32_t name_hash = 0xCDA329D6u;
  const uint32_t owner = 0x426183D0u;
  const uint32_t hero = 0x42BC7D10u;
  const float pos0[3] = {114.79f, 194.87f, 42.12f};
  const float pos1[3] = {120.00f, 196.00f, 43.00f};
  const float quat[4] = {0.0f, 0.0f, 0.0f, 1.0f};

  // Simulate rex_ParticleSystem_RegisterInstance creating a named handle before attach,
  // followed by F2 EmitEmitterAttach calling create(..., owner, attached) and attach(...).
  refii_bridge_fx_ev_create(handle, name_hash, 0u, 0u, REFII_FX_EVENT_FLAG_STARTED);
  refii_bridge_fx_ev_mark_registered(handle);
  refii_bridge_fx_ev_transform_xyz(
      handle, pos0, quat, REFII_FX_EVENT_FLAG_HAS_POS | REFII_FX_EVENT_FLAG_HAS_ORIENT);
  refii_bridge_fx_ev_create(handle, name_hash, owner, hero, REFII_FX_EVENT_FLAG_STARTED);
  refii_bridge_fx_ev_attach(handle, owner, hero, 0u);

  RefiiFxEvent evs[16] = {};
  float pts[16] = {};
  uint32_t pt_count = 0u;
  uint32_t count = refii_bridge_fx_ev_drain(evs, 16u, pts, 16u, &pt_count);
  bool saw_create = false;
  bool saw_attach = false;
  for (uint32_t i = 0u; i < count; ++i) {
    if (evs[i].kind == REFII_FX_EVENT_CREATE) {
      saw_create = true;
    } else if (evs[i].kind == REFII_FX_EVENT_ATTACH) {
      saw_attach = (evs[i].owner_entity == owner && evs[i].attached_entity == hero);
    }
  }
  Require(saw_create && saw_attach,
          "create(0,0) -> create(owner,hero) -> attach(owner,hero) must still emit ATTACH");

  // Host-ownership contract: subsequent per-tick transforms for an attached handle remain suppressed.
  refii_bridge_fx_ev_transform_xyz(handle, pos1, quat, REFII_FX_EVENT_FLAG_HAS_POS);
  count = refii_bridge_fx_ev_drain(evs, 16u, pts, 16u, &pt_count);
  for (uint32_t i = 0u; i < count; ++i) {
    Require(evs[i].kind != REFII_FX_EVENT_TRANSFORM,
            "attached FX handle must keep suppressing per-tick guest transforms");
  }
  refii_bridge_fx_ev_clear();
}

void TestMorphTouchDirtyAndClearEpoch() {
  refii_bridge_appearance_clear_all();
  refii_bridge_morph_clear();

  const uint32_t hero = 0x42001000u;
  const uint32_t npc = 0x42002000u;
  refii_bridge_morph_touch(hero);

  RefiiAppearanceDirtyEvent dirty[8]{};
  const uint32_t n = refii_bridge_appearance_drain_dirty(dirty, 8u);
  Require(n == 1u && dirty[0].entity_addr == hero &&
              (dirty[0].dirty_mask & REFII_APPEARANCE_DIRTY_MORPH_STATE) != 0u,
          "refii_bridge_morph_touch emits REFII_APPEARANCE_DIRTY_MORPH_STATE");

  // Unrelated refii_bridge_appearance_forget(npc) must NOT cancel hero's active texture staging.
  const uint32_t layer[REFII_TEXTURE_LAYER_WORDS] = {0x99887766u, 0u, 0x3F800000u, 0u, 0u, 0u, 0u};
  refii_bridge_texture_layers_begin(hero);
  refii_bridge_texture_layers_stated(hero, 0x11223344u, 0u, layer, 1u);
  refii_bridge_appearance_forget(npc);
  refii_bridge_texture_layers_end(hero);

  uint32_t buf[64]{};
  uint32_t gen = 0u;
  uint64_t stmts = 0u;
  const uint32_t read_n =
      refii_bridge_texture_layers_read(hero, buf, 64u, 0x7u, &gen, &stmts);
  Require(read_n > 0u && gen != 0u,
          "unrelated entity forget does not drop hero texture layer staging commit");

  // Full clear_all MUST still cancel in-flight staging.
  refii_bridge_appearance_forget(hero);
  refii_bridge_texture_layers_begin(hero);
  refii_bridge_texture_layers_stated(hero, 0x11223344u, 0u, layer, 1u);
  refii_bridge_appearance_clear_all();
  refii_bridge_texture_layers_end(hero);
  gen = 0u;
  Require(refii_bridge_texture_layers_read(hero, buf, 64u, 0x7u, &gen, &stmts) == 0u,
          "clear_all cancels in-flight texture layer staging");
  refii_bridge_morph_clear();
}

void TestStatedEntitiesConcurrentClearAndStep() {
  refii_bridge_entities_clear();
  std::atomic<bool> stop{false};
  std::thread clearer([&] {
    for (int i = 0; i < 200; ++i) {
      refii_bridge_entities_clear();
    }
    stop.store(true, std::memory_order_release);
  });
  RefiiEntityDelta delta{};
  delta.entity_addr = 0x42004000u;
  delta.unique_id = 42ull;
  while (!stop.load(std::memory_order_acquire)) {
    refii_bridge_entities_begin_step(1ull, 1u, 0x42004000u, 0u, 1u, 1u, 0u, 0u, 0u);
    refii_bridge_entities_submit_dynamic(&delta);
    refii_bridge_entities_end_step();
  }
  clearer.join();
  refii_bridge_entities_clear();
}

void TestFxSplitPosOrientInitialTransform() {
  refii_bridge_fx_ev_clear();
  const uint32_t handle = 0x43008800u;
  const uint32_t owner = 0x426183D0u;
  const uint32_t weapon = 0x42BC7D10u;
  const float pos[3] = {1.0f, 2.0f, 3.0f};
  const float ori[4] = {0.0f, 0.0f, 0.0f, 1.0f};
  const float pos2[3] = {9.0f, 9.0f, 9.0f};

  refii_bridge_fx_ev_create(handle, 0x12345678u, owner, weapon, REFII_FX_EVENT_FLAG_STARTED);
  refii_bridge_fx_ev_transform_xyz(handle, pos, ori, REFII_FX_EVENT_FLAG_HAS_POS);
  refii_bridge_fx_ev_transform_xyz(handle, pos, ori, REFII_FX_EVENT_FLAG_HAS_ORIENT);
  // Drain first pair: must emit both HAS_POS and HAS_ORIENT!
  RefiiFxEvent evs[16]{};
  float pts[16]{};
  uint32_t pt_count = 0u;
  uint32_t count = refii_bridge_fx_ev_drain(evs, 16u, pts, 16u, &pt_count);
  bool saw_tf = false;
  uint32_t tf_flags = 0u;
  for (uint32_t i = 0u; i < count; ++i) {
    if (evs[i].kind == REFII_FX_EVENT_TRANSFORM) {
      saw_tf = true;
      tf_flags |= evs[i].flags;
    }
  }
  Require(saw_tf && (tf_flags & REFII_FX_EVENT_FLAG_HAS_POS) != 0u &&
              (tf_flags & REFII_FX_EVENT_FLAG_HAS_ORIENT) != 0u,
          "attached FX split HAS_POS + HAS_ORIENT both emit once");

  // Subsequent per-tick POS+ORIENT update must remain suppressed.
  refii_bridge_fx_ev_transform_xyz(
      handle, pos2, ori, REFII_FX_EVENT_FLAG_HAS_POS | REFII_FX_EVENT_FLAG_HAS_ORIENT);
  count = refii_bridge_fx_ev_drain(evs, 16u, pts, 16u, &pt_count);
  for (uint32_t i = 0u; i < count; ++i) {
    Require(evs[i].kind != REFII_FX_EVENT_TRANSFORM,
            "subsequent attached POS+ORIENT update stays suppressed");
  }
  refii_bridge_fx_ev_clear();
}

void TestLockFreeFastPaths() {
  // GUI native calls empty fast path & counters.
  Require(refii::vfs::TakeGuiNativeCalls().empty(), "TakeGuiNativeCalls fast-returns empty");
  uint64_t intercepted = 0u;
  uint32_t pending = 99u;
  uint32_t named = 0u;
  refii::vfs::GuiNativeCounters(&intercepted, &pending, &named);
  Require(pending == 0u, "GuiNativeCounters reports 0 pending");

  // Told statements empty fast path.
  uint32_t words[12]{};
  uint16_t units[16]{};
  Require(refii::vfs::TakeToldStatements(words, 12u) == 0u, "TakeToldStatements fast-returns 0");
  Require(refii::vfs::TakeToldTexts(words, 12u, units, 16u) == 0u, "TakeToldTexts fast-returns 0");

  // Stated HUD sprites unchanged sentinel.
  const float pass_vals[4] = {0.0f, 0.0f, 1280.0f, 720.0f};
  const uint32_t s_words[3] = {0u, 0xAAAA1111u, 0u};
  const float s_vals[9] = {0.0f, 0.0f, 10.0f, 10.0f, 0.0f, 1.0f, 1.0f, 1.0f, 1.0f};
  refii_bridge_hud_sprites_stated(1u, 1u, 5u, pass_vals, 1u, s_words, s_vals);
  uint32_t ow[6]{};
  float ov[8]{};
  uint32_t sw[3]{};
  float sv[9]{};
  uint32_t serial = 0u;
  const uint32_t n_owners =
      refii_bridge_hud_sprites_read(0u, ow, ov, 1u, sw, sv, 1u, &serial);
  Require(n_owners == 1u && serial != 0u, "hud sprites read returns stated owner");
  uint32_t serial2 = 0u;
  Require(refii_bridge_hud_sprites_read(serial, ow, ov, 1u, sw, sv, 1u, &serial2) ==
                  REFII_STATED_UNCHANGED_SENTINEL &&
              serial2 == serial,
          "hud sprites read returns REFII_STATED_UNCHANGED_SENTINEL on matching serial");

  // Camera fades unchanged sentinel.
  const uint32_t fe[1] = {0x42001000u};
  const float fa[1] = {0.5f};
  refii_bridge_partner_camera_alphas_set(fe, fa, 1u);
  uint32_t out_e[2]{};
  float out_a[2]{};
  uint32_t fade_serial = 0u;
  Require(refii_bridge_partner_camera_alphas_read(0u, out_e, out_a, 2u, &fade_serial) == 1u &&
              fade_serial != 0u,
          "partner camera alphas read returns 1 entry");
  uint32_t fade_serial2 = 0u;
  Require(refii_bridge_partner_camera_alphas_read(fade_serial, out_e, out_a, 2u, &fade_serial2) ==
                  REFII_STATED_UNCHANGED_SENTINEL &&
              fade_serial2 == fade_serial,
          "partner camera alphas returns REFII_STATED_UNCHANGED_SENTINEL when unchanged");
}

void TestNonBlockingDrainDuringGuestStep() {
  refii_bridge_static_world_clear();
  refii_bridge_entities_clear();

  const uint32_t owned[1] = {0x71000001u};
  refii_bridge_static_world_set_owned_records(owned, 1u);

  std::atomic<bool> in_step{false};
  std::atomic<bool> drain_verified{false};
  std::thread producer([&] {
    refii_bridge_static_world_begin_step();
    refii_bridge_entities_begin_step(50ull, 50u, 0x30001000u, 0u, 1u, 0u, 0u, 0u, 0u);
    uint32_t fone = 0u;
    const float one = 1.0f;
    std::memcpy(&fone, &one, sizeof(fone));
    const uint32_t pos[3] = {fone, 0u, 0u};
    const uint32_t ori[4] = {0u, 0u, 0u, fone};
    refii_bridge_static_world_try_consume_stationary(
        0x71000001u, 0x71000001ull, 0x20001000u, pos, ori, 0,
        0x000000FFu, fone, fone, fone, 0xFFFFFFFFu, 1u, 3u, 4u);

    RefiiEntityDelta ed{};
    ed.entity_addr = 0x30001000u;
    ed.model_hash = 0x12345678u;
    ed.alpha = 1.0f;
    ed.camera_alpha = 1.0f;
    ed.scale = 1.0f;
    ed.ori[3] = 1.0f;
    for (float& c : ed.tint) c = 1.0f;
    refii_bridge_entities_submit_dynamic(&ed);

    in_step.store(true, std::memory_order_release);
    std::this_thread::sleep_for(std::chrono::milliseconds(30));

    refii_bridge_entities_end_step();
    refii_bridge_static_world_end_step();
  });

  while (!in_step.load(std::memory_order_acquire)) {
    std::this_thread::yield();
  }

  const auto t0 = std::chrono::steady_clock::now();
  RefiiStaticWorldEvent sw_evs[8]{};
  const uint32_t during_sw = refii_bridge_static_world_drain(sw_evs, 8u);
  RefiiEntityDelta ent_evs[8]{};
  RefiiEntityFrameHeader hdr{};
  const uint32_t during_ent = refii_bridge_entities_drain(&hdr, ent_evs, 8u);
  const auto elapsed_ms =
      std::chrono::duration_cast<std::chrono::milliseconds>(std::chrono::steady_clock::now() - t0).count();
  drain_verified.store(during_sw == 0u && during_ent == 0u && elapsed_ms < 15, std::memory_order_release);
  Require(drain_verified.load(std::memory_order_acquire),
          "static_world and entities drains never block on an active guest step");

  producer.join();

  const uint32_t after_sw = refii_bridge_static_world_drain(sw_evs, 8u);
  const uint32_t after_ent = refii_bridge_entities_drain(&hdr, ent_evs, 8u);
  Require(after_sw == 1u && sw_evs[0].kind == REFII_STATIC_WORLD_ZONE_RESOLVED && sw_evs[0].param0 == 3u,
          "staged static_world events commit on end_step");
  Require(after_ent == 1u && ent_evs[0].kind == REFII_ENTITY_DELTA_SPAWN &&
              ent_evs[0].entity_addr == 0x30001000u && hdr.guest_frame == 50u,
          "staged entity deltas commit on end_step");

  refii_bridge_entities_clear();
  refii_bridge_static_world_clear();
}

void TestStaticWorldStatedModelPromotes() {
  refii_bridge_static_world_clear();
  const auto bits = [](float f) -> uint32_t {
    uint32_t w = 0u;
    std::memcpy(&w, &f, sizeof(w));
    return w;
  };
  const uint32_t fone = bits(1.0f);
  const uint32_t pos[3] = {bits(5.0f), bits(6.0f), bits(7.0f)};
  const uint32_t ori[4] = {0u, 0u, 0u, fone};
  const uint64_t uid_kept = 0x0000004500000001ull;
  const uint64_t uid_upgraded = 0x0000004500000002ull;

  // Stated before the region's records are owned, as an entity activating at load does.
  refii_bridge_static_world_state_model_changed(uid_upgraded);
  refii_bridge_static_world_state_model_changed(0ull);

  const uint32_t owned[2] = {0x5A000001u, 0x5A000002u};
  refii_bridge_static_world_set_owned_records(owned, 2u);
  Require(refii_bridge_static_world_try_consume_stationary(
              0x5A000001u, uid_kept, 0x20003001u, pos, ori, 0,
              0x000000FFu, fone, fone, fone, 0xFFFFFFFFu, 1u, 1u, 1u) == 1,
          "a record whose model was never stated stays static");
  Require(refii_bridge_static_world_try_consume_stationary(
              0x5A000002u, uid_upgraded, 0x20003002u, pos, ori, 0,
              0x000000FFu, fone, fone, fone, 0xFFFFFFFFu, 1u, 1u, 1u) == 0,
          "a record whose model was stated leaves static ownership");

  RefiiStaticWorldEvent evs[8]{};
  const uint32_t n = refii_bridge_static_world_drain(evs, 8u);
  bool promoted = false;
  for (uint32_t i = 0u; i < n; ++i) {
    if (evs[i].kind == REFII_STATIC_WORLD_BECAME_DYNAMIC) {
      Require(!promoted && evs[i].record_hash == 0x5A000002u && evs[i].record_uid == uid_upgraded,
              "only the stated record is promoted");
      promoted = true;
    }
  }
  Require(promoted, "the stated record's promotion is queued");

  // A region reload resets ownership; the statement still holds.
  refii_bridge_static_world_set_owned_records(owned, 2u);
  Require(refii_bridge_static_world_try_consume_stationary(
              0x5A000002u, uid_upgraded, 0x20003002u, pos, ori, 0,
              0x000000FFu, fone, fone, fone, 0xFFFFFFFFu, 1u, 1u, 1u) == 0,
          "the stated model survives a region reset");
  refii_bridge_static_world_clear();
  Require(refii_bridge_static_world_drain(evs, 8u) == 0u, "static world clear empties ring");
}

void TestStaticWorldInitialHostPositionMismatchPromotes() {
  refii_bridge_static_world_clear();

  const uint32_t owned[3] = {0x81000001u, 0x81000002u, 0x81000003u};
  const float nan_val = std::numeric_limits<float>::quiet_NaN();
  const float host_pos[9] = {
      10.0f, 20.0f, 30.0f,
      10.0f, 20.0f, 30.0f,
      nan_val, nan_val, nan_val,
  };
  refii_bridge_static_world_set_owned_records_with_positions(owned, host_pos, 3u);

  const auto bits = [](float f) -> uint32_t {
    uint32_t w = 0u;
    std::memcpy(&w, &f, sizeof(w));
    return w;
  };
  const uint32_t fone = bits(1.0f);
  const uint32_t ori[4] = {0u, 0u, 0u, fone};

  // Record 1: 2 cm away (<= 10 cm) stays static and emits zone event only.
  const uint32_t p1[3] = {bits(10.02f), bits(20.0f), bits(30.0f)};
  const int32_t c1 = refii_bridge_static_world_try_consume_stationary(
      0x81000001u, 0x81000001ull, 0x20002001u, p1, ori, 0,
      0x000000FFu, fone, fone, fone, 0xFFFFFFFFu, 1u, 1u, 1u);
  Require(c1 == 1, "first-seen static prop within 10cm of host position stays static");

  // Record 2: 50 cm away (> 10 cm) immediately promotes to dynamic.
  const uint32_t p2[3] = {bits(10.0f), bits(20.0f), bits(30.5f)};
  const int32_t c2 = refii_bridge_static_world_try_consume_stationary(
      0x81000002u, 0x81000002ull, 0x20002002u, p2, ori, 0,
      0x000000FFu, fone, fone, fone, 0xFFFFFFFFu, 1u, 1u, 1u);
  Require(c2 == 0, "first-seen static prop >10cm from host position promotes immediately");

  // Record 3: NaN host position preserves baseline-on-first-tick behavior.
  const uint32_t p3[3] = {bits(999.0f), bits(888.0f), bits(777.0f)};
  const int32_t c3 = refii_bridge_static_world_try_consume_stationary(
      0x81000003u, 0x81000003ull, 0x20002003u, p3, ori, 0,
      0x000000FFu, fone, fone, fone, 0xFFFFFFFFu, 1u, 1u, 1u);
  Require(c3 == 1, "non-finite host position falls back to guest first-tick baseline");

  RefiiStaticWorldEvent evs[8]{};
  const uint32_t count = refii_bridge_static_world_drain(evs, 8u);
  bool saw_zone_r1 = false;
  bool saw_promote_r2 = false;
  bool saw_promote_r1 = false;
  for (uint32_t i = 0u; i < count; ++i) {
    if (evs[i].record_hash == 0x81000001u && evs[i].kind == REFII_STATIC_WORLD_ZONE_RESOLVED) {
      saw_zone_r1 = true;
    }
    if (evs[i].record_hash == 0x81000001u && evs[i].kind == REFII_STATIC_WORLD_BECAME_DYNAMIC) {
      saw_promote_r1 = true;
    }
    if (evs[i].record_hash == 0x81000002u && evs[i].kind == REFII_STATIC_WORLD_BECAME_DYNAMIC) {
      saw_promote_r2 = true;
    }
  }
  Require(saw_zone_r1 && !saw_promote_r1, "record 1 emitted zone resolution without promotion");
  Require(saw_promote_r2, "record 2 emitted REFII_STATIC_WORLD_BECAME_DYNAMIC");

  refii_bridge_static_world_clear();
}

void TestTextureLayersEmptyCommitSemantics() {
  refii_bridge_appearance_clear_all();

  const uint32_t never_layered = 0x10006000u;
  refii_bridge_texture_layers_begin(never_layered);
  refii_bridge_texture_layers_end(never_layered);

  RefiiAppearanceDirtyEvent dirty[8]{};
  Require(refii_bridge_appearance_drain_dirty(dirty, 8u) == 0u,
          "empty texture-layer commit on unknown entity emits no dirty event");

  uint32_t out_words[32]{};
  uint32_t gen0 = 999u;
  uint64_t statements = 0ull;
  Require(refii_bridge_texture_layers_read(never_layered, out_words, 32u, 0xFFFFFFFFu, &gen0,
                                           &statements) == 0u &&
              gen0 == 0u,
          "empty commit never claims a layer table slot");

  const uint32_t entity = 0x10006010u;
  const uint32_t layer[REFII_TEXTURE_LAYER_WORDS] = {0x11223344u, 1u, 0x3F800000u, 0u, 0u, 0u, 0u};
  refii_bridge_texture_layers_begin(entity);
  refii_bridge_texture_layers_stated(entity, 0x55667788u, 0u, layer, 1u);
  refii_bridge_texture_layers_end(entity);

  uint32_t dirty_count = refii_bridge_appearance_drain_dirty(dirty, 8u);
  Require(dirty_count == 1u && dirty[0].entity_addr == entity &&
              (dirty[0].dirty_mask & REFII_APPEARANCE_DIRTY_TEXTURE_LAYERS) != 0u,
          "non-empty commit emits REFII_APPEARANCE_DIRTY_TEXTURE_LAYERS");

  uint32_t gen1 = 0u;
  const uint32_t words1 =
      refii_bridge_texture_layers_read(entity, out_words, 32u, 0xFFFFFFFFu, &gen1, &statements);
  Require(words1 > 0u && gen1 > 0u, "non-empty commit populates texture layers");

  // Subsequent empty commit clears existing layers, bumps generation, and notifies host.
  refii_bridge_texture_layers_begin(entity);
  refii_bridge_texture_layers_end(entity);

  dirty_count = refii_bridge_appearance_drain_dirty(dirty, 8u);
  Require(dirty_count == 1u && dirty[0].entity_addr == entity &&
              (dirty[0].dirty_mask & REFII_APPEARANCE_DIRTY_TEXTURE_LAYERS) != 0u,
          "clearing existing layers via empty commit emits dirty notification");

  uint32_t gen2 = 0u;
  const uint32_t words2 =
      refii_bridge_texture_layers_read(entity, out_words, 32u, 0xFFFFFFFFu, &gen2, &statements);
  Require(words2 == 0u && gen2 != 0u && gen2 != gen1,
          "clearing existing layers returns 0 words and advances generation");

  refii_bridge_appearance_clear_all();
}

void TestFxSplinesMultiEmitter324AndReconcileZombies() {
  static_assert(REFII_STATED_FX_SPLINE_POINTS == 512u, "spline capacity must hold 512 points");
  refii_bridge_fx_ev_clear();
  refii_bridge_fx_ev_set_host_owned_records(nullptr, 0u);

  // 1. 324-point magic circle beam spline round-trips completely without truncation.
  const uint32_t mc_handle = 0x7001u;
  const uint32_t mc_emitter = 0xCAFE0009u;
  refii_bridge_fx_ev_create(mc_handle, 0xDAD44F56u, 0x20001000u, 0x20001000u, REFII_FX_EVENT_FLAG_STARTED);
  refii_bridge_fx_ev_mark_registered(mc_handle);
  std::vector<float> mc_pts(324u * 3u);
  for (uint32_t i = 0u; i < 324u; ++i) {
    mc_pts[i * 3u + 0u] = static_cast<float>(i) * 0.1f;
    mc_pts[i * 3u + 1u] = static_cast<float>(i) * 0.2f;
    mc_pts[i * 3u + 2u] = 5.0f;
  }
  refii_bridge_fx_ev_spline_for_emitter(
      mc_handle, mc_emitter, mc_pts.data(), 324u, REFII_FX_EVENT_FLAG_SPLINE_BEAM);

  std::vector<RefiiFxEvent> evs(32u);
  std::vector<float> out_pts(4096u);
  uint32_t pt_count = 0u;
  uint32_t count = refii_bridge_fx_ev_drain(evs.data(), 32u, out_pts.data(), 4096u, &pt_count);
  Require(count == 2u, "magic circle create + 324pt spline drained");
  Require(evs[1].kind == REFII_FX_EVENT_SPLINE && evs[1].point_count == 324u,
          "324-point spline not truncated");
  Require(evs[1].reserved == mc_emitter, "beam spline preserves emitter_id");
  Require(pt_count == 324u * 3u, "point count matches 324 * 3");
  Require(out_pts[323u * 3u + 0u] == mc_pts[323u * 3u + 0u], "last spline point preserved");

  // 2. Multi-emitter beam splines on one handle do not overwrite each other and survive resync.
  const uint32_t bolt_handle = 0x7002u;
  const uint32_t bolt_a = 0xB0170001u;
  const uint32_t bolt_b = 0xB0170002u;
  refii_bridge_fx_ev_create(bolt_handle, 0x11223344u, 0x20001000u, 0u, REFII_FX_EVENT_FLAG_STARTED);
  refii_bridge_fx_ev_mark_registered(bolt_handle);
  const float pts_a1[6] = {1.f, 2.f, 3.f, 4.f, 5.f, 6.f};
  const float pts_a2[6] = {10.f, 20.f, 30.f, 40.f, 50.f, 60.f};
  const float pts_b[6] = {-1.f, -2.f, -3.f, -4.f, -5.f, -6.f};
  refii_bridge_fx_ev_spline_for_emitter(bolt_handle, bolt_a, pts_a1, 2u, REFII_FX_EVENT_FLAG_SPLINE_BEAM);
  refii_bridge_fx_ev_spline_for_emitter(bolt_handle, bolt_b, pts_b, 2u, REFII_FX_EVENT_FLAG_SPLINE_BEAM);
  refii_bridge_fx_ev_spline_for_emitter(bolt_handle, bolt_a, pts_a2, 2u, REFII_FX_EVENT_FLAG_SPLINE_BEAM);

  count = refii_bridge_fx_ev_drain(evs.data(), 32u, out_pts.data(), 4096u, &pt_count);
  Require(count == 3u, "multi-emitter bolt emits CREATE + 2 distinct coalesced SPLINE events");
  bool saw_a = false, saw_b = false;
  for (uint32_t i = 0u; i < count; ++i) {
    if (evs[i].kind == REFII_FX_EVENT_SPLINE && evs[i].reserved == bolt_a) {
      saw_a = out_pts[evs[i].point_offset] == 10.f;
    }
    if (evs[i].kind == REFII_FX_EVENT_SPLINE && evs[i].reserved == bolt_b) {
      saw_b = out_pts[evs[i].point_offset] == -1.f;
    }
  }
  Require(saw_a && saw_b, "both multi-emitter splines preserved with latest points");

  // Force queue overflow and verify resync emits both emitter splines.
  for (uint32_t i = 0u; i < 4200u; ++i) {
    refii_bridge_fx_ev_create(0x80000u + i, 0x55556666u, 0x20001000u, 0u, 0u);
  }
  std::vector<RefiiFxEvent> resync_evs(512u);
  std::vector<float> resync_pts(32768u);
  bool resync_a = false, resync_b = false;
  for (uint32_t pass = 0u; pass < 32u; ++pass) {
    count = refii_bridge_fx_ev_drain(
        resync_evs.data(), 512u, resync_pts.data(), 32768u, &pt_count);
    if (count == 0u) break;
    for (uint32_t i = 0u; i < count; ++i) {
      if (resync_evs[i].kind == REFII_FX_EVENT_SPLINE && resync_evs[i].handle == bolt_handle) {
        if (resync_evs[i].reserved == bolt_a) resync_a = true;
        if (resync_evs[i].reserved == bolt_b) resync_b = true;
      }
    }
  }
  Require(resync_a && resync_b, "overflow resync preserves all emitter beam splines");

  // 3. Reconcile evicts unregistered zombie handles after 2 passes.
  refii_bridge_fx_ev_clear();
  const uint32_t zombie = 0x7003u;
  const uint32_t survivor = 0x7004u;
  refii_bridge_fx_ev_create(survivor, 0x12341234u, 0x20001000u, 0u, 0u);
  refii_bridge_fx_ev_mark_registered(survivor);
  refii_bridge_fx_ev_alpha(zombie, 0.5f);  // Unregistered zombie created by post-kill setter
  refii_bridge_fx_ev_reconcile_live_handles(&survivor, 1u);  // pass 1
  count = refii_bridge_fx_ev_drain(evs.data(), 32u, out_pts.data(), 4096u, &pt_count);
  bool zombie_killed_p1 = false;
  for (uint32_t i = 0u; i < count; ++i) {
    if (evs[i].handle == zombie && evs[i].kind == REFII_FX_EVENT_KILL) zombie_killed_p1 = true;
  }
  Require(!zombie_killed_p1, "unregistered handle spared on first reconcile pass");

  refii_bridge_fx_ev_reconcile_live_handles(&survivor, 1u);  // pass 2
  count = refii_bridge_fx_ev_drain(evs.data(), 32u, out_pts.data(), 4096u, &pt_count);
  bool zombie_killed_p2 = false;
  for (uint32_t i = 0u; i < count; ++i) {
    if (evs[i].handle == zombie && evs[i].kind == REFII_FX_EVENT_KILL) zombie_killed_p2 = true;
  }
  Require(zombie_killed_p2, "unregistered zombie evicted on second reconcile pass");
  refii_bridge_fx_ev_clear();
}

void TestFxAttachLeavesEndedEffectEnded() {
  refii_bridge_fx_ev_clear();
  const uint32_t handle = 0x7101u;
  const uint32_t owner = 0x20001000u;
  refii_bridge_fx_ev_create(handle, 0x12341234u, owner, 0u, REFII_FX_EVENT_FLAG_STARTED);
  refii_bridge_fx_ev_kill(handle);

  RefiiFxEvent evs[16]{};
  float pts[16]{};
  uint32_t pt_count = 0u;
  refii_bridge_fx_ev_drain(evs, 16u, pts, 16u, &pt_count);

  // An emitter component keeps its handle after the effect ended, and can still be attached.
  refii_bridge_fx_ev_attach(handle, owner, 0x20002000u, 0xCAFEBABEu);
  Require(refii_bridge_fx_ev_drain(evs, 16u, pts, 16u, &pt_count) == 0u,
          "attaching an ended effect states nothing");
  refii_bridge_fx_ev_kill(handle);
  Require(refii_bridge_fx_ev_drain(evs, 16u, pts, 16u, &pt_count) == 0u,
          "attaching an ended effect leaves nothing to end");
  refii_bridge_fx_ev_clear();
}

void TestFxHostRecordHashUpdateAndStaticTransformSuppress() {
  refii_bridge_fx_ev_clear();
  refii_bridge_static_world_clear();

  const uint32_t handle = 0x42DEE6E0u;
  const uint32_t effect_hash = 0xB873C3D9u;
  const uint32_t owner_child = 0x42DFC750u;
  const uint32_t child_template_hash = 0xB41624EAu;
  const uint32_t parent_streetlight = 0x428DA770u;
  const uint32_t host_save_hash = 0x4267ACF3u;

  refii_bridge_fx_ev_create(handle, effect_hash, owner_child, parent_streetlight,
                            REFII_FX_EVENT_FLAG_STARTED);
  refii_bridge_fx_ev_attach(handle, owner_child, parent_streetlight, child_template_hash);
  // Updating owner_record_hash to the true .save record hash must re-emit ATTACH even when
  // owner_entity and attached_entity stay identical.
  refii_bridge_fx_ev_attach(handle, owner_child, parent_streetlight, host_save_hash);

  RefiiFxEvent evs[16]{};
  float pts[16]{};
  uint32_t pt_count = 0u;
  uint32_t count = refii_bridge_fx_ev_drain(evs, 16u, pts, 16u, &pt_count);
  bool saw_host_hash_attach = false;
  for (uint32_t i = 0u; i < count; ++i) {
    if (evs[i].kind == REFII_FX_EVENT_ATTACH && evs[i].reserved == host_save_hash) {
      saw_host_hash_attach = true;
    }
  }
  Require(saw_host_hash_attach,
          "attach updating owner_record_hash emits REFII_FX_EVENT_ATTACH with new .save hash");

  // Standalone (attached == 0) handle owned by static world suppresses repeat transforms.
  const uint32_t standalone_handle = 0x42DEE700u;
  const uint32_t static_rec = 0x7A0307A1u;
  const uint32_t owned[1] = {static_rec};
  refii_bridge_static_world_set_owned_records(owned, 1u);

  refii_bridge_fx_ev_create(standalone_handle, effect_hash, 0x42001000u, 0u,
                            REFII_FX_EVENT_FLAG_STARTED);
  refii_bridge_fx_ev_attach(standalone_handle, 0x42001000u, 0u, static_rec);
  const float pos0[3] = {10.0f, 20.0f, 30.0f};
  const float pos1[3] = {11.0f, 20.0f, 30.0f};
  const float ori[4] = {0.0f, 0.0f, 0.0f, 1.0f};
  refii_bridge_fx_ev_transform_xyz(
      standalone_handle, pos0, ori, REFII_FX_EVENT_FLAG_HAS_POS | REFII_FX_EVENT_FLAG_HAS_ORIENT);
  count = refii_bridge_fx_ev_drain(evs, 16u, pts, 16u, &pt_count);
  bool saw_initial_tf = false;
  for (uint32_t i = 0u; i < count; ++i) {
    if (evs[i].kind == REFII_FX_EVENT_TRANSFORM && evs[i].handle == standalone_handle) {
      saw_initial_tf = true;
    }
  }
  Require(saw_initial_tf, "static-world-owned standalone handle emits initial transform");

  refii_bridge_fx_ev_transform_xyz(standalone_handle, pos1, ori, REFII_FX_EVENT_FLAG_HAS_POS);
  count = refii_bridge_fx_ev_drain(evs, 16u, pts, 16u, &pt_count);
  for (uint32_t i = 0u; i < count; ++i) {
    Require(evs[i].kind != REFII_FX_EVENT_TRANSFORM,
            "static-world-owned standalone handle suppresses per-tick transforms");
  }

  refii_bridge_static_world_clear();
  refii_bridge_fx_ev_clear();
}

void TestRexPayloadBridgeNullSafe() {
  assert(refii_bridge_rex_virtual_membase() == nullptr);
  assert(refii_bridge_rex_xthread_guest_object() == 0u);

  char buf[16] = "x";
  assert(refii_bridge_rex_game_data_root(buf, sizeof(buf)) == 0u);
  assert(buf[0] == '\0');
  buf[0] = 'x';
  assert(refii_bridge_rex_update_data_root(buf, sizeof(buf)) == 0u);
  assert(buf[0] == '\0');
  assert(refii_bridge_rex_is_heap_range_free(0x40000000u, 65536u, 65536u) == 0);
  refii_bridge_rex_heap_release(0x40000000u);
}

void TestUtf8ConversionInvalidBytesNoThrow() {
  // Valid UTF-8 round-trips cleanly.
  const std::u16string valid_u16 = rex::string::to_utf16("Albion \xC3\xA9");
  assert(valid_u16 == u"Albion \u00E9");
  assert(rex::string::to_utf8(valid_u16) == "Albion \xC3\xA9");

  // Malformed/truncated UTF-8 sequences must never throw utf8::invalid_utf8.
  const std::u16string truncated = rex::string::to_utf16("\xC3");
  assert(truncated == u"\uFFFD");
  const std::u16string latin1 = rex::string::to_utf16("Caf\xE9");
  assert(latin1 == u"Caf\uFFFD");
  const std::u16string invalid_pair = rex::string::to_utf16("\xFF\xFE");
  assert(invalid_pair == u"\uFFFD\uFFFD");

  // Valid UTF-16 including surrogate pair vs unpaired surrogates.
  const std::string emoji = rex::string::to_utf8(u"Hero\xD83D\xDE00");
  assert(emoji == "Hero\xF0\x9F\x98\x80");
  const char16_t unpaired_high[] = {'A', static_cast<char16_t>(0xD800u), 'B', 0};
  assert(rex::string::to_utf8(unpaired_high) == "A\xEF\xBF\xBD" "B");
  assert(rex::string::to_utf8(std::u16string(1, static_cast<char16_t>(0xDC00u))) == "\xEF\xBF\xBD");

  // String helpers on malformed UTF-8 must not throw and split slices must stay inside the input.
  const std::string dirty = "dir/Caf\xE9.sav";
  assert(rex::string::utf8_count(dirty) == 12u);
  assert(rex::string::utf8_lower_ascii(dirty) == "dir/caf\xEF\xBF\xBD.sav");
  (void)rex::string::utf8_hash_fnv1a(dirty);
  const auto parts = rex::string::utf8_split(dirty, "/", true);
  assert(parts.size() == 2u);
  assert(parts[0].data() >= dirty.data() &&
         parts[0].data() + parts[0].size() <= dirty.data() + dirty.size());
  assert(parts[1] == "Caf\xE9.sav");
  assert(rex::string::utf8_find_first_of(dirty, "Caf") == 4u);
  assert(rex::string::utf8_find_name_from_path(dirty, U'/') == "Caf\xEF\xBF\xBD.sav");
}

void TestDoorPoseGuardNullAndInvalidHandles() {
  std::vector<uint8_t> mem(0x30000u, 0u);
  uint8_t* base = mem.data();
  constexpr uint32_t kDoor = 0x18000u;
  constexpr uint32_t kAnim = 0x19000u;
  constexpr uint32_t kRefBlock = 0x1A000u;
  constexpr uint32_t kEntity = 0x1B000u;

  // 1. has_graphic == 0 lets the native beq skip Block 2 unchanged even when anim_ctrl is null.
  assert(!refii::door_guard::ShouldSkipDoorPoseSample(base, 0u, kDoor, 0x40u, true));
  assert(!refii::door_guard::ShouldSkipDoorPoseSample(base, 0xFF00u, kDoor, 0x40u, true));

  // 2. has_graphic != 0 with null anim_ctrl (exact #169 crash) skips Block 2 for F2 and F3 Disc/TU3.
  assert(refii::door_guard::ShouldSkipDoorPoseSample(base, 1u, kDoor, 0x40u, true));
  assert(refii::door_guard::ShouldSkipDoorPoseSample(base, 1u, kDoor, 0x60u, false));
  assert(refii::door_guard::ShouldSkipDoorPoseSample(base, 1u, kDoor, 0x4Cu, false));

  // 3. F2 valid anim_ctrl pointer with negative anim index (-1 at +0x04) skips Block 2.
  refii::guestmem::StoreGuestU32(base, kDoor + 0x40u, kAnim);
  refii::guestmem::StoreGuestU32(base, kAnim + 0x04u, 0xFFFFFFFFu);
  refii::guestmem::StoreGuestU32(base, kAnim + 0x0Cu, kRefBlock);
  refii::guestmem::StoreGuestU32(base, kRefBlock, kEntity);
  assert(refii::door_guard::ShouldSkipDoorPoseSample(base, 1u, kDoor, 0x40u, true));

  // 4. F2 valid anim_ctrl with anim index >= 0 but null ref_block (+0x0C) skips Block 2.
  refii::guestmem::StoreGuestU32(base, kAnim + 0x04u, 0u);
  refii::guestmem::StoreGuestU32(base, kAnim + 0x0Cu, 0u);
  assert(refii::door_guard::ShouldSkipDoorPoseSample(base, 1u, kDoor, 0x40u, true));

  // 5. F2 valid anim_ctrl with cleared weak-ref (*ref_block == 0) skips Block 2.
  refii::guestmem::StoreGuestU32(base, kAnim + 0x0Cu, kRefBlock);
  refii::guestmem::StoreGuestU32(base, kRefBlock, 0u);
  assert(refii::door_guard::ShouldSkipDoorPoseSample(base, 1u, kDoor, 0x40u, true));

  // 6. F2 valid anim_ctrl with valid index and live weak-ref runs Block 2 normally.
  refii::guestmem::StoreGuestU32(base, kAnim + 0x04u, 2u);
  refii::guestmem::StoreGuestU32(base, kRefBlock, kEntity);
  assert(!refii::door_guard::ShouldSkipDoorPoseSample(base, 1u, kDoor, 0x40u, true));

  // 7. F3 Disc (+0x60) and TU3 (+0x4C) with valid anim_ctrl run Block 2 normally.
  refii::guestmem::StoreGuestU32(base, kDoor + 0x60u, kAnim);
  refii::guestmem::StoreGuestU32(base, kDoor + 0x4Cu, kAnim);
  assert(!refii::door_guard::ShouldSkipDoorPoseSample(base, 1u, kDoor, 0x60u, false));
  assert(!refii::door_guard::ShouldSkipDoorPoseSample(base, 1u, kDoor, 0x4Cu, false));
}

// The guest's one ask at the end of a load waits for a look the host began after it.
void TestWorldLookGate() {
  using refii::world_look::Gate;
  constexpr int64_t kSecond = 1'000'000'000;

  // A host that never looks is answered with its hold alone, as the desktop always was.
  Gate desktop;
  assert(!desktop.Holds(false, 0));
  assert(desktop.Holds(true, kSecond));
  assert(!desktop.Holds(false, 2 * kSecond));

  // The first launch: the ask comes while the host is busy, and the hold goes up at its next looks.
  Gate busy;
  assert(!busy.Look(true));
  assert(busy.Holds(false, kSecond));
  assert(busy.Holds(false, 7 * kSecond));
  assert(busy.Look(true));
  assert(busy.Look(true));
  assert(busy.Holds(false, 8 * kSecond));
  assert(busy.Holds(true, 9 * kSecond));
  assert(busy.Look(true));
  // A long build is not cut short by the limit, and its end lets the guest go at once.
  assert(busy.Holds(true, 200 * kSecond));
  assert(!busy.Holds(false, 201 * kSecond));
  assert(!busy.Look(true));

  // Nothing to build: three looks, then on. The same asker polling is not made to wait again,
  // and a hold that goes up is obeyed whatever was answered last.
  Gate idle;
  idle.Look(true);
  assert(idle.Holds(false, kSecond));
  idle.Look(true);
  idle.Look(true);
  idle.Look(true);
  assert(!idle.Holds(false, kSecond + 1));
  assert(!idle.Holds(false, kSecond + 1000));
  assert(idle.Holds(true, kSecond + 2000));
  assert(!idle.Holds(false, 2 * kSecond));
  // The next load, later, waits for looks of its own.
  assert(idle.Holds(false, 5 * kSecond));

  // The guest is let go at the limit, and when the host stops looking.
  assert(idle.Holds(false, 34 * kSecond));
  assert(!idle.Holds(false, 35 * kSecond));
  assert(idle.Holds(false, 40 * kSecond));
  assert(!idle.Look(false));
  assert(!idle.Holds(false, 40 * kSecond + 1));
}

}  // namespace

int main() {
  TestRendererMode();
  TestStatedLightingWorld();
  TestAppearanceForgetAndRecyclePastCap();
  TestWorldIconsOrderAndEmptyFastPath();
  TestModErrorsAtomicDrain();
  TestPlayerStoreGeneration();
  TestMorphGenerationAndBatchCache();
  TestFxEventBusLifecycleAndOverflow();
  TestUnifiedDecalsAndDrunkState();
  TestStatedStaticWorldEventsAndOverflow();
  TestSeqlockedEntityDeltaStream();
  TestUnifiedAppearancePartHidesAndGenFastSkip();
  TestStatedWorldModernFxZeroDoubleBookkeeping();
  TestStaticWorldBatchLockAndOwnedFastPath();
  TestSeqlockedCameraAndMouseLook();
  TestZeroAllocModValuesPlayerStateAndModBus();
  TestAudioVoiceGateWhenStage2Off();
  TestP6BatchLockTouchGenGuestMoveAndDecalOwner();
  TestFxCreateToAttachAndSuppression();
  TestMorphTouchDirtyAndClearEpoch();
  TestStatedEntitiesConcurrentClearAndStep();
  TestFxSplitPosOrientInitialTransform();
  TestLockFreeFastPaths();
  TestNonBlockingDrainDuringGuestStep();
  TestStaticWorldInitialHostPositionMismatchPromotes();
  TestStaticWorldStatedModelPromotes();
  TestTextureLayersEmptyCommitSemantics();
  TestFxSplinesMultiEmitter324AndReconcileZombies();
  TestFxAttachLeavesEndedEffectEnded();
  TestFxHostRecordHashUpdateAndStaticTransformSuppress();
  TestRexPayloadBridgeNullSafe();
  TestUtf8ConversionInvalidBytesNoThrow();
  TestDoorPoseGuardNullAndInvalidHandles();
  TestWorldLookGate();
  return 0;
}
