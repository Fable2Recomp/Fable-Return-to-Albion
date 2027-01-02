// refii — the host bridge's component lookup (entity_component_read.h) against guest pages that
// are reserved but not committed, as a freed entity leaves them. Exits non-zero on failure.

#include <windows.h>

#include <cstdint>
#include <cstdio>
#include <cstring>

#include "entity_component_read.h"

namespace {

constexpr uint32_t kSpan = 0x80000u;
constexpr uint32_t kPage = 0x1000u;
constexpr uint32_t kEntity = 0x20000u;
constexpr uint32_t kPairs = 0x30000u;
constexpr uint32_t kTable = 0x40000u;
constexpr uint32_t kFreed = 0x50000u;
constexpr uint32_t kComponent = 0x60000u;
constexpr uint32_t kId = 6u;

int failures = 0;

void Put32(uint8_t* base, uint32_t at, uint32_t value) {
  const uint32_t big = __builtin_bswap32(value);
  std::memcpy(base + at, &big, sizeof(big));
}

void Expect(const uint8_t* base, uint32_t entity, uint32_t wanted, const char* what) {
  const uint32_t found = refii::fable2::bridge::EntityComponent(base, entity, kId);
  if (found != wanted) {
    std::printf("FAIL %s: 0x%08X, expected 0x%08X\n", what, found, wanted);
    ++failures;
  }
}

}  // namespace

int main() {
  auto* base = static_cast<uint8_t*>(VirtualAlloc(nullptr, kSpan, MEM_RESERVE, PAGE_READWRITE));
  if (base == nullptr) {
    return 1;
  }
  for (const uint32_t page : {kEntity, kPairs, kTable}) {
    if (VirtualAlloc(base + page, kPage, MEM_COMMIT, PAGE_READWRITE) == nullptr) {
      return 1;
    }
  }

  Put32(base, kEntity + 0x24u, 1u << kId);
  Put32(base, kEntity + 0x48u, kPairs);
  Put32(base, kEntity + 0x4Cu, kPairs + 8u);
  Put32(base, kEntity + 0x8Cu, kTable);
  Put32(base, kPairs, kId);
  Put32(base, kPairs + 4u, kComponent);

  Expect(base, kEntity, kComponent, "a live entity");

  Put32(base, kEntity + 0x8Cu, kFreed);
  Expect(base, kEntity, kComponent, "the index table freed: the pairs are walked");

  Put32(base, kEntity + 0x48u, kFreed);
  Put32(base, kEntity + 0x4Cu, kFreed + 8u);
  Expect(base, kEntity, 0u, "the pairs freed");

  Expect(base, kFreed, 0u, "the entity freed");

  VirtualFree(base, 0, MEM_RELEASE);
  return failures == 0 ? 0 : 1;
}
