// THE FRONT END'S WARNINGS, STATED (hooks/frontend_warning.cpp). A ported front-end slot that would
// have opened the front end's `dialog` page states the warning instead: its texts, whether it can be
// cancelled and whether it offers the marketplace, and what follows each answer. Godot draws it and
// answers it with the `FrontEndWarningAnswer:<id>:<code>` lever; the raiser's continuation runs the
// guest's own calls for that answer. No guest dialog is opened and no UNFREEZE is posted, so a stated
// warning never reaches the guest's dialog consumer.
#pragma once

#include <cstdint>
#include <functional>
#include <string>

#include <rex/ppc/context.h>

namespace refii::vfs {

/// The screen a warning is raised over: the title's own `dialog` page, or the main menu's.
enum class FrontEndWarningOwner : uint32_t { kTitle = 1u, kMenu = 2u };

/// What Godot's front end does after an answer (its own modes): stay where it is, back to the list,
/// open the gender card, back onto the load fan, close the fan, or nothing (the guest leaves the
/// front end or the screen itself).
enum class FrontEndWarningNext : uint32_t { kStay, kList, kCard, kFan, kFanClosed, kGuest };

/// The answer codes, as the guest's own input slots took them: 36 accept, 37 cancel, 38 the
/// marketplace offer (X).
constexpr uint32_t kFrontEndWarningAccept = 36u;
constexpr uint32_t kFrontEndWarningCancel = 37u;
constexpr uint32_t kFrontEndWarningOffer = 38u;

struct FrontEndWarning {
  FrontEndWarningOwner owner = FrontEndWarningOwner::kTitle;
  std::string ok;    // the accept caption, as the guest's text lookup answered it
  std::string body;  // the message
  bool cancel = false;  // 37 answers it (`dialog.Group.cancel` set, r6 of OpenDialog)
  bool offer = false;   // 38 opens the marketplace (r7 of OpenDialog, `+56`)
  FrontEndWarningNext on_accept = FrontEndWarningNext::kStay;
  FrontEndWarningNext on_cancel = FrontEndWarningNext::kStay;
  /// The guest's own calls for an answer (36, 37 or 38), on the guest thread; may be empty.
  std::function<void(PPCContext&, uint8_t*, uint32_t)> answered;
};

/// States `warning` as `@FrontEnd.Warning` (id, owner, ok, body, cancel, offer, after accept, after
/// cancel) and keeps it until answered. Returns its id (from 1).
uint32_t RaiseFrontEndWarning(FrontEndWarning warning);

/// The answer Godot sent for warning `id`: runs its continuation for `code` and forgets it. A code the
/// warning does not take (37 without cancel, 38 without an offer) is refused and the warning stays.
/// False only when no such warning is raised.
bool AnswerFrontEndWarning(PPCContext& ctx, uint8_t* base, uint32_t id, uint32_t code);

/// Whether a warning raised over the main menu is still unanswered (the guest's own "a dialog is up",
/// `+57`).
bool FrontEndMenuWarningRaised();

/// Every raised warning is forgotten, unanswered — the front-end GUI that raised them is gone.
void ForgetFrontEndWarnings();

/// The guest's own localised text for a text key (`sub_8230E0E8` TU1 / `sub_82301D40` disc, as the
/// title's opener asks for "GUI_OK" at 0x826E3688 / 0x826C68FC), in UTF-8.
std::string FrontEndText(PPCContext& ctx, uint8_t* base, const char* key);

/// A wide display string (an LHString handle: `rep = *handle`, `*rep` the UTF-16 units, `rep+4` their
/// count) in UTF-8, whole.
std::string FrontEndWideText(uint8_t* base, uint32_t handle);

/// The word Godot reads for a `FrontEndWarningNext`.
const char* FrontEndWarningNextName(FrontEndWarningNext next);

}  // namespace refii::vfs
