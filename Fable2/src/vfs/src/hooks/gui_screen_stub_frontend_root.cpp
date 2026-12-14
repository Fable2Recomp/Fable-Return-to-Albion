// THE MAIN MENU'S ROWS, PORTED — the front end's second screen (GUI+184, vtable TU1 0x820D0934 / disc
// 0x820CD524), its dispatcher slot +16 `GUI_FrontendRoot_MenuActionDispatch` (TU1 0x826DFD58 / disc
// 0x826C81A0). The dispatcher's hook (frontend_stated.cpp) is a stub for these rows; each is a lever that
// makes the arm's game calls directly and states the outcome as `@FrontEnd.Row` (row, outcome, count):
// `card` Godot opens the gender card, `limit` every save slot is used (Godot's own box, the guest's
// GUI_REACHED_SAVE_GAME_LIMIT_WARNING is not shown — user, 2026-12-05), `warning` a stated warning carries
// the rest (hooks/frontend_warning.h), `done` the row's setting or offer ran. Dropped from every arm: the
// slides, the cues, the dialog fields `+112/+116/+120/+124` (the stated warning names its own
// continuation) and the emphasis Lua `sub_826E4A08` / `sub_826CBA78` (the subtitles setter states the
// setting, frontend_stated.cpp). TU1 / disc on each address; `saveMgr = *(*(app+12)+40)`, app
// `dword_83496AC0` / disc `dword_83496928`; the session's pad `dword_83496AF8` / `dword_83496934`; the
// sign-in mask `dword_83496A70` / `dword_834968D8`.
#include <cstdint>
#include <cstring>
#include <string>

#include <rex/logging.h>

#include "core/gui_native_calls.h"
#include "core/guest_build.h"
#include "core/refii_mod.h"
#include "hooks/frontend_root.h"
#include "hooks/frontend_stated.h"
#include "hooks/frontend_title.h"
#include "hooks/frontend_warning.h"
#include "hooks/gui_screen_stub_support.h"
#include "hooks/ppc_externs.h"
#include "vfs_hooks_private.h"
#include "core/payload_bridge.h"

PPC_EXTERN_FUNC(rex_lhSaveManager_SelectStorageDevice);
PPC_EXTERN_FUNC(rex_lhSaveManager_CountSavedGamesOnDevice);
PPC_EXTERN_FUNC(rex_lhProfile_SetSubtitlesEnabled);
PPC_EXTERN_FUNC(rex_lhGui_FrontendRoot_PopulateMainMenu);
PPC_EXTERN_FUNC(rex_lhFrontEnd_CommitNewGame);
PPC_EXTERN_FUNC(rex_lhUserDeviceMap_Erase);

using namespace refii::vfs::stub;
using refii::guest::Address;
using refii::mods::LoadU32;
using refii::mods::StoreU32;

namespace {

uint32_t App(uint8_t* base) { return LoadU32(base, Address(0x83496AC0u)); }

uint32_t SessionPad(uint8_t* base) { return LoadU32(base, Address(0x83496AF8u)); }

bool SignedIn(uint8_t* base, uint32_t pad) {
  return pad < 32u && ((1u << pad) & LoadU32(base, Address(0x83496A70u))) != 0u;
}

/// `*(*(app+12)+40)` (0x826E0084..0x826E008C / 0x826C84CC..0x826C84D4); 0 while the front end's state is
/// not built.
uint32_t SaveManager(uint8_t* base) {
  const uint32_t app = App(base);
  const uint32_t state = Plausible(app) ? LoadU32(base, app + 12u) : 0u;
  const uint32_t manager = Plausible(state) ? LoadU32(base, state + 40u) : 0u;
  return Plausible(manager) ? manager : 0u;
}

/// One call of a named guest function on a scratch frame; r3 back.
template <void (*F)(PPCContext&, uint8_t*)>
uint32_t Named(PPCContext& ctx, uint8_t* base, std::initializer_list<uint32_t> args) {
  const Scratch s = Claim(ctx);
  PPCContext work = ctx;
  work.r1.u32 = s.frame;
  uint32_t* regs[] = {&work.r3.u32, &work.r4.u32, &work.r5.u32, &work.r6.u32};
  size_t i = 0;
  for (uint32_t value : args) {
    *regs[i++] = value;
  }
  F(work, base);
  return work.r3.u32;
}

void Post(const std::string& row, const char* outcome, uint32_t count = 0u) {
  refii::vfs::GuiNativeCall call;
  call.name = "@FrontEnd.Row";
  for (const std::string& value : {row, std::string(outcome), std::to_string(count)}) {
    refii::vfs::GuiNativeArgument argument;
    argument.kind = refii::vfs::GuiNativeArgument::Kind::kString;
    argument.text = value;
    call.arguments.push_back(std::move(argument));
  }
  refii::vfs::PostGuiNativeCall(std::move(call));
  REXLOG_INFO("Refii front end: row '{}' — {} ({})", row, outcome, count);
}

/// A guard's refusal, as the arm's OpenDialog call stated it (`r4` OK, `r5` body, `r6` cancel 0).
void Warn(PPCContext& ctx, uint8_t* base, const std::string& row, const char* body,
          refii::vfs::FrontEndWarningNext next) {
  refii::vfs::FrontEndWarning warning;
  warning.owner = refii::vfs::FrontEndWarningOwner::kMenu;
  warning.ok = refii::vfs::FrontEndText(ctx, base, "GUI_OK");
  warning.body = refii::vfs::FrontEndText(ctx, base, body);
  warning.on_accept = next;
  warning.on_cancel = next;
  refii::vfs::RaiseFrontEndWarning(std::move(warning));
  Post(row, "warning");
}

// NEW GAME, the arm at TU1 0x826E0054 / disc 0x826C849C. Three guards, then the card:
//   signed in: `(1 << pad) & mask` (0x826E0078 / 0x826C84B8) — else D1, OpenDialog(GUI_OK,
//     GUI_NO_PROFILE_SELECTED_WARNING, 0) 0x826E02B8 / 0x826C86F4, accepted into the card (`+120 = 2`);
//   `lhSaveManager_SelectStorageDevice(saveMgr, pad, 1)` (0x826E0094 / 0x826C84DC) — else D2, the same
//     with GUI_NO_DEVICE_SELECTED_WARNING, 0x826E0104 / 0x826C8548, into the card;
//   `sub_824431E8(saveMgr, pad) < dword_83319620` unsigned (`cmplw` 0x826E0148 / 0x826C858C) — else D3
//     (0x826E01B4 / 0x826C85F4) with its device-map erase `sub_82667F50(saveMgr+2028, &pad)` (0x826E01DC /
//     0x826C861C). Godot's box answers that case; its "continue without saving" reaches the card and the
//     commit, which erases the mapping itself (guest_tick_pump.cpp ForgetDeviceAtSaveLimit), and its cancel
//     and replace paths need the mapping kept.
//   passed: `GoToSlideAndRestart(choosecard, 1)`, `+24 = 2`, cue (0x826E021C..0x826E024C) — the card is
//     Godot's.
void NewGame(PPCContext& ctx, uint8_t* base, const std::string& row) {
  const uint32_t pad = SessionPad(base);
  if (!SignedIn(base, pad)) {
    Warn(ctx, base, row, "GUI_NO_PROFILE_SELECTED_WARNING", refii::vfs::FrontEndWarningNext::kCard);
    return;
  }
  const uint32_t manager = SaveManager(base);
  if ((Named<rex_lhSaveManager_SelectStorageDevice>(ctx, base, {manager, pad, 1u}) & 0xFFu) == 0u) {
    Warn(ctx, base, row, "GUI_NO_DEVICE_SELECTED_WARNING", refii::vfs::FrontEndWarningNext::kCard);
    return;
  }
  const uint32_t count = Named<rex_lhSaveManager_CountSavedGamesOnDevice>(ctx, base, {manager, pad});
  if (count >= LoadU32(base, Address(0x83319620u))) {
    Post(row, "limit", count);
    return;
  }
  Post(row, "card", count);
}

// DOWNLOADABLE CONTENT, TU1 0x826E08D4 / disc 0x826C8D00: signed in (0x826E08F8 / 0x826C8D24) → the
// marketplace `sub_82CC2EA8(dword_83319678, 0, 0, -1)` (0x826E0910 / `sub_82CBC618(dword_83319528, …)`
// 0x826C8D3C), `sub_82385CA8` on its answer (0x826E0914 / `sub_823684C0` 0x826C8D40), then the menu's own
// activate, slot +28 (0x826E0928 / 0x826C8D54) — its row spawns restate the menu; else D7,
// OpenDialog(GUI_OK, GUI_NO_PROFILE_SELECTED_DLC, 0) 0x826E099C / 0x826C8DC4, back to the list.
void DownloadableContent(PPCContext& ctx, uint8_t* base, const std::string& row, uint32_t menu) {
  if (!SignedIn(base, SessionPad(base))) {
    Warn(ctx, base, row, "GUI_NO_PROFILE_SELECTED_DLC", refii::vfs::FrontEndWarningNext::kList);
    return;
  }
  const Scratch s = Claim(ctx);
  PPCContext work = ctx;
  work.r1.u32 = s.frame;
  work.r3.u32 = LoadU32(base, Address(0x83319678u));
  work.r4.u64 = 0u;
  work.r5.u64 = 0u;
  work.r6.u64 = ~0ull;
  refii::mods::CallGuest(work, base, Address(0x82CC2EA8u));
  Call(ctx, base, s.frame, 0x82385CA8u, {work.r3.u32});
  Named<rex_lhGui_FrontendRoot_PopulateMainMenu>(ctx, base, {menu});
  Post(row, "done");
}

/// The front-end GUI the commit is called on, `*(*(app+8)+0x50)` (`lwz r9,8(r11); lwz r3,0x50(r9)`
/// 0x826E0E34..0x826E0E38 / 0x826C925C..0x826C9260).
uint32_t FrontEndGui(uint8_t* base) {
  const uint32_t app = App(base);
  const uint32_t inner = Plausible(app) ? LoadU32(base, app + 8u) : 0u;
  const uint32_t gui = Plausible(inner) ? LoadU32(base, inner + 0x50u) : 0u;
  return Plausible(gui) ? gui : 0u;
}

/// The user's storage device is mapped and pulled out: `sub_82441EF0(saveMgr, pad)` / `sub_824E55D0` (the
/// device-map find; r4 is still the session pad the slot loaded at 0x826DEE5C / 0x826C72C4), then
/// `XamContentGetDeviceState(device, 0)` through `j_XamContentGetDeviceState` 0x82CC3A10 / 0x82CBD1B8 equal to
/// 1167, `cmplwi cr6,r3,0x48F` (0x826DF4DC / 0x826C7944; the load card's 0x826DF770 / 0x826C7BD0).
bool DeviceRemoved(PPCContext& ctx, uint8_t* base, uint32_t manager, uint32_t pad) {
  const Scratch s = Claim(ctx);
  const uint32_t device = Call(ctx, base, s.frame, 0x82441EF0u, {manager, pad});
  return device != 0u && Call(ctx, base, s.frame, 0x82CC3A10u, {device, 0u}) == 1167u;
}

/// The user's entry in the device map erased: `sub_82667F50(saveMgr + 0x7EC, &pad)` / `sub_824ED700`, the key
/// a word on the caller's stack (`stw r11,var_180(r1)`; `addi r4,r1,var_180` 0x826DF570..0x826DF578 /
/// 0x826C79D4..0x826C79DC). Nothing is saved for the game that starts.
void ForgetDevice(PPCContext& ctx, uint8_t* base, uint32_t manager, uint32_t pad) {
  const Scratch s = Claim(ctx);
  refii::mods::StoreU32(base, s.data, pad);
  Named<rex_lhUserDeviceMap_Erase>(ctx, base, {manager + 0x7ECu, s.data});
}

/// The commit, `sub_82379628(gui, &name)` / `sub_8237A0C8` with "CreatureHeroChild" or
/// "CreatureHeroFemaleChild" (the choosecard handler's BOY_SELECTED / GIRL_SELECTED arms, 0x826E0E3C /
/// 0x826C9264, its only caller).
void Commit(PPCContext& ctx, uint8_t* base, bool female) {
  const Scratch s = Claim(ctx);
  const uint32_t name = s.data + 0x100u;
  MakeString(ctx, base, s.frame, name, name + 0x10u, female ? "CreatureHeroFemaleChild" : "CreatureHeroChild");
  Named<rex_lhFrontEnd_CommitNewGame>(ctx, base, {FrontEndGui(base), name});
  DropString(ctx, base, s.frame, name);
  REXLOG_INFO("Refii front end: a new game committed as the {}", female ? "girl" : "boy");
}

}  // namespace

namespace refii::vfs {

uint32_t FrontEndSaveManager(uint8_t* base) { return SaveManager(base); }
uint32_t FrontEndSessionPad(uint8_t* base) { return SessionPad(base); }
bool FrontEndPadSignedIn(uint8_t* base, uint32_t pad) { return SignedIn(base, pad); }
uint32_t FrontEndGuiObject(uint8_t* base) { return FrontEndGui(base); }
bool FrontEndDeviceRemoved(PPCContext& ctx, uint8_t* base, uint32_t manager, uint32_t pad) {
  return DeviceRemoved(ctx, base, manager, pad);
}

bool DispatchFrontEndRow(PPCContext& ctx, uint8_t* base, const std::string& row) {
  const uint32_t menu = FrontEndMenuScreen();
  if (menu == 0u || SaveManager(base) == 0u) {
    return false;
  }
  if (row == "New Game") {
    NewGame(ctx, base, row);
  } else if (row == "SubtitlesOn" || row == "SubtitlesOff") {
    // TU1 0x826E0A48 / 0x826E0B58, disc 0x826C8E70 / 0x826C8F80: `sub_82443820(saveMgr, pad, on)` /
    // `sub_824E6E18` — its hook states the setting.
    Named<rex_lhProfile_SetSubtitlesEnabled>(ctx, base,
                                             {SaveManager(base), SessionPad(base), row == "SubtitlesOn" ? 1u : 0u});
    Post(row, "done");
  } else if (row == "Downloadable Content") {
    DownloadableContent(ctx, base, row, menu);
  } else {
    REXLOG_INFO("Refii front end: row '{}' is not one of the main menu's — refused", row);
  }
  return true;
}

}  // namespace refii::vfs

// THE GENDER CARD'S A, `NewGame:<boy|girl>` — the main menu's input slot (+12, TU1 0x826DEE40 / disc
// 0x826C72A8) on 36 in mode 3 (boy) or 4 (girl), the card Godot draws:
//   the device check (DeviceRemoved, 0x826DF4C8 / 0x826C7930; girl 0x826DF614 / 0x826C7A78) — pulled: D8,
//     OpenDialog(GUI_DEVICE_REMOVED_CONTINUE, GUI_DEVICE_REMOVED_START_GAME, cancel 1) `li r6,1` 0x826DF53C /
//     0x826C79A4, the device mapping erased (0x826DF578 / 0x826C79DC), `+116 = +120 = 3|4, +124 = 0`. The
//     dialog's consumer (`sub_826E1040` / `sub_826C9460`) on accept plays the card's pick and the pick's
//     SELECTED event commits; on cancel closes the card (slide 8) to mode `+124` = 0, the list;
//   else the card's pick (slide 6 / 7, `+24 = 1`, the boy / girl cue — Godot's) and its SELECTED event, the
//     commit.
// The row's limit guard left the mapping for Godot's box (DispatchFrontEndRow); with the saves still at the
// limit here the box's "continue without saving" was taken and the guest's own erase runs before the commit
// (the row's D3, 0x826E01DC / 0x826C861C).
namespace refii::vfs {

bool DispatchNewGame(PPCContext& ctx, uint8_t* base, bool female) {
  if (refii_bridge_stated_value_now(56u) != 0u) {
    REXLOG_INFO("Refii front end: NewGame dropped — the game is already up");
    return true;
  }
  const uint32_t manager = SaveManager(base);
  if (FrontEndMenuScreen() == 0u || manager == 0u || FrontEndGui(base) == 0u) {
    return false;
  }
  const uint32_t pad = SessionPad(base);
  if (DeviceRemoved(ctx, base, manager, pad)) {
    ForgetDevice(ctx, base, manager, pad);
    FrontEndWarning warning;
    warning.owner = FrontEndWarningOwner::kMenu;
    warning.ok = FrontEndText(ctx, base, "GUI_DEVICE_REMOVED_CONTINUE");
    warning.body = FrontEndText(ctx, base, "GUI_DEVICE_REMOVED_START_GAME");
    warning.cancel = true;
    warning.on_accept = FrontEndWarningNext::kGuest;
    warning.on_cancel = FrontEndWarningNext::kList;
    warning.answered = [female](PPCContext& c, uint8_t* b, uint32_t code) {
      if (code == kFrontEndWarningAccept) {
        Commit(c, b, female);
      }
    };
    RaiseFrontEndWarning(std::move(warning));
    Post(female ? "NewGame:girl" : "NewGame:boy", "warning");
    return true;
  }
  const uint32_t count = Named<rex_lhSaveManager_CountSavedGamesOnDevice>(ctx, base, {manager, pad});
  if (count >= LoadU32(base, Address(0x83319620u))) {
    ForgetDevice(ctx, base, manager, pad);
    REXLOG_INFO("Refii front end: a new game at the save limit ({}) — it will not save", count);
  }
  Commit(ctx, base, female);
  return true;
}

}  // namespace refii::vfs

// THE CHOOSECARD EVENTS (TU1 `sub_826E0D60` / disc `sub_826C9188`, registered on `choosecard` by the root's
// bind): BOY_ACTIVE / GIRL_ACTIVE / UNFREEZE store the mode `+24 = 3 | 4 | 0` and BOY_SELECTED /
// GIRL_SELECTED commit (0x826E0E3C / 0x826C9264). A stub: the card is Godot's and its commit is the NewGame
// lever's.
REX_EXTERN(rex_lhGui_FrontendRoot_HandleGuiEvent) {
  REX_FUNC_PROLOGUE();
  REXLOG_INFO("Refii front end: a choosecard event reached the main menu's handler — a stub; the card is Godot's");
}

// ---- THE ROOT'S SLOTS (vtable TU1 0x820D0934 / disc 0x820CD524) ------------------------------------------

PPC_EXTERN_FUNC(rex_lhFrontEndGui_SetActiveScreen);

namespace {

/// Whether the session's pad was signed in when the main menu last activated — the activate's own snapshot
/// `+205 = signed in` (`stb r5,0xCD(r31)` 0x826E1FAC / disc `+193` `stb r5,0xC1(r31)` 0x826CA3C4), kept here.
bool g_signed_in_at_activate = false;

/// The front end back on its title: `SetActiveScreen(GUI, title)` — the root's OUTRO_FINISHED, `lwz
/// r3,0x50(r10); lwz r4,0xB4(r3); b sub_82379488` (TU1 0x826E13F0 / disc `b sub_82379F28` 0x826C9810), and
/// the dialog consumer's sign-in arm (0x826E10EC..0x826E10F0 / 0x826C950C..0x826C9510).
bool ToTitle(PPCContext& ctx, uint8_t* base) {
  const uint32_t menu = refii::vfs::FrontEndMenuScreen();
  const uint32_t title = refii::vfs::FrontEndTitleScreen();
  const uint32_t gui = FrontEndGui(base);
  if (menu == 0u || title == 0u || gui == 0u || refii::vfs::FrontEndActiveScreen(nullptr) != menu) {
    return false;
  }
  const Scratch s = Claim(ctx);
  PPCContext work = ctx;
  work.r1.u32 = s.frame;
  work.r3.u32 = gui;
  work.r4.u32 = title;
  rex_lhFrontEndGui_SetActiveScreen(work, base);
  return true;
}

/// One call through a function pointer the guest keeps (`lwz r11,..; mtctr r11; bctrl`); r3 back.
uint32_t CallThrough(PPCContext& ctx, uint8_t* base, uint32_t frame, uint32_t pointer, uint32_t r3) {
  PPCContext work = ctx;
  work.r1.u32 = frame;
  work.r3.u32 = r3;
  refii::mods::CallGuest(work, base, LoadU32(base, Address(pointer)));
  return work.r3.u32;
}

}  // namespace

namespace refii::vfs {

void FrontEndMenuSignInNoted(uint8_t* base) { g_signed_in_at_activate = SignedIn(base, SessionPad(base)); }

// `FrontEndToTitle` — Godot's main menu played its outro after B at the list's root (the input slot's B arm:
// at the root `bl sub_826DED60` 0x826DFB88 / `bl sub_826C71C8` 0x826C7FDC, then `GoToSlideAndRestart(root,
// 3)` 0x826DFBA8 / 0x826C7FFC and the mode `li r11,7; stw r11,0x18(r31)` 0x826DFBB0 / 0x826C8004), and the
// outro's end is the root's OUTRO_FINISHED: back to the title.
bool DispatchFrontEndToTitle(PPCContext& ctx, uint8_t* base) {
  if (refii_bridge_stated_value_now(56u) != 0u) {
    REXLOG_INFO("Refii front end: FrontEndToTitle dropped — the game is already up");
    return true;
  }
  if (!ToTitle(ctx, base)) {
    REXLOG_INFO("Refii front end: FrontEndToTitle dropped — the main menu is not the active screen");
    return true;
  }
  REXLOG_INFO("Refii front end: back to the title");
  return true;
}

// `Language:<id>` — the language rows' command 302, the dispatcher's first arm (`cmpwi r11,0x12E` TU1
// 0x826DFD70 / disc 0x826C81B8), the same instructions on both builds (TU1 0x826DFD78..0x826DFF6C / disc
// 0x826C81C0..0x826C83B4):
//   changed = the current language `dword_83319938` / `dword_833197C4` differs from the row's id (`subf;
//     cntlzw; extrwi; xori` 0x826DFD98..0x826DFDA4);
//   `sub_82382C68(id)` / `sub_82373D60` (`lwz r3,8(r31); bl` 0x826DFDF8..0x826DFDFC / 0x826C8240..0x826C8244);
//   with the session's pad signed in, `j_XamUserGetSigninState(pad)` 0x826DFE0C / 0x826C8254: the size
//     `sub_82BF5F58(0, 0)` / `sub_82BEF9C0` (0x826DFE20 / 0x826C8268, `cmpwi; ble`), a buffer from the
//     allocator `*dword_83319948` / `*dword_833197D4` (0x826DFE38 / 0x826C8280), the setting written into it
//     `sub_82BF5F58(buffer, size)` (0x826DFE4C / 0x826C8294), and with a size back
//     `XUserWriteProfileSettings(pad, 1, &setting, 0)` (0x826DFE84 / 0x826C82CC) — the setting id
//     0x63E83FFE (`lis 0x63E8; ori 0x3FFE` 0x826DFE58 / 0x826DFE68) at +0x10, its type byte 6 at +0x18, the
//     size at +0x20 and the buffer at +0x24; the buffer freed through `*dword_8331994C` / `*dword_833197D8`
//     (0x826DFE94 / 0x826C82DC);
//   changed: the network refresh `sub_82328C30(*g_XrnmNetContext)` / `sub_8230B708` (0x826DFEAC / 0x826C82F4);
//   the menu's own activate, vtable +28 (0x826DFF4C / 0x826C8394) — its row spawns restate the menu.
// Dropped: the loading screen `sub_82361388` / `sub_82361458` with GUI_CHANGING_LANGUAGE (0x826DFDF4,
// 0x826DFF5C / 0x826C823C, 0x826C83A4) — Godot draws its own — and the type-5 element walk `sub_828715E0`
// (the presentation's text refresh). The guest leaves the setting's source and user words as they lay on
// its stack; they are 0 here.
bool DispatchLanguage(PPCContext& ctx, uint8_t* base, uint32_t id) {
  if (refii_bridge_stated_value_now(56u) != 0u) {
    REXLOG_INFO("Refii front end: Language:{} dropped — the game is already up", id);
    return true;
  }
  const uint32_t menu = FrontEndMenuScreen();
  if (menu == 0u) {
    return false;
  }
  const Scratch s = Claim(ctx);
  const bool changed = LoadU32(base, Address(0x83319938u)) != id;
  Call(ctx, base, s.frame, 0x82382C68u, {id});
  const uint32_t pad = SessionPad(base);
  bool written = false;
  if (Call(ctx, base, s.frame, 0x82CC29A0u, {pad}) != 0u) {
    const int32_t size = static_cast<int32_t>(Call(ctx, base, s.frame, 0x82BF5F58u, {0u, 0u}));
    const uint32_t buffer = size > 0 ? CallThrough(ctx, base, s.frame, 0x83319948u, static_cast<uint32_t>(size)) : 0u;
    if (buffer != 0u) {
      const int32_t used = static_cast<int32_t>(
          Call(ctx, base, s.frame, 0x82BF5F58u, {buffer, static_cast<uint32_t>(size)}));
      if (used > 0) {
        const uint32_t setting = s.data;
        std::memset(base + setting, 0, 0x28u);
        refii::mods::StoreU32(base, setting + 0x10u, 0x63E83FFEu);
        base[setting + 0x18u] = 6u;
        refii::mods::StoreU32(base, setting + 0x20u, static_cast<uint32_t>(used));
        refii::mods::StoreU32(base, setting + 0x24u, buffer);
        Call(ctx, base, s.frame, 0x82D01548u, {pad, 1u, setting, 0u});
        written = true;
      }
      CallThrough(ctx, base, s.frame, 0x8331994Cu, buffer);
    }
  }
  if (changed) {
    Call(ctx, base, s.frame, 0x82328C30u, {LoadU32(base, Address(0x83497490u))});
  }
  Named<rex_lhGui_FrontendRoot_PopulateMainMenu>(ctx, base, {menu});
  REXLOG_INFO("Refii front end: Language:{} — {}, profile {}", id, changed ? "changed" : "unchanged",
              written ? "written" : "not written");
  return true;
}

}  // namespace refii::vfs

// +12 input TU1 0x826DEE40 / disc 0x826C72A8 (r3 menu, r4 code, r5 pad): STUB. Its game arms are levers —
// the card's A NewGame, the fan's A LoadSave (gui_screen_stub_frontend_load.cpp), the dialog's X the
// warning's 38 (0x826DFCF0..0x826DFD48 / 0x826C8144..0x826C8190), B at the list's root FrontEndToTitle
// (0x826DFB88..0x826DFBB0 / 0x826C7FDC..0x826C8004). Dropped: the list's scroll `sub_829907F0`, the
// direction Lua, the slides, the cues, the mode stores and the repeat timers `+212/+216`. Its caller, the
// front-end input handler, is a stub (gui_screen_stub_frontend_input.cpp); a call still reaching it is logged.
REX_EXTERN(rex_lhGui_FrontendRoot_OnScreenAction) {
  REX_FUNC_PROLOGUE();
  if (ctx.r4.u32 != 0u) {
    Said("main menu", "OnScreenAction", ctx.r3.u32, ctx.r4.u32, ctx.r5.u32);
  }
}

// +24 Update TU1 0x826DEA08 / disc 0x826C6F28 (r3 menu, f1 the step): REPLACEMENT. Kept:
//   - the sign-in edge against the activate's snapshot (`lbz r11,0xCD(r31)` 0x826DEAC8 / `lbz r11,0xC1(r31)`
//     0x826C6F60), raised while no dialog is (`lbz r11,0x39(r31)` 0x826DEAE0 / 0x826C6F78): signed in since,
//     D11 — OK `dword_8349B618` / `unk_8349B098` (GUI_OK), body GUI_PROFILE_SIGNED_IN (vf+32 `bctrl`
//     0x826DEB54 / 0x826C6FE8) — with the content probe stored for the consumer (`stb r11,0xE0(r31)`
//     0x826DEB88 / `stb r6,0xD4(r31)` 0x826C700C); signed out since, D12 — body `dword_8349B61C` /
//     `unk_8349B09C` (GUI_PROFILE_NO_LONGER_AVAILABLE; vf+32 `bctrl` 0x826DEC08 / 0x826C7088). Both set
//     `+204 = 1` (`stb r29,0xCC(r31)` 0x826DEC24 / `stb r29,0xC0(r31)` 0x826C70A4), so the dialog consumer's
//     accept (`sub_826E1040` / `sub_826C9460`) relaunches when the content changed (`bl XLaunchNewImage`
//     0x826E10C0 / 0x826C94E0) and otherwise goes back to the title (0x826E10F0 / 0x826C9510) — the stated
//     warning's 36 here;
//   - the notifications on the listener `+220` / disc `+208` (`lwz r3,0xDC(r31)` 0x826DEC3C / `lwz
//     r3,0xD0(r31)` 0x826C70BC): 0xB (0x826DEC40 / 0x826C70C0) relaunches when the content changed
//     (0x826DECC0 / 0x826C70E4), else runs the storage check `sub_826E1AC0` / `sub_826C9EE0` (0x826DEC68 /
//     0x826C70EC; its warning is stated through OpenDialog); 0x2000007 (0x826DEC80 / 0x826C7104) relaunches
//     when the content changed (0x826DECB0 / 0x826C7128).
// Dropped: CGameModeBase_p_vf6 (0x826DEA20 / 0x826C6F40: the element ticks and the X-prompt render
// commands — drawing); TU1's DLC advert block (+209, 0x826DEA24..0x826DEAAC: its slide and, after a
// marketplace answer `byte_83496B07`, the profile write `sub_82443598(saveMgr, dword_83319678, 1)` — +209 is
// set by the advert alone, which is dropped below); `+112 = 0` (`stb r30,0x70(r31)` 0x826DEAE4 / `+100`
// 0x826C6F7C); the warnings' continuation fields `+116/+120` (0x826DEC1C..0x826DEC20); the Lua tick
// `sub_826E4AE8` / `sub_826CBB58`, the list's tick `sub_82990730` / `sub_828CE180` and the repeat timers.
REX_EXTERN(rex_lhGuiFrontEndRoot_Update) {
  REX_FUNC_PROLOGUE();
  const uint32_t menu = ctx.r3.u32;
  const bool signed_in = SignedIn(base, SessionPad(base));
  if (signed_in != g_signed_in_at_activate && !refii::vfs::FrontEndMenuWarningRaised()) {
    refii::vfs::FrontEndWarning warning;
    warning.owner = refii::vfs::FrontEndWarningOwner::kMenu;
    warning.ok = refii::vfs::FrontEndText(ctx, base, "GUI_OK");
    warning.body = refii::vfs::FrontEndText(
        ctx, base, signed_in ? "GUI_PROFILE_SIGNED_IN" : "GUI_PROFILE_NO_LONGER_AVAILABLE");
    bool changed = false;
    if (signed_in) {
      const Scratch s = Claim(ctx);
      changed = refii::vfs::FrontEndContentChanged(ctx, base, s.frame, 0u);
    }
    warning.on_accept = refii::vfs::FrontEndWarningNext::kGuest;
    warning.on_cancel = refii::vfs::FrontEndWarningNext::kGuest;
    warning.answered = [changed](PPCContext& c, uint8_t* b, uint32_t code) {
      if (code != refii::vfs::kFrontEndWarningAccept) {
        return;
      }
      if (changed) {
        const Scratch s = Claim(c);
        refii::vfs::FrontEndRelaunch(c, b, s.frame, s.data + 0x100u);
        return;
      }
      ToTitle(c, b);
    };
    refii::vfs::RaiseFrontEndWarning(std::move(warning));
  }

  const Scratch s = Claim(ctx);
  const uint32_t listener = LoadU32(base, menu + refii::guest::Pick(0xDCu, 0xD0u));
  for (uint32_t filter : {0xBu, 0x2000007u}) {
    StoreU32(base, s.data, 0u);
    StoreU32(base, s.data + 4u, 0u);
    const uint32_t got = Call(ctx, base, s.frame, 0x832B9914u, {listener, filter, s.data + 4u, s.data});
    if (got == 0u) {
      continue;
    }
    if (refii::vfs::FrontEndContentChanged(ctx, base, s.frame, got)) {
      refii::vfs::FrontEndRelaunch(ctx, base, s.frame, s.data + 0x100u);
      return;
    }
    if (filter == 0xBu) {
      Call(ctx, base, s.frame, 0x826E1AC0u, {menu});
    }
  }
}

// The `dialog` page's events, TU1 `sub_826E1040` / disc `sub_826C9460` (DIALOG_ACTIVE, UNFREEZE): STUB. No
// front-end warning opens the page — each is stated (hooks/frontend_warning.h) and its answer runs the
// consumer's game calls: the relaunch and the sign-in return (the Update above), the card's commit
// (DispatchNewGame), the fan's continuations (gui_screen_stub_frontend_load.cpp).
REX_EXTERN(rex_lhGuiFrontEndRoot_OnDialogEvent) {
  REX_FUNC_PROLOGUE();
  REXLOG_INFO("Refii front end: a dialog event reached the main menu's handler — a stub; warnings are stated");
}

// OUTRO_FINISHED on the root element, TU1 `sub_826E13F0` / disc `sub_826C9810`: STUB. Godot plays the outro
// and pulls FrontEndToTitle at its end.
REX_EXTERN(rex_lhGuiFrontEndRoot_OnOutroFinished) {
  REX_FUNC_PROLOGUE();
  REXLOG_INFO("Refii front end: the main menu's OUTRO_FINISHED reached the guest — a stub; FrontEndToTitle is "
              "Godot's");
}

// TU1's DLC advert, `sub_826E27F0` (its one caller the menu's activate, 0x826E2024): STUB — the user's call
// (2026-12-05, fork F6): the advert line is not shown. It chose a GUI_SCREEN_DLC_ADVERT_* text from the
// profile's setting `sub_82444458` and the ownership bits `dword_83496AD8`, set it on an element and raised
// `+209` (`stb r29,0xD1(r30)` 0x826E2AB4), the Update's advert block's only trigger. The disc has no advert,
// so it binds only on TU1 and its original is weak here.
extern "C" __attribute__((weak)) REX_FUNC(__imp__rex_lhGuiFrontEndRoot_DlcAdvert);
REX_EXTERN(rex_lhGuiFrontEndRoot_DlcAdvert) { REX_FUNC_PROLOGUE(); }
