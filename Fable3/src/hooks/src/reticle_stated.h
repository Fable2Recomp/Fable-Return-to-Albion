// refii - Fable 3's aim reticules as their setters stated them (reticle_hooks.cpp).

#pragma once

namespace refii::fable3 {

/// Whether player `player`'s (0 one, 1 two) ranged-aim record (HUD reticule record 1) was left active
/// and locked (+0x20 mode not 0) by its setter sub_828AFD90 / disc sub_82853668, the record's store
/// `stb r30,0(r31)` 0x828AFE40 / disc 0x82853718. False until the setter first writes it.
bool RangedAimLocked(int player);

}  // namespace refii::fable3
