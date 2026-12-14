// THE CUTSCENE MOVIE PLAYER'S START, as the guest calls it: `sub_823C0D90(player, name, gendered,
// localised, sound)` (TU1; disc 0x824F74B0), r3 the player (`lhScriptTimerSingleton_GetInstance`), r4 the
// name's CCharString, r5..r7 three bytes. Its callers are the five `GUI.Play*MovieInternal` thunks
// (0x82306548, 0x82306588, 0x823065C8, 0x82306608, 0x82306648), the inbound game packet that mirrors a
// partner's movie (0x82331240) and ONE call that no Lua native states: the wedding, `sub_826B3778` at
// 0x826B40BC / disc `sub_82598A10` at 0x82599354 — `"Marriage.bik"`, gendered 0, localised 1, sound 1,
// made under the open real-estate screen (GitHub #69).
//
// What the call does with the name: localised, the root is the language's mounted `videos` package
// (`sub_82383BB8("videos", &root)` 0x823C0E40 → XLip's `sub_82BF4048`; no package → return 0), else
// `GAME:\` + the videos folder; root + name is stored at player+8 (0x823C0EDC) and tested with
// `GetFileAttributesA` (`sub_82B42340` 0x823C0F00); a missing file is retried lower-cased with
// `game:\data\` rewritten to `epi:\` (0x823C0FC8), and a second miss returns 0. On 1 the player is in
// state 1: its game update `sub_822A9D60` waits for the GUI mode count `**(G+68)` to reach 0
// (0x822A9F84..0x822A9FA4) before it pushes its game-flow command and state 2, and the render update
// `sub_823C1658` then opens Bink on the path at player+8 (0x823C19D8) — the open the host plays from
// (rex_lhBinkPlayer_Open, boot_lifecycle.cpp). When the movie ends (state 4), a path holding "Marriage"
// raises tutorial 65 (`lhTutorials_Display`, 0x822A9EA0..0x822A9F14).
//
// The call is passed through whole; its arguments, its answer and the path it settled on are logged, so
// a movie that never reaches a Bink open says here whether the guest started one.
#include <cstdint>
#include <string>

#include <rex/logging.h>

#include "core/guest_state.h"
#include "core/payload_bridge.h"
#include "hooks/ppc_externs.h"
#include "vfs_hooks_private.h"

PPC_EXTERN_FUNC(__imp__rex_lhCutsceneMoviePlayer_StartMovie);
PPC_EXTERN_FUNC(__imp__rex_lhCutsceneMoviePlayer_Stop);
PPC_EXTERN_FUNC(__imp__rex_lhCutsceneMoviePlayer_CaptionPlace);

namespace refii::vfs {
std::string ReadStatedWideLhString(uint8_t* base, uint32_t handle);
}  // namespace refii::vfs

namespace {
/// Whether the render update now running placed a caption (rex_lhCutsceneMoviePlayer_CaptionPlace).
bool g_caption_placed = false;
}  // namespace

REX_EXTERN(rex_lhCutsceneMoviePlayer_StartMovie) {
  REX_FUNC_PROLOGUE();
  const uint32_t player = ctx.r3.u32;
  const std::string name = refii::vfs::ReadGuestLhString(base, ctx.r4.u32);
  const uint32_t gendered = ctx.r5.u32 & 0xFFu;
  const uint32_t localised = ctx.r6.u32 & 0xFFu;
  const uint32_t sound = ctx.r7.u32 & 0xFFu;
  __imp__rex_lhCutsceneMoviePlayer_StartMovie(ctx, base);
  REXLOG_INFO("Refii cutscene movie: StartMovie('{}', gendered {}, localised {}, sound {}) answered {} — path '{}'",
              name, gendered, localised, sound, ctx.r3.u32 & 0xFFu,
              player >= 0x10000u ? refii::vfs::ReadGuestLhString(base, player + 8u) : std::string());
}

// THE CUTSCENE MOVIE PLAYER'S STOP, sub_823C15A8(player) (disc sub_824F7BF0): with the player's state
// (player+0x2C, `lwz r30,0x2C(r31)` 0x823C15D8; disc 0x824F7C20) at 3 it restores the game's input and
// sets 4 (`li r4,4; bl lhCutsceneMoviePlayer_SetState` 0x823C1634..0x823C163C), the guest ending its
// movie before the last frame. The render update's own way to 4 is the Bink done byte
// (`lwz r11,0x28(r31); lbz r10,0xDD(r11)` 0x823C18CC..0x823C18E4; disc 0x824F7F14..0x824F7F18), on
// the Bink object at player+0x28 (the open's r3, `lwz r3,0x28(r31)` 0x823C19B4). The stop's callers:
// the START listener sub_82312220 (a type 15 record of button 5 while game mode 10 is on top, then the
// stop at 0x82312370; disc sub_8233C7B8 0x8233C908), lhNetManager_ProcessInboundGamePacket (0x82331418;
// disc 0x82313DF0) and the movie mode's exit CGameModePlayBinkMovie_vf8 (0x823C2A30; disc 0x824F9078).
// This player has no skip byte (owner 1, bink_frame_state.cpp), so the stop is stated when it acts and
// the host's copy ends with the guest's. The caller is logged.
REX_EXTERN(rex_lhCutsceneMoviePlayer_Stop) {
  REX_FUNC_PROLOGUE();
  const uint32_t player = ctx.r3.u32;
  const uint32_t caller = static_cast<uint32_t>(ctx.lr);
  const bool playing = player >= 0x10000u && refii::vfs::LoadGuestU32(base, player + 0x2Cu) == 3u;
  const uint32_t bink = playing ? refii::vfs::LoadGuestU32(base, player + 0x28u) : 0u;
  __imp__rex_lhCutsceneMoviePlayer_Stop(ctx, base);
  if (playing) {
    REXLOG_INFO("Refii cutscene movie: the player 0x{:08X} stopped its movie (bink 0x{:08X}) from 0x{:08X}",
                player, bink, caller);
    refii_bridge_movie_stopped(bink);
  }
}

// THE STORY MOVIES' CAPTIONS. StartMovie's caption setup `sub_823C1F90` (TU1; called at 0x823C13FC)
// queues timed text lines for the fresco movies by name ("marriage", "newbeginnings", "historyalbion",
// "childbirth", "herospire", …: `sub_823C14B8(player, "TEXT_QUEST_QC000_FRESCO_…")`, each line the text
// manager's string). In state 3 the render update draws the queue's front line every frame
// (`lhCutsceneMoviePlayer_RenderUpdate` 0x823C1658, while the count player+104 is nonzero) and pops it
// when its share of the movie's length has run (`sub_823C2A48` 0x823C1808). The line is placed by
// `sub_823C1EC0(out, player, line)` (TU1 `bl` 0x823C1874; disc `sub_824F8508`, `bl` 0x824F7EBC), r5 the
// front entry's wide string (entry+8, `addi r5,r11,8` 0x823C1848), and handed to the text draw
// (`bl sub_82B67B10` 0x823C1894). That placement is the caption stated: the line it is called with is
// the one the 360 draws this frame; a render update that places none draws none.
REX_EXTERN(rex_lhCutsceneMoviePlayer_CaptionPlace) {
  REX_FUNC_PROLOGUE();
  const uint32_t line = ctx.r5.u32;
  __imp__rex_lhCutsceneMoviePlayer_CaptionPlace(ctx, base);
  g_caption_placed = true;
  refii_bridge_movie_caption(refii::vfs::ReadStatedWideLhString(base, line).c_str());
}

REX_EXTERN(rex_lhCutsceneMoviePlayer_RenderUpdate) {
  REX_FUNC_PROLOGUE();
  g_caption_placed = false;
  __imp__rex_lhCutsceneMoviePlayer_RenderUpdate(ctx, base);
  if (!g_caption_placed) {
    refii_bridge_movie_caption("");
  }
}
