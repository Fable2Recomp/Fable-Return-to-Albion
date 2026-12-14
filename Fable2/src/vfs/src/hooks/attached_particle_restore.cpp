#include "vfs_hooks_private.h"

#include <cstdint>
#include <vector>

#include "core/guest_state.h"
#include "hooks/ppc_externs.h"
#include "core/guest_build.h"

// SAVED PARTICLE CHILDREN ARE NOT RESTORED; THEIR OWNERS MAKE NEW ONES.
//
// A particle entity attached to a saving parent inherits game-saving: the attach `sub_825EBBC8`
// runs `sub_825EA450`, which sets the child's `+144 |= 1` when the parent saves. So the hero's
// Morph particles — the good halo, the impure flies, the shadow-bandit eyes — are saved as
// entities, and component 22's serialiser `sub_825EEAC8` writes each as an "AttachedEntity"
// {EntityUID, Dummy, DummyIndex}. On load the resolver `sub_825EEF58` (component 22 slot 11)
// re-attaches them by UID through `sub_825EC6A8` — never through the emitter's own attach
// `sub_8256A0F0` — while the Morph rebuild `sub_825F33C8` kills only its own list and makes a
// fresh set. Every save/load left the previous set alive: seventeen halos stacked on one hero,
// and red shadow-bandit eyes on a pure-good one long after PinkEye was cleared.
//
// The guest's own idiom for a transient particle is the ParticleAttacher's `+145 |= 0x40`
// (`sub_827661B0`, 0x8276640c), which keeps it out of the save; the Morph rebuild never sets
// it. Here every restored child that is a particle emitter (component 85) is withheld from the
// resolver and killed with the entity kill the Morph rebuild itself uses (`lhEntity_Destroy`).
//
// The child is the resolver's own lookup, taken where it returns on the pending-vector path (the
// one a save load fills: CECObjectAttachment_vf9 installs it at +0x24 first):
//   TU1 0x825EF0A4 `bl sub_82264488` / 0x825EF0A8 `mr r4,r3`, then 0x825EF0AC `cmplwi r4,0` /
//   0x825EF0B0 `beq` skips the record; disc 0x82511234 `bl sub_82264448` / 0x82511238.
// RefiiAttachRestoreChild runs at the `mr r4,r3`: a child it withholds is answered as not found,
// and the entry hook kills it once the resolver has returned.

namespace {

constexpr uint32_t kParticleEmitterComponent = 85u;
constexpr uint32_t kEntityFlags = 144u;
constexpr uint8_t kEntityAlive = 0x40u;

thread_local std::vector<uint32_t> t_withheld;

bool Plausible(uint32_t at) { return at >= 0x10000u && at < 0xC0000000u; }

bool HasComponent(uint8_t* base, uint32_t entity, uint32_t id) {
  const uint32_t word = refii::vfs::LoadGuestU32(base, entity + 36u + (4u * (id >> 5)));
  return ((word >> (id & 31u)) & 1u) != 0u;
}

}  // namespace

extern "C" uint8_t* RefiiGuestBase(void);

void RefiiAttachRestoreChild(PPCRegister& r3) {
  uint8_t* base = RefiiGuestBase();
  const uint32_t child = r3.u32;
  if (base == nullptr || !Plausible(child) ||
      (refii::vfs::LoadGuestU8(base, child + kEntityFlags) & kEntityAlive) == 0u ||
      !HasComponent(base, child, kParticleEmitterComponent)) {
    return;
  }
  t_withheld.push_back(child);
  r3.u64 = 0u;
}

REX_EXTERN(rex_lhObjectAttachment_ResolveLoaded) {
  refii::vfs::EnsureAlternateSignalStack();
  REX_FUNC_PROLOGUE();
  std::vector<uint32_t> outer;
  outer.swap(t_withheld);
  __imp__rex_lhObjectAttachment_ResolveLoaded(ctx, base);
  std::vector<uint32_t> withheld;
  withheld.swap(t_withheld);
  t_withheld.swap(outer);
  if (withheld.empty()) {
    return;
  }
  PPCFunc* kill = refii::vfs::FindGuestFunction(refii::guest::Address(0x8238D828u));
  if (kill == nullptr) {
    return;
  }
  const PPCContext saved = ctx;
  for (const uint32_t child : withheld) {
    ctx = saved;
    ctx.r1.u32 = (saved.r1.u32 - 0x40u) & ~0xFu;
    ctx.r3.u32 = child;
    ctx.ctr.u32 = refii::guest::Address(0x8238D828u);
    kill(ctx, base);
  }
  ctx = saved;
}
