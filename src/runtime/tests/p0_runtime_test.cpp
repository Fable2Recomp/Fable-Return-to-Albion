// Host unit tests for Stage P0 shared runtime state in `refii_runtime`.
// Covers renderer mode state, appearance forget & slot recycling past 512 entities,
// world-icon cached ordering & empty fast-path, mod-error atomic drain, and player-store generation.

#include <cassert>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <iterator>
#include <string>
#include <vector>

#include "anim_batch_cache.h"
#include "core/mod_values.h"
#include "core/payload_bridge.h"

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

  const uint32_t decal_owner = 0x10009000u;
  uint32_t words[REFII_WORLD_DECAL_WORDS] = {};
  words[1] = decal_owner;
  words[2] = 0x11112222u;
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
  Require(out_decals[0] == serial1 && out_decals[2] == 0x11112222u, "decal words round-trip");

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

  refii_bridge_world_decal_stated(words);
  refii_bridge_world_clear();
  refii_bridge_drunk_read(&drunk);
  Require(drunk.drunk_mask == 0u, "world_clear resets drunk state");
  Require(refii_bridge_world_decals_read(
              out_decals, static_cast<uint32_t>(std::size(out_decals)), &read_serial) == 0u,
          "world_clear empties decal ring");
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
  return 0;
}
