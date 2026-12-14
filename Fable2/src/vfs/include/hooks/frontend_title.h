// THE TITLE, PORTED (hooks/gui_screen_stub_frontend_title.cpp): its slots are stubs, Godot owns its modes
// (Engine_FrontEndTitleFlow) and pulls these levers at the points the guest's own handlers acted.
#pragma once

#include <cstdint>

#include <rex/ppc/context.h>

namespace refii::vfs {

/// What both front-end screens share (gui_screen_stub_frontend_title.cpp): whether the downloadable-content
/// set changed since boot (`r3` the value the caller held), the relaunch on it (`scratch` 12 bytes of guest
/// memory for the image name), and the marketplace a warning's X offers (TU1's offer id; 0 on the disc).
bool FrontEndContentChanged(PPCContext& ctx, uint8_t* base, uint32_t frame, uint32_t r3);
void FrontEndRelaunch(PPCContext& ctx, uint8_t* base, uint32_t frame, uint32_t scratch);
void FrontEndMarketplace(PPCContext& ctx, uint8_t* base, uint64_t offer);

/// The title's activate (vtable +28, TU1 `sub_826E30F0` / disc `sub_826C6380`) without its mode stores:
/// the downloadable-content probe and relaunch. Called by the activate's hook (frontend_stated.cpp).
void TitleActivate(PPCContext& ctx, uint8_t* base, uint32_t title);

/// `TitleReady` — the title's ready point (its CAN_PRESS_A): the front end's audio-bank loader.
bool DispatchTitleReady(PPCContext& ctx, uint8_t* base);

/// `TitleStart:<pad>` — the title's A: the pad becomes the session's. States `@FrontEnd.TitleStart`
/// (pad, 1 taken / 0 refused).
bool DispatchTitleStart(PPCContext& ctx, uint8_t* base, uint32_t pad);

/// `TitleHandover` — the title's start sequence ended (its END_STARTED, mode 11): sign-in, the profile's
/// settings applied, the main menu made active.
bool DispatchTitleHandover(PPCContext& ctx, uint8_t* base);

/// `TitleAttract` — the title stood idle: the game's attract movie is made. States `@FrontEnd.Attract 1`,
/// then `@FrontEnd.Attract 0` when the title's Update finds it done, skipped or gone.
bool DispatchTitleAttract(PPCContext& ctx, uint8_t* base);

/// `TitleAttractSkip` — A or Start during the attract: the movie's skip.
bool DispatchTitleAttractSkip(PPCContext& ctx, uint8_t* base);

}  // namespace refii::vfs
