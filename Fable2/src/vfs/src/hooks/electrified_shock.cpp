#include <cstdint>

#include <rex/ppc.h>

extern "C" uint8_t* RefiiGuestBase(void);

// A shocked victim can die of its own shock while that shock is being updated. This is a Fable 2
// defect: the update then starts the victim's lightning a last time, and nothing ever ends it.
//
// CECElectrified's update (TU1 `sub_8294D0C0` / disc `sub_829765C8`, r31 the component) runs the
// damage tick, then the on/off phase:
//
//     82976704  mr   r3, r31
//     82976708  bl   sub_82976A20     ; the hit; a kill destroys the victim before it returns
//     8297670c  lfs  f0, 44(r31)      ; the phase timer, read without asking whether it did
//     ...
//     82976798  bl   sub_82976AF0     ; phase on: spawns FX_Lightning_Victim, weak ref at +128
//
// The kill reaches `rex_lhEntity_RemoveComponent`, which sets the component's removed byte (+8)
// and calls its OnRemove (slot 15, disc `sub_82976128`), and that ends the lightning. When the
// phase timer runs out in the same tick, the update starts a new one on the removed component. The
// destructor only releases the weak ref, so the bolt stays in the world until the level unloads.
//
// The hook stands at the `lfs`: a component removed by its own hit leaves through the update's
// epilogue (disc 0x82976A10), as one that is no longer active does at the top.
//
// The TU1 addresses are the disc ones less 0x29508: the module's start (0x82976358 / 0x8294CE50)
// and end (0x829781D0 / 0x8294ECC8) enclose the update and stand that far apart in both builds.

namespace {
constexpr uint32_t kComponentRemoved = 8u;
}  // namespace

bool RefiiElectrifiedDiedOfShock(PPCRegister& component) {
  const uint8_t* base = RefiiGuestBase();
  return base != nullptr && base[component.u32 + kComponentRemoved] != 0u;
}
