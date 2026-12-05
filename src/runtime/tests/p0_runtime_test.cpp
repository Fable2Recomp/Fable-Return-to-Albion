// Host unit tests for Stage P0 shared runtime state in `refii_runtime`.
// Covers renderer mode state, appearance forget & slot recycling past 512 entities,
// world-icon cached ordering & empty fast-path, mod-error atomic drain, and player-store generation.

#include <cassert>
#include <cmath>
#include <cstdint>
#include <cstring>
#include <string>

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

}  // namespace

int main() {
  TestRendererMode();
  TestStatedLightingWorld();
  TestAppearanceForgetAndRecyclePastCap();
  TestWorldIconsOrderAndEmptyFastPath();
  TestModErrorsAtomicDrain();
  TestPlayerStoreGeneration();
  TestMorphGenerationAndBatchCache();
  return 0;
}
