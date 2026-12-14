// THE FRONT END, STATED. Whether the front-end GUI exists and which of its two screens is active, kept here
// from the guest's own calls and published as one word (stated value 13, kFrontEnd): bit 0 up, bits 1-2 the
// screen (0 none, 1 title, 2 main menu), bits 6-7 the session's pad. Every other bit is 0: both screens are
// ported (gui_screen_stub_frontend_title.cpp, gui_screen_stub_frontend_root.cpp) and their modes, cards,
// fan and warnings are Godot's own (Engine_FrontEndTitleFlow, GameUi), moved by the levers' stated
// outcomes and the stated warnings (hooks/frontend_warning.h). Nothing here reads a screen object.
// Addresses are TU1 / disc.
//
// THE PAD. The session's pad `dword_83496AF8` / disc `dword_83496934`, which the main menu's slot alone
// answered (`lwz r4,dword_83496AF8; cmpw cr6,r5,r4; bne default` 0x826dee5c / 0x826c72c4). Stated by its
// writers: the title's A (the TitleStart lever, FrontEndNoteSessionPad) and an accepted invite
// (JoinSessionFromInvite, below).
//
// UP. The front-end GUI's constructor `sub_82378230(this)` / `sub_82378CD0` (`*(_DWORD *)a1 =
// off_820A924C` 0x82378250, title into +180, menu into +184, `*(a1 + 188) = *(a1 + 180)`
// 0x8237834c) and its scalar destructor `sub_823783B8` / `sub_82378E58` (`sub_82378408(); if (a2 &
// 1) free` — the body's base destructor clears the published GUI, `dword_83496B08 = 0`
// 0x82371700). The front-end mode's exit destroys it (`sub_822F5190` from 0x82319b30).
//
// THE ACTIVE SCREEN. `sub_82379488(frontEnd, screen)` / `sub_82379F28`: `*(a1 + 188) = a2;
// (*(*a2 + 28))(a2)` (0x823794d4 / 0x82379f74). Which screen is the activate that runs inside it:
// the title's `sub_826E30F0` / `sub_826C6380` (ported: TitleActivate), or the main menu's
// rex_lhGui_FrontendRoot_PopulateMainMenu (0x826E1F70 / 0x826CA388). The front end's Enter runs the
// title's activate directly (0x82378728).
//
// THE SAVE LIST. `sub_826E14F8(menu)` / `sub_826C9918` (one caller in the game, the dispatch's Load Game
// branch 0x826e0448 / 0x826c8884, made by the Load Game lever) walks the enumerated files: per file one `sub_82447160(saveMgr,
// &header, &fileName, user)` / `sub_824EA7A0` (0x826e1640 / 0x826c9a60) and one
// `sub_8243BE88(menu + 128, &text)` / `sub_8247D1A0` (0x826e19d8 / 0x826c9df4, disc menu + 116)
// pushing the card's finished text. Stated as `@FrontEnd.SaveList` (count) after
// `@FrontEnd.SaveText` (index, file name, text) per file.
//
// THE FRONT-END MODE (stated value 18): the game-flow mode that holds the front end, entered once
// the startup movies and the bank mounter are done. Its enter `sub_82319340` / `sub_82354BB8`
// opens with `byte_83496AC4 = 1` (0x82319360 / disc `byte_83496925` 0x82354bd8) and its exit
// `sub_82319A40` / `sub_823552B8` writes 0 (0x82319b24 / 0x8235539c) — the byte's only writers.
//
// THE SUBTITLES SETTING (the profile's, which the front end's Subtitles row shows). Its reader
// `sub_82382558` / `sub_82373650` answers the profile's flag (`sub_82443458`, 0x823826c0) — or
// writes 1 through the setter first on a first boot outside en-uk (0x823826a0) — and its one
// caller is the main menu's build (0x826e27a0 / 0x826cac60). The setter `sub_82443820(profiles,
// user, on)` / `sub_824E6E18` is called by that reader and the SubtitlesOn / SubtitlesOff arms of
// the menu dispatch (0x826e0a48, 0x826e0b58 / 0x826c8e70, 0x826c8f80). Each states the setting.
#include <algorithm>
#include <cstdint>
#include <cstdio>
#include <initializer_list>
#include <mutex>
#include <string>
#include <vector>

#include "vfs_hooks_private.h"
#include "core/guest_build.h"
#include "core/guest_state.h"
#include "core/gui_native_calls.h"
#include "core/payload_bridge_fable2.h"
#include "hooks/frontend_stated.h"
#include "hooks/frontend_title.h"
#include "hooks/frontend_warning.h"
#include "hooks/ppc_externs.h"

namespace {

constexpr uint32_t kFrontEnd = 13u;
constexpr uint32_t kFrontEndMode = 18u;

constexpr uint32_t kScreenNone = 0u;
constexpr uint32_t kScreenTitle = 1u;
constexpr uint32_t kScreenMenu = 2u;

struct Model {
    uint32_t gui = 0u;
    uint32_t title_screen = 0u;   // the title's activate's r3
    uint32_t menu_screen = 0u;    // the main menu's activate's r3
    uint32_t screen = kScreenNone;
    uint32_t pad = 0u;       // the session's pad (THE PAD)
    bool up = false;
};

std::mutex g_lock;
Model g_model;
/// Counts the screens made active (the construction's title, then each switch to the title or the
/// main menu); never reset, so a front end made again does not repeat an earlier count.
uint32_t g_activation = 0u;
uint32_t g_published = 0u;

thread_local int t_switching = 0;
thread_local bool t_switch_named = false;

// The save list being built on this thread: the file `sub_82447160` was last asked about.
thread_local uint32_t t_save_menu = 0u;
thread_local uint32_t t_save_count = 0u;
thread_local std::string t_save_file;

// Publishes the model; the caller holds the lock.
void Publish(const char* why) {
    const Model& m = g_model;
    const uint32_t word = (m.up ? 1u : 0u) | (m.screen << 1) | ((m.pad & 3u) << 6);
    if (word == g_published) {
        return;
    }
    g_published = word;
    refii_bridge_stated_value(kFrontEnd, word);
    REXLOG_INFO("Refii front end: {} — up {}, screen {}, pad {}", why, m.up ? 1 : 0, m.screen, m.pad);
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

}  // namespace

namespace refii::vfs {

void FrontEndMenuActivated(uint32_t menu) {
    std::lock_guard<std::mutex> lock(g_lock);
    g_model.menu_screen = menu;
    if (t_switching > 0) {
        g_model.screen = kScreenMenu;
        t_switch_named = true;
        ++g_activation;
    }
    Publish("the main menu activated");
}

uint32_t FrontEndTitleScreen() {
    std::lock_guard<std::mutex> lock(g_lock);
    return g_model.title_screen;
}

uint32_t FrontEndMenuScreen() {
    std::lock_guard<std::mutex> lock(g_lock);
    return g_model.menu_screen;
}

uint32_t FrontEndActiveScreen(uint32_t* activation) {
    std::lock_guard<std::mutex> lock(g_lock);
    if (activation != nullptr) {
        *activation = g_activation;
    }
    if (!g_model.up) {
        return 0u;
    }
    return g_model.screen == kScreenTitle ? g_model.title_screen
                                          : (g_model.screen == kScreenMenu ? g_model.menu_screen : 0u);
}

bool FrontEndUp() {
    std::lock_guard<std::mutex> lock(g_lock);
    return g_model.up;
}

uint32_t FrontEndPad() {
    std::lock_guard<std::mutex> lock(g_lock);
    return g_model.pad;
}

void FrontEndNoteSessionPad(uint32_t pad) {
    std::lock_guard<std::mutex> lock(g_lock);
    g_model.pad = pad & 3u;
    Publish("the title's A gave the session its pad");
}

}  // namespace refii::vfs

REX_EXTERN(rex_lhFrontEndGui_Ctor) {
    REX_FUNC_PROLOGUE();
    __imp__rex_lhFrontEndGui_Ctor(ctx, base);
    std::lock_guard<std::mutex> lock(g_lock);
    g_model = Model{};
    g_model.gui = ctx.r3.u32;
    g_model.up = true;
    g_model.screen = kScreenTitle;
    ++g_activation;
    Publish("constructed");
}

REX_EXTERN(rex_lhFrontEndGui_ScalarDtor) {
    REX_FUNC_PROLOGUE();
    const uint32_t gui = ctx.r3.u32;
    __imp__rex_lhFrontEndGui_ScalarDtor(ctx, base);
    std::lock_guard<std::mutex> lock(g_lock);
    if (gui == g_model.gui) {
        g_model = Model{};
        Publish("destroyed");
        refii::vfs::ForgetFrontEndWarnings();
    }
}

// THE PAD AN ACCEPTED INVITE BRINGS. "JoinSessionFromInvite", TU1 `sub_822EA848(session)` / disc
// `sub_822EAF40`, stores its record's pad as the session's: `lwz r11,0x5B8(r31)` (0x822EA87C / 0x822EAF74)
// then `stw r11,dword_83496AF8` (0x822EA890) / `stw r11,dword_83496934` (0x822EAF88), before it joins the
// session. Outside any front-end screen, it is the session pad's other writer beside the title's A
// (`stw r29,dword_83496AF8` 0x826E30DC / 0x826C6370). Stated from the word that store takes.
PPC_EXTERN_FUNC(__imp__rex_CNetworkManager_JoinSessionFromInvite);
REX_EXTERN(rex_CNetworkManager_JoinSessionFromInvite) {
    REX_FUNC_PROLOGUE();
    const uint32_t pad = refii::vfs::LoadGuestU32(base, ctx.r3.u32 + 0x5B8u);
    __imp__rex_CNetworkManager_JoinSessionFromInvite(ctx, base);
    std::lock_guard<std::mutex> lock(g_lock);
    g_model.pad = pad & 3u;
    Publish("an accepted invite gave the session its pad");
}

REX_EXTERN(rex_lhFrontEndGui_SetActiveScreen) {
    REX_FUNC_PROLOGUE();
    const bool outer_named = t_switch_named;
    t_switch_named = false;
    ++t_switching;
    __imp__rex_lhFrontEndGui_SetActiveScreen(ctx, base);
    --t_switching;
    if (!t_switch_named) {
        std::lock_guard<std::mutex> lock(g_lock);
        g_model.screen = kScreenNone;
        Publish("a screen that is neither the title nor the main menu activated");
    }
    t_switch_named = outer_named;
}

REX_EXTERN(rex_lhGuiFrontEndTitle_Activate) {
    REX_FUNC_PROLOGUE();
    const uint32_t title = ctx.r3.u32;
    refii::vfs::TitleActivate(ctx, base, title);
    std::lock_guard<std::mutex> lock(g_lock);
    g_model.title_screen = title;
    if (t_switching > 0) {
        g_model.screen = kScreenTitle;
        t_switch_named = true;
        ++g_activation;
    }
    Publish("the title activated");
}

namespace {

using refii::vfs::LoadGuestU32;

// The New Game limit this build keeps — see RefiiFrontEndSaveLimit below.
constexpr uint32_t kSaveLimit = 10u;

}  // namespace

// THE SAVE LIMIT, RAISED TO 10, at its only writer: `lhFrontEnd_Enter`'s `li r10,6` / `stw r10,
// dword_83319620` (TU1 0x82378D38 / 0x82378D3C, disc 0x823797D8 / 0x823797DC `dword_833194D8`). Its two
// readers, the New Game guard (0x826E0148) and the container create (0x82445104), compare against it. A
// rule change the user asked for (2026-11-24), not a guest fact: the enumeration takes 150 and names run
// Hero000..149.
void RefiiFrontEndSaveLimit(PPCRegister& r10) {
    r10.u32 = kSaveLimit;
}

// THE MAIN MENU'S DISPATCHER (root vtable +16, TU1 0x826DFD58 / disc 0x826C81A0): a STUB. Every row Godot
// activates is a `FrontEndRow:` lever (gui_screen_stub_frontend_root.cpp; "Load Game"
// gui_screen_stub_frontend_load.cpp), the language rows' command 302 (`cmpwi r11,0x12E` 0x826DFD70 /
// 0x826C81B8) included.
REX_EXTERN(rex_lhGui_FrontendRoot_MenuActionDispatch) {
    REX_FUNC_PROLOGUE();
    REXLOG_INFO("Refii front end: the main menu's dispatcher reached for '{}' (command {}) — a stub; the row is "
                "the FrontEndRow lever's", refii::vfs::ReadGuestLhString(base, ctx.r4.u32),
                LoadGuestU32(base, ctx.r4.u32 + 4u));
}

REX_EXTERN(rex_lhGuiFrontEndRoot_BuildSaveTexts) {
    REX_FUNC_PROLOGUE();
    const uint32_t outer_menu = t_save_menu;
    const uint32_t outer_count = t_save_count;
    t_save_menu = ctx.r3.u32;
    t_save_count = 0u;
    t_save_file.clear();
    __imp__rex_lhGuiFrontEndRoot_BuildSaveTexts(ctx, base);
    Post("@FrontEnd.SaveList", {std::to_string(t_save_count)});
    REXLOG_INFO("Refii front end: {} save text(s) stated", t_save_count);
    t_save_menu = outer_menu;
    t_save_count = outer_count;
}

// r4 the header record (+0 VersionNumber, +24 set when the version check passes), r5 the save's name, r6 the
// user (TU1 call 0x8243B7C0 / disc 0x8247CA78). The build's own version byte: TU1 `ori r9,r9,3` into
// 0x83496AE4 (0x82358FCC), disc `ori r11,r9,2` into 0x834968C0 (0x82338E90).
REX_EXTERN(rex_lhSaveManager_ReadSaveHeader) {
    REX_FUNC_PROLOGUE();
    const uint32_t record = ctx.r4.u32;
    const uint32_t user = ctx.r6.u32;
    std::string name = refii::vfs::ReadGuestLhString(base, ctx.r5.u32);
    if (t_save_menu != 0u) {
        t_save_file = name;
    }
    __imp__rex_lhSaveManager_ReadSaveHeader(ctx, base);
    REXLOG_INFO("Refii save header: '{}' user {} read {} version 0x{:08X} passed {} (build version 0x{:08X})", name, user,
                ctx.r3.u32 & 0xFFu, refii::vfs::LoadGuestU32(base, record), base[record + 24u],
                refii::vfs::LoadGuestU32(base, refii::guest::Address(0x83496AE4u)));
}

REX_EXTERN(rex_lhWideStringVector_PushBack) {
    REX_FUNC_PROLOGUE();
    if (t_save_menu != 0u && ctx.r3.u32 == t_save_menu + refii::guest::FrontEndMenuField(128u)) {
        Post("@FrontEnd.SaveText", {std::to_string(t_save_count), t_save_file,
                                    refii::vfs::ReadGuestWideString(base, ctx.r4.u32)});
        ++t_save_count;
        t_save_file.clear();
    }
    __imp__rex_lhWideStringVector_PushBack(ctx, base);
}

REX_EXTERN(rex_lhProfile_GetSubtitlesEnabled) {
    REX_FUNC_PROLOGUE();
    __imp__rex_lhProfile_GetSubtitlesEnabled(ctx, base);
    refii_bridge_front_end_note_subtitles((ctx.r3.u32 & 0xFFu) != 0u ? 1 : 0);
}

REX_EXTERN(rex_lhProfile_SetSubtitlesEnabled) {
    REX_FUNC_PROLOGUE();
    const bool on = (ctx.r5.u32 & 0xFFu) != 0u;
    __imp__rex_lhProfile_SetSubtitlesEnabled(ctx, base);
    refii_bridge_front_end_note_subtitles(on ? 1 : 0);
}

REX_EXTERN(rex_lhFrontEndMode_Enter) {
    REX_FUNC_PROLOGUE();
    refii_bridge_stated_value(kFrontEndMode, 1u);
    __imp__rex_lhFrontEndMode_Enter(ctx, base);
}

REX_EXTERN(rex_lhFrontEndMode_Exit) {
    REX_FUNC_PROLOGUE();
    __imp__rex_lhFrontEndMode_Exit(ctx, base);
    refii_bridge_stated_value(kFrontEndMode, 0u);
}
