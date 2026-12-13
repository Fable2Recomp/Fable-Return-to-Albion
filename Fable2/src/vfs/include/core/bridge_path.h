#pragma once

#include <cstddef>
#include <filesystem>
#include <string>
#include <string_view>

namespace refii::vfs {

// The bridge returns UTF-8 bytes. The Android payload builds with -fno-char8_t.
inline std::filesystem::path BridgeRoot(std::size_t (*read)(char*, std::size_t)) {
  const std::size_t size = read(nullptr, 0);
  if (size == 0) return {};

  std::string bytes(size, '\0');
  read(bytes.data(), size + 1);
#if defined(__cpp_char8_t)
  return std::filesystem::path(
      std::u8string_view(reinterpret_cast<const char8_t*>(bytes.data()), bytes.size()));
#elif defined(_WIN32)
  return std::filesystem::u8path(bytes);
#else
  return std::filesystem::path(bytes);
#endif
}

}  // namespace refii::vfs
