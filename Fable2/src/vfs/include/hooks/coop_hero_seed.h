#pragma once

// The builder's seed (hooks/coop_hero_seed.cpp): the seeded components (core/coop_hero_seed_rule.h) read from an
// archive of the game's own bytes while the game builds a hero, for the visit record (hooks/visit_record.cpp).

#include <cstdint>
#include <string>
#include <vector>

#include <rex/ppc/context.h>

namespace refii::coopseed {

/// While player one's save loads: hero one's seeded components read from a visit record's archive
/// (core/visit_record_rule.h) instead of the save's elements. False when nothing was armed.
bool ArmLoad(const PPCContext& ctx, uint8_t* base, const std::vector<uint8_t>& archive, const std::string& save);
/// The load returned: the reader goes. The number of components read from the record.
uint32_t DisarmLoad(uint8_t* base);

/// Whether `entity` is the hero two the join built from save `save`'s own components this session (the seed read
/// at least the inventory), so its components are that hero's whole and may go home.
bool SeededFrom(uint32_t entity, const std::string& save);

}  // namespace refii::coopseed
