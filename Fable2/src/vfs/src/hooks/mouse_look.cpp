// refii — the mouse turns the local player's camera, whole, in the update it is handed.
//
// WHERE THE TURN GOES (TU1; the unpatched build is the same code at its own addresses).
//   - The camera manager update `sub_821B9258` (rex_lhCameraManager_Update) runs the active
//     camera wrapper's Lua FrameUpdate once: the override at manager+0x3C, else the primary at
//     +0x2C (`sub_8219A758(wrapper+0x2C, wrapper+0x18)` at 0x821b9514). The manager the guest
//     itself updates is this machine's own player's — pad 0's, which the keyboard and mouse
//     drive; player two's split-screen manager is updated by coop_hero_hooks.cpp directly.
//   - The wrapper's vtable slot 1, `sub_825ADB80(wrapper, msg)`, is the receiver of a GameAction
//     (msg+0 the action, +4 x, +8 y). It refuses while the player record's +0x7C bit 4 is set
//     (825adcdc..825adce8) or `byte_83496BE9` is (825add14), negates y under CameraLookInverted
//     (+0x2A), and calls `sub_825AEE78(wrapper+0x50, wrapper+0x18, msg, &x, &y)`, which pushes
//     `registry[*(*(wrapper+0x50)+8)]` (ProcessGameAction) and `registry[*(*(wrapper+0x18)+4)]`
//     (the camera's Lua table) on `L = *(*(wrapper+0x50)+4)` with `lua_rawgeti(L, -10000, ref)`
//     (`sub_82229108`, 825aeecc / 825aeee8) and calls ProcessGameAction(self, action, x, y).
//
// THE CAMERAS' LOOK CONTRACT (scripts/camera/*.lua, Lua 5.1 bytecode).
//   SACCamera, and MagicSACCamera which inherits it — the free third-person camera:
//     ProcessGameAction (ROTATE): `RotateRight = -x * (self.RotateSpeed / Timing.GetTickRate())
//       * (0.5 + Player.GetCameraSensitivity(self.Player))` and PlayerIsManuallyRotatingCamera,
//       only if GetCanRotateCamera() (or photo mode) and the camera is alive; under a target lock
//       a flick past 0.8 picks a new target instead and RotateRight is untouched. ASSIGNED, not
//       added. Timing.GetTickRate is `(float)dbl_83319660` (`sub_82241AC8`, the native bound at
//       0x8245c14c), 15.
//     ApplyRotateVector (inside FrameUpdate, after AlignToDirection and LoadUpRotationFromAiming
//       have ADDED their own turn to RotateRight):
//         SmoothRotateRight = GetRollingAverage(SmoothRotateRight or RotateRight, RotateRight,
//                                               SACCamera.RotateDamp)   -- (n*S + R) / (n + 1)
//         PreBoundCamPos turned about CVector3(0,0,1) through PreBoundFocalPos by
//         SmoothRotateRight degrees; RotateRight = 0.
//       At the shipped RotateDamp 1.5 a turn handed in one update lands 0.4, 0.24, 0.144 ... over
//       the following updates — the stick's easing. Vertical is not a pitch but ZOOM's
//       `ManualHeightOffset += -y * 0.05 * (0.5 + s)` past a dead zone of 0.1, decaying back.
//     The camera then looks from its placed position at RollingFocalPos (SetDesiredDirection,
//       FrameUpdate 337..340).
//   FirstPersonCamera: ProcessGameAction ADDS x and y to RotateX/RotateY; UpdateRotations clamps
//     them to ±1, smooths `SmoothedRotate = GetRollingAverage(SmoothedRotate, Rotate,
//     RotateSmoothAmount)`, and turns the camera's angles by `SmoothedRotate * RotateSpeed`
//     (pitch bounded by VerticalAngularBound about BoundAngleVert; yaw bounded only with an
//     OverriddenData.BoundTarget). No sensitivity.
//   RangedCombatCamera, CannedActionCamera, CombatCannedActionCamera, CutSceneCamera: an empty
//     ProcessGameAction. InteractiveCutSceneCamera: `ControlX/ControlY = x, y`, a held stick
//     position its FrameUpdate adds to OverriddenData.XOffset/YOffset as a framing offset — not a
//     turn, and a mouse's per-update delta left there would stay as an offset. None of these
//     takes the mouse through its receiver; the ranged aim takes it whole below.
//
// SO, before each update the payload takes everything the mouse turned since the last one and
// hands it to the camera through the camera's own receiver — its gates, its invert, its
// sensitivity and its target-lock flick all apply as to the stick — and then makes the turn the
// camera accepted land WHOLE in this update, outside the stick's easing:
//   - SAC: having assigned RotateRight = M, add M to SmoothRotateRight. The rolling average then
//     yields `(n*S + A)/(n+1) + M`: the camera's own turn (A, the align and aim terms) eased as
//     shipped, plus exactly M. After the update M is taken back out of SmoothRotateRight, so the
//     easing state is the camera's own again and no tail of the mouse's turn follows.
//   - FirstPerson: the camera's RotateX/RotateY are restored and the accepted (dx, dy) go into
//     SmoothedRotateX/Y scaled by (n+1)/n, so the smoothed value is the camera's own plus exactly
//     (dx, dy), unclamped; taken back out after the update. The mouse is scaled by the profile's
//     sensitivity here too, so a degree of mouse is the same turn in both cameras.
// THE MOUSE'S CAMERA TURNS ONLY WHEN THE MOUSE DOES (the PC convention), while the host states the
// mouse is the look device (refii_bridge_mouse_look_device). Walking, SACCamera makes no turn of
// its own: AlignToDirection (main.91) runs only when CalculateDesiredDirection (targetlockcamera
// main.2) leaves a DesiredTargetDirection — the look-at button held (lock framing, or the hero's
// facing at DirectionStrengthSoft) or a scripted interesting point — CalculateSlew (main.69)
// returns `RotateRight * 0` as a roll, LoadUpRotationFromAiming (main.111) runs only
// `Targeting.GetInAiming`, MoveBehindHeroOrHenchman (main.72) only on a cut request, `ReCentre`
// is never read, and DriftRate/TurnDriftRate move the focus inside its slot (ApplySlot, main.44).
// What turns the view is the STRING: CalculateXY (main.68) puts the camera between the cage and
// the string from the NEW focus along the line to where the camera was, so a hero moving across
// the view swings it after him; with the stick derived from that camera each update
// (`sub_8283DF30`, called by the hero's receiver at 0x826e6918: the stick rotated by the yaw of the
// camera `sub_821DD3B0` copies), a held strafe walks the hero round the camera and a turn the mouse
// makes is dragged back behind his motion. The zoom level's TrackAmount is the script's own
// counter-term (`pos + CalculateMovement(centre) * TrackAmount`, main.68 pc 6..16, skipped while
// PlayerIsManuallyRotatingCamera). For the update in flight the camera's table is published as the
// global `RefiiMouseLookCamera`, and the core camera chunk (Godot/src/host/CoopHeroLua.cs,
// SACCamera.CalculateXY) carries that camera by its focus's whole movement: it keeps its heading
// and distance, and turns for the mouse, a lock's AlignToDirection and the scripts' cuts. Cleared
// after the update, so player two's split-screen camera and a pad never see it.
//
// A TARGET LOCK TAKES THE MOUSE AS FLICKS. Under a lock (`IsTargetLocking`: Player.HasPlayerMode(
// player, PLAYER_MODE_TARGET_LOCK = 4), the member `sub_821AA5D8(record33, mode)` the binding
// calls, 0x823e78a8) ProcessGameAction (main.113 pc 136..162) does not turn: a look x past 0.8
// with ClearToRotate calls `Targeting.CheckForBetterTargetInDirection(player, x < 0, 20)` — the
// targeting component's slot 49 `sub_82844DF0`, which re-selects in that direction (the 20 is
// never read) — then clears ClearToRotate, which re-arms on an action under 0.8 or a program frame
// without one (pc 115..131). A posted degree is 1/8 of x (RotateSpeed 120 / tick rate 15), so
// 6.4 degrees in one update switched target, and every rest re-armed it. So under a lock the
// mouse's turn is collected, and only a deliberate flick — kFlickDegrees inside kFlickWindow, in
// one direction — is handed, as ONE x of ±1 through the receiver, like a stick pushed past 0.8;
// the push that made it hands nothing more until the mouse rests for an update or reverses. Smaller
// motion is spent. That is the shipped held trigger's lock, and any lock no mod states otherwise.
//
// OR AS WHEEL NOTCHES, for a lock a mod states switches by the wheel (refii_mod_wheel_switches_target,
// stated each tick the lock holds — Souls Combat's toggled lock, which sets the force byte the
// targeting component turns into mode 4). Then the mouse's movement never switches target (it is
// spent, the lock holds still), and each wheel notch the host posts is ONE x of ±1 through the
// receiver: down +1, the next target RIGHT; up -1, the next target LEFT. The
// sign, from the binary (TU1): pc 140..143 pass `x < 0` as the direction flag; the targeting slot
// 49 `sub_82844DF0` turns it into `a2 == 0 ? 1 : -1` (`subfic/subfe/clrrwi/addi r4,r11,1` at
// 0x82844eac..0x82844ebc) and stores it at +0xD0 (slot 30 `sub_828423B8`), which the selector takes
// as +0x44 (`sub_821A9478`, a6); the scorer `sub_821F3680` signs each candidate's angle off the
// selector's reference direction f (+0x30) by the cross product's z, `dx*fy - dy*fx` (vpermwi128 0x87/0x63, vmulfp128,
// vsubfp at 0x821f36d8..0x821f3700), negating it (`fmuls f1,f1,-1.0` at 0x821f3718) when that is
// below 0, and scores `2pi - |direction * angle|` when the product is not negative (0x821f373c..
// 0x821f3768): +1 favours a candidate to the right (`(fy, -fx)` is right of a heading `(fx, fy)`),
// -1 to the left — the stick's own sense, right positive. The switch waits on the script's gate as
// a stick's does: ProcessGameAction re-arms ClearToRotate (pc 115..131) when LastRotateFrame is
// nil, or `LastRotateFrame + 1 < Timing.GetProgramFrame()` — the game object's +0xFC (the bound
// `sub_821B5630` is `lwz r3,0xFC(r3)` on `*(0x83496AB8)+0xC`, 0x82458fa8..0x82458fb4; disc
// `lwz r3,0xFC(r3)` at 0x825DA300 on `*(0x83496920)+0xC`), what GameTick reads — or |x| < 0.8;
// stamps LastRotateFrame (pc 132..135); and switches only while ClearToRotate holds (pc 144..161).
// A notch is sent only when that re-arm or the gate already lets it through, so a sent ROTATE never
// refreshes LastRotateFrame without switching; a notch that arrives while the gate is shut waits,
// and at most one waits (the latest), so fast scrolling still answers but never runs through
// several targets for one notch. Without such a statement the wheel is dropped, as it always was
// in play.
//
// What the camera turned is stated with how the host draws a turn not yet taken
// (core/mouse_look_state.cpp): orbiting the focus for SAC, at the stated horizontal distance to
// RollingFocalPos; in place for first person; rigidly about the hero's head for the ranged aim;
// not at all when the camera takes no look input.
//
// THE STATED CAMERA BELONGS TO THE ACCOUNT. The live camera block (manager+0x90) is a copy the
// getter `sub_82265F90` memoises per millisecond (its stamp +0xD0 against `sub_822660B0`), and on
// an online peer with the net context's +0x34 and +0x36 set it answers manager+0x130 without
// building at all (0x82265FB0..0x82265FEC). So after the update the camera's position and forward
// are built by the getter's own builder into a frame of ours (BuildLiveCamera): the camera this
// update made, with nothing written to the manager.
//
// THE RANGED AIM TURNS WITH THE VIEW. Ranged aim (Player mode AIM_RANGED) runs the camera
// RangedCombatCamera (CameraFunctions.IsRangedCombat; the core chunk makes IsMultiplayer false
// while each player owns a camera). Its contract, from the binary (TU1; the disc build's aim update,
// cursor move and aim-point functions are instruction-identical):
//   - THE AIM IS A WORLD POINT. The aim update `sub_828793D0(aim, stick, ...)` first projects the
//     last aim point through the live camera into the cursor — `lvx128 v1, r31, r27` (+0x80) then
//     `sub_8287EAF0(aim+0x20)` writes `x = px / width * 2 - 1`, `y` likewise, screen fractions.
//   - THE CURSOR MOVES BY THE STICK, `sub_8287B258` (rex_lhRangedAim_MoveCursor), from its smoothed
//     right stick (`ld r4, 0x18(r31)` at 0x82879964, `sub_82879270`):
//         8287b6e0  fmadds f9, f13, f27, f10 / stfs f9, 0x20(r29)   ; x += sx * aimspeed * 2.0/15
//         8287b6e8  fmadds f8, f12, f26, f11 / stfs f8, 0x24(r29)   ; y += sy * aimspeed * 1.6/15
//     then clamps it (8287ba04..8287ba8c: x to ±0.8 or ±1.5 as `sub_82875150` answers; y to ±0.8), and, but
//     for a snapped target (the handle at +0x38, its entity's +0x90 bit 0x40), searches for one
//     under the cursor (`sub_8287CE78`).
//   - THE CURSOR BECOMES THE NEW AIM POINT, `sub_8287D140`: the cursor unprojected through the live
//     camera (8287d36c..8287d3a8) and cast from its position (camera+0x30): the point at the
//     weapon's range to +0x80, the hit to +0x70, the camera-safe point to +0x90 (the reticule's
//     anchor). The aim component then states them to targeting (component 77) through its slot 25
//     (0x82877b88: `lvx128 v2, r26, r9` = +0x90, slot 0x64), which stores *(+0xC)+0x20 (targeted)
//     and *(+0xC)+0x30 (camera-safe) — Targeting.GetTargetedPosition / GetCameraSafeTargetedPosition.
//   - THE CAMERA CHASES THE POINT (rangedcombatcamera.lua): GetDesiredDirection (main.8) is the line
//     from CurrentPosition to GetCameraSafeTargetedPosition turned OffsetDegrees about Z, eased
//     into CurrentDesired by GetRollingAverage(.., DesiredDirectionDamping 1); UpdateCurrentDirection
//     (main.9) moves CurrentDirection toward it by min((cos - dot) / (cos + 1) * TendNess, 1) outside
//     a cone of FOV * 0.5 * Tightness, then bounds its elevation to AngleLimit (pi/6). The camera
//     looks along CurrentDirection from GetDesiredCameraPos (main.11): the hero's collision head
//     plus a fixed arm, -CurrentDirection * DistBehindHero + its level right * DistSideHero.
// So every tick the stick moves a cursor across the screen, the aim point follows the cursor and
// the camera follows the aim point late: a turn handed to the cursor arrives in the view eased over
// several ticks, and nothing between ticks moves.
//
// THE MOUSE INSTEAD TURNS THE WHOLE AIM, VIEW AND POINT TOGETHER, WHOLE, in the camera update it is
// handed (the device being the mouse, the cursor free, no target snapped): a rigid turn about the
// hero's collision head — the yaw about the vertical through it, then the pitch about the level
// right axis through it — applied to the camera's state (CurrentDirection, CurrentDesired,
// CurrentPosition, and the aim point it reads, by the core camera chunk's wrapper of
// RangedCombatCamera.UpdateCurrentDirection, Godot/src/host/CoopHeroLua.cs) and to the aim's own
// points (+0x70, +0x80, +0x90 and targeting's two) here after the update. The easing then acts on
// geometry that is the old geometry turned, so it adds exactly its own motion; the cursor, the
// projection of a point turned with the camera that projects it, stays where it was, and the
// reticule with it. The pitch stops at the camera's own AngleLimit. Snapped to a target, the
// mouse joins the stick as before, and the cursor's search and snap stay the stick's.
//
// A camera update states the turn it made, the head as a point in the camera's level frame and the
// elevation bound (core/mouse_look_state.cpp, AIM); the host turns the drawn camera and the
// reticule anchor about it by the turn posted and not yet taken.

#include "vfs_hooks_private.h"

#include <array>
#include <cmath>
#include <cstdint>
#include <cstring>

#include "core/guest_build.h"
#include "core/guest_state.h"
#include "core/mouse_look_common.h"
#include "core/payload_bridge_fable2.h"
#include "core/refii_mod.h"
#include "hooks/ppc_externs.h"

PPC_EXTERN_FUNC(rex_lua_getfield);
PPC_EXTERN_FUNC(rex_lua_setfield);
PPC_EXTERN_FUNC(rex_lua_gettop);
PPC_EXTERN_FUNC(rex_lua_settop);
PPC_EXTERN_FUNC(rex_lua_type);
PPC_EXTERN_FUNC(rex_lua_tonumber);
PPC_EXTERN_FUNC(rex_lua_pushnumber);
PPC_EXTERN_FUNC(rex_lua_touserdata);
PPC_EXTERN_FUNC(rex_lua_pushnil);
PPC_EXTERN_FUNC(rex_lua_toboolean);

namespace refii::vfs {
void StateReticulePoint(uint8_t* base, uint32_t object, const float* xyz);
}  // namespace refii::vfs

namespace {

using refii::mouselook::AimTurn;
using refii::mouselook::AlignPointAlongRay;
using refii::mouselook::TargetLockFlickTracker;
using refii::mouselook::WheelSwitchQueue;
using refii::mouselook::kFlagHasHead;
using refii::mouselook::kFlagHostAimApplied;
using refii::mouselook::kFlagLookInverted;
using refii::mouselook::kHeightDeadZone;
using refii::mouselook::kModeAim;
using refii::mouselook::kModeInPlace;
using refii::mouselook::kModeNone;
using refii::mouselook::kModeOrbit;
using refii::vfs::LoadGuestU32;

constexpr uint32_t kRotateCamera = 2u;
constexpr uint32_t kZoomCamera = 4u;

constexpr int32_t kRegistryIndex = -10000;
constexpr int32_t kGlobalsIndex = -10002;

/// The global naming the camera the mouse drives, for the update in flight (CoopHeroLua.cs).
constexpr const char* kDrivenCamera = "RefiiMouseLookCamera";

/// EPlayerMode.PLAYER_MODE_TARGET_LOCK (scripts/miscellaneous/playermodeenum.lua).
constexpr uint32_t kTargetLockMode = 4u;

constexpr int32_t kTypeNil = 0;
constexpr int32_t kTypeNumber = 3;
constexpr int32_t kTypeTable = 5;
constexpr int32_t kTypeUserdata = 7;

enum class Kind { kOther, kStringAndCage, kFirstPerson, kRangedAim };

/// The targeting component, whose `*(+0xC)` holds the stated aim points.
constexpr uint32_t kTargetingComponent = 77u;

bool Plausible(uint32_t at) { return at >= 0x10000u && at < 0xC0000000u; }

float FloatOf(uint32_t bits) {
  float value = 0.0f;
  std::memcpy(&value, &bits, sizeof(value));
  return value;
}

uint32_t BitsOf(float value) {
  uint32_t bits = 0u;
  std::memcpy(&bits, &value, sizeof(bits));
  return bits;
}

/// The program frame as each hook last asked it (TakeTick); guest tick thread only.
uint32_t g_tick = 0u;

/// Timing.GetProgramFrame's member on the game object (TU1 `sub_821B5630` / disc 0x825DA300, both
/// `lwz r3,0xFC(r3); blr`, the natives bound at 0x82312C34 / 0x8233D1CC), asked once per hook.
uint32_t TakeTick(PPCContext& ctx, uint8_t* base) {
  const uint32_t root = LoadGuestU32(base, refii::guest::Address(0x83496AB8u));
  const uint32_t game = Plausible(root) ? LoadGuestU32(base, root + 0xCu) : 0u;
  if (!Plausible(game)) {
    return g_tick;
  }
  PPCContext work = refii::mods::Frame(ctx);
  work.r3.u64 = game;
  if (refii::mods::CallGuest(work, base, refii::guest::Address(0x821B5630u))) {
    g_tick = work.r3.u32;
  }
  return g_tick;
}

uint32_t GameTick() { return g_tick; }

/// The camera wrapper the update runs: the override, else the primary (0x821b94f0..0x821b9508).
uint32_t ActiveCamera(uint8_t* base, uint32_t manager) {
  if (!Plausible(manager)) {
    return 0u;
  }
  const uint32_t overriding = LoadGuestU32(base, manager + 0x3Cu);
  return Plausible(overriding) ? overriding : LoadGuestU32(base, manager + 0x2Cu);
}

/// The wrapper's hero, read as `sub_825ADB80` reads it: `**(*(wrapper+4)+0x10)`.
uint32_t HeroOf(uint8_t* base, uint32_t wrapper) {
  const uint32_t holder = Plausible(wrapper) ? LoadGuestU32(base, wrapper + 4u) : 0u;
  const uint32_t cell = Plausible(holder) ? LoadGuestU32(base, holder + 0x10u) : 0u;
  const uint32_t hero = Plausible(cell) ? LoadGuestU32(base, cell) : 0u;
  return Plausible(hero) ? hero : 0u;
}

/// A hero's player record, component 33 (what `sub_825ADB80` gates on).
uint32_t RecordOf(uint8_t* base, uint32_t hero) {
  return Plausible(hero) ? refii_mod_component(base, hero, 33u) : 0u;
}

/// The ranged aim's owner, `**(aim+4)` (what `sub_8287B258` hands `sub_8219EA40`).
uint32_t AimOwner(uint8_t* base, uint32_t aim) {
  const uint32_t cell = Plausible(aim) ? LoadGuestU32(base, aim + 4u) : 0u;
  const uint32_t entity = Plausible(cell) ? LoadGuestU32(base, cell) : 0u;
  return Plausible(entity) ? entity : 0u;
}

/// Whether the aim's cursor is free (`lbz r11, 0x31(r31)` gates the cursor move at 0x82879954).
bool AimFree(uint8_t* base, uint32_t aim) {
  return Plausible(aim) && refii::vfs::LoadGuestU8(base, aim + 0x31u) != 0u;
}

/// Whether the aim is snapped to a target: the handle at +0x38 resolves (`lwz r11, 4(r26)`, its
/// cell) to an entity whose +0x90 has bit 0x40 (`rlwinm r10, r11, 0,25,25` at 0x8287b628).
bool AimSnapped(uint8_t* base, uint32_t aim) {
  const uint32_t cell = Plausible(aim) ? LoadGuestU32(base, aim + 0x3Cu) : 0u;
  const uint32_t entity = Plausible(cell) ? LoadGuestU32(base, cell) : 0u;
  return Plausible(entity) && (refii::vfs::LoadGuestU8(base, entity + 0x90u) & 0x40u) != 0u;
}

/// `IsTargetLocking` as the camera asks it: Player.HasPlayerMode(player, TARGET_LOCK), whose bound
/// member is `sub_821AA5D8(record33, mode)` (`lwz r3,0x14(r3)` then the mode test).
bool TargetLocked(PPCContext& ctx, uint8_t* base, uint32_t record) {
  if (!Plausible(record)) {
    return false;
  }
  PPCContext work = refii::mods::Frame(ctx);
  work.r3.u64 = record;
  work.r4.u64 = kTargetLockMode;
  return refii::mods::CallGuest(work, base, refii::guest::Address(0x821AA5D8u)) &&
         (work.r3.u32 & 0xFFu) != 0u;
}

/// A guest getter's answer: r3 after the call, `fallback` when the function is not known.
uint32_t Ask(PPCContext& ctx, uint8_t* base, uint32_t tu1, uint32_t r3, uint32_t r4, uint32_t fallback) {
  PPCContext work = refii::mods::Frame(ctx);
  work.r3.u64 = r3;
  work.r4.u64 = r4;
  return refii::mods::CallGuest(work, base, refii::guest::Address(tu1)) ? work.r3.u32 : fallback;
}

/// The receiver's own gates (825adcdc..825add14), asked of the natives that state them:
/// Player.IsInteractiveCutsceneRuleSet(record, 0x10) (TU1 0x822CD090 / disc 0x822CD810, `lwz
/// r11,0x7C(r3); and r10,r11,r4`) and Debug.GetUseFreeCamera (TU1 0x822D2C10 `lbz r3,
/// byte_83496BE9` / disc 0x822D3388 `lbz r3,byte_834969D8`).
bool TakesInput(PPCContext& ctx, uint8_t* base, uint32_t record) {
  return Plausible(record) && (Ask(ctx, base, 0x822CD090u, record, 0x10u, 1u) & 0xFFu) == 0u &&
         (Ask(ctx, base, 0x822D2C10u, 0u, 0u, 1u) & 0xFFu) == 0u;
}

/// The profile's camera sensitivity term, `0.5 + Player.GetCameraSensitivity` (TU1 `sub_824D7F78` /
/// disc 0x8249F0F0, `lfs f1,0x44(r3); blr`).
float SensitivityFactor(PPCContext& ctx, uint8_t* base, uint32_t record) {
  PPCContext work = refii::mods::Frame(ctx);
  work.r3.u64 = record;
  if (!Plausible(record) || !refii::mods::CallGuest(work, base, refii::guest::Address(0x824D7F78u))) {
    return 1.0f;
  }
  const float sensitivity = static_cast<float>(work.f1.f64);
  return std::isfinite(sensitivity) ? 0.5f + std::fmin(std::fmax(sensitivity, 0.0f), 1.0f) : 1.0f;
}

/// Player.IsCameraLookInverted (TU1 0x822D2D68 / disc 0x822D34E0, `lbz r3,0x2A(r3); blr`).
bool LookInverted(PPCContext& ctx, uint8_t* base, uint32_t record) {
  return Plausible(record) && (Ask(ctx, base, 0x822D2D68u, record, 0u, 0u) & 0xFFu) != 0u;
}

/// Timing.GetTickRate (TU1 0x82241AC8 `lfd f0,dbl_83319660; frsp f1,f0` / disc 0x82241AD0 on
/// dbl_83319510): the rate as the scripts see it, single precision.
double TickRate(PPCContext& ctx, uint8_t* base) {
  PPCContext work = refii::mods::Frame(ctx);
  return refii::mods::CallGuest(work, base, refii::guest::Address(0x82241AC8u)) ? work.f1.f64 : 0.0;
}

/// The camera's Lua table, pushed the way `sub_825AEE78` pushes it, with a few field accessors.
/// Everything runs below the caller's stack pointer; the stack is restored on destruction.
class CameraScript {
 public:
  CameraScript(PPCContext& ctx, uint8_t* base, uint32_t wrapper)
      : work_(refii::mods::Frame(ctx, 0x400u)), base_(base) {
    names_ = work_.r1.u32 + 0x200u;
    const uint32_t function = Plausible(wrapper) ? LoadGuestU32(base, wrapper + 0x50u) : 0u;
    const uint32_t self = Plausible(wrapper) ? LoadGuestU32(base, wrapper + 0x18u) : 0u;
    const uint32_t state = Plausible(function) ? LoadGuestU32(base, function + 4u) : 0u;
    if (!Plausible(self) || !Plausible(state)) {
      return;
    }
    L_ = state;
    ref_ = LoadGuestU32(base, self + 4u);
    top_ = Top();
    if (!PushSelf() || Type(-1) != kTypeTable) {
      SetTop(top_);
      L_ = 0u;
    }
  }

  ~CameraScript() {
    if (L_ != 0u) {
      SetTop(top_);
    }
  }

  CameraScript(const CameraScript&) = delete;
  CameraScript& operator=(const CameraScript&) = delete;

  bool open() const { return L_ != 0u; }

  /// The Lua state the camera runs in.
  uint32_t state() const { return L_; }

  /// The camera's table as the global `name`.
  void Publish(const char* name) {
    if (PushSelf()) {
      SetField(kGlobalsIndex, name);
    }
  }

  /// The camera's GameAction receiver, with this script's frame (the table stays pushed; the
  /// receiver's own pushes are relative to the top).
  void Send(uint32_t wrapper, uint32_t action, float x, float y) {
    PPCContext w = work_;
    const uint32_t message = (w.r1.u32 + 0x100u) & ~0xFu;
    std::memset(base_ + message, 0, 24u);
    refii::mods::StoreU32(base_, message, action);
    refii::mods::StoreF32(base_, message + 4u, x);
    refii::mods::StoreF32(base_, message + 8u, y);
    w.r4.u64 = message;
    refii::mods::CallVirtual(w, base_, wrapper, 1u);
  }

  /// `self[name]` (through the class's __index) when it is a number.
  bool Number(const char* name, double* out) {
    GetField(-1, name);
    const bool number = Type(-1) == kTypeNumber;
    if (number) {
      PPCContext w = Work();
      w.r4.s64 = -1;
      rex_lua_tonumber(w, base_);
      *out = w.f1.f64;
    }
    SetTop(-2);
    return number;
  }

  /// `self[name]` as Lua truth (nil and false are false).
  bool Truth(const char* name) {
    GetField(-1, name);
    PPCContext w = Work();
    w.r4.s64 = -1;
    rex_lua_toboolean(w, base_);
    const bool truth = (w.r3.u32 & 0xFFu) != 0u;
    SetTop(-2);
    return truth;
  }

  /// `self[name] or fallback`.
  double NumberOr(const char* name, double fallback) {
    double value = fallback;
    return Number(name, &value) ? value : fallback;
  }

  void SetNumber(const char* name, double value) {
    PPCContext w = Work();
    w.f1.f64 = value;
    rex_lua_pushnumber(w, base_);
    SetField(-2, name);
  }

  /// `self[name] = nil`.
  void SetNil(const char* name) {
    PPCContext w = Work();
    rex_lua_pushnil(w, base_);
    SetField(-2, name);
  }

  /// `self[name]` when it is a CVector3: the userdata holds a pointer to four floats
  /// (`sub_822089B8`: `*lua_newuserdata(L, 4) = vec`, x y z at +0 +4 +8).
  bool Vector(const char* name, float* xyz) {
    GetField(-1, name);
    bool ok = false;
    if (Type(-1) == kTypeUserdata) {
      PPCContext w = Work();
      w.r4.s64 = -1;
      rex_lua_touserdata(w, base_);
      const uint32_t box = w.r3.u32;
      const uint32_t vec = Plausible(box) ? LoadGuestU32(base_, box) : 0u;
      if (Plausible(vec)) {
        for (uint32_t i = 0; i < 3u; ++i) {
          xyz[i] = refii::mods::LoadF32(base_, vec + i * 4u);
        }
        ok = std::isfinite(xyz[0]) && std::isfinite(xyz[1]) && std::isfinite(xyz[2]);
      }
    }
    SetTop(-2);
    return ok;
  }

  /// Whether `self.OverriddenData[name]` is set (CameraBase:GetOverriddenData's table).
  bool Overridden(const char* name) {
    GetField(-1, "OverriddenData");
    bool set = false;
    if (Type(-1) == kTypeTable) {
      GetField(-1, name);
      set = Type(-1) != kTypeNil;
      SetTop(-2);
    }
    SetTop(-2);
    return set;
  }

 private:
  PPCContext Work() const {
    PPCContext w = work_;
    w.r3.u32 = L_;
    return w;
  }

  /// `lua_rawgeti(L, LUA_REGISTRYINDEX, ref)`: the camera's table, as `sub_825AEE78` pushes it.
  bool PushSelf() {
    PPCContext w = Work();
    w.r4.s64 = kRegistryIndex;
    w.r5.u64 = ref_;
    return refii::mods::CallGuest(w, base_, refii::guest::Address(0x82229108u));
  }

  uint32_t Stage(const char* text) {
    const size_t n = std::strlen(text);
    std::memcpy(base_ + names_, text, n);
    base_[names_ + n] = 0;
    return names_;
  }

  int32_t Top() {
    PPCContext w = Work();
    rex_lua_gettop(w, base_);
    return static_cast<int32_t>(w.r3.u32);
  }

  void SetTop(int32_t index) {
    PPCContext w = Work();
    w.r4.s64 = index;
    rex_lua_settop(w, base_);
  }

  int32_t Type(int32_t index) {
    PPCContext w = Work();
    w.r4.s64 = index;
    rex_lua_type(w, base_);
    return static_cast<int32_t>(w.r3.u32);
  }

  void GetField(int32_t index, const char* name) {
    PPCContext w = Work();
    w.r4.s64 = index;
    w.r5.u32 = Stage(name);
    rex_lua_getfield(w, base_);
  }

  void SetField(int32_t index, const char* name) {
    PPCContext w = Work();
    w.r4.s64 = index;
    w.r5.u32 = Stage(name);
    rex_lua_setfield(w, base_);
  }

  PPCContext work_;
  uint8_t* base_;
  uint32_t names_ = 0u;
  uint32_t L_ = 0u;
  uint32_t ref_ = 0u;
  int32_t top_ = 0;
};

/// `_G[name] = nil` on `L`, below the caller's stack pointer.
void ClearGlobal(PPCContext& ctx, uint8_t* base, uint32_t L, const char* name) {
  PPCContext w = refii::mods::Frame(ctx, 0x200u);
  const uint32_t text = w.r1.u32 + 0x100u;
  const size_t n = std::strlen(name);
  std::memcpy(base + text, name, n);
  base[text + n] = 0;
  w.r3.u32 = L;
  rex_lua_pushnil(w, base);
  w = refii::mods::Frame(ctx, 0x200u);
  w.r3.u32 = L;
  w.r4.s64 = kGlobalsIndex;
  w.r5.u32 = text;
  rex_lua_setfield(w, base);
}

/// The camera's look integrator, by the class constants only that integrator reads.
Kind KindOf(CameraScript& script) {
  double value = 0.0;
  if (script.Number("RotateDamp", &value)) {
    return Kind::kStringAndCage;
  }
  if (script.Number("RotateSmoothAmount", &value)) {
    return Kind::kFirstPerson;
  }
  if (script.Number("TendnessNormal", &value)) {
    return Kind::kRangedAim;
  }
  return Kind::kOther;
}

/// The camera this update made: position (+0) and forward (+0x20) of the block the live-camera
/// getter `sub_82265F90` copies to manager+0x90, built by the getter's own builder on the camera
/// it reads (TU1 `82266014 lwz r4,0x3C(r31)` / `8226603C lwz r4,0x2C(r31)` / `82266044 bl
/// sub_821D32C0`; disc `82266004 bl sub_821D3068`) into a frame of ours. False with no camera.
struct LiveCamera {
  float pos[3] = {0.0f, 0.0f, 0.0f};
  float fwd[3] = {0.0f, 0.0f, 0.0f};
};

bool BuildLiveCamera(PPCContext& ctx, uint8_t* base, uint32_t manager, LiveCamera* out) {
  const uint32_t camera = ActiveCamera(base, manager);
  if (!Plausible(camera)) {
    return false;
  }
  // Below a CameraScript's frame (0x400) and its names, which may be live around this call.
  PPCContext work = refii::mods::Frame(ctx, 0x600u);
  const uint32_t block = (work.r1.u32 + 0x100u) & ~0xFu;
  work.r3.u64 = block;
  work.r4.u64 = camera;
  if (!refii::mods::CallGuest(work, base, refii::guest::Address(0x821D32C0u))) {
    return false;
  }
  for (uint32_t i = 0u; i < 3u; ++i) {
    out->pos[i] = refii::mods::LoadF32(base, block + 4u * i);
    out->fwd[i] = refii::mods::LoadF32(base, block + 0x20u + 4u * i);
  }
  return true;
}

/// What the update in flight was handed and what must be taken back out after it: guest tick
/// thread only, between Before and After.
struct Update {
  bool open = false;
  uint32_t wrapper = 0u;
  Kind kind = Kind::kOther;
  float taken = 0.0f;
  float taken_pitch = 0.0f;
  float held = 0.0f;
  float absorbed = 0.0f;
  float absorbed_pitch = 0.0f;
  float factor = 0.0f;
  int32_t mode = kModeNone;
  /// The ranged aim turned with the view, and its owner.
  uint32_t aim = 0u;
  uint32_t hero = 0u;
  bool inverted = false;
  bool host_aim = false;
  float host_fwd[3] = {0.0f, 0.0f, 0.0f};
  double smooth_added = 0.0;
  double smoothed_dx = 0.0;
  double smoothed_dy = 0.0;
  bool smoothed = false;
  /// The Lua state `RefiiMouseLookCamera` was published on, to clear after the update.
  uint32_t published = 0u;
};

Update g_update;

/// The camera whose last handed turn was refused: it is drawn with no turn ahead until one is
/// accepted (its Lua gates — GetCanRotateCamera, a target lock — are seen only on a hand-over).
uint32_t g_refused = 0u;

/// A ranged aim that moved its cursor, by owner: the game tick it last did. An aim seen this tick or
/// the one before is running — the two updates' order within a tick is not relied on.
struct AimSeen {
  uint32_t aim = 0u;
  uint32_t hero = 0u;
  uint32_t tick = 0u;
};

std::array<AimSeen, 4> g_aims{};

/// The hero whose camera the mouse drives (the manager the guest updates itself), as of its last
/// update; and that hero when its active camera is the ranged-aim camera taking the mouse whole.
uint32_t g_mouse_hero = 0u;
uint32_t g_rigid_hero = 0u;

TargetLockFlickTracker g_flick;

/// The heroes whose lock a mod states switches by the wheel, and the game tick each was last
/// stated on (refii_mod_wheel_switches_target).
struct WheelStated {
  uint32_t hero = 0u;
  uint32_t tick = 0u;
};

std::array<WheelStated, 4> g_wheel_stated{};

/// A statement holds for the tick it was made on and the two after it, so a lock stated each tick
/// never lapses between the mod's tick and the camera's update.
constexpr uint32_t kWheelStatementTicks = 2u;

bool WheelSwitches(uint8_t* base, uint32_t hero) {
  if (!Plausible(hero)) {
    return false;
  }
  const uint32_t tick = GameTick();
  for (const WheelStated& stated : g_wheel_stated) {
    if (stated.hero == hero && tick >= stated.tick && tick - stated.tick <= kWheelStatementTicks) {
      return true;
    }
  }
  return false;
}

WheelSwitchQueue g_wheel_switch;

/// Whether a ROTATE of |x| 1 sent now would switch target: the script's re-arm (pc 115..131) or
/// its standing gate (pc 144). See the header.
bool ClearToSwitch(CameraScript& script, uint8_t* base) {
  double last = 0.0;
  if (!script.Number("LastRotateFrame", &last)) {
    return true;
  }
  // The script compares Lua numbers, this VM's 32-bit floats.
  if (static_cast<float>(last) + 1.0f < static_cast<float>(GameTick())) {
    return true;
  }
  return script.Truth("ClearToRotate");
}

/// Under a lock a mod states switches by the wheel: this update's notches (rightward positive)
/// become at most one target switch, and at most one notch waits for the next (see the header).
void SwitchByWheel(CameraScript& script, uint8_t* base, uint32_t wrapper, int32_t notches) {
  int send_dir = 0;
  if (g_wheel_switch.Step(wrapper, notches, ClearToSwitch(script, base), &send_dir)) {
    script.Send(wrapper, kRotateCamera, static_cast<float>(send_dir), 0.0f);
    refii_bridge_mouse_look_flicked();
  }
}

/// Under a target lock: the mouse's turn becomes at most one stick flick (see the header).
void FlickTheLock(CameraScript& script, uint32_t wrapper, float yaw) {
  const int direction = g_flick.Collect(wrapper, yaw);
  if (direction != 0) {
    script.Send(wrapper, kRotateCamera, static_cast<float>(direction), 0.0f);
    refii_bridge_mouse_look_flicked();
  }
}

void NoteAim(uint32_t aim, uint32_t hero, uint32_t tick) {
  AimSeen* slot = nullptr;
  for (AimSeen& seen : g_aims) {
    if (seen.hero == hero) {
      slot = &seen;
      break;
    }
    if (slot == nullptr || seen.tick < slot->tick) {
      slot = &seen;
    }
  }
  *slot = AimSeen{aim, hero, tick};
}

/// The ranged aim `hero` runs, or 0 when none moved its cursor this tick or the one before.
uint32_t AimOf(uint8_t* base, uint32_t hero) {
  if (!Plausible(hero)) {
    return 0u;
  }
  const uint32_t tick = GameTick();
  for (const AimSeen& seen : g_aims) {
    if (seen.hero == hero && tick >= seen.tick && tick - seen.tick <= 1u) {
      return seen.aim;
    }
  }
  return 0u;
}

void TurnGuestPoint(const AimTurn& turn, uint8_t* base, uint32_t address) {
  if (!Plausible(address)) {
    return;
  }
  float pt[3];
  for (uint32_t i = 0; i < 3u; ++i) {
    pt[i] = refii::mods::LoadF32(base, address + i * 4u);
  }
  if (!turn.ApplyPoint(pt)) {
    return;
  }
  for (uint32_t i = 0; i < 3u; ++i) {
    refii::mods::StoreF32(base, address + i * 4u, pt[i]);
  }
}

void AlignGuestPoint(uint8_t* base, uint32_t address, const float cam_pos[3], const float cam_fwd[3]) {
  if (!Plausible(address)) {
    return;
  }
  float pt[3];
  for (uint32_t i = 0; i < 3u; ++i) {
    pt[i] = refii::mods::LoadF32(base, address + i * 4u);
  }
  if (!AlignPointAlongRay(cam_pos, cam_fwd, pt)) {
    return;
  }
  for (uint32_t i = 0; i < 3u; ++i) {
    refii::mods::StoreF32(base, address + i * 4u, pt[i]);
  }
}

/// THE MOUSE'S AIM TURN, before the update of the ranged-aim camera of a hero whose aim runs:
/// hands the camera the host's authoritative aim ray (or the whole delta on the entry tick) when
/// the device is the mouse, the cursor is free and no target is snapped. Otherwise the turn stays
/// pending for the aim's own cursor move (rex_lhRangedAim_MoveCursor below).
void HandToTheAim(PPCContext& ctx, uint8_t* base, uint32_t wrapper, uint32_t hero, uint32_t aim,
                  Update& update) {
  if (refii_bridge_mouse_look_device() == 0 || !Plausible(wrapper)) {
    return;
  }
  CameraScript script(ctx, base, wrapper);
  if (!script.open() || KindOf(script) != Kind::kRangedAim) {
    return;
  }
  g_rigid_hero = hero;
  const uint32_t record = RecordOf(base, hero);
  update.inverted = LookInverted(ctx, base, record);
  if (TakesInput(ctx, base, record) && (!AimFree(base, aim) || AimSnapped(base, aim))) {
    return;
  }

  float yaw = 0.0f;
  float pitch = 0.0f;
  refii_bridge_mouse_look_take(&yaw, &pitch);
  update.open = true;
  update.taken = yaw;
  update.taken_pitch = pitch;
  if (!TakesInput(ctx, base, record)) {
    // The camera takes no input now: the turn is spent, not stored up.
    return;
  }

  update.wrapper = wrapper;
  update.kind = Kind::kRangedAim;
  update.hero = hero;
  update.aim = aim;
  update.factor = SensitivityFactor(ctx, base, record);
  script.Publish(kDrivenCamera);
  update.published = script.state();

  float hfx = 0.0f, hfy = 0.0f, hfz = 0.0f;
  if (refii_bridge_mouse_look_host_aim(&hfx, &hfy, &hfz) != 0) {
    update.host_aim = true;
    update.host_fwd[0] = hfx;
    update.host_fwd[1] = hfy;
    update.host_fwd[2] = hfz;
    script.SetNumber("RefiiHostAimX", hfx);
    script.SetNumber("RefiiHostAimY", hfy);
    script.SetNumber("RefiiHostAimZ", hfz);
    script.SetNil("RefiiAimYaw");
    script.SetNil("RefiiAimTilt");
  } else {
    script.SetNil("RefiiHostAimX");
    script.SetNil("RefiiHostAimY");
    script.SetNil("RefiiHostAimZ");
    script.SetNumber("RefiiAimYaw", static_cast<double>(yaw) * update.factor);
    script.SetNumber("RefiiAimTilt",
                     static_cast<double>(update.inverted ? -pitch : pitch) * update.factor);
  }
  update.mode = kModeAim;
}

/// After the ranged-aim camera's update: turns or ray-aligns the aim's points and states the account.
void StateTheAim(PPCContext& ctx, uint8_t* base, uint32_t manager, Update& update) {
  static const char* const kFields[] = {"RefiiHostAimX",  "RefiiHostAimY",   "RefiiHostAimZ",
                                        "RefiiHostAimApplied", "RefiiAimYaw", "RefiiAimTilt",
                                        "RefiiAimTurned", "RefiiAimTilted",  "RefiiAimRightX",
                                        "RefiiAimRightY", "RefiiAimPivot"};
  const bool current = update.wrapper == ActiveCamera(base, manager);
  float head[3] = {0.0f, 0.0f, 0.0f};
  float pivot[3] = {0.0f, 0.0f, 0.0f};
  float limit = 0.0f;
  bool has_head = false;
  bool host_applied = false;
  bool turned = false;
  double yaw = 0.0, tilt = 0.0, rx = 0.0, ry = 0.0;
  {
    CameraScript script(ctx, base, current ? update.wrapper : 0u);
    if (script.open()) {
      has_head = script.Vector("RefiiAimPivot", head);
      host_applied = has_head && script.Truth("RefiiHostAimApplied");
      if (!host_applied && has_head) {
        turned = script.Number("RefiiAimTurned", &yaw) && script.Number("RefiiAimTilted", &tilt) &&
                 script.Number("RefiiAimRightX", &rx) && script.Number("RefiiAimRightY", &ry) &&
                 std::isfinite(yaw) && std::isfinite(tilt);
      }
      limit = static_cast<float>(script.NumberOr("AngleLimit", 0.0) * 180.0 / 3.14159265358979323846);
      for (const char* field : kFields) {
        script.SetNil(field);
      }
    }
  }

  LiveCamera camera;
  const bool live = Plausible(manager) && BuildLiveCamera(ctx, base, manager, &camera);
  if (host_applied && current && live) {
    const float* cam_pos = camera.pos;
    const float* cam_fwd = camera.fwd;
    for (const uint32_t at : {0x70u, 0x80u, 0x90u}) {
      AlignGuestPoint(base, update.aim + at, cam_pos, cam_fwd);
    }
    const uint32_t targeting = refii_mod_component(base, update.hero, kTargetingComponent);
    const uint32_t stated = Plausible(targeting) ? LoadGuestU32(base, targeting + 0xCu) : 0u;
    if (Plausible(stated)) {
      AlignGuestPoint(base, stated + 0x20u, cam_pos, cam_fwd);
      AlignGuestPoint(base, stated + 0x30u, cam_pos, cam_fwd);
    }
  } else if (turned) {
    const AimTurn turn(head, yaw, tilt, rx, ry);
    for (const uint32_t at : {0x70u, 0x80u, 0x90u}) {
      TurnGuestPoint(turn, base, update.aim + at);
    }
    const uint32_t targeting = refii_mod_component(base, update.hero, kTargetingComponent);
    const uint32_t stated = Plausible(targeting) ? LoadGuestU32(base, targeting + 0xCu) : 0u;
    if (Plausible(stated)) {
      TurnGuestPoint(turn, base, stated + 0x20u);
      TurnGuestPoint(turn, base, stated + 0x30u);
    }
    update.absorbed = static_cast<float>(yaw);
    update.absorbed_pitch = static_cast<float>(tilt);
  }

  if ((host_applied && current && live) || turned) {
    // The aim point it just wrote, stated as the reticule setter's (reticule_hooks.cpp).
    const float point[3] = {refii::mods::LoadF32(base, update.aim + 0x90u), refii::mods::LoadF32(base, update.aim + 0x94u),
                            refii::mods::LoadF32(base, update.aim + 0x98u)};
    refii::vfs::StateReticulePoint(base, update.aim, point);
  }

  bool ok = (host_applied || turned) && current && live;
  if (ok) {
    // The head relative to the camera this update placed, along its level forward, its level right
    // (the heading's right, `(fy, -fx)`) and up.
    const float fx = camera.fwd[0];
    const float fy = camera.fwd[1];
    const float level = std::sqrt(fx * fx + fy * fy);
    const float ox = head[0] - camera.pos[0];
    const float oy = head[1] - camera.pos[1];
    const float oz = head[2] - camera.pos[2];
    if (level > 1e-4f && std::isfinite(ox) && std::isfinite(oy) && std::isfinite(oz) &&
        ox * ox + oy * oy + oz * oz < 25.0f * 25.0f) {
      pivot[0] = (ox * fx + oy * fy) / level;
      pivot[1] = (ox * fy - oy * fx) / level;
      pivot[2] = oz;
    } else {
      ok = false;
    }
  }
  if (!ok) {
    update.mode = kModeNone;
  }

  const uint32_t flags = (update.inverted ? kFlagLookInverted : 0u) |
                         (host_applied ? kFlagHostAimApplied : 0u) |
                         (has_head ? kFlagHasHead : 0u);
  refii_bridge_mouse_look_state_ex(GameTick(), update.taken, update.taken_pitch, 0.0f,
                                   update.absorbed, update.absorbed_pitch, update.factor, pivot[0],
                                   pivot[1], pivot[2], limit, update.mode,
                                   update.mode == kModeAim ? update.aim : 0u, head[0], head[1],
                                   head[2], flags);
}

/// SAC: the rotate through the camera's receiver, made whole — or, under a target lock, a flick or
/// a wheel switch.
/// Sets the update's account.
void HandToStringAndCage(PPCContext& ctx, CameraScript& script, uint8_t* base, uint32_t wrapper,
                         uint32_t hero, uint32_t record, float yaw, float pitch, int32_t wheel,
                         const WheelSwitchQueue& waiting, Update& update) {
  update.factor = SensitivityFactor(ctx, base, record);
  const bool locked = TargetLocked(ctx, base, record);
  double speed = 0.0;
  const double rate = TickRate(ctx, base);
  if (!script.Number("RotateSpeed", &speed) || !(rate > 0.0) || !(speed > 0.0)) {
    update.mode = kModeNone;
    return;
  }

  // x in the receiver's units: a posted degree is a degree of turn at sensitivity 0.5.
  const double per_unit = speed / rate;
  const float x = static_cast<float>(yaw / per_unit);
  float y = static_cast<float>(pitch / per_unit);
  const bool height = std::fabs(y) > kHeightDeadZone;
  if (!height) {
    update.held = pitch;
    y = 0.0f;
  }

  if (locked && WheelSwitches(base, hero)) {
    // The lock holds still under the mouse's movement; the wheel switches.
    g_flick.Reset();
    g_wheel_switch = waiting;
    SwitchByWheel(script, base, wrapper, wheel);
    g_refused = wrapper;
  } else if (locked) {
    FlickTheLock(script, wrapper, yaw);
    g_refused = wrapper;
  } else if (x != 0.0f) {
    g_flick.ClearSpent();
    double before = 0.0;
    double after = 0.0;
    const bool had = script.Number("RotateRight", &before);
    script.Send(wrapper, kRotateCamera, x, 0.0f);
    if (script.Number("RotateRight", &after) && (!had || after != before)) {
      script.SetNumber("SmoothRotateRight", script.NumberOr("SmoothRotateRight", 0.0) + after);
      update.smooth_added = after;
      update.absorbed = static_cast<float>(-after);
      if (std::fabs(yaw) > 1e-3f) {
        update.factor = static_cast<float>(-after / yaw);
      }
      g_refused = 0u;
    } else {
      g_refused = wrapper;
    }
  }

  if (height) {
    script.Send(wrapper, kZoomCamera, 0.0f, y);
  }
  update.mode = g_refused == wrapper ? kModeNone : kModeOrbit;
}

/// First person: the rotate through the camera's receiver, then moved past its clamp and easing.
/// A camera bound to a target (OverriddenData.BoundTarget / BoundEntity: the yaw clamped about it,
/// or sprung back by SmoothXOffset) keeps its own path whole, and is drawn as it states it.
void HandToFirstPerson(PPCContext& ctx, CameraScript& script, uint8_t* base, uint32_t wrapper,
                       uint32_t record, float yaw, float pitch, Update& update) {
  double speed = 0.0;
  double smooth = 0.0;
  if (!script.Number("RotateSpeed", &speed) || !script.Number("RotateSmoothAmount", &smooth) ||
      !(speed > 0.0)) {
    update.mode = kModeNone;
    return;
  }

  // With no easing (RotateSmoothAmount 0) the smoothed value is the clamped raw one and nothing
  // can be added past it: the camera's own path stands then too.
  const bool own = smooth <= 0.0 || script.Overridden("BoundTarget") ||
                   script.Overridden("BoundEntity");
  update.factor = SensitivityFactor(ctx, base, record);
  if (yaw != 0.0f || pitch != 0.0f) {
    const double rx0 = script.NumberOr("RotateX", 0.0);
    const double ry0 = script.NumberOr("RotateY", 0.0);
    script.Send(wrapper, kRotateCamera, static_cast<float>(yaw * update.factor / speed),
                static_cast<float>(pitch * update.factor / speed));
    const double dx = script.NumberOr("RotateX", 0.0) - rx0;
    const double dy = script.NumberOr("RotateY", 0.0) - ry0;
    if (dx == 0.0 && dy == 0.0) {
      g_refused = wrapper;
    } else {
      g_refused = 0u;
      if (!own) {
        const double scale = (smooth + 1.0) / smooth;
        script.SetNumber("RotateX", rx0);
        script.SetNumber("RotateY", ry0);
        script.SetNumber("SmoothedRotateX", script.NumberOr("SmoothedRotateX", 0.0) + dx * scale);
        script.SetNumber("SmoothedRotateY", script.NumberOr("SmoothedRotateY", 0.0) + dy * scale);
        update.smoothed = true;
        update.smoothed_dx = dx;
        update.smoothed_dy = dy;
        update.absorbed = static_cast<float>(dx * speed);
      }
    }
  }
  update.mode = own || g_refused == wrapper ? kModeNone : kModeInPlace;
}

}  // namespace

/// Before the guest's update of `manager` (r3 of rex_lhCameraManager_Update): hands the mouse's
/// pending turn to the camera that update is about to run.
extern "C" void RefiiMouseLookBeforeCameraUpdate(PPCContext& ctx, uint8_t* base, uint32_t manager) {
  TakeTick(ctx, base);
  g_update = Update{};
  // Every update takes the wheel, and the notch waiting on a lock's gate is kept only by an update
  // of a wheel-switched lock (HandToStringAndCage): a notch never waits for a lock that comes later.
  const int32_t wheel = refii_bridge_mouse_look_take_wheel();
  const WheelSwitchQueue waiting = g_wheel_switch;
  g_wheel_switch.Reset();
  const uint32_t wrapper = ActiveCamera(base, manager);
  const uint32_t hero = HeroOf(base, wrapper);
  g_mouse_hero = hero;
  g_rigid_hero = 0u;
  if (const uint32_t aim = AimOf(base, hero); aim != 0u) {
    HandToTheAim(ctx, base, wrapper, hero, aim, g_update);
    return;
  }

  float yaw = 0.0f;
  float pitch = 0.0f;
  refii_bridge_mouse_look_take(&yaw, &pitch);
  g_update.open = true;
  g_update.taken = yaw;
  g_update.taken_pitch = pitch;

  const uint32_t record = RecordOf(base, hero);
  g_update.inverted = LookInverted(ctx, base, record);
  if (!Plausible(wrapper) || !TakesInput(ctx, base, record)) {
    // No camera to turn, or the camera takes no input now: the turn is spent, not stored up.
    return;
  }

  CameraScript script(ctx, base, wrapper);
  if (!script.open()) {
    return;
  }
  g_update.wrapper = wrapper;
  g_update.kind = KindOf(script);
  if (g_refused != 0u && g_refused != wrapper) {
    g_refused = 0u;
  }

  switch (g_update.kind) {
    case Kind::kStringAndCage:
      if (refii_bridge_mouse_look_device() != 0) {
        script.Publish(kDrivenCamera);
        g_update.published = script.state();
      }
      HandToStringAndCage(ctx, script, base, wrapper, hero, record, yaw, pitch, wheel, waiting,
                          g_update);
      break;
    case Kind::kFirstPerson:
      HandToFirstPerson(ctx, script, base, wrapper, record, yaw, pitch, g_update);
      break;
    case Kind::kRangedAim:
    case Kind::kOther:
      break;
  }
}

/// After the update: takes the mouse's turn back out of the camera's easing, refreshes the live
/// camera, and states the account, stamped with the game tick the update ran on.
extern "C" void RefiiMouseLookAfterCameraUpdate(PPCContext& ctx, uint8_t* base, uint32_t manager) {
  if (!g_update.open) {
    return;
  }
  TakeTick(ctx, base);
  Update update = g_update;
  g_update = Update{};
  if (update.published != 0u) {
    ClearGlobal(ctx, base, update.published, kDrivenCamera);
  }
  if (update.kind == Kind::kRangedAim) {
    StateTheAim(ctx, base, manager, update);
    return;
  }

  // An override the update dropped (manager+0x3C cleared at 0x821b952c) is gone with its state.
  const bool current = update.wrapper != 0u && update.wrapper == ActiveCamera(base, manager);
  float pivot = 0.0f;
  {
    CameraScript script(ctx, base, current ? update.wrapper : 0u);
    if (script.open() && update.smooth_added != 0.0) {
      script.SetNumber("SmoothRotateRight",
                       script.NumberOr("SmoothRotateRight", 0.0) - update.smooth_added);
      // ApplyRotateVector zeroes RotateRight when it turned; a camera without its PreBound
      // positions yet did not, and the turn handed to it is taken back out unspent.
      const double left = script.NumberOr("RotateRight", 0.0);
      if (left != 0.0) {
        script.SetNumber("RotateRight", left - update.smooth_added);
        update.absorbed = 0.0f;
      }
    }
    if (script.open() && update.smoothed) {
      script.SetNumber("SmoothedRotateX", script.NumberOr("SmoothedRotateX", 0.0) - update.smoothed_dx);
      script.SetNumber("SmoothedRotateY", script.NumberOr("SmoothedRotateY", 0.0) - update.smoothed_dy);
    }

    LiveCamera camera;
    const bool live = Plausible(manager) && BuildLiveCamera(ctx, base, manager, &camera);
    if (update.mode == kModeOrbit) {
      // The camera looks at RollingFocalPos from where it was placed: the turn's vertical axis
      // lies on the level line of sight, this far out.
      float focus[3] = {0.0f, 0.0f, 0.0f};
      if (script.open() && live && script.Vector("RollingFocalPos", focus)) {
        const float dx = focus[0] - camera.pos[0];
        const float dy = focus[1] - camera.pos[1];
        pivot = std::sqrt(dx * dx + dy * dy);
      }
      if (!(pivot > 0.05f && pivot < 200.0f)) {
        update.mode = kModeNone;
        pivot = 0.0f;
      }
    }
  }
  if (!current) {
    update.mode = kModeNone;
  }

  const uint32_t flags = update.inverted ? kFlagLookInverted : 0u;
  refii_bridge_mouse_look_state_ex(GameTick(), update.taken, update.taken_pitch, update.held,
                                   update.absorbed, 0.0f, update.factor, pivot, 0.0f, 0.0f, 0.0f,
                                   update.mode, 0u, 0.0f, 0.0f, 0.0f, flags);
}

/// A mod's statement that `hero`'s target lock switches by the mouse wheel for this game tick (see
/// the header): made each tick the lock holds, stamped with the program frame the camera hooks last
/// asked (a statement made before this tick's camera update carries the previous frame, inside
/// kWheelStatementTicks). Any hero; it acts only where the mouse drives that
/// hero's camera.
extern "C" void refii_mod_wheel_switches_target(uint8_t* base, uint32_t hero) {
  if (!Plausible(hero)) {
    return;
  }
  const uint32_t tick = GameTick();
  WheelStated* slot = nullptr;
  for (WheelStated& stated : g_wheel_stated) {
    if (stated.hero == hero) {
      slot = &stated;
      break;
    }
    if (slot == nullptr || stated.tick < slot->tick || tick < stated.tick) {
      slot = &stated;
    }
  }
  *slot = WheelStated{hero, tick};
}

// The ranged aim's cursor move (r3 the aim, r4 its stick: x in the high word, y in the low). The
// aim is noted for its owner's camera update. When that camera takes the mouse whole (above), the
// turn is left to it; otherwise — a snapped target, or a camera other than the ranged-aim one —
// everything the mouse turned since the last move joins the stick at the cursor's own gain, the
// aim's clamps and target search apply to it as to the stick, and nothing is drawn ahead of it.
// Only the mouse's own hero's aim takes it: a split-screen partner's aim runs here too.
REX_EXTERN(rex_lhRangedAim_MoveCursor) {
  REX_FUNC_PROLOGUE();
  const uint32_t tick = TakeTick(ctx, base);
  const uint32_t aim = ctx.r3.u32;
  const uint32_t hero = AimOwner(base, aim);
  if (Plausible(hero)) {
    NoteAim(aim, hero, tick);
  }
  const bool mine = Plausible(hero) && hero == g_mouse_hero;
  const bool camera_takes = hero == g_rigid_hero && AimFree(base, aim) && !AimSnapped(base, aim);
  if (!mine || camera_takes) {
    if (camera_takes && refii_bridge_mouse_look_device() != 0) {
      const float sx = FloatOf(static_cast<uint32_t>(ctx.r4.u64 >> 32));
      const float sy = FloatOf(static_cast<uint32_t>(ctx.r4.u64));
      if (sx == 0.0f && sy == 0.0f) {
        // Keep the guest cursor pinned at screen center so target search & raycasts fire dead-center.
        refii::mods::StoreF32(base, aim + 0x20u, 0.0f);
        refii::mods::StoreF32(base, aim + 0x24u, 0.0f);
      }
    }
    __imp__rex_lhRangedAim_MoveCursor(ctx, base);
    return;
  }

  float yaw = 0.0f;
  float pitch = 0.0f;
  refii_bridge_mouse_look_take(&yaw, &pitch);
  const uint32_t record33 = RecordOf(base, hero);
  const bool inverted = LookInverted(ctx, base, record33);
  if ((yaw != 0.0f || pitch != 0.0f) && TakesInput(ctx, base, record33)) {
    uint32_t record = 0u;
    {
      PPCContext work = refii::mods::Frame(ctx);
      work.r3.u64 = hero;
      if (refii::mods::CallGuest(work, base, refii::guest::Address(0x8219EA40u))) {
        record = work.r3.u32;
      }
    }

    const double rate = TickRate(ctx, base);
    const double speed = Plausible(record) ? refii::mods::LoadF32(base, record + 0x38u) : 0.0;
    const double across = refii::mods::LoadF32(base, refii::guest::Address(0x83319514u));
    const double up = refii::mods::LoadF32(base, refii::guest::Address(0x83319518u));
    const double gain_x = rate > 0.0 ? speed * across / rate : 0.0;
    const double gain_y = rate > 0.0 ? speed * up / rate : 0.0;
    if (std::isfinite(gain_x) && std::isfinite(gain_y) && std::fabs(gain_x) > 1e-6 &&
        std::fabs(gain_y) > 1e-6) {
      constexpr double kRadians = 3.14159265358979323846 / 180.0;
      const double signed_pitch = inverted ? -pitch : pitch;
      const float x = FloatOf(static_cast<uint32_t>(ctx.r4.u64 >> 32)) +
                      static_cast<float>(yaw * kRadians / gain_x);
      const float y = FloatOf(static_cast<uint32_t>(ctx.r4.u64)) +
                      static_cast<float>(signed_pitch * kRadians / gain_y);
      ctx.r4.u64 = (static_cast<uint64_t>(BitsOf(x)) << 32) | BitsOf(y);
    }
  }

  const uint32_t flags = inverted ? kFlagLookInverted : 0u;
  refii_bridge_mouse_look_state_ex(tick, yaw, pitch, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f,
                                   0.0f, kModeNone, 0u, 0.0f, 0.0f, 0.0f, flags);
  __imp__rex_lhRangedAim_MoveCursor(ctx, base);
}
