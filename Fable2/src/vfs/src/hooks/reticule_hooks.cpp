// The ranged-aim reticule, stated to the host at its own setter.
//
// The four rotating `target` petals are not a Gameface element: `sub_82179778` pushes each as a
// 2D sprite straight into the command stream (`sub_821DE2E8`), from a per-player record at
// `*(*(GUI+32)+72)` (+64 for player two): +0 active, +4/+8 the point projected to the guest's 4:3
// screen, +12 lock progress, +16 RGBA, +32 mode (0 free, 1 and 2 locked), +52 the intro counter.
// Each petal is stated at its post (hud_sprites_stated.cpp); the host reads none of the record.
//
// The aim point is a WORLD anchor, which the setter hands its projection `sub_8287EAF0` in v1
// (`lvx128 v1,r29,r10` with r10 = 0x90, then `bl sub_8287EAF0`: TU1 0x8287C720 / 0x8287C728, disc
// 0x827B9578 / 0x827B9580; r29 the object). The guest believes it is 4:3, so its projection is not
// ours; the host projects the anchor with Godot's own camera. The setter `sub_8287C658(object,
// active)` is the one statement of which object a player aims with, so it posts `@Reticule` —
// player, object, active — when that pair changes; the point it projects is posted as
// `@Reticule.Point` — player, object, x, y, z — when it changes. Our own mouse look, which moves
// the point after the guest's aim update (mouse_look.cpp), states the point it wrote the same way.
//
// The player is the setter's own answer, taken where it stores the record's active byte, past every
// early-out: `bl sub_824CFCB8` (object, hero one's model) leaves r9 = 1 when the object is hero one's
// (`clrlwi r9,r3,24` TU1 0x8287C6D0 / disc 0x827B9528), which picks player one's record
// `*(*(GUI+0x20)+0x48)` (0x8287C6E4 / 0x827B953C) or player two's at +0x40 (0x8287C6F0 / 0x827B9548);
// then `stb r30,0(r31)` (0x8287C6F8 / 0x827B9550) with r29 the object, r30 the active flag, r31 the record.

#include <atomic>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <string>

#include "vfs_hooks_private.h"
#include "core/gui_native_calls.h"

namespace {

bool Plausible(uint32_t at) { return at >= 0x10000u && at < 0xC0000000u; }

struct Stated {
    uint32_t object = 0;
    bool active = false;
};

/// Per player: what the setter last stored. It runs every frame while a player aims. Guest thread only.
Stated g_stated[2];

/// Per player: the record the setter last chose; read by the HUD's draw (hud_sprites_stated.cpp).
std::atomic<uint32_t> g_record[2];

/// The player whose record the setter last chose for `object`; -1 for neither.
int PlayerOfObject(uint32_t object) {
    return g_stated[0].object == object ? 0 : g_stated[1].object == object ? 1 : -1;
}

void State(int player, uint32_t object, bool active) {
    refii::vfs::GuiNativeCall call;
    call.name = "@Reticule";

    char text[9];
    refii::vfs::GuiNativeArgument slot;
    slot.kind = refii::vfs::GuiNativeArgument::Kind::kString;
    slot.text = player == 0 ? "0" : "1";
    call.arguments.push_back(std::move(slot));

    refii::vfs::GuiNativeArgument address;
    address.kind = refii::vfs::GuiNativeArgument::Kind::kString;
    std::snprintf(text, sizeof text, "%08X", object);
    address.text = text;
    call.arguments.push_back(std::move(address));

    refii::vfs::GuiNativeArgument on;
    on.kind = refii::vfs::GuiNativeArgument::Kind::kString;
    on.text = active ? "1" : "0";
    call.arguments.push_back(std::move(on));

    refii::vfs::PostGuiNativeCall(std::move(call));
}

/// Per record: the point last posted, as float bits.
uint32_t g_point[2][4] = {};

void StatePoint(uint32_t object, const float* xyz) {
    const int player = PlayerOfObject(object);
    if (player < 0) return;
    uint32_t bits[4] = {object, 0u, 0u, 0u};
    std::memcpy(bits + 1, xyz, sizeof(float) * 3u);
    if (std::memcmp(bits, g_point[player], sizeof bits) == 0) return;
    std::memcpy(g_point[player], bits, sizeof bits);

    refii::vfs::GuiNativeCall call;
    call.name = "@Reticule.Point";
    char text[32];
    const auto add = [&call](const char* value) {
        refii::vfs::GuiNativeArgument argument;
        argument.kind = refii::vfs::GuiNativeArgument::Kind::kString;
        argument.text = value;
        call.arguments.push_back(std::move(argument));
    };
    add(player == 0 ? "0" : "1");
    std::snprintf(text, sizeof text, "%08X", object);
    add(text);
    for (int i = 0; i < 3; ++i) {
        std::snprintf(text, sizeof text, "%.9g", static_cast<double>(xyz[i]));
        add(text);
    }
    refii::vfs::PostGuiNativeCall(std::move(call));
}

}  // namespace

namespace refii::vfs {

/// Our mouse look moved `object`'s aim point to `xyz` (mouse_look.cpp); it is stated as the setter's.
void StateReticulePoint(uint8_t* base, uint32_t object, const float* xyz) {
    if (base != nullptr && Plausible(object)) StatePoint(object, xyz);
}

/// The player whose reticule record `record` is, as the setter last chose it; -1 for neither.
int ReticuleRecordPlayer(uint32_t record) {
    if (record == 0u) return -1;
    return g_record[0].load(std::memory_order_relaxed) == record   ? 0
           : g_record[1].load(std::memory_order_relaxed) == record ? 1
                                                                   : -1;
}

}  // namespace refii::vfs

// The setter's projection, before `bl sub_8287EAF0`: r29 the object, v1 its aim point.
void RefiiReticuleAimPoint(PPCRegister& r29, PPCVRegister& v1) {
    const float xyz[3] = {v1.f32[3], v1.f32[2], v1.f32[1]};
    if (Plausible(r29.u32)) StatePoint(r29.u32, xyz);
}

// The setter's record store `stb r30,0(r31)`: r9 = 1 for player one's record, r29 the object, r30 active,
// r31 the record.
void RefiiReticuleRecordChosen(PPCRegister& r9, PPCRegister& r29, PPCRegister& r30, PPCRegister& r31) {
    const int player = (r9.u32 & 0xFFu) != 0u ? 0 : 1;
    const uint32_t object = r29.u32;
    const bool active = (r30.u32 & 0xFFu) != 0u;
    g_record[player].store(r31.u32, std::memory_order_relaxed);
    if (g_stated[player].object == object && g_stated[player].active == active) return;

    g_stated[player].object = object;
    g_stated[player].active = active;
    State(player, object, active);
}
