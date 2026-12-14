// THE TITLE, PORTED — the front end's first screen (GUI+180, vtable TU1 0x820D09C4 / disc 0x820CD110).
// Every slot and presentation event handler is a stub; the game logic they held is kept as direct calls,
// in the replacements below and in the levers Godot pulls at the points the handlers acted
// (Engine_FrontEndTitleFlow: legal -> ready -> A -> start sequence -> handover; the idle attract). The
// title's modes are Godot's own: the guest has no call that states one. TU1 / disc on each address; the
// title's fields at +72 and above are 8 lower on the disc (+64 the idle stamp, +72 the latch).
#include <cstdint>
#include <cstring>

#include <rex/logging.h>

#include "core/gui_native_calls.h"
#include "core/guest_build.h"
#include "core/refii_mod.h"
#include "hooks/frontend_stated.h"
#include "hooks/frontend_title.h"
#include "hooks/frontend_warning.h"
#include "hooks/gui_screen_stub_support.h"
#include "hooks/ppc_externs.h"
#include "vfs_hooks_private.h"

PPC_EXTERN_FUNC(rex_XLaunchNewImage);
PPC_EXTERN_FUNC(rex_lhFrontEndGui_SetActiveScreen);

/// TU1's second content probe `sub_82362EC0` (the episodes, `byte_83496B04`): the disc has none, so it binds
/// only there and is weak here.
extern "C" __attribute__((weak)) REX_FUNC(__imp__rex_lhContent_EpisodesChanged);

using namespace refii::vfs::stub;
using refii::guest::Address;
using refii::mods::LoadU32;
using refii::mods::StoreU32;

namespace {

/// The app `dword_83496AC0` / disc `dword_83496928`.
uint32_t App(uint8_t* base) { return LoadU32(base, Address(0x83496AC0u)); }

/// The front end's movie holder `*(*(app+8)+40)`; its `+4` is the playing movie (0 for none).
uint32_t MovieHolder(uint8_t* base) {
  const uint32_t app = App(base);
  const uint32_t fe = Plausible(app) ? LoadU32(base, app + 8u) : 0u;
  return Plausible(fe) ? LoadU32(base, fe + 40u) : 0u;
}

/// The session's pad `dword_83496AF8` / disc `dword_83496934`, and the sign-in mask `dword_83496A70` /
/// disc `dword_834968D8`.
uint32_t SessionPad(uint8_t* base) { return LoadU32(base, Address(0x83496AF8u)); }
bool SignedIn(uint8_t* base, uint32_t pad) {
  return pad < 32u && ((1u << pad) & LoadU32(base, Address(0x83496A70u))) != 0u;
}

void Post(const char* name, std::initializer_list<std::string> arguments) {
  refii::vfs::GuiNativeCall call;
  call.name = name;
  for (const std::string& value : arguments) {
    refii::vfs::GuiNativeArgument argument;
    argument.kind = refii::vfs::GuiNativeArgument::Kind::kString;
    argument.text = value;
    call.arguments.push_back(std::move(argument));
  }
  refii::vfs::PostGuiNativeCall(std::move(call));
}

/// The attract movie the lever made and the Update has not yet seen end.
bool g_attract = false;

}  // namespace

namespace refii::vfs {

// The downloadable-content set changed since boot: TU1 `sub_823864B0() == 1 || sub_82362EC0() == 1`
// (title activate 0x826E3104 / 0x826E3110, title Update 0x826E31F0 / 0x826E31FC, the main menu's Update
// 0x826DEB68 / 0x826DEB74 and 0x826DEC4C / 0x826DEC58); disc `sub_82368C30() == 1` alone (0x826C6394,
// 0x826C6478, 0x826C6FFC, 0x826C70CC). `r3` is what the caller held (the screen, or XNotifyGetNext's answer).
bool FrontEndContentChanged(PPCContext& ctx, uint8_t* base, uint32_t frame, uint32_t r3) {
  if (Call(ctx, base, frame, 0x823864B0u, {r3}) == 1u) {
    return true;
  }
  if (&__imp__rex_lhContent_EpisodesChanged == nullptr || refii::guest::Current() != refii::guest::Build::kTu1) {
    return false;
  }
  PPCContext work = ctx;
  work.r1.u32 = frame;
  __imp__rex_lhContent_EpisodesChanged(work, base);
  return work.r3.u32 == 1u;
}

// `XLaunchNewImage("default.xex", 0)` (title 0x826E3148 / 0x826C63A8, main menu 0x826DECC0 / 0x826C70E4):
// the game restarts on its new content.
void FrontEndRelaunch(PPCContext& ctx, uint8_t* base, uint32_t frame, uint32_t scratch) {
  std::memcpy(base + scratch, "default.xex", sizeof("default.xex"));
  PPCContext work = ctx;
  work.r1.u32 = frame;
  work.r3.u32 = scratch;
  work.r4.u32 = 0u;
  REXLOG_INFO("Refii front end: the downloadable content changed — XLaunchNewImage(\"default.xex\")");
  rex_XLaunchNewImage(work, base);
}

// The marketplace a warning's X offers, with the session's pad signed in — the title's X arm (TU1
// 0x826E2FC4..0x826E3004 / disc 0x826C6258..0x826C6298) and the main menu's (0x826DFD08..0x826DFD48 /
// 0x826C815C..0x826C8190): TU1 `sub_82CC2EA8(dword_83319678, offer != 0, offer, -1)` (the offer the
// dialog stored, `ld r5,0x40(r31)` 0x826DFD24), disc `sub_82CBC618(dword_83319528, 0, 0, -1)`; then
// `sub_82385CA8` / `sub_823684C0` on its answer.
void FrontEndMarketplace(PPCContext& ctx, uint8_t* base, uint64_t offer) {
  if (!SignedIn(base, SessionPad(base))) {
    return;
  }
  const Scratch s = Claim(ctx);
  PPCContext work = ctx;
  work.r1.u32 = s.frame;
  work.r3.u32 = LoadU32(base, Address(0x83319678u));
  work.r4.u64 = offer != 0u ? 1u : 0u;
  work.r5.u64 = offer;
  work.r6.u64 = ~0ull;
  refii::mods::CallGuest(work, base, Address(0x82CC2EA8u));
  Call(ctx, base, s.frame, 0x82385CA8u, {work.r3.u32});
}

}  // namespace refii::vfs

// ---- SLOTS ------------------------------------------------------------------------------------------

// +12 OnScreenAction TU1 0x826E2F18 / disc 0x826C61B8 (r3 title, r4 code, r5 pad): STUB. Its arms are
// levers now — A's session pad (`stw r29,dword_83496AF8` 0x826E30DC / 0x826C6370) is TitleStart, the
// attract's skip (`stb r10,0xF4(r11)` 0x826E3064 / 0x826C62F8) TitleAttractSkip, the dialog's X
// marketplace (0x826E2FFC / 0x826C6290) the warning's 38. Dropped: the idle stamp (`stfd 0x48(r31)`, the
// idle clock is Godot's), the slides and the voice cue (Godot plays the cue with `UiCue:fe:title`). Its
// caller, the front-end input handler, is a stub (gui_screen_stub_frontend_input.cpp); a call still reaching
// it is logged.
REX_EXTERN(rex_lhGui_FrontendTitle_OnScreenAction) {
  REX_FUNC_PROLOGUE();
  if (ctx.r4.u32 != 0u) {
    Said("title", "OnScreenAction", ctx.r3.u32, ctx.r4.u32, ctx.r5.u32);
  }
}

// +20 bind TU1 0x826E2C30 / disc 0x826C5ED0: the presentation load `sub_826E3EB8` / `sub_826CAF30`, then
// five `vtable+108` registrations (END_LEGAL, END_STARTED, CAN_PRESS_A, dialog DIALOG_ACTIVE / UNFREEZE)
// so a presentation's behaviours could reach the handlers below. Godot plays the title and acts on those
// behaviours itself. KEPT: the load — `lhGuiPresentation_LoadIfUnloaded(title+20, title+44)` (0x826E3EE0 /
// 0x826CAF58), a headless presentation: Enter parks it right after this bind (`lwz r3,0x14(r5)` .. vf+92,
// 0x82378734.. / 0x823791D4..) and Godot states the title's slides into it (GameUi.Title.cs). At boot the
// GUI's preload (`sub_82378500` / 0x82378FA0) has loaded it already; it loads here on a rebuilt GUI.
// Dropped: the init scripts (Lua), the particles (`sub_826E3F30`) and the registrations.
REX_EXTERN(rex_lhGuiFrontEndTitle_Bind) {
  REX_FUNC_PROLOGUE();
  const uint32_t title = ctx.r3.u32;
  if (LoadU32(base, title + 20u) != 0u) {
    return;
  }
  const Scratch s = Claim(ctx);
  Call(ctx, base, s.frame, 0x823DCB10u, {title + 20u, title + 44u});
}

// +24 Update TU1 0x826E3150 / disc 0x826C63D8 (r3 title, f1 the step): REPLACEMENT. Kept:
//   - the movie holder's tick `lhBinkMovieHolder_UpdateAndDraw(holder, f1)` (0x826E3188 / 0x826C6410),
//     which also closes a movie that is done or skipped and clears `holder+4`;
//   - the three notifications on the title's listener `+88` / disc `+80` (`XNotifyGetNext` 0x2000007,
//     0xA, 0xB; 0x826E31AC.. / 0x826C6434..) and, on one, the relaunch when the content changed;
//   - the attract's end, by the Update's own test in mode 8 (0x826E3480..): no movie, or `+233` done, or
//     `+244` skipped — stated as `@FrontEnd.Attract 0`.
// Dropped: CGameModeBase_p_vf6 (0x826E42C8: the presentation's particle ticks and, under a raised
// dialog with an offer, the X-prompt render commands `lhRenderCommandStream_PostCreateCommand`, released
// by `sub_826E4C08` — drawing only); the idle test and the attract's start (Godot's idle clock pulls
// TitleAttract); mode 11's handover (TitleHandover); the attract's exit's presentation show (`+92`), the
// backdrop restart `sub_82378FC8`, the panorama flag GUI+204, the particles `sub_826D5DA8` /
// `sub_826E3F30` and the parked message (Godot parks it).
REX_EXTERN(rex_lhGuiFrontEndTitle_Update) {
  REX_FUNC_PROLOGUE();
  const uint32_t title = ctx.r3.u32;
  const Scratch s = Claim(ctx);
  const uint32_t holder = MovieHolder(base);
  if (Plausible(holder)) {
    Call(ctx, base, s.frame, 0x82389210u, {holder});  // f1 is the Update's own
  }

  const uint32_t listener = LoadU32(base, title + refii::guest::Pick(88u, 80u));
  for (uint32_t filter : {0x2000007u, 0xAu, 0xBu}) {
    StoreU32(base, s.data, 0u);
    StoreU32(base, s.data + 4u, 0u);
    const uint32_t got = Call(ctx, base, s.frame, 0x832B9914u, {listener, filter, s.data + 4u, s.data});
    if (got != 0u) {
      if (refii::vfs::FrontEndContentChanged(ctx, base, s.frame, got)) {
        refii::vfs::FrontEndRelaunch(ctx, base, s.frame, s.data + 0x100u);
      }
      break;
    }
  }

  if (g_attract) {
    const uint32_t movie = Plausible(holder) ? LoadU32(base, holder + 4u) : 0u;
    if (movie == 0u || Load8(base, movie + 233u) != 0u || Load8(base, movie + 244u) != 0u) {
      g_attract = false;
      Post("@FrontEnd.Attract", {"0"});
      REXLOG_INFO("Refii title: the attract movie ended");
    }
  }
}

namespace refii::vfs {

// +28 activate TU1 0x826E30F0 / disc 0x826C6380: REPLACEMENT. Kept: the content probe and the relaunch
// (0x826E3104..0x826E314C / 0x826C6394..0x826C63AC). Dropped: `+24 = 9`, `+80 = 0` (disc +72) — the mode
// and the latch are Godot's.
void TitleActivate(PPCContext& ctx, uint8_t* base, uint32_t title) {
  const Scratch s = Claim(ctx);
  if (FrontEndContentChanged(ctx, base, s.frame, title)) {
    FrontEndRelaunch(ctx, base, s.frame, s.data + 0x100u);
  }
  g_attract = false;
}

}  // namespace refii::vfs

// The title's message, TU1 `sub_826E3580(title, text, flag, offer)` / disc `sub_826C67F8(title, text,
// flag)`: the system-message router's (`sub_8230FF08` 0x8230FFB0 / `sub_82303B50` 0x82303BE0) way onto the
// title — Live notifications, co-op join failures. REPLACEMENT: STATES THE WARNING. Its OpenDialog
// (vf+32, 0x826E36AC / 0x826C691C) took "GUI_OK" through the text lookup (0x826E3688 / 0x826C68FC), the
// text, no cancel, `flag` as r7 (the marketplace offer, `stb r7,0x38` 0x826E4100) and, on TU1, `offer` as
// r8 (`std r8,0x40` 0x826E4108). Dropped: the parking in mode 8 and the legal sequence's cut in mode 9
// (both Godot's — it skips its attract or ends its legal sequence when a title warning comes), the slides,
// the clear colour, the backdrop, the panorama and the particles.
REX_EXTERN(rex_lhGuiFrontEndTitle_OpenMessage) {
  REX_FUNC_PROLOGUE();
  refii::vfs::FrontEndWarning warning;
  warning.owner = refii::vfs::FrontEndWarningOwner::kTitle;
  warning.ok = refii::vfs::FrontEndText(ctx, base, "GUI_OK");
  warning.body = refii::vfs::FrontEndWideText(base, ctx.r4.u32);
  warning.offer = (ctx.r5.u32 & 0xFFu) != 0u;
  const uint64_t offer = refii::guest::Current() == refii::guest::Build::kTu1 ? ctx.r6.u64 : 0u;
  warning.answered = [offer](PPCContext& c, uint8_t* b, uint32_t code) {
    if (code == refii::vfs::kFrontEndWarningOffer) {
      refii::vfs::FrontEndMarketplace(c, b, offer);
    }
  };
  refii::vfs::RaiseFrontEndWarning(std::move(warning));
}

// END_LEGAL TU1 0x826E2DA0 / disc 0x826C6040, END_STARTED 0x826E2EB0 / 0x826C6150, the dialog's
// DIALOG_ACTIVE / UNFREEZE 0x826E3740 / 0x826C69B0: STUBS. Their mode stores, idle stamps, backdrop
// restart (`sub_82378FC8`), panorama flag and particles are Godot's or drawing.
REX_EXTERN(rex_lhGuiFrontEndTitle_OnEndLegal) { REX_FUNC_PROLOGUE(); }
REX_EXTERN(rex_lhGuiFrontEndTitle_OnEndStarted) { REX_FUNC_PROLOGUE(); }
REX_EXTERN(rex_lhGuiFrontEndTitle_OnDialogEvent) { REX_FUNC_PROLOGUE(); }

// CAN_PRESS_A TU1 0x826E2E20 / disc 0x826C60C0: STUB; its one game call is TitleReady's.
REX_EXTERN(rex_lhGuiFrontEndTitle_OnCanPressA) { REX_FUNC_PROLOGUE(); }

// ---- LEVERS -----------------------------------------------------------------------------------------

namespace refii::vfs {

// CAN_PRESS_A's two game calls. The audio loader (0x826E2E44..0x826E2E50 / 0x826C60F0): `state =
// *(app+12)`; with `state+194` set, `sub_823192E0(state)` / `sub_82354B58` — `beginthread` of "Front end
// audio loading" (`rex_lhFrontEndState_LoadAudioBanks`), clearing +194 itself, so a second pull loads
// nothing. The backdrop's release (0x826E2E98..0x826E2EA4 / 0x826C6138..0x826C6144): `sub_82378FC8(GUI)` /
// `sub_82379A68`, GUI `*(*(app+8)+80)`, unparks the ScrollingBackground presentation GUI+200 (vf +92 and
// vf +100 with 0) that lhFrontEnd_Enter's `lhFrontEnd_BindScrollingElement` parked, and resumes its slide
// from GUI+208 — the presentation's park state is what states the panorama up. Dropped: the latch, the
// idle stamp, the clear colour.
bool DispatchTitleReady(PPCContext& ctx, uint8_t* base) {
  const uint32_t app = App(base);
  const Scratch s = Claim(ctx);
  const uint32_t fe = Plausible(app) ? LoadU32(base, app + 8u) : 0u;
  const uint32_t gui = Plausible(fe) ? LoadU32(base, fe + 80u) : 0u;
  if (Plausible(gui) && Plausible(LoadU32(base, gui + 200u))) {
    Call(ctx, base, s.frame, 0x82378FC8u, {gui});
  }
  const uint32_t state = Plausible(app) ? LoadU32(base, app + 12u) : 0u;
  if (!Plausible(state) || Load8(base, state + 194u) == 0u) {
    REXLOG_INFO("Refii title: TitleReady — the backdrop up, the front end's audio already loading");
    return true;
  }
  Call(ctx, base, s.frame, 0x823192E0u, {state});
  REXLOG_INFO("Refii title: TitleReady — the backdrop up, the front end's audio loader started");
  return true;
}

// A's arm (0x826E3070..0x826E30E0 / 0x826C6304..0x826C6374): the pad that pressed becomes the session's,
// `stw r29,dword_83496AF8` / `dword_83496934`. REFUSED for a pad that is not signed in while another pad
// is: the handover's sign-in (`sub_82379540` / `sub_82379FE0`) would show the sign-in UI and spin on the
// guest thread until it closes, and only user 0 signs in here; with nobody signed in the start goes as
// the console's would. The pad is stated to the front end's model.
bool DispatchTitleStart(PPCContext& ctx, uint8_t* base, uint32_t pad) {
  (void)ctx;
  uint32_t activation = 0u;
  const uint32_t title = FrontEndTitleScreen();
  const uint32_t mask = LoadU32(base, Address(0x83496A70u));
  bool taken = title != 0u && FrontEndActiveScreen(&activation) == title;
  if (taken && pad < 4u && mask != 0u && ((1u << pad) & mask) == 0u) {
    taken = false;
    REXLOG_INFO("Refii title: TitleStart:{} refused — pad {} is not signed in (mask 0x{:X})", pad, pad, mask);
  } else if (!taken) {
    REXLOG_INFO("Refii title: TitleStart:{} with no title active — refused", pad);
  }
  if (taken) {
    StoreU32(base, Address(0x83496AF8u), pad);
    FrontEndNoteSessionPad(pad);
    REXLOG_INFO("Refii title: TitleStart:{} — the session's pad", pad);
  }
  Post("@FrontEnd.TitleStart", {std::to_string(pad), taken ? "1" : "0"});
  return true;
}

// Mode 11's handover in the Update (TU1 0x826E333C..0x826E3464 / disc 0x826C65C8..0x826C66F0), in order:
// the sign-in `sub_82379540` / `sub_82379FE0` (r3 the session's pad); with `*(g_XrnmNetContext+184)`, its
// `sub_822F9970(net, pad)` / `sub_822F9408`; the profile manager `*(*(app+12)+40)`: `sub_824433A8(pm,
// pad)` / `sub_824E6A88` (f1, kept for GUI+196) and the gamma `sub_82443680` / `sub_824E6C78` (f1 -> the
// renderer `*((*app vf+20)(app)+4)+20 = (1 - 2g)*0.4 + 1`, 0x826E33D0..0x826E33E4); the volumes
// `sub_82443730(&v, pm, pad)` / `sub_824E6D28` into the mixer `dword_83496D9C` / `dword_83496BCC`:
// `sub_829FD678(m, v0)`, `sub_829FD888(m, v1)`, `sub_829FD710(m, v2)` (f1), `sub_829FD920(m, v3)` (r4) /
// disc `sub_829F88B0`, `sub_829F8AC0`, `sub_829F8948`, `sub_829F8B58`; GUI+196 = the first value - 1
// (0 for 0); then `SetActiveScreen(GUI, *(GUI+184))`.
bool DispatchTitleHandover(PPCContext& ctx, uint8_t* base) {
  const uint32_t title = FrontEndTitleScreen();
  uint32_t activation = 0u;
  if (title == 0u || FrontEndActiveScreen(&activation) != title) {
    REXLOG_INFO("Refii title: TitleHandover with no title active — dropped");
    return true;
  }
  const Scratch s = Claim(ctx);
  const uint32_t pad = SessionPad(base);
  Call(ctx, base, s.frame, 0x82379540u, {pad});

  const uint32_t net_context = LoadU32(base, Address(0x83497490u));
  const uint32_t net = Plausible(net_context) ? LoadU32(base, net_context + 184u) : 0u;
  if (net != 0u) {
    Call(ctx, base, s.frame, 0x822F9970u, {net, pad});
  }

  const uint32_t app = App(base);
  const uint32_t profiles = LoadU32(base, LoadU32(base, app + 12u) + 40u);
  PPCContext work = ctx;
  work.r1.u32 = s.frame;
  work.r3.u32 = profiles;
  work.r4.u32 = pad;
  refii::mods::CallGuest(work, base, Address(0x824433A8u));
  const float first = static_cast<float>(work.f1.f64);
  work = ctx;
  work.r1.u32 = s.frame;
  work.r3.u32 = profiles;
  work.r4.u32 = pad;
  refii::mods::CallGuest(work, base, Address(0x82443680u));
  const float gamma = static_cast<float>(work.f1.f64);

  work = ctx;
  work.r1.u32 = s.frame;
  refii::mods::CallVirtual(work, base, app, 5u);
  const uint32_t renderer = LoadU32(base, work.r3.u32 + 4u);
  const float scaled = (1.0f - gamma * 2.0f) * 0.4f;
  refii::mods::StoreF32(base, renderer + 20u, static_cast<float>(static_cast<double>(scaled) + 1.0));

  const uint32_t volumes = s.data;
  Call(ctx, base, s.frame, 0x82443730u, {volumes, profiles, pad});
  const uint32_t mixer = LoadU32(base, Address(0x83496D9Cu));
  const uint32_t setters[3] = {0x829FD678u, 0x829FD888u, 0x829FD710u};
  for (uint32_t i = 0; i < 3u; ++i) {
    work = ctx;
    work.r1.u32 = s.frame;
    work.r3.u32 = mixer;
    work.f1.f64 = refii::mods::LoadF32(base, volumes + i * 4u);
    refii::mods::CallGuest(work, base, Address(setters[i]));
  }
  Call(ctx, base, s.frame, 0x829FD920u, {mixer, LoadU32(base, volumes + 12u)});

  const uint32_t gui = LoadU32(base, LoadU32(base, app + 8u) + 80u);
  StoreU32(base, gui + 196u, first != 0.0f ? static_cast<uint32_t>(static_cast<int32_t>(first - 1.0f)) : 0u);
  work = ctx;
  work.r1.u32 = s.frame;
  work.r3.u32 = gui;
  work.r4.u32 = LoadU32(base, gui + 184u);
  rex_lhFrontEndGui_SetActiveScreen(work, base);
  REXLOG_INFO("Refii title: TitleHandover — pad {} signed in, its profile applied, the main menu active", pad);
  return true;
}

// The attract's start in the Update (0x826E3248..0x826E32C4 / 0x826C64D4..0x826C6550): with no movie held
// (`holder+4`), `Render_AllocD3DObject_INFERRED(0xF8)` and the movie's constructor TU1 `sub_82388ED0` /
// disc `sub_8236CD68` (r3 the block, r4 the app, r5 the attract's name `dword_8349B640` / `dword_8349AF9C`,
// r7 1, r8 1, f1 0.0 — it opens the Bink player and claims the device), stored at `holder+4`. Dropped: the
// title's presentation hidden (`+92`), `lhFrontEnd_BindScrollingElement`, the panorama flag GUI+204.
bool DispatchTitleAttract(PPCContext& ctx, uint8_t* base) {
  const uint32_t holder = MovieHolder(base);
  if (!Plausible(holder)) {
    Post("@FrontEnd.Attract", {"0"});
    return true;
  }
  const Scratch s = Claim(ctx);
  if (LoadU32(base, holder + 4u) == 0u) {
    const uint32_t block = Call(ctx, base, s.frame, 0x8221F258u, {0xF8u});
    uint32_t movie = 0u;
    if (Plausible(block)) {
      PPCContext work = ctx;
      work.r1.u32 = s.frame;
      work.r3.u32 = block;
      work.r4.u32 = App(base);
      work.r5.u32 = Address(0x8349B640u);
      work.r7.u32 = 1u;
      work.r8.u32 = 1u;
      work.f1.f64 = 0.0;
      refii::mods::CallGuest(work, base, Address(0x82388ED0u));
      movie = work.r3.u32;
    }
    StoreU32(base, holder + 4u, movie);
  }
  g_attract = LoadU32(base, holder + 4u) != 0u;
  Post("@FrontEnd.Attract", {g_attract ? "1" : "0"});
  REXLOG_INFO("Refii title: TitleAttract — {}", g_attract ? "the attract movie made" : "no movie");
  return true;
}

// The skip (0x826E3048..0x826E3064 / 0x826C62DC..0x826C62F8): a movie with frames left (`+8 > +4`) gets
// `+244 = 1`; the Update's end test then sees it.
bool DispatchTitleAttractSkip(PPCContext& ctx, uint8_t* base) {
  (void)ctx;
  const uint32_t holder = MovieHolder(base);
  const uint32_t movie = Plausible(holder) ? LoadU32(base, holder + 4u) : 0u;
  if (movie != 0u && refii::mods::LoadF32(base, movie + 8u) > refii::mods::LoadF32(base, movie + 4u)) {
    refii::mods::StoreU8(base, movie + 244u, 1u);
    REXLOG_INFO("Refii title: TitleAttractSkip — the attract movie skipped");
  }
  return true;
}

}  // namespace refii::vfs
