// refii — A MOD RECORD IS NOT HANDED TO A SYSTEM THE GAME'S OWN SAVE WRITES (hooks/mod_record_refusal.cpp).
//
// A mod record is one Godot states as `refii.mod_record.<8 hex>` (core/entity_save_takeout_rule.h RecordKey,
// Engine_ModRecordStatement.cs). The game's save would write such a record into mainsave.bin, where a stock
// game or Xenia finds no record for it, so the call that would hand it over is refused: the guest's own
// function is not run, and the mod author is told once per record and call through the mod error channel.

#pragma once

#include <cstdint>

namespace refii::saves {

/// True when `record` is a mod record: the caller then does not run the game's call. `what` names the
/// system for the mod author ("a saving entity", "a title", ...). Logged once per (record, what).
bool RefuseModRecord(uint32_t record, const char* what);

}  // namespace refii::saves
