// Host unit tests for Stage P0 shared runtime state in `refii_runtime`.
// Covers renderer mode state, appearance forget & slot recycling past 512 entities,
// world-icon cached ordering & empty fast-path, mod-error atomic drain, and player-store generation.

#include <cassert>
#include <cstdint>
#include <cstring>
#include <string>

#include "core/mod_values.h"
#include "core/payload_bridge.h"

namespace {

void TestRendererMode() {
  assert(refii_bridge_is_classic_renderer() == 0);
  refii_bridge_set_classic_renderer(1);
  assert(refii_bridge_is_classic_renderer() == 1);
  refii_bridge_set_classic_renderer(42);
  assert(refii_bridge_is_classic_renderer() == 1);
  refii_bridge_set_classic_renderer(0);
  assert(refii_bridge_is_classic_renderer() == 0);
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

}  // namespace

int main() {
  TestRendererMode();
  TestAppearanceForgetAndRecyclePastCap();
  TestWorldIconsOrderAndEmptyFastPath();
  TestModErrorsAtomicDrain();
  TestPlayerStoreGeneration();
  return 0;
}
