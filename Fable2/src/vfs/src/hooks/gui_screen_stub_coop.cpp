// THE CO-OP SCREEN (TU1 id 24 / disc id 23), PORTED. Vtable TU1 0x820B3C8C / disc 0x820B4DC0.
// Each function below replaces the guest's at its address (both refii_config.toml files name it): it
// keeps the guest's statements of the screen's data and its game side effects, as direct calls, and
// drops what only draws, animates or plays a UI sound. Godot draws the pages from what is stated here
// (`@Coop.*`, `@CoopPicker.*`; Engine_UiCoopStated.cs).
//
// The handler's fields this file reads or writes (all measured from the handler `h`, r3 of every slot):
//   +32 / +144  the left / right page's row map (`std::map<int, widget*>`; +16 accepted, +12 the row)
//   +48 / +160  each page's accepted (map +16)  +270 player two is a child, +271 a child off its level
//   +272 / +273 the left / right page changed (to send)                    +299 the hero changed age
//   +256        the closing timer (float)      +268 closing, +269 open — one halfword, see OnEnter
//   +296        the peer is present            +297 player two exists, +298 player two plays a hero
//   +300        player two's user index     +280 / +284 the two preview figures' tickets   +388 the tick count
//   +44 / +156  each page's focused row (map +12)    +480 the warnings list    +492 the figures are still to build
//   +288 / +292 player one's user / the user whose saves the picker lists (-1 none)
//   +304        the save picker is shown       +392 its cursor   +396 the card the first save sits on
//   +404..+408  the listed saves' names        +436 their card texts   +452 their headers (TU1 40 / disc 36 bytes)
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <initializer_list>
#include <string>
#include <utility>
#include <vector>

#include <rex/logging.h>

#include "core/guest_build.h"
#include "core/guest_state.h"
#include "core/gui_native_calls.h"
#include "core/refii_mod.h"
#include "hooks/gui_screen_stub_support.h"
#include "hooks/gui_screen_stubs.h"
#include "hooks/ppc_externs.h"
#include "vfs_hooks_private.h"

PPC_EXTERN_FUNC(rex_lhCoopScreen_SpawnPreviewMannequin);
PPC_EXTERN_FUNC(rex_lhGuiCoopScreen_OwnSaveIndex);
PPC_EXTERN_FUNC(rex_lhGuiCoopScreen_CommitPickedSave);
PPC_EXTERN_FUNC(rex_lhSaveRecord_ScreenshotTexture);
PPC_EXTERN_FUNC(rex_lhGuiCoopScreen_ListPickerSaves);
PPC_EXTERN_FUNC(rex_lhGuiCoopScreen_SignInPlayerTwo);
PPC_EXTERN_FUNC(rex_lhGuiCoopScreen_OpenSavePicker);

using namespace refii::vfs::stub;
using refii::guest::Address;
using refii::mods::LoadU32;
using refii::mods::StoreU32;

namespace {

std::string Hex(uint32_t value) {
  char hex[9];
  std::snprintf(hex, sizeof hex, "%08X", value);
  return hex;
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

/// A CCharString's bytes (`rep = *handle`, `*rep` the chars, `rep+4` the length).
std::string CharStringText(const uint8_t* base, uint32_t handle) {
  std::string text;
  const uint32_t rep = Plausible(handle) ? LoadU32(base, handle) : 0u;
  const uint32_t data = Plausible(rep) ? LoadU32(base, rep) : 0u;
  const uint32_t length = Plausible(data) ? LoadU32(base, rep + 4u) : 0u;
  for (uint32_t i = 0; i < length && i < 256u; ++i) {
    const char c = static_cast<char>(base[data + i]);
    if (c == '\0') break;
    text.push_back(c);
  }
  return text;
}

/// A wide string handle's text in UTF-8 (`rep = *handle`, `*rep` the UTF-16 units, `rep+4` the length).
std::string WideText(const uint8_t* base, uint32_t handle) {
  std::string text;
  const uint32_t rep = Plausible(handle) ? LoadU32(base, handle) : 0u;
  const uint32_t data = Plausible(rep) ? LoadU32(base, rep) : 0u;
  const uint32_t length = Plausible(data) ? LoadU32(base, rep + 4u) : 0u;
  for (uint32_t i = 0; i < length && i < 1024u; ++i) {
    uint32_t c = (static_cast<uint32_t>(base[data + i * 2u]) << 8) | base[data + i * 2u + 1u];
    if (c >= 0xD800u && c < 0xDC00u && i + 1u < length) {
      const uint32_t low = (static_cast<uint32_t>(base[data + i * 2u + 2u]) << 8) | base[data + i * 2u + 3u];
      if (low >= 0xDC00u && low < 0xE000u) {
        c = 0x10000u + ((c - 0xD800u) << 10) + (low - 0xDC00u);
        ++i;
      }
    }
    if (c < 0x80u) {
      text.push_back(static_cast<char>(c));
    } else if (c < 0x800u) {
      text.push_back(static_cast<char>(0xC0u | (c >> 6)));
      text.push_back(static_cast<char>(0x80u | (c & 0x3Fu)));
    } else if (c < 0x10000u) {
      text.push_back(static_cast<char>(0xE0u | (c >> 12)));
      text.push_back(static_cast<char>(0x80u | ((c >> 6) & 0x3Fu)));
      text.push_back(static_cast<char>(0x80u | (c & 0x3Fu)));
    } else {
      text.push_back(static_cast<char>(0xF0u | (c >> 18)));
      text.push_back(static_cast<char>(0x80u | ((c >> 12) & 0x3Fu)));
      text.push_back(static_cast<char>(0x80u | ((c >> 6) & 0x3Fu)));
      text.push_back(static_cast<char>(0x80u | (c & 0x3Fu)));
    }
  }
  return text;
}

const char* Bit(bool on) { return on ? "1" : "0"; }

/// THE PROMPTS' FOUR INPUTS — the button writer's own queries (TU1 `sub_82439988`, disc `sub_8247AB80`):
///   `bl sub_8243A3E8` 0x824399B4 / disc `bl sub_8247B5E0` 0x8247ABAC — player two's save source: 0 none,
///      1 local co-op with no profile (player one's saves), 2 signed in (`li r3,1` 0x8243A4A8);
///   `bl sub_8243AE90` 0x824399C0 / disc `bl sub_8247C148` 0x8247ABB8 — a hero save is chosen
///      (`*(*(game+148)+4)` non-empty);
///   `bl j_XamUserGetSigninState` 0x824399E0 / disc 0x8247ABD8 on `+300` when `+300 < 4` — player two signed in;
///   `bl sub_8243A318` 0x82439B6C / disc `bl sub_8247B510` 0x8247AD64 — local co-op, player two not signed in
///      and allowed a hero: X asks for the sign-in.
/// All four are pure reads. Stated as `@Coop.Prompts screen source chosen signedIn askSignIn`; the slides,
/// texts and opacities the writer derived from them are Godot's (Engine_UiCoopPage.cs).
void WriteButtons(PPCContext& ctx, uint8_t* base, uint32_t h) {
  const Scratch s = Claim(ctx);
  const uint32_t source = Call(ctx, base, s.frame, 0x8243A3E8u, {h});
  const bool chosen = (Call(ctx, base, s.frame, 0x8243AE90u, {h}) & 0xFFu) != 0u;
  const uint32_t user = LoadU32(base, h + 300u);
  const bool signed_in = user < 4u && Call(ctx, base, s.frame, 0x82CC29A0u, {user}) != 0u;
  const bool ask = (Call(ctx, base, s.frame, 0x8243A318u, {h}) & 0xFFu) != 0u;
  Post("@Coop.Prompts", {Hex(h), std::to_string(source), Bit(chosen), Bit(signed_in), Bit(ask)});
}

/// THE CONNECTING LINE (TU1 `sub_82437810`, disc `sub_82478A30`; r3 the screen, r4 on). Its body shows or
/// hides three elements by `!r4`, puts `Connecting.Text` on slide 2 / 1 and sets the partner's name in it —
/// drawing only. Stated as `@Coop.Connecting screen 0|1`; the partner's name is Godot's.
void SetConnecting(uint32_t h, bool on) { Post("@Coop.Connecting", {Hex(h), Bit(on)}); }

/// A guest string's chars by its rep (`*rep` the chars), "" for none — what the OnEnter's `strcmpi`s compare.
std::string RepChars(const uint8_t* base, uint32_t rep) {
  std::string text;
  const uint32_t chars = Plausible(rep) ? LoadU32(base, rep) : 0u;
  for (uint32_t i = 0; Plausible(chars) && i < 256u; ++i) {
    const char c = static_cast<char>(base[chars + i]);
    if (c == '\0') break;
    text.push_back(c);
  }
  return text;
}

bool SameIgnoringCase(const std::string& a, const std::string& b) {
  if (a.size() != b.size()) return false;
  for (size_t i = 0; i < a.size(); ++i) {
    const auto lower = [](char c) { return c >= 'A' && c <= 'Z' ? static_cast<char>(c - 'A' + 'a') : c; };
    if (lower(a[i]) != lower(b[i])) return false;
  }
  return true;
}

/// One component off an entity by id, or 0: the presence bitmask (eight words at +0x24), then the sorted
/// `{id, component}` pairs at +0x48..+0x4C — what the OnEnter's inline lookup of component 122 reads (presence
/// `lwz r10,0x30(r26); extrwi r9,r10,1,5` 0x8243561C, the pairs `lwz r10,0x48(r26)` / `lwz r6,0x4C(r26)` 0x82435658).
uint32_t ComponentOf(const uint8_t* base, uint32_t entity, uint32_t id) {
  if (!Plausible(entity)) return 0u;
  if (((LoadU32(base, entity + 0x24u + (id / 32u) * 4u) >> (id % 32u)) & 1u) == 0u) return 0u;
  const uint32_t pairs = LoadU32(base, entity + 0x48u);
  const uint32_t end = LoadU32(base, entity + 0x4Cu);
  for (uint32_t at = pairs; Plausible(pairs) && at + 8u <= end && at < pairs + 8u * 512u; at += 8u) {
    if (LoadU32(base, at) == id) return LoadU32(base, at + 4u);
  }
  return 0u;
}

/// The current level's name as the OnEnter reads it (0x82435520..0x824355A8): the first node of
/// `*(*(*(game+0x80)+4)+4)`'s list, its object's vf+4; type 4 names itself at +0x18, any other the level the
/// players' record holds (`*(*(*(*(*(game+0x58)+4)+8)+4)+0x24)`, then `+4` and +0xAC). An empty list traps in
/// the original (`twui` 0x82435544); here it reads as no name.
std::string LevelName(PPCContext& ctx, uint8_t* base, uint32_t frame, uint32_t game) {
  const uint32_t a = LoadU32(base, game + 0x80u);
  const uint32_t b = Plausible(a) ? LoadU32(base, a + 4u) : 0u;
  const uint32_t head = Plausible(b) ? LoadU32(base, b + 4u) : 0u;
  const uint32_t node = Plausible(head) ? LoadU32(base, head + 4u) : 0u;
  if (!Plausible(node) || node == head) {
    return std::string();
  }
  const uint32_t object = LoadU32(base, node + 8u);
  uint32_t handle = 0u;
  if (CallSlot(ctx, base, frame, object, 1u, {}) == 4u) {
    handle = object + 0x18u;
  } else {
    uint32_t at = LoadU32(base, game + 0x58u);
    for (uint32_t step : {4u, 8u, 4u}) {
      at = Plausible(at) ? LoadU32(base, at + step) : 0u;
    }
    const uint32_t level = Plausible(at) ? LoadU32(base, at + 0x24u) : 0u;
    handle = Plausible(level) ? LoadU32(base, level + 4u) + 0xACu : 0u;
  }
  return Plausible(handle) ? RepChars(base, LoadU32(base, handle)) : std::string();
}

/// A slider row (the OnEnter's `sub_82435E60(h, handle, pres, path, label, value)`, TU1 0x82435E60 / disc
/// `sub_82477080`), without its label: the widget's Init vf+0 (`bctrl` 0x82435E9C), its +16 / +20 floats into
/// h+324+8k / h+332 when not negative (`stfs f0,0x144(r29)` / `0x14C`, 0x82435ECC / 0x82435EDC, read through the
/// copy `sub_82435F30`), `SetValue(widget, value)` (`bl sub_82881E38` 0x82435EFC / disc `sub_82885F50`), and the
/// handle's release `sub_821B7B18` (0x82435F04). Dropped: `sub_82881EF0(widget, label)` (0x82435EF0), a SetText.
bool SliderRow(PPCContext& ctx, uint8_t* base, const Scratch& s, uint32_t h, uint32_t key, uint32_t pres,
               uint32_t path, uint32_t value_at) {
  const uint32_t handle = Call(ctx, base, s.frame, 0x829C18B8u, {s.data + 0x40u, h + 32u, key});
  const uint32_t widget = LoadU32(base, handle);
  const bool ready = (CallSlot(ctx, base, s.frame, widget, 0u, {pres, Address(path)}) & 0xFFu) != 0u;
  if (ready) {
    const float lo = refii::mods::LoadF32(base, widget + 16u);
    const float hi = refii::mods::LoadF32(base, widget + 20u);
    if (lo >= 0.0f) refii::mods::StoreF32(base, h + 324u, lo);
    if (hi >= 0.0f) refii::mods::StoreF32(base, h + 332u, hi);
    PPCContext set = ctx;
    set.r1.u32 = s.frame;
    set.r3.u32 = widget;
    set.f1.f64 = refii::mods::LoadF32(base, Address(value_at));
    refii::mods::CallGuest(set, base, Address(0x82881E38u));
  }
  Call(ctx, base, s.frame, 0x821B7B18u, {handle});
  return ready;
}

/// THE FIGURES' CLOCK. The original builds the two preview figures once the root element's state reaches 500
/// (`lwz r11,0x30(r3); cmpwi cr6,r11,0x1F4` 0x82436988 / 0x8243698C | disc 0x82477BAC) — the page's slide-in,
/// which nothing plays now. The Update stub waits the same half second of the GUI's own clock instead (the sum
/// of `*(G+0x80)`, the dt the closing tail spends), from the OnEnter that set +492 (the user's Q5). Guest tick
/// thread only.
uint32_t g_figures_screen = 0u;
float g_figures_clock = 0.0f;

float GuiDelta(uint8_t* base) {
  const uint32_t g = Gui(base);
  return Plausible(g) ? refii::mods::LoadF32(base, g + 0x80u) : 0.0f;
}

/// A slider row's value, as the Update's sync reads it: `sub_829C18B8(&handle, h+32, key)`, `lfs +40` of the
/// widget, the handle's release (0x82436620..0x82436630 / 0x82436724..0x82436734).
float SliderValue(PPCContext& ctx, uint8_t* base, const Scratch& s, uint32_t h, uint32_t key) {
  const uint32_t handle = Call(ctx, base, s.frame, 0x829C18B8u, {s.data + 0x40u, h + 32u, key});
  const float value = refii::mods::LoadF32(base, LoadU32(base, handle) + 40u);
  Call(ctx, base, s.frame, 0x821B7B18u, {handle});
  return value;
}

/// The widget on row `key` of the row map at `map` (`sub_829C18B8(&handle, map, key)`), and the handle to release.
struct Row {
  uint32_t handle;
  uint32_t widget;
};

Row RowWidget(PPCContext& ctx, uint8_t* base, const Scratch& s, uint32_t map, uint32_t key) {
  const uint32_t handle = Call(ctx, base, s.frame, 0x829C18B8u, {s.data + 0x40u, map, key});
  return {handle, LoadU32(base, handle)};
}

void Release(PPCContext& ctx, uint8_t* base, const Scratch& s, const Row& row) {
  Call(ctx, base, s.frame, 0x821B7B18u, {row.handle});
}

/// A slider's own left / right without its sound (`sub_82881D60`, the slider vtable's slot 2, TU1 0x82881D60): with
/// +12, `SetValue(+40 ∓ 1 / (float)+44)` (30 left, 31 right), answering 1. Its two `sub_82371E80` sounds are dropped.
bool StepSlider(PPCContext& ctx, uint8_t* base, const Scratch& s, uint32_t slider, uint32_t code) {
  if (base[slider + 12u] == 0u || (code != 30u && code != 31u)) {
    return false;
  }
  const float step = 1.0f / static_cast<float>(static_cast<int32_t>(LoadU32(base, slider + 44u)));
  const float value = refii::mods::LoadF32(base, slider + 40u);
  PPCContext set = ctx;
  set.r1.u32 = s.frame;
  set.r3.u32 = slider;
  set.f1.f64 = code == 30u ? value - step : value + step;
  refii::mods::CallGuest(set, base, Address(0x82881E38u));
  return true;
}

/// A pickbox's own left / right without its sound (`sub_828820B0`, the pickbox vtable's slot 2): refused without +12
/// and +25 (enabled); 30 steps down when `+36 > 0` or it wraps (+60), 31 up when `+36 < count - 1` or it wraps,
/// through SetIndex `sub_828821D0` (which states `@PickBox.Set`), answering 1 for either code.
bool StepPickBox(PPCContext& ctx, uint8_t* base, const Scratch& s, uint32_t pickbox, uint32_t code) {
  if (base[pickbox + 12u] == 0u || base[pickbox + 25u] == 0u || (code != 30u && code != 31u)) {
    return false;
  }
  const int32_t index = static_cast<int32_t>(LoadU32(base, pickbox + 36u));
  const uint32_t options = LoadU32(base, pickbox + 48u);
  const int32_t count = options != 0u ? static_cast<int32_t>((LoadU32(base, pickbox + 52u) - options) / 4u) : 0;
  const bool wraps = base[pickbox + 60u] != 0u;
  if (code == 30u && (index > 0 || wraps)) {
    Call(ctx, base, s.frame, 0x828821D0u, {pickbox, static_cast<uint32_t>(index - 1)});
  } else if (code == 31u && (index < count - 1 || wraps)) {
    Call(ctx, base, s.frame, 0x828821D0u, {pickbox, static_cast<uint32_t>(index + 1)});
  }
  return true;
}

/// One warning queued for player two's A (the right page's case 36): its text `lhCharString_CtorFromCStr`, the wide
/// copy `sub_8230E0E8`, the entry `sub_82434D68(&entry, id, 3, &wide)`, pushed at the list's end `sub_8243C520(list,
/// {list, *(list+4)}, &entry)` — r4 a doubleword (`ld r4` 0x82438FCC) — then the entry's text and the wide copy released
/// (`LHString_CCharString_CCharString_0` 0x82438FD8 / 0x82438FE0). As the original, the narrow string is not released.
void QueueWarning(PPCContext& ctx, uint8_t* base, const Scratch& s, uint32_t h, uint32_t id, const char* text) {
  const uint32_t narrow = s.data + 0x100u;
  const uint32_t wide = s.data + 0x108u;
  const uint32_t entry = s.data + 0x110u;
  const uint32_t list = h + 480u;
  MakeString(ctx, base, s.frame, narrow, s.data + 0x140u, text);
  const uint32_t copied = Call(ctx, base, s.frame, 0x8230E0E8u, {wide, narrow});
  const uint32_t made = Call(ctx, base, s.frame, 0x82434D68u, {entry, id, 3u, copied});
  PPCContext push = ctx;
  push.r1.u32 = s.frame;
  push.r3.u64 = list;
  push.r4.u64 = (static_cast<uint64_t>(list) << 32) | LoadU32(base, list + 4u);
  push.r5.u64 = made;
  refii::mods::CallGuest(push, base, Address(0x8243C520u));
  Call(ctx, base, s.frame, 0x821C67F8u, {entry + 8u});
  Call(ctx, base, s.frame, 0x821C67F8u, {wide});
}

/// A leave by B (the left page's case 37 0x82438B04..0x82438B3C, the right page's 0x82439170..0x824391A4): Finish,
/// that side's un-ready — the peer reads it as "left" (risk 1: always after Finish) —, `sub_822C3F50(net, 1)`,
/// `sub_82182C30(net, 1)`, the leave `sub_82439590(h)`.
void Leave(PPCContext& ctx, uint8_t* base, const Scratch& s, uint32_t h, bool left);

/// Finish — see its stub below.
void Finish(PPCContext& ctx, uint8_t* base, uint32_t h);

/// The peer arrived — see its stub below.
void PeerArrived(PPCContext& ctx, uint8_t* base, uint32_t h) {
  const bool present = base[h + 296u] != 0u;
  WriteButtons(ctx, base, h);
  SetConnecting(h, !present);
  if (present) {
    const Scratch s = Claim(ctx);
    PPCContext work = ctx;
    work.r1.u32 = s.frame;
    work.r3.u32 = h;
    rex_lhCoopScreen_SpawnPreviewMannequin(work, base);
  }
}

/// SetAccepted's kept half (see its stub below): the page's accepted byte and the statement.
void SetAccepted(uint8_t* base, uint32_t map, uint32_t prefix, bool accepted) {
  base[map + 16u] = accepted ? 1u : 0u;
  const std::string page = CharStringText(base, prefix);
  Post("@Coop.Accepted", {Hex(map), page, Bit(accepted)});
  REXLOG_INFO("Refii co-op screen: '{}' {}accepted", page, accepted ? "" : "not ");
}

/// The ready packet the three ready functions send, `{off_820A62AC, accepted, left}` on their frame (vptr +0,
/// bytes +4 / +5: TU1 `stw r8,var_28` / `stb r9,var_24` / `stb r7,var_23` 0x8243A0BC..0x8243A0C4, disc
/// `off_820A4634`), to `sub_823CD580(*(game+0x8C), &packet, 0)` (TU1 0x8243A0DC / disc `sub_824F2240` 0x8247B2D4).
void SendReady(PPCContext& ctx, uint8_t* base, bool accepted, bool left) {
  const uint32_t game = Game(base);
  if (!Plausible(game)) {
    return;
  }
  const Scratch s = Claim(ctx);
  const uint32_t packet = s.data;
  StoreU32(base, packet, Address(0x820A62ACu));
  base[packet + 4u] = accepted ? 1u : 0u;
  base[packet + 5u] = left ? 1u : 0u;
  Call(ctx, base, s.frame, 0x823CD580u, {LoadU32(base, game + 0x8Cu), packet, 0u});
}

void UnreadyLeft(PPCContext& ctx, uint8_t* base, uint32_t h) {
  SetAccepted(base, h + 32u, Address(0x834980C8u), false);
  SendReady(ctx, base, false, true);
}

void UnreadyRight(PPCContext& ctx, uint8_t* base, uint32_t h) {
  SetAccepted(base, h + 144u, Address(0x834980CCu), false);
  SendReady(ctx, base, false, false);
  WriteButtons(ctx, base, h);
}

/// The save picker as this file's stubs left it, for the levers (DispatchCoopPick). Guest tick thread only.
struct Picker {
  uint32_t screen = 0u;
  bool shown = false;
  std::vector<bool> valid;  // per listed save: its header parsed (+24), as the open read it
};
Picker g_picker;

/// The picker's shown setter (TU1 `sub_8243B440`, disc `sub_8247C6F8`; r3 the screen, r4 on). Kept: with r4
/// different from +304, the button writer when hiding (`sub_82439988`, before the store, as the original) and
/// `stb r27,0x130(r28)` (0x8243B4F0 / disc 0x8247C7A8). Dropped: the selector's slide 5, three show/hide and
/// the UI sound. Stated as `@CoopPicker.Shown screen 0|1`.
void SetPickerShown(PPCContext& ctx, uint8_t* base, uint32_t h, bool shown) {
  if (shown == (base[h + 304u] != 0u)) {
    return;
  }
  if (!shown) {
    WriteButtons(ctx, base, h);
  }
  base[h + 304u] = shown ? 1u : 0u;
  g_picker.screen = h;
  g_picker.shown = shown;
  Post("@CoopPicker.Shown", {Hex(h), Bit(shown)});
}

/// The picker's cursor setter (TU1 `sub_82439738`, disc `sub_8247A930`; r3 the screen, r4 the save). Kept:
/// the range test and `stw r28,0x188(r30)` (0x82439854 / disc 0x8247AA4C), answering 1, else 0. The range is
/// the listed saves, `0 <= N < count`: the original's `min(count, 6)` (`blt` 0x82439760 / disc 0x8247A958 and
/// the `-6` clamp after it) bounds only its six-card table `dword_8349814C`, which nothing draws now. Dropped:
/// the two cards' slides, the step sound, the name text `sub_8243B618`. Stated as `@CoopPicker.Cursor`.
bool SetPickerCursor(uint8_t* base, uint32_t h, int32_t save) {
  const int32_t count = static_cast<int32_t>((LoadU32(base, h + 408u) - LoadU32(base, h + 404u)) / 4u);
  if (save < 0 || save >= count) {
    return false;
  }
  StoreU32(base, h + 392u, static_cast<uint32_t>(save));
  Post("@CoopPicker.Cursor", {Hex(h), std::to_string(save)});
  return true;
}

uint32_t OwnSaveIndex(PPCContext& ctx, uint8_t* base, uint32_t frame, uint32_t h) {
  PPCContext own = ctx;
  own.r1.u32 = frame;
  own.r3.u32 = h;
  rex_lhGuiCoopScreen_OwnSaveIndex(own, base);
  return own.r3.u32;
}

}  // namespace

// SetAccepted (TU1 `sub_8243AC48`, disc `sub_8247BF00`): r3 the page's row map, r4 its name prefix, r5 the
// flag. Kept: `stb r5,0x10(r3)` (0x8243AC60 / disc 0x8247BF18), which the ready packets and both receives
// read back. Dropped: the accept group's opacity `sub_82426140(prefix + "...", pres, 50|100)` (0x8243ACB0 /
// disc 0x8247BF68). Stated as `@Coop.Accepted map prefix 0|1`.
REX_EXTERN(rex_lhGuiCoopScreen_SetAccepted) {
  REX_FUNC_PROLOGUE();
  SetAccepted(base, ctx.r3.u32, ctx.r4.u32, (ctx.r5.u32 & 0xFFu) != 0u);
}

// Player one un-ready (TU1 `sub_82439FF8`, disc `sub_8247B1F0`): SetAccepted(h+32, left prefix
// `unk_834980C8` / disc `unk_83497FEC`, 0) (0x8243A01C / 0x8247B214), packet {0, 1} (0x8243A054 / 0x8247B24C).
// Dropped: the accept opacities `sub_824398B8`.
REX_EXTERN(rex_lhGuiCoopScreen_UnreadyLeft) {
  REX_FUNC_PROLOGUE();
  UnreadyLeft(ctx, base, ctx.r3.u32);
}

// Player two ready (TU1 `sub_8243A078`, disc `sub_8247B270`): SetAccepted(h+144, right prefix `unk_834980CC` /
// disc `unk_83497FF0`, 1) (0x8243A0A4 / 0x8247B29C), packet {1, 0} (`li r9,1` / `li r7,0`, 0x8243A0DC /
// 0x8247B2D4), the button writer (0x8243A120). Dropped: the load group's 50 % `sub_82426140` (0x8243A110 /
// 0x8247B308), the accept opacities.
REX_EXTERN(rex_lhGuiCoopScreen_ReadyRight) {
  REX_FUNC_PROLOGUE();
  const uint32_t h = ctx.r3.u32;
  SetAccepted(base, h + 144u, Address(0x834980CCu), true);
  SendReady(ctx, base, true, false);
  WriteButtons(ctx, base, h);
}

// Player two un-ready (TU1 `sub_8243A148`, disc `sub_8247B340`): SetAccepted(h+144, right prefix, 0)
// (0x8243A174 / 0x8247B36C), packet {0, 0} (0x8243A1A8 / 0x8247B3A0), the button writer. Dropped: the 100 %
// opacity, the accept opacities.
REX_EXTERN(rex_lhGuiCoopScreen_UnreadyRight) {
  REX_FUNC_PROLOGUE();
  UnreadyRight(ctx, base, ctx.r3.u32);
}

// Slot +4 (TU1 `sub_82435248`, disc `sub_82476468`): one UI sound (`sub_82371E80(&event, G, 0x83497DD0, 0)`
// 0x8243526C / 0x8247648C) and its release. Nothing kept.
REX_EXTERN(rex_lhGuiCoopScreen_OpenSound) {
  REX_FUNC_PROLOGUE();
  (void)ctx;
  (void)base;
}

// The accept groups' opacities (TU1 `sub_824398B8`, disc `sub_8247AAB0`): with +298, two
// `sub_82426140(group, pres, 50|100)` by each page's accepted byte — drawing only. Nothing kept (each
// page's accepted is `@Coop.Accepted`).
REX_EXTERN(rex_lhGuiCoopScreen_AcceptOpacities) {
  REX_FUNC_PROLOGUE();
  (void)ctx;
  (void)base;
}

// The button writer (TU1 `sub_82439988`, disc `sub_8247AB80`; r3 the screen) — see WriteButtons.
REX_EXTERN(rex_lhGuiCoopScreen_WriteButtons) {
  REX_FUNC_PROLOGUE();
  WriteButtons(ctx, base, ctx.r3.u32);
}

// The connecting line (TU1 `sub_82437810`, disc `sub_82478A30`) — see SetConnecting.
REX_EXTERN(rex_lhGuiCoopScreen_SetConnecting) {
  REX_FUNC_PROLOGUE();
  (void)base;
  SetConnecting(ctx.r3.u32, (ctx.r4.u32 & 0xFFu) != 0u);
}

// The peer arrived (TU1 `sub_824379D8`, disc `sub_82478BF8`; r3 the screen). Kept, in its order: the button
// writer (`bl sub_82439988` 0x82437AE4 / disc 0x82478D04), the connecting line with
// `+296 == 0` (`bl sub_82437810` 0x82437AF8 / disc 0x82478D18),, and with +296 the henchman's preview figure
// `bl lhCoopScreen_SpawnPreviewMannequin` (0x82437B0C / disc 0x82478D2C). Dropped: the partner's gamer-card
// widget `sub_8281E7B8` (0x82437AA4 / disc `sub_82840878` 0x82478CC4) and its store at +260.
REX_EXTERN(rex_lhGuiCoopScreen_PeerArrived) {
  REX_FUNC_PROLOGUE();
  PeerArrived(ctx, base, ctx.r3.u32);
}

// ---- OnEnter (vtable +8) ---------------------------------------------------------------------------------

// OnEnter (TU1 `sub_824353E0`, disc `sub_82476600`; r3 the screen). Kept, in its order (TU1 | disc):
//  - +388 = 0, +272 = +273 = 1, +296 = 0 (`stw r27,0x184` / `stb r25,0x110` / `0x111` / `stb r27,0x128`,
//    0x82435424..0x82435430 | 0x82476644..);
//  - +297: the entity in the players' slot `*(*(*(game+0x58)+4))` has a render object with flag 0x40 (`bl
//    lhEntity_GetRenderObject` 0x82435444, `lbz r11,0x90(r26); rlwinm 0,25,25`, `stb r10,0x129(r31)` 0x82435470 |
//    0x82476690);
//  - the expression meter off: `M = *(*(G+0x20)+0x2C)`, M+2 = 1, M+0x24 = M+0x25 = 0, `bl sub_823D1458`
//    (0x8243547C..0x82435488 | `sub_824F1198` 0x824766A8; U2);
//  - +270: the same slot's model has flag 0x40 and `sub_824352A0(h, model)` (0x824354D8 | `sub_824764C0`), `stb
//    r11,0x10E` 0x824354F4 | 0x82476714;
//  - +298 = 0, +271 = +270 and the level is not `*dword_8349816C` / disc `dword_834980F0` (`strcmpi` 0x824355DC,
//    `stb r27,0x12A` / `stb r11,0x10F` 0x8243560C / 0x82435610 | 0x8247682C / 0x82476830);
//  - with +297: +298 = 1 when the render object's component 122 has `Lua_Age_GetAgeGroup` 1 (0x82435728 |
//    0x82476948), +270 is clear (`cmplwi r5,0` 0x82435734 — r5 still +270: the age group is a leaf that leaves r5)
//    and the level is `*dword_834981D0` / disc `dword_834980F4` (`stb r25,0x12A` 0x82435770 | 0x82476990);
//  - without +297 the gold and experience splits `flt_833193D4` / `flt_833193D8` (disc `flt_83319100` /
//    `flt_83319104`) = 0.5 (0x82435790 / 0x82435794);
//  - the two slider rows (SliderRow, without their labels — the user's Q2), P1 row 0 `sub_829C0438(h+32, 0)`
//    (0x8243585C | `sub_828D8FF0`);
//  - the default henchman `sub_824380D0(h)` → `dword_83496BB4` / disc `dword_83496A00` (0x82435864 / 0x8243587C);
//    +299 = 0, and with +297 +299 = `sub_824352A0(h, render object)` differs from +270 (0x82435884..0x824358CC);
//  - the three pickbox rows as they are (`sub_82435FC0` / `sub_82436178` / `sub_82436360`, 0x82435900 / 0x8243592C /
//    0x82435958 | `sub_824771E0` / `sub_82477398` / `sub_82477580`: Init, options, SetIndex, SetEnabled — the
//    widgets' own statements), P2 row 0 (0x82435964 | 0x82476B84);
//  - +268 = 0, +269 = 1 — two bytes, `stb r27,0x10C` / `stb r25,0x10D` (0x8243597C / 0x82435980 | 0x82476B9C /
//    0x82476BA0);
//  - +48 = +160 = 0 (`stb r27,0x30` / `stb r27,0xA0`, 0x824359F4 / 0x824359F8 | 0x82476C14 / 0x82476C18);
//  - the role on `game+0x11C` (0x82435A4C) and `net+0x34` / `+0x36` (0x82435A70 / 0x82435A7C): local —
//    +288 = `dword_83496AF8` (`sub_82437498`), +300 = player two's record +40 or -1 (`sub_824376D8`:
//    `sub_82264230(*(game+156), 2)`); joiner — +300 = `dword_83496AF8` and the connecting line off
//    (`sub_82437B18` → `sub_82437810(h, 0)`); host — +288 = `dword_83496AF8`, then the peer arrived
//    (`sub_824379D8`: the writer and the connecting line on);
//  - +492 = 1 (`stb r25,0x1EC` 0x82435AC0 | 0x82476CE0);
//  - the save list `sub_8243AD48(h, 0)` when `!+297 || (+298 && local)` (0x82435B0C | 0x82476D2C);
//  - the button writer (0x82435B14 | 0x82476D34).
// Dropped: vf+4's sound (0x82435400), the root slide (0x82435978), the ale-bottle hash pair (0x824359CC /
// 0x824359E8, results unused; U3), the gamer-card destroys at +264 / +260 (nothing creates them now) and the four
// cards the role helpers made (`sub_828828B8`, `sub_8281E7B8`), the slide `sub_82426C40` in `sub_824376D8`, the
// accept opacities, the reject text (0x82435B60). The string refcounts the original's level copy takes and gives
// back (0x82435504, the final Dtor) cancel and are not taken.
// Stated: `@Coop.Enter screen role p2 hero child childLevel changed user1 user2` (role 0 local, 1 host, 2 joiner;
// +297, +298, +270, +271, +299, +288, +300), before the writer states the prompts.
REX_EXTERN(rex_lhGuiCoopScreen_OnEnter) {
  REX_FUNC_PROLOGUE();
  const uint32_t h = ctx.r3.u32;
  const uint32_t game = Game(base);
  const uint32_t gui = Gui(base);
  if (!Plausible(game) || !Plausible(gui)) {
    return;
  }
  const Scratch s = Claim(ctx);
  const uint32_t pres = BookPresentation(base);

  StoreU32(base, h + 388u, 0u);
  base[h + 272u] = 1u;
  base[h + 273u] = 1u;
  base[h + 296u] = 0u;

  const auto two = [&]() {
    const uint32_t players = LoadU32(base, game + 0x58u);
    const uint32_t slot = Plausible(players) ? LoadU32(base, players + 4u) : 0u;
    return Plausible(slot) ? LoadU32(base, slot) : 0u;
  };
  const uint32_t render = Call(ctx, base, s.frame, 0x828E5A78u, {two()});
  base[h + 297u] = Plausible(render) && (base[render + 0x90u] & 0x40u) != 0u ? 1u : 0u;

  const uint32_t meter_owner = LoadU32(base, gui + 0x20u);
  const uint32_t meter = Plausible(meter_owner) ? LoadU32(base, meter_owner + 0x2Cu) : 0u;
  if (Plausible(meter)) {
    base[meter + 2u] = 1u;
    base[meter + 0x24u] = 0u;
    base[meter + 0x25u] = 0u;
    Call(ctx, base, s.frame, 0x823D1458u, {meter});
  }

  const uint32_t model = Call(ctx, base, s.frame, 0x8222C1B8u, {two()});
  const bool shaped = Plausible(model) && (base[model + 0x90u] & 0x40u) != 0u;
  base[h + 270u] = shaped && (Call(ctx, base, s.frame, 0x824352A0u, {h, model}) & 0xFFu) != 0u ? 1u : 0u;

  const std::string level = LevelName(ctx, base, s.frame, game);
  const bool child_level =
      base[h + 270u] != 0u && !SameIgnoringCase(level, RepChars(base, LoadU32(base, Address(0x8349816Cu))));
  base[h + 298u] = 0u;
  base[h + 271u] = child_level ? 1u : 0u;
  if (base[h + 297u] != 0u) {
    const uint32_t age = ComponentOf(base, render, 122u);
    if (age != 0u && Call(ctx, base, s.frame, 0x821C2A18u, {age}) == 1u && base[h + 270u] == 0u &&
        SameIgnoringCase(level, RepChars(base, LoadU32(base, Address(0x834981D0u))))) {
      base[h + 298u] = 1u;
    }
  }

  if (base[h + 297u] == 0u) {
    refii::mods::StoreF32(base, Address(0x833193D8u), 0.5f);
    refii::mods::StoreF32(base, Address(0x833193D4u), 0.5f);
  }

  bool rows = SliderRow(ctx, base, s, h, 0u, pres, 0x834980A8u, 0x833193D4u);
  rows = SliderRow(ctx, base, s, h, 1u, pres, 0x834980ACu, 0x833193D8u) && rows;
  Call(ctx, base, s.frame, 0x829C0438u, {h + 32u, 0u});

  const uint32_t appearance = Call(ctx, base, s.frame, 0x824380D0u, {h});
  base[h + 299u] = 0u;
  StoreU32(base, Address(0x83496BB4u), appearance);
  if (base[h + 297u] != 0u) {
    const bool changed = (Call(ctx, base, s.frame, 0x824352A0u, {h, render}) & 0xFFu) != 0u;
    base[h + 299u] = changed != (base[h + 270u] != 0u) ? 1u : 0u;
  }

  const uint32_t pickbox_builders[3][2] = {{0x82435FC0u, 0x834980B4u}, {0x82436178u, 0x834980B8u},
                                           {0x82436360u, 0x834980BCu}};
  for (uint32_t key = 0; key < 3u; ++key) {
    const uint32_t handle = Call(ctx, base, s.frame, 0x829C18B8u, {s.data + 0x40u, h + 144u, key});
    rows = (Call(ctx, base, s.frame, pickbox_builders[key][0],
                 {h, handle, pres, Address(pickbox_builders[key][1]), LoadU32(base, Address(0x83496BB4u))}) &
            0xFFu) != 0u &&
           rows;
  }
  Call(ctx, base, s.frame, 0x829C0438u, {h + 144u, 0u});
  if (!rows) {
    REXLOG_WARN("Refii co-op screen: 0x{:08X} — a row widget's Init answered 0: its value is not held (+12 clear)",
                h);
  }

  base[h + 268u] = 0u;
  base[h + 269u] = 1u;
  base[h + 48u] = 0u;
  base[h + 160u] = 0u;

  const uint32_t user = LoadU32(base, Address(0x83496AF8u));
  const uint32_t net = LoadU32(base, game + 0x8Cu);
  const bool local = LoadU32(base, game + 0x11Cu) == 2u;
  const bool joiner = !local && Plausible(net) && base[net + 0x34u] != 0u && base[net + 0x36u] != 0u;
  if (local) {
    StoreU32(base, h + 288u, user);
    const uint32_t record = Call(ctx, base, s.frame, 0x82264230u, {LoadU32(base, game + 156u), 2u});
    StoreU32(base, h + 300u, Plausible(record) ? LoadU32(base, record + 40u) : 0xFFFFFFFFu);
  } else if (joiner) {
    StoreU32(base, h + 300u, user);
    SetConnecting(h, false);
  } else {
    StoreU32(base, h + 288u, user);
  }

  Post("@Coop.Enter", {Hex(h), local ? "0" : joiner ? "2" : "1", Bit(base[h + 297u] != 0u), Bit(base[h + 298u] != 0u),
                       Bit(base[h + 270u] != 0u), Bit(base[h + 271u] != 0u), Bit(base[h + 299u] != 0u),
                       std::to_string(static_cast<int32_t>(LoadU32(base, h + 288u))),
                       std::to_string(static_cast<int32_t>(LoadU32(base, h + 300u)))});
  if (!local && !joiner) {
    PeerArrived(ctx, base, h);
  }

  base[h + 492u] = 1u;
  g_figures_screen = h;
  g_figures_clock = 0.0f;
  if (base[h + 297u] == 0u || (base[h + 298u] != 0u && local)) {
    PPCContext list = ctx;
    list.r1.u32 = s.frame;
    list.r3.u32 = h;
    list.r4.u32 = 0u;
    rex_lhGuiCoopScreen_ListPickerSaves(list, base);
  }
  WriteButtons(ctx, base, h);
  REXLOG_INFO("Refii co-op screen: 0x{:08X} entered ({}, player two {}{}{})", h,
              local ? "local" : joiner ? "joiner" : "host", base[h + 297u] != 0u ? "present" : "absent",
              base[h + 298u] != 0u ? ", a hero" : "", base[h + 270u] != 0u ? ", a child" : "");
}

// ---- Update (vtable +16), Finish, OnExit (vtable +36) ------------------------------------------------------

// Update (TU1 `sub_82436548`, disc `sub_82477768`; r3 the screen). Kept, in its order (TU1 | disc):
//  - the commit: `!+268 && +48 && +160` (0x824365B4..) → `sub_82437168(h)` (0x824365DC | `sub_82478388` 0x824777FC),
//    then Finish (0x824365E4 | 0x82477804);
//  - the settings sync: the host (`net+52 && net+53`) with +272, or the joiner (`net+52 && net+54`) with +273 →
//    `{off_820A62A0 | off_820A4628, gold, experience, -, appearance, melee, ranged, +44, +156}` (the two sliders'
//    +40, the three getters `sub_82436ED8` / `sub_82436FC0` / `sub_82437020`) → `sub_8234AC00(net, &packet, 0)`
//    (0x824367A8 | `sub_8232D230` 0x824779C8), then +272 = +273 = 0 (0x824367B4 / 0x824367B8 | 0x824779D4 / D8);
//  - with +268 clear: the peer — the online host (`game+0x11C == 1`, `net+52 && net+53`) waits for
//    `net+221 ? net+241 : 1`, then +296 = 1 (0x82436844) and the peer arrived (0x8243684C | 0x82477A6C); everyone
//    else +296 = 1 (0x82436854 | 0x82477A74). Stated `@Coop.Peer screen 1` when +296 is set;
//  - the figures, by the clock above: player one's figure size `sub_82438438(h, model, anchor, pres)` (0x82436A10 |
//    `sub_82479658`), its preview `sub_826D7650(*(G+8), model, anchor)` (0x82436A2C | `sub_823FD238`) filed as
//    "playerone", ticket → +280 (`stw r10,0x118(r31)` 0x82436A4C | 0x82477C6C, the record's +12 = pres), local or
//    joiner → `lhCoopScreen_SpawnPreviewMannequin(h)` (0x82436A94 | 0x82477CB4), +492 = 0 (0x82436A98 | 0x82477CB8);
//    the anchor is the element `unk_83498108` / disc `unk_8349802C` names; the model `lhEntity_GetModel` of the same
//    players' slot the OnEnter reads (0x824369F0), passed untested as the original does;
//  - closing (+268): +256 -= dt; at <= 0 `lhGuiManager_ExitScreen(QM, sub_822A5BF8(*(QM+0x34)) == 0)` (0x82436AD4 /
//    0x82436AEC | `sub_822A59B8` / 0x82477D0C) and +256 = 0; then "PubGameQuery" off the pub-game manager
//    `sub_823A2560` / `sub_823A2478` (0x82436B1C / 0x82436B58 | `sub_823DBD48` / `sub_823DBC60`) and, with a local
//    player's entity (`sub_821C7CE0` / `sub_8229EE78`), its position (vf+0x40 of its +0x7C) and
//    `sub_82279B80(*(*(*(game+0x58)+4)+0x10), 36, &position, entity, 0, 101, 0)` (0x82436BC8 | `sub_82279A40`);
//  - +388++ (0x82436BD4 | 0x82477DF4).
// Dropped: the base child tick `sub_826D5D00` (0x82436564), the two pages' repeat filters' ticks `sub_822CFC78`
// (0x8243656C / 0x82436574) and the picker's repeat timers +464 / +468 (the input stub paces nothing: Godot sends
// one action per step), the percent texts `sub_82436D90` ×2 (and with them the
// two row handles they released), the tick-3 nudge (`+388 == 3`, local: SetValue 0.01 and back, 0x82436660..
// 0x82436684; U1), the panel rotations `sub_8243ACD8` ×2, the gamer-card ticks `sub_8281EEC8` / `sub_8281EC10`, the
// spot lights `sub_82435B98` (0x82436900), the gamer-card overlay under the root's `>= 1000` (0x82436960).
REX_EXTERN(rex_lhGuiCoopScreen_Update) {
  REX_FUNC_PROLOGUE();
  const uint32_t h = ctx.r3.u32;
  const uint32_t game = Game(base);
  const uint32_t gui = Gui(base);
  if (!Plausible(game) || !Plausible(gui)) {
    return;
  }
  const Scratch s = Claim(ctx);
  const float dt = GuiDelta(base);

  if (base[h + 268u] == 0u && base[h + 48u] != 0u && base[h + 160u] != 0u) {
    Call(ctx, base, s.frame, 0x82437168u, {h});
    Finish(ctx, base, h);
  }

  const uint32_t net = LoadU32(base, game + 0x8Cu);
  const bool session = Plausible(net) && base[net + 52u] != 0u;
  const bool host = session && base[net + 53u] != 0u;
  const bool joiner = session && base[net + 54u] != 0u;
  if ((host && base[h + 272u] != 0u) || (joiner && base[h + 273u] != 0u)) {
    const uint32_t packet = s.data;
    StoreU32(base, packet, Address(0x820A62A0u));
    refii::mods::StoreF32(base, packet + 4u, SliderValue(ctx, base, s, h, 0u));
    refii::mods::StoreF32(base, packet + 8u, SliderValue(ctx, base, s, h, 1u));
    StoreU32(base, packet + 12u, 0u);
    StoreU32(base, packet + 16u, Call(ctx, base, s.frame, 0x82436ED8u, {h}));
    StoreU32(base, packet + 20u, Call(ctx, base, s.frame, 0x82436FC0u, {h}));
    StoreU32(base, packet + 24u, Call(ctx, base, s.frame, 0x82437020u, {h}));
    StoreU32(base, packet + 28u, LoadU32(base, h + 44u));
    StoreU32(base, packet + 32u, LoadU32(base, h + 156u));
    Call(ctx, base, s.frame, 0x8234AC00u, {net, packet, 0u});
    base[h + 272u] = 0u;
    base[h + 273u] = 0u;
  }

  if (base[h + 268u] == 0u) {
    if (base[h + 296u] == 0u) {
      if (LoadU32(base, game + 0x11Cu) == 1u && host) {
        const bool ready = base[net + 221u] != 0u ? base[net + 241u] != 0u : true;
        if (ready) {
          base[h + 296u] = 1u;
          Post("@Coop.Peer", {Hex(h), "1"});
          PeerArrived(ctx, base, h);
        }
      } else {
        base[h + 296u] = 1u;
        Post("@Coop.Peer", {Hex(h), "1"});
      }
    }

    if (base[h + 492u] != 0u) {
      if (g_figures_screen != h) {
        g_figures_screen = h;
        g_figures_clock = 0.0f;
      }
      g_figures_clock += dt;
      if (g_figures_clock >= 0.5f) {
        const uint32_t pres = BookPresentation(base);
        const uint32_t anchor = Element(ctx, base, s.frame, s.data + 0x80u, 0x83498108u, pres);
        const uint32_t players = LoadU32(base, game + 0x58u);
        const uint32_t slot = Plausible(players) ? LoadU32(base, players + 4u) : 0u;
        const uint32_t model = Call(ctx, base, s.frame, 0x8222C1B8u, {Plausible(slot) ? LoadU32(base, slot) : 0u});
        if (model == 0u) {
          REXLOG_WARN("Refii co-op screen: 0x{:08X} builds its figures with hero one's model EMPTY (as the original, "
                      "untested)", h);
        }
        Call(ctx, base, s.frame, 0x82438438u, {h, model, anchor, pres});
        const char* outer = refii::vfs::SetPreviewFigureRole("playerone");
        const uint32_t record = Call(ctx, base, s.frame, 0x826D7650u, {LoadU32(base, gui + 8u), model, anchor});
        refii::vfs::SetPreviewFigureRole(outer);
        uint32_t ticket = 0xFFFFFFFFu;
        if (record != 0u) {
          ticket = LoadU32(base, record + 16u);
          StoreU32(base, record + 12u, pres);
        }
        StoreU32(base, h + 280u, ticket);
        if (LoadU32(base, game + 0x11Cu) == 2u || joiner) {
          PPCContext work = ctx;
          work.r1.u32 = s.frame;
          work.r3.u32 = h;
          rex_lhCoopScreen_SpawnPreviewMannequin(work, base);
        }
        base[h + 492u] = 0u;
        REXLOG_INFO("Refii co-op screen: 0x{:08X} built its figures after {:.2f} s (hero one's model {:08X})", h,
                    g_figures_clock, model);
      }
    }
  }

  if (base[h + 268u] != 0u) {
    const uint32_t qm = LoadU32(base, gui + 0x1Cu);
    const float left = refii::mods::LoadF32(base, h + 256u) - dt;
    refii::mods::StoreF32(base, h + 256u, left);
    if (left <= 0.0f) {
      const bool busy = (Call(ctx, base, s.frame, 0x822A5BF8u, {LoadU32(base, qm + 0x34u)}) & 0xFFu) != 0u;
      Call(ctx, base, s.frame, 0x8236ED98u, {qm, busy ? 0u : 1u});
      refii::mods::StoreF32(base, h + 256u, 0.0f);
    }
    const uint32_t name = s.data + 0x40u;
    MakeString(ctx, base, s.frame, name, s.data + 0x50u, "PubGameQuery");
    const bool queried = (Call(ctx, base, s.frame, 0x823A2560u, {LoadU32(base, qm + 0x34u), name}) & 0xFFu) != 0u;
    DropString(ctx, base, s.frame, name);
    if (queried) {
      MakeString(ctx, base, s.frame, name, s.data + 0x50u, "PubGameQuery");
      Call(ctx, base, s.frame, 0x823A2478u, {LoadU32(base, qm + 0x34u), name});
      DropString(ctx, base, s.frame, name);
      const uint32_t player = Call(ctx, base, s.frame, 0x821C7CE0u, {gui});
      const uint32_t entity = player != 0u ? Call(ctx, base, s.frame, 0x8229EE78u, {player}) : 0u;
      if (entity != 0u) {
        const uint32_t placed = LoadU32(base, entity + 0x7Cu);
        const uint32_t position = s.data + 0x80u;
        PPCContext where = ctx;
        where.r1.u32 = s.frame;
        where.r3.u32 = position;
        where.r4.u32 = placed;
        refii::mods::CallGuest(where, base, LoadU32(base, LoadU32(base, placed) + 0x40u));
        const uint32_t players = LoadU32(base, game + 0x58u);
        const uint32_t slot = Plausible(players) ? LoadU32(base, players + 4u) : 0u;
        Call(ctx, base, s.frame, 0x82279B80u,
             {Plausible(slot) ? LoadU32(base, slot + 0x10u) : 0u, 36u, position, entity, 0u, 101u, 0u});
      }
    }
  }
  StoreU32(base, h + 388u, LoadU32(base, h + 388u) + 1u);
}

namespace {

void Finish(PPCContext& ctx, uint8_t* base, uint32_t h) {
  if (base[h + 268u] != 0u) {
    return;
  }
  const uint32_t game = Game(base);
  const uint32_t gui = Gui(base);
  if (!Plausible(game) || !Plausible(gui)) {
    return;
  }
  const Scratch s = Claim(ctx);
  const uint32_t net = LoadU32(base, game + 0x8Cu);
  if (base[h + 297u] == 0u && Plausible(net) && base[net + 52u] != 0u && base[net + 54u] != 0u) {
    const uint32_t fader = LoadU32(base, gui + 0x40u);
    base[fader + 0x2Cu] = 1u;
    PPCContext fade = ctx;
    fade.r1.u32 = s.frame;
    fade.r3.u32 = fader;
    fade.r4.u32 = Address(0x83497BF4u);
    fade.f1.f64 = 6.0;
    refii::mods::CallGuest(fade, base, Address(0x823CE950u));
  }
  if (base[h + 304u] != 0u) {
    SetPickerShown(ctx, base, h, false);
  }
  base[h + 268u] = 1u;
  refii::mods::StoreF32(base, h + 256u, 1.0f);
  base[h + 269u] = 0u;
  Post("@Coop.Closing", {Hex(h)});

  if (LoadU32(base, game + 0x11Cu) != 2u || (base[h + 297u] != 0u && base[h + 298u] == 0u)) {
    return;
  }
  const uint32_t record = Call(ctx, base, s.frame, 0x82264230u, {LoadU32(base, game + 0x9Cu), 2u});
  if (Plausible(record)) {
    const uint32_t user = LoadU32(base, record + 0x28u);
    const bool signed_in = user < 32u && ((1u << user) & LoadU32(base, Address(0x83496A70u))) != 0u;
    base[record + 0x40u] = signed_in ? 1u : 0u;
    if (!signed_in) {
      StoreU32(base, record + 0x38u, 0u);
      StoreU32(base, record + 0x3Cu, 0u);
    } else {
      const uint32_t info = s.data;
      for (uint32_t i = 0; i < 0x28u; i += 4u) {
        StoreU32(base, info + i, 0u);
      }
      if (Call(ctx, base, s.frame, 0x82CC3920u, {user, 2u, info}) == 0u) {
        StoreU32(base, record + 0x38u, LoadU32(base, info));
        StoreU32(base, record + 0x3Cu, LoadU32(base, info + 4u));
      }
      if (base[h + 298u] != 0u) {
        const uint32_t hero = Call(ctx, base, s.frame, 0x8229EE78u, {record});
        if (Plausible(hero) && (base[hero + 0x90u] & 0x40u) != 0u) {
          const uint32_t saved = ComponentOf(base, hero, 57u);
          if (saved != 0u) {
            Call(ctx, base, s.frame, 0x824DF018u, {saved});
          }
        }
      }
    }
  }
  const uint32_t qm = LoadU32(base, gui + 0x1Cu);
  if (LoadU32(base, qm + 40u) == 2u) {
    Call(ctx, base, s.frame, 0x8236FF58u, {qm});
  }
  if (LoadU32(base, qm + 40u) == 3u) {
    Call(ctx, base, s.frame, 0x8236FF58u, {qm});
  }
}

}  // namespace

// Finish (TU1 `sub_8243A4D0`, disc `sub_8247B6C8`; 7 guest callers). Kept (TU1 | disc): the gate `lbz r11,0x10C`
// (0x8243A4E0 | 0x8247B6D8); without +297 on the joiner, the fader `*(G+0x40)` +0x2C = 1 (`stb r26,0x2C(r3)`
// 0x8243A55C | 0x8247B754) and `sub_823CE950(fader, byte_83497BF4, 6.0)` (0x8243A560 | `sub_823B3E00`,
// `byte_834977E4`; constant `flt_820992C8` = 6.0); the picker's close with +304; +268 = 1, +256 = 1.0, +269 = 0
// (`stb r26,0x10C` / `stfs f0,0x100` / `stb r28,0x10D` 0x8243A5C0..C8 | 0x8247B7B8..C0); in local co-op with
// `!+297 || +298`: player two's record `sub_82264230(*(game+0x9C), 2)` (0x8243A610 | `sub_822641F0`) +0x40 = its
// user signed in (`dword_83496A70` | `dword_834968D8`, `stb r6,0x40(r31)` 0x8243A644), +0x38 = 0 when not (`std
// r28,0x38` 0x8243A650), else the XUID from `XUserGetSigninInfo(user, 2, &info)` (0x8243A678 | 0x8247B870, the
// import thunk sub_82CC3920 | sub_82CBD0D0; `std r11,0x38` 0x8243A688), and with +298 the hero's component 57 (presence
// bit 25 of +0x28) → `sub_824DF018` (0x8243A7E4 | `sub_824A5788`); `ClearModalState(QM)` for QM+40 == 2 and == 3
// (0x8243A7FC / 0x8243A814). Dropped: the root slide (0x8243A594), the close sound `sub_82371E80` (0x8243A5AC), the
// overlay return `sub_82439EC0` (0x8243A81C; +496 is never set). Stated `@Coop.Closing`.
REX_EXTERN(rex_lhGuiCoopScreen_Finish) {
  REX_FUNC_PROLOGUE();
  Finish(ctx, base, ctx.r3.u32);
}

// OnExit (TU1 `sub_82435DA8`, disc `sub_82476FC8`). Kept: the base exit `sub_826D5C30(h)` (0x82435DB8 |
// `sub_82583490`), the two figures' removes `sub_826D7E90(*(G+8), h+280)` / `(…, h+284)` (0x82435DCC / 0x82435DDC |
// `sub_823FDA78`; each a `@Preview.Remove`), +472 = +476 = -1. Dropped: the light handles' returns (nothing took one:
// the spot lights are not built) and the overlay return `sub_82439EC0`. Stated `@Coop.Exit`.
REX_EXTERN(rex_lhGuiCoopScreen_OnExit) {
  REX_FUNC_PROLOGUE();
  const uint32_t h = ctx.r3.u32;
  const uint32_t gui = Gui(base);
  const Scratch s = Claim(ctx);
  Call(ctx, base, s.frame, 0x826D5C30u, {h});
  if (Plausible(gui)) {
    Call(ctx, base, s.frame, 0x826D7E90u, {LoadU32(base, gui + 8u), h + 280u});
    Call(ctx, base, s.frame, 0x826D7E90u, {LoadU32(base, gui + 8u), h + 284u});
  }
  StoreU32(base, h + 472u, 0xFFFFFFFFu);
  StoreU32(base, h + 476u, 0xFFFFFFFFu);
  g_figures_screen = 0u;
  Post("@Coop.Exit", {Hex(h)});
}

// ---- OnScreenAction (vtable +24), OnModalAnswer (vtable +28), the levers ---------------------------------

namespace {

void Leave(PPCContext& ctx, uint8_t* base, const Scratch& s, uint32_t h, bool left) {
  Finish(ctx, base, h);
  if (left) {
    UnreadyLeft(ctx, base, h);
  } else {
    UnreadyRight(ctx, base, h);
  }
  const uint32_t net = LoadU32(base, Game(base) + 0x8Cu);
  Call(ctx, base, s.frame, 0x822C3F50u, {net, 1u});
  Call(ctx, base, s.frame, 0x82182C30u, {net, 1u});
  Call(ctx, base, s.frame, 0x82439590u, {h});
}

/// Player one's page (TU1 `sub_82438A08`, disc `sub_82479C28`; only caller this slot). Kept: accepted (+48) → only 37,
/// the un-ready (0x82438A40); 28 / 29 the row up / down in range `sub_829C0438(h+32, row ∓ 1)` (0x82438B9C /
/// 0x82438C2C) and +272 = 1; 30 / 31 the row widget's own step (StepSlider) and +272 = 1 when it took it (the
/// default arm's `bctrl` vf+8 0x82438CCC, LABEL_26); 36 SetAccepted(h+32, 1) and the packet {1, 1} (0x82438AAC / 0x82438AE0);
/// 37 without +298 the leave (0x82438B04..0x82438B3C). Dropped: the repeat filter `sub_828818E8` (0x82438A20) and
/// the filter's timings the row's +16 / +20 feed it, the step sounds, the accept opacities; 38's gamer card
/// `sub_82CC2E98` (only when +496 != -1, which nothing sets).
void PageOne(PPCContext& ctx, uint8_t* base, const Scratch& s, uint32_t h, uint32_t code) {
  if (base[h + 48u] != 0u) {
    if (code == 37u) {
      UnreadyLeft(ctx, base, h);
    }
    return;
  }
  const int32_t row = static_cast<int32_t>(LoadU32(base, h + 44u));
  switch (code) {
    case 28u:
    case 29u: {
      const int32_t to = code == 28u ? row - 1 : row + 1;
      if ((code == 28u && row > 0) || (code == 29u && row < 1)) {
        Call(ctx, base, s.frame, 0x829C0438u, {h + 32u, static_cast<uint32_t>(to)});
      }
      base[h + 272u] = 1u;
      break;
    }
    case 36u:
      SetAccepted(base, h + 32u, Address(0x834980C8u), true);
      SendReady(ctx, base, true, true);
      break;
    case 37u:
      if (base[h + 298u] == 0u) {
        Leave(ctx, base, s, h, true);
      }
      break;
    case 38u:
      break;
    default: {
      const Row slider = RowWidget(ctx, base, s, h + 32u, static_cast<uint32_t>(row));
      const bool stepped = StepSlider(ctx, base, s, slider.widget, code);
      Release(ctx, base, s, slider);
      if (stepped) {
        base[h + 272u] = 1u;
      }
      break;
    }
  }
}

/// Player two's page (TU1 `sub_82438CF8`, disc `sub_82479F18`; only caller this slot). Kept, case by case:
///  - accepted (+160): only 37, the un-ready (0x82438D3C | 0x82479F5C);
///  - the picker shown (+304): 30 / 31 the cursor one save over, stepping over player one's own (`bl sub_82439630`
///    0x82438E00 | 0x82479FFC) through the cursor setter; 36 commits — TU1 only when the save's header parsed (`lbz
///    r9,0x18(r10)` 0x82438DB4; the disc page has no test, `bl sub_8247C1B0` 0x82479FC0: the user's Q4) —
///    (`sub_8243AEF8` 0x82438DC4) and closes; 37 closes (0x82438DCC). The left / right pacing on +464 / +468 is dropped;
///  - 28 / 29 refused while +271; the row ∓ 1 in range (`sub_829C0438(h+144, …)` 0x824391D0 / 0x82439288 | 0x8247A3CC /
///    0x8247A484) and +273 = 1;
///  - 36 the warnings — the list cleared `sub_8243C0A0(h+480)` (0x82438F24), 39 "progress won't be saved" when
///    `!+297 || (+298 && local)` and no save chosen (`sub_8243AE90`), 41 "achievements can't be earned" when player two
///    is not signed in, the box 43 text `sub_8243BC48` (0x82439114) in local co-op for a signed-in player two whose
///    profile `sub_82442190` has and `sub_82442200` lacks (game+0x94), then the next warning `sub_824394B0`
///    (0x8243911C | 0x8247A318);
///  - 37 without +298: with no player two the chosen save cleared (`lhCharString_Assign(SaveMgr+4, dword_834A5E78)`,
///    SaveMgr+0x7E8 = -1, 0x82439160 / 0x82439168 | 0x8247A35C), then the leave;
///  - 38 with `sub_8243A318` both pages un-accepted (SetAccepted ×2, no packet, 0x82439320) and the sign-in
///    `sub_82882AD8(+300)` (0x8243933C | `sub_828867C0`); the gamer card otherwise is dropped (+496 is never set);
///  - 39 the save source `sub_8243A3E8` (0x82439384): with one, the list `sub_8243AD48(h, source == 2)` (0x824393A0),
///    then no save → box 40 (`lhGuiManager_OpenModal(QM, sub_82287C28(&w, "GUI_NO_SAVE_GAMES_WARNING"), 2, 40, 1, 0,
///    0)` 0x82439410 | 0x8247A608), else with +292 != -1 the picker's open (0x82439430);
///  - 30 / 31 the focused pickbox's own step (StepPickBox; the default arm's `bctrl` vf+8 0x8243945C) → +273 = 1, and on row 0
///    the henchman's figure `lhCoopScreen_SpawnPreviewMannequin` (0x8243949C | 0x8247A694).
/// Dropped: the repeat filter `sub_828818E8` (0x82438D14 | `sub_82841730`) and its timings, every UI sound.
void PageTwo(PPCContext& ctx, uint8_t* base, const Scratch& s, uint32_t h, uint32_t code) {
  if (base[h + 160u] != 0u) {
    if (code == 37u) {
      UnreadyRight(ctx, base, h);
    }
    return;
  }
  if (base[h + 304u] != 0u) {
    const int32_t cursor = static_cast<int32_t>(LoadU32(base, h + 392u));
    if (code == 30u || code == 31u) {
      const int32_t own = static_cast<int32_t>(OwnSaveIndex(ctx, base, s.frame, h));
      int32_t to = cursor;
      do {
        to += code == 30u ? -1 : 1;
      } while (to == own);
      SetPickerCursor(base, h, to);
    } else if (code == 36u) {
      const uint32_t header = LoadU32(base, h + 452u) + refii::guest::SaveRecordStride() * static_cast<uint32_t>(cursor);
      if (refii::guest::Current() != refii::guest::Build::kTu1 || base[header + 24u] != 0u) {
        PPCContext commit = ctx;
        commit.r1.u32 = s.frame;
        commit.r3.u32 = h;
        rex_lhGuiCoopScreen_CommitPickedSave(commit, base);
        SetPickerShown(ctx, base, h, false);
      }
    } else if (code == 37u) {
      SetPickerShown(ctx, base, h, false);
    }
    return;
  }

  const uint32_t game = Game(base);
  const bool local = LoadU32(base, game + 0x11Cu) == 2u;
  const int32_t row = static_cast<int32_t>(LoadU32(base, h + 156u));
  switch (code) {
    case 28u:
    case 29u:
      if (base[h + 271u] == 0u && ((code == 28u && row > 0) || (code == 29u && row < 2))) {
        Call(ctx, base, s.frame, 0x829C0438u, {h + 144u, static_cast<uint32_t>(code == 28u ? row - 1 : row + 1)});
        base[h + 273u] = 1u;
      }
      break;
    case 36u: {
      Call(ctx, base, s.frame, 0x8243C0A0u, {h + 480u});
      const bool saves = base[h + 297u] == 0u || (base[h + 298u] != 0u && local);
      if (saves && (Call(ctx, base, s.frame, 0x8243AE90u, {h}) & 0xFFu) == 0u) {
        QueueWarning(ctx, base, s, h, 39u, "GUI_COOP_PROGRESS_WONT_BE_SAVED");
      }
      const int32_t user = static_cast<int32_t>(LoadU32(base, h + 300u));
      const auto signed_in = [&]() {
        return user >= 0 && user <= 3 && Call(ctx, base, s.frame, 0x82CC29A0u, {static_cast<uint32_t>(user)}) != 0u;
      };
      if (!signed_in()) {
        QueueWarning(ctx, base, s, h, 41u, "GUI_COOP_ACHIEVEMENTS_CANT_BE_EARNED");
      }
      if (local && signed_in()) {
        const uint32_t saves_manager = LoadU32(base, game + 0x94u);
        if ((Call(ctx, base, s.frame, 0x82442190u, {saves_manager, static_cast<uint32_t>(user)}) & 0xFFu) != 0u &&
            (Call(ctx, base, s.frame, 0x82442200u, {LoadU32(base, game + 0x94u), static_cast<uint32_t>(user)}) &
             0xFFu) == 0u) {
          Call(ctx, base, s.frame, 0x8243BC48u, {h});
        }
      }
      Call(ctx, base, s.frame, 0x824394B0u, {h});
      break;
    }
    case 37u:
      if (base[h + 298u] == 0u) {
        if (base[h + 297u] == 0u) {
          const uint32_t saves_manager = LoadU32(base, game + 0x94u);
          Call(ctx, base, s.frame, 0x822651A0u, {saves_manager + 4u, Address(0x834A5E78u)});
          StoreU32(base, saves_manager + 0x7E8u, 0xFFFFFFFFu);
        }
        Leave(ctx, base, s, h, false);
      }
      break;
    case 38u:
      if ((Call(ctx, base, s.frame, 0x8243A318u, {h}) & 0xFFu) != 0u) {
        SetAccepted(base, h + 32u, Address(0x834980C8u), false);
        SetAccepted(base, h + 144u, Address(0x834980CCu), false);
        PPCContext sign = ctx;
        sign.r1.u32 = s.frame;
        sign.r3.u32 = LoadU32(base, h + 300u);
        rex_lhGuiCoopScreen_SignInPlayerTwo(sign, base);
      }
      break;
    case 39u: {
      const uint32_t source = Call(ctx, base, s.frame, 0x8243A3E8u, {h});
      if (source == 0u) {
        break;
      }
      PPCContext list = ctx;
      list.r1.u32 = s.frame;
      list.r3.u32 = h;
      list.r4.u32 = source == 2u ? 1u : 0u;
      rex_lhGuiCoopScreen_ListPickerSaves(list, base);
      if (((LoadU32(base, h + 408u) - LoadU32(base, h + 404u)) & ~3u) == 0u) {
        const uint32_t narrow = s.data + 0x100u;
        const uint32_t wide = s.data + 0x108u;
        MakeString(ctx, base, s.frame, narrow, s.data + 0x140u, "GUI_NO_SAVE_GAMES_WARNING");
        const uint32_t copied = Call(ctx, base, s.frame, 0x8230E0E8u, {wide, narrow});
        const uint32_t text = Call(ctx, base, s.frame, 0x82287C28u, {s.data + 0x110u, copied});
        PPCContext open = ctx;
        open.r1.u32 = s.frame;
        open.r3.u64 = LoadU32(base, Gui(base) + 0x1Cu);
        open.r4.u64 = text;
        open.r5.u64 = 2u;
        open.r6.u64 = 40u;
        open.r7.u64 = 1u;
        open.r8.u64 = 0u;
        open.r9.u64 = 0u;
        refii::mods::CallGuest(open, base, Address(0x8236FA68u));
        Call(ctx, base, s.frame, 0x821C67F8u, {wide});
      } else if (LoadU32(base, h + 292u) != 0xFFFFFFFFu) {
        PPCContext opener = ctx;
        opener.r1.u32 = s.frame;
        opener.r3.u32 = h;
        rex_lhGuiCoopScreen_OpenSavePicker(opener, base);
      }
      break;
    }
    default: {
      const Row box = RowWidget(ctx, base, s, h + 144u, static_cast<uint32_t>(row));
      const bool stepped = StepPickBox(ctx, base, s, box.widget, code);
      Release(ctx, base, s, box);
      if (stepped) {
        base[h + 273u] = 1u;
        if (row == 0) {
          PPCContext work = ctx;
          work.r1.u32 = s.frame;
          work.r3.u32 = h;
          rex_lhCoopScreen_SpawnPreviewMannequin(work, base);
        }
      }
      break;
    }
  }
}

}  // namespace

// OnScreenAction (TU1 `sub_824389D0`, disc `sub_82479BF0`; r3 the screen, r4 the code, r5 the player). Its gates
// kept: closing (`lbz r11,0x10C(r3); bnelr` 0x824389D0..D8), player one refused while the picker is up (`lbz
// r11,0x130(r3)` 0x824389F0), players other than 1 / 2 ignored (`cmpwi cr6,r5,2; bnelr` 0x824389E4). Its two tail
// calls, the pages, are PageOne / PageTwo above. Codes: 28..31 up / down / left / right, 36 A, 37 B, 38 X, 39 Y; one
// action per step (32..35, the old repeat filter's releases, do nothing).
REX_EXTERN(rex_lhGuiCoopScreen_OnScreenAction) {
  REX_FUNC_PROLOGUE();
  const uint32_t h = ctx.r3.u32;
  const uint32_t code = ctx.r4.u32;
  const uint32_t player = ctx.r5.u32;
  if (base[h + 268u] != 0u || !Plausible(Game(base))) {
    return;
  }
  const Scratch s = Claim(ctx);
  if (player == 1u) {
    if (base[h + 304u] == 0u) {
      PageOne(ctx, base, s, h, code);
    }
  } else if (player == 2u) {
    PageTwo(ctx, base, s, h, code);
  }
  Said("co-op (24)", "OnScreenAction", h, code, player);
}

// OnModalAnswer (TU1 `sub_8243A828`, disc `sub_8247BA20`; r3 the screen, r4 the code, r5 the player). Player two only
// (`cmplwi cr6,r5,2` 0x8243A838). A (36): with box 39 up (`QM+0x2C`) the chosen save cleared
// (`lhCharString_Assign(SaveMgr+4, dword_834A5E78)` 0x8243A8B8 | 0x8247BAB0, SaveMgr+0x7E8 = -1); the box answered
// (`sub_8236FEC8(QM, *(QM+0x28))` 0x8243A8D0 | `sub_823380C0`, which always matches: AnswerBox, without its select sound);
// unless box 40, the next warning `sub_824394B0` (0x8243A8E0). B (37) with mode 3: the box answered
// (`sub_8236FE38(QM, 3)` 0x8243A870 | `sub_82338030`, without its cancel sound) and the list cleared `sub_8243C0A0(h+480)`
// (0x8243A878).
REX_EXTERN(rex_lhGuiCoopScreen_OnModalAnswer) {
  REX_FUNC_PROLOGUE();
  const uint32_t h = ctx.r3.u32;
  const uint32_t code = ctx.r4.u32;
  if (ctx.r5.u32 != 2u) {
    return;
  }
  const uint32_t qm = LoadU32(base, Gui(base) + 0x1Cu);
  const Scratch s = Claim(ctx);
  if (code == 36u) {
    const uint32_t box = LoadU32(base, qm + 0x2Cu);
    if (box == 39u) {
      const uint32_t saves_manager = LoadU32(base, Game(base) + 0x94u);
      Call(ctx, base, s.frame, 0x822651A0u, {saves_manager + 4u, Address(0x834A5E78u)});
      StoreU32(base, saves_manager + 0x7E8u, 0xFFFFFFFFu);
    }
    AnswerBox(ctx, base, s.frame, qm, LoadU32(base, qm + 0x28u));
    if (box != 40u) {
      Call(ctx, base, s.frame, 0x824394B0u, {h});
    }
  } else if (code == 37u && LoadU32(base, qm + 0x28u) == 3u) {
    AnswerBox(ctx, base, s.frame, qm, 3u);
    Call(ctx, base, s.frame, 0x8243C0A0u, {h + 480u});
  }
  Said("co-op (24)", "OnModalAnswer", h, code, ctx.r5.u32);
}

namespace refii::vfs {

/// `CoopSplit:<row>:<value>` — player one's share (row 0 gold, 1 experience) set to `value` (0..1) through the guest's
/// own split setter (`sub_824370F8` gold / `sub_82437088` experience: SetValue when it differs, +272). `CoopChoice:<row>:
/// <index>` — player two's henchman row (0 appearance, 1 melee, 2 ranged) on option `index`: row 0 through the
/// appearance setter `sub_82436F38(h, index + (+270 ? 6 : 0))` (SetIndex, +273, the figure), rows 1 / 2 by SetIndex
/// when the row is enabled (+25: off for a child away from its level) and +273. Refused while closing, and on a page
/// already accepted. The direct-value forms of the pages' left / right.
bool DispatchCoopValue(PPCContext& ctx, uint8_t* base, const std::string& name) {
  const bool split = name.rfind("CoopSplit:", 0) == 0;
  const std::string rest = name.substr(name.find(':') + 1u);
  const size_t colon = rest.find(':');
  char* row_end = nullptr;
  char* value_end = nullptr;
  const long row = std::strtol(rest.c_str(), &row_end, 10);
  const std::string value_text = colon == std::string::npos ? std::string() : rest.substr(colon + 1u);
  const double value = std::strtod(value_text.c_str(), &value_end);
  if (colon == std::string::npos || *row_end != ':' || value_text.empty() || *value_end != '\0' || row < 0 ||
      row > (split ? 1 : 2)) {
    REXLOG_INFO("Refii co-op screen: '{}' is not a co-op value — dropped", name);
    return true;
  }
  const Scratch s = Claim(ctx);
  const uint32_t h = ScreenHandler(ctx, base, s.frame, 24u, 0x820B3C8Cu);
  if (h == 0u || base[h + 268u] != 0u || base[h + (split ? 48u : 160u)] != 0u) {
    REXLOG_INFO("Refii co-op screen: '{}' dropped — no open co-op page takes it", name);
    return true;
  }
  if (split) {
    PPCContext set = ctx;
    set.r1.u32 = s.frame;
    set.r3.u32 = h;
    set.f1.f64 = value;
    refii::mods::CallGuest(set, base, Address(row == 0 ? 0x824370F8u : 0x82437088u));
  } else if (row == 0) {
    const uint32_t index = static_cast<uint32_t>(static_cast<int32_t>(value)) + (base[h + 270u] != 0u ? 6u : 0u);
    Call(ctx, base, s.frame, 0x82436F38u, {h, index});
  } else {
    const Row box = RowWidget(ctx, base, s, h + 144u, static_cast<uint32_t>(row));
    if (base[box.widget + 12u] != 0u && base[box.widget + 25u] != 0u &&
        (Call(ctx, base, s.frame, 0x828821D0u, {box.widget, static_cast<uint32_t>(static_cast<int32_t>(value))}) &
         0xFFu) != 0u) {
      base[h + 273u] = 1u;
    }
    Release(ctx, base, s, box);
  }
  REXLOG_INFO("Refii co-op screen: '{}' set", name);
  return true;
}

}  // namespace refii::vfs

// ---- PLAYER TWO'S SAVE PICKER ---------------------------------------------------------------------------

// The picker's open (TU1 `sub_8243B070`, disc `sub_8247C328`; one caller, the right page's Y). Kept, in its
// order, under its gate `+292 != -1` and a listed save (`srawi. r8,r9,2` 0x8243B0A0 / disc 0x8247C358): the
// card texts `sub_8243B678(h, +292)` (`bl` 0x8243B124 / disc `sub_8247C930` 0x8247C3DC), the first card by the
// count — 1-2 saves card 3, 3-4 card 2, else 1 — `stw r11,0x18C(r31)` (0x8243B224 / 0x8247C4DC), the save the
// cursor steps over `sub_82439630` (0x8243B22C / `sub_8247A828` 0x8247C4E4), each save's portrait
// `sub_824714E8(&hash, header + 16)` for a parsed header, else the blank `dword_83498118` / disc
// `dword_8349803C` (0x8243B288 / `sub_8283D088` 0x8247C540) — for EVERY listed save, not the six cards —, with
// no save chosen (`bl sub_8243AE90` 0x8243B2E8 / 0x8247C5A0) the cursor `stw r11,0x188(r31)` (0x8243B318 /
// 0x8247C5D0): 1 when player two lists player one's saves (+292 == +288) and player one's own is the first,
// else 0; and shown = 1 (`bl sub_8243B440` 0x8243B370 / 0x8247C628). Dropped: the "loading save data" box
// `sub_82361388` / `sub_82361458` (0x8243B110 / 0x8243B134, disc `sub_8235D988` / `sub_8235DA58`), the frame
// request `lhRenderer_SetFrameRequest` (0x8243B18C / 0x8247C444; U8), the slides and the six card stamps
// `sub_8243B520`, the name text `sub_8243B618`.
// Stated: `@CoopPicker.Open screen first saves cursor valid own text…` (a bit per save whose header parsed,
// the save the cursor steps over, each card text the builder made at +436) and `@CoopPicker.Portrait screen
// save texture` per save.
REX_EXTERN(rex_lhGuiCoopScreen_OpenSavePicker) {
  REX_FUNC_PROLOGUE();
  const uint32_t h = ctx.r3.u32;
  const uint32_t user = LoadU32(base, h + 292u);
  const uint32_t names = LoadU32(base, h + 404u);
  const uint32_t count = (LoadU32(base, h + 408u) - names) / 4u;
  if (user == 0xFFFFFFFFu || count == 0u || count > 4096u) {
    return;
  }
  const Scratch s = Claim(ctx);
  Call(ctx, base, s.frame, 0x8243B678u, {h, user});
  const uint32_t first = count <= 2u ? 3u : count <= 4u ? 2u : 1u;
  StoreU32(base, h + 396u, first);
  const uint32_t own = OwnSaveIndex(ctx, base, s.frame, h);

  const uint32_t headers = LoadU32(base, h + 452u);
  const uint32_t stride = refii::guest::SaveRecordStride();
  const uint32_t blank = LoadU32(base, Address(0x83498118u));
  std::vector<uint32_t> portraits(count, blank);
  g_picker.valid.assign(count, false);
  uint32_t valid_bits = 0u;
  for (uint32_t i = 0; i < count && Plausible(headers); ++i) {
    const uint32_t record = headers + (stride * i);
    if (base[record + 24u] == 0u) {
      continue;
    }
    g_picker.valid[i] = true;
    valid_bits |= i < 32u ? 1u << i : 0u;
    PPCContext portrait = ctx;
    const uint32_t out = s.data;
    StoreU32(base, out, 0u);
    portrait.r1.u32 = s.frame;
    portrait.r3.u32 = out;
    portrait.r4.u32 = record + 16u;
    rex_lhSaveRecord_ScreenshotTexture(portrait, base);
    portraits[i] = LoadU32(base, out);
  }

  if ((Call(ctx, base, s.frame, 0x8243AE90u, {h}) & 0xFFu) == 0u) {
    StoreU32(base, h + 392u, user == LoadU32(base, h + 288u) && own == 0u ? 1u : 0u);
  }
  const uint32_t cursor = LoadU32(base, h + 392u);

  refii::vfs::GuiNativeCall call;
  call.name = "@CoopPicker.Open";
  const auto add = [&call](std::string value) {
    refii::vfs::GuiNativeArgument argument;
    argument.kind = refii::vfs::GuiNativeArgument::Kind::kString;
    argument.text = std::move(value);
    call.arguments.push_back(std::move(argument));
  };
  add(Hex(h));
  add(std::to_string(first));
  add(std::to_string(count));
  add(std::to_string(cursor));
  add(std::to_string(valid_bits));
  add(std::to_string(static_cast<int32_t>(own)));
  const uint32_t texts = LoadU32(base, h + 436u);
  const uint32_t texts_end = LoadU32(base, h + 440u);
  const uint32_t described = Plausible(texts) && texts_end >= texts ? (texts_end - texts) / 4u : 0u;
  for (uint32_t i = 0; i < count && i < 32u; ++i) {
    add(i < described ? WideText(base, texts + (i * 4u)) : std::string());
  }
  refii::vfs::PostGuiNativeCall(std::move(call));
  for (uint32_t i = 0; i < count; ++i) {
    Post("@CoopPicker.Portrait", {Hex(h), std::to_string(i), Hex(portraits[i])});
  }
  SetPickerShown(ctx, base, h, true);
  REXLOG_INFO("Refii co-op picker: opened on 0x{:08X}, {} save(s) from card {}, cursor {}, steps over {}", h, count,
              first, cursor, static_cast<int32_t>(own));
}

// The picker's shown setter (TU1 `sub_8243B440`, disc `sub_8247C6F8`) — see SetPickerShown.
REX_EXTERN(rex_lhGuiCoopScreen_SetPickerShown) {
  REX_FUNC_PROLOGUE();
  SetPickerShown(ctx, base, ctx.r3.u32, (ctx.r4.u32 & 0xFFu) != 0u);
}

// The picker's cursor setter (TU1 `sub_82439738`, disc `sub_8247A930`) — see SetPickerCursor.
REX_EXTERN(rex_lhGuiCoopScreen_SetPickerCursor) {
  REX_FUNC_PROLOGUE();
  ctx.r3.u64 = SetPickerCursor(base, ctx.r3.u32, static_cast<int32_t>(ctx.r4.u32)) ? 1u : 0u;
}

// The picker's close (TU1 `sub_8243B390`, disc `sub_8247C648`): two card slides (drawing), then
// `bl sub_8243B440(h, 0)` (0x8243B430 / disc 0x8247C6E8) — the shown setter alone.
REX_EXTERN(rex_lhGuiCoopScreen_ClosePicker) {
  REX_FUNC_PROLOGUE();
  SetPickerShown(ctx, base, ctx.r3.u32, false);
}

namespace refii::vfs {

/// `CoopPickSave:N` / `CoopPickCursor:N` — player two's picker driven by index (the fan's pointer and page
/// turns). The picker must be shown (as SetPickerShown stated it) and player two not accepted (+160, which
/// SetAccepted writes) — the right page's own gates, `lbz +160` 0x82438D24 / disc 0x82479F44 and `lbz +304`
/// 0x82438D4C / disc 0x82479F6C. The cursor is the setter's (any listed save). A save is committed as the page's A does: TU1 refuses a
/// header that did not parse (`lbz r9,0x18(r10)` 0x82438DB4 — the disc page has no such test and commits it,
/// `bl sub_8247C1B0` 0x82479FC0; the user's answer Q4 keeps that difference), then `sub_8243AEF8` (named, reads
/// +392) and the close.
bool DispatchCoopPick(PPCContext& ctx, uint8_t* base, const std::string& rest, bool commit) {
  const char* verb = commit ? "CoopPickSave" : "CoopPickCursor";
  char* end = nullptr;
  const long save = std::strtol(rest.c_str(), &end, 10);
  if (end == rest.c_str() || *end != '\0') {
    REXLOG_INFO("Refii co-op picker: {}:{} has no save index — dropped", verb, rest);
    return true;
  }
  const uint32_t h = g_picker.screen;
  if (h == 0u || !g_picker.shown || base[h + 160u] != 0u) {
    REXLOG_INFO("Refii co-op picker: {}:{} dropped — player two's save picker is not up", verb, save);
    return true;
  }
  if (LoadU32(base, h + 392u) != static_cast<uint32_t>(save) && !SetPickerCursor(base, h, static_cast<int32_t>(save))) {
    REXLOG_INFO("Refii co-op picker: {}:{} dropped — not a listed save", verb, save);
    return true;
  }
  if (!commit) {
    return true;
  }
  const bool parsed = static_cast<size_t>(save) < g_picker.valid.size() && g_picker.valid[static_cast<size_t>(save)];
  if (!parsed && refii::guest::Current() == refii::guest::Build::kTu1) {
    REXLOG_INFO("Refii co-op picker: CoopPickSave:{} refused — its header did not parse", save);
    return true;
  }
  const Scratch s = Claim(ctx);
  PPCContext work = ctx;
  work.r1.u32 = s.frame;
  work.r3.u32 = h;
  rex_lhGuiCoopScreen_CommitPickedSave(work, base);
  SetPickerShown(ctx, base, h, false);
  REXLOG_INFO("Refii co-op picker: committed save {} for player two", save);
  return true;
}

}  // namespace refii::vfs
