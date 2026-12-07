// refii - Fable 3's loading screen: stated at its own entry points for Godot, which draws it
// (Godot/src/Titles/Fable3/Fable3LoadingScreen.cs, through RefiiHostGetLoadingScreen/…Art reading
// the table core/payload_bridge.h names), and its quads cut. The screen's state machine — fade,
// dwell, closes, done, its scene and the display it points — runs unchanged; IsLoadingScreenActive
// (sub_82289500) and every other guest reader see the guest's own object.

// Every address is the Fable 3 TU3 IDB ("disc" marks one TU3 lacks); each offset names its base (ls
// = the screen, the r3 of its
// per-frame update sub_82306BC8).
//
// THE QUADS. The screen's quad builders are sub_82307800 (one quad: 0x8230793C, 0x823079A4,
// 0x82307A0C) and sub_8230A6A8 (a text run: disc 0x82306088, disc 0x82306108, disc 0x82306188, disc 0x82306208,
// 0x8230ADA8). Each site calls the twin create sub_821F0E70(desc r3, f1 time, r5 =
// slot[ls+0] read straight from dword_835A0070 with no test, r6 = -1 "allot an id", r7) and keeps
// the id it returns in one of the screen's id vectors (ls+232/248/264 through sub_8230D5C0; the
// a31 vector its callers pass — ls+280/296/312 and others). The create's own "nothing made" path
// is the descriptor making no object (`beq loc_821F192C` at 0x821F0EB0) -> `mr r3, r31` with r31
// = r6 (0x821F0E90, 0x821F0FEC): it returns the requested id, -1 at every site above, and touches
// neither the scene, the twin table nor the id pool.
//
// THE STATEMENTS (offsets from ls; mgr = the manager, the r3 of its create and stop):
//   - Creates: sub_8230C120(mgr, a2, a3, kind, a5) and sub_8230C260(mgr, a2, kind), each making
//     the screen only while mgr+4 is empty (`if (!a1[1])` at 0x8230C188 / 0x8230C2C0) through its
//     constructor (sub_82304EA0 at 0x8230C1C4 / sub_82305088 at 0x8230C2F8), which stores `kind`
//     at ls+0x170 (`stw` at disc 0x82300470 in sub_82304C20, reached with the create's kind), and
//     storing it at mgr+4 (0x8230C1E4 / 0x8230C320). Stated when mgr+4 changed across the call.
//   - Destruction: sub_82305288(ls), the one body every release runs (the stop's sub_8230CC30 at
//     0x8230CCC4, the creates' replace at 0x8230C1D8 / 0x8230C314, the manager's destructor
//     sub_8230C008 at 0x8230C054).
//   - The art: sub_82307A30(ls), run from sub_823054E0 (0x82305580) when the update finds ls+0x1A7
//     set (disc 0x82302764), writes the CCharString handle ls+0x150 on every branch (sub_82228298 at
//     0x82307AC4..0x82307D34, the E32010 form then formatted in place at 0x82307AE8); the kind it
//     switches on is ls+0x170 (0x82307B1C).
//   - The update (r3 = ls) states, as it returns, what it moved: ls+0xD0 the cover opacity (up by
//     1/dbl_832DF4D0 per update while it shows, disc 0x82302874; down by the same after the close,
//     0x82306C70), ls+0x19C the close requested (set only by the close sub_823069C8 at 0x823069E0,
//     cleared by the update's teardown at disc 0x823024B8) and ls+0x19D finished (set at disc 0x82302530 /
//     disc 0x82302570 beside the PulseEvent that releases the stop's waiter).
//   - The close sub_823069C8(ls), from the stop sub_8230C4E8(mgr, imm) (0x8230C5B8) and from the
//     update's own dwell expiry (disc 0x82302634), sets ls+0x19C and ls+0xD0 = 1.0 (0x823069EC): stated
//     as it returns, so a stop reaches the host before the next update.
//
// WHO READS THE IDS BACK. Only the releases: sub_82306BC8 (ls+236.., ls+220..),
// sub_82308478/B78/BF8/FD8, sub_82308A18 and sub_8230A6A8's own clear, each `sub_82C838A0(id)`,
// which returns at once for -1 (`if (result != -1)`). No screen function reads the twin table
// dword_835A0080; no host feed reads these twins (the screen's statements are below). The builders' return values gate nothing. The screen's
// own scene (sub_82C83920 in sub_823054E0) and its view twin ls+4 (sub_82306488, the camera the
// display names; the frame tests it, `a1 != -1 && twin[a1]`, sub_821989D8) are not quads and stay.
//
// THE FAULT IT REMOVES. A close that lands inside the screen's dwell tears an own-scene screen
// down in its next frame (0x82306C44) and hands its scene to the particle thread for destruction
// (0x82306DC0); the frame after, still inside the dwell (disc 0x823025D4), the screen borrows the
// pending display (disc 0x82302650..68) — that same scene — and its next quad refresh read the emptied
// slot: sub_82307800 -> sub_821F0E70 -> slot 13 (thunk sub_821BC788) -> sub_82258560 ->
// sub_821DB820(0 + 1000), the read of 0x3EC at 0x821DB82C (r7 refiii_012.log 15:24:18). Every
// other reader of that scene id tests the slot (the ring consumer sub_822A07D8, the display add
// sub_8219AC40 -> ring opcode 3). With the quads answered "nothing made", nothing reads it.
//
// The fault is the disc's: TU3's builders test the scene first (sub_8230BE28, called by
// LoadingScreen_BuildQuad / _BuildTextQuads / _Update: id != -1, inside the twin table
// dword_835A0070..dword_835A0074 and its slot non-zero). The cut is the same on both: the host draws
// the screen.
//
// The warning below marks the race still happening (the screen holding a destroyed scene); with
// the cut it is followed by no fault.
//
// THE TEXT. Every text line the screen shows is one call to its text builder sub_8230A6A8 (disc
// sub_82305CC0), stated at entry as `@LoadingScreen.Text` for Godot (Fable3LoadingText.cs), which
// lays it out with its own font. Its arguments (prologue `mr`s TU3 0x8230A6BC..0x8230A6E0, disc
// 0x82305CD4..0x82305CF8; stack slots measured from r1 at entry, the caller's sp):
//   r3 ls; r5 the text, an LHString handle (`lwz r11,0(r27); lwz r11,4(r11)` 0x8230A738..0x8230A74C
//   exits on no rep or length 0); r6 -> 4 bytes the builder turns into its colour vector as
//   (b[2], b[1], b[0], b[3]) / 255 (0x8230ACBC..0x8230AD38, disc 0x82306274..0x823062F0); f1, f2 x and
//   y on its canvas; r9 0 centre / 2 right / else left on x (`cmpwi cr6,r25,0` 0x8230A890, `cmpwi
//   cr6,r25,2` 0x8230A8EC); r10 0 centres on y (`cmpwi cr6,r23,0` 0x8230A91C); r1+0x5C the id vector
//   the line joins, ls+0x108/0x118/0x128/0x138 = its group; r1+0x67 a byte: empty that vector first
//   (0x8230A6C0, its release loop at 0x8230A6E4 runs before the empty-text exit); r1+0x57 a byte: a
//   one-pixel outline in dword_832E5AD8's colour (0x8230A93C); r1+0x6C the font key, a pointer to
//   dword_83597E08 (GUI_Normal.bft, sub_831D5988) or dword_83597E04 (GUI_Small.bft, sub_831D5948),
//   stated by its TU3 address. The four releasers empty one group each, r3 = ls: sub_82308A18
//   (+0x108; disc sub_82304058), sub_82308478 (+0x118; disc sub_82303AF8), sub_82308508 (+0x128;
//   disc sub_82303B78), sub_82308598 (+0x138; disc sub_82303BF8). The builders and releasers run
//   only inside the update (every xref is in it or in a builder it calls), so a group is posted as
//   the update returns, and only when it differs from the last one posted: the screen restates
//   its lines every frame.
//
// THE ANIMATED QUADS. The one-quad builder sub_82307800 (disc sub_82302EB8) takes (r3 ls, r4 -> the
// texture handle, r5 -> x0,y0,x1,y1 on the canvas, r6 -> four (u,v) pairs, r7 its depth, r8 the id
// vector, r9 -> its colour as four floats R,G,B,A). r8 0/1/2 picks ls+0xE8/0xF8/0x108 (`cmplwi
// cr6,r8,1` 0x823078B4; sub_8230D5C0 on a1+58/62/66). The four pairs are read rotated by ls+0x164
// (`clrlslwi` of r11 = ls+0x164 and r11+1, r11-1, r11-2 at 0x82307864..0x82307878): the quad's top-left
// takes pair (rot+2)&3 and its bottom-right pair (rot+1)&3; rot is 0 for every quad stated here (set to 2
// only around the vignette's lower corners in sub_82308120, 0x82308304 / 0x823083B4). Vectors 1 and 2
// carry the screen's animated quads, stated as `@LoadingScreen.Quads` in the text's own groups:
//   - ls+0xF8: the spinner, sub_823088B8 (disc sub_82303F08) only, at flt_832E17AC (1120,464)-(1213,563),
//     a 99-texel cell (flt_82072FD4) of a 1024 sheet picked by ls+0xCC % 40 (sub_82308628); released
//     by sub_82308988 (disc sub_82303FD8) before each rebuild and when ls+0x1AF stops it.
//   - ls+0x108: the save icon the tip puts where its line holds `<save.anm>` (word_8207A5F4; the tip
//     sub_8230A0C0 splits the line there and builds the icon through sub_82308D10 at 0x8230A50C: a
//     32x32 rect at x = 65 + the prefix's width, cell 32x32 at v 684 of the 1024 sheet, frame
//     (ls+0xCC / 2) % 12), and the saving cog of sub_82308AA8 (its plate, and its 58x58 cell through
//     sub_82308D10 with the cog sheet), group 0x108's text beside them; released by sub_82308A18.
// Vector 0 (ls+0xE8) is the picture's: the fold and vignette (sub_82308120, its own sheets), the E32010
// overlay (dword_83597B7C, `loading_text_background.tex`) and the summary panel, the one vector-0 quad
// stated, as group 0xE8:
//   - the panel: sub_82309378 (disc sub_823049A8), run once per screen from sub_823054E0 (0x82305690,
//     disc 0x82300D60) when ls+0x1AC is set (only by the art pick sub_82307EA0, 0x82307F58), builds six
//     quads of the animation sheet with r8 = 0 (0x82309418.. `li r8,0`) at (291,51)-(989,167), depths
//     3,3,1,2,1,2, behind group 0x138's lines (its text, 0x823095C8 `a1 + 312`). Its handle is a local
//     made by the same name hash as dword_83597BBC (sub_83165FC0 of dword_83597BB4, 0x823093F0; the
//     load sub_831D3CD0 0x831D3CFC), so it is the sheet's handle. The vector is emptied only inline in
//     the update's teardown (`stw r30,8(r29)`, r29 = ls+0xE8, 0x82306D3C; disc 0x82302438), right after
//     group 0x138's releaser sub_82308598 (0x82306CC0; disc sub_82303BF8 0x823023D0); that releaser's one
//     other call (0x82305684, disc 0x82300D54) is the one just before the panel is built. So the panel
//     is released with group 0x138.
// The sheet is the handle r4 points at: dword_83597BBC (`Art\GUI\LoadingScreens\Miscellaneous\
// loading_animation_texture.tex`, loaded by sub_831D3CD0 from sub_831D3C50's name) or dword_83597BC0
// (`...\saving_cog.tex`, sub_831D3D28 from sub_831D3C90). Each is written once, by its static
// initialiser, with the load's answer: `mr r11,r3` / `stw r11,dword_83597BBC@l(r10)` 0x831D3D04 /
// 0x831D3D10 and `mr r11,r3` / `stw r11,dword_83597BC0@l(r10)` 0x831D3D5C / 0x831D3D68 (disc
// dword_83557098 0x831A1C10, dword_8355709C 0x831A1C68) — no other store reaches either. A
// [[midasm_hook]] on each store states the handle (RefiiF3LoadingAnimationSheet / RefiiF3LoadingCogSheet).

#include <atomic>
#include <cstdint>
#include <cstring>
#include <map>
#include <mutex>
#include <string>
#include <unordered_map>
#include <vector>

#include <rex/logging.h>
#include <rex/ppc.h>

#include "core/payload_bridge.h"
#include "gui_statements.h"
#include "../../vfs/include/fable3_guest_build.h"

REX_EXTERN(__imp__rex_LoadingScreen_Update);
REX_EXTERN(__imp__rex_LoadingScreen_Create);
REX_EXTERN(__imp__rex_LoadingScreen_CreateShown);
REX_EXTERN(__imp__rex_LoadingScreen_Destroy);
REX_EXTERN(__imp__rex_LoadingScreen_ChooseArt);
REX_EXTERN(__imp__rex_LoadingScreen_Close);
REX_EXTERN(__imp__rex_LoadingScreen_BuildQuad);
REX_EXTERN(__imp__rex_LoadingScreen_BuildTextQuads);
REX_EXTERN(__imp__rex_RenderTwin_Create);
REX_EXTERN(__imp__rex_LoadingScreen_ReleaseText108);
REX_EXTERN(__imp__rex_LoadingScreen_ReleaseTip);
REX_EXTERN(__imp__rex_LoadingScreen_ReleaseText128);
REX_EXTERN(__imp__rex_LoadingScreen_ReleaseText138);
REX_EXTERN(__imp__rex_LoadingScreen_ReleaseSpinner);

namespace {

/// The two sheets' handles as their static initialisers stored them (the head note).
std::atomic<uint32_t> g_animation_sheet{0u};
std::atomic<uint32_t> g_cog_sheet{0u};

const refii::guest::Addr kSceneTableBegin{0x835A0070u};
const refii::guest::Addr kSceneTableEnd{0x835A0074u};
constexpr uint32_t kNoScene = 0xFFFFFFFFu;

constexpr uint32_t kLsScene = 0x0u;
constexpr uint32_t kLsFade = 0xD0u;
constexpr uint32_t kLsArt = 0x150u;
constexpr uint32_t kLsKind = 0x170u;
constexpr uint32_t kLsRequested = 0x19Cu;
constexpr uint32_t kLsDone = 0x19Du;
constexpr uint32_t kLsStill = 0x1A5u;
constexpr uint32_t kLsBorrowed = 0x1A6u;
constexpr uint32_t kMgrScreen = 0x4u;
constexpr uint32_t kLsCornerTurn = 0x164u;
constexpr char kAnimationSheetPath[] = "Art\\GUI\\LoadingScreens\\Miscellaneous\\loading_animation_texture.tex";
constexpr char kCogSheetPath[] = "Art\\GUI\\LoadingScreens\\Miscellaneous\\saving_cog.tex";
constexpr uint32_t kPictureVector = 0u;
constexpr uint32_t kSpinnerVector = 1u;
constexpr uint32_t kIconVector = 2u;
constexpr uint32_t kPanelGroup = 0xE8u;
constexpr uint32_t kSpinnerGroup = 0xF8u;
constexpr uint32_t kIconGroup = 0x108u;
constexpr uint32_t kSummaryTextGroup = 0x138u;

/// Depth of the screen's quad builders on this thread (they run on the 3D Engine thread).
thread_local uint32_t t_building_quads = 0u;

std::atomic<uint64_t> g_reported_empty{~0ull};

uint32_t LoadGuestU32(const uint8_t* base, uint32_t address) {
  uint32_t value = 0;
  std::memcpy(&value, base + address, sizeof(value));
  return __builtin_bswap32(value);
}

/// The scene's slot, or kNoScene when the id lies outside the vector.
uint32_t SceneSlot(const uint8_t* base, uint32_t id) {
  const uint32_t begin = LoadGuestU32(base, kSceneTableBegin);
  const uint32_t end = LoadGuestU32(base, kSceneTableEnd);
  if (id == kNoScene || begin == 0u || end <= begin || id >= (end - begin) / 4u) {
    return kNoScene;
  }
  return LoadGuestU32(base, begin + id * 4u);
}

void StateUpdate(const uint8_t* base, uint32_t screen) {
  refii_bridge_loading_screen_updated(screen, refii::fable3::LoadGuestF32(base, screen + kLsFade),
                                      base[screen + kLsRequested] != 0u ? 1 : 0, base[screen + kLsDone] != 0u ? 1 : 0);
}

/// A create made a screen when mgr+4 changed across it.
void StateCreated(const uint8_t* base, uint32_t manager, uint32_t before, uint32_t kind) {
  const uint32_t screen = refii::fable3::Plausible(manager) ? LoadGuestU32(base, manager + kMgrScreen) : 0u;
  if (screen == 0u || screen == before) {
    return;
  }
  refii_bridge_loading_screen_created(manager, screen, kind);
  // `@LoadingScreen.Still(screen hex, still)`: ls+0x1A5 as the constructor stored it (TU3 0x82304DAC,
  // disc 0x82300494), sub_8230CB30's answer (disc sub_82308160): kind 9, or kind 10 under the game's flag.
  const bool still = base[screen + kLsStill] != 0u;
  refii::fable3::Statement("@LoadingScreen.Still")
      .Add(refii::fable3::Text(refii::fable3::Hex(screen)))
      .Add(refii::fable3::Boolean(still))
      .Post();
  REXLOG_INFO("[fable3-loading] screen {:08X} created by manager {:08X}, kind {}, still {}", screen, manager, kind,
              still ? 1 : 0);
}

struct QuadScope {
  QuadScope() { ++t_building_quads; }
  ~QuadScope() { --t_building_quads; }
};

/// One line as the text builder was called with it.
struct TextLine {
  std::string text;
  float x = 0.0f;
  float y = 0.0f;
  uint32_t bgra = 0u;
  uint32_t horizontal = 0u;
  uint32_t vertical = 0u;
  bool outline = false;
  uint32_t font = 0u;
  bool operator==(const TextLine&) const = default;
};

using TextGroups = std::map<uint32_t, std::vector<TextLine>>;

/// One animated quad as the one-quad builder was called with it.
struct Quad {
  const char* sheet = nullptr;
  float rect[4] = {};
  float uv[4] = {};
  float colour[4] = {};
  int32_t depth = 0;
  bool operator==(const Quad& other) const {
    return sheet == other.sheet && std::memcmp(rect, other.rect, sizeof(rect)) == 0 &&
           std::memcmp(uv, other.uv, sizeof(uv)) == 0 && std::memcmp(colour, other.colour, sizeof(colour)) == 0 &&
           depth == other.depth;
  }
};

using QuadGroups = std::map<uint32_t, std::vector<Quad>>;

/// Per screen: its groups' lines and quads now, and as last posted.
struct ScreenText {
  TextGroups now;
  TextGroups posted;
  QuadGroups quads;
  QuadGroups posted_quads;
};

std::mutex g_text_mutex;
std::unordered_map<uint32_t, ScreenText> g_text;
std::atomic<bool> g_text_logged{false};
std::atomic<bool> g_quads_logged{false};

void ReleaseGroup(uint32_t screen, uint32_t group) {
  std::lock_guard<std::mutex> lock(g_text_mutex);
  const auto found = g_text.find(screen);
  if (found != g_text.end()) {
    found->second.now[group].clear();
    found->second.quads[group].clear();
  }
}

/// `@LoadingScreen.Quads(screen hex, group, count, then per quad: sheet path, x0, y0, x1, y1, u0, v0,
/// u1, v1, r, g, b, a, depth)` for each quad group of `state` that changed since it was last posted.
void PostChangedQuads(uint32_t screen, ScreenText& state) {
  for (const auto& [group, quads] : state.quads) {
    const auto last = state.posted_quads.find(group);
    if (last == state.posted_quads.end() ? quads.empty() : last->second == quads) {
      continue;
    }
    refii::fable3::Statement statement("@LoadingScreen.Quads");
    statement.Add(refii::fable3::Text(refii::fable3::Hex(screen)))
        .Add(refii::fable3::Number(static_cast<float>(group)))
        .Add(refii::fable3::Number(static_cast<float>(quads.size())));
    for (const Quad& quad : quads) {
      statement.Add(refii::fable3::Text(quad.sheet));
      for (float value : quad.rect) {
        statement.Add(refii::fable3::Number(value));
      }
      for (float value : quad.uv) {
        statement.Add(refii::fable3::Number(value));
      }
      for (float value : quad.colour) {
        statement.Add(refii::fable3::Number(value));
      }
      statement.Add(refii::fable3::Number(static_cast<float>(quad.depth)));
    }
    statement.Post();
    state.posted_quads[group] = quads;
    if (!g_quads_logged.exchange(true, std::memory_order_relaxed)) {
      REXLOG_INFO("[fable3-loading] screen {:08X} states its animated quads (group 0x{:X}, {} quad(s))", screen, group,
                  quads.size());
    }
  }
}

/// `@LoadingScreen.Text(screen hex, group, count, then per line: text, x, y, bgra hex, horizontal,
/// vertical, outline, font hex)` for each group of `screen` that changed since it was last posted.
void PostChangedText(uint32_t screen) {
  std::lock_guard<std::mutex> lock(g_text_mutex);
  const auto found = g_text.find(screen);
  if (found == g_text.end()) {
    return;
  }
  ScreenText& state = found->second;
  for (const auto& [group, lines] : state.now) {
    const auto last = state.posted.find(group);
    if (last == state.posted.end() ? lines.empty() : last->second == lines) {
      continue;
    }
    refii::fable3::Statement statement("@LoadingScreen.Text");
    statement.Add(refii::fable3::Text(refii::fable3::Hex(screen)))
        .Add(refii::fable3::Number(static_cast<float>(group)))
        .Add(refii::fable3::Number(static_cast<float>(lines.size())));
    for (const TextLine& line : lines) {
      statement.Add(refii::fable3::Text(line.text))
          .Add(refii::fable3::Number(line.x))
          .Add(refii::fable3::Number(line.y))
          .Add(refii::fable3::Text(refii::fable3::Hex(line.bgra)))
          .Add(refii::fable3::Number(static_cast<float>(line.horizontal)))
          .Add(refii::fable3::Number(static_cast<float>(line.vertical)))
          .Add(refii::fable3::Boolean(line.outline))
          .Add(refii::fable3::Text(refii::fable3::Hex(line.font)));
    }
    statement.Post();
    state.posted[group] = lines;
    if (!g_text_logged.exchange(true, std::memory_order_relaxed)) {
      REXLOG_INFO("[fable3-loading] screen {:08X} states its text (group 0x{:X}, {} line(s))", screen, group,
                  lines.size());
    }
  }
  PostChangedQuads(screen, state);
}

/// The quad the one-quad builder was called with, when it joins the spinner or icon vector (`r8` 1 or
/// 2) with one of the two animated sheets, or the picture's vector (`r8` 0) with the animation sheet
/// (the summary panel); nothing for any other quad.
void RecordQuad(const uint8_t* base, const PPCContext& ctx) {
  const uint32_t screen = ctx.r3.u32;
  const uint32_t vector = ctx.r8.u32;
  if ((vector != kPictureVector && vector != kSpinnerVector && vector != kIconVector) ||
      !refii::fable3::Plausible(screen) ||
      !refii::fable3::Plausible(ctx.r4.u32) || !refii::fable3::Plausible(ctx.r5.u32) ||
      !refii::fable3::Plausible(ctx.r6.u32) || !refii::fable3::Plausible(ctx.r9.u32)) {
    return;
  }
  const uint32_t handle = LoadGuestU32(base, ctx.r4.u32);
  Quad quad;
  if (handle != 0u && handle == g_animation_sheet.load(std::memory_order_relaxed)) {
    quad.sheet = kAnimationSheetPath;
  } else if (vector != kPictureVector && handle != 0u && handle == g_cog_sheet.load(std::memory_order_relaxed)) {
    quad.sheet = kCogSheetPath;
  } else {
    return;
  }
  const uint32_t turn = LoadGuestU32(base, screen + kLsCornerTurn);
  const uint32_t top_left = ctx.r6.u32 + (((turn + 2u) & 3u) * 8u);
  const uint32_t bottom_right = ctx.r6.u32 + (((turn + 1u) & 3u) * 8u);
  for (uint32_t i = 0; i < 4u; ++i) {
    quad.rect[i] = refii::fable3::LoadGuestF32(base, ctx.r5.u32 + (i * 4u));
    quad.colour[i] = refii::fable3::LoadGuestF32(base, ctx.r9.u32 + (i * 4u));
  }
  quad.uv[0] = refii::fable3::LoadGuestF32(base, top_left);
  quad.uv[1] = refii::fable3::LoadGuestF32(base, top_left + 4u);
  quad.uv[2] = refii::fable3::LoadGuestF32(base, bottom_right);
  quad.uv[3] = refii::fable3::LoadGuestF32(base, bottom_right + 4u);
  quad.depth = static_cast<int32_t>(ctx.r7.u32);
  const uint32_t group = vector == kPictureVector ? kPanelGroup : vector == kSpinnerVector ? kSpinnerGroup : kIconGroup;
  std::lock_guard<std::mutex> lock(g_text_mutex);
  g_text[screen].quads[group].push_back(quad);
}

}  // namespace

/// The animation sheet's static initialiser, its store (`r11` the handle).
void RefiiF3LoadingAnimationSheet(PPCRegister& handle) {
  g_animation_sheet.store(handle.u32);
}

/// The saving cog sheet's static initialiser, its store (`r11` the handle).
void RefiiF3LoadingCogSheet(PPCRegister& handle) {
  g_cog_sheet.store(handle.u32);
}

REX_EXTERN(rex_LoadingScreen_Update) {
  const uint32_t screen = ctx.r3.u32;
  if (screen != 0u && base[screen + kLsDone] == 0u) {
    const uint32_t scene = LoadGuestU32(base, screen + kLsScene);
    const uint32_t slot = SceneSlot(base, scene);
    const uint64_t key = (static_cast<uint64_t>(screen) << 32) | scene;
    if (scene != kNoScene && (slot == 0u || slot == kNoScene) &&
        g_reported_empty.exchange(key, std::memory_order_relaxed) != key) {
      REXLOG_WARN("[ls-scene] loading screen 0x{:08X} holds scene {} (borrowed={}) and its slot is "
                  "EMPTY; its quads are cut, nothing reads it",
                  screen, static_cast<int32_t>(scene), base[screen + kLsBorrowed]);
    }
  }
  __imp__rex_LoadingScreen_Update(ctx, base);
  if (refii::fable3::Plausible(screen)) {
    StateUpdate(base, screen);
    PostChangedText(screen);
  }
}

// (mgr, a2, a3, kind, a5).
REX_EXTERN(rex_LoadingScreen_Create) {
  const uint32_t manager = ctx.r3.u32;
  const uint32_t kind = ctx.r6.u32;
  const uint32_t before = refii::fable3::Plausible(manager) ? LoadGuestU32(base, manager + kMgrScreen) : 0u;
  __imp__rex_LoadingScreen_Create(ctx, base);
  StateCreated(base, manager, before, kind);
}

// (mgr, a2, kind).
REX_EXTERN(rex_LoadingScreen_CreateShown) {
  const uint32_t manager = ctx.r3.u32;
  const uint32_t kind = ctx.r5.u32;
  const uint32_t before = refii::fable3::Plausible(manager) ? LoadGuestU32(base, manager + kMgrScreen) : 0u;
  __imp__rex_LoadingScreen_CreateShown(ctx, base);
  StateCreated(base, manager, before, kind);
}

// (ls): the screen's destructor body.
REX_EXTERN(rex_LoadingScreen_Destroy) {
  const uint32_t screen = ctx.r3.u32;
  {
    std::lock_guard<std::mutex> lock(g_text_mutex);
    g_text.erase(screen);
  }
  refii_bridge_loading_screen_destroyed(screen);
  REXLOG_INFO("[fable3-loading] screen {:08X} destroyed", screen);
  __imp__rex_LoadingScreen_Destroy(ctx, base);
}

// (ls): the art decision, written into ls+0x150.
REX_EXTERN(rex_LoadingScreen_ChooseArt) {
  const uint32_t screen = ctx.r3.u32;
  __imp__rex_LoadingScreen_ChooseArt(ctx, base);
  if (!refii::fable3::Plausible(screen)) {
    return;
  }
  const std::string art = refii::fable3::ReadCharString(base, screen + kLsArt, 255u);
  const uint32_t kind = LoadGuestU32(base, screen + kLsKind);
  refii_bridge_loading_screen_art(screen, kind, LoadGuestU32(base, screen + kLsArt), art.data(),
                                  static_cast<uint32_t>(art.size()));
  REXLOG_INFO("[fable3-loading] screen {:08X} chose '{}' (kind {})", screen, art, kind);
}

// (ls): the close, from the stop or the dwell's expiry.
REX_EXTERN(rex_LoadingScreen_Close) {
  const uint32_t screen = ctx.r3.u32;
  __imp__rex_LoadingScreen_Close(ctx, base);
  if (refii::fable3::Plausible(screen)) {
    StateUpdate(base, screen);
  }
}

// (ls, texture*, rect*, uv pairs*, depth, vector, colour*).
REX_EXTERN(rex_LoadingScreen_BuildQuad) {
  RecordQuad(base, ctx);
  QuadScope scope;
  __imp__rex_LoadingScreen_BuildQuad(ctx, base);
}

// (ls, ctx, text, bgra*, f1 x, f2 y, r9 horizontal, r10 vertical; stack: group vector, clear, outline, font).
REX_EXTERN(rex_LoadingScreen_BuildTextQuads) {
  const uint32_t screen = ctx.r3.u32;
  const uint32_t sp = ctx.r1.u32;
  if (refii::fable3::Plausible(screen) && refii::fable3::Plausible(sp)) {
    const uint32_t group = LoadGuestU32(base, sp + 0x5Cu) - screen;
    TextLine line;
    line.text = refii::fable3::ReadLhString(base, ctx.r5.u32);
    line.x = static_cast<float>(ctx.f1.f64);
    line.y = static_cast<float>(ctx.f2.f64);
    if (refii::fable3::Plausible(ctx.r6.u32)) {
      line.bgra = LoadGuestU32(base, ctx.r6.u32);
    }
    line.horizontal = ctx.r9.u32;
    line.vertical = ctx.r10.u32;
    line.outline = base[sp + 0x57u] != 0u;
    line.font = refii::guest::ToTu3(LoadGuestU32(base, sp + 0x6Cu));
    std::lock_guard<std::mutex> lock(g_text_mutex);
    std::vector<TextLine>& lines = g_text[screen].now[group];
    if (base[sp + 0x67u] != 0u) {
      lines.clear();
    }
    if (!line.text.empty()) {
      lines.push_back(std::move(line));
    }
  }
  QuadScope scope;
  __imp__rex_LoadingScreen_BuildTextQuads(ctx, base);
}

// The four text releasers, (ls): each empties one group.
REX_EXTERN(rex_LoadingScreen_ReleaseText108) {
  ReleaseGroup(ctx.r3.u32, 0x108u);
  __imp__rex_LoadingScreen_ReleaseText108(ctx, base);
}

REX_EXTERN(rex_LoadingScreen_ReleaseTip) {
  ReleaseGroup(ctx.r3.u32, 0x118u);
  __imp__rex_LoadingScreen_ReleaseTip(ctx, base);
}

REX_EXTERN(rex_LoadingScreen_ReleaseText128) {
  ReleaseGroup(ctx.r3.u32, 0x128u);
  __imp__rex_LoadingScreen_ReleaseText128(ctx, base);
}

// Group 0x138 and the summary panel behind it (see the vector-0 note above).
REX_EXTERN(rex_LoadingScreen_ReleaseText138) {
  ReleaseGroup(ctx.r3.u32, kSummaryTextGroup);
  ReleaseGroup(ctx.r3.u32, kPanelGroup);
  __imp__rex_LoadingScreen_ReleaseText138(ctx, base);
}

// (ls): empties the spinner's vector ls+0xF8.
REX_EXTERN(rex_LoadingScreen_ReleaseSpinner) {
  ReleaseGroup(ctx.r3.u32, kSpinnerGroup);
  __imp__rex_LoadingScreen_ReleaseSpinner(ctx, base);
}

REX_EXTERN(rex_RenderTwin_Create) {
  if (t_building_quads != 0u) {
    // The create's "nothing made" answer: the requested id, untouched (0x821F0FEC `mr r3, r31`).
    ctx.r3.u64 = ctx.r6.u64;
    return;
  }
  __imp__rex_RenderTwin_Create(ctx, base);
}
