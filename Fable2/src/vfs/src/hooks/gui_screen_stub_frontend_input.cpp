// THE FRONT END'S PAD ROUTE, CUT. The front-end GUI's input handler (GUI+176, vtable TU1 0x820D09E8 / disc
// 0x820CD060; built in the GUI's constructor, `stw r11,0xB0(r31)` 0x82378290 / 0x82378D30, registered by
// lhFrontEnd_Enter, `bl lhActionHandlerRegistry_AddHandler` 0x82378654 / 0x823790F4) turned each pad record
// into an action code for the active front-end screen, `*(*(*(app+8)+80)+188)` vf+12. Godot owns every
// front-end press: the title's and the main menu's +12 slots are stubs, and what they acted on are levers.
// Both of the handler's code slots are stubs, so no pad code reaches either screen. The handler stays
// registered.
#include "vfs_hooks_private.h"

// +24 TU1 0x826E39C0 / disc 0x826C5B88 (r3 the handler, r4 the pad record: +8 the button, +40 the pad, +44
// the kind): STUB. It stored the pad (`lwz r5,0x28(r29); stw r5,4(r31)` 0x826E39E8 / 0x826C5BB0), mapped a
// press (kind 13, `cmpwi cr6,r10,0xD` 0x826E39F4 / 0x826C5BBC) to 28..31 (D-pad), 7 (Start), 36..39
// (A B X Y) and a release (kind 15) to 32 / 33 / 75, passed the code to the active screen's +12 (`lwz
// r3,0xBC(r10)` .. `bctrl` 0x826E3AE8..0x826E3AF8 / 0x826C5CB0..0x826C5CC0), and for a stick record (kind 11
// or 12) latched the left stick past ±0.75 into 28..31 and its return into 32..35 through the same slot.
REX_EXTERN(rex_lhFrontEndInput_OnAction) {
  REX_FUNC_PROLOGUE();
}

// +28 TU1 0x826E38C0 / disc 0x826C5A88 (r3 the handler): STUB. It released each stick latch still set — 33,
// 32, 34, 35 for +9, +8, +10, +11 (`li r4,0x21` 0x826E38E8 / 0x826C5AB0 ..) — through the active screen's
// +12 and cleared it (`stb r29,9(r31)` 0x826E390C / 0x826C5AD4 ..). +24 above set them.
REX_EXTERN(rex_lhFrontEndInput_ReleaseSticks) {
  REX_FUNC_PROLOGUE();
}
