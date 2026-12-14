// THE SPELLS MENU'S OPEN FLAGS, AS THEIR WRITERS STATE THEM. The GUI owner holds one open byte per
// player, `+0x24` player one and `+0x25` player two (disc `+0x23` / `+0x24`), picked by the player's id
// `player+36` (`lwz r28,0x24(r30)` / `cmplwi cr6,r28,2`). They have exactly three writers per build:
//   ctor   `sub_8236D078` (disc `sub_82335218`): `stb r31,0x24(r23)` / `stb r31,0x25(r23)` with r31 = 0,
//          0x8236D0AC / 0x8236D0B0 (disc 0x8233524C / 0x82335250)
//   open   lhGuiManager_OpenSpellsMenu(owner, player) (TU1 0x8236F788 / disc 0x82337988): `li r11,1`, the
//          player's byte, 0x8236F814 / 0x8236F81C (disc 0x82337A14 / 0x82337A1C), then `li r3,1`
//          0x8236F950 (disc 0x82337B50); every refusal returns `li r3,0` 0x8236F95C (disc 0x82337B5C)
//   close  lhGuiManager_CloseSpellsMenu(owner, player) (TU1 0x8236F968 / disc 0x82337B68): `li r11,0`, the
//          player's byte, 0x8236F9B0 / 0x8236F9B8 (disc 0x82337BB0 / 0x82337BB8)
#include "hooks/spells_menu_stated.h"

#include <atomic>

#include "vfs_hooks_private.h"
#include "core/guest_state.h"
#include "hooks/ppc_externs.h"

PPC_EXTERN_FUNC(__imp__rex_lhGuiManager_Ctor);
PPC_EXTERN_FUNC(__imp__rex_lhGuiManager_OpenSpellsMenu);
PPC_EXTERN_FUNC(__imp__rex_lhGuiManager_CloseSpellsMenu);

namespace {

std::atomic<uint32_t> g_owner{0u};
std::atomic<uint32_t> g_open{0u};  // bit 0 player one, bit 1 player two

uint32_t Bit(uint32_t which) { return which == 2u ? 2u : 1u; }

}  // namespace

namespace refii::vfs {

bool StatedSpellsMenuOpen(uint32_t quick, uint32_t which) {
    return g_owner.load(std::memory_order_relaxed) == quick &&
           (g_open.load(std::memory_order_relaxed) & Bit(which)) != 0u;
}

}  // namespace refii::vfs

REX_EXTERN(rex_lhGuiManager_Ctor) {
    REX_FUNC_PROLOGUE();
    const uint32_t owner = ctx.r3.u32;
    __imp__rex_lhGuiManager_Ctor(ctx, base);
    g_owner.store(owner, std::memory_order_relaxed);
    g_open.store(0u, std::memory_order_relaxed);
}

REX_EXTERN(rex_lhGuiManager_OpenSpellsMenu) {
    REX_FUNC_PROLOGUE();
    const uint32_t owner = ctx.r3.u32;
    const uint32_t which = refii::vfs::LoadGuestU32(base, ctx.r4.u32 + 36u);
    __imp__rex_lhGuiManager_OpenSpellsMenu(ctx, base);
    if ((ctx.r3.u32 & 0xFFu) != 0u) {
        if (g_owner.exchange(owner, std::memory_order_relaxed) != owner) {
            g_open.store(0u, std::memory_order_relaxed);
        }
        g_open.fetch_or(Bit(which), std::memory_order_relaxed);
    }
}

REX_EXTERN(rex_lhGuiManager_CloseSpellsMenu) {
    REX_FUNC_PROLOGUE();
    const uint32_t owner = ctx.r3.u32;
    const uint32_t which = refii::vfs::LoadGuestU32(base, ctx.r4.u32 + 36u);
    __imp__rex_lhGuiManager_CloseSpellsMenu(ctx, base);
    if (g_owner.load(std::memory_order_relaxed) == owner) {
        g_open.fetch_and(~Bit(which), std::memory_order_relaxed);
    }
}
