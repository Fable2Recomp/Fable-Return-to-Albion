// The hero's derived state, sampled on the guest's own thread; shared by the pump, the state
// file and the host bridge.

#ifndef REFII_VFS_CORE_HERO_DERIVED_H_
#define REFII_VFS_CORE_HERO_DERIVED_H_

#include <cstdint>

#include "core/payload_bridge_fable2.h"

namespace refii::vfs {


/// One completed quest for the logbook page. Row key is `index + 1000` into the list
/// `sub_82470220` rebuilds: sorted descending by GDB `DisplayPriority`, then filtered
/// order-preserving.
struct QuestEntry {
    /// GDB record hash from `quest+4`; name, description and DisplayPriority hang off it.
    uint32_t record = 0;

    /// `quest+36` and `quest+32`, signed ints, gated on `> 0` by the page.
    int32_t money = 0;
    int32_t renown = 0;

    /// Babel tag of the conclusion, LHString at `quest+0x50`; empty when none.
    char conclusion[64] = {};
};

/// The hero's derived state: accessor returns, not fields. Morality is `sub_8223D320`, renown
/// `sub_821C7D30`. Personality bands test at 0.375 and 0.625. `known` is false until sampled.
struct HeroDerived {
    bool known = false;

    /// Displayed morality and the range it is normalised against. No function returns the
    /// morality range: the guest's own morality page reads `c57+0x14/+0x18` raw (0x829B9224).
    float morality = 0.0f;
    float morality_min = 0.0f;
    float morality_max = 0.0f;

    /// Displayed purity, and its 0..1 position as `sub_824D6F90(c57)` answers it — the call the
    /// morality page makes for its purity slider (0x829B9240); 1.0 when the range is empty.
    float purity = 0.0f;
    float purity_fraction = 0.0f;

    /// Displayed renown: the field plus modifier 10, clamped at zero.
    int32_t renown = 0;

    /// The hero's title as the Babel tag the guest resolves; empty when unresolved.
    char title_tag[64] = {};

    /// The eleven attractiveness contributions in page order, then the slider's own position.
    ///
    /// `attractiveness_fraction` is 0..1 as `sub_829BA860` states it to the meter, not the sum
    /// of the eleven rows: the guest's sum also carries preference axes 0 and 2, which the page
    /// never displays, and the "BalancingAugmentations" GDB bonus. It clamps to [-100, 100] and
    /// scales by `(total + 100) * 0.0049999999` before the store, so the curve is already applied.
    static constexpr uint32_t kAttractivenessCount = 11;
    float attractiveness[kAttractivenessCount] = {};
    float attractiveness_fraction = 0.0f;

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

/// The completed-quest list, same contract; the store is fixed-size.
constexpr uint32_t kMaxCompletedQuests = 256;

inline void PublishQuests(const QuestEntry* entries, uint32_t count) {
  refii_bridge_publish_quests(entries, count);
}

uint32_t QuestSnapshot(QuestEntry* out, uint32_t capacity);

}  // namespace refii::vfs

#endif  // REFII_VFS_CORE_HERO_DERIVED_H_
