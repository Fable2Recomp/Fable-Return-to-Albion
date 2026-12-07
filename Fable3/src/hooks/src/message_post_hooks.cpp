// refii - the message system's PostEvent: the event and serial of each record it posts, for the box
// answers that must know whose record an event's newest is (display_box_hooks.cpp, divorce_confirm.cpp,
// real_estate_confirm.cpp). TU3 addresses first, disc second.
//
// PostEvent(MS, event, …, value) TU3 sub_821CFA18 / disc sub_821CF948: MS `mr r30,r3` (0x821CFA38 /
// 0x821CF968), the event `stw r4,var_90` (0x821CFA6C / 0x821CF99C). On every path the record's serial is
// the counter at entry — `lwz r11,0x9B0(r30)`, `stw r10,0x9B0(r30)` (counter + 1), `stw r11,var_70` (the
// record's +0x28), TU3 0x821CFB44..0x821CFB5C; disc +0x980, 0x821CFA74..0x821CFA8C — and the record goes in
// at the head of the event's list MS+4+12*event (`lwz r9,4(r11)` / `lwz r4,0(r9)` / `bl sub_8219ED10`,
// 0x821CFC40..0x821CFC48; disc `bl sub_8219F270` 0x821CFB70..0x821CFB78), the node the polls read as the
// newest. The counter's other writers post event 0 (sub_823B6C78 / sub_82450E08, `stw r31,var_90` with
// r31 = 0), 57 (sub_823B6EF8, list MS+0x2B0) and 71 (sub_823B72E0, list MS+0x358), and the system's
// constructor sets it (0x8235A050): every record of any other event is this call's.

#include <array>
#include <atomic>
#include <cstdint>

#include <rex/ppc.h>

#include "box_answers.h"
#include "gui_statements.h"
#include "../../vfs/include/fable3_guest_build.h"

REX_EXTERN(__imp__rex_MessageSystem_PostEvent);

namespace {

using namespace refii::fable3;

constexpr uint32_t kTrackedEvents = 256u;
constexpr uint64_t kPostedBit = 1ull << 32;

/// Per event: kPostedBit | the serial of the last record PostEvent posted for it; 0 before any.
std::array<std::atomic<uint64_t>, kTrackedEvents> g_last{};

thread_local PostCapture* t_capture = nullptr;

uint32_t SerialOffset() { return refii::guest::Pick(0x9B0u, 0x980u); }

}  // namespace

namespace refii::fable3 {

PostCapture::PostCapture() : outer_(t_capture) { t_capture = this; }

PostCapture::~PostCapture() { t_capture = outer_; }

void PostCapture::Add(uint32_t event, uint32_t serial) { posted_.push_back(PostedEvent{event, serial}); }

bool PostCapture::Posted(uint32_t event, uint32_t& serial) const {
  for (const PostedEvent& posted : posted_) {
    if (posted.event == event) {
      serial = posted.serial;
      return true;
    }
  }
  return false;
}

bool LastPostedSerial(uint32_t event, uint32_t& serial) {
  if (event >= kTrackedEvents) {
    return false;
  }
  const uint64_t last = g_last[event].load(std::memory_order_acquire);
  serial = static_cast<uint32_t>(last);
  return (last & kPostedBit) != 0u;
}

}  // namespace refii::fable3

/// (MS, event, …): the guest's post, then its record's event and serial (the counter it read at entry).
REX_EXTERN(rex_MessageSystem_PostEvent) {
  const uint32_t event = ctx.r4.u32;
  const uint32_t serial = base != nullptr && Plausible(ctx.r3.u32) ? LoadGuestU32(base, ctx.r3.u32 + SerialOffset()) : 0u;
  __imp__rex_MessageSystem_PostEvent(ctx, base);
  if (event < kTrackedEvents) {
    g_last[event].store(kPostedBit | serial, std::memory_order_release);
  }
  for (PostCapture* capture = t_capture; capture != nullptr; capture = capture->Outer()) {
    capture->Add(event, serial);
  }
}
