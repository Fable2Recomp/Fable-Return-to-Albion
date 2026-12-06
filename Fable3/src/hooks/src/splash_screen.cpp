// refii - Fable 3's "Press START" splash, stated to the host so Godot draws it.
//
// The splash F (vtable 0x82096D6C, built by the Startup state S: its holder H = *(S+0x48), F =
// *(H+4), H+8 F's lock) is a set of the 3D engine's render elements whose art, rects, strings and
// timings are all constants in the binary; what changes is F's state, F+0x288, and that is what
// this states. Godot draws the screen (Titles/Fable3/Fable3Splash.cs) from the same constants.
//
// THE STATE'S WRITERS (every `stw ..,0x288(..)` on F in the image):
//   0  the constructor sub_825321D8 (0x825322B8)
//   1  the build disc sub_82359F60, from F's update, the frame the build completes (disc 0x8235AA04)
//   2  F's update, 0.5 s after 1 (disc 0x82359978); and the Startup's back-to-the-prompt
//      sub_82534560(H) (0x82534594), from disc sub_82312B80 at disc 0x82312E60 when sub_82318D30 refuses
//   3  START accepted: the Startup's input handler disc sub_82313128(S, event) (vtable slot at
//      0x8207AF24) stores it at disc 0x823134B8 and stamps F+0x290 (disc 0x823134E0)
//   4  the Startup's go-on sub_82534500(H) (0x82534534), from disc sub_82312B80 at disc 0x82312E58
//   5  F's update, when the 4 timer at F+0x290 runs out (disc 0x82359B64)
// and F+0x265 "closed": F's update sets it beside the teardown sub_82532A88 (0x82532A30) once the
// Startup's close sub_82534198(H) has set F+0x264 (0x825341CC).
//
// THE STATEMENTS. 2 (back to the prompt), 3 and 4 are the Startup's calls, stated at them: the
// setters by the value each stores, the input handler when F+0x288 became 3 across it. 0 -> 1 ->
// 2, 4 -> 5 and "closed" have no source but F's own build, timers and teardown inside its update
// sub_825324F8(F, ...) (called from the 3D Engine frame sub_822E1978 at disc 0x822E2220 with r3 = F),
// so they are stated as that update returns. The layout's two inputs are the guest's own globals:
// XVIDEO_MODE.fIsWideScreen at 0x8334FB48 (filled by XGetVideoMode at 0x82D7C918) and the
// back-buffer width at 0x835A78B0 (0x82D7C9B4).
//
// START IS GODOT'S. The Startup's input handler TU3 sub_82319AB8 / disc sub_82313128 (S, record) takes a
// pad record (type +0x2C, button +8, pad +0x28): START accepted on a RELEASE (type 15) of button 5 by
// that pad — TU3 `S+0x38 == 1`, sub_825343D0(H) and type 15 (0x82319AC4..0x82319B2C), then, unless
// sub_82398730 (a live multiplayer game, where button 12 quits it, 0x82319B48..0x82319BCC), button 5 ->
// sub_82319C38(S, pad) (0x82319BD8..0x82319BE4); disc `S+0x38 == 1`, F+0x288 == 2 under F's lock, type 15
// and button 5 (0x8231317C..0x82313208), the accept inline (pad -> dword_8329ED38 0x82313224, the profile
// checks, F+0x288 = 3 at 0x823134B8). Both end in the forward sub_823251D8 / sub_8231E2B8(*(S+64)+172,
// record), which acts on record types 9 and 3 only (0x823251F8 / 0x82325254). `splash-start:<pad>` runs
// the handler with such a record for that pad, so the handler's own gates decide; the pad's own START
// release reaches the handler as a release of no button (a copy with +8 = 0xFF): everything else the
// handler does for it — its forward, its answer — stays the guest's.

#include <atomic>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <mutex>

#include <rex/logging.h>
#include <rex/ppc.h>

#include "box_answers.h"
#include "core/payload_bridge.h"
#include "mod_seam.h"
#include "../../vfs/include/fable3_guest_build.h"

REX_EXTERN(__imp__rex_Splash_Update);
REX_EXTERN(__imp__rex_Splash_Input);
REX_EXTERN(__imp__rex_Splash_BackToPrompt);
REX_EXTERN(__imp__rex_Splash_GoOn);
// TU3 only: the START accept (S, pad) its input and its Startup update both call; the disc's is inline
// in its input, so the disc payload loads without it.
extern "C" __attribute__((weak)) REX_FUNC(__imp__rex_Splash_Accept);

extern "C" void RefiiXamSigninAskFor(int32_t user);
extern "C" void RefiiXamPlayerOneUser(uint32_t user);

namespace {

/// The host-only bus kind Fable 3's native screens are stated on (Fable3Splash.StateKind).
constexpr int32_t kScreenStateKind = 1007;

constexpr uint32_t kStartupHolder = 0x48u;
constexpr uint32_t kHolderSplash = 0x4u;
constexpr uint32_t kState = 0x288u;
constexpr uint32_t kClosed = 0x265u;
const refii::guest::Addr kWideScreen{0x8334FB48u};
const refii::guest::Addr kBackBufferWidth{0x835A78B0u};

constexpr uint32_t kStateGoOn = 4u;
constexpr uint32_t kStatePrompt = 2u;

bool Plausible(uint32_t address) { return address >= 0x10000u && address < 0xC0000000u; }

uint32_t LoadGuestU32(const uint8_t* base, uint32_t address) {
  uint32_t value = 0;
  std::memcpy(&value, base + address, sizeof(value));
  return __builtin_bswap32(value);
}

/// F from the Startup's holder H.
uint32_t SplashOf(const uint8_t* base, uint32_t holder) {
  return Plausible(holder) ? LoadGuestU32(base, holder + kHolderSplash) : 0u;
}

/// F from the Startup state S.
uint32_t SplashOfStartup(const uint8_t* base, uint32_t startup) {
  return Plausible(startup) ? SplashOf(base, LoadGuestU32(base, startup + kStartupHolder)) : 0u;
}

constexpr uint32_t kRecordBytes = 72u;
constexpr uint32_t kRecordButton = 8u;
constexpr uint32_t kRecordPad = 0x28u;
constexpr uint32_t kRecordType = 0x2Cu;
constexpr uint32_t kTypeReleased = 15u;
constexpr uint8_t kButtonStart = 5u;
constexpr uint8_t kNoButton = 0xFFu;

/// The Startup state S the handler was last handed.
std::atomic<uint32_t> g_startup{0u};
/// Set while the lever runs the handler.
thread_local bool t_lever = false;
std::atomic<uint64_t> g_pad_starts{0u};

void StoreGuestU32(uint8_t* base, uint32_t address, uint32_t value) {
  value = __builtin_bswap32(value);
  std::memcpy(base + address, &value, sizeof(value));
}

std::mutex g_lock;
uint32_t g_last_splash = 0u;
uint32_t g_last_state = ~0u;
uint32_t g_last_closed = ~0u;

/// Posts F's state when it differs from the last posted. The update runs on the 3D Engine
/// thread, the Startup's calls on the game thread.
void Post(const uint8_t* base, uint32_t splash, uint32_t state) {
  if (!Plausible(splash)) {
    return;
  }
  const uint32_t closed = base[splash + kClosed] != 0u ? 1u : 0u;
  {
    std::lock_guard<std::mutex> guard(g_lock);
    if (splash == g_last_splash && state == g_last_state && closed == g_last_closed) {
      return;
    }
    g_last_splash = splash;
    g_last_state = state;
    g_last_closed = closed;
  }

  char fields[128];
  const int length = std::snprintf(
      fields, sizeof(fields), "screen=splash,state=%u,closed=%u,widescreen=%u,width=%u", state,
      closed, LoadGuestU32(base, kWideScreen) != 0u ? 1u : 0u,
      LoadGuestU32(base, kBackBufferWidth));
  if (length > 0) {
    refii_bridge_mod_event_post(kScreenStateKind, fields, static_cast<size_t>(length));
  }
}

}  // namespace

namespace refii::fable3::splash {
/// The "Press START" splash stands: built and not yet closed (F+0x265), as last stated.
bool Up() {
  std::lock_guard<std::mutex> guard(g_lock);
  return g_last_splash != 0u && g_last_closed == 0u;
}
}  // namespace refii::fable3::splash

// (F, engine): F's build, timers and teardown — the transitions with no other source.
REX_EXTERN(rex_Splash_Update) {
  const uint32_t splash = ctx.r3.u32;
  __imp__rex_Splash_Update(ctx, base);
  if (Plausible(splash)) {
    Post(base, splash, LoadGuestU32(base, splash + kState));
  }
}

/// Runs the START accept for `pad`: the user the game is started for holds the profile's Live sign-in
/// (xam_user.cpp head note), and the accept's sign-in round (TU3 `bl sub_8236B410` 0x82319C6C / disc
/// `bl sub_82364B70` 0x82313234, r4 the pad) asks for that user.
template <typename Call>
void AcceptFor(uint32_t pad, Call call) {
  if (pad < 4u) {
    RefiiXamPlayerOneUser(pad);
    RefiiXamSigninAskFor(static_cast<int32_t>(pad));
  }
  call();
  RefiiXamSigninAskFor(-1);
}

/// Runs one of the Startup's calls (S in r3) and posts F+0x288 when it changed across it.
template <typename Call>
void PostAcross(PPCContext& ctx, uint8_t* base, Call call) {
  const uint32_t startup = ctx.r3.u32;
  const uint32_t splash = SplashOfStartup(base, startup);
  const uint32_t before = Plausible(splash) ? LoadGuestU32(base, splash + kState) : ~0u;
  call();
  if (Plausible(splash) && SplashOfStartup(base, startup) == splash) {
    const uint32_t after = LoadGuestU32(base, splash + kState);
    if (after != before) {
      Post(base, splash, after);
    }
  }
}

// (S, event): START accepted (F+0x288 = 3; TU3 through rex_Splash_Accept, the disc inline at disc
// 0x823134B8), and on TU3 button 12 back to the prompt (`stw r11,0x288(r9)` = 2, 0x82319B88). The pad's
// START release is handed on as a release of no button (the header).
REX_EXTERN(rex_Splash_Input) {
  g_startup.store(ctx.r3.u32);
  const uint32_t record = ctx.r4.u32;
  if (!t_lever && Plausible(record) && LoadGuestU32(base, record + kRecordType) == kTypeReleased &&
      base[record + kRecordButton] == kButtonStart) {
    PPCContext work = refii::fable3::seam::Frame(ctx);
    const uint32_t copy = work.r1.u32 + 0x100u;
    std::memcpy(base + copy, base + record, kRecordBytes);
    base[copy + kRecordButton] = kNoButton;
    work.r4.u64 = copy;
    if (g_pad_starts.fetch_add(1u) == 0u) {
      REXLOG_INFO("[fable3-splash] the pad's START release reached the Startup's input: handed on as no button "
                  "(START is Godot's splash-start lever)");
    }
    PostAcross(work, base, [&] { __imp__rex_Splash_Input(work, base); });
    ctx.r3.u64 = work.r3.u64;
    return;
  }
  // The disc accepts inline (pad `lwz r31,0x28(r25)` 0x8231320C, `stw r31,dword_8329ED38` 0x82313224); TU3
  // through rex_Splash_Accept.
  if (t_lever && &__imp__rex_Splash_Accept == nullptr) {
    AcceptFor(LoadGuestU32(base, record + kRecordPad),
              [&] { PostAcross(ctx, base, [&] { __imp__rex_Splash_Input(ctx, base); }); });
    return;
  }
  PostAcross(ctx, base, [&] { __imp__rex_Splash_Input(ctx, base); });
}

namespace refii::fable3 {

bool AnswerSplashStart(PPCContext& ctx, uint8_t* base, const char* action) {
  if (base == nullptr || action == nullptr) {
    return false;
  }
  char* end = nullptr;
  const char* at = action + sizeof(kSplashStartAction) - 1u;
  const long pad = std::strtol(at, &end, 10);
  if (end == at || *end != '\0' || pad < 0 || pad > 3) {
    REXLOG_WARN("[fable3-splash] '{}' is not splash-start:<pad 0..3>; dropped", action);
    return false;
  }
  const uint32_t startup = g_startup.load();
  const uint32_t splash = SplashOfStartup(base, startup);
  bool up = false;
  {
    std::lock_guard<std::mutex> guard(g_lock);
    up = splash != 0u && splash == g_last_splash && g_last_closed == 0u;
  }
  if (!up) {
    REXLOG_INFO("[fable3-splash] '{}': no splash stands for the Startup's input; dropped", action);
    return false;
  }
  PPCContext work = refii::fable3::seam::Frame(ctx);
  const uint32_t record = work.r1.u32 + 0x100u;
  std::memset(base + record, 0, kRecordBytes);
  base[record + kRecordButton] = kButtonStart;
  StoreGuestU32(base, record + kRecordPad, static_cast<uint32_t>(pad));
  StoreGuestU32(base, record + kRecordType, kTypeReleased);
  work.r3.u64 = startup;
  work.r4.u64 = record;
  const uint32_t before = LoadGuestU32(base, splash + kState);
  t_lever = true;
  rex_Splash_Input(work, base);
  t_lever = false;
  REXLOG_INFO("[fable3-splash] '{}' run through the Startup's input as pad {}'s START release: state {} -> {}", action,
              pad, before, LoadGuestU32(base, splash + kState));
  return true;
}

}  // namespace refii::fable3

// TU3 sub_82319C38(S, pad): F+0x288 = 3 (`stw r11,0x288(r31)` 0x8231A220), from the input (0x82319BE4)
// and from the Startup's update (0x82319788), which no input hook sees. The pad (`stw r4,dword_832DF7BC`
// 0x82319C58) is the user the game is started for (AcceptFor).
REX_EXTERN(rex_Splash_Accept) {
  if (&__imp__rex_Splash_Accept == nullptr) {
    return;
  }
  AcceptFor(ctx.r4.u32, [&] { PostAcross(ctx, base, [&] { __imp__rex_Splash_Accept(ctx, base); }); });
}

// (H): F+0x288 = 2 under F's lock (0x82534594).
REX_EXTERN(rex_Splash_BackToPrompt) {
  const uint32_t splash = SplashOf(base, ctx.r3.u32);
  __imp__rex_Splash_BackToPrompt(ctx, base);
  Post(base, splash, kStatePrompt);
}

// (H): F+0x288 = 4 under F's lock (0x82534534).
REX_EXTERN(rex_Splash_GoOn) {
  const uint32_t splash = SplashOf(base, ctx.r3.u32);
  __imp__rex_Splash_GoOn(ctx, base);
  Post(base, splash, kStateGoOn);
}
