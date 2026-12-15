#pragma once

// Couch co-op: which of hero two's components the builder reads from player two's own save (hooks/coop_hero_seed.cpp).
//
// The save's hero entity keeps one `EC` element per component, keyed by `Hash` = FNV-1 of the class name with its
// `CEC` prefix dropped plus "Component" (the builder compares it with the def's entry hash, `lwz r4,4(r31)` TU1
// 0x8238E830 / disc 0x82394000). The builder's scan for a component's element only moves forward (TU1
// 0x8238E864..0x8238E8D8 / disc 0x82394034..0x823940A8): a component is armed only when its element lies ahead of
// the last one armed, so a missing element never consumes the ones after it.
//
// Seeded: the components the retype (`lhEntityManager_ChangeEntityType`) leaves in place. The worn list names its
// items by their unit index in the inventory, so the modifiers are read only after the inventory was. The same
// kinds go home in the visit record (core/visit_record_rule.h) and are read from it into hero one at a load.

#include <cstddef>
#include <cstdint>
#include <string_view>
#include <vector>

namespace refii::coopseed {

constexpr uint32_t Fnv1(std::string_view text) {
  uint32_t hash = 0x811C9DC5u;
  for (const char c : text) {
    hash = (hash * 0x01000193u) ^ static_cast<uint8_t>(c);
  }
  return hash;
}

inline constexpr uint32_t kInventory = Fnv1("InventoryComponent");
inline constexpr uint32_t kModifiers = Fnv1("AppearanceModifierManagerComponent");
inline constexpr uint32_t kSpells = Fnv1("SpellManagerComponent");
inline constexpr uint32_t kExpressions = Fnv1("ExpressionPerformerComponent");
inline constexpr uint32_t kSeeded[] = {kInventory, kModifiers, kSpells, kExpressions};

/// The seeded kinds' component ids (each class's GetECType, vtable slot 4: `li r3,0xD` / `0xF` / `0x38` /
/// `0x9A`, TU1 0x82E2D5F0 / 0x8285A6A8 / 0x8286BF68 / 0x82326C80, disc 0x821F3C20 / 0x825961F0 / 0x82430A98 /
/// 0x823ECC40), in the order the hero entity holds them and the visit record writes them.
struct Kind {
  uint32_t id;
  uint32_t hash;
};
inline constexpr Kind kKinds[] = {{13u, kInventory}, {15u, kModifiers}, {56u, kSpells}, {154u, kExpressions}};

/// The hero a save keeps ({1,0}) and the body the co-op join builds for player two ({2,0}).
constexpr bool SavedHero(uint32_t id, uint32_t editor) { return id == 1u && editor == 0u; }
constexpr bool HeroTwo(uint32_t id, uint32_t editor) { return id == 2u && editor == 0u; }

/// Which build of the builder a seed is armed for, by the builder's flag (r14) and archive (r22): hero two's
/// creation at a join has neither (`li r6,0` / `li r5,0` 0x8238B8EC / 0x8238B8F0), hero one's build in a save
/// load has both (`li r5,1` 0x82367314, the save's reader as r5 0x8238CAEC).
enum class Build : uint8_t { kJoin, kLoad };
constexpr bool BuildTakes(Build build, uint32_t id, uint32_t editor, uint32_t flag, uint32_t archive) {
  return build == Build::kJoin ? HeroTwo(id, editor) && flag == 0u && archive == 0u
                               : SavedHero(id, editor) && flag == 1u && archive != 0u;
}

constexpr bool Seeded(uint32_t hash) {
  for (const uint32_t seeded : kSeeded) {
    if (seeded == hash) {
      return true;
    }
  }
  return false;
}

/// The save's hero elements in stream order, and how far the builder's reader has been armed into them.
struct Seed {
  std::vector<uint32_t> order;
  size_t cursor = 0;
  bool inventory = false;

  /// Whether the component of `hash` is read from the seed; advances past its element when it is.
  bool Arm(uint32_t hash) {
    if (!Seeded(hash) || (hash == kModifiers && !inventory)) {
      return false;
    }
    for (size_t at = cursor; at < order.size(); ++at) {
      if (order[at] == hash) {
        cursor = at + 1u;
        inventory = inventory || hash == kInventory;
        return true;
      }
    }
    return false;
  }

  /// How many of the seeded kinds the save holds.
  size_t Held() const {
    size_t held = 0;
    for (const uint32_t seeded : kSeeded) {
      for (const uint32_t hash : order) {
        if (hash == seeded) {
          ++held;
          break;
        }
      }
    }
    return held;
  }
};

}  // namespace refii::coopseed
