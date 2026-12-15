// PLAYER TWO'S DOG, STATED AT ITS ACTIVATION. The guest has no per-player dog: its one owner link is the master
// weak ref at dog component +300, written only by SetMaster (`sub_82814DD8` / disc `sub_8278ADB8`), and its two
// callers pass whichever hero our MasterFor picked, so it cannot state player two's dog. What names it is the
// instance name every create writes at entity+0x80 before activation (`sub_8238B860` 0x8238B8B8 / disc
// `sub_82391030` 0x82391088 for the Lua create and the joiner's replica; the GDB-name create `sub_8238BAC8`; the
// level loader `sub_8238BC18` 0x8238BC58). Every path then reaches lhEntity_Activate (TU1 0x8238BE08 / disc
// 0x823915D8), which calls each uninitialised component's vtable slot 11 (`lwz r10,0x2C(r11)` / `bctrl`
// 0x8238BE58 / 0x82391628). A joiner's replica made during the initial sync is activated when the sync completes
// (`sub_822C5398` `stb r11,0xEF(r23)` 0x822C5720, `bl lhEntity_Activate` 0x822C57A8; disc 0x822C5718 / 0x822C57A0).
// CECDog's slot 11 (CECDog_vf11, TU1 0x8280AB90 in vtable 0x820030E8 slot 0x82003114; disc 0x82780B58 in
// 0x82003108 slot 0x82003134; r3 the component, `*(comp+4)` the entity) records the dog when its name is player
// two's (RefiiCoopPartnerDogRole).
#include <cstdint>

#include "vfs_hooks_private.h"
#include "hooks/ppc_externs.h"

PPC_EXTERN_FUNC(__imp__rex_CECDog_Activate);

extern "C" int RefiiCoopPartnerDogRole(uint32_t dog);

REX_EXTERN(rex_CECDog_Activate) {
    REX_FUNC_PROLOGUE();
    const uint32_t component = ctx.r3.u32;
    __imp__rex_CECDog_Activate(ctx, base);
    const uint32_t dog = refii::vfs::LoadGuestU32(base, component + 4u);
    if (dog != 0u) {
        RefiiCoopPartnerDogRole(dog);
    }
}
