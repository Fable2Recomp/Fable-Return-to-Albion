// refii - whether Fable 3's guest poses an entity's rig this tick, as the guest decides it.
//
// The animation manager's step (component 23, sub_8220DCD0) poses a rig only when
// disc sub_82205E00 says so (`bl disc sub_82205E00` disc 0x8220E75C); otherwise the pose is HELD while the clips
// keep running. Every term of that gate is a field the guest keeps, read here as it reads them
// (all Fable 3 IDB, base named per line):
//
//   byte_83597017, byte_83597016           pose everything (disc 0x82205E18, disc 0x82205F48)
//   entity+0x94 byte, bits 0x40/0x20/0x10   all three set, or the rig is posed (disc 0x82205E30..E68)
//   entity+0x28 qword, low word bit 3       the entity has component 3, else never (disc 0x82205E6C..E90)
//   comp3 = component 3 (CECGraphicAppearance; its +4 is the entity)
//   comp3+0x24 float                        the draw distance the terms below are measured to
//   comp3+0xEA byte                         SetAsAlwaysInView (setter disc sub_82575FE0, registered
//                                           under that name at 0x826B52E8)
//   comp3+0xEB byte                         the pose pass's own force (writer sub_8235B698)
//   the heroes                              entity == **(EM+0x80) or **(EM+0x88), EM =
//                                           *(*(*(entity+8)+4)+4) (sub_82209238 -> sub_822091D8)
//   disc sub_82209A28(comp3, distance)           within = comp3+0x6C < distance² (disc 0x82209A54..A64);
//                                           with byte_832DF54D and a render proxy at comp3+0x18:
//                                           frames since the proxy was last drawn (proxy+8 against
//                                           the world frame, below) > 30 -> no; < 4 and within ->
//                                           yes (disc 0x82209AA8..disc 0x82209AD8); then comp3+0xEE and
//                                           within (disc 0x82209AE0..disc 0x82209B00)
//   sub_82209398(comp3, distance)           the second view, when one stands (sub_82209460:
//                                           *(*(0x835979F8)+0x10) +0x1C && +0x1E, or +0x58):
//                                           comp3+0xEF and comp3+0x70 < distance²
//
// comp3+0x6C/+0xEE (and +0x70/+0xEF) are the guest's own last view test, refreshed once per world
// frame by sub_82209070 (`stb r3,0xEE(r31)` 0x822091BC: the entity's bounding sphere against the
// camera's half-space, sub_82560338 -> sub_821F9AE0). The world frame is the one the gate reads:
// `*(*(*(game+0xC)+4)+0x80)` (MainGameComponent vtable slot 4 sub_822194C8 = `*(*(component+0xC)
// +0xC)`; game = the presented game, presented_world.h).
//
// WHY THE SHELL ASKS. A cutscene actor that is not a character (the castle intro's curtains and
// duvet, `Character = 0` in animatedcutscenes.gdb) is moved to the cutscene's origin and its clip
// carries the cloth metres away from there; the shell's own approximation of this gate tested the
// entity's ORIGIN against its frustum and held the curtains' pose for the whole shot.

#include <cstdint>

#include "host_abi.h"
#include "host_core.h"
#include "pose_gate_eval.h"

extern "C" {

/// disc sub_82205E00 for `entity`: 1 when the guest poses its rig this tick, 0 when it holds the pose,
/// 2 when there is no world or no entity to ask about.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetEntityPoseGate(uint32_t entity) {
    rex::memory::Memory* memory = refii::hostcore::SafeKernelMemory();
    const uint8_t* base = memory == nullptr ? nullptr : memory->virtual_membase();
    return refii::fable3::pose_gate::EvalPoseGate(base, entity);
}

/// The sphere the shell's own view test uses when a title states no pose gate (Fable 2:
/// RefiiHostGetEntityViewSphere there). Fable 3 always states its gate when it has an entity to
/// ask about, so the shell never reaches that test here: 0, none.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetEntityViewSphere(uint32_t, float*) {
    return 0u;
}

}  // extern "C"
