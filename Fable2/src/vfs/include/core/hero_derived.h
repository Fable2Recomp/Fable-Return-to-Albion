// The hero's derived state, sampled on the guest's own thread; shared by the pump, the state
// file and the host bridge.

#ifndef REFII_VFS_CORE_HERO_DERIVED_H_
#define REFII_VFS_CORE_HERO_DERIVED_H_

#include <cstdint>

#include "core/payload_bridge_fable2.h"

namespace refii::vfs {


/// The hero's derived state the pump samples on the guest's own thread. `known` is false until sampled.
/// The morality, purity, title text and attractiveness pages are stated by the logbook pages' own Shows
/// (gui_screen_stub_logbook.cpp), not here.
struct HeroDerived {
    bool known = false;

    /// Displayed renown, as `lhHeroStats_GetRenown` answers it: the field plus modifier 10, clamped at zero.
    int32_t renown = 0;

    /// The worn title's GDB record hash as the guest last stored it for this hero's stats component (the
    /// setter, the stats' load or its constructor; core/title_record_state.cpp); 0 when none was stated.
    uint32_t title_record = 0;

    /// The dog, when one exists: `dog_known` gates the whole page. The local player's: hero
    /// one's, or on a joiner player two's own.
    bool dog_known = false;
    uint32_t dog_entity = 0;

    /// Levels 1..5, int32 not float: the constructor stores `1` with `stw` (`0x82808130`) and
    /// `sub_829D75F0` uses combat as a one-based index into a five-float table.
    int32_t dog_combat = 0;
    int32_t dog_searching = 0;
    int32_t dog_state = 0;
    char dog_name[64] = {};

    /// The Babel key the guest resolves when no custom name is set: `c20+48`, 0xD1E14CE2 ('Dog')
    /// on an unnamed dog. `dog_name` carries the custom LHString at `c20+52` when it has a length.
    uint32_t dog_name_key = 0;

    /// The dog's definition (entity+0x1C): its breed, `CreatureDogHero` or one of the three
    /// breed defs `OnCarriedActionUseBase:ApplyDogChange` swaps in.
    uint32_t dog_definition = 0;

    /// GDB record ids of learned tricks, not name hashes: `sub_8219C5E8` maps `FNV1(name)`
    /// through a hash -> record-id table before storing.
    uint32_t dog_trick_ids[32] = {};
    uint32_t dog_trick_count = 0;

    /// Hero-side spell damage multiplier indexed by level 1..5; slot 0 unused.
    float spell_damage[6] = {};
};

/// Published by the pump on the guest thread; read by the host bridge on Godot's.
inline void PublishHeroDerived(const HeroDerived& sampled) {
  refii_bridge_publish_hero_derived(&sampled);
}

inline HeroDerived HeroDerivedSnapshot() {
  HeroDerived out;
  refii_bridge_hero_derived_snapshot(&out);
  return out;
}

}  // namespace refii::vfs

#endif  // REFII_VFS_CORE_HERO_DERIVED_H_
