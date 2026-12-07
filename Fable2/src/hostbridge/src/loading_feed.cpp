#include "fable2_bridge_internal.h"

using namespace refii::hostcore;
using namespace refii::fable2::bridge;

extern "C" {

/// THE LOADING SCREEN'S TEXT — the tip, the banner, the spinner — as the screen's own calls state
/// it (loading_screen_stated.cpp, core/loading_text_state.cpp). Fills SIX words: the tip's index,
/// the tip count, the tip's Babel tag key (the host localises it), the spinner's frame counter,
/// and the tips / banner switches; writes the level name then the overlay text as two
/// NUL-terminated UTF-8 strings. Returns 1 while a screen is stated.
REFII_HOST_ABI_EXPORT int RefiiHostGetLoadingScreenText(uint32_t* out, char* text, uint32_t capacity) {
    return refii_bridge_loading_text_read(out, text, capacity);
}

}  // extern "C"
