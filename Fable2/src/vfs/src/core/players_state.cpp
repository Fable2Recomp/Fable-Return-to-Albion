// refii — THE PLAYERS' HEROES, as the guest states them (core/players_state.h).
//
// The entity manager keeps the two heroes in its own weak-handle slots, filled by
// lhEntityManager_Add (TU1 0x82363BA0 / disc 0x8235F240, same 0x11C bytes): an entity already
// mapped by id is refused (`bl sub_82264488` / disc `sub_82264448`, `bne` to the return), else the
// word at entity+0x14 picks the slot — `lwz r11,0(r29)` / `cmplwi cr6,r11,1` .. `addi r3,r31,0x68`,
// `cmplwi cr6,r11,2` .. `addi r3,r31,0x70`, then the handle assign (`bl sub_824D1EC8` / disc
// `bl sub_82978470`). The hook states the entity here once the manager's own lookup answers it for
// that id. The manager's destructor (TU1 `sub_823634B8`) releases them,
// run when lhGameInit_CreateGameSystems deletes the old manager for the next one (`if (*a1)
// (**(*a1))(*a1, 1); *a1 = v12;`, TU1 after `sub_82363120` / disc after `sub_8235E7C0`), reached
// only from Game_InitDatabases, whose only caller is lhInGameState_Init.
//
// An entry ends when its entity leaves the world (lhEntity_Destroy, the only caller of the
// manager's removal: TU1 0x8238D9C4 `bl sub_82366088` / disc 0x82393194 `bl sub_82361728`, r3 the
// manager global) or the session's manager goes (lhInGameState_Shutdown / lhInGameState_Init).
//
// THE SLOT LEND. A scope that runs guest code for hero two stores hero two's holder into hero one's
// slot (refii_bridge_hero_slot_lend, core/coop_opinion.cpp). The lend never passes through Add, so
// hero one here stays the real hero one for every reader, on every thread, for the whole lend.

#include "core/players_state.h"

#include <atomic>
#include <cstring>

#include "core/guest_build.h"
#include "core/payload_bridge_fable2.h"

namespace {

std::atomic<uint32_t> g_heroes[2] = {0u, 0u};

bool Plausible(uint32_t at) { return at >= 0x10000u && at < 0xC0000000u; }

uint32_t Word(const uint8_t* base, uint32_t at) {
  uint32_t be = 0u;
  std::memcpy(&be, base + at, sizeof(be));
  return __builtin_bswap32(be);
}

}  // namespace

extern "C" void refii_bridge_players_added(uint32_t entity, uint32_t id) {
  if (entity != 0u && (id == 1u || id == 2u)) {
    g_heroes[id - 1u].store(entity, std::memory_order_release);
  }
}

extern "C" void refii_bridge_players_destroyed(uint32_t entity) {
  if (entity == 0u) {
    return;
  }
  for (std::atomic<uint32_t>& hero : g_heroes) {
    uint32_t expected = entity;
    hero.compare_exchange_strong(expected, 0u, std::memory_order_acq_rel);
  }
}

extern "C" void refii_bridge_players_session_ended(void) {
  for (std::atomic<uint32_t>& hero : g_heroes) {
    hero.store(0u, std::memory_order_release);
  }
}

extern "C" uint32_t refii_bridge_player_hero(int32_t player) {
  return player == 1 || player == 2 ? g_heroes[player - 1].load(std::memory_order_acquire) : 0u;
}

/// The guest's local-player rule, GetLocalPlayer (TU1 `sub_821C7CE0` / disc `sub_821C7D38`):
/// `lwz r11,0x8C(r10)` / `lbz r9,0x34(r11)` / `lbz r11,0x35(r11)` — key 1 when both bytes are set
/// (a host, and alone), else 2 — then the player map's lookup for that key. The net context is read
/// from g_XrnmNetContext first: a title-joined client has the game's copy at +0x8C empty. Local
/// co-op with player two owning the menus (refii_bridge_menu_owner_two, partner mode game+0x11C 2)
/// answers key 2. Outside a session (+0x34 and +0x36 not both set) the other hero answers when the
/// key's has none: alone there is one hero; in a session it would be the other player's.
extern "C" uint32_t refii_bridge_local_hero(const uint8_t* base, uint32_t* key) {
  if (key != nullptr) {
    *key = 0u;
  }
  if (base == nullptr) {
    return 0u;
  }
  const uint32_t root = Word(base, refii::guest::Address(0x83496AB8u));
  const uint32_t game = Plausible(root) ? Word(base, root + 12u) : 0u;
  if (!Plausible(game)) {
    return 0u;
  }
  uint32_t net = Word(base, refii::guest::Address(0x83497490u));
  if (!Plausible(net)) {
    net = Word(base, game + 0x8Cu);
  }
  if (!Plausible(net)) {
    return 0u;
  }
  const bool menus_for_two = refii_bridge_menu_owner_two() != 0 && Word(base, game + 0x11Cu) == 2u;
  const bool host = base[net + 0x34u] != 0u && base[net + 0x35u] != 0u;
  const bool in_session = base[net + 0x34u] != 0u && base[net + 0x36u] != 0u;
  const uint32_t wanted = menus_for_two || !host ? 2u : 1u;
  if (key != nullptr) {
    *key = wanted;
  }
  uint32_t hero = refii_bridge_player_hero(static_cast<int32_t>(wanted));
  if (hero == 0u && !in_session) {
    hero = refii_bridge_player_hero(wanted == 1u ? 2 : 1);
  }
  return hero;
}
