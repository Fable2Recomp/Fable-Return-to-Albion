#include <cassert>
#include <cmath>
#include <limits>
#include <string>
#include <unordered_map>
#include <vector>

#include <rex/logging.h>
#ifndef REXLOG_INFO
#define REXLOG_INFO(...) ((void)0)
#endif

// Build: clang++ -std=c++23 -I Fable2/src/vfs/include -I src/runtime/include -I tools/tests/stub -I rexglue-net/rexglue-sdk/include tools/tests/character_morph_test.cpp && ./a.out
#include "../../Fable2/src/hooks/src/character_morph_hooks.cpp"

namespace {
std::unordered_map<std::string, float> settings;
std::unordered_map<std::string, float> published;
uint32_t player = 0x20000;
uint32_t player_dog = 0x24000;
uint32_t player2 = 0;
uint32_t player2_dog = 0;
bool child = false;
int refreshes = 0;
std::vector<uint32_t> refreshed_entities;
int originals = 0;
refii_mod_tick_fn tick = nullptr;
}  // namespace

extern "C" void refii_mod_register_tick(refii_mod_tick_fn fn) { tick = fn; }
extern "C" int32_t refii_mod_player_here(int32_t p) { return p == 1 ? 1 : 0; }
extern "C" uint32_t refii_mod_player_hero(uint8_t*, int32_t index) { return index == 1 ? player : (index == 2 ? player2 : 0); }
extern "C" uint32_t RefiiCoopPlayerDog(uint8_t*, int index) { return index == 1 ? player_dog : (index == 2 ? player2_dog : 0); }
extern "C" int RefiiCoopGetOwnHero(void) { return 0; }
extern "C" int32_t refii_mod_entity_alive(uint8_t*, uint32_t entity) { return entity != 0; }
extern "C" uint32_t refii_mod_handle(uint32_t address) { return address; }
extern "C" uint32_t refii_mod_component(uint8_t*, uint32_t entity, uint32_t id) {
  if (entity == 0) return 0;
  if (id == 17u) return entity + 0x100u;
  if (id == 57u && (entity == player || entity == player2)) return entity + 0x200u;
  if (id == 116u) return entity + 0x300u;
  return 0u;
}
extern "C" int32_t refii_mod_run_game_lua(PPCContext*, uint8_t*, const char* source) {
  std::string s(source);
  assert(s.find("GraphicAppearanceMorph.UpdateTextureMorphs") != std::string::npos);
  const auto lp = s.find("Refii.entity(");
  assert(lp != std::string::npos);
  uint32_t ent = static_cast<uint32_t>(std::stoul(s.substr(lp + 13)));
  refreshed_entities.push_back(ent);
  ++refreshes;
  return 1;
}
extern "C" void refii_bridge_mod_publish_f32(const char* key, size_t length, float value) {
  published[std::string(key, length)] = value;
}
extern "C" float refii_bridge_mod_setting_f32(const char* key, size_t length, float fallback) {
  auto found = settings.find(std::string(key, length));
  return found == settings.end() ? fallback : found->second;
}
extern "C" int32_t refii_mod_morph_list(uint32_t*, int32_t) { return 0; }
extern "C" int32_t refii_mod_morph_weight(int32_t, uint32_t, float*) { return 0; }
extern "C" void refii_mod_dispatch(int32_t, void*) {}
extern "C" REX_FUNC(rex_CECStats_FlushAppearance) { (void)ctx; (void)base; }
extern "C" REX_FUNC(__imp__rex_CECMorph_GetWeight) {
  ++originals;
  // Return 0 for type 1 when called on a dog (mirrors real game where dogs lack comp57/CECAge).
  const uint32_t comp = ctx.r3.u32;
  if (ctx.r4.u32 == 1 && (comp == 0x12000u)) {
    ctx.f1.f64 = 0.0;
    return;
  }
  ctx.f1.f64 = ctx.r4.u32 == 1 ? (child ? 0 : 1) : 0.25;
}

int main() {
  std::vector<uint8_t> memory(0x40000);
  uint8_t* base = memory.data();
  PPCContext ctx{};
  ctx.r1.u32 = 0x30000;
  const uint32_t component = 0x10000;
  const uint32_t dog_component = 0x12000;
  refii::mods::StoreU32(base, component + 4, player);
  refii::mods::StoreU32(base, dog_component + 4, player_dog);
  auto untouched = memory;
  auto weight_of = [&](uint32_t comp, uint32_t type) {
    ctx.r3.u64 = comp;
    ctx.r4.u64 = type;
    rex_CECMorph_GetWeight(ctx, base);
    return ctx.f1.f64;
  };
  auto weight = [&](uint32_t type) { return weight_of(component, type); };
  auto update_look = [&](bool automatic, float w5, float w9, float w12, float w14, float purity, float generation) {
    settings["refii.character_morphs.p1.automatic"] = automatic ? 1.0f : 0.0f;
    settings["refii.character_morphs.p1.generation"] = generation;
    settings["refii.character_morphs.p1.5"] = w5;
    settings["refii.character_morphs.p1.9"] = w9;
    settings["refii.character_morphs.p1.12"] = w12;
    settings["refii.character_morphs.p1.14"] = w14;
    settings["refii.character_morphs.p1.purity"] = purity;
    Tick(&ctx, base, 0.06f);
    // Drain queued refreshes (1 entity flushed per Tick).
    for (int i = 0; i < 8; ++i) Tick(&ctx, base, 0.06f);
  };
  auto update = [&](bool automatic, float value, float generation) {
    update_look(automatic, value, 0.0f, 0.0f, 0.0f, 0.5f, generation);
  };

  update(true, 0.75f, 1);
  assert(weight(5) == 0.25);
  assert(weight_of(dog_component, 9) == 0.25);
  assert(refreshes == 0);

  update(false, 0.75f, 2);
  assert(weight(5) == 0.75);
  assert(refreshes == 2);  // both hero and dog refreshed
  for (int i = 0; i < 30; ++i) Tick(&ctx, base, 0.06f);
  assert(refreshes == 2);
  assert(weight(1) == 1);
  assert(weight(19) == 0.25);

  // Child / Puppy gating: dog follows hero's adult flag.
  child = true;
  update_look(false, 0.75f, 1.0f, 0.0f, 0.0f, 1.0f, 2.5f);
  assert(weight(5) == 0);
  assert(weight_of(dog_component, 9) == 0.0);
  assert(weight_of(dog_component, 12) == 0.0);
  child = false;
  update_look(false, 0.75f, 1.0f, 0.0f, 0.0f, 1.0f, 2.75f);
  assert(weight(5) == 0.75);

  // Dog Good (morality=1, purity=1 -> w9=1, w12=0, w14=0)
  assert(std::fabs(weight_of(dog_component, 9) - 1.0) < 1e-5);
  assert(std::fabs(weight_of(dog_component, 12) - 0.0) < 1e-5);

  // Dog Evil + Pure (morality=0, purity=1 -> w9=0, w12=1, w14=0)
  update_look(false, 0.75f, 0.0f, 1.0f, 0.0f, 1.0f, 2.8f);
  assert(std::fabs(weight_of(dog_component, 9) - 0.0) < 1e-5);
  assert(std::fabs(weight_of(dog_component, 12) - 1.0) < 1e-5);

  // Dog Evil + Corrupt (morality=0, purity=0 -> Hero w12=0, w14=1 -> Dog type 12 reconstructed as 1.0!)
  update_look(false, 0.75f, 0.0f, 0.0f, 1.0f, 0.0f, 2.85f);
  assert(std::fabs(weight_of(dog_component, 9) - 0.0) < 1e-5);
  assert(std::fabs(weight_of(dog_component, 12) - 1.0) < 1e-5);

  // Partial Dog Evil + Corrupt (m=0.25, p=0.25 -> w12=0, w14=0.5 -> Dog type 12 = (0.5 - 0.25)*2 = 0.5!)
  update_look(false, 0.75f, 0.0f, 0.0f, 0.5f, 0.25f, 2.9f);
  assert(std::fabs(weight_of(dog_component, 9) - 0.0) < 1e-5);
  assert(std::fabs(weight_of(dog_component, 12) - 0.5) < 1e-5);

  // Dog entity / breed change triggers refresh of new dog
  refreshed_entities.clear();
  player_dog = 0x25000;
  refii::mods::StoreU32(base, dog_component + 4, player_dog);
  refii::mods::StoreU32(untouched.data(), dog_component + 4, player_dog);
  for (int i = 0; i < 4; ++i) Tick(&ctx, base, 0.06f);
  bool saw_new_dog = false;
  for (uint32_t e : refreshed_entities) {
    if (e == player_dog) saw_new_dog = true;
  }
  assert(saw_new_dog);

  const int before_step3 = refreshes;
  update(false, 0.5f, 3);
  assert(weight(5) == 0.5);
  assert(refreshes == before_step3 + 2);
  assert(memory == untouched);
  refii::mods::StoreU32(base, component + 4, 0x21000);
  assert(weight(5) == 0.25);
  refii::mods::StoreU32(base, component + 4, player);
  update(false, std::numeric_limits<float>::quiet_NaN(), 4);
  assert(weight(5) == 0);
  const int before_auto = refreshes;
  update(true, 0.5f, 5);
  assert(weight(5) == 0.25);
  assert(weight_of(dog_component, 9) == 0.25);
  assert(refreshes == before_auto + 2);
  update(false, 0.75f, 6);
  assert(weight(5) == 0.75);
  player = 0;
  player_dog = 0;
  Tick(&ctx, base, 0.06f);
  assert(weight(5) == 0.25);
  refii::mods::StoreU32(base, component + 4, 0);
  assert(weight(5) == 0.25);
  player = 0x22000;
  player_dog = 0x26000;
  refii::mods::StoreU32(base, component + 4, player);
  refii::mods::StoreU32(base, dog_component + 4, player_dog);
  Tick(&ctx, base, 0.06f);
  assert(weight(5) == 0.75);
  ctx.r3.u64 = 0;
  rex_CECMorph_GetWeight(ctx, base);
  assert(ctx.f1.f64 == 0.25);
  assert(originals > 0);
  std::puts("Character + Dog morph hook: automatic/manual, child/puppy, good/evil/evil+corrupt, breed change, reload and stat preservation passed");
}
