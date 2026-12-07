// refii - the interaction mode's pad from Godot (`interaction:<p>:<code>`, `interaction-stick:<p>:<26|27>:<x>:<y>`),
// handed to the interaction manager's own input on the guest's thread; while the mode up is one whose
// pad Godot owns (every mode but 3 and 10, below) the guest's own pad no longer reaches that input.
//
// THE GUEST'S INPUT (TU3 / disc; the two bodies are the same instruction for instruction). The
// dispatcher's channel 8 reaches sub_825F0860(IM, action*, player) / sub_825C58A0 through the thunk
// sub_825F1F78 / 0x825C7000 (`b sub_825F0860` 0x825F1F90 / `b sub_825C58A0` 0x825C7018) and from
// nowhere else. It:
//   - leaves with 0 unless IM+4 (open) and IM+0 (its presentation) (`lbz r11,4(r3)` 0x825F086C, `lwz
//     r11,0(r3)` 0x825F0884; disc 0x825C58AC, 0x825C58C4), while IM+7 (a screen over the mode, `lbz
//     r11,7(r30)` 0x825F08A4), while sub_821A38C8 of *(GUI+0x1C) holds (0x825F08BC; disc
//     sub_821A3D20) and while the byte at **(*(GUI+0x1C)+0x38) is set (0x825F08D4..0x825F08E0);
//   - hands the action to the mode object's slot 5 (`lwz r3,0x18(r30)` 0x825F08E4, null-tested
//     0x825F08E8, behind its +0x18 active byte, `lwz r10,0x14(r11); bctrl` 0x825F0908..0x825F0910; disc
//     0x825C5924..0x825C5950), which applies the mode's own player gate (sub_829704A0 / disc
//     sub_82961848) and runs the mode's own input (slot 7); a non-zero answer ends here with 1;
//   - then the script mini-game bar (IM+0x1C, behind its +8, `bl sub_82716558` 0x825F094C / disc
//     sub_826ECC00; it takes 74 76 77 78 79 81 82 84 85, jump table 0x82716674);
//   - then the mini-game controller's release watch: with IM+0x28, its +0xC set, +0x12 clear, +8 the
//     player and +4 the action's code, `stb r10,0xE(r11)` = 0 (0x825F095C..0x825F09AC);
//   - then the bumper bar's and the trigger bar's slot 4 (IM+0x20, IM+0x24, 0x825F09B0..0x825F0A00).
// Slot 5 is the shared list input sub_82972ED8 / sub_82964248 (26 steps the list on the event's y at +8,
// 27 stamps the right stick's direction; then the base input) or the base input sub_82970900 /
// sub_82961CA8 (podium, orphan, show-info, mode 10): the active byte, the player gate, the hold buttons
// sub_82970A98 / sub_82961E40 (74..85 matching a button's three codes, set by sub_829721E0 / sub_82963550)
// and slot 7. Each mode's slot 7, TU3 / disc, and what it takes (any other code answers 0):
//   1 shop 0x8295D9D0 / 0x82B30928: 26 / 27 the weapon page in state 4 (|y| > 0.35 at +8, a flip at most
//     every dbl_832DF4D0 * 0.5 of sub_82209028's count), 41 / 42 the food query's answer, 74 75 76 77;
//   2 decoration 0x82B62F70 / 0x82B263C8: its state's handler (jump on mode+0x54 / +0x9C): 74 75 76, and in
//     the rug state 0x82B63EA8 / 0x82B27308 26 (x at +4 and y at +8 past ±0.5, a step each) and 86 87 90 91
//     through sub_82AF46E0 / sub_82AB2D20;
//   4 podium 0x82B60D08 / 0x82B242A0, 8 orphan 0x82B66358 / 0x82B29760: 75 only;
//   6 / 7 real estate 0x82B5BE30 / 0x82B1F9C0: every code while its +107 is set, else 27 (the pane), 74, 75;
//   9 crime 0x82B685F8 / 0x82B2B338: 27 (the pane), 74; 11 orb 0x82B73860 / 0x82B3E650: 27 (the pane), 75;
//   12 wallpaper 0x82B68C50 / 0x82B2BA78: 74, 75; 14 pawn 0x82B6CCA0 / 0x82B37708: 74 75 76 86 87 88 89;
//   15 show-info 0x82F5D180 / 0x82CE17A8: nothing (`li r3,0`).
// The panes' 27 (the info pane's vf4 sub_82BDCB10 / sub_82BEAC08, handed (27, player)) reads the player's
// right stick from *(GUI+20) or *(GUI+24) at +20 / +24 (0x82BDCB60..0x82BDCB78 / 0x82BEAC58..0x82BEAC70),
// where CGUIInput_vf1 stores every 26 (+12 / +16) and 27 (+20 / +24) the guest maps before any channel
// runs (TU3 0x82600D68..0x82600D98, disc 0x825D5E10..0x825D5E40): the action is the cue, the guest's own
// copy of the published pad the value.
// The codes are the game's own EGameAction (miscellaneous/gameactionenum.lua): GUI_A / B / X / Y = 74..77,
// their _RELEASED 79 / 80 / 78 / 81 and _HELD 82 / 83 / 84 / 85, the triggers and bumpers 86..89, held
// 90..93, released 94..97, the d-pad 29..32 and their _RELEASED 33..36, the sticks GUI_MOVEMENT 26 and
// GUI_SCROLLING 27, and the choices' released codes 108..112 (the mini-game controller watches for the one
// it was started with).
//
// BEHIND CHANNEL 8. A code the handler answers 0 goes on, in the dispatcher's order (hud_levers.h), to
// channel 9 (the orb status selector sub_82974DE8 / sub_82B15A48: 26, 72, 73, 93, 97 only, and only while
// byte_83597020 / byte_8355652A is set, whose one writer is Lua_Debug_SetEnableOrbStatusSelectorInHUD),
// channels 12 / 13 (the d-pad: 29..36, hud_dpad_use.cpp) and 14 (the world icons: 74 / 82 / 79,
// world_icon_hold.cpp). The lever walks on the same way: a direction or an A its handler answers 0 is
// handed to the d-pad's or the icons' own input, so the podium's offers, the orphan's adopt and the orb's
// options (world icons, A held) and the quick slots keep their input under an owned mode. Channel 9 is
// not walked: no lever code is one it takes but 26, and its own pad still reaches it.
//
// THE STICKS. The game's input map makes 26 from XboxLeftJoystick and 27 from XboxRightJoystick (globals
// records #1549355a / #72780540: GameAction 26 / 27, Inputs -> InputType 4 / 5, OnePerFrame from their
// parent #1ab32682). The pad's sticks are read at each poll (sub_82196310 / sub_821961D8 ->
// sub_82280E70 / sub_82282C70): x = LX / 32767, y = -LY / 32767 (`neg r5,r7` 0x82280F18 / 0x82282D18,
// flt_820743A8 / flt_8207429C), through the radial dead zone sub_82280D10 / sub_82282B10 (|v|^2 under
// 0.09, flt_832E8D0C / flt_832A825C, is 0; else (|v| - 0.3) * 1.4285715 along v, each part clamped to
// [-1, 1]), and an event of type 11 / 12 is queued while the stick was or is off centre (|x| or |y| over
// 0.0001, before and after the dead zone: `li r9,0xB` 0x82281310, `li r9,0xC` 0x822813E4; disc
// 0x82283110 / 0x822831E4) — so one more at rest after it centres. The input type's value
// (NControlSystem__CInputTypeXboxPadRightStickEvent_vf4 0x82C1EBF8 / 0x82BE92D0, both sticks') turns y
// over (`fmuls f0,f13,f0` with -1.0) and scales the pair back to length 1 past it. The map's pass
// sub_829A2EF0 / sub_8294B488 sums a frame's matching events into +4 / +8 and, OnePerFrame, takes the
// first frame's (`lbz r11,0x25(r21)` 0x829A3254 / 0x8294B7EC). The pass runs in the game's input step
// sub_821C58F8 / sub_821C5928 (`bl sub_821CE3B0` 0x821C59A8 / `bl sub_821CE2A8` 0x821C59B4), which the
// loop calls only on a GameTick (`cmplwi cr6,r31,0` 0x821CBEC8 on the step parity `clrlwi r31,r30,24`
// 0x821CBC6C, `bl sub_821C58F8` 0x821CBF3C; disc 0x821CBDBC / 0x821CBB60 / 0x821CBE30): every second
// HF step. So 26 / 27 are one action a GameTick per stick while it is off centre, x right and y up, and
// one (0, 0) after. Godot states each player's two sticks as the map makes them (Fable3GuiStick.cs); the
// game's input step, hooked here (rex_Game_InputStep), hands them on that same cadence after its own pass.
//
// THE HELD CODES. A press queues its held record too: the joystick's tail sub_82283370 / sub_82285138, on a
// pressed event (type 13, `cmpwi cr6,r11,0xD` 0x822833C4 / 0x8228518C), adds a type-14 record (`li r27,0xE`
// 0x822833A8 / 0x82285170, `stw r27,0x34(r11)` 0x82283420 / 0x822851E8), drops it on the released one (15,
// `cmpwi cr6,r11,0xF` 0x82283440 / 0x82285208) and queues every record it holds on every poll, the press's
// own poll included. The map's held entries (82..85, 90..93: ButtonType 2, e.g. #fd7bc481 GameAction 91 on
// XboxButton 16) are OnePerFrame: one held code a pass while the button is down, from the pass that
// carries the press. So the lever takes a button's pressed and released codes only, and the input step
// hands each button still down its held code.
//
// WHICH MODE. The mode set sub_825EF1D8(IM, mode, hero, target, table, a6) / disc sub_825C4348 runs the
// clear (`bl sub_825EED90` 0x825EF344 / `bl sub_825C3F00` 0x825C44B4) past its refusals and then
// stores its second argument as the mode (`mr r29,r4` 0x825EF1EC, `stw r29,0x14(r28)` 0x825EF41C /
// 0x825C458C): a clear inside the set is the stated mode opening. The four dedicated openers state their
// own modes (interaction_hooks.cpp: shop 1, pawn shop 14, orb 11, real estate its argument 6 / 7). The
// close sub_825F0CC8 / sub_825C5D08 ends it. Stated at those entries: `@Interaction.Input(owned, mode)` —
// whether the mode up is one whose pad is Godot's, and the mode (-1 for none).
//
// THE CUT. rex_InteractionMode_Input, the channel's handler, answers 0 without running for the guest's
// pad while the stated mode is Godot's: every mode but 3, the Sanctuary's (CInteractionModeGUIWorld cuts
// its own slots, interaction_guiworld.cpp, and keeps this handler's guest pad), and 10, the world map's
// (CInteractionModeMenuWorldMap, vtable 0x820AD378 / 0x820BF8F4: the map's owner drives the map). Behind
// channel 8 the guest's pad then reaches only channel 9 and the d-pad and the world icons, the last two
// of which answer no pad action (hud_dpad_use.cpp, world_icon_hold.cpp). The levers run the handler's
// body for the player who pressed (its pressed and released codes as they come, the held codes and the
// sticks on the input step): the gates above and each mode's own are the guest's. An action a showing box
// takes first (hud_levers.h) is not handed.

#include <atomic>
#include <cstdint>
#include <cstdlib>
#include <cstring>

#include <rex/logging.h>
#include <rex/ppc.h>

#include "hud_levers.h"
#include "interaction_guiworld.h"

REX_EXTERN(__imp__rex_InteractionMode_Input);
REX_EXTERN(__imp__rex_Game_InputStep);

namespace {

using namespace refii::fable3;

/// The modes whose pad stays the guest's: 3 (CInteractionModeGUIWorld, cut in its own slots) and 10
/// (CInteractionModeMenuWorldMap, the world map's).
constexpr int32_t kModeSanctuary = 3;
constexpr int32_t kModeWorldMap = 10;
/// The last code the lever takes (GAME_ACTION_RANGED_WEAPON_RANGED_AIM_HELD, the table's last).
constexpr uint32_t kLastAction = 126u;
/// GAME_ACTION_GUI_MOVEMENT / _SCROLLING, the d-pad's range, A's three codes.
constexpr uint32_t kLeftStick = 26u;
constexpr uint32_t kRightStick = 27u;
constexpr uint32_t kFirstDirection = 29u;
constexpr uint32_t kLastDirection = 36u;
constexpr uint32_t kGuiA = 74u;
constexpr uint32_t kGuiAReleased = 79u;
constexpr uint32_t kGuiAHeld = 82u;

/// A button's three codes: pressed, held, released (gameactionenum.lua; the hold buttons' own table,
/// sub_829721E0 / sub_82963550). GUI_A B X Y, the triggers, the bumpers.
struct ButtonCodes {
  uint32_t pressed;
  uint32_t held;
  uint32_t released;
};
constexpr ButtonCodes kButtons[] = {
    {74u, 82u, 79u}, {75u, 83u, 80u}, {76u, 84u, 78u}, {77u, 85u, 81u},
    {86u, 90u, 94u}, {87u, 91u, 95u}, {88u, 92u, 96u}, {89u, 93u, 97u},
};

/// The IM as the last opener or close was handed it, the mode up (-1 none) and whether Godot owns its pad.
std::atomic<uint32_t> g_im{0u};
std::atomic<int32_t> g_mode{-1};
std::atomic<bool> g_owned{false};
std::atomic<uint64_t> g_pad_withheld{0u};

/// Each local player's two sticks as Godot last stated them, and whether the last pass handed one off
/// centre. The guest's thread alone touches them (the drain and the input step).
struct Stick {
  float x = 0.0f;
  float y = 0.0f;
  bool handed_off_centre = false;
};
Stick g_sticks[2][2];
/// Each local player's buttons down, a bit per kButtons row, from the lever's pressed and released codes.
uint32_t g_held[2] = {0u, 0u};
uint32_t g_stick_runs = 0u;
constexpr uint32_t kLoggedStickRuns = 8u;
uint32_t g_hand_ons = 0u;
constexpr uint32_t kLoggedHandOns = 16u;

bool Owns(int32_t mode) { return mode >= 0 && mode != kModeSanctuary && mode != kModeWorldMap; }

void State(uint32_t im, int32_t mode) {
  const bool owned = Owns(mode);
  g_im.store(im);
  const int32_t was_mode = g_mode.exchange(mode);
  const bool was_owned = g_owned.exchange(owned);
  if (was_mode == mode && was_owned == owned) {
    return;
  }
  Statement("@Interaction.Input").Add(Boolean(owned)).Add(Number(static_cast<float>(mode))).Post();
}

/// The dispatcher's walk past channel 8 for a code its handler answered 0 (the header).
void HandOn(PPCContext& ctx, uint8_t* base, uint32_t code, uint32_t player) {
  if (code >= kFirstDirection && code <= kLastDirection) {
    const uint32_t took = HandOnHudDpad(ctx, base, code, player);
    if (++g_hand_ons <= kLoggedHandOns) {
      REXLOG_INFO("[fable3-interaction] direction {} for player {} answered 0 by mode {}: handed on to the d-pad, "
                  "which answered {}", code, player, g_mode.load(), took);
    }
  } else if (code == kGuiA || code == kGuiAHeld || code == kGuiAReleased) {
    HandOnWorldIcons(ctx, base, code, player);
  }
}

/// One action into the channel's handler body for `player`, as the dispatcher hands it, then walked on
/// when it answers 0; false when a showing box takes it first.
bool Hand(PPCContext& ctx, uint8_t* base, uint32_t im, uint32_t code, uint32_t player, uint32_t& took) {
  took = 0u;
  if (BoxTakesAction(base, code, player)) {
    return false;
  }
  took = CallWithAction(ctx, base, __imp__rex_InteractionMode_Input, im, code, player);
  if (took == 0u) {
    HandOn(ctx, base, code, player);
  } else if (code == kGuiAReleased) {
    EndWorldIconHold();
  }
  return true;
}

/// The button row whose `pressed`, `held` or `released` code is `code`, or -1.
int ButtonOf(uint32_t code, uint32_t ButtonCodes::*field) {
  for (int row = 0; row < static_cast<int>(sizeof(kButtons) / sizeof(kButtons[0])); ++row) {
    if (kButtons[row].*field == code) {
      return row;
    }
  }
  return -1;
}

}  // namespace

namespace refii::fable3 {

void NoteInteractionModeSet(uint32_t im, int32_t mode) { State(im, mode); }
void NoteInteractionModeClosed(uint32_t im) { State(im, -1); }
int32_t StatedInteractionMode() { return g_mode.load(); }

bool AnswerInteractionInput(PPCContext& ctx, uint8_t* base, const char* action) {
  if (base == nullptr || action == nullptr) {
    return false;
  }
  uint32_t player = 0u;
  uint32_t code = 0u;
  const char* at = LeverPlayer(action + sizeof(kInteractionAction) - 1u, player);
  at = at != nullptr ? LeverNumber(at, code) : nullptr;
  if (at == nullptr || *at != '\0' || code == 0u || code > kLastAction || code == kLeftStick || code == kRightStick ||
      ButtonOf(code, &ButtonCodes::held) >= 0) {
    REXLOG_WARN("[fable3-interaction] '{}' is not interaction:<p>:<code> (a stick is interaction-stick:, a held code "
                "the input step's); dropped", action);
    return false;
  }
  // The buttons down, for the input step's held codes: set on the pressed code, cleared on the released
  // one, whatever the mode answers.
  const int pressed = ButtonOf(code, &ButtonCodes::pressed);
  const int released = ButtonOf(code, &ButtonCodes::released);
  if (pressed >= 0) {
    g_held[player - 1u] |= 1u << pressed;
  } else if (released >= 0) {
    g_held[player - 1u] &= ~(1u << released);
  }
  const uint32_t im = g_im.load();
  if (!Plausible(im)) {
    REXLOG_WARN("[fable3-interaction] '{}' before any interaction mode opened; dropped", action);
    return false;
  }
  uint32_t took = 0u;
  if (!Hand(ctx, base, im, code, player, took)) {
    REXLOG_INFO("[fable3-interaction] action {} for player {}: a showing box has the pad", code, player);
    return true;
  }
  REXLOG_INFO("[fable3-interaction] action {} for player {} in mode {}: the mode's input answered {}", code, player,
              g_mode.load(), took);
  return true;
}

bool AnswerInteractionStick(const char* action) {
  if (action == nullptr) {
    return false;
  }
  uint32_t player = 0u;
  uint32_t code = 0u;
  const char* at = LeverPlayer(action + sizeof(kInteractionStickAction) - 1u, player);
  at = at != nullptr ? LeverNumber(at, code) : nullptr;
  char* end = nullptr;
  const float x = at != nullptr ? std::strtof(at, &end) : 0.0f;
  const bool x_read = at != nullptr && end != at && *end == ':';
  const char* y_at = x_read ? end + 1 : nullptr;
  const float y = y_at != nullptr ? std::strtof(y_at, &end) : 0.0f;
  if (y_at == nullptr || end == y_at || *end != '\0' || (code != kLeftStick && code != kRightStick)) {
    REXLOG_WARN("[fable3-interaction] '{}' is not interaction-stick:<p>:<26|27>:<x>:<y>; dropped", action);
    return false;
  }
  Stick& stick = g_sticks[player - 1u][code - kLeftStick];
  stick.x = x;
  stick.y = y;
  return true;
}

}  // namespace refii::fable3

/// (IM, action*, player), reached only from the dispatcher's thunk: the guest's pad. Answers 0 while
/// the mode up is Godot's to drive; runs as the guest has it for any other.
REX_EXTERN(rex_InteractionMode_Input) {
  if (g_owned.load()) {
    if (g_pad_withheld.fetch_add(1u) == 0u) {
      REXLOG_INFO("[fable3-interaction] the guest's pad reached mode {}'s input: left unanswered (Godot's lever runs it)",
                  g_mode.load());
    }
    ctx.r3.u64 = 0u;
    return;
  }
  __imp__rex_InteractionMode_Input(ctx, base);
}

/// The game's input step sub_821C58F8 (disc sub_821C5928), (game component), once a GameTick: its own pass
/// of the input map runs, then the world map owner's sticks are handed (map_input.cpp), then, as that pass makes them for a pad, each player's buttons still down give
/// their held code (OnePerFrame: one a pass) and each player's stated sticks 26 / 27 — while off centre,
/// and once more at rest. Nothing is handed while the mode's pad is the guest's; a stick still off centre
/// then starts again from rest.
REX_EXTERN(rex_Game_InputStep) {
  __imp__rex_Game_InputStep(ctx, base);
  PumpWorldMapSticks(ctx, base);
  const uint32_t im = g_im.load();
  if (!g_owned.load() || base == nullptr || !Plausible(im)) {
    for (auto& player : g_sticks) {
      for (Stick& stick : player) {
        stick.handed_off_centre = false;
      }
    }
    return;
  }
  for (uint32_t player = 1u; player <= 2u; ++player) {
    for (int row = 0; row < static_cast<int>(sizeof(kButtons) / sizeof(kButtons[0])); ++row) {
      uint32_t took = 0u;
      if ((g_held[player - 1u] & (1u << row)) != 0u) {
        Hand(ctx, base, im, kButtons[row].held, player, took);
      }
    }
    for (uint32_t code = kLeftStick; code <= kRightStick; ++code) {
      Stick& stick = g_sticks[player - 1u][code - kLeftStick];
      const bool off_centre = stick.x != 0.0f || stick.y != 0.0f;
      if (!off_centre && !stick.handed_off_centre) {
        continue;
      }
      stick.handed_off_centre = off_centre;
      const uint32_t took =
          CallWithAction(ctx, base, __imp__rex_InteractionMode_Input, im, code, player, stick.y, stick.x);
      if (g_stick_runs < kLoggedStickRuns) {
        ++g_stick_runs;
        REXLOG_INFO("[fable3-interaction] stick {} ({:.3f}, {:.3f}) for player {} in mode {} on the input step: the "
                    "mode's input answered {} (run {})", code, stick.x, stick.y, player, g_mode.load(), took,
                    g_stick_runs);
      }
    }
  }
}
