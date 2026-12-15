// A network component's authority byte, answered 0 for one guest call (hooks/network_authority_read.cpp).
#pragma once

#include <cstdint>

namespace refii::vfs {

/// While alive, the authority getter reads `network`'s byte (`+0x68`) as 0 on this thread.
class NetworkAuthorityClearedScope {
public:
    explicit NetworkAuthorityClearedScope(uint32_t network);
    ~NetworkAuthorityClearedScope();
    NetworkAuthorityClearedScope(const NetworkAuthorityClearedScope&) = delete;
    NetworkAuthorityClearedScope& operator=(const NetworkAuthorityClearedScope&) = delete;

private:
    uint32_t previous_;
};

}  // namespace refii::vfs
