// THE FRONT-END GUI'S PRELOAD, ENTER AND UPDATE, TRIMMED (Fable 2). Godot draws the front end; the guest's own
// preload (TU1 `sub_82378500` / disc `sub_82378FA0`), Enter (`lhFrontEnd_Enter`, TU1 0x82378618 / disc
// 0x823790B8) and Update (`lhFrontEnd_Update`, TU1 0x82379170 / disc 0x82379C10) run forwarded, and these jumps
// step over what only made pixels. The three bodies are the same instructions on both builds, the disc's at
// +0xAA0. Kept by construction: the input handler's registration, the screens'
// bind / activate and park gates, the backdrop load and its bind (`lhFrontEnd_BindScrollingElement`, which
// Godot's backdrop follows), the music, the last profile's gamma and volumes, the save-naming flag
// `byte_83319641` and the save limit (RefiiFrontEndSaveLimit), the GUI clocks, the particle-system update
// under GUI+0xCC (`sub_83234C38` / `sub_8322E3C0`, simulation) and the active screen's Update.
#include <cstdint>

#include "vfs_hooks_private.h"

// Enter, the preview scene's stage lights (`lwz r3,8(r28)` 0x8237862C; `bl
// lhGui_PreviewScene_CreateSceneObjects` 0x82378630 / disc 0x823790D0): four render creates into the scene's
// +0x68, +0x60, +0x64 and its +0x54 list (`stw r3,0x68(r30)` 0x826D5E94, +0x60 0x826D5F94, +0x64 0x826D608C).
// Godot's figure stage lights its own figures. The scene keeps the constructor's -1 handles and empty list
// (`li r11,-1`; `stw r11,0x60/0x64/0x68(r3)` 0x826DA6C8.. / disc 0x8241AB38..), which its destructor tests
// (`cmpwi r11,-1`) before any release. The next call, LoadTunableVectorGlobals, sets r3 itself.
void RefiiFrontEndEnterSkipPreviewScene() {}

// Enter, the two streamed textures (fe_f2logo, the A button) into GUI+0x104 / +0x10C and the ten FX
// textures pushed onto GUI+0xF8: `li r3,0xC` 0x82378778 .. `blt` 0x82378A54, to `lwz r11,0xC8(r28)`
// 0x82378A58 (disc 0x82379218 → 0x823794F8). The range's `li r27,0` (0x8237878C / 0x8237922C) is the zero
// Enter later stores into the save-naming flag (`mr r11,r27` 0x82378CFC; `stb r11,byte_83319641`
// 0x82378D14) and its stack words (0x82378B68, 0x82378C5C..0x82378CF0), so it is made here.
void RefiiFrontEndEnterSkipTextures(PPCRegister& r27) { r27.u64 = 0u; }

// Enter, the element texture prestream of the backdrop (GUI+0xEC), title (+0xD4) and menu (+0xE0)
// presentations, three `bl sub_826D6590` (0x82378AB0, 0x82378ADC, 0x82378B08): `lwz r3,0(r31)` 0x82378A8C
// to `lis r11,aMusicMenu@ha` 0x82378B0C (disc 0x8237952C → 0x823795AC).
void RefiiFrontEndEnterSkipPrestream() {}

// Enter, the clear / viewport render command into GUI+0x118 (`bl lhRenderCommandStream_PostCreateCommand`
// 0x82378DA4): after the save limit's store, `addi r10,r1,..` 0x82378D40 to `mr r3,r28` 0x82378DAC (disc
// 0x823797E0 → 0x8237984C). GUI+0x118 keeps the constructor's -1, which Update and Exit test.
void RefiiFrontEndEnterSkipClearCommand() {}

// Enter, the release of the two texture descriptors the first jump never built (r16 / r18): after
// `bl lhFrontEnd_BindScrollingElement`, `lis r10,off_820A6A70@ha` 0x82378DB4 to the epilogue `addi
// r1,r1,0x1D0` 0x82378E60 (disc 0x82379854 → 0x82379900).
void RefiiFrontEndEnterSkipTail() {}

// Update, the backdrop elements' render-handle release (`bl sub_826D63A0` 0x82379190), the
// render-handle flush (`bl sub_821900E0` 0x82379198) and the wait for the two textures (`lwz
// r11,0x104(r31)` 0x8237919C .. `beq` 0x823791B8 — with the textures never made it would return every
// frame): `lwz r3,0xC8(r31)` 0x82379184 to `lbz r11,0x114(r31)` 0x823791BC (disc 0x82379C24 →
// 0x82379C5C). KEPT: the first-frame block, GUI+0x114 (1 from the constructor, `stb r29,0x114(r31)`
// 0x823783A0 after `li r29,1` 0x8237833C) → `lhGuiElement_GoToSlideAndRestart(root of *(GUI+0xB4)+0x14,
// 1)` 0x82379214 / disc 0x82379CB4: the title's legal sequence, the statement Godot's title book plays
// (its CAN_PRESS_A / END_LEGAL windows close on that slide's clock). GUI+0x118 is -1 (the Enter skip
// above), so the block's clear-command push is stepped over by the guest's own `beq` 0x823791D0.
void RefiiFrontEndUpdateSkipGate() {}

// Update, the camera and field of view pushed into the front end's render view (`bl sub_832342B0`,
// `bl sub_8219CF58`, `bl sub_832318C8`): `lis r11,dword_8335EC18@ha` 0x823792E0 to `lbz r11,0xCC(r31)`
// 0x82379384 (disc 0x82379D80 → 0x82379E24).
void RefiiFrontEndUpdateSkipCamera() {}

// Update, after the active screen's Update (`bctrl` 0x823793B4): the Gameface scene reset / render
// (vf+44 / vf+48), the in-game camera push `sub_8219CE50` and the Lua event pull (Lua is cut):
// `lwz r3,0x10(r31)` 0x823793B8 to the epilogue `addi r1,r1,0xA0` 0x8237947C (disc 0x82379E58 →
// 0x82379F1C).
void RefiiFrontEndUpdateSkipTail() {}

// Preload, the title's and the main menu's presentation particles: `lwz r3,0(r30)` .. `bl sub_826E3F30`
// (GetRootElement, then the "ParticleEffect" element walk that pushes a descriptor per element onto the
// screen's +28 list), 0x82378540 to `lwz r10,0xB4(r31)` 0x82378554 and 0x8237859C to `lwz r10,0xB8(r31)`
// 0x823785B0 (disc `bl sub_826CAFA8`: 0x82378FE0 -> 0x82378FF4, 0x8237903C -> 0x82379050). The title's Bind
// drops the same call on a rebuilt GUI, so both entries leave the list empty. r3 and r4 are set again before
// the next use (`lwz r3,0x14(r10)`, `li r4,1`).
void RefiiFrontEndPreloadSkipTitleParticles() {}
void RefiiFrontEndPreloadSkipMenuParticles() {}
