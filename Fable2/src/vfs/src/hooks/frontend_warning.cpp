// THE FRONT END'S WARNINGS, STATED — see hooks/frontend_warning.h.
//
// Every front-end warning on the console went through OpenDialog (TU1 `sub_826E40E0`, disc
// `sub_826CB158`): r3 the owner, r4 the OK text, r5 the body, r6 cancel allowed, r7 the marketplace
// flag (`stb r7,0x38(r31)` 0x826E4100 / 0x826CB178), on TU1 r8 the offer id (`std r8,0x40(r31)`
// 0x826E4108). It played the page and the owner's input slot answered it; the dialog's UNFREEZE then
// set the owner's mode from fields its opener stored. A ported slot states those same arguments here
// and names what follows each answer itself — it knows which guard refused — so no guest field is
// read back to learn it.
#include <algorithm>
#include <cstdint>
#include <cstring>
#include <map>
#include <mutex>
#include <string>
#include <utility>

#include <rex/logging.h>

#include "core/gui_native_calls.h"
#include "core/guest_build.h"
#include "core/guest_state.h"
#include "hooks/frontend_stated.h"
#include "hooks/frontend_title.h"
#include "hooks/frontend_warning.h"
#include "hooks/gui_screen_stub_support.h"
#include "hooks/ppc_externs.h"
#include "vfs_hooks_private.h"

namespace refii::vfs {

namespace {

std::mutex g_lock;
std::map<uint32_t, FrontEndWarning> g_raised;
uint32_t g_next_id = 0u;

void Post(const char* name, std::initializer_list<std::string> arguments) {
  GuiNativeCall call;
  call.name = name;
  for (const std::string& value : arguments) {
    GuiNativeArgument argument;
    argument.kind = GuiNativeArgument::Kind::kString;
    argument.text = value;
    call.arguments.push_back(std::move(argument));
  }
  PostGuiNativeCall(std::move(call));
}

}  // namespace

const char* FrontEndWarningNextName(FrontEndWarningNext next) {
  switch (next) {
    case FrontEndWarningNext::kStay: return "stay";
    case FrontEndWarningNext::kList: return "list";
    case FrontEndWarningNext::kCard: return "card";
    case FrontEndWarningNext::kFan: return "fan";
    case FrontEndWarningNext::kFanClosed: return "fan-closed";
    case FrontEndWarningNext::kGuest: return "guest";
  }
  return "stay";
}

uint32_t RaiseFrontEndWarning(FrontEndWarning warning) {
  uint32_t id = 0u;
  std::string ok;
  std::string body;
  {
    std::lock_guard<std::mutex> lock(g_lock);
    id = ++g_next_id;
    ok = warning.ok;
    body = warning.body;
    Post("@FrontEnd.Warning",
         {std::to_string(id), warning.owner == FrontEndWarningOwner::kTitle ? "title" : "menu", warning.ok,
          warning.body, warning.cancel ? "1" : "0", warning.offer ? "1" : "0",
          FrontEndWarningNextName(warning.on_accept), FrontEndWarningNextName(warning.on_cancel)});
    g_raised[id] = std::move(warning);
  }
  REXLOG_INFO("Refii front end: warning {} stated — '{}' ({})", id, body, ok);
  return id;
}

bool AnswerFrontEndWarning(PPCContext& ctx, uint8_t* base, uint32_t id, uint32_t code) {
  FrontEndWarning warning;
  {
    std::lock_guard<std::mutex> lock(g_lock);
    const auto at = g_raised.find(id);
    if (at == g_raised.end()) {
      REXLOG_INFO("Refii front end: answer {} to warning {} — no such warning is raised; dropped", code, id);
      return false;
    }
    const bool takes = code == kFrontEndWarningAccept || (code == kFrontEndWarningCancel && at->second.cancel) ||
                       (code == kFrontEndWarningOffer && at->second.offer);
    if (!takes) {
      REXLOG_INFO("Refii front end: answer {} to warning {} refused — it takes 36{}{}", code, id,
                  at->second.cancel ? ", 37" : "", at->second.offer ? ", 38" : "");
      return true;
    }
    // 38 opens the marketplace and leaves the warning up, as the guest's X arm returned without a
    // mode change (TU1 0x826E3004 / disc 0x826C6298).
    if (code == kFrontEndWarningOffer) {
      warning.answered = at->second.answered;
    } else {
      warning = std::move(at->second);
      g_raised.erase(at);
    }
  }
  REXLOG_INFO("Refii front end: warning {} answered {}", id, code);
  if (warning.answered) {
    warning.answered(ctx, base, code);
  }
  return true;
}

bool FrontEndMenuWarningRaised() {
  std::lock_guard<std::mutex> lock(g_lock);
  return std::any_of(g_raised.begin(), g_raised.end(),
                     [](const auto& raised) { return raised.second.owner == FrontEndWarningOwner::kMenu; });
}

void ForgetFrontEndWarnings() {
  std::lock_guard<std::mutex> lock(g_lock);
  g_raised.clear();
}

std::string FrontEndWideText(uint8_t* base, uint32_t handle) {
  using refii::vfs::stub::Plausible;
  const uint32_t rep = Plausible(handle) ? LoadGuestU32(base, handle) : 0u;
  const uint32_t data = Plausible(rep) ? LoadGuestU32(base, rep) : 0u;
  if (!Plausible(data)) {
    return std::string();
  }
  const uint32_t length = std::min<uint32_t>(LoadGuestU32(base, rep + 4u), 4096u);
  std::string text;
  for (uint32_t i = 0; i < length; ++i) {
    const uint32_t unit = (static_cast<uint32_t>(base[data + i * 2u]) << 8) | base[data + i * 2u + 1u];
    if (unit == 0u || (unit >= 0xD800u && unit <= 0xDFFFu)) {
      break;
    }
    if (unit < 0x80u) {
      text.push_back(static_cast<char>(unit));
    } else if (unit < 0x800u) {
      text.push_back(static_cast<char>(0xC0u | (unit >> 6)));
      text.push_back(static_cast<char>(0x80u | (unit & 0x3Fu)));
    } else {
      text.push_back(static_cast<char>(0xE0u | (unit >> 12)));
      text.push_back(static_cast<char>(0x80u | ((unit >> 6) & 0x3Fu)));
      text.push_back(static_cast<char>(0x80u | (unit & 0x3Fu)));
    }
  }
  return text;
}

std::string FrontEndText(PPCContext& ctx, uint8_t* base, const char* key) {
  using namespace refii::vfs::stub;
  const Scratch s = Claim(ctx);
  const uint32_t tag = s.data;
  const uint32_t wide = s.data + 0x08u;
  MakeString(ctx, base, s.frame, tag, s.data + 0x40u, key);
  Call(ctx, base, s.frame, 0x8230E0E8u, {wide, tag});
  std::string text = FrontEndWideText(base, wide);
  Call(ctx, base, s.frame, 0x821C67F8u, {wide});
  DropString(ctx, base, s.frame, tag);
  return text;
}

}  // namespace refii::vfs

// OPENDIALOG, TU1 `sub_826E40E0` / disc `sub_826CB158` — the title's vtable +32 and, through the main menu's
// +32 `sub_826E1C50` / `sub_826CA068` (`bl` 0x826E1C6C / 0x826CA084, its only direct caller), every warning
// the guest still raises on the front end: the main menu's storage check `sub_826E1AC0` / `sub_826C9EE0`
// (GUI_PROFILE_NOT_ENOUGH_SPACE_ON_PROFILE, vf+32 `bctrl` 0x826E1BFC / 0x826CA018; run by the menu's
// activate 0x826E21FC / 0x826CA6CC and its Update's 0xB notification) and its system-message opener
// `sub_826E2B50` / `sub_826CACB0` (from the router `sub_8230FF08` 0x8230FF8C / `sub_82303B50` 0x82303BC0:
// GUI_OK, the message, no cancel, the offer flag, TU1's offer id; vf+32 `bctrl` 0x826E2BB0 / 0x826CAD08).
// REPLACEMENT: STATES THE WARNING. r3 the owner, r4 the OK text, r5 the body, r6 cancel allowed, r7 the
// marketplace flag (`stb r7,0x38(r31)` 0x826E4100 / 0x826CB178), TU1 r8 the offer id (`std r8,0x40(r31)`
// 0x826E4108; the disc stores none). Both openers return their owner to where it stood — the storage
// check keeps the mode it opened over (`stw r11,0x74(r31)` / `stw r11,0x78(r31)` 0x826E1B34 / 0x826E1B38,
// disc +0x68 / +0x6C 0x826C9F54 / 0x826C9F58), the message the list (`+0x74 = +0x78 = 0` 0x826E2BC0 /
// 0x826CAD18) — so each is stated to continue in place; X opens the marketplace. Dropped: the dialog
// page's slides, texts and icon textures, and the mode store `+24 = 1` (0x826E4134 / 0x826CB1A8).
REX_EXTERN(rex_lhGui_FrontendRoot_OpenDialog) {
  REX_FUNC_PROLOGUE();
  refii::vfs::FrontEndWarning warning;
  const uint32_t owner = ctx.r3.u32;
  warning.owner = owner != 0u && owner == refii::vfs::FrontEndTitleScreen() ? refii::vfs::FrontEndWarningOwner::kTitle
                                                                            : refii::vfs::FrontEndWarningOwner::kMenu;
  warning.ok = refii::vfs::FrontEndWideText(base, ctx.r4.u32);
  warning.body = refii::vfs::FrontEndWideText(base, ctx.r5.u32);
  warning.cancel = (ctx.r6.u32 & 0xFFu) != 0u;
  warning.offer = (ctx.r7.u32 & 0xFFu) != 0u;
  const uint64_t offer = refii::guest::Current() == refii::guest::Build::kTu1 ? ctx.r8.u64 : 0u;
  warning.answered = [offer](PPCContext& c, uint8_t* b, uint32_t code) {
    if (code == refii::vfs::kFrontEndWarningOffer) {
      refii::vfs::FrontEndMarketplace(c, b, offer);
    }
  };
  refii::vfs::RaiseFrontEndWarning(std::move(warning));
}
