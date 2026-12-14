// refii — the mod take-out part of the widened entity serializer (hooks/entity_save_takeout.cpp; the
// contract and format: core/entity_save_takeout_rule.h).

#pragma once

#include "hooks/entity_save_wrap.h"

namespace refii::saves {

/// The part: registered by the sections' state when it is first used.
Part TakeOutPart();

/// The game's WritePackage is running (true at its entry, false at its return): the take-out's index
/// accessor answers the list without the mod items for the whole save, the Lua item persist included.
void SaveWindow(bool open);

/// A load or a New Game: the records kept for a mod that is off belong to the save left behind.
void ForgetKept();

}  // namespace refii::saves
