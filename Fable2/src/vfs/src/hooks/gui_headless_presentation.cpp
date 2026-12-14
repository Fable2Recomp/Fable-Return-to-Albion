// HEADLESS GAMEFACE PRESENTATIONS, Fable 2's hooks. The guest keeps its UI objects; it never
// builds a .bgf scene, and since the engine cut's S5 it never builds a CPresentation either. The
// work is the shared headless core's (core/headless_presentation.h,
// src/payload/src/core/headless_presentation.cpp, THE STATED ELEMENTS): these hooks are its shims,
// and Fable2Table() is Fable 2's Gameface for it — every address TU1, converted to the running build.
//
// THE CREATE. `CGameface` vtable +28 (TU1 `sub_82BBA588`, disc `sub_82BB3E88`; vtable TU1
// 0x82002F68, disc 0x82002F88) is the only maker of a presentation. Its callers are
// lhGuiPresentation_LoadIfUnloaded (TU1 `sub_823DCB10` 0x823dcbb0, disc `sub_823FE828`) and the
// CGameface's own loader (+16 `sub_82BBA370` 0x82bba47c). Shipped, it makes a CPresentation in the
// kernel (`sub_82BEDBC0`: kernel alloc 876, ctor `sub_82BAFA28` with its eight sub-objects, kernel
// list push), names it, gives it its Lua engine, deserialises the .bgf and adds its scene to the
// renderer. The core does none of it: it makes a zeroed 876-byte block whose only words are the
// CPresentation vtable (TU1 0x82006D48, disc 0x82006D68) at +0, the stand-in scene at +24, the
// element service's vtable (TU1 0x820065C0, disc 0x820065E0) at +492 with the root's handle at +500
// (service +8: vf +68 `lwz r3,8(r3)`, TU1 0x830F3910, which the root reads outside the facade call),
// and the animation manager's vtable (TU1 0x820030A8, disc 0x820030C8) at +568. What the guest calls
// through them is answered by the host (gui_element_hooks.cpp); the engine (+28) and the gameplan
// (+32) stay 0, which every reader tests (`lhGui_RunLuaString` 0x824264b4, the deferred drain
// `sub_821738A0` 0x82173998). The park bytes +0x368 / +0x369 are the guest's own vf +92 / +100
// writes into the block.
//
// THE ELEMENTS ARE HANDLES: zeroed guest blocks, one per file element the guest names (child-by-name,
// the child walk), answered from the .bgf by address. +4 (the render node) is 0 on every handle as
// it was on every headless element: the 41 readers outside the facade test it (`cmplwi; beq`), and
// the quad readers' joins that do not are answered with the core's inert quad record
// (RefiiHeadlessQuadRecord). A name the file has not got answers 0, as child-by-name does on a
// loaded tree.
//
// THE GAMEFACE. Since the engine cut's S6 the CGameface is the host's as well. Every GUI object
// makes its own (`lhEngineInit` → TU1 `sub_826DA640`, disc `sub_8241AAB0`, for the in-game GUI and
// the front end alike), held at GUI +16 only. Its ctor (TU1 `sub_82BBA0F8`, disc `sub_82BB39F8`;
// one call each, 0x826da77c / 0x8241abec, into a `li r3,0x258` block) is replaced: the zeroed block,
// the guest vtable (TU1 0x82002F68, disc 0x82002F88), a guest CTimer at +8 (`sub_82BC18C8` /
// `sub_82BBB1C8`) and the input object at +0x208. The clock stays a guest object because vf +52 is
// the linker-folded `addi r3,r3,8; blr` shared with Havok (TU1 0x82C5B970, disc 0x82D79B50); the
// GUI's update, lhFrontEnd_Update, BindScrollingElement and RunInitScripts read it through that slot
// (ms from vf +16, restart through vf +12 when negative). There is no scene manager (+0x20C),
// deserializer (+0x210), data store (+0x214), gameplan (+0x248) or kernel list (+40). The input
// object's +168 stays 0 — the ctor's last store (0x82bba26c `stw r31,0xA8(r11)`) is not made — and
// its only reader, its vf +24 (TU1 `sub_82BBAD00` 0x82bbad0c, disc `sub_82BB4600`), returns on 0.
// The callback word +588 stays 0: its writers are the ctor and vf +36, which nothing outside
// Gameface calls. The slots that read a removed object are replaced: the dtor, +16, +20, +24, +32,
// +40, +44, +48. Guest code still: +0 (`sub_82BBA278`, which frees the block), +4, +8, +12, +36,
// +52, +56, +60.
//
// THE SCENE, THE DESTROY: see the core. `CGameface` vtable +32 (TU1 `sub_82BBA8D0`, disc
// `sub_82BB41D0`, named rex_lhItemManager_NotifyAndRemoveItem in the config). The scene's vtable is
// CScene's (TU1 0x82003E38, disc 0x82003E58), called unchecked as vf +16 by `sub_823DCF98`
// 0x823dd010, PopulateMainMenu 0x826e21b0, MenuActionDispatch 0x826e0ac8 / 0x826e0bd4 and the
// message-box fit `sub_823CEFA8` 0x823cf1f4.
//
// NO PER-FRAME PRESENTATION UPDATE. CPresentation vf +4 (TU1 `sub_822AC880`, disc `sub_822AC668`)
// is a no-op, which also covers its one direct caller: the end of RunInitScripts (TU1
// `sub_823DCF98` 0x823dcfec, disc `sub_823FECA0` 0x823fecf4), whose scene refresh and `+180 = 1`
// (disc `+176`; 0x823dd018 / 0x823fed20) still run.
//
// THE ROOT'S TIME. The co-op screen (TU1 `sub_82436548`, disc `sub_82477768`) gates player two's
// preview on the shared slot's root timeline time, `lwz r11,0x30(r3)` straight after
// GetRootElement: >= 1000 at 0x82436930 and >= 500 at 0x82436988. GetRootElement writes the root
// handle's +48 = clock − creation clock.
//
// EXISTENCE-CHECKED WRITES. SetPosition (TU1 `sub_824251E0`), SetRotation (`sub_824254C8`) and
// SetOpacity (`GuiElement_SetOpacity_p` 0x82426078) write only when the element carries the
// attribute; a handle carries what the file authored (gui_element_hooks.cpp, service +12 and the
// record lookup), so they write exactly where the loaded scene would have.
//
// THE FRONT END'S STATEMENTS. Its writers store a quad record's +512 inline (no setter) and only
// through +4, so on a handle they skip. The load fan's cards are stated by the Load Game lever
// (gui_screen_stub_frontend_load.cpp); the dialog's OpenDialog (`sub_826E40E0` / disc `sub_826CB158`)
// states its warning instead of filling the page (frontend_warning.cpp).
//
// TEXTS. SetText (TU1 `sub_82425DD0`: r3 element, r4 presentation, r5 the text's handle) and
// SetTextFromTag (`sub_82425F40`: r3 element, r4 the tag) store only through +4 and bail without
// it. Each is stated at its entry (midasm) for a handle: SetText's string as given;
// SetTextFromTag's through the guest's own lookup `sub_8230E0E8` (Babel, TEXT_ fallback), as the
// writer would have stored it (0x82425f78..0x82425fb8).

#include <algorithm>
#include <atomic>
#include <chrono>
#include <cstddef>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <initializer_list>
#include <mutex>
#include <string>
#include <unordered_map>
#include <vector>

#include "vfs_hooks_private.h"
#include "core/guest_build.h"
#include "core/guest_state.h"
#include "core/gui_native_calls.h"
#include "core/headless_presentation.h"
#include "core/payload_bridge.h"
#include "core/payload_bridge_fable2.h"
#include "gui/gui_told_statements.h"
#include "hooks/page_fills_stated.h"
#include "hooks/ppc_externs.h"

extern "C" uint8_t* RefiiGuestBase(void);

namespace {

using refii::vfs::LoadGuestU16;
using refii::vfs::LoadGuestU32;
using refii::vfs::StoreGuestU32;

// The three vtables the stated presentation block carries (THE CREATE).
constexpr refii::guest::Addr kPresentationVtable{0x82006D48u};
constexpr refii::guest::Addr kServiceVtable{0x820065C0u};
constexpr refii::guest::Addr kAnimationVtable{0x820030A8u};
constexpr uint32_t kPresentationSize = 876u;  // `li r4,0x36C` in `sub_82BEDBC0`

// THE GAMEFACE: its vtable, the guest timer's ctor (vtable 0x82001998, QueryPerformanceFrequency,
// start) and the block's size and fields.
constexpr refii::guest::Addr kGamefaceVtable{0x82002F68u};
constexpr refii::guest::Addr kTimerCtor{0x82BC18C8u};
constexpr uint32_t kGamefaceSize = 0x258u;      // `li r3,0x258` in `sub_826DA640` (0x826da764)
constexpr uint32_t kGamefaceInput = 0x208u;     // vf +60 `lwz r3,0x208(r3)`
constexpr uint32_t kGamefaceSlotCreate = 28u;   // the loader's `lwz r10,0x1C(r11)` (0x82bba474)

constexpr refii::guest::Addr kNameHash{0x82189140u};       // h = 65599*h + c, NUL folded
constexpr refii::guest::Addr kParametersName{0x8349AF78u};  // CCharString "Parameters"
constexpr refii::guest::Addr kSceneVtable{0x82003E38u};     // CScene, ctor `sub_82BC9918`

// SetTextFromTag's own steps (0x82425f78 / 0x82425f84 / 0x82425fb8).
constexpr refii::guest::Addr kCharStringCopy{0x821F0240u};    // (out, CCharString*) -> out
constexpr refii::guest::Addr kTextLookup{0x8230E0E8u};        // (out wide, CCharString*), frees the arg
constexpr refii::guest::Addr kWideStringDtor{0x821C67F8u};    // (wide*)

// CCharString's own steps: its dtor and the texture setter's hash of a name (`sub_8286DDC0`
// 0x8286de1c..0x8286de3c: copy, lower case, hash, dtor).
constexpr refii::guest::Addr kCharStringDtor{0x82214DD8u};      // (this)
constexpr refii::guest::Addr kCharStringLower{0x821EEB38u};     // (out, CCharString*) -> out
constexpr refii::guest::Addr kResourceNameHash{0x82C037F0u};    // (CCharString*) -> hash

// An attribute's id: the name hash (`sub_82189140`) in 27 bits (0x82425080..0x8242508c).
constexpr uint32_t kAttributeIdMask = 0x07FFFFFFu;

// The attribute ids' globals (static init 0x83294294 onward; the setters load them).
constexpr refii::guest::Addr kAttrStartTime{0x834BE510u};  // the deserialiser's 0x0002 pair (0x82bc83ec)
constexpr refii::guest::Addr kAttrEndTime{0x834BE514u};

constexpr refii::guest::Addr kQuadRecordCtor{0x8286DAC8u};  // (this) -> this
constexpr uint32_t kQuadRecordSize = 576u;                  // `li r3,0x240` in `sub_829B8480`

constexpr uint32_t kMaxTextUnits = 4096u;

bool Plausible(uint32_t at) { return at >= 0x10000u && at < 0xC0000000u; }

bool Milestone(uint64_t n) { return n <= 32u || (n & (n - 1u)) == 0u; }

uint32_t Call(PPCContext& ctx, uint8_t* base, uint32_t address, uint32_t r3, uint32_t r4 = 0u, uint32_t r5 = 0u,
              uint32_t r6 = 0u) {
    PPCFunc* fn = refii::vfs::FindGuestFunction(address);
    if (fn == nullptr) {
        REXLOG_ERROR("Refii headless presentation: guest function 0x{:08X} is not a recompiled entry", address);
        return 0u;
    }
    PPCContext call = ctx;
    call.r3.u32 = r3;
    call.r4.u32 = r4;
    call.r5.u32 = r5;
    call.r6.u32 = r6;
    call.ctr.u32 = address;
    fn(call, base);
    return call.r3.u32;
}

/// One guest call on a frame below `sp`.
uint32_t CallAt(PPCContext& ctx, uint8_t* base, uint32_t sp, uint32_t address, uint32_t r3, uint32_t r4 = 0u) {
    PPCContext at = ctx;
    at.r1.u32 = sp;
    return Call(at, base, address, r3, r4);
}

uint32_t Slot(uint8_t* base, uint32_t object, uint32_t offset) {
    return LoadGuestU32(base, LoadGuestU32(base, object) + offset);
}

uint32_t GuestAlloc(PPCContext& ctx, uint8_t* base, uint32_t size) { return refii::vfs::CallLhMalloc(ctx, base, size); }

void GuestFree(PPCContext& ctx, uint8_t* base, uint32_t address) { refii::vfs::CallLhFree(ctx, base, address); }

PPCFunc* Find(uint32_t address) { return refii::vfs::FindGuestFunction(address); }

refii::headless::GamefaceTable BuildTable() {
    refii::headless::GamefaceTable t;
    t.title = "Fable 2";
    t.find = &Find;
    t.alloc = &GuestAlloc;
    t.free = &GuestFree;
    t.presentation_size = kPresentationSize;
    t.presentation_vtable = kPresentationVtable;
    t.service_vtable = kServiceVtable;
    t.animation_vtable = kAnimationVtable;
    t.pres_scene = 24u;          // vf +8 sets, vf +12 gets
    t.pres_service = 492u;       // vf +32 `addi r3,r3,0x1EC`
    t.pres_root = 500u;          // service +8
    t.pres_animation = 568u;     // vf +36 `addi r3,r3,0x238`
    t.pres_slot_nullsub = 68u;   // nullsub_1, `blr`: the stand-in scene's refresh
    // CGameface: the clock object (+8, vf +16 = ms), the presentation callback (+588, ctx +592).
    t.gameface_clock = 8u;
    t.clock_slot_ms = 16u;
    t.gameface_callback = 588u;
    t.gameface_callback_ctx = 592u;
    // CScene: 16 slots; +16 `sub_821858F8` resets the render lists, +28 `lwz r3,0x6F0(r3)`.
    t.scene_vtable = kSceneVtable;
    t.scene_slots = 16u;
    t.scene_slot_refresh = 4u;
    t.scene_slot_list = 7u;
    t.scene_render_list = 0x6F0u;
    t.name_hash = kNameHash;
    t.attribute_id_mask = kAttributeIdMask;
    t.parameters_name = kParametersName;
    t.attr_start_time = kAttrStartTime;
    t.attr_end_time = kAttrEndTime;
    t.quad_record_ctor = kQuadRecordCtor;
    t.quad_record_size = kQuadRecordSize;
    return t;
}

/// Fable 2's Gameface for the core: built on first use, once the payload has stated its build.
const refii::headless::GamefaceTable& Table() {
    static const refii::headless::GamefaceTable table = BuildTable();
    return table;
}

}  // namespace

namespace refii::vfs {

const refii::headless::GamefaceTable& Fable2Gameface() { return Table(); }

}  // namespace refii::vfs

namespace {

/// A wide string handle's units (`rep = *handle`, `*rep` the units, `rep+4` the length — the
/// layout a text record holds at +140).
std::vector<uint16_t> WideUnits(uint8_t* base, uint32_t handle) {
    std::vector<uint16_t> units;
    const uint32_t rep = Plausible(handle) ? LoadGuestU32(base, handle) : 0u;
    if (!Plausible(rep)) {
        return units;
    }
    const uint32_t data = LoadGuestU32(base, rep);
    const uint32_t length = std::min(LoadGuestU32(base, rep + 4u), kMaxTextUnits);
    if (!Plausible(data)) {
        return units;
    }
    units.reserve(length);
    for (uint32_t i = 0; i < length; ++i) {
        units.push_back(LoadGuestU16(base, data + i * 2u));
    }
    return units;
}

std::atomic<uint64_t> g_passes{0};
std::atomic<uint64_t> g_unknown_destroys{0};
std::atomic<uint64_t> g_texts{0};
std::atomic<uint64_t> g_inert_answers{0};
std::atomic<uint64_t> g_textures_named{0};

/// Inside the expression wheel's SetItem (rex_lhGuiExpressionWheel_SetItem), which states the item
/// itself: its title's SetTextFromTag and its texture write are not told to the elements.
thread_local bool t_wheel_item = false;

/// Inside an entry that states its own element values (rex_lhGuiPauseRootScreen_SetMapKey,
/// rex_lhGuiPickBox_SetIndex): its SetText /
/// SetTextFromTag / SetTexture are not told to the elements; SetText's string is kept for the
/// entry's statement.
thread_local bool t_entry_states = false;
thread_local std::vector<uint16_t> t_entry_text;

void StateText(uint32_t element, const std::vector<uint16_t>& units) {
    if (!refii::headless::TellText(element, units)) {
        return;
    }
    const uint64_t n = ++g_texts;
    if (Milestone(n)) {
        REXLOG_INFO("Refii headless presentation: text of {} unit(s) told to element 0x{:08X} (#{})", units.size(),
                    element, n);
    }
}

/// The ctx a midasm's register belongs to: generated code passes `ctx.rN` (codegen
/// builders/context.cpp `BuilderContext::r`), and r3 is PPCContext's first member.
PPCContext& ContextOf(PPCRegister& r3) {
    static_assert(offsetof(PPCContext, r3) == 0u, "r3 is PPCContext's first member");
    return reinterpret_cast<PPCContext&>(r3);
}

/// A CCharString's bytes (`rep = *handle`, `*rep` the chars, `rep+4` the length).
std::string CharStringText(uint8_t* base, uint32_t handle) {
    std::string text;
    const uint32_t rep = Plausible(handle) ? LoadGuestU32(base, handle) : 0u;
    const uint32_t data = Plausible(rep) ? LoadGuestU32(base, rep) : 0u;
    if (!Plausible(data)) {
        return text;
    }
    const uint32_t length = std::min(LoadGuestU32(base, rep + 4u), kMaxTextUnits);
    text.reserve(length);
    for (uint32_t i = 0; i < length; ++i) {
        const char c = static_cast<char>(base[data + i]);
        if (c == '\0') {
            break;
        }
        text.push_back(c);
    }
    return text;
}

/// A text tag's string: resolved on the host (`Engine_HostText`) when installed, falling back to
/// the guest's `sub_8230E0E8` only when no host provider is registered.
std::vector<uint16_t> TagText(PPCContext& ctx, uint8_t* base, uint32_t tag) {
    const std::string tag_str = CharStringText(base, tag);
    uint16_t buf[kMaxTextUnits];
    const int32_t len = refii_bridge_host_text_tag(tag_str.data(), tag_str.size(), buf, kMaxTextUnits);
    if (len >= 0) {
        return std::vector<uint16_t>(buf, buf + static_cast<size_t>(len));
    }
    if (len == -1) {
        std::vector<uint16_t> literal;
        literal.reserve(tag_str.size());
        for (unsigned char c : tag_str) {
            literal.push_back(static_cast<uint16_t>(c));
        }
        return literal;
    }

    const uint32_t frame = (ctx.r1.u32 - 0x100u) & ~0xFu;
    const uint32_t copy = frame + 0x80u;
    const uint32_t text = frame + 0x88u;
    StoreGuestU32(base, copy, 0u);
    StoreGuestU32(base, text, 0u);
    const uint32_t copied = CallAt(ctx, base, frame, kCharStringCopy, copy, tag);
    CallAt(ctx, base, frame, kTextLookup, text, copied);
    std::vector<uint16_t> units = WideUnits(base, text);
    CallAt(ctx, base, frame, kWideStringDtor, text);
    return units;
}

}  // namespace

namespace refii::vfs {

// gui_stated_screens.cpp: the screen id being filed on this thread, -1 for none.
int32_t StatedScreenLoading();
void StatedScreenPresentationMade();

bool HeadlessElementKey(uint32_t element, uint32_t* presentation, uint32_t* serial, uint32_t* id) {
    return refii::headless::ElementKey(element, presentation, serial, id);
}

}  // namespace refii::vfs

/// CGameface vtable +28 — (r3 gameface, r4 path) → a headless presentation, or 0.
REX_EXTERN(rex_CGameface_CreatePresentation) {
    REX_FUNC_PROLOGUE();
    const auto started = std::chrono::steady_clock::now();
    const uint32_t made = refii::headless::Create(Table(), ctx, base, ctx.r3.u32, ctx.r4.u32);
    const auto us = std::chrono::duration_cast<std::chrono::microseconds>(std::chrono::steady_clock::now() - started);
    if (made != 0u) {
        refii::vfs::StatedScreenPresentationMade();
        REXLOG_INFO("Refii presentation create: 0x{:08X} in {} us", made, us.count());
    }
    // Made while the screen set files a screen (gui_stated_screens.cpp): that screen's.
    const int32_t screen = refii::vfs::StatedScreenLoading();
    if (made != 0u && screen >= 0) {
        refii_bridge_told_headless_screen(made, static_cast<uint32_t>(screen));
    }
    ctx.r3.u32 = made;
}

/// CGameface vtable +32 — (r3 gameface, r4 presentation). Keyed by the presentation: the release
/// helper (TU1 `sub_82372360` 0x8237245c, disc `sub_82306578`) calls it on the CURRENT global GUI's
/// gameface, which need not be the one that made it. A presentation the core does not hold answers
/// 0 as well: the shipped body removes it from the scene manager (+0x20C vf +8, 0x82bba934) and the
/// kernel list (+40, `sub_82BEDC90` 0x82bba948), and neither exists (THE GAMEFACE).
REX_EXTERN(rex_lhItemManager_NotifyAndRemoveItem) {
    REX_FUNC_PROLOGUE();
    const uint32_t presentation = ctx.r4.u32;
    if (!refii::headless::Destroy(Table(), ctx, base, ctx.r3.u32, presentation)) {
        const uint64_t n = ++g_unknown_destroys;
        if (Milestone(n)) {
            REXLOG_INFO("Refii gameface 0x{:08X}: destroy of 0x{:08X}, which is no live presentation (#{})",
                        ctx.r3.u32, presentation, n);
        }
    }
    ctx.r3.u32 = 0u;
}

/// CGameface's destructor (TU1 `sub_82BBA2C8`, disc `sub_82BB3BC8`), (r3 gameface): called only by
/// the deleting destructor (TU1 `sub_82BBA278` 0x82bba294, disc `sub_82BB3B78`), which then frees
/// the block when the flag says so. An in-game reload deletes the CGameface (GUI Shutdown TU1
/// `sub_82371D70` 0x82371e00, disc `sub_82305F88` 0x82306018) and the guest only unloads some
/// screens first: the HUD holder (`sub_823C9FB8`) just zeroes its pointer, so what is left on this
/// gameface is freed here. Reads only `this`: the GUI base dtor zeroes the GUI global (TU1
/// 0x82371700) before its members dtor deletes the gameface.
REX_EXTERN(rex_CGameface_Destructor) {
    REX_FUNC_PROLOGUE();
    const uint32_t gameface = ctx.r3.u32;
    REXLOG_INFO("Refii gameface 0x{:08X} destroyed: callback +588 = 0x{:08X}, ctx +592 = 0x{:08X}", gameface,
                LoadGuestU32(base, gameface + Table().gameface_callback),
                LoadGuestU32(base, gameface + Table().gameface_callback_ctx));
    refii::headless::DestroyRemaining(Table(), ctx, base, gameface);
    refii_bridge_stated_screen(0xFFFFFFFFu);  // no Gameface, no screen up
    refii_bridge_stated_screens_up(0u);
    ctx.r3.u32 = gameface;
}

/// CGameface's ctor (TU1 `sub_82BBA0F8`, disc `sub_82BB39F8`): r3 the block, r4 the input object, r5
/// the render engine (held only by the scene manager, SM +52). See THE GAMEFACE.
REX_EXTERN(rex_CGameface_Construct) {
    REX_FUNC_PROLOGUE();
    const uint32_t gameface = ctx.r3.u32;
    const uint32_t input = ctx.r4.u32;
    const auto started = std::chrono::steady_clock::now();
    std::memset(base + gameface, 0, kGamefaceSize);
    StoreGuestU32(base, gameface, kGamefaceVtable);
    Call(ctx, base, kTimerCtor, gameface + Table().gameface_clock);
    StoreGuestU32(base, gameface + kGamefaceInput, input);
    const auto us = std::chrono::duration_cast<std::chrono::microseconds>(std::chrono::steady_clock::now() - started);
    REXLOG_INFO("Refii gameface 0x{:08X} made (input 0x{:08X}) in {} us", gameface, input, us.count());
    ctx.r3.u32 = gameface;
}

/// CGameface vtable +16, the loader (TU1 `sub_82BBA370`, disc `sub_82BB3C70`): (r3 gameface, r4 the
/// path, r5 bool* is-bgf). The path's extension is what follows its last '.' (`sub_82BB0A40`),
/// compared byte for byte (`sub_82BAF288`): "bgf" is this gameface's create (vf +28, 0x82bba47c)
/// with `*r5 = 1` and the create's answer; "bgp" is the gameplan's load (0x82bba504 on +0x248) with
/// `*r5 = 0` and 0; anything else is 0 with `*r5` untouched. There is no gameplan, so "bgp" loads
/// nothing.
REX_EXTERN(rex_CGameface_Load) {
    REX_FUNC_PROLOGUE();
    const uint32_t gameface = ctx.r3.u32;
    const uint32_t path = ctx.r4.u32;
    const uint32_t is_bgf = ctx.r5.u32;
    std::string name;
    for (uint32_t i = 0; path != 0u && i < 260u && base[path + i] != 0u; ++i) {
        name.push_back(static_cast<char>(base[path + i]));
    }
    const size_t dot = name.rfind('.');
    const std::string extension = dot == std::string::npos ? std::string() : name.substr(dot + 1u);
    uint32_t made = 0;
    if (extension == "bgf") {
        made = Call(ctx, base, Slot(base, gameface, kGamefaceSlotCreate), gameface, path);
        refii::vfs::StoreGuestU8(base, is_bgf, 1u);
    } else if (extension == "bgp") {
        refii::vfs::StoreGuestU8(base, is_bgf, 0u);
        REXLOG_WARN("Refii gameface 0x{:08X}: gameplan '{}' asked for; there is no gameplan", gameface, name);
    }
    ctx.r3.u32 = made;
}

/// CGameface vtable +20 (TU1 `sub_82BBA538`, disc 0x82BB3E38: `lwz r3,0x248(r3); b` the gameplan's
/// load) and +24 (TU1 `sub_82BBA540`, disc `sub_82BB3E40`: a name's hash looked up in gameplan
/// +0x68). There is no gameplan: both answer 0.
REX_EXTERN(rex_CGameface_GameplanLoad) {
    REX_FUNC_PROLOGUE();
    ctx.r3.u32 = 0u;
}

REX_EXTERN(rex_CGameface_GameplanFind) {
    REX_FUNC_PROLOGUE();
    ctx.r3.u32 = 0u;
}

/// CGameface vtable +44 (TU1 `sub_82178400`, disc `sub_821781C8`): `lwz r3,0x20C(r3)` and a tail call
/// of the scene manager's vf +12, each scene's render-list reset. Called by the GUI's Update (TU1
/// 0x82287168) and lhFrontEnd_Update (0x823793c8), neither using the result. There is no scene
/// manager: a no-op.
REX_EXTERN(rex_CGameface_ResetScenes) {
    REX_FUNC_PROLOGUE();
}

/// CGameface vtable +48 (TU1 `sub_822D0C78`, disc `sub_822D13F8`): the scene manager's vf +16, each
/// scene's draw. Called by lhFrontEnd_Update (TU1 0x823793dc), GUI vf +12 (0x82296574) and
/// `sub_8219CE50` (0x8219cf30), none using the result. A no-op.
REX_EXTERN(rex_CGameface_RenderScenes) {
    REX_FUNC_PROLOGUE();
}

/// CPresentation vf +92 (TU1 `sub_82BB0858`, disc `sub_82BAA110`): `stb r4,0x368(r3); blr`, the
/// scene-draw gate. Non-zero parks the presentation. The constructor's zero is the only other
/// write of the byte.
REX_EXTERN(rex_CPresentation_SetDrawParked) {
    REX_FUNC_PROLOGUE();
    refii_bridge_told_headless_parked(ctx.r3.u32, 0u, ctx.r4.u32 & 0xFFu);
    __imp__rex_CPresentation_SetDrawParked(ctx, base);
}

/// CPresentation vf +100 (TU1 `sub_82BB0860`, disc `sub_82BAA118`): `stb r4,0x369(r3); blr`, the
/// per-frame update gate.
REX_EXTERN(rex_CPresentation_SetUpdateParked) {
    REX_FUNC_PROLOGUE();
    refii_bridge_told_headless_parked(ctx.r3.u32, 1u, ctx.r4.u32 & 0xFFu);
    __imp__rex_CPresentation_SetUpdateParked(ctx, base);
}

namespace {

/// THE ENGINE'S PER-FRAME COST: the gameface pass (vf +40, rex_CGameface_Update), the hook's whole
/// body per call, logged as median / p95 / mean every kCostWindow calls. The payload has no Tracy
/// (Fable2/src/hooks/CMakeLists.txt), so it is timed here.
constexpr size_t kCostWindow = 300u;

struct EngineCost {
    std::vector<uint32_t> pass_ns;
    size_t presentations = 0;
};

uint32_t Percentile(std::vector<uint32_t>& v, size_t percent) {
    const size_t at = std::min(v.size() - 1u, (v.size() * percent) / 100u);
    std::nth_element(v.begin(), v.begin() + static_cast<std::ptrdiff_t>(at), v.end());
    return v[at];
}

void NoteEngineCost(uint64_t pass_ns, size_t presentations) {
    static std::mutex m;
    static EngineCost cost;
    EngineCost full;
    {
        std::lock_guard<std::mutex> lock(m);
        cost.pass_ns.push_back(static_cast<uint32_t>(std::min<uint64_t>(pass_ns, 0xFFFFFFFFu)));
        cost.presentations = std::max(cost.presentations, presentations);
        if (cost.pass_ns.size() < kCostWindow) {
            return;
        }
        full = std::move(cost);
        cost = EngineCost{};
    }
    uint64_t sum = 0;
    for (const uint32_t x : full.pass_ns) {
        sum += x;
    }
    const double mean_us = static_cast<double>(sum) / static_cast<double>(full.pass_ns.size()) / 1000.0;
    const double median_us = Percentile(full.pass_ns, 50u) / 1000.0;
    const double p95_us = Percentile(full.pass_ns, 95u) / 1000.0;
    REXLOG_INFO("Refii engine cost over {} gameface passes (<= {} presentation(s)): pass median {:.3f} us p95 {:.3f} "
                "us mean {:.3f} us",
                full.pass_ns.size(), full.presentations, median_us, p95_us, mean_us);
}

}  // namespace

/// CGameface vtable +40 (TU1 `sub_822BE860`, disc `sub_822BE580`), (r3 gameface, r4 input flag) —
/// the per-frame pass, called by the in-game GUI's tick (TU1 `sub_821A1140` 0x821a11d0) and on the
/// front-end GUI (`sub_82319BE8` 0x82319e74, through `*(*(APP+8)+0x50)+0x10`); neither uses the
/// result. Shipped, it copies input through the scene manager into the kernel list's focus
/// (`sub_822CFF68`), ticks the gameplan (`sub_822CFD08`) and calls vf +4 on each kernel-list entry:
/// none of the three exists (THE GAMEFACE), so the pass is timed only.
REX_EXTERN(rex_CGameface_Update) {
    REX_FUNC_PROLOGUE();
    const uint32_t gameface = ctx.r3.u32;
    const auto started = std::chrono::steady_clock::now();
    const size_t live = refii::headless::CountOn(gameface);
    if (live != 0u) {
        const uint64_t passes = ++g_passes;
        if (Milestone(passes) && passes < 4096u) {
            REXLOG_INFO("Refii headless presentation: gameface 0x{:08X} pass #{} with {} headless presentation(s)",
                        gameface, passes, live);
        }
    }
    NoteEngineCost(static_cast<uint64_t>(
                       std::chrono::duration_cast<std::chrono::nanoseconds>(std::chrono::steady_clock::now() - started)
                           .count()),
                   live);
}

/// CPresentation vf +4, the per-frame Update (TU1 `sub_822AC880`, disc `sub_822AC668`): replaced,
/// a no-op (see NO PER-FRAME PRESENTATION UPDATE).
REX_EXTERN(rex_CPresentation_Update) {
    REX_FUNC_PROLOGUE();
}

/// lhGuiPresentation_GetRootElement (TU1 `sub_82426518`, disc `sub_823F89B0`): a headless root
/// leaves with its timeline time.
REX_EXTERN(rex_lhGuiPresentation_GetRootElement) {
    REX_FUNC_PROLOGUE();
    __imp__rex_lhGuiPresentation_GetRootElement(ctx, base);
    refii::headless::NoteRootRead(Table(), ctx, base, ctx.r3.u32);
}

// SetText's entry (TU1 0x82425DD0, disc 0x823F8268): r3 element, r4 presentation, r5 the text's
// handle (`mr r4,r5` 0x82425e18 into the record's assign).
void RefiiHeadlessSetText(PPCRegister& r3, PPCRegister& r4, PPCRegister& r5) {
    (void)r4;
    uint8_t* base = RefiiGuestBase();
    // A relay's stand-in (page_fills_stated.cpp): the text is the fill's; the writer returns at its own test.
    if (base != nullptr && refii::vfs::PageFillStandIn(r3.u32)) {
        if (r5.u32 != 0u) {
            refii::vfs::NotePageFillText(r3.u32, WideUnits(base, r5.u32));
        }
        return;
    }
    if (t_entry_states) {
        if (base != nullptr && r5.u32 != 0u) {
            t_entry_text = WideUnits(base, r5.u32);
        }
        return;
    }
    uint32_t presentation = 0;
    uint32_t serial = 0;
    uint32_t id = 0;
    if (base == nullptr || !Plausible(r3.u32) || r5.u32 == 0u ||
        !refii::headless::ElementKey(r3.u32, &presentation, &serial, &id)) {
        return;
    }
    const std::vector<uint16_t> units = WideUnits(base, r5.u32);
    if (refii::vfs::PageFillOpen()) {
        refii::vfs::NotePageFillText(r3.u32, units);
    }
    StateText(r3.u32, units);
}

// SetTextFromTag's entry (TU1 0x82425F40, disc 0x823F83D8): r3 element, r4 the tag. The text is
// the guest's own lookup of the tag, on a scratch frame below the caller's sp (the writer's
// prologue has not run): copy (`sub_821F0240`), lookup (`sub_8230E0E8`, which frees the copy),
// then the wide string's dtor (`LHString_CCharString_CCharString_0`).
void RefiiHeadlessSetTextFromTag(PPCRegister& r3, PPCRegister& r4) {
    uint8_t* base = RefiiGuestBase();
    if (base != nullptr && refii::vfs::PageFillStandIn(r3.u32) && Plausible(r4.u32)) {
        refii::vfs::NotePageFillText(r3.u32, TagText(ContextOf(r3), base, r4.u32));
        return;
    }
    uint32_t presentation = 0;
    uint32_t serial = 0;
    uint32_t id = 0;
    if (t_wheel_item || t_entry_states || base == nullptr || !Plausible(r3.u32) || !Plausible(r4.u32) ||
        !refii::headless::ElementKey(r3.u32, &presentation, &serial, &id)) {
        return;
    }
    const std::vector<uint16_t> units = TagText(ContextOf(r3), base, r4.u32);
    if (refii::vfs::PageFillOpen()) {
        refii::vfs::NotePageFillText(r3.u32, units);
    }
    StateText(r3.u32, units);
}

// The quad readers' joins: `r` is the record a kind-2 node gave, 0 when the element has none — a
// headless element — answered with the core's inert record (identity transforms, no render index:
// +544 and +560 = -1, so `sub_8286DBC8` queues nothing). The sixteen readers in each build that
// take a kind-2 node's record, and the seven that use it unchecked (the transform copies
// `sub_823D0D20` in the pause minimap's rect `sub_826A3D98` 0x826a3e28 / 0x826a3e58 and its
// projection `sub_826A3FD8` 0x826a404c, the HUD minimap `sub_826DCAA0` 0x826dcb40, CGameModeBase
// vf6 `sub_826E42C8` 0x826e43ac; the transform getter `sub_823D0E10` 0x823d0ee4; the HUD icon table
// `sub_826DC138` 0x826dc548; the notification icon's texture write `sub_8281F010` 0x8281f108) are
// listed in the configs.
void RefiiHeadlessQuadRecord(PPCRegister& r) {
    if (r.u32 != 0u) {
        return;
    }
    const uint32_t record = refii::headless::InertQuadRecord();
    if (record == 0u) {
        return;
    }
    r.u32 = record;
    const uint64_t n = ++g_inert_answers;
    if (Milestone(n) && n < 4096u) {
        REXLOG_INFO("Refii headless presentation: a quad reader took the inert record (#{})", n);
    }
}

// SetActive (TU1 `sub_82284210`, disc `sub_82283D80`): r3 element, r4 presentation, r5 the bool.
// It writes `active` (flags 0x2000, vf +80) only when the element's bit differs (vf +76,
// 0x82284268..0x82284274). A headless element's bit starts as the file's; the write the guest
// meant is stated at the entry from its argument whether or not it changes the bit.
void RefiiHeadlessSetActive(PPCRegister& r3, PPCRegister& r4, PPCRegister& r5) {
    if (!Plausible(r3.u32) || r4.u32 == 0u) {
        return;
    }
    refii::headless::TellActive(r3.u32, (r5.u32 & 0xFFu) != 0u);
}

namespace {

void StateTexture(uint32_t element, uint32_t hash) {
    if (Plausible(element)) {
        refii::headless::TellTexture(element, hash);
    }
}

}  // namespace

namespace {

/// A wide LHString handle's text (WideUnits) as UTF-8.
std::string Utf8(const std::vector<uint16_t>& units) {
    std::string text;
    text.reserve(units.size());
    for (size_t i = 0; i < units.size(); ++i) {
        uint32_t c = units[i];
        if (c == 0u) {
            break;
        }
        if (c >= 0xD800u && c < 0xDC00u && i + 1u < units.size() && units[i + 1u] >= 0xDC00u &&
            units[i + 1u] < 0xE000u) {
            c = 0x10000u + ((c - 0xD800u) << 10) + (units[++i] - 0xDC00u);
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

std::string Hex(uint32_t value) {
    char hex[9];
    std::snprintf(hex, sizeof hex, "%08X", value);
    return hex;
}

void PostFrontEnd(const char* name, std::initializer_list<std::string> arguments) {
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

// A save's screenshot, inside StampSaveCard (TU1 `sub_826E1408` 0x826e14b0, disc `sub_826C9828`
// 0x826c98d0): r3 the card's element, r30 the hash `sub_824714E8` derived (0x826e1478).
void RefiiHeadlessStampTexture(PPCRegister& element, PPCRegister& hash) {
    StateTexture(element.u32, hash.u32);
}

namespace {

/// The resource hash the texture setter stores for the CCharString at `name` (`sub_8286DDC0`
/// 0x8286de1c..0x8286de3c: copy, GetAsLowerCase, ComputeHash), on a scratch frame below sp.
uint32_t TextureHashOfName(PPCContext& ctx, uint8_t* base, uint32_t name) {
    const uint32_t frame = (ctx.r1.u32 - 0x100u) & ~0xFu;
    const uint32_t copy = frame + 0x80u;
    const uint32_t lower = frame + 0x88u;
    StoreGuestU32(base, copy, 0u);
    StoreGuestU32(base, lower, 0u);
    CallAt(ctx, base, frame, kCharStringCopy, copy, name);
    CallAt(ctx, base, frame, kCharStringLower, lower, copy);
    const uint32_t hash = CallAt(ctx, base, frame, kResourceNameHash, lower);
    CallAt(ctx, base, frame, kCharStringDtor, lower);
    CallAt(ctx, base, frame, kCharStringDtor, copy);
    return hash;
}

/// A texture named onto a headless element, stated as the hash its quad would carry.
void StateNamedTexture(PPCContext& ctx, uint8_t* base, uint32_t element, uint32_t name) {
    uint32_t presentation = 0;
    uint32_t serial = 0;
    uint32_t id = 0;
    if (base == nullptr || !Plausible(element) || !Plausible(name) ||
        !refii::headless::ElementKey(element, &presentation, &serial, &id)) {
        return;
    }
    StateTexture(element, TextureHashOfName(ctx, base, name));
    const uint64_t n = ++g_textures_named;
    if (Milestone(n)) {
        REXLOG_INFO("Refii headless presentation: texture named onto element {} of 0x{:08X} (#{})", id, presentation,
                    n);
    }
}

/// The three record-level sites name their texture in a CCharString at sp+0x50.
constexpr uint32_t kStackName = 0x50u;

}  // namespace

// GuiElement_SetTexture's entry (TU1 0x82425BB8, disc 0x823F8050): r3 the name (CCharString*),
// r4 the element; it bails on the element's missing node (0x82425bc4..cc), so the texture is
// stated here — the world icons' art (`sub_82825358` 0x828253d4).
void RefiiHeadlessSetTextureByName(PPCRegister& r3, PPCRegister& r4) {
    if (t_entry_states) {
        return;
    }
    StateNamedTexture(ContextOf(r3), RefiiGuestBase(), r4.u32, r3.u32);
}

namespace {

std::atomic<uint64_t> g_wheel_items_stated{0};

}  // namespace

// THE EXPRESSION WHEEL'S ITEM. SetItem (TU1 `sub_826AC5F0`, disc `sub_8258FD30`): r3 the wheel, r4
// the ring's element path (CCharString: `dword_8349AD28` "wheelmenu.icons.icons.menu.item" from
// `sub_826AB1F8`, `unk_8349AD2C` "...submenu.item" from `sub_826ABCD0`; disc `sub_8258E938` /
// `sub_8258F410`), r5 the texture's name (CCharString, `<name>.tex`), r6 the title's tag
// (CCharString), r7 the item slot (0..7: 6 and 7 the fixed slots, `li r7,6` 0x826ab628, `li r7,7`
// 0x826ab7cc / 0x826ac5a4; disc 0x8258ed68, 0x8258ef0c, 0x8258fce4). It resolves `<path><slot>`
// (`sub_8234ECC0` "%d", 0x826ac610) and under it `expressions` and `Title`
// (`GuiElement_Resolve_p` 0x826ac69c / 0x826ac6e4), sets the title from the tag
// (`lhGuiElement_SetTextFromTag` 0x826ac704 / disc 0x8258fe44) and the texture on `expressions`
// (`sub_8286DDC0` 0x826ac724 / disc `sub_82814D30` 0x8258fe64). Stated before the call as
// `@ExpressionWheel.Item` (path, slot, title, texture hash, tag): the title is the guest's lookup
// of the tag, the hash the one the texture write stores (TextureHashOfName).
PPC_EXTERN_FUNC(__imp__rex_lhGuiExpressionWheel_SetItem);
REX_EXTERN(rex_lhGuiExpressionWheel_SetItem) {
    REX_FUNC_PROLOGUE();
    const std::string path = CharStringText(base, ctx.r4.u32);
    const uint32_t slot = ctx.r7.u32;
    const std::string tag = CharStringText(base, ctx.r6.u32);
    const std::string title = Plausible(ctx.r6.u32) ? Utf8(TagText(ctx, base, ctx.r6.u32)) : std::string();
    const uint32_t texture = Plausible(ctx.r5.u32) ? TextureHashOfName(ctx, base, ctx.r5.u32) : 0u;
    PostFrontEnd("@ExpressionWheel.Item", {path, std::to_string(slot), title, Hex(texture), tag});
    t_wheel_item = true;
    __imp__rex_lhGuiExpressionWheel_SetItem(ctx, base);
    t_wheel_item = false;
    const uint64_t n = ++g_wheel_items_stated;
    if (Milestone(n)) {
        REXLOG_INFO("Refii expression wheel: item {} of '{}' stated, title '{}' ({}), texture 0x{:08X} (#{})", slot,
                    path, title, tag, texture, n);
    }
}

// The d-pad quick slots (`sub_823D2C98` 0x823D30D4, disc `sub_824069F0` 0x82406E2C): the slot
// element `sub_823D34B8` returned in r3, the name at sp+0x50.
void RefiiHeadlessTextureOnStack(PPCRegister& r3, PPCRegister& r1) {
    StateNamedTexture(ContextOf(r3), RefiiGuestBase(), r3.u32, r1.u32 + kStackName);
}

// The spell wheel's icon (`sub_826B5D30` 0x826B5E34 r31, disc `sub_8259AFC8` 0x8259B0CC) and the
// spell charges' registry walk (`sub_825E9EA0` 0x825EA1F4 r10, disc `sub_82405C60` 0x82405FB4):
// the element in a register, the name at sp+0x50.
void RefiiHeadlessTextureOnStackOf(PPCRegister& r3, PPCRegister& element, PPCRegister& r1) {
    StateNamedTexture(ContextOf(r3), RefiiGuestBase(), element.u32, r1.u32 + kStackName);
}

void RefiiGuiStateImage(uint32_t hash, uint32_t texture);

// The spell charges' icons (`sub_825E9EA0` 0x825EA1C8, disc `sub_82405C60` 0x82405F88): r4 the
// image name's hash, the texture's name at sp+0x50, just before the image registry's record
// lookup — stated as the call names them, whether or not the name has a record.
void RefiiHudChargeImage(PPCRegister& r3, PPCRegister& r4, PPCRegister& r1) {
    uint8_t* base = RefiiGuestBase();
    if (base == nullptr || !Plausible(r1.u32)) {
        return;
    }
    RefiiGuiStateImage(r4.u32, TextureHashOfName(ContextOf(r3), base, r1.u32 + kStackName));
}

namespace {

// The legend rows' element names (static inits `sub_8325BB70` / `sub_8325BBB0`; disc `unk_83497CC4`
// / `unk_83497CC8`) and the pickbox's text child (`sub_8326C250`; disc `unk_8349C140`), CCharStrings.
constexpr refii::guest::Addr kMapKeyName{0x8349AC0Cu};   // "Foreground.Pages.Contents.MiniMap.Legend.Fixed.KeyName"
constexpr refii::guest::Addr kMapKeyImage{0x8349AC10u};  // "...Legend.Fixed.KeyImage"
constexpr refii::guest::Addr kPickBoxText{0x8349C384u};  // ".grp.text"

std::atomic<uint64_t> g_map_keys_stated{0};
std::atomic<uint64_t> g_pickboxes_stated{0};

/// Each pickbox's text element path, as its Init named it.
std::mutex g_pickbox_mutex;
std::unordered_map<uint32_t, std::string> g_pickbox_paths;

// Each row widget's path, as its base Init was handed it (under g_pickbox_mutex).
std::unordered_map<uint32_t, std::string> g_widget_paths;
std::atomic<uint64_t> g_sliders_stated{0};

std::string WidgetPath(uint32_t widget) {
    std::lock_guard<std::mutex> lock(g_pickbox_mutex);
    const auto found = g_widget_paths.find(widget);
    return found != g_widget_paths.end() ? found->second : std::string();
}

/// Runs an entry whose own element writes are stated by the hook: their told statements are
/// dropped and SetText's string is returned.
template <typename Original>
std::string RunStating(PPCContext& ctx, uint8_t* base, Original original) {
    const bool outer = t_entry_states;
    t_entry_states = true;
    t_entry_text.clear();
    original(ctx, base);
    t_entry_states = outer;
    return Utf8(t_entry_text);
}

}  // namespace

// THE PAUSE MAP'S LEGEND ROW. SetMapKey (TU1 `sub_826A3AC8`, disc `sub_8240FE80`): r3 the pause
// root, r4 the presentation, r5 the row (1-based), r6 the label's tag (CCharString; the call
// destroys it, 0x826a3bd0), r7 the address of the icon's resource hash. Its one caller, the legend
// fill `sub_826A3658` (disc `sub_8240FA10`), names nine rows by literal tag and hash
// (`dword_8349AC14`..`dword_8349AC3C`, disc `dword_83497CCC`..`dword_83497CF4`) and advances the
// row only on a 1. It resolves `<KeyName><row>` and `<KeyImage><row>` (`sub_8234ECC0` "%d",
// 0x826a3afc / 0x826a3b1c) and, only with both: shows them (`sub_82426260` 0x826a3b48 /
// 0x826a3b88), sets the label from the tag (lookup `sub_8230E0E8` 0x826a3b60, SetText 0x826a3b70;
// disc 0x8240ff28) and stores *r7 as the image's texture (0x826a3bc0, disc 0x8240ff78), returning
// 1. The fill hides the rows past the last (0x826a3a10 / 0x826a3a84). Stated after the call as
// `@PauseMap.Key` (presentation, row, label path, image path, text, hash, tag) when it returned 1.
PPC_EXTERN_FUNC(__imp__rex_lhGuiPauseRootScreen_SetMapKey);
REX_EXTERN(rex_lhGuiPauseRootScreen_SetMapKey) {
    REX_FUNC_PROLOGUE();
    const uint32_t presentation = ctx.r4.u32;
    const uint32_t row = ctx.r5.u32;
    const std::string tag = CharStringText(base, ctx.r6.u32);
    const uint32_t hash = Plausible(ctx.r7.u32) ? LoadGuestU32(base, ctx.r7.u32) : 0u;
    const std::string text = RunStating(ctx, base, __imp__rex_lhGuiPauseRootScreen_SetMapKey);
    if ((ctx.r3.u32 & 0xFFu) == 0u) {
        return;
    }
    const std::string number = std::to_string(row);
    const std::string label = CharStringText(base, kMapKeyName) + number;
    const std::string image = CharStringText(base, kMapKeyImage) + number;
    PostFrontEnd("@PauseMap.Key", {Hex(presentation), number, label, image, text, Hex(hash), tag});
    const uint64_t n = ++g_map_keys_stated;
    if (Milestone(n)) {
        REXLOG_INFO("Refii pause legend: row {} stated '{}' ({}), icon 0x{:08X} (#{})", row, text, tag, hash, n);
    }
}

// THE PICKBOX'S ELEMENT. Init (TU1 `sub_82881FD0`, disc `sub_828860E8`; the pickbox vtable's slot
// 0, 0x820E0BD0): r3 the pickbox, r5 its path (CCharString). It empties the options (+48..+52),
// resolves `<path>` + ".grp.text" (`lhCharString_CtorConcat` 0x82882084, disc 0x8288619c) in the
// pickbox's presentation (+4) into +40 (0x82882090) and sets +12 (0x828820a4), returning 1. Its
// paths are globals: the co-op screen's `Foreground.RightPage.Pickbox.pickbox1..3` and the options
// pages'. Stated after the call as `@PickBox.Init` (pickbox, text path) when it returned 1; every
// SetIndex on the pickbox is stated under that path.
PPC_EXTERN_FUNC(__imp__rex_lhGuiPickBox_Init);
REX_EXTERN(rex_lhGuiPickBox_Init) {
    REX_FUNC_PROLOGUE();
    const uint32_t pickbox = ctx.r3.u32;
    const std::string path = CharStringText(base, ctx.r5.u32) + CharStringText(base, kPickBoxText);
    __imp__rex_lhGuiPickBox_Init(ctx, base);
    if ((ctx.r3.u32 & 0xFFu) == 0u) {
        return;
    }
    {
        std::lock_guard<std::mutex> lock(g_pickbox_mutex);
        g_pickbox_paths[pickbox] = path;
    }
    PostFrontEnd("@PickBox.Init", {Hex(pickbox), path});
}

// THE PICKBOX'S CHOICE. SetIndex (TU1 `sub_828821D0`, disc `sub_828862E8`): r3 the pickbox, r4 the
// index. With +12 set and options at +48..+52 it wraps the index (past the end to 0, below 0 to the
// last; 0x82882230..0x82882260), stores it at +36 (0x82882264) and hands option[index]
// (`add r5,r10,r11` 0x82882298) to SetText on the text element +40 (0x8288229c, disc 0x828863b4),
// returning 1. Callers: the co-op screen's henchman rows (`sub_82435FC0`, `sub_82436178`,
// `sub_82436360`, `sub_82436F38`, `sub_8243A8F0`), the options pages (`sub_829BE2C0` ..
// `sub_829C1370`) and its own left/right (`sub_828820B0`). Stated after the call as `@PickBox.Set`
// (pickbox, text path, index, text) when it returned 1: the option SetText was handed.
PPC_EXTERN_FUNC(__imp__rex_lhGuiPickBox_SetIndex);
REX_EXTERN(rex_lhGuiPickBox_SetIndex) {
    REX_FUNC_PROLOGUE();
    const uint32_t pickbox = ctx.r3.u32;
    const int32_t index = static_cast<int32_t>(ctx.r4.u32);
    const std::string text = RunStating(ctx, base, __imp__rex_lhGuiPickBox_SetIndex);
    if ((ctx.r3.u32 & 0xFFu) == 0u) {
        return;
    }
    std::string path;
    {
        std::lock_guard<std::mutex> lock(g_pickbox_mutex);
        const auto found = g_pickbox_paths.find(pickbox);
        if (found != g_pickbox_paths.end()) {
            path = found->second;
        }
    }
    PostFrontEnd("@PickBox.Set", {Hex(pickbox), path, std::to_string(index), text});
    const uint64_t n = ++g_pickboxes_stated;
    if (Milestone(n)) {
        REXLOG_INFO("Refii pickbox: 0x{:08X} '{}' set to {} '{}' (#{})", pickbox, path.empty() ? "(no Init seen)" : path,
                    index, text, n);
    }
}

// THE ROW WIDGET'S ELEMENT. The base Init the pickbox's and the slider's Init both open with (TU1
// `sub_82882340`, disc `sub_82886458`): r3 the widget, r4 its presentation, r5 its path
// (CCharString). It stores the presentation at +4 (0x82882368), assigns the path to +8
// (0x82882378), resolves it into +32 (0x82882390) and sets +25 (0x828823a4), returning 1. Stated
// after the call as `@Widget.Init` (widget, path) when it returned 1; the widget's SetSelected and
// a slider's SetValue are stated under that path.
PPC_EXTERN_FUNC(__imp__rex_lhGuiWidget_Init);
REX_EXTERN(rex_lhGuiWidget_Init) {
    REX_FUNC_PROLOGUE();
    const uint32_t widget = ctx.r3.u32;
    const std::string path = CharStringText(base, ctx.r5.u32);
    __imp__rex_lhGuiWidget_Init(ctx, base);
    if ((ctx.r3.u32 & 0xFFu) == 0u) {
        return;
    }
    {
        std::lock_guard<std::mutex> lock(g_pickbox_mutex);
        g_widget_paths[widget] = path;
    }
    PostFrontEnd("@Widget.Init", {Hex(widget), path});
}

// THE ROW CURSOR. SetSelected (TU1 `sub_82882440`, disc `sub_82886558`): r3 the widget, r4 the
// flag. With +12 and +25 set it stores the flag at +24 (0x82882480) and moves the widget's element
// to slide 2 (selected) or 1 (0x828824c0), returning 1. Its callers are the two row selectors, TU1
// `sub_829C0438(map, key)` and `sub_829C0C08(map)` (disc `sub_828D8FF0`, `sub_828DA098`), which
// clear the old row's widget, set the new one's and store the key at map+12 (0x829c053c,
// 0x829c0d10). Stated after the call as `@Widget.Select` (widget, path, 0|1) when it returned 1.
PPC_EXTERN_FUNC(__imp__rex_lhGuiWidget_SetSelected);
REX_EXTERN(rex_lhGuiWidget_SetSelected) {
    REX_FUNC_PROLOGUE();
    const uint32_t widget = ctx.r3.u32;
    const bool selected = (ctx.r4.u32 & 0xFFu) != 0u;
    __imp__rex_lhGuiWidget_SetSelected(ctx, base);
    if ((ctx.r3.u32 & 0xFFu) == 0u) {
        return;
    }
    PostFrontEnd("@Widget.Select", {Hex(widget), WidgetPath(widget), selected ? "1" : "0"});
}

// THE SLIDER'S VALUE. SetValue (TU1 `sub_82881E38`, disc `sub_82885F50`): r3 the slider, f1 the
// value. With +12 set (0x82881e50) it clamps the value to 0..1 (0x82881e6c..0x82881e84), stores it
// at +40 (0x82881e88) and places `<path>` + ".grp.pip" at x = value * 440 - 210 (0x82881eb0,
// `sub_824251E0` 0x82881ed8). Callers: the slider's own left/right (`sub_82881D60`), the options
// pages (`sub_829C08B8`, `sub_829C09F0`, `sub_829C12E0`), the co-op screen and the logbook's
// meters. Stated after the call as `@Slider.Set` (slider, path, the clamped value's float bits)
// when +12 was set.
PPC_EXTERN_FUNC(__imp__rex_lhGuiSlider_SetValue);
REX_EXTERN(rex_lhGuiSlider_SetValue) {
    REX_FUNC_PROLOGUE();
    const uint32_t slider = ctx.r3.u32;
    const float value = std::clamp(static_cast<float>(ctx.f1.f64), 0.0f, 1.0f);
    const bool ready = Plausible(slider) && base[slider + 12u] != 0u;
    __imp__rex_lhGuiSlider_SetValue(ctx, base);
    if (!ready) {
        return;
    }
    uint32_t bits = 0u;
    std::memcpy(&bits, &value, sizeof(bits));
    const std::string path = WidgetPath(slider);
    PostFrontEnd("@Slider.Set", {Hex(slider), path, std::to_string(bits)});
    const uint64_t n = ++g_sliders_stated;
    if (Milestone(n)) {
        REXLOG_INFO("Refii slider: 0x{:08X} '{}' set to {} (#{})", slider, path, value, n);
    }
}

// THE CO-OP SCREEN (24) is ported: gui_screen_stub_coop.cpp states it.
