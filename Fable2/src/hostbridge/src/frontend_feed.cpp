#include "fable2_bridge_internal.h"

using namespace refii::hostcore;
using namespace refii::fable2::bridge;

extern "C" {

REFII_HOST_ABI_EXPORT uint64_t RefiiHostGetNewGameState(uint32_t* generation) {
    return refii::vfs::NewGameTransitionResult(generation);
}

/// The locale code of the language the guest runs in: the code the XLip getter wrote into the CURRENT
/// row of the installed-language table, the row the current index (stated-value key 57, index + 1)
/// names. Both are stated by the guest's own calls (Fable2/src/vfs/src/hooks/language_current_stated.cpp).
///
/// That code is what the guest switches by — `sub_82382C68` copies `96 * index + table` into the
/// settings block it hands XLip (`strcpy_s` at 0x82382CC8, then `sub_82BF6F18`) — so it names the
/// culture the guest's language roots (text, fonts, speechdoc) resolve under.
///
/// Writes a NUL-terminated ASCII code and returns its length; 0 while no language is current or its
/// code is not a plain culture name.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetCurrentCulture(char* out, uint32_t capacity) {
    if (out == nullptr || capacity == 0) {
        return 0;
    }
    out[0] = '\0';

    const uint32_t current = refii_bridge_stated_value_now(57u);
    if (current == 0u) {
        return 0;
    }
    return refii::vfs::StatedCultureCode(current - 1u, out, capacity);
}


/// Non-zero while the guest is IN its front end (title screen / main menu), stated value 18.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetFrontEndState(void) {
    return refii_bridge_stated_value_now(18u);
}

}  // extern "C"
