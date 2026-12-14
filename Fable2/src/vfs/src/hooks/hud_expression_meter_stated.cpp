// THE EXPRESSION AND JOB TIMING METER, STATED. The guest runs the meter object `M` and judges it;
// each of these is one of M's own methods, called with M in r3, and the fields the HUD draws are
// stated as that method left them (`@Hud.ExpressionMeter`), on change:
//
//   tick   `sub_822ACA60(M, dt)` (disc `sub_822AC848`): the HUD update's one call. Moves the pip
//          (`sub_822ACBF8(M + 12, dt)`), sets the colour band `+40`, runs a pending off.
//   arm    `sub_823D2120(M, isA, position, speed)` (disc `sub_824F1E60`): arms pip A or B.
//   judge  `sub_823D1D40(M, isA, hit)` (disc `sub_824F1A80`): disarms it with the result.
//   start  `sub_823D1A48(M, expression, …)` (disc `sub_824F1788`): an expression begins.
//   off    `sub_823D1458(M)` (disc `sub_824F1198`).
//
// Fields: +0 on, +4 mode (1 and 2 a pip, 3 a job's bar fill), +12 / +13 pip A / B armed,
// +14 latched, +16 position 0..100, +20 speed per second, +36 / +37 hit A / B, +38 live,
// +40 band.
#include <array>
#include <chrono>
#include <cstdint>
#include <mutex>
#include <string>

#include "vfs_hooks_private.h"
#include "core/gui_native_calls.h"
#include "core/payload_bridge_fable2.h"
#include "hooks/ppc_externs.h"

namespace {

constexpr int64_t kTickSyncHeartbeatMs = 500;

std::mutex g_lock;
std::array<uint32_t, 11> g_said{};
bool g_said_any = false;
int64_t g_last_post_ms = 0;

int64_t NowMs() {
    return std::chrono::duration_cast<std::chrono::milliseconds>(
               std::chrono::steady_clock::now().time_since_epoch())
        .count();
}

void StateMeter(uint8_t* base, uint32_t meter, bool from_tick) {
    if (meter < 0x10000u) return;
    const auto word = [&](uint32_t at) { return refii::vfs::LoadGuestU32(base, meter + at); };
    const std::array<uint32_t, 11> now{base[meter],      word(4u),         base[meter + 12u], base[meter + 13u],
                                       base[meter + 14u], word(16u),        word(20u),         base[meter + 36u],
                                       base[meter + 37u], base[meter + 38u], word(40u)};
    if (from_tick && (now[1] == 0u || now[4] == 0u)) {
        refii_bridge_clear_expression_meter_press_latch();
    }

    const int64_t now_ms = NowMs();
    {
        std::lock_guard<std::mutex> lock(g_lock);
        if (g_said_any) {
            if (now == g_said) return;
            if (from_tick) {
                bool non_pos_changed = false;
                for (size_t i = 0; i < now.size(); ++i) {
                    if (i != 5u && now[i] != g_said[i]) {
                        non_pos_changed = true;
                        break;
                    }
                }
                // Let the host clock integrate position smoothly between guest ticks;
                // only post on tick when lifecycle/speed/band changes or at the 2 Hz safety sync.
                if (!non_pos_changed && (now_ms - g_last_post_ms) < kTickSyncHeartbeatMs) {
                    return;
                }
            }
        }
        g_said = now;
        g_said_any = true;
        g_last_post_ms = now_ms;
    }

    refii::vfs::GuiNativeCall call;
    call.name = "@Hud.ExpressionMeter";
    for (size_t i = 0; i < now.size(); ++i) {
        refii::vfs::GuiNativeArgument argument;
        argument.kind = refii::vfs::GuiNativeArgument::Kind::kString;
        // Position and speed (5, 6) travel as their float bits.
        argument.text = std::to_string(now[i]);
        call.arguments.push_back(std::move(argument));
    }
    refii::vfs::PostGuiNativeCall(std::move(call));
}

}  // namespace

REX_EXTERN(rex_lhHudExpressionMeter_Tick) {
    REX_FUNC_PROLOGUE();
    const uint32_t meter = ctx.r3.u32;
    __imp__rex_lhHudExpressionMeter_Tick(ctx, base);
    StateMeter(base, meter, true);
}

REX_EXTERN(rex_lhHudExpressionMeter_ArmPip) {
    REX_FUNC_PROLOGUE();
    const uint32_t meter = ctx.r3.u32;
    refii_bridge_clear_expression_meter_press_latch();
    __imp__rex_lhHudExpressionMeter_ArmPip(ctx, base);
    StateMeter(base, meter, false);
}

REX_EXTERN(rex_lhHudExpressionMeter_Judge) {
    REX_FUNC_PROLOGUE();
    const uint32_t meter = ctx.r3.u32;
    refii_bridge_clear_expression_meter_press_latch();
    __imp__rex_lhHudExpressionMeter_Judge(ctx, base);
    StateMeter(base, meter, false);
}

REX_EXTERN(rex_lhHudExpressionMeter_Start) {
    REX_FUNC_PROLOGUE();
    const uint32_t meter = ctx.r3.u32;
    __imp__rex_lhHudExpressionMeter_Start(ctx, base);
    StateMeter(base, meter, false);
}

REX_EXTERN(rex_lhHudExpressionMeter_TurnOff) {
    REX_FUNC_PROLOGUE();
    const uint32_t meter = ctx.r3.u32;
    refii_bridge_clear_expression_meter_press_latch();
    __imp__rex_lhHudExpressionMeter_TurnOff(ctx, base);
    StateMeter(base, meter, false);
}
