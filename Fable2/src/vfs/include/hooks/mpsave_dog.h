// refii — a visiting hero's dog goes home with them (hooks/mpsave_dog.cpp; the record and its rules:
// core/mpsave_dog_rule.h). Called from the save hooks (player_state_hooks.cpp).

#pragma once

#include <cstdint>

#include <rex/ppc/context.h>

namespace refii::mpsave {

/// Player two's hero package was written on the couch with their own hero: their dog as it stands now is merged
/// into the record in player two's store, before that store is written beside their save.
void DogHeroPackageWritten(uint8_t* base);
/// Player one's save was read (its store just read): a record it holds waits for player one's dog.
void DogSaveLoaded();
/// Player one's full package was written: a record already given is dropped before the store is written (the
/// game's file now holds the dog as it was given).
void DogPackageWritten();
/// The front end's New Game: nothing waits.
void DogNewGame();

}  // namespace refii::mpsave
