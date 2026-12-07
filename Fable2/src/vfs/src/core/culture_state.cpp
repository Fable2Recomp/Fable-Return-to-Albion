// refii — the installed languages' locale codes by table index, as the XLip code getter filled each
// row (Fable2/src/vfs/src/hooks/language_current_stated.cpp writes on the guest thread; the host
// bridge's RefiiHostGetCurrentCulture reads on Godot's with the index stated under key 57).

#include <cstdint>
#include <cstring>
#include <mutex>

#include "core/payload_bridge_fable2.h"

namespace refii::vfs {
namespace {

constexpr uint32_t kLanguages = 64u;
constexpr uint32_t kCodeCapacity = 16u;

std::mutex g_lock;
char g_codes[kLanguages][kCodeCapacity + 1] = {};

}  // namespace

/// The locale code the getter wrote for row `index`; 0 when none was stated.
uint32_t StatedCultureCode(uint32_t index, char* out, uint32_t capacity) {
    if (out == nullptr || capacity == 0u || index >= kLanguages) {
        return 0u;
    }
    std::lock_guard<std::mutex> guard(g_lock);
    const uint32_t length = static_cast<uint32_t>(std::strlen(g_codes[index]));
    if (length == 0u || length + 1u > capacity) {
        return 0u;
    }
    std::memcpy(out, g_codes[index], length + 1u);
    return length;
}

}  // namespace refii::vfs

/// A plain culture name only (letters, digits, '-'), terminated within 16 characters; anything else
/// clears the row.
extern "C" void refii_bridge_culture_code_stated(uint32_t index, const char* code) {
    if (index >= refii::vfs::kLanguages || code == nullptr) {
        return;
    }
    char copy[refii::vfs::kCodeCapacity + 1] = {};
    for (uint32_t i = 0u; i < refii::vfs::kCodeCapacity; ++i) {
        const char c = code[i];
        if (c == '\0') {
            break;
        }
        const bool plain = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-';
        if (!plain || i + 1u == refii::vfs::kCodeCapacity) {
            copy[0] = '\0';
            break;
        }
        copy[i] = c;
    }
    std::lock_guard<std::mutex> guard(refii::vfs::g_lock);
    std::memcpy(refii::vfs::g_codes[index], copy, sizeof(copy));
}
