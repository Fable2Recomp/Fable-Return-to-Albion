// THE PORTED SCREENS (S7). Each handler slot below is a full replacement: it keeps the guest's
// statements of the screen's data and its game side effects, as direct calls, and drops what
// only draws or animates. Godot drives the rest through the levers at the end of each file
// (guest_tick_pump.cpp dispatches them). The handler objects stay registered.
//
// Slot layout (vtable): +8 OnEnter, +16 Update, +20 OnMenuEvent(h, event), +24
// OnScreenAction(h, code, player), +36 OnExit. TU1 / disc addresses on each function.
#include <algorithm>
#include <cctype>
#include <cstdint>
#include <cstring>
#include <initializer_list>
#include <string>

#include <rex/logging.h>

#include "core/guest_build.h"
#include "core/refii_mod.h"
#include "hooks/gui_screen_stub_support.h"
#include "hooks/gui_screen_stubs.h"
#include "hooks/page_fills_stated.h"
#include "hooks/ppc_externs.h"
#include "vfs_hooks_private.h"

extern "C" int RefiiCoopGetOwnHero(void);
extern "C" uint32_t RefiiCoopPlayerDog(uint8_t* base, int player);

using namespace refii::vfs::stub;
using refii::guest::Address;
using refii::mods::LoadU32;
using refii::mods::StoreU32;

namespace {

bool g_logbook_update_said = false;

}  // namespace

// ---- THE LOGBOOK (17; disc 16) — vtable 0x820D0110 / 0x820C04C4 ----------------------------
//
// OnEnter TU1 0x826D8DD8 / disc 0x82581A68. Kept, in the guest's order: the change detectors
// h+96/h+100 = -1; orb mode (h+4 == 2): the `LogbookMenuOrb` repopulate (0x826D8E50) and the stats
// fill `sub_829BAEB8(h+384, h+24)` (0x826D8E68 / disc 0x828D4298); else the tab strip
// `sub_826B8348(*(G+76), 7)` (0x826D8E88 / 0x8240B218), the hero (`lhEntity_GetModel` /
// `GetRenderObject` on h+4) into h+132/+280/+316, the stats fill on hero component 57 + 12 when
// present (0x826D9050), and the eight page objects pushed into the page vector (`sub_82B49750` /
// `sub_8228A900`); then the page registration `sub_82990610(h+52, &pages, 0x8349B454, pres, 1)`
// (0x826D90D8 / 0x828CE060 with 0x83498A3C), h+93 = 0, the row population h+32 vf+4
// (`sub_829B8648` / 0x828D1A28), the "Dog" row ghost `sub_823DF660(17, "Dog", !sub_826D99C8(h), 0)`
// (0x826D9128 / 0x8283F948, id 16 on disc) and the gold text `sub_8246B5E8(pres, 0x8349B458, 1)`
// (0x826D914C / 0x82837218 with 0x83498A40). Dropped: the open sound, vf+4 (0x826D8DF4).
//
// THE HERO PAGES ARE STATED BY THEIR OWN SHOWS. The registration runs each page's slot 1 (`sub_82990610`:
// `(*(*page + 4))(page)` over the page vector; disc `sub_828CE060` the same), once per open, as on the 360:
// morality `sub_829B9030` (vtable 0x820EEB14 at h+0x68; disc `sub_828D2410`, 0x820E2B5C) → `sub_829B91F0` —
// the two fractions to its sliders (`sub_82881E38` 0x829B9250 / 0x829B925C, `@Slider.Set`), the band
// NAME / DESC by `lhGuiElement_SetTextFromTag`, the four axis captions, the title (`Lua_Stats_GetTitle`
// 0x829B94BC); renown `sub_829B9658` (h+0xFC; disc `sub_828D2A38`) — the renown number
// (`lhHeroStats_GetRenown` 0x829B9878 → SetText), the title (0x829B98C0); attractiveness `sub_829BA158`
// (h+0x120; disc `sub_828D3538`) — the meter (its writer `sub_829BA860`, `bl` 0x829BA414 /
// disc 0x828D37F4 → `@Slider.Set`), the eleven rows (`sub_829BABF0` on `…Attractiveness.<Row>Value`), the
// title. Each page reads the hero at page+28 (h+132 / h+280 / h+316 above). The registration runs inside
// screen 17's "pages" fill (page_fills_stated.cpp): every element those Shows find by name is stated as
// one `@PageFill 17 pages 0`, the renown page's six region rows and the tick or cross of its five
// expressions (`sub_829B9960`) with them. The dog page's fill `sub_829BC750` (disc `sub_828D5B30`) is run by
// that page's per-tick slot, which the dropped book tick no longer calls: Godot fills the page from the
// sampled dog (Engine_UiLogbookPage), player two's own on player two's book. The whole open runs for the
// screen's owner (OwnerScope): the completed-quest rows' list picks "the local player" inline.
//
// THE BOOK'S PLAYER IS h+4. The open picks its hero on it (`lwz r11,4(r30)` / `cmpwi cr6,r11,0` 0x826D8E8C,
// then `lhEntity_GetModel` hero one 0x826D8EB0 or `lhEntity_GetRenderObject` hero two 0x826D8EB8; disc
// 0x82581B1C / 0x82581B40 / 0x82581B48), and that hero is the page+28 every Show above reads (morality
// 0x829B90A8, renown 0x829B9668, attractiveness 0x829BA1A8; disc 0x828D2488 / 0x828D2A48 / 0x828D3588), the
// stats fill's and the dog ghost's. The only call naming screen 17 that states h+4 is the orb's, 2 through
// vf+32 (`sub_823C48D8` 0x823C4900..0x823C4910 / disc `sub_824F9B08` 0x824F9B30..0x824F9B40); the pause tab
// states none (`sub_826B89E0` case 5: SetScreen / SetActiveScreen / EnterGuiMode). So, as the abilities
// book's own open takes it (`FindScreenHandler(QM, 0)` / `lwz r11,4(r3)` / `stw r11,4(r31)` 0x826C2150..
// 0x826C216C; disc 0x8259E100..0x8259E11C), the book is the pause root's owner's (root+4: 0 player one,
// 1 player two), stated through the handler's own setter vf+32 (0x82EC34C8 / disc 0x82348CA8,
// `stw r4,4(r3)`). The orb book keeps its 2.
REX_EXTERN(rex_lhGuiLogbookScreen_OnEnter) {
  REX_FUNC_PROLOGUE();
  OwnerScope owner(base, 17u, false);
  const uint32_t h = ctx.r3.u32;
  const Scratch s = Claim(ctx);
  const uint32_t pages = s.data;          // {?, begin, end, capacity}
  const uint32_t item = s.data + 0x10u;   // the page pointer handed to the push
  const uint32_t text = s.data + 0x20u;   // a CCharString handle and its characters
  const uint32_t g = Gui(base);
  const uint32_t pres = BookPresentation(base);
  g_logbook_update_said = false;

  if (LoadU32(base, h + 4u) != 2u) {
    const uint32_t root = ScreenHandler(ctx, base, s.frame, 0u, 0x820CDE18u);
    CallSlot(ctx, base, s.frame, h, 8u, {root != 0u ? LoadU32(base, root + 4u) : 0u});
  }

  StoreU32(base, h + 96u, 0xFFFFFFFFu);
  StoreU32(base, h + 100u, 0xFFFFFFFFu);
  for (uint32_t i = 0; i < 16u; i += 4u) {
    StoreU32(base, pages + i, 0u);
  }
  const auto push = [&](uint32_t page) {
    StoreU32(base, item, page);
    Call(ctx, base, s.frame, 0x82B49750u, {pages, item});
  };

  uint32_t last = 0u;
  if (LoadU32(base, h + 4u) == 2u) {
    RunMenuLua(ctx, base, s.frame, text, "g_Menu:RepopulateMenuFromPopulationScript( 'LogbookMenuOrb' )", pres);
    Call(ctx, base, s.frame, 0x829BAEB8u, {h + 384u, LoadU32(base, h + 24u)});
    last = h + 384u;
  } else {
    Call(ctx, base, s.frame, 0x826B8348u, {LoadU32(base, g + 76u), 7u});
    const uint32_t root = LoadU32(base, Address(0x83496AB8u));
    const uint32_t game = Plausible(root) ? LoadU32(base, root + 12u) : 0u;
    const uint32_t holder = Plausible(game) ? LoadU32(base, game + 88u) : 0u;
    const uint32_t party = Plausible(holder) ? LoadU32(base, holder + 4u) : 0u;
    const uint32_t roster = Plausible(party) ? LoadU32(base, party) : 0u;
    const uint32_t hero =
        Call(ctx, base, s.frame, LoadU32(base, h + 4u) != 0u ? 0x828E5A78u : 0x8222C1B8u, {roster});
    StoreU32(base, h + 132u, hero);
    push(h + 104u);
    StoreU32(base, h + 280u, hero);
    push(h + 252u);
    StoreU32(base, h + 316u, hero);
    push(h + 288u);
    if (Plausible(hero) && (Load8(base, hero + 144u) & 0x40u) != 0u &&
        ((LoadU32(base, hero + 40u) >> 25) & 1u) != 0u) {
      const uint32_t stats = refii_mod_component(base, hero, 57u);
      Call(ctx, base, s.frame, 0x829BAEB8u, {h + 384u, stats != 0u ? stats + 12u : 0u});
    }
    push(h + 384u);
    push(h + 428u);
    push(h + 464u);
    push(h + 492u);
    last = h + 520u;
  }
  push(last);

  refii::vfs::OpenPageFill(17u, "pages");
  Call(ctx, base, s.frame, 0x82990610u, {h + 52u, pages, Address(0x8349B454u), pres, 1u});
  refii::vfs::ClosePageFill(0u);
  base[h + 93u] = 0u;
  CallSlot(ctx, base, s.frame, h + 32u, 1u, {});
  MakeString(ctx, base, s.frame, text, text + 0x10u, "Dog");
  // The ghost's reader `sub_826D99C8` asks only whether the global dog (players+0xC0/+0xC4, TU1
  // 0x826D99E8..0x826D99F0) lives. Player two's logbook (h+4 == 1: hero two, `GetRenderObject` 0x826D8EB8)
  // of a hero player two asks about player two's own dog.
  const bool two_book = LoadU32(base, h + 4u) == 1u && RefiiCoopGetOwnHero() != 0;
  const uint32_t dog =
      two_book ? (RefiiCoopPlayerDog(base, 2) != 0u ? 1u : 0u) : Call(ctx, base, s.frame, 0x826D99C8u, {h}) & 0xFFu;
  Call(ctx, base, s.frame, 0x823DF660u, {refii::guest::ScreenId(17u), text, dog == 0u ? 1u : 0u, 0u});
  DropString(ctx, base, s.frame, text);
  Call(ctx, base, s.frame, 0x8246B5E8u, {pres, Address(0x8349B458u), 1u});
  RestatePurseForPlayerTwo(ctx, base, s.frame, pres, 0x8349B458u);
  const uint32_t storage = LoadU32(base, pages + 4u);
  if (storage != 0u) {
    Call(ctx, base, s.frame, 0x8221BD38u, {storage});  // Render_FreeD3DObject
  }
  Said("logbook (17)", "OnEnter", h, LoadU32(base, h + 4u));
}

// Update TU1 0x826D9168 / disc 0x82581DF8. Kept: the detail edge on the highlighted row's id
// (`lhGuiMenu_GetHighlightedItemData` 0x826D91E8, answered natively from the row Godot states; `h+0x64`
// against the id 0x826D95AC..0x826D95B4, stored 0x826D9604) and, for a completed-quest row (type 0x3E,
// 0x826D95B8), the guest's own pair: the quest `sub_829B8E58(h+0x20, id)` (0x826D95C8; disc `sub_828D2238`
// 0x82582258 — the row's index `id - 1000` into the list `sub_82470220` rebuilds) and, for one, the quest
// page's fill `sub_829BD4B0(h+0x1EC, quest)` (0x826D95DC; disc `sub_828D6890` 0x8258226C — the rewards,
// description and conclusion as one SetText on `…CompletedQuestsPage.Contents.Quests.DescriptionValue`, the
// name by SetTextFromTag on `…Contents.Title`), stated as screen 17's "row.quest" fill keyed by the id. Runs
// for the screen's owner (OwnerScope: the list's inline local-player pick, 0x82470284 / disc 0x8283BE24).
// Dropped: the child tick `sub_826D5D00`, the page switch (`sub_82990A98`, the jump table at 0x826D93C8,
// `sub_82990D78`) and the book tick `sub_82990730` (Godot shows the row's page), the help and expression
// page fills (0x826D95F4 / 0x826D9600; Godot's).
REX_EXTERN(rex_lhGuiLogbookScreen_Update) {
  REX_FUNC_PROLOGUE();
  OwnerScope owner(base, 17u, false);
  const uint32_t h = ctx.r3.u32;
  const Scratch s = Claim(ctx);
  uint32_t type = 0u;
  uint32_t id = 0u;
  HighlightedRow(ctx, base, s.frame, s.data, s.data + 0x40u, &type, &id);
  if (id != LoadU32(base, h + 0x64u)) {
    if (type == 0x3Eu) {
      const uint32_t quest = Call(ctx, base, s.frame, 0x829B8E58u, {h + 0x20u, id});
      if (quest != 0u) {
        refii::vfs::OpenPageFill(17u, "row.quest");
        Call(ctx, base, s.frame, 0x829BD4B0u, {h + 0x1ECu, quest});
        refii::vfs::ClosePageFill(id);
      }
    }
    StoreU32(base, h + 0x64u, id);
  }
  if (!g_logbook_update_said) {
    g_logbook_update_said = true;
    Said("logbook (17)", "Update", h, type, id);
  }
}

// OnMenuEvent TU1 0x826D9620 / disc 0x825822B0: 140/141 sounds; 150 `XamShowAchievementsUI`
// (0x826D967C), whose row Godot drops (its achievements are a host screen). Nothing kept.
REX_EXTERN(rex_lhGuiLogbookScreen_OnMenuEvent) {
  REX_FUNC_PROLOGUE();
  Said("logbook (17)", "OnMenuEvent", ctx.r3.u32, LoadU32(base, ctx.r4.u32 + 4u), LoadU32(base, ctx.r4.u32 + 8u));
}

// OnScreenAction TU1 0x826D96F0 / disc 0x82582380: A is Lua OnPressA + sound, 26/27 the guest's
// menu cursor; B and LB/RB are spine calls Godot makes as `PauseBack` / `PauseCycle:<p>:…`
// (DispatchPauseBack / DispatchPauseCycle). Nothing kept.
REX_EXTERN(rex_lhGuiLogbookScreen_OnScreenAction) {
  REX_FUNC_PROLOGUE();
  Said("logbook (17)", "OnScreenAction", ctx.r3.u32, ctx.r4.u32, ctx.r5.u32);
}

// OnExit TU1 0x826D9980 / disc 0x82582610: kept whole — the base exit `sub_826D5C30` / 0x82583490
// (frees what OnEnter registered), h+24 = h+28 = h+4 = 0, the page teardown `sub_829912B0(h+52)` /
// 0x828CED00.
REX_EXTERN(rex_lhGuiLogbookScreen_OnExit) {
  REX_FUNC_PROLOGUE();
  const uint32_t h = ctx.r3.u32;
  const Scratch s = Claim(ctx);
  Call(ctx, base, s.frame, 0x826D5C30u, {h});
  StoreU32(base, h + 24u, 0u);
  StoreU32(base, h + 28u, 0u);
  StoreU32(base, h + 4u, 0u);
  Call(ctx, base, s.frame, 0x829912B0u, {h + 52u});
  Said("logbook (17)", "OnExit", h);
}
