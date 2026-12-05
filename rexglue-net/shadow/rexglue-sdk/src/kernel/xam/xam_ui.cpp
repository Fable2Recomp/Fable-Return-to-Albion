/**
 ******************************************************************************
 * Xenia : Xbox 360 Emulator Research Project                                 *
 ******************************************************************************
 * Copyright 2022 Ben Vanik. All rights reserved.                             *
 * Released under the BSD license - see LICENSE in the root for more details. *
 ******************************************************************************
 *
 * @modified    Tom Clay, 2026 - Adapted for ReXGlue runtime
 */

#include <rex/logging.h>
#include <rex/runtime.h>
#include <rex/string.h>
#include <rex/system/flags.h>
#include <rex/system/kernel_state.h>

#include <algorithm>
#include <atomic>
#include <chrono>
#include <condition_variable>
#include <cstring>
#include <deque>
#include <memory>
#include <mutex>
#include <string>
#include <vector>

#include <imgui.h>

REXCVAR_DEFINE_BOOL(headless, false, "Kernel",
                    "Don't display any UI, using defaults for prompts as needed");
#include <achievement/achievement_runtime.h>
#include <rex/kernel/xam/private.h>
#include <rex/hook.h>
#include <rex/memory/utils.h>
#include <rex/types.h>
#include <rex/system/xio.h>
#include <rex/system/xthread.h>
#include <rex/system/xtypes.h>
#include <rex/thread.h>
#include <rex/ui/imgui_dialog.h>
#include <rex/ui/imgui_drawer.h>
#include <rex/ui/window.h>
#include <rex/ui/windowed_app_context.h>

namespace rex {
namespace kernel {
namespace xam {
using namespace rex::system;

// TODO(gibbed): This is all one giant WIP that seems to work better than the
// previous immediate synchronous completion of dialogs.
//
// The deferred execution of dialog handling is done in such a way that there is
// a pre-, peri- (completion), and post- callback steps.
//
// pre();
// result = completion();
// CompleteOverlapped(result);
// post();
//
// There are games that are batshit insane enough to wait for the X_OVERLAPPED
// to be completed (ie not X_ERROR_PENDING) before creating a listener to
// receive a notification, which is why we have distinct pre- and post- steps.
//
// We deliberately delay the XN_SYS_UI = false notification to give games time
// to create a listener (if they're insane enough do this).

extern std::atomic<int> xam_dialogs_shown_;

class XamDialog : public rex::ui::ImGuiDialog {
 public:
  void set_close_callback(std::function<void()> close_callback) {
    close_callback_ = close_callback;
  }

 protected:
  XamDialog(rex::ui::ImGuiDrawer* imgui_drawer) : rex::ui::ImGuiDialog(imgui_drawer) {}

  void OnClose() override {
    if (close_callback_) {
      close_callback_();
    }
  }

 private:
  std::function<void()> close_callback_ = nullptr;
};

template <typename T>
X_RESULT xeXamDispatchDialog(T* dialog, std::function<X_RESULT(T*)> close_callback,
                             uint32_t overlapped) {
  auto pre = []() {
    // Broadcast XN_SYS_UI = true
    REX_KERNEL_STATE()->BroadcastNotification(0x9, true);
  };
  auto run = [dialog, close_callback]() -> X_RESULT {
    X_RESULT result;
    dialog->set_close_callback(
        [&dialog, &result, &close_callback]() { result = close_callback(dialog); });
    rex::thread::Fence fence;
    rex::ui::WindowedAppContext* app_context = REX_KERNEL_STATE()->emulator()->app_context();
    if (app_context &&
        app_context->CallInUIThreadSynchronous([&dialog, &fence]() { dialog->Then(&fence); })) {
      ++xam_dialogs_shown_;
      fence.Wait();
      --xam_dialogs_shown_;
    } else {
      delete dialog;
    }
    // dialog should be deleted at this point!
    return result;
  };
  auto post = []() {
    rex::thread::Sleep(std::chrono::milliseconds(100));
    // Broadcast XN_SYS_UI = false
    REX_KERNEL_STATE()->BroadcastNotification(0x9, false);
  };
  if (!overlapped) {
    pre();
    auto result = run();
    post();
    return result;
  } else {
    REX_KERNEL_STATE()->CompleteOverlappedDeferred(run, overlapped, pre, post);
    return X_ERROR_IO_PENDING;
  }
}

template <typename T>
X_RESULT xeXamDispatchDialogEx(T* dialog,
                               std::function<X_RESULT(T*, uint32_t&, uint32_t&)> close_callback,
                               uint32_t overlapped) {
  auto pre = []() {
    // Broadcast XN_SYS_UI = true
    REX_KERNEL_STATE()->BroadcastNotification(0x9, true);
  };
  auto run = [dialog, close_callback](uint32_t& extended_error, uint32_t& length) -> X_RESULT {
    rex::ui::WindowedAppContext* app_context = REX_KERNEL_STATE()->emulator()->app_context();
    X_RESULT result;
    dialog->set_close_callback([&dialog, &result, &extended_error, &length, &close_callback]() {
      result = close_callback(dialog, extended_error, length);
    });
    rex::thread::Fence fence;
    if (app_context &&
        app_context->CallInUIThreadSynchronous([&dialog, &fence]() { dialog->Then(&fence); })) {
      ++xam_dialogs_shown_;
      fence.Wait();
      --xam_dialogs_shown_;
    } else {
      delete dialog;
    }
    // dialog should be deleted at this point!
    return result;
  };
  auto post = []() {
    rex::thread::Sleep(std::chrono::milliseconds(100));
    // Broadcast XN_SYS_UI = false
    REX_KERNEL_STATE()->BroadcastNotification(0x9, false);
  };
  if (!overlapped) {
    pre();
    uint32_t extended_error, length;
    auto result = run(extended_error, length);
    post();
    // TODO(gibbed): do something with extended_error/length?
    return result;
  } else {
    REX_KERNEL_STATE()->CompleteOverlappedDeferredEx(run, overlapped, pre, post);
    return X_ERROR_IO_PENDING;
  }
}

X_RESULT xeXamDispatchHeadless(std::function<X_RESULT()> run_callback, uint32_t overlapped) {
  auto pre = []() {
    REXKRNL_DEBUG("xeXamDispatchHeadless: Broadcasting XN_SYS_UI = true");
    // Broadcast XN_SYS_UI = true
    REX_KERNEL_STATE()->BroadcastNotification(0x9, true);
  };
  auto post = []() {
    rex::thread::Sleep(std::chrono::milliseconds(100));
    REXKRNL_DEBUG("xeXamDispatchHeadless: Broadcasting XN_SYS_UI = false");
    // Broadcast XN_SYS_UI = false
    REX_KERNEL_STATE()->BroadcastNotification(0x9, false);
  };
  if (!overlapped) {
    pre();
    auto result = run_callback();
    post();
    return result;
  } else {
    REX_KERNEL_STATE()->CompleteOverlappedDeferred(run_callback, overlapped, pre, post);
    return X_ERROR_IO_PENDING;
  }
}

X_RESULT xeXamDispatchHeadlessEx(std::function<X_RESULT(uint32_t&, uint32_t&)> run_callback,
                                 uint32_t overlapped) {
  auto pre = []() {
    // Broadcast XN_SYS_UI = true
    REX_KERNEL_STATE()->BroadcastNotification(0x9, true);
  };
  auto post = []() {
    rex::thread::Sleep(std::chrono::milliseconds(100));
    // Broadcast XN_SYS_UI = false
    REX_KERNEL_STATE()->BroadcastNotification(0x9, false);
  };
  if (!overlapped) {
    pre();
    uint32_t extended_error, length;
    auto result = run_callback(extended_error, length);
    post();
    // TODO(gibbed): do something with extended_error/length?
    return result;
  } else {
    REX_KERNEL_STATE()->CompleteOverlappedDeferredEx(run_callback, overlapped, pre, post);
    return X_ERROR_IO_PENDING;
  }
}

u32 XamIsUIActive_entry() {
  return xeXamIsUIActive();
}

class MessageBoxDialog : public XamDialog {
 public:
  MessageBoxDialog(rex::ui::ImGuiDrawer* imgui_drawer, std::string title, std::string description,
                   std::vector<std::string> buttons, uint32_t default_button)
      : XamDialog(imgui_drawer),
        title_(title),
        description_(description),
        buttons_(std::move(buttons)),
        default_button_(default_button),
        chosen_button_(default_button) {
    if (!title_.size()) {
      title_ = "Message Box";
    }
  }

  uint32_t chosen_button() const { return chosen_button_; }

  void OnDraw(ImGuiIO& io) override {
    bool first_draw = false;
    if (!has_opened_) {
      ImGui::OpenPopup(title_.c_str());
      has_opened_ = true;
      first_draw = true;
    }
    if (ImGui::BeginPopupModal(title_.c_str(), nullptr, ImGuiWindowFlags_AlwaysAutoResize)) {
      if (description_.size()) {
        ImGui::Text("%s", description_.c_str());
      }
      if (first_draw) {
        ImGui::SetKeyboardFocusHere();
      }
      for (size_t i = 0; i < buttons_.size(); ++i) {
        if (ImGui::Button(buttons_[i].c_str())) {
          chosen_button_ = static_cast<uint32_t>(i);
          ImGui::CloseCurrentPopup();
          Close();
        }
        ImGui::SameLine();
      }
      ImGui::Spacing();
      ImGui::Spacing();
      ImGui::EndPopup();
    } else {
      Close();
    }
  }

 private:
  bool has_opened_ = false;
  std::string title_;
  std::string description_;
  std::vector<std::string> buttons_;
  uint32_t default_button_ = 0;
  uint32_t chosen_button_ = 0;
};

// THE GUEST'S SYSTEM MESSAGE BOX IS THE HOST'S TO SHOW. Embedded (REX_EMBED_HEADLESS) there is no
// drawer, so the box is kept as the guest stated it — user, title, text, buttons, the focused
// button, the flags — for the host (`RefiiSystemMessageBoxFront`), which shows it and answers with
// a button's index (`RefiiSystemMessageBoxAnswer`). The answer completes the call as the guide's
// does: the index stored at `result`, the overlapped completed with success (ERROR_CANCELLED and
// `result` untouched for -1), XN_SYS_UI on at the call and off 100 ms after the answer.
//
// Callers wait on those two edges, not on the overlapped. Fable 3's sign-in warning (TU3
// sub_8236C588 / disc sub_82365898, keys GUI_SIGNIN_WARNING_TITLE / _BODY, buttons SIGNIN, CONTINUE,
// CANCEL, focus 0) spins on the sign-in manager's XN_SYS_UI byte: `cmplwi r3,0x3E5`, then
// `lbz r11,0x18(r25)` until set and until clear again (TU3 0x8236C90C..0x8236C950, disc
// 0x82365C1C..0x82365C64), and only then reads the button (disc `lwz r11,0x110+var_90(r1)`
// 0x82365C68): 1 CONTINUE joins the pad's player without a profile, 2 CANCEL drops the join, 0 SIGN
// IN (and an untouched -1) shows the sign-in UI again. NO AUTO-ANSWER: the focused button the
// headless pick took is SIGN IN there, and the sign-in UI signs no second user in here, so a second
// pad's START looped between the two for good.
namespace {

struct HostMessageBox {
  uint32_t id = 0;
  uint32_t user = 0;
  uint32_t flags = 0;
  uint32_t active = 0;
  std::string title;
  std::string text;
  std::vector<std::string> buttons;
  uint32_t result_ptr = 0;
  uint32_t overlapped = 0;
  bool answered = false;
  int32_t button = -1;
};

std::mutex g_host_box_mutex;
std::condition_variable g_host_box_answered;
std::deque<std::shared_ptr<HostMessageBox>> g_host_boxes;
uint32_t g_host_box_next = 1;

constexpr uint32_t kXnSysUi = 0x00000009;

}  // namespace

X_RESULT AskHostMessageBox(uint32_t user_index, std::string title, std::string text,
                           std::vector<std::string> buttons, uint32_t active_button,
                           uint32_t flags, uint32_t result_ptr, uint32_t overlapped) {
  auto box = std::make_shared<HostMessageBox>();
  box->user = user_index;
  box->flags = flags;
  box->active = active_button;
  box->title = std::move(title);
  box->text = std::move(text);
  box->buttons = std::move(buttons);
  box->result_ptr = result_ptr;
  box->overlapped = overlapped;

  // Pending before the host can see the box: its answer completes this overlapped.
  if (overlapped != 0) {
    auto* ptr = REX_KERNEL_MEMORY()->TranslateVirtual(overlapped);
    XOverlappedSetResult(ptr, X_ERROR_IO_PENDING);
    XOverlappedSetContext(ptr, XThread::GetCurrentThreadHandle());
  }
  REX_KERNEL_STATE()->BroadcastNotification(kXnSysUi, 1);

  {
    std::lock_guard<std::mutex> lock(g_host_box_mutex);
    box->id = g_host_box_next++;
    g_host_boxes.push_back(box);
  }
  REXKRNL_INFO(
      "XamShowMessageBoxUI(user {}, '{}', {} button(s), focus {}, flags {:08X}): asked of the host "
      "as box {}{}",
      user_index, box->title, box->buttons.size(), active_button, flags, box->id,
      overlapped != 0 ? "" : " (the caller waits)");

  if (overlapped != 0) {
    return X_ERROR_IO_PENDING;
  }

  std::unique_lock<std::mutex> lock(g_host_box_mutex);
  g_host_box_answered.wait(lock, [&box] { return box->answered; });
  const int32_t button = box->button;
  lock.unlock();
  rex::thread::Sleep(std::chrono::milliseconds(100));
  REX_KERNEL_STATE()->BroadcastNotification(kXnSysUi, 0);
  return button >= 0 ? X_ERROR_SUCCESS : X_ERROR_CANCELLED;
}

// https://www.se7ensins.com/forums/threads/working-xshowmessageboxui.844116/
u32 XamShowMessageBoxUI_entry(u32 user_index, mapped_wstring title_ptr, mapped_wstring text_ptr,
                              u32 button_count, mapped_u32 button_ptrs, u32 active_button,
                              u32 flags, mapped_u32 result_ptr, mapped_void overlapped) {
  REXKRNL_DEBUG(
      "XamShowMessageBoxUI({:08X}, {:08X}, {:08X}, {:08X}, {:08X}, {:08X}, {:08X}, {:08X}, {:08X})",
      uint32_t(user_index), title_ptr.guest_address(), text_ptr.guest_address(),
      uint32_t(button_count), button_ptrs.guest_address(), uint32_t(active_button), uint32_t(flags),
      result_ptr.guest_address(), overlapped.guest_address());
  std::string title;
  if (title_ptr) {
    title = rex::string::to_utf8(rex::memory::load_and_swap<std::u16string>(
        REX_KERNEL_MEMORY()->TranslateVirtual(title_ptr.guest_address())));
  } else {
    title = "";  // TODO(gibbed): default title based on flags?
  }
  std::string text_str = text_ptr
                             ? rex::string::to_utf8(rex::memory::load_and_swap<std::u16string>(
                                   REX_KERNEL_MEMORY()->TranslateVirtual(text_ptr.guest_address())))
                             : "";

  std::vector<std::string> buttons;
  for (uint32_t i = 0; i < button_count; ++i) {
    uint32_t button_ptr = button_ptrs[i];
    auto button = rex::memory::load_and_swap<std::u16string>(
        REX_KERNEL_MEMORY()->TranslateVirtual(button_ptr));
    buttons.push_back(rex::string::to_utf8(button));
  }

  X_RESULT result;
  if (REXCVAR_GET(headless)) {
    // Auto-pick the focused button.
    auto run = [result_ptr, active_button]() -> X_RESULT {
      *result_ptr = static_cast<uint32_t>(active_button);
      return X_ERROR_SUCCESS;
    };
    result = xeXamDispatchHeadless(run, overlapped.guest_address());
  } else {
    // TODO(benvanik): setup icon states.
    switch (flags & 0xF) {
      case 0:
        // config.pszMainIcon = nullptr;
        break;
      case 1:
        // config.pszMainIcon = TD_ERROR_ICON;
        break;
      case 2:
        // config.pszMainIcon = TD_WARNING_ICON;
        break;
      case 3:
        // config.pszMainIcon = TD_INFORMATION_ICON;
        break;
    }
    auto close = [result_ptr](MessageBoxDialog* dialog) -> X_RESULT {
      *result_ptr = dialog->chosen_button();
      return X_ERROR_SUCCESS;
    };
    const Runtime* emulator = REX_KERNEL_STATE()->emulator();
    ui::ImGuiDrawer* imgui_drawer = emulator->imgui_drawer();
    if (imgui_drawer) {
      result = xeXamDispatchDialog<MessageBoxDialog>(
          new MessageBoxDialog(imgui_drawer, title, text_str, buttons, active_button), close,
          overlapped.guest_address());
    } else {
      result = AskHostMessageBox(user_index, std::move(title), std::move(text_str),
                                 std::move(buttons), active_button, flags,
                                 result_ptr.guest_address(), overlapped.guest_address());
    }
  }
  return result;
}

class KeyboardInputDialog : public XamDialog {
 public:
  KeyboardInputDialog(rex::ui::ImGuiDrawer* imgui_drawer, std::string title,
                      std::string description, std::string default_text, size_t max_length)
      : XamDialog(imgui_drawer),
        title_(title),
        description_(description),
        default_text_(default_text),
        max_length_(max_length),
        text_buffer_() {
    if (!title_.size()) {
      if (!description_.size()) {
        title_ = "Keyboard Input";
      } else {
        title_ = description_;
        description_ = "";
      }
    }
    text_ = default_text;
    text_buffer_.resize(max_length);
    rex::string::copy_truncating(text_buffer_.data(), default_text_, text_buffer_.size());
  }

  const std::string& text() const { return text_; }
  bool cancelled() const { return cancelled_; }

  void OnDraw(ImGuiIO& io) override {
    bool first_draw = false;
    if (!has_opened_) {
      ImGui::OpenPopup(title_.c_str());
      has_opened_ = true;
      first_draw = true;
    }
    if (ImGui::BeginPopupModal(title_.c_str(), nullptr, ImGuiWindowFlags_AlwaysAutoResize)) {
      if (description_.size()) {
        ImGui::TextWrapped("%s", description_.c_str());
      }
      if (first_draw) {
        ImGui::SetKeyboardFocusHere();
      }
      if (ImGui::InputText("##body", text_buffer_.data(), text_buffer_.size(),
                           ImGuiInputTextFlags_EnterReturnsTrue)) {
        text_ = std::string(text_buffer_.data(), text_buffer_.size());
        cancelled_ = false;
        ImGui::CloseCurrentPopup();
        Close();
      }
      if (ImGui::Button("OK")) {
        text_ = std::string(text_buffer_.data(), text_buffer_.size());
        cancelled_ = false;
        ImGui::CloseCurrentPopup();
        Close();
      }
      ImGui::SameLine();
      if (ImGui::Button("Cancel")) {
        text_ = "";
        cancelled_ = true;
        ImGui::CloseCurrentPopup();
        Close();
      }
      ImGui::Spacing();
      ImGui::EndPopup();
    } else {
      Close();
    }
  }

 private:
  bool has_opened_ = false;
  std::string title_;
  std::string description_;
  std::string default_text_;
  size_t max_length_ = 0;
  std::vector<char> text_buffer_;
  std::string text_ = "";
  bool cancelled_ = true;
};

// https://www.se7ensins.com/forums/threads/release-how-to-use-xshowkeyboardui-release.906568/
u32 XamShowKeyboardUI_entry(u32 user_index, u32 flags, mapped_wstring default_text,
                            mapped_wstring title, mapped_wstring description, mapped_wstring buffer,
                            u32 buffer_length, mapped_void overlapped) {
  REXKRNL_DEBUG("XamShowKeyboardUI({:08X}, {:08X}, {:08X}, {:08X}, {:08X}, {:08X}, {:08X}, {:08X})",
                uint32_t(user_index), uint32_t(flags), default_text.guest_address(),
                title.guest_address(), description.guest_address(), buffer.guest_address(),
                uint32_t(buffer_length), overlapped.guest_address());
  if (!buffer) {
    return X_ERROR_INVALID_PARAMETER;
  }

  assert_true(overlapped.guest_address() != 0);

  auto buffer_size = static_cast<size_t>(buffer_length) * 2;

  X_RESULT result;
  if (REXCVAR_GET(headless)) {
    auto run = [default_text, buffer, buffer_length, buffer_size]() -> X_RESULT {
      // Redirect default_text back into the buffer.
      if (!default_text) {
        std::memset(buffer, 0, buffer_size);
      } else {
        rex::string::copy_and_swap_truncating(buffer, default_text.value(), buffer_length);
      }
      return X_ERROR_SUCCESS;
    };
    result = xeXamDispatchHeadless(run, overlapped.guest_address());
  } else {
    auto close = [buffer, buffer_length](KeyboardInputDialog* dialog, uint32_t& extended_error,
                                         uint32_t& length) -> X_RESULT {
      if (dialog->cancelled()) {
        extended_error = X_ERROR_CANCELLED;
        length = 0;
        return X_ERROR_SUCCESS;
      } else {
        // Zero the output buffer.
        auto text = rex::string::to_utf16(dialog->text());
        rex::string::copy_and_swap_truncating(buffer, text, buffer_length);
        extended_error = X_ERROR_SUCCESS;
        length = 0;
        return X_ERROR_SUCCESS;
      }
    };
    const Runtime* emulator = REX_KERNEL_STATE()->emulator();
    ui::ImGuiDrawer* imgui_drawer = emulator->imgui_drawer();

    // Read and convert title/description/default_text from guest memory as utf16 to utf8 strings
    std::string title_str = title
                                ? rex::string::to_utf8(rex::memory::load_and_swap<std::u16string>(
                                      REX_KERNEL_MEMORY()->TranslateVirtual(title.guest_address())))
                                : "";
    std::string desc_str =
        description ? rex::string::to_utf8(rex::memory::load_and_swap<std::u16string>(
                          REX_KERNEL_MEMORY()->TranslateVirtual(description.guest_address())))
                    : "";
    std::string def_text_str =
        default_text ? rex::string::to_utf8(rex::memory::load_and_swap<std::u16string>(
                           REX_KERNEL_MEMORY()->TranslateVirtual(default_text.guest_address())))
                     : "";

    if (imgui_drawer) {
      uint32_t buffer_length_safe = buffer_length + 1;  // +1 for null terminator, just in case
      result = xeXamDispatchDialogEx<KeyboardInputDialog>(
          new KeyboardInputDialog(imgui_drawer, title_str, desc_str, def_text_str,
                                  buffer_length_safe),
          close, overlapped.guest_address());
    } else {
      // Fallback to headless
      auto run = [default_text, buffer, buffer_length, buffer_size]() -> X_RESULT {
        if (!default_text) {
          std::memset(buffer, 0, buffer_size);
        } else {
          rex::string::copy_and_swap_truncating(buffer, default_text.value(), buffer_length);
        }
        return X_ERROR_SUCCESS;
      };
      result = xeXamDispatchHeadless(run, overlapped.guest_address());
    }
  }
  return result;
}

u32 XamShowDeviceSelectorUI_entry(u32 user_index, u32 content_type, u32 content_flags,
                                  u64 total_requested, mapped_u32 device_id_ptr,
                                  mapped_void overlapped) {
  REXKRNL_DEBUG("XamShowDeviceSelectorUI({:08X}, {:08X}, {:08X}, {:016X}, {:08X}, {:08X})",
                uint32_t(user_index), uint32_t(content_type), uint32_t(content_flags),
                uint64_t(total_requested), device_id_ptr.guest_address(),
                overlapped.guest_address());
  return xeXamDispatchHeadless(
      [device_id_ptr]() -> X_RESULT {
        // NOTE: 0x00000001 is our dummy device ID from xam_content.cc
        *device_id_ptr = 0x00000001;
        return X_ERROR_SUCCESS;
      },
      overlapped.guest_address());
}

void XamShowDirtyDiscErrorUI_entry(u32 user_index) {
  REXKRNL_ERROR("XamShowDirtyDiscErrorUI called! user_index={}", uint32_t(user_index));
  REXKRNL_ERROR("This indicates a disc/file read error - check that all game files exist");

  const Runtime* emulator = REX_KERNEL_STATE()->emulator();
  ui::ImGuiDrawer* imgui_drawer = emulator->imgui_drawer();
  if (imgui_drawer) {
    xeXamDispatchDialog<MessageBoxDialog>(
        new MessageBoxDialog(imgui_drawer, "Disc Read Error",
                             "There's been an issue reading content from the game disc.\nThis is "
                             "likely caused by bad or unimplemented file IO calls.",
                             {"OK"}, 0),
        [](MessageBoxDialog*) -> X_RESULT { return X_ERROR_SUCCESS; }, 0);
  } else {
    // No UI available - log prominently and pause to let user see the error
    REXKRNL_ERROR("===========================================");
    REXKRNL_ERROR("FATAL: Disc Read Error (no UI to display)");
    REXKRNL_ERROR("Check that all game content files are present");
    REXKRNL_ERROR("Missing files or bad mounts cause this error");
    REXKRNL_ERROR("===========================================");
  }
  // This is death, and should never return.
  // TODO(benvanik): cleaner exit.
  exit(1);
}

// THE ACHIEVEMENTS UI IS GODOT'S. Fable 2's logbook row (`sub_826D9620` case 150) asks the
// guide for it once the profile is signed in; the host answers in the logbook itself — the row
// unfolds into the achievement rows and the subject page fills (Engine_UiAchievementPage) — so
// a request that reaches this seam is counted for the host and nothing blocks here.
u32 XamShowAchievementsUI_entry(u32 user_index) {
  refii::achievement::RequestAchievementsUi(user_index);
  return X_ERROR_SUCCESS;
}

u32 XamShowAchievementsUIEx_entry(u32 user_index, u32 unused) {
  (void)unused;
  refii::achievement::RequestAchievementsUi(user_index);
  return X_ERROR_SUCCESS;
}

// THE GAMER CARD IS GODOT'S TOO. An orb's Interact (the orb box's first row) asks the guide for
// the other player's card, which on the console carried Join Game and Invite to Game. The XUID
// is kept for the host with a count beside it (`RefiiGamerCardRequest`); the host names the peer
// that XUID was derived from and asks the player there. Nothing blocks, and the guest reads no
// answer: it never waited on the card either.
std::atomic<uint64_t> g_gamer_card_xuid{0};
std::atomic<uint32_t> g_gamer_card_requests{0};

void RequestGamerCard(uint32_t user_index, uint64_t xuid) {
  REXKRNL_INFO("XamShowGamerCardUIForXUID(user {}, xuid {:016X}): asked of the host", user_index,
               xuid);
  g_gamer_card_xuid.store(xuid, std::memory_order_relaxed);
  g_gamer_card_requests.fetch_add(1u, std::memory_order_release);
}

// THE GUIDE'S PLAYER PAGES ARE GODOT'S TOO. Fable III's friends channel (TU3 0x829C0600 / disc
// 0x82977B78, A on its three rows) asks the guide for the game-invite picker (`XamShowGameInviteUI(user,
// NULL, 0, NULL)`, TU3 sub_8236BA78 / disc sub_82365190), the joinable sessions (`XamShowCommunitySessionsUI
// (user, 1)`, ordinal 0x30B through TU3 sub_8313EC10 / disc sub_8310D100) and the party
// (`XamShowPartyUI(user)`, ordinal 0x305 through TU3 sub_8313EBE8 / disc sub_8310D0D8), ignores each answer
// and closes the box. On the console a pick there invited a friend or raised XN_LIVE_INVITE_ACCEPTED for
// the title's own join; here the host draws the page and the pick goes through RexNet (an invite, or the
// accept its join is armed on). The page asked for and its user are kept with a count, as the gamer
// card's are; nothing blocks.
std::atomic<uint32_t> g_player_page{0};  // kind << 8 | user
std::atomic<uint32_t> g_player_page_requests{0};

enum PlayerPage : uint32_t { kPlayerPageInvite = 1, kPlayerPageSessions = 2, kPlayerPageParty = 3 };

void RequestPlayerPage(PlayerPage kind, uint32_t user_index, const char* what) {
  REXKRNL_INFO("{}(user {}): asked of the host", what, user_index);
  g_player_page.store((static_cast<uint32_t>(kind) << 8) | (user_index & 0xFFu), std::memory_order_relaxed);
  g_player_page_requests.fetch_add(1u, std::memory_order_release);
}

u32 XamShowGameInviteUI_entry(u32 user_index, u32 recipients, u32 recipient_count, u32 text) {
  (void)recipients;
  (void)recipient_count;
  (void)text;
  RequestPlayerPage(kPlayerPageInvite, user_index, "XamShowGameInviteUI");
  return X_ERROR_SUCCESS;
}

u32 XamShowPartyUI_entry(u32 user_index, u32 r4) {
  (void)r4;
  RequestPlayerPage(kPlayerPageParty, user_index, "XamShowPartyUI");
  return X_ERROR_SUCCESS;
}

u32 XamShowCommunitySessionsUI_entry(u32 user_index, u32 flags) {
  (void)flags;
  RequestPlayerPage(kPlayerPageSessions, user_index, "XamShowCommunitySessionsUI");
  return X_ERROR_SUCCESS;
}

uint32_t XamShowMessageBoxUIEx_entry() {
  // TODO(tomc): implement properly
  static bool warned = false;
  if (!warned) {
    REXKRNL_WARN("[STUB] XamShowMessageBoxUIEx - not implemented");
    warned = true;
  }
  return 0;
}

}  // namespace xam
}  // namespace kernel
}  // namespace rex

REX_EXPORT(__imp__XamIsUIActive, rex::kernel::xam::XamIsUIActive_entry)
REX_EXPORT(__imp__XamShowMessageBoxUI, rex::kernel::xam::XamShowMessageBoxUI_entry)
REX_EXPORT(__imp__XamShowKeyboardUI, rex::kernel::xam::XamShowKeyboardUI_entry)
REX_EXPORT(__imp__XamShowDeviceSelectorUI, rex::kernel::xam::XamShowDeviceSelectorUI_entry)
REX_EXPORT(__imp__XamShowDirtyDiscErrorUI, rex::kernel::xam::XamShowDirtyDiscErrorUI_entry)
REX_EXPORT(__imp__XamShowPartyUI, rex::kernel::xam::XamShowPartyUI_entry)
REX_EXPORT(__imp__XamShowAchievementsUI, rex::kernel::xam::XamShowAchievementsUI_entry)
REX_EXPORT(__imp__XamShowAchievementsUIEx, rex::kernel::xam::XamShowAchievementsUIEx_entry)
REX_EXPORT(__imp__XamShowCommunitySessionsUI, rex::kernel::xam::XamShowCommunitySessionsUI_entry)
REX_EXPORT(__imp__XamShowGameInviteUI, rex::kernel::xam::XamShowGameInviteUI_entry)
REX_EXPORT(__imp__XamShowMessageBoxUIEx, rex::kernel::xam::XamShowMessageBoxUIEx_entry)
// RAW, NOT REX_EXPORT: the export glue reads every integer argument as its register's low word
// (`ArgTranslator::GetIntegerArgumentValue`), and the XUID is all 64 bits of r4 — through the
// glue an orb's player arrived as 0x0000000020120108, the half every RexNet XUID shares.
REX_HOOK_RAW(__imp__XamShowGamerCardUIForXUID) {
  (void)base;
  rex::kernel::xam::RequestGamerCard(ctx.r3.u32, ctx.r4.u64);
  ctx.r3.u64 = 0u;  // X_ERROR_SUCCESS
}
static rex::ppc::detail::PPCFuncRegistrar _ppc_reg___imp__XamShowGamerCardUIForXUID(
    "__imp__XamShowGamerCardUIForXUID", &__imp__XamShowGamerCardUIForXUID);

/// How many gamer cards the guest has asked for this run, and the XUID of the latest. The host
/// keeps the count it last answered and acts on a larger one.
extern "C" uint32_t RefiiGamerCardRequest(uint64_t* xuid) {
  const uint32_t requests =
      rex::kernel::xam::g_gamer_card_requests.load(std::memory_order_acquire);
  if (xuid != nullptr) {
    *xuid = rex::kernel::xam::g_gamer_card_xuid.load(std::memory_order_relaxed);
  }
  return requests;
}

/// How many guide player pages the guest has asked for this run, and the latest one: `kind` 1 the
/// game-invite picker, 2 the joinable sessions, 3 the party; `user` the user index it passed. The host
/// keeps the count it last answered and acts on a larger one.
extern "C" uint32_t RefiiPlayerPageRequest(uint32_t* kind, uint32_t* user) {
  const uint32_t requests =
      rex::kernel::xam::g_player_page_requests.load(std::memory_order_acquire);
  const uint32_t page = rex::kernel::xam::g_player_page.load(std::memory_order_relaxed);
  if (kind != nullptr) {
    *kind = page >> 8;
  }
  if (user != nullptr) {
    *user = page & 0xFFu;
  }
  return requests;
}

/// The oldest message box the guest is waiting on, as one record of fields split by 0x1F: id,
/// user, flags, the focused button, the button count, title, text, then each button's caption
/// (UTF-8, as the guest passed them). Returns the record's length, 0 when no box waits; the record
/// is cut at `capacity - 1` and NUL-terminated.
extern "C" uint32_t RefiiSystemMessageBoxFront(char* out, uint32_t capacity) {
  std::string record;
  {
    std::lock_guard<std::mutex> lock(rex::kernel::xam::g_host_box_mutex);
    if (rex::kernel::xam::g_host_boxes.empty()) {
      return 0;
    }
    const auto& box = *rex::kernel::xam::g_host_boxes.front();
    const char sep = '\x1F';
    record = std::to_string(box.id) + sep + std::to_string(box.user) + sep +
             std::to_string(box.flags) + sep + std::to_string(box.active) + sep +
             std::to_string(box.buttons.size()) + sep + box.title + sep + box.text;
    for (const std::string& caption : box.buttons) {
      record += sep;
      record += caption;
    }
  }
  if (out == nullptr || capacity == 0) {
    return static_cast<uint32_t>(record.size());
  }
  const size_t written = std::min<size_t>(record.size(), capacity - 1);
  std::memcpy(out, record.data(), written);
  out[written] = '\0';
  return static_cast<uint32_t>(written);
}

/// The host's answer to box `id`: a button's index, or -1 to cancel it. Stores the index at the
/// guest's `result`, then completes the overlapped and turns XN_SYS_UI off 100 ms later on the
/// kernel's dispatch thread (the order the deferred dialogs above keep); a caller that passed no
/// overlapped is woken and does the same on its own thread. Returns 0 for no such box or a button
/// the box does not have.
extern "C" int RefiiSystemMessageBoxAnswer(uint32_t id, int32_t button) {
  using namespace rex::kernel::xam;
  std::shared_ptr<HostMessageBox> box;
  {
    std::lock_guard<std::mutex> lock(g_host_box_mutex);
    for (auto it = g_host_boxes.begin(); it != g_host_boxes.end(); ++it) {
      if ((*it)->id != id) {
        continue;
      }
      if (button < -1 || button >= static_cast<int32_t>((*it)->buttons.size())) {
        return 0;
      }
      box = *it;
      g_host_boxes.erase(it);
      break;
    }
  }
  if (!box) {
    return 0;
  }

  if (button >= 0 && box->result_ptr != 0) {
    rex::memory::store_and_swap<uint32_t>(REX_KERNEL_MEMORY()->TranslateVirtual(box->result_ptr),
                                          static_cast<uint32_t>(button));
  }
  REXKRNL_INFO("XamShowMessageBoxUI box {} (user {}): the host answered {}{}", box->id, box->user,
               button, button >= 0 ? " ('" + box->buttons[button] + "')" : std::string(" (cancelled)"));

  if (box->overlapped != 0) {
    using rex::X_RESULT;
    const uint32_t overlapped = box->overlapped;
    const uint32_t result = button >= 0 ? X_ERROR_SUCCESS : X_ERROR_CANCELLED;
    REX_KERNEL_STATE()->PostToDispatchThread([overlapped, result]() {
      REX_KERNEL_STATE()->CompleteOverlappedEx(overlapped, result, result, 0);
      rex::thread::Sleep(std::chrono::milliseconds(100));
      REX_KERNEL_STATE()->BroadcastNotification(kXnSysUi, 0);
    });
    return 1;
  }

  {
    std::lock_guard<std::mutex> lock(g_host_box_mutex);
    box->button = button;
    box->answered = true;
  }
  g_host_box_answered.notify_all();
  return 1;
}

REX_EXPORT_STUB(__imp__XamIsGuideDisabled);
REX_EXPORT_STUB(__imp__XamIsMessageBoxActive);
REX_EXPORT_STUB(__imp__XamIsNuiUIActive);
REX_EXPORT_STUB(__imp__XamIsSysUiInvokedByTitle);
REX_EXPORT_STUB(__imp__XamIsSysUiInvokedByXenonButton);
REX_EXPORT_STUB(__imp__XamIsUIThread);
REX_EXPORT_STUB(__imp__XamNavigate);
REX_EXPORT_STUB(__imp__XamNavigateBack);
REX_EXPORT_STUB(__imp__XamOverrideHudOpenType);
REX_EXPORT_STUB(__imp__XamShowAchievementDetailsUI);
REX_EXPORT_STUB(__imp__XamShowAndWaitForMessageBoxEx);
REX_EXPORT_STUB(__imp__XamShowAvatarAwardGamesUI);
REX_EXPORT_STUB(__imp__XamShowAvatarAwardsUI);
REX_EXPORT_STUB(__imp__XamShowAvatarMiniCreatorUI);
REX_EXPORT_STUB(__imp__XamShowBadDiscErrorUI);
REX_EXPORT_STUB(__imp__XamShowBeaconsUI);
REX_EXPORT_STUB(__imp__XamShowBrandedKeyboardUI);
REX_EXPORT_STUB(__imp__XamShowChangeGamerTileUI);
REX_EXPORT_STUB(__imp__XamShowComplaintUI);
REX_EXPORT_STUB(__imp__XamShowCreateProfileUI);
REX_EXPORT_STUB(__imp__XamShowCreateProfileUIEx);
REX_EXPORT_STUB(__imp__XamShowCsvTransitionUI);
REX_EXPORT_STUB(__imp__XamShowCustomMessageComposeUI);
REX_EXPORT_STUB(__imp__XamShowCustomPlayerListUI);
REX_EXPORT_STUB(__imp__XamShowDirectAcquireUI);
REX_EXPORT_STUB(__imp__XamShowEditProfileUI);
REX_EXPORT_STUB(__imp__XamShowFirstRunWelcomeUI);
REX_EXPORT_STUB(__imp__XamShowFitnessBodyProfileUI);
REX_EXPORT_STUB(__imp__XamShowFitnessClearUI);
REX_EXPORT_STUB(__imp__XamShowFitnessWarnAboutPrivacyUI);
REX_EXPORT_STUB(__imp__XamShowFitnessWarnAboutTimeUI);
REX_EXPORT_STUB(__imp__XamShowFofUI);
REX_EXPORT_STUB(__imp__XamShowForcedNameChangeUI);
REX_EXPORT_STUB(__imp__XamShowFriendRequestUI);
REX_EXPORT_STUB(__imp__XamShowFriendsUI);
REX_EXPORT_STUB(__imp__XamShowFriendsUIp);
REX_EXPORT_STUB(__imp__XamShowGameVoiceChannelUI);
REX_EXPORT_STUB(__imp__XamShowGamerCardUI);
REX_EXPORT_STUB(__imp__XamShowGamerCardUIForXUIDp);
REX_EXPORT_STUB(__imp__XamShowGamesUI);
REX_EXPORT_STUB(__imp__XamShowGenericOnlineAppUI);
REX_EXPORT_STUB(__imp__XamShowGoldUpgradeUI);
REX_EXPORT_STUB(__imp__XamShowGraduateUserUI);
REX_EXPORT_STUB(__imp__XamShowGuideUI);
REX_EXPORT_STUB(__imp__XamShowJoinPartyUI);
REX_EXPORT_STUB(__imp__XamShowJoinSessionByIdInProgressUI);
REX_EXPORT_STUB(__imp__XamShowJoinSessionInProgressUI);
REX_EXPORT_STUB(__imp__XamShowKeyboardUIMessenger);
REX_EXPORT_STUB(__imp__XamShowLiveSignupUI);
REX_EXPORT_STUB(__imp__XamShowLiveUpsellUI);
REX_EXPORT_STUB(__imp__XamShowLiveUpsellUIEx);
REX_EXPORT_STUB(__imp__XamShowMarketplaceDownloadItemsUI);
REX_EXPORT_STUB(__imp__XamShowMarketplaceGetOrderReceipts);
REX_EXPORT_STUB(__imp__XamShowMarketplacePurchaseOrderUI);
REX_EXPORT_STUB(__imp__XamShowMarketplacePurchaseOrderUIEx);
REX_EXPORT_STUB(__imp__XamShowMarketplaceUI);
REX_EXPORT_STUB(__imp__XamShowMarketplaceUIEx);
REX_EXPORT_STUB(__imp__XamShowMessageBox);
REX_EXPORT_STUB(__imp__XamShowMessageComposeUI);
REX_EXPORT_STUB(__imp__XamShowMessagesUI);
REX_EXPORT_STUB(__imp__XamShowMessagesUIEx);
REX_EXPORT_STUB(__imp__XamShowMessengerUI);
REX_EXPORT_STUB(__imp__XamShowMultiplayerUpgradeUI);
REX_EXPORT_STUB(__imp__XamShowNetworkStorageSyncUI);
REX_EXPORT_STUB(__imp__XamShowNuiAchievementsUI);
REX_EXPORT_STUB(__imp__XamShowNuiCommunitySessionsUI);
REX_EXPORT_STUB(__imp__XamShowNuiControllerRequiredUI);
REX_EXPORT_STUB(__imp__XamShowNuiDeviceSelectorUI);
REX_EXPORT_STUB(__imp__XamShowNuiDirtyDiscErrorUI);
REX_EXPORT_STUB(__imp__XamShowNuiFriendRequestUI);
REX_EXPORT_STUB(__imp__XamShowNuiFriendsUI);
REX_EXPORT_STUB(__imp__XamShowNuiGameInviteUI);
REX_EXPORT_STUB(__imp__XamShowNuiGamerCardUIForXUID);
REX_EXPORT_STUB(__imp__XamShowNuiGamesUI);
REX_EXPORT_STUB(__imp__XamShowNuiGuideUI);
REX_EXPORT_STUB(__imp__XamShowNuiHardwareRequiredUI);
REX_EXPORT_STUB(__imp__XamShowNuiJoinSessionInProgressUI);
REX_EXPORT_STUB(__imp__XamShowNuiMarketplaceDownloadItemsUI);
REX_EXPORT_STUB(__imp__XamShowNuiMarketplaceUI);
REX_EXPORT_STUB(__imp__XamShowNuiMessageBoxUI);
REX_EXPORT_STUB(__imp__XamShowNuiMessagesUI);
REX_EXPORT_STUB(__imp__XamShowNuiPartyUI);
REX_EXPORT_STUB(__imp__XamShowNuiSigninUI);
REX_EXPORT_STUB(__imp__XamShowNuiVideoRichPresenceUI);
REX_EXPORT_STUB(__imp__XamShowOptionalMediaUpdateRequiredUI);
REX_EXPORT_STUB(__imp__XamShowOptionalMediaUpdateRequiredUIEx);
REX_EXPORT_STUB(__imp__XamShowOptionsUI);
REX_EXPORT_STUB(__imp__XamShowPamUI);
REX_EXPORT_STUB(__imp__XamShowPartyInviteUI);
REX_EXPORT_STUB(__imp__XamShowPartyJoinInProgressUI);
REX_EXPORT_STUB(__imp__XamShowPasscodeVerifyUI);
REX_EXPORT_STUB(__imp__XamShowPasscodeVerifyUIEx);
REX_EXPORT_STUB(__imp__XamShowPaymentOptionsUI);
REX_EXPORT_STUB(__imp__XamShowPersonalizationUI);
REX_EXPORT_STUB(__imp__XamShowPlayerReviewUI);
REX_EXPORT_STUB(__imp__XamShowPlayersUI);
REX_EXPORT_STUB(__imp__XamShowPrivateChatInviteUI);
REX_EXPORT_STUB(__imp__XamShowQuickChatUI);
REX_EXPORT_STUB(__imp__XamShowQuickChatUIp);
REX_EXPORT_STUB(__imp__XamShowQuickLaunchUI);
REX_EXPORT_STUB(__imp__XamShowRecentMessageUI);
REX_EXPORT_STUB(__imp__XamShowRecentMessageUIEx);
REX_EXPORT_STUB(__imp__XamShowReputationUI);
REX_EXPORT_STUB(__imp__XamShowSigninUIEx);
REX_EXPORT_STUB(__imp__XamShowSigninUIp);
REX_EXPORT_STUB(__imp__XamShowSignupCreditCardUI);
REX_EXPORT_STUB(__imp__XamShowSocialPostUI);
REX_EXPORT_STUB(__imp__XamShowStorePickerUI);
REX_EXPORT_STUB(__imp__XamShowTFAUI);
REX_EXPORT_STUB(__imp__XamShowTermsOfUseUI);
REX_EXPORT_STUB(__imp__XamShowUpdaterUI);
REX_EXPORT_STUB(__imp__XamShowVideoChatInviteUI);
REX_EXPORT_STUB(__imp__XamShowVideoRichPresenceUI);
REX_EXPORT_STUB(__imp__XamShowVoiceMailUI);
REX_EXPORT_STUB(__imp__XamShowVoiceSettingsUI);
REX_EXPORT_STUB(__imp__XamShowWhatsOnUI);
REX_EXPORT_STUB(__imp__XamShowWordRegisterUI);
REX_EXPORT_STUB(__imp__XamSysUiDisableAutoClose);
