// PLAYER TWO'S D-PAD AND TARGETED READOUT in local co-op, from hero two's own player update. On split
// screen for player two's half, and on the shared screen for a hero player two's corner (a henchman keeps
// the shared screen's one d-pad and readout, `sub_822D1B48`'s local hero).
//
// The entry point: component 33's update, CECPlayer vtable slot 14 (+0x38) — TU1 `sub_823EDF80` (vtable
// 0x82003168, slot 0x820031A0), disc `sub_823CC9A8` (vtable 0x82003188, slot 0x820031C0) — runs for every
// player's component, r3 = the component (`mr r31,r3` 0x823EDF8C / 0x823CC9B4). It does the local hero's
// d-pad pass only for the owner `lwz r30,4(r31)` (0x823EE078 / 0x823CCAA0) equal to `players+104`'s
// entity (`cmplw cr6,r30,r11; bne` 0x823EE0AC / 0x823CCAD4, then `bl sub_823F07C0` 0x823EE0C8 / disc
// `bl sub_823CF1E8` 0x823CCAF0). Hero two's update reaches the same gate with its own component and skips
// it; after it returns, player two's are stated from the SAME calls, made for that component:
//   d-pad   — `sub_823D28F8` builds four slots (`sub_823D3650`, 28 bytes each), fills them with
//             `sub_823E51A0(component 33, slots, 1)` (`sub_822D1B48`, 0x822D1EB0 `li r5,1`; a3 = 1 keeps
//             the spade slot), and `sub_823D2C98` gives each slot's element (up, left, down, right —
//             `sub_823D34B8`) the `IconGraphic` of the slot's definition (`sub_82805258`, `sub_82323540`),
//             or `Art\GUI\WheelIcons\expressions.tex` when the slot is empty (type 1 at +4, types 2..4 at
//             +20: `sub_823D2C98`'s own test, 0x823D2DF8..0x823D2E1C). The fill also drives the shared
//             dig-hint tutorial (ids 14 and 15, 0x823E5EE0..0x823E5F34); those calls are skipped for
//             player two's fill (RefiiCoopDpadQuerySkip), so the tutorial stays the local hero's.
//   readout — the guest's driver `sub_82176808` run for hero two's focus target (p2_targeted_stated.cpp).
#include <atomic>
#include <cstdint>
#include <string>

#include "core/guest_build.h"
#include "core/guest_state.h"
#include "core/payload_bridge_fable2.h"
#include "core/refii_coop_role.h"
#include "core/refii_mod.h"
#include "hooks/ppc_externs.h"
#include "vfs_hooks_private.h"

PPC_EXTERN_FUNC(__imp__rex_CECPlayer_Update);

extern "C" int RefiiCoopSplitScreen(void);

namespace refii::vfs {

uint32_t CallGuestAt(PPCContext& ctx, uint8_t* base, const PPCContext& saved, uint32_t frame,
                     uint32_t address, uint32_t r3, uint32_t r4 = 0u, uint32_t r5 = 0u);
uint32_t PlaceGuestString(uint8_t* base, uint32_t at, const char* text);
void DrivePlayerTwoTargeted(PPCContext& ctx, uint8_t* base, uint32_t hero);

/// Set across player two's d-pad fill, so the shared tutorial calls inside it are skipped.
std::atomic<bool> g_dpad_two_querying{false};

namespace {

bool Plausible(uint32_t at) { return at >= 0x10000u && at < 0xC0000000u; }

/// A NUL-terminated guest string (the return of `sub_82323540`), at most `cap` bytes.
std::string GuestCString(uint8_t* base, uint32_t at, uint32_t cap = 260u) {
  std::string text;
  for (uint32_t i = 0; i < cap; ++i) {
    const uint8_t c = LoadGuestU8(base, at + i);
    if (c == 0u) {
      break;
    }
    text.push_back(static_cast<char>(c));
  }
  return text;
}

/// Hero two while player two's HUD is ours to state (split screen, or a local game with a hero player
/// two), else 0.
uint32_t PlayerTwoHudHero(uint8_t* base) {
  const bool stated = RefiiCoopSplitScreen() != 0 || (RefiiCoopIsLocalGame(base) != 0 && refii_bridge_two_is_hero() != 0);
  return stated ? refii_mod_player_hero(base, 2) : 0u;
}

void StatePlayerTwoHud(PPCContext& ctx, uint8_t* base, uint32_t pad, uint32_t hero) {
  const PPCContext saved = ctx;
  const uint32_t frame = (saved.r1.u32 - 0x400u) & ~0xFu;
  const uint32_t slots = frame + 0x20u;      // the vector object (16 bytes)
  const uint32_t proto = frame + 0x40u;      // the empty slot it is filled with (28 bytes)
  const uint32_t prop = PlaceGuestString(base, frame + 0x80u, "IconGraphic");
  for (uint32_t at = slots; at < frame + 0x78u; at += 4u) {
    StoreGuestU32(base, at, 0u);
  }

  std::string icons[4];
  CallGuestAt(ctx, base, saved, frame, refii::guest::Address(0x823D3650u), slots, 4u, proto);
  if (Plausible(LoadGuestU32(base, slots + 4u))) {
    g_dpad_two_querying.store(true, std::memory_order_relaxed);
    CallGuestAt(ctx, base, saved, frame, refii::guest::Address(0x823E51A0u), pad, slots, 1u);
    g_dpad_two_querying.store(false, std::memory_order_relaxed);
    const uint32_t begin = LoadGuestU32(base, slots + 4u);
    const uint32_t end = LoadGuestU32(base, slots + 8u);
    for (uint32_t i = 0; i < 4u && begin + (28u * (i + 1u)) <= end; ++i) {
      const uint32_t slot = begin + (28u * i);
      const uint32_t type = LoadGuestU32(base, slot);
      const bool filled = type == 1u ? LoadGuestU32(base, slot + 4u) != 0u
                                     : (type > 1u && type <= 4u && LoadGuestU32(base, slot + 20u) != 0u);
      icons[i] = "Art\\GUI\\WheelIcons\\expressions.tex";
      if (filled) {
        const uint32_t def = CallGuestAt(ctx, base, saved, frame, refii::guest::Address(0x82805258u), slot);
        if (Plausible(def)) {
          const uint32_t text = CallGuestAt(ctx, base, saved, frame, refii::guest::Address(0x82323540u), def, prop);
          icons[i] = Plausible(text) ? GuestCString(base, text) : std::string();
        }
      }
    }
    CallGuestAt(ctx, base, saved, frame, refii::guest::Address(0x823D3808u), slots);
  }

  DrivePlayerTwoTargeted(ctx, base, hero);

  const char* const paths[4] = {icons[0].c_str(), icons[1].c_str(), icons[2].c_str(), icons[3].c_str()};
  refii_bridge_player_two_hud_state(1, paths);

  static uint64_t stated = 0u;
  ++stated;
  if (stated <= 4u || (stated & (stated - 1u)) == 0u) {
    REXLOG_INFO("Refii player two HUD: stated from hero two's update #{} (hero 0x{:08X}, component 33 0x{:08X})",
                stated, hero, pad);
  }
}

}  // namespace

/// Once per pump tick: player two's HUD is withdrawn while it is not ours to state or there is no hero
/// two, as then no update of hero two's states it.
void ClearUnstatedPlayerTwoHud(uint8_t* base) {
  if (PlayerTwoHudHero(base) == 0u) {
    refii_bridge_player_two_hud_state(0, nullptr);
    refii_bridge_player_two_targeted_state(0, nullptr, nullptr);
  }
}

}  // namespace refii::vfs

/// Whether player two's d-pad fill is running (coop_hero_hooks.cpp skips the shared tutorial).
int32_t refii_bridge_dpad_query_two(void) {
  return refii::vfs::g_dpad_two_querying.load(std::memory_order_relaxed) ? 1 : 0;
}

REX_EXTERN(rex_CECPlayer_Update) {
  REX_FUNC_PROLOGUE();
  const uint32_t component = ctx.r3.u32;
  __imp__rex_CECPlayer_Update(ctx, base);
  if (!refii::vfs::Plausible(component)) {
    return;
  }
  const uint32_t hero = refii::vfs::PlayerTwoHudHero(base);
  if (hero != 0u && refii::vfs::LoadGuestU32(base, component + 4u) == hero) {
    refii::vfs::StatePlayerTwoHud(ctx, base, component, hero);
  }
}
