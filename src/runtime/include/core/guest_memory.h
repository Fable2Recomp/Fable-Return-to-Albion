#pragma once

// refii — header-only big-endian guest memory primitives shared across payload hooks and
// host bridges without pulling host C++ symbols into generated payloads.

#include <cstdint>
#include <cstring>

namespace refii::guestmem {

inline constexpr bool PlausibleGuest(uint32_t address) {
  return address >= 0x10000u && address < 0xC0000000u;
}

inline constexpr bool PlausiblePhysicalGuest(uint32_t address) {
  return address >= 0x10000u && address < 0xE0000000u;
}

inline uint32_t ByteSwap32(uint32_t value) {
#if defined(_MSC_VER) && !defined(__clang__)
  return _byteswap_ulong(value);
#else
  return __builtin_bswap32(value);
#endif
}

inline uint16_t ByteSwap16(uint16_t value) {
#if defined(_MSC_VER) && !defined(__clang__)
  return _byteswap_ushort(value);
#else
  return __builtin_bswap16(value);
#endif
}

inline uint64_t ByteSwap64(uint64_t value) {
#if defined(_MSC_VER) && !defined(__clang__)
  return _byteswap_uint64(value);
#else
  return __builtin_bswap64(value);
#endif
}

inline uint32_t LoadGuestU32(const uint8_t* base, uint32_t address) {
  if (base == nullptr || !PlausibleGuest(address)) {
    return 0u;
  }
  uint32_t raw = 0u;
  std::memcpy(&raw, base + address, sizeof(raw));
  return ByteSwap32(raw);
}

inline uint32_t LoadGuestU32Physical(const uint8_t* base, uint32_t address) {
  if (base == nullptr || !PlausiblePhysicalGuest(address)) {
    return 0u;
  }
  uint32_t raw = 0u;
  std::memcpy(&raw, base + address, sizeof(raw));
  return ByteSwap32(raw);
}

inline uint16_t LoadGuestU16(const uint8_t* base, uint32_t address) {
  if (base == nullptr || !PlausibleGuest(address)) {
    return 0u;
  }
  uint16_t raw = 0u;
  std::memcpy(&raw, base + address, sizeof(raw));
  return ByteSwap16(raw);
}

inline uint8_t LoadGuestU8(const uint8_t* base, uint32_t address) {
  return (base != nullptr && PlausibleGuest(address)) ? base[address] : 0u;
}

inline float LoadGuestF32(const uint8_t* base, uint32_t address) {
  const uint32_t bits = LoadGuestU32(base, address);
  float value = 0.0f;
  std::memcpy(&value, &bits, sizeof(value));
  return value;
}

inline double LoadGuestF64(const uint8_t* base, uint32_t address) {
  if (base == nullptr || !PlausibleGuest(address)) {
    return 0.0;
  }
  uint64_t raw = 0u;
  std::memcpy(&raw, base + address, sizeof(raw));
  const uint64_t swapped = ByteSwap64(raw);
  double value = 0.0;
  std::memcpy(&value, &swapped, sizeof(value));
  return value;
}

inline void StoreGuestU32(uint8_t* base, uint32_t address, uint32_t value) {
  if (base == nullptr || !PlausibleGuest(address)) {
    return;
  }
  const uint32_t be = ByteSwap32(value);
  std::memcpy(base + address, &be, sizeof(be));
}

inline void StoreGuestF32(uint8_t* base, uint32_t address, float value) {
  uint32_t raw = 0u;
  std::memcpy(&raw, &value, sizeof(raw));
  StoreGuestU32(base, address, raw);
}

}  // namespace refii::guestmem
