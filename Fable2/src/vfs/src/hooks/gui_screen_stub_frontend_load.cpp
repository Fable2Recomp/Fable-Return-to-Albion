// THE LOAD GAME ROW AND ITS FAN, PORTED — the main menu's "Load Game" arm of its dispatcher (slot +16, TU1
// 0x826DFD58 / disc 0x826C81A0; the arm from the name test 0x826E0348 / 0x826C8784) and the load card's A,
// its input slot (+12, TU1 0x826DEE40 / disc 0x826C72A8) on 36 in mode 5. Both are levers that make the
// arms' game calls and state the outcome as `@FrontEnd.Row` (row, outcome, count); the fan, its cursor and
// its close are Godot's. Dropped: the GUI_LOADING_SAVE_DATA loading screen (`sub_82361388` / `sub_82361458`
// 0x826E043C / 0x826E0458, disc 0x826C8878 / 0x826C8894), the card slides, the six blank-card texture
// stores and StampSaveCard (`sub_826E1408` / `sub_826C9828`, whose only game call is the portrait's
// derivation, made here for every save), the cues and the mode stores `+24`, `+72` (the cursor), `+76`,
// `+112/+116/+120`. TU1 / disc on each address; the menu's fields at 72 and above are 12 lower on disc
// (refii::guest::FrontEndMenuField). Its two save vectors are read only for the handle slots the guest's own
// calls take — `Frontend_SetStartGameTarget` and the header read take addresses inside them
// (0x826DF834..0x826DF880 / 0x826C7C90..0x826C7CDC) — and the record's verdict byte its own arm tests.
#include <cstdint>
#include <string>

#include <rex/logging.h>

#include "core/gui_native_calls.h"
#include "core/guest_build.h"
#include "core/refii_mod.h"
#include "hooks/frontend_load.h"
#include "hooks/frontend_root.h"
#include "hooks/frontend_stated.h"
#include "hooks/frontend_warning.h"
#include "hooks/gui_screen_stub_support.h"
#include "hooks/ppc_externs.h"
#include "vfs_hooks_private.h"
#include "core/payload_bridge.h"

PPC_EXTERN_FUNC(rex_lhSaveManager_SelectStorageDevice);
PPC_EXTERN_FUNC(rex_lhSaveManager_ReadSaveHeader);
PPC_EXTERN_FUNC(rex_lhGuiFrontEndRoot_BuildSaveTexts);
PPC_EXTERN_FUNC(rex_lhFrontEnd_SetStartGameTarget);
PPC_EXTERN_FUNC(rex_lhSaveRecord_ScreenshotTexture);

using namespace refii::vfs::stub;
using refii::guest::Address;
using refii::guest::FrontEndMenuField;
using refii::mods::LoadU32;
using refii::mods::StoreU32;

namespace {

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

void Outcome(const char* row, const char* outcome, uint32_t count) {
  Post("@FrontEnd.Row", {row, outcome, std::to_string(count)});
  REXLOG_INFO("Refii front end: row '{}' — {} ({})", row, outcome, count);
}

std::string Hex(uint32_t value) {
  char hex[9];
  std::snprintf(hex, sizeof hex, "%08X", value);
  return hex;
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

/// A refusal as the arm's OpenDialog stated it: OK `dword_8349B618` / disc `dword_8349B098` ("GUI_OK"), the
/// body, no cancel (`li r6,0`). Nothing is answered back to the guest: every one of these continues in
/// Godot's own screens.
void Warn(PPCContext& ctx, uint8_t* base, const std::string& body, refii::vfs::FrontEndWarningNext next) {
  refii::vfs::FrontEndWarning warning;
  warning.owner = refii::vfs::FrontEndWarningOwner::kMenu;
  warning.ok = refii::vfs::FrontEndText(ctx, base, "GUI_OK");
  warning.body = body;
  warning.on_accept = next;
  warning.on_cancel = next;
  refii::vfs::RaiseFrontEndWarning(std::move(warning));
}

/// Why a save cannot be loaded, as the arm words it: a header with a version gets the version text
/// `sub_82359DA0(&out, version, episode, build, 0)` (TU1 0x826E0588 for the one save, 0x826DF8EC for a card;
/// the episode `+36` is TU1's field) / disc `sub_82339610(&out, version, build, 0)` (0x826C89BC, the card's
/// 0x826C7D44) with the build's own version `dword_83496AE4` / `dword_834968C0`; one without,
/// GUI_CORRUPT_SAVE_GAME_WARNING (`dword_8349B62C` / `dword_8349B0AC`, 0x826E05A0 / 0x826DF904).
std::string WhyNot(PPCContext& ctx, uint8_t* base, uint32_t header) {
  const uint32_t version = LoadU32(base, header);
  if (version == 0u) {
    return refii::vfs::FrontEndText(ctx, base, "GUI_CORRUPT_SAVE_GAME_WARNING");
  }
  const Scratch s = Claim(ctx);
  const uint32_t out = s.data;
  StoreU32(base, out, 0u);
  const uint32_t build = LoadU32(base, Address(0x83496AE4u));
  if (refii::guest::Current() == refii::guest::Build::kUnpatched) {
    Call(ctx, base, s.frame, 0x82359DA0u, {out, version, build, 0u});
  } else {
    Call(ctx, base, s.frame, 0x82359DA0u, {out, version, LoadU32(base, header + 36u), build, 0u});
  }
  std::string text = refii::vfs::FrontEndWideText(base, out);
  Call(ctx, base, s.frame, 0x821C67F8u, {out});  // LHString_CCharString_CCharString_0, as 0x826E05C0
  return text;
}

/// The front end's own load: `Frontend_SetStartGameTarget(gui, &name, &level)` (TU1 0x826E0498 / disc
/// 0x826C88D4; the card's 0x826DF880 / 0x826C7CDC), the save's name slot and its record's level-name slot.
void Load(PPCContext& ctx, uint8_t* base, uint32_t name_slot, uint32_t record) {
  Named<rex_lhFrontEnd_SetStartGameTarget>(ctx, base, {refii::vfs::FrontEndGuiObject(base), name_slot, record + 12u});
}

/// The fan's first card, the arm's own rule (TU1 0x826E066C..0x826E0698, `+76`; disc `+64`): two saves
/// start at card 3, three or four at card 2, else card 1.
uint32_t FirstCard(uint32_t count) { return count == 2u ? 3u : (count == 3u || count == 4u) ? 2u : 1u; }

// THE PORTRAITS. StampSaveCard's game call, for every save (it ran for saves 0 .. min(count, 6) - 1 only,
// TU1 0x826E0720..0x826E0748 / disc 0x826C8B50..0x826C8B78): a loadable record (`+24`, 0x826E1448 / disc
// 0x826C9868) gets `sub_824714E8(&hash, record + 16)` / `sub_8283D088` (0x826E1474 / 0x826C9894), else — or
// for a zero hash (0x826E1480) — the blank `dword_8349B600` / disc `dword_8349B080`. Stated as
// `@FrontEnd.SaveCard` (index, card, texture hash): the six cards from the first, 0 past them.
void StatePortraits(PPCContext& ctx, uint8_t* base, uint32_t records, uint32_t count) {
  const uint32_t blank = LoadU32(base, Address(0x8349B600u));
  const uint32_t first = FirstCard(count);
  for (uint32_t index = 0u; index < count; ++index) {
    const uint32_t record = records + (index * refii::guest::SaveRecordStride());
    uint32_t texture = 0u;
    if (base[record + 24u] != 0u) {
      const Scratch s = Claim(ctx);
      StoreU32(base, s.data, 0u);
      Named<rex_lhSaveRecord_ScreenshotTexture>(ctx, base, {s.data, record + 16u});
      texture = LoadU32(base, s.data);
    }
    Post("@FrontEnd.SaveCard",
         {std::to_string(index), std::to_string(index < 6u ? first + index : 0u), Hex(texture != 0u ? texture : blank)});
  }
}

}  // namespace

namespace refii::vfs {

// LOAD GAME, TU1 0x826E0348 / disc 0x826C8784:
//   the two save vectors cleared, `hkpConstrainedSystemFilter…(menu+80)` 0x826E0354 / 0x82433270 and
//     `sub_8243BF28(menu+96)` 0x826E0360 / disc 0x823A1CF0 (menu+68) 0x826C8790 and `sub_8247D240`(menu+84)
//     0x826C879C;
//   signed in (0x826E038C / 0x826C87C8) → `lhSaveManager_SelectStorageDevice(saveMgr, pad, 0)` (0x826E03AC /
//     0x826C87DC) — else D4, OpenDialog(GUI_OK, GUI_NO_DEVICE_SELECTED_FOR_LOAD_WARNING `dword_8349B634` /
//     `dword_8349B0B4`, 0) 0x826E050C / 0x826C8944, back to the list — then the enumeration `sub_82443048(
//     saveMgr, pad, menu+80, menu+96)` 0x826E03CC / `sub_824E6728` 0x826C8808;
//   no save → D5, GUI_NO_SAVE_GAMES_WARNING (`dword_8349B630` / `dword_8349B0B0`, 0x826E084C), to the list;
//   the texts, `sub_826E14F8(menu, pad)` 0x826E0448 / `sub_826C9918` 0x826C8884 (its hook states them);
//   one save: a loadable record (`lbz +24` 0x826E0478 / 0x826C88B4) loads, else D6 with WhyNot, to the list;
//   more: the fan (`GoToSlideAndRestart(loadgame, 1)`, `+24 = 5` 0x826E07E0 — Godot's).
bool DispatchLoadGame(PPCContext& ctx, uint8_t* base) {
  static constexpr const char* kRow = "Load Game";
  if (refii_bridge_stated_value_now(56u) != 0u) {
    REXLOG_INFO("Refii front end: Load Game dropped — the game is already up");
    return true;
  }
  const uint32_t menu = FrontEndMenuScreen();
  const uint32_t manager = FrontEndSaveManager(base);
  if (menu == 0u || manager == 0u) {
    return false;
  }
  const uint32_t names = menu + FrontEndMenuField(80u);
  const uint32_t records = menu + FrontEndMenuField(96u);
  const Scratch s = Claim(ctx);
  Call(ctx, base, s.frame, 0x82433270u, {names});
  Call(ctx, base, s.frame, 0x8243BF28u, {records});
  const uint32_t pad = FrontEndSessionPad(base);
  if (FrontEndPadSignedIn(base, pad)) {
    if ((Named<rex_lhSaveManager_SelectStorageDevice>(ctx, base, {manager, pad, 0u}) & 0xFFu) == 0u) {
      Warn(ctx, base, FrontEndText(ctx, base, "GUI_NO_DEVICE_SELECTED_FOR_LOAD_WARNING"), FrontEndWarningNext::kList);
      Outcome(kRow, "warning", 0u);
      return true;
    }
    Call(ctx, base, s.frame, 0x82443048u, {manager, pad, names, records});
  }
  const uint32_t begin = LoadU32(base, menu + FrontEndMenuField(84u));
  const uint32_t end = LoadU32(base, menu + FrontEndMenuField(88u));
  const uint32_t count = end > begin ? (end - begin) / 4u : 0u;
  if (count == 0u) {
    Warn(ctx, base, FrontEndText(ctx, base, "GUI_NO_SAVE_GAMES_WARNING"), FrontEndWarningNext::kList);
    Outcome(kRow, "warning", 0u);
    return true;
  }
  Named<rex_lhGuiFrontEndRoot_BuildSaveTexts>(ctx, base, {menu, pad});
  const uint32_t first = LoadU32(base, menu + FrontEndMenuField(148u));
  if (count == 1u) {
    if (base[first + 24u] != 0u) {
      Load(ctx, base, begin, first);
      Outcome(kRow, "loaded", 1u);
    } else {
      Warn(ctx, base, WhyNot(ctx, base, first), FrontEndWarningNext::kList);
      Outcome(kRow, "warning", 1u);
    }
    return true;
  }
  StatePortraits(ctx, base, first, count);
  Outcome(kRow, "fan", count);
  return true;
}

// A ON A LOAD CARD, the input slot's 36 in mode 5 (TU1 0x826DF74C / disc 0x826C7BAC), `index` the card
// Godot's cursor is on (the guest's `+72`):
//   the device check (0x826DF75C / 0x826C7BBC) — pulled: D9, OpenDialog(GUI_OK,
//     GUI_DEVICE_REMOVED_CONTINUE_GAME, 0) 0x826DF7DC / 0x826C7C38, `+116 = 5, +120 = 0`, which the dialog's
//     consumer (`sub_826E1040` / `sub_826C9460`, its `+116 == 5` arm with `+120 == 0`) answers by closing
//     the fan, `+24 = 0`;
//   the header read again: `sub_82441628(&header)` 0x826DF814 / `sub_824E4E30` 0x826C7C70, then
//     `sub_82447160(saveMgr, &header, names + 4*index, pad)` 0x826DF83C / `sub_824EA7A0` 0x826C7C98 — read:
//     the load; else D10 with WhyNot(header) (0x826DF8A0..0x826DF978 / 0x826C7CFC..), `+116 = +120 = 5`,
//     back on the fan; then the header's two strings, `lhCharString_Dtor(+16)`, `(+12)` (0x826DF884,
//     0x826DF88C / 0x826C7CE4, 0x826C7CEC).
bool DispatchLoadSave(PPCContext& ctx, uint8_t* base, uint32_t index) {
  static constexpr const char* kRow = "LoadSave";
  if (refii_bridge_stated_value_now(56u) != 0u) {
    REXLOG_INFO("Refii front end: LoadSave:{} dropped — the game is already up", index);
    return true;
  }
  const uint32_t menu = FrontEndMenuScreen();
  const uint32_t manager = FrontEndSaveManager(base);
  if (menu == 0u || manager == 0u) {
    return false;
  }
  const uint32_t begin = LoadU32(base, menu + FrontEndMenuField(84u));
  const uint32_t end = LoadU32(base, menu + FrontEndMenuField(88u));
  const uint32_t records = LoadU32(base, menu + FrontEndMenuField(148u));
  const uint32_t count = end > begin ? (end - begin) / 4u : 0u;
  if (index >= count || records == 0u) {
    REXLOG_INFO("Refii front end: LoadSave:{} — the guest lists {} save(s); dropped", index, count);
    return true;
  }
  const uint32_t pad = FrontEndSessionPad(base);
  if (FrontEndDeviceRemoved(ctx, base, manager, pad)) {
    Warn(ctx, base, FrontEndText(ctx, base, "GUI_DEVICE_REMOVED_CONTINUE_GAME"), FrontEndWarningNext::kFanClosed);
    Outcome(kRow, "warning", index);
    return true;
  }
  const Scratch s = Claim(ctx);
  const uint32_t header = s.data + 0x100u;
  Call(ctx, base, s.frame, 0x82441628u, {header});
  const uint32_t name = begin + (index * 4u);
  if ((Named<rex_lhSaveManager_ReadSaveHeader>(ctx, base, {manager, header, name, pad}) & 0xFFu) != 0u) {
    Load(ctx, base, name, records + (index * refii::guest::SaveRecordStride()));
    Outcome(kRow, "loaded", index);
  } else {
    Warn(ctx, base, WhyNot(ctx, base, header), FrontEndWarningNext::kFan);
    Outcome(kRow, "warning", index);
  }
  Call(ctx, base, s.frame, 0x82214DD8u, {header + 16u});
  Call(ctx, base, s.frame, 0x82214DD8u, {header + 12u});
  return true;
}

}  // namespace refii::vfs

// THE LOADGAME EVENTS (TU1 `sub_826E0E58` / disc `sub_826C9280`, registered on `loadgame` by the root's bind):
// LOAD_CARD_ACTIVE / UNFREEZE store the mode `+24 = 5 | 0`, LOAD_CARD_SELECTED is the card's A chain (header
// read 0x826E1004 / disc 0x826C9318, load 0x826C935C). A stub: the fan is Godot's and its A is LoadSave.
REX_EXTERN(rex_lhGuiFrontEndRoot_OnLoadCardEvent) {
  REX_FUNC_PROLOGUE();
  REXLOG_INFO("Refii front end: a loadgame event reached the main menu's handler — a stub; the fan is Godot's");
}
