// THE RENDER TWINS' WORLD MATRICES, AS THE GUEST WRITES THEM (core/twin_matrix_state.h).
//
// The FX-mesh and decal-owner twins are the CPrimitiveInstanceAnimatedMesh family (base ctor TU1 sub_82AA2658,
// vtable 0x820F7FC0; disc sub_82A98110, 0x820F6B88). Their world matrix at +0x150 is written by three functions,
// each storing three transposed columns — `stvx128` to +0x150, +0x160, +0x170 (`addi r4,rT,0x150`, strides
// `li 0x10` / `li 0x20`) — then `bl` the inverse (TU1 sub_8220B560 / disc sub_8220B698) and storing +0x180:
//   W1 the render message's transform (msgs 1/2/3/6, VMAM msg 9), TU1 sub_8220B6A8 / disc sub_8220B7E0, twin r31
//      (`mr r31,r3` 0x8220B6B4 / 0x8220B7EC; stores 0x8220B708..0x8220B710 / 0x8220B840..0x8220B848);
//   W2 the instance initialiser's create-time matrix, TU1 sub_82AA2F38 / disc sub_82A989F0, twin r30
//      (`mr r30,r3` 0x82AA2F50 / 0x82A98A08; stores 0x82AA3048..0x82AA3050 / 0x82A98B00..0x82A98B08);
//   W3 the blended matrix while the node blends, TU1 sub_822221B8 / disc sub_822222D8, twin r29
//      (`mr r29,r3` 0x822221C4 / 0x822222E4; stores 0x82222234..0x8222223C / 0x82222354..0x8222235C).
// Each is hooked after its inverse call (`addi r11,rT,0x180`), the twelve words in place, and states them; the
// family's base destructor (TU1 sub_82AA2810 / disc sub_82A982C8, `mr r31,r3`) forgets the twin. The twelve words are stated in
// their stored order: +0x150 + 16·i is row i, [Rx Ry Rz T] (the transpose of the D3D row-major 4x4).

#include <cstdint>
#include <cstring>

#include "core/twin_matrix_state.h"
#include "vfs_hooks_private.h"

extern "C" uint8_t* RefiiGuestBase(void);

namespace {

bool Plausible(uint32_t at) { return at >= 0x10000u && at < 0xC0000000u; }

void StateTwin(uint32_t twin) {
  uint8_t* base = RefiiGuestBase();
  if (base == nullptr || !Plausible(twin)) {
    return;
  }
  float rows[12];
  for (uint32_t i = 0; i < 12u; ++i) {
    const uint32_t bits = refii::vfs::LoadGuestU32(base, twin + 0x150u + 4u * i);
    std::memcpy(&rows[i], &bits, sizeof(float));
  }
  refii_bridge_twin_matrix_state(twin, rows);
}

}  // namespace

// W1, TU1 0x8220B718 / disc 0x8220B850: r31 the twin.
void RefiiTwinMatrixMessage(PPCRegister& r31) { StateTwin(r31.u32); }

// W2, TU1 0x82AA3058 / disc 0x82A98B10: r30 the twin.
void RefiiTwinMatrixCreated(PPCRegister& r30) { StateTwin(r30.u32); }

// W3, TU1 0x82222244 / disc 0x82222364: r29 the twin.
void RefiiTwinMatrixBlended(PPCRegister& r29) { StateTwin(r29.u32); }

// The base destructor after `mr r31,r3`, TU1 0x82AA2828 / disc 0x82A982E0: r31 the twin.
void RefiiTwinMatrixGone(PPCRegister& r31) { refii_bridge_twin_matrix_forget(r31.u32); }
