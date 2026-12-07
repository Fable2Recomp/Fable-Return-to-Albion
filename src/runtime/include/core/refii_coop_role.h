#pragma once

// THIS MACHINE'S CO-OP ROLE — one definition (Fable2/src/vfs/src/hooks/guest_tick_pump.cpp), asked
// by every hook. C linkage: the hooks payload and the vfs payload both import it.
//
// THE MANAGER IS THE GLOBAL, NOT THE GAME'S COPY. `g_XrnmNetContext` (0x83497490; disc 0x834972F8 by
// the address table) is the CNetworkManager. The game object's `+0x8C` (+140) is a counted COPY that
// `lhFrontEndGame_CreateInGameState` (TU1 `sub_82319928`, disc 0x823551A0) fills when it builds the
// in-game state (`lwz r27, g_XrnmNetContext` 0x823199B0; disc 0x82355228), from the front end's own
// paths only (`sub_82319BE8` ×3, `sub_82379628`, `Frontend_SetStartGameTarget`, `sub_825085D0`); a game
// built by another path keeps it empty until the pump's CoopRepairNetworkSlot fills it. A test of the
// copy can therefore answer "no session" on a real joiner; a test of the global cannot. The guest's own
// choosers read the copy (`sub_82265F90`: `lwz r11,0x8C(r11)` 0x82265FBC), which is why the repair
// exists; our predicates do not need it.
//
// Roles, as the guest's bytes state them on the manager: +0x34 in a session, +0x35 the host, +0x36 the
// joiner. Local co-op is the game's `+0x11C == 2` (the guest's IsLocalCoopGame, `sub_82340300`).

#include <cstdint>

/// The co-op manager (`g_XrnmNetContext`, else the game's copy), or 0.
extern "C" uint32_t RefiiCoopNetworkManager(uint8_t* base);

/// 1 when this machine is the online joiner: in a session (+0x34) as the client (+0x36).
extern "C" int32_t RefiiCoopIsJoiner(uint8_t* base);

/// 1 in a local co-op game (`game+0x11C == 2`).
extern "C" int32_t RefiiCoopIsLocalGame(uint8_t* base);
