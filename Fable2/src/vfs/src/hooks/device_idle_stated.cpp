// THE DEVICE'S OUTSTANDING INDIRECT BUFFERS, RETIRED AS THEY ARE QUEUED. `dev+0x2B00` counts indirect
// buffers a GPU has not yet retired. D3D_CDevice_QueueIndirectBuffer (TU1 0x822868C8 / disc 0x82286430,
// r3 the device, `mr r30,r3`) is its only incrementer — `stw r11,0x2B00(r30)` at 0x8228694C/0x8228697C
// (disc 0x822864B4/0x822864E4) — and nothing in the image decrements it; only the hang handler zeroes it
// (TU1 0x82BA7678 / disc 0x82BA0F08). Its readers are this function, which takes the deferred
// CRingAllocList path while it is non-zero (`lwz r11,0x2B00(r30); cmpwi; beq` 0x822868E8 / 0x82286450),
// and D3DDevice_BlockUntilIdle, which spins until it is zero (`lwz r11,0x2B00(r31); cmpwi; bne`
// 0x82BA27A4 / 0x82B9B9CC). With the no-GPU latch armed (`dev+0x2ABD` bit 2, src/payload
// d3d_no_gpu.cpp) there is no GPU to retire them, so each buffer is retired as its call returns, and a
// count queued before the latch was armed is retired when BlockUntilIdle (r3 the device, `mr r31,r3`)
// is entered.
#include <cstdint>

#include "vfs_hooks_private.h"
#include "core/guest_state.h"
#include "hooks/ppc_externs.h"

PPC_EXTERN_FUNC(__imp__rex_D3DDevice_QueueIndirectBuffer);
PPC_EXTERN_FUNC(__imp__rex_D3DDevice_BlockUntilIdle);

namespace {

constexpr uint32_t kOutstandingBuffers = 0x2B00u;
constexpr uint32_t kNoGpuByte = 0x2ABDu;
constexpr uint8_t kNoGpuBit = 0x02u;

void RetireOutstanding(uint8_t* base, uint32_t device) {
    if (device != 0u && (refii::vfs::LoadGuestU8(base, device + kNoGpuByte) & kNoGpuBit) != 0u) {
        refii::vfs::StoreGuestU32(base, device + kOutstandingBuffers, 0u);
    }
}

}  // namespace

REX_EXTERN(rex_D3DDevice_QueueIndirectBuffer) {
    REX_FUNC_PROLOGUE();
    const uint32_t device = ctx.r3.u32;
    __imp__rex_D3DDevice_QueueIndirectBuffer(ctx, base);
    RetireOutstanding(base, device);
}

REX_EXTERN(rex_D3DDevice_BlockUntilIdle) {
    REX_FUNC_PROLOGUE();
    RetireOutstanding(base, ctx.r3.u32);
    __imp__rex_D3DDevice_BlockUntilIdle(ctx, base);
}
