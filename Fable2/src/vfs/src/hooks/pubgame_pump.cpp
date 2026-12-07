// refii — the guest's pub-game pump with the Scaleform module taken out.
//
// `sub_82467B08` runs once per guest render frame (called from `sub_82388380` at 0x82388654,
// just before Present) and drives states 2-8 of the manager at 0x834C20B8:
//
//   2  HeapCreate, the physical reserve (`sub_824674A8`), the sound emitter (`sub_829FD018`),
//      then `sub_82468378` creates the GFx module and loads `<name>\game.swf`   -> 3 (6 if +136)
//   3/4  Advance + Display the movie (`sub_82467AA8`)
//   5  movie EndSave (`game->vf+36`), Advance + Display                        -> 3
//   6  release game and module, free the emitter, HeapDestroy, free the reserve -> 9
//   7  movie EndGame (`game->vf+20(0)`)                                         -> 8
//   8  Advance + Display, re-send EndGame every 10 frames, wait for GameOver
//
// Godot plays the game, so the movie must never exist: left alone, the guest loads the real
// game.swf 30 frames after state 2 and runs it invisibly under Godot's board, reading the same
// pad, playing its own sounds and writing the profile. When the host has claimed the pub games
// this replaces 2-8 and keeps everything that is not the movie: the emitter the sounds play
// through, the state transitions, and the guest's own handlers for what the movie would have
// said. Each command below is one branch of the fscommand handler `sub_82EF2AC0`, calling the
// same function that branch calls, on the same thread.
//
// Unclaimed (standalone, or a host older than the claim), the original runs untouched.

#include <cstdint>
#include <cstring>
#include <string>

#include "vfs_hooks_private.h"
#include "core/guest_state.h"
#include "core/payload_bridge_fable2.h"
#include "hooks/ppc_externs.h"
#include "core/guest_build.h"

PPC_EXTERN_FUNC(__imp__rex_lhPubGameManager_RenderFrameUpdate);
PPC_EXTERN_FUNC(__imp__rex_lhPubGameManager_SetState);

namespace {

constexpr uint32_t kManagerCountdownOffset = 4u;   // frames left before the pump acts
constexpr uint32_t kManagerLoadingOffset = 24u;    // non-zero while `sub_82468378` runs
constexpr uint32_t kManagerStateOffset = 52u;
constexpr uint32_t kManagerEmitterOffset = 64u;
constexpr uint32_t kManagerProfileOffset = 124u;
constexpr uint32_t kManagerAbortOffset = 136u;     // byte; set by the GameFlow command's abort

constexpr refii::guest::Addr kSoundManagerGlobal{0x83496D9Cu};

constexpr refii::guest::Addr kSetState{0x82467E40u};          // (mgr, state) under mgr+68
constexpr refii::guest::Addr kCreateEmitter{0x829FD018u};     // (soundMgr, v1 position) -> emitter
constexpr refii::guest::Addr kFreeEmitter{0x829FD168u};       // (soundMgr, emitter, 1)
constexpr refii::guest::Addr kPlaySound{0x82467668u};         // (mgr, char* cue, f1, f2, f3)
constexpr refii::guest::Addr kSetSoundVolume{0x82467790u};    // (mgr, f1) — category 0, mgr+128
constexpr refii::guest::Addr kSetMusicVolume{0x824677D8u};    // (mgr, f1) — category 1, mgr+132
constexpr refii::guest::Addr kPauseSounds{0x82467820u};       // (mgr, bool) — the "PUB_GAMES" voices
constexpr refii::guest::Addr kProfileSetGold{0x82EE8640u};    // (profile, int64) +0x108, dirty +0x364
constexpr refii::guest::Addr kProfileSetDebt{0x82EE8810u};    // (profile, int64) +0x130
constexpr refii::guest::Addr kProfileSetRank{0x82EE86B0u};    // (profile, int64) +0x110
constexpr refii::guest::Addr kProfileAddPoints{0x82EE87A8u};  // (profile, index, int64) +0x118[index] +=
constexpr refii::guest::Addr kProfileName{0x82EE8538u};       // (profile) -> profile+8, UTF-16
constexpr refii::guest::Addr kProfileGold{0x82EE8630u};       // (profile) -> int64 +0x108
constexpr refii::guest::Addr kProfileRank{0x82EE86A0u};       // (profile) -> int64 +0x110
constexpr refii::guest::Addr kProfilePoints{0x82EE8770u};     // (profile, index < 3) -> int64 +0x118[index]
constexpr refii::guest::Addr kProfileDebt{0x82EE8800u};       // (profile) -> int64 +0x130
constexpr refii::guest::Addr kProfileHasItem{0x82EE88F0u};    // (profile, bit 0..63) -> +0x358 & (1 << bit) != 0

// Command kinds — HostBridge.PubGameCommand on the C# side.
constexpr uint32_t kCommandPlaySound = 1u;
constexpr uint32_t kCommandPauseSound = 2u;
constexpr uint32_t kCommandHoldings = 3u;
constexpr uint32_t kCommandPoints = 4u;
constexpr uint32_t kCommandRank = 5u;
constexpr uint32_t kCommandSoundVolume = 6u;
constexpr uint32_t kCommandMusicVolume = 7u;
constexpr uint32_t kCommandGameOver = 8u;

// Events — what the movie would have been told. HostBridge.PubGameEvent on the C# side.
constexpr uint32_t kEventRunning = 1u;      // 2 -> 3: the session is up
constexpr uint32_t kEventSaveEnded = 2u;    // state 5: `pubGame.EndSave`
constexpr uint32_t kEventSaveSkipped = 4u;  // holdings arrived outside state 3: no save follows
constexpr uint32_t kEventEndGame = 8u;      // state 7: `pubGame.EndGame`, the guest aborting

/// GameOver was handed to the guest this session; a save completing after it must not put the
/// session back to 3. The original has the same race between its render and game threads.
bool g_game_over = false;

uint32_t State(uint8_t* base, uint32_t manager) {
  return refii::vfs::LoadGuestU32(base, manager + kManagerStateOffset);
}

/// One guest call with the caller's registers restored afterwards.
template <typename Setup>
void Call(PPCContext& ctx, uint8_t* base, uint32_t address, Setup setup) {
  PPCFunc* function = refii::vfs::FindGuestFunction(address);
  if (function == nullptr) {
    return;
  }

  const PPCContext saved = ctx;
  setup(ctx);
  refii::vfs::SafeInvokeGuestCall(function, ctx, base);
  ctx = saved;
}

/// One guest call's r3, with the caller's registers restored afterwards. The profile's getters keep
/// their arguments in the frame they are handed (`stw r3,arg_14(r1)`, `std r11,back_chain(r1)`), so
/// they get one of their own a full frame under the live one, as PlaySound's callee does.
template <typename Setup>
uint64_t Ask(PPCContext& ctx, uint8_t* base, uint32_t address, Setup setup) {
  PPCFunc* function = refii::vfs::FindGuestFunction(address);
  if (function == nullptr) {
    return 0u;
  }

  const PPCContext saved = ctx;
  const uint32_t sp = static_cast<uint32_t>(ctx.r1.u64);
  const uint32_t frame = (sp - 1024u) & ~15u;
  refii::vfs::StoreGuestU32(base, frame, sp);
  ctx.r1.u64 = frame;
  setup(ctx);
  refii::vfs::SafeInvokeGuestCall(function, ctx, base);
  const uint64_t answer = ctx.r3.u64;
  ctx = saved;
  return answer;
}

void SetState(PPCContext& ctx, uint8_t* base, uint32_t manager, uint32_t state) {
  Call(ctx, base, kSetState, [&](PPCContext& c) {
    c.r3.u64 = manager;
    c.r4.u64 = state;
  });
}

void PlaySound(PPCContext& ctx, uint8_t* base, uint32_t manager, const char* cue,
               const double* numbers) {
  if (refii::vfs::LoadGuestU32(base, manager + kManagerEmitterOffset) == 0u) {
    return;
  }

  // The cue name goes on the guest's stack, well below the caller's frame: the callee's
  // register saves land below r1 before it moves it, so both the string and the new r1 sit a
  // full frame under the live one.
  const uint32_t sp = static_cast<uint32_t>(ctx.r1.u64);
  const uint32_t text = (sp - 1024u) & ~15u;
  const size_t length = std::strlen(cue);
  for (size_t i = 0; i <= length && i < 255; ++i) {
    refii::vfs::StoreGuestU8(base, text + static_cast<uint32_t>(i),
                             i < length ? static_cast<uint8_t>(cue[i]) : 0u);
  }
  refii::vfs::StoreGuestU8(base, text + 255u, 0u);

  const uint32_t frame = (text - 512u) & ~15u;
  refii::vfs::StoreGuestU32(base, frame, sp);

  Call(ctx, base, kPlaySound, [&](PPCContext& c) {
    c.r1.u64 = frame;
    c.r3.u64 = manager;
    c.r4.u64 = text;
    c.f1.f64 = numbers[0];
    c.f2.f64 = numbers[1];
    c.f3.f64 = numbers[2];
  });
}

/// Hands the queue to the guest's own handlers — the branches of `sub_82EF2AC0`.
void Drain(PPCContext& ctx, uint8_t* base, uint32_t manager, bool live) {
  uint32_t kind = 0;
  char text[256];
  double numbers[3];
  int64_t integers[2];
  while (refii_bridge_pubgame_take_command(&kind, text, sizeof(text), numbers, integers) != 0) {
    if (!live) {
      continue;
    }

    const uint32_t profile = refii::vfs::LoadGuestU32(base, manager + kManagerProfileOffset);
    const bool has_profile = profile >= 0x10000u && profile < 0xC0000000u;
    switch (kind) {
      case kCommandPlaySound:
        PlaySound(ctx, base, manager, text, numbers);
        break;

      case kCommandPauseSound:
        if (refii::vfs::LoadGuestU32(base, manager + kManagerEmitterOffset) != 0u) {
          Call(ctx, base, kPauseSounds, [&](PPCContext& c) {
            c.r3.u64 = manager;
            c.r4.u64 = integers[0] != 0 ? 1u : 0u;
          });
        }
        break;

      case kCommandHoldings:
        // `gold:G; debt:D` — both setters, then manager slot 0 (`sub_824675E0`), which from
        // state 3 invokes the movie's StartSave and moves to 4 so the tick saves. Godot's game
        // was told StartSave by the host when it sent this; say so when no save will follow.
        if (has_profile) {
          Call(ctx, base, kProfileSetGold, [&](PPCContext& c) {
            c.r3.u64 = profile;
            c.r4.s64 = integers[0];
          });
          Call(ctx, base, kProfileSetDebt, [&](PPCContext& c) {
            c.r3.u64 = profile;
            c.r4.s64 = integers[1];
          });
        }

        if (!g_game_over && State(base, manager) == 3u) {
          SetState(ctx, base, manager, 4u);
        } else {
          refii_bridge_pubgame_note_event(kEventSaveSkipped);
        }
        break;

      case kCommandPoints:
        // `points:N` — added into the per-game slot `game+80`, the settings' gameIndex.
        if (has_profile) {
          Call(ctx, base, kProfileAddPoints, [&](PPCContext& c) {
            c.r3.u64 = profile;
            c.r4.u64 = static_cast<uint32_t>(integers[1]);
            c.r5.s64 = integers[0];
          });
        }
        break;

      case kCommandRank:
        if (has_profile) {
          Call(ctx, base, kProfileSetRank, [&](PPCContext& c) {
            c.r3.u64 = profile;
            c.r4.s64 = integers[0];
          });
        }
        break;

      case kCommandSoundVolume:
      case kCommandMusicVolume:
        Call(ctx, base, kind == kCommandSoundVolume ? kSetSoundVolume : kSetMusicVolume,
             [&](PPCContext& c) {
               c.r3.u64 = manager;
               c.f1.f64 = numbers[0];
             });
        break;

      case kCommandGameOver:
        // `sub_82EF3B60` acts once; the manager's slot +12 is `sub_82467660` -> state 6.
        if (!g_game_over) {
          g_game_over = true;
          SetState(ctx, base, manager, 6u);
        }
        break;

      default:
        break;
    }
  }
}

}  // namespace

REX_EXTERN(rex_lhPubGameManager_RenderFrameUpdate) {
  REX_FUNC_PROLOGUE();

  if (refii_bridge_pubgame_claimed() == 0) {
    __imp__rex_lhPubGameManager_RenderFrameUpdate(ctx, base);
    return;
  }

  const uint32_t manager = ctx.r3.u32;

  // The same two gates as the original (0x82467B30, 0x82467B88): the countdown case 1 arms,
  // and the loading guard. The countdown is written by the tick under mgr+68 only on the way
  // into state 2, so reading it bare costs at most one frame.
  const uint32_t countdown = refii::vfs::LoadGuestU32(base, manager + kManagerCountdownOffset);
  if (countdown != 0u) {
    refii::vfs::StoreGuestU32(base, manager + kManagerCountdownOffset, countdown - 1u);
    return;
  }

  if (refii::vfs::LoadGuestU32(base, manager + kManagerLoadingOffset) != 0u) {
    return;
  }

  const uint32_t state = State(base, manager);
  switch (state) {
    case 2: {
      // Only the emitter: the heap, the physical reserve and the module exist for the movie.
      g_game_over = false;
      const uint32_t sound = refii::vfs::LoadGuestU32(base, kSoundManagerGlobal);
      if (sound != 0u) {
        PPCFunc* create = refii::vfs::FindGuestFunction(kCreateEmitter);
        if (create != nullptr) {
          const PPCContext saved = ctx;
          ctx.r3.u64 = sound;
          std::memset(&ctx.v1, 0, sizeof(ctx.v1));
          create(ctx, base);
          const uint32_t emitter = ctx.r3.u32;
          ctx = saved;
          refii::vfs::StoreGuestU32(base, manager + kManagerEmitterOffset, emitter);
        }
      }

      const bool aborted = refii::vfs::LoadGuestU8(base, manager + kManagerAbortOffset) != 0u;
      SetState(ctx, base, manager, aborted ? 6u : 3u);
      if (!aborted) {
        refii_bridge_pubgame_note_event(kEventRunning);
      }
      break;
    }

    case 3:
    case 4:
    case 8:
      Drain(ctx, base, manager, true);
      break;

    case 5:
      refii_bridge_pubgame_note_event(kEventSaveEnded);
      Drain(ctx, base, manager, true);
      if (State(base, manager) == 5u) {
        SetState(ctx, base, manager, g_game_over ? 6u : 3u);
      }
      break;

    case 6: {
      const uint32_t emitter = refii::vfs::LoadGuestU32(base, manager + kManagerEmitterOffset);
      const uint32_t sound = refii::vfs::LoadGuestU32(base, kSoundManagerGlobal);
      if (emitter != 0u && sound != 0u) {
        Call(ctx, base, kFreeEmitter, [&](PPCContext& c) {
          c.r3.u64 = sound;
          c.r4.u64 = emitter;
          c.r5.u64 = 1u;
        });
      }

      refii::vfs::StoreGuestU32(base, manager + kManagerEmitterOffset, 0u);
      SetState(ctx, base, manager, 9u);
      break;
    }

    case 7:
      // The guest is ending the session itself (a GameFlow command pushed over it). Godot's game
      // gets `pubGame.EndGame` and answers with GameOver like any other ending.
      refii_bridge_pubgame_note_event(kEventEndGame);
      Drain(ctx, base, manager, true);
      if (State(base, manager) == 7u) {
        SetState(ctx, base, manager, 8u);
      }
      break;

    default:
      // Outside a session: nothing a stale post could still mean.
      Drain(ctx, base, manager, false);
      break;
  }
}

namespace {

void Utf8(std::string& out, uint32_t unit) {
  if (unit < 0x80u) {
    out.push_back(static_cast<char>(unit));
  } else if (unit < 0x800u) {
    out.push_back(static_cast<char>(0xC0u | (unit >> 6)));
    out.push_back(static_cast<char>(0x80u | (unit & 0x3Fu)));
  } else {
    out.push_back(static_cast<char>(0xE0u | (unit >> 12)));
    out.push_back(static_cast<char>(0x80u | ((unit >> 6) & 0x3Fu)));
    out.push_back(static_cast<char>(0x80u | (unit & 0x3Fu)));
  }
}

/// The session as the manager states it after a SetState: its game and variation (the strings
/// StartPubGame stored at +8/+0xC), and from its profile (+124) what `sub_82EF18A0` hands the movie,
/// through the profile's own getters. Words: gold, debt (int64, high word first), then the 14 words of
/// RefiiHostGetPubGameProfile — rank, the three point slots, tournament items 0..31, pad (mgr+116),
/// sound and music volume bits (+128/+132), the session's starting gold and debt (+96/+100).
void StateSession(PPCContext& ctx, uint8_t* base, uint32_t manager) {
  const uint32_t profile = refii::vfs::LoadGuestU32(base, manager + kManagerProfileOffset);
  const bool has_profile = profile >= 0x10000u && profile < 0xC0000000u;
  uint32_t words[18] = {};
  std::string name;
  char language[3] = {};
  if (has_profile) {
    const auto one = [&](uint32_t address) {
      return Ask(ctx, base, address, [&](PPCContext& c) { c.r3.u64 = profile; });
    };
    const auto wide = [&](uint32_t* at, uint64_t value) {
      at[0] = static_cast<uint32_t>(value >> 32);
      at[1] = static_cast<uint32_t>(value);
    };
    wide(&words[0], one(kProfileGold));
    wide(&words[2], one(kProfileDebt));
    wide(&words[4], one(kProfileRank));
    for (uint32_t i = 0; i < 3u; ++i) {
      wide(&words[6 + (i * 2u)], Ask(ctx, base, kProfilePoints, [&](PPCContext& c) {
             c.r3.u64 = profile;
             c.r4.u64 = i;
           }));
    }
    for (uint32_t bit = 0; bit < 32u; ++bit) {
      const uint64_t has = Ask(ctx, base, kProfileHasItem, [&](PPCContext& c) {
        c.r3.u64 = profile;
        c.r4.u64 = bit;
      });
      if ((has & 0xFFu) != 0u) {
        words[12] |= 1u << bit;
      }
    }
    words[13] = refii::vfs::LoadGuestU32(base, manager + 116u);
    words[14] = refii::vfs::LoadGuestU32(base, manager + 128u);
    words[15] = refii::vfs::LoadGuestU32(base, manager + 132u);
    words[16] = refii::vfs::LoadGuestU32(base, manager + 96u);
    words[17] = refii::vfs::LoadGuestU32(base, manager + 100u);

    const uint32_t text = static_cast<uint32_t>(one(kProfileName));
    for (uint32_t i = 0; text != 0u && i < 64u; ++i) {
      const uint32_t unit = refii::vfs::LoadGuestU16(base, text + (i * 2u));
      if (unit == 0u) {
        break;
      }
      Utf8(name, unit);
    }
    language[0] = static_cast<char>(refii::vfs::LoadGuestU8(base, manager + 104u));
    language[1] = static_cast<char>(refii::vfs::LoadGuestU8(base, manager + 105u));
  }

  const std::string game = refii::vfs::ReadStatedLhBytes(base, manager + 8u);
  const std::string variation = refii::vfs::ReadStatedLhBytes(base, manager + 12u);
  refii_bridge_pubgame_stated_session(has_profile ? profile : 0u, game.c_str(), variation.c_str(), words,
                                      name.c_str(), language);
}

}  // namespace

// The manager's state (+0x34), stated by its one setter: `mr r30,r4` / `stw r30,0x34(r31)` under the
// lock at +0x44 (TU1 0x82467E58/0x82467E70, disc 0x825AB720/0x825AB738); the manager's constructor
// zeroes it (`dword_834C20EC = 0` at 0x824679A0). StartPubGame stores the game and variation and
// then calls it with 1.
REX_EXTERN(rex_lhPubGameManager_SetState) {
  REX_FUNC_PROLOGUE();
  const uint32_t manager = ctx.r3.u32;
  const uint32_t state = ctx.r4.u32;
  __imp__rex_lhPubGameManager_SetState(ctx, base);
  StateSession(ctx, base, manager);
  refii_bridge_pubgame_stated_state(state);
}
