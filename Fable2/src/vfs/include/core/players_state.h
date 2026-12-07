// refii — THE PLAYERS' HEROES, as the guest states them: one answer for every reader on every
// thread (the payload's hooks and mods, the tick pump, the host bridge on Godot's thread). State in
// refii_vfs (src/core/players_state.cpp); fed by the payload's hooks (vfs/src/hooks/mod_events.cpp).

#pragma once

#include <cstdint>

#ifdef __cplusplus
extern "C" {
#endif

/// lhEntityManager_Add (TU1 0x82363BA0 / disc 0x8235F240) took `entity` and stored it in the
/// manager's slot for player `id` (1 or 2, the entity's word at +0x14). Guest thread.
void refii_bridge_players_added(uint32_t entity, uint32_t id);

/// lhEntity_Destroy (TU1 0x8238D828 / disc 0x82392FF8) ran for `entity`. Guest thread.
void refii_bridge_players_destroyed(uint32_t entity);

/// The game session's entity manager is going (lhInGameState_Shutdown) or being replaced
/// (lhInGameState_Init). Guest thread.
void refii_bridge_players_session_ended(void);

/// Player `player`'s hero entity (1 or 2), or 0. Any thread.
uint32_t refii_bridge_player_hero(int32_t player);

/// The local player's hero entity, or 0; `key`, when not null, takes the player it answered for (1
/// or 2; 0 when there is no game). Any thread.
uint32_t refii_bridge_local_hero(const uint8_t* base, uint32_t* key);

#ifdef __cplusplus
}
#endif
