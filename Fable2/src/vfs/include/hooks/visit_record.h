#pragma once

// A visiting hero's personal state, home (hooks/visit_record.cpp; the record: core/visit_record_rule.h).

#include <cstdint>
#include <string>
#include <vector>

#include <rex/ppc/context.h>

namespace refii::mpsave {

/// The visit record waiting in `player`'s store when it was taken against `mainsave` (that save's mainsave.bin as
/// it is now): its archive, else empty.
std::vector<uint8_t> WaitingVisit(int32_t player, const std::vector<uint8_t>& mainsave);

/// The game wrote player two's hero package into `save` (couch co-op, or an online joiner's own hero into its own
/// save): hero two's seeded components go beside it.
void VisitHeroPackageWritten(PPCContext& ctx, uint8_t* base, const std::string& save);
/// Player one's save `save` is about to be read (its store just read).
void VisitSaveLoading(PPCContext& ctx, uint8_t* base, const std::string& save, bool fail_quest);
/// That load returned (`loaded`: the game's result).
void VisitSaveLoaded(uint8_t* base, bool loaded);
/// The game wrote player one's full package.
void VisitPackageWritten();
/// The front end's New Game.
void VisitNewGame();

}  // namespace refii::mpsave
