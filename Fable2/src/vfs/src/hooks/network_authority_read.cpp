// THE AUTHORITY BYTE, AT ITS GETTER'S TWO READS. CECNetwork's HasAuthority `sub_82214AF8` / disc `sub_82214C28`
// (r3 the component) reads `+0x68` twice: on a host `lbz r10,0x68(r3)` 0x82214B40 (`beq` -> 1 when 0) and on a
// client `lbz r11,0x68(r3)` 0x82214B78 (`bne` -> 1 when set, else game+0x11C == 2); disc 0x82214C70 / 0x82214CA8.
// RefiiNetworkAuthorityRead sits on each read's `cmplwi` (0x82214B44 / 0x82214B7C, disc 0x82214C74 / 0x82214CAC)
// and answers 0 for the component a NetworkAuthorityClearedScope names on this thread.
#include "hooks/network_authority_read.h"

#include <rex/ppc.h>

namespace {

thread_local uint32_t t_cleared = 0u;

}  // namespace

namespace refii::vfs {

NetworkAuthorityClearedScope::NetworkAuthorityClearedScope(uint32_t network) : previous_(t_cleared) {
    t_cleared = network;
}

NetworkAuthorityClearedScope::~NetworkAuthorityClearedScope() { t_cleared = previous_; }

}  // namespace refii::vfs

void RefiiNetworkAuthorityRead(PPCRegister& r3, PPCRegister& value) {
    if (t_cleared != 0u && r3.u32 == t_cleared) {
        value.u64 = 0u;
    }
}
