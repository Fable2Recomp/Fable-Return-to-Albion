// refii - Fable 3's Bink players, stated into the shared movie state (core/movie_state.h) so
// Godot plays each movie natively, as it does Fable 2's.
//
// ONE PLAYER CLASS, THREE OWNERS. Every Fable 3 movie is a 256-byte Bink object B (vtable
// off_820E54D4) opened by sub_82C71B68(B, source, audio, poolAlloc), drawn in the rect
// sub_82C71E78 states and closed by sub_82C71CF8 (the only caller of BinkClose). The owners are
// the startup logo player (B = P+12 of a 276-byte player built by sub_8230FDB0, opened from a
// word-swapped .bik the guest has loaded), the script movie manager (opened by path from
// sub_82362A60 after a Lua PlayMovie*) and PRIMITIVE_INSTANCE_MOVIE (opened by name, silent).
//
// B, as these hooks read it (all from the Fable 3 TU3 IDB):
//   B+32  HBINK         (stw r3,0x20(r31) at 0x82C71BAC)
//   B+245 DONE          (stb r25,0xF5(r28) at 0x82C72A1C, when FrameNum == Frames); read by the
//                       startup player (P+257, 0x82310010) and the movie manager (disc 0x8235CC70)
//   B+246 audio         (the opener's 3rd argument, stb r5,0xF6(r3) at 0x82C71B7C): volumes
//                       0x8000 for all six tracks when set, 0 when clear (0x82C71C70..0x82C71CBC)
// and the startup player's SKIP at P+272, set only by the Startup's input (below); the player's
// holder tears it down on it (`lbz r11,0x110(r11)` 0x8231001C; disc 0x8230B35C).
//
// THE SCRIPT MOVIE MANAGER M (sub_82183430; disc sub_82183510) holds its B at M+0x2C and its state
// at M+0x30, under the lock at M+0x34. A Lua PlayMovie* request (sub_823623A8) sets 1; its game
// update (sub_821A0A08) pushes the movie game mode and sets 2; the render step (sub_82362A60) opens B
// and sets 3, and while 3 it decodes and sets 4 when B's DONE byte is set (0x82362D40..0x82362D54;
// disc 0x8235CC6C..0x8235CC84); in 4 the game update pops the movie mode (sub_8242BDF8(…, 10) at
// 0x821A0BAC) and sets 5 (0x821A0C74), and the render step releases B. The scripts wait on the
// state (GUI.IsMoviePlaying, sub_823631C8: 1, 2 or 3). The ONLY other way to 4 is the manager's stop
// below (every write of 4: 0x82362944 and the render step's 0x82363168).

#include <cstdint>
#include <cstring>

#include <rex/logging.h>
#include <rex/ppc.h>

#include "core/payload_bridge.h"

REX_EXTERN(__imp__rex_BinkPlayer_Open);
REX_EXTERN(__imp__rex_BinkPlayer_Close);
REX_EXTERN(__imp__rex_BinkPlayer_SetDestRect);
REX_EXTERN(__imp__rex_BinkPlayer_Draw);
REX_EXTERN(__imp__rex_MovieManager_Stop);

namespace {

constexpr uint32_t kDone = 245u;

/// The startup player's Bink object: B = P+12 (`addi r29,r3,0xC` 0x8230FDF0; disc 0x8230B130).
constexpr uint32_t kStartupPlayerBink = 12u;

/// The script movie manager's B and state (`lwz r11,0x2C(r29)` 0x82362D40, `lwz r30,0x30(r31)`
/// 0x82362918; disc 0x8235CC6C, 0x8235C948), and the state its stop acts on.
constexpr uint32_t kManagerPlayer = 0x2Cu;
constexpr uint32_t kManagerState = 0x30u;
constexpr int32_t kManagerPlaying = 3;

/// The tracks every open selects: BinkSetSoundTrack(6, {0,1,2,3,4,5}) at 0x82C71B90, before
/// BinkOpen, unconditionally.
constexpr uint32_t kTrackIds[6] = {0u, 1u, 2u, 3u, 4u, 5u};

int32_t LoadGuestI32(const uint8_t* base, uint32_t address) {
  uint32_t value = 0;
  std::memcpy(&value, base + address, sizeof(value));
  return static_cast<int32_t>(__builtin_bswap32(value));
}

}  // namespace

// THE OPEN: the source, the sound, and the player live once the open succeeds.
//
// THE HOST PLAYS THE SOUND, from the same decode that produces the picture. The guest's audio
// argument is stated and then passed on as 0, which zeroes all six of the guest's own track
// volumes: without it the movie is heard twice, the guest's copy on its own decode's timing.
// The source is read BEFORE the call, which is free to clobber the argument registers.
REX_EXTERN(rex_BinkPlayer_Open) {
  const uint32_t player = ctx.r3.u32;

  refii_bridge_movie_sound(player, ctx.r5.u32 & 0xFFu, kTrackIds, 6u);
  ctx.r5.u64 = 0;
  refii_bridge_movie_requested(base, ctx.r4.u32);

  __imp__rex_BinkPlayer_Open(ctx, base);

  // 1 on success (li r3,1 at 0x82C71CE4), 0 when BinkOpen returned no handle.
  if (player != 0 && ctx.r3.u32 != 0) {
    refii_bridge_movie_open(player);
  }
}

// THE CLOSE EVERY PLAYER DIES THROUGH: retired FIRST, so the host stops reading through B before
// the owner frees it.
REX_EXTERN(rex_BinkPlayer_Close) {
  refii_bridge_movie_closed(ctx.r3.u32);
  __imp__rex_BinkPlayer_Close(ctx, base);
}

// THE RECT, as the guest states it: r4 points at four int32 — left, top, right, bottom — which
// the setter converts to floats at B+188..B+200. Every owner states one right after its open.
REX_EXTERN(rex_BinkPlayer_SetDestRect) {
  const uint32_t player = ctx.r3.u32;
  const uint32_t rect = ctx.r4.u32;
  __imp__rex_BinkPlayer_SetDestRect(ctx, base);

  if (player == 0 || rect == 0) {
    return;
  }

  refii_bridge_movie_rect(player, LoadGuestI32(base, rect), LoadGuestI32(base, rect + 4u),
                          LoadGuestI32(base, rect + 8u), LoadGuestI32(base, rect + 12u));
}

// THE PER-FRAME DECODE, sub_82C71F58(B) (disc sub_82C3D618; `mr r28,r3` 0x82C71F74 / 0x82C3D634),
// sets B's DONE byte on its own last frame (`lwz r11,0xC(r3)` FrameNum, `lwz r10,8(r3)` Frames,
// `cmplw`, `stb r25,0xF5(r28)` with r25 = 1: 0x82C72A04..0x82C72A1C; disc 0x82C3E0C4..0x82C3E0DC).
// Both owners decode before they test that byte in the same step: the startup holder sub_8230FF90
// (`bl` 0x8230FFE8, `lbz r10,0x101(r11)` 0x82310010 = B+245; disc sub_8230B2D0 0x8230B328, 0x8230B350)
// and the manager's render step sub_82362A60 (`bl` 0x82362B54, `lbz r10,0xF5(r11)` 0x82362D44; disc
// sub_8235CA30 0x8235CB30). When the host has ended its copy of B, the decode ends B the same way.
REX_EXTERN(rex_BinkPlayer_Draw) {
  const uint32_t player = ctx.r3.u32;
  __imp__rex_BinkPlayer_Draw(ctx, base);
  if (refii_bridge_movie_host_finished(player) != 0) {
    base[player + kDone] = 1u;
  }
}

// THE LOGO SKIP: the Startup's input sub_82319AB8(S, record) (disc sub_82313128) on a PRESS
// (`cmpwi r11,0xD`) once the logo has played past its threshold (`lfs f0,8(r11)`, `lfs f13,4(r11)`,
// `fcmpu`, `ble`) sets the startup player's skip byte, `li r10,1` / `stb r10,0x110(r11)` at
// 0x82319AFC / 0x82319B00 (disc 0x8231316C / 0x82313170), r11 = P = *(*(*(S+0x40)+0x18)+4)
// (`lwz r11,0x40(r3)`, `lwz r10,0x18(r11)`, `lwz r11,4(r10)` 0x82319AD8..0x82319AE0; the holder its
// update is handed, `lwz r3,0x18(r9)` 0x823195E8, `lwz r31,4(r3)` 0x8230FF9C). Runs before the store.
void RefiiF3StartupMovieSkipped(PPCRegister& r11) {
  refii_bridge_movie_stopped(r11.u32 + kStartupPlayerBink);
}

// rex_ExpandBink lives in src/payload/src/core/d3d_no_gpu.cpp.
// THE SCRIPT MOVIE MANAGER'S STOP, sub_823628E8(M) (disc sub_8235C918): state 3 -> 4
// (`addi r11,r30,-3; cntlzw` 0x82362928, `li r4,4; bl sub_82363258` 0x8236293C..0x82362944; disc
// 0x8235C958..0x8235C974), the guest ending its movie before the last frame. Its callers: the START
// listener sub_8234DE60 (a type 13 record of button 5 while GUI.IsMoviePlaying, M+0x5C skippable and
// the game not a live client, 0x8234DE80..0x8234DF48; disc sub_823468C0, M+0x5D, 0x823468E0..0x823469A0),
// the movie game mode's exit CGameModePlayBinkMovie_vf8 (0x82363D78; disc sub_8235DC40), which the mode
// stack's pop calls on the mode it removes (disc sub_8240E820 0x8240E8C4), the manager's callback
// sub_82364100 (disc sub_8235E068) and sub_8234D188 (disc sub_82345E00 0x82345F94, quitting without a
// save). Stated when it acts — the state was 3 — so the host's copy ends with the guest's. The caller
// is logged: it names which of them ended the movie.
REX_EXTERN(rex_MovieManager_Stop) {
  const uint32_t manager = ctx.r3.u32;
  const uint32_t caller = static_cast<uint32_t>(ctx.lr);
  const bool playing = manager != 0 && LoadGuestI32(base, manager + kManagerState) == kManagerPlaying;
  const uint32_t player = playing ? static_cast<uint32_t>(LoadGuestI32(base, manager + kManagerPlayer)) : 0u;

  __imp__rex_MovieManager_Stop(ctx, base);

  if (playing) {
    REXLOG_INFO("Refii movie manager 0x{:08X} stopped its movie (player 0x{:08X}) from 0x{:08X}",
                manager, player, caller);
    refii_bridge_movie_stopped(player);
  }
}
