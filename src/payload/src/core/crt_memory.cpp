// refii — guest CRT copy/move/fill answered directly by host libc across the 0xE0000000 alias
// boundary, tail-first on overlapping upward moves so no source byte is overwritten before read.
// PowerPC ABI: r3 = destination, r4 = source or fill byte, r5 = byte length; r3 unchanged.

#include <algorithm>
#include <cstdint>
#include <cstring>

#include <rex/ppc.h>
#include <rex/system/xmemory.h>

namespace {

constexpr uint32_t kPhysicalAliasBase = 0xE0000000u;

inline uint8_t* GuestBytes(uint8_t* base, uint32_t address) {
  return rex::memory::GuestPtr<uint8_t*>(base, address);
}

inline uint32_t ContiguousSpan(uint32_t address, uint32_t length) {
  if (address < kPhysicalAliasBase && length > kPhysicalAliasBase - address) {
    return kPhysicalAliasBase - address;
  }
  return length;
}

void GuestMove(uint8_t* base, uint32_t destination, uint32_t source, uint32_t length) {
  if (destination > source && destination - source < length) {
    while (length != 0u) {
      const uint32_t at_destination = destination + length;
      const uint32_t at_source = source + length;
      uint32_t span = length;
      if (at_destination > kPhysicalAliasBase && destination < kPhysicalAliasBase) {
        span = std::min(span, at_destination - kPhysicalAliasBase);
      }
      if (at_source > kPhysicalAliasBase && source < kPhysicalAliasBase) {
        span = std::min(span, at_source - kPhysicalAliasBase);
      }
      length -= span;
      std::memmove(GuestBytes(base, destination + length), GuestBytes(base, source + length), span);
    }
    return;
  }
  while (length != 0u) {
    const uint32_t span = std::min(ContiguousSpan(destination, length), ContiguousSpan(source, length));
    std::memmove(GuestBytes(base, destination), GuestBytes(base, source), span);
    destination += span;
    source += span;
    length -= span;
  }
}

void GuestFill(uint8_t* base, uint32_t destination, int value, uint32_t length) {
  while (length != 0u) {
    const uint32_t span = ContiguousSpan(destination, length);
    std::memset(GuestBytes(base, destination), value, span);
    destination += span;
    length -= span;
  }
}

}  // namespace

REX_EXTERN(rex_memcpy) { GuestMove(base, ctx.r3.u32, ctx.r4.u32, ctx.r5.u32); }

REX_EXTERN(rex_memmove) { GuestMove(base, ctx.r3.u32, ctx.r4.u32, ctx.r5.u32); }

REX_EXTERN(rex_XMemCpy) { GuestMove(base, ctx.r3.u32, ctx.r4.u32, ctx.r5.u32); }

REX_EXTERN(rex_memset) { GuestFill(base, ctx.r3.u32, static_cast<int>(ctx.r4.u8), ctx.r5.u32); }
