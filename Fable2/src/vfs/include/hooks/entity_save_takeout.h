// refii — the mod take-out part of the widened entity serializer (hooks/entity_save_takeout.cpp; the
// contract and format: core/entity_save_takeout_rule.h).

#pragma once

#include <cstdint>

#include "hooks/entity_save_wrap.h"

namespace refii::saves {

/// The part: registered by the sections' state when it is first used.
Part TakeOutPart();

/// The carried part (MODC): the mod weapons an entity carried in its held-items slots, registered after the
/// take-out (its give-back reads what the take-out gave); player one's hero's are put back on it when the
/// level activation TU1 0x823640E0 / disc 0x8235F780 returns.
Part CarriedPart();

/// The game's WritePackage is running (true at its entry, false at its return): the take-out's index
/// accessor answers the list without the mod items for the whole save, the Lua item persist included.
void SaveWindow(bool open);

/// A load or a New Game: the records kept for a mod that is off, and the carried weapons not yet put back,
/// belong to the save left behind.
void ForgetKept();

/// Godot states at least one mod record (the count key `refii.mod_records` is 1 or more). False in a
/// session with no mod record, so a caller skips every per-record question.
bool ModRecordsStated();

/// `record` is a mod record: its key `refii.mod_record.<8 hex>` is stated 0.5 or more (1 a mounted mod's,
/// 0.5 a dropped mod's). Answers false at once when ModRecordsStated() is false.
bool IsStatedModRecord(uint32_t record);

}  // namespace refii::saves
